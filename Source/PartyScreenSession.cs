using System;
﻿using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Helpers;
using TaleWorlds.CampaignSystem.GameState;

namespace MeritMod.Core
{
    /// <summary>
    /// 部队界面会话快照管理器。
    /// 面板打开时记录场景模式与双方初始兵种快照；
    /// 完成时用初始快照 vs CurrentData 最终快照做精准对账；
    /// 取消时丢弃快照不做对账。
    /// 解决时序问题：升级被误判为拯救、晋升后取消导致档案异常消耗等。
    /// </summary>
    public static class PartyScreenSession
    {
        /// <summary>是否在部队界面中</summary>
        public static bool IsOpen { get; private set; }

        /// <summary>侍从"带领一支部队"分兵建队进行中：左侧dummy新队对应的未来队长HeroId，
        /// 精确转移据此把玩家拨出的兵定向到 clanparty:该队长，而非误判驻军/丢弃</summary>
        public static string PendingCreatePartyLeaderId { get; private set; }
        public static void SetPendingCreateParty(string leaderHeroId) { PendingCreatePartyLeaderId = leaderHeroId; }

        /// <summary>当前场景模式（Normal/Loot/PrisonerManage/TroopsManage/QuestTroopManage等）</summary>
        public static PartyScreenHelper.PartyScreenMode SceneMode { get; private set; }

        /// <summary>面板净增兵来源类型（打开时一次性确定，避免事后靠最近战斗猜测）</summary>
        public enum PanelGainKind { Unknown, ForceConscript, ReceiveGift }
        public static PanelGainKind GainKind { get; private set; }
        /// <summary>领主/国王赠予时的赠予者名（ReceiveGift）</summary>
        public static string GiftHeroName { get; private set; }
        /// <summary>面板打开时玩家所在定居点名（强征村名等）</summary>
        public static string OpenSettlementName { get; private set; }

        /// <summary>左侧部队（通常是玩家主力）</summary>
        public static PartyBase LeftParty { get; private set; }

        /// <summary>右侧部队（驻军/同伴/侍从/俘虏等）</summary>
        public static PartyBase RightParty { get; private set; }

        /// <summary>进入时左侧兵种数量快照 [troopStringId -> count]</summary>
        private static Dictionary<string, int> _leftInitial;

        /// <summary>进入时右侧兵种数量快照</summary>
        private static Dictionary<string, int> _rightInitial;

        /// <summary>面板打开时的游戏天数（用于判断是否跨天）</summary>
        public static int OpenDay { get; private set; }

        /// <summary>DoneLogic Prefix 捕获的升级历史（原生history在DoneLogic末尾会被清空，必须在Prefix提前拷贝）</summary>
        public static List<Tuple<CharacterObject, CharacterObject, int>> DoneUpgrades { get; private set; }
        /// <summary>DoneLogic Prefix 捕获的俘虏征召历史</summary>
        public static List<Tuple<CharacterObject, int>> DonePrisonerRecruits { get; private set; }

        /// <summary>DoneLogic Prefix 调用：此刻 UpgradedTroopsHistory/RecruitedPrisonersHistory 尚未被清空</summary>
        public static void CaptureDoneHistories(PartyScreenData data)
        {
            DoneUpgrades = new List<Tuple<CharacterObject, CharacterObject, int>>();
            DonePrisonerRecruits = new List<Tuple<CharacterObject, int>>();
            if (data == null) return;
            if (data.UpgradedTroopsHistory != null)
                foreach (var t in data.UpgradedTroopsHistory)
                    DoneUpgrades.Add(Tuple.Create(t.Item1, t.Item2, t.Item3));
            if (data.RecruitedPrisonersHistory != null)
                foreach (var t in data.RecruitedPrisonersHistory)
                    DonePrisonerRecruits.Add(Tuple.Create(t.Item1, t.Item2));
        }

        /// <summary>重置会话状态</summary>
        public static void Reset()
        {
            MeritDataManager.ClearRetainerRosterDeltas();
            IsOpen = false;
            SceneMode = PartyScreenHelper.PartyScreenMode.Normal;
            LeftParty = null;
            RightParty = null;
            _leftInitial = null;
            _rightInitial = null;
            OpenDay = -1;
            PendingCreatePartyLeaderId = null;
            DoneUpgrades = null;
            DonePrisonerRecruits = null;
            GainKind = PanelGainKind.Unknown;
            GiftHeroName = null;
            OpenSettlementName = null;
        }

        /// <summary>
        /// 面板打开时调用：记录场景模式 + 初始快照。
        /// 从 PartyScreenLogicInitializationData 读取双方 roster 和 Party。
        /// </summary>
        public static void OnScreenOpened(PartyScreenLogic logic, PartyScreenLogicInitializationData initData)
        {
            try
            {
                // 每次打开部队界面随机选一名在世亲兵，把其实际装备写到亲兵模板用于预览
                try { MeritMod.Retainer.RetainerDisplayEquipmentService.RefreshRepresentative(true, "部队界面打开"); } catch (Exception exPreview) { MeritModSubModule.LogError("亲兵预览刷新异常", exPreview); }
                // ：建队流程（OpenNative.Create）先 SetPendingCreateParty 再开界面，
                // 而本方法会 Reset() 把刚写入的 id 清掉，建队收尾（去重/撤衔/自动募兵/clanparty 定位）全部失效。
                // Reset 只该清会话快照，不该清「本次界面要用的待建队队长」。
                string pendingCreateParty = PendingCreatePartyLeaderId;
                Reset();
                PendingCreatePartyLeaderId = pendingCreateParty;
                // 打开面板前把底层挂起减员落账，避免与精确转移基线冲突
                RosterChangeTracker.FlushPendingLoss();
                IsOpen = true;

                // 场景模式：优先取 initData.PartyScreenMode（Initialize 时 PartyState 尚未 Push，
                // 此时 GetActivePartyState 会读到上一个面板/默认 Normal，导致赠予面板被误判 Normal）
                SceneMode = initData.PartyScreenMode;
                PartyState ps = PartyScreenHelper.GetActivePartyState();
                if (SceneMode == PartyScreenHelper.PartyScreenMode.Normal && ps != null
                    && ps.PartyScreenMode != PartyScreenHelper.PartyScreenMode.Normal)
                    SceneMode = ps.PartyScreenMode;
                // 左堆是否“无主临时堆”：原生 ReceiveTroops/Loot/Ransom 左OwnerParty传null，
                // 而真实管理同伴/驻军部队会传入真实 MobileParty
                bool leftOwnerless = initData.LeftOwnerParty == null;

                LeftParty = initData.LeftOwnerParty ?? logic.LeftOwnerParty;
                RightParty = initData.RightOwnerParty ?? logic.RightOwnerParty;

                // 面板级“净增来源”一次性判定：强征 / 领主赠予优先于事后拯救猜测
                OpenSettlementName = MobileParty.MainParty != null && MobileParty.MainParty.CurrentSettlement != null
                    ? MobileParty.MainParty.CurrentSettlement.Name?.ToString() : null;
                GainKind = PanelGainKind.Unknown;
                GiftHeroName = null;
                try
                {
                    if (PlayerEncounter.Current != null && PlayerEncounter.Current.ForceVolunteers)
                    {
                        GainKind = PanelGainKind.ForceConscript;
                    }
                    else if (SceneMode == PartyScreenHelper.PartyScreenMode.TroopsManage && leftOwnerless)
                    {
                        var curSet = MobileParty.MainParty != null ? MobileParty.MainParty.CurrentSettlement : null;
                        bool atOwnFort = curSet != null && (curSet.IsTown || curSet.IsCastle);
                        // OpenScreenAsReceiveTroops：TroopsManage + 左是无主dummy赠予堆、且不在己方城/堡驻防
                        if (!atOwnFort)
                        {
                            GainKind = PanelGainKind.ReceiveGift;
                            GiftHeroName = Hero.OneToOneConversationHero != null ? Hero.OneToOneConversationHero.Name?.ToString() : null;
                        }
                    }
                }
                catch { GainKind = PanelGainKind.Unknown; }

                // 构建初始快照
                _leftInitial = BuildRosterSnapshot(initData.LeftMemberRoster);
                _rightInitial = BuildRosterSnapshot(initData.RightMemberRoster);

                OpenDay = CampaignTime.Now.GetDayOfSeason;

                MeritDebug.Log("部队界面", string.Format(
                    "打开: 模式={0}, 左={1}({2}种), 右={3}({4}种)",
                    SceneMode,
                    LeftParty?.Name?.ToString() ?? "null", _leftInitial?.Count ?? 0,
                    RightParty?.Name?.ToString() ?? "null", _rightInitial?.Count ?? 0));
                MeritDebug.Log("部队界面", string.Format(
                    "来源判定: {0}, 赠予者={1}, 据点={2}",
                    GainKind, GiftHeroName ?? "-", OpenSettlementName ?? "-"));
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenSession.OnScreenOpened异常", ex);
            }
        }

        /// <summary>
        /// 面板关闭时调用。
        /// fromCancel=false（完成）→ 返回初始快照用于对账；
        /// fromCancel=true（取消）→ 丢弃快照，返回null。
        /// 注意：调用方需在对账完成后显式调用 Reset()。
        /// </summary>
        public static SessionSnapshot OnScreenClosed(bool fromCancel)
        {
            try
            {
                if (!IsOpen)
                {
                    MeritDebug.Log("部队界面", "关闭时IsOpen=false（可能重复关闭），跳过");
                    return null;
                }

                if (fromCancel)
                {
                    MeritDebug.Log("部队界面", string.Format("取消关闭（模式={0}），丢弃快照不对账", SceneMode));
                    return null;
                }

                // 完成：返回初始快照 + 场景信息
                var snap = new SessionSnapshot
                {
                    SceneMode = SceneMode,
                    LeftParty = LeftParty,
                    RightParty = RightParty,
                    LeftInitial = _leftInitial,
                    RightInitial = _rightInitial,
                    OpenDay = OpenDay,
                    GainKind = GainKind,
                    GiftHeroName = GiftHeroName,
                    OpenSettlementName = OpenSettlementName
                };

                MeritDebug.Log("部队界面", string.Format(
                    "完成关闭（模式={0}），返回快照对账", SceneMode));

                return snap;
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenSession.OnScreenClosed异常", ex);
                return null;
            }
        }

        /// <summary>从 TroopRoster 构建兵种数量快照</summary>
        private static Dictionary<string, int> BuildRosterSnapshot(TroopRoster roster)
        {
            var dict = new Dictionary<string, int>();
            if (roster == null) return dict;
            foreach (TroopRosterElement elem in roster.GetTroopRoster())
            {
                // 必须与最终统计 BuildRosterCountDict 同口径：排除英雄(主角/同伴/侍从)与不可追踪单位，
                // 否则初始快照含英雄、最终不含，净差会把英雄误算成士兵增减
                if (elem.Character == null) continue;
                if (!MeritDataManager.IsTrackableTroop(elem.Character)) continue;
                string id = elem.Character.StringId;
                if (string.IsNullOrEmpty(id)) continue;
                dict.TryGetValue(id, out int c);
                dict[id] = c + elem.Number;
            }
            return dict;
        }

        /// <summary>判断当前是否为战后拯救场景</summary>
        public static bool IsLootScene => SceneMode == PartyScreenHelper.PartyScreenMode.Loot;
    }

    /// <summary>面板关闭时返回的快照数据，用于对账</summary>
    public class SessionSnapshot
    {
        public PartyScreenHelper.PartyScreenMode SceneMode;
        public PartyBase LeftParty;
        public PartyBase RightParty;
        public Dictionary<string, int> LeftInitial;
        public Dictionary<string, int> RightInitial;
        public int OpenDay;
        public PartyScreenSession.PanelGainKind GainKind;
        public string GiftHeroName;
        public string OpenSettlementName;
    }
}
