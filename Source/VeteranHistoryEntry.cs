using System;
using System.Collections.Generic;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 老兵履历条目（战斗记录、晋升记录、赐名记录、遣散记录）
    /// 战斗格式："在第[X]天，跟随[玩家名]（总兵力[X]）与[敌将名]（总兵力[X]）交战，击杀[X]人，此役我方阵亡[X]人。"
    /// 晋升格式："在第[X]天，从[旧兵种名]晋升为[新兵种名]。"
    /// 赐名格式："在第[X]天，被[玩家名]赐名[名字]。"
    /// 遣散格式："在第[X]天被遣散。"
    /// </summary>
    [Serializable]
    public class VeteranHistoryEntry
    {
        /// <summary>履历类型：0=战斗, 1=晋升, 2=赐名, 3=遣散, 4=侍从阵亡, 5=英灵殿召唤, 6=编为亲兵, 7=放回原兵种</summary>
        public int EntryType { get; set; }

        /// <summary>发生的游戏天数</summary>
        public int Day { get; set; }

        // ── 战斗记录字段 ──
        public string PlayerName { get; set; }
        public int PlayerStrength { get; set; }
        public string EnemyName { get; set; }
        public int EnemyStrength { get; set; }
        public int Kills { get; set; }
        public int FriendlyDeaths { get; set; }

        /// <summary>本场斩杀的敌将名字列表（仅实际战斗记录，坐镇为空）</summary>
        public List<string> KilledLords { get; set; }

        /// <summary>
        /// 本场击杀的**等阶分布**（索引 0 = T1 … 5 = T6；见 `MeritTier`）。
        /// null / 全 0 = 没有分级数据（旧档、坐镇指挥、领兵记录）⇒ 履历文本里**不显示**括号。
        /// </summary>
        public int[] TierKills { get; set; }

        /// <summary>本场是否获得「先登」（攻城战我方第一个进城的普通兵）</summary>
        public bool FirstOverWall { get; set; }

        /// <summary>本场是否获得「陷阵」（单人单场击杀达到 MCM 阈值）</summary>
        public bool BreakFormation { get; set; }

        /// <summary>本场是否获得「夺旗」（阵斩敌方掌旗官）</summary>
        public bool CaptureBanner { get; set; }

        /// <summary>是否为领兵战斗记录（侍从带队时的部队总击杀/伤亡，区别于个人击杀）</summary>
        public bool IsLeadBattle { get; set; }

        /// <summary>
        /// 本场**领军击杀**（本队/全军战果）。
        /// ⚠️ 只有「个人战绩 + 领军战绩**融合成一条**」的记录会填这里（ 维护者要求：主角履历别一场出两行）；
        ///   **纯领兵记录**（侍从独立带队、本人本场无个人击杀）走 `Kills` 字段，这两个值恒为 0。
        /// </summary>
        public int LeadKills { get; set; }

        /// <summary>
        /// 本场**这位士兵自己是否受伤退场**（0/1； · 与击杀数并列展示，文案「受伤退场」）。
        /// ⚠️ 只统计**已绑定**的我方士兵；0 = 没受伤 ⇒ 履历里不写这一段（与"没获得就不写"同口径）。
        /// </summary>
        public int Wounds { get; set; }

        /// <summary>本场**领军伤亡**（我方阵亡）。语义同上：只有融合记录会填。</summary>
        public int LeadDeaths { get; set; }

        // ── 晋升记录字段 ──
        public string PromotionFromTroop { get; set; }
        public string PromotionToTroop { get; set; }

        // ── 赐名记录字段 ──
        public string NamingPlayerName { get; set; }
        public string CustomName { get; set; }
        /// <summary>赐名时选的职位种类显示名（ 战斗职位机制；老档案为 null ⇒ 履历文本与原来一字不差）</summary>
        public string NamingTitleKindName { get; set; }

        // ── 遣散记录字段 ──
        /// <summary>遣散原因：null/空=普通遣散；"任务消耗"=定居点事件/任务交兵/暗巷驻守等消耗离队</summary>
        public string DismissReason { get; set; }

        public VeteranHistoryEntry()
        {
            KilledLords = new List<string>();
        }

        /// <summary>创建战斗记录</summary>
        public VeteranHistoryEntry(int day, string playerName, int playerStrength,
            string enemyName, int enemyStrength, int kills, int friendlyDeaths,
            List<string> killedLords = null)
        {
            EntryType = 0;
            Day = day;
            PlayerName = playerName;
            PlayerStrength = playerStrength;
            EnemyName = enemyName;
            EnemyStrength = enemyStrength;
            Kills = kills;
            FriendlyDeaths = friendlyDeaths;
            KilledLords = killedLords ?? new List<string>();
        }

        /// <summary>创建晋升记录</summary>
        public static VeteranHistoryEntry CreatePromotion(int day, string fromTroop, string toTroop)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 1,
                Day = day,
                PromotionFromTroop = fromTroop,
                PromotionToTroop = toTroop
            };
        }

        /// <summary>创建赐名记录（`titleKindName` = 职位种类显示名， 战斗职位机制新增；老档案为 null ⇒ 文本与原样一致）</summary>
        public static VeteranHistoryEntry CreateNaming(int day, string playerName, string customName, string titleKindName = null)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 2,
                Day = day,
                NamingPlayerName = playerName,
                CustomName = customName,
                NamingTitleKindName = titleKindName
            };
        }

        /// <summary>创建遣散记录</summary>
        public static VeteranHistoryEntry CreateDismissed(int day, string reason = null)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 3,
                Day = day,
                DismissReason = reason
            };
        }

        /// <summary>创建侍从阵亡记录（绑定Hero死亡时由档案同步生成）</summary>
        public static VeteranHistoryEntry CreateSquireDeath(int day)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 4,
                Day = day
            };
        }

        /// <summary>创建英灵殿召唤记录（与"晋升"分开，避免召唤被记成晋升为侍从）</summary>
        public static VeteranHistoryEntry CreateValhallaSummon(int day)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 5,
                Day = day
            };
        }

        /// <summary>创建「编为亲兵」记录（制式亲兵团；原兵种名存 PromotionFromTroop）</summary>
        public static VeteranHistoryEntry CreateRetainerEnlist(int day, string sourceTroopName)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 6,
                Day = day,
                PromotionFromTroop = sourceTroopName
            };
        }

        /// <summary>创建「放回原兵种（解编）」记录</summary>
        public static VeteranHistoryEntry CreateRetainerRelease(int day, string sourceTroopName)
        {
            return new VeteranHistoryEntry
            {
                EntryType = 7,
                Day = day,
                PromotionFromTroop = sourceTroopName
            };
        }

        /// <summary>格式化为履历文本</summary>
        public string ToHistoryText()
        {
            if (EntryType == 1)
            {
                return string.Format("在{0}，由{1}晋升为{2}。",
                    MeritDataManager.FormatDay(Day),
                    PromotionFromTroop ?? "未知兵种",
                    PromotionToTroop ?? "未知兵种");
            }

            if (EntryType == 2)
            {
                // 有职位种类时一并写出来（形如「任命为「血蹄」（统帅）」）；老档案没有这个字段 ⇒ 文本与原来一致
                if (!string.IsNullOrEmpty(NamingTitleKindName))
                {
                    return string.Format("在{0}，被{1}授予「{2}」（{3}）。",
                        MeritDataManager.FormatDay(Day),
                        NamingPlayerName ?? "玩家",
                        CustomName ?? "",
                        NamingTitleKindName);
                }
                return string.Format("在{0}，被{1}任命为「{2}」。",
                    MeritDataManager.FormatDay(Day),
                    NamingPlayerName ?? "玩家",
                    CustomName ?? "");
            }

            if (EntryType == 3)
            {
                if (!string.IsNullOrEmpty(DismissReason))
                    return string.Format("在{0}因{1}离队。", MeritDataManager.FormatDay(Day), DismissReason);
                return string.Format("在{0}被遣散。", MeritDataManager.FormatDay(Day));
            }

            if (EntryType == 4)
            {
                return string.Format("在{0}阵亡。", MeritDataManager.FormatDay(Day));
            }

            if (EntryType == 5)
            {
                return string.Format("在{0}，自英灵殿召唤而来。", MeritDataManager.FormatDay(Day));
            }

            if (EntryType == 6)
            {
                return string.Format("在{0}，编为亲兵（原兵种：{1}）。",
                    MeritDataManager.FormatDay(Day), PromotionFromTroop ?? "未知兵种");
            }

            if (EntryType == 7)
            {
                return string.Format("在{0}，放回原兵种（{1}）。",
                    MeritDataManager.FormatDay(Day), PromotionFromTroop ?? "未知兵种");
            }

            // 斩将挪到句末，作为独立短句（TextWidget不支持行内颜色标签，故不再着色）
            string lordKillText = (KilledLords != null && KilledLords.Count > 0)
                ? string.Format("此次战役阵斩敌将{0}。", string.Join("、", KilledLords))
                : "";

            // 【分级击杀】击杀对象的等阶明细，用括号补在击杀数后面（没有分级数据就不显示括号）
            string tierText = BuildTierText();

            // 【巨大战功标记】先登 / 陷阵 / 夺旗 —— **没获得就不写**（斩将已由上面那句承担）
            string greatMeritText = BuildGreatMeritTags();

            // 【受伤】 维护者改口径：这一段原来插在击杀数后面（「，受伤退场」），
            //   现在改成**句末独立一句**「英勇作战，不幸负伤。」—— 先读完这一场的战果，最后补一句他挂了彩。
            // ⚠️ 不带次数：一个 Agent 一场只会被移除一次（身份层一场也只绑他一次）⇒ 单场最多 1 次。
            //   累计次数看履历面板统计行的「受伤 N」（`VeteranRecord.WoundCount`，也是判生死用的那个数）。
            string woundText = Wounds > 0 ? "英勇作战，不幸负伤。" : "";

            // 【融合记录】个人战绩 + 领军战绩合成一条（ 维护者要求：主角履历一场出两行太绕）。
            // ⚠️ 判据 = 既是领兵记录、又带了领兵数值：**纯领兵记录**（侍从独立带队）这两个值恒为 0。
            if (IsLeadBattle && (LeadKills > 0 || LeadDeaths > 0))
            {
                return string.Format(
                    "在{0}，{1}率部与{2}（总兵力{3}）交战，个人击杀{4}人{5}，全军击杀{6}人、阵亡{7}人。{8}{9}{10}",
                    MeritDataManager.FormatDay(Day), PlayerName,
                    EnemyName, EnemyStrength, Kills, tierText, LeadKills, LeadDeaths,
                    lordKillText, greatMeritText, woundText);
            }

            if (IsLeadBattle)
            {
                return string.Format(
                    "在{0}，{1}带领部队与{2}（总兵力{3}）交战，领兵击杀{4}人，领兵伤亡{5}人。{6}{7}{8}",
                    MeritDataManager.FormatDay(Day), PlayerName,
                    EnemyName, EnemyStrength, Kills, FriendlyDeaths, lordKillText, greatMeritText, woundText);
            }

            return string.Format(
                "在{0}，跟随{1}（总兵力{2}）与{3}（总兵力{4}）交战，击杀{5}人{6}，我方阵亡{7}人。{8}{9}{10}",
                MeritDataManager.FormatDay(Day), PlayerName, PlayerStrength,
                EnemyName, EnemyStrength, Kills, tierText, FriendlyDeaths, lordKillText, greatMeritText, woundText);
        }

        /// <summary>分级击杀括号文本：`（T2：3 T3：2）`；无分级数据（旧档/坐镇）返回空串 ⇒ 不显示括号</summary>
        private string BuildTierText()
        {
            int[] a = TierKills;
            if (a == null) return "";
            string s = "";
            int n = a.Length < MeritTier.TierCount ? a.Length : MeritTier.TierCount;
            for (int i = 0; i < n; i++)
            {
                if (a[i] <= 0) continue;
                if (s.Length > 0) s += " ";
                s += string.Format("T{0}：{1}", MeritTier.ToTier(i), a[i]);
            }
            return s.Length > 0 ? string.Format("（{0}）", s) : "";
        }

        /// <summary>巨大战功标记：`【先登】【陷阵】【夺旗】`，**没获得就不写**（斩将走 `KilledLords` 那句）</summary>
        private string BuildGreatMeritTags()
        {
            string s = "";
            if (FirstOverWall) s += "【先登】";
            if (BreakFormation) s += "【陷阵】";
            if (CaptureBanner) s += "【夺旗】";
            return s.Length > 0 ? " " + s : "";
        }
    }
}
