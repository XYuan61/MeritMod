using HarmonyLib;
using Helpers;
using MeritMod.UI;
using System;
using System.Linq;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从专属对话：会话启动时在 start 用高优先级(200)把侍从从原生领主对话树截到本mod私有 squire 树；
    /// 任务完成主动汇报行优先级更高(210)。非侍从condition为false，完全走原生。
    /// 功能：管理士兵/装备（复用原生界面）、跟随切换、下达任务（烧村/巡逻/驻守）、自动募兵开关、改称呼、汇报、退下。
    /// 部队类选项仅在该侍从"独立带队"(非玩家主力、本人为队长)时出现；在玩家队伍里时自动隐藏。
    /// 动态称呼：每侍从独立绑定 SquireInfo.PlayerTitle(默认"老大")，台词一律走{PLAYER_TITLE}。
    /// </summary>
    public class SquireDialogCampaignBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            CampaignEvents.ConversationEnded.AddNonSerializedListener(this, OnConversationEnded);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            // 0 晋升感谢（最高优先级，刚晋升的侍从先谢恩）
            var thanks = starter.AddDialogLine(
                "squire_thanks_promotion", "start", "squire_root",
                "{=!}{PLAYER_TITLE}！蒙您提拔，我这条命往后便是您的了。赴汤蹈火，在所不辞！",
                IsJustPromoted, ClearJustPromoted);
            Traverse.Create(thanks).Property("Priority").SetValue(220);

            // 0-b 英灵归来：刚从英灵殿被召唤回来的英灵，开口先报一声（优先级略低于晋升感谢）
            var summonedGreet = starter.AddDialogLine(
                "squire_summoned_greeting", "start", "squire_root",
                "{=!}回{PLAYER_TITLE}，我从英灵殿回来了。甲胄未冷，听候差遣。",
                IsJustSummoned, ClearJustSummoned);
            Traverse.Create(summonedGreet).Property("Priority").SetValue(218);

            // ① 入口：任务完成主动汇报（最高优先级，先播汇报再进主菜单）
            var report = starter.AddDialogLine(
                "squire_raid_report_line", "start", "squire_root",
                "{=!}回{PLAYER_TITLE}，{RAID_REPORT_TEXT}周边的村庄已尽数焚毁，我率部回来复命。",
                IsRaidReporting, ClearRaidReport);
            Traverse.Create(report).Property("Priority").SetValue(210);

            // ①-2 劫掠「没烧完」的汇报（兵力不足提前回撤 / 剩余村被强敌驱赶放弃）
            //     与上面那条**同优先级 210、条件互斥**（`RaidReportIncomplete` 二选一），
            //     ⛔ 绝不共用「已尽数焚毁」那句 —— 共用过一次就出过假话：
            //     侍从被打到可参战 8/30 被强令整方撤退 ⇒ `AbortRaid` 立了 `NeedRaidReport`，
            //     对话却只播「村庄已尽数焚毁，我率部回来复命」。
            var raidAbort = starter.AddDialogLine(
                "squire_raid_abort_line", "start", "squire_root",
                "{=!}回{PLAYER_TITLE}，{RAID_REPORT_TEXT}那边的村子我没烧完{RAID_LEFT_TEXT}，我只好先把弟兄们带回来。请{PLAYER_TITLE}责罚。",
                IsRaidIncompleteReporting, ClearRaidReport);
            Traverse.Create(raidAbort).Property("Priority").SetValue(210);

            // 击溃重建后的损失汇报（优先级最高，先复命再进主菜单）
            var loss = starter.AddDialogLine(
                "squire_loss_report_line", "start", "squire_root",
                "{=!}回{PLAYER_TITLE}，我部力战溃散，仅我一人杀出重围，现已在您军阵边缘重整，恳请再拨些兵员。",
                IsLossReporting, ClearLossReport);
            Traverse.Create(loss).Property("Priority").SetValue(215);

            // 斩首成功、押解目标回到玩家身边的交付汇报（优先级高于普通入口）
            var assa = starter.AddDialogLine(
                "squire_assa_report_line", "start", "squire_root",
                "{=!}回{PLAYER_TITLE}，{ASSA_TARGET_NAME}已被我生擒，现交由您处置。",
                IsAssassinateReporting, ClearAssassinateReport);
            Traverse.Create(assa).Property("Priority").SetValue(212);

            // ①-b【专属募兵队】返航交付汇报：整段对话**只有「接收部队」一个选项**，
            //     点了之后关对话、并在同一调用栈里打开交接界面（左=募兵队、右=玩家）。
            // ⚠️ 必须由**募兵侍从本人**说：募兵队无队长，它自己开不了对话（见 SquireReportOpener 的队长校验）。
            var recruitDeliver = starter.AddDialogLine(
                "squire_recruit_deliver_line", "start", "squire_recruit_deliver",
                "{=!}回{PLAYER_TITLE}，人都给您带回来了，一共{RECRUIT_DELIVER_COUNT}，都在营外候着。",
                IsRecruitDeliverReporting, null);
            Traverse.Create(recruitDeliver).Property("Priority").SetValue(214);

            // ② 普通入口：从 start 截获侍从对话
            var entry = starter.AddDialogLine(
                "squire_entry", "start", "squire_root",
                "{=!}{PLAYER_TITLE}，听候您的差遣。",
                IsSquireConversation, null);
            Traverse.Create(entry).Property("Priority").SetValue(200);

            // ③ squire_root 固定开场白（从子菜单返回时也会播放，避免空token导致异常）
            var squireRootLine = starter.AddDialogLine("squire_root_line", "squire_root", "squire_root",
                "{=!}{PLAYER_TITLE}，听候您的差遣。",
                IsSquireConversation, null);
            // ⭐⭐  深夜（维护者报「换个身份 → 返回上一级 ⇒ 被自动带进分封，来回循环出不来」）：
            //   根因（反编译 + 原生日志双向确认）：
            //     · `ConversationManager.cs:265`：**进入任何节点时**引擎会调
            //       `GetSentenceOptions(onlyPlayer:false, processAfterOneOption:false)` 并**直接执行第一条匹配的行**
            //       （不区分 AI 行 / 玩家行 ⇒ 玩家行也会被"自动点掉"）；
            //     · `:483` `_sentences` 按 `Priority` 降序排，而 `AddDialogLine` / `AddPlayerLine`
            //       **默认 Priority 都是 100** ⇒ 同优先级按注册顺序；
            //     · `VassalEnfeoffDialogBehavior.cs:39` 的玩家行 `merit_enfeoff_entry`（分封入口）注册在前、
            //       与本行（AI 行）同优先级 ⇒ **只要"返回上一级"落回 `squire_root`，就会被自动送进分封**；
            //       分封里再点「容我再想想」⇒ 又回 `squire_root` ⇒ 又被送进去 ⇒ **死循环**
            //       （实测日志：`merit_identity_swap_cancel_squire` 与 `merit_enfeoff_entry` 同一毫秒连续两行）。
            //   ⇒ 修法：把本节点 AI 行的 `Priority` 提到默认 100 之上（照 `recruitRoot` 的 `= 205` 先例）
            //     ⇒ 进 `squire_root` 先播台词、再等玩家选 ⇒ **不会再自动执行任何玩家行**。
            //   ⚠️ 这是**结构级事实**，走 `LogInfo`（永远可见），别降到调试门控里。
            Traverse.Create(squireRootLine).Property("Priority").SetValue(200);
            MeritModSubModule.LogInfo(
                "[侍从] 对话根节点 squire_root 的 AI 行 Priority=200（默认 100）：防「返回上一级」被自动带进分封入口");


                // ⭐ ：给侍从安排亲事（分封前也有；与附庸对话共用同一份实现）
                // ⚠️ 第 5 个参数 = **成婚前的遭遇收尾**：侍从侧**没有**订阅 `CampaignEvents.ConversationEnded`，
                //    收尾只挂在每条 `close_window` 选项的 consequence 上 ⇒ 面板成婚时必须自己补这一步，
                //    否则 `PlayerEncounter` 残留 ⇒ 掉进敌对遭遇菜单（本项目踩过的老坑）。
                SquireMarriageDialogHelper.Register(starter, "squire_root", "squire_marriage",
                    () => IsSquireConversation(), OnSquireConversationLeave);

            // ④-0【募兵状态】任务在跑时，这个侍从的对话**只给两个选项**：「中止任务」和「没事了」
            //（维护者  指定）。做法是截获到独立节点，而**不是**给下面二十来个选项逐个加条件 ——
            // 那样漏一个就会把选项漏进募兵状态。
            // 优先级 205：低于各类汇报（210~220，先让汇报说完），高于普通入口（200）。
            var recruitRoot = starter.AddDialogLine(
                "squire_recruit_root_line", "start", "squire_recruit_root",
                "{=!}回{PLAYER_TITLE}，我正带着弟兄们募兵{RECRUIT_PROGRESS}，随时听您吩咐。",
                IsRecruitMissionActive, null);
            Traverse.Create(recruitRoot).Property("Priority").SetValue(205);
            starter.AddDialogLine("squire_recruit_root_prompt", "squire_recruit_root", "squire_recruit_root",
                "{=!}是收队回来，还是有别的吩咐？", IsRecruitMissionActive, null);
            starter.AddPlayerLine("squire_recruit_abort", "squire_recruit_root", "close_window",
                "中止募兵任务。", null, DoAbortRecruit);
            // ⚠️ consequence 必须是 `OnSquireConversationLeave`：所有走 `close_window` 的选项都要收尾遭遇，
            //    否则 `PlayerEncounter` 残留 → 原生把会面菜单切成**敌对遭遇菜单**（见 `DoAbortRecruit` 的注释）。
            starter.AddPlayerLine("squire_recruit_nothing", "squire_recruit_root", "close_window",
                "没事了。", null, OnSquireConversationLeave);

            // ④ 主菜单玩家选项
            // 让在玩家主力中的侍从独立带队（含家族等级×2支数检测，打开原生分兵界面）
            starter.AddPlayerLine("squire_menu_create_party", "squire_root", "close_window",
                "我想让你带领一支部队。", ConditionCanLeadParty, DoCreateOwnParty);
            // 0级(战功<1000)侍从：选项可见但走劝阻台词，不打开分兵界面
            starter.AddPlayerLine("squire_menu_create_ranklow", "squire_root", "squire_rank_low",
                "我想让你带领一支部队。", ConditionRankTooLow, null);
            // 已够格带队但玩家在定居点内：不开分兵界面，走"城内不便"台词（避免城镇内开PartyState锁键盘）
            starter.AddPlayerLine("squire_menu_create_intown", "squire_root", "squire_in_town",
                "我想让你带领一支部队。", ConditionCanLeadPartyInTown, null);
            // ⭐ （计划书 T7 · 维护者定案）：**传奇骑士可受领地级封地**（城镇/城堡）。
            //    ⚠️ 入口只在"军衔 ≥ 5 且已有自己的附庸家族"时出现；真正落地走 `SquireDomainGrantService`（唯一写入口）。
            // 大定居点分封入口不单独放在根节点：已按维护者要求收进「我有一件大事与你商议」
            // （`VassalEnfeoffDialogBehavior` 的 `merit_enfeoff_choice` 子选项，和村庄分封同一套话术）。
            starter.AddDialogLine("squire_rank_low_line", "squire_rank_low", "squire_root",
                "{=!}{PLAYER_TITLE}，我这点战功还压不住弟兄们，等攒够资历、挣到见习侍从的名分，再为您独领一军吧。",
                IsSquireConversation, null);
            // 定居点内不便调度：侍从口吻说明，说完回主菜单（不打开任何界面）
            starter.AddDialogLine("squire_in_town_line", "squire_in_town", "squire_root",
                "{=!}{PLAYER_TITLE}，眼下在城里人多眼杂，点兵编伍、分发装备都施展不开，等出了城、回到大地图上您再吩咐我，成么？",
                IsSquireConversation, null);
            // ④-b【专属募兵队】交付汇报节点：**只有「接收部队」一条出路**（维护者指定）。
            starter.AddDialogLine("squire_recruit_deliver_prompt", "squire_recruit_deliver", "squire_recruit_deliver",
                "{=!}部队就在营外，请{PLAYER_TITLE}接收。",
                IsSquireConversation, null);
            // ⚠️ condition 传 null：本节点只能由 `squire_recruit_deliver_line`（那条线已校验过状态）进入，
            //    这里再挂一次 condition 反而可能在状态刚变化时把唯一选项也藏掉，把玩家卡在空节点里。
            starter.AddPlayerLine("squire_recruit_deliver_accept", "squire_recruit_deliver", "close_window",
                "接收部队。", null, DoRecruitDeliver);

            // ⑤ 荣军院驻留（模块2）：只在玩家身处荣军院村庄时出现。
            //    ⚠️ 照项目既有风格：**不置灰、不隐藏**——不能驻留（如正带队）时走侍从口吻的劝阻台词。
            // 驻留前先问身份 —— 身份是「头人身份」，只在当值这一刻才有意义（模块C）
            starter.AddPlayerLine("squire_menu_station", "squire_root", "squire_station_identity",
                "去荣军院当个头人吧。", ConditionCanStationInHall, null);
            starter.AddDialogLine("squire_station_identity_line", "squire_station_identity", "squire_station_identity",
                "{=!}{PLAYER_TITLE}，您要我在院里当个平民头人，还是给我挂个贵族名分？",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_station_as_commoner", "squire_station_identity", "close_window",
                "当个平民头人吧。", null, DoStationAsCommoner);
            // 贵族名分：**条件满足才直接封**；不满足走一段委婉劝阻的对话，
            // ⚠️ 不再用"弹个提示然后结束对话"的做法（ 维护者指定）。
            starter.AddPlayerLine("squire_station_as_noble", "squire_station_identity", "close_window",
                "给你个贵族名分。", ConditionCanBeNoble, DoStationAsNoble);
            starter.AddPlayerLine("squire_station_as_noble_denied", "squire_station_identity", "squire_noble_denied",
                "给你个贵族名分。", ConditionNobleDenied, null);
            starter.AddDialogLine("squire_noble_denied_line", "squire_noble_denied", "squire_noble_denied_opt",
                "{=!}……{PLAYER_TITLE}，这院子的规格，还撑不起贵族的名分。我先当着平民头人，等院子扩起来再说，成么？",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_noble_denied_commoner", "squire_noble_denied_opt", "close_window",
                "那就先当个平民头人吧。", null, DoStationAsCommoner);
            starter.AddPlayerLine("squire_noble_denied_wait", "squire_noble_denied_opt", "squire_root",
                "那再等等。", null, null);
            starter.AddPlayerLine("squire_station_cancel", "squire_station_identity", "squire_root",
                "再等等。", null, null);
            starter.AddPlayerLine("squire_menu_station_deny", "squire_root", "squire_station_deny",
                "去荣军院当个头人吧。", ConditionStationDenied, null);
            starter.AddDialogLine("squire_station_deny_line", "squire_station_deny", "squire_root",
                "{=!}{PLAYER_TITLE}，我手底下还带着一队兄弟在外头跑着呢，这会儿撂挑子走了不像话。您先把我调回身边，我再安心去给您守院子。",
                IsSquireConversation, null);
            // 已驻留：召回（不挑场合，在自家村里或外头都能召）
            starter.AddPlayerLine("squire_menu_recall", "squire_root", "close_window",
                "跟我回去，别守着院子了。", ConditionCanRecallFromHall, DoRecallFromHall);

            // ⑥ 英灵归殿：只对"从英灵殿召唤而来"的英灵显示。
            //    一次只允许一位英灵在外，归殿后该英灵才能再次被召唤。
            starter.AddPlayerLine("squire_menu_valhalla_return", "squire_root", "squire_valhalla_confirm",
                "回到英灵殿吧。", ConditionIsValhallaSquire, null);
            starter.AddDialogLine("squire_valhalla_confirm_line", "squire_valhalla_confirm", "squire_valhalla_confirm",
                "{=!}……好。这具身躯本就是向那里借来的。", IsSquireConversation, null);
            starter.AddPlayerLine("squire_valhalla_return_yes", "squire_valhalla_confirm", "close_window",
                "回去吧。", null, DoValhallaReturn);
            starter.AddPlayerLine("squire_valhalla_return_no", "squire_valhalla_confirm", "squire_root",
                "再留一阵。", null, null);

            starter.AddPlayerLine("squire_menu_troops", "squire_root", "close_window",
                "管理你的士兵。", IsIndependentLeaderOutside, OpenManageTroops);
            starter.AddPlayerLine("squire_menu_troops_intown", "squire_root", "squire_in_town",
                "管理你的士兵。", IsIndependentLeaderInTown, null);
            starter.AddPlayerLine("squire_menu_equip", "squire_root", "close_window",
                "管理你的装备。", IsIndependentLeaderOutside, OpenManageEquipment);
            starter.AddPlayerLine("squire_menu_equip_intown", "squire_root", "squire_in_town",
                "管理你的装备。", IsIndependentLeaderInTown, null);
            // 【解散部队】（与「召回部队」并列， 新增）
            //   召回 = 部队**保留**、避敌返航回来；解散 = 部队**销毁**、编制名额释放、侍从本人回队。
            //   不可逆 ⇒ 走二次确认节点；真正执行在 `DoDisbandParty`（先开给兵界面，关界面才收尾）。
            starter.AddPlayerLine("squire_menu_disband_party", "squire_root", "squire_disband_confirm",
                "你的部队就地解散吧。", IsIndependentLeader, null);
            starter.AddDialogLine("squire_disband_confirm_line", "squire_disband_confirm", "squire_disband_confirm",
                "{=!}解散？……好吧。剩下的弟兄我这就遣散，我回您身边。",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_disband_confirm_yes", "squire_disband_confirm", "close_window",
                "就这样吧，先让我把人接走。", null, DoDisbandParty);
            starter.AddPlayerLine("squire_disband_confirm_no", "squire_disband_confirm", "squire_root",
                "算了，当我没说。", null, null);

            starter.AddPlayerLine("squire_menu_orders", "squire_root", "squire_orders",
                "我有件事派你去做。", IsIndependentNonWarbandMember, null);
            // 跟随切换（互斥显示；战团队员随队长行动，不在个人对话里显示）
            starter.AddPlayerLine("squire_menu_follow_on", "squire_root", "squire_follow_result",
                "跟随我。", IsLeaderAndNotFollowingNonMember, DoToggleFollow);
            starter.AddPlayerLine("squire_menu_follow_off", "squire_root", "squire_follow_result",
                "你自由行动吧。", IsLeaderAndFollowingNonMember, DoToggleFollow);
            // 自动募兵开关已移入「募兵指令」子菜单（squire_orders_recruit），此处不再重复出现
            starter.AddPlayerLine("squire_menu_warband", "squire_root", "squire_warband_menu",
                "关于战团编组的事……", IsSquireConversation, null);
            starter.AddPlayerLine("squire_menu_report", "squire_root", "squire_report",
                "汇报一下你的情况。", null, null);
            starter.AddPlayerLine("squire_menu_title", "squire_root", "squire_title_hint",
                "更改你对我的称呼。", null, OpenTitleInput);
            starter.AddPlayerLine("squire_menu_leave", "squire_root", "squire_leave",
                "没事了，退下吧。", null, null);

            // ④-w 战团指令子菜单
            starter.AddDialogLine("squire_warband_menu_line", "squire_warband_menu", "squire_warband_menu",
                "{=!}{PLAYER_TITLE}，您要如何编排战团？",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_wb_create", "squire_warband_menu", "squire_warband_menu",
                "由你统领一支新战团。", ConditionNotInWarband, DoWarbandCreateAsLeader);
            starter.AddPlayerLine("squire_wb_join", "squire_warband_menu", "squire_warband_menu",
                "把你编入现有战团当队员。", ConditionCanJoinExistingWarband, DoWarbandJoinExisting);
            starter.AddPlayerLine("squire_wb_promote_leader", "squire_warband_menu", "squire_warband_menu",
                "改任你为本战团新队长。", ConditionIsWarbandMember, DoWarbandPromoteToLeader);
            starter.AddPlayerLine("squire_wb_members", "squire_warband_menu", "squire_warband_menu",
                "调整本战团下属成员。", ConditionIsWarbandLeader, DoWarbandManageMembers);
            starter.AddPlayerLine("squire_wb_rename", "squire_warband_menu", "squire_warband_menu",
                "更改本战团番号。", ConditionIsWarbandLeader, DoWarbandRename);
            starter.AddPlayerLine("squire_wb_stats", "squire_warband_menu", "squire_warband_menu",
                "查看战团战绩与详情。", ConditionInAnyWarband, DoWarbandShowStats);
            starter.AddPlayerLine("squire_wb_stepdown", "squire_warband_menu", "squire_warband_menu",
                "卸任战团队长职务（保留战团番号与成员）。", ConditionIsWarbandLeader, DoWarbandStepDown);
            starter.AddPlayerLine("squire_wb_leave", "squire_warband_menu", "squire_warband_menu",
                "退出当前战团（保留战团番号）。", ConditionIsWarbandMember, DoWarbandLeave);
            starter.AddPlayerLine("squire_wb_disband", "squire_warband_menu", "squire_warband_menu",
                "解散这支战团番号。", ConditionIsWarbandLeader, DoWarbandDisband);
            starter.AddPlayerLine("squire_wb_back", "squire_warband_menu", "squire_root",
                "返回。", null, null);

            // ④ 任务菜单
            starter.AddDialogLine("squire_orders_line", "squire_orders", "squire_orders",
                "{=!}请{PLAYER_TITLE}示下，是进攻、防守，还是募兵？",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_orders_atk_in", "squire_orders", "squire_orders_atk",
                "进攻指令。", null, null);
            starter.AddPlayerLine("squire_orders_def_in", "squire_orders", "squire_orders_def",
                "防守指令。", null, null);
            starter.AddPlayerLine("squire_orders_recruit_in", "squire_orders", "squire_orders_recruit",
                "募兵指令。", null, DoOpenRecruitOrders);
            starter.AddPlayerLine("squire_orders_back", "squire_orders", "squire_root",
                "暂不差遣。", null, null);

            // 募兵子菜单：自动募兵开关与兵种比例一并收在这里（原本散在主菜单，已归拢）
            starter.AddDialogLine("squire_orders_recruit_line", "squire_orders_recruit", "squire_orders_recruit",
                "{=!}营中兵员请{PLAYER_TITLE}吩咐，是自行招募，还是指定兵种？",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_menu_recruit_on", "squire_orders_recruit", "squire_recruit_result",
                "准你沿途自行募兵。", IsIndependentLeaderAndRecruitOff, DoToggleAutoRecruit);
            starter.AddPlayerLine("squire_menu_recruit_off", "squire_orders_recruit", "squire_recruit_result",
                "不必自行募兵了。", IsIndependentLeaderAndRecruitOn, DoToggleAutoRecruit);
            starter.AddPlayerLine("squire_orders_recruit_pref", "squire_orders_recruit", "close_window",
                "限定你募兵的兵种。", IsIndependentLeader, DoOrderRecruitPref);
            // 【专属募兵队】替玩家主动招募指定兵种（无队长募兵队跟随该侍从，招满返航交付）
            starter.AddPlayerLine("squire_orders_recruit_party", "squire_orders_recruit", "close_window",
                "替我招募一批士兵。", IsIndependentLeader, DoOrderRecruitParty);
            starter.AddPlayerLine("squire_orders_recruit_back", "squire_orders_recruit", "squire_orders",
                "返回。", null, null);

            // 进攻子菜单
            starter.AddDialogLine("squire_orders_atk_line", "squire_orders_atk", "squire_orders_atk",
                "{=!}要我打哪里？", IsSquireConversation, null);
            starter.AddPlayerLine("squire_orders_raid", "squire_orders_atk", "close_window",
                "劫掠一座敌方城镇/城堡的附属村庄。", null, DoOrderRaid);
            starter.AddPlayerLine("squire_orders_harass", "squire_orders_atk", "close_window",
                "袭扰一座敌方城镇/城堡，在周边攻击敌方部队。", null, DoOrderHarass);
            starter.AddPlayerLine("squire_orders_assassinate", "squire_orders_atk", "close_window",
                "斩首行动：追杀一名指定敌方领主，将其生擒带回。", null, DoOrderAssassinate);
            starter.AddPlayerLine("squire_orders_atk_back", "squire_orders_atk", "squire_orders",
                "返回。", null, null);

            // 防守子菜单
            starter.AddDialogLine("squire_orders_def_line", "squire_orders_def", "squire_orders_def",
                "{=!}要我怎么守？", IsSquireConversation, null);
            starter.AddPlayerLine("squire_orders_patrol", "squire_orders_def", "close_window",
                "在一座据点周边巡逻。", null, DoOrderPatrol);
            starter.AddPlayerLine("squire_orders_garrison", "squire_orders_def", "close_window",
                "驻守一座据点。", null, DoOrderGarrison);
            starter.AddPlayerLine("squire_orders_def_back", "squire_orders_def", "squire_orders",
                "返回。", null, null);

            // ⑤ 跟随切换结果
            starter.AddDialogLine("squire_follow_on_line", "squire_follow_result", "squire_root",
                "{=!}是，{PLAYER_TITLE}，我这就率部跟上您的队伍。",
                IsFollowingNow, null);
            starter.AddDialogLine("squire_follow_off_line", "squire_follow_result", "squire_root",
                "{=!}遵命，{PLAYER_TITLE}，我这就带部队到最近的据点周边待命。",
                IsNotFollowingNow, null);

            // 自动募兵切换结果
            starter.AddDialogLine("squire_recruit_on_line", "squire_recruit_result", "squire_root",
                "{=!}是，{PLAYER_TITLE}，沿途我会自行招募兵员补充部队。",
                IsAutoRecruitNowOn, null);
            starter.AddDialogLine("squire_recruit_off_line", "squire_recruit_result", "squire_root",
                "{=!}是，{PLAYER_TITLE}，我不再自行募兵，兵员任凭您调配。",
                IsAutoRecruitNowOff, null);

            // ⑥ 汇报（含服役天数/击杀/斩将/参战次数，侍从口吻）
            starter.AddDialogLine("squire_report_line", "squire_report", "squire_root",
                "{=!}回{PLAYER_TITLE}，小的追随您已有{SERVICE_DAYS}天，历经{BATTLE_COUNT}战，阵斩{TOTAL_KILLS}人，其中斩将{LORD_KILLS}员，不敢有负所托！",
                IsSquireReporting, null);

            // ⑦ 更改称呼
            starter.AddDialogLine("squire_title_hint_line", "squire_title_hint", "squire_title_wait",
                "{=!}请在弹出的框中填写您希望的称呼，填好后点下方选项继续。",
                IsSquireConversation, null);
            starter.AddPlayerLine("squire_title_done", "squire_title_wait", "squire_title_applied",
                "填好了，就用这个称呼。", null, null);
            starter.AddPlayerLine("squire_title_cancel_opt", "squire_title_wait", "squire_title_cancel",
                "算了，不改了。", null, null);
            starter.AddDialogLine("squire_title_applied_line", "squire_title_applied", "squire_root",
                "{=!}遵命，今后便称您为{PLAYER_TITLE}。",
                IsSquireConversation, null);
            starter.AddDialogLine("squire_title_cancel_line", "squire_title_cancel", "squire_root",
                "{=!}好的，称呼不变。",
                IsSquireConversation, null);

            // ⑧ 告别
            starter.AddDialogLine("squire_leave_line", "squire_leave", "close_window",
                "{=!}是，{PLAYER_TITLE}，我这就去办。",
                IsSquireConversation, OnSquireConversationLeave);
        }

        // ============ conditions ============
        private bool IsSquireConversation()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            return true;
        }

        /// <summary>汇报condition：设置服役天数/击杀/斩将/参战次数变量</summary>
        private bool IsSquireReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(h);
            if (info == null) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            // 总服役天数 = 晋升时服役天数 + (当前天 - 晋升天)
            int totalDays = info.ServiceDaysAtPromotion;
            try
            {
                int currentDay = (int)CampaignTime.Now.ToDays;
                if (currentDay > info.PromotionDay)
                    totalDays += (currentDay - info.PromotionDay);
            }
            catch { }
            GameTexts.SetVariable("SERVICE_DAYS", totalDays);
            // 从关联老兵档案读取击杀/斩将/参战次数
            int totalKills = info.KillsAtPromotion;
            int lordKills = 0;
            int battleCount = 0;
            try
            {
                var vet = MeritDataManager.Veterans.FirstOrDefault(v =>
                    !string.IsNullOrEmpty(v.BoundHeroStringId) &&
                    v.BoundHeroStringId == h.StringId);
                if (vet != null)
                {
                    totalKills = vet.TotalKills;
                    lordKills = vet.TotalLordKills;
                    battleCount = vet.BattleCount;
                }
            }
            catch { }
            GameTexts.SetVariable("TOTAL_KILLS", totalKills);
            GameTexts.SetVariable("LORD_KILLS", lordKills);
            GameTexts.SetVariable("BATTLE_COUNT", battleCount);
            return true;
        }

        /// <summary>Raid完成主动汇报：设置目标名变量，仅在NeedRaidReport且**确实烧完**时成立</summary>
        private bool IsRaidReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(h);
            if (info == null || !info.NeedRaidReport) return false;
            if (info.RaidReportIncomplete) return false;   // 没烧完 ⇒ 交给下面那条说真话
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            GameTexts.SetVariable("RAID_REPORT_TEXT", info.RaidReportFortName ?? "目标");
            return true;
        }

        /// <summary>劫掠「没烧完」的汇报：兵力不足提前回撤，或剩余村被强敌驱赶放弃。
        /// ⚠️ 残部人数是**对话那一刻的真实值**（现取部队可参战数）；取不到就把整段从句省掉，
        ///    ⛔ 绝不写死 0 人 —— 否则会变成「只剩 0 人却站在这儿说话」。</summary>
        private bool IsRaidIncompleteReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(h);
            if (info == null || !info.NeedRaidReport || !info.RaidReportIncomplete) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            GameTexts.SetVariable("RAID_REPORT_TEXT", info.RaidReportFortName ?? "目标");
            string leftText = "";
            try
            {
                MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                int left = mp?.Party?.NumberOfHealthyMembers ?? 0;
                if (left > 0) leftText = "——能站着的只剩" + left + "人了";
            }
            catch { }
            GameTexts.SetVariable("RAID_LEFT_TEXT", leftText);
            return true;
        }

        private void ClearRaidReport()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            if (info == null) return;
            // 播了哪条口径必须留痕（永久级）：玩家只发 rgl 也能还原"他报的是完成还是没烧完"
            MeritDebug.LogPermanent("侍从汇报", string.Format("{0} 播报{1}｜目标={2}",
                h.Name?.ToString() ?? "?", info.RaidReportIncomplete ? "「劫掠没烧完」" : "「劫掠完成」",
                info.RaidReportFortName ?? "?"));
            info.NeedRaidReport = false;
            info.RaidReportIncomplete = false;
        }

        private bool IsLossReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(h);
            if (info == null || !info.NeedLossReport) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            return true;
        }

        private void ClearLossReport()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            if (info != null) { info.NeedLossReport = false; }
        }


        /// <summary>斩首成功押解回来：仅NeedAssassinateReport时成立，注入目标名</summary>
        private bool IsAssassinateReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(h);
            if (info == null || !info.NeedAssassinateReport) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            GameTexts.SetVariable("ASSA_TARGET_NAME", info.AssassinateTargetName ?? "目标");
            return true;
        }

        private void ClearAssassinateReport()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            if (info != null)
            {
                info.NeedAssassinateReport = false;
                info.TargetHeroId = null;
            }
        }

        /// <summary>【专属募兵队】返航交付汇报：侍从名下有一支**已到位待交付**的募兵队就成立。
        /// ⚠️ 判据走**募兵任务状态**（`StateDelivering`），不挂任何 `SquireInfo` 标志 ——
        ///    这样玩家关掉对话没点「接收部队」时，下次再谈还能重新进得来，不会一次错过就永久卡死。</summary>
        private bool IsRecruitDeliverReporting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            if (!SquireRecruitPartyService.IsAwaitingDelivery(h)) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            GameTexts.SetVariable("RECRUIT_DELIVER_COUNT", SquireRecruitPartyService.DescribePendingDelivery(h));
            return true;
        }

        /// <summary>刚从英灵殿召唤回来 → 优先播"归来"台词（与晋升的 JustPromoted 同一套机制）</summary>
        private bool IsJustSummoned()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            return info != null && info.JustSummoned;
        }

        private void ClearJustSummoned()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            if (info != null) { info.JustSummoned = false; }
        }

        private bool IsJustPromoted()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            return info != null && info.JustPromoted;
        }

        private void ClearJustPromoted()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            if (info != null) { info.JustPromoted = false; }
        }
        private bool IsIndependentLeader()
        {
            if (!IsSquireConversation()) return false;
            return GetConversationParty() != null;
        }

        private bool IsLeaderAndNotFollowing()
        {
            return IsIndependentLeader() && !SquireFollowBehavior.IsFollowing(Hero.OneToOneConversationHero);
        }

        private bool IsLeaderAndFollowing()
        {
            return IsIndependentLeader() && SquireFollowBehavior.IsFollowing(Hero.OneToOneConversationHero);
        }

        private bool IsFollowingNow()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (!IsSquireConversation()) return false;
            return SquireFollowBehavior.IsFollowing(h);
        }

        private bool IsNotFollowingNow()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (!IsSquireConversation()) return false;
            return !SquireFollowBehavior.IsFollowing(h);
        }

        private bool IsIndependentLeaderAndRecruitOff()
        {
            if (!IsIndependentLeader()) return false;
            return !GetConversationInfo().AutoRecruit;
        }

        private bool IsIndependentLeaderAndRecruitOn()
        {
            if (!IsIndependentLeader()) return false;
            return GetConversationInfo().AutoRecruit;
        }

        private bool IsAutoRecruitNowOn()
        {
            if (!IsSquireConversation()) return false;
            return GetConversationInfo()?.AutoRecruit == true;
        }

        private bool IsAutoRecruitNowOff()
        {
            if (!IsSquireConversation()) return false;
            return GetConversationInfo()?.AutoRecruit != true;
        }

        // ============ helpers ============
        private static string GetSquireTitle(Hero h)
        {
            SquireInfo info = SquireManager.GetSquireByHero(h);
            return (info != null && !string.IsNullOrEmpty(info.PlayerTitle))
                ? info.PlayerTitle : SquireInfo.DefaultPlayerTitle;
        }

        private static MobileParty GetConversationParty()
        {
            Hero h = Hero.OneToOneConversationHero;
            SquireInfo info = (h != null) ? SquireManager.GetSquireByHero(h) : null;
            return info == null ? null : SquireFollowBehavior.GetIndependentParty(info);
        }

        private static SquireInfo GetConversationInfo()
        {
            Hero h = Hero.OneToOneConversationHero;
            return h == null ? null : SquireManager.GetSquireByHero(h);
        }

        // ============ consequences ============

        // ── 荣军院驻留（模块2）──

        /// <summary>玩家当前是否正待在荣军院里（当前定居点是一座荣军院）</summary>
        private static bool InMeritHall()
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                return s != null && MeritHallManager.IsMeritHall(s);
            }
            catch { return false; }
        }

        /// <summary>能驻留：人在荣军院里 + 侍从**本人就在玩家队伍里**（没有自己的部队）。
        /// ⚠️ 唯一允许驻留的前提 —— 带自己队伍的侍从一律走劝阻台词（见 ConditionStationDenied）。</summary>
        private bool ConditionCanStationInHall()
        {
            if (!InMeritHall() || !IsSquireConversation()) return false;
            string reason;
            return MeritHallStationService.CanStation(
                Hero.OneToOneConversationHero, Settlement.CurrentSettlement, out reason);
        }

        /// <summary>人在荣军院里但暂时不能驻留（如正带着自己的部队）→ 走侍从口吻的劝阻台词（不置灰）</summary>
        private bool ConditionStationDenied()
        {
            if (!InMeritHall() || !IsSquireConversation()) return false;
            Hero h = Hero.OneToOneConversationHero;
            // 已经驻留了就不该再出现「去当个头人」——否则与他"人已经在里面"的状态自相矛盾
            // （已驻留时走的是 ConditionCanRecallFromHall 那条召回选项）
            if (MeritHallStationService.IsStationed(h)) return false;
            string reason;
            return !MeritHallStationService.CanStation(h, Settlement.CurrentSettlement, out reason);
        }

        /// <summary>该侍从正处于驻留状态 → 显示召回选项</summary>
        // ───────── 英灵归殿（版本 A 文案） ─────────

        /// <summary>只有"从英灵殿召唤而来"的英灵才显示「回到英灵殿吧」</summary>
        private bool ConditionIsValhallaSquire()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                return h != null && ValhallaReturnService.IsValhallaSquire(h);
            }
            catch { return false; }
        }

        /// <summary>归殿：英灵消失、该英灵解锁（可再次召唤）</summary>
        private void DoValhallaReturn()
        {
            try
            {
                Hero h = Hero.OneToOneConversationHero;
                string reason;
                if (!ValhallaReturnService.ReturnToValhalla(h, out reason))
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.IsNullOrEmpty(reason) ? "归殿失败" : "归殿失败：" + reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoValhallaReturn异常", ex);
            }
        }

        private bool ConditionCanRecallFromHall()
        {
            if (!IsSquireConversation()) return false;
            return MeritHallStationService.IsStationed(Hero.OneToOneConversationHero);
        }

        /// <summary>本次驻留申请的身份：true = 贵族（由对话设置，驻留成功后复位）</summary>
        private static bool _pendingNobleStation;

        /// <summary>对话「当个平民头人吧」——平民：每人 +10% 荣军院生产</summary>
        private void DoStationAsCommoner()
        {
            _pendingNobleStation = false;
            DoStationInHall();
        }

        /// <summary>
        /// 对话「给你个贵族名分」——贵族：军事增益，但三级荣军院才有贵族栏位。
        /// ⚠️ 条件检查已**前移到选项条件**（`ConditionCanBeNoble`）：不满足时玩家根本走不到这里，
        ///   而是落到 `squire_noble_denied` 那段委婉劝阻的对话里
        ///   （ 维护者指定，不再"弹提示然后结束对话"）。
        /// </summary>
        private void DoStationAsNoble()
        {
            try
            {
                _pendingNobleStation = true;
                DoStationInHall();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoStationAsNoble异常", ex);
            }
        }

        /// <summary>条件：当前荣军院还能再封一位贵族头人（三级 + 尚有贵族栏位）</summary>
        private bool ConditionCanBeNoble()
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                // ⭐  收口：判据改调**唯一出口**（原先这里自己算栏位，与村庄菜单那份重复）
                string reason;
                return MeritHallStationService.CanBeNobleHeadman(s, out reason);
            }
            catch { return false; }
        }

        /// <summary>条件：封不了贵族 ⇒ 走劝阻对话（与上面互补，保证这个选项恒有一个可见）</summary>
        private bool ConditionNobleDenied()
        {
            return !ConditionCanBeNoble();
        }

        private void DoStationInHall()
        {
            try
            {
                Hero hero = Hero.OneToOneConversationHero;
                string reason;
                // ⭐  收口：改用**带身份**的重载 —— 「驻留 + 设身份」一次事务。
                //   ✅ 本方法因此**不再自己写 `info.IsNobleHeadman`**：那一步的栏位校验 / 日志 / 屏幕提示
                //   全在 `MeritHallStationService.SetHeadmanIdentity` 里，与村庄菜单、头人管理面板**同源**。
                //   ⚠️ 旧写法在这里直接赋值且**无任何校验**（贵族栏位满了也照写）⇒ 已删除。
                if (!MeritHallStationService.Station(
                        hero, Settlement.CurrentSettlement, _pendingNobleStation, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                    _pendingNobleStation = false;
                    return;
                }
                _pendingNobleStation = false;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoStationInHall异常", ex);
            }
        }

        private void DoRecallFromHall()
        {
            try
            {
                string reason;
                if (!MeritHallStationService.Recall(Hero.OneToOneConversationHero, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoRecallFromHall异常", ex);
            }
        }

        /// <summary>侍从当前在玩家主力中（尚未独立带队）时才显示"带领一支部队"</summary>
        private bool IsInMainParty()
        {
            if (!IsSquireConversation()) return false;
            Hero h = Hero.OneToOneConversationHero;
            return h != null && h.PartyBelongedTo == MobileParty.MainParty;
        }

        /// <summary>玩家主力当前是否处于某定居点内（城镇/城堡/村庄菜单栈）。
        /// 此状态下打开原生分兵/装备界面会造成大地图键盘输入被锁，故城内只走侍从台词、不开界面。</summary>
        private static bool MainInSettlement()
        {
            return MobileParty.MainParty != null && MobileParty.MainParty.CurrentSettlement != null;
        }

        /// <summary>可带队：在主力中且玩家在大地图(非定居点内)即可打开分兵界面（所有侍从均可带队）</summary>
        private bool ConditionCanLeadParty()
        {
            return IsInMainParty() && !MainInSettlement();
        }

        /// <summary>可带队但玩家当前在定居点内：不走分兵界面，改走"城内不便调度"台词</summary>
        private bool ConditionCanLeadPartyInTown()
        {
            return IsInMainParty() && MainInSettlement();
        }

        /// <summary>已独立带队且玩家在大地图：才打开管理士兵/装备界面</summary>
        private bool IsIndependentLeaderOutside()
        {
            return IsIndependentLeader() && !MainInSettlement();
        }

        /// <summary>已独立带队但玩家在定居点内：走"城内不便调度"台词，不开界面</summary>
        private bool IsIndependentLeaderInTown()
        {
            return IsIndependentLeader() && MainInSettlement();
        }

        /// <summary>已取消带队战功门槛，不再劝阻 0 级侍从带队</summary>
        private bool ConditionRankTooLow()
        {
            return false;
        }

        /// <summary>让侍从独立带队：先做支数上限检测，通过则打开原生"为该英雄建队"分兵界面（左新队/右主力，取消无副作用）</summary>
        private void DoCreateOwnParty()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;

            // ⭐ （维护者报「战功够了也不能带队，点了直接关闭对话回大地图，没触发劝阻对话」）：
            //   本条选项的目标节点是 `close_window` ⇒ **对话先被关掉**，之后本方法若在任何一步 return，
            //   玩家看到的就只有"对话没了"，失败反馈仅是屏幕角落一条 `DisplayMessage` ⇒ 表现成"点了没反应"。
            //   ⇒ 按日志纪律：把**全部判据的原始值打在同一行**（只记原始量、不写场景推断），一次即可定位。
            //   ⚠️ 相邻的劝阻分支（`ConditionRankTooLow = GetRank < 1`）会被
            //      `SquireRank.GetRank` 里的 MCM「解除战功限制」抬到 1 ⇒ 那个开关开着时**劝阻永远不会出现**，
            //      所以这里必须把该开关的实际取值一起打出来，否则日志会骗人。
            int merit = SquireRank.GetSquireMerit(h);
            int rank = SquireRank.GetRank(h);
            int cap = SquireRank.GetSquirePartyCapacity();
            int cur = SquireRank.GetCurrentSquirePartyCount();
            MeritModSubModule.LogInfo(string.Format(
                "[带队] 判据｜{0}｜战功={1} 等级={2} 免战功开关={3} 支数={4}/{5} 在主力中={6} 定居点内={7}",
                (h.Name != null ? h.Name.ToString() : h.StringId), merit, rank,
                MeritModSettings.VassalIgnoreMeritLimitsOn, cur, cap,
                IsInMainParty(), MainInSettlement()));

            // 所有侍从均可独立带队，不再限制 rank < 1

            // ⭐ ：位阶 / 支数上限 / 城内限制**全部改读共享守卫**（`SquireCommandService.GetBlockedReason`）——
            //   上面那两行本地判据保留为"先出声的具体文案"（与共享守卫同阈值、同口径），
            //   真正的拦截以共享出口为准 ⇒ 面板与对话**不可能分叉**。走 `OpenNative` 打开原生建队界面。
            string blocked = SquireCommandService.GetBlockedReason(h, SquireCommandService.Create);
            if (!string.IsNullOrEmpty(blocked))
            {
                MeritModSubModule.LogInfo("[带队] 放弃（共享守卫）：" + blocked);
                InformationManager.DisplayMessage(new InformationMessage(blocked));
                return;
            }
            OnSquireConversationLeave();
            if (!SquireCommandService.OpenNative(h, SquireCommandService.Create))
            {
                MeritModSubModule.LogInfo(string.Format(
                    "[带队] 共享出口拒绝了建队（{0}）—— 见上一行守卫/异常日志",
                    h.Name != null ? h.Name.ToString() : h.StringId));
            }
        }

        private void OpenManageTroops()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            // ⭐ ：转调共享出口（内部 `CancelSuppressNextOverlay` + 原生 `OpenScreenAsManageTroops`）
            if (h != null) SquireCommandService.OpenNative(h, SquireCommandService.Troops);
        }

        /// <summary>
        /// 【解散部队】打开给兵界面让玩家先把想要的兵接走；关界面时由
        /// `SquirePartyDisbandService.OnScreenClosed()` 收尾（剩余就地遣散 → 侍从回队 → 销毁部队）。
        /// ⚠️ 与「召回部队」的区别见 `SquirePartyDisbandService` 的类注释。
        /// </summary>
        private void DoDisbandParty()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;

            MobileParty mp = h.PartyBelongedTo;
            if (mp == null || mp == MobileParty.MainParty)
            {
                InformationManager.DisplayMessage(new InformationMessage("该侍从当前没有独立部队，无需解散。"));
                return;
            }

            OnSquireConversationLeave();
            // ⭐ ：转调共享出口（含"是否已有待收尾解散流程"的单例守卫）——
            //   对话自己的二次确认节点 `squire_disband_confirm` **保持不动**（那是对话专属的话术）。
            if (!SquireCommandService.OpenNative(h, SquireCommandService.Disband))
            {
                InformationManager.DisplayMessage(new InformationMessage("没能打开部队界面，解散未执行。"));
            }
        }

        /// <summary>【募兵状态】该侍从正在跑募兵任务（招募中 / 返航中 / 待交付）⇒ 他的对话只给
        /// 「中止任务」和「没事了」两个选项（维护者  指定）。
        /// ⚠️ 判据用 `HasActiveJob` 而**不是** `PartyMode == Recruit`：新口径招满后模式会切成 `ReturnHome`
        ///    避敌返航，到位后又被切成 `Follow`，那时候 PartyMode 早就不是 Recruit 了。</summary>
        private bool IsRecruitMissionActive()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null || !SquireManager.IsSquire(h)) return false;
            if (!SquireRecruitPartyService.HasActiveJob(h)) return false;
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            GameTexts.SetVariable("RECRUIT_PROGRESS", SquireRecruitPartyService.DescribeProgress(h));
            return true;
        }

        /// <summary>【募兵状态】「中止募兵任务」：清任务（⇒ 临时上限立刻取消）、旧口径销毁募兵队、
        /// 模式立即切回原任务。与家族界面「召回部队」按钮共用 `AbortJob` 一条实现。</summary>
        private void DoAbortRecruit()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            string name = h.Name != null ? h.Name.ToString() : "侍从";
            bool ok = SquireRecruitPartyService.AbortJob(h, "玩家中止");
            // ⚠️⚠️ **必须收尾遭遇**！这是本项目踩过的老坑（详见 `OnSquireConversationLeave` 的注释）：
            //   玩家点侍从对话时原生建了 `PlayerEncounter`（`encounter_meeting`），不收尾就残留 ⇒
            //   原生 `game_menu_encounter_meeting_on_init` 会因为 MeetingDone 走
            //   `GameMenu.SwitchToMenu("encounter")`，把会面菜单切成**敌对遭遇菜单**，
            //   玩家就能对自家侍从选「攻击」（实测会打起来）。
            //   实测日志：`[GAME MENU] encounter_meeting` → 对话结束 → `[GAME MENU] encounter` ——正是这个现象。
            OnSquireConversationLeave();
            InformationManager.DisplayMessage(new InformationMessage(ok
                ? string.Format("{0} 的募兵任务已中止，队伍回去听他原来的差遣。", name)
                : string.Format("{0} 当前没有在跑的募兵任务。", name)));
        }

        /// <summary>【专属募兵队】汇报对话里点「接收部队」：关对话，并在**同一调用栈**里打开交接界面
        /// （左 = 募兵队、右 = 玩家主力）。
        /// ⚠️ 「关对话同栈开界面」在本项目有 4 处同构先例（上一行的 `OpenManageTroops` 就是）：
        ///    原生先设 `OutputToken` 再跑 consequence，`EndConversation()` 最后才走，
        ///    所以这里读 `Hero.OneToOneConversationHero`、以及收尾遭遇都还安全。
        /// ⚠️ 界面关闭后的**销毁 + 剩余兵记遣散不在这里做** —— 由 `SquireRecruitPartyService.TickJob`
        ///    的 `StateDelivering` 轮询统一收尾，保证「玩家接没接人」两条路都走同一套清理。</summary>
        private void DoRecruitDeliver()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            MeritDebug.Log("募兵", string.Format("[募兵] 玩家在汇报对话里点了「接收部队」（侍从 {0}）",
                h.Name != null ? h.Name.ToString() : h.StringId));
            OnSquireConversationLeave();
            if (!SquireRecruitPartyService.OpenDeliveryScreenFor(h, true))
                InformationManager.DisplayMessage(new InformationMessage("那支队伍已经不在了，没能打开交接界面。"));
        }

        private void OpenManageEquipment()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            // 左=侍从角色装备，右=玩家背包：rightParty传玩家主力，leftParty传侍从部队，character为侍从本人
            // ⭐ ：转调共享出口（含城内限制与"有没有独立部队"的共享守卫）
            if (h != null) SquireCommandService.OpenNative(h, SquireCommandService.Equipment);
        }

        private void DoToggleFollow()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            // 面板 Follow 明确设置跟随；对话保留跟随/自由行动切换，使用共享守卫与模式出口。
            bool wasFollowing = SquireFollowBehavior.IsFollowing(h);
            string blocked = SquireCommandService.GetBlockedReason(h, SquireCommandService.Follow);
            if (!string.IsNullOrEmpty(blocked))
            {
                InformationManager.DisplayMessage(new InformationMessage(blocked));
                return;
            }
            bool following;
            if (wasFollowing) { SquirePartyBrain.SetMode(h, SquirePartyMode.Idle); following = true; }
            else following = SquireCommandService.Execute(h, SquireCommandService.Follow);
            bool nowFollowing = SquireFollowBehavior.IsFollowing(h);
            InformationManager.DisplayMessage(new InformationMessage(nowFollowing
                ? string.Format("{0} 已率部跟上您的队伍。", h.Name)
                : string.Format("{0} 已改为自由行动，将前往附近城镇周边待命。", h.Name)));
            GameTexts.SetVariable("PLAYER_TITLE", GetSquireTitle(h));
            // 记录一行：既证明"走了共享出口"，也把切换结果留在日志里（失败路径绝不静默）
            MeritDebug.Log("侍从AI", string.Format("对话切换跟随：{0}｜共享出口返回={1}｜当前是否跟随={2}",
                h.Name != null ? h.Name.ToString() : h.StringId, following, nowFollowing));
        }

        // ── 战团对话条件与操作 ──

        private bool ConditionNotInWarband()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsSquireConversation() && h != null && WarbandManager.GetWarbandByHero(h) == null;
        }

        private bool ConditionInAnyWarband()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsSquireConversation() && h != null && WarbandManager.GetWarbandByHero(h) != null;
        }

        private bool ConditionIsWarbandLeader()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsSquireConversation() && h != null && WarbandManager.IsLeader(h);
        }

        private bool ConditionIsWarbandMember()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsSquireConversation() && h != null && WarbandManager.IsMember(h);
        }

        private bool ConditionCanJoinExistingWarband()
        {
            if (!ConditionNotInWarband()) return false;
            return WarbandManager.Warbands.Any(w => w != null && !string.IsNullOrEmpty(w.LeaderHeroId)
                && (w.MemberHeroIds == null || w.MemberHeroIds.Count < WarbandManager.GetCapacity(w)));
        }

        private void DoWarbandCreateAsLeader()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            string defName = h.Name + "战团";
            SquireTitleInputManager.Open(defName, inputName =>
            {
                string err;
                var wb = WarbandManager.CreateWarband(inputName, h, out err);
                InformationManager.DisplayMessage(new InformationMessage(wb != null
                    ? string.Format("已建立战团「{0}」，由 {1} 担任队长（下属容量 {2} 名）。", wb.Name, h.Name, WarbandManager.GetCapacity(wb))
                    : err));
            }, null);
        }

        private void DoWarbandJoinExisting()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            var opts = new List<InquiryElement>();
            foreach (var wb in WarbandManager.Warbands)
            {
                if (wb == null || string.IsNullOrEmpty(wb.LeaderHeroId)) continue;
                int cap = WarbandManager.GetCapacity(wb);
                int cnt = wb.MemberHeroIds != null ? wb.MemberHeroIds.Count : 0;
                if (cnt >= cap) continue;
                Hero lh = MeritDataManager.FindBoundHero(wb.LeaderHeroId);
                opts.Add(new InquiryElement(wb.WarbandId,
                    string.Format("{0}（队长：{1}｜{2}/{3}）", wb.Name, lh != null ? lh.Name.ToString() : "?", cnt, cap), null));
            }
            if (opts.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("当前没有可加入的未满编战团。")); return; }
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                "编入战团", string.Format("选择让 {0} 加入哪支战团：", h.Name),
                opts, true, 1, 1, "编入", "取消",
                sel =>
                {
                    if (sel == null || sel.Count == 0) return;
                    var wb = WarbandManager.FindById(sel[0].Identifier as string);
                    string err;
                    InformationManager.DisplayMessage(new InformationMessage(WarbandManager.AddMember(wb, h, out err)
                        ? string.Format("{0} 已编入战团「{1}」。", h.Name, wb?.Name)
                        : err));
                }, null));
        }

        private void DoWarbandPromoteToLeader()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            var wb = WarbandManager.GetWarbandByHero(h);
            string err;
            InformationManager.DisplayMessage(new InformationMessage(WarbandManager.SetLeader(wb, h, out err)
                ? string.Format("{0} 已就任战团「{1}」新队长（容量 {2} 名）。", h.Name, wb?.Name, WarbandManager.GetCapacity(wb))
                : err));
        }

        private void DoWarbandManageMembers()
        {
            Hero h = Hero.OneToOneConversationHero;
            var wb = h != null ? WarbandManager.GetWarbandByHero(h) : null;
            if (wb == null) return;
            var opts = new List<InquiryElement>();
            foreach (var si in SquireManager.Squires)
            {
                Hero cand = si?.GetHero();
                if (cand == null || !cand.IsAlive || !SquireManager.IsSquire(cand) || cand == h) continue;
                var cur = WarbandManager.GetWarbandByHero(cand);
                if (cur == null)
                    opts.Add(new InquiryElement("add:" + cand.StringId, "[编入] " + cand.Name + " · " + SquireRank.GetRankName(cand), null));
                else if (cur == wb)
                    opts.Add(new InquiryElement("rem:" + cand.StringId, "[移出] " + cand.Name + " · " + SquireRank.GetRankName(cand), null));
            }
            if (opts.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("没有可调配的侍从。")); return; }
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                wb.Name + " · 成员调整", "选择要编入或移出的侍从：", opts, true, 1, 1, "执行", "取消",
                sel =>
                {
                    if (sel == null || sel.Count == 0) return;
                    string tag = sel[0].Identifier as string;
                    if (string.IsNullOrEmpty(tag)) return;
                    bool isAdd = tag.StartsWith("add:");
                    string tid = tag.Substring(4);
                    Hero target = MeritDataManager.FindBoundHero(tid);
                    string err;
                    bool ok = isAdd ? WarbandManager.AddMember(wb, target, out err) : WarbandManager.RemoveMember(target, out err);
                    InformationManager.DisplayMessage(new InformationMessage(ok
                        ? string.Format("已{0}：{1}。", isAdd ? "编入" : "移出", target?.Name)
                        : err));
                }, null));
        }

        private void DoWarbandRename()
        {
            Hero h = Hero.OneToOneConversationHero;
            var wb = h != null ? WarbandManager.GetWarbandByHero(h) : null;
            if (wb == null) return;
            SquireTitleInputManager.Open(wb.Name, newName =>
            {
                string err;
                InformationManager.DisplayMessage(new InformationMessage(WarbandManager.RenameWarband(wb, newName, out err)
                    ? string.Format("战团已更名为「{0}」。", wb.Name) : err));
            }, null);
        }

        private void DoWarbandShowStats()
        {
            Hero h = Hero.OneToOneConversationHero;
            var wb = h != null ? WarbandManager.GetWarbandByHero(h) : null;
            if (wb == null) return;
            int healthy, wounded, limit, active;
            WarbandManager.GetStrengthSummary(wb, out healthy, out wounded, out limit, out active);
            string recText = (wb.BattleRecords != null && wb.BattleRecords.Count > 0)
                ? string.Join("\n", wb.BattleRecords.Take(10).Select(r => "· " + r.ToDisplayText()))
                : "暂无参战记录。";
            string body = string.Format("战团：{0}\n容量：{1}/{2} 名\n总兵力：健康 {3} / 伤兵 {4} / 上限 {5}（{6} 支带队）\n累计战绩：{7} 战 {8} 胜｜杀敌 {9}｜战损 {10}\n\n近期战绩：\n{11}",
                wb.Name, wb.MemberHeroIds.Count, WarbandManager.GetCapacity(wb),
                healthy, wounded, limit, active, wb.TotalBattles, wb.TotalWins, wb.TotalKills, wb.TotalLosses, recText);
            InformationManager.ShowInquiry(new InquiryData(wb.Name + " · 战团详情", body, true, false, "确定", "", null, null), false);
        }

        private bool IsIndependentNonWarbandMember()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsIndependentLeader() && (h == null || !WarbandManager.IsMember(h));
        }

        private bool IsLeaderAndNotFollowingNonMember()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsLeaderAndNotFollowing() && (h == null || !WarbandManager.IsMember(h));
        }

        private bool IsLeaderAndFollowingNonMember()
        {
            Hero h = Hero.OneToOneConversationHero;
            return IsLeaderAndFollowing() && (h == null || !WarbandManager.IsMember(h));
        }

        private void DoWarbandStepDown()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            var wb = WarbandManager.GetWarbandByHero(h);
            string err;
            InformationManager.DisplayMessage(new InformationMessage(WarbandManager.RemoveMemberFromWarband(wb, h, out err)
                ? string.Format("{0} 已卸任战团「{1}」队长（战团番号保留）。", h.Name, wb?.Name) : err));
        }

        private void DoWarbandLeave()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            string err;
            InformationManager.DisplayMessage(new InformationMessage(WarbandManager.RemoveMember(h, out err)
                ? string.Format("{0} 已退出战团。", h.Name) : err));
        }

        private void DoWarbandDisband()
        {
            Hero h = Hero.OneToOneConversationHero;
            var wb = h != null ? WarbandManager.GetWarbandByHero(h) : null;
            if (wb == null) return;
            string err;
            InformationManager.DisplayMessage(new InformationMessage(WarbandManager.DeleteWarband(wb, out err)
                ? string.Format("已解散战团「{0}」。", wb.Name) : err));
        }

        private void DoToggleAutoRecruit()
        {
            Hero h = Hero.OneToOneConversationHero;
            if (h == null) return;
            // ⭐ ：切换逻辑原样搬进 `SquireCommandService.AutoRecruit`（那里同时处理
            //   `PLAYER_TITLE` 变量），本方法只转调 —— **不再持有第二份实现**。
            SquireCommandService.Execute(h, SquireCommandService.AutoRecruit);
        }

        /// <summary>烧村：关闭对话后在大地图弹敌方城镇/城堡选择列表</summary>
        private void DoOrderRaid()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            if (h != null) SquireOrderPicker.OpenRaidPicker(h);
        }

        /// <summary>袭扰：关闭对话后在大地图弹敌方城镇/城堡选择列表</summary>
        private void DoOrderHarass()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            if (h != null) SquireOrderPicker.OpenHarassPicker(h);
        }

        /// <summary>斩首：关闭对话后在大地图弹交战国领主选择列表</summary>
        private void DoOrderAssassinate()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            if (h != null) SquireOrderPicker.OpenAssassinatePicker(h);
        }

        private void DoOrderPatrol()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            if (h != null) SquireOrderPicker.OpenPatrolPicker(h);
        }

        private void DoOrderGarrison()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            if (h != null) SquireOrderPicker.OpenGarrisonPicker(h);
        }

        /// <summary>自动募兵兵种比例：关闭对话后弹【全局层】设置面板。
        /// 面板挂在 ScreenManager 上、不属于任何 Screen，所以**不需要**像「退对话再弹 Screen 层」
        /// 那样延后到下一次 Tick（这正是当初选全局层的收益，详见方案文档 G-3）。
        /// 条件与 DoOrderXxx 同源：只有带队侍从（有独立部队）才出现这条。</summary>
        private void DoOrderRecruitPref()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            MeritScreenHelper.CancelSuppressNextOverlay();   // 要主动开界面 ⇒ 先撤掉「拦界面恢复」标记
            // ⭐ ：转调共享出口（含"该侍从是否可下指令"的统一守卫），**不再持有第二份判据**
            if (h != null) SquireCommandService.Execute(h, SquireCommandService.RecruitPrefs);
        }

        /// <summary>专属募兵队：关闭对话后弹【原生】兵种多选弹窗 → 填数量 → 建无队长募兵队。
        /// 与 `DoOrderRaid` 那批**完全同构**（先干净退对话再弹原生弹窗；原生弹窗自己处理 Screen 时机，
        /// 所以不需要像自建面板那样延后到下一次 Tick）。条件与 `DoOrderRecruitPref` 同源：只有带队侍从才出现。</summary>
        private void DoOrderRecruitParty()
        {
            Hero h = Hero.OneToOneConversationHero;
            OnSquireConversationLeave();
            // ⭐ ：转调共享出口（内部 = `SquireRecruitPartyService.OpenTroopPicker`，
            //   自带"已有募兵任务就提示并退出"的守卫）
            if (h != null) SquireCommandService.Execute(h, SquireCommandService.Recruit);
        }

        /// <summary>打开「募兵指令」子菜单：只打一行日志，便于分辨「没触发」与「没生效」</summary>
        private void DoOpenRecruitOrders()
        {
            Hero h = Hero.OneToOneConversationHero;
            string heroName = (h != null) ? h.Name.ToString() : "?";
            MeritDebug.Log("募兵", string.Format("[募兵] 打开募兵指令：{0}", heroName));
        }

        private void OpenTitleInput()
        {
            Hero h = Hero.OneToOneConversationHero;
            string current = GetSquireTitle(h);
            SquireTitleInputManager.Open(current, (text) =>
            {
                SquireInfo info = SquireManager.GetSquireByHero(Hero.OneToOneConversationHero ?? h);
                if (info != null)
                {
                    info.PlayerTitle = text;
                }
                GameTexts.SetVariable("PLAYER_TITLE", text);
            }, null);
        }

        private void OnConversationEnded(IEnumerable<CharacterObject> characters)
        {
            try
            {
                Hero h = characters?.Select(c => c?.HeroObject).FirstOrDefault(x => x != null && SquireManager.IsSquire(x));
                if (h == null) return;
                MobileParty main = MobileParty.MainParty;
                if (main != null && main.CurrentSettlement == null && PlayerEncounter.Current != null && PlayerEncounter.Battle == null)
                {
                    SquireReportOpener.ConsumeSelfOpenedEncounter();
                    PlayerEncounter.Finish();
                }
                if (main?.TargetParty?.LeaderHero == h) main.SetMoveModeHold();
                // 事件仅补遭遇与追击锁，不能再关刚由选项打开的建队/装备界面。
                MeritModSubModule.LogInfo("[对话退出] 侍从对话已结束：遭遇与追击锁收尾已执行");
            }
            catch (Exception ex) { MeritModSubModule.LogError("侍从对话结束收尾异常", ex); }
        }

        private void OnSquireConversationLeave()
        {
            Hero talkHero = Hero.OneToOneConversationHero;
            // 侍从对话用RestartPlayerEncounter建立了遭遇，退出时标记已会面并Finish清理。
            if (PlayerEncounter.Current != null)
            {
                // ⚠️⚠️ 判据是"是否在定居点内"，不是"遭遇是不是我们建的"（走过一次弯路，见内部经验记录 6.1.1）：
                //  · 大地图（含我们自建的主动汇报遭遇、以及原生的 encounter_meeting 会面遭遇）：
                //    必须 Finish() 收尾。否则 PlayerEncounter 残留 → 原生
                //    game_menu_encounter_meeting_on_init 会因为 MeetingDone 而
                //    GameMenu.SwitchToMenu("encounter")，把会面菜单切成【敌对遭遇菜单】，
                //    玩家就能对自家侍从选"攻击"（实测会发生真实战斗）。
                //  · 定居点内：走的是 PlayerEncounter.LocationEncounter 场景对话路径，Finish() 末尾会把
                //    Campaign.Current.LocationEncounter 清成 null，而原生十几处直接访问它且不判空
                //    → 退出场景时 0xC0000005（已实测）。这里一律不碰，收尾交原生。
                // 顺带消费掉自建遭遇标记，避免残留到下一次对话。
                SquireReportOpener.ConsumeSelfOpenedEncounter();
                var curSettlement = MobileParty.MainParty != null ? MobileParty.MainParty.CurrentSettlement : null;
                if (curSettlement == null)
                {
                    try { PlayerEncounter.Finish(); }
                    catch (Exception ex) { MeritModSubModule.LogError("OnSquireConversationLeave Finish异常", ex); }
                }
                else
                {
                    MeritDebug.Log("对话退出", "定居点内对话：不碰 PlayerEncounter（保护 LocationEncounter，收尾交原生）");
                }
            }
            // 关键：玩家点击侍从对话时，原生已把玩家主力设为 EngageParty 锁定该侍从(DefaultBehavior/TargetParty)。
            // 若不解除，时间流逝玩家部队会继续追这个锁定目标，立刻又触发遭遇重开对话。
            // 仅当玩家锁定目标确实是本次对话的侍从时才解除，避免误清玩家其他合法移动指令。
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main != null && talkHero != null && SquireManager.IsSquire(talkHero))
                {
                    MobileParty locked = main.TargetParty;
                    if (locked != null && locked.LeaderHero == talkHero)
                        main.SetMoveModeHold();
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnSquireConversationLeave 解除锁定异常", ex); }

            // ⭐⭐  深夜（维护者实测「面板还是得手动关闭」）：
            //   **对话一结束就关掉盖在大地图上的界面** —— 原生会在对话结束时把"**发起这次对话的那个界面**"
            //   （部队界面 / 家族界面）**恢复出来**（日志实证：`Conversation End` 紧跟
            //   `NavalGauntletClanScreen::HandleActivate`），而婚配 / 分封自己的收尾还要**等过场**，
            //   实测中间隔了 **5.2 秒**（`已排入下一帧执行` → `面板完成`）⇒ 那 5 秒玩家只能自己关。
            //   ⚠️ 侍从侧**没有**订阅 `CampaignEvents.ConversationEnded`（本项目既有情况：只在每条
            //      `close_window` 选项的 consequence 里手动收尾）⇒ 只能补在这个统一收尾点上。
            //   ⚠️ `CloseMapOverlays()` 自带安全闸（遭遇中 / 定居点内一律不动），幂等，失败只记日志。
            // ⭐⭐  深夜（维护者报「两个界面一个都没解决」+ 给出正解思路）：
            //   **先打「开启渠道封锁窗」，再关界面** —— 界面（`ClanState`/`PartyState`）一直躺在
            //   GameState 栈里，对话只是盖在它上面的 `MissionState`；对话一结束引擎 Pop 掉 `MissionState`
            //   ⇒ **栈顶又轮回到那个界面** ⇒ 靠"事后关"永远慢一拍（实测只差 67ms）。
            //   打窗之后，界面**被激活的那一帧**会被 `MeritGameStateActivatePatch` 当场弹掉（玩家看不到）。
            MeritScreenHelper.MarkOurConversationEnded();

            MeritScreenHelper.CloseMapOverlays();
        }
    }
}
