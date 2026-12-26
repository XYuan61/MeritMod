using System;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领收入】—— **纯函数，只算不给钱**（，骑士领 MVP 第二步）。
    ///
    /// ⚠️ 与 `MeritTavernIncomeService` 完全同款的纪律：**本类绝不改钱**。
    ///   · 骑士领的钱是**附庸家族**的钱 —— 原生口径 `Clan.Gold => Leader?.Gold ?? 0`（`Clan.cs:280`）
    ///     ⇒ 收入记在**始祖英雄 `Hero.Gold`** 上；**不进**玩家的 `MeritClanFinanceModel`
    ///     （那个是玩家家族的收入模型，且会被 UI 反复调用 ⇒ 在那里给钱必然重复给）；
    ///   · 给钱只在 `VassalEstateDailyService.DailyTick()` 里做，**一天一次**。
    ///
    /// 【两项收入口径（ 维护者拍板）】
    ///   ① **小酒馆** = 户数 × `VassalTavernIncomeRatio`（默认 0.5 = 荣军院酒馆的一半）。
    ///      荣军院那边还有"每名工作人员 +10%"，骑士领没有头人/侍女概念 ⇒ 这里不加。
    ///   ② **村庄税收分成** = **凭空口径**（维护者选 B）：
    ///      按 `户数 × VassalTaxBasePerHearth`（默认 2）估算该村"一天的基础税收"，附庸拿
    ///      `VassalTaxShareRatio`（默认 20%）。
    ///      ⚠️⚠️ **既不读也不动 `Village.TradeTaxAccumulated`** —— 那份累积由原生
    ///      `DefaultClanFinanceModel.CalculateClanIncome` 每日按 `RevenueSmoothenFraction()` 平滑取走
    ///      （`DefaultClanFinanceModel.cs:472-488`），我们伸手进去等于抢原领主（可能是玩家自己）的钱，
    ///      且"我们的 tick 与原生结算谁先谁后"不可控 ⇒ 数值会在 0~一天量之间抖动。
    ///      选择凭空口径 = 零副作用、不与原生/其它 mod 抢钱，代价是数字只是"估算"。
    ///   ③ 村庄被劫掠 / 被烧（`VillageState != Normal`）⇒ **两项都归零**
    ///      （与荣军院酒馆 `MeritTavernIncomeService` 的口径一致）。
    /// </summary>
    internal static class VassalEstateIncomeService
    {
        /// <summary>算该骑士领的**小酒馆**日收入（0 = 没收入 / 村庄状态异常 / 系数为 0）</summary>
        public static int GetTavernIncome(Settlement village, out int hearths)
        {
            hearths = 0;
            if (!TryGetHearths(village, out hearths)) return 0;

            float ratio = MeritModSettings.VassalEstateTavernRatio;
            if (ratio <= 0f) return 0;

            int income = (int)Math.Round(hearths * (double)ratio);
            return income > 0 ? income : 0;
        }

        /// <summary>算该骑士领的**村庄税收分成**日收入（0 = 没收入 / 村庄状态异常 / 系数为 0）</summary>
        public static int GetTaxShareIncome(Settlement village, out int hearths, out int baseTax)
        {
            hearths = 0;
            baseTax = 0;
            if (!TryGetHearths(village, out hearths)) return 0;

            int perHearth = MeritModSettings.VassalEstateTaxBasePerHearth;
            float share = MeritModSettings.VassalEstateTaxShareRatio;
            if (perHearth <= 0 || share <= 0f) return 0;

            baseTax = hearths * perHearth;
            int income = (int)Math.Round(baseTax * (double)share);
            return income > 0 ? income : 0;
        }

        /// <summary>
        /// 骑士领当日总收入（供日结算与面板共用 —— **唯一出口**，别在两处各写一份加法）。
        /// `note` = 0 收入时的原因说明（正常结算时为空串），直接进日志/面板。
        /// </summary>
        public static int GetDailyTotal(Settlement village, out int tavern, out int tax, out int hearths, out string note)
        {
            tavern = 0;
            tax = 0;
            hearths = 0;
            note = "";

            if (village == null || village.Village == null)
            {
                note = "村庄不存在";
                return 0;
            }

            // 村庄状态：被劫掠 / 被烧 ⇒ 没生意也没税收
            try
            {
                if (village.Village.VillageState != Village.VillageStates.Normal)
                {
                    note = "村庄状态：" + village.Village.VillageState.ToString();
                    return 0;
                }
            }
            catch
            {
                note = "村庄状态读取失败";
                return 0;
            }

            try { hearths = (int)village.Village.Hearth; } catch { hearths = 0; }
            if (hearths <= 0)
            {
                note = "该村户数为 0";
                return 0;
            }

            int baseTax;
            tavern = GetTavernIncome(village, out hearths);
            tax = GetTaxShareIncome(village, out hearths, out baseTax);

            if (tavern <= 0 && tax <= 0) note = "两项系数均为 0（MCM 可调）";
            return tavern + tax;
        }

        /// <summary>
        /// 取户数：村庄对象在 + 状态正常 + 户数 &gt; 0 才算数。
        /// ⚠️ 用 `out` 回填，**绝不抛异常**（面板会在刷新时反复调本类）。
        /// </summary>
        private static bool TryGetHearths(Settlement village, out int hearths)
        {
            hearths = 0;
            if (village == null || village.Village == null) return false;

            try
            {
                if (village.Village.VillageState != Village.VillageStates.Normal) return false;
            }
            catch { return false; }

            try { hearths = (int)village.Village.Hearth; } catch { hearths = 0; }
            return hearths > 0;
        }
    }
}
