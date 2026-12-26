using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【解散侍从部队】对话指令的实现（维护者  拍板：口径 A「给兵界面 + 剩余就地遣散」+ 全套收尾）。
    ///
    /// 与「召回部队」的区别：
    ///   · 召回（`ClanPartyItemSquireMixin.ExecuteRecallSquireParty` / 对话「跟我回去」）= 部队**保留**，
    ///     只是避敌返航回到玩家身边，到位后自动转跟随；
    ///   · 解散（本类）= 部队**销毁**、编制名额释放、侍从本人回到玩家队伍。
    ///
    /// 流程：
    ///   ① 对话里选「解散你的部队」→ 二次确认 → `Begin()` 打开**给兵界面**
    ///      （复用募兵交付那套 `PartyScreenHelper.OpenScreenAsManageTroops`）⇒ 玩家先把想要的兵接走；
    ///   ② 关界面（`PartyScreenHelper.ClosePartyPresentation` 的 Postfix）⇒ `OnScreenClosed()`：
    ///      剩余兵逐个在士兵档案里**记遣散** → 侍从本人摘出部队并并入玩家队伍 → 销毁空部队；
    ///   ③ 收尾：中止他正在跑的募兵任务（临时资源/上限一并回收）、把带队模式复位成 Follow；
    ///   ④ 局内提示「接收 N 人、遣散 M 人」。
    ///
    /// ⚠️ **顺序不能颠倒**：必须先把侍从摘出部队，再销毁部队。
    ///    `DestroyPartyAction` 会把队里的人一起处理掉，英雄留在里面会被当成普通部队成员卷走。
    ///    （`SquireFollowBehavior.cs:488` 记过「`AddHeroToPartyAction` 摘出英雄会让旧队伍的领袖变 null」——
    ///    我们摘出后**立刻**销毁，不给它留残留窗口。）
    /// ⚠️ **遣散的记账位置**必须是 `MeritDataManager.GetClanPartyLocationId(leader)`（侍从部队的档案位置口径），
    ///    不能像募兵队那样写死 `other_party`，否则士兵档案会对不上账。
    /// ⚠️ `DestroyPartyAction` 只销毁部队；**兵的去向要我们自己记账**（同募兵队的做法：
    ///    `RemoveTroopsFromBatches` 只改档案、不碰 roster，随后整队销毁）。
    /// </summary>
    public static class SquirePartyDisbandService
    {
        /// <summary>记遣散时用的原因文案（会写进士兵履历）</summary>
        private const string DismissReason = "解散部队";

        /// <summary>待收尾的解散流程：侍从英雄 id（空 = 没有待处理的解散）</summary>
        private static string _pendingHeroId;
        private static string _pendingPartyName;
        /// <summary>开界面那一刻部队的**非英雄**人数，用来算"玩家接走了几个"</summary>
        private static int _pendingStartCount;

        /// <summary>有一个「已打开给兵界面、等关界面收尾」的解散流程</summary>
        public static bool HasPending { get { return !string.IsNullOrEmpty(_pendingHeroId); } }

        public static void Clear()
        {
            _pendingHeroId = null;
            _pendingPartyName = null;
            _pendingStartCount = 0;
        }

        /// <summary>
        /// 开始解散：打开给兵界面让玩家先把人接走。
        /// 返回 false = 当前没有可解散的部队（或界面没开起来）。
        /// </summary>
        public static bool Begin(Hero h, MobileParty mp)
        {
            try
            {
                if (h == null || mp == null || !mp.IsActive) return false;
                if (mp == MobileParty.MainParty) return false;
                if (mp.LeaderHero != h) return false;   // 必须是"他的"部队

                _pendingHeroId = h.StringId;
                _pendingPartyName = mp.Name != null ? mp.Name.ToString() : mp.StringId;
                _pendingStartCount = CountNonHero(mp);

                PartyScreenHelper.OpenScreenAsManageTroops(mp);
                MeritDebug.Log("侍从AI", string.Format(
                    "解散部队：已打开给兵界面（{0}，{1} 人）", _pendingPartyName, _pendingStartCount));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyDisbandService.Begin异常", ex);
                Clear();
                return false;
            }
        }

        /// <summary>给兵界面关闭时收尾（由 `SquireRecruitDeliverClosePatch` 调用）</summary>
        public static void OnScreenClosed()
        {
            if (!HasPending) return;

            string heroId = _pendingHeroId;
            string partyName = _pendingPartyName;
            int startCount = _pendingStartCount;
            Clear();

            try
            {
                Hero h = Hero.Find(heroId);
                MobileParty mp = h != null ? h.PartyBelongedTo : null;

                // 部队已经不在了（被打光 / 已被别处处理）⇒ 只把侍从收回来
                if (mp == null || mp == MobileParty.MainParty || !mp.IsActive)
                {
                    ReturnSquireToPlayer(h, partyName);
                    FinishJobs(h);
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "已解散 {0} 的部队（部队已不在地图上），他已回到你的队伍。", partyName)));
                    return;
                }

                // ① 先算玩家接走了多少：开界面时的人数 − 现在还剩的人数
                int nowCount = CountNonHero(mp);
                int received = startCount - nowCount;
                if (received < 0) received = 0;

                // ② 剩余兵逐个记账遣散（位置口径 = 侍从部队的档案位置）
                int dismissed = DismissRemaining(mp, h);

                // ③ 侍从本人先摘出部队（此时部队里只剩他一个）
                ReturnSquireToPlayer(h, partyName);

                // ④ 再销毁空部队
                try
                {
                    if (mp.IsActive) DestroyPartyAction.Apply(null, mp);
                }
                catch (Exception dex)
                {
                    MeritModSubModule.LogError("解散部队：销毁部队失败", dex);
                }

                // ⑤ 收尾：中止募兵任务 + 带队模式复位
                FinishJobs(h);

                MeritDebug.Log("侍从AI", string.Format(
                    "解散部队完成：{0}｜玩家接收 {1} 人、就地遣散 {2} 人，侍从已回到玩家队伍",
                    partyName, received, dismissed));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "已解散 {0} 的部队（你接收 {1} 人、就地遣散 {2} 人），他已回到你的队伍。",
                    partyName, received, dismissed)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyDisbandService.OnScreenClosed异常", ex);
            }
        }

        /// <summary>把部队里剩下的**非英雄**兵逐个在士兵档案里记遣散（英雄不走士兵档案）</summary>
        private static int DismissRemaining(MobileParty mp, Hero leader)
        {
            int total = 0;
            try
            {
                if (mp == null || mp.MemberRoster == null) return 0;

                string loc = leader != null ? MeritDataManager.GetClanPartyLocationId(leader) : null;
                int day = MeritDataManager.GetCurrentDay();

                // ⚠️ 这里**只记账、不碰 roster**（同募兵队 `DismissRemainingTroops` 的做法）：
                //    紧接着整个部队就被销毁，逐个 RemoveTroop 反而会引出补丁记账的连锁反应。
                foreach (var elem in mp.MemberRoster.GetTroopRoster())
                {
                    CharacterObject ch = elem.Character;
                    if (ch == null || ch.IsHero) continue;
                    if (elem.Number <= 0) continue;

                    total += MeritDataManager.RemoveTroopsFromBatches(
                        ch.StringId, elem.Number, loc, includeVeterans: true,
                        currentDay: day, dismissReason: DismissReason);
                }

                MeritDebug.Log("侍从AI", string.Format(
                    "解散部队：遣散记账完成 {0} 人（档案位置 {1}）", total, loc ?? "(未知)"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("解散部队：遣散记账异常", ex);
            }
            return total;
        }

        /// <summary>
        /// 把侍从本人收回玩家队伍。
        /// 原生所有"英雄纳入玩家队伍"的路径都是这两步：先 `ChangeState(Active)` 再 `AddHeroToPartyAction`
        /// （依据见 `SquirePromotionService.cs:170-172` 的反编译注释）。
        /// </summary>
        private static void ReturnSquireToPlayer(Hero h, string partyName)
        {
            try
            {
                if (h == null || !h.IsAlive) return;
                if (h.PartyBelongedTo == MobileParty.MainParty) return;

                try { h.ChangeState(Hero.CharacterStates.Active); } catch { }
                AddHeroToPartyAction.Apply(h, MobileParty.MainParty, false);
                MeritDebug.Log("侍从AI", string.Format("解散部队：{0} 已回到玩家队伍", h.Name));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("解散部队：侍从归队异常", ex);
            }
        }

        /// <summary>
        /// 收尾：中止他正在跑的募兵任务（临时资源/上限一并回收）+ 把带队模式复位成 Follow。
        /// ⚠️ 不把模式复位的话，他会带着一个**已经不存在的部队**去执行原任务
        ///    （本项目踩过"模式与实际不符"的坑，见 `内部交接记录` 2.0-c）。
        /// </summary>
        private static void FinishJobs(Hero h)
        {
            try
            {
                if (h == null) return;

                try
                {
                    if (SquireRecruitPartyService.HasActiveJob(h))
                    {
                        SquireRecruitPartyService.AbortJob(h, DismissReason);
                        MeritDebug.Log("侍从AI", "解散部队：已中止该侍从的募兵任务");
                    }
                }
                catch (Exception ex) { MeritDebug.Log("侍从AI", "解散部队：中止募兵任务异常: " + ex.Message); }

                try
                {
                    SquireInfo info = SquireManager.GetSquireByHero(h);
                    if (info != null && info.PartyMode != SquirePartyMode.Stationed)
                    {
                        info.PartyMode = SquirePartyMode.Follow;
                        MeritDebug.Log("侍从AI", "解散部队：带队模式已复位为 Follow");
                    }
                    SquireManager.SaveBackup();
                }
                catch (Exception ex) { MeritDebug.Log("侍从AI", "解散部队：模式复位异常: " + ex.Message); }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("解散部队：收尾异常", ex);
            }
        }

        /// <summary>数部队里的**非英雄**人数（英雄不算兵）</summary>
        private static int CountNonHero(MobileParty mp)
        {
            int n = 0;
            try
            {
                if (mp == null || mp.MemberRoster == null) return 0;
                foreach (var elem in mp.MemberRoster.GetTroopRoster())
                {
                    if (elem.Character == null || elem.Character.IsHero) continue;
                    if (elem.Number > 0) n += elem.Number;
                }
            }
            catch { }
            return n;
        }
    }
}
