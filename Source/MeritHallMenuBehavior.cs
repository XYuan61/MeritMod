using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院菜单行为（现行方案 = B：荣军院走**原生村庄菜单**）。
    ///
    /// 【为什么不自己开菜单】原生 PlayerTownVisitCampaignBehavior.cs:153-162 在 "village" 菜单里
    /// 注册了「招募志愿兵 / 买产品 / 在领地上走走 / 在此等待 / 离开」等一整套 —— 自建菜单会把这些
    /// 全部丢掉（与"招募、补给必须保留"冲突），还要自己处理 MenuOverlayType（配图）与
    /// 「离开定居点」（必须 LeaveSettlement + Finish，见文件末尾）。故只**追加**选项 + **改写文案**。
    ///
    /// 【本类的三件事】
    ///   ① 追加荣军院专属选项：改造为荣军院 / 取用荣军院物资 / 撤销荣军院 / 搬迁荣军院（两段式）；
    ///   ② 在菜单初始化后把文案改成荣军院措辞（监听 CampaignEvents.AfterGameMenuInitializedEvent）；
    ///   ③ 改造 / 撤销成功后菜单立即刷新（MeritHallManager 内已调 MenuContext.Refresh）。
    /// </summary>
    public class MeritHallMenuBehavior : CampaignBehaviorBase
    {
        private const string MenuId = "village";

        /// <summary>荣军院酒馆的菜单 id。
        /// ⚠️ 为什么是「子菜单」而不是「进酒馆场景」：村庄的 LocationComplex 里只有一个 location
        /// （`Modules\SandBox\ModuleData\location_complex_templates.xml` 的 `village_complex`
        /// 只定义了 `village_center`，`Passages` 为空），**没有 tavern location**；
        /// 要真加一个必须改 location_complex_templates.xml + settlements.xml，
        /// 会与所有地图/定居点 mod 冲突 ⇒ 酒馆做成村庄菜单的子菜单，与村庄一体。</summary>
        private const string TavernMenuId = "merit_hall_tavern";

        /// <summary>英灵殿的菜单 id（同样是村庄菜单的**子菜单**，理由与酒馆一致）。</summary>
        private const string ValhallaMenuId = "merit_hall_valhalla";

        /// <summary>原生 village 菜单的标题文本（还原用；见 PlayerTownVisitCampaignBehavior.cs:153）</summary>
        private const string NativeVillageMenuText = "{=!}{SETTLEMENT_INFO}";

        /// <summary>荣军院菜单标题。⚠️ 不要以 "{=" 开头 —— TextObject.GetLocalizedText 会把
        /// "{=xxx}" 当本地化 ID 去查表，纯文本才会原样显示（已反编译核实）。</summary>
        private const string HallMenuText =
            "你来到了「{MERIT_HALL_NAME}」。这里安顿着为你的家族效力的老兵。{MERIT_HALL_PROSPERITY}";

        /// <summary>原生村庄选项 → 荣军院措辞。只改文案，**功能一律不动**。</summary>
        private static readonly Dictionary<string, string> HallOptionTexts = new Dictionary<string, string>
        {
            { "recruit_volunteers", "征募新兵" },
            // 「买产品」(trade) 不在这里改文案 —— 荣军院菜单里它被整项隐掉，改走「取用荣军院物资」
            { "village_center", "巡视荣军院" },
            { "village_wait", "在此休整" },
        };

        /// <summary>原生选项文案缓存：GameMenu 实例是**全局共享**的，改了 Text.Value 是永久改动，
        /// 所以必须记下原始值，进普通村庄时还原（否则所有村子都显示荣军院措辞）。</summary>
        private static readonly Dictionary<string, string> NativeOptionTexts = new Dictionary<string, string>();

        /// <summary>原生选项的**原条件委托**缓存（同上，进非荣军院时必须还原）</summary>
        private static readonly Dictionary<string, GameMenuOption.OnConditionDelegate> NativeOptionConditions =
            new Dictionary<string, GameMenuOption.OnConditionDelegate>();

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            // 【清场】菜单**预初始化**（原生 init 之前）—— 每次进村庄菜单都先把标题还原成原生占位符。
            // ⚠️ 为什么必须在这里也做一次（ 修「进别的村庄也显示荣军院文案」）：
            //    `GameMenu` 实例与它 `GetText()` 返回的 `_defaultText` 都是**全局共享**的，
            //    我们写进去的荣军院文案是**永久改动**，全靠 AfterInit 还原；只要那一步有一次没跑到
            //    （触发时机/时序差异），上一个荣军院的文案就会留在下一个普通村庄上。
            //    放到原生 init **之前**清场 ⇒ 随后原生自己设 `SETTLEMENT_INFO`，顺序天然正确。
            CampaignEvents.BeforeGameMenuOpenedEvent.AddNonSerializedListener(this, OnBeforeGameMenuOpened);
            // 菜单初始化完成、界面激活之前触发 —— 在这里改文案，界面一定读得到
            CampaignEvents.AfterGameMenuInitializedEvent.AddNonSerializedListener(this, OnAfterGameMenuInitialized);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                // ⭐【荣军院功能总开关】关闭时荣军院相关入口一个都不注册
                // （⚠️ 「分封给骑士」**不受它管辖** —— 那属于附庸家族系统、显示条件是"非荣军院"）
                bool hallSystemOn = MeritModSettings.HallSystemOn;

                // ① 改造为荣军院（只在「还不是荣军院」时出现）
                if (hallSystemOn)
                {
                    starter.AddGameMenuOption(MenuId, "merit_hall_convert", "改造为荣军院",
                        MeritHallConvertCondition, MeritHallConvertConsequence);
                }

                // ①-2 分封给骑士：**维护者要求放在「改造为荣军院」正下方**。
                //   ⚠️ 菜单项顺序 = **注册顺序**（`AddGameMenuOption` 是往同一个 `GameMenu` 列表追加）
                //      ⇒ 必须在这里注册、且紧跟 convert。**不能挪去 `VassalVillageMenuBehavior`** ——
                //      那个 behavior 注册得更早（`MeritModSubModule` 里 238 行 vs 这里 241 行），
                //      挪过去它会排到村庄菜单最上面，就**不在**「改造为荣军院」下方了。
                //   ⚠️ 也**不受荣军院总开关管辖**：附庸系统有自己的 `MeritModSettings.VassalSystemOn`，
                //      两者独立 ⇒ 荣军院开关关掉时这一项仍要照常出现。
                starter.AddGameMenuOption(MenuId, "merit_village_enfeoff", "分封给骑士",
                    MeritVillageEnfeoffCondition, MeritVillageEnfeoffConsequence);

                if (!hallSystemOn)
                {
                    MeritDebug.Log("荣军院", "[荣军院] 功能总开关已关闭，未注册荣军院菜单入口"
                        + "（「分封给骑士」不受它管辖，照常注册）");
                    return;
                }

                // ② 打开荣军院贮藏处（只在「是荣军院」时出现）
                //    数据源 = **Settlement.Stash** —— 荣军院**自己的**库房。
                //    ⚠️ 原生村庄从不用 Stash（只有城镇/城堡的「仓库」在用），所以这个库房天然属于荣军院；
                //       荣军院生产出的物资会进这里（模块 B）。
                //    ⚠️  修正：旧版这里拿的是 `Settlement.ItemRoster`（村民自己的库房）
                //       并免费直接拿 —— 等于掏村民钱包，已作废；村民产出归村民，走下面的「查看村庄物资」。
                starter.AddGameMenuOption(MenuId, "merit_hall_take", "打开荣军院贮藏处",
                    MeritHallTakeCondition, MeritHallTakeConsequence);

                // ②-2 查看村庄物资（村民的库房，**存取型**而非交易型）
                //      对应原生 village 菜单的 `trade`（中文显示「购买给养」，花钱买）；
                //      原生那一项被隐掉，改由本项以存取界面呈现 —— 不花钱，能看到并取用村民产出。
                starter.AddGameMenuOption(MenuId, "merit_hall_village_goods", "查看村庄物资",
                    MeritHallVillageGoodsCondition, MeritHallVillageGoodsConsequence);

                // ②-3 荣军院驻军（模块 H）
                //      往荣军院所在村庄挂一支**原生驻军**，用原生「管理驻军」界面存取兵。
                //      ⚠️ 原生`GarrisonPartyComponent` 只服务城镇（`OnInitialize` 硬写 `Settlement.Town`），
                //         村庄会 NRE ⇒ 由 `MeritGarrisonPatch` 惰性挂补丁拦掉那一行；
                //         村庄驻军的部队上限走 `CalculateGarrisonPartySizeLimit`（村庄=基础 200 + 领导加成）。
                //      ⚠️ 驻军会被算进 `Village.GetDefenderParties` ⇒ 村庄被劫掠时**会真的参战**。
                starter.AddGameMenuOption(MenuId, "merit_hall_garrison", "管理荣军院驻军",
                    MeritHallGarrisonCondition, MeritHallGarrisonConsequence);

                // ②-4 荣军院护民队（，维护者要求放在驻军**下面**；原名「巡逻队」，同日改名）
                //      与驻军同款的第二支自定义部队，专门用来「村民队伍出村时把兵拨过去护航，回村收回」。
                //      ⚠️ 与驻军的区分靠 `MeritHallEscortService` 的双标记（名称 + baseSpeed），
                //         `IsHallGarrison` 已排除护民队 ⇒ 粮草/军饷/拆队/场景巡逻都不会串味。
                //      ⚠️ 护民队**不吃粮也不发饷**（详见 MeritHallEscortService 类注释）。
                starter.AddGameMenuOption(MenuId, "merit_hall_escort", "管理护民队",
                    MeritHallEscortCondition, MeritHallEscortConsequence);

                // ③ 扩建荣军院（模块 D：升级体系）
                //    口径：1→2 级 20 天·5w，2→3 级 30 天·20w；栏位 5 → 10 → 15。
                //    未满级时**始终显示**（不置灰），悬停给出"还差多少天/多少钱"；点不动时屏幕提示原因。
                starter.AddGameMenuOption(MenuId, "merit_hall_upgrade", "扩建荣军院",
                    MeritHallUpgradeCondition, MeritHallUpgradeConsequence);

                // ③-2 驻留角色管理（模块 C ·  由「头人管理」升级为**总入口**）
                //     【维护者原话】「把头人管理改为驻留角色管理，现有的头人管理为 2 级面板内容，
                //       同级加一个驻留管理。可以放入不占头人栏位的侍从。可以参与酒馆相关」
                //     ⚠️ 菜单条目的**内部 id 仍是 `merit_hall_headman`** —— 它是注册用的稳定 id，
                //       不是玩家可见文字；**不改**（改它只会增加"注册不上"的风险，收益为零）。
                //     点进去 → 第 0 层「驻留角色管理」→ 同级两个二级面板：
                //        头人管理（原三件事一字未改，只是下沉一级）/ 驻留管理（岗位人员：派岗位·改派·召回）。
                starter.AddGameMenuOption(MenuId, "merit_hall_headman", "驻留角色管理",
                    MeritHallHeadmanCondition, MeritHallHeadmanConsequence);

                // ④ 荣军院调整（**子菜单**）：改名 / 撤销 / 搬迁 ——  维护者要求归拢成一项，
                //    免得村庄菜单被一堆荣军院选项撑爆。实现在独立文件 `MeritHallAdjustMenuBehavior.cs`。
                starter.AddGameMenuOption(MenuId, "merit_hall_adjust_enter", "荣军院调整",
                    args =>
                    {
                        args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
                        Settlement ss = Settlement.CurrentSettlement;
                        return IsCurrentHall(ss) || MeritHallManager.GetPendingMoveSource() != null;
                    },
                    args => { GameMenu.SwitchToMenu(MeritHallAdjustMenuBehavior.MenuId); });

                // ④-1 迁入荣军院（搬迁的**第二段**）
                //   ⚠️ 这一项**必须留在村庄菜单**，不能收进「荣军院调整」子菜单 —— 它的使用场景是
                //     「在源荣军院点「搬迁荣军院」记下源 → 走到**目标村庄** → 在那里点这一项完成搬迁」，
                //     而目标村庄此刻**还不是荣军院**，`merit_hall_adjust` 子菜单的入口条件
                //     （`IsCurrentHall || 有待搬迁源`）在那里两条都不成立 ⇒ 玩家根本进不去子菜单，
                //     搬迁的第二段会彻底断掉。
                //   条件自带过滤（搬迁中 + 玩家自己的村庄 + 不是源 + 不是荣军院），所以平时它
                //   **根本不出现在菜单里**，不会占版面。文本会显示成「迁入荣军院（自「XXX」）」
                //   （见 ApplyOwnOptionTexts），让玩家一眼看出搬的是哪一座。
                starter.AddGameMenuOption(MenuId, "merit_hall_move_here", "迁入荣军院",
                    MeritHallMoveHereCondition, MeritHallMoveHereConsequence);

                // ④b 英灵殿（只在「是荣军院」时出现）—— 与酒馆并列的村庄菜单**子菜单**
                starter.AddGameMenuOption(MenuId, "merit_hall_valhalla_enter", "走进英灵殿",
                    MeritHallValhallaEnterCondition, MeritHallValhallaEnterConsequence);

                // 英灵殿菜单本体：MenuOverlayType 与村庄菜单保持一致，避免配图错误 / 红色 temp 占位
                starter.AddGameMenu(ValhallaMenuId, "英灵殿", null, GameMenu.MenuOverlayType.SettlementWithBoth);

                // 【阶段 2】走进英灵殿**场景**：借当前文化对应的主楼（lordshall）场景（ValhallaSceneService）。
                // ⚠️ 出口同样用原生「离开」键 —— 与酒馆/村庄中心一致。
                starter.AddGameMenuOption(ValhallaMenuId, "merit_hall_valhalla_scene", "进入英灵殿",
                    args => true, MeritHallValhallaSceneConsequence);

                // 【阶段 3】安放 / 取出英灵
                //   安放 = 把侍从当前状态**复制**成快照录入名录（⚠️ 不消耗侍从，原侍从照常留在队里）
                //   取出 = 用快照**新建**一位英雄与档案（不夺舍、不替换任何现有 NPC）
                starter.AddGameMenuOption(ValhallaMenuId, "merit_hall_valhalla_deposit", "安放英灵（录入）",
                    args => true, MeritHallValhallaDepositConsequence);

                starter.AddGameMenuOption(ValhallaMenuId, "merit_hall_valhalla_retrieve", "取出英灵（召唤）",
                    args => true, MeritHallValhallaRetrieveConsequence);

                starter.AddGameMenuOption(ValhallaMenuId, "merit_hall_valhalla_remove", "遣散英灵（从名录删除）",
                    args => true, MeritHallValhallaRemoveConsequence);

                starter.AddGameMenuOption(ValhallaMenuId, "merit_hall_valhalla_back", "返回村庄",
                    args => true, args => { GameMenu.SwitchToMenu(MenuId); });

                // ⑤ 荣军院酒馆（只在「是荣军院」时出现）—— 村庄菜单的**子菜单**，不是独立场景。
                //    原因见类顶部 TavernMenuId 的注释（村庄 LocationComplex 里只有 village_center）。
                starter.AddGameMenuOption(MenuId, "merit_hall_tavern_enter", "荣军院酒馆",
                    MeritHallTavernEnterCondition, MeritHallTavernEnterConsequence);

                // 酒馆菜单本体：MenuOverlayType 与村庄菜单保持一致，避免配图错误 / 红色 temp 占位
                starter.AddGameMenu(TavernMenuId, "荣军院酒馆", null, GameMenu.MenuOverlayType.SettlementWithBoth);

                // 【第二步】走进酒馆**场景**：借当前文化对应的城镇酒馆场景（MeritHallTavernService）。
                // ⚠️ 出口用原生「离开」键 —— 村庄中心场景本身也没有 passage，原生村庄就是这么出场景的。
                starter.AddGameMenuOption(TavernMenuId, "merit_hall_tavern_enter_scene", "走进酒馆",
                    args => true, MeritHallTavernEnterSceneConsequence);

                // 【第三步】荣军院面板（汇总）：Layer 叠加显示，不切换场景（用全限定名避免额外 using）
                starter.AddGameMenuOption(TavernMenuId, "merit_hall_panel", "查看荣军院人手",
                    args => true, args => { MeritMod.UI.TavernPanelManager.Open(TaleWorlds.CampaignSystem.Settlements.Settlement.CurrentSettlement); });

                // 【第四步】招募侍女（ 维护者要求）：建一位**强制女性**的正式侍从，
                //    模板 = 本院村庄文化的基础平民兵，熟练度 = 下三路九项共 600（三档 50/30/20），
                //    招完自动驻留本院并把岗位指派成「侍女」（酒馆场景里会站在 sp_tavern_wench）。
                //    ⚠️ 每座荣军院**永久只能一位** ⇒ 招过之后选项**灰显 + tooltip 写明原因**（不是移除，让玩家看得见为什么点不了）。
                starter.AddGameMenuOption(TavernMenuId, "merit_hall_maid_recruit", "招募侍女",
                    MeritHallMaidRecruitCondition, MeritHallMaidRecruitConsequence);

                // 「返回村庄」不是"离开定居点"，所以用 SwitchToMenu 切回村庄菜单本身
                // （⚠️ 千万别用 ExitToLast 去"离开村庄"——那是另一码事，见 LeaveSettlementLikeNative）
                starter.AddGameMenuOption(TavernMenuId, "merit_hall_tavern_back", "返回村庄",
                    args => true, args => { GameMenu.SwitchToMenu(MenuId); });

                // ⭐ 【注册清单自证】 补：村庄菜单是"点开才看得见"的 ⇒ **新加的项在日志里原本零证据**，
                //   于是"没注册上"与"注册了但该条 condition 没通过"在日志里**同形**（改成「头人管理 / 分封给骑士」
                //   那一轮就因此查不出到底挂上没）。这里把**本次实际注册了哪些项**一次列清 —— 验收先看这一行。
                //   ⚠️ "已注册" ≠ "会显示"：每项还要各自过 condition（如「改造为荣军院」只在非荣军院村显示）。
                MeritDebug.Log("荣军院", "[菜单注册] village 菜单项已注册：改造为荣军院 / 【分封给骑士】(2026-10-09 新增) / "
                    + "打开荣军院贮藏处 / 查看村庄物资 / 管理荣军院驻军 / 管理护民队 / 扩建荣军院 / "
                    + "【驻留角色管理】(2026-10-15 由「头人管理」升级为总入口) / 荣军院调整 / 迁入荣军院 / 走进英灵殿 / 荣军院酒馆"
                    + "｜子菜单：英灵殿 / 荣军院酒馆 / 荣军院调整");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMenuBehavior.OnSessionLaunched异常", ex);
            }
        }

        // ==================== 文案改造 ====================

        /// <summary>
        /// 【清场】菜单预初始化阶段（原生 init **之前**）：把村庄菜单标题无条件还原成原生占位符。
        /// ⚠️ 理由见 `RegisterEvents` 里的说明 —— `_defaultText` 全局共享、我们的改动是永久的，
        ///    只靠 AfterInit 还原不够稳；在原生 init 前清场后，原生自己设 `SETTLEMENT_INFO`，必然正确。
        /// </summary>
        private void OnBeforeGameMenuOpened(MenuCallbackArgs args)
        {
            try
            {
                if (args == null) return;
                var ctx = args.MenuContext;
                if (ctx == null) return;
                GameMenu menu = ctx.GameMenu;
                if (menu == null || menu.StringId != MenuId) return;

                // ⭐ 量具甲′：**先打"改之前"的样子** —— 这才是排查泄漏的关键：
                //   若这里就已经是荣军院措辞，说明泄漏发生在**上一个菜单**（在我们清场之前）。
                LogMenuTexts("预初始化·改前", menu, Settlement.CurrentSettlement, null);

                TextObject title = menu.GetText();
                if (title != null && title.Value != NativeVillageMenuText)
                {
                    title.Value = NativeVillageMenuText;
                    MeritDebug.Log("荣军院", "[菜单] 预初始化清场：村庄标题已还原为原生占位符");
                }
                LogMenuTexts("预初始化·改后", menu, Settlement.CurrentSettlement, null);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHall 菜单预初始化清场异常", ex);
            }
        }

        private void OnAfterGameMenuInitialized(MenuCallbackArgs args)
        {
            try
            {
                if (args == null) return;
                var ctx = args.MenuContext;
                if (ctx == null) return;
                GameMenu menu = ctx.GameMenu;
                if (menu == null || menu.StringId != MenuId) return;   // 只关心村庄菜单，其余零开销返回

                Settlement s = Settlement.CurrentSettlement;
                // ⭐【荣军院功能总开关】关闭时一律按「不是荣军院」处理
                //   ⇒ 标题/选项文案全还原成原生、原生选项门控照旧、村庄场景巡逻队清场
                bool isHall = MeritModSettings.HallSystemOn && IsCurrentHall(s);

                ApplyMenuTitle(menu, s, isHall);
                ApplyOptionTexts(menu, isHall);
                ApplyNativeOptionGating(menu, isHall);
                ApplyOwnOptionTexts(menu);

                // 【诊断·量具甲】排查「进普通村庄/骑士领村却显示荣军院文案」：
                // ⚠️ 旧版只打 `title.Value`（**模板原文**）⇒ 看不见变量解析后的真实文本（`SETTLEMENT_INFO` /
                //   `MERIT_HALL_NAME` 都是变量）⇒ 屏幕上出错、日志里"看着正常"。现在 Value 与**解析后文本**都打，
                //   并把每个选项（id=文案）一起打出来（荣军院改写走的正是共享 `TextObject.Value`）。
                LogMenuTexts("初始化后", menu, s, isHall);

                // 模块H-2：村庄场景巡逻队（1 位贵族头人 + 4 位优先高阶驻军，不足补民兵）。
                // ⚠️ 必须赶在玩家「进村」之前把角色放进 village_center 的 Location ——
                //   原生 `MissionAgentHandler.SpawnLocationCharacters` 读的就是它（同 MeritHallTavernService）。
                if (isHall) MeritHallPatrolService.Refresh(s);
                else MeritHallPatrolService.ClearAll();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHall 菜单文案改写异常", ex);
            }
        }

        /// <summary>改菜单顶部介绍文本。非荣军院时还原成原生占位符（原生 init 已重设 SETTLEMENT_INFO，故自动正确）</summary>
        private static void ApplyMenuTitle(GameMenu menu, Settlement s, bool isHall)
        {
            TextObject title = menu.GetText();
            if (title == null) return;

            if (!isHall)
            {
                if (title.Value != NativeVillageMenuText) title.Value = NativeVillageMenuText;
                return;
            }

            title.Value = HallMenuText;
            try { title.SetTextVariable("MERIT_HALL_NAME", s.Name); } catch { }
            try { title.SetTextVariable("MERIT_HALL_PROSPERITY", BuildProsperityText(s)); } catch { }
        }

        /// <summary>
        /// 【菜单文案体检 · 量具甲】—— 维护者报「骑士领村的菜单最上面变成了荣军院那句」。
        ///
        /// ⚠️ 旧诊断只打 `title.Value`（**模板原文**）⇒ **看不见变量解析后的真实文本**：
        ///   标题模板是 `{=!}{SETTLEMENT_INFO}`，而 `SETTLEMENT_INFO` / `MERIT_HALL_NAME` 都是**变量**
        ///   ⇒ 屏幕上出错、日志里却"看着正常"（这就是它一直没被这条诊断抓住的原因）。
        /// ⇒ 现在**两份都打**：`Value`（模板）+ `ToString()`（**变量解析后 = 玩家真正看到的那串**）。
        /// ⚠️ 同时把**每个选项**（`id=文案`）打出来 —— 荣军院那套改写走的是**共享 `TextObject.Value`**
        ///   （见 `HallOptionTexts` 三条），也必须能一眼看见泄漏。
        /// </summary>
        private static void LogMenuTexts(string phase, GameMenu menu, Settlement s, bool? isHall)
        {
            try
            {
                if (menu == null) return;

                TextObject tv = menu.GetText();
                string raw = "(null)";
                string shown = "(空)";
                try { if (tv != null) raw = tv.Value; } catch { }
                try { if (tv != null) shown = tv.ToString(); } catch (Exception ex) { shown = "(解析异常:" + ex.Message + ")"; }

                // ⚠️ ：菜单体检改走**永久级**（`LogInfo` ⇒ 同时进 rgl，不再只留在 `MeritMod.log` 调试级）。
                //    起因：真机崩溃那次，唯一能证明「菜单 init 在人不在村里时也跑起来了（`村庄=(null)`）」
                //    的就是这几行体检行，而它们原来只看 rgl 根本看不到 ⇒ 白瞎了最好的证据。
                MeritModSubModule.LogInfo(string.Format(
                    "[荣军院] [菜单体检:{0}] 村庄={1} isHall={2}｜顶层Value={3}｜顶层ToString={4}",
                    phase, s != null ? s.StringId : "(null)",
                    isHall.HasValue ? (isHall.Value ? "True" : "False") : "?",
                    Clip(raw, 60), Clip(shown, 60)));

                string opts = "";
                try
                {
                    foreach (GameMenuOption opt in menu.MenuOptions)
                    {
                        if (opt == null) continue;
                        string t = "";
                        try { t = opt.Text != null ? opt.Text.Value : ""; } catch { }
                        // ⭐ 甲′：把"是否可用"也打出来 —— 荣军院那几项是靠 condition 隐藏/置灰的，
                        //   只看文案分不清"该项本就不该出现"和"判据失效了没置灰"。
                        string en = "";
                        try { en = opt.IsEnabled ? "" : "✗禁用"; } catch { }
                        opts += opt.IdString + "=" + Clip(t, 16) + en + "｜";
                    }
                }
                catch { }
                MeritModSubModule.LogInfo("[荣军院] [菜单体检:" + phase + "] 选项：" + Clip(opts, 400));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("菜单文案体检异常", ex);
            }
        }

        /// <summary>截断（日志行别失控）</summary>
        private static string Clip(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        /// <summary>繁荣度文案：与原生 SetIntroductionText 同款调用（村庄版本）</summary>
        private static TextObject BuildProsperityText(Settlement s)
        {
            try
            {
                string variation = s.SettlementComponent.GetProsperityLevel().ToString();
                return GameTexts.FindText("str_village_long_prosperity", variation);
            }
            catch
            {
                return TextObject.GetEmpty();
            }
        }

        /// <summary>改选项文案（带原生值缓存，保证进普通村庄时能还原）</summary>
        private static void ApplyOptionTexts(GameMenu menu, bool isHall)
        {
            foreach (GameMenuOption opt in menu.MenuOptions)
            {
                if (opt == null || opt.Text == null) continue;
                string id = opt.IdString;
                if (id == null || !HallOptionTexts.ContainsKey(id)) continue;

                if (!NativeOptionTexts.ContainsKey(id)) NativeOptionTexts[id] = opt.Text.Value;

                string want = isHall ? HallOptionTexts[id] : NativeOptionTexts[id];
                if (!string.IsNullOrEmpty(want) && opt.Text.Value != want) opt.Text.Value = want;
            }
        }

        // ==================== 选项：改造 / 仓库 / 撤销 ====================

        private static bool IsCurrentHall(Settlement s)
        {
            try { return s != null && MeritHallManager.IsMeritHall(s); }
            catch { return false; }
        }

        /// <summary>条件：玩家家族的村庄、尚未改造、且未达数量上限 → 可点；已是荣军院则不显示本项</summary>
        private bool MeritHallConvertCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (IsCurrentHall(s)) return false;    // 已经是荣军院：这一项没有意义，直接隐藏

                string reason;
                bool ok = MeritHallManager.CanConvert(s, out reason);

                args.IsEnabled = ok;
                if (!ok && !string.IsNullOrEmpty(reason))
                {
                    try { args.Tooltip = new TextObject(reason); } catch { }
                }
                return true;   // 未改造时始终显示（置灰），让玩家知道此处可改造
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallConvertCondition异常", ex);
                return false;
            }
        }

        /// <summary>执行改造：先弹窗让玩家自由命名，确认后再改造</summary>
        // ══════════════════════ 分封给骑士（村庄菜单 ·  新增）══════════════════════

        /// <summary>
        /// 条件：当前村庄可以用来**分封给见习骑士** ⇒ 显示「分封给骑士」。
        /// ⚠️ 判据**一律转调** `VassalClanService.CanEnfeoffVillage`（唯一出口：它已覆盖
        ///   "是村庄 / 已有骑士领 / **已是荣军院** / 不在你的领地内"四条）—— 本处**不重写任何一条**，
        ///   否则同一个"可封性"就有了两处口径（本项目最容易踩的那类坑）。
        /// ⚠️ 本方法**不打日志**：condition 在每次打开村庄菜单时都会求值一次，写了会刷屏；
        ///   真正的"玩家点了"证据留在下面的 consequence 里。
        /// </summary>
        private bool MeritVillageEnfeoffCondition(MenuCallbackArgs args)
        {
            try
            {
                if (!MeritModSettings.VassalSystemOn) return false;      // 附庸系统自己的总开关
                Settlement s = Settlement.CurrentSettlement;
                if (s == null || !s.IsVillage) return false;

                string reason;
                if (!VassalClanService.CanEnfeoffVillage(s, out reason)) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritVillageEnfeoffCondition异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 分封给骑士：**村庄已经定了**（= 当前村）⇒ 只需选人。
        /// ⚠️ 与对话入口（先选人、再选村）方向相反，但**共用同一份实现**：
        ///   `VassalEnfeoffDialogBehavior.ShowSquirePickerFor` 内部照样走同一个二次确认与
        ///   `VassalClanService.TryEnfeoff`（唯一出口）⇒ 两条入口不会出现两套口径。
        /// </summary>
        private void MeritVillageEnfeoffConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return;

                MeritDebug.Log(VassalClanService.LogTag, string.Format(
                    "[附庸] 村庄菜单「分封给骑士」：村={0}", s.StringId));

                VassalEnfeoffDialogBehavior.ShowSquirePickerFor(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritVillageEnfeoffConsequence异常", ex);
            }
        }

        /// <summary>条件：是荣军院 → 显示「驻留角色管理」。
        /// ⚠️  **放宽**：原来还要求"已经有一位驻留头人"，而新面板要能**把第一个人招进来**
        ///   ⇒ 空院也必须能进（否则"第一次派驻"只能绕侍从对话，那正是维护者要消掉的繁琐）。
        /// </summary>
        private bool MeritHallHeadmanCondition(MenuCallbackArgs args)
        {
            try
            {
                return IsCurrentHall(Settlement.CurrentSettlement);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanCondition异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 驻留角色管理（ 由「头人管理」升级）：点开进**多层弹窗**，第 0 层给两个同级的二级面板 ——
        ///   · **头人管理**（原第 0 层那三件事，一字未改）：选派侍从 / 切换头人身份 / 离开·召回；
        ///   · **驻留管理**（新）：**不占头人栏位**的岗位人员 —— 派岗位 / 改派酒馆岗位 / 召回。
        /// 【为什么加第二项】维护者 ：「可以放入不占头人栏位的侍从。可以参与酒馆相关」——
        ///   解耦后"头人"与"岗位人员"是两回事，原来只有一个入口 ⇒ 岗位人员没有自己的管理入口。
        /// ⚠️ 全部实现在独立文件 `MeritHallHeadmanManageUI`；**本方法只负责转调** ——
        ///   真正的状态写入仍全部走唯一出口：头人 `Station` / `Recall` / `SetHeadmanIdentity`，
        ///   岗位人员 `MeritHallMaidService.TakePost`，改岗位直接写 `TavernRoleRaw`（与酒馆面板同口径）。
        /// </summary>
        private void MeritHallHeadmanConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return;
                MeritHallHeadmanManageUI.Open(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallHeadmanConsequence异常", ex);
            }
        }

        // 【 搬迁】原私有方法 `ToggleHeadmanIdentity` 已**删除** ——
        //   它的贵族栏位校验 / 赋值 / 日志 / 屏幕提示**全部搬进唯一出口**
        //   `MeritHallStationService.SetHeadmanIdentity(hero, hall, asNoble, out reason)`。
        //   ⚠️ **别再在菜单或别处重写一份** —— 那正是本次要治的病：
        //   改之前"设身份"散在侍从对话（无校验）与本文件（有校验）两处，再加一个入口就会变三份，
        //   任何一处漏掉都会让新头人**静默按平民**（不报错、不提示）。

        /// <summary>条件：是荣军院且未满级 → 显示「扩建荣军院」。
        /// 按项目风格：缺钱/天数未到时**不隐藏**，只在悬停提示里说明差多少。</summary>
        private bool MeritHallUpgradeCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;

                MeritHallRecord rec = MeritHallManager.FindHall(s);
                if (rec == null || rec.Level >= MeritHallManager.MaxHallLevel) return false;   // 满级后不再显示

                int target = rec.Level + 1;
                string reason;
                bool ok = MeritHallManager.CanUpgrade(s, out reason);

                try
                {
                    args.Tooltip = new TextObject(ok
                        ? string.Format("扩建到 {0} 级：{1} 第纳尔、等待 {2} 天；侍从栏位 {3} → {4}",
                            target,
                            MeritHallManager.GetUpgradeGold(target),
                            MeritHallManager.GetUpgradeDays(target),
                            MeritHallManager.GetSquireSlots(rec.Level),
                            MeritHallManager.GetSquireSlots(target))
                        : (reason ?? "暂不能扩建"));
                }
                catch { }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallUpgradeCondition异常", ex);
                return false;
            }
        }

        /// <summary>扩建荣军院（模块 D）：扣钱 → 记等待起点 → 等级 +1</summary>
        private void MeritHallUpgradeConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string reason;
                if (!MeritHallManager.Upgrade(s, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallUpgradeConsequence异常", ex);
            }
        }

        private void MeritHallConvertConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string reason;
                if (!MeritHallManager.CanConvert(s, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                    return;
                }

                // 弹窗输入名字（参照 MeritPanelVM.cs:435 的既有用法；
                // 旧版本没有 ShowTextInputPrompt，统一走 ShowTextInquiry + TextInquiryData）
                var inquiryData = new TextInquiryData(
                    titleText: "改造为荣军院",
                    text: "为这座荣军院取个名字：",
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确认改造",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(OnHallNameConfirmed),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(input =>
                        !string.IsNullOrEmpty(input) && input.Trim().Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "名字不能为空、且不超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: "荣军院"
                );
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallConvertConsequence异常", ex);
            }
        }

        /// <summary>弹窗确认回调：用玩家输入的名字执行改造</summary>
        private void OnHallNameConfirmed(string input)
        {
            try
            {
                MeritHallManager.Convert(Settlement.CurrentSettlement, input);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnHallNameConfirmed异常", ex);
            }
        }

        /// <summary>荣军院菜单里把原生「买产品」（中文「购买给养」，交易型）整项隐掉
        /// —— 它被我们的「查看村庄物资」（存取型）取代，见 MeritHallVillageGoodsConsequence。</summary>
        private static bool HallTradeHiddenCondition(MenuCallbackArgs args)
        {
            return false;   // condition 返回 false ⇒ 该选项不显示（GameMenuOption.GetConditionsHold 的语义）
        }

        /// <summary>条件：当前是荣军院且有村民库房 → 显示「查看村庄物资」</summary>
        private bool MeritHallVillageGoodsCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;
                if (s.ItemRoster == null) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.Trade;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallVillageGoodsCondition异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 查看村庄物资：村民自己的库房（`Settlement.ItemRoster`），走**存取**界面
        /// （`OpenScreenAsStash` → `isTrading:false`）而不是交易界面 —— 这是它与原生
        /// 「购买给养」（`OpenScreenAsTrade`，要花钱）的唯一区别。
        ///
        /// ⚠️ 为什么不直接改原生 `trade` 的 consequence：
        ///   `MenuContext.OnConsequence(opt)` 只查 `GameMenuCallbackManager` 里 (menuId, optionId)
        ///   的 handler 表（原生注册时 consequence 传的就是 null），**根本不读** `opt.OnConsequence`
        ///   ⇒ 换委托无效。所以走「隐掉原生 + 加我们自己的」这条路。
        ///   荣军院自己的产出另走 `Settlement.Stash`（「打开荣军院贮藏处」），两者分开。
        /// </summary>
        private void MeritHallVillageGoodsConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s) || s.ItemRoster == null) return;
                InventoryScreenHelper.OpenScreenAsStash(s.ItemRoster);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallVillageGoodsConsequence异常", ex);
            }
        }

        /// <summary>条件：当前是荣军院 → 显示「打开荣军院贮藏处」</summary>
        private bool MeritHallTakeCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;
                if (s.Stash == null) return false;   // 用荣军院自己的库房，不是村民的 ItemRoster

                args.optionLeaveType = GameMenuOption.LeaveType.Trade;   // 与原生「买产品」同款图标
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTakeCondition异常", ex);
                return false;
            }
        }

        /// <summary>打开荣军院贮藏处：存取**荣军院自己的库房**（`Settlement.Stash`）。
        ///
        /// ⚠️ 与村民库房彻底分开：村民产出仍在 `Settlement.ItemRoster`（原生「买产品」要花钱买），
        ///    荣军院的生产产出（模块 B）进 `Stash`，走 `OpenScreenAsStash`（`isTrading:false`）免费存取。
        /// </summary>
        private void MeritHallTakeConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s) || s.Stash == null) return;
                InventoryScreenHelper.OpenScreenAsStash(s.Stash);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTakeConsequence异常", ex);
            }
        }

        /// <summary>条件：当前是荣军院 → 显示「管理荣军院驻军」</summary>
        private bool MeritHallGarrisonCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;
                if (s.Village == null) return false;   // 荣军院驻军只挂在村庄上

                args.optionLeaveType = GameMenuOption.LeaveType.ManageGarrison;   // 与原生「管理驻军」同款图标
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonCondition异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 打开驻军管理界面（与城镇「管理驻军」同一套 `PartyScreenHelper.OpenScreenAsManageTroops`）。
        /// 首次进入会顺手把驻军营建起来（空的），之后再来就是纯管理。
        /// </summary>
        private void MeritHallGarrisonConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s) || s.Village == null) return;
                MeritHallGarrisonService.OpenManageScreen(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallGarrisonConsequence异常", ex);
            }
        }

        /// <summary>条件：当前是荣军院 → 显示「管理荣军院巡逻队」（紧跟在驻军那一项下面）</summary>
        private bool MeritHallEscortCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;
                if (s.Village == null) return false;   // 巡逻队只挂在村庄上

                args.optionLeaveType = GameMenuOption.LeaveType.ManageGarrison;   // 与驻军同款图标
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortCondition异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 打开巡逻队管理界面（首次进入会顺手把巡逻队建起来，之后就是纯管理）。
        /// ⚠️ 巡逻队与驻军是**两支独立部队**，但位置池相同（都在本村庄），
        ///    所以士兵在主队 ↔ 驻军 ↔ 巡逻队之间调动时档案位置不必变动，交给面板对账即可。
        /// </summary>
        private void MeritHallEscortConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s) || s.Village == null) return;
                MeritHallEscortService.OpenManageScreen(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortConsequence异常", ex);
            }
        }

        /// <summary>
        /// 隐掉原生「买产品」：把它的 `OnCondition` 换成恒 false。
        ///
        /// ⚠️ 为什么改 OnCondition 而**不能**改 OnConsequence：
        ///   `MenuContext.OnConsequence(opt)` 只查 `GameMenuCallbackManager` 里的 (menuId, optionId)
        ///   handler 表（原生该选项注册时 consequence 传的就是 null），**根本不读** `opt.OnConsequence`
        ///   ⇒ 换 consequence 委托无效；
        ///   而 `GameMenuOption.GetConditionsHold` 是**直接调用** `opt.OnCondition` 并采用它的返回值
        ///   ⇒ 改 condition 有效。
        /// 原生委托缓存起来，进非荣军院时还原（GameMenu 实例是共享的）。
        /// </summary>
        private static void ApplyNativeOptionGating(GameMenu menu, bool isHall)
        {
            const string TradeOptionId = "trade";
            foreach (GameMenuOption opt in menu.MenuOptions)
            {
                if (opt == null || opt.IdString != TradeOptionId) continue;

                if (!NativeOptionConditions.ContainsKey(TradeOptionId))
                    NativeOptionConditions[TradeOptionId] = opt.OnCondition;

                if (isHall)
                {
                    // ⚠️ ：荣军院菜单里的原生「买产品」（中文显示为「购买给养」，交易型）
                    //    由我们的「查看村庄物资」（**存取型**）取代 ⇒ 整项隐掉。
                    opt.OnCondition = HallTradeHiddenCondition;
                }
                else if (NativeOptionConditions[TradeOptionId] != null)
                {
                    opt.OnCondition = NativeOptionConditions[TradeOptionId];
                }
                return;
            }
        }

        /// <summary>条件：当前是荣军院 → 显示并可撤销（不限归属，用于纠错）</summary>
        private bool MeritHallRestoreCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string reason;
                bool ok = MeritHallManager.CanRestore(s, out reason);

                args.IsEnabled = ok;
                if (!ok && !string.IsNullOrEmpty(reason))
                {
                    try { args.Tooltip = new TextObject(reason); } catch { }
                }
                return true;   // 是荣军院时始终显示，便于纠错
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallRestoreCondition异常", ex);
                return false;
            }
        }

        /// <summary>执行撤销</summary>
        private void MeritHallRestoreConsequence(MenuCallbackArgs args)
        {
            try
            {
                MeritHallManager.Restore(Settlement.CurrentSettlement);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallRestoreConsequence异常", ex);
            }
        }

        // ==================== 选项：搬迁（批2 · 两段式）====================
        // ⚠️  搬迁被拆到两处，改逻辑时别只改一边：
        //   · **发起段**（记下搬迁源 / 取消搬迁）→ 已收进「荣军院调整」子菜单
        //     （`MeritHallAdjustMenuBehavior` 的 `mh_adjust_move_begin` / `mh_adjust_move_cancel`）；
        //     本类的 MoveBegin* / MoveCancel* **不再注册**，仅作参考保留。
        //   · **完成段**（「迁入荣军院」）→ **必须留在村庄菜单**（理由见 OnSessionLaunched ④-1），
        //     仍注册在本类，用下面这组 Condition / Consequence。

        /// <summary>① 搬迁荣军院：当前是荣军院即可发起</summary>
        private bool MeritHallMoveBeginCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (!IsCurrentHall(s)) return false;

                // 已经在搬迁中就不必再发起
                return MeritHallManager.GetPendingMoveSource() == null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMoveBeginCondition异常", ex);
                return false;
            }
        }

        private void MeritHallMoveBeginConsequence(MenuCallbackArgs args)
        {
            try
            {
                MeritHallManager.BeginMove(Settlement.CurrentSettlement);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMoveBeginConsequence异常", ex);
            }
            RefreshCurrentMenu();
        }

        /// <summary>② 取消搬迁：只要在搬迁中，任何村庄菜单里都能看到</summary>
        private bool MeritHallMoveCancelCondition(MenuCallbackArgs args)
        {
            try { return MeritHallManager.GetPendingMoveSource() != null; }
            catch { return false; }
        }

        private void MeritHallMoveCancelConsequence(MenuCallbackArgs args)
        {
            try
            {
                MeritHallManager.CancelMove();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMoveCancelConsequence异常", ex);
            }
            RefreshCurrentMenu();
        }

        /// <summary>③ 迁入荣军院：在搬迁中 + 当前是玩家自己的村庄 + 不是源、也不是荣军院</summary>
        private bool MeritHallMoveHereCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return false;

                Settlement src = MeritHallManager.GetPendingMoveSource();
                if (src == null) return false;
                if (src == s) return false;          // 源自己那里不显示（那里显示的是「取消」）
                if (IsCurrentHall(s)) return false;  // 已经是荣军院的目标不显示
                if (!s.IsVillage) return false;
                if (s.OwnerClan != Clan.PlayerClan) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.Manage;   // 搬迁完成是"操作"类，与子菜单里的撤销/取消同级
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMoveHereCondition异常", ex);
                return false;
            }
        }

        private void MeritHallMoveHereConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement src = MeritHallManager.GetPendingMoveSource();
                Settlement to = Settlement.CurrentSettlement;

                string reason;
                if (!MeritHallManager.MoveHall(src, to, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMoveHereConsequence异常", ex);
            }
            RefreshCurrentMenu();
        }

        /// <summary>
        /// 我们自己那几个选项的**动态文本**：把「迁入荣军院」显示成「迁入荣军院（自「XXX」）」，
        /// 让玩家一眼看出搬的是哪一座。选项的 TextObject 是共享实例，所以每次都按当前状态重写。
        /// </summary>
        private static void ApplyOwnOptionTexts(GameMenu menu)
        {
            const string MoveHereOptionId = "merit_hall_move_here";
            string want = "迁入荣军院";

            try
            {
                Settlement src = MeritHallManager.GetPendingMoveSource();
                if (src != null)
                {
                    MeritHallRecord rec = MeritHallManager.FindHall(src);
                    string srcName = rec != null && !string.IsNullOrEmpty(rec.DisplayName)
                        ? rec.DisplayName
                        : src.Name.ToString();
                    want = string.Format("迁入荣军院（自「{0}」）", srcName);
                }
            }
            catch { }

            foreach (GameMenuOption opt in menu.MenuOptions)
            {
                if (opt == null || opt.Text == null || opt.IdString != MoveHereOptionId) continue;
                if (opt.Text.Value != want) opt.Text.Value = want;
                return;
            }
        }

        // ==================== 选项：荣军院酒馆 ====================

        /// <summary>条件：当前是荣军院 → 显示「荣军院酒馆」</summary>
        private bool MeritHallTavernEnterCondition(MenuCallbackArgs args)
        {
            try
            {
                return IsCurrentHall(Settlement.CurrentSettlement);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTavernEnterCondition异常", ex);
                return false;
            }
        }

        /// <summary>进入酒馆子菜单（人还在据点里，只是换菜单；不是"离开定居点"）</summary>
        private void MeritHallTavernEnterConsequence(MenuCallbackArgs args)
        {
            try
            {
                GameMenu.SwitchToMenu(TavernMenuId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTavernEnterConsequence异常", ex);
            }
        }

        /// <summary>【第二步】真正走进酒馆**场景**（借当前文化对应的城镇酒馆场景）。
        /// 场景名与 Location 的构造都在 MeritHallTavernService 里，见那里的详细注释。</summary>
        private void MeritHallTavernEnterSceneConsequence(MenuCallbackArgs args)
        {
            try
            {
                string reason;
                if (!MeritHallTavernService.OpenHallTavern(Settlement.CurrentSettlement, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTavernEnterSceneConsequence异常", ex);
            }
        }

        // ==================== 选项：招募侍女 ====================

        /// <summary>
        /// 条件：本院还能招侍女 ⇒ 可点；不能招（已招过 / 不是荣军院 / 总开关关）⇒ **灰显并写明原因**。
        /// ⚠️ 用 `args.IsEnabled = false` + `args.Tooltip`（原生同款：`MenuHelper.cs` 多处这么写），
        ///   **不是**把选项藏起来 —— 玩家点不了时得看得到"为什么"。
        /// </summary>
        private bool MeritHallMaidRecruitCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement hall = Settlement.CurrentSettlement;
                string reason;
                bool ok = MeritHallMaidService.CanRecruit(hall, out reason);
                if (!ok)
                {
                    args.IsEnabled = false;
                    if (!string.IsNullOrEmpty(reason)) args.Tooltip = new TextObject(reason, null);
                }
                return true;    // ⚠️ 恒返回 true：灰显由 IsEnabled 控制，返回 false 会连"为什么"都看不到
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMaidRecruitCondition异常", ex);
                return false;
            }
        }

        /// <summary>后果：招募一位侍女（成功/失败都给一句话，细节在运行日志）</summary>
        private void MeritHallMaidRecruitConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement hall = Settlement.CurrentSettlement;
                string reason;
                Hero maid = MeritHallMaidService.Recruit(hall, out reason);
                if (maid == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "招募侍女失败：" + (string.IsNullOrEmpty(reason) ? "原因见运行日志" : reason)));
                    return;
                }

                // 菜单选项的条件是在**菜单打开时**求值的 ⇒ 招完这一项还会亮着，
                // 重新进入本菜单让条件重算（CanRecruit 仍会兜住"重复点"）。
                try { GameMenu.SwitchToMenu(TavernMenuId); }
                catch (Exception sex) { MeritModSubModule.LogError("招募侍女后刷新菜单异常", sex); }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallMaidRecruitConsequence异常", ex);
            }
        }

        // ==================== 选项：英灵殿 ====================

        /// <summary>条件：当前是荣军院 → 显示「走进英灵殿」</summary>
        private bool MeritHallValhallaEnterCondition(MenuCallbackArgs args)
        {
            try
            {
                return IsCurrentHall(Settlement.CurrentSettlement);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaEnterCondition异常", ex);
                return false;
            }
        }

        /// <summary>进入英灵殿子菜单（人还在据点里，只是换菜单）</summary>
        private void MeritHallValhallaEnterConsequence(MenuCallbackArgs args)
        {
            try
            {
                GameMenu.SwitchToMenu(ValhallaMenuId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaEnterConsequence异常", ex);
            }
        }

        /// <summary>【阶段 2】真正走进英灵殿**场景**（借当前文化的主楼场景）。
        /// 场景名与 Location 构造都在 ValhallaSceneService 里，见那里的详细注释。</summary>
        private void MeritHallValhallaSceneConsequence(MenuCallbackArgs args)
        {
            try
            {
                string reason;
                if (!ValhallaSceneService.OpenValhalla(Settlement.CurrentSettlement, out reason))
                {
                    if (!string.IsNullOrEmpty(reason))
                        InformationManager.DisplayMessage(new InformationMessage(reason));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaSceneConsequence异常", ex);
            }
        }

        // ==================== 阶段 3：安放 / 取出英灵 ====================

        /// <summary>安放英灵：列出队里的侍从 → 捕获快照 → 录入名录（**不消耗侍从**）</summary>
        private void MeritHallValhallaDepositConsequence(MenuCallbackArgs args)
        {
            try
            {
                var elements = new List<InquiryElement>();
                foreach (var info in SquireManager.Squires)
                {
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;

                    string label = string.Format("{0}（等级 {1}）", hero.Name, hero.Level);
                    elements.Add(new InquiryElement(info.HeroStringId, label, null));
                }

                if (elements.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("队伍里没有可以安放的侍从"));
                    return;
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "安放英灵",
                    descriptionText: "选择要录入英灵殿的侍从。\n录入只是把他的当前状态复制成一份英灵快照，不会消耗侍从，他仍会留在你的队伍里。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "安放",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen != null && chosen.Count > 0 && chosen[0].Identifier is string heroId)
                            DepositSquireToValhalla(heroId);
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaDepositConsequence异常", ex);
            }
        }

        /// <summary>把指定侍从捕获成英灵快照并录入名录</summary>
        private void DepositSquireToValhalla(string heroStringId)
        {
            try
            {
                Hero hero = MeritDataManager.FindBoundHero(heroStringId);
                if (hero == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("安放失败：找不到该侍从"));
                    return;
                }

                // 找到他的士兵档案（名字三段与功勋留档从这里取）
                VeteranRecord record = null;
                var info = SquireManager.Squires.Find(s => s.HeroStringId == heroStringId);
                if (info != null && !string.IsNullOrEmpty(info.SourceVeteranId))
                {
                    record = MeritDataManager.Veterans.Find(v => v.InstanceId == info.SourceVeteranId);
                }

                ValhallaHero snap = ValhallaSnapshotService.Capture(
                    hero, record, (int)SquireManager.PromoteIdentity.Squire);
                if (snap == null)
                {
                    // ⭐ 采集侧"体检门"拦下坏数据时，`LastCaptureReject` 里有**说清原因**的一句话
                    string why = ValhallaSnapshotService.LastCaptureReject;
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.IsNullOrEmpty(why) ? "安放失败：捕获快照出错（详见运行日志）" : ("安放失败：" + why)));
                    return;
                }

                // 【同源检测】名录里已有同一个侍从的旧快照 → 让玩家选 覆盖 / 另存 / 取消
                // （覆盖正是"让英灵随侍从成长一起变强"的途径）
                ValhallaHero existing = ValhallaManager.Heroes.Find(h =>
                    h != null && !string.IsNullOrEmpty(h.SourceHeroStringId)
                    && h.SourceHeroStringId == hero.StringId);

                if (existing != null)
                {
                    ShowSameSourceDialog(existing, snap);
                    return;
                }

                if (ValhallaManager.Add(snap))
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "已安放英灵：{0}（名录共 {1} 位）", snap.DisplayName, ValhallaManager.Heroes.Count)));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage("安放失败：该英灵已在名录中"));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DepositSquireToValhalla异常", ex);
            }
        }

        /// <summary>同源英灵弹窗：覆盖 / 另存 / 取消</summary>
        private void ShowSameSourceDialog(ValhallaHero existing, ValhallaHero fresh)
        {
            try
            {
                var elements = new List<InquiryElement>
                {
                    new InquiryElement("overwrite", "覆盖 —— 用当前状态更新这份英灵（他会随侍从成长一起变强）", null),
                    new InquiryElement("saveas", "另存 —— 保留旧的那份，再存一份现在的他", null),
                    new InquiryElement("cancel", "取消 —— 什么都不做", null),
                };

                var data = new MultiSelectionInquiryData(
                    titleText: "发现同源英灵",
                    descriptionText: string.Format(
                        "名录里已经有「{0}」的英灵了（安放于第 {1} 天，等级 {2}）。\n这次要如何处理这份新快照？",
                        existing.DisplayName, existing.SavedDay, existing.Level),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen == null || chosen.Count == 0) return;
                        string id = chosen[0].Identifier as string;

                        if (id == "overwrite")
                        {
                            // 沿用同一个 SnapshotId（保持名录里的位置），内容换成新的
                            fresh.SnapshotId = existing.SnapshotId;
                            ValhallaManager.Remove(existing.SnapshotId);
                            ValhallaManager.Add(fresh);
                            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                "英灵已更新：{0}（等级 {1}）", fresh.DisplayName, fresh.Level)));
                        }
                        else if (id == "saveas")
                        {
                            if (ValhallaManager.Add(fresh))
                            {
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "已另存英灵：{0}（名录共 {1} 位）", fresh.DisplayName, ValhallaManager.Heroes.Count)));
                            }
                        }
                        // cancel：什么都不做
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ShowSameSourceDialog异常", ex);
            }
        }

        /// <summary>取出英灵：列出名录 → 选一个 → 新建英雄与档案（不夺舍）</summary>
        private void MeritHallValhallaRetrieveConsequence(MenuCallbackArgs args)
        {
            try
            {
                if (ValhallaManager.IsEmpty)
                {
                    InformationManager.DisplayMessage(new InformationMessage("英灵殿里还没有英灵，先安放一位吧"));
                    return;
                }

                var elements = new List<InquiryElement>();
                foreach (ValhallaHero h in ValhallaManager.Heroes)
                {
                    if (h == null) continue;
                    string label = string.Format("{0}（等级 {1}｜战功留档 {2}）",
                        h.DisplayName, h.Level, h.TotalKills);
                    // 【一次一召唤】已在外面：仍然列出并标注，让玩家知道它没丢，只是还没归殿
                    if (!string.IsNullOrEmpty(h.SummonedHeroStringId)) label += "（已在外面）";
                    elements.Add(new InquiryElement(h.SnapshotId, label, null));
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "取出英灵",
                    descriptionText: "选择要召唤回世的英灵。\n召唤会新建一位英雄与一份档案（不会占用或替换任何现有角色）。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "召唤",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen != null && chosen.Count > 0 && chosen[0].Identifier is string id)
                            RetrieveValhallaById(id);
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaRetrieveConsequence异常", ex);
            }
        }

        /// <summary>按快照 id 取出英灵（新建英雄 + 新档案）</summary>
        private void RetrieveValhallaById(string snapshotId)
        {
            try
            {
                ValhallaHero snap = ValhallaManager.Get(snapshotId);
                if (snap == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("召唤失败：名录里找不到该英灵"));
                    return;
                }

                // 【一次一召唤】已在外面时给出准确提示（不能只说"建立英雄出错"）
                if (!string.IsNullOrEmpty(snap.SummonedHeroStringId))
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "{0} 已经在外面了，先让他回到英灵殿吧", snap.DisplayName)));
                    return;
                }

                VeteranRecord newRecord;
                string callNote;
                Hero hero = ValhallaSnapshotService.Restore(snap, out newRecord, out callNote);
                if (hero == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("召唤失败：建立英雄出错（详见运行日志）"));
                    return;
                }

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "英灵已归来：{0}", hero.Name)));

                // 【健壮化】原兵种在当前游戏里已不可用、改用同文化兵种当骨架时明说一声，
                // 免得玩家以为"他和原来不太一样"是 bug。
                if (!string.IsNullOrEmpty(callNote))
                {
                    InformationManager.DisplayMessage(new InformationMessage("提示：" + callNote));
                }

                // 【立刻对话】召唤完直接把他叫到面前说话（他会先开口报"我从英灵殿回来了"）
                TryOpenSummonConversation(hero);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RetrieveValhallaById异常", ex);
            }
        }

        /// <summary>
        /// 召唤后**立刻**开对话（英灵先开口说"我从英灵殿回来了"）。
        ///
        /// ⚠️  改：**原来这里直接调 `CampaignMapConversation.OpenConversation`，在定居点里是坏的**
        ///   —— 那个 API 只在大地图可用（见 `SquireReportOpener.TryOpenConversationWithHeroInParty` 的注释），
        ///   而英灵殿菜单本来就是**村庄菜单**里的子菜单 ⇒ 这条调用必然 NRE（被 try-catch 吞掉，玩家毫无感知）。
        ///   现统一走 `SquireReportOpener.TryOpenConversationWithHeroInParty`（原生双分支：定居点走 location mission、
        ///   找不到位置就走 conversation mission），与"晋升后自动谢恩"共用同一条正路。
        /// ⚠️ 这一步失败绝不影响召唤本身（英雄已建好并入队），只打日志。
        /// </summary>
        private void TryOpenSummonConversation(Hero hero)
        {
            try
            {
                if (hero == null || hero.CharacterObject == null) return;
                if (!SquireReportOpener.TryOpenConversationWithHeroInParty(hero))
                    MeritDebug.Log("英灵殿", "召唤后开对话未成功（条件不满足，已记录原因）: " + hero.StringId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TryOpenSummonConversation异常", ex);
            }
        }

        /// <summary>遣散英灵：把名录里的这份快照删掉（**只删名录条目，不波及任何在世角色**）</summary>
        private void MeritHallValhallaRemoveConsequence(MenuCallbackArgs args)
        {
            try
            {
                if (ValhallaManager.IsEmpty)
                {
                    InformationManager.DisplayMessage(new InformationMessage("英灵殿里还没有英灵"));
                    return;
                }

                var elements = new List<InquiryElement>();
                foreach (ValhallaHero h in ValhallaManager.Heroes)
                {
                    if (h == null) continue;
                    string label = string.Format("{0}（等级 {1}｜战功留档 {2}）",
                        h.DisplayName, h.Level, h.TotalKills);
                    // 【一次一召唤】已在外面：仍然列出并标注，让玩家知道它没丢，只是还没归殿
                    if (!string.IsNullOrEmpty(h.SummonedHeroStringId)) label += "（已在外面）";
                    elements.Add(new InquiryElement(h.SnapshotId, label, null));
                }

                var data = new MultiSelectionInquiryData(
                    titleText: "遣散英灵",
                    descriptionText: "选择要从名录中删掉的英灵。\n删除只影响名录里的这份快照，不会波及任何在世角色。",
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "删除",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen != null && chosen.Count > 0 && chosen[0].Identifier is string id)
                        {
                            if (ValhallaManager.Remove(id))
                            {
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "已遣散一位英灵（名录余 {0} 位）", ValhallaManager.Heroes.Count)));
                            }
                        }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallValhallaRemoveConsequence异常", ex);
            }
        }

        /// <summary>刷新当前菜单（重跑 init 链 ⇒ 选项可见性与文案一起重算）</summary>
        private static void RefreshCurrentMenu()
        {
            try
            {
                if (Campaign.Current == null) return;
                var ctx = Campaign.Current.CurrentMenuContext;
                if (ctx != null) ctx.Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RefreshCurrentMenu异常", ex);
            }
        }

        // ==================== 原生「离开定居点」样板 ====================

        /// <summary>
        /// 离开定居点 —— 逐条照抄原生
        /// PlayerTownVisitCampaignBehavior.game_menu_settlement_leave_on_consequence
        /// （反编译源码 v1.4 第 1054-1068 行 / v1.3 同签名同语义）。
        ///
        /// ⚠️ 教训（ 实测踩过）：**绝不能**用 GameMenu.ExitToLast() 离开据点。
        ///    那只切换菜单，玩家部队仍停在据点内、PlayerEncounter 也没结束 → 表现就是
        ///    "人在村里出不来"。真正的离开必须：挪到城门口 → LeaveSettlement() → Finish()。
        ///
        /// 现行方案 B 已改走原生村庄菜单，本方法当前**未被调用**，保留作为以后自建菜单的样板。
        /// 原生末尾还有 Campaign.Current.SaveHandler.SignalAutoSave()，此处不调用，
        /// 以免在玩家没预期的时机触发自动存档。
        /// </summary>
        private static void LeaveSettlementLikeNative()
        {
            MobileParty main = MobileParty.MainParty;
            if (main == null) return;

            Settlement current = main.CurrentSettlement;
            if (current != null) main.Position = current.GatePosition;

            if (main.Army != null)
            {
                foreach (MobileParty attached in main.AttachedParties)
                {
                    if (attached != null) attached.Position = main.Position;
                }
            }

            PlayerEncounter.LeaveSettlement();
            PlayerEncounter.Finish();
            main.SetMoveModeHold();
        }
    }
}
