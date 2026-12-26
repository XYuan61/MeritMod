using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸家族 · 领袖对话】—— 附庸领袖的对话入口（；同日深夜按维护者要求改为**全权接管**）。
    ///
    /// 三项：**调整纳贡比例（0/10/20/30%）/ 查看封地情况 / 收回封地（二次确认）**。
    /// ⛔ **「随我出征」已按维护者要求关闭**（：有 bug，入口摘掉、代码保留）。
    ///
    /// ⚠️⚠️ ** 维护者要求：「像其他侍从对话一样，由我们全权负责对话内容」**
    ///   ⇒ 入口从「挂在原生 `hero_main_options` 下面」改成 **从对话起点 `start` 直接抢进我们的根节点**
    ///     （照侍从的 `squire_entry`：`AddDialogLine(id, "start", "squire_root", …, IsSquireConversation)`）。
    ///   ⇒ 好处：**原生那一整棵领主对话选项**（换身份 / 送礼 / 交易 / 让他加入王国 / 领主任命…）
    ///     根本不会被展示 —— 因为对话流程压根不会进 `hero_main_options` 这一层。
    ///   ⚠️ 用 `priority` 高于原生 `start` 入口，确保我们赢（原生 `CaravanConversationsCampaignBehavior` 用 100）。
    ///
    /// ⚠️ 称呼口径（维护者 ）：**沿用原生的称呼变量 `{PLAYER_TITLE}`**（随玩家身份自动变，
    ///   侍从对话用的就是它），**不出现「宗主」这类自造称谓**。
    ///
    /// ⚠️ 本类只调 `VassalClanManager` / `VassalClanService` 的公开 API，不自己动存档数据。
    /// </summary>
    internal sealed class VassalLordDialogBehavior : CampaignBehaviorBase
    {
        public const string LogTag = "附庸对话";

        /// <summary>抢占对话起点 `start` 用的优先级（原生 start 入口通常 0，跑商对话用 100）</summary>
        private const int EntryPriority = 120;

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            // ⭐ 对话结束统一收尾（覆盖所有结束方式：选项 close_window、以及直接按 ESC 关掉）
            CampaignEvents.ConversationEnded.AddNonSerializedListener(this, OnConversationEnded);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                if (!MeritModSettings.VassalSystemOn)
                {
                    MeritDebug.Log(LogTag, "[附庸对话] 附庸家族功能总开关已关闭 ⇒ 领袖对话未注册");
                    return;
                }

                // ── 入口：**从对话起点 `start` 直接抢进我们的根**（全权接管；原生领主树不会被展示）──
                //    ⚠️ `AddDialogLine` 的 priority 默认就是 100，这里给 120 确保压过原生 start 入口。
                // ⭐  深夜（维护者要求：按集权理念 + 侍从身份统一口吻）：
                //   加个「回」字起句 —— 与侍从对话那套（「回{PLAYER_TITLE}，甲胄未冷，听候差遣」）**同一个说法**，
                //   体现他是**您门下出身**的人，而不是平起平坐的独立领主。
                // ⭐⭐  深夜（维护者实测报的洞）：入口条件从 `IsVassalLeader`（**只认族长**）
                //   放宽成 `IsVassalMember`（**家族维度**，覆盖随迁进来的配偶 / 族人）——
                //   否则配偶的对话不被接管、走原生领主菜单，玩家能把他「换个身份」转走。
                //   ⚠️ 放宽的**只是入口**：纳贡 / 封地情况 / 调整封地等族长专属选项各自仍挂领袖判据。
                starter.AddDialogLine("merit_vassal_entry_line", "start", "merit_vassal_root",
                    "{=!}回{PLAYER_TITLE}，听候吩咐。", IsVassalMember, null, EntryPriority);

                // ── 根节点提示（附庸口吻；称呼一律用原生的 `{PLAYER_TITLE}`，不自造「宗主」之类）──
                starter.AddDialogLine("merit_vassal_prompt", "merit_vassal_root", "merit_vassal_root",
                    "{=!}{PLAYER_TITLE}，请讲，我听着。", null, null, 200);

                starter.AddPlayerLine("merit_vassal_tribute", "merit_vassal_root", "merit_vassal_tribute_node",
                    "{=!}纳贡的事，我想调整一下。", IsVassalLeader, null);
                // ⛔  维护者：「随我出征功能有 bug，先关闭」⇒ **入口先摘掉**（`OnSortie` 方法保留，见下方注释）。
                //    恢复时把下面这行 `AddPlayerLine` 取消注释即可（功能本体一行没动）。
                // starter.AddPlayerLine("merit_vassal_sortie", "merit_vassal_root", "close_window",
                //     "{=!}随我出征。", IsVassalLeader, OnSortie);
                // ⭐  维护者要求：**让她自己说出来**（原来是"退对话 + 屏幕播报"）。
                //   ⚠️ 动态文本走 `GameTexts.SetVariable` ⇒ **必须一行一个变量名**（多条行共用会全显示同一个值）；
                //     本路口**只有一句台词**用这个变量，所以安全。
                starter.AddPlayerLine("merit_vassal_info", "merit_vassal_root", "merit_vassal_info_node",
                    "{=!}你的封地情况如何？", IsVassalLeader, OnShowInfo);
                starter.AddDialogLine("merit_vassal_info_line", "merit_vassal_info_node", "merit_vassal_root",
                    "{=!}{VASSAL_ESTATE_INFO}", null, null);
                // ⭐  维护者要求：附庸对话补上「更改称呼」（侍从对话本来就有，附庸漏了）
                starter.AddPlayerLine("merit_vassal_title", "merit_vassal_root", "merit_vassal_title_hint",
                    "{=!}更改你对我的称呼。", IsVassalMember, OpenTitleInput);
                starter.AddDialogLine("merit_vassal_title_hint_line", "merit_vassal_title_hint", "merit_vassal_root",
                    "{=!}请在弹出的框中填写您希望的称呼。", null, null);
                // ⭐  维护者要求：**把「改变」与「收回」收进一个子菜单**「我要调整你的封地」。
                //    根节点只留这一条入口 —— 免得根菜单被"收回 / 重封"两条平行项塞满、还看不出它们是同一件事。
                // ⭐⭐  晚（维护者要求 · 方案Ⅱ）：**入口本身也按状态分** ——
                //    这条**只有他名下有骑士领时才出现**；无封地时根节点直接给「我想给你安排一处新的封地。」，
                //    ⇒ 玩家一眼就能看出他到底有没有地，也不必让无地的人进子菜单后被问"还是收回去？"（他没地可收）。
                starter.AddPlayerLine("merit_vassal_estate", "merit_vassal_root", "merit_vassal_estate_node",
                    "{=!}我要调整你的封地。", CanAdjustFief, null);
                // ⚠️⚠️  补回（维护者报"忘了加这个导致无骑士领了"）：
                //   「安排新封地」**必须留在根节点**——无封地的附庸（被收回后）要能**一眼看到**这条路，
                //   而不该逼玩家进子菜单里翻。它与子菜单里的「我想给你重新安排一处封地。」
                //   **同条件（`CanRegrantEstate`）、同目标节点（`merit_vassal_regrant_node`）** ⇒ 一份实现。
                starter.AddPlayerLine("merit_vassal_regrant", "merit_vassal_root", "merit_vassal_regrant_node",
                    "{=!}我想给你安排一处新的封地。", CanRegrantEstate, null);
                // ⭐ P0-1：有家族、无地 ⇒ 可以直接赐一处城镇/城堡（大定居点路径；T7 旧入口在侍从对话里已退役）
                starter.AddPlayerLine("merit_vassal_domain_grant_entry", "merit_vassal_root", "merit_vassal_domain_grant_node",
                    "{=!}我赐你一处城镇或城堡。", CanGrantDomainToLandless, null);
                starter.AddDialogLine("merit_vassal_domain_grant_prompt", "merit_vassal_domain_grant_node", "merit_vassal_domain_grant_node",
                    "{=!}您指哪儿，我就去哪儿。", null, null);
                starter.AddPlayerLine("merit_vassal_domain_grant_yes", "merit_vassal_domain_grant_node", "close_window",
                    "{=!}我这就给你挑一处。", CanGrantDomainToLandless, OnGrantDomain);
                starter.AddPlayerLine("merit_vassal_domain_grant_no", "merit_vassal_domain_grant_node", "merit_vassal_root",
                    "{=!}再想想。", null, null);
                starter.AddPlayerLine("merit_vassal_leave", "merit_vassal_root", "close_window",
                    "{=!}就这样吧。", null, OnLeaveConversation);

                // ── 封地调整子节点（⚠️  晚起：**只有他名下有骑士领时**才进得来，见根节点那条的条件）──
                //    台词按状态分两句：有地 ⇒ 问"换个地方 / 收回"；无地 ⇒ 问"重新安排到哪里"。
                starter.AddDialogLine("merit_vassal_estate_prompt_has", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}您说，是要给我换个地方，还是收回去？", CanRevokeEstate, null);
                // 域-only 的封地调整提示（村-only 由上面那句负责；两句条件互斥）
                starter.AddDialogLine("merit_vassal_estate_prompt_domain", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}您说，是要换一处领地，还是换成村庄？", CanChangeDomain, null);
                starter.AddDialogLine("merit_vassal_estate_prompt_none", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}您说，要给我重新安排到哪里？", CanRegrantEstate, null);
                // ⭐⭐  深夜（维护者报"调整封地里只有收回、没移动"）：**「换个地方」从这里接上了** ——
                //    原来它挂的是"**无地**"条件（`CanRegrantEstate`），而子菜单只让**有地**的人进来
                //    ⇒ 两者互斥、条件恒假 ⇒ 玩家永远看不到它（我上一轮把它当"待办"留着了，是错的）。
                //    现在改成 `CanRevokeEstate`（有地时出现），并指向**它自己的节点** `merit_vassal_move_node`
                //    （⚠️ 不能复用 `merit_vassal_regrant_node` —— 那句台词是「我还以为您不要我了」，对**有地**的人说不通）。
                //    执行 ⇒ `VassalClanService.TryMoveEstate`（拆旧 + 立新，一次事务；驻军随迁、失败把旧领放回）。
                starter.AddPlayerLine("merit_vassal_estate_change", "merit_vassal_estate_node", "merit_vassal_move_node",
                    "{=!}我想给你换个地方。", CanRevokeEstate, null);
                starter.AddPlayerLine("merit_vassal_estate_revoke", "merit_vassal_estate_node", "merit_vassal_revoke_node",
                    "{=!}我要收回你的封地。", CanRevokeEstate, null);
                starter.AddPlayerLine("merit_vassal_estate_regrant", "merit_vassal_estate_node", "merit_vassal_regrant_node",
                    "{=!}我想给你重新安排一处封地。", CanRegrantEstate, null);
                starter.AddPlayerLine("merit_vassal_estate_back", "merit_vassal_estate_node", "merit_vassal_root",
                    "{=!}算了，这事以后再说。", null, null);
                // ⭐ （计划书 T7）：**领地级**封地可随时收回（⛔ 不扣关系，维护者定案）。
                //    ⚠️ 只在"他家名下真的有城镇/城堡"时出现；村庄骑士领仍走上面的「收回封地」。
                starter.AddPlayerLine("merit_vassal_domain_revoke", "merit_vassal_estate_node", "merit_vassal_domain_revoke_node",
                    "{=!}我要收回你的领地。", CanRevokeDomain, null);
                starter.AddDialogLine("merit_vassal_domain_revoke_prompt", "merit_vassal_domain_revoke_node", "merit_vassal_domain_revoke_node",
                    "{=!}您要收回哪一处？", CanRevokeDomain, null);
                starter.AddPlayerLine("merit_vassal_domain_revoke_yes", "merit_vassal_domain_revoke_node", "close_window",
                    "{=!}我这就收回。", CanRevokeDomain, OnRevokeDomain);
                starter.AddPlayerLine("merit_vassal_domain_revoke_no", "merit_vassal_domain_revoke_node", "merit_vassal_estate_node",
                    "{=!}再想想。", null, null);

                // ── P0-1：迁移封地（村↔城/堡；旧封地撤除，队伍不动）──
                starter.AddPlayerLine("merit_vassal_migrate_domain", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}我想把封地迁到一处城镇或城堡。", CanMigrateToDomainFromVillage, OnMigrateToDomain);
                starter.AddPlayerLine("merit_vassal_change_domain", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}我想换一处城镇或城堡。", CanChangeDomain, OnMigrateToDomain);
                starter.AddPlayerLine("merit_vassal_migrate_village", "merit_vassal_estate_node", "merit_vassal_estate_node",
                    "{=!}我想把封地换成一处村庄。", CanMigrateToVillage, OnMigrateToVillage);

                // ── ⭐  深夜：**搬迁（换个地方）** —— 有封地时的"一步换地" ──
                starter.AddDialogLine("merit_vassal_move_prompt", "merit_vassal_move_node", "merit_vassal_move_node",
                    "{=!}您指哪儿，我就搬去哪儿。", null, null);
                starter.AddPlayerLine("merit_vassal_move_yes", "merit_vassal_move_node", "close_window",
                    "{=!}我这就给你挑一处。", CanRevokeEstate, OnMove);
                starter.AddPlayerLine("merit_vassal_move_no", "merit_vassal_move_node", "merit_vassal_root",
                    "{=!}再等等。", null, null);

                // ── 纳贡子节点 ──
                starter.AddDialogLine("merit_vassal_tribute_prompt", "merit_vassal_tribute_node", "merit_vassal_tribute_node",
                    "{=!}您说个数，我照办。", null, null);
                AddTributeOption(starter, "merit_vassal_tribute_0", 0f, "不用纳贡了，你自己留着用。");
                AddTributeOption(starter, "merit_vassal_tribute_10", 0.1f, "还是老规矩，一成。");
                AddTributeOption(starter, "merit_vassal_tribute_20", 0.2f, "交两成上来。");
                AddTributeOption(starter, "merit_vassal_tribute_30", 0.3f, "交三成，你撑得住。");
                starter.AddPlayerLine("merit_vassal_tribute_back", "merit_vassal_tribute_node", "merit_vassal_root",
                    "{=!}算了，这事以后再说。", null, null);

                // ── 收回封地：二次确认 ──
                // ⚠️ 原来开头那个「……」是"犹豫 / 委屈"的语气，与受封领主的身份不符 ⇒ 去掉。
                starter.AddDialogLine("merit_vassal_revoke_confirm", "merit_vassal_revoke_node", "merit_vassal_revoke_node",
                    "{=!}{PLAYER_TITLE}，是要把我调走吗？（骑士领会拆掉，但我的家族和部队照旧）", null, null);
                starter.AddPlayerLine("merit_vassal_revoke_yes", "merit_vassal_revoke_node", "close_window",
                    "{=!}是，收回。", CanRevokeEstate, OnRevoke);
                starter.AddPlayerLine("merit_vassal_revoke_no", "merit_vassal_revoke_node", "merit_vassal_root",
                    "{=!}先放着。", null, null);

                // ── ⭐ （B4）：**给"没有封地"的附庸重新安排一处封地** ──
                //    维护者对"收回封地"的定调是**调动**（家族/身份/行为逻辑全不变）⇒ 必须能**再派回去**，
                //    否则收回成了单向操作、他的家族再无发展（他的家族只剩他一个人孤零零的）。
                //    ⚠️ 入口已收进「我要调整你的封地」子菜单。
                //    ⚠️ 弹窗与二次确认**复用分封那套实现**（`VassalEnfeoffDialogBehavior.ShowVillagePickerFor`）。
                // ⭐⭐  深夜（维护者点名）：原句是「……{PLAYER_TITLE}，**我还以为您不要我了**。您指哪里，我就去哪里。」
                //   —— 那是"被冷落的侍从"的委屈语气，**一个受封的领主说这话很诡异**（维护者原话）。
                //   ⇒ 改成家臣式的听命：不撒娇、不抱怨，只认「您指哪儿，我就去哪儿」。
                starter.AddDialogLine("merit_vassal_regrant_prompt", "merit_vassal_regrant_node", "merit_vassal_regrant_node",
                    "{=!}{PLAYER_TITLE}，您指哪儿，我就去哪儿。", null, null);
                starter.AddPlayerLine("merit_vassal_regrant_yes", "merit_vassal_regrant_node", "close_window",
                    "{=!}我这就给你挑一处。", CanRegrantEstate, OnRegrant);
                starter.AddPlayerLine("merit_vassal_regrant_no", "merit_vassal_regrant_node", "merit_vassal_root",
                    "{=!}再等等。", null, null);

                // ⭐ ：给附庸领袖安排亲事（与侍从对话**共用同一份实现** ⇒ 两个状态都有）
                // ⚠️ 第 5 个参数 = **成婚前的遭遇收尾**（幂等：`PlayerEncounter.Current == null` 直接返回）
                SquireMarriageDialogHelper.Register(starter, "merit_vassal_root", "merit_marriage",
                    IsVassalLeader, () => FinishEncounterIfNeeded());
                MeritDebug.Log(LogTag, "[附庸对话] 已注册：调整纳贡 / 查看封地 / 更改称呼 / **我要调整你的封地（仅在他有骑士领时出现 ⇒ 子菜单：换个地方 / 收回）** / **我想给你安排一处新的封地（仅在他无封地时出现）**｜⚠️「随我出征」按维护者要求**已先关闭**（入口已摘，功能代码保留）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnSessionLaunched异常", ex);
            }
        }

        private void AddTributeOption(CampaignGameStarter starter, string id, float ratio, string text)
        {
            starter.AddPlayerLine(id, "merit_vassal_tribute_node", "merit_vassal_root",
                "{=!}" + text, IsVassalLeader, () => OnSetTribute(ratio));
        }

        // ══════════════════════ 对话结束的收尾 ══════════════════════
        // ⚠️⚠️ 这是本项目**早就踩过的老坑**（侍从那边解决的，见 `内部经验记录` §6.1 与
        //   `_archive\MeritMod-侍从排查与原生AI-细节-2026-09.md` §6.1）：
        //   **大地图上与部队对话结束，若不收尾 `PlayerEncounter`，原生 `encounter_meeting` 的 `on_init`
        //     会因 `MeetingDone` 直接切到【敌对遭遇菜单】⇒ 玩家能对自己人"攻击"，实测会发生真实战斗。**
        //   ⇒ 附庸领袖对话同样适用（本轮维护者反馈的"对话结束后进入遭遇战斗"就是这个）。
        //   ⭐ 侍从的做法是逐行挂在 `close_window` 的 consequence 上；这里**同时**用原生的
        //     `CampaignEvents.ConversationEnded` 兜住"直接按 ESC 关掉"那条路，两边都调也没关系（幂等）。

        /// <summary>
        /// 对话结束：只有"本次对话对象里有**我方附庸家族的人**"时才插手，其它对话一律不管。
        /// ⭐  深夜：判据从"只认族长"扩到"**家族成员**"——
        ///   家属（配偶 / 族人）的对话现在也归我们接管（`IsVassalMember`），而 `FindVassalLeaderIn` 只认族长，
        ///   会把他们漏掉（那样收尾与关界面都不会发生）。
        /// </summary>
        private void OnConversationEnded(IEnumerable<CharacterObject> characters)
        {
            try
            {
                Hero talkHero = FindVassalLeaderIn(characters);
                // ⭐ 探针：把这次对话的参与者全打出来 —— 回答"是跟谁对话、为什么会走进附庸收尾"。
                //   （`[遭遇建立]` 显示对方是 AI 附庸家族 `是我方附庸=False`，但这里仍然收尾了遭遇，
                //    说明触发的是另一条路；没有这行就永远分不清是谁开的对话。）
                try
                {
                    var names = new List<string>();
                    if (characters != null)
                    {
                        foreach (CharacterObject co in characters)
                        {
                            Hero hh = (co != null) ? co.HeroObject : null;
                            names.Add(hh != null
                                ? (hh.Name != null ? hh.Name.ToString() : hh.StringId)
                                  + (hh.Clan != null && hh.Clan.Name != null ? "（" + hh.Clan.Name.ToString() + "）" : "（无家族）")
                                : (co != null ? co.StringId : "?"));
                        }
                    }
                    MeritDebug.Log(LogTag, string.Format(
                        "[对话收尾探针] 参与者 {0} 人：{1}｜主将={2}｜命中我方附庸={3}",
                        names.Count, string.Join("、", names.ToArray()),
                        talkHero != null ? (talkHero.Name != null ? talkHero.Name.ToString() : talkHero.StringId) : "null",
                        ContainsOurVassalMember(characters)));
                }
                catch { }

                if (talkHero == null && !ContainsOurVassalMember(characters)) return;

                FinishEncounterIfNeeded();
                if (talkHero != null) ReleaseEngageLock(talkHero);

                // ⭐⭐  深夜（维护者实测「面板还是得手动关闭」）：
                //   **对话一结束就关掉盖在大地图上的界面** —— 原生会在对话结束时把"**发起这次对话的那个界面**"
                //   （部队界面 / 家族界面）**恢复出来**（日志实证：`Conversation End` 之后紧跟着
                //   `NavalGauntletClanScreen::HandleActivate`）；而婚配 / 分封自己的收尾还要**等过场**，
                //   实测中间隔了 **5.2 秒**（`已排入下一帧执行` → `面板完成`）⇒ 那 5 秒玩家只能自己关。
                //   ⇒ 在这里补一刀正好盖住那 5 秒（婚配/分封那两处的收尾**保留**，两处都调、幂等）。
                //   ⚠️ `CloseMapOverlays()` 自带安全闸：**遭遇中 / 定居点内一律不动**
                //      （保护 `PlayerEncounter` / `LocationEncounter`，那是 0xC0000005 的雷区），失败只记日志。
                //
                //   ⭐⭐  深夜（维护者报「两个界面一个都没解决」+ 给出正解思路）：
                //     **先打「开启渠道封锁窗」，再关界面** —— 界面（`ClanState`/`PartyState`）一直躺在
                //     GameState 栈里，对话只是盖在它上面的 `MissionState`；对话一结束引擎 Pop 掉 `MissionState`
                //     ⇒ **栈顶又轮回到那个界面** ⇒ 靠"事后关"永远慢一拍（实测只差 67ms）。
                //     打窗之后，界面**被激活的那一帧**会被 `MeritGameStateActivatePatch` 当场弹掉（玩家看不到）。
                MeritScreenHelper.MarkOurConversationEnded();

                MeritScreenHelper.CloseMapOverlays();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnConversationEnded异常", ex);
            }
        }

        /// <summary>
        /// 本次对话对象里有没有**我方附庸家族的人**（含族长；按**家族维度**认，覆盖随迁进来的配偶 / 族人）。
        /// ⚠️ 与 `VassalLordDialogBehavior.IsVassalMember` 同口径（那边用于对话入口，这边用于对话收尾）。
        /// </summary>
        private static bool ContainsOurVassalMember(IEnumerable<CharacterObject> characters)
        {
            try
            {
                if (characters == null) return false;
                foreach (CharacterObject co in characters)
                {
                    Hero h = (co != null) ? co.HeroObject : null;
                    if (h == null || h.Clan == null) continue;
                    VassalClanRecord rec = VassalClanManager.FindByClanId(h.Clan.StringId);
                    if (rec != null && rec.IsActive && VassalClanManager.IsPlayerSuzerain(rec)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 走 `close_window` 的选项收尾（**兜底**；主路径是 `CampaignEvents.ConversationEnded`）。
        /// ⚠️ 两条路都调也安全 —— `FinishEncounterIfNeeded` 以 `PlayerEncounter.Current == null` 作判据，天然幂等。
        /// </summary>
        private void OnLeaveConversation()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                FinishEncounterIfNeeded();
                if (h != null) ReleaseEngageLock(h);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnLeaveConversation异常", ex);
            }
        }

        /// <summary>从对话参与角色里挑出"附庸家族始祖"（没有则返回 null）</summary>
        private static Hero FindVassalLeaderIn(IEnumerable<CharacterObject> characters)
        {
            if (characters == null) return null;
            try
            {
                foreach (CharacterObject co in characters)
                {
                    try
                    {
                        Hero h = (co != null) ? co.HeroObject : null;
                        if (h == null || h == Hero.MainHero) continue;
                        VassalClanRecord rec = VassalClanManager.FindByFounder(h.StringId);
                        if (rec != null && rec.IsActive && VassalClanManager.IsPlayerSuzerain(rec)) return h;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 收尾遭遇（**判据是"在不在定居点内"，不是"遭遇是不是我们建的"** —— 侍从那边走过一次弯路）：
        /// · 大地图（含原生 `encounter_meeting` 会面遭遇）：必须 `Finish()`；
        /// · 定居点内：走的是 `PlayerEncounter.LocationEncounter` 场景对话路径，`Finish()` 会把它清成 null，
        ///   而原生十几处直接访问且**不判空** ⇒ 退出场景 `0xC0000005`（已实测）⇒ **一律不碰，收尾交原生**。
        /// ⚠️ 幂等：`PlayerEncounter.Current` 已是 null 就直接返回（所以我们与逐行挂钩重复调用也安全）。
        /// </summary>
        private static void FinishEncounterIfNeeded()
        {
            try
            {
                if (PlayerEncounter.Current == null) return;

                Settlement curSettlement = (MobileParty.MainParty != null) ? MobileParty.MainParty.CurrentSettlement : null;
                if (curSettlement != null)
                {
                    MeritDebug.Log(LogTag, "[附庸对话] 定居点内：不碰 PlayerEncounter（保护 LocationEncounter，收尾交原生）");
                    return;
                }

                try { PlayerEncounter.SetMeetingDone(); } catch { }   // 先标记"会面已完成"
                PlayerEncounter.Finish();
                MeritDebug.Log(LogTag, "[附庸对话] 对话结束：已收尾遭遇（避免原生把它切成敌对遭遇菜单）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.FinishEncounterIfNeeded异常", ex);
            }
        }

        /// <summary>
        /// 解除原生给玩家部队设的 **EngageParty 锁定**：
        /// 玩家点部队对话时，原生会把主队设为"追击该目标"（`TargetParty` + DefaultBehavior）。
        /// 不解除的话，时间一流动玩家部队会继续追这个人 ⇒ **立刻再次触发遭遇**（对话又要重开一次）。
        /// ⚠️ 只清"锁定的目标就是本次对话对象"的情况，避免误清玩家其它合法移动指令。
        /// </summary>
        private static void ReleaseEngageLock(Hero talkHero)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || talkHero == null) return;
                MobileParty locked = main.TargetParty;
                if (locked != null && locked.LeaderHero == talkHero)
                {
                    main.SetMoveModeHold();
                    MeritDebug.Log(LogTag, "[附庸对话] 已解除对附庸的追击锁定（避免立刻再次触发遭遇）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.ReleaseEngageLock异常", ex);
            }
        }

        // ══════════════════════ 条件 ══════════════════════

        /// <summary>
        /// 对话对象是不是**我方附庸家族的成员**（含族长）—— ⭐  深夜新增。
        ///
        /// 【为什么要加它】维护者实测报的洞：**分封后随迁进附庸家族的配偶，对话没有被我们接管**
        ///   ⇒ 他走的是**原生领主菜单**（换身份 / 送礼 / 交易 / 让他加入王国…）⇒
        ///   玩家点「换个身份」就能把他**转走**（脱离附庸家族、回玩家家族当侍从）。
        ///   ⚠️ 根因 = 我们的入口判据原来是 `IsVassalLeader`（要求 `h.IsClanLeader`）⇒ **只认族长**。
        ///   ⇒ 入口改用本判据（**家族维度**：他现在在不在我方附庸家族里）；
        ///     族长专属的选项（纳贡 / 封地情况 / 调整封地）仍各自挂 `IsVassalLeader` / `CanXxxEstate` ⇒ 成员看不到。
        /// ⚠️ 身份转换侧另有**硬门槛**（`HeroIdentitySwapService.CanSwap` 已按家族维度拦）——
        ///   两条彼此独立，即使对话没接管也转不走。
        /// </summary>
        private static bool IsVassalMember()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return false;

                bool ours = false;

                // ① 家族维度（覆盖配偶 / 族人 / 随迁进来的所有人）
                try
                {
                    if (h.Clan != null)
                    {
                        VassalClanRecord byClan = VassalClanManager.FindByClanId(h.Clan.StringId);
                        // ⚠️⚠️ （T6 修正 · 维护者实测）：**只认玩家自己的附庸**。
                        //   AI 领主的侍从附属家族（`SuzerainClanId = AI 家族`）**不该进我们的对话树** ——
                        //   他们必须走**原生 AI 领主对话**（规范 §七：AI 侧交还原生）。
                        //   之前只判"记录存在" ⇒ AI 附属家族的人也会拿到我们整套侍从/附庸选项（维护者报的就是这个），
                        //   而且他们的对话一结束就会触发 `MarkOurConversationEnded` ⇒ 连带撞上"拦界面"那条路。
                        if (byClan != null && byClan.IsActive && VassalClanManager.IsPlayerSuzerain(byClan)) ours = true;
                    }
                }
                catch { }

                // ② 始祖维度兜底（家族 id 还没同步、或他暂不在那个家族时，按建档时的始祖 id 认）
                if (!ours)
                {
                    try
                    {
                        VassalClanRecord rec = VassalClanManager.FindByFounder(h.StringId);
                        if (rec != null && rec.IsActive && VassalClanManager.IsPlayerSuzerain(rec)
                            && VassalClanManager.ResolveClan(rec.ClanId) != null) ours = true;
                    }
                    catch { }
                }

                if (!ours) return false;
                SetPlayerTitleVariable(h);
                return true;
            }
            catch { return false; }
        }

        /// <summary>对话对象是不是某个**有效附庸家族**的领袖（族长专属选项共用这一个判据）</summary>
        private static bool IsVassalLeader()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return false;
                VassalClanRecord rec = VassalClanManager.FindByFounder(h.StringId);
                if (rec == null || !rec.IsActive) return false;
                // ⚠️ （T6 修正）：**只认玩家自己的附庸**（AI 附属家族走原生对话）
                if (!VassalClanManager.IsPlayerSuzerain(rec)) return false;
                if (VassalClanManager.ResolveClan(rec.ClanId) == null) return false;
                if (!h.IsClanLeader) return false;

                SetPlayerTitleVariable(h);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把 `{PLAYER_TITLE}` 设成"他原来对我们的称呼"（侍从时代的 `PlayerTitle`，默认「老大」）。
        ///
        /// ⚠️⚠️ `{PLAYER_TITLE}` 这个文本变量**原生根本没有**（全局搜 `SetVariable("PLAYER_TITLE")` 为空）——
        ///   它是侍从对话自己发明并设置的（`SquireDialogCampaignBehavior.IsSquireConversation` 里）。
        ///   ⇒ 我们从 `start` 抢进来的对话**不经过那段代码** ⇒ **必须自己设**，
        ///     否则对话里会原样显示字面量 `{PLAYER_TITLE}`（踩过，已修）。
        /// ⚠️ 抽成**唯一出口**：`IsVassalLeader` 与 `IsVassalMember` 都从它走，不再两处各写一份。
        /// </summary>
        private static void SetPlayerTitleVariable(Hero h)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(h);
                string title = (info != null && !string.IsNullOrEmpty(info.PlayerTitle))
                    ? info.PlayerTitle : SquireInfo.DefaultPlayerTitle;
                GameTexts.SetVariable("PLAYER_TITLE", title);
            }
            catch { }
        }

        /// <summary>
        /// 附庸领袖对话的**统一入口判据**：拿到人 + 档案 + **"有没有骑士领"**。
        ///
        /// ⚠️⚠️  晚（维护者要求"加个区分"）："有没有地"这件事**只在这里算一次** ——
        ///   `CanRegrantEstate`（无地）与 `CanRevokeEstate`（有地）**都从它取值**，
        ///   绝不允许各写一份 `FindEstateByClan == null`（同一概念两处判据 = 口径分裂且零报错，这是吃过的亏）。
        /// ⚠️ 内部先调 `IsVassalLeader()`：它顺带把 `{PLAYER_TITLE}` 设好（我们从 `start` 抢进来的对话
        ///   不经过侍从那段代码，不设就会原样显示字面量）。
        /// ⚠️ 代价：对话条件被 Gauntlet **每帧反复求值** ⇒ 这里只做"一次字符串查表 + 一次集合查找"，
        ///   **绝不能**出现 `Settlement.All` 之类全表遍历。
        /// </summary>
        private static bool TryGetVassalContext(out Hero hero, out VassalClanRecord rec, out bool landless)
        {
            hero = null; rec = null; landless = false;
            try
            {
                if (!IsVassalLeader()) return false;
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return false;
                VassalClanRecord r = VassalClanManager.FindByFounder(h.StringId);
                if (r == null) return false;

                hero = h;
                rec = r;
                landless = VassalClanManager.IsLandless(r);   // ⭐ "有没有地"的唯一判据
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 「**我想给你安排一处新的封地**」的显示条件 = 有效附庸领袖 **且** 他名下现在**没有**骑士领。
        /// （根节点一条 + 子菜单里「我想给你重新安排一处封地」一条 ⇒ **同条件、同目标节点、一份实现**）
        ///
        /// ⚠️ 只判这两条（都便宜）；**"有没有可用的村"交给弹窗去说**
        ///   —— 对话条件会被 Gauntlet 每帧反复求值，热路径上**绝不能**跑 `Settlement.All` 全表遍历。
        /// ⚠️ 日志按**状态变化**打（每帧都算 ⇒ 直接打会刷屏，这是踩过的坑）：维护者看不到这个选项时，
        ///   搜 `[附庸对话] 封地入口判定` 就知道"他到底有没有地"。
        /// </summary>
        private static bool CanRegrantEstate()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                LogEstateGateProbe(h, rec, landless);
                return landless;
            }
            catch { return false; }
        }

        /// <summary>
        /// ⭐  晚新增：「**我要调整你的封地**」（根节点）与「**我要收回你的封地**」（子菜单）的显示条件
        /// = 有效附庸领袖 **且** 他名下**确实有**骑士领。
        ///
        /// ⚠️ 这就是维护者报的那件事：原来"收回"只挂 `IsVassalLeader` ⇒ **无地时照样显示**，
        ///   点下去 `TryRevoke` 只会得到一句「他现在没有封地。」（`VassalClanService.cs:699`）——
        ///   白点一次，看着就像坏掉了。
        /// </summary>
        /// <summary>【T7】该附庸家族名下是否有**领地级**据点（城镇/城堡）可收回</summary>
        private static bool CanRevokeDomain()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                return SquireDomainGrantService.GetGrantedDomains(rec).Count > 0;
            }
            catch { return false; }
        }

        /// <summary>【T7】打开「收回领地」弹窗（落地走 `SquireDomainGrantService.RevokeDomain`，⛔ 不扣关系）</summary>
        private static void OnRevokeDomain()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return;
                SquireDomainPickerUI.ShowRevoke(rec, null);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnRevokeDomain异常", ex);
            }
        }

        /// <summary>「我要调整你的封地」根入口 = 他名下**任意**封地（村或城/堡）；域-only 也能进子菜单收回领地。</summary>
        private static bool CanAdjustFief()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                return !landless;
            }
            catch { return false; }
        }

        /// <summary>无地附庸能不能直接受一处城镇/城堡（军衔 ≥ 5、玩家宗主的家族领袖）</summary>
        private static bool CanGrantDomainToLandless()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                if (!landless) return false;
                string reason;
                return SquireDomainGrantService.IsEligible(h, out reason);
            }
            catch { return false; }
        }

        /// <summary>有村的附庸能不能迁到大定居点（村→城/堡）</summary>
        private static bool CanMigrateToDomainFromVillage()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                if (landless || !VassalClanManager.HasVillageEstate(rec)) return false;
                string reason;
                return SquireDomainGrantService.IsEligible(h, out reason);
            }
            catch { return false; }
        }

        /// <summary>有城/堡的附庸能不能换一处城/堡</summary>
        private static bool CanChangeDomain()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                if (VassalClanManager.CountDomains(rec) <= 0) return false;
                string reason;
                return SquireDomainGrantService.IsEligible(h, out reason);
            }
            catch { return false; }
        }

        /// <summary>有城/堡的附庸能不能迁到村庄（城/堡→村）</summary>
        private static bool CanMigrateToVillage()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                if (VassalClanManager.CountDomains(rec) <= 0) return false;
                string reason;
                return SquireDomainGrantService.IsEligible(h, out reason);
            }
            catch { return false; }
        }

        private static void OnGrantDomain()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                SquireDomainPickerUI.ShowGrant(h, null);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnGrantDomain异常", ex); }
        }

        private static void OnMigrateToDomain()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                SquireDomainPickerUI.ShowMigrate(h, null);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnMigrateToDomain异常", ex); }
        }

        private static void OnMigrateToVillage()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                VassalEnfeoffDialogBehavior.ShowVillagePickerFor(h, VassalEnfeoffDialogBehavior.EnfeoffMode.MigrateFromDomain);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnMigrateToVillage异常", ex); }
        }

        private static bool CanRevokeEstate()
        {
            try
            {
                Hero h; VassalClanRecord rec; bool landless;
                if (!TryGetVassalContext(out h, out rec, out landless)) return false;
                LogEstateGateProbe(h, rec, landless);
                // 只有**村庄骑士领**才能走"收回封地/换个地方"；域-only 走「收回你的领地」
                return VassalClanManager.HasVillageEstate(rec);
            }
            catch { return false; }
        }

        private static string _lastRegrantProbe = "";   // 只为"状态变化时打一行日志"，不参与任何逻辑

        /// <summary>
        /// 给"有没有地"留一行**永远看得见的证据**（维护者看不到某个选项时，搜这行就知道他到底有没有地）。
        /// ⚠️ 只在**状态变化**时打：对话条件每帧都算，直接打会刷屏（踩过的坑）。
        /// ⚠️ 两个条件都调它 ⇒ 同一状态只会打一行，结尾说明**当前会显示哪条入口**。
        /// </summary>
        private static void LogEstateGateProbe(Hero h, VassalClanRecord rec, bool landless)
        {
            try
            {
                bool hasVillage = !landless && VassalClanManager.HasVillageEstate(rec);
                string state = landless ? "无地" : (hasVillage ? "有村" : "有城/堡");
                string probe = h.StringId + "|" + state;
                if (probe == _lastRegrantProbe) return;
                _lastRegrantProbe = probe;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸对话] 封地入口判定：{0}｜{1} ⇒ 显示「{2}」",
                    h.Name != null ? h.Name.ToString() : h.StringId,
                    landless ? "现无封地" : (hasVillage ? "现有骑士领" : "现有城镇/城堡"),
                    landless ? "我想给你安排一处新的封地" : "我要调整你的封地"));
            }
            catch { }
        }

        /// <summary>
        /// 「安排新封地」的执行（⚠️ **只对"无骑士领"的附庸**）：**复用分封那套弹窗**
        /// （村庄列表 → 二次确认 → `VassalClanService.TryGrantEstate`）。
        /// ⚠️ 这里**不自己弹任何 Inquiry** —— 一份实现多个入口，改一处所有入口一起变。
        /// </summary>
        private static void OnRegrant()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                VassalEnfeoffDialogBehavior.ShowVillagePickerFor(h, VassalEnfeoffDialogBehavior.EnfeoffMode.Regrant);
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：安排新封地入口异常", ex); }
        }

        /// <summary>
        /// ⭐  深夜新增：「**搬迁**」的执行（⚠️ **只对"有骑士领"的附庸** ——
        /// 维护者报"调整封地里只有收回、没移动"）。同一个村庄列表弹窗（`EnfeoffMode.Move`），
        /// 执行落在 `VassalClanService.TryMoveEstate`：拆旧 + 立新**一次事务**、旧村驻军随迁、
        /// 立新失败会把旧骑士领**原样放回**。费用与"重新安排"同价（维护者拍板）。
        /// </summary>
        private static void OnMove()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;
                VassalEnfeoffDialogBehavior.ShowVillagePickerFor(h, VassalEnfeoffDialogBehavior.EnfeoffMode.Move);
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：搬迁（换个地方）入口异常", ex); }
        }

        private static VassalClanRecord CurrentVassal()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                return h != null ? VassalClanManager.FindByFounder(h.StringId) : null;
            }
            catch { return null; }
        }

        // ══════════════════════ 各项行为 ══════════════════════

        private void OnSetTribute(float ratio)
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                rec.TributeRatio = ratio;
                MeritDebug.Log(LogTag, string.Format("[附庸对话] {0}：纳贡比例改为 {1}%",
                    rec.ClanNameSnapshot, (int)Math.Round(ratio * 100f)));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 的纳贡比例已改为 {1}%。", rec.ClanNameSnapshot, (int)Math.Round(ratio * 100f))));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnSetTribute异常", ex); }
        }

        /// <summary>
        /// 「随我出征」：让附庸部队把玩家部队设为**护送目标**（原生 AI 的 EscortParty 行为）。
        ///
        /// ⛔ ** 维护者：这个功能有 bug，入口已先关闭**（`OnSessionLaunched` 里那行 `AddPlayerLine` 已注释）。
        ///    ⚠️ 按「静默功能归档而不删除」的纪律：**代码原样留着**（只摘入口），维护者报清现象后直接在这里修。
        /// </summary>
        private void OnSortie()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                Hero founder = VassalClanManager.ResolveHero(rec.FounderHeroId);
                MobileParty follower = founder != null ? founder.PartyBelongedTo : null;
                MobileParty main = MobileParty.MainParty;
                if (follower == null || main == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("他现在没有带兵，无从出征。"));
                    return;
                }

                follower.SetMoveEscortParty(main, MobileParty.NavigationType.Default, true);
                MeritDebug.Log(LogTag, string.Format("[附庸对话] {0}：已令其部队护送玩家（{1} ⇒ {2}）",
                    rec.ClanNameSnapshot, follower.StringId, main.StringId));
                InformationManager.DisplayMessage(new InformationMessage(
                    rec.ClanNameSnapshot + " 已领命，率部随你出征。"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalLordDialogBehavior.OnSortie异常（若为 API 不匹配，请把日志发我）", ex);
                InformationManager.DisplayMessage(new InformationMessage("下令出征失败，详见运行日志。"));
            }
        }

        private void OnShowInfo()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
                int garrison = 0;
                Settlement village = null;
                if (estate != null)
                {
                    village = VassalClanManager.ResolveVillage(estate.VillageId);
                    garrison = village != null ? VassalEstateGarrisonService.CountGarrison(village) : 0;
                }

                // 大定居点（城/堡）封地：与村庄骑士领分开取，口播也要分开
                Settlement domain = null;
                try
                {
                    List<Settlement> domains = SquireDomainGrantService.GetGrantedDomains(rec);
                    if (domains != null && domains.Count > 0) domain = domains[0];
                }
                catch { }
                int domainGarrison = 0;
                bool isGovernor = false;
                string domainKind = "封地";
                string domainName = "（不明）";
                if (domain != null)
                {
                    if (domain.Name != null) domainName = domain.Name.ToString();
                    domainKind = domain.IsTown ? "城镇" : "城堡";
                    try
                    {
                        var gp = domain.Town != null ? domain.Town.GarrisonParty : null;
                        if (gp != null && gp.MemberRoster != null) domainGarrison = gp.MemberRoster.TotalManCount;
                    }
                    catch { }
                    try
                    {
                        isGovernor = domain.Town != null && domain.Town.Governor != null
                            && domain.Town.Governor.Clan != null
                            && domain.Town.Governor.Clan.StringId == rec.ClanId;
                    }
                    catch { }
                }

                int gold = 0;
                try
                {
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan != null) gold = clan.Gold;
                }
                catch { }
                // ⚠️⚠️  深夜（维护者报）：**这条屏幕播报已删除** ——
                //   自从改成台词行（下面的 `{VASSAL_ESTATE_INFO}`）之后，它就变成**重复播报**了
                //   （对话框里她说一遍、屏幕右上角又弹一遍）。⇒ 内容**只留"她当面说"这一条路**；
                //   运行日志照旧走本方法末尾的 `MeritDebug.Log`（排查用，玩家看不见）。
                // ⭐⭐  维护者要求：**让她自己说出这段话**（原来是"退对话 + 屏幕播报"）。
                //   ⚠️⚠️ 用原生文本变量把内容喂给**台词行**（`merit_vassal_info_line`，模板 `{VASSAL_ESTATE_INFO}`）。
                //   ⚠️ 变量名**只有这一条行在用** ⇒ 不会踩"多条行共用变量 ⇒ 全显示同一个值"的坑。
                try
                {
                    // ⚠️  深夜（维护者要求统一口吻）：原来是「回**家族名**：…」——
                    //   对着**家族**回话说不通（而且后面紧跟着"男爵家"，两句叠着更怪）
                    //   ⇒ 改成「回**{PLAYER_TITLE}**：…」，与其它台词同为"向您回话"；
                    //   称呼口径与 `IsVassalLeader` 里**完全一致**（沿用它侍从时代的 `PlayerTitle`，默认「老大」）。
                    string addrTitle = SquireInfo.DefaultPlayerTitle;
                    try
                    {
                        Hero talk = VassalClanManager.ResolveHero(rec.FounderHeroId);
                        SquireInfo si = talk != null ? SquireManager.GetSquireByHero(talk) : null;
                        if (si != null && !string.IsNullOrEmpty(si.PlayerTitle)) addrTitle = si.PlayerTitle;
                    }
                    catch { }

                    string said;
                    string familyRankName = VassalFamilyRankService.GetRankName(rec.FamilyRank);
                    if (domain != null)
                    {
                        string governorLine = isGovernor ? "城里的总督是我。" : "城里的总督暂时不是我。";
                        said = string.Format("{0}，我现在是{1}，封地是「{2}」这座{3}。{4}眼下驻军 {5} 人；家族金库里还有 {6} 金币，至今一共向您纳贡 {7}。",
                            addrTitle, familyRankName, domainName, domainKind, governorLine,
                            domainGarrison, gold.ToString("N0"), rec.TotalTribute.ToString("N0"));
                    }
                    else if (estate != null)
                    {
                        string villageName = village != null && village.Name != null ? village.Name.ToString() : "（村庄不明）";
                        said = string.Format("{0}，我现在是{1}，封地是「{2}」的骑士领，驻军 {3} 人；家族金库里还有 {4} 金币，至今一共向您纳贡 {5}。",
                            addrTitle, familyRankName, villageName, garrison,
                            gold.ToString("N0"), rec.TotalTribute.ToString("N0"));
                    }
                    else
                    {
                        said = string.Format("{0}，我现在是{1}，还没有封地；家族金库里还有 {2} 金币，至今一共向您纳贡 {3}。",
                            addrTitle, familyRankName, gold.ToString("N0"), rec.TotalTribute.ToString("N0"));
                    }
                    TaleWorlds.Core.GameTexts.SetVariable("VASSAL_ESTATE_INFO", said);
                }
                catch (Exception tex) { MeritModSubModule.LogError("附庸对话：设置封地台词变量失败", tex); }

                MeritDebug.Log(LogTag, string.Format(
                    "[附庸对话] 查看封地：{0}（{1}）｜封地={2}｜战功 {3}｜累计纳贡 {4}",
                    rec.ClanNameSnapshot, VassalFamilyRankService.GetRankName(rec.FamilyRank),
                    domain != null ? string.Format("{0}({1})", domainName, domainKind) : (estate != null ? "村庄骑士领" : "无"),
                    rec.FamilyMerit, rec.TotalTribute));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnShowInfo异常", ex); }
        }

        /// <summary>
        /// ⭐  维护者要求：附庸对话也要能改称呼（侍从对话本来就有，附庸漏了）。
        /// ⚠️ 复用**同一个输入面板**（`SquireTitleInputManager`）—— 不另造一套输入 UI。
        /// ⚠️ 持久化：他分封后已不是侍从身份，`SquireInfo` 可能取不到 ⇒ 能写回就写回，
        ///   取不到就只设**运行时文本变量**（至少本次游戏生效）。**两条路都留日志**，绝不静默。
        /// </summary>
        private void OpenTitleInput()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                if (h == null) return;

                string current = "";
                try
                {
                    SquireInfo info = SquireManager.GetSquireByHero(h);
                    if (info != null && !string.IsNullOrEmpty(info.PlayerTitle)) current = info.PlayerTitle;
                }
                catch { }

                MeritMod.UI.SquireTitleInputManager.Open(current, (text) =>
                {
                    try
                    {
                        SquireInfo info2 = SquireManager.GetSquireByHero(h);
                        if (info2 != null) info2.PlayerTitle = text;
                        TaleWorlds.Core.GameTexts.SetVariable("PLAYER_TITLE", text);
                        MeritModSubModule.LogInfo(string.Format("[附庸对话] 称呼已改为「{0}」（存档字段：{1}）",
                            text, info2 != null ? "已写回" : "未写回，仅本次游戏生效（他不是侍从身份）"));
                    }
                    catch (Exception ex) { MeritModSubModule.LogError("附庸对话：改称呼回调异常", ex); }
                }, null);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OpenTitleInput异常", ex); }
        }

        private void OnRevoke()
        {
            try
            {
                VassalClanRecord rec = CurrentVassal();
                if (rec == null) return;
                string detail;
                bool ok = VassalClanService.TryRevoke(rec, out detail);
                InformationManager.DisplayMessage(new InformationMessage(detail));
                MeritDebug.Log(LogTag, string.Format("[附庸对话] 收回封地：{0} ⇒ {1}｜{2}",
                    rec.ClanNameSnapshot, ok ? "成功" : "失败", detail));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalLordDialogBehavior.OnRevoke异常", ex); }
        }
    }
}
