using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【荣军院 · 头人管理】村庄菜单「头人管理」的实现。
    ///
    /// 【为什么有它】改之前这套操作**散在两处、而且都要绕对话**：
    ///   · 让侍从进院 = 与**侍从对话**（`squire_root` →「去荣军院当个头人吧」→ 再问身份）；
    ///   · 让他离开   = 同一棵树里的「召回」；
    ///   · 换头人身份 = 回村庄菜单另找一项「调整头人身份」。
    ///   维护者原话：「依靠对话太繁琐了」⇒ 现在**在荣军院里一个入口做完全部三件事**。
    ///
    /// 【形式】原生 `MBInformationManager.ShowMultiSelectionInquiry` 的**多层弹窗**
    ///   （与 `MeritHallMenuBehavior` 原来的「调整头人身份」、`VassalEnfeoffDialogBehavior` 的分封选村
    ///   是**同款范式**）⇒ **零 prefab / 零母本改动**；嵌套弹窗在本项目已有既成事实
    ///   （分封：选村 → 二次确认两层）。
    ///
    /// 【口径纪律（本次改造的重点）】
    ///   ⚠️⚠️ 本文件**不做任何状态写入**：
    ///     · 进驻 → `MeritHallStationService.Station(hero, hall, asNoble, …)`
    ///     · 离开 → `MeritHallStationService.Recall(…)`
    ///     · 换身份 → `MeritHallStationService.SetHeadmanIdentity(…)`
    ///   —— 三个**唯一出口**，与侍从对话那条老路**完全同源** ⇒ 两条路不会出现状态分叉。
    ///   ⚠️ "谁能进 / 谁在院里"一律调 `MeritHallStationService.CanStation` / `IsStationed`、
    ///     `MeritHallManager.GetStationedHeadmen`（占头人栏位的人）/ `GetStationedStaff`（全部驻留者），
    ///     **不自己重写判据**。
    ///   ⚠️  维护者定案**彻底解耦**后：头人与"占不占头人栏位"由
    ///     `MeritHallStationService.HasHeadmanSlot` 一处决定，**不再认侍女这个身份** ——
    ///     只当酒馆岗位的人（侍女等）天然不在 `GetStationedHeadmen` 里（⇒ 换身份列表自然没有她），
    ///     但在 `GetStationedStaff` 里（⇒ **离开 / 召回列表保留她**，维护者 ：
    ///     「玩家也可以把她带在身边」）。
    /// </summary>
    internal static class MeritHallHeadmanManageUI
    {
        public const string LogTag = "荣军院";

        // ══════════════════════ 第 0 层：驻留角色管理（ 维护者定案）══════════════════════
        //
        // 【维护者原话】「把侍从 mod 中的头人管理改为驻留角色管理，现有的头人管理为 2 级面板内容，
        //   同级加一个驻留管理。可以放入不占头人栏位的侍从。可以参与酒馆相关」
        //
        // 【层级】村庄菜单「驻留角色管理」→ 本层（角色管理）→ 两个**同级**二级面板：
        //   · **头人管理** = 原来的第 1 层主菜单（选派 / 切身份 / 召回），一个字没改，只是下沉一级；
        //   · **驻留管理** = 新的：**只当岗位、不占头人栏位**的人（见 `ShowStaffMenu`）。
        //
        // 【口径纪律】本文件仍然**不做任何状态写入**：三个唯一出口照旧 ——
        //   进驻头人 `MeritHallStationService.Station` / 岗位人员 `MeritHallMaidService.TakePost` /
        //   改岗位 `MeritHallTavernService`（本层直接写 `TavernRoleRaw`，与 `TavernPanelVM.SetRole` 同口径）/
        //   离开 `MeritHallStationService.Recall`。

        /// <summary>入口：村庄菜单「驻留角色管理」点进来（`hall` = 当前村，调用方保证是荣军院）</summary>
        public static void Open(Settlement hall)
        {
            try
            {
                if (hall == null || !MeritHallManager.IsMeritHall(hall))
                {
                    InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院。"));
                    return;
                }

                MeritHallRecord rec = MeritHallManager.FindHall(hall);
                if (rec == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到这座荣军院的记录（详见运行日志）。"));
                    return;
                }

                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();
                List<SquireInfo> all = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();
                int staffOnly = CountStaffOnly(all);
                int stationable = CountStationable(hall);

                string hallName = hall.Name != null ? hall.Name.ToString() : hall.StringId;

                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("headman",
                    string.Format("头人管理（当前头人 {0} 人）", headmen.Count), null));
                elements.Add(new InquiryElement("staff",
                    string.Format("驻留管理（岗位人员 {0} 人，队伍里可派驻 {1} 人）", staffOnly, stationable), null));

                string desc =
                    string.Format("「{0}」驻留 {1} 人：头人 {2} 人、只当岗位 {3} 人。\n", hallName, all.Count, headmen.Count, staffOnly)
                    + "头人：占头人栏位，吃生产与军事加成。\n"
                    + "岗位人员：不占头人栏位，只在酒馆当值（老板 / 侍女 / 乐师 / 佣兵）。\n"
                    + "两边互不影响；召回用头人管理里的那一项。";

                var data = new MultiSelectionInquiryData(
                    titleText: "驻留角色管理",
                    descriptionText: desc,
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "进入",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string id = chosen[0].Identifier as string;
                            if (id == "headman") OpenHeadmanMenu(hall);
                            else if (id == "staff") ShowStaffMenu(hall);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留角色管理：主菜单选择处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.Open异常", ex);
            }
        }

        /// <summary>数出「只当岗位、不占头人栏位」的驻留者（= 全部驻留者 − 占栏位者）。</summary>
        private static int CountStaffOnly(List<SquireInfo> all)
        {
            int n = 0;
            if (all == null) return 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && !MeritHallStationService.HasHeadmanSlot(all[i])) n++;
            }
            return n;
        }

        // ══════════════════════ 第 1 层 A：驻留管理（岗位人员 · 不占头人栏位）══════════════════════

        /// <summary>
        /// 【驻留管理】只当岗位的人：**派岗位 / 改派 / 召回**（维护者  选定三项）。
        /// ⚠️ 这些人**不占头人栏位**（`IsStaffOnly = true`）、不进名流、不吃产业/军事加成，
        ///   他的收益走**酒馆**那条线（占一个岗位、在酒馆场景里当值）。
        /// </summary>
        private static void ShowStaffMenu(Settlement hall)
        {
            try
            {
                List<SquireInfo> all = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();
                List<SquireInfo> staffOnly = new List<SquireInfo>();
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i] != null && !MeritHallStationService.HasHeadmanSlot(all[i])) staffOnly.Add(all[i]);
                }

                var elements = new List<InquiryElement>();
                int stationable = CountStationable(hall);
                elements.Add(new InquiryElement("place",
                    string.Format("派岗位人员进院（队伍里可派驻 {0} 人）", stationable), null));
                if (staffOnly.Count > 0)
                {
                    elements.Add(new InquiryElement("rerole",
                        string.Format("改派酒馆岗位（当前岗位人员 {0} 人）", staffOnly.Count), null));
                    elements.Add(new InquiryElement("recall",
                        string.Format("让他离开 · 召回（当前岗位人员 {0} 人）", staffOnly.Count), null));
                }

                // 岗位占用一览（谁是侍从当值、谁靠原生 NPC 顶班）
                string hallName = hall.Name != null ? hall.Name.ToString() : hall.StringId;
                string desc = string.Format("「{0}」岗位人员 {1} 人：不占头人栏位，只在酒馆当值。\n", hallName, staffOnly.Count)
                            + BuildRoleSummary(hall)
                            + "\n宿客与赌客由系统自动安排，不用手动指定。";

                var data = new MultiSelectionInquiryData(
                    titleText: "驻留管理",
                    descriptionText: desc,
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选择",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string id = chosen[0].Identifier as string;
                            if (id == "place") ShowPlaceStaffPicker(hall);
                            else if (id == "rerole") ShowReRolePicker(hall);
                            else if (id == "recall") ShowStaffRecallPicker(hall);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：菜单选择处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowStaffMenu异常", ex);
            }
        }

        /// <summary>「岗位占用」那几行：每个岗位是**侍从当值**还是**原生 NPC 顶班**。</summary>
        private static string BuildRoleSummary(Settlement hall)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                MeritHallTavernRole[] roles = MeritHallTavernService.GetManualRoles();
                for (int i = 0; i < roles.Length; i++)
                {
                    MeritHallTavernRole role = roles[i];
                    SquireInfo holder = MeritHallTavernService.GetRoleHolder(hall, role);
                    string who;
                    if (holder == null) who = "空位（由本地人顶班）";
                    else
                    {
                        Hero h = MeritDataManager.FindBoundHero(holder.HeroStringId);
                        who = (h != null && h.Name != null) ? h.Name.ToString() : holder.HeroStringId;
                    }
                    sb.Append("· ").Append(MeritHallTavernService.GetRoleName(role)).Append("：").Append(who).Append('\n');
                }
                return sb.ToString().TrimEnd('\n');
            }
            catch { return "（岗位占用读取失败）"; }
        }

        // ══════════════════════ 第 2 层 B1：派岗位人员进院 ══════════════════════

        /// <summary>列队伍里可派驻的人 ⇒ 再选岗位 ⇒ `TakePost` 一次性落位（驻留 + 岗位）。</summary>
        private static void ShowPlaceStaffPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                int blocked = 0;
                string firstReason = null;

                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    string reason;
                    if (!MeritHallStationService.CanStation(hero, hall, out reason))
                    {
                        if (SquireManager.IsSquire(hero) && hero.IsAlive)
                        {
                            blocked++;
                            if (firstReason == null) firstReason = reason;
                        }
                        continue;
                    }
                    elements.Add(new InquiryElement(hero.StringId,
                        hero.Name != null ? hero.Name.ToString() : hero.StringId, null));
                }

                if (elements.Count == 0)
                {
                    string msg = blocked > 0
                        ? string.Format("队伍里没有现在能派驻的侍从（{0} 人不可派驻：{1}）", blocked, firstReason)
                        : "队伍里没有可派驻的侍从（只有本人就在你队伍里、且没有自己部队的侍从能进驻）。";
                    InformationManager.DisplayMessage(new InformationMessage(msg));
                    MeritDebug.Log(LogTag, "[驻留管理] 派岗位：无候选人｜" + msg);
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "派岗位人员进院",
                    descriptionText: "选一位侍从进本院当岗位人员（不占头人栏位，只在酒馆当值）。\n"
                        + "只有本人就在你队伍里、且没带自己部队的侍从可以进驻。"
                        + (blocked > 0 ? string.Format("\n（另有 {0} 人因故不能进驻：{1}）", blocked, firstReason) : ""),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选他",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            Hero hero = MeritDataManager.FindBoundHero(chosen[0].Identifier as string);
                            if (hero == null) return;
                            ShowPlaceRolePicker(hall, hero);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：派岗位选中处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowPlaceStaffPicker异常", ex);
            }
        }

        /// <summary>选岗位 ⇒ `TakePost` 一次落位。空位排前、已被占的照列但标注（可抢）。</summary>
        private static void ShowPlaceRolePicker(Settlement hall, Hero hero)
        {
            try
            {
                string name = (hero != null && hero.Name != null) ? hero.Name.ToString() : "他";
                var elements = new List<InquiryElement>();

                var empty = new List<InquiryElement>();
                var taken = new List<InquiryElement>();
                MeritHallTavernRole[] roles = MeritHallTavernService.GetManualRoles();
                for (int i = 0; i < roles.Length; i++)
                {
                    MeritHallTavernRole role = roles[i];
                    SquireInfo holder = MeritHallTavernService.GetRoleHolder(hall, role);
                    if (holder == null)
                        empty.Add(new InquiryElement(((int)role).ToString(), MeritHallTavernService.GetRoleName(role), null));
                    else
                        taken.Add(new InquiryElement(((int)role).ToString(),
                            MeritHallTavernService.GetRoleName(role) + "（已有人当值，选他会顶掉他）", null));
                }
                elements.AddRange(empty);
                elements.AddRange(taken);
                elements.Add(new InquiryElement("none", "暂不指定岗位（系统随机安排宿客/赌客）", null));

                var data = new MultiSelectionInquiryData(
                    titleText: "让他当什么",
                    descriptionText: string.Format("把 {0} 留在本院当岗位人员。\n岗位只影响酒馆（站位与是否有人当值），不影响头人栏位。", name),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "就这个",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string pick = chosen[0].Identifier as string;
                            MeritHallTavernRole role = MeritHallTavernRole.None;
                            int raw;
                            if (pick != null && pick != "none" && int.TryParse(pick, out raw))
                                role = (MeritHallTavernRole)raw;

                            // 唯一落位出口：驻留 + 岗位一次事务（不占头人栏位）
                            bool ok = MeritHallMaidService.TakePost(hero, hall, role);
                            if (ok)
                            {
                                MeritDebug.Log(LogTag, string.Format("[驻留管理] 已派驻岗位人员：{0}｜岗位={1}｜院={2}",
                                    hero.StringId, MeritHallTavernService.GetRoleName(role), hall.StringId));
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "{0} 已留在本院当岗位人员（{1}），不占头人栏位。",
                                    name, MeritHallTavernService.GetRoleName(role))));
                            }
                            else
                            {
                                InformationManager.DisplayMessage(new InformationMessage(
                                    name + " 没能留在本院（详见运行日志）。"));
                            }
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：派岗位执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowPlaceRolePicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 B2：改派酒馆岗位 ══════════════════════

        /// <summary>改派：列本院岗位人员 ⇒ 选新岗位（只动 `TavernRoleRaw`，绝不碰身份位）。</summary>
        private static void ShowReRolePicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                List<SquireInfo> all = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();
                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    if (info == null || MeritHallStationService.HasHeadmanSlot(info)) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;
                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    elements.Add(new InquiryElement(info.HeroStringId,
                        string.Format("{0}（当前岗位：{1}）", name, MeritHallTavernService.GetRoleName(info.TavernRoleRaw)), null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有岗位人员，先用「派岗位人员进院」。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "改派酒馆岗位",
                    descriptionText: "选一位岗位人员，再给他换一个岗位。\n只改岗位，不动他的驻留身份（本来就只当岗位、不占头人栏位）。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选他",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            SquireInfo info = SquireManager.GetSquireByStringId(chosen[0].Identifier as string);
                            if (info == null) return;
                            ShowReRoleTargetPicker(hall, info);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：改派选中处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowReRolePicker异常", ex);
            }
        }

        private static void ShowReRoleTargetPicker(Settlement hall, SquireInfo info)
        {
            try
            {
                Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                string name = (hero != null && hero.Name != null) ? hero.Name.ToString() : info.HeroStringId;
                var elements = new List<InquiryElement>();

                MeritHallTavernRole[] roles = MeritHallTavernService.GetManualRoles();
                for (int i = 0; i < roles.Length; i++)
                {
                    MeritHallTavernRole role = roles[i];
                    bool isCurrent = info.TavernRoleRaw == (int)role;
                    SquireInfo holder = MeritHallTavernService.GetRoleHolder(hall, role);
                    string label = MeritHallTavernService.GetRoleName(role);
                    if (isCurrent) label += "（当前）";
                    else if (holder != null) label += "（已有人当值，选他会顶掉他）";
                    elements.Add(new InquiryElement(((int)role).ToString(), label, null));
                }
                elements.Add(new InquiryElement("none", "改成未指派（系统随机安排宿客/赌客）", null));

                var data = new MultiSelectionInquiryData(
                    titleText: "换成哪个岗位",
                    descriptionText: string.Format("给 {0} 换岗位。", name),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "改派",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string pick = chosen[0].Identifier as string;
                            int raw = 0;
                            if (pick != null && pick != "none") int.TryParse(pick, out raw);

                            // ⚠️ 只动岗位这一个字段 —— 身份位（`IsStaffOnly`）**绝不碰**（两轴独立）。
                            bool wasMaid = MeritHallMaidService.IsStationedMaid(info);
                            info.TavernRoleRaw = raw;
                            MeritDebug.Log(LogTag, string.Format("[驻留管理] 改派岗位：{0} → {1}",
                                info.HeroStringId, MeritHallTavernService.GetRoleName(raw)));

                            if (wasMaid && raw != (int)MeritHallTavernRole.Wench)
                            {
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "{0} 原是本院侍女，改派后侍女位空缺：酒馆收入里她的那份 +10% 消失，"
                                    + "酒馆场景里的侍女站位改由本地人顶班。", name)));
                            }
                            else
                            {
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "{0} 的岗位已改为 {1}。", name, MeritHallTavernService.GetRoleName(raw))));
                            }
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：改派执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowReRoleTargetPicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 B3：岗位人员召回 ══════════════════════

        /// <summary>召回：只列**岗位人员**（头人走「头人管理」里那一项 —— 两边列表口径分明）。</summary>
        private static void ShowStaffRecallPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                List<SquireInfo> all = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();
                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    if (info == null || MeritHallStationService.HasHeadmanSlot(info)) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;
                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    elements.Add(new InquiryElement(info.HeroStringId,
                        string.Format("{0}（岗位：{1}）", name, MeritHallTavernService.GetRoleName(info.TavernRoleRaw)), null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有岗位人员。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "岗位人员 · 召回",
                    descriptionText: "选一位让本院放人，他会回到你的队伍、不再当值。\n"
                        + "只作用于岗位人员；头人的召回在「头人管理」里。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "召回",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            Hero hero = MeritDataManager.FindBoundHero(chosen[0].Identifier as string);
                            if (hero == null) return;
                            string reason;
                            bool ok = MeritHallStationService.Recall(hero, out reason);
                            MeritDebug.Log(LogTag, string.Format("[驻留管理] 召回：{0}｜结果={1}｜{2}",
                                hero.StringId, ok, reason ?? "已离开荣军院"));
                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("驻留管理：召回执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowStaffRecallPicker异常", ex);
            }
        }

        // ══════════════════════ 第 1 层 B：头人管理（原第 1 层，整体下沉一级）══════════════════════

        /// <summary>原「头人管理」主菜单（三个动作：选派 / 切身份 / 召回）—— 内容一字未改，只降为二级。
        /// `public` 供「领地管理面板」那个直达头人一支的按钮调用（`TerritoryPanelVM.ExecuteHeadman`）。</summary>
        public static void OpenHeadmanMenu(Settlement hall)
        {
            try
            {
                if (hall == null || !MeritHallManager.IsMeritHall(hall))
                {
                    InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院。"));
                    return;
                }

                MeritHallRecord rec = MeritHallManager.FindHall(hall);
                if (rec == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到这座荣军院的记录（详见运行日志）。"));
                    return;
                }

                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();
                // ⭐  解耦后"头人"与"驻留者"是两回事 ⇒ 主菜单两个数字都要报，
                //   否则只当岗位的人（侍女）会显得"院里有 N 人却只显示 N-1"，玩家会以为丢了人。
                List<SquireInfo> stationed = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();
                int nobleSlots = MeritHallManager.GetNobleSlots(rec.Level);
                int squireSlots = MeritHallManager.GetSquireSlots(rec.Level);
                int nobles = MeritHallManager.CountNobleHeadmen(hall);
                int commoners = MeritHallManager.CountCommonerHeadmen(hall);
                int commonerSlots = squireSlots - nobleSlots;
                if (commonerSlots < 0) commonerSlots = 0;

                int stationable = CountStationable(hall);

                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("station",
                    string.Format("选派侍从进入荣军院（队伍里可派驻 {0} 人）", stationable), null));
                elements.Add(new InquiryElement("swap",
                    string.Format("切换头人身份（当前头人 {0} 人）", headmen.Count), null));
                elements.Add(new InquiryElement("leave",
                    string.Format("离开荣军院 · 召回（当前驻留 {0} 人）", stationed.Count), null));

                string hallName = hall.Name != null ? hall.Name.ToString() : hall.StringId;
                string desc = string.Format(
                    "「{0}」驻留 {1} 人，其中头人 {2} 人：平民 {3}/{4}，贵族 {5}/{6}。\n"
                    + "平民：每人 +10% 生产；贵族：军事增益（三级院才有贵族栏位）。\n"
                    + "只当酒馆岗位的人（侍女等）不占头人栏位、不计入上面的头人数，但他们照样算驻留人员。\n"
                    + "身份只在当值期间有效；换身份与召唤回队都用「离开 / 切换」两项。",
                    hallName, stationed.Count, headmen.Count, commoners, commonerSlots, nobles, nobleSlots);

                var data = new MultiSelectionInquiryData(
                    titleText: "头人管理",
                    descriptionText: desc,
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选择",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string id = chosen[0].Identifier as string;
                            if (id == "station") ShowStationPicker(hall);
                            else if (id == "swap") ShowSwapPicker(hall);
                            else if (id == "leave") ShowLeavePicker(hall);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：主菜单选择处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.Open异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 A：选派侍从进入荣军院 ══════════════════════

        private static void ShowStationPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                int blocked = 0;
                string firstReason = null;

                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    string reason;
                    if (!MeritHallStationService.CanStation(hero, hall, out reason))
                    {
                        // ⚠️ 只统计"人是活的、但当前不能派驻"的这类（已驻留/已阵亡的不算噪声）
                        if (SquireManager.IsSquire(hero) && hero.IsAlive)
                        {
                            blocked++;
                            if (firstReason == null) firstReason = reason;
                        }
                        continue;
                    }

                    string name = hero.Name != null ? hero.Name.ToString() : hero.StringId;
                    elements.Add(new InquiryElement(hero.StringId, name, null));
                }

                if (elements.Count == 0)
                {
                    string msg = blocked > 0
                        ? string.Format("队伍里没有现在能派驻的侍从（{0} 人不可派驻：{1}）", blocked, firstReason)
                        : "队伍里没有可派驻的侍从（只有本人就在你队伍里、且没有自己部队的侍从能进驻）。";
                    InformationManager.DisplayMessage(new InformationMessage(msg));
                    MeritDebug.Log(LogTag, "[头人管理] 选派：无可派驻侍从｜" + msg);
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "选派侍从进入荣军院",
                    descriptionText: "选择一位侍从进驻本院当值。\n"
                        + "只有本人就在你队伍里、且没有带自己部队的侍从可以进驻。"
                        + (blocked > 0 ? string.Format("\n（另有 {0} 人因故不能进驻：{1}）", blocked, firstReason) : ""),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "选他",
                    negativeText: "返回",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;
                            ShowIdentityPicker(hall, hero);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：选派选中处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowStationPicker异常", ex);
            }
        }

        // ══════════════════════ 第 3 层 A：选身份并派驻 ══════════════════════

        private static void ShowIdentityPicker(Settlement hall, Hero hero)
        {
            try
            {
                string name = hero != null && hero.Name != null ? hero.Name.ToString() : "他";

                string nobleReason;
                bool nobleOk = MeritHallStationService.CanBeNobleHeadman(hall, out nobleReason);

                var elements = new List<InquiryElement>();
                elements.Add(new InquiryElement("commoner", "平民头人（每人 +10% 生产）", null));
                // ⚠️ 贵族栏位不可用时**不列出该项**（而不是列一条点了没反应的）：
                //    原因写进下面的描述里，玩家照样知道为什么。零猜测：不去赌 InquiryElement 的灰显重载。
                if (nobleOk) elements.Add(new InquiryElement("noble", "贵族头人（军事增益）", null));

                var data = new MultiSelectionInquiryData(
                    titleText: "以什么身份当值",
                    descriptionText: nobleOk
                        ? string.Format("把 {0} 留在本院当值。贵族栏位可用。", name)
                        : string.Format("把 {0} 留在本院当值。贵族栏位当前不可用：{1}", name, nobleReason),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "就这个",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            bool asNoble = (chosen[0].Identifier as string) == "noble";

                            string reason;
                            // ⭐ 唯一出口（与侍从对话那条老路同源）：驻留 + 设身份一次事务
                            bool ok = MeritHallStationService.Station(hero, hall, asNoble, out reason);

                            if (ok && string.IsNullOrEmpty(reason))
                                MeritDebug.Log(LogTag, string.Format(
                                    "[头人管理] 已派驻：{0}｜身份={1}｜院={2}",
                                    hero.StringId, asNoble ? "贵族" : "平民", hall.StringId));
                            else if (ok)
                                MeritDebug.Log(LogTag, string.Format(
                                    "[头人管理] 已派驻但身份未落定：{0}｜{1}", hero.StringId, reason));

                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                            else if (ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：派驻执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowIdentityPicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 B：切换头人身份 ══════════════════════

        private static void ShowSwapPicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                List<SquireInfo> headmen = MeritHallManager.GetStationedHeadmen(hall) ?? new List<SquireInfo>();

                foreach (SquireInfo info in headmen)
                {
                    if (info == null) continue;
                    // ⚠️  解耦后：`GetStationedHeadmen` 已经只返回**占头人栏位**的人，
                    //    只当岗位的（侍女等）根本不在这一份里 ⇒ 这里不再需要认侍女的特判。
                    //    （防回归的兜底仍在唯一出口 `SetHeadmanIdentity` 里。）

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    string target = info.IsNobleHeadman ? "改成平民" : "改成贵族";
                    elements.Add(new InquiryElement(hero.StringId,
                        string.Format("{0}（当前：{1} → {2}）", name, info.IsNobleHeadman ? "贵族" : "平民", target),
                        null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有可切换身份的头人。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "切换头人身份",
                    descriptionText: "选一位头人，在「平民 ⇄ 贵族」之间切换。\n贵族需要三级院的贵族栏位，栏位满时会拒绝并说明原因。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "切换",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;

                            SquireInfo info = SquireManager.GetSquireByHero(hero);
                            if (info == null) return;

                            bool target = !info.IsNobleHeadman;   // 取反
                            string reason;
                            // ⭐ 唯一出口
                            bool ok = MeritHallStationService.SetHeadmanIdentity(hero, hall, target, out reason);
                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：切换身份执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowSwapPicker异常", ex);
            }
        }

        // ══════════════════════ 第 2 层 C：离开荣军院（召回）══════════════════════

        private static void ShowLeavePicker(Settlement hall)
        {
            try
            {
                var elements = new List<InquiryElement>();
                // ⭐  解耦后：召回是"院里放人"，所以列**全部驻留者**
                //   （只当岗位的侍女也在这一份里 —— 维护者 ：「玩家也可以把她带在身边」）。
                List<SquireInfo> stationed = MeritHallManager.GetStationedStaff(hall) ?? new List<SquireInfo>();

                foreach (SquireInfo info in stationed)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;

                    // 带走后她按 `MeritHallMaidService.IsMaidPostActive` 自动不再当值。
                    bool isMaid = MeritHallMaidService.IsStationedMaid(info);
                    string name = hero.Name != null ? hero.Name.ToString() : info.HeroStringId;
                    string role = isMaid ? "侍女"
                        : (!MeritHallStationService.HasHeadmanSlot(info) ? "岗位人员"
                            : (info.IsNobleHeadman ? "贵族头人" : "平民头人"));
                    elements.Add(new InquiryElement(hero.StringId,
                        string.Format("{0}（{1}）", name, role), null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("本院现在没有驻留的人。"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "离开荣军院（召回）",
                    descriptionText: "选一位让本院放人，他会回到你的队伍、不再当值。\n"
                        + "侍女离开后不再提供本院酒馆加成，但本院不会再出第二位侍女。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "召他回来",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero hero = MeritDataManager.FindBoundHero(heroId);
                            if (hero == null) return;

                            string reason;
                            // ⭐ 唯一出口（含 ClearStationFlags 收尾；外部召回看守对同一处写入）
                            bool ok = MeritHallStationService.Recall(hero, out reason);
                            MeritDebug.Log(LogTag, string.Format("[头人管理] 召回：{0}｜结果={1}｜{2}",
                                hero.StringId, ok, ok ? "已离开荣军院" : reason));
                            if (!ok && !string.IsNullOrEmpty(reason))
                                InformationManager.DisplayMessage(new InformationMessage(reason));
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("头人管理：召回执行异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanManageUI.ShowLeavePicker异常", ex);
            }
        }

        // ══════════════════════ 小工具 ══════════════════════

        /// <summary>队伍里现在能派驻的侍从数（只用于主菜单上的提示数字；判据走同一个 `CanStation`）</summary>
        private static int CountStationable(Settlement hall)
        {
            int n = 0;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null) continue;
                    string reason;
                    if (MeritHallStationService.CanStation(hero, hall, out reason)) n++;
                }
            }
            catch { }
            return n;
        }
    }
}
