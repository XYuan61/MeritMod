using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【驻军本地补员 + 骑士领练兵】——  维护者拍板的新功能。
    ///
    /// 【要解决的问题】
    ///   荣军院驻军与骑士领驻军**都只能靠玩家手动搬兵**：两边的服务类里从来就没有"招募/补充"方法。
    ///   而原生的城镇驻军是**自动补员**的（`RecruitmentCampaignBehavior`：每天从头人志愿兵池往驻军送兵，
    ///   枚举 `VolunteerFromIndividualToGarrison`）—— 我们的驻军用的是 `CustomPartyComponent`
    ///   （当年为了躲 `GarrisonPartyComponent` 的三次 `0xC0000005` 才这么选），所以**享受不到**。
    ///
    /// 【维护者选定的口径】（**四支队伍都按头人数量补员**）
    ///   · **速度 = 对应的头人数量 × 1 人/天**：
    ///       - 荣军院驻军 / 护民队 = 本院**驻留侍从头人** + 该村**原生头人**；
    ///       - 普通村驻军 / 护民队 = 该村**原生头人**（`Settlement.Notables`）人数；
    ///       - 骑士领驻军 = 该村**原生头人**（与普通村同一套取法）。
    ///     ⛔ **户数基底（每 100 户 1 人）已停用** —— 旧口径里头人对补员速度没有可感知的作用。
    ///   · **兵种 = 头人对应兵种线的初级兵**（`ResolveHeadmanEntryTroop`，取不到才退本地基础兵）；
    ///   · **质量靠练兵解决**：补进来的 1 级兵**自己练上去** ——
    ///     荣军院侧（`MeritHallTroopTraining`：贵族头人每天给驻军带 500 经验）、
    ///     骑士领侧本类接同一条出口、普通村侧 `VillageGarrisonService.GrowAndDrillDaily`。
    ///
    /// ⚠️ **受驻军上限约束**：超编先裁（`TrimToLimit`），补员只看剩余空位（`room`）。
    /// ⚠️ **纯本地人守本村**：与骑士领"粮草豁免"的设定同源，不消耗贮藏处、不影响任何玩家资源。
    /// ⚠️ 日志只在**真的补到兵**时打一行（每日巡检不能刷屏）。
    /// </summary>
    public static class GarrisonLocalRecruitService
    {
        public const string LogTag = "驻军补员";

        // ══════════════ 可调常量（维护者要改数字直接说，不用动逻辑）══════════════

        // ⛔ 户数口径（`HearthPerRecruit` = 每 100 户每天 1 人）**已停用**：
        //   维护者定「按头人数量每天给士兵」⇒ 四支队伍统一按头人数补员。
        //   ⛔ 不要再加回来（户数基底会让头人对补员速度没有可感知的影响）。

        /// <summary>练兵经验：每天每支驻军获得多少（与荣军院贵族头人口径一致）</summary>
        public const int DrillXpPerDay = 500;

        /// <summary>
        /// **普通村驻军 + 普通村护民队**：每名**原生头人**（`Settlement.Notables`）每天带来多少人（初值 1）。
        ///
        /// ⚠️ 这里的「头人」= **原生 notable**（`Hero.VolunteerTypes` 的那种），
        ///    ⛔ 不是荣军院的驻留侍从头人（那两个概念在 `村庄驻军.md` §9 有对照表，别混）。
        /// </summary>
        public const int RecruitPerNotableDaily = 1;

        /// <summary>
        /// **荣军院驻军 / 护民队 + 骑士领驻军**：每名头人每天带来多少人（**补员的唯一来源**，初值 1）。
        ///
        /// ⚠️ **户数与头人"相加"的旧口径已废**：补员速度只由头人数决定，
        ///   户数不参与（旧写法是本常量乘以头人数再加"每 100 户 1 人"的基底）。
        ///
        /// ⚠️ 这里的「头人」= 荣军院里**占头人栏位**的驻留侍从（`GetStationedHeadmen`
        ///    判据 `HasHeadmanSlot`）⇒ 只当岗位的侍女**不算**（她们走酒馆 +10% 那条线）。
        ///    骑士领没有头人栏位 ⇒ 只算该村原生头人。
        /// </summary>
        public const int RecruitPerHeadmanDaily = 1;

        // ⚠️ 「没有头人 ⇒ 不长兵」的判定分两条路径，各判各的：
        //   普通村驻军走 `VillageGarrisonService.GrowAndDrillDaily`，荣军院 / 骑士领走
        //   `RecruitIntoGarrison`（日志见 `LogNoHeadmanOnce`）。⛔ 不要在取头人的辅助方法里再判一次。

        /// <summary>已经报过 `★兵源兜底★` 的村（每村每会话只报一次）</summary>
        private static readonly HashSet<string> _plainFallbackLogged = new HashSet<string>();


        /// <summary>已经报过「未选头人 ⇒ 按本地基础兵补员」的院（每院每会话只报一次）。
        /// ⚠️ 这是上面那条"别在这里加 没有头人⇒不长兵"注释的**镜像**：荣军院驻军"没选头人"
        ///   现在**不再是"不长兵"**（⇒ `PickTroopBySource`），这里只记一行"用的什么兵源"，
        ///   ⛔ 不参与"今天长不长"的判定。</summary>
        private static readonly HashSet<string> _garrisonDefaultLogged = new HashSet<string>();

        // ══════════════════ 每日入口 ══════════════════

        /// <summary>荣军院驻军补员（由 `MeritCampaignBehavior` 的荣军院日流程调用）</summary>
        public static void RecruitDailyForHalls()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                        // ⚠️  新增：**每座院各自一个开关**（维护者要求"驻军与护民队招募分开调控"）。
                        //   面板「领地管理 → 荣军院 → 招募设置」里可单独关掉这一座院的驻军自动招募。
                        //   默认开启；新键缺失的旧档同样开启，之后仍可单独关闭。
                        if (!rec.GarrisonAutoRecruitEnabled) continue;
                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = MeritHallGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        int limit = MeritHallGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        // ⭐ 上限是真天花板：先把超编裁到上限，再按头人补员。
                        TrimToLimit(garrison, limit, LogTag);
                        RecruitIntoGarrison(village, garrison, limit, "荣军院", rec);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "荣军院补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForHalls异常", ex); }
        }

        /// <summary>骑士领驻军补员 + 驻军练兵（由 `VassalEstateDailyService.DailyTick` 调用）</summary>
        public static void RecruitAndDrillDailyForEstates()
        {
            try
            {
                var estates = VassalClanManager.Estates;
                if (estates == null || estates.Count == 0) return;

                for (int i = 0; i < estates.Count; i++)
                {
                    try
                    {
                        KnightEstateRecord estate = estates[i];
                        if (estate == null || string.IsNullOrEmpty(estate.VillageId)) continue;
                        Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                        if (village == null || village.Village == null) continue;

                        MobileParty garrison = VassalEstateGarrisonService.GetGarrison(village);
                        if (garrison == null) continue;

                        // ⭐ 兵源 = **该村原生头人的兵种线**（维护者定：骑士领与普通村同一套取法）。
                        //   ⚠️ 这是"骑士领驻地就是一座村、村的头人决定守备兵种"的直接表达；
                        //      旧的"始祖那条线"兵源方案已停用并删除（改用村头人）。
                        int limit = VassalEstateGarrisonService.GetGarrisonPartySizeLimit(garrison);
                        // ⭐ 上限是真天花板：先裁超编，再按头人补员。
                        TrimToLimit(garrison, limit, LogTag);
                        RecruitIntoGarrison(village, garrison, limit, "骑士领", null);

                        // ⭐ 练兵：附庸领主给自己的驻军带经验 ⇒ 补进来的 1 级兵会自己练上去
                        //   ⚠️ 复用荣军院那套的唯一出口（加经验 + 按 UpgradeTargets 升级 + 档案跟着走）
                        int upgraded = MeritHallTroopTraining.TrainParty(garrison, estate.VillageId, DrillXpPerDay, village);
                        if (upgraded > 0)
                        {
                            MeritDebug.Log("练兵", string.Format(
                                "[练兵] {0}（骑士领 {1}）驻军升级 {2} 人（每日 {3} 经验）",
                                village.Name, estate.DisplayName, upgraded, DrillXpPerDay));
                        }
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "骑士领补员单家异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitAndDrillDailyForEstates异常", ex); }
        }

        // ══════════════════ 核心：按户数补 1~n 人 ══════════════════

        /// <summary>
        /// 按**头人数量 × <see cref="RecruitPerHeadmanDaily"/> 人/天**给驻军补兵（统一口径）。
        ///   · 荣军院 = 本院**驻留侍从头人** + 该村**原生头人**；
        ///   · 骑士领 = 该村**原生头人**；
        ///   · ⛔ 不再吃户数（旧口径「每 100 户 1 人」已停用）。
        /// ⚠️ **绝不碰头人志愿兵池**（兵源是本地自然增长）⇒ 玩家自己招兵完全不受影响。
        /// ⚠️ 只在**未满**时补（`room = limit - current`）。
        /// ⚠️ 兵种：荣军院走 `PickTroopBySource`（被选中的驻留头人）；骑士领走 `PickPlainVillageTroop`（**该村原生头人那条线**，与普通村同一套）。
        /// </summary>
        /// <param name="rec">荣军院记录（骑士领传 null）</param>
        private static void RecruitIntoGarrison(Settlement village, MobileParty garrison, int limit, string who,
                                                MeritHallRecord rec)
        {
            try
            {
                if (village == null || garrison == null || limit <= 0) return;

                int current = 0;
                try { current = garrison.MemberRoster != null ? garrison.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;                       // 已满 ⇒ 不补（也不打日志）

                // ── ① 头人数量：唯一的补员来源（⛔ 不再吃户数）──
                //   · 荣军院 = **驻留侍从头人**（`HasHeadmanSlot` 占栏位，侍女不算）+ **该村原生头人**：
                //     原生头人是"一个侍从都没派来也不会断供"的那一半 ⇒ 不会因为没派侍从而降到 0。
                //   · 骑士领 = **该村原生头人**（没有侍从栏位这一层 ⇒ stationed 恒 0）。
                int stationed = 0;
                List<Hero> notableList = GetVillageNotables(village);
                if (rec != null)
                {
                    try { stationed = GetStationedHeadmenSafe(village).Count; } catch { }
                }
                int headmen = stationed + notableList.Count;

                int n = headmen * RecruitPerHeadmanDaily;
                if (n <= 0)
                {
                    // ⚠️ 没有头人 ⇒ 驻军**不会自己长**。这是刻意的（兵源来自头人，不是户数），
                    //    必须留永久日志，否则玩家只会觉得"驻军坏了"。每院/每领每会话只报一次。
                    LogNoHeadmanOnce(village, rec != null, who);
                    return;
                }
                if (n > room) n = room;                      // 不超上限

                // ── ② 兵种：头人对应兵种线的初级兵 ──
                CharacterObject troop = (rec != null)
                    ? PickTroopBySource(rec, village, false)
                    : PickPlainVillageTroop(village, notableList, who);
                if (troop == null) return;

                garrison.MemberRoster.AddToCounts(troop, n);
                // ⭐ 无损修：补员必须当场落账，否则下一次读档/每日对账会把差额
                //   当"驻军产出"新建档案（玩家看到"驻军一直爆虚空新兵"）。
                //   来源文案沿用现有的"（驻军产出）"，不改玩家可见文字。
                try
                {
                    MeritDataManager.AddTroops(troop.StringId, n, village.StringId,
                        string.Format("{0}（驻军产出）", village.Name != null ? village.Name.ToString() : village.StringId),
                        MeritDataManager.GetCurrentDay());
                }
                catch (Exception lex) { MeritModSubModule.LogError("驻军补员：落账异常", lex); }
                MeritDebug.Log(LogTag, string.Format(
                    "[驻军补员] {0}（{1}）：侍从头人 {2} + 原生头人 {3} = {4} 人 × {5} = 共 {6} 人（{7}）｜驻军 {8}/{9}",
                    village.Name, who, stationed, notableList.Count, headmen, RecruitPerHeadmanDaily, n, troop.Name,
                    current + n, limit));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "补员异常: " + ex.Message);
            }
        }

        /// <summary>「没有头人 ⇒ 驻军不长兵」每院/每领每会话只报一行（防每日刷屏）</summary>
        private static readonly HashSet<string> _noHeadmanLogged = new HashSet<string>();

        /// <summary>见 `_noHeadmanLogged`：把"今天为什么没补兵"讲清楚，⛔ 不参与判定。</summary>
        private static void LogNoHeadmanOnce(Settlement village, bool isHall, string who)
        {
            try
            {
                string id = village != null ? village.StringId : "?";
                if (!_noHeadmanLogged.Add((isHall ? "h|" : "e|") + id)) return;
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[驻军补员] {0}（{1}）没有可用头人 ⇒ 驻军不会自己长兵（刻意：兵源来自头人，不是户数）",
                    village != null ? village.Name.ToString() : "?", who));
            }
            catch { }
        }

        // ══════════════════ 通用：超编裁减（上限是真天花板）══════════════════

        /// <summary>
        /// 人数**超过**上限时一次裁到上限（维护者定「驻军和护民队都受上限控制、一次裁到上限」）。
        ///
        /// ⚠️ 裁的顺序 = **从最低等级的兵开始**，保住玩家手动放进去的强兵。
        /// ⚠️ **只裁健康兵**（`Number - WoundedNumber`）：伤员不能裁成负数，等归队后下一次再裁。
        /// ⚠️ 不碰英雄（`IsHero`）、不整队解散；走**永久级**日志留证据。
        /// ⚠️ 唯一出口：三支驻军 + 两种护民队都调它（⛔ 别各自再写一份）。
        /// </summary>
        /// <param name="countTotal">算"现有多少人"用的口径：&lt;0 = 就用本队 roster；
        ///   护民队必须传 `CountEscortTotal`（留守 + 外派）—— 外派出去的兵也在编制内。</param>
        public static int TrimToLimit(MobileParty mp, int limit, string tag, int countTotal = -1)
        {
            try
            {
                if (mp == null || mp.MemberRoster == null || limit <= 0) return 0;
                int have = (countTotal >= 0) ? countTotal : mp.MemberRoster.TotalManCount;
                if (have <= limit) return 0;

                int toCut = have - limit;
                int cut = 0;

                var picks = new List<TaleWorlds.CampaignSystem.Roster.TroopRosterElement>();
                try
                {
                    var elements = mp.MemberRoster.GetTroopRoster();
                    for (int i = 0; i < elements.Count; i++)
                    {
                        TaleWorlds.CampaignSystem.Roster.TroopRosterElement el = elements[i];
                        if (el.Character == null || el.Character.IsHero) continue;
                        if (el.Number <= 0) continue;
                        picks.Add(el);
                    }
                }
                catch { return 0; }

                // 等级升序：先裁最弱的（保住玩家手动放进去的强兵）
                picks.Sort(delegate (TaleWorlds.CampaignSystem.Roster.TroopRosterElement a,
                                     TaleWorlds.CampaignSystem.Roster.TroopRosterElement b)
                {
                    int ta = 0, tb = 0;
                    try { ta = a.Character.Tier; } catch { }
                    try { tb = b.Character.Tier; } catch { }
                    return ta.CompareTo(tb);
                });

                for (int i = 0; i < picks.Count && toCut > 0; i++)
                {
                    TaleWorlds.CampaignSystem.Roster.TroopRosterElement el = picks[i];
                    int healthy = el.Number - el.WoundedNumber;
                    if (healthy <= 0) continue;
                    int take = healthy < toCut ? healthy : toCut;
                    try
                    {
                        mp.MemberRoster.AddToCounts(el.Character, -take);
                        cut += take;
                        toCut -= take;
                    }
                    catch { }
                }

                if (cut > 0)
                {
                    MeritDebug.LogPermanent(tag, string.Format(
                        "[超编裁减] {0}｜{1} → {2} 人（上限 {3}）{4}",
                        DescribeForLog(mp), have, have - cut, limit,
                        toCut > 0 ? "｜⚠️ 还有 " + toCut + " 人裁不掉（伤员等归队；护民队外派的那部分不在本队）" : ""));
                }
                return cut;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("驻军：超编裁减异常", ex);
                return 0;
            }
        }

        /// <summary>裁减日志用的部队描述（老家名 + id，只求事后能搜到是哪支）</summary>
        private static string DescribeForLog(MobileParty mp)
        {
            try
            {
                Settlement home = mp.HomeSettlement;
                if (home != null && home.Name != null) return home.Name.ToString() + "（" + home.StringId + "）";
                return mp.StringId;
            }
            catch { return "?"; }
        }

        // ══════════════════ ⭐ 普通村 / 骑士领驻军成长（**原生头人**兵源）══════════════════

        /// <summary>
        /// 该村的**原生头人**（`Settlement.Notables`，判据 `Hero.IsNotable`）实际列表。
        /// ⚠️ 这就是待办 G-②③ 里的「村里头人」—— ⛔ 不是荣军院的驻留侍从头人。
        /// ⚠️ 空列表是**合法状态**（村子刚被占领 / 头人全灭）⇒ 调用方要能接受"今天不长兵"。
        /// </summary>
        public static List<Hero> GetVillageNotables(Settlement village)
        {
            var list = new List<Hero>();
            try
            {
                if (village == null) return list;
                var notables = village.Notables;
                if (notables == null) return list;
                for (int i = 0; i < notables.Count; i++)
                {
                    Hero h = notables[i];
                    if (h == null) continue;
                    list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读村庄头人异常: " + ex.Message); }
            return list;
        }

        /// <summary>
        /// 原生头人 → 他这条线的**一级兵**（⛔ 只发初级兵，靠练兵慢慢升 —— 待办 G-④）。
        ///
        /// 取法（顺序有意义，别调换）：
        ///   ① `hero.VolunteerTypes`（原生志愿兵池，**只读**，⛔ 不消费 ⇒ 玩家自己招兵不受影响）；
        ///   ② ① 全空/取不到 ⇒ 顺着头人自己的兵种树找一级兵（`ResolveHeadmanEntryTroop`）。
        /// </summary>
        public static CharacterObject PickNotableEntryTroop(Hero notable)
        {
            if (notable == null) return null;

            try
            {
                CharacterObject[] vs = null;
                try { vs = notable.VolunteerTypes; } catch { }
                if (vs != null)
                {
                    for (int i = 0; i < vs.Length; i++)
                    {
                        CharacterObject t = vs[i];
                        if (t == null || t.IsHero) continue;
                        // ⭐ 志愿兵池里通常是 T1~T3 混杂 ⇒ 一律回到**这条线的一级兵**
                        CharacterObject root = MeritTroopTreeService.ResolveLineRoot(t);
                        if (root != null && !root.IsHero) return root;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读头人志愿兵异常: " + ex.Message); }

            try
            {
                CharacterObject r = MeritTroopTreeService.ResolveHeadmanEntryTroop(notable);
                if (r != null && !r.IsHero) return r;
            }
            catch { }

            return null;
        }

        /// <summary>
        /// **普通村驻军 + 骑士领驻军**的兵源：在原生头人之间轮流取一条线（按天数取模，⛔ 不存状态 —— 存状态就要进存档）。
        /// 全都取不到 ⇒ `★兵源兜底★` 该村文化基础兵（永久日志，每村每会话一次）。
        ///
        /// ⚠️ 「轮流」是刻意的：一个村有两三个头人，各自带不同兵种线；
        ///   天天只取第一个会让驻军变成单一兵种（且玩家看不出头人"有用"）。
        /// ⚠️ `who` 只进日志（普通村 / 骑士领）⇒ **两处共用同一套取法**，⛔ 别各写一份。
        /// </summary>
        public static CharacterObject PickPlainVillageTroop(Settlement village, List<Hero> notables, string who = "普通村")
        {
            try
            {
                if (notables != null && notables.Count > 0)
                {
                    int start = 0;
                    try { start = (int)CampaignTime.Now.ToDays; } catch { }
                    if (start < 0) start = 0;
                    for (int k = 0; k < notables.Count; k++)
                    {
                        Hero h = notables[(start + k) % notables.Count];
                        CharacterObject t = PickNotableEntryTroop(h);
                        if (t != null) return t;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, who + "兵源异常: " + ex.Message); }

            CharacterObject fallback = PickLocalBasicTroop(village);
            if (fallback != null && village != null && _plainFallbackLogged.Add(village.StringId))
            {
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[驻军补员] ★兵源兜底★ {0} {1}：头人都取不到一级兵 ⇒ 退回该村文化基础兵 {2}（每村只报一次）",
                    who, village.StringId, fallback.Name));
            }
            return fallback;
        }


        // ══════════════════  新增：护民队自动招募（与驻军**分开调控**）══════════════════

        /// <summary>
        /// 护民队自动招募（由 `MeritCampaignBehavior` 的荣军院日流程调用）。
        ///
        /// ⚠️ 口径（维护者  定）：**与驻军分开调控** —— 每座院自己一个开关
        ///   （MeritHallRecord.EscortAutoRecruitEnabled，默认开启；新键缺失的旧档同样开启）。
        /// 速度与驻军**同一口径**（本院驻留侍从头人数 × 1 人/天），只在**未满编制**时补，
        /// 上限 = `MeritHallEscortService.GetEscortTroopCap(level)`（一级 25 / 二级 50 / 三级 100）。
        /// </summary>
        public static void RecruitDailyForEscorts()
        {
            try
            {
                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    try
                    {
                        MeritHallRecord rec = halls[i];
                        if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                        if (!rec.EscortAutoRecruitEnabled) continue;      // 开关关着 ⇒ 完全不碰

                        Settlement village = Settlement.Find(rec.SettlementId);
                        if (village == null || village.Village == null) continue;

                        MobileParty escort = MeritHallEscortService.GetEscort(village);
                        if (escort == null) continue;

                        int limit = MeritHallEscortService.GetEscortTroopCap(rec.Level);
                        // ⭐ 上限是真天花板（维护者定「护民队也裁现役」）：按"留守 + 外派"总数先裁到上限，再补。
                        int total = 0;
                        try { total = MeritHallEscortService.CountEscortTotal(village); } catch { }
                        TrimToLimit(escort, limit, LogTag, total);
                        RecruitIntoEscort(village, escort, limit, rec);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "护民队补员单院异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForEscorts异常", ex); }
        }

        private static void RecruitIntoEscort(Settlement village, MobileParty escort, int limit, MeritHallRecord rec)
        {
            try
            {
                if (village == null || escort == null || limit <= 0) return;

                // ⭐ 人数口径必须是「**外派 + 留守**」(`CountEscortTotal`)，⛔ 不能只看自己 roster：
                //   护民队常年把健康兵拨给村民队伍护航，拨出去的兵一离开 roster 就"看不见"了，
                //   只看留守 ⇒ 每天又从 0 补到上限，而村民队伍那边照样留着那批兵 ⇒ **总量一直涨**。
                int current = 0;
                try { current = MeritHallEscortService.CountEscortTotal(village); } catch { }
                int here = 0;
                try { here = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;

                // ⭐ 口径 = 驻留侍从头人 + 该村原生头人，各 1 人/天（统一口径，⛔ 不再吃户数）
                int stationed = 0, notables = 0;
                try { stationed = GetStationedHeadmenSafe(village).Count; } catch { }
                try { notables = GetVillageNotables(village).Count; } catch { }
                int headmen = stationed + notables;
                int n = headmen * RecruitPerHeadmanDaily;
                if (n <= 0) return;
                if (n > room) n = room;

                CharacterObject troop = PickTroopBySource(rec, village, true);
                if (troop == null) return;

                escort.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[护民队补员] {0}：侍从头人 {1} + 原生头人 {2} = {3} 人 × {4} ⇒ 补 {5} 人（{6}）｜护民队 {7}/{8}（留守 {9} + 外派 {10}）",
                    village.Name, stationed, notables, headmen, RecruitPerHeadmanDaily, n, troop.Name,
                    current + n, limit, here, current - here));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "护民队补员异常: " + ex.Message);
            }
        }

        // ⭐ **普通玩家村的护民队**（维护者定案：村庄自洽 = 驻军 + 护民队 + 护民外派）

        /// <summary>
        /// **普通玩家村护民队的每日流程**：没有就建一支 → 按原生头人数自然生长（超上限不招）。
        /// 口径照 `RecruitDailyForEscorts`（荣军院那套），两处不同：
        ///   · 遍历的是**普通玩家村**（`ShouldHavePlainGarrison`），不是荣军院；
        ///   · 兵源用 `PickPlainVillageTroop`（普通村没有院记录 ⇒ 取村里的原生头人）。
        /// ⚠️ 上限 = `MeritHallEscortService.GetVillageEscortCap()` = 该村驻军上限的一半。
        /// ⚠️ 与驻军一样**自动建队**：玩家不点菜单也会有，只是从 0 人起步自然长。
        /// </summary>
        public static void RecruitDailyForPlainEscorts()
        {
            try
            {
                for (int i = 0; i < Settlement.All.Count; i++)
                {
                    try
                    {
                        Settlement s = Settlement.All[i];
                        if (s == null || s.Village == null) continue;
                        if (!VillageGarrisonService.ShouldHavePlainGarrison(s)) continue;
                        if (s.OwnerClan == null || s.OwnerClan.Leader == null) continue;

                        int limit = MeritHallEscortService.GetVillageEscortCap();
                        if (limit <= 0) continue;

                        MobileParty escort = MeritHallEscortService.GetEscort(s);
                        if (escort == null) escort = MeritHallEscortService.EnsureEscort(s);
                        if (escort == null) continue;

                        // ⭐ 上限是真天花板（维护者定「护民队也裁现役」）：按"留守 + 外派"总数先裁到上限，再补。
                        int total = 0;
                        try { total = MeritHallEscortService.CountEscortTotal(s); } catch { }
                        TrimToLimit(escort, limit, LogTag, total);
                        RecruitIntoPlainEscort(s, escort, limit);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "普通村护民队补员单村异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GarrisonLocalRecruitService.RecruitDailyForPlainEscorts异常", ex); }
        }

        private static void RecruitIntoPlainEscort(Settlement village, MobileParty escort, int limit)
        {
            try
            {
                if (village == null || escort == null || limit <= 0) return;

                // ⭐ 同荣军院那条：口径 = 「**外派 + 留守**」，否则拨出去的兵看不见 ⇒ 天天补 ⇒ 总量一直涨。
                int current = 0;
                try { current = MeritHallEscortService.CountEscortTotal(village); } catch { }
                int here = 0;
                try { here = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                int room = limit - current;
                if (room <= 0) return;

                // ⭐ 口径 = 该村原生头人数 × 1 人/天（统一口径，⛔ 不再吃户数）
                List<Hero> notables = GetVillageNotables(village);
                int n = notables.Count * RecruitPerNotableDaily;
                if (n <= 0) return;
                if (n > room) n = room;

                CharacterObject troop = PickPlainVillageTroop(village, notables);
                if (troop == null) return;

                escort.MemberRoster.AddToCounts(troop, n);
                MeritDebug.Log(LogTag, string.Format(
                    "[护民队补员·普通村] {0}：头人 {1} 人 × {2} ⇒ 补 {3} 人（{4}）｜护民队 {5}/{6}（留守 {7} + 外派 {8}）",
                    village.Name, notables.Count, RecruitPerNotableDaily, n, troop.Name, current + n, limit, here, current - here));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "普通村护民队补员异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 按本院记录里的**兵源设置**取兵种（驻军与护民队**同一套口径**）。
        ///   · 列表为空 ⇒ **本地自然增长**：该村文化基础兵（`PickLocalBasicTroop`）= 默认全部招募；
        ///   · 列表有人 ⇒ 从**被选中且仍在院驻留**的头人处取他兵种树的一级兵（多人之间轮转）。
        /// ⚠️ 走头人兵源**不消耗**他的 `VolunteerTypes` 权贵池 ⇒ **不抢玩家自己招兵的兵源**
        ///   （这是本服务从  起就守着的纪律，见类注释）。
        /// ⚠️ 头人取不到（已离开/已阵亡）⇒ **退回本地自然增长**并留一行日志，绝不静默补错兵。
        /// </summary>
        public static CharacterObject PickTroopBySource(MeritHallRecord rec, Settlement village, bool escort)
        {
            try
            {
                // ⚠️ 驻军与护民队**同一套口径**（维护者定案「护民队兵员要跟驻军一模一样」）：
                //   · 认**多选列表**：驻军 `GarrisonHeadmanIds` / 护民队 `EscortHeadmanIds`；
                //   · ⭐ **列表为空 ⇒ 默认全部招募**（退回本地自然增长），⛔ 不是"不补员"；
                //   · 选了人，但那些人都不在院驻留 ⇒ **本次不补员**（下面那条日志）。
                List<string> picked = (rec == null) ? null
                    : (escort ? rec.EscortHeadmanIds : rec.GarrisonHeadmanIds);
                if (picked == null || picked.Count == 0)
                {
                    LogDefaultSourceOnce(village, escort);
                    return PickLocalBasicTroop(village);
                }

                List<Hero> heads = GetStationedHeadmenSafe(village);
                // 在**被选中且仍在驻留**的头人里轮流取一个（避免每天都只补同一条兵种线）
                for (int k = 0; k < heads.Count; k++)
                {
                    int idx = ((escort ? _escortRotate : _garrisonRotate) + k) % heads.Count;
                    Hero h = heads[idx];
                    if (h == null) continue;
                    if (!picked.Contains(h.StringId)) continue;

                    CharacterObject t = MeritTroopTreeService.ResolveHeadmanEntryTroop(h);
                    if (t != null && !t.IsHero)
                    {
                        if (escort) _escortRotate = (idx + 1) % heads.Count;
                        else _garrisonRotate = (idx + 1) % heads.Count;
                        return t;
                    }
                }

                MeritDebug.Log(LogTag, string.Format(
                    "[兵源] {0}（{1}）选中的头人都已不在本院驻留（或取不到兵种树一级兵）⇒ 本次不补员",
                    village != null ? village.StringId : "?", escort ? "护民队" : "驻军"));
                return null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "兵源解析异常: " + ex.Message);
            }

            return PickLocalBasicTroop(village);
        }

        /// <summary>「未选头人 ⇒ 按本地基础兵补员」每院每次会话只报一行（驻军 / 护民队各一条，防每日刷屏）</summary>
        private static void LogDefaultSourceOnce(Settlement village, bool escort)
        {
            try
            {
                string id = (village != null) ? village.StringId : "?";
                if (!_garrisonDefaultLogged.Add(escort ? (id + "|e") : (id + "|g"))) return;
                MeritDebug.Log(LogTag, string.Format(
                    "[兵源] {0}（{1}）未选头人（初始状态）⇒ 按本地基础兵补员：默认全部招募",
                    id, escort ? "护民队" : "驻军"));
            }
            catch { }
        }

        /// <summary>驻军的头人轮取游标（静态、仅本次会话；进程重启后从 0 开始，不影响正确性）</summary>
        private static int _garrisonRotate;

        /// <summary>护民队的头人轮取游标（与驻军各自独立，避免两边永远补同一条兵种线）</summary>
        private static int _escortRotate;

        /// <summary>取驻留头人的**实际 Hero 列表**（跳过解析不出的），供"多选兵源"使用</summary>
        public static List<Hero> GetStationedHeadmenSafe(Settlement village)
        {
            var list = new List<Hero>();
            try
            {
                var heads = MeritHallManager.GetStationedHeadmen(village);
                if (heads == null) return list;
                for (int i = 0; i < heads.Count; i++)
                {
                    if (heads[i] == null || string.IsNullOrEmpty(heads[i].HeroStringId)) continue;
                    Hero h = null;
                    try { h = heads[i].GetHero(); } catch { }
                    if (h != null) list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "读驻留头人列表异常: " + ex.Message); }
            return list;
        }

        /// <summary>
        /// 取该村的**基础兵**：`Culture.BasicTroop` ⇒ 取不到退 `EliteBasicTroop`（照 `MeritHallMaidService` 的兜底链）。
        /// ⚠️ 村庄文化优先用 `Settlement.Culture`，拿不到再退 `Village.Bound.Culture`。
        /// </summary>
        private static CharacterObject PickLocalBasicTroop(Settlement village)
        {
            try
            {
                CultureObject culture = null;
                try { culture = village.Culture; } catch { }
                if (culture == null)
                {
                    try { if (village.Village != null && village.Village.Bound != null) culture = village.Village.Bound.Culture; } catch { }
                }
                if (culture == null) return null;

                if (culture.BasicTroop != null && !culture.BasicTroop.IsHero) return culture.BasicTroop;
                if (culture.EliteBasicTroop != null && !culture.EliteBasicTroop.IsHero) return culture.EliteBasicTroop;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取本地兵种异常: " + ex.Message);
            }
            return null;
        }
    }
}
