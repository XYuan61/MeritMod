using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 「安排亲事」人选面板的 ViewModel（ 维护者要求：把选对象从**对话行**改成**对话内可关闭的面板**，
    /// 带着人物头像 / 家族 / 所处王国 / 年龄）。
    ///
    /// 对应母本 `PrefabTemplates\Panels\MarriageCandidatePanel.v1.3.xml / .v1.4.xml`
    /// （两版**内容相同**，与 `SquireRecruitPrefPanel` 同例），部署成副本 `MeritMod\GUI\Prefabs\MarriageCandidatePanel.xml`。
    ///
    /// ⚠️⚠️ **为什么不直接在面板里读候选**：候选判据的唯一出口是 `SquireMarriageService.GetCandidates`
    ///   （性别 / 单身 / 成年 / 原生终审都在那边），本类**只负责展示与点选**，绝不自己写第二套判据 ——
    ///   否则"面板里能点的人"与"真能结婚的人"会分裂，而且失败时零报错。
    ///
    /// ⚠️ 成婚一律转交 `SquireMarriageService.Marry`（一行不改）：过场动画 / 原生终审 / 归属提示 / 日志全在那边，
    ///   本类**不重复实现**。失败原因由 `Marry` 的 `detail` 带回来，本类负责**显示出来**（失败路径绝不静默）。
    ///
    /// 绑定对照（改 Prefab 时务必同步）：
    ///   TitleText          → 顶部大标题（固定「安排亲事」）
    ///   SubtitleText       → 顶部第二行「为 &lt;目标&gt; 挑选一位配偶（共 N 位人选）」
    ///   HintText           → 底部提示（含原生门槛说明）
    ///   CandidateRows      → 左栏列表（`MarriageCandidateItemVM`；**行上的 ExecuteSelect 必须写在行 VM 上**）
    ///   HasCandidates      → 左栏列表与空状态互斥
    ///   IsEmpty            → 空状态提示（⚠️ 必须放在**根 DataSource 作用域内**，
    ///                        放进 `DataSource="{CandidateRows}"` 的列表里会被解析成"行 VM 的属性"⇒ 永远 false）
    ///   SelectedNameText /
    ///   SelectedClanText /
    ///   SelectedKingdomText /
    ///   SelectedAgeText    → 右栏「对方情况」四行
    ///   SelectedVisual     → 右栏头像（永远非 null，避免 `ImageIdentifierWidget` 拿到 null 数据源）
    ///   ExecuteConfirm     → 底部「完成」（根 VM 上）
    ///   ExecuteClose       → 右上 X 与底部「关闭」（根 VM 上）
    /// </summary>
    public class MarriageCandidatePanelVM : ViewModel
    {
        /// <summary>候选上限。⚠️ 面板不像对话行那样有"必须静态注册固定条数"的限制，所以放宽到 12 条（可滚动）。</summary>
        public const int MaxCandidateRows = 12;

        private readonly Hero _targetHero;
        private readonly string _targetName;

        /// <summary>成婚前的**遭遇收尾**回调（各 behavior 提供，可空）。时序说明见 `LeaveConversationBeforeMarriage`。</summary>
        private readonly Action _onBeforeMarriage;

        private MBBindingList<MarriageCandidateItemVM> _candidateRows = new MBBindingList<MarriageCandidateItemVM>();
        private MarriageCandidateItemVM _selected;

        private string _titleText = "安排亲事";
        private string _subtitleText = "";
        private string _hintText = "";
        private string _selectedNameText = "";
        private string _selectedClanText = "";
        private string _selectedKingdomText = "";
        private string _selectedAgeText = "";
        private string _selectedDowryText = "";
        private string _selectedDowryColor = "#F0C060FF";
        private string _playerGoldText = "";
        private string _emptyHintText = "";
        private bool _hasCandidates;

        /// <summary>⚠️ `ImageIdentifierWidget` 的 DataSource 为 null 时行为不可预期 ⇒ 一律给一个空 VM 兜底。</summary>
        private CharacterImageIdentifierVM _emptyVisual;

        public MarriageCandidatePanelVM(Hero targetHero, Action onBeforeMarriage)
        {
            _targetHero = targetHero;
            _onBeforeMarriage = onBeforeMarriage;
            _targetName = ResolveName(targetHero);
            try { _emptyVisual = new CharacterImageIdentifierVM(null); }
            catch { _emptyVisual = null; }
            Build();
        }

        // ══════════════════════ 对外绑定 ══════════════════════

        [DataSourceProperty]
        public MBBindingList<MarriageCandidateItemVM> CandidateRows { get { return _candidateRows; } }

        [DataSourceProperty]
        public bool HasCandidates
        {
            get { return _hasCandidates; }
            set { if (value != _hasCandidates) { _hasCandidates = value; OnPropertyChanged("HasCandidates"); OnPropertyChanged("IsEmpty"); } }
        }

        /// <summary>空状态（⚠️ 只在这里取反一次，XML 里不要写取反表达式）</summary>
        [DataSourceProperty]
        public bool IsEmpty { get { return !_hasCandidates; } }

        [DataSourceProperty]
        public string TitleText
        {
            get { return _titleText; }
            set { if (value != _titleText) { _titleText = value; OnPropertyChanged("TitleText"); } }
        }

        [DataSourceProperty]
        public string SubtitleText
        {
            get { return _subtitleText; }
            set { if (value != _subtitleText) { _subtitleText = value; OnPropertyChanged("SubtitleText"); } }
        }

        [DataSourceProperty]
        public string HintText
        {
            get { return _hintText; }
            set { if (value != _hintText) { _hintText = value; OnPropertyChanged("HintText"); } }
        }

        [DataSourceProperty]
        public string SelectedNameText
        {
            get { return _selectedNameText; }
            set { if (value != _selectedNameText) { _selectedNameText = value; OnPropertyChanged("SelectedNameText"); } }
        }

        [DataSourceProperty]
        public string SelectedClanText
        {
            get { return _selectedClanText; }
            set { if (value != _selectedClanText) { _selectedClanText = value; OnPropertyChanged("SelectedClanText"); } }
        }

        [DataSourceProperty]
        public string SelectedKingdomText
        {
            get { return _selectedKingdomText; }
            set { if (value != _selectedKingdomText) { _selectedKingdomText = value; OnPropertyChanged("SelectedKingdomText"); } }
        }

        [DataSourceProperty]
        public string SelectedAgeText
        {
            get { return _selectedAgeText; }
            set { if (value != _selectedAgeText) { _selectedAgeText = value; OnPropertyChanged("SelectedAgeText"); } }
        }

        /// <summary>空状态第二行：**为什么没有候选人**（来自 `GetCandidates` 的驳回统计）</summary>
        [DataSourceProperty]
        public string EmptyHintText
        {
            get { return _emptyHintText; }
            set { if (value != _emptyHintText) { _emptyHintText = value; OnPropertyChanged("EmptyHintText"); } }
        }

        /// <summary>右栏「彩礼」一行（自家亲事时写明"本族，无需彩礼"）</summary>
        [DataSourceProperty]
        public string SelectedDowryText
        {
            get { return _selectedDowryText; }
            set { if (value != _selectedDowryText) { _selectedDowryText = value; OnPropertyChanged("SelectedDowryText"); } }
        }

        /// <summary>彩礼那一行的颜色：钱够 = 金、不够 = 红（字符串色值，绑到 `Brush.FontColor`）</summary>
        [DataSourceProperty]
        public string SelectedDowryColor
        {
            get { return _selectedDowryColor; }
            set { if (value != _selectedDowryColor) { _selectedDowryColor = value; OnPropertyChanged("SelectedDowryColor"); } }
        }

        /// <summary>右栏「你的金币」—— 付彩礼时必须有参照物，否则玩家没法判断够不够</summary>
        [DataSourceProperty]
        public string PlayerGoldText
        {
            get { return _playerGoldText; }
            set { if (value != _playerGoldText) { _playerGoldText = value; OnPropertyChanged("PlayerGoldText"); } }
        }

        /// <summary>右栏头像：优先选中者的头像，没有选中就给空 VM（**绝不给 null**）</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM SelectedVisual
        {
            get
            {
                try
                {
                    if (_selected != null && _selected.Visual != null) return _selected.Visual;
                }
                catch { }
                return _emptyVisual;
            }
        }

        // ══════════════════════ 动作（根 VM） ══════════════════════

        /// <summary>底部「完成」：把选中者交给 `SquireMarriageService.Marry` 成婚。</summary>
        public void ExecuteConfirm()
        {
            try
            {
                if (_selected == null || _selected.Candidate == null)
                {
                    ShowMessage("请先在左侧选中一位人选，再点完成。");
                    return;
                }
                Hero spouse = _selected.Candidate;

                // ⭐ 彩礼预检（金额来自**唯一出口** `GetDowry`，与 `Marry` 里的实际扣款同一套判据）。
                //    ⚠️ 这里只负责"当场告诉玩家够不够"，**真正的扣款在 `Marry` 里** ——
                //    在这里扣会造出"面板扣了钱、成婚又失败"的双重副作用。
                int dowry = SquireMarriageService.GetDowry(_targetHero, spouse);
                int gold = SquireMarriageService.MainHeroGold();
                if (dowry > 0 && gold < dowry)
                {
                    ShowMessage(string.Format("彩礼不够：{0} 是外族，需要 {1} 金币（人物等级 {2} × {3}），你目前只有 {4}。",
                        _selected.NameText, dowry, spouse.Level, SquireMarriageService.DowryPerLevel, gold));
                    RefreshGoldLine();
                    OnRowSelected(_selected);   // 重算彩礼那一行的颜色（红色提示）
                    return;
                }

                // ⚠️⚠️ **先关面板、再成婚**：`Marry` 内部会播婚礼过场（`MarriageSceneNotificationItem`）并切通知层，
                //    面板（全局层、order 取到 1_000_000、且锁了输入）还压在最上面时会和过场抢焦点。
                //    顺序反过来的话表现为"过场不播 / 播完面板还在"这类难查现象。
                // ⚠️⚠️⚠️  **卡死修复（维护者实测）**：本方法是 Gauntlet 的 `Command.Click`
                //    **回调栈**里跑的；在里面做「关对话 / 播过场 / 改英雄归属」这类重量级 UI + 引擎操作
                //    会把主线程**卡死**（日志实证：点完成后 **1 分 45 秒零输出**，之后才走引擎卸载流程）。
                //    ⇒ 这里只做两件安全的事：**关掉自己的面板** + 把重活**排到下一帧**
                //       （`MeritDeferredAction` → `Campaign.Tick` 的 Postfix 驱动）。
                string spouseName = _selected.NameText;
                ClosePanel();
                MeritDeferredAction.Enqueue(() => RunMarriageDeferred(spouse));
                MeritDebug.Log(SquireMarriageService.LogTag, string.Format(
                    "[婚配] 已排入下一帧执行：{0} × {1}（收尾遭遇 → 关对话 → 过场 → 成婚）",
                    spouseName, _targetName));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.ExecuteConfirm异常", ex); }
        }

        /// <summary>右上 X 与底部「关闭」</summary>
        public void ExecuteClose()
        {
            try
            {
                MeritDebug.Log(SquireMarriageService.LogTag,
                    string.Format("[婚配] 关闭人选面板（未成婚）：{0}", _targetName));
                ClosePanel();
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.ExecuteClose异常", ex); }
        }

        // ══════════════════════ 构建 ══════════════════════

        private void Build()
        {
            _candidateRows.Clear();
            _selected = null;

            // ⚠️ 必须初始化：`GetCandidates` 走 `out` 赋值，但它抛异常时不会赋值，
            //    而下面空状态分支要读它（C# 确定性赋值规则 ⇒ CS0165）。
            string summary = string.Empty;
            List<Hero> list = new List<Hero>();
            try
            {
                // ⭐ 候选判据的唯一出口；它自己会打一行 `[婚配] ...检索到 N 位候选人...`（`LogInfo`，永远可见）
                list = SquireMarriageService.GetCandidates(_targetHero, MaxCandidateRows, out summary);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageCandidatePanelVM.Build 取候选人异常", ex);
            }
            if (list == null) list = new List<Hero>();

            for (int i = 0; i < list.Count; i++)
            {
                try { _candidateRows.Add(new MarriageCandidateItemVM(list[i], _targetHero, OnRowSelected)); }
                catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM 建行异常", ex); }
            }

            HasCandidates = _candidateRows.Count > 0;

            SubtitleText = string.Format("为 {0} 挑选一位配偶（共 {1} 位人选）", _targetName, _candidateRows.Count);

            if (!HasCandidates)
            {
                // ⚠️ 空状态必须把**为什么是 0** 讲清楚（`GetCandidates` 的 summary 里带了驳回统计），
                //    否则"池子里没异性"与"原生全驳回"在玩家眼里同形。
                SelectedNameText = "暂无可选人选";
                SelectedClanText = "";
                SelectedKingdomText = "";
                SelectedAgeText = "";
                // ⭐ 空状态必须把**为什么是 0 位**讲清楚：`GetCandidates` 的 summary 里带了
                //    「筛选驳回 / 原生驳回」的统计，否则"池子里没异性"与"原生全驳回"在玩家眼里同形。
                EmptyHintText = string.IsNullOrEmpty(summary) ? "没有符合条件的人选。" : summary;
                HintText = "没有能牵线的人选。原生只允许「领主身份、成年、单身」的人结亲，"
                    + "且近亲 / 交战状态等由原生终审裁定。";
            }
            else
            {
                // 默认选中第一位，让「完成」按钮一进来就是可用的（避免玩家以为要额外点一下才有反应）
                OnRowSelected(_candidateRows[0]);
                HintText = "点左侧人选可在右边查看其家族与所处王国；确认后点「完成」即成婚。"
                    + "（原生只允许领主身份的人结亲，近亲 / 交战等由原生终审裁定）";
            }

            RefreshGoldLine();

            MeritDebug.Log(SquireMarriageService.LogTag, string.Format(
                "[婚配] 打开人选面板：{0}，候选 {1} 位", _targetName, _candidateRows.Count));
        }

        /// <summary>行被点选 ⇒ 更新右栏「对方情况」</summary>
        private void OnRowSelected(MarriageCandidateItemVM row)
        {
            try
            {
                if (row == null) return;
                _selected = row;
                for (int i = 0; i < _candidateRows.Count; i++)
                    _candidateRows[i].IsSelected = ReferenceEquals(_candidateRows[i], row);

                Hero c = row.Candidate;
                SelectedNameText = row.NameText;
                SelectedClanText = "家族：" + ReadClan(c);
                SelectedKingdomText = "王国：" + ReadKingdom(c);
                SelectedAgeText = "年龄：" + ReadAge(c);

                // ⭐ 彩礼：金额来自**唯一出口**；颜色按"够不够"**实时算**
                //    （玩家金币可能在对话/面板期间变过，不能缓存一次就算数）
                int dowry = SquireMarriageService.GetDowry(_targetHero, c);
                int gold = SquireMarriageService.MainHeroGold();
                if (dowry <= 0)
                {
                    SelectedDowryText = "本族亲事，无需彩礼";
                    SelectedDowryColor = "#90EE90FF";
                }
                else
                {
                    SelectedDowryText = string.Format("彩礼 {0} 金币（你们不在同一家族）", dowry);
                    SelectedDowryColor = gold >= dowry ? "#F0C060FF" : "#E0A0A0FF";
                }
                RefreshGoldLine();

                OnPropertyChanged("SelectedVisual");
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.OnRowSelected异常", ex); }
        }

        /// <summary>刷新右栏「你的金币」（面板打开时 + 每次改选 + 彩礼预检失败时各调一次）</summary>
        private void RefreshGoldLine()
        {
            try { PlayerGoldText = string.Format("你的金币：{0}", SquireMarriageService.MainHeroGold()); }
            catch { }
        }

        /// <summary>
        /// **下一帧**才执行的成婚流程（由 `MeritDeferredAction` 驱动；闭包捕获了本 VM 实例，不会被提前回收）。
        ///
        /// ⭐⭐  深夜**拆成两段**（维护者报「你连对话本身都没关闭」后定案）：
        ///   · **段 1**（下一帧即可，场景里也跑得动）：关界面 → 收尾遭遇 → **`EndConversation()`** ⇒ 对话真关掉；
        ///   · **段 2**（**等 `MissionState` 退干净之后**）：`Marry()`（彩礼 → 婚礼过场 → `MarriageAction` → 安置）。
        ///
        /// ⚠️⚠️ **为什么必须拆**：给 `MeritDeferredAction` 补了 `MeritMissionBehavior.OnMissionTick`
        ///   这条驱动之后，队列**在对话场景里也能推进**了 —— 好处是段 1 终于赶得上关对话；
        ///   但如果还像原来那样一口气做完四件事，段里的「播婚礼过场」就会**在对话还开着时**执行，
        ///   而那正是当初卡死 **1 分 45 秒** 的形态（在 UI 没拆干净时播过场 + 切通知层）。
        ///   ⇒ 过场必须**显式等场景退出**（`MeritScreenHelper.RunWhenSceneClear`）。
        ///
        /// ⚠️ 顺序不能反（段 1 内部）：收尾回调必须在**对话还活着**时调 ——
        ///   `SquireDialogCampaignBehavior.OnSquireConversationLeave()` 开头就读 `Hero.OneToOneConversationHero`，
        ///   对话一结束它就是 null 了。
        /// </summary>
        private void RunMarriageDeferred(Hero spouse)
        {
            try
            {
                if (spouse == null || _targetHero == null) return;

                // ── 段 1：收拾界面与对话（下一帧就能做）──
                LeaveConversationBeforeMarriage();

                // ── 段 2：等场景退干净（⚠️ 婚礼过场还要等**大地图对话**退干净），再播过场 + 改归属 ──
                //    ⭐ `forCutscene: true` = 判据换成 `IsClearForCutscene()`。
                //    ⚠️ 不带这个参数就会重演  的崩溃：大地图对话期间 `ActiveState` 仍是 `MapState`
                //       ⇒ `IsSceneBusy()` 恒 false ⇒ 一步不等就在 84 毫秒后加载 `scn_cutscene_wedding` ⇒ 原生访问违例。
                MeritScreenHelper.RunWhenSceneClear("[婚配] 婚礼过场", () => RunMarriageStageTwo(spouse), 0, forCutscene: true);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.RunMarriageDeferred异常", ex); }
        }

        /// <summary>
        /// 段 2：**场景已退出之后**才跑的成婚主体（彩礼 → 过场 → `MarriageAction` → 配偶安置）。
        /// ⚠️ 由 `MeritScreenHelper.RunWhenSceneClear` 保证"`MissionState` 已不在栈顶"；
        ///   到上限仍未退也会照常执行（那边会留一行正面日志，绝不静默丢弃）。
        /// </summary>
        private void RunMarriageStageTwo(Hero spouse)
        {
            try
            {
                if (spouse == null || _targetHero == null) return;

                string detail;
                bool ok = SquireMarriageService.Marry(_targetHero, spouse, out detail);

                // ⚠️ `Marry` 只在**成功**时弹提示；失败时它只写日志并把原因塞进 `detail`
                //    ⇒ 这里必须把失败原因也显示出来（失败路径绝不静默）。
                if (!string.IsNullOrEmpty(detail)) ShowMessage(detail);

                MeritDebug.Log(SquireMarriageService.LogTag, string.Format("[婚配] 面板完成：{0}（{1}）",
                    ok ? "成功" : "失败", detail));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.RunMarriageStageTwo异常", ex); }
        }

        /// <summary>
        /// 成婚前的两步收尾：**① 收尾遭遇 → ② 结束对话**
        /// （维护者  实测：婚礼过场应当在**对话关闭之后**发生）。
        ///
        /// ⚠️⚠️ **顺序不能反**：收尾回调必须在**对话还活着**的时候调 ——
        ///   `SquireDialogCampaignBehavior.OnSquireConversationLeave()` 开头就读 `Hero.OneToOneConversationHero`，
        ///   对话一结束它就是 null 了。
        /// ⚠️ 为什么收尾不在这里自己写：两个对话的收尾**不一样**（侍从侧**没有**订阅 `ConversationEnded`，
        ///   只在每条 `close_window` 选项的 consequence 里手动收尾；附庸侧订阅了事件、且幂等）
        ///   ⇒ 一律交给各自的 behavior，面板不复制这套判据。
        /// ⚠️ `EndConversation()` 内部会派发 `CampaignEventDispatcher.OnConversationEnded`
        ///   ⇒ 附庸侧那条收尾事件会**再走一遍**（`FinishEncounterIfNeeded` 以 `PlayerEncounter.Current == null`
        ///   为判据，天然幂等，安全）。
        /// </summary>
        private void LeaveConversationBeforeMarriage()
        {
            // ⓪ ⭐  维护者实测：**从部队界面发起的对话**，成婚时部队界面还开着
            //    ⇒ 婚礼过场被压在它底下，玩家必须自己退到大地图才看得见。
            // ⭐⭐  深夜（维护者报「你连对话本身都没关闭」）：**先打「拦界面恢复」的标记，再关界面**。
            //   界面（`PartyState` / `ClanState`）一直躺在 GameState 栈里，对话只是盖在它上面的 `MissionState`；
            //   下面 ② 的 `EndConversation()` 一执行，引擎就会 Pop 掉 `MissionState` ⇒ **栈顶又轮回到那个界面**
            //   ⇒ 靠"事后关"永远慢一拍（实测只差 67ms）。打了标记之后，界面**被激活的那一帧**会被
            //   `MeritGameStateActivatePatch` 当场弹掉（玩家看不到）。
            //   ⚠️ 标记只生效**一次**且带 60 秒兜底 ⇒ 玩家之后自己开界面不受影响。
            MeritScreenHelper.MarkOurConversationEnded();

            // ⭐⭐  深夜（维护者再报：「结婚和分封都关闭了对话，但没有回到大地图，
            //    而是留在部队或者家族界面」）：原来这里**只关部队界面**，
            //    而对话也可能从**家族界面**（家族页点成员）发起 ⇒ 家族界面一直盖在大地图上。
            //    ⇒ 统一走 `MeritScreenHelper.CloseMapOverlays()`：**部队界面 + 家族界面都关**，
            //      内含幂等与失败日志（关不掉也绝不阻断成婚）。
            MeritScreenHelper.CloseMapOverlays();

            // ① 各自 behavior 的遭遇收尾
            try
            {
                if (_onBeforeMarriage != null)
                {
                    _onBeforeMarriage();
                    MeritDebug.Log(SquireMarriageService.LogTag, "[婚配] 成婚前收尾：已调用对话方自己的遭遇收尾");
                }
                else
                {
                    // ⚠️ 静默让位必须留痕（否则"遭遇没收拾"与"根本没收尾这回事"在日志里同形）
                    MeritModSubModule.LogInfo("[婚配] 成婚前收尾：调用方没有提供收尾回调（遭遇可能残留）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageCandidatePanelVM 成婚前遭遇收尾异常（仍会继续关对话）", ex);
            }

            // ② 真正结束对话
            try
            {
                ConversationManager cm = Campaign.Current != null ? Campaign.Current.ConversationManager : null;
                if (cm == null)
                {
                    MeritModSubModule.LogError("MarriageCandidatePanelVM 结束对话：拿不到 ConversationManager", null);
                    return;
                }
                if (!cm.IsConversationInProgress)
                {
                    MeritDebug.Log(SquireMarriageService.LogTag, "[婚配] 结束对话：当前没有进行中的对话，跳过");
                    return;
                }
                cm.EndConversation();
                // ⭐ 成功路径也留一行（`LogInfo` = 永远可见）：这行就是"过场为什么能独占屏幕"的证据
                MeritModSubModule.LogInfo("[婚配] 已结束对话（婚礼过场改在对话之外播放）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageCandidatePanelVM 结束对话异常", ex);
            }
        }

        private void ClosePanel()
        {
            // ⚠️ Manager 在 `MeritMod.UI` 命名空间（照抄 `SquireRecruitPrefPanelVM.ExecuteClose` 的写法）
            try { MeritMod.UI.MarriageCandidatePanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("MarriageCandidatePanelVM.ClosePanel异常", ex); }
        }

        private static void ShowMessage(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;
                InformationManager.DisplayMessage(new InformationMessage(text));
            }
            catch { }
        }

        // ═══════════════ 小工具（null-safe；不抛异常） ═══════════════

        private static string ResolveName(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
                if (!string.IsNullOrEmpty(h.StringId)) return h.StringId;
            }
            catch { }
            return "（无名）";
        }

        private static string ReadClan(Hero h)
        {
            try
            {
                if (h == null || h.Clan == null) return "无家族";
                if (h.Clan.Name != null) return h.Clan.Name.ToString();
                if (!string.IsNullOrEmpty(h.Clan.StringId)) return h.Clan.StringId;
            }
            catch { }
            return "（未知家族）";
        }

        /// <summary>⚠️ 用 `Clan.Kingdom`；**不能**用 `Clan.MapFaction`（它 = `Kingdom ?? this`，无王国时返回家族自己）。</summary>
        private static string ReadKingdom(Hero h)
        {
            try
            {
                if (h == null || h.Clan == null) return "无家族";
                Kingdom k = h.Clan.Kingdom;
                if (k == null) return "独立（无王国）";
                if (k.Name != null) return k.Name.ToString();
                if (!string.IsNullOrEmpty(k.StringId)) return k.StringId;
            }
            catch { }
            return "（未知王国）";
        }

        private static string ReadAge(Hero h)
        {
            try
            {
                if (h == null) return "未知";
                int age = (int)h.Age;
                if (h.IsChild) return string.Format("{0} 岁（未成年）", age);
                return string.Format("{0} 岁", age);
            }
            catch { }
            return "未知";
        }
    }
}
