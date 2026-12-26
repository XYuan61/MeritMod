using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸约束 · 候选池】让附庸家族**不参与选举占位**（维护者  需求， 补齐实现）。
    ///
    /// 需求原话：「他不参与选举占位，但是可以投票给玩家。就是禁止领地申请」
    ///   ⇒ ① 候选池里不该有他（本补丁）；② 他的**投票权一个字不碰**（绝不碰 `DetermineSupporters`）。
    ///
    /// 【覆盖两条决议】（维护者  追加要求：「选王同样不许当王候选」）
    ///   1. `SettlementClaimantDecision.DetermineInitialCandidates`（**领地归属**）
    ///      —— 反编译 `:231-243`：`foreach (Clan clan in obj.Clans)`（obj = 定居点所属王国的**全部家族**）
    ///         ⇒ 附庸家族已在王国里（归属同步），于是自然进了候选名单。
    ///   2. `KingSelectionKingdomDecision.DetermineInitialCandidates`（**选王**）
    ///      —— 反编译 `:175-190`：遍历 `base.Kingdom.Clans` 取**最强的 3 个家族**，候选 =
    ///         `new KingSelectionDecisionOutcome(clan.Leader)`（即**家族领袖**，`public readonly Hero King`）。
    ///         ⚠️ 它是 `yield return`（惰性）⇒ 本补丁必须**先物化再过滤**。
    ///
    /// 【为什么之前没做到】旧方案只拦"最后一刻"（`VassalSettlementGrantBlockPatch` 拦
    ///   `ChangeOwnerOfSettlementAction.ApplyByKingDecision`）⇒ 名字**照样在候选名单上占位**，只是最后拿不到地。
    ///   当年放弃候选池的理由是"`ClanAsDecisionOutcome` 类型编译不到（CS0246）"—— ⚠️ 那是**我少写了外层类名**：
    ///   它其实是 **`SettlementClaimantDecision` 的嵌套 public 类**（`:19`）⇒ 写全名就能用，这条路本来就通。
    ///
    /// ⚠️ 其余 9 个带 `DetermineInitialCandidates` 的决议（宣战 / 议和 / 政策 / 同盟 / 通商 / 受邀参战 / 领地预选）
    ///   候选是阵营、政策或两个固定选项，**不含家族** ⇒ 不需要动。
    ///
    /// ⚠️ 安全兜底：**全都剔完就恢复原列表**（否则决议没有候选可能出问题）+ 留一行日志；任何异常都放行原生。
    /// ⚠️ 手动挂（`Apply(HarmonyInstance)`），与 `VassalSettlementGrantBlockPatch` 那条"最后一刻改派"形成双保险。
    /// </summary>
    public static class VassalCandidateExcludePatch
    {
        /// <summary>已报过"首次评估"的决议（每种一次，避免刷屏）</summary>
        private static readonly List<string> _firstReported = new List<string>();
        /// <summary>
        /// 已经打过日志的「候选数→保留数」签名，按决议类型分开。
        /// ⚠️ 必须记住**全部**打过的签名：只记最近一个时，两种候选数交替出现（11→10 / 18→15 / 11→10 …）
        ///    会让「同结果只打一次」失效、日志反复刷屏（原生一次决议评估会反复调用本方法）。
        /// </summary>
        private static readonly Dictionary<string, HashSet<string>> _reportedSignatures = new Dictionary<string, HashSet<string>>();

        public static void Apply(Harmony harmony)
        {
            Hook(harmony, typeof(SettlementClaimantDecision), "领地归属", "PostfixSettlement");
            Hook(harmony, typeof(KingSelectionKingdomDecision), "选王", "PostfixKing");
        }

        private static void Hook(Harmony harmony, Type decisionType, string what, string postfixName)
        {
            try
            {
                var mi = AccessTools.Method(decisionType, "DetermineInitialCandidates", Type.EmptyTypes);
                if (mi == null)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸约束] ⚠️ 找不到 {0}.DetermineInitialCandidates ⇒ 「{1}」候选池剔除**未挂上**", decisionType.Name, what));
                    return;
                }
                harmony.Patch(mi, postfix: new HarmonyMethod(
                    AccessTools.Method(typeof(VassalCandidateExcludePatch), postfixName)));
                MeritModSubModule.LogInfo(string.Format(
                    "[附庸约束] 候选池剔除已挂载：{0}（{1} · 附庸家族不参与选举占位）", decisionType.Name, what));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError(string.Format("附庸候选池剔除挂载失败（{0}）", what), ex);
            }
        }

        /// <summary>领地归属的候选：`ClanAsDecisionOutcome`（判据 = `.Clan`）</summary>
        private static void PostfixSettlement(ref IEnumerable<DecisionOutcome> __result)
        {
            __result = FilterOutVassals(__result, "领地归属");
        }

        /// <summary>选王的候选：`KingSelectionDecisionOutcome`（判据 = `.King.Clan`）；⚠️ 原生是 `yield return`</summary>
        private static void PostfixKing(ref IEnumerable<DecisionOutcome> __result)
        {
            __result = FilterOutVassals(__result, "选王");
        }

        /// <summary>把附庸家族从候选里剔掉；**保留投票权**（不碰 DetermineSupporters）。</summary>
        private static IEnumerable<DecisionOutcome> FilterOutVassals(IEnumerable<DecisionOutcome> source, string what)
        {
            try
            {
                if (source == null) return source;

                // ⚠️ 先物化：选王那条是 yield return（惰性），不物化的话过滤会作用在迭代器上
                List<DecisionOutcome> all = source.ToList();
                var kept = new List<DecisionOutcome>();
                int removed = 0;

                foreach (DecisionOutcome outcome in all)
                {
                    Clan clan = GetCandidateClan(outcome);
                    if (clan != null && VassalClanManager.IsVassalClan(clan))
                    {
                        removed++;
                        continue;
                    }
                    kept.Add(outcome);
                }

                // ⭐ 首次进入该决议 ⇒ 留一行"我跑到了"的证据（否则"没执行"与"执行了但没命中"在日志里同形）
                if (!_firstReported.Contains(what))
                {
                    _firstReported.Add(what);
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸约束] {0}：候选池剔除已生效（本场第一次评估该决议；候选 {1} 位里有附庸 {2} 位）",
                        what, all.Count, removed));
                }

                if (removed == 0) return all;   // 没命中 ⇒ 原样放行（不刷屏）

                // ⚠️ 兜底：全被剔掉就恢复原列表（否则这场决议没有候选）
                if (kept.Count == 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸约束] ⚠️ {0} 的候选 {1} 位全是附庸家族 ⇒ **改回原列表**（避免决议没有候选）", what, all.Count));
                    return all;
                }

                // ⭐ 同一签名只打一次：原生一次决议评估会反复调用本方法（实测 1 秒内 13 次）
                string sig = string.Format("{0}->{1}", all.Count, kept.Count);
                HashSet<string> reported;
                if (!_reportedSignatures.TryGetValue(what, out reported))
                {
                    reported = new HashSet<string>();
                    _reportedSignatures[what] = reported;
                }
                if (!reported.Add(sig)) return kept;   // Add 返回 false = 这个签名已经打过

                MeritModSubModule.LogInfo(string.Format(
                    "[附庸约束] ⭐ {0}：候选池已剔除 {1} 位附庸家族（不参与选举占位；他的投票权照旧）｜候选 {2} ⇒ {3}",
                    what, removed, all.Count, kept.Count));
                return kept;
            }
            catch (Exception ex)
            {
                // 失败一律放行原生（绝不让一个约束把选举搞坏）
                MeritModSubModule.LogError(string.Format("附庸候选池剔除异常（{0}，已放行原生）", what), ex);
                return source;
            }
        }

        /// <summary>取该候选代表的家族（两种决议的候选类型不同，这里是唯一出口）</summary>
        private static Clan GetCandidateClan(DecisionOutcome outcome)
        {
            try
            {
                var settlementOutcome = outcome as SettlementClaimantDecision.ClanAsDecisionOutcome;
                if (settlementOutcome != null) return settlementOutcome.Clan;

                var kingOutcome = outcome as KingSelectionKingdomDecision.KingSelectionDecisionOutcome;
                if (kingOutcome != null && kingOutcome.King != null) return kingOutcome.King.Clan;
            }
            catch { }
            return null;
        }
    }
}
