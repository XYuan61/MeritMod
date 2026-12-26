using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【逐人战斗账本】（0.6.0 · P1 真实记账的地基）
    ///
    /// ── 它解决什么问题 ──
    /// 以前：采集侧（`MeritMissionBehavior.OnAgentRemoved`）**只按兵种**累计（`_sessionKills[troopId]++`），
    ///   把"是谁杀的"当场丢掉了；结算侧拿到的是"某兵种杀了 N 个"，于是只能**掷骰子**把 N 个击杀撒给该兵种的档案
    ///   （`ProcessKillsRealistic` 的多项分布），死亡更是"按战功升序排出来的"（`ProcessDeaths`）。
    ///   ⇒ 数字是真的，**归属是假的**。
    /// 现在：`OnAgentRemoved` 拿得到 `affectorAgent`（击杀者）与 `affectedAgent`（被杀者），
    ///   而 `MeritVeteranBinder` 已经把 **Agent ⇄ VeteranRecord** 建好了（ 起是**全员随机绑定**）
    ///   ⇒ 当场就能把这笔账记到**具体某个兵**头上。本类就是那个账本。
    ///
    /// ── 三条铁律 ──
    /// ① **本账本只记账、不改任何状态**：`MarkDead` 只往列表里塞引用，真正的 `MarkDead(day)` 在结算时做。
    ///    这样结算才能"以 MapEvent roster 的总数为准"做对平（见 `MeritDataManager.ProcessDeaths`）。
    /// ② **未绑定的击杀绝不丢**：进 `_unassignedKills[troopId]`，结算时并按兵种余量走估算，日志能看出来。
    /// ③ **纯运行时、不进存档**（战斗中途本来也不支持存档）；`Mission` 实例换了就整体重置。
    ///
    /// ── 生命周期 ──
    /// `Begin(mission, day)`（`MeritMissionBehavior.OnBehaviorInitialize`）
    ///   → `AddKill` / `MarkDead` / `MarkWounded`（战斗中）
    ///   → 结算侧读（`MeritDataManager.ProcessKills` / `ProcessDeaths`）
    ///   → `Reset()`（`ProcessBattleEnd` 的 finally）
    ///
    /// ⚠️ 只覆盖**玩家主队**：家族带队部队的 Agent 拿不到（`MeritVeteranBinder` 只绑主队），
    ///    它们继续走"分桶 + 估算"那条老路。这不是遗漏，是边界。
    /// </summary>
    public static class BattleLedger
    {
        /// <summary>一位士兵在本场战斗里的战果（**还没写进档案**，结算时才写）</summary>
        public sealed class Tally
        {
            public VeteranRecord Record;

            /// <summary>本场击杀数（= `ByTier` 求和；两者一起维护）</summary>
            public int Kills;

            /// <summary>按**击杀对象**等阶的分级统计：索引 0 = T1 … 5 = T6（与 `VeteranRecord.KillsByTier` 同序）</summary>
            public int[] ByTier = new int[MeritTier.TierCount];

            /// <summary>本场斩杀的敌将名（可重复，同一人被算两次极罕见但允许）</summary>
            public List<string> LordNames = new List<string>();

            /// <summary>本场阵斩敌方掌旗官次数</summary>
            public int BannerCount;

            /// <summary>⚠️ 这个 Tally 是**真实记账**来的还是**估算**出来的（日志/排查用）</summary>
            public bool Real;
        }

        private static readonly Dictionary<VeteranRecord, Tally> _tally = new Dictionary<VeteranRecord, Tally>();
        private static readonly List<VeteranRecord> _dead = new List<VeteranRecord>();
        private static readonly List<VeteranRecord> _wounded = new List<VeteranRecord>();
        private static readonly Dictionary<string, int> _unassignedKills = new Dictionary<string, int>();

        /// <summary>本账本属于哪个 Mission（Mission 实例变了 ⇒ 整体重置，天然支持连打两场）</summary>
        private static Mission _ledFor;

        /// <summary>本场是哪一天开的（结算时不再问时钟）</summary>
        private static int _day;

        /// <summary>是否有任何记录（结算侧据此决定要不要打日志）</summary>
        public static bool Any
        {
            get { return _tally.Count > 0 || _dead.Count > 0 || _wounded.Count > 0 || _unassignedKills.Count > 0; }
        }

        /// <summary>本场真实记账的击杀总数</summary>
        public static int RealKillTotal { get; private set; }

        /// <summary>本场真实记账的阵亡数（`AgentState.Killed`）</summary>
        public static int RealDeadTotal
        {
            get { return _dead.Count; }
        }

        /// <summary>本场真实记账的打晕数（`AgentState.Unconscious`）</summary>
        public static int RealWoundTotal
        {
            get { return _wounded.Count; }
        }

        /// <summary>没有击杀者的击杀（砸死 / 坠马 / 攻城器械等）—— 这类**不进**本账本，由结算侧按兵种估算</summary>
        public static int NoKillerTotal { get; private set; }

        /// <summary>击杀者已绑定但自己不算账（例如侍从英雄）而跳过的次数</summary>
        public static int SkipNonSoldierTotal { get; private set; }

        /// <summary>
        /// 开一本新账（幂等）：`mission` 变了就整体重置；同 `mission` 重复调用不清数据。
        /// 由 `MeritMissionBehavior.OnBehaviorInitialize` 调。
        /// </summary>
        public static void Begin(Mission mission, int day)
        {
            try
            {
                if (mission == null) return;
                if (ReferenceEquals(_ledFor, mission)) { _day = day; return; }
                Reset();
                _ledFor = mission;
                _day = day;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("逐人账本：Begin 异常", ex);
            }
        }

        /// <summary>清空（战后 / 换场景 / 卸载时调；幂等）</summary>
        public static void Reset()
        {
            _tally.Clear();
            _dead.Clear();
            _wounded.Clear();
            _unassignedKills.Clear();
            _ledFor = null;
            _day = 0;
            RealKillTotal = 0;
            NoKillerTotal = 0;
            SkipNonSoldierTotal = 0;
        }

        /// <summary>记一笔**击杀**（击杀者已绑定到具体档案）</summary>
        public static void AddKill(VeteranRecord killer, int victimNativeTier, string lordName, bool bannerKilled)
        {
            if (killer == null) return;
            try
            {
                Tally t;
                if (!_tally.TryGetValue(killer, out t))
                {
                    t = new Tally { Record = killer, Real = true };
                    _tally[killer] = t;
                }
                t.Kills++;
                RealKillTotal++;
                try { t.ByTier[MeritTier.ToIndex(victimNativeTier)]++; }
                catch { /* 数组异常也不能丢 Kills 总数 */ }
                if (!string.IsNullOrEmpty(lordName)) t.LordNames.Add(lordName);
                if (bannerKilled) t.BannerCount++;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("逐人账本：AddKill 异常", ex);
            }
        }

        /// <summary>记一笔**击杀者没绑定**的击杀（按兵种留着，结算时并进估算余量）</summary>
        public static void AddUnassignedKill(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return;
            try
            {
                int c;
                _unassignedKills.TryGetValue(troopId, out c);
                _unassignedKills[troopId] = c + 1;
            }
            catch { }
        }

        /// <summary>击杀者为空（无 affector）⇒ 只堆计数，不进逐人账</summary>
        public static void CountNoKiller()
        {
            NoKillerTotal++;
        }

        /// <summary>击杀者是英雄/侍从（自己走英雄功勋那套账）⇒ 只堆计数</summary>
        public static void CountSkipNonSoldier()
        {
            SkipNonSoldierTotal++;
        }

        /// <summary>记**阵亡**（`AgentState.Killed`）：只入列表，真正标死由结算做</summary>
        public static void MarkDead(VeteranRecord rec)
        {
            if (rec == null) return;
            try
            {
                if (!_dead.Contains(rec)) _dead.Add(rec);
            }
            catch { }
        }

        /// <summary>记**打晕**（`AgentState.Unconscious`）：只入列表，真正记伤由结算做</summary>
        public static void MarkWounded(VeteranRecord rec)
        {
            if (rec == null) return;
            try
            {
                if (!_wounded.Contains(rec)) _wounded.Add(rec);
            }
            catch { }
        }

        // ─── 结算侧的只读视图（全部按「兵种 + 位置」过滤，因为结算是逐兵种走的）───

        /// <summary>某兵种某位置的**真实战果**（按档案归并好的 Tally 列表；调用方不要再改它们）</summary>
        public static List<Tally> TakeTalleyFor(string troopId, string locationId)
        {
            var list = new List<Tally>();
            try
            {
                foreach (KeyValuePair<VeteranRecord, Tally> kv in _tally)
                {
                    Tally t = kv.Value;
                    if (t == null || t.Record == null) continue;
                    if (MeritDataManager.GetEffectiveTroopId(t.Record) != troopId) continue;
                    if (locationId != null && t.Record.LocationId != locationId) continue;
                    list.Add(t);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("逐人账本：TakeTalleyFor 异常", ex);
            }
            return list;
        }

        /// <summary>某兵种某位置的**真死**档案（`Killed`）</summary>
        public static List<VeteranRecord> DeadFor(string troopId, string locationId)
        {
            return Filter(_dead, troopId, locationId);
        }

        /// <summary>
        /// 本场**所有**被打晕的档案（含英雄/侍从档案）。
        /// ⚠️ 供 `MeritDataManager.ProcessHeroWounds` 用 —— 英雄不在任何"兵种"里，
        ///   所以不能用 `WoundedFor(troopId, loc)` 那条按兵种过滤的视图，必须走这里。
        /// </summary>
        public static List<VeteranRecord> AllWounded()
        {
            return new List<VeteranRecord>(_wounded);
        }

        /// <summary>某兵种某位置的**打晕**档案（`Unconscious`）</summary>
        public static List<VeteranRecord> WoundedFor(string troopId, string locationId)
        {
            return Filter(_wounded, troopId, locationId);
        }

        /// <summary>某兵种**未绑定击杀**的数量（结算时并进估算余量）</summary>
        public static int UnassignedKillsFor(string troopId)
        {
            int c;
            return (!string.IsNullOrEmpty(troopId) && _unassignedKills.TryGetValue(troopId, out c)) ? c : 0;
        }

        private static List<VeteranRecord> Filter(List<VeteranRecord> src, string troopId, string locationId)
        {
            var list = new List<VeteranRecord>();
            try
            {
                for (int i = 0; i < src.Count; i++)
                {
                    VeteranRecord r = src[i];
                    if (r == null) continue;
                    if (MeritDataManager.GetEffectiveTroopId(r) != troopId) continue;
                    if (locationId != null && r.LocationId != locationId) continue;
                    list.Add(r);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("逐人账本：Filter 异常", ex);
            }
            return list;
        }

        /// <summary>一行摘要（给结算日志用；没有账时返回 null，别刷空行）</summary>
        public static string Describe()
        {
            if (!Any) return null;
            int unassigned = 0;
            foreach (KeyValuePair<string, int> kv in _unassignedKills) unassigned += kv.Value;
            return string.Format("逐人账本：真实击杀 {0}（含未绑定 {1}）｜真死 {2}｜打晕 {3}｜无击杀者 {4}｜非士兵击杀 {5}",
                RealKillTotal, unassigned, _dead.Count, _wounded.Count, NoKillerTotal, SkipNonSoldierTotal);
        }
    }
}
