using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄原生产出 · 贮藏处复制】维护者  口径：
    ///   荣军院村庄产出时，**贮藏处额外再收一份完全相同的产出**；
    ///   而**村民库房（`Settlement.ItemRoster`）那份照旧保留** —— 不减少、不覆盖、不改数量。
    ///
    /// 【为什么走事件、而不是打 Harmony 补丁】
    ///   原生 `VillageGoodProductionCampaignBehavior` 把货加进 `village.Owner.ItemRoster` 之后，
    ///   自己会**主动派发** `OnItemProduced(item, settlement, count)`
    ///   （反编译实证：v1.4 的 `TickGoodProduction` 167-168 行 / `TickFoodProduction` 198-199 行，
    ///     v1.3 行号相同）。
    ///   ⇒ 直接监听它就能拿到「原生这一份到底产了多少」，**不需要 Harmony，也绝不能自己重算产量**：
    ///     重算会二次消耗 `MBRandom`，把全局随机数流带偏（同一天后面所有随机结果都会变），风险极大。
    ///
    /// 【派发点全清单（v1.3 / v1.4 反编译实证，两版完全一致，共 5 处）】
    ///   · `VillageGoodProductionCampaignBehavior:168` 村庄货物生产 → `village.Owner.Settlement` ✅要
    ///   · `VillageGoodProductionCampaignBehavior:199` 村庄食物生产 → `village.Owner.Settlement` ✅要（每次 x1）
    ///   · `NavalFishingCampaignBehaviour:30`          海战DLC 捕鱼 → 同样是村庄 ✅要
    ///     （没装海战 DLC 时该类型不存在，与本类无耦合，不会因此报错）
    ///   · `WorkshopsCampaignBehavior:671 / :769`       作坊生产 → `workshop.Settlement`（**城镇**）❌不要
    ///   ⇒ 用 `settlement.Village != null` 一步筛掉作坊那两处。
    ///
    /// ⚠️ 分工说明（别和 `MeritHallManager.ProduceDaily` 搞混）：
    ///   · 本类  = **村庄原生**产出 → 复制一份进贮藏处（村民那份不动）
    ///   · ProduceDaily = 荣军院**自己的产业**产出 → 进贮藏处
    ///   两者互不干涉，同一天会各写各的。
    ///
    /// ⚠️ 无递归风险：`ItemRoster.AddToCounts` 本身**不派发**任何事件
    ///   （派发是原生代码显式调用的），所以本类往 `Stash` 加货不会被自己再触发一次。
    /// ⚠️ 不影响原生容量门控：原生 `TickProductions` 判断的是 `ItemRoster` 总量 < 仓库容量 x1.5；
    ///   本类只写 `Stash`、**一个字节都不动 ItemRoster**，所以"村子仓库满了就不生产"的原生逻辑原样保留。
    /// </summary>
    internal sealed class MeritHallVillageOutputCopyBehavior : CampaignBehaviorBase
    {
        /// <summary>
        /// 当日累计的复制量，键 = "settlementId|itemId"，值 = 累计份数。
        /// ⚠️ 为什么必须累计：村庄**食物**生产是「每次 x1、一天循环几十次」地派发事件的，
        ///   逐条打日志会把 rgl_log 刷爆（荣军院一天就能刷几十行），所以按物品合并成一条再吐。
        /// </summary>
        private static readonly Dictionary<string, int> PendingCopies = new Dictionary<string, int>();

        /// <summary>
        /// 【新开战役必须清】静态累计字典，键里带**旧档的 settlementId**，
        /// 同进程换档不清会污染新档的日志汇总（虽不影响产量，但会打出莫名其妙的村名）。
        /// 由 `MeritCampaignBehavior.OnNewGame` 调用。正常跑时每天也会自己清一次。
        /// </summary>
        public static void Clear()
        {
            try { PendingCopies.Clear(); }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallVillageOutputCopy.Clear异常", ex); }
        }

        public override void RegisterEvents()
        {
            CampaignEvents.OnItemProducedEvent.AddNonSerializedListener(this, OnItemProduced);
            // 汇总吐日志的时机（每天一次）
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTickFlush);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>
        /// 原生村庄产出时被调用。三道门：只认村庄 → 只认荣军院 → 写贮藏处。
        /// 任一环节不满足就**直接返回**（普通村庄一如既往，一个字节都不动）。
        /// </summary>
        private void OnItemProduced(ItemObject item, Settlement settlement, int count)
        {
            try
            {
                if (item == null || settlement == null || count <= 0) return;

                // 【门1】只认**村庄**：作坊（WorkshopsCampaignBehavior）派发时传的是城镇 Settlement，
                //        它的 Village 为 null，这里一步挡掉。
                if (settlement.Village == null) return;

                // 【门2】只认**荣军院**村庄；其余村庄（含所有原生村子）完全不受影响。
                if (!MeritHallManager.IsMeritHall(settlement)) return;

                // 【门3】写进荣军院贮藏处 —— 村民库房 ItemRoster 原封不动
                // ⚠️ `ItemRoster` 的类型全名是 TaleWorlds.CampaignSystem.Roster.ItemRoster
                //    （**不是** TaleWorlds.Core —— 那里只有 ItemObject / ItemRosterElement）。
                TaleWorlds.CampaignSystem.Roster.ItemRoster stash = settlement.Stash;
                if (stash == null) return;
                stash.AddToCounts(item, count);

                string key = settlement.StringId + "|" + item.StringId;
                int old;
                PendingCopies.TryGetValue(key, out old);
                PendingCopies[key] = old + count;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallVillageOutputCopy.OnItemProduced异常", ex);
            }
        }

        /// <summary>
        /// 每日把上一批复制量汇总打出来（可检索关键字 = `[原产复制]`）。
        /// ⚠️ 这里只打日志、不发物资 —— 正主在上面的 OnItemProduced 里已经写完了。
        /// </summary>
        private void OnDailyTickFlush()
        {
            try
            {
                if (PendingCopies.Count == 0) return;

                foreach (KeyValuePair<string, int> kv in PendingCopies)
                {
                    MeritDebug.Log("荣军院", string.Format(
                        "[原产复制] {0} 贮藏处额外补入 x{1}（村庄原生产出的复制品，村民库房未动）",
                        kv.Key, kv.Value));
                }
                PendingCopies.Clear();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallVillageOutputCopy.OnDailyTickFlush异常", ex);
            }
        }
    }
}
