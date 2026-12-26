using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院忠诚度修正：把荣军院的「驻军 + 护民队」总兵力折算成
    /// **所属大型定居点（城镇 / 城堡）的忠诚度每日修正**。
    ///
    /// 规则（维护者拍板）：
    ///   · 每 **100** 人 +1，向下取整；同一大型定居点下各荣军院**求和后封顶 +6**。
    ///   · 显示名固定为「驻军与护民队」（由 `MeritSettlementLoyaltyModel` 写进明细）。
    ///
    /// 【为什么必须缓存 —— 性能硬约束，别想着去掉】
    ///   `SettlementLoyaltyModel.CalculateLoyaltyChange` 会被 UI **每次刷新 / 每帧**调用
    ///   （管理城镇面板的 `RefreshTownManagementStats`、忠诚度提示框都会调），
    ///   而统计人数必须走 `MeritHallGarrisonService.CountGarrison` + `MeritHallEscortService.CountEscortTotal`，
    ///   后两者内部**遍历 `MobileParty.All`**（O(全部部队)）⇒ 每次调用真算会直接拖慢游戏。
    ///   忠诚度本身就是**每日结算**的量 ⇒ 按游戏日缓存语义完全正确：
    ///     · 日期变了 → 自动重建；
    ///     · 荣军院建 / 撤 / 迁（`Invalidate()`）→ 立即失效重建，当天的面板马上正确。
    ///
    /// ⚠️ 本类**只读、无副作用**：不碰任何游戏状态，只统计与缓存。
    /// ⚠️ 静态缓存跨战役会残留 ⇒ `MeritCampaignBehavior.OnNewGame` 必须调 `Clear()`。
    /// </summary>
    public static class MeritHallLoyaltyService
    {
        /// <summary>每多少人加 1 点忠诚度修正</summary>
        public const int TroopsPerPoint = 100;

        /// <summary>同一大型定居点的修正上限（维护者拍板：最多 +6，不影响平衡）</summary>
        public const int MaxBonus = 6;

        /// <summary>明细里显示的名字（纯中文，禁止 Markdown 记号）</summary>
        public const string BonusDisplayName = "驻军与护民队";

        // ───────────────────────── 缓存 ─────────────────────────

        /// <summary>镇 id → 已封顶的忠诚度修正</summary>
        private static Dictionary<string, int> _bonusCache = new Dictionary<string, int>();

        /// <summary>镇 id → 原始兵数合计（日志与排查用）</summary>
        private static Dictionary<string, int> _troopCache = new Dictionary<string, int>();

        /// <summary>缓存对应的游戏日（-1 = 还没算过）</summary>
        private static int _cacheDay = -1;

        /// <summary>强制失效标记（荣军院增删改时置位）</summary>
        private static bool _dirty = true;

        /// <summary>上一次重建的日期是否可用（日期取不到时退回"每次重建"）</summary>
        private static bool _dayUsable = true;

        /// <summary>让缓存立即失效（荣军院建 / 撤 / 迁、新战役时调用）</summary>
        public static void Invalidate()
        {
            _bonusCache = new Dictionary<string, int>();
            _troopCache = new Dictionary<string, int>();
            _cacheDay = -1;
            _dirty = true;
        }

        /// <summary>新战役：清空缓存与标记（静态字段不随战役重置）</summary>
        public static void Clear()
        {
            Invalidate();
        }

        // ───────────────────────── 对外查询 ─────────────────────────

        /// <summary>
        /// 取某个大型定居点（城镇 / 城堡）当前的忠诚度修正。
        /// 没有荣军院绑到它、或兵数不足 100 ⇒ 返回 0。
        /// ⚠️ 内部已 try-catch，**永远不抛异常**（模型里抛异常会把整个忠诚度界面打空）。
        /// </summary>
        public static int GetLoyaltyBonus(Town town)
        {
            int troops;
            return GetLoyaltyBonus(town, out troops);
        }

        /// <summary>同上，并带出用于计算该修正的原始兵数（日志用）</summary>
        public static int GetLoyaltyBonus(Town town, out int troops)
        {
            troops = 0;
            try
            {
                if (town == null || town.Settlement == null) return 0;
                // ⭐【荣军院功能总开关】关闭时忠诚度修正恒为 0（顺带停掉缓存重建，UI 每帧调用也只走这里）
                if (!MeritModSettings.HallSystemOn) return 0;

                EnsureFresh();

                string id = town.Settlement.StringId;
                if (string.IsNullOrEmpty(id)) return 0;

                int bonus;
                if (!_bonusCache.TryGetValue(id, out bonus)) return 0;
                _troopCache.TryGetValue(id, out troops);
                return bonus;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallLoyaltyService.GetLoyaltyBonus 异常", ex);
                troops = 0;
                return 0;
            }
        }

        // ───────────────────────── 重建 ─────────────────────────

        private static void EnsureFresh()
        {
            if (!_dayUsable)
            {
                // 日期取不到（理论上只会在极早的加载期发生）⇒ 每次重建，牺牲性能换正确性
                Rebuild();
                return;
            }

            int today = GetTodaySafe();
            if (!_dirty && _cacheDay == today && today >= 0) return;

            Rebuild();
            _cacheDay = today;
            _dirty = false;
        }

        private static int GetTodaySafe()
        {
            try { return MeritDataManager.GetCurrentDay(); }
            catch (Exception ex)
            {
                if (_dayUsable)
                {
                    _dayUsable = false;
                    MeritDebug.Log("荣军院", "[忠诚] 取当前游戏日失败，忠诚度缓存退化为每次重建：" + ex.Message);
                }
                return -1;
            }
        }

        /// <summary>
        /// 全量重建：逐座荣军院取「驻军 + 护民队」人数，按所属大型定居点汇总，再封顶。
        /// </summary>
        private static void Rebuild()
        {
            _bonusCache = new Dictionary<string, int>();
            _troopCache = new Dictionary<string, int>();

            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                // ① 逐村统计，按「所属大型定居点」累加
                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement village = null;
                    try { village = Settlement.Find(rec.SettlementId); } catch { }

                    if (village == null)
                    {
                        MeritDebug.Log("荣军院", string.Format("[忠诚] {0} 找不到定居点，本次跳过", rec.SettlementId));
                        continue;
                    }
                    if (village.Village == null)
                    {
                        MeritDebug.Log("荣军院", string.Format("[忠诚] {0} 不是村庄（荣军院只应建在村庄上），本次跳过",
                            rec.SettlementId));
                        continue;
                    }

                    Settlement bound = village.Village.Bound;
                    if (bound == null)
                    {
                        MeritDebug.Log("荣军院", string.Format("[忠诚] {0} 没有所属大型定居点（Village.Bound 为 null），本次跳过",
                            rec.SettlementId));
                        continue;
                    }

                    int garrison = MeritHallGarrisonService.CountGarrison(village);
                    // ⚠️ 护民队**必须用名义总兵力**：它基本常年外派在村民队伍里护航，
                    //   只看自己 roster 的话 `CountEscort` 常年是 0 或零头（维护者  指出）。
                    int escortHere = MeritHallEscortService.CountEscort(village);
                    int escortLent = MeritHallEscortDispatchBehavior.CountLent(village.StringId);
                    int escort = escortHere + escortLent;
                    int total = garrison + escort;

                    if (total <= 0)
                    {
                        MeritDebug.Log("荣军院", string.Format("[忠诚] {0} 驻军=0 护民队=0，不计入 {1} 的忠诚度修正",
                            village.StringId, bound.StringId));
                        continue;
                    }

                    int old;
                    _troopCache.TryGetValue(bound.StringId, out old);
                    _troopCache[bound.StringId] = old + total;

                    MeritDebug.Log("荣军院", string.Format(
                        "[忠诚] {0}（驻军 {1} + 护民队 {2}[留守 {3} + 外派 {4}] = {5}）计入 {6}",
                        village.StringId, garrison, escort, escortHere, escortLent, total, bound.StringId));
                }

                // ② 汇总封顶：向下取整，最多 MaxBonus
                foreach (KeyValuePair<string, int> kv in _troopCache)
                {
                    int raw = kv.Value / TroopsPerPoint;
                    int bonus = raw > MaxBonus ? MaxBonus : raw;
                    if (bonus <= 0) continue;

                    _bonusCache[kv.Key] = bonus;

                    string owner = "?";
                    try
                    {
                        Settlement t = Settlement.Find(kv.Key);
                        if (t != null && t.Town != null && t.OwnerClan != null && t.OwnerClan.Name != null)
                            owner = t.OwnerClan.Name.ToString();
                    }
                    catch { }

                    MeritDebug.Log("荣军院", string.Format(
                        "[忠诚] {0} 驻军+护民队={1} → 忠诚度 +{2}（{3}/{4} 向下取整，上限 {5}，户主={6}）",
                        kv.Key, kv.Value, bonus, kv.Value, TroopsPerPoint, MaxBonus, owner));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallLoyaltyService.Rebuild 异常", ex);
                _bonusCache = new Dictionary<string, int>();
                _troopCache = new Dictionary<string, int>();
            }
        }
    }
}
