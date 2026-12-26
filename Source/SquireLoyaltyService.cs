using System;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【侍从 · 绝对忠诚】（⭐  **计划书 T5**，依据 `_内容设计规范.md` §4.1）
    ///
    /// 规则（维护者原话：「侍从是领主手下由士兵层层晋升而来的私卫亲兵，所以**绝对忠诚**，关系修正默认拉满」）：
    ///   · 侍从与主家族的关系**恒为 100**，**没有任何背叛 / 离开 / 被挖走的分支**；
    ///   · ⚠️ 只在**晋升时设一次**是**不够的**（原生事件仍会改动关系）⇒ 必须有**唯一出口 + 每日纠偏**；
    ///   · ⚠️ 纠偏**只进每日 tick**（`Campaign.Tick` 每帧调 = 白烧 CPU，规范 §八 第 3 条明确禁止）。
    ///
    /// 【唯一出口】`GetRelation(squire, toward)`：侍从血统一律返回 100，其余走原生。
    ///   ⇒ 想让"侍从对谁多亲"这类判断也吃绝对忠诚，**统一走这里**，⛔ 别在别处直接 `hero.GetRelation`。
    ///
    /// 【为什么不是每帧】关系只在原生事件（战斗、对话、任务、饥荒…）里变化，**一天纠一次足够了**；
    ///   而且 `SetPersonalRelation` 会写英雄对象 ⇒ 高频调既不必要也不安全。
    /// </summary>
    internal static class SquireLoyaltyService
    {
        /// <summary>日志标签（搜 `[忠诚]`）</summary>
        public const string LogTag = "忠诚";

        /// <summary>绝对忠诚的定值（满关系）</summary>
        public const int LoyaltyValue = 100;

        /// <summary>
        /// ⭐ **唯一出口**：侍从与某人的关系。侍从血统一律 100；非侍从走原生。
        /// ⚠️ 判据用 `SquireManager.IsSquire`（项目唯一判据），⛔ 不许手写 `StringId` 前缀。
        /// </summary>
        public static int GetRelation(Hero squire, Hero toward)
        {
            if (squire == null || toward == null) return 0;
            try
            {
                if (SquireManager.IsSquire(squire)) return LoyaltyValue;
                return squire.GetRelation(toward);
            }
            catch { return 0; }
        }

        /// <summary>该英雄是否已达到绝对忠诚（= 不需要纠偏）</summary>
        public static bool IsLoyal(Hero squire)
        {
            if (squire == null) return true;
            try
            {
                Hero player = Hero.MainHero;
                if (player == null) return true;              // 没有玩家 ⇒ 这一局不用纠
                if (!SquireManager.IsSquire(squire)) return true;
                return squire.GetRelation(player) >= LoyaltyValue
                    && player.GetRelation(squire) >= LoyaltyValue;
            }
            catch { return true; }                            // 取不到就当作"不用纠"，绝不反复抛
        }

        /// <summary>
        /// 立即把某个侍从的关系拉满（**单向幂等**：已经满是 no-op）。
        /// 用在：晋升后、读档后补一次、以及每日巡检。返回是否真的改过。
        /// </summary>
        public static bool EnsureLoyalty(Hero squire)
        {
            if (squire == null) return false;
            try
            {
                Hero player = Hero.MainHero;
                if (player == null) return false;
                if (!SquireManager.IsSquire(squire)) return false;

                bool changed = false;
                if (squire.GetRelation(player) < LoyaltyValue)
                {
                    squire.SetPersonalRelation(player, LoyaltyValue);
                    changed = true;
                }
                if (player.GetRelation(squire) < LoyaltyValue)
                {
                    player.SetPersonalRelation(squire, LoyaltyValue);
                    changed = true;
                }
                return changed;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "纠偏异常（本侍从跳过）: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 每日巡检：把所有侍从的关系纠回满值。由 `MeritCampaignBehavior.OnDailyTick()` 调（**一天一次**）。
        /// ⚠️ **日志只在真的改过时才打**（热路径纪律的反向：这里一天一次但也不刷屏）；
        ///    并且**只打一行汇总**，不逐人刷。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (Hero.MainHero == null) return;
                var list = SquireManager.Squires;
                if (list == null || list.Count == 0) return;

                int checkedCount = 0, fixedCount = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    SquireInfo info = list[i];
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                    Hero h = null;
                    try { h = MeritDataManager.FindBoundHero(info.HeroStringId); } catch { }
                    if (h == null || !h.IsAlive) continue;    // 阵亡/未加载的不动（阵亡者的关系没有意义）

                    checkedCount++;
                    if (EnsureLoyalty(h)) fixedCount++;
                }

                if (fixedCount > 0)
                    MeritDebug.Log(LogTag, string.Format(
                        "[忠诚] 每日纠偏：检查 {0} 名在役侍从，把 {1} 名的关系拉回 {2}（原生事件改动所致，属正常）",
                        checkedCount, fixedCount, LoyaltyValue));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireLoyaltyService.DailyTick异常", ex);
            }
        }
    }
}
