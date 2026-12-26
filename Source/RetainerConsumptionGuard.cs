using System;
using System.Collections.Generic;
using HarmonyLib;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 亲兵消耗上游保护（T6）。
    /// 1) 界面交兵/转移：在 PartyScreenLogic.Initialize 之后包装实例字段 IsTroopTransferableDelegate；
    ///    来源是玩家主队（Right=主队标准布局；或 LeftOwnerParty/LeftMemberRoster 指向主队）且兵种为 merit_retainer 时返回 false，
    ///    其余兵种/方向原样交还原委托（空委托按原版默认 true；原委托异常回落 true 并记日志，避免把界面一起打崩）。
    /// 2) 逃兵：DefaultPartyDesertionModel.GetTroopsToDesert 的 Postfix 把亲兵模板从结果 TroopRoster 中剔除；
    ///    DesertionCampaignBehavior 随后按该结果扣人，故亲兵不会被扣、也不会进 OnTroopsDeserted。
    /// 3) 未覆盖：断后逃跑、事件/事故随机杀兵、剧情清空、其它 mod 替换 PartyDesertionModel 的情况；
    ///    由既有小时级 RetainerService.ReconcileMainPartyRetainerCount 兜底（见回信说明）。
    /// 日志统一前缀 [亲兵保护]；相同原因 5 秒内只输出一条，防止界面刷新刷屏。
    /// </summary>
    public static class RetainerConsumptionGuard
    {
        public const string LogPrefix = "[亲兵保护]";
        private const int LogThrottleMs = 5000;
        private const int ErrorThrottleMs = 10000;

        [ThreadStatic] private static int _delegateDepth;

        private static readonly object _logLock = new object();
        private static readonly Dictionary<string, long> _lastLogMs = new Dictionary<string, long>(StringComparer.Ordinal);

        private static long NowMs()
        {
            return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        }

        private static bool ShouldLog(string key, int intervalMs)
        {
            try
            {
                long now = NowMs();
                lock (_logLock)
                {
                    long last;
                    if (_lastLogMs.TryGetValue(key, out last) && now - last < intervalMs) return false;
                    _lastLogMs[key] = now;
                    return true;
                }
            }
            catch { return true; }
        }

        private static void LogBlockedThrottled(string key, string message)
        {
            if (!ShouldLog(key, LogThrottleMs)) return;
            try { MeritModSubModule.LogInfo(LogPrefix + " " + message); } catch { }
        }

        private static void LogErrorThrottled(string key, string message, Exception ex)
        {
            if (!ShouldLog("err_" + key, ErrorThrottleMs)) return;
            try { MeritModSubModule.LogError(LogPrefix + " " + message, ex); } catch { }
        }

        /// <summary>兵种是否是亲兵通用模板（RetainerConstants.TroopId = merit_retainer）。</summary>
        public static bool IsRetainerCharacter(CharacterObject character)
        {
            try
            {
                return character != null && string.Equals(character.StringId, RetainerConstants.TroopId, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>
        /// 判断委托调用里的来源方是否玩家主队：
        /// · Right 侧（原版标准布局：MainParty 在右）比较 RightOwnerParty / MemberRosters[1]；
        /// · Left 侧比较传入的 LeftOwnerParty（兼容主队在左的特殊界面）以及 LeftOwnerParty/LeftMemberRoster。
        /// </summary>
        public static bool IsSourcePlayerMainParty(PartyScreenLogic logic, PartyScreenLogic.PartyRosterSide side, PartyBase leftOwnerParty)
        {
            try
            {
                PartyBase main = PartyBase.MainParty;
                if (main == null) return false;
                if (side == PartyScreenLogic.PartyRosterSide.Right)
                {
                    if (logic != null)
                    {
                        if (logic.RightOwnerParty == main) return true;
                        TroopRoster[] rosters = logic.MemberRosters;
                        if (rosters != null && rosters.Length > 1 && rosters[1] == main.MemberRoster) return true;
                    }
                }
                else if (side == PartyScreenLogic.PartyRosterSide.Left)
                {
                    if (leftOwnerParty == main) return true;
                    if (logic != null)
                    {
                        if (logic.LeftOwnerParty == main) return true;
                        TroopRoster[] rosters = logic.MemberRosters;
                        if (rosters != null && rosters.Length > 0 && rosters[0] == main.MemberRoster) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>核心判据：来源是玩家主队且兵种是亲兵模板 ⇒ 拒绝（true）。</summary>
        public static bool ShouldBlockTransfer(PartyScreenLogic logic, CharacterObject character,
            PartyScreenLogic.TroopType type, PartyScreenLogic.PartyRosterSide side, PartyBase leftOwnerParty)
        {
            if (!IsRetainerCharacter(character)) return false;
            return IsSourcePlayerMainParty(logic, side, leftOwnerParty);
        }

        /// <summary>
        /// 把原委托包成"亲兵保护委托"：拒绝主队亲兵；其他情况调用原委托；null 原委托回落 true；
        /// 原委托异常回落 true 并写错误日志。_delegateDepth 防止其它包装/递归再次进入原委托导致栈溢出。
        /// </summary>
        public static IsTroopTransferableDelegate WrapTransferableDelegate(PartyScreenLogic logic, IsTroopTransferableDelegate original)
        {
            return delegate(CharacterObject character, PartyScreenLogic.TroopType type, PartyScreenLogic.PartyRosterSide side, PartyBase leftOwnerParty)
            {
                try
                {
                    if (ShouldBlockTransfer(logic, character, type, side, leftOwnerParty))
                    {
                        LogBlockedThrottled("ui_transfer", string.Format(
                            "拒绝界面转出主队亲兵：{0}（来源侧={1}；亲兵只应通过战斗伤亡/正常解编离开主队）",
                            character != null ? character.StringId : "?", side));
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    LogErrorThrottled("block_check", "界面交兵保护判据异常（回落原委托）", ex);
                }

                if (original == null) return true;
                if (_delegateDepth > 0) return true; // 防重入/递归：嵌套调用不再回到原委托
                _delegateDepth++;
                try
                {
                    return original(character, type, side, leftOwnerParty);
                }
                catch (Exception ex)
                {
                    LogErrorThrottled("original_delegate", "原界面交兵委托异常（回落为允许，避免打崩界面）", ex);
                    return true;
                }
                finally
                {
                    _delegateDepth--;
                }
            };
        }

        /// <summary>
        /// 逃兵保护：从 DefaultPartyDesertionModel.GetTroopsToDesert 的结果里剔除亲兵模板条目。
        /// 只删亲兵（不补选其他兵），所以当日本应逃亡的亲兵保留、其他兵按模型结果照常处理。
        /// </summary>
        public static int StripRetainersFromDesertionRoster(MobileParty mobileParty, TroopRoster troopsToDesert)
        {
            if (troopsToDesert == null) return 0;
            int removed = 0;
            try
            {
                var toRemove = new List<TroopRosterElement>();
                int count = troopsToDesert.Count;
                for (int i = 0; i < count; i++)
                {
                    TroopRosterElement e = troopsToDesert.GetElementCopyAtIndex(i);
                    if (e.Character != null && IsRetainerCharacter(e.Character)) toRemove.Add(e);
                }
                if (toRemove.Count == 0) return 0;
                for (int i = 0; i < toRemove.Count; i++)
                {
                    TroopRosterElement e = toRemove[i];
                    if (e.Character == null || e.Number <= 0) continue;
                    try
                    {
                        troopsToDesert.AddToCounts(e.Character, -e.Number, false, -e.WoundedNumber);
                        removed += e.Number;
                    }
                    catch (Exception ex)
                    {
                        LogErrorThrottled("desertion_remove", "逃兵列表剔除亲兵条目异常", ex);
                    }
                }
                if (removed > 0)
                {
                    string partyName = "?";
                    try { partyName = mobileParty != null && mobileParty.Name != null ? mobileParty.Name.ToString() : "?"; } catch { }
                    LogBlockedThrottled("desertion_strip", string.Format(
                        "逃兵入口剔除亲兵模板 {0} 名：部队={1}（亲兵不参与每日逃兵；当日其他兵种照常结算）", removed, partyName));
                }
            }
            catch (Exception ex)
            {
                LogErrorThrottled("desertion_strip", "逃兵保护处理异常", ex);
            }
            return removed;
        }
    }

    /// <summary>
    /// Harmony Postfix：PartyScreenLogic.Initialize 完成字段赋值后，把实例的 IsTroopTransferableDelegate
    /// 换成亲兵保护包装；不改初始化结构体，也不改 UI/会话快照逻辑（与既有 PartyScreenInitPatch 共存）。
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenLogic), "Initialize")]
    public static class PartyScreenLogicRetainerGuardPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PartyScreenLogic __instance)
        {
            try
            {
                if (__instance == null) return;
                IsTroopTransferableDelegate original = __instance.IsTroopTransferableDelegate;
                __instance.IsTroopTransferableDelegate = RetainerConsumptionGuard.WrapTransferableDelegate(__instance, original);
                if (MeritDebug.MasterEnabled)
                    MeritDebug.Log("亲兵保护", "已安装界面交兵保护（PartyScreenLogic.Initialize 后包装委托）");
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError(RetainerConsumptionGuard.LogPrefix + " 安装界面交兵保护异常", ex); } catch { }
            }
        }
    }

    /// <summary>
    /// Harmony Postfix：DefaultPartyDesertionModel.GetTroopsToDesert 返回后剔除亲兵模板；
    /// 不管逃兵来自士气还是欠薪/超员分支，都走这一个出口。
    /// </summary>
    [HarmonyPatch(typeof(DefaultPartyDesertionModel), "GetTroopsToDesert")]
    public static class DefaultPartyDesertionRetainerGuardPatch
    {
        [HarmonyPostfix]
        private static void Postfix(MobileParty mobileParty, TroopRoster __result)
        {
            try
            {
                RetainerConsumptionGuard.StripRetainersFromDesertionRoster(mobileParty, __result);
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError(RetainerConsumptionGuard.LogPrefix + " 逃兵保护补丁异常", ex); } catch { }
            }
        }
    }
}
