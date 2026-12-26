using System;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院**酒馆收入**（，维护者定案）。
    ///
    /// ⚠️ 命名：本类是「算酒馆每天赚多少钱」，与 `MeritHallTavernService`（**打开酒馆场景**的那个）
    ///   是两回事 —— 起名时撞过一次车，故此处刻意用 Income 区分，两者不要混。
    ///
    /// ⚠️ 本类**只算不给钱**，是纯函数 —— 调用方是 `MeritClanFinanceModel.CalculateClanIncome`，
    ///   而那个方法会被 UI **反复调用**（每次打开家族财务面板/刷新提示都会调）。
    ///   在那里给钱必然重复给；正确做法是把金额加进 `ExplainedNumber`，
    ///   由原生按 `收入 − 支出` 统一结算入账，同时自动出现在「大地图金额汇总」里。
    ///
    /// 【公式（维护者拍板）】
    ///   · 基础：村庄户数（`Village.Hearth`）× 1 第纳尔/户
    ///   · ⚠️ **没有「工作人员人头加成」**：维护者定「取消工作人员的增益」——
    ///     住几个人不影响酒馆收入（`workers` 只作日志统计）。
    ///   · 职位增益（各自独立，只乘/加一次）：老板 **+15%**、侍女 **+10%**、乐师 户数+2、佣兵 等级×10、赌客 ±100
    ///   · 日收入 = 户数 × 1 × 老板倍率 × 侍女倍率
    ///   例：500 户、有老板有侍女 ⇒ 500 × 1.15 × 1.10 ≈ 633 第纳尔/天
    ///   · 村庄状态非正常（被劫掠/烧毁）⇒ **归零**（与原生村庄收入口径一致）
    ///   · **不参与**原生的收入平滑（`RevenueSmoothenFraction`），数字直观
    /// ⚠️ 别在这里恢复"每工作人员 +10%"：那条已被维护者明确取消。
    /// </summary>
    internal static class MeritTavernIncomeService
    {
        /// <summary>每户人家的基础日收入（第纳尔）</summary>
        public const int GoldPerHearth = 1;

        /// <summary>~~每名工作人员的加成~~（维护者已取消「工作人员增益」整条机制，故不设此常量）</summary>

        /// <summary>算该荣军院酒馆的日收入（0 表示没有收入 / 村庄状态异常）</summary>
        public static int GetDailyIncomeFor(Settlement s, out int hearths, out int workers)
        {
            hearths = 0;
            workers = 0;
            if (s == null || s.Village == null) return 0;

            // 村庄被打/被烧的时候酒馆自然没生意
            try
            {
                if (s.Village.VillageState != Village.VillageStates.Normal) return 0;
            }
            catch { return 0; }

            int h = 0;
            try { h = (int)s.Village.Hearth; } catch { }
            if (h <= 0) return 0;

            int w = 0;
            // ⚠️ 维护者定（口径）：**取消工作人员的增益** —— 不是"职位不算工作人员"。
            //    「每工作人员 +10%」这条整个不再参与计算；酒馆收入只由**职位增益**决定
            //    （老板 +15% / 侍女 +10%；乐师走户数、佣兵与赌客走家族财务）。
            //    `workers` 现在只是**统计信息**（日志里显示本院住了几个人），不进倍率。
            try { w = MeritHallStationService.CountStationedAll(s); } catch { }

            hearths = h;
            workers = w;

            float mult = 1f;
            // ⭐ 老板 +15%、侍女 +10%：两个岗位各给一个**独立乘数**，都只在这里乘一次。
            //   ⚠️ 岗位占用只认 `MeritHallTavernService.GetRoleHolder`（经 MeritTavernRoleService），
            //      别在这里另写一套遍历。
            try { mult *= MeritTavernRoleService.GetTavernkeeperMultiplier(s); } catch { }
            try { mult *= MeritTavernRoleService.GetWenchMultiplier(s); } catch { }
            int income = (int)Math.Round(h * (float)GoldPerHearth * mult);
            return income > 0 ? income : 0;
        }
    }
}
