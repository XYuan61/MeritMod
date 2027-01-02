using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Library;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Core.ViewModelCollection.Selector;

namespace MeritMod.UI
{
    /// <summary>调度台只保留选择与显示，所有动作交给共享服务与战团管理器。</summary>
    public class SquireCommandPanelVM : ViewModel
    {
        private string _selectedId;
        private string _selectedWarbandId;
        private string _selectedWarbandMemberId;
        private bool _isWarbandMode;
        private string _countText = "";
        private string _detailText = "请选择侍从";
        private string _feedbackText = "";
        private int _filterIndex;   // 0=全部侍从，1=带队侍从
        private CampaignOptionSelectorVM _filterSelector;
        private MBBindingList<SquireCommandItemVM> _squires = new MBBindingList<SquireCommandItemVM>();
        private MBBindingList<WarbandGroupVM> _warbandGroups = new MBBindingList<WarbandGroupVM>();
        private readonly HashSet<string> _expandedWarbands = new HashSet<string>(StringComparer.Ordinal);
        private bool _warbandDefaultExpandedDone;

        [DataSourceProperty] public MBBindingList<SquireCommandItemVM> Squires { get => _squires; set { _squires = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<WarbandGroupVM> WarbandGroups { get => _warbandGroups; set { _warbandGroups = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string CountText { get => _countText; set { _countText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string DetailText { get => _detailText; set { _detailText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { _feedbackText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public CampaignOptionSelectorVM FilterSelector { get => _filterSelector; set { _filterSelector = value; OnPropertyChanged(); } }

        [DataSourceProperty] public bool IsWarbandMode => _isWarbandMode;
        [DataSourceProperty] public bool IsSquireMode => !_isWarbandMode;
        [DataSourceProperty] public string PanelTitle => _isWarbandMode ? "战团调度台" : "侍从调度台";
        [DataSourceProperty] public string SwitchModeText => _isWarbandMode ? "切回：侍从队伍调度" : "切换：战团调度";

        // 生命周期按钮态（只读计算自当前选中侍从与独立部队；选中/刷新/切模式后 Notify）
        private SquireInfo SelectedCommandSquire => (_isWarbandMode || string.IsNullOrEmpty(_selectedId)) ? null : SquireManager.GetSquireByStringId(_selectedId);
        private MobileParty SelectedCommandParty
        {
            get
            {
                SquireInfo info = SelectedCommandSquire;
                if (info == null) return null;
                try { return SquireFollowBehavior.GetIndependentParty(info); } catch { return null; }
            }
        }
        private bool HasAliveSelectedSquire
        {
            get
            {
                SquireInfo info = SelectedCommandSquire;
                Hero h = info?.GetHero();
                return h != null && h.IsAlive && !h.IsPrisoner;
            }
        }
        [DataSourceProperty] public bool CanCreate => HasAliveSelectedSquire && SelectedCommandParty == null;
        [DataSourceProperty] public bool CanDisband => HasAliveSelectedSquire && SelectedCommandParty != null;
        [DataSourceProperty] public bool CanTroops => CanDisband;
        [DataSourceProperty] public bool CanEquipment => CanDisband;
        [DataSourceProperty] public bool CanFollow => CanDisband;
        [DataSourceProperty] public bool CanRecall => CanDisband;
        [DataSourceProperty] public bool CanCancel => CanDisband;
        [DataSourceProperty] public bool CanOrders => CanDisband;
        /// <summary>战团调动：仅要求当前选中侍从存活（不随未带队禁用；执行仍走 ExecuteSquireWarbandTransfer 原守卫）。</summary>
        [DataSourceProperty] public bool CanWarbandTransfer
        {
            get
            {
                SquireInfo info = SelectedCommandSquire;
                Hero h = info?.GetHero();
                return h != null && h.IsAlive;
            }
        }

        [DataSourceProperty] public bool IsCreateDisabled => !CanCreate;
        [DataSourceProperty] public bool IsDisbandDisabled => !CanDisband;
        [DataSourceProperty] public bool IsTroopsDisabled => !CanTroops;
        [DataSourceProperty] public bool IsEquipmentDisabled => !CanEquipment;
        [DataSourceProperty] public bool IsFollowDisabled => !CanFollow;
        [DataSourceProperty] public bool IsRecallDisabled => !CanRecall;
        [DataSourceProperty] public bool IsCancelDisabled => !CanCancel;
        [DataSourceProperty] public bool IsOrdersDisabled => !CanOrders;

        private void NotifyLifecycleProps()
        {
            foreach (string property in new[] {
                nameof(CanCreate), nameof(CanDisband), nameof(CanTroops), nameof(CanEquipment),
                nameof(CanFollow), nameof(CanRecall), nameof(CanCancel), nameof(CanOrders), nameof(CanWarbandTransfer),
                nameof(IsCreateDisabled), nameof(IsDisbandDisabled), nameof(IsTroopsDisabled), nameof(IsEquipmentDisabled),
                nameof(IsFollowDisabled), nameof(IsRecallDisabled), nameof(IsCancelDisabled), nameof(IsOrdersDisabled)
            }) OnPropertyChanged(property);
        }

        private string _menu = "Main";
        [DataSourceProperty] public bool IsMainMenu => _menu == "Main";
        [DataSourceProperty] public bool IsSquireMainMenu => !_isWarbandMode && _menu == "Main";
        [DataSourceProperty] public bool IsWarbandMainMenu => _isWarbandMode && _menu == "Main";
        [DataSourceProperty] public bool IsOrdersMenu => _menu == "Orders";
        [DataSourceProperty] public bool IsSquireOrdersMenu => !_isWarbandMode && _menu == "Orders";
        [DataSourceProperty] public bool IsWarbandOrdersMenu => _isWarbandMode && _menu == "Orders";
        [DataSourceProperty] public bool IsAttackMenu => _menu == "Attack";
        [DataSourceProperty] public bool IsDefenseMenu => _menu == "Defense";
        [DataSourceProperty] public bool IsRecruitMenu => _menu == "Recruit";
        [DataSourceProperty] public bool IsSubMenu => !IsMainMenu;
        [DataSourceProperty] public string MenuTitle =>
            IsMainMenu ? (_isWarbandMode ? "战团管理" : "侍从管理")
            : IsOrdersMenu ? "行动指令"
            : IsAttackMenu ? "进攻指令"
            : IsDefenseMenu ? "防守指令" : "募兵指令";

        private void NotifyMenuProps()
        {
            foreach (string property in new[] {
                nameof(IsWarbandMode), nameof(IsSquireMode), nameof(PanelTitle), nameof(SwitchModeText),
                nameof(IsMainMenu), nameof(IsSquireMainMenu), nameof(IsWarbandMainMenu),
                nameof(IsOrdersMenu), nameof(IsSquireOrdersMenu), nameof(IsWarbandOrdersMenu), nameof(IsAttackMenu), nameof(IsDefenseMenu), nameof(IsRecruitMenu),
                nameof(IsSubMenu), nameof(MenuTitle)
            }) OnPropertyChanged(property);
            NotifyLifecycleProps();
        }

        private void SetMenu(string menu)
        {
            _menu = menu;
            NotifyMenuProps();
        }

        public void ExecuteSwitchSquireMode()
        {
            if (!_isWarbandMode) return;
            _isWarbandMode = false;
            _menu = "Main";
            FeedbackText = "";
            NotifyMenuProps();
            Refresh();
        }

        public void ExecuteSwitchWarbandMode()
        {
            if (_isWarbandMode) return;
            _isWarbandMode = true;
            _menu = "Main";
            FeedbackText = "";
            NotifyMenuProps();
            Refresh();
        }

        public void ExecuteToggleWarbandMode()
        {
            if (_isWarbandMode) ExecuteSwitchSquireMode(); else ExecuteSwitchWarbandMode();
        }

        public void ExecuteOrders() { SetMenu("Orders"); }
        public void ExecuteAttackMenu() { SetMenu("Attack"); }
        public void ExecuteDefenseMenu() { SetMenu("Defense"); }
        public void ExecuteRecruitMenu() { SetMenu("Recruit"); }
        public bool GoBack()
        {
            if (IsMainMenu) return false;
            SetMenu(IsOrdersMenu ? "Main" : "Orders");
            return true;
        }
        public void ExecuteBack() { GoBack(); }

        public SquireCommandPanelVM()
        {
            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "全部侍从", "带队侍从" }, 0, OnFilterSelected);
            Refresh();
        }

        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _filterIndex = selector != null ? selector.SelectedIndex : 0;
            Refresh();
        }

        public Hero SelectedHero
        {
            get
            {
                if (_isWarbandMode)
                {
                    var wb = WarbandManager.FindById(_selectedWarbandId);
                    if (wb == null || string.IsNullOrEmpty(wb.LeaderHeroId)) return null;
                    return MeritDataManager.FindBoundHero(wb.LeaderHeroId);
                }
                return string.IsNullOrEmpty(_selectedId) ? null : SquireManager.GetSquireByStringId(_selectedId)?.GetHero();
            }
        }

        public void Refresh()
        {
            if (_isWarbandMode) RefreshWarbands();
            else RefreshSquires();
        }

        private void RefreshSquires()
        {
            try
            {
                var list = new MBBindingList<SquireCommandItemVM>();
                int total = 0;
                foreach (SquireInfo info in SquireManager.Squires.ToArray())
                {
                    Hero hero = info?.GetHero();
                    if (hero == null || !hero.IsAlive || !SquireManager.IsSquire(hero)) continue;
                    total++;

                    if (_filterIndex == 1 && SquireFollowBehavior.GetIndependentParty(info) == null) continue;
                    list.Add(new SquireCommandItemVM(info, Select));
                }
                Squires = list;
                if (string.IsNullOrEmpty(_selectedId) || !list.Any(x => x.HeroId == _selectedId))
                    _selectedId = list.FirstOrDefault()?.HeroId;
                CountText = string.Format("侍从 {0}/{1} 人 | 独立带队 {2}/{3} | 战团 {4} 支",
                    list.Count, total, SquireRank.GetCurrentSquirePartyCount(), SquireRank.GetSquirePartyCapacity(),
                    WarbandManager.Warbands.Count);
                Select(_selectedId);
            }
            catch (Exception ex) { MeritModSubModule.LogError("侍从调度刷新失败", ex); FeedbackText = "刷新失败，请查看运行日志"; }
        }

        private void RefreshWarbands()
        {
            try
            {
                WarbandManager.AuditAfterLoad();
                if (_warbandGroups != null)
                {
                    foreach (var g in _warbandGroups) { try { g?.OnFinalize(); } catch { } }
                }

                var groups = new MBBindingList<WarbandGroupVM>();
                int totalHealthyAll = 0;
                int totalPartiesAll = 0;

                if (string.IsNullOrEmpty(_selectedWarbandId) || WarbandManager.FindById(_selectedWarbandId) == null)
                    _selectedWarbandId = WarbandManager.Warbands.FirstOrDefault()?.WarbandId;

                if (!_warbandDefaultExpandedDone && !string.IsNullOrEmpty(_selectedWarbandId))
                {
                    _expandedWarbands.Add(_selectedWarbandId);
                    _warbandDefaultExpandedDone = true;
                }

                foreach (SquireWarband wb in WarbandManager.Warbands)
                {
                    if (wb == null) continue;

                    int h, w, lim, ap;
                    WarbandManager.GetStrengthSummary(wb, out h, out w, out lim, out ap);
                    totalHealthyAll += h;
                    totalPartiesAll += ap;

                    bool expanded = _expandedWarbands.Contains(wb.WarbandId);
                    groups.Add(new WarbandGroupVM(wb, expanded, _selectedWarbandId, _selectedWarbandMemberId,
                        SelectWarband, SelectWarbandMember));
                }
                WarbandGroups = groups;
                CountText = string.Format("战团编制 {0} 支 | 在阵总兵力 {1} 人（{2} 支带队）",
                    WarbandManager.Warbands.Count, totalHealthyAll, totalPartiesAll);
                UpdateWarbandDetail();
            }
            catch (Exception ex) { MeritModSubModule.LogError("战团调度刷新失败", ex); FeedbackText = "战团刷新失败，请查看运行日志"; }
        }

        private void Select(string id)
        {
            _selectedId = id;
            foreach (var item in Squires) item.IsSelected = item.HeroId == id;
            SquireInfo info = string.IsNullOrEmpty(id) ? null : SquireManager.GetSquireByStringId(id);
            Hero hero = info?.GetHero();
            if (hero == null) { DetailText = "没有可调度的侍从"; NotifyLifecycleProps(); return; }

            MobileParty party = SquireFollowBehavior.GetIndependentParty(info);
            int merit = SquireRank.GetSquireMerit(hero);
            int rank = SquireRank.GetRank(hero);
            string warbandDesc = WarbandManager.DescribeMembership(hero);

            string status = hero.IsPrisoner ? "被俘" : info.PendingRebuild ? "待重建" :
                !string.IsNullOrEmpty(info.StationedHallId) ? "荣军院驻留" : party == null ? "未独立带队" : SquirePartyBrain.GetStateShortText(info);
            string troops = party == null ? "兵力：无独立部队" : string.Format("兵力：健康 {0} / 伤兵 {1} / 上限 {2} | 俘虏：{3}/{4}",
                party.Party.NumberOfHealthyMembers, party.Party.NumberOfWoundedTotalMembers,
                party.Party.PartySizeLimit, party.PrisonRoster.TotalManCount, party.Party.PrisonerSizeLimit);
            string job = SquireRecruitPartyService.HasActiveJob(hero) ? "募兵任务 " + SquireRecruitPartyService.DescribeProgress(hero) :
                info.PartyMode == SquirePartyMode.Raid ? "待劫掠村庄 " + (info.RaidQueueIds?.Count ?? 0) :
                info.PartyMode == SquirePartyMode.Assassinate ? "斩首目标：" + (info.AssassinateTargetName ?? "未指定") : "无募兵/劫掠/斩首进度";

            DetailText = string.Format(
                "{0} · {1}\n战功：{2}    可带战团下属：{3} 名\n所属战团：{4}\n状态：{5}    自动募兵：{6}\n{7}\n{8}\n{9}",
                hero.Name, SquireRank.GetRankName(rank), merit, WarbandManager.GetCapacityForRank(rank), warbandDesc, status,
                info.AutoRecruit ? "开" : "关", troops, job,
                party == null ? "组建部队后可下达独立行动指令" : SquirePartyBrain.GetCommandSnapshot(party));
            NotifyLifecycleProps();
        }

        private void SelectWarband(string warbandId)
        {
            if (string.IsNullOrEmpty(warbandId)) return;
            _warbandDefaultExpandedDone = true;
            bool wasSelected = (_selectedWarbandId == warbandId && string.IsNullOrEmpty(_selectedWarbandMemberId));
            _selectedWarbandId = warbandId;
            _selectedWarbandMemberId = null;

            bool targetExpanded = true;
            if (wasSelected)
            {
                if (_expandedWarbands.Contains(warbandId))
                {
                    _expandedWarbands.Remove(warbandId);
                    targetExpanded = false;
                }
                else
                {
                    _expandedWarbands.Add(warbandId);
                    targetExpanded = true;
                }
            }
            else
            {
                _expandedWarbands.Add(warbandId);
                targetExpanded = true;
            }

            if (WarbandGroups != null)
            {
                foreach (var g in WarbandGroups)
                {
                    if (g == null) continue;
                    bool match = g.WarbandId == warbandId;
                    g.IsSelected = match;
                    if (match) g.IsExpanded = targetExpanded;
                    if (g.Members != null)
                    {
                        foreach (var m in g.Members)
                            if (m != null) m.IsSelected = false;
                    }
                }
            }
            UpdateWarbandDetail();
        }

        private void SelectWarbandMember(string warbandId, string heroId)
        {
            _selectedWarbandId = warbandId;
            _selectedWarbandMemberId = heroId;
            SyncWarbandSelectionVisual();
            UpdateWarbandDetail();
        }

        private void SyncWarbandSelectionVisual()
        {
            if (WarbandGroups == null) return;
            foreach (var g in WarbandGroups)
            {
                g.IsSelected = g.WarbandId == _selectedWarbandId;
                if (g.Members != null)
                {
                    foreach (var m in g.Members)
                        m.IsSelected = g.IsSelected && m.HeroId == _selectedWarbandMemberId;
                }
            }
        }

        private void UpdateWarbandDetail()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null)
            {
                DetailText = string.Format("当前尚未建立任何战团。\n\n点击「新建战团」创建一个永久战团番号，并任命侍从担任队长（当前容量 = 队长等级 × {0}）。",
                    MeritModSettings.WarbandCapacityMultiplierVal);
                return;
            }

            Hero leader = !string.IsNullOrEmpty(wb.LeaderHeroId) ? MeritDataManager.FindBoundHero(wb.LeaderHeroId) : null;
            int rank = leader != null ? SquireRank.GetRank(leader) : 0;
            int cap = WarbandManager.GetCapacity(wb);
            int subCount = wb.MemberHeroIds != null ? wb.MemberHeroIds.Count : 0;
            int healthy, wounded, limit, activeParties;
            WarbandManager.GetStrengthSummary(wb, out healthy, out wounded, out limit, out activeParties);

            MobileParty leaderParty = WarbandManager.GetLeaderParty(wb);
            string leaderLine = leader == null
                ? "队长：暂无（请点击「任命队长」指定，战团番号已保留）"
                : string.Format("队长：{0} · {1}（{2}）",
                    leader.Name, SquireRank.GetRankName(rank),
                    leaderParty != null ? ("独立带队中 " + leaderParty.Party.NumberOfHealthyMembers + "/" + leaderParty.Party.PartySizeLimit) : "未独立带队");

            string orderLine = leaderParty == null
                ? "战团动向：队长未独立带队"
                : "战团动向：" + SquirePartyBrain.GetCommandSnapshot(leaderParty);

            string recordLine = string.Format("番号战功：{0} 战 {1} 胜 | 累计杀敌 {2} | 累计战损 {3}",
                wb.TotalBattles, wb.TotalWins, wb.TotalKills, wb.TotalLosses);

            string recent = "近期战绩：暂无参战记录";
            if (wb.BattleRecords != null && wb.BattleRecords.Count > 0)
            {
                var lines = wb.BattleRecords.Take(2).Select(r => "  · " + r.ToDisplayText()).ToArray();
                recent = "近期战绩：\n" + string.Join("\n", lines);
            }

            DetailText = string.Format(
                "【{0}】（建团于 {1}）\n{2}\n编制容量：下属 {3}/{4} 名（容量=队长等级×系数" + MeritModSettings.WarbandCapacityMultiplierVal + (MeritModSettings.WarbandCheatMaxRankOn ? "，作弊满级生效中" : "") + "）\n总兵力：健康 {5} / 伤兵 {6} / 总上限 {7}（{8} 支活跃部队）\n{9}\n{10}\n{11}",
                wb.Name, MeritDataManager.FormatDay(wb.CreatedDay), leaderLine,
                subCount, cap, healthy, wounded, limit, activeParties,
                orderLine, recordLine, recent);
        }

        private void Order(string action)
        {
            Hero hero = SelectedHero;
            if (_isWarbandMode && hero == null)
            {
                FeedbackText = "请先为当前战团任命一名队长。";
                return;
            }
            string reason = SquireCommandService.GetBlockedReason(hero, action);
            if (!string.IsNullOrEmpty(reason)) { FeedbackText = reason; MeritModSubModule.LogInfo("[侍从调度] 未执行：" + action + " | " + reason); return; }
            bool ok = SquireCommandService.Execute(hero, action);
            FeedbackText = ok ? (_isWarbandMode ? "战团指令已下达给队长，全团协同执行。" : "指令已受理；目标选择取消时不改变原任务")
                : "指令未执行，请查看提示与运行日志";
            Refresh();
        }

        // ── 战团专属操作 ──

        public void ExecuteWbCreate()
        {
            try
            {
                var candidates = GetAliveSquires().Where(h => WarbandManager.GetWarbandByHero(h) == null).ToList();
                var opts = new List<SquirePickerOption>();
                opts.Add(new SquirePickerOption
                {
                    Id = "",
                    Title = "暂不指定队长",
                    KillText = "仅先建立战团番号，稍后再任命队长",
                    SubText = "空编制保留",
                    RightTopText = "容量 0",
                    RightBottomText = "可随时任命",
                    InitialSelected = candidates.Count == 0
                });
                foreach (Hero h in candidates)
                {
                    int rk = SquireRank.GetRank(h);
                    SquireInfo si = SquireManager.GetSquireByHero(h);
                    bool hasParty = si != null && SquireFollowBehavior.GetIndependentParty(si) != null;
                    opts.Add(new SquirePickerOption
                    {
                        Id = h.StringId,
                        PortraitHero = h,
                        Title = h.Name.ToString(),
                        KillText = string.Format("{0} · 战功 {1}", SquireRank.GetRankName(rk), SquireRank.GetSquireMerit(h)),
                        SubText = hasParty ? "当前已独立带队" : "主队中（任命后自动建队）",
                        RightTopText = string.Format("容量 {0} 名", WarbandManager.GetCapacityForRank(rk)),
                        RightBottomText = hasParty ? "带队中" : "自动建队"
                    });
                }

                SquirePickerPanelManager.Open(
                    "新建战团 · 选择队长",
                    "所有侍从均可担任战团队长（任命后将自动为其建立独立部队）；容量可在 MCM 调整。",
                    opts, 1, 1, "下一步（命名）",
                    selected =>
                    {
                        string hid = selected != null && selected.Count > 0 ? selected[0] : "";
                        Hero leader = !string.IsNullOrEmpty(hid) ? MeritDataManager.FindBoundHero(hid) : null;
                        string defName = leader != null ? (leader.Name + "战团") : ("第" + (WarbandManager.Warbands.Count + 1) + "战团");
                        SquireTitleInputManager.Open(defName, inputName =>
                        {
                            string err;
                            var created = WarbandManager.CreateWarband(inputName, leader, out err);
                            if (created != null)
                            {
                                _selectedWarbandId = created.WarbandId;
                                _expandedWarbands.Add(created.WarbandId);
                                FeedbackText = string.Format("已建立战团「{0}」。", created.Name);
                            }
                            else FeedbackText = err;
                            SquireCommandPanelManager.RefreshView();
                            SquireCommandPanelManager.RestoreFocus();
                        }, () => { SquireCommandPanelManager.RestoreFocus(); });
                    });
            }
            catch (Exception ex) { MeritModSubModule.LogError("ExecuteWbCreate异常", ex); }
        }

        public void ExecuteWbRename()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            SquireTitleInputManager.Open(wb.Name, newName =>
            {
                string err;
                FeedbackText = WarbandManager.RenameWarband(wb, newName, out err)
                    ? string.Format("战团已更名为「{0}」。", wb.Name)
                    : err;
                SquireCommandPanelManager.RefreshView();
                SquireCommandPanelManager.RestoreFocus();
            }, () => { SquireCommandPanelManager.RestoreFocus(); });
        }

        /// <summary>任免队长（复用自建人物选择小面板）</summary>
        public void ExecuteWbLeaderManage()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            var opts = new List<SquirePickerOption>();
            Hero curLeader = !string.IsNullOrEmpty(wb.LeaderHeroId) ? MeritDataManager.FindBoundHero(wb.LeaderHeroId) : null;
            if (curLeader != null)
            {
                opts.Add(new SquirePickerOption
                {
                    Id = "__STEPDOWN__",
                    PortraitHero = curLeader,
                    Title = "【卸任队长】" + curLeader.Name,
                    KillText = "保留战团番号与队员编制",
                    SubText = "卸任后队长位置空缺",
                    RightTopText = "当前队长",
                    RightBottomText = "卸任"
                });
            }
            foreach (Hero h in GetAliveSquires())
            {
                var cur = WarbandManager.GetWarbandByHero(h);
                if ((cur == null || cur == wb) && wb.LeaderHeroId != h.StringId)
                {
                    int rk = SquireRank.GetRank(h);
                    SquireInfo si = SquireManager.GetSquireByHero(h);
                    bool hasParty = si != null && SquireFollowBehavior.GetIndependentParty(si) != null;
                    opts.Add(new SquirePickerOption
                    {
                        Id = h.StringId,
                        PortraitHero = h,
                        Title = h.Name.ToString(),
                        KillText = string.Format("{0} · 战功 {1}", SquireRank.GetRankName(rk), SquireRank.GetSquireMerit(h)),
                        SubText = cur == wb ? "本战团现任队员" : (hasParty ? "独立编制（已带队）" : "独立编制（自动建队）"),
                        RightTopText = string.Format("容量 {0} 名", WarbandManager.GetCapacityForRank(rk)),
                        RightBottomText = "任命队长"
                    });
                }
            }
            if (opts.Count == 0) { FeedbackText = "没有可任命或卸任的侍从。"; return; }
            SquirePickerPanelManager.Open(
                wb.Name + " · 任免队长",
                string.Format("选择卸任当前队长（保留番号），或任命新队长（当前容量 = 有效等级 × {0}）：",
                    MeritModSettings.WarbandCapacityMultiplierVal),
                opts, 1, 1, "确认执行",
                selected =>
                {
                    if (selected == null || selected.Count == 0) return;
                    string id = selected[0];
                    string err;
                    if (id == "__STEPDOWN__")
                    {
                        FeedbackText = WarbandManager.RemoveMemberFromWarband(wb, curLeader, out err)
                            ? string.Format("{0} 已卸任「{1}」队长（战团番号保留）。", curLeader?.Name, wb.Name) : err;
                    }
                    else
                    {
                        Hero h = MeritDataManager.FindBoundHero(id);
                        FeedbackText = WarbandManager.SetLeader(wb, h, out err)
                            ? string.Format("已任命 {0} 为「{1}」队长。", h?.Name, wb.Name) : err;
                    }
                    Refresh();
                });
        }

        /// <summary>战团侍从调度（战团调度页：复用自建多选人员面板，勾选即调入/取消即调出）</summary>
        public void ExecuteWbRosterManage()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            if (string.IsNullOrEmpty(wb.LeaderHeroId))
            {
                FeedbackText = "请先为该战团任命队长，再调度下属侍从。";
                return;
            }
            int cap = WarbandManager.GetCapacity(wb);
            if (cap <= 0)
            {
                FeedbackText = string.Format("当前队长容量上限为 0（请提升队长等阶或调整 MCM 容量系数）。");
                return;
            }

            var opts = new List<SquirePickerOption>();
            var oldIds = new HashSet<string>(wb.MemberHeroIds ?? new List<string>(), StringComparer.Ordinal);
            foreach (Hero h in GetAliveSquires())
            {
                if (h.StringId == wb.LeaderHeroId) continue;
                var cur = WarbandManager.GetWarbandByHero(h);
                if (cur != null && cur != wb) continue; // 只列本团队员和空闲侍从；其他团的从各自团调出

                bool inThis = oldIds.Contains(h.StringId);
                SquireInfo si = SquireManager.GetSquireByHero(h);
                MobileParty mp = si != null ? SquireFollowBehavior.GetIndependentParty(si) : null;
                opts.Add(new SquirePickerOption
                {
                    Id = h.StringId,
                    PortraitHero = h,
                    Title = h.Name.ToString(),
                    KillText = string.Format("{0} · 战功 {1}", SquireRank.GetRankName(h), SquireRank.GetSquireMerit(h)),
                    SubText = inThis ? "当前在本战团（取消勾选可调出）" : "空闲侍从（勾选可放入战团并自动建队）",
                    RightTopText = mp == null ? "主队中" : string.Format("{0}/{1} 人", mp.Party.NumberOfHealthyMembers, mp.Party.PartySizeLimit),
                    RightBottomText = inThis ? "已在团" : "可调入",
                    InitialSelected = inThis
                });
            }

            if (opts.Count == 0)
            {
                FeedbackText = "当前没有可调度的侍从。";
                return;
            }

            SquirePickerPanelManager.Open(
                wb.Name + " · 战团侍从调度",
                string.Format("勾选要编入「{0}」的下属侍从，取消勾选则调出战团（上限 {1} 名）：", wb.Name, cap),
                opts, 0, cap, "确认调动",
                selected =>
                {
                    var newSet = new HashSet<string>(selected ?? new List<string>(), StringComparer.Ordinal);
                    int added = 0, removed = 0;
                    string lastErr = "";

                    foreach (string oid in oldIds)
                    {
                        if (!newSet.Contains(oid))
                        {
                            Hero mh = MeritDataManager.FindBoundHero(oid);
                            string err;
                            if (WarbandManager.RemoveMemberFromWarband(wb, mh, out err))
                            {
                                removed++;
                                if (_selectedWarbandMemberId == oid) _selectedWarbandMemberId = null;
                            }
                            else lastErr = err;
                        }
                    }
                    foreach (string nid in newSet)
                    {
                        if (!oldIds.Contains(nid))
                        {
                            Hero ah = MeritDataManager.FindBoundHero(nid);
                            string err;
                            if (WarbandManager.AddMember(wb, ah, out err)) added++;
                            else lastErr = err;
                        }
                    }

                    if (added > 0) _expandedWarbands.Add(wb.WarbandId);
                    FeedbackText = (added > 0 || removed > 0)
                        ? string.Format("「{0}」调动完成：编入 {1} 名、调出 {2} 名。", wb.Name, added, removed)
                        : (!string.IsNullOrEmpty(lastErr) ? lastErr : "未作成员变动。");
                    Refresh();
                });
        }

        /// <summary>整备选中成员（不切回侍从页，直接对当前选中成员或队长执行建队/管兵/换装/解散部队）</summary>
        public void ExecuteWbManageMember()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            Hero target = !string.IsNullOrEmpty(_selectedWarbandMemberId)
                ? MeritDataManager.FindBoundHero(_selectedWarbandMemberId)
                : (!string.IsNullOrEmpty(wb.LeaderHeroId) ? MeritDataManager.FindBoundHero(wb.LeaderHeroId) : null);
            if (target == null) { FeedbackText = "请先在左侧选中一名战团成员，或为战团任命队长。"; return; }

            var si = SquireManager.GetSquireByHero(target);
            bool hasParty = si != null && SquireFollowBehavior.GetIndependentParty(si) != null;
            var opts = new List<InquiryElement>();
            if (!hasParty)
                opts.Add(new InquiryElement("Create", "组建部队（派出独立带队）", null));
            else
            {
                opts.Add(new InquiryElement("Troops", "管理士兵", null));
                opts.Add(new InquiryElement("Equipment", "管理装备", null));
                opts.Add(new InquiryElement("Disband", "解散独立部队（收编回主队）", null));
            }
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                "整备成员 · " + target.Name,
                "选择要对该成员执行的整备操作：",
                opts, true, 1, 1, "执行", "取消",
                selected =>
                {
                    if (selected == null || selected.Count == 0) return;
                    string act = selected[0].Identifier as string;
                    if (!string.IsNullOrEmpty(act))
                        SquireCommandPanelManager.RequestNative(target, act);
                }, null));
        }

        /// <summary>全团解编：拆散当前战团编组（保留战团番号与战功履历），使各成员恢复为单独侍从部队并全部跟随玩家</summary>
        public void ExecuteWbRecallAll()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            bool hasAnyMember = !string.IsNullOrEmpty(wb.LeaderHeroId)
                || (wb.MemberHeroIds != null && wb.MemberHeroIds.Count > 0);
            if (!hasAnyMember) { FeedbackText = "该战团当前没有任何成员可解编。"; return; }

            InformationManager.ShowInquiry(new InquiryData(
                "全团解编",
                string.Format("确定将战团「{0}」的所有成员解编为各自独立的侍从部队并跟随玩家？（战团番号与累计战功仍保留）", wb.Name),
                true, true, "确认解编", "取消",
                () =>
                {
                    var heroes = new List<Hero>();
                    if (!string.IsNullOrEmpty(wb.LeaderHeroId))
                    {
                        Hero lh = MeritDataManager.FindBoundHero(wb.LeaderHeroId);
                        if (lh != null) heroes.Add(lh);
                        wb.LeaderHeroId = "";
                    }
                    if (wb.MemberHeroIds != null)
                    {
                        for (int i = 0; i < wb.MemberHeroIds.Count; i++)
                        {
                            Hero mh = MeritDataManager.FindBoundHero(wb.MemberHeroIds[i]);
                            if (mh != null) heroes.Add(mh);
                        }
                        wb.MemberHeroIds.Clear();
                    }

                    int followed = 0;
                    for (int i = 0; i < heroes.Count; i++)
                    {
                        Hero h = heroes[i];
                        SquireInfo si = SquireManager.GetSquireByHero(h);
                        if (si != null && SquireFollowBehavior.GetIndependentParty(si) != null)
                        {
                            SquirePartyBrain.SetMode(h, SquirePartyMode.Follow);
                            followed++;
                        }
                    }

                    _selectedWarbandMemberId = null;
                    WarbandManager.RefreshNameplateSnapshots();
                    FeedbackText = string.Format("已对「{0}」执行全团解编（番号保留），{1} 支独立部队已改为跟随玩家。", wb.Name, followed);
                    SetMenu("Main");
                    Refresh();
                }, null), false);
        }

        public void ExecuteWbOrders()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            if (string.IsNullOrEmpty(wb.LeaderHeroId)) { FeedbackText = "该战团暂无队长，请先任命队长后再下达战团指令。"; return; }
            SetMenu("Orders");
        }

        public void ExecuteWbHistory()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            string summary = string.Format("【{0}】建团于 {1}\n累计参战：{2} 场 | 胜场：{3} | 总杀敌：{4} | 总战损：{5}\n\n",
                wb.Name, MeritDataManager.FormatDay(wb.CreatedDay),
                wb.TotalBattles, wb.TotalWins, wb.TotalKills, wb.TotalLosses);
            string list = (wb.BattleRecords != null && wb.BattleRecords.Count > 0)
                ? string.Join("\n", wb.BattleRecords.Take(15).Select(r => "· " + r.ToDisplayText()))
                : "尚无参战明细记录。";
            InformationManager.ShowInquiry(new InquiryData(
                wb.Name + " · 战功履历", summary + list,
                true, false, "确定", "", null, null), false);
        }

        public void ExecuteWbDisband()
        {
            var wb = WarbandManager.FindById(_selectedWarbandId);
            if (wb == null) { FeedbackText = "请先选择一个战团。"; return; }
            InformationManager.ShowInquiry(new InquiryData(
                "解散战团番号",
                string.Format("确定永久删除战团「{0}」？解散后该番号及战功记录将清除，原成员保留各自独立部队。", wb.Name),
                true, true, "确认解散", "取消",
                () =>
                {
                    string err;
                    if (WarbandManager.DeleteWarband(wb, out err))
                    {
                        _selectedWarbandId = null;
                        _selectedWarbandMemberId = null;
                        FeedbackText = string.Format("已解散战团「{0}」。", wb.Name);
                    }
                    else FeedbackText = err;
                    Refresh();
                }, null), false);
        }

        private static List<Hero> GetAliveSquires()
        {
            var list = new List<Hero>();
            foreach (var info in SquireManager.Squires)
            {
                Hero h = info?.GetHero();
                if (h != null && h.IsAlive && SquireManager.IsSquire(h))
                    list.Add(h);
            }
            return list;
        }

        /// <summary>
        /// 侍从队伍调度下的「战团侍从调度」：打开自建人员/战团选择小面板，将选中侍从放入战团、调出战团或转调其他战团。
        /// </summary>
        public void ExecuteSquireWarbandTransfer()
        {
            Hero hero = SelectedHero;
            if (hero == null || !hero.IsAlive || !SquireManager.IsSquire(hero))
            {
                FeedbackText = "请先选择一名存活侍从。";
                return;
            }

            SquireWarband curWb = WarbandManager.GetWarbandByHero(hero);
            var opts = new List<SquirePickerOption>();

            if (curWb != null)
            {
                bool isLd = curWb.LeaderHeroId == hero.StringId;
                opts.Add(new SquirePickerOption
                {
                    Id = "__LEAVE__",
                    PortraitHero = hero,
                    Title = "【调出战团】" + curWb.Name,
                    KillText = isLd ? "卸任队长并离开战团（保留番号）" : "退出当前战团，恢复独立编制",
                    SubText = "调出后不再随战团队长行动",
                    RightTopText = isLd ? "现任队长" : "现任队员",
                    RightBottomText = "调出"
                });
            }

            foreach (var wb in WarbandManager.Warbands)
            {
                if (wb == null || wb == curWb || string.IsNullOrEmpty(wb.LeaderHeroId)) continue;
                int cap = WarbandManager.GetCapacity(wb);
                int cnt = wb.MemberHeroIds != null ? wb.MemberHeroIds.Count : 0;
                if (cnt >= cap) continue;
                Hero lh = MeritDataManager.FindBoundHero(wb.LeaderHeroId);
                opts.Add(new SquirePickerOption
                {
                    Id = wb.WarbandId,
                    PortraitHero = lh,
                    Title = (curWb == null ? "【放入】" : "【转调】") + wb.Name,
                    KillText = "队长：" + (lh != null ? lh.Name.ToString() : "待任命"),
                    SubText = string.Format("下属容量 {0}/{1} 名（放入后自动建队）", cnt, cap),
                    RightTopText = string.Format("{0}/{1} 人", cnt, cap),
                    RightBottomText = curWb == null ? "放入" : "转调"
                });
            }

            if (opts.Count == 0)
            {
                FeedbackText = "当前没有可放入的未满编战团（请先到「战团调度」新建战团并任命队长）。";
                return;
            }

            string desc = curWb == null
                ? string.Format("选择要将 {0} 放入哪支战团（放入后若无独立部队将自动组建）：", hero.Name)
                : string.Format("{0} 当前隶属「{1}」，请选择调出或转调至其他战团：", hero.Name, curWb.Name);

            SquirePickerPanelManager.Open(
                "战团侍从调度 · " + hero.Name, desc,
                opts, 1, 1, "确认调动",
                selected =>
                {
                    if (selected == null || selected.Count == 0) return;
                    string choice = selected[0];
                    if (string.IsNullOrEmpty(choice)) return;

                    string err;
                    if (choice == "__LEAVE__")
                    {
                        FeedbackText = WarbandManager.RemoveMemberFromWarband(curWb, hero, out err)
                            ? string.Format("已将 {0} 调出战团「{1}」。", hero.Name, curWb.Name)
                            : err;
                    }
                    else
                    {
                        SquireWarband targetWb = WarbandManager.FindById(choice);
                        if (targetWb == null) { FeedbackText = "目标战团不存在。"; return; }
                        bool wasLeader = curWb != null && curWb.LeaderHeroId == hero.StringId;
                        int oldMemberIdx = (curWb != null && !wasLeader && curWb.MemberHeroIds != null)
                            ? curWb.MemberHeroIds.IndexOf(hero.StringId) : -1;

                        if (curWb != null)
                        {
                            if (!WarbandManager.RemoveMemberFromWarband(curWb, hero, out err))
                            {
                                FeedbackText = err;
                                Refresh();
                                return;
                            }
                        }
                        if (WarbandManager.AddMember(targetWb, hero, out err))
                        {
                            FeedbackText = string.Format("已将 {0} 调入战团「{1}」。", hero.Name, targetWb.Name);
                        }
                        else
                        {
                            if (curWb != null)
                            {
                                if (wasLeader) curWb.LeaderHeroId = hero.StringId;
                                else if (curWb.MemberHeroIds != null && !curWb.MemberHeroIds.Contains(hero.StringId))
                                {
                                    if (oldMemberIdx >= 0 && oldMemberIdx <= curWb.MemberHeroIds.Count)
                                        curWb.MemberHeroIds.Insert(oldMemberIdx, hero.StringId);
                                    else
                                        curWb.MemberHeroIds.Add(hero.StringId);
                                }
                                WarbandManager.RefreshNameplateSnapshots();
                            }
                            FeedbackText = err;
                        }
                    }
                    Refresh();
                });
        }

        public void SetFeedback(string text) { FeedbackText = text; }
        public void ExecuteFollow() { Order("Follow"); }
        public void ExecuteRecall() { Order("Recall"); }
        public void ExecuteCancel() { Order("Cancel"); }
        public void ExecutePatrol() { Order("Patrol"); }
        public void ExecuteGarrison() { Order("Garrison"); }
        public void ExecuteRaid() { Order("Raid"); }
        public void ExecuteHarass() { Order("Harass"); }
        public void ExecuteAssassinate() { Order("Assassinate"); }
        public void ExecuteAutoRecruit() { Order("AutoRecruit"); }
        public void ExecuteRecruitPrefs() { Order("RecruitPrefs"); }
        public void ExecuteRecruit() { Order("Recruit"); }
        public void ExecuteCreate() { SquireCommandPanelManager.RequestNative(SelectedHero, "Create"); }
        public void ExecuteDisband() { SquireCommandPanelManager.RequestNative(SelectedHero, "Disband"); }
        public void ExecuteTroops() { SquireCommandPanelManager.RequestNative(SelectedHero, "Troops"); }
        public void ExecuteEquipment() { SquireCommandPanelManager.RequestNative(SelectedHero, "Equipment"); }
        public void ExecuteRefresh() { Refresh(); }
        public void ExecuteClose() { SquireCommandPanelManager.Close(); }
    }

    public class SquireCommandItemVM : ViewModel
    {
        private readonly Action<string> _select;
        private bool _selected;
        public string HeroId { get; }
        private string _titleText;
        private string _killText;
        private string _infoText;
        private string _rightTopText;
        private string _rightBottomText;
        [DataSourceProperty] public CharacterImageIdentifierVM Portrait { get; private set; }
        [DataSourceProperty] public string TitleText { get => _titleText; private set { _titleText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string KillText { get => _killText; private set { _killText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string InfoText { get => _infoText; private set { _infoText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string RightTopText { get => _rightTopText; private set { _rightTopText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string RightBottomText { get => _rightBottomText; private set { _rightBottomText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _selected; set { _selected = value; OnPropertyChanged(); } }
        public SquireCommandItemVM(SquireInfo info, Action<string> select)
        {
            HeroId = info.HeroStringId;
            _select = select;
            Hero h = info.GetHero();
            if (h != null && h.CharacterObject != null)
                Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(h.CharacterObject));
            MobileParty p = SquireFollowBehavior.GetIndependentParty(info);
            int merit = h != null ? SquireRank.GetSquireMerit(h) : 0;
            var wb = h != null ? WarbandManager.GetWarbandByHero(h) : null;
            string wbTag = wb == null ? "独立编制（未入战团）"
                : (wb.LeaderHeroId == h.StringId ? "战团：" + wb.Name + "（队长）" : "战团：" + wb.Name + "（队员）");
            TitleText = h != null ? h.Name.ToString() : info.HeroStringId;
            KillText = string.Format("{0} · 战功 {1}", SquireRank.GetRankName(h), merit);
            InfoText = wbTag;
            RightTopText = p == null ? "无部队"
                : string.Format("{0}/{1} 人", p.Party.NumberOfHealthyMembers, p.Party.PartySizeLimit);
            RightBottomText = (h != null && h.IsPrisoner) ? "被俘"
                : info.PendingRebuild ? "待重建"
                : !string.IsNullOrEmpty(info.StationedHallId) ? "荣军院"
                : p == null ? "主队中" : SquirePartyBrain.GetStateShortText(info);
        }
        public void ExecuteSelect() { _select(HeroId); }
    }
}
