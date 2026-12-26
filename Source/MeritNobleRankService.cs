using System;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【军衔 · 爵位 · 身份 —— 唯一出口】（⭐⭐  **T3 换血**，原「威名爵位」8 档单一序列拆分）
    ///
    /// 一句话：**战功仍是唯一实力刻度**，但从今往后**两条线分别说话**：
    ///   · **侍从血统 ⇒ 军衔**（见习侍从 / 熟练侍从 / 见习骑士 / 熟练骑士 / 传奇骑士），由战功派生；
    ///   · **原生贵族 ⇒ 爵位**（无爵 / 骑士 / 男爵 / 子爵 / 伯爵 / 侯爵 / 公爵），由原生 `Clan.Tier` 决定；
    ///   · **国王 = 身份**（`IsFactionLeader &amp;&amp; IsLord`），**优先显示**，不属于任何一条线。
    ///
    /// ⚠️⚠️ **一个个体只显示一套**（`_内容设计规范.md` §3.5）：先判血统，血统命中就显示军衔；
    ///   否则显示原生爵位。⛔ **不许再合成"max(个人档, 家族保底)"** —— 那正是旧版的核心缺陷
    ///   （世界领主动辄被显示成「见习侍从」，而受封建的侍从又会被抬成「骑士/男爵」）。
    ///
    /// 【军衔线怎么取】（`GetSquireTier`，0~5）
    ///   · **侍从** ⇒ `SquireRank.GetRank`（= 个人战功派生，阈值是 MCM 滑块）；
    ///   · **附庸家族成员（含已受封的始祖）** ⇒ `FamilyRank + 2` 与个人军衔**取较大者**
    ///     （家族 1 级「村贵族」= 军衔 3 见习骑士；2 级「男爵」= 4；3 级「子爵」= 5）；
    ///   · **同伴** ⇒ 按个人战功派生（没有侍从档案时通常是 0 = 未授衔）。
    ///
    /// 【爵位线怎么取】（`GetNobleTier`，0~6）
    ///   · **原生 `Clan.Tier`**，原样映射；⚠️ 家族等级已被 `VassalFamilyRankService` **硬钳 ≤ 3** ⇒
    ///     侍从血统的家族最高只会拿到子爵档，进不了伯爵以上。
    ///
    /// ⚠️ **派生值、不落新存档字段**（与 `VeteranRecord.MeritScore` 同一纪律：改阈值/权重会连锁重算）。
    /// ⚠️ 与「头衔」（`VeteranRecord.CustomName` 称谓）**完全无关**，两套语义别混。
    /// </summary>
    internal static class MeritNobleRankService
    {
        /// <summary>日志标签</summary>
        public const string LogTag = "军衔爵位";

        // ══════════════════════ 两条序列 ══════════════════════

        /// <summary>军衔名（**下标 = 军衔档 0~5**，0 = 未授衔）—— 侍从血统</summary>
        private static readonly string[] SquireRankNames =
        {
            "未授衔", "见习侍从", "熟练侍从", "见习骑士", "熟练骑士", "传奇骑士"
        };

        /// <summary>军衔最高档（传奇骑士）</summary>
        public const int MaxSquireTier = 5;

        /// <summary>爵位名（**下标 = 原生 `Clan.Tier` 0~6**）—— 原生贵族（⚠️ 与 `_内容设计规范.md` §3.3 一致）</summary>
        private static readonly string[] NobleTitleNames =
        {
            "无爵", "骑士", "男爵", "子爵", "伯爵", "侯爵", "公爵"
        };

        /// <summary>爵位最高档（公爵）</summary>
        public const int MaxNobleTier = 6;

        /// <summary>特殊身份：国王（不参与任何一条线的排序，优先显示）</summary>
        public const string KingName = "国王";

        // ══════════════════════ 血统判定 ══════════════════════

        /// <summary>
        /// 是否**侍从血统**（⇒ 显示军衔而不是爵位）。三条判据：侍从 / 同伴 / 附庸家族成员。
        /// ⚠️ 都用各自系统的唯一出口，⛔ 不许手写 `StringId` 前缀判断。
        /// </summary>
        public static bool IsSquireBlood(Hero h)
        {
            if (h == null) return false;
            try
            {
                if (SquireManager.IsSquire(h)) return true;
                if (HeroMeritArchiveService.IsCompanion(h)) return true;
                VassalClanRecord rec = VassalClanManager.FindByHero(h);
                if (rec != null && rec.IsActive) return true;
            }
            catch { }
            return false;
        }

        /// <summary>是否国王身份（`IsFactionLeader &amp;&amp; IsLord`）</summary>
        public static bool IsKing(Hero h)
        {
            if (h == null) return false;
            try { return h.IsLord && h.IsFactionLeader; }
            catch { return false; }
        }

        // ══════════════════════ 两条线的档位 ══════════════════════

        /// <summary>军衔档（0~5）。⚠️ 只对**侍从血统**有意义。</summary>
        public static int GetSquireTier(Hero h)
        {
            if (h == null) return 0;
            try
            {
                int personal;
                if (SquireManager.IsSquire(h)) personal = SquireRank.GetRank(h);
                else personal = SquireRank.GetRankByMerit(GetHeroMerit(h));

                // ⭐ 附庸家族成员（含已受封的始祖）：还吃"家族等级 → 军衔"的保底（家族 1 级 = 见习骑士）
                VassalClanRecord rec = VassalClanManager.FindByHero(h);
                if (rec != null && rec.IsActive)
                {
                    int byFamily = rec.FamilyRank + 2;
                    if (byFamily > personal) personal = byFamily;
                }

                if (personal < 0) return 0;
                if (personal > MaxSquireTier) return MaxSquireTier;
                return personal;
            }
            catch { return 0; }
        }

        /// <summary>爵位档（0~6 = 原生 `Clan.Tier`）。⚠️ 只对**非侍从血统**有意义。</summary>
        public static int GetNobleTier(Hero h)
        {
            if (h == null) return 0;
            try
            {
                Clan c = h.Clan;
                if (c == null) return 0;
                int t = c.Tier;
                if (t < 0) return 0;
                if (t > MaxNobleTier) return MaxNobleTier;
                return t;
            }
            catch { return 0; }
        }

        /// <summary>军衔档 → 名字（越界按 未授衔）</summary>
        public static string GetSquireTierName(int tier)
        {
            if (tier < 0 || tier > MaxSquireTier) return SquireRankNames[0];
            return SquireRankNames[tier];
        }

        /// <summary>爵位档 → 名字（越界按 无爵）</summary>
        public static string GetNobleTierName(int tier)
        {
            if (tier < 0 || tier > MaxNobleTier) return NobleTitleNames[0];
            return NobleTitleNames[tier];
        }

        // ══════════════════════ ⭐ 统一显示出口 ══════════════════════

        /// <summary>
        /// 显示**标签**：国王 ⇒「身份」；侍从血统 ⇒「军衔」；其余 ⇒「爵位」。
        /// ⚠️ 面板与日志都必须用它决定标签，⛔ 不许在别处写死"爵位："。
        /// </summary>
        public static string GetRankLabel(Hero h)
        {
            if (IsKing(h)) return "身份";
            return IsSquireBlood(h) ? "军衔" : "爵位";
        }

        /// <summary>
        /// 显示**文本**（唯一出口）：国王 / 军衔名 / 爵位名。
        /// ⚠️ 一个个体只会得到其中一套 —— 这就是"只显示一套"的落地判据。
        /// </summary>
        public static string GetRankText(Hero h)
        {
            if (h == null) return "未知";
            try
            {
                if (IsKing(h)) return KingName;
                if (IsSquireBlood(h)) return GetSquireTierName(GetSquireTier(h));
                return GetNobleTierName(GetNobleTier(h));
            }
            catch { return "未知"; }
        }

        /// <summary>英雄的个人战功：档案口径优先，无档案退回侍从口径（与家族战功汇总同一口径）</summary>
        public static int GetHeroMerit(Hero h)
        {
            if (h == null) return 0;
            try
            {
                VeteranRecord rec = HeroMeritArchiveService.FindRecord(h);
                if (rec != null) return rec.MeritScore;
                return SquireRank.GetSquireMerit(h);
            }
            catch { return 0; }
        }

        /// <summary>
        /// 诊断行：`军衔 熟练骑士（血统=侍从 / 个人档=4 / 家族=2级）` —— 只在调试日志用，**不进热路径**。
        /// </summary>
        public static string Describe(Hero h)
        {
            try
            {
                if (h == null) return "等级 -（无英雄）";
                if (IsKing(h)) return string.Format("身份 {0}（阵营领袖）", KingName);
                if (IsSquireBlood(h))
                {
                    int tier = GetSquireTier(h);
                    string fam = "无";
                    VassalClanRecord rec = VassalClanManager.FindByHero(h);
                    if (rec != null && rec.IsActive) fam = rec.FamilyRank + "级";
                    return string.Format("军衔 {0}（个人档={1} / 家族={2} / 战功={3}）",
                        GetSquireTierName(tier), tier, fam, GetHeroMerit(h));
                }
                int noble = GetNobleTier(h);
                return string.Format("爵位 {0}（原生 Tier={1}）", GetNobleTierName(noble), noble);
            }
            catch (Exception ex)
            {
                return "等级计算异常：" + ex.Message;
            }
        }
    }
}
