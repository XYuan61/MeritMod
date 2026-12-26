using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【身份转换对话】—— 给"英雄身份转换"挂两个入口（**新功能独立文件，不改任何现有对话文件**）：
    ///
    /// ① **原生树 `hero_main_options`**（原生所有英雄对话的公共根节点）：
    ///    · 走这条路的人 = **原生同伴**（`CompanionOf != null`）、**原生流浪者**（酒馆里等雇佣的），
    ///      以及**我们自己的领主 / 同伴**（他们没被我们的树截走，仍走原生树）；
    ///    · 挂法照原生 `CompanionRolesCampaignBehavior.cs:73/78/103` 的范式（`starter.AddPlayerLine(..., "hero_main_options", ...)`）。
    /// ② **我们的根 `squire_root`**：我们的**侍从**与玩家对话时会被 `SquireDialogCampaignBehavior` 用高优先级
    ///    从 `start` 截到 `squire_root`（**根本走不到 `hero_main_options`**）⇒ 侍从必须挂在 `squire_root` 下，
    ///    否则"把我的侍从转成领主/同伴"这条**永远不会出现**（这正是最容易漏的一处）。
    ///
    /// 【为什么用对话树而不是弹窗】纯对话节点最稳（不依赖 Inquiry 的时序），且与原生同伴对话的观感一致。
    /// 【文本规范】玩家可见文本一律 `{=!}纯中文`（`{=!}` = 不做本地化查找、直接显示；**禁 Markdown 记号**）。
    /// 【一切交给唯一出口】本文件**不做任何身份逻辑**：判定与执行全在 `HeroIdentitySwapService`
    ///   （判据只在 `CanSwap` / `CanSwapTo` 里出现，改口径只改那一处）。
    /// </summary>
    public class IdentityConvertDialogBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>
        /// ⭐  深夜：「算了，当我没说」该退回**哪棵树** ——
        /// 因为两个入口的"上一级"**不同**（原生树 = `hero_main_options`／侍从树 = `squire_root`），
        /// 而一条对话行**只能有一个目标节点** ⇒ 在入口的 consequence 里记下来源，
        /// 由下面两条互斥的取消行各退各的。
        /// ⚠️ 对话是单线程的，用静态字段足够；不参与存档。
        /// </summary>
        private static bool _enteredFromSquireTree = false;

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                // ── 入口 A：原生树（原生同伴 / 流浪者 / 我们的领主与同伴）──
                // ⭐  深夜（维护者报「改变身份对话的退出也是直接退出、而不是回上一级」）：
                //   两个入口的"上一级"不是同一个节点 ⇒ 在**入口处**记下"从哪棵树进来的"，
                //   由下面两条"算了"按来源各退各的（见 `_enteredFromSquireTree`）。
                starter.AddPlayerLine(
                    "merit_identity_swap_entry_native", "hero_main_options", "merit_identity_swap_root",
                    "{=!}我想让你换个身份……", CanOfferSwap,
                    () => { _enteredFromSquireTree = false; });

                // ── 入口 B：我们自己的侍从树（侍从走的是 squire_root，走不到上面那条）──
                starter.AddPlayerLine(
                    "merit_identity_swap_entry_squire", "squire_root", "merit_identity_swap_root",
                    "{=!}我想让你换个身份……", CanOfferSwap,
                    () => { _enteredFromSquireTree = true; });

                // ── 选择节点（一句提示，选项在它下面）──
                starter.AddDialogLine(
                    "merit_identity_swap_prompt", "merit_identity_swap_root", "merit_identity_swap_root",
                    "{=!}你想让我变成什么？", null, null);

                // ── 三条转换选项（条件里排掉"已经是这个身份"的情况，避免点了没反应）──
                starter.AddPlayerLine(
                    "merit_identity_swap_to_squire", "merit_identity_swap_root", "close_window",
                    "{=!}做我的侍从，当我的近卫私兵。", MakeSwapCondition(SquireManager.PromoteIdentity.Squire),
                    MakeSwapConsequence(SquireManager.PromoteIdentity.Squire));

                starter.AddPlayerLine(
                    "merit_identity_swap_to_lord", "merit_identity_swap_root", "close_window",
                    "{=!}以领主的身份为我效力。", MakeSwapCondition(SquireManager.PromoteIdentity.Lord),
                    MakeSwapConsequence(SquireManager.PromoteIdentity.Lord));

                starter.AddPlayerLine(
                    "merit_identity_swap_to_companion", "merit_identity_swap_root", "close_window",
                    "{=!}做我的同伴，跟着我走。", MakeSwapCondition(SquireManager.PromoteIdentity.Companion),
                    MakeSwapConsequence(SquireManager.PromoteIdentity.Companion));

                // ⭐⭐  维护者实测（"玩家配偶有改变身份对话、点了卡住不动"）：
                //   「回上一级」这条**从原生树进来时不能再指向 `hero_main_options`** ——
                //   引擎进入任何节点时会**直接执行第一条匹配的行**（`ConversationManager.cs:265`，
                //   `onlyPlayer:false` ⇒ **不区分 AI 行/玩家行**；顺序按 `Priority` 降序、同优先级按注册顺序），
                //   而 `hero_main_options` 上第一条命中的正是**我方入口** `merit_identity_swap_entry_native`
                //   ⇒ 点「算了」又被自动送进改身份节点 ⇒ **来回循环、表现为"卡在对话里"**。
                //   （实测日志：`cancel_native` 与 `entry_native` 同一毫秒连续两行。）
                //   ⚠️ 治理方式与 `squire_root` 那次同源：**原生根节点的"上一级"就是退出对话**，
                //      而 `hero_main_options` 是原生节点、我们**不能**给它加高优先级 AI 行（会污染所有英雄对话）
                //      ⇒ 从原生树进来的这条，目标直接改成 `close_window`。
                //      · 从**原生树**进来 ⇒ `close_window`（退出对话）；
                //      · 从**侍从树**进来 ⇒ `squire_root`（回我们自己的菜单，那才是真正的"上一级"）。
                //   ⚠️ 条件只做一个 bool 比较（对话条件会被每帧求值，必须便宜）。
                starter.AddPlayerLine(
                    "merit_identity_swap_cancel_native", "merit_identity_swap_root", "close_window",
                    "{=!}算了，当我没说。", () => !_enteredFromSquireTree, null);

                starter.AddPlayerLine(
                    "merit_identity_swap_cancel_squire", "merit_identity_swap_root", "squire_root",
                    "{=!}算了，当我没说。", () => _enteredFromSquireTree, null);

                MeritDebug.Log(HeroIdentitySwapService.LogTag,
                    "[身份转换] 对话入口已注册：hero_main_options（原生同伴/流浪者/我们的领主与同伴）+ squire_root（我们的侍从）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("身份转换：注册对话失败（功能不可用，其余不受影响）", ex);
            }
        }

        // ══════════════════════ 条件 ══════════════════════

        /// <summary>
        /// 当前对话对象能不能转换 —— **对话入口的范围判据（比 `CanSwap` 更严）**。
        ///
        /// ⚠️⚠️  维护者实测（"玩家配偶为什么有改变身份对话"）：
        ///   `CanSwap` 末尾有一条 `if (h.Clan == Clan.PlayerClan) return true;` —— 对**对话入口**而言太宽：
        ///   婚后加入玩家家族的**配偶 / 原生家人**全都命中 ⇒ 入口对他们可见（他们不在我们的编制里，
        ///   转身份毫无意义，还可能把原生英雄的 StringId 改掉）。
        ///   ⚠️ **但不能直接删 `CanSwap` 里那条**：`CanSwap` 还有第二个消费者 ——
        ///     婚配的"配偶身份跟随"（`SquireMarriageService.ApplyIdentityToSpouse` → `TrySwap` → `CanSwap`），
        ///     婚配对象**本来就是外族/原生英雄**，删了会让婚配收编整条回退。
        ///   ⇒ 正解：**底层判据不动**，只在"对话入口"这一层加严 —— 只对我们自己的三种身份
        ///     （`squire_` / `knight_` / `companion_`）与**已在你家族里的原生同伴**开放。
        /// </summary>
        private static bool CanOfferSwap()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                string reason;
                if (!HeroIdentitySwapService.CanSwap(hero, out reason)) return false;

                // ⭐ 对话入口的范围（本入口**只对"我们的人"开放**）
                bool ours = HeroIdentitySwapService.IsOurs(hero)
                            || (hero != null && hero.CompanionOf == Clan.PlayerClan);
                if (!ours)
                {
                    // ⚠️ 失败路径绝不静默：说清"为什么这个人没有入口"（否则与"判据写错"在日志里同形）
                    MeritModSubModule.LogInfo(string.Format(
                        "[身份转换] 入口不显示：{0} 不属于我们的编制（{1}）—— 原生家族成员/配偶不提供转换入口",
                        hero != null && hero.Name != null ? hero.Name.ToString() : "（无名）",
                        HeroIdentitySwapService.DescribeIdentity(hero)));
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(HeroIdentitySwapService.LogTag, "[身份转换] 条件判定异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>生成"转到某身份"的条件：能转 **且** 现在不是这个身份</summary>
        private static ConversationSentence.OnConditionDelegate MakeSwapCondition(SquireManager.PromoteIdentity target)
        {
            return () =>
            {
                try
                {
                    Hero hero = Hero.OneToOneConversationHero;
                    string reason;
                    if (!HeroIdentitySwapService.CanSwap(hero, out reason)) return false;
                    // 已经是目标身份 ⇒ 不显示这条（同一个身份点了也没意义，藏掉比点了没反应好）
                    string prefix = SquireManager.GetIdentityPrefix(target);
                    return hero != null && !string.IsNullOrEmpty(hero.StringId)
                           && !hero.StringId.StartsWith(prefix, StringComparison.Ordinal);
                }
                catch { return false; }
            };
        }

        // ══════════════════════ 后果 ══════════════════════

        /// <summary>生成"转到某身份"的后果：调唯一出口 + 屏幕提示（成功/失败都出声，绝不静默）</summary>
        private static ConversationSentence.OnConsequenceDelegate MakeSwapConsequence(SquireManager.PromoteIdentity target)
        {
            return () =>
            {
                try
                {
                    Hero hero = Hero.OneToOneConversationHero;
                    string detail;
                    bool ok = HeroIdentitySwapService.TrySwap(hero, target, out detail);

                    // 屏幕提示与日志同一句话（`detail` 由服务给出，人话）
                    InformationManager.DisplayMessage(new InformationMessage(
                        ok ? detail : ("身份未变更：" + detail)));

                    if (!ok)
                    {
                        MeritDebug.Log(HeroIdentitySwapService.LogTag,
                            "[身份转换] 未执行（对话）：" + detail + "｜目标=" + SquireManager.GetIdentityName(target));
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("身份转换：对话后果执行异常", ex);
                }
            };
        }
    }
}
