using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Core
{
    // ========================================================================
    // 最底层士兵变化统一捕获
    //
    // 原生所有“改兵”路径（面板升级 / 每日·战后自动升级 / DLC·任务·事件直接改兵，
    // 如战帆战后把玩家主力的兵“将X升级为Y”，可跨级甚至跨树 / 招募 / 遣散）
    // 最终都经过 TroopRoster.AddToCountsAtIndex（AddToCounts、RemoveTroop、WoundTroop 均汇聚于此）。
    //
    // 升级/转换识别（不依赖兵种树，因为DLC可跨级跨树）：
    //   升级在最底层表现为“同一同步操作内、极短时间(同步窗口)、先 -A 后 +B、数量守恒”。
    //   -A 先挂起（不立即判死）；+B 到来时：① 若 B 是 A 的直接 UpgradeTargets 优先配对；
    //   ② 否则只要落在同步窗口内也判为升级/转换（继承档案，战功服役不丢，绝不新建+遣散）。
    //   窗口外仍未被核销的挂起减员，才在每日Tick/战斗结束/面板打开前冲刷为真实减员。
    //
    // 无副作用原则：
    //  1) 只精确接管“玩家主力 roster”，其余部队一律不碰；
    //  2) 面板中 / 战斗结算中 / 冻结中 / 酒馆招募中 / 高层 PartyBase.Add 嵌套中全部让路，
    //     这些场景已有专门逻辑，绝不双计；
    //  3) 配对只取 min(挂起A, 增B)，剩余各自按纯增/纯减处理，总数严格守恒。
    // ========================================================================
    public static class RosterChangeTracker
    {
        private sealed class PendingLoss
        {
            public int N;
            public int Tick; // Environment.TickCount（毫秒）
        }

        /// <summary>挂起的减员：兵种 -> {数量, 挂起时刻}，等待紧邻增员配对为升级</summary>
        private static readonly Dictionary<CharacterObject, PendingLoss> _pendingLoss =
            new Dictionary<CharacterObject, PendingLoss>();

        /// <summary>同步窗口（毫秒）：同一原生操作内 -A/+B 间隔通常 1~2ms，给到 200ms 足够宽容；冲刷点都在秒级以上</summary>
        private const int SyncWindowMs = 200;

        private static int _highLevelAddDepth;
        public static void EnterHighLevel() { _highLevelAddDepth++; }
        public static void ExitHighLevel() { if (_highLevelAddDepth > 0) _highLevelAddDepth--; }

        /// <summary>
        /// 是否正处在 mod 自己的名册改动窗口内（高层加兵 / 亲兵编入与解编 / 晋升扣亲兵模板）。
        /// 窗口里 OnCountChange 直接让路；人数兜底 OnPartySizeChangedSafe 也必须让路——
        /// 这些名册改动是业务主动做的内部转换，档案身份由业务同一步落账，不是外部消耗。
        /// </summary>
        public static bool IsInHighLevelChange { get { return _highLevelAddDepth > 0; } }

        public static void ClearSession()
        {
            _pendingLoss.Clear();
            _highLevelAddDepth = 0;
        }

        /// <summary>有挂起减员时，旧差值兜底不得在同一调用栈抢先遣散（解释权归底层）</summary>
        public static bool HasPendingLoss { get { return _pendingLoss.Count > 0; } }

        /// <summary>挂起减员的**兵种数**（只给人看/写日志用）。⚠️ 该数 &gt; 0 却没配上对，往往意味着升级配对失败。</summary>
        public static int PendingLossKindCount { get { return _pendingLoss.Count; } }

        private static bool IsMainRoster(TroopRoster roster)
        {
            return MobileParty.MainParty != null
                && MobileParty.MainParty.MemberRoster != null
                && ReferenceEquals(MobileParty.MainParty.MemberRoster, roster);
        }

        private static bool IsGuarded()
        {
            if (TroopFreezeGuard.IsFrozen) return true;
            if (PartyScreenSession.IsOpen) return true;
            if (MeritDataManager.CurrentBattle != null) return true;
            try { if (TaleWorlds.MountAndBlade.Mission.Current != null) return true; }
            catch { /* 无Mission上下文则继续 */ }
            if (AddElementToMemberRosterPatch.IsMercenaryRecruiting) return true;
            if (_highLevelAddDepth > 0) return true;
            return false;
        }

        public static void OnCountChange(TroopRoster roster, CharacterObject c, int countChange, int woundedCountChange)
        {
            try
            {
                if (countChange == 0) return; // 纯伤兵/治疗转换，总人数不变
                if (c == null || !MeritDataManager.IsTrackableTroop(c)) return;
                if (!IsMainRoster(roster)) return;
                if (IsGuarded()) return;

                // 亲兵模板 merit_retainer 的纯增员（亲兵补回/战斗后归还）不是普通士兵；
                // 绝不能走「途中收编」新建 IsRetainer=false 的幽灵档案。
                if (countChange > 0 && string.Equals(c.StringId, MeritMod.Retainer.RetainerConstants.TroopId, StringComparison.Ordinal))
                {
                    MeritDebug.Log("底层兵变", string.Format("忽略亲兵模板纯增员 {0} x{1}（不新建普通档案）", c.StringId, countChange));
                    return;
                }

                int day = MeritDataManager.GetCurrentDay();
                string loc = MeritDataManager.PlayerPartyLocation;
                int now = Environment.TickCount;

                if (countChange < 0)
                {
                    int n = -countChange;
                    if (!_pendingLoss.TryGetValue(c, out var p))
                        _pendingLoss[c] = new PendingLoss { N = n, Tick = now };
                    else { p.N += n; p.Tick = now; }
                    MeritDebug.Log("底层兵变", string.Format("挂起减员 {0} x{1}", c.StringId, n));
                    return;
            }

                // countChange > 0：与挂起减员配对为升级/转换
                int gain = countChange;
                gain = PairUpgrades(c, gain, loc, directTreeOnly: true);   // 第一轮：直接兵种树
                gain = PairUpgrades(c, gain, loc, directTreeOnly: false);  // 第二轮：同步窗口（覆盖DLC跨级跨树）

                if (gain > 0)
                {
                    // ⚠️ 招募的兵是"边点边进队"的：玩家在招募界面点兵的瞬间就 AddToCounts，
                    //    早于 RecruitmentVM.ExecuteDone 的即时对账 ⇒ 会被这里先接住。
                    //    所以兜底不能无脑标「途中收编」，先问 RecruitmentVMPatch 缓存的定居点
                    //    （RefreshScreen 时设、OnFinalize 时清，见 SoldierChangeTracker.RecruitmentSettlementName）。
                    string origin;
                    string recSettlement = SoldierChangeTracker.RecruitmentSettlementName;
                    if (!string.IsNullOrEmpty(recSettlement))
                    {
                        origin = string.Format("在{0}招募", recSettlement);   // ⚠️  维护者定：来源**不带时间**，时间看 EnlistDay
                    }
                    else
                    {
                        var cur = MobileParty.MainParty != null ? MobileParty.MainParty.CurrentSettlement : null;
                        origin = cur != null
                            ? string.Format("在{0}招募",   // ：来源不带时间
                                cur.Name != null ? cur.Name.ToString() : cur.StringId)
                            : "途中收编";
                    }

                    // ⚠️ ：兜底来源必须留永久证据（维护者报「档案里出现途中收编」）。
                    //   判据：这一行 + 下一行的「挂起减员 N 种」。若 N>0 却没配上对 ⇒ **升级配对失败**（老 bug 复发）。
                    if (origin == "途中收编")
                    {
                        MeritDebug.LogPermanent("来源兜底", string.Format(
                            "★来源兜底★ 底层纯增员 {0} x{1} 无任何来源信息 ⇒ 标「途中收编」｜当时挂起减员 {2} 种（>0 = 有减员没配上对 ⇒ 疑似升级）",
                            c.StringId, gain, _pendingLoss.Count));
                    }

                    MeritDataManager.AddTroops(c.StringId, gain, loc, origin, day);
                    MeritDebug.Log("底层兵变", string.Format(
                        "纯增员 {0} x{1}（来源：{2}）", c.StringId, gain, origin));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RosterChangeTracker.OnCountChange异常", ex);
            }
        }

        /// <summary>把增员 B 与挂起减员配对为升级，返回未能配对的剩余增员数</summary>
        private static int PairUpgrades(CharacterObject b, int gain, string loc, bool directTreeOnly)
        {
            if (gain <= 0 || _pendingLoss.Count == 0) return gain;
            int now = Environment.TickCount;
            foreach (var kv in new List<KeyValuePair<CharacterObject, PendingLoss>>(_pendingLoss))
            {
                if (gain <= 0) break;
                var pend = kv.Value;
                if (pend.N <= 0) { _pendingLoss.Remove(kv.Key); continue; }

                bool match;
                if (directTreeOnly)
                    match = IsDirectUpgrade(kv.Key, b);
                else
                    match = TickWithin(now, pend.Tick, SyncWindowMs);
                if (!match) continue;

                int m = Math.Min(pend.N, gain);
                MeritDataManager.OnTroopsUpgraded(kv.Key, b, m, loc);
                gain -= m;
                pend.N -= m;
                MeritDebug.Log("底层兵变", string.Format(
                    "{0} {1}->{2} x{3}",
                    directTreeOnly ? "树配对升级" : "同步窗口转换",
                    kv.Key.StringId, b.StringId, m));
                if (pend.N <= 0) _pendingLoss.Remove(kv.Key);
            }
            return gain;
        }

        /// <summary>
        /// 【丢弃挂起减员】：**战死**造成的 roster 减员会被本队列挂起，
        /// 而它已经被「战斗结算」（`ProcessDeaths`）按阵亡记过账了 —— 如果再走一次"任务消耗"遣散，
        /// 同一批减员就会**关两份档案**（实测日志：一场死 5 人 → 又额外遣散 5 条）。
        /// ⇒ 玩家参战的那场地图事件，结算完成后必须**丢弃**队列，而不是冲刷。
        /// </summary>
        public static void DiscardPendingLoss()
        {
            try
            {
                if (_pendingLoss.Count == 0) return;
                MeritDebug.Log("底层兵变", string.Format("丢弃挂起减员 {0} 种（已由战斗结算按阵亡记账，不再按任务消耗重复遣散）", _pendingLoss.Count));
                _pendingLoss.Clear();
            }
            catch (Exception ex) { MeritModSubModule.LogError("DiscardPendingLoss异常", ex); }
        }

        public static void FlushPendingLoss(string reason = "任务消耗")
        {
            if (_pendingLoss.Count == 0) return;
            int day = MeritDataManager.GetCurrentDay();
            string loc = MeritDataManager.PlayerPartyLocation;
            foreach (var kv in new List<KeyValuePair<CharacterObject, PendingLoss>>(_pendingLoss))
            {
                int removed = MeritDataManager.RemoveTroopsFromBatches(
                    kv.Key.StringId, kv.Value.N, loc,
                    includeVeterans: true, currentDay: day, dismissReason: reason);
                MeritDebug.Log("底层兵变", string.Format(
                    "冲刷减员 {0} x{1}（{2}）实扣{3}", kv.Key.StringId, kv.Value.N, reason, removed));
            }
            _pendingLoss.Clear();
        }

        private static bool TickWithin(int now, int tick, int window)
        {
            int d = now - tick;
            if (d < 0) d = -d; // TickCount 回绕保护
            return d <= window;
        }

        private static bool IsDirectUpgrade(CharacterObject a, CharacterObject b)
        {
            if (a == null || b == null || a.UpgradeTargets == null) return false;
            for (int i = 0; i < a.UpgradeTargets.Length; i++)
                if (a.UpgradeTargets[i] != null && a.UpgradeTargets[i].StringId == b.StringId)
                    return true;
            return false;
        }
    }

    [HarmonyPatch(typeof(TroopRoster), "AddToCountsAtIndex")]
    public static class RosterAddToCountsAtIndexPatch
    {
        // Prefix 时 index 仍有效（removeDepleted 导致 index=-1 发生在原方法内部之后）
        static void Prefix(TroopRoster __instance, int index, int countChange, int woundedCountChange)
        {
            if (index < 0) return;
            CharacterObject c;
            try { c = __instance.GetElementCopyAtIndex(index).Character; }
            catch { return; }
            RosterChangeTracker.OnCountChange(__instance, c, countChange, woundedCountChange);
        }
    }

    [HarmonyPatch(typeof(PartyBase), "AddElementToMemberRoster")]
    public static class RosterHighLevelAddElementPatch
    {
        static void Prefix() { RosterChangeTracker.EnterHighLevel(); }
        static void Postfix() { RosterChangeTracker.ExitHighLevel(); }
    }

    [HarmonyPatch(typeof(PartyBase), "AddMember")]
    public static class RosterHighLevelAddMemberPatch
    {
        static void Prefix() { RosterChangeTracker.EnterHighLevel(); }
        static void Postfix() { RosterChangeTracker.ExitHighLevel(); }
    }
}
