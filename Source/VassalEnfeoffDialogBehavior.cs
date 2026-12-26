using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领分封 · 对话入口】—— 与见习骑士对话即可受封（设计 §2.2 的流程，MVP 版）。
    ///
    /// 【挂在哪棵树】⭐ 挂 **`squire_root`**：侍从与玩家对话时会被 `SquireDialogCampaignBehavior`
    ///   用高优先级从 `start` 截到我们自己的对话树，**根本走不到原生 `hero_main_options`**
    ///   （这一点在身份转换那次已经踩过，见内部经验记录 6.48 ③）。
    ///
    /// 【流程】入口 → 他回应 → 玩家选「封你为骑士」→ **村庄列表**（原生多选弹窗）
    ///   → **二次确认**（写明费用）→ `VassalClanService.TryEnfeoff` → 屏幕提示 + 日志。
    ///
    /// ⚠️ **一切判定与执行都在 `VassalClanService`**（唯一出口）；本文件只负责"问"和"显示"。
    /// ⚠️ MVP 简化：家族名用默认「始祖名 + 家族」（设计允许自定义，留待后续加输入框）。
    /// </summary>
    public class VassalEnfeoffDialogBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                // 入口：他有资格受封时才出现（条件里给出人话理由，写在日志里）
                starter.AddPlayerLine(
                    "merit_enfeoff_entry", "squire_root", "merit_enfeoff_talk",
                    "{=!}我有一件大事与你商议。", CanEnfeoffAnyCondition, null);

                // 他的回应
                starter.AddDialogLine(
                    "merit_enfeoff_answer", "merit_enfeoff_talk", "merit_enfeoff_choice",
                    "{=!}请讲，我这条命本就是您的。", null, null);

                // 玩家选项①：封为骑士（弹村庄列表）
                starter.AddPlayerLine(
                    "merit_enfeoff_grant", "merit_enfeoff_choice", "close_window",
                    "{=!}你功勋卓著。我封你为骑士，替你在我的领地上择一处立骑士领。",
                    CanEnfeoffCondition, ShowVillagePicker);
                // 玩家选项②：册封为封臣（大定居点；与村庄分封同一套话术，只是目标换成城/堡）
                starter.AddPlayerLine(
                    "merit_enfeoff_domain", "merit_enfeoff_choice", "close_window",
                    "{=!}你功勋卓著。我封你为封臣，替你在我的领地上择一处城镇或城堡。",
                    CanEnfeoffDomainCondition, ShowDomainPicker);

                // 玩家选项②：再想想
                // ⭐  深夜（维护者报）：原来目标写的是 `close_window` ⇒ 选它会**直接退出对话**；
                //   ⇒ 改成退回侍从对话根节点 `squire_root` = **退到上一级**，玩家还能接着聊别的。
                starter.AddPlayerLine(
                    "merit_enfeoff_later", "merit_enfeoff_choice", "squire_root",
                    "{=!}容我再想想。", null, null);

                MeritDebug.Log(VassalClanService.LogTag,
                    "[附庸] 分封对话入口已注册（squire_root：有一件大事 → 骑士=选村庄 / 封臣=选城镇或城堡 → 二次确认）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：注册分封对话失败（功能不可用，其余不受影响）", ex);
            }
        }

        // ══════════════════════ 条件 ══════════════════════

        /// <summary>对话对象现在能不能受封（判据全在 `VassalClanService.CanEnfeoff`，这里只转调 + 记账日志）</summary>
        private static bool CanEnfeoffCondition()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                string reason;
                bool ok = VassalClanService.CanEnfeoff(hero, out reason);
                if (!ok)
                {
                    // ⚠️ 只在他"确实是侍从"时才记这条（否则每次与别人说话都刷屏）
                    if (hero != null && SquireManager.IsSquire(hero))
                        MeritDebug.Log(VassalClanService.LogTag,
                            "[附庸] 分封入口不显示：" + (hero.Name != null ? hero.Name.ToString() : hero.StringId) + "｜" + reason);
                }
                return ok;
            }
            catch { return false; }
        }

        /// <summary>「我有一件大事」根入口：村庄分封 **或** 大定居点分封任一可行</summary>
        private static bool CanEnfeoffAnyCondition()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                string reason;
                // 先查大定居点：可行就直接放行，避免为"没有村"的骑士刷村庄失败日志
                if (VassalClanService.CanEnfeoffDomain(hero, out reason)) return true;
                return VassalClanService.CanEnfeoff(hero, out reason);
            }
            catch { return false; }
        }

        /// <summary>大定居点子选项的显示条件（无家族、军衔5、金币/名额/可封地）</summary>
        private static bool CanEnfeoffDomainCondition()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                string reason;
                return VassalClanService.CanEnfeoffDomain(hero, out reason);
            }
            catch { return false; }
        }

        private static void ShowDomainPicker()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                if (hero == null) return;
                SquireDomainPickerUI.ShowEnfeoffNewFamily(hero, null);
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：打开大定居点分封弹窗异常", ex); }
        }

        // ══════════════════════ 村庄列表 → 二次确认 → 受封 ══════════════════════

        /// <summary>见习骑士受封（原入口）：转调共用实现 —— **一份实现、两个入口**</summary>
        /// <summary>
        /// 弹窗的三种用途（ 深夜把原来的 `bool regrant` 提成枚举 —— 因为多了「搬迁」这第三种）：
        /// · `Initial` = 见习骑士**初次受封**（`TryEnfeoff`：换身份 + 建家族 + 立骑士领）
        /// · `Regrant` = **无封地**的附庸**重新安排**（`TryGrantEstate`：只立骑士领）
        /// · `Move`    = **有封地**的附庸**搬迁**（`TryMoveEstate`：拆旧 + 立新，驻军随迁）
        /// </summary>
        public enum EnfeoffMode { Initial = 0, Regrant = 1, Move = 2, MigrateFromDomain = 3 }

        private static void ShowVillagePicker()
        {
            ShowVillagePickerFor(Hero.OneToOneConversationHero, EnfeoffMode.Initial);
        }

        /// <summary>
        /// **弹「可用的村庄」列表 → 二次确认 → 执行**（⚠️ **三个入口共用这一份实现**）：
        /// · `Initial` ⇒ 见习骑士**初次受封**；`Regrant` ⇒ 无封地的附庸**重新安排**；
        ///   `Move` ⇒ 有封地的附庸**搬迁**（⭐  深夜，维护者报"调整封地里只有收回没移动"）。
        ///   ⭐ `Regrant` 就是维护者「收回封地只是调动 ⇒ 必须能再派回去」的落点（调用方 `VassalLordDialogBehavior`）。
        /// ⚠️ 判定与执行**全在 `VassalClanService`**（唯一出口）；本文件只负责"问"和"显示"。
        /// </summary>
        /// <summary>
        /// 【村庄菜单入口 ·  新增】**在指定村庄里**挑一位受封对象。
        /// 与对话入口（`ShowVillagePickerFor`）**方向相反、但共用同一份实现**：
        ///   这里村庄已经定了（玩家站在那座村里点了「分封给骑士」）⇒ 只需选人；
        ///   选完之后照样走同一个 `ConfirmAndExecute`（二次确认 → `VassalClanService.TryEnfeoff`）。
        ///
        /// ⚠️ 人侧的候选判据**一律转调** `VassalClanService.CanEnfeoff`（唯一出口：战功 / 关系 / 金币 /
        ///   家族上限 / 是否已受封 全在里面）—— **不在这里重写任何一条**。
        /// ⚠️ 村子侧的可行性（是不是村庄 / 已有骑士领 / 已是荣军院 / 在不在玩家领地）由**菜单项 condition**
        ///   先判过（同样转调 `CanEnfeoffVillage`），所以本方法不再重复判 —— 两处判据同源，不会分叉。
        /// </summary>
        public static void ShowSquirePickerFor(Settlement village)
        {
            try
            {
                if (village == null) return;

                var elements = new List<InquiryElement>();
                int blocked = 0;
                string firstReason = null;

                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;

                    string reason;
                    if (!VassalClanService.CanEnfeoff(hero, out reason))
                    {
                        // 只统计"本来就在候选池里"的人（是侍从、且没被俘），避免把无关英雄算成噪声
                        if (SquireManager.IsSquire(hero) && !hero.IsPrisoner)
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
                        ? string.Format("现在没有符合分封条件的侍从（{0} 人未通过：{1}）", blocked, firstReason)
                        : "现在没有符合分封条件的侍从（需要见习骑士以上、与你关系足够、且金币够付仪式与建设费）。";
                    InformationManager.DisplayMessage(new InformationMessage(msg));
                    MeritDebug.Log(VassalClanService.LogTag, "[附庸] 分封选人：无候选｜" + msg);
                    return;
                }

                string villageName = village.Name != null ? village.Name.ToString() : village.StringId;

                var data = new MultiSelectionInquiryData(
                    titleText: "择一位分封为骑士",
                    descriptionText: string.Format(
                        "把「{0}」作为他的骑士领（村庄归属不变）。仪式与建设共需 {1} 金币，选完还要再确认一次。"
                        + (blocked > 0 ? string.Format("\n（另有 {0} 人未通过：{1}）", blocked, firstReason) : ""),
                        villageName, VassalClanService.TotalCost),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "封他",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string heroId = chosen[0].Identifier as string;
                            Hero squire = MeritDataManager.FindBoundHero(heroId);
                            if (squire == null) return;
                            // ⭐ 复用对话入口那份二次确认与执行 —— 一份实现、两个入口
                            ConfirmAndExecute(squire, village.StringId, EnfeoffMode.Initial);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("附庸：村庄菜单选人后处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：ShowSquirePickerFor异常", ex);
            }
        }

        public static void ShowVillagePickerFor(Hero target, EnfeoffMode mode)
        {
            try
            {
                Hero squire = target;
                if (squire == null)
                {
                    MeritDebug.Log(VassalClanService.LogTag, "[附庸] 村庄列表未弹出：对话对象为空");
                    return;
                }

                List<Settlement> villages = VassalClanService.GetAvailableVillages();
                if (villages.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("你名下没有可用的村庄。"));
                    return;
                }

                var elements = new List<InquiryElement>();
                foreach (Settlement v in villages)
                {
                    try
                    {
                        string boundName = (v.Village != null && v.Village.Bound != null && v.Village.Bound.Name != null)
                            ? v.Village.Bound.Name.ToString() : "（无所属）";
                        int hearth = (int)(v.Village != null ? v.Village.Hearth : 0f);   // ⚠️ Hearth 是 float
                        // ⚠️  维护者指出：这里原写「炉火 N」= hearths 的直译，而**游戏中文版用的是「户数」**
                        //    ⇒ 玩家可见文本必须跟原生文案对齐，不能自己直译。
                        string label = string.Format("{0}（属 {1}｜户数 {2}）",
                            v.Name != null ? v.Name.ToString() : v.StringId, boundName, (int)hearth);
                        elements.Add(new InquiryElement(v.StringId, label, null));
                    }
                    catch { }
                }
                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("村庄列表构造失败（见日志）。"));
                    return;
                }

                string targetName = squire.Name != null ? squire.Name.ToString() : "他";

                // ⚠️ 三种用途的标题 / 说明 / 按钮文案（ 深夜按 mode 分流；费用口径同一个 `TotalCost`）
                string titleText = mode == EnfeoffMode.Initial ? "择一处立骑士领"
                    : (mode == EnfeoffMode.Move ? "把他的骑士领挪到哪一处"
                    : (mode == EnfeoffMode.MigrateFromDomain ? "把他的领地换成村庄" : "给他安排一处新的封地"));
                string descText;
                if (mode == EnfeoffMode.Initial)
                    descText = string.Format("封 {0} 为骑士，仪式与建设共需 {1} 金币。村庄归属不变，只是把该村作为他的骑士领。",
                        targetName, VassalClanService.TotalCost);
                else if (mode == EnfeoffMode.Move)
                    descText = string.Format("把 {0} 的骑士领整座搬到新村庄，费用同样是 {1} 金币。他的家族、部队与身份都不变；旧村的驻军会一起搬过去。",
                        targetName, VassalClanService.TotalCost);
                else if (mode == EnfeoffMode.MigrateFromDomain)
                    descText = string.Format("把他名下的城镇/城堡领地换成村庄骑士领，建设费 {0} 金币。旧领地会回到你的家族；他的家族与队伍原样不动。",
                        VassalClanService.TotalCost);
                else
                    descText = string.Format("「{0}」的封地已经收回。现在重新给他安排一处骑士领，建设费同样是 {1} 金币（他的家族、部队与身份都不变）。",
                        targetName, VassalClanService.TotalCost);

                var data = new MultiSelectionInquiryData(
                    titleText: titleText,
                    descriptionText: descText,
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: mode == EnfeoffMode.Regrant ? "就这里" : "选这里",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            if (!(chosen[0].Identifier is string villageId)) return;
                            ConfirmAndExecute(squire, villageId, mode);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("附庸：选中村庄后处理异常", ex); }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);

                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：ShowVillagePicker异常", ex);
            }
        }

        /// <summary>
        /// 二次确认（写明村庄与费用）⇒ 通过则执行。
        /// ⚠️ `mode` 分流的是**执行入口**（受封 / 重新安排 / 搬迁），提示文案随之换（但费用口径同一个 `TotalCost`）。
        /// </summary>
        /// <summary>（`public`：村庄菜单入口 `ShowSquirePickerFor` 与对话入口**共用这一份实现**）</summary>
        public static void ConfirmAndExecute(Hero squire, string villageId, EnfeoffMode mode)
        {
            try
            {
                Settlement village = VassalClanManager.ResolveVillage(villageId);
                if (village == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到该村庄（可能已易主），请重新选择。"));
                    return;
                }

                string squireName = squire != null && squire.Name != null ? squire.Name.ToString() : "他";
                string villageName = village.Name != null ? village.Name.ToString() : villageId;

                string titleText = mode == EnfeoffMode.Initial ? "确认受封"
                    : (mode == EnfeoffMode.Move ? "确认搬迁"
                    : (mode == EnfeoffMode.MigrateFromDomain ? "确认迁移" : "确认安排"));
                string bodyText;
                if (mode == EnfeoffMode.Initial)
                    bodyText = string.Format("将 {0} 封为骑士，在其上建立骑士领「{1}」，消耗 {2} 金币。",
                        squireName, villageName, VassalClanService.TotalCost);
                else if (mode == EnfeoffMode.Move)
                    bodyText = string.Format("把 {0} 的骑士领迁到「{1}」，消耗 {2} 金币；旧村的驻军会一起搬过去。",
                        squireName, villageName, VassalClanService.TotalCost);
                else if (mode == EnfeoffMode.MigrateFromDomain)
                    bodyText = string.Format("把 {0} 的城镇/城堡领地换成村庄骑士领「{1}」，消耗 {2} 金币；旧领地会回到你的家族。",
                        squireName, villageName, VassalClanService.TotalCost);
                else
                    bodyText = string.Format("把「{0}」作为 {1} 的新骑士领，消耗 {2} 金币。",
                        villageName, squireName, VassalClanService.TotalCost);

                var inquiry = new InquiryData(
                    titleText,
                    bodyText,
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确认",
                    negativeText: "取消",
                    affirmativeAction: () =>
                    {
                        try
                        {
                            string detail;
                            bool ok;
                            if (mode == EnfeoffMode.Initial)
                            {
                                ok = VassalClanService.TryEnfeoff(squire, village, null, out detail);
                            }
                            else if (mode == EnfeoffMode.Move)
                            {
                                // ⭐ 搬迁走 `TryMoveEstate`（拆旧 + 立新，一次事务；立新失败会把旧骑士领原样放回）
                                VassalClanRecord rec = VassalClanManager.FindByFounder(squire != null ? squire.StringId : null);
                                if (rec == null) { detail = "找不到他的附庸档案。"; ok = false; }
                                else ok = VassalClanService.TryMoveEstate(rec, village, out detail);
                            }
                            else if (mode == EnfeoffMode.MigrateFromDomain)
                            {
                                // ⭐ 城/堡 → 村：service 先撤旧领地，再走村庄授封（失败回滚旧领地）
                                ok = SquireDomainGrantService.TryMigrateFief(squire, village, out detail);
                            }
                            else
                            {
                                ok = VassalClanService.TryGrantEstate(squire, village, out detail);
                            }

                            InformationManager.DisplayMessage(new InformationMessage(
                                ok ? detail : ((mode == EnfeoffMode.Initial ? "受封未执行：" : "操作未执行：") + detail)));

                            // ⭐⭐  深夜（维护者报：「分封关闭了对话，但没有回到大地图，
                            //   而是留在部队或者家族界面」）：分封是从**氏族界面 / 部队界面**里的侍从对话发起的
                            //   ⇒ 对话关掉之后底下那个界面还在。⇒ 执行成功后统一收尾
                            //   （`MeritScreenHelper` 负责"部队界面 + 家族界面"两类，幂等、失败只记日志）。
                            if (ok) MeritScreenHelper.CloseMapOverlays();
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("附庸：分封/重新安排/搬迁执行异常", ex); }
                    },
                    negativeAction: null);

                InformationManager.ShowInquiry(inquiry, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：ConfirmAndExecute异常", ex);
            }
        }
    }
}
