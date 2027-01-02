using System;
using System.Collections.Generic;
using System.Linq;
using Bannerlord.UIExtenderEx.Attributes;
using Helpers;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【领地管理】面板（新增，军务台 Hub 第六张卡）—— 左右分栏。
    ///
    /// ⚠️ 设计纪律（与 `MeritHubPanelVM` 同一条）：
    ///   · 面板**不持有业务判据**：所有"能不能做 / 上限多少 / 几人"一律**转调**既有唯一出口
    ///     （`MeritHallManager` / `MeritHallGarrisonService` / `MeritHallEscortService` / `MeritHallStationService` /
    ///      `VassalEstateGarrisonService` / `VassalClanManager`），**绝不在这里重算一遍**。
    ///   · 点击操作**不改面板结构**（除"调整 / 招募"两个子菜单），改完数据就地刷新详情。
    ///
    /// ⚠️ 左列 = 荣军院（`MeritHallManager.Halls`）+ 骑士领（`VassalClanManager.Estates`）混排；
    ///   右列 = 该领地的信息区（含**主城**与**归属**）+ 操作区（按钮阵列，按菜单状态互斥显示）。
    ///
    /// ⚠️ 骑士领**没有库存**（`VassalEstateGarrisonService` 类注释明写"骑士领没有对应库房"），
    ///   骑士领一侧**不显示库存行、也不给取货按钮**（不给假数据、不给点不开的按钮）。
    /// </summary>
    public class TerritoryPanelVM : ViewModel
    {
        /// <summary>子菜单状态：Main / Adjust（荣军院调整）/ Recruit（招募设置）</summary>
        private string _menu = "Main";

        private MBBindingList<TerritoryItemVM> _estates = new MBBindingList<TerritoryItemVM>();
        private string _countText = "";
        private string _detailText = "";
        private string _feedbackText = "";
        private bool _hasSelection;
        private MBBindingList<HeadmanPickItemVM> _headmen = new MBBindingList<HeadmanPickItemVM>();

        /// <summary>三级兵员页当前作用于谁：false = 驻军，true = 护民队（两个入口共用同一个列表块）</summary>
        private bool _headmanEscort;

        /// <summary>当前选中的领地（二选一，另一个必为 null）</summary>
        private Settlement _selectedHall;
        private KnightEstateRecord _selectedEstate;

        public TerritoryPanelVM()
        {
            Refresh();
        }

        // ══════════════════════════════ 绑定属性 ══════════════════════════════

        [DataSourceProperty]
        public MBBindingList<TerritoryItemVM> Estates
        {
            get => _estates;
            set { _estates = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CountText { get => _countText; set { _countText = value; OnPropertyChanged(); } }

        [DataSourceProperty]
        public string DetailText { get => _detailText; set { _detailText = value; OnPropertyChanged(); } }

        [DataSourceProperty]
        public string FeedbackText { get => _feedbackText; set { _feedbackText = value; OnPropertyChanged(); } }

        [DataSourceProperty]
        public bool HasSelection { get => _hasSelection; set { _hasSelection = value; OnPropertyChanged(); } }

        [DataSourceProperty] public bool IsMainMenu => _menu == "Main";
        [DataSourceProperty] public bool IsAdjustMenu => _menu == "Adjust";
        [DataSourceProperty] public bool IsGarrisonMenu => _menu == "Garrison";
        [DataSourceProperty] public bool IsEscortMenu => _menu == "Escort";
        /// <summary>三级：驻军兵员头人多选（老兵名字 + 初始兵种，可多选 / 全选）</summary>
        [DataSourceProperty] public bool IsGarrisonTroopsMenu => _menu == "GarrisonTroops";
        /// <summary>三级：护民队兵员头人多选（与驻军**同一套界面**，只是写进另一个列表）</summary>
        [DataSourceProperty] public bool IsEscortTroopsMenu => _menu == "EscortTroops";
        /// <summary>三级兵员页（驻军 / 护民队共用同一个列表块，靠它控制显隐）</summary>
        [DataSourceProperty] public bool IsHeadmenMenu => IsGarrisonTroopsMenu || IsEscortTroopsMenu;
        [DataSourceProperty] public bool IsSubMenu => _menu != "Main";

        /// <summary>选中的是荣军院（主菜单的荣军院按钮组靠它显示）</summary>
        [DataSourceProperty] public bool IsHallSelected => IsMainMenu && _selectedHall != null;

        /// <summary>选中的是骑士领</summary>
        [DataSourceProperty] public bool IsEstateSelected => IsMainMenu && _selectedEstate != null;

        [DataSourceProperty]
        public string MenuTitle
        {
            get
            {
                if (IsAdjustMenu) return "荣军院调整";
                if (IsGarrisonMenu) return "驻军管理";
                if (IsGarrisonTroopsMenu) return "驻军兵员";
                if (IsEscortTroopsMenu) return "护民队兵员";
                if (IsEscortMenu) return "护民队管理";
                return _selectedHall != null ? "荣军院操作" : (_selectedEstate != null ? "骑士领操作" : "尚未选择领地");
            }
        }

        /// <summary>招募设置子菜单里：驻军是否开着自动招募（按钮文字用）</summary>
        [DataSourceProperty] public string HallRecruitToggleText => RecOf(_selectedHall) != null && RecOf(_selectedHall).GarrisonAutoRecruitEnabled ? "驻军自动招募：开" : "驻军自动招募：关";

        /// <summary>招募设置子菜单里：护民队是否开着自动招募</summary>
        [DataSourceProperty] public string EscortRecruitToggleText => RecOf(_selectedHall) != null && RecOf(_selectedHall).EscortAutoRecruitEnabled ? "护民队自动招募：开" : "护民队自动招募：关";

        /// <summary>招募设置子菜单里：驻军兵源（多选摘要）</summary>
        [DataSourceProperty] public string HallSourceText
        {
            get
            {
                MeritHallRecord rec = RecOf(_selectedHall);
                int n = (rec == null || rec.GarrisonHeadmanIds == null) ? 0 : rec.GarrisonHeadmanIds.Count;
                return n <= 0 ? "驻军兵员：未选（按本地兵种自然增长）" : ("驻军兵员：" + n + " 位头人");
            }
        }

        /// <summary>三级菜单：驻军兵员头人列表（老兵名字 + 其兵员初始兵种）</summary>
        [DataSourceProperty]
        public MBBindingList<HeadmanPickItemVM> Headmen
        {
            get => _headmen;
            set { _headmen = value; OnPropertyChanged(); }
        }

        /// <summary>三级菜单顶部说明（驻军 / 护民队同一口径）</summary>
        [DataSourceProperty] public string HeadmenHintText => _headmanEscort
            ? "点老兵名字切换选中；护民队只从选中的老兵处招募（按他兵种树的一级兵）。一个都不选 = 按本地兵种自然增长。"
            : "点老兵名字切换选中；驻军只从选中的老兵处招募（按他兵种树的一级兵）。一个都不选 = 按本地兵种自然增长。";

        /// <summary>护民队二级菜单里的兵员摘要（多选口径，与驻军一致）</summary>
        [DataSourceProperty] public string EscortSourceText
        {
            get
            {
                MeritHallRecord rec = RecOf(_selectedHall);
                int n = (rec == null || rec.EscortHeadmanIds == null) ? 0 : rec.EscortHeadmanIds.Count;
                return n <= 0 ? "护民队兵员：未选（按本地兵种自然增长）" : ("护民队兵员：" + n + " 位头人");
            }
        }

        /// <summary>是否还有待搬迁的荣军院（决定"取消搬迁"按钮有没有意义）</summary>
        [DataSourceProperty] public bool HasPendingMove
        {
            get
            {
                try { return MeritHallManager.GetPendingMoveSource() != null; }
                catch { return false; }
            }
        }

        // ══════════════════════════════ 刷新 ══════════════════════════════

        /// <summary>重建左列 + 右列详情。**只读**，绝不改游戏状态。</summary>
        public void Refresh()
        {
            try
            {
                string keepKey = SelectedKey();

                Estates = new MBBindingList<TerritoryItemVM>();
                int hallCount = 0, estateCount = 0;

                // ── 荣军院 ──
                try
                {
                    List<MeritHallRecord> halls = MeritHallManager.Halls;
                    if (halls != null)
                    {
                        for (int i = 0; i < halls.Count; i++)
                        {
                            MeritHallRecord rec = halls[i];
                            if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                            Settlement s = null;
                            try { s = Settlement.Find(rec.SettlementId); } catch { }
                            if (s == null || s.Village == null) continue;

                            hallCount++;
                            var vm = new TerritoryItemVM(SelectHall, true, s.StringId);
                            vm.TypeText = "荣军院";
                            vm.NameText = string.IsNullOrEmpty(rec.DisplayName)
                                ? (s.Name != null ? s.Name.ToString() : s.StringId)
                                : rec.DisplayName;
                            vm.SubText = string.Format("主城：{0} 归属：{1}", BoundName(s), OwnerName(s));
                            vm.StatText = string.Format("等级 {0} 驻军 {1}/{2} 护民队 {3}/{4}",
                                rec.Level,
                                SafeInt(() => MeritHallGarrisonService.CountGarrison(s)),
                                SafeInt(() => MeritHallGarrisonService.GetPartySizeLimit(rec.Level)),
                                SafeInt(() => MeritHallEscortService.CountEscortTotal(s)),
                                SafeInt(() => MeritHallEscortService.GetEscortTroopCap(rec.Level)));
                            Estates.Add(vm);
                        }
                    }
                }
                catch (Exception ex) { MeritModSubModule.LogError("[领地管理] 读取荣军院列表异常", ex); }

                // ── 骑士领 ──
                try
                {
                    List<KnightEstateRecord> estates = VassalClanManager.Estates;
                    if (estates != null)
                    {
                        for (int i = 0; i < estates.Count; i++)
                        {
                            KnightEstateRecord est = estates[i];
                            if (est == null || string.IsNullOrEmpty(est.VillageId)) continue;
                            Settlement v = VassalClanManager.ResolveVillage(est.VillageId);
                            if (v == null || v.Village == null) continue;

                            estateCount++;
                            var vm = new TerritoryItemVM(SelectEstate, false, est.VillageId);
                            vm.TypeText = "骑士领";
                            vm.NameText = string.IsNullOrEmpty(est.DisplayName)
                                ? (v.Name != null ? v.Name.ToString() : est.VillageId)
                                : est.DisplayName;
                            vm.SubText = string.Format("主城：{0} 归属：{1}", BoundName(v), EstateOwnerName(est));
                            vm.StatText = string.Format("等级 {0} 驻军 {1}/{2}",
                                est.Level,
                                SafeInt(() => VassalEstateGarrisonService.CountGarrison(v)),
                                est.GarrisonLimit > 0 || est.Level <= 0
                                    ? est.GarrisonLimit
                                    : KnightEstateRecord.GetGarrisonLimitForLevel(est.Level));
                            Estates.Add(vm);
                        }
                    }
                }
                catch (Exception ex) { MeritModSubModule.LogError("[领地管理] 读取骑士领列表异常", ex); }

                CountText = Estates.Count > 0
                    ? string.Format("荣军院 {0} 座 | 骑士领 {1} 座", hallCount, estateCount)
                    : string.Format("荣军院 {0} 座 | 骑士领 {1} 座 （当前没有可管理的领地）", hallCount, estateCount);

                // 恢复选中（刷新后不跳走）；首次打开或旧选中已不在列表时默认选中首项，避免右侧空屏
                bool restored = false;
                if (!string.IsNullOrEmpty(keepKey))
                {
                    for (int i = 0; i < Estates.Count; i++)
                        if (Estates[i].Key == keepKey) { Estates[i].IsSelected = true; restored = true; break; }
                }

                if (Estates.Count == 0)
                {
                    _selectedHall = null;
                    _selectedEstate = null;
                    RebuildDetail();
                }
                else if (!restored)
                {
                    Estates[0].ExecuteSelect();
                }
                else
                {
                    RebuildDetail();
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelVM.Refresh异常", ex);
            }
        }

        /// <summary>只重画右列（操作后调用，不动左列选中态）</summary>
        private void RebuildDetail()
        {
            try
            {
                if (_selectedHall != null) { DetailText = BuildHallDetail(_selectedHall); HasSelection = true; }
                else if (_selectedEstate != null) { DetailText = BuildEstateDetail(_selectedEstate); HasSelection = true; }
                else
                {
                    DetailText = (Estates != null && Estates.Count > 0)
                        ? "请从左侧选择一座荣军院或骑士领，查看详情与操作。"
                        : "当前没有可管理的荣军院或骑士领。\n\n请先在领地建立荣军院或骑士领，再回到这里查看详情与操作。";
                    HasSelection = false;
                }

                OnPropertyChanged(nameof(IsHallSelected));
                OnPropertyChanged(nameof(IsEstateSelected));
                OnPropertyChanged(nameof(IsMainMenu));
                OnPropertyChanged(nameof(IsAdjustMenu));
                OnPropertyChanged(nameof(IsGarrisonMenu));
                OnPropertyChanged(nameof(IsGarrisonTroopsMenu));
                OnPropertyChanged(nameof(IsEscortTroopsMenu));
                OnPropertyChanged(nameof(IsHeadmenMenu));
                OnPropertyChanged(nameof(IsEscortMenu));
                OnPropertyChanged(nameof(IsSubMenu));
                OnPropertyChanged(nameof(MenuTitle));
                OnPropertyChanged(nameof(HallRecruitToggleText));
                OnPropertyChanged(nameof(EscortRecruitToggleText));
                OnPropertyChanged(nameof(HallSourceText));
                OnPropertyChanged(nameof(Headmen));
                OnPropertyChanged(nameof(HeadmenHintText));
                OnPropertyChanged(nameof(EscortSourceText));
                OnPropertyChanged(nameof(HasPendingMove));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelVM.RebuildDetail异常", ex);
            }
        }

        // ══════════════════════════════ 详情文本 ══════════════════════════════

        private static string BuildHallDetail(Settlement s)
        {
            var sb = new System.Text.StringBuilder();
            MeritHallRecord rec = MeritHallManager.FindHall(s);

            sb.AppendLine("【荣军院】" + (rec != null && !string.IsNullOrEmpty(rec.DisplayName)
                ? rec.DisplayName
                : (s.Name != null ? s.Name.ToString() : s.StringId)));
            sb.AppendLine("主城：" + BoundName(s));
            sb.AppendLine("归属：" + OwnerName(s));
            sb.AppendLine("所在村庄：" + (s.Name != null ? s.Name.ToString() : s.StringId));

            if (rec == null) { sb.AppendLine("（记录异常：查不到荣军院记录）"); return sb.ToString(); }

            int noble = SafeInt(() => MeritHallManager.CountNobleHeadmen(s));
            int common = SafeInt(() => MeritHallManager.CountCommonerHeadmen(s));

            sb.AppendLine("等级：" + rec.Level + " 头人栏位：" + SafeInt(() => MeritHallManager.GetSquireSlots(rec.Level))
                + "（贵族 " + SafeInt(() => MeritHallManager.GetNobleSlots(rec.Level)) + "）");
            sb.AppendLine("驻留头人：" + (noble + common) + " 人（贵族 " + noble + "、平民 " + common + "）");

            int garrison = SafeInt(() => MeritHallGarrisonService.CountGarrison(s));
            int gLimit = SafeInt(() => MeritHallGarrisonService.GetPartySizeLimit(rec.Level));
            sb.AppendLine("驻军：" + garrison + "/" + gLimit + " （上限 = 院等级基础；贵族头人不加上限）");


            int escort = SafeInt(() => MeritHallEscortService.CountEscortTotal(s));
            int eCap = SafeInt(() => MeritHallEscortService.GetEscortTroopCap(rec.Level));
            sb.AppendLine("护民队：" + escort + "/" + eCap + " （押运最低兵力 "
                + MeritConvoyService.MinEscortSoldiers + "）");

            try
            {
                int stashKinds = 0, stashCount = 0;
                if (s.Stash != null)
                    for (int i = 0; i < s.Stash.Count; i++)
                    {
                        var el = s.Stash.GetElementCopyAtIndex(i);
                        if (el.Amount > 0) { stashKinds++; stashCount += el.Amount; }
                    }
                sb.AppendLine("贮藏处：" + stashKinds + " 类 / " + stashCount + " 件");
            }
            catch { sb.AppendLine("贮藏处：（读取失败）"); }

            try
            {
                int vKinds = 0, vCount = 0;
                var roster = s.ItemRoster;
                if (roster != null)
                    for (int i = 0; i < roster.Count; i++)
                    {
                        var el = roster.GetElementCopyAtIndex(i);
                        if (el.Amount > 0) { vKinds++; vCount += el.Amount; }
                    }
                sb.AppendLine("村庄库房：" + vKinds + " 类 / " + vCount + " 件");
            }
            catch { sb.AppendLine("村庄库房：（读取失败）"); }

            try
            {
                string inds = (rec.BuiltIndustries == null || rec.BuiltIndustries.Count == 0)
                    ? "（无）" : string.Join("、", rec.BuiltIndustries.ToArray());
                sb.AppendLine("产业：" + inds);
            }
            catch { }

            sb.AppendLine("侍女：" + (SafeBool(() => MeritHallMaidService.HasMaid(rec)) ? "已招募" : "未招募"));
            sb.AppendLine("建造日：第 " + rec.BuiltDay + " 天");
            sb.AppendLine("押运车队：" + MeritConvoyService.GetStateText(s));

            return sb.ToString();
        }

        private static string BuildEstateDetail(KnightEstateRecord est)
        {
            var sb = new System.Text.StringBuilder();
            Settlement v = VassalClanManager.ResolveVillage(est.VillageId);

            sb.AppendLine("【骑士领】" + (string.IsNullOrEmpty(est.DisplayName)
                ? (v != null && v.Name != null ? v.Name.ToString() : est.VillageId)
                : est.DisplayName));
            sb.AppendLine("主城：" + BoundName(v));
            sb.AppendLine("归属：" + EstateOwnerName(est) + "（宗主：玩家家族）");
            sb.AppendLine("所在村庄：" + (v != null && v.Name != null ? v.Name.ToString() : est.VillageId));

            int rank = 1;
            try
            {
                VassalClanRecord vrec = VassalClanManager.FindByClanId(est.VassalClanId);
                if (vrec != null) rank = vrec.FamilyRank;
            }
            catch { }
            sb.AppendLine("附庸家族等级：" + SafeStr(() => VassalFamilyRankService.GetRankName(rank)));

            int effectiveLimit = est.GarrisonLimit > 0 ? est.GarrisonLimit : SafeInt(() => KnightEstateRecord.GetGarrisonLimitForLevel(est.Level));
            sb.AppendLine("等级：" + est.Level + " 驻军上限：" + effectiveLimit);
            sb.AppendLine("驻军：" + SafeInt(() => VassalEstateGarrisonService.CountGarrison(v)) + "/" + effectiveLimit);

            sb.AppendLine("（骑士领没有库房；粮草各支驻军都不消耗，口径统一）");
            sb.AppendLine("建造日：第 " + est.BuiltDay + " 天");
            return sb.ToString();
        }

        // ══════════════════════════════ 选中 ══════════════════════════════

        private void SelectHall(string key)
        {
            MarkSelected(key);
            _selectedHall = FindSettlement(key);
            _selectedEstate = null;
            _menu = "Main";
            FeedbackText = "";
            RebuildDetail();
        }

        private void SelectEstate(string key)
        {
            MarkSelected(key);
            _selectedEstate = VassalClanManager.FindEstateByVillage(key);
            _selectedHall = null;
            _menu = "Main";
            FeedbackText = "";
            RebuildDetail();
        }

        private void MarkSelected(string key)
        {
            for (int i = 0; i < Estates.Count; i++)
                Estates[i].IsSelected = (Estates[i].Key == key);
        }

        private string SelectedKey()
        {
            if (_selectedHall != null) return _selectedHall.StringId;
            if (_selectedEstate != null) return _selectedEstate.VillageId;
            return null;
        }

        // ══════════════════════════════ 荣军院操作 ══════════════════════════════

        /// <summary>
        /// 「管理驻军」—— ⚠️ 维护者改口径：**打开二级菜单**（不是直接开原生部队界面）。
        ///   二级菜单里放：驻军自动招募开关 / 募兵头人选择 / **远程放兵**（打开原生部队界面拨兵）。
        ///   这样玩家**隔着老远**也能给自己的驻军放兵、调募兵设置，不必跑回村子。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteManageGarrison()
        {
            if (_selectedHall == null) { FeedbackText = "请先在左侧选一座荣军院。"; return; }
            _menu = "Garrison";
            RebuildDetail();
        }

        /// <summary>「管理护民队」—— 同上，打开护民队的二级菜单。</summary>
        [DataSourceMethod]
        public void ExecuteManageEscort()
        {
            if (_selectedHall == null) { FeedbackText = "请先在左侧选一座荣军院。"; return; }
            _menu = "Escort";
            RebuildDetail();
        }

        /// <summary>
        /// 二级菜单里的「选择兵员头人」→ 打开**三级菜单**：列出本院驻留老兵的名字 +
        /// 他兵员（兵种树一级兵）的名字，可多选 / 全选。驻军与护民队**共用同一套界面**。
        /// ⚠️ 只改**选中集合**，不动任何部队实体；真正的补员在每日 tick 里由
        ///   `GarrisonLocalRecruitService.PickTroopBySource` 按这个集合执行。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenGarrisonTroops()
        {
            if (_selectedHall == null) return;
            _headmanEscort = false;
            _menu = "GarrisonTroops";
            RebuildHeadmen();
            RebuildDetail();
        }

        /// <summary>全选（把当前驻留的每位老兵都纳入兵源）—— 驻军 / 护民队同一套</summary>
        [DataSourceMethod]
        public void ExecuteSelectAllHeadmen()
        {
            for (int i = 0; i < _headmen.Count; i++) _headmen[i].IsPicked = true;
            SyncHeadmanSelection();
        }

        /// <summary>全不选（= 改回按本地兵种自然增长）</summary>
        [DataSourceMethod]
        public void ExecuteClearHeadmen()
        {
            for (int i = 0; i < _headmen.Count; i++) _headmen[i].IsPicked = false;
            SyncHeadmanSelection();
        }

        /// <summary>二级「护民队管理」里的「选择兵员头人」→ 同一个三级菜单，写入护民队那份列表</summary>
        [DataSourceMethod]
        public void ExecuteOpenEscortTroops()
        {
            if (_selectedHall == null) return;
            _headmanEscort = true;
            _menu = "EscortTroops";
            RebuildHeadmen();
            RebuildDetail();
        }

        /// <summary>
        /// 三级兵员页的「返回上一级」：驻军来 ⇒ 回驻军管理；护民队来 ⇒ 回护民队管理。
        /// ⚠️ 方法名沿用 `...Garrison`（面板 XML 绑的就是这个名字），行为按 `_headmanEscort` 走。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteBackToGarrison()
        {
            _menu = _headmanEscort ? "Escort" : "Garrison";
            RebuildDetail();
        }

        /// <summary>重建老兵列表（名字 + 其兵员初始兵种 + 当前是否选中）</summary>
        private void RebuildHeadmen()
        {
            try
            {
                Headmen = new MBBindingList<HeadmanPickItemVM>();
                MeritHallRecord rec = RecOf(_selectedHall);
                if (rec == null || _selectedHall == null) return;

                List<string> picked = TargetHeadmanList(rec);

                List<Hero> heads = MeritMod.Core.GarrisonLocalRecruitService.GetStationedHeadmenSafe(_selectedHall);
                for (int i = 0; i < heads.Count; i++)
                {
                    Hero h = heads[i];
                    if (h == null) continue;

                    CharacterObject troop = null;
                    try { troop = MeritMod.Core.MeritTroopTreeService.ResolveHeadmanEntryTroop(h); } catch { }

                    var vm = new HeadmanPickItemVM(ToggleHeadman, h.StringId);
                    vm.NameText = h.Name != null ? h.Name.ToString() : h.StringId;
                    vm.TroopText = troop != null && troop.Name != null
                        ? ("兵员：" + troop.Name.ToString())
                        : "兵员：（这条线取不到一级兵，不会被招募）";
                    vm.IsPicked = picked.Contains(h.StringId);
                    Headmen.Add(vm);
                }

                if (Headmen.Count == 0)
                    FeedbackText = "本院还没有驻留老兵 ， 先在「驻留角色管理」里派人进来。";
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelVM.RebuildHeadmen异常", ex);
            }
        }

        private void ToggleHeadman(string heroId)
        {
            for (int i = 0; i < _headmen.Count; i++)
                if (_headmen[i].Key == heroId) _headmen[i].IsPicked = !_headmen[i].IsPicked;
            SyncHeadmanSelection();
        }

        /// <summary>
        /// 三级兵员列表当前该读写的那个 List（唯一真源）：驻军 = `GarrisonHeadmanIds`，
        /// 护民队 = `EscortHeadmanIds`。两边**结构完全一致**，只是各存一份。
        /// </summary>
        private List<string> TargetHeadmanList(MeritHallRecord rec)
        {
            if (rec == null) return new List<string>();
            if (_headmanEscort)
            {
                if (rec.EscortHeadmanIds == null) rec.EscortHeadmanIds = new List<string>();
                return rec.EscortHeadmanIds;
            }
            if (rec.GarrisonHeadmanIds == null) rec.GarrisonHeadmanIds = new List<string>();
            return rec.GarrisonHeadmanIds;
        }

        /// <summary>把列表里的勾选状态写回记录（真源见 `TargetHeadmanList`）</summary>
        private void SyncHeadmanSelection()
        {
            try
            {
                MeritHallRecord rec = RecOf(_selectedHall);
                if (rec == null) return;
                var list = new List<string>();
                for (int i = 0; i < _headmen.Count; i++)
                    if (_headmen[i].IsPicked) list.Add(_headmen[i].Key);
                string who = _headmanEscort ? "护民队" : "驻军";
                if (_headmanEscort) rec.EscortHeadmanIds = list;
                else rec.GarrisonHeadmanIds = list;

                FeedbackText = list.Count == 0
                    ? ("已清空：" + who + "改为按本地兵种自然增长。")
                    : ("已选 " + list.Count + " 位老兵作为" + who + "兵源。");
                RebuildDetail();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TerritoryPanelVM.SyncHeadmanSelection异常", ex);
            }
        }

        /// <summary>二级菜单里的「远程放兵」：**建一支临时送兵队**（维护者改口径 —— 与护民队同一形态）。
        /// 流程：在玩家脚下建队 ， 打开原生部队界面让玩家把兵搬进去 ， 关界面后它自己开往荣军院 ，
        ///       到村并入目标部队并解散。， 人不用回村，隔着老远也能放兵，但是**真的派了一支部队**。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteOpenGarrisonParty() { RequestDelivery(false); }

        /// <summary>同上（送进护民队）。</summary>
        [DataSourceMethod]
        public void ExecuteOpenEscortParty() { RequestDelivery(true); }

        private void RequestDelivery(bool toEscort)
        {
            WithHall(toEscort ? "远程放兵（护民队）" : "远程放兵（驻军）", s =>
            {
                MobileParty party;
                string reason;
                if (!MeritTroopDeliveryService.RequestDelivery(s, toEscort, out party, out reason))
                {
                    FeedbackText = string.IsNullOrEmpty(reason) ? "发起送兵失败（详见日志）。" : reason;
                    return;
                }

                FeedbackText = "送兵队已建立。把兵搬进去，关掉界面它就会自己出发。";
                MeritPanelScreenHost.CloseAllToMap();   // 全屏面板要切原生部队界面 ⇒ 连军务台一起收回地图（见 MeritPanelScreenHost）
                PartyScreenHelper.OpenScreenAsManageTroops(party);
                MeritModSubModule.LogInfo(string.Format(
                    "[领地管理] 已为 {0} 建立送兵队并打开部队界面（送往 {1}）",
                    s.StringId, toEscort ? "护民队" : "驻军"));
            });
        }

        [DataSourceMethod]
        public void ExecuteHeadman()
        {
            // ⚠️ ：本按钮走的是「头人管理」那个**二级面板**（不是第 0 层总入口）。
            //   维护者定的分工是"弹窗管本院、面板管跨院总览"，所以这里直达头人那一支是对的；
            //   岗位人员那一支（驻留管理）从村庄菜单的「驻留角色管理」进。
            //   ⚠️ 这个标签串是给 `WithHall` 用的**提示前缀**（不是菜单项名），保持"头人管理"。
            WithHall("头人管理", s =>
            {
                MeritPanelScreenHost.CloseAllToMap();   // 多层 Inquiry，面板先让位（连带军务台回地图）
                MeritHallHeadmanManageUI.OpenHeadmanMenu(s);
            });
        }

        [DataSourceMethod]
        public void ExecuteUpgrade()
        {
            // ⚠️ ：加一行"玩家真的点了这个按钮"的到达日志。
            //    起因：维护者报"在军务台里升级荣军院之后崩溃"，而我们**没有任何一行**能证明这次点击发生过
            //    （`MeritHallManager.Upgrade` 原来走受 MCM 门控的 `MeritDebug.Log`）⇒ 排查时只能靠猜。
            //    这里只记"点了"；成功 / 被挡 / 失败的事实由 `MeritHallManager.Upgrade` 打（带钱与等级）。
            WithHall("扩建荣军院", s =>
            {
                MeritHallRecord rec = RecOf(s);
                MeritModSubModule.LogInfo(string.Format(
                    "[领地管理] 玩家点了「扩建荣军院」：{0}（当前 {1} 级）",
                    s.StringId, rec != null ? rec.Level : 0));
                string reason;
                if (!MeritHallManager.CanUpgrade(s, out reason)) { FeedbackText = reason; return; }
                if (MeritHallManager.Upgrade(s, out reason)) { FeedbackText = "已开始扩建。"; Refresh(); }
                else FeedbackText = reason;
            });
        }

        // ⛔⛔ 维护者定案：**整行「取货」四个按钮暂时静默**（四个方法一起停用）。
        //
        // 【维护者原话】「取出没有出现运粮队，直接是放到我的背包了，不过暂时把存取的按钮静默掉，之后再说」。
        //
        // 【核对结论（日志实证）】面板上原本是**两条完全不同的路**，维护者点到的是第二条：
        //   · 「取出贮藏处 / 取出村庄库房」⇒ `InventoryScreenHelper.OpenScreenAsStash(...)` —— 开原生**免费仓库界面**，
        //     随手把货搬进背包。**这不是车队**，而且它**一行日志都不写**（`InventoryScreenHelper` 本身无日志）
        //     ⇒ 维护者看到的"直接放到背包"就是它（日志里 `[押送]` 命中 0 行，佐证车队那条路压根没被触发）。
        //   · 「押送贮藏处 / 押送村庄库房」⇒ `MeritConvoyService.Request(...)` —— 自建车队、真走过去、到了才交货。
        //
        // ⚠️ 现在四个按钮在**双母本里被注释掉**（`PrefabTemplates\Panels\TerritoryPanel.v1.3/v1.4.xml`，
        //   注释上写了"要恢复就去掉注释"）⇒ 面板上看不到它们。
        // ⚠️ 这里再加一道**防御性保险**：四个方法清空成失败提示 —— 即使哪天有人把按钮放回母本、
        //   或从旧版 dll 的缓存里点到，也**不会再悄悄把东西搬进背包**（失败路径绝不静默）。
        // ⚠️ 取货的正路仍在**村庄菜单**：「打开荣军院贮藏处」/「查看村庄物资」（那两处**未动**）。
        // ⚠️ 以后要恢复时：先去掉母本注释，再把下面四个方法体还原（原实现见 git 历史）。

        /// <summary>⛔ 已停用（维护者定案静默取货按钮）—— 原为「取出贮藏处物资」（开原生免费仓库界面，**手动选**）。</summary>
        [DataSourceMethod]
        public void ExecuteWithdrawStash()
        {
            FeedbackText = "取货入口暂时停用，之后再说。";
        }

        /// <summary>⛔ 已停用（同上）—— 原为「取出村庄库房物资」（开原生免费仓库界面，**手动选**）。</summary>
        [DataSourceMethod]
        public void ExecuteWithdrawVillage()
        {
            FeedbackText = "取货入口暂时停用，之后再说。";
        }

        /// <summary>⛔ 已停用（同上）—— 原为「押送贮藏处物资给我」（自建车队装载并送到玩家处）。</summary>
        [DataSourceMethod]
        public void ExecuteConvoyStash()
        {
            FeedbackText = "押送入口暂时停用，之后再说。";
        }

        /// <summary>⛔ 已停用（同上）—— 原为「押送村庄库房物资给我」。</summary>
        [DataSourceMethod]
        public void ExecuteConvoyVillage()
        {
            FeedbackText = "押送入口暂时停用，之后再说。";
        }

        // ⛔ 原 `RequestConvoy(bool fromStash)` 已随四个入口一并停用（保留注释避免日后又写一份旁路调用）：
        //   private void RequestConvoy(bool fromStash)
        //   {
        //       WithHall(fromStash ? "押送贮藏处物资" : "押送村庄库房物资", s =>
        //       {
        //           string reason;
        //           if (!MeritConvoyService.CanRequest(s, out reason)) { FeedbackText = reason; return; }
        //           if (MeritConvoyService.Request(s, fromStash, out reason)) { FeedbackText = "押送车队已出发。"; Refresh(); }
        //           else FeedbackText = reason;
        //       });
        //   }
        //
        // ⚠️ `MeritConvoyService` 本身**一行未动**（需求与实现都还在），只是暂时没有入口调用它。

        [DataSourceMethod]
        public void ExecuteAdjustMenu()
        {
            if (_selectedHall == null) return;
            _menu = "Adjust";
            RebuildDetail();
        }

        [DataSourceMethod]
        public void ExecuteBackToMain()
        {
            _menu = "Main";
            RebuildDetail();
        }

        [DataSourceMethod]
        public void ExecuteRename()
        {
            WithHall("为荣军院改名", s =>
            {
                MeritPanelScreenHost.CloseAllToMap();   // 改名走文本 Inquiry，面板先让位（连带军务台回地图）
                MeritHallAdjustMenuBehavior.ShowRenameDialog(s);
            });
        }

        [DataSourceMethod]
        public void ExecuteMoveBegin()
        {
            WithHall("搬迁荣军院", s =>
            {
                MeritHallAdjustMenuBehavior.RequestMoveBegin(s);
                FeedbackText = "已记下待搬迁。走到你自己的另一座村庄点「迁入荣军院」完成搬迁。";
                RebuildDetail();
            });
        }

        [DataSourceMethod]
        public void ExecuteMoveCancel()
        {
            MeritHallAdjustMenuBehavior.RequestMoveCancel();
            FeedbackText = "已取消荣军院搬迁。";
            RebuildDetail();
        }

        [DataSourceMethod]
        public void ExecuteRestore()
        {
            WithHall("撤销荣军院", s =>
            {
                MeritHallAdjustMenuBehavior.RequestRestore(s);
                FeedbackText = "已撤销该荣军院。";
                _selectedHall = null;
                _menu = "Main";
                Refresh();
            });
        }

        // ⛔⛔ 维护者实测后**移除**的两个入口：`走进院酒馆`（`MeritHallTavernService.OpenHallTavern`）
        //  与 `走进英灵殿`（`ValhallaSceneService.OpenValhalla`）。
        //  原因（维护者原话）：「会导致崩溃且不合理」—— 这两个动作要**切场景/进 Mission**，
        //  而本面板是从**部队界面**打开的，玩家很可能根本不在那座村子里 ， 场景切换的前提不成立。
        //  ， 正确位置仍然是**村庄菜单**（`走进英灵殿` / `荣军院酒馆`），人在院里才点得通。
        //  ⚠️ **不要再把它们加回本面板**；若将来要加，必须先解决"不在该村时如何安全降级"。

        [DataSourceMethod]
        public void ExecuteHallStaff()
        {
            WithHall("荣军院人手", s =>
            {
                MeritPanelScreenHost.CloseAllToMap();   // 切面板/原生部队界面前，连军务台一起收回地图
                // ⚠️ 必须把当前院传进去：不传的话面板会列所有院的驻留者、
                //    从而出现"在 A 院的人手面板里改到 B 院的岗位"。
                TavernPanelManager.Open(s);
            });
        }

        [DataSourceMethod]
        public void ExecuteRecruitMaid()
        {
            WithHall("招募侍女", s =>
            {
                string reason;
                if (!MeritHallMaidService.CanRecruit(s, out reason)) { FeedbackText = reason; return; }
                Hero maid = MeritHallMaidService.Recruit(s, out reason);
                if (maid != null) { FeedbackText = "已招募侍女：" + maid.Name; Refresh(); }
                else FeedbackText = reason;
            });
        }

        // ── 招募设置子菜单 ──

        [DataSourceMethod]
        public void ExecuteToggleHallRecruit()
        {
            WithHall("驻军自动招募开关", s =>
            {
                MeritHallRecord rec = MeritHallManager.FindHall(s);
                if (rec == null) return;
                rec.GarrisonAutoRecruitEnabled = !rec.GarrisonAutoRecruitEnabled;
                FeedbackText = "驻军自动招募已" + (rec.GarrisonAutoRecruitEnabled ? "开启" : "关闭") + "。";
                RebuildDetail();
            });
        }

        [DataSourceMethod]
        public void ExecuteToggleEscortRecruit()
        {
            WithHall("护民队自动招募开关", s =>
            {
                MeritHallRecord rec = MeritHallManager.FindHall(s);
                if (rec == null) return;
                rec.EscortAutoRecruitEnabled = !rec.EscortAutoRecruitEnabled;
                FeedbackText = "护民队自动招募已" + (rec.EscortAutoRecruitEnabled ? "开启" : "关闭") + "。";
                RebuildDetail();
            });
        }

        // ⛔ 已删除「驻军兵源 / 护民队兵源」两个**单值循环**按钮（以及 `CycleSource`）：
        //   兵源现由二级菜单里的「XX兵员：N 位头人」进三级页多选（驻军与护民队同一套），
        //   单值循环会让"多选"和"单选"两套真源并存 —— 那正是护民队兵员跟驻军不一样的原因。

        // ══════════════════════════════ 骑士领操作 ══════════════════════════════

        [DataSourceMethod]
        public void ExecuteEstateGarrison()
        {
            KnightEstateRecord est = _selectedEstate;
            if (est == null) return;
            try
            {
                Settlement v = VassalClanManager.ResolveVillage(est.VillageId);
                if (v == null) { FeedbackText = "找不到这座骑士领的村庄。"; return; }
                VassalClanRecord vrec = VassalClanManager.FindByClanId(est.VassalClanId);
                MobileParty party = VassalEstateGarrisonService.GetGarrison(v);
                if (party == null)
                {
                    party = VassalEstateGarrisonService.EnsureGarrison(vrec, est, v);
                    if (party == null) { FeedbackText = "建立骑士领驻军失败（详见日志）。"; return; }
                }
                MeritPanelScreenHost.CloseAllToMap();   // 切面板/原生部队界面前，连军务台一起收回地图
                PartyScreenHelper.OpenScreenAsManageTroops(party);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[领地管理] 打开骑士领驻军异常", ex);
                FeedbackText = "打开失败（详见日志）。";
            }
        }

        /// <summary>
        /// 「找他谈话 / 调整纳贡 / 调整封地」都走**原生领主的对话**（`VassalLordDialogBehavior` 已在原生领主树里接管）。
        /// ⚠️ 面板点它就等于"去大地图找那个领主说话"，所以这里只给指引，不伪造对话入口 ——
        ///   对话必须在大地图上发起（面板开在部队界面，此时无法安全起对话）。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteEstateTalk()
        {
            KnightEstateRecord est = _selectedEstate;
            if (est == null) return;
            string who = EstateOwnerName(est);
            FeedbackText = "与「" + who + "」的对话请在大地图上找到他本人发起：纳贡比例、更换封地、收回封地都在那段对话里。";
        }

        // ══════════════════════════════ 通用 ══════════════════════════════

        [DataSourceMethod]
        public void ExecuteRefresh() { Refresh(); FeedbackText = "已刷新。"; }

        [DataSourceMethod]
        public void ExecuteClose() { TerritoryPanelManager.Close(); }

        /// <summary>把"需要一个荣军院"的样板收口（无选中 ， 给提示，不静默）</summary>
        private void WithHall(string what, Action<Settlement> act)
        {
            try
            {
                if (_selectedHall == null) { FeedbackText = "请先在左侧选一座荣军院。"; return; }
                if (!MeritHallManager.IsMeritHall(_selectedHall)) { FeedbackText = "这座村庄已经不是荣军院了。"; return; }
                act(_selectedHall);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[领地管理] 操作失败：" + what, ex);
                FeedbackText = "「" + what + "」失败（详见日志）。";
            }
        }

        private static Settlement FindSettlement(string id)
        {
            try { return Settlement.Find(id); } catch { return null; }
        }

        private static MeritHallRecord RecOf(Settlement s)
        {
            try { return s == null ? null : MeritHallManager.FindHall(s); } catch { return null; }
        }

        private static string BoundName(Settlement village)
        {
            try
            {
                if (village == null || village.Village == null) return "（无）";
                Settlement bound = village.Village.Bound;
                return bound != null && bound.Name != null ? bound.Name.ToString() : "（无）";
            }
            catch { return "（无）"; }
        }

        private static string OwnerName(Settlement s)
        {
            try
            {
                Clan c = s == null ? null : s.OwnerClan;
                return c != null && c.Name != null ? c.Name.ToString() : "（无归属）";
            }
            catch { return "（无归属）"; }
        }

        private static string EstateOwnerName(KnightEstateRecord est)
        {
            try
            {
                Clan c = VassalClanManager.ResolveClan(est.VassalClanId);
                if (c != null && c.Name != null) return c.Name.ToString();
                VassalClanRecord rec = VassalClanManager.FindByClanId(est.VassalClanId);
                if (rec != null && !string.IsNullOrEmpty(rec.ClanNameSnapshot)) return rec.ClanNameSnapshot + "（快照）";
            }
            catch { }
            return "（家族已失）";
        }

        private static int SafeInt(Func<int> f) { try { return f(); } catch { return 0; } }
        private static bool SafeBool(Func<bool> f) { try { return f(); } catch { return false; } }
        private static string SafeStr(Func<string> f) { try { return f() ?? "（未知）"; } catch { return "（未知）"; } }
    }

    /// <summary>三级「驻军兵员」列表的一行：一位驻留老兵 + 他兵员的初始兵种 + 勾选状态</summary>
    public class HeadmanPickItemVM : ViewModel
    {
        private readonly Action<string> _toggle;
        private bool _picked;

        public string Key { get; }

        private string _nameText = "";
        private string _troopText = "";

        [DataSourceProperty] public string NameText { get => _nameText; set { _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string TroopText { get => _troopText; set { _troopText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsPicked { get => _picked; set { _picked = value; OnPropertyChanged(); } }

        /// <summary>勾选标记（"已选" / "未选"），给按钮文字用</summary>
        [DataSourceProperty] public string PickMarkText => _picked ? "已选" : "未选";

        public HeadmanPickItemVM(Action<string> toggle, string key)
        {
            _toggle = toggle;
            Key = key;
        }

        public void ExecuteToggle()
        {
            _toggle?.Invoke(Key);
            OnPropertyChanged(nameof(PickMarkText));
        }
    }

    /// <summary>左列一行（一座荣军院或一座骑士领）</summary>
    public class TerritoryItemVM : ViewModel
    {
        private readonly Action<string> _select;
        private bool _selected;

        public string Key { get; }
        public bool IsHall { get; }

        private string _typeText = "";
        private string _nameText = "";
        private string _subText = "";
        private string _statText = "";

        [DataSourceProperty] public string TypeText { get => _typeText; set { _typeText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string NameText { get => _nameText; set { _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string SubText { get => _subText; set { _subText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string StatText { get => _statText; set { _statText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _selected; set { _selected = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsEstate => !IsHall;

        public TerritoryItemVM(Action<string> select, bool isHall, string key)
        {
            _select = select;
            IsHall = isHall;
            Key = key;
        }

        public void ExecuteSelect() { _select(Key); }
    }
}
