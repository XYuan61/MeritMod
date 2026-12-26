using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸家族 · 等级 1~3】—— 家族等级**跟随始祖军衔派生** + 升级公告。
    /// （ 立；⭐ ** T2 换血**，依据 `_计划书_侍从体系2.0改造.md` §2.3）
    ///
    /// 【⭐ 现行口径】
    ///   · **家族等级 = 始祖军衔 − 2**（范围 **1~3**）：始祖见习骑士(3) ⇒ 1 级「**村贵族**」、
    ///     熟练骑士(4) ⇒ 2 级「**男爵**」、传奇骑士(5) ⇒ 3 级「**子爵**」（顶点）；
    ///   · ⚠️ **不再按"成员个人战功之和"判定等级**（维护者 ：「家族等级就是你说的跟随」）：
    ///     等阶阈值本身已是 MCM 滑块（侍从 1~5 级），家族这边**再设一套门槛只会两处打架** ⇒ 全部删掉；
    ///   · `FamilyMerit`（= 成员个人战功之和）**仍然每日重算、只增不减**，但**只用于面板展示与纳贡显示**，
    ///     **不再驱动等级**；
    ///   · **只增不减**：`FamilyRank = max(旧值, 派生值)`。始祖阵亡后他的**档案与战功仍在**
    ///     （`MeritScore` 从 `VeteranRecord` 实时算）⇒ 派生值不会回落，天然解决继承问题（无需另记"现任领袖"）；
    ///   · 原生 `Clan.Tier` 同步时**硬钳 ≤ 3**（`SyncNativeTier`）。
    ///
    /// 【战功从哪里取】`: HeroMeritArchiveService.FindRecord(hero).MeritScore` 是 `[JsonIgnore]` **实时计算**属性
    ///   ⇒ 不需要维护任何"战功累加器"；没有档案的成员退回侍从口径 `SquireRank.GetSquireMerit(hero)`。
    ///
    /// ⚠️ **旧五档已退役**（村贵族家 / 骑士家 / 男爵家 / 伯爵家 / 公爵家，阈值 0 / 2万 / 5万 / 12万 / 30万）：
    ///   旧档里 `FamilyRank` 为 4/5 的会被 `EnsureDefaults()` 钳到 3；4 个家族战功 MCM 滑块已删除。
    /// </summary>
    internal static class VassalFamilyRankService
    {
        /// <summary>日志标签（搜 `[家族等级]`）</summary>
        public const string LogTag = "家族等级";

        /// <summary>等级名（下标 = 等级 - 1）—— ⭐  维护者定案三档</summary>
        public static readonly string[] RankNames = { "村贵族", "男爵", "子爵" };

        /// <summary>最高等级（顶点，**硬封 3**）</summary>
        public const int MaxRank = 3;

        // ══════════════════════ 规则（纯函数） ══════════════════════

        /// <summary>侍从军衔（1~5）→ 家族等级（1~3）：`军衔 − 2`，钳到 1~3</summary>
        public static int RankOfSquireRank(int squireRank)
        {
            int r = squireRank - 2;
            if (r < 1) return 1;
            if (r > MaxRank) return MaxRank;
            return r;
        }

        /// <summary>
        /// 该附庸家族应有的等级（= 始祖军衔 − 2）。
        /// ⚠️ 始祖找不到（Hero 丢失）⇒ 退**现任领袖**；两者都没有 ⇒ 1 级（保守，不报错）。
        /// </summary>
        public static int GetRankForVassal(VassalClanRecord rec)
        {
            if (rec == null) return 1;
            int squireRank = 0;
            try
            {
                Hero founder = ResolveFounder(rec);
                if (founder != null) squireRank = SquireRank.GetRank(founder);
            }
            catch { }
            if (squireRank <= 0)
            {
                try
                {
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    Hero leader = clan != null ? clan.Leader : null;
                    if (leader != null) squireRank = SquireRank.GetRank(leader);
                }
                catch { }
            }
            if (squireRank <= 0) return 1;
            return RankOfSquireRank(squireRank);
        }

        /// <summary>取始祖英雄（`FounderHeroId` → 活着的或已阵亡的都算，⚠️ 阵亡者的档案仍算数）</summary>
        private static Hero ResolveFounder(VassalClanRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.FounderHeroId)) return null;
            try
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (h != null && h.StringId == rec.FounderHeroId) return h;
            }
            catch { }
            try
            {
                foreach (Hero h in Hero.DeadOrDisabledHeroes)
                    if (h != null && h.StringId == rec.FounderHeroId) return h;
            }
            catch { }
            return null;
        }

        /// <summary>等级名（越界一律当作 1 级）</summary>
        public static string GetRankName(int rank)
        {
            if (rank < 1 || rank > MaxRank) rank = 1;
            return RankNames[rank - 1];
        }

        /// <summary>下一级的等级名（**已满级返回 null**）—— 面板文案用，不是数字门槛</summary>
        public static string GetNextRankName(int rank)
        {
            if (rank < 1) rank = 1;
            if (rank >= MaxRank) return null;
            return RankNames[rank];
        }

        /// <summary>单个英雄的个人战功（档案口径优先，无档案退回侍从口径）</summary>
        public static int GetHeroMerit(Hero hero)
        {
            if (hero == null) return 0;
            try
            {
                VeteranRecord rec = HeroMeritArchiveService.FindRecord(hero);
                if (rec != null) return rec.MeritScore;
            }
            catch { }
            try { return SquireRank.GetSquireMerit(hero); }
            catch { return 0; }
        }

        /// <summary>
        /// 家族战功 = 家族全体成员的个人战功之和。
        /// ⚠️ **只读遍历 `Clan.Heroes`**（绝不在遍历里增删集合 —— 原生缓存会炸）。
        /// </summary>
        public static int ComputeFamilyMerit(VassalClanRecord rec)
        {
            if (rec == null) return 0;
            int total = 0;
            try
            {
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan != null)
                {
                    // ⭐ 先给成员补档案（策划 §5）：家族战功按档案实时算 ⇒ 没档案的成员战功恒为 0
                    EnsureMemberArchives(clan);

                    foreach (Hero h in clan.Heroes)
                    {
                        if (h == null) continue;
                        total += GetHeroMerit(h);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "家族战功汇总异常（按 0 计）: " + ex.Message);
            }
            return total;
        }

        /// <summary>
        /// 给家族成员补档案（策划 §5：每个成员一份独立档案）—— 走 `HeroMeritArchiveService.EnsureVassalRecord`
        /// （⚠️ **不能**用 `EnsureRecord`：它的门槛 `IsTrackedHero` 只认玩家家族）。返回本次新建条数。
        /// </summary>
        public static int EnsureMemberArchives(Clan clan)
        {
            int created = 0;
            if (clan == null) return 0;
            try
            {
                foreach (Hero h in clan.Heroes)
                {
                    if (h == null || !h.IsAlive) continue;
                    try
                    {
                        if (HeroMeritArchiveService.FindRecord(h) == null
                            && HeroMeritArchiveService.EnsureVassalRecord(h) != null)
                            created++;
                    }
                    catch { }
                }
                if (created > 0)
                    MeritDebug.Log(LogTag, string.Format("[家族等级] {0}：新建家族成员档案 {1} 份", DisplayName(clan), created));
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "补家族成员档案异常: " + ex.Message); }
            return created;
        }

        // ══════════════════════ 每日流程 ══════════════════════

        /// <summary>每日：重算家族战功 → 判定升级 → 同步原生 tier。由 `VassalEstateDailyService` 调（一天一次）。</summary>
        public static void DailyTick()
        {
            try
            {
                List<VassalClanRecord> list = VassalClanManager.PlayerVassals;   // ⚠️  T6：只同步玩家自己的附庸
                if (list == null || list.Count == 0) return;

                foreach (VassalClanRecord rec in new List<VassalClanRecord>(list))
                {
                    if (rec == null || !rec.IsActive) continue;
                    rec.EnsureDefaults();

                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null) continue;   // 家族没了 ⇒ 交给读档体检去作废

                    // ⚠️ 战功只用于**展示**（面板/纳贡），**不再驱动等级**（ T2）
                    int computed = ComputeFamilyMerit(rec);
                    if (computed > rec.FamilyMerit) rec.FamilyMerit = computed;   // ⭐ 只增不减

                    // ⭐ 等级 = 始祖军衔 − 2（只增不减：取旧值与派生值的较大者）
                    int derived = GetRankForVassal(rec);
                    int newRank = derived > rec.FamilyRank ? derived : rec.FamilyRank;
                    if (newRank > rec.FamilyRank)
                    {
                        int oldRank = rec.FamilyRank;
                        rec.FamilyRank = newRank;
                        MeritDebug.Log(LogTag, string.Format(
                            "[家族等级] {0} 晋级：{1} ⇒ {2}（始祖军衔 {3}，第 {4} 天）",
                            DisplayName(rec), GetRankName(oldRank), GetRankName(newRank),
                            SquireRank.GetRankName(derived + 2), (int)CampaignTime.Now.ToDays));
                        try
                        {
                            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                "{0} 已晋为「{1}」（始祖已升到「{2}」）",
                                DisplayName(rec), GetRankName(newRank), SquireRank.GetRankName(derived + 2))));
                        }
                        catch { }
                        SyncNativeTier(clan, newRank);
                    }
                    else
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "[家族等级] {0}：{1}（始祖军衔 {2}；家族战功 {3}，仅展示）",
                            DisplayName(rec), GetRankName(rec.FamilyRank),
                            SquireRank.GetRankName(derived + 2), rec.FamilyMerit));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalFamilyRankService.DailyTick异常", ex);
            }
        }

        /// <summary>
        /// 把自建等级同步进原生 `Clan.Tier`（`Tier` 是 private set ⇒ 反射写 `_tier`，并自己按 `ClanTierModel` 钳制）。
        /// 映射：tier = clamp(MinClanTier + 等级 − 1, Min, Max)。
        /// </summary>
        private static void SyncNativeTier(Clan clan, int rank)
        {
            if (clan == null) return;
            try
            {
                int before = clan.Tier;
                int min = 1, max = 6;
                try
                {
                    var model = Campaign.Current != null ? Campaign.Current.Models.ClanTierModel : null;
                    if (model != null) { min = model.MinClanTier; max = model.MaxClanTier; }
                }
                catch { }

                int want = Math.Max(min, Math.Min(max, min + rank - 1));
                // ⭐  T2：**原生 Tier 硬封 3**（维护者定：家族最高 = 3 档 ⇒ 原生也只到 Tier 3）
                if (want > MaxRank) want = MaxRank;
                var field = typeof(Clan).GetField("_tier",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (field != null)
                {
                    // ⭐ 原生埋点：`Clan._tier` 是反射硬写，且 TitularGovernor / FiefAdministration 也在写它
                    MeritModNativeCrashGuard.MarkNativeStep("VassalFamilyRankService 写 Clan._tier");
                    field.SetValue(clan, want);
                    MeritDebug.Log(LogTag, string.Format(
                        "[家族等级] {0}：原生 tier {1} → {2}（对应「{3}」；⚠️ 若日后日志显示被打回，说明原生会自己重算）",
                        DisplayName(clan), before, clan.Tier, GetRankName(rank)));
                }
                else MeritDebug.Log(LogTag, "[家族等级] 找不到 Clan._tier ⇒ 只保留自建等级（不影响其它功能）");
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "同步原生 tier 失败（只保留自建等级）: " + ex.Message);
            }
        }

        private static string DisplayName(VassalClanRecord rec)
        {
            if (rec == null) return "（空）";
            try
            {
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return string.IsNullOrEmpty(rec.ClanNameSnapshot) ? "（未命名家族）" : rec.ClanNameSnapshot;
        }

        private static string DisplayName(Clan clan)
        {
            try
            {
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return "（未命名家族）";
        }
    }
}
