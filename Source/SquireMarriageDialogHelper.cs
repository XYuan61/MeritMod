using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【侍从婚配 · 对话注册助手】—— 让「安排亲事」在两个对话里共用**同一份实现**
    /// （侍从对话 `squire_root` + 附庸领袖对话 `merit_vassal_root`，维护者要求"所有侍从状态都要有"）。
    ///
    /// ⚠️⚠️ ** 重构：候选从「对话行」改成「对话内可关闭的面板」**，起因是一次真实 bug ——
    ///   旧实现静态注册 5 条候选行，文本共用一个全局变量 `MARRIAGE_CANDIDATE`：
    ///     · `ConversationManager.GetSentenceOptions:534-547` **先把文本对象复制下来、再跑 condition**，
    ///       而 `TextObject.ToString()`（`TextObject.cs:197-210`）才真正求值 ⇒ 求值发生在**渲染期**；
    ///     · `GameTexts.SetVariable`（`GameTexts.cs:84-87`）写的是 `MBTextManager` 的**全局**变量表
    ///       （`shouldClear` 清的是语言处理器的临时数据，不是变量表）。
    ///   ⇒ 5 条选项**全部显示同一个人名**（最后写入的那个），而且「显示的人」与「实际成婚的人」不一致
    ///     （点第 N 行娶的是第 N 个候选人）。维护者的实测现象就是"出了好多同一个人名"。
    ///   ⇒ 现在候选整体搬进面板（`MarriageCandidatePanelManager`），这条路径**不存在了**（不是修好，是没有了）。
    ///
    /// ⚠️ **入口可见性走唯一出口**：`SquireMarriageService.IsTargetEligible`（维护者要求"已婚侍从没有这个选项"，
    ///   连同"已阵亡 / 未激活 / 未成年 / 非领主"一并收在那里）—— 这里**不许再写一套判据**。
    ///
    /// ⚠️ **对话不退出**：入口 consequence 直接开面板（全局层），对话落到 `*_opened` 节点；
    ///   面板关掉（关闭 / X）后对话原样继续，玩家可再点入口或走别的选项。
    ///   这与 `SquireRecruitPrefPanelManager`（先退对话再弹）**不同** —— 维护者明确要"对话内，可关闭的面板"。
    /// </summary>
    internal static class SquireMarriageDialogHelper
    {
        public const string LogTag = "婚配";

        /// <summary>
        /// 上一次"入口不可用"的 (英雄 + 原因) 指纹。
        /// ⚠️ 对话 condition 会被反复求值（每推进一次对话都算一遍）⇒ 日志**只在状态变化时打**
        ///   （热路径刷屏是本项目踩过的坑：一次刷了 905 行）。但**必须留痕** ——
        ///   否则"入口没出现"与"入口判据写错了"在日志里同形。
        /// </summary>
        private static string _lastEntryRefuseKey = "";

        /// <summary>
        /// 在某个父节点下注册「安排亲事」入口（点了在**对话内**弹出人选面板）。
        /// </summary>
        /// <param name="starter">对话注册器</param>
        /// <param name="parentNode">挂载的父节点（侍从 `squire_root` / 附庸 `merit_vassal_root`）</param>
        /// <param name="idPrefix">对话行 id 前缀（两处不能重名）</param>
        /// <param name="canOffer">各行为自己的"是不是我们的人"判据（**不含**婚配资格，那个在唯一出口里判）</param>
        /// <param name="onBeforeMarriage">
        /// ⭐ 成婚**之前**的收尾回调（由各 behavior 提供）—— 面板点「完成」时的顺序是：
        ///   **关面板 → 本回调（收尾遭遇）→ 结束对话 → 播婚礼过场 + 成婚**。
        /// ⚠️ 为什么必须由 behavior 给：两个对话的收尾逻辑**不一样** ——
        ///   侍从侧是 `SquireDialogCampaignBehavior.OnSquireConversationLeave()`（它**没有**订阅
        ///   `CampaignEvents.ConversationEnded`，只在每条 `close_window` 选项的 consequence 里手动调），
        ///   附庸侧是 `VassalLordDialogBehavior.FinishEncounterIfNeeded()`（订阅了事件，幂等）。
        ///   把这条链子漏掉 ⇒ 对话结束后 `PlayerEncounter` 残留 ⇒ 掉进敌对遭遇菜单（本项目踩过的老坑）。
        /// </param>
        public static void Register(CampaignGameStarter starter, string parentNode, string idPrefix,
            ConversationSentence.OnConditionDelegate canOffer, Action onBeforeMarriage)
        {
            try
            {
                string openedNode = idPrefix + "_opened";

                starter.AddPlayerLine(idPrefix + "_entry", parentNode, openedNode,
                    "{=!}我想给你安排一门亲事。",
                    () => CanOfferMarriage(canOffer),
                    () => OpenCandidatePanel(onBeforeMarriage));

                // 面板浮在对话之上，这行只是让对话有个合法落点；面板关掉后它已把对话带回 parentNode。
                starter.AddDialogLine(idPrefix + "_opened_line", openedNode, parentNode,
                    "{=!}（我把合适的人选列在名册上了，请您过目。）", null, null);

                MeritDebug.Log(LogTag, string.Format("[婚配] 对话入口已注册（{0} → 面板）", parentNode));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireMarriageDialogHelper.Register异常", ex); }
        }

        /// <summary>
        /// 入口是否显示 = 各自的人头判据 ∧ **婚配资格唯一出口**。
        /// ⚠️ 维护者点名的「已婚侍从没有这个选项」就落在这里：`IsTargetEligible` 判 `Spouse != null`。
        /// </summary>
        private static bool CanOfferMarriage(ConversationSentence.OnConditionDelegate canOffer)
        {
            try
            {
                if (canOffer != null && !canOffer()) return false;   // 不是我们的人 ⇒ 不显示，也不打日志（正常分支）

                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return false;

                string why;
                if (SquireMarriageService.IsTargetEligible(h, out why))
                {
                    _lastEntryRefuseKey = "";
                    return true;
                }

                // ⭐ 状态变化才打（避免对话反复求值时刷屏），但走 `LogInfo` ⇒ **永远可见**，不受调试总开关影响
                string key = HeroId(h) + "|" + why;
                if (key != _lastEntryRefuseKey)
                {
                    _lastEntryRefuseKey = key;
                    MeritModSubModule.LogInfo(string.Format("[婚配] 「安排亲事」入口对 {0} 不可用：{1}",
                        HeroName(h), why));
                }
                return false;
            }
            catch (Exception ex)
            {
                // ⚠️ 不能吞：入口判据抛异常会让入口静默消失，必须留痕
                MeritModSubModule.LogError("SquireMarriageDialogHelper.CanOfferMarriage异常（入口按不可用处理）", ex);
                return false;
            }
        }

        /// <summary>点入口 ⇒ 在**对话内**弹出人选面板（不退对话）。</summary>
        private static void OpenCandidatePanel(Action onBeforeMarriage)
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null)
                {
                    MeritModSubModule.LogError("SquireMarriageDialogHelper.OpenCandidatePanel: 对话英雄为空", null);
                    return;
                }
                // ⚠️ 面板走全局层（不属于任何 Screen）⇒ 不需要像"退对话再弹 Screen 层"那样延后到下一次 Tick
                //    ⚠️ `onBeforeMarriage` 一路带到面板里：成婚那一刻**先用它收尾遭遇、再结束对话**，
                //       最后才播过场（维护者  实测反馈的时序问题）。
                MeritMod.UI.MarriageCandidatePanelManager.Open(h, onBeforeMarriage);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireMarriageDialogHelper.OpenCandidatePanel异常", ex); }
        }

        private static string HeroId(Hero h)
        {
            try { if (h != null && !string.IsNullOrEmpty(h.StringId)) return h.StringId; }
            catch { }
            return "?";
        }

        private static string HeroName(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
            }
            catch { }
            return HeroId(h);
        }
    }
}
