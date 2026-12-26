using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Helpers;

namespace MeritMod.Core
{
    // ========================================================================
    // 部队界面初始化补丁：记录场景模式 + 初始快照
    // ========================================================================

    /// <summary>
    /// 补丁 PartyScreenLogic.Initialize
    /// 面板打开时记录场景模式（Normal/Loot/PrisonerManage等）和双方初始兵种快照。
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenLogic), "Initialize")]
    public static class PartyScreenInitPatch
    {
        static void Postfix(PartyScreenLogic __instance, PartyScreenLogicInitializationData initializationData)
        {
            try { PartyScreenSession.OnScreenOpened(__instance, initializationData); }
            catch (Exception ex) { MeritModSubModule.LogError("PartyScreenInitPatch.Postfix异常", ex); }
        }
    }

    // ========================================================================
    // 部队管理面板对账补丁
    // 玩家在面板中操作（转移/升级/丢弃/招募）后点击"完成"才真正生效
    // 补丁PartyScreenHelper.ClosePartyPresentation（静态入口，最可靠）
    // ========================================================================

    /// <summary>
    /// 补丁PartyScreenHelper.ClosePartyPresentation
    /// 这是VM点击完成/取消时的唯一入口，在DoneLogic之后、OnPartyScreenClosed之后执行
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenHelper), "ClosePartyPresentation")]
    public static class PartyScreenClosePatch
    {
        // Prefix捕获PartyScreenLogic引用（Postfix时可能已被置null）
        static PartyScreenLogic _capturedLogic;

        static void Prefix()
        {
            _capturedLogic = null;
            try
            {
                var activeState = Game.Current?.GameStateManager?.ActiveState;
                while (activeState != null)
                {
                    if (activeState is PartyState ps && ps.PartyScreenLogic != null)
                    {
                        _capturedLogic = ps.PartyScreenLogic;
                        break;
                    }
                    activeState = activeState.Predecessor;
                }
                MeritModSubModule.LogInfo(string.Format(
                    "ClosePartyPresentation Prefix: capturedLogic={0}",
                    _capturedLogic != null ? "yes" : "no"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenClosePatch.Prefix异常", ex);
            }
        }

        static void Postfix(bool isForced, bool fromCancel)
        {
            try
            {
                MeritModSubModule.LogInfo(string.Format(
                    "ClosePartyPresentation Postfix: isForced={0}, fromCancel={1}, capturedLogic={2}",
                    isForced, fromCancel, _capturedLogic != null ? "yes" : "no"));

                SessionSnapshot snap = PartyScreenSession.OnScreenClosed(fromCancel);

                if (fromCancel || snap == null)
                {
                    MeritDataManager.ClearPromotionConsume(); // 取消不对账，丢弃未消费的晋升腾位冲抵
                    PartyScreenSnapshotPatch.IsApplying = false;
                    SoldierChangeTracker.OnPartyScreenClosed(true);
                    PartyScreenSession.Reset();
                    return;
                }

                if (_capturedLogic != null)
                {
                    PartyScreenSnapshotPatch.ProcessReconciliation(_capturedLogic, snap);
                }

                // 面板路径不再做全地图有序收敛（那只在读档/每日保底用），精确转移已在上面完成
                SoldierChangeTracker.OnPartyScreenClosed(false);
                MeritDebug.DumpState("部队面板关闭后");

                if (SoldierChangeTracker.RecruitmentSettlementName != null)
                {
                    MeritDebug.Log("招募弹窗", "ClosePartyPresentation: 对账完成，清除定居点缓存");
                    SoldierChangeTracker.ClearRecruitmentSettlement();
                }

                PartyScreenSession.Reset();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenClosePatch.Postfix异常", ex);
                PartyScreenSession.Reset();
            }
            finally
            {
                PartyScreenSnapshotPatch.IsApplying = false;
                _capturedLogic = null;
                LootPrisonersPatch.EndPanel();
            }
        }

        /// <summary>
        /// 外部强制关闭部队界面（反射调用非公开的 PartyScreenHelper.ClosePartyPresentation）
        /// 用于晋升后自动完成对账，等价于玩家点完成按钮
        /// </summary>
        public static void ForceClosePartyPresentation(bool isForced, bool fromCancel)
        {
            try
            {
                var m = typeof(PartyScreenHelper).GetMethod("ClosePartyPresentation",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (m != null)
                {
                    m.Invoke(null, new object[] { isForced, fromCancel });
                    MeritDebug.Log("晋升", "ForceClosePartyPresentation 反射调用成功");
                }
                else
                {
                    MeritDebug.Log("晋升", "ForceClosePartyPresentation: 未找到ClosePartyPresentation方法");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ForceClosePartyPresentation异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁PartyScreenLogic.DoneLogic
    /// Prefix设置IsApplying=true，在所有Campaign事件触发前抑制重复处理
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenLogic), "DoneLogic")]
    public static class PartyScreenDonePatch
    {
        static void Prefix(PartyScreenLogic __instance, bool isForced)
        {
            MeritModSubModule.LogInfo(string.Format("DoneLogic Prefix: isForced={0}", isForced));
            PartyScreenSnapshotPatch.IsApplying = true;
            // 关键：在DoneLogic清空history之前，把升级/俘虏征召历史完整快照到会话
            PartyScreenSession.CaptureDoneHistories(__instance.CurrentData);
        }

        static void Postfix(PartyScreenLogic __instance, bool isForced)
        {
            try
            {
                MeritDebug.Log("完成按钮", string.Format("DoneLogic Postfix: isForced={0}, 等待ClosePartyPresentation统一对账", isForced));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenDonePatch.Postfix异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁PartyScreenLogic.OnPartyScreenClosed
    /// 面板关闭时（fromCancel=false表示点击完成），执行全量对账
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenLogic), "OnPartyScreenClosed")]
    public static class PartyScreenSnapshotPatch
    {
        /// <summary>面板正在应用变更（DoneLogic执行期间），用于抑制其他事件重复处理</summary>
        public static bool IsApplying { get; set; }

        static void Postfix(PartyScreenLogic __instance, bool fromCancel)
        {
            // 注意：不在此处执行对账，统一由ClosePartyPresentation Postfix执行
            // 此处仅负责重置IsApplying标志（OnPartyScreenClosed在ClosePartyPresentation之前触发）
            try
            {
                MeritModSubModule.LogInfo(string.Format(
                    "OnPartyScreenClosed: fromCancel={0}, leftParty={1}, rightParty={2}",
                    fromCancel,
                    __instance.LeftOwnerParty != null ? __instance.LeftOwnerParty.Name.ToString() : "null",
                    __instance.RightOwnerParty != null ? __instance.RightOwnerParty.Name.ToString() : "null"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("PartyScreenSnapshotPatch.Postfix异常", ex);
            }
            finally
            {
                IsApplying = false;
            }
        }

        /// <summary>
        /// 全量对账核心逻辑
        /// </summary>
        public static void ProcessReconciliation(PartyScreenLogic logic, SessionSnapshot snap = null)
        {
            // 使用公开属性CurrentData（_initialData可能为null）
            PartyScreenData currentData = logic.CurrentData;
            if (currentData == null)
            {
                MeritModSubModule.LogInfo("ProcessReconciliation: CurrentData为null，跳过");
                return;
            }

            // 关键：与在外的家族带队部队交换时，logic.LeftOwnerParty/RightOwnerParty 在拖动过程中会频繁短暂为null。
            // CurrentData(PartyScreenData)在面板打开时就固化了双方Party（InitializeCopyFrom），全程稳定，优先采用；
            // 只有Owner和CurrentData都拿不到（如招募志愿者面板左侧确为玩家自己）时，才回退玩家主力。
            // 旧实现left盲目回退MainParty，会把“玩家↔侍从”误判成“玩家↔玩家”，导致档案不随士兵转移。
            PartyBase leftParty = logic.LeftOwnerParty ?? currentData.LeftParty;
            PartyBase rightParty = logic.RightOwnerParty ?? currentData.RightParty;

            if (leftParty == null && MobileParty.MainParty != null)
            {
                leftParty = MobileParty.MainParty.Party;
                MeritModSubModule.LogInfo("ProcessReconciliation: LeftOwnerParty与CurrentData.LeftParty均为null，回退到MainParty");
            }

            // 详细调试信息
            var settlement = MobileParty.MainParty?.CurrentSettlement;
            MeritModSubModule.LogInfo(string.Format(
                "ProcessReconciliation: leftParty={0}, rightParty={1}, 当前定居点={2}, LeftMemberRoster={3}, RightMemberRoster={4}",
                leftParty != null ? leftParty.Name.ToString() : "null",
                rightParty != null ? rightParty.Name.ToString() : "null",
                settlement != null ? settlement.Name.ToString() : "null(野外)",
                currentData.LeftMemberRoster != null ? currentData.LeftMemberRoster.TotalManCount + "人" : "null",
                currentData.RightMemberRoster != null ? currentData.RightMemberRoster.TotalManCount + "人" : "null"));

            if (leftParty == null)
            {
                MeritModSubModule.LogInfo("ProcessReconciliation: leftParty仍为null，跳过");
                return;
            }

            // 升级/俘虏征召历史：用DoneLogic Prefix提前捕获的副本（走到这里时原生history已被清空）
            var upgrades = PartyScreenSession.DoneUpgrades
                ?? new List<Tuple<CharacterObject, CharacterObject, int>>();
            var prisonerRecruits = PartyScreenSession.DonePrisonerRecruits
                ?? new List<Tuple<CharacterObject, int>>();

            MeritModSubModule.LogInfo(string.Format(
                "ProcessReconciliation: 升级{0}笔，俘虏征召{1}笔",
                upgrades.Count, prisonerRecruits.Count));

            // 打印左侧实际兵种数量
            var leftDict = MeritDataManager.BuildRosterCountDict(leftParty.MemberRoster);
            foreach (var kvp in leftDict)
            {
                MeritModSubModule.LogInfo(string.Format("  左侧实际: {0} x{1}", kvp.Key, kvp.Value));
            }

            // 【精确转移】右=玩家/左=交互方，按初始快照vs最终roster净变化定向转移档案
            MeritDataManager.ApplyPartyScreenPreciseTransfer(currentData, snap, upgrades, prisonerRecruits);
        }
    }

    // ========================================================================
    // 战后自动升级补丁
    // PartyUpgraderCampaignBehavior.UpgradeTroop处理战斗后弹窗升级
    // （不经过PartyScreenLogic，需要单独补丁）
    // ========================================================================

    [HarmonyPatch(typeof(PartyUpgraderCampaignBehavior), "UpgradeTroop")]
    public static class AutoUpgradePatch
    {
        // P0升级屏蔽窗：UpgradeTroop内部会把新兵种Add进memberRoster（触发AddElement补丁），
        // 用深度计数标记“正在升级”，此期间HandleMemberAdded一律跳过，升级档案只走OnTroopsUpgraded正规链路，
        // 绝不在战后Loot拯救窗口里被误标成“从敌将手中拯救”而新建错误档案。
        private static int _upgradeDepth;
        public static bool IsUpgradeInProgress => _upgradeDepth > 0;

        static void Prefix()
        {
            _upgradeDepth++;
        }

        // TroopUpgradeArgs是private嵌套类，用object接收再反射访问
        static void Postfix(PartyBase party, int rosterIndex, object upgradeArgs)
        {
            // 无论后续走哪个return都必须先递减，保证Prefix/Postfix严格配对
            _upgradeDepth--;
            try
            {
                // 面板应用期间不重复处理
                if (PartyScreenSnapshotPatch.IsApplying) return;
                if (party == null || upgradeArgs == null) return;

                // 统一解析部队归属：玩家主力/玩家家族带队/玩家封地驻军才处理；敌国/匪徒/商队返回null忽略。
                // 原生UpgradeReadyTroops只对非主力自动升级，这里覆盖家族带队与驻军，使其老兵档案跟随升级。
                string loc = MeritDataManager.ResolvePartyLocationId(party);
                if (string.IsNullOrEmpty(loc)) return;

                // 通过反射获取upgradeArgs中的兵种信息
                var traverse = Traverse.Create(upgradeArgs);
                CharacterObject fromTroop = traverse.Field("Target").GetValue<CharacterObject>();
                CharacterObject toTroop = traverse.Field("UpgradeTarget").GetValue<CharacterObject>();
                int count = traverse.Field("PossibleUpgradeCount").GetValue<int>();

                if (fromTroop == null || toTroop == null || count <= 0) return;

                MeritDataManager.OnTroopsUpgraded(fromTroop, toTroop, count, loc);

                MeritModSubModule.LogInfo(string.Format(
                    "部队升级：{0} -> {1} x{2} @ {3}", fromTroop.Name, toTroop.Name, count, loc));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("AutoUpgradePatch.Postfix异常", ex);
            }
        }
    }

    // ========================================================================
    // 解救俘虏补丁
    // ========================================================================

    /// <summary>
    /// 补丁MapEvent.LootDefeatedPartyPrisoners
    /// 战后分发俘虏时记录敌将名，配合AddMemberPatch识别解救士兵
    /// </summary>
    [HarmonyPatch(typeof(MapEvent), "LootDefeatedPartyPrisoners")]
    public static class LootPrisonersPatch
    {
        public static string CurrentRescuerEnemyName { get; private set; }

        /// <summary>P1拯救白名单：本场所有战败方俘虏中的非英雄兵种StringId（真正可被解救/缴获的兵）。
        /// 战后升级产出的高阶兵种不在其中，从第二道维度排除“升级被误判为拯救”。</summary>
        public static HashSet<string> RescuableTroopIds { get; private set; }

        static void Prefix(MapEvent __instance,
            MBReadOnlyList<MapEventParty> winnerParties,
            MBReadOnlyList<MapEventParty> defeatedParties)
        {
            CurrentRescuerEnemyName = null;
            RescuableTroopIds = new HashSet<string>();
            try
            {
                if (!__instance.IsPlayerMapEvent) return;

                // P1：收集战败方全部俘虏中的非英雄兵种，构成拯救白名单（不复制概率归属，候选从宽，交由Add时精确匹配）
                foreach (var dp in defeatedParties)
                {
                    if (dp?.Party?.PrisonRoster == null) continue;
                    foreach (var pe in dp.Party.PrisonRoster.GetTroopRoster())
                    {
                        if (pe.Character != null && !pe.Character.IsHero && !string.IsNullOrEmpty(pe.Character.StringId))
                            RescuableTroopIds.Add(pe.Character.StringId);
                    }
                }

                foreach (var party in defeatedParties)
                {
                    if (party == null) continue;
                    PartyBase partyBase = party.Party;
                    if (partyBase == null) continue;
                    Hero leader = partyBase.LeaderHero;
                    if (leader == null && partyBase.MobileParty != null)
                        leader = partyBase.MobileParty.LeaderHero;
                    if (leader != null)
                    {
                        CurrentRescuerEnemyName = leader.Name.ToString();
                        MeritDebug.Log("解救俘虏", string.Format("捕获敌将名: {0}, 拯救白名单兵种{1}种",
                            CurrentRescuerEnemyName, RescuableTroopIds.Count));
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("LootPrisonersPatch.Prefix异常", ex);
            }
        }

        static void Postfix()
        {
            // 不在此清空：此刻拯救兵才刚进入临时战利品堆，玩家还没拖入队，
            // 清空会导致精确拯救分支拿不到敌将名。缓存延长到本次面板关闭(EndPanel)；
            // Prefix每场战斗开始都会重置，不会跨战斗串数据。
        }

        /// <summary>本次部队/Loot面板彻底关闭后清理拯救上下文</summary>
        public static void EndPanel()
        {
            CurrentRescuerEnemyName = null;
            RescuableTroopIds = null;
        }
    }

    /// <summary>
    /// 补丁PartyBase.AddElementToMemberRoster 和 AddMember
    /// 捕获所有加入玩家部队的士兵（解救/村庄招募/其他）
    /// </summary>
    [HarmonyPatch(typeof(PartyBase), "AddElementToMemberRoster")]
    public static class AddElementToMemberRosterPatch
    {
        /// <summary>酒馆招募进行中标志，防止重复处理</summary>
        public static bool IsMercenaryRecruiting { get; set; }

        static void Postfix(PartyBase __instance, CharacterObject element, int numberToAdd)
        {
            HandleMemberAdded(__instance, element, numberToAdd, "AddElementToMemberRoster");
        }

        /// <summary>共享处理逻辑</summary>
        public static void HandleMemberAdded(PartyBase party, CharacterObject element, int numberToAdd, string source)
        {
            try
            {
                if (element == null || !MeritDataManager.IsTrackableTroop(element) || numberToAdd <= 0) return;
                if (MobileParty.MainParty == null || party != MobileParty.MainParty.Party) return;

                // 面板打开期间（含点击升级/俘虏征召/拖动的瞬间）一律冻结实时建档，
                // 点完成由精确转移统一处理；点取消因档案从未改动而天然无副作用
                if (PartyScreenSnapshotPatch.IsApplying || PartyScreenSession.IsOpen) return;
                // 酒馆招募由MercenaryRecruitPatch处理
                if (IsMercenaryRecruiting) return;
                // P0：战后弹窗升级内部的Add一律跳过，升级档案走OnTroopsUpgraded，禁止误判为拯救/招募
                if (AutoUpgradePatch.IsUpgradeInProgress) return;

                int day = MeritDataManager.GetCurrentDay();

                // 解救俘虏：有敌将名缓存，且该兵种必须在P1拯救白名单（本场敌方俘虏兵种）内，双条件齐备才算拯救
                bool inRescueWhitelist = LootPrisonersPatch.RescuableTroopIds != null
                    && LootPrisonersPatch.RescuableTroopIds.Contains(element.StringId);
                if (LootPrisonersPatch.CurrentRescuerEnemyName != null && inRescueWhitelist)
                {
                    //  维护者定：来源文本**不带时间**（时间另有 EnlistDay 字段）
                    string origin = string.Format("从{0}手中拯救", LootPrisonersPatch.CurrentRescuerEnemyName);
                    MeritDataManager.AddTroops(element.StringId, numberToAdd,
                        MeritDataManager.PlayerPartyLocation, origin, day);
                    MeritDebug.Log("解救士兵", string.Format("{0} x{1} 来源「{2}」 via {3}",
                        element.StringId, numberToAdd, origin, source));
                    return;
                }

                // 普通招募：玩家在定居点中
                var settlement = MobileParty.MainParty.CurrentSettlement;
                if (settlement != null)
                {
                    string origin = string.Format("在{0}招募",
                        settlement.Name?.ToString() ?? settlement.StringId);
                    MeritDataManager.AddTroops(element.StringId, numberToAdd,
                        MeritDataManager.PlayerPartyLocation, origin, day, settlement.StringId);
                    MeritDebug.Log("定居点招募", string.Format("{0} x{1} 来源「{2}」(入队天{3}) via {4}",
                        element.StringId, numberToAdd, origin, day, source));
                }
                else
                {
                    MeritDebug.Log("AddMember", string.Format(
                        "{0} x{1} 玩家不在定居点，跳过（待对账兜底）via {2}", element.StringId, numberToAdd, source));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HandleMemberAdded异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁PartyBase.AddMember（部分招募路径走此方法而非AddElementToMemberRoster）
    /// </summary>
    [HarmonyPatch(typeof(PartyBase), "AddMember")]
    public static class AddMemberPatch
    {
        static void Postfix(PartyBase __instance, CharacterObject element, int numberToAdd, int numberToAddWounded)
        {
            AddElementToMemberRosterPatch.HandleMemberAdded(__instance, element, numberToAdd, "AddMember");
        }
    }

    // ========================================================================
    // 酒馆雇佣兵招募补丁
    // 补丁RecruitmentCampaignBehavior.ApplyRecruitMercenary
    // 捕获酒馆雇佣兵的定居点来源（OnTroopRecruited事件中settlement为null）
    // ========================================================================

    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "ApplyRecruitMercenary")]
    public static class MercenaryRecruitPatch
    {
        static void Prefix()
        {
            AddElementToMemberRosterPatch.IsMercenaryRecruiting = true;
        }

        static void Postfix(MobileParty side1Party, Settlement side2Party,
            CharacterObject subject, int number)
        {
            try
            {
                if (subject == null || subject.IsHero || number <= 0) return;

                MeritDebug.Log("酒馆招募", string.Format(
                    "side1={0}, settlement={1}, troop={2}, amount={3}, isMainParty={4}",
                    side1Party != null ? side1Party.Name?.ToString() ?? "null" : "null",
                    side2Party != null ? side2Party.Name?.ToString() ?? "null" : "null",
                    subject.StringId, number,
                    side1Party == MobileParty.MainParty));

                // 只处理玩家部队招募
                if (side1Party == null || side1Party != MobileParty.MainParty)
                {
                    MeritDebug.Log("酒馆招募", "  非玩家部队，跳过");
                    return;
                }

                SoldierChangeTracker.RecordMercenaryRecruitment(subject, number, side2Party);
                // 立即应用缓存（酒馆招募不经过部队面板）
                SoldierChangeTracker.ApplyPendingRecruitments();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MercenaryRecruitPatch.Postfix异常", ex);
            }
            finally
            {
                AddElementToMemberRosterPatch.IsMercenaryRecruiting = false;
            }
        }
    }
}