using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【酒馆岗位增益】—— 四个**手动岗位**各自给什么好处，全项目唯一出口。
    ///
    /// 【为什么要有这一层】此前四个手动岗位（老板/乐师/佣兵/侍女）**只有站位、没有任何数值作用**
    ///   ⇒ 派人当岗位 = 白占一个头人栏位（岗位与头人栏位互斥），理性玩家永远不会去派。
    ///   维护者定案：给每个岗位一条增益，让「派人当岗位」变成真正的取舍。
    ///
    /// 【四条增益（维护者定案）】
    ///   · **老板**：该院酒馆日收入 **+15%**（`MeritTavernIncomeService` 里乘上去）
    ///   · **乐师**：荣军院所在村庄 **户数 +2/天**（走 `SettlementProsperityModel.CalculateHearthChange`，
    ///     与忠诚度同一套「模型接链 + Add 一行」的做法）
    ///   · **佣兵**：**按角色等级、每级 10 第纳尔/天**（进家族财务，一条「佣兵津贴」）
    ///   · **赌客**：**每天随机一次 −100 ~ +100 第纳尔**（进家族财务，一条「赌桌盈亏」），当天结果**缓存**
    ///   · **侍女**：该院酒馆日收入 **+10%**（与老板同一种**独立乘数**）；她从「工作人员」里摘出，免得一人两份
    ///   · **顾客**：不加（纯人气）
    ///
    /// 【三条硬约束（改之前必读）】
    ///   1. **老板与加班的倍率不叠加**：`GetTavernkeeperMultiplier` 只返回 1 或 1.15，调用方乘一次。
    ///   2. **赌客必须按天缓存**：`MeritClanFinanceModel.CalculateClanIncome` 会被 UI **每帧**调用，
    ///      现场掷骰子会导致「面板刷新一次金额变一次」。⇒ 掷骰只在 `RollGamblerDaily`（每日 tick），
    ///      查询方 `GetGamblerDailyResult` **纯读缓存**、当天没掷过就是 0。
    ///   3. **岗位占用的唯一判据**是 `MeritHallTavernService.GetRoleHolder`（只认驻留本院的侍从，
    ///      空位由原生 NPC 顶班不算）。⛔ 不要在这里另写一套遍历。
    /// </summary>
    public static class MeritTavernRoleService
    {
        public const string LogTag = "酒馆岗位";

        /// <summary>老板：该院酒馆日收入加成（百分比，维护者定 15）</summary>
        public const int TavernkeeperIncomeBonusPct = 15;

        /// <summary>侍女：该院酒馆日收入加成（百分比，与老板同一种乘数）</summary>
        public const int WenchIncomeBonusPct = 10;

        /// <summary>佣兵：每级角色等级每天给多少第纳尔（维护者定 10）</summary>
        public const int MercenaryGoldPerLevel = 10;

        /// <summary>乐师：荣军院村庄每天多长多少户（维护者定 2）</summary>
        public const int MusicianHearthPerDay = 2;

        /// <summary>赌客：每天随机收支的绝对值上限（维护者定 100）</summary>
        public const int GamblerMaxAbsGold = 100;

        /// <summary>赌客明细里那一行的名字（纯中文，禁止 Markdown 记号；面板会原样显示）</summary>
        public const string GamblerIncomeText = "荣军院赌桌盈亏";

        /// <summary>佣兵明细里那一行的名字</summary>
        public const string MercenaryIncomeText = "荣军院佣兵津贴";

        /// <summary>乐师在村庄户数明细里那一行的名字</summary>
        public const string MusicianHearthText = "荣军院乐师";

        // ───────────────────────── 赌客：按天缓存 ─────────────────────────

        private sealed class GamblerRoll
        {
            public int Day;
            public int Amount;
        }

        private static readonly Dictionary<string, GamblerRoll> Rolls = new Dictionary<string, GamblerRoll>();

        /// <summary>换档 / 新战役时清空（否则上一档的赌桌结果会串到新档）。</summary>
        public static void ClearSession()
        {
            Rolls.Clear();
        }

        /// <summary>
        /// 读某院当天的赌桌盈亏（**纯读，不掷骰**）。当天没掷过 ⇒ 0。
        /// ⚠️ 供 `MeritClanFinanceModel` 每帧调用，**绝不能在这里掷骰**。
        /// </summary>
        public static int GetGamblerDailyResult(string hallId, int day)
        {
            if (string.IsNullOrEmpty(hallId)) return 0;
            GamblerRoll r;
            if (!Rolls.TryGetValue(hallId, out r) || r == null) return 0;
            return r.Day == day ? r.Amount : 0;
        }

        /// <summary>
        /// 每日 tick 统一掷骰（每院每天一次）+ 屏幕提示。
        /// ⚠️ 只在**有赌客当值**的院掷；没有赌客的院不产生任何数字，也不打日志（避免每天刷屏）。
        /// </summary>
        public static void RollGamblerDaily(int day)
        {
            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                int total = 0;
                int tables = 0;
                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                    if (Rolls.ContainsKey(rec.SettlementId))
                    {
                        GamblerRoll old = Rolls[rec.SettlementId];
                        if (old != null && old.Day == day) continue;   // 当天已掷过（幂等）
                    }

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    bool hasGambler = false;
                    try { hasGambler = MeritHallTavernService.GetRoleHolder(s, MeritHallTavernRole.Gambler) != null; } catch { }
                    if (!hasGambler) continue;

                    // ⚠️ 用 MBRandom（跟着存档的随机流）而不是 System.Random：后者会让读档重掷出不同结果。
                    int amount = TaleWorlds.Core.MBRandom.RandomInt(-GamblerMaxAbsGold, GamblerMaxAbsGold + 1);
                    Rolls[rec.SettlementId] = new GamblerRoll { Day = day, Amount = amount };
                    total += amount;
                    tables++;
                }

                if (tables > 0)
                {
                    string sign = total >= 0 ? "+" : "";
                    MeritModSubModule.LogInfo(string.Format(
                        "[{0}] {1} 张赌桌结算：今日净 {2}{3} 第纳尔（单桌 ±{4} 内）",
                        LogTag, tables, sign, total, GamblerMaxAbsGold));
                    try
                    {
                        InformationManager.DisplayMessage(new InformationMessage(string.Format(
                            "荣军院赌桌今天{0}{1} 第纳尔（{2} 桌）", total >= 0 ? "收入" : "亏损", Math.Abs(total), tables)));
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTavernRoleService.RollGamblerDaily异常", ex);
            }
        }

        // ───────────────────────── 各岗位的查询 ─────────────────────────

        /// <summary>该院该岗位现在有没有人当值。唯一判据转调 `MeritHallTavernService`。</summary>
        public static bool HasRole(Settlement hall, MeritHallTavernRole role)
        {
            try { return MeritHallTavernService.GetRoleHolder(hall, role) != null; }
            catch { return false; }
        }

        /// <summary>老板带来的酒馆收入倍率：有人当值 1.15，否则 1.00（**唯一出口，调用方只乘一次**）。</summary>
        public static float GetTavernkeeperMultiplier(Settlement hall)
        {
            if (!HasRole(hall, MeritHallTavernRole.Tavernkeeper)) return 1f;
            return 1f + TavernkeeperIncomeBonusPct / 100f;
        }

        /// <summary>侍女带来的酒馆收入倍率：有人当值 1.10，否则 1.00（**唯一出口，调用方只乘一次**）。</summary>
        public static float GetWenchMultiplier(Settlement hall)
        {
            if (!HasRole(hall, MeritHallTavernRole.Wench)) return 1f;
            return 1f + WenchIncomeBonusPct / 100f;
        }

        /// <summary>该院佣兵当值者的日津贴（等级 × 10）；没人当值 ⇒ 0。</summary>
        public static int GetMercenaryDailyGold(Settlement hall)
        {
            try
            {
                SquireInfo info = MeritHallTavernService.GetRoleHolder(hall, MeritHallTavernRole.Mercenary);
                if (info == null) return 0;
                Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                if (hero == null) return 0;
                int lv = hero.Level;
                if (lv < 1) lv = 1;
                return lv * MercenaryGoldPerLevel;
            }
            catch { return 0; }
        }

        /// <summary>该院乐师给村庄的每日户数加成（没人当值 ⇒ 0）。</summary>
        public static int GetMusicianHearthBonus(Settlement hall)
        {
            return HasRole(hall, MeritHallTavernRole.Musician) ? MusicianHearthPerDay : 0;
        }

        /// <summary>
        /// 【每日增益汇总】把当天**真实生效**的头人与岗位增益打一行永久日志（不受调试开关门控）。
        /// 目的：维护者能一眼对照「我派了人，增益到底吃到了没有」——
        /// 平民头人 ⇒ 产业倍率 / 贵族头人 ⇒ 练兵经验 / 四个岗位各自的贡献。
        /// ⚠️ 全零时**不打**（没派人的院不该每天刷一条空话）。
        /// </summary>
        public static void LogDailyBenefits()
        {
            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                int hallCount = 0, commoner = 0, noble = 0, stationed = 0, keeper = 0, musician = 0, merc = 0, gambler = 0;
                int day = 0;
                try { day = MeritDataManager.GetCurrentDay(); } catch { }

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;
                    hallCount++;
                    commoner += MeritHallManager.CountCommonerHeadmen(s);
                    noble += MeritHallManager.CountNobleHeadmen(s);
                    stationed += MeritHallStationService.CountStationedAll(s);
                    if (HasRole(s, MeritHallTavernRole.Tavernkeeper)) keeper++;
                    if (HasRole(s, MeritHallTavernRole.Musician)) musician++;
                    merc += GetMercenaryDailyGold(s);
                    gambler += GetGamblerDailyResult(rec.SettlementId, day);
                }

                if (hallCount == 0) return;
                if (commoner == 0 && noble == 0 && stationed == 0 && keeper == 0 && musician == 0 && merc == 0 && gambler == 0) return;

                float mult = commoner > 0 ? 1f + 0.10f * commoner : 1f;
                float tavernMult = 1f;   // 只由职位增益构成（人头增益已被维护者取消）
                MeritModSubModule.LogInfo(string.Format(
                    "[{0}] {1} 院｜驻留 {2} 人 ⇒ 酒馆 ×{3:F2}｜平民头人 {4} ⇒ 产业 ×{5:F2}｜贵族 {6} ⇒ 练兵 {7} 经验/天｜老板 {8} 院｜乐师 {9} 院（户数 +{10}/天）｜佣兵 {11} 金/天｜赌客今日 {12:+#;-#;0}",
                    LogTag, hallCount, stationed, tavernMult, commoner, mult, noble, noble * MeritHallTroopTraining.XpPerNobleDaily,
                    keeper, musician, musician * MusicianHearthPerDay, merc, gambler));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritTavernRoleService.LogDailyBenefits异常", ex);
            }
        }

        // ───────────────────────── 面板悬浮说明 ─────────────────────────

        /// <summary>
        /// 岗位的增益说明文本（玩家可见，禁 Markdown 记号）。
        /// ⚠️ **面板当前不使用它**：Gauntlet 的 `Widget` 没有 `HintText` 属性（悬浮提示做不了），
        ///    面板实际显示的是 `TavernPanelVM.RoleBenefitHint` 那块固定文字。
        ///    本方法保留给对话 / 后续 UI 复用 —— 改数字时两处要一起改。
        /// </summary>
        public static string GetRoleHint(MeritHallTavernRole role)
        {
            switch (role)
            {
                case MeritHallTavernRole.Tavernkeeper:
                    return "老板：该荣军院酒馆日收入 +" + TavernkeeperIncomeBonusPct + "%";
                case MeritHallTavernRole.Wench:
                    return "侍女：该荣军院酒馆日收入 +" + WenchIncomeBonusPct + "%";
                case MeritHallTavernRole.Musician:
                    return "乐师：荣军院所在村庄每天多长 " + MusicianHearthPerDay + " 户";
                case MeritHallTavernRole.Mercenary:
                    return "佣兵：每天按角色等级给津贴，每级 " + MercenaryGoldPerLevel + " 第纳尔";
                case MeritHallTavernRole.Gambler:
                    return "赌客：每天随机一次收支，单院在 ±" + GamblerMaxAbsGold + " 第纳尔以内（系统随机安排）";
                case MeritHallTavernRole.Customer:
                    return "顾客：只是坐在酒馆里，没有额外收益（系统随机安排）";
                default:
                    return "";
            }
        }
    }
}
