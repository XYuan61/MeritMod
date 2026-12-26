using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【荣军院送兵队】（ 维护者定案）—— 「远程放兵」不再原地开原生部队界面把兵瞬间挪过去，
    /// 改成**和押送车队同一个形态**：建一支**临时部队**，玩家把兵装进去，它开到荣军院再卸兵、然后解散。
    ///
    /// 【维护者原话】「远程放兵尝试做成和护民队一样，建立一个临时部队送兵」。
    ///
    /// 【流程】
    ///   ① 面板点「远程放兵」⇒ 在**玩家当前位置**建一支 `CustomPartyComponent` 临时队（`HomeSettlement` = 目标荣军院村）；
    ///   ② 立刻打开**原生部队管理界面**（`PartyScreenHelper.OpenScreenAsManageTroops`，与项目既有的驻军/护民队管理同一个调用）；
    ///   ③ 玩家把兵从自己队搬进送兵队；关掉界面；
    ///   ④ 送兵队自动开往荣军院（`SetMoveGoToSettlement`）；
    ///   ⑤ 到村 ⇒ 兵**先加后扣**并进目标部队（驻军 或 护民队）⇒ `DestroyPartyAction` 解散临时队。
    ///
    /// 【为什么不依赖界面关闭回调】照 `MeritHideoutManager` 既有纪律（`:178` 原注）：
    ///   「`onPartyScreenClosed` 改用 `Tick()` 每帧巡检（**不依赖回调时序**）」—— 回调时序在原生里不稳，
    ///   而"界面开着没有"可以用 `PartyScreenHelper.GetActivePartyState()` 每帧问（`PartyScreenSession.cs:110` 已有先例）。
    ///
    /// 【为什么不需要新存档键】队伍实体随原生存档走；"走到哪一步了"全部由原生状态推导：
    ///   · 队存在 ⟺ `FindDeliveryParty(hall) != null`；
    ///   · 还在等玩家装兵 ⟺ 原生部队界面开着（或队员为 0）；
    ///   · 已出发 ⟺ `DefaultBehavior == AiBehavior.GoToSettlement`。
    ///
    /// ⚠️ 标记：哨兵值 **0.0003f = 送驻军 / 0.0004f = 送护民队**
    ///   （已被占用：驻军 = 原生默认 `0`、护民队 = `0.0001f`、押送车队 = `0.0002f`、募兵队 = `0.05f`）。
    ///   用**两个哨兵值**而不是改队伍名，是因为哨兵值是 `[SaveableField]`、稳且好判；名字留给玩家看。
    ///
    /// ⚠️ 粮食：本队 `HomeSettlement` 就是荣军院村 ⇒ 被 `MeritMobilePartyFoodConsumptionModel`
    ///   既有的「custom party + 老家是荣军院村」条件**天然豁免**，不吃背包粮、不会饿伤减员。
    /// </summary>
    internal static class MeritTroopDeliveryService
    {
        /// <summary>送兵队显示名（玩家可见）</summary>
        public const string DeliveryDisplayName = "荣军院送兵队";

        /// <summary>送兵队人数上限（登记进 `MeritPartySizeLimitModel`；不给就会被原生卡在 20 上下）</summary>
        private const int DeliveryPartySizeLimit = 200;

        /// <summary>哨兵值：送**驻军**</summary>
        private const float GarrisonDeliveryTag = 0.0003f;

        /// <summary>哨兵值：送**护民队**</summary>
        private const float EscortDeliveryTag = 0.0004f;

        private const float SpeedEpsilon = 0.000001f;

        /// <summary>与老家多近算"到了"</summary>
        private const float ArriveRadius = 6f;

        /// <summary>
        /// 【移速】送兵队的固定移速（维护者  定：**固定 5，不做 MCM 滑块**）。
        ///
        /// <para>**为什么需要它**：送兵队是 `CustomPartyComponent` 建的无队长自定义队，
        /// `customPartyBaseSpeed` 给的是**哨兵值**（0.0003f / 0.0004f）而不是真实速度 ⇒
        /// 走原生 `PartySpeedCalculatingModel` 只会拿到"空队"那档极慢速度
        /// （实测心跳 `速度=1.0`，从玩家身边走到荣军院村要跑很久）。</para>
        ///
        /// <para>**怎么生效**：`SquireFollowPatches.SquireFollowSpeedPatch` 的 `PostfixForDeliveryParty`
        /// 直接接管 `MobileParty.CalculateSpeed` 的返回值（与荣军院村民的固定 6 同一条路）。</para>
        /// </summary>
        public const float DeliveryPartySpeed = 5f;

        /// <summary>节流：两次巡检之间至少隔多少秒</summary>
        private const float TickInterval = 1.0f;

        /// <summary>「空车视为取消」的宽限：建队后至少过这么久、且界面已关、队里还是 0 人才算玩家放弃</summary>
        private const float EmptyGraceHours = 0.5f;

        private static float _sinceLastTick;

        /// <summary>队 StringId → 首次被看到的时间（静态、仅本次会话有效；读档后重新计时，行为仍正确）</summary>
        private static readonly Dictionary<string, CampaignTime> _firstSeen = new Dictionary<string, CampaignTime>();

        /// <summary>队 StringId → 上次已告警的"错误目标"（同一错误只告警一次，避免刷屏）</summary>
        private static readonly Dictionary<string, string> _lastLoggedTarget = new Dictionary<string, string>();

        private const string Tag = "送兵";

        // ══════════════════════════════ 识别 ══════════════════════════════

        private static bool IsDeliveryTag(float tag)
        {
            return Math.Abs(tag - GarrisonDeliveryTag) < SpeedEpsilon
                || Math.Abs(tag - EscortDeliveryTag) < SpeedEpsilon;
        }

        /// <summary>这支队是不是送兵队（不限定村庄）</summary>
        public static bool HasDeliveryMark(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return false;
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                return cc != null && IsDeliveryTag(cc.CustomPartyBaseSpeed);
            }
            catch { return false; }
        }

        /// <summary>这支队送的是不是护民队（false = 送驻军）</summary>
        private static bool IsEscortTarget(MobileParty mp)
        {
            try
            {
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                return cc != null && Math.Abs(cc.CustomPartyBaseSpeed - EscortDeliveryTag) < SpeedEpsilon;
            }
            catch { return false; }
        }

        /// <summary>取某座荣军院当前的送兵队（没有返回 null）</summary>
        public static MobileParty FindDeliveryParty(Settlement hall)
        {
            if (hall == null) return null;
            try
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (!HasDeliveryMark(mp)) continue;
                    try { if (mp.HomeSettlement == hall) return mp; } catch { }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("送兵队查找异常", ex); }
            return null;
        }

        /// <summary>队伍上限登记入口（供 `MeritPartySizeLimitModel` 调；**返回 0 = 不是我**）</summary>
        public static int GetDeliveryPartySizeLimit(MobileParty mp)
        {
            return HasDeliveryMark(mp) ? DeliveryPartySizeLimit : 0;
        }

        public static bool HasActiveDelivery(Settlement hall) { return FindDeliveryParty(hall) != null; }

        /// <summary>面板显示用的一句话状态</summary>
        public static string GetStateText(Settlement hall)
        {
            MobileParty p = FindDeliveryParty(hall);
            if (p == null) return "（没有在途送兵队）";
            try
            {
                int n = p.MemberRoster != null ? p.MemberRoster.TotalManCount : 0;
                if (p.DefaultBehavior == AiBehavior.GoToSettlement) return string.Format("送兵中（{0} 人，前往荣军院）", n);
                return string.Format("待装兵（{0} 人）", n);
            }
            catch { return "在途"; }
        }

        // ══════════════════════════════ 发起 ══════════════════════════════

        /// <summary>
        /// 发起一次送兵：建临时队（在玩家脚下）并把队交给调用方去开原生界面。
        /// ⚠️ 本方法**不开界面** —— 开界面由调用方（面板 VM）在**关掉自己的面板之后**做，
        ///   否则会有"面板层 + 原生界面"叠层收尾的坑。
        /// </summary>
        public static bool RequestDelivery(Settlement hall, bool toEscort, out MobileParty party, out string reason)
        {
            party = null;
            reason = null;
            try
            {
                if (hall == null || hall.Village == null) { reason = "这里不是荣军院。"; return false; }
                if (!MeritHallManager.IsMeritHall(hall)) { reason = "这座村庄已经不是荣军院了。"; return false; }
                if (MobileParty.MainParty == null) { reason = "找不到你的部队。"; return false; }

                // 每座领地同时只允许一支送兵队（与押送车队同一条闸门）
                if (HasActiveDelivery(hall))
                {
                    reason = "这座荣军院已经有一支送兵队在路上了。";
                    return false;
                }

                if (hall.OwnerClan == null || hall.OwnerClan.Leader == null)
                {
                    reason = "这座村庄还没有归属，立不起送兵队。";
                    return false;
                }

                Vec2 spawn = MobileParty.MainParty.Position.ToVec2();
                CampaignVec2 spawnPos = MobileParty.MainParty.Position;
                float tag = toEscort ? EscortDeliveryTag : GarrisonDeliveryTag;

                party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    spawnPos,
                    0f,
                    hall,
                    new TextObject(DeliveryDisplayName),
                    Clan.PlayerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    Hero.MainHero,
                    "",
                    "",
                    tag);

                if (party == null)
                {
                    reason = "建立送兵队失败（详见日志）。";
                    MeritModSubModule.LogError("送兵队创建返回 null",
                        new InvalidOperationException("CreateCustomPartyWithTroopRoster returned null"));
                    return false;
                }

                // 不许它自己乱跑（等玩家装完兵我们才下移动指令）
                try { party.Ai.DisableAi(); } catch { }
                try { party.Aggressiveness = 0f; } catch { }

                // ⭐ ：家徽设为**玩家家族旗**。
                //   ⚠️ 不设的话 `MobileParty.Banner` 会落到 `MapFaction.Banner`，玩家入国后就是**王国旗**
                //     （`CustomPartyComponent.GetDefaultComponentBanner()` 硬返回 null，见 `MeritPartySelfProtection`）。
                MeritPartySelfProtection.ApplyClanBanner(party);

                _firstSeen[party.StringId] = CampaignTime.Now;

                MeritModSubModule.LogInfo(string.Format(
                    "[送兵] {0} 已建立送兵队（送去 {1}），队 id={2}，位置=({3:0.0},{4:0.0})",
                    hall.StringId, toEscort ? "护民队" : "驻军", party.StringId, spawn.x, spawn.y));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("发起送兵异常", ex);
                try { if (party != null && party.IsActive) DestroyPartyAction.Apply(null, party); } catch { }
                party = null;
                reason = "发起送兵失败（详见日志）。";
                return false;
            }
        }

        // ══════════════════════════════ 状态机 ══════════════════════════════

        /// <summary>
        /// 每帧驱动（由 `MeritModSubModule.OnApplicationTick` 调）。内部节流，不每帧干活。
        /// 只认 Campaign，场景内外都跑。
        /// </summary>
        public static void Tick(float dt)
        {
            try
            {
                _sinceLastTick += dt;
                if (_sinceLastTick < TickInterval) return;
                _sinceLastTick = 0f;

                if (Campaign.Current == null || MobileParty.MainParty == null) return;
                if (MeritHallManager.Halls == null || MeritHallManager.Halls.Count == 0) return;

                // 原生部队界面开着 ⇒ 玩家正在装兵，绝不插手
                bool screenOpen = IsPartyScreenOpen();

                for (int i = 0; i < MeritHallManager.Halls.Count; i++)
                {
                    MeritHallRecord rec = MeritHallManager.Halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                    Settlement hall = null;
                    try { hall = Settlement.Find(rec.SettlementId); } catch { }
                    if (hall == null) continue;

                    MobileParty party = FindDeliveryParty(hall);
                    if (party == null) continue;

                    if (!party.IsActive)
                    {
                        _firstSeen.Remove(party.StringId);
                        MeritModSubModule.LogWarn(string.Format(
                            "[送兵] {0} 的送兵队已不存在（多半在途中被击溃 ⇒ 那些兵已损失）", hall.StringId));
                        continue;
                    }

                    if (!_firstSeen.ContainsKey(party.StringId))
                        _firstSeen[party.StringId] = CampaignTime.Now;

                    // 已在路上 ⇒ 只看到没到；同时每 5 秒留一条心跳（含 AI/目标/当前聚落/距离），
                    // 供「队伍卡住不动」这类问题直接定位，不必再靠猜。
                    if (SafeBehavior(party) == AiBehavior.GoToSettlement)
                    {
                        LogHeartbeat(hall, party);

                        // ⚠️ 看门狗：原生 AI 会把目标换掉（实测换成过 town_A2）⇒ 只要目标不是本院就重新下令。
                        //   顺带处理"已经停在别的聚落里"（请出聚落 + 重新下令）。
                        string tgt = TargetId(party);
                        bool wrongTarget = !string.Equals(tgt, hall.StringId, StringComparison.Ordinal);
                        bool wrongSettlement = false;
                        try { wrongSettlement = party.CurrentSettlement != null && party.CurrentSettlement != hall; } catch { }

                        if (wrongTarget || wrongSettlement)
                        {
                            if (_lastLoggedTarget.TryGetValue(party.StringId, out string prev) && prev == tgt && !wrongSettlement)
                            {
                                // 同一错误目标、且不在聚落里 ⇒ 静默重下令（不刷屏）
                            }
                            else
                            {
                                MeritModSubModule.LogWarn(string.Format(
                                    "[送兵] {0} 送兵队目标异常：目标={1}（应为 {2}），在聚落中={3} ⇒ 重新下令",
                                    hall.StringId, tgt, hall.StringId, wrongSettlement));
                            }
                            _lastLoggedTarget[party.StringId] = tgt;
                            IssueMoveOrder(hall, party, "纠正目标");
                            continue;
                        }

                        if (HasArrived(party, hall)) FinishDelivery(hall, party);
                        continue;
                    }

                    // 还没出发：玩家正在装兵 ⇒ 等
                    if (screenOpen) continue;

                    int count = SafeCount(party);
                    if (count > 0)
                    {
                        Depart(hall, party, count);
                        continue;
                    }

                    // 空车 + 界面已关 + 过了宽限期 ⇒ 视为放弃
                    CampaignTime seen;
                    if (_firstSeen.TryGetValue(party.StringId, out seen))
                    {
                        float hours = (float)(CampaignTime.Now - seen).ToHours;
                        if (hours >= EmptyGraceHours)
                        {
                            DestroyDelivery(party, "空车取消");
                            _firstSeen.Remove(party.StringId);
                            InformationManager.DisplayMessage(new InformationMessage(
                                "送兵队没有装到士兵，已取消。"));
                            MeritModSubModule.LogInfo(string.Format(
                                "[送兵] {0} 送兵队空车且界面已关 ⇒ 按取消处理并解散", hall.StringId));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("送兵状态机异常", ex);
            }
        }

        private static bool IsPartyScreenOpen()
        {
            try { return PartyScreenHelper.GetActivePartyState() != null; }
            catch { return false; }
        }

        private static AiBehavior SafeBehavior(MobileParty p)
        {
            try { return p.DefaultBehavior; } catch { return AiBehavior.None; }
        }

        /// <summary>
        /// 送兵队心跳（每队每 5 秒一行）：把"队伍卡住"需要的判据一次打全 ——
        /// 默认行为 / 短期行为 / 目标聚落 / 当前聚落 / 位置 / 离村门距离 / 人数 / AI 是否被禁 / 是否在海上。
        /// </summary>
        private static readonly Dictionary<string, float> _heartbeatElapsed = new Dictionary<string, float>();

        private static void LogHeartbeat(Settlement hall, MobileParty party, float dt = 1f)
        {
            try
            {
                float acc;
                _heartbeatElapsed.TryGetValue(party.StringId, out acc);
                acc += dt;
                if (acc < 5f) { _heartbeatElapsed[party.StringId] = acc; return; }
                _heartbeatElapsed[party.StringId] = 0f;

                string target = "-", current = "-";
                try { target = party.TargetSettlement != null ? party.TargetSettlement.StringId : "-"; } catch { }
                try { current = party.CurrentSettlement != null ? party.CurrentSettlement.StringId : "-"; } catch { }

                float dist = -1f, speed = -1f;
                bool atSea = false, aiDisabled = false;
                try { dist = party.Position.Distance(hall.GatePosition); } catch { }
                try { speed = party.Speed; } catch { }
                try { atSea = party.IsCurrentlyAtSea; } catch { }
                try { aiDisabled = party.Ai != null && party.Ai.IsDisabled; } catch { }

                MeritModSubModule.LogInfo(string.Format(
                    "[送兵] 心跳 {0} 队={1}：Default={2}，ShortTerm={3}，目标聚落={4}，当前聚落={5}，离村门={6:0.0}，人数={7}，速度={8:0.0}，AI禁用={9}，在海上={10}",
                    hall.StringId, party.StringId, SafeBehavior(party), SafeShortTerm(party),
                    target, current, dist, SafeCount(party), speed, aiDisabled, atSea));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("送兵心跳异常", ex);
            }
        }

        private static AiBehavior SafeShortTerm(MobileParty p)
        {
            try { return p.ShortTermBehavior; } catch { return AiBehavior.None; }
        }

        private static int SafeCount(MobileParty p)
        {
            try { return p.MemberRoster != null ? p.MemberRoster.TotalManCount : 0; } catch { return 0; }
        }

        private static bool HasArrived(MobileParty party, Settlement hall)
        {
            try
            {
                if (party.CurrentSettlement == hall) return true;
                // ⚠️  实测补：维护者报「送兵队进了附近城堡就不动了」—— 荣军院村往往紧挨它所属的
                //   城堡/城镇，队伍可能停进**绑定聚落**而不是村本体 ⇒ 只认 `CurrentSettlement == hall`
                //   会永远判不到达。这里把「村本人 / 它的绑定城堡或城镇 / 离村门够近」都算到位。
                try
                {
                    Settlement bound = hall.Village != null ? hall.Village.Bound : null;
                    if (bound != null && party.CurrentSettlement == bound) return true;
                }
                catch { }
                return party.Position.Distance(hall.GatePosition) <= ArriveRadius;
            }
            catch { return false; }
        }

        /// <summary>
        /// 给送兵队下「去荣军院村」的指令（**唯一出口**）。
        ///
        /// ⚠️⚠️  日志实证：维护者报「出来的队伍跑到最近的定居点就不动了」，
        ///   心跳显示 `目标聚落=town_A2、当前聚落=town_A2、离村门=348.9` ——
        ///   **我们下的目标 `castle_village_EW2_2` 被原生 AI 改成了别处的城镇**，队伍进那座城就停住。
        ///   两道修正：
        ///     ① `Ai.SetDoNotMakeNewDecisions(true)` —— 禁掉它自行决策，保住我们的目标
        ///        （原版 `SnareTheWealthyIssueBehavior.cs:698` 护送玩家时就是这么做的）；
        ///     ② 若已经停进了**别的**聚落，先 `LeaveSettlementAction` 请出来再重新下令
        ///        （人在城里时只下移动指令是出不来的，这是项目在侍从 AI 上踩过的同款坑）。
        /// </summary>
        private static void IssueMoveOrder(Settlement hall, MobileParty party, string why)
        {
            try
            {
                try
                {
                    if (party.CurrentSettlement != null && party.CurrentSettlement != hall)
                    {
                        LeaveSettlementAction.ApplyForParty(party);
                        MeritModSubModule.LogInfo(string.Format(
                            "[送兵] {0} 送兵队停在 {1}（非目标聚落）⇒ 已请出聚落（{2}）",
                            hall.StringId, party.CurrentSettlement.StringId, why));
                    }
                }
                catch (Exception ex) { MeritModSubModule.LogError("送兵队请出聚落失败", ex); }

                party.SetMoveGoToSettlement(hall, MobileParty.NavigationType.All, isTargetingThePort: false);
                try { party.Ai.SetDoNotMakeNewDecisions(true); } catch { }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("送兵队下移动指令失败（" + why + "）", ex);
            }
        }

        /// <summary>队伍当前的目标聚落 id（取不到给 "-"）</summary>
        private static string TargetId(MobileParty p)
        {
            try { return p.TargetSettlement != null ? p.TargetSettlement.StringId : "-"; } catch { return "-"; }
        }

        /// <summary>玩家装完兵 ⇒ 放行 AI 并下令开往荣军院</summary>
        private static void Depart(Settlement hall, MobileParty party, int count)
        {
            try
            {
                try { party.Ai.EnableAi(); } catch { }
                IssueMoveOrder(hall, party, "出发");
                MeritModSubModule.LogInfo(string.Format(
                    "[送兵] {0} 送兵队已出发：{1} 人，送往 {2}",
                    hall.StringId, count, IsEscortTarget(party) ? "护民队" : "驻军"));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "送兵队已出发：{0} 名士兵正前往「{1}」。",
                    count, hall.Name != null ? hall.Name.ToString() : hall.StringId)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("送兵队出发指令失败（下一帧重试）", ex);
            }
        }

        /// <summary>到村：兵并入目标部队（先加后扣）⇒ 解散临时队</summary>
        private static void FinishDelivery(Settlement hall, MobileParty party)
        {
            bool toEscort = IsEscortTarget(party);

            // 目标部队：不在就建（建不出 ⇒ 保留送兵队，等下次；绝不擅自把兵弄没）
            MobileParty target = null;
            try
            {
                target = toEscort ? MeritHallEscortService.GetEscort(hall) : MeritHallGarrisonService.GetGarrison(hall);
                if (target == null || !target.IsActive)
                {
                    target = toEscort ? MeritHallEscortService.EnsureEscort(hall) : MeritHallGarrisonService.EnsureGarrison(hall);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("送兵交付：取目标部队失败", ex); }

            if (target == null || !target.IsActive)
            {
                MeritModSubModule.LogWarn(string.Format(
                    "[送兵] {0} 送兵队已到村但目标部队（{1}）建不出来 ⇒ 人先留在送兵队里，暂不拆队（下次再试）",
                    hall.StringId, toEscort ? "护民队" : "驻军"));
                return;
            }

            // 交付前先问**目标还剩多少位置**（上限唯一出口 `GetMeritPartyCap`）。
            //    ⛔ 别直接全搬 —— 送兵队上限 200，一旦无脑卸进 100 人上限的驻军，
            //    「按院等级给上限」这条约束就形同虚设（这是上限的第 4 条绕过路径）。
            //    ⚠️ 满了 / 只装得下一部分时：**兵留在送兵队、队伍不拆**（绝不为了让队伍消失而丢兵）。
            int moved = 0;
            int room = int.MaxValue;
            int cap = 0;
            try
            {
                cap = MeritPartySizeLimitModel.GetMeritPartyCap(target);
                if (cap > 0)
                {
                    int have = target.MemberRoster != null ? target.MemberRoster.TotalManCount : 0;
                    room = cap - have;
                }
            }
            catch { }

            if (room <= 0)
            {
                MeritModSubModule.LogInfo(string.Format(
                    "[送兵] {0} 目标{1}已满（上限 {2}）⇒ 不卸兵、不拆队，人先留在送兵队",
                    hall.StringId, toEscort ? "护民队" : "驻军", cap));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "「{0}」的{1}已经满了（上限 {2} 人），送兵队暂不卸兵。",
                    hall.Name != null ? hall.Name.ToString() : hall.StringId,
                    toEscort ? "护民队" : "驻军", cap)));
                return;
            }

            moved = MoveTroops(party, target, room);
            int left = 0;
            try { left = party.MemberRoster != null ? party.MemberRoster.TotalManCount : 0; } catch { }

            if (left > 0)
            {
                // 只装得下一部分 ⇒ 队伍保留，剩下的兵跟着它等下一轮
                MeritModSubModule.LogInfo(string.Format(
                    "[送兵] {0} {1}只装得下 {2} 人（上限 {3}）⇒ 已并入 {2} 人，剩余 {4} 人留在送兵队",
                    hall.StringId, toEscort ? "护民队" : "驻军", moved, cap, left));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "「{0}」的{1}只装得下 {2} 名士兵，其余 {3} 人仍在送兵队里。",
                    hall.Name != null ? hall.Name.ToString() : hall.StringId,
                    toEscort ? "护民队" : "驻军", moved, left)));
                return;
            }

            DestroyDelivery(party, "交付完成");
            _firstSeen.Remove(party.StringId);

            MeritModSubModule.LogInfo(string.Format("[送兵] {0} 送兵队已交付：{1} 人并入{2}",
                hall.StringId, moved, toEscort ? "护民队" : "驻军"));
            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                "送兵队已抵达「{0}」：{1} 名士兵已编入{2}。",
                hall.Name != null ? hall.Name.ToString() : hall.StringId,
                moved, toEscort ? "护民队" : "驻军")));
        }

        /// <summary>
        /// 车队里的兵搬进目标（**先加后扣**，与项目跨队搬兵纪律一致）。
        /// `maxCount` = 目标还能装多少，由调用方按上限算好；超出的部分**留在送兵队**（不丢、不硬塞），
        /// 上限才对送兵路径真的生效。
        /// </summary>
        private static int MoveTroops(MobileParty src, MobileParty dst, int maxCount)
        {
            int moved = 0;
            TroopRoster s, d;
            try { s = src.MemberRoster; d = dst.MemberRoster; } catch { return 0; }
            if (s == null || d == null) return 0;

            var snap = new List<KeyValuePair<CharacterObject, int>>();
            try
            {
                for (int i = 0; i < s.Count; i++)
                {
                    var el = s.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    snap.Add(new KeyValuePair<CharacterObject, int>(el.Character, el.Number));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("送兵交付：读送兵队失败", ex); return 0; }

            for (int i = 0; i < snap.Count; i++)
            {
                if (moved >= maxCount) break;              // 目标装满了，剩下的留在送兵队
                CharacterObject c = snap[i].Key;
                int n = snap[i].Value;
                if (n > maxCount - moved) n = maxCount - moved;
                if (n <= 0) break;
                try
                {
                    d.AddToCounts(c, n);       // 先加
                    s.AddToCounts(c, -n);      // 后扣
                    moved += n;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format("送兵交付失败：{0} x{1}", c != null ? c.StringId : "?", n), ex);
                }
            }
            return moved;
        }

        private static void DestroyDelivery(MobileParty party, string why)
        {
            try
            {
                if (party == null) return;
                DestroyPartyAction.Apply(null, party);
                // ⚠️ 事后回读验证（与 RemoveEscort / 押送车队同一条纪律）
                if (party.IsActive)
                    MeritModSubModule.LogWarn(string.Format("[送兵] 送兵队 {0} 销毁后仍 IsActive=true（{1}）", party.StringId, why));
                else
                    MeritDebug.Log(Tag, string.Format("[送兵] 送兵队 {0} 已解散（{1}）", party.StringId, why));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("送兵队解散失败（" + why + "）", ex);
            }
        }
    }
}
