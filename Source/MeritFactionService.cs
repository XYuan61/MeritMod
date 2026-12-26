using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【派系 · 聚合视图】（⭐  **计划书 T4**，依据 `_内容设计规范.md` §五）
    ///
    /// 定义（维护者原话）：「**主家族 + 它的全部附属家族 = 一个派系**」。
    ///
    /// ⚠️⚠️ **三条硬纪律**：
    ///   1. **只是视图**：按 `VassalClanRecord.SuzerainClanId` 现算聚合，**零持久化**
    ///      （⛔ 不许为派系新建存档结构 —— 规范 §五 第 4 条 / §八 第 2 条）；
    ///   2. **代码名必须 `MeritFaction*`**：原生已有 `IFaction` / `MapFaction`，叫 `Faction` 会撞概念
    ///      （规范 §2.1 / §2.2 第 2 条）；
    ///   3. **派系不参与王国政治**：它不是 `Kingdom`，也不替代 `Kingdom`（规范 §五 第 5 条）。
    ///
    /// 【当前阶段】只做**展示聚合**（玩家派系的家族数 + 家族战功合计）。
    ///   "派系总战功 / 派系战力 / 派系间关系"等玩法 ⇒ **Q4 待维护者拍板**，本服务不预留副作用。
    /// </summary>
    internal static class MeritFactionService
    {
        /// <summary>日志标签</summary>
        public const string LogTag = "派系";

        /// <summary>
        /// 一个派系的只读快照（每次 `Refresh` 现算，**不缓存、不落盘**）。
        /// </summary>
        public sealed class FactionView
        {
            /// <summary>主家族（= 附属家族记录里 `SuzerainClanId` 指向的那个家族）；找不到时为 null</summary>
            public Clan Suzerain;

            /// <summary>主家族名（Clan 对象丢了就用快照/占位）</summary>
            public string SuzerainName = "（未知主家族）";

            /// <summary>该派系下的全部**有效**附属家族记录</summary>
            public List<VassalClanRecord> Vassals = new List<VassalClanRecord>();

            /// <summary>派系家族总数 = 主家族 1 + 附属家族数</summary>
            public int ClanCount { get { return 1 + (Vassals != null ? Vassals.Count : 0); } }

            /// <summary>派系家族战功合计（各附属 `FamilyMerit` 之和；⚠️ **只作展示**，不驱动任何等级）</summary>
            public int TotalFamilyMerit
            {
                get
                {
                    int sum = 0;
                    if (Vassals != null)
                        for (int i = 0; i < Vassals.Count; i++)
                        {
                            VassalClanRecord rec = Vassals[i];
                            if (rec != null && rec.FamilyMerit > 0) sum += rec.FamilyMerit;
                        }
                    return sum;
                }
            }
        }

        /// <summary>
        /// 取某个**主家族**的派系视图（`GROUP BY SuzerainClanId`）。
        /// ⚠️ 传进来的 Clan 若**不是**任何附属家族的宗主，仍返回一个"只有主家族自己"的视图（`Vassals` 为空）——
        ///   这样调用方不用区分 null。传 null 才返回 null。
        /// </summary>
        public static FactionView GetFaction(Clan suzerain)
        {
            if (suzerain == null) return null;
            try
            {
                var view = new FactionView { Suzerain = suzerain };
                try
                {
                    if (suzerain.Name != null) view.SuzerainName = suzerain.Name.ToString();
                }
                catch { }

                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all != null)
                {
                    string suzerainId = suzerain.StringId;
                    for (int i = 0; i < all.Count; i++)
                    {
                        VassalClanRecord rec = all[i];
                        if (rec == null || !rec.IsActive) continue;
                        if (string.IsNullOrEmpty(rec.SuzerainClanId)) continue;
                        if (rec.SuzerainClanId != suzerainId) continue;
                        view.Vassals.Add(rec);
                    }
                }
                return view;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "聚合异常（按空派系处理）: " + ex.Message);
                return null;
            }
        }

        /// <summary>玩家派系（主家族 = `Clan.PlayerClan`）；拿不到玩家家族时返回 null</summary>
        public static FactionView GetPlayerFaction()
        {
            try { return GetFaction(Clan.PlayerClan); }
            catch { return null; }
        }

        /// <summary>
        /// 某个英雄所属的派系（先看他自己的家族，再回退到玩家派系）。
        /// ⚠️ 目前只给"展示"用，不参与任何玩法判定。
        /// </summary>
        public static FactionView GetFactionOfHero(Hero h)
        {
            if (h == null) return GetPlayerFaction();
            try
            {
                Clan c = h.Clan;
                if (c != null)
                {
                    // 如果他自己就是个附属家族（有宗主），那派系主家族应该是宗主
                    VassalClanRecord own = VassalClanManager.FindByClanId(c.StringId);
                    if (own != null && own.IsActive && !string.IsNullOrEmpty(own.SuzerainClanId))
                    {
                        Clan suz = VassalClanManager.ResolveClan(own.SuzerainClanId);
                        if (suz != null) return GetFaction(suz);
                    }
                    return GetFaction(c);
                }
            }
            catch { }
            return GetPlayerFaction();
        }

        /// <summary>
        /// 玩家派系的一句话标题（给家族界面/日志用）。
        /// 例：`派系：你的家族 + 2 家附庸（合计 3 个家族）`
        /// ⚠️ 玩家可见文本，**禁写 Markdown 记号**。
        /// </summary>
        public static string GetPlayerFactionSummary()
        {
            FactionView v = GetPlayerFaction();
            if (v == null) return "派系：暂无";
            int vassalCount = v.Vassals != null ? v.Vassals.Count : 0;
            if (vassalCount == 0) return string.Format("派系：{0}（尚无附庸家族）", v.SuzerainName);
            return string.Format("派系：{0} + {1} 家附庸（合计 {2} 个家族）",
                v.SuzerainName, vassalCount, v.ClanCount);
        }
    }
}
