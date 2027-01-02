using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using Helpers;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 士兵功勋面板主VM
    /// 顶部：部队选择下拉框（玩家部队/驻军）
    /// 左侧：老兵档案列表
    /// 右侧：炮灰批次列表
    /// </summary>
    public class MeritPanelVM : ViewModel
    {
        public static MeritPanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _forceSelector;
        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _veterans;
        private MBBindingList<VeteranItemVM> _batches;
        private MeritHistoryVM _history;
        private SurnamePanelVM _surnamePanel;
        private string _veteranCountText;
        private string _batchCountText;
        private string _globalStatsText;
        private VeteranItemVM _selectedVeteran;
        private string _currentLocationId;
        private int _veteranFilter; // 士兵状态: 0=存活, 1=阵亡, 2=遣散
        private int _sortMode; // 排序主键: 0战功 1击杀 2重大战功 3服役 4参战 5领军击杀 6领军战斗 7带队击杀 8带队次数

        // 晋升流程中间数据
        private string _pendingPrefix;
        private string _pendingSuffix;

        /// <summary>下拉框索引 → LocationId 映射</summary>
        private readonly List<string> _forceLocationIds = new List<string>();

        [DataSourceProperty]
        public CampaignOptionSelectorVM ForceSelector
        {
            get => _forceSelector;
            set { _forceSelector = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM FilterSelector
        {
            get => _filterSelector;
            set { _filterSelector = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public CampaignOptionSelectorVM SortSelector
        {
            get => _sortSelector;
            set { _sortSelector = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Veterans
        {
            get => _veterans;
            set { _veterans = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Batches
        {
            get => _batches;
            set { _batches = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public MeritHistoryVM History
        {
            get => _history;
            set { _history = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public SurnamePanelVM SurnamePanel
        {
            get => _surnamePanel;
            set { _surnamePanel = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string VeteranCountText
        {
            get => _veteranCountText;
            set { _veteranCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BatchCountText
        {
            get => _batchCountText;
            set { _batchCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string GlobalStatsText
        {
            get => _globalStatsText;
            set { _globalStatsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedVeteran
        {
            get => _selectedVeteran;
            set { _selectedVeteran = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSelectedVeteran)); NotifyActionStates(); }
        }

        private string _selectedBriefText = "";
        private string _selectedSkillsText = "";
        private string _selectedEquipmentText = "";
        private string _selectedAssignmentText = "";

        [DataSourceProperty]
        public string SelectedBriefText
        {
            get => _selectedBriefText;
            set { _selectedBriefText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string SelectedSkillsText
        {
            get => _selectedSkillsText;
            set { _selectedSkillsText = value; OnPropertyChanged(); }
        }

        private string _selectedSkillsLeftText = "";
        private string _selectedSkillsRightText = "";
        [DataSourceProperty]
        public string SelectedSkillsLeftText { get => _selectedSkillsLeftText; set { _selectedSkillsLeftText = value; OnPropertyChanged(); } }
        [DataSourceProperty]
        public string SelectedSkillsRightText { get => _selectedSkillsRightText; set { _selectedSkillsRightText = value; OnPropertyChanged(); } }

        [DataSourceProperty]
        public string SelectedEquipmentText
        {
            get => _selectedEquipmentText;
            set { _selectedEquipmentText = value; OnPropertyChanged(); }
        }

        /// <summary>选中者所属：兵种组 / 子组 / 职位（每行一项；普通士兵显示原兵种与提示）。</summary>
        [DataSourceProperty]
        public string SelectedAssignmentText
        {
            get => _selectedAssignmentText;
            set { _selectedAssignmentText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool HasSelectedVeteran => _selectedVeteran != null;

        private bool IsEditableSelection
        {
            get
            {
                VeteranRecord r = _selectedVeteran != null ? _selectedVeteran.Record : null;
                return r != null && r.IsAlive && !r.IsPromoted;
            }
        }

        /// <summary>选中态动作守卫：命令内守卫保持，按钮据这些只读属性自动启停（互斥项置灰）。</summary>
        [DataSourceProperty] public bool CanEnlist => IsEditableSelection && !_selectedVeteran.Record.IsRetainer;
        [DataSourceProperty] public bool CanRelease => IsEditableSelection && _selectedVeteran.Record.IsRetainer;
        [DataSourceProperty] public bool CanMoveGroup => CanRelease;
        [DataSourceProperty] public bool CanChangeCombatRole => CanRelease;
        [DataSourceProperty] public bool CanChangeTitle => IsEditableSelection;
        [DataSourceProperty] public bool CanPromote
        {
            get
            {
                if (!CanRelease) return false;
                try
                {
                    return _selectedVeteran.Record.MeritScore >= MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold;
                }
                catch { return false; }
            }
        }

        [DataSourceProperty] public bool IsRetainerSelected { get { VeteranRecord r = _selectedVeteran != null ? _selectedVeteran.Record : null; return r != null && r.IsRetainer; } }
        /// <summary>左详情视口高度：亲兵330（止于所属，装备靠滚动）；士兵/未选/其它380（当前装备整行完整可见）。</summary>
        [DataSourceProperty] public float DetailViewportHeight => IsRetainerSelected ? 330f : 390f;
        [DataSourceProperty] public bool IsEnlistDisabled => !CanEnlist;
        [DataSourceProperty] public bool IsReleaseDisabled => !CanRelease;
        [DataSourceProperty] public bool IsMoveGroupDisabled => !CanMoveGroup;
        [DataSourceProperty] public bool IsCombatRoleDisabled => !CanChangeCombatRole;
        [DataSourceProperty] public bool IsTitleDisabled => !CanChangeTitle;
        [DataSourceProperty] public bool IsPromoteDisabled => !CanPromote;

        private void NotifyActionStates()
        {
            OnPropertyChanged(nameof(HasSelectedVeteran));
            OnPropertyChanged(nameof(CanEnlist));
            OnPropertyChanged(nameof(CanRelease));
            OnPropertyChanged(nameof(CanMoveGroup));
            OnPropertyChanged(nameof(CanChangeCombatRole));
            OnPropertyChanged(nameof(CanChangeTitle));
            OnPropertyChanged(nameof(CanPromote));
            OnPropertyChanged(nameof(IsEnlistDisabled));
            OnPropertyChanged(nameof(IsReleaseDisabled));
            OnPropertyChanged(nameof(IsMoveGroupDisabled));
            OnPropertyChanged(nameof(IsCombatRoleDisabled));
            OnPropertyChanged(nameof(IsTitleDisabled));
            OnPropertyChanged(nameof(IsPromoteDisabled));
            OnPropertyChanged(nameof(IsRetainerSelected));
            OnPropertyChanged(nameof(DetailViewportHeight));
        }

        [DataSourceProperty]
        public bool HasVeterans => _veterans != null && _veterans.Count > 0;

        [DataSourceProperty]
        public bool HasBatches => _batches != null && _batches.Count > 0;

        [DataSourceProperty]
        public bool NoVeterans => !HasVeterans;

        [DataSourceProperty]
        public bool NoBatches => !HasBatches;

        public MeritPanelVM()
        {
            Current = this;
            Veterans = new MBBindingList<VeteranItemVM>();
            Batches = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            SurnamePanel = new SurnamePanelVM();
            _veteranFilter = 0; // 默认存活
            _selectedVeteran = null;

            // 打开面板时不执行对账，对账统一由部队面板关闭/读档时处理
            // 避免在CurrentSettlement为null时创建来源错误的批次

            LoadForces();
        }

        /// <summary>
        /// 加载部队选择列表：玩家部队 + 玩家拥有的城堡/城市驻军
        /// </summary>
        private void LoadForces()
        {
            _forceLocationIds.Clear();
            var forceNames = new List<string>();

            // 玩家部队
            _forceLocationIds.Add(MeritDataManager.PlayerPartyLocation);
            forceNames.Add("玩家部队");

            // 玩家封地驻军（v1.4.6中城镇和城堡都用Town类，GarrisonParty在Fief基类上）
            // ⚠️ 模块H：荣军院驻军建在**村庄**上，而村庄没有 Town（`Settlement.Town` 恒为 null）
            //    ⇒ 必须走 MeritHallGarrisonService.GetGarrison（扫 `Settlement.Parties` 里的
            //      `GarrisonPartyComponent`），否则荣军院驻军永远不出现在下拉框里
            //      （这就是「面板检测不到驻军」的根因）。
            try
            {
                var clan = Clan.PlayerClan;
                if (clan?.Settlements != null)
                {
                    foreach (var settlement in clan.Settlements)
                    {
                        if (settlement == null) continue;

                        MobileParty garrisonParty;
                        if (settlement.IsTown || settlement.IsCastle)
                        {
                            // 注意：Settlement.Party不是驻军，必须用Town.GarrisonParty
                            garrisonParty = settlement.Town?.GarrisonParty;
                        }
                        else
                        {
                            garrisonParty = MeritHallGarrisonService.GetGarrison(settlement);
                        }

                        // ⚠️ 村庄：没有驻军就不占下拉位（城镇保持原样，0 人也列出）。
                        //    这里**不能再 `continue`** —— 否则"没驻军但有巡逻队"的荣军院村庄，
                        //    巡逻队条目会被一起跳过。
                        if (garrisonParty != null || settlement.IsTown || settlement.IsCastle)
                        {
                            int garrisonCount = garrisonParty?.MemberRoster?.TotalManCount ?? 0;
                            string name = string.Format("{0}（驻军{1}）",
                                settlement.Name?.ToString() ?? settlement.StringId, garrisonCount);

                            _forceLocationIds.Add(settlement.StringId);
                            forceNames.Add(name);
                        }

                        // 【荣军院巡逻队】与驻军同村庄，但位置ID**独立**（`meritescort:` 前缀），
                        // 所以单占一个下拉条目 —— 不这样处理的话玩家在面板里看不出还有一支巡逻队。
                        try
                        {
                            MobileParty escortParty = MeritHallEscortService.GetEscort(settlement);
                            if (escortParty != null)
                            {
                                int escortCount = escortParty.MemberRoster?.TotalManCount ?? 0;
                                _forceLocationIds.Add(MeritDataManager.GetEscortLocationId(settlement.StringId));
                                forceNames.Add(string.Format("{0}（护民队{1}）",
                                    settlement.Name?.ToString() ?? settlement.StringId, escortCount));
                            }
                        }
                        catch (Exception exEscort)
                        {
                            MeritModSubModule.LogError("MeritPanelVM.LoadForces巡逻队条目异常", exEscort);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces异常", ex);
            }

            // 【藏兵洞】纯数据仓库，不依附任何定居点 ⇒ 单独列一个条目。
            // 受 MCM「基础功能/开发者选项/作弊 → 启用藏兵洞」开关控制：关着就不占下拉位。
            try
            {
                if (MeritModSettings.Instance != null && MeritModSettings.Instance.EnableHideout)
                {
                    int hideoutCount = 0;
                    try { hideoutCount = MeritHideoutManager.GetRoster().TotalManCount; } catch { }
                    _forceLocationIds.Add(MeritHideoutManager.HideoutLocation);
                    forceNames.Add(string.Format("藏兵洞（{0}人）", hideoutCount));
                }
            }
            catch (Exception exHideout)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces藏兵洞条目异常", exHideout);
            }

            // 玩家家族中由同伴/侍从带领的独立部队 + 已覆灭但留有档案的部队
            var listedClanLocs = new HashSet<string>();
            try
            {
                // 全局遍历并用 IsPlayerClanLedParty 过滤，兼容1.2-1.5（旧版本Clan无Parties）
                foreach (var mp in MobileParty.All)
                {
                    if (mp == null || !MeritDataManager.IsPlayerClanLedParty(mp)) continue;
                    Hero leader = MeritDataManager.ResolveClanPartyLeader(mp);
                    if (leader == null) continue;
                    // 面板只列侍从带队部队；同伴/封臣带队仅后台私下统计，不在功勋面板显示
                    if (!SquireManager.IsSquire(leader)) continue;
                    string loc = MeritDataManager.GetClanPartyLocationId(leader);
                    if (loc == null || listedClanLocs.Contains(loc)) continue;
                    listedClanLocs.Add(loc);
                    int manCount = mp.MemberRoster?.TotalManCount ?? 0;
                    forceNames.Add(string.Format("{0}的部队（{1}人）",
                        leader.Name?.ToString() ?? leader.StringId, manCount));
                    _forceLocationIds.Add(loc);
                }

                // 已覆灭（部队不存在）但档案中仍有记录 → 保留供查看阵亡纪念
                foreach (string loc in MeritDataManager.GetAllClanPartyLocationIds())
                {
                    if (listedClanLocs.Contains(loc)) continue;
                    listedClanLocs.Add(loc);
                    if (MeritDataManager.FindClanPartyByLocation(loc) != null) continue;
                    string leaderId = loc.Substring(MeritDataManager.ClanPartyLocPrefix.Length);
                    // 已覆灭纪念同样只保留侍从带队部队
                    if (!SquireManager.IsSquireId(leaderId)) continue;
                    var deadLeader = Hero.FindFirst(h => h != null && h.StringId == leaderId);
                    string dn = deadLeader != null ? (deadLeader.Name?.ToString() ?? leaderId) : leaderId;
                    forceNames.Add(string.Format("{0}的部队（已覆灭）", dn));
                    _forceLocationIds.Add(loc);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.LoadForces家族部队异常", ex);
            }

            // 创建原生下拉选择器
            ForceSelector = new CampaignOptionSelectorVM(forceNames, 0, OnForceSelected);

            // 士兵状态筛选下拉框（存活/阵亡/遣散）；左右两栏再按老兵/炮灰天然分列
            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活", "阵亡", "已遣散" }, 0, OnFilterSelected);

            // 排序下拉：覆盖全部统计属性，默认按战功
            SortSelector = new CampaignOptionSelectorVM(new List<string> {
                "按战功", "按击杀", "按重大战功", "按服役", "按参战",
                "按领军击杀", "按领军战斗", "按带队击杀", "按带队次数"
            }, 0, OnSortSelected);

            // 默认选中玩家部队
            _currentLocationId = _forceLocationIds[0];
            RefreshLists(_currentLocationId);
        }

        /// <summary>
        /// 下拉框选择变化回调
        /// </summary>
        private void OnForceSelected(SelectorVM<SelectorItemVM> selector)
        {
            int index = selector.SelectedIndex;
            if (index >= 0 && index < _forceLocationIds.Count)
            {
                _currentLocationId = _forceLocationIds[index];
                _selectedVeteran = null;
                OnPropertyChanged(nameof(HasSelectedVeteran));
                RefreshLists(_currentLocationId);
            }
        }

        /// <summary>
        /// 老兵筛选下拉框变化回调
        /// </summary>
        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _veteranFilter = selector.SelectedIndex;
            _selectedVeteran = null;
            OnPropertyChanged(nameof(HasSelectedVeteran));
            RefreshLists(_currentLocationId);
        }

        /// <summary>排序下拉变化回调</summary>
        private void OnSortSelected(SelectorVM<SelectorItemVM> selector)
        {
            _sortMode = selector.SelectedIndex;
            RefreshLists(_currentLocationId);
        }

        /// <summary>按当前排序模式排序（主键降序，战功、击杀依次兜底，保证稳定）</summary>
        private System.Collections.Generic.IEnumerable<VeteranRecord> ApplySort(System.Collections.Generic.IEnumerable<VeteranRecord> src)
        {
            System.Func<VeteranRecord, int> key;
            switch (_sortMode)
            {
                case 1: key = v => v.TotalKills; break;
                case 2: key = v => v.GreatMeritCount; break;   // 重大战功 = 斩将+先登+陷阵+夺旗（与界面口径、VeteranRecord.GreatMeritCount 一致）
                case 3: key = v => v.ServiceDays; break;
                case 4: key = v => v.BattleCount; break;
                case 5: key = v => v.LeadKills; break;
                case 6: key = v => v.LeadBattleCount; break;
                case 7: key = v => v.CaptainKills; break;
                case 8: key = v => v.CaptainBattleCount; break;
                default: key = v => v.MeritScore; break;
            }
            return src.OrderByDescending(key)
                      .ThenByDescending(v => v.MeritScore)
                      .ThenByDescending(v => v.TotalKills);
        }

        /// <summary>
        /// 按位置和筛选条件刷新老兵和批次列表
        /// </summary>
        private void RefreshLists(string locationId)
        {
            Veterans.Clear();
            Batches.Clear();
            _selectedVeteran = null;
            RefreshSelectedDetail();

            try
            {
                // 士兵状态: 0=存活, 1=阵亡(DeathDay), 2=遣散(DismissDay)
                System.Func<VeteranRecord, bool> stateMatch = _veteranFilter == 1
                    ? (v => v.IsDead)
                    : (_veteranFilter == 2 ? (v => v.IsDismissed) : (System.Func<VeteranRecord,bool>)(v => v.IsAlive));
                var allRecords = ApplySort(MeritDataManager.Veterans
                    .Where(v => v.LocationId == locationId)
                    .Where(stateMatch)
                    .Where(v => !v.IsPromoted))
                    .ToList();

                var retainerList = allRecords.Where(v => v.IsRetainer).ToList();
                var soldierList = allRecords.Where(v => !v.IsRetainer).ToList();

                // 左栏：亲兵按四兵种组 + 小组分组（组标题行 / 小组标题行；无成员的小组不显示）
                foreach (var roleId in MeritMod.Retainer.RetainerConstants.RoleIds)
                {
                    var inRole = retainerList.Where(v => (MeritMod.Retainer.RetainerPoolService.NormalizeRole(v.RetainerRole) ?? MeritMod.Retainer.RetainerConstants.RoleInfantry) == roleId).ToList();
                    if (inRole.Count == 0) continue;
                    Veterans.Add(new VeteranItemVM(MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(roleId)));
                    var knownSquadIds = new System.Collections.Generic.HashSet<string>();
                    List<MeritMod.Retainer.RetainerSquad> squads = null;
                    try { squads = MeritMod.Retainer.RetainerGroupService.GetSquads(roleId); } catch { }
                    if (squads != null)
                    {
                        for (int si = 0; si < squads.Count; si++)
                        {
                            var sq = squads[si];
                            if (sq == null || string.IsNullOrEmpty(sq.Id)) continue;
                            knownSquadIds.Add(sq.Id);
                            var members = inRole.Where(v => string.Equals(MeritMod.Retainer.RetainerGroupService.GetEffectiveSquadId(v), sq.Id, StringComparison.Ordinal)).ToList();
                            if (members.Count == 0) continue;
                            Veterans.Add(new VeteranItemVM(string.Format("  · {0}", string.IsNullOrEmpty(sq.Name) ? "小组" : sq.Name)));
                            foreach (var vet in members)
                            {
                                var character = GetCharacterObject(vet.TroopId);
                                if (character != null) Veterans.Add(new VeteranItemVM(vet, character));
                            }
                        }
                    }
                }

                // 右栏：普通士兵无兵种折叠组头，按 ApplySort 后的顺序直接扁平列出（批次 ②）
                foreach (var vet in soldierList)
                {
                    var character = GetCharacterObject(vet.TroopId);
                    if (character != null) Batches.Add(new VeteranItemVM(vet, character));
                }

                // 默认选中：左栏亲兵第一个真实项优先；否则右栏第一个真实项（跳过标题行）
                var firstVet = Veterans.FirstOrDefault(x => x != null && !x.IsHeader);
                if (firstVet != null) SelectVeteran(firstVet);
                else
                {
                    var firstBat = Batches.FirstOrDefault(x => x != null && !x.IsHeader);
                    if (firstBat != null) SelectVeteran(firstBat);
                }

                string filterLabel = _veteranFilter == 1 ? "阵亡" : (_veteranFilter == 2 ? "已遣散" : "存活");
                VeteranCountText = string.Format("亲兵（{0}）", filterLabel);
                BatchCountText = string.Format("士兵（{0}）", filterLabel);
                GlobalStatsText = string.Format("历经战事 {0}  |  招募 {1}  |  阵亡 {2}  |  遣散 {3}",
                    MeritDataManager.TotalBattles, MeritDataManager.TotalRecruited,
                    MeritDataManager.TotalKilled, MeritDataManager.TotalDismissed);
                OnPropertyChanged(nameof(HasVeterans));
                OnPropertyChanged(nameof(HasBatches));
                OnPropertyChanged(nameof(NoVeterans));
                OnPropertyChanged(nameof(NoBatches));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelVM.RefreshLists异常", ex);
            }
        }

        /// <summary>
        /// 重刷两栏，并把选中项**保持在同一条档案上**（任命 / 撤销职位后调用）。
        ///
        /// ⚠️ 不能直接调 `RefreshLists`：它会清空选中并默认选中第一个老兵 ⇒ 玩家授完衔就"跳"到别人身上。
        /// ⚠️ 找不到就直接放开选中（可能是"位置 / 生死"筛选把他挡在外面了），并留一行可检索日志 ——
        ///    失败路径绝不静默。
        /// </summary>
        private void RefreshListsKeepingSelection(VeteranRecord record)
        {
            try
            {
                RefreshLists(_currentLocationId);
                if (record == null) return;

                var again = Veterans.FirstOrDefault(x => x != null && ReferenceEquals(x.Record, record));
                bool inVeteranColumn = again != null;
                if (again == null)
                    again = Batches.FirstOrDefault(x => x != null && ReferenceEquals(x.Record, record));

                if (again != null)
                {
                    SelectVeteran(again);
                    MeritDebug.Log("职位", string.Format("[职位] 任命后已重刷分栏：{0} | 现在位于「{1}」栏",
                        MeritCombatRoleService.DescribeVeteran(record),
                        inVeteranColumn ? "亲兵" : "士兵"));
                }
                else
                {
                    MeritDebug.Log("职位", string.Format("[职位] 任命后重刷分栏：{0} | 不在当前筛选内（位置或生死筛选把他挡在外面）",
                        MeritCombatRoleService.DescribeVeteran(record)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RefreshListsKeepingSelection异常", ex);
            }
        }

        /// <summary>
        /// 选中一个老兵（点击条目时调用）
        /// </summary>
        public void SelectVeteran(VeteranItemVM veteran)
        {
            if (veteran == null || veteran.IsHeader) return;
            if (_selectedVeteran != null)
                _selectedVeteran.IsSelected = false;

            SelectedVeteran = veteran;

            if (_selectedVeteran != null)
                _selectedVeteran.IsSelected = true;
            RefreshSelectedDetail();
        }

        /// <summary>选中详情：亲兵显示 8 项技能 + 兵种组/小组/职位/12 槽装备；普通士兵显示战功摘要</summary>
        private void RefreshSelectedDetail()
        {
            try
            {
                var record = _selectedVeteran != null ? _selectedVeteran.Record : null;
                if (record == null) { SelectedBriefText = ""; SelectedSkillsText = ""; SelectedSkillsLeftText = ""; SelectedSkillsRightText = ""; SelectedAssignmentText = ""; SelectedEquipmentText = ""; NotifyActionStates(); return; }
                string origin = string.IsNullOrEmpty(record.OriginText) ? "未知" : record.OriginText.Trim();
                if (origin.StartsWith("在")) origin = origin.Substring(1);
                if (origin.EndsWith("招募")) origin = origin.Substring(0, origin.Length - 2).TrimEnd();
                if (string.IsNullOrEmpty(origin)) origin = "未知";
                // 可读性改造：每个分区在 prefab 里有独立小标题与分隔线；服役天数单独一行，避免「服役 13 天」在窄列折行。
                SelectedBriefText = string.Format("战功 {0}   击杀 {1}   受伤 {2}   巨大战功 {3}\n招募于 {4}\n服役 {5} 天",
                    record.MeritScore, record.TotalKills, record.WoundCount, record.GreatMeritCount, origin, record.ServiceDays);
                if (!record.IsRetainer)
                {
                    SelectedSkillsText = "尚未编为亲兵，暂无战斗技能数据。";
                    SelectedSkillsLeftText = "尚未编为亲兵，暂无战斗技能数据。";
                    SelectedSkillsRightText = "";
                    string troopName = "";
                    try { var troopObj = GetCharacterObject(record.TroopId); if (troopObj != null && troopObj.Name != null) troopName = troopObj.Name.ToString(); } catch { }
                    if (string.IsNullOrEmpty(troopName)) troopName = string.IsNullOrEmpty(record.TroopId) ? "未知兵种" : record.TroopId;
                    SelectedAssignmentText = "原兵种：" + troopName + "\n尚未编入兵种组 / 子组";
                    NotifyActionStates();
                    SelectedEquipmentText = "尚未编入亲兵，暂无装备配置。";
                    return;
                }
                var sb = new System.Text.StringBuilder();
                var sbLeft = new System.Text.StringBuilder();
                var sbRight = new System.Text.StringBuilder();
                int skillCount = MeritMod.Retainer.RetainerConstants.BattleSkillIds.Length;
                int half = (skillCount + 1) / 2;
                for (int i = 0; i < skillCount; i++)
                {
                    string skillId = MeritMod.Retainer.RetainerConstants.BattleSkillIds[i];
                    int lv = 0;
                    float eff = 1f;
                    try { lv = MeritMod.Retainer.RetainerProgression.GetLevel(record, skillId); eff = MeritMod.Retainer.RetainerProgression.GetEfficiency(lv); } catch { }
                    string nm = skillId;
                    try { var sk = Game.Current != null && Game.Current.ObjectManager != null ? Game.Current.ObjectManager.GetObject<TaleWorlds.Core.SkillObject>(skillId) : null; if (sk != null && sk.Name != null) nm = sk.Name.ToString(); } catch { }
                    int pct = (int)System.Math.Round(eff * 100f);
                    if (i > 0) sb.Append("\n");
                    sb.AppendFormat("· {0}   {1} 级   效率 {2}%", nm, lv, pct);
                    var target = i < half ? sbLeft : sbRight;
                    if (target.Length > 0) target.Append("\n");
                    target.AppendFormat("·{0}  {1}级  {2}%", nm, lv, pct);
                }
                SelectedSkillsText = sb.ToString();
                SelectedSkillsLeftText = sbLeft.ToString();
                SelectedSkillsRightText = sbRight.ToString();

                string roleName = "";
                try { roleName = MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(record.RetainerRole); } catch { }
                string squadName = "";
                try { var sq = MeritMod.Retainer.RetainerGroupService.GetSquad(MeritMod.Retainer.RetainerGroupService.GetEffectiveSquadId(record)); if (sq != null) squadName = sq.Name ?? ""; } catch { }
                string title = "";
                try { var kind = MeritCombatRoleService.GetKind(record); if (kind != null) title = kind.Name ?? ""; } catch { }
                SelectedAssignmentText = string.Format("兵种组：{0}\n子组：{1}\n职位：{2}",
                    string.IsNullOrEmpty(roleName) ? "未分组" : roleName,
                    string.IsNullOrEmpty(squadName) ? "未分组" : squadName,
                    string.IsNullOrEmpty(title) ? "未任命" : title);
                // 界面只列显示槽（武器1~4 + 头/身/腿/手/披风 + 马/马具）；原生 ExtraWeaponSlot(4) 不在界面显示（数据/自动配装仍保留）
                var eb = new System.Text.StringBuilder();
                foreach (TaleWorlds.Core.EquipmentIndex slotIdx in MeritMod.Retainer.RetainerEquipmentService.DisplaySlotOrder)
                {
                    string itemName = "";
                    try
                    {
                        var slot = MeritMod.Retainer.RetainerEquipmentService.GetEquippedSlot(record, slotIdx);
                        if (slot != null && !string.IsNullOrEmpty(slot.ItemId))
                        {
                            var it = MeritMod.Retainer.RetainerPoolService.GetItemObject(slot.ItemId);
                            itemName = it != null && it.Name != null ? it.Name.ToString() : "物品无法解析";
                            if (slot.Locked) itemName += " [锁]";
                        }
                    }
                    catch { itemName = "物品无法解析"; }
                    if (eb.Length > 0) eb.Append("\n");
                    eb.AppendFormat("{0}: {1}", MeritMod.Retainer.RetainerEquipmentService.GetDisplaySlotName(slotIdx), string.IsNullOrEmpty(itemName) ? "空" : itemName);
                }
                SelectedEquipmentText = eb.ToString();
                NotifyActionStates();
            }
            catch (Exception ex)
            {
                SelectedSkillsText = "";
                SelectedAssignmentText = "";
                SelectedEquipmentText = "";
                MeritModSubModule.LogError("士兵功勋：选中详情刷新异常", ex);
            }
        }

        /// <summary>
        /// 显示选中老兵的履历（底部"履历"按钮）
        /// </summary>
        public void ExecuteShowHistory()
        {
            if (_selectedVeteran != null)
                History?.Show(_selectedVeteran);
        }

        /// <summary>
        /// 晋升选中老兵为侍从（底部"晋升"按钮）
        /// Phase 1a：输入前缀名 → 自动分配技能 → 创建Hero
        /// </summary>
        public void ExecutePromote()
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null || record.IsPromoted || !record.IsAlive)
            {
                InformationManager.DisplayMessage(new InformationMessage("该士兵无法晋升"));
                return;
            }
            if (!record.IsRetainer)
            {
                InformationManager.DisplayMessage(new InformationMessage("只有亲兵可以晋升，请先把普通士兵编为亲兵"));
                return;
            }
            if (record.LocationId != MeritDataManager.PlayerPartyLocation)
            {
                InformationManager.DisplayMessage(new InformationMessage("只有玩家部队中的亲兵才能晋升，请先取出到部队"));
                return;
            }
            // 【晋升门槛】士兵变 NPC（侍从/领主/同伴）一律需 1000 战功：不足直接弹提示，不进入称号输入流程
            if (record.MeritScore < MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold)
            {
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "战功不足：士兵变 NPC 需要 {0} 战功（当前 {1}）；不足不能晋升",
                    MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, record.MeritScore)));
                return;
            }

            try
            {
                string currentName = record.CustomName ?? "";
                var inquiryData = new TextInquiryData(
                    titleText: "晋升 · 称号",
                    text: string.Format("输入 {0} 的称号（最多 20 字）；下一步输入名字后缀，再选择追随身份（侍从 / 领主 / 同伴）。\n亲兵晋升继承 8 项熟练度与装备，不再用战功换奖励，战斗职位同时收回。（击杀:{1} 服役:{2}天）\n晋升需 {3} 战功（当前战功 {4}；任何身份（侍从/领主/同伴）都要达到，门槛不影响侍从等级判定）。",
                        record.DisplayName ?? record.TroopId, record.TotalKills, record.ServiceDays,
                        MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, record.MeritScore),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "下一步",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(OnPromoteNameConfirmed),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s != null && s.Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "称号不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: currentName
                );
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ExecutePromote异常", ex);
            }
        }

        /// <summary>编为亲兵（右栏士兵 → 左栏亲兵；买断费与上限由 RetainerService 判定）</summary>
        public void ExecuteEnlist()
        {
            try
            {
                if (_selectedVeteran == null) { InformationManager.DisplayMessage(new InformationMessage("先选一位士兵")); return; }
                var record = _selectedVeteran.Record;
                if (record == null) return;
                if (record.IsRetainer) { InformationManager.DisplayMessage(new InformationMessage("该士兵已经是亲兵")); return; }
                if (record.IsPromoted || !record.IsAlive) { InformationManager.DisplayMessage(new InformationMessage("该士兵无法编为亲兵")); return; }
                string reason;
                if (!MeritMod.Retainer.RetainerService.TryEnlist(record, out reason))
                {
                    InformationManager.DisplayMessage(new InformationMessage(reason ?? "编为亲兵失败"));
                    return;
                }
                string roleName = MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(record.RetainerRole);
                int cost = 0;
                try { var src = MeritMod.Retainer.RetainerService.GetCharacterObject(record.TroopId); if (src != null) cost = MeritMod.Retainer.RetainerService.GetEnlistCost(src); } catch { }
                InformationManager.DisplayMessage(new InformationMessage(string.Format("已编为亲兵：{0}（兵种组：{1}，费用 {2}）",
                    record.DisplayName ?? record.TroopId, string.IsNullOrEmpty(roleName) ? "?" : roleName, cost)));
                RefreshListsKeepingSelection(record);
            }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：编为亲兵异常", ex); }
        }

        /// <summary>批量面板提交后刷新士兵功勋主面板（批次 P3；由 BatchPromotePanelVM 调用）</summary>
        public void RefreshAfterBatchOperation()
        {
            try { RefreshLists(string.IsNullOrEmpty(_currentLocationId) ? MeritDataManager.PlayerPartyLocation : _currentLocationId); }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：批量后刷新异常", ex); }
        }

        /// <summary>批量编入：打开三合一自绘多选面板（Enlist 模式；核心提交在 BatchPromotePanelVM.ExecuteConfirm）</summary>
        public void ExecuteBatchEnlist()
        {
            try
            {
                if (MeritBatchService.IsRunning) { InformationManager.DisplayMessage(new InformationMessage("上一批还在处理中，请稍候")); return; }
                BatchPromotePanelManager.Open(BatchPromoteMode.Enlist);
            }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：打开批量编入面板异常", ex); }
        }

        /// <summary>放回原兵种（左栏亲兵 → 右栏士兵；熟练度保留、装备退回兵种组池）</summary>
        public void ExecuteRelease()
        {
            try
            {
                if (_selectedVeteran == null) { InformationManager.DisplayMessage(new InformationMessage("先选一位亲兵")); return; }
                var record = _selectedVeteran.Record;
                if (record == null || !record.IsRetainer) { InformationManager.DisplayMessage(new InformationMessage("只有亲兵可以放回原兵种")); return; }
                if (!record.IsAlive) { InformationManager.DisplayMessage(new InformationMessage("已阵亡或遣散的亲兵不能放回原兵种")); return; }
                if (record.IsPromoted) { InformationManager.DisplayMessage(new InformationMessage("已晋升亲兵不能放回原兵种")); return; }
                if (record.LocationId != MeritDataManager.PlayerPartyLocation) { InformationManager.DisplayMessage(new InformationMessage("只有玩家主队中的在役亲兵可以放回原兵种")); return; }
                string name = record.DisplayName ?? record.TroopId;
                InformationManager.ShowInquiry(new InquiryData("放回原兵种",
                    string.Format("确定将 {0} 放回原兵种？亲兵熟练度保留；身上装备退回所属兵种组池。", name),
                    true, true, "确认放回", "取消",
                    new Action(() =>
                    {
                        try
                        {
                            string reason;
                            if (MeritMod.Retainer.RetainerService.TryRelease(record, out reason))
                            {
                                InformationManager.DisplayMessage(new InformationMessage("已放回原兵种：" + name));
                                RefreshListsKeepingSelection(record);
                            }
                            else InformationManager.DisplayMessage(new InformationMessage(reason ?? "放回失败"));
                        }
                        catch (Exception ex2) { MeritModSubModule.LogError("士兵功勋：放回原兵种回调异常", ex2); }
                    }),
                    new Action(() => { })), false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：放回原兵种异常", ex); }
        }

        /// <summary>批量放回：打开三合一自绘多选面板（Release 模式；核心提交仍走 RetainerService.TryReleaseBatch 安全快照/装备入池回滚）</summary>
        public void ExecuteBatchRelease()
        {
            try
            {
                if (MeritBatchService.IsRunning) { InformationManager.DisplayMessage(new InformationMessage("上一批还在处理中，请稍候")); return; }
                BatchPromotePanelManager.Open(BatchPromoteMode.Release);
            }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：打开批量放回面板异常", ex); }
        }

        private List<VeteranRecord> GetBatchReleaseCandidates()
        {
            var result = new List<VeteranRecord>();
            if (Veterans == null || MeritDataManager.Veterans == null) return result;
            var currentRecords = new Dictionary<string, VeteranRecord>(StringComparer.Ordinal);
            foreach (var record in MeritDataManager.Veterans)
                if (record != null && !string.IsNullOrEmpty(record.InstanceId)) currentRecords[record.InstanceId] = record;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Veterans)
            {
                var visible = row != null ? row.Record : null;
                VeteranRecord record;
                if (visible == null || string.IsNullOrEmpty(visible.InstanceId)
                    || !seen.Add(visible.InstanceId) || !currentRecords.TryGetValue(visible.InstanceId, out record)) continue;
                if (!record.IsAlive || record.IsPromoted || !record.IsRetainer
                    || record.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                result.Add(record);
            }
            return result;
        }

        /// <summary>移组（亲兵 → 四兵种组 / 已有小组）</summary>
        public void ExecuteMoveGroup()
        {
            try
            {
                if (_selectedVeteran == null) { InformationManager.DisplayMessage(new InformationMessage("先选一位亲兵")); return; }
                var record = _selectedVeteran.Record;
                if (record == null || !record.IsRetainer || !record.IsAlive || record.IsPromoted) { InformationManager.DisplayMessage(new InformationMessage("只有未晋升的在役亲兵可以移组")); return; }
                var elements = new List<InquiryElement>();
                MeritMod.Retainer.RetainerGroupService.EnsureDefaultSquads(); // 极端旧档某兵种无小组时先兜底默认组（批次 ③）
                string[] roleIds = MeritMod.Retainer.RetainerGroupService.GetRoleIds();
                for (int i = 0; i < roleIds.Length; i++)
                {
                    string role = roleIds[i];
                    string roleName = MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(role);
                    List<MeritMod.Retainer.RetainerSquad> squads = MeritMod.Retainer.RetainerGroupService.GetSquads(role);
                    for (int j = 0; j < squads.Count; j++)
                    {
                        var sq = squads[j];
                        if (sq == null || string.IsNullOrEmpty(sq.Id)) continue;
                        elements.Add(new InquiryElement(role + "|" + sq.Id, roleName + " / " + (string.IsNullOrEmpty(sq.Name) ? "小组" : sq.Name), null));
                    }
                }
                if (elements.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("当前没有可用的小组，无法移组")); return; }
                string display = record.DisplayName ?? record.TroopId;
                var data = new MultiSelectionInquiryData("移组", "为 " + display + " 选择兵种组或小组：", elements, true, 1, 1, "确定", "取消",
                    new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string id = chosen[0].Identifier as string;
                            if (string.IsNullOrEmpty(id)) return;
                            string[] parts = id.Split('|');
                            string role = parts.Length > 0 ? parts[0] : null;
                            string squadId = parts.Length > 1 ? parts[1] : null;
                            // 只接受真实存在的小组 id；空/未知一律拒绝（不再提供「未分组」入口）
                            if (string.IsNullOrEmpty(role) || string.IsNullOrEmpty(squadId))
                            {
                                InformationManager.DisplayMessage(new InformationMessage("请选择一个有效小组"));
                                return;
                            }
                            List<MeritMod.Retainer.RetainerSquad> validSquads = MeritMod.Retainer.RetainerGroupService.GetSquads(role);
                            MeritMod.Retainer.RetainerSquad targetSquad = null;
                            for (int si = 0; si < validSquads.Count; si++)
                            {
                                var sq = validSquads[si];
                                if (sq != null && string.Equals(sq.Id, squadId, StringComparison.Ordinal)) { targetSquad = sq; break; }
                            }
                            if (targetSquad == null)
                            {
                                InformationManager.DisplayMessage(new InformationMessage("目标小组不存在或不属于该兵种组，移组已取消"));
                                return;
                            }
                            string reason;
                            if (!MeritMod.Retainer.RetainerGroupService.TryMoveMember(record, role, squadId, out reason))
                            {
                                InformationManager.DisplayMessage(new InformationMessage(reason ?? "移组失败"));
                                return;
                            }
                            InformationManager.DisplayMessage(new InformationMessage("已移动：" + display + " → " + MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(role) + " / " + (string.IsNullOrEmpty(targetSquad.Name) ? "小组" : targetSquad.Name)));
                            RefreshListsKeepingSelection(record);
                        }
                        catch (Exception ex2) { MeritModSubModule.LogError("士兵功勋：移组回调异常", ex2); }
                    }), null, "", false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("士兵功勋：移组异常", ex); }
        }

        /// <summary>
        /// 【批量晋升】打开自建面板（维护者要求用我们自己的面板，不用原生多选框）。
        /// 面板里勾选要晋升的人、选整批身份；称号仍走原生输入（与单个晋升第 1 步同一套）。
        /// </summary>
        public void ExecuteBatchPromote()
        {
            try
            {
                if (MeritBatchService.IsRunning)
                {
                    InformationManager.DisplayMessage(new InformationMessage("上一批还在处理中，请稍候"));
                    return;
                }
                BatchPromotePanelManager.Open(BatchPromoteMode.Promote);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ExecuteBatchPromote异常", ex);
            }
        }
        /// <summary>
        /// 晋升命名确认回调 → 打开装备选择面板
        /// </summary>
        private void OnPromoteNameConfirmed(string prefix)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                MeritDebug.Log("晋升", string.Format("用户确认晋升: 前缀={0}, 老兵={1}", prefix, record.TroopId));
                _pendingPrefix = prefix;
                _pendingSuffix = null;

                // 查找兵种模板，获取文化和性别
                var troopChar = SquirePromotionService.FindTroopTemplate(record.TroopId);
                // 文化取不到就留空 —— NameLibrary 会走 Outlaw 兜底，不要硬塞 empire
                string cultureId = troopChar?.Culture?.StringId ?? "";
                bool isFemale = NameLibrary.DetermineGender(troopChar);

                // 打开后缀命名面板（晋升流程第2步）
                SurnamePanel.OnConfirmCallback = OnSurnameConfirmed;
                SurnamePanel.OnCancelCallback = OnPromotionCancelled;
                SurnamePanel.Open(prefix, cultureId, isFemale, record.GivenName);
                MeritDebug.Log("晋升", string.Format("后缀面板已打开: 文化={0}, 性别={1}", cultureId, isFemale ? "女" : "男"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnPromoteNameConfirmed异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("晋升异常：" + ex.Message));
            }
        }

        /// <summary>
        /// 后缀命名确认 → 选择追随身份（0.7.0：亲兵晋升继承技能与装备，不再有装备选择/熟练度分配）
        /// </summary>
        private void OnSurnameConfirmed(string surname)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                _pendingSuffix = surname;
                MeritDebug.Log("晋升", string.Format("后缀确认: {0}", surname));

                bool squireOk = record.MeritScore >= MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold;
                string meritNeed = string.Format("（需 {0} 战功，当前 {1}）", MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, record.MeritScore);
                var elements = new List<InquiryElement>
                {
                    new InquiryElement("squire", "侍从 —— 私兵亲卫，由你一手培养，积累战功后可独立带队" + (squireOk ? "" : meritNeed), null, squireOk, squireOk ? null : "战功不足，暂不能晋升"),
                    new InquiryElement("lord", "领主 —— 家族封臣，交还原生逻辑自行发展" + (squireOk ? "" : meritNeed), null, squireOk, squireOk ? null : "战功不足，暂不能晋升"),
                    new InquiryElement("companion", "同伴 —— 原生同伴，占用同伴上限" + (squireOk ? "" : meritNeed), null, squireOk, squireOk ? null : "战功不足，暂不能晋升"),
                };
                string baseName = record.DisplayName ?? (GetCharacterObject(record.TroopId)?.Name?.ToString() ?? record.TroopId);
                var data = new MultiSelectionInquiryData(
                    titleText: "选择追随身份",
                    descriptionText: string.Format("{0} 将以何种身份追随你？侍从走本Mod亲卫体系；领主/同伴交还原生，本Mod不再接管。晋升不再发放战功奖励，亲兵战斗职位同时收回。\n（晋升需 {1} 战功，当前战功 {2}；任何身份（侍从/领主/同伴）都要达到，门槛不影响侍从等级判定。）", baseName, MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, record.MeritScore),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen != null && chosen.Count > 0 && chosen[0].Identifier is string id)
                        {
                            var ident = id == "lord" ? SquireManager.PromoteIdentity.Lord
                                      : id == "companion" ? SquireManager.PromoteIdentity.Companion
                                      : SquireManager.PromoteIdentity.Squire;
                            DoPromoteWithIdentity(ident);
                        }
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnSurnameConfirmed异常", ex);
            }
        }

        /// <summary>身份选定后真正执行建立</summary>
        private void DoPromoteWithIdentity(SquireManager.PromoteIdentity identity)
        {
            if (_selectedVeteran == null) return;
            var record = _selectedVeteran.Record;
            if (record == null) return;

            try
            {
                // 【晋升门槛】士兵变 NPC（侍从/领主/同伴）一律需 1000 战功（只是门槛，不影响侍从等级判定）；不足给提示
                if (record.MeritScore < MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold)
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format("战功不足：士兵变 NPC 需要 {0} 战功（当前 {1}）",
                        MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, record.MeritScore)));
                    return;
                }
                var hero = SquirePromotionService.PromoteVeteran(
                    record, _pendingPrefix, _pendingSuffix, null, null, identity);
                string identityName = SquireManager.GetIdentityName(identity);

                if (hero != null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0} 已晋升为{1}！", hero.Name, identityName)));
                    _selectedVeteran = null;
                    // 晋升侍从成功 → 马上要开感谢对话（原生对话要求 ActiveState=MapState）：连军务台一起收回地图，
                    // 不能只关子面板把全屏 MeritPanelScreen 留在顶层（那会挡住对话直到玩家手动关面板）。
                    MeritPanelScreenHost.CloseAllToMap();

                    if (identity == SquireManager.PromoteIdentity.Squire)
                    {
                        // 侍从：走感谢对话链（关面板->开侍从感谢对话，失败由OnTick紧急通道重试）
                        MeritDebug.Log("晋升", "侍从身份，启动感谢对话流程");
                        SquirePromotionService.SetPendingThanksHero(hero);
                        SquireFollowBehavior.TriggerPromotionThanksUrgent();
                        if (!SquireReportOpener.TryOpenConversationWithHeroInParty(hero))
                            MeritDebug.Log("晋升", "立即开对话失败，交由OnTick重试");
                        else { SquirePromotionService.ConsumePendingThanksHero(); MeritDebug.Log("晋升", "立即开对话成功"); }
                    }
                    else
                    {
                        // 领主/同伴：不进侍从体系，仅一句通用问候
                        MeritDebug.Log("晋升", identityName + "身份，通用问候，不接管");
                        InformationManager.DisplayMessage(new InformationMessage(
                            string.Format("{0}：老大，承蒙提拔为{1}，我必不负您！", hero.Name, identityName)));
                    }
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage("晋升失败，请查看日志"));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("DoPromoteWithIdentity异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("晋升异常：" + ex.Message));
            }
            finally
            {
                _pendingPrefix = null;
                _pendingSuffix = null;
            }
        }

        /// <summary>
        /// 晋升流程取消
        /// </summary>
        private void OnPromotionCancelled()
        {
            _pendingPrefix = null;
            MeritDebug.Log("晋升", "用户取消晋升流程");
        }

        /// <summary>
        /// 【战斗职位】按钮（维护者要求：拆成两个独立入口）。
        /// ⚠️ 与「头衔」**完全分开**：这里只管**战斗职位**（`MeritCombatRoleKind`：9 种、有战场效果、占「2 × 家族等级」名额）；
        ///    称呼那条线走「头衔」按钮（`MeritTitleNameUI`）。
        /// ⚠️ 判据与写入全在 `MeritCombatRolePickerUI` → `MeritCombatRoleService`（唯一写入口）。
        /// ⚠️ 已晋升为侍从的档案归「侍从档案」面板管 ⇒ 这里传 `allowPromoted: false` 挡住。
        /// </summary>
        public void ExecuteChangeCombatRole()
        {
            try
            {
                if (_selectedVeteran == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位士兵"));
                    return;
                }
                var record = _selectedVeteran.Record;
                if (record == null)
                {
                    MeritModSubModule.LogInfo("[职位] 战斗职位：选中项没有档案 ⇒ 忽略");
                    return;
                }
                if (!record.IsRetainer)
                {
                    InformationManager.DisplayMessage(new InformationMessage("战斗职位只属于亲兵：只有未晋升的在役亲兵可以任职"));
                    return;
                }
                MeritCombatRolePickerUI.Show(record, false, () =>
                {
                    _selectedVeteran.RefreshFromRecord();
                    RefreshListsKeepingSelection(record);
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("士兵功勋：战斗职位入口异常", ex);
            }
        }

        /// <summary>
        /// 【头衔】按钮（= 称呼）—— 口径改造后，**头衔只表示称谓**（`VeteranRecord.CustomName`）。
        /// ⚠️ 无战场效果、**不占名额**、与战斗职位**完全分开**；留空 = 清除称呼（战斗职位保留）。
        /// </summary>
        public void ExecuteChangeTitle()
        {
            try
            {
                if (_selectedVeteran == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位士兵"));
                    return;
                }
                var record = _selectedVeteran.Record;
                if (record == null)
                {
                    MeritModSubModule.LogInfo("[头衔] 改称呼：选中项没有档案 ⇒ 忽略");
                    return;
                }
                MeritTitleNameUI.Show(record, false, () =>
                {
                    _selectedVeteran.RefreshFromRecord();
                    RefreshListsKeepingSelection(record);
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("士兵功勋：头衔入口异常", ex);
            }
        }

        /// <summary>
        /// 显示老兵履历（兼容旧调用）
        /// </summary>
        public void ShowVeteranHistory(VeteranItemVM veteran)
        {
            History?.Show(veteran);
        }

        public void ExecuteClose()
        {
            MeritPanelManager.Close();
        }

        private static CharacterObject GetCharacterObject(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try
            {
                return Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
            }
            catch
            {
                return null;
            }
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
        }
    }
}
