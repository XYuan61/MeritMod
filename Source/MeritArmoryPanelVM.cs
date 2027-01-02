using System;
using System.Collections.Generic;
using Bannerlord.UIExtenderEx.Attributes;
using MeritMod.Core;
using MeritMod.Retainer;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>军械库面板 · 玩家背包行（装备类）。左栏 = 玩家自己的背包内容。</summary>
    public class MeritArmoryBagItemVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private string _countText = "";
        public EquipmentElement Element { get; private set; }
        public int Amount { get; private set; }
        public ItemObject.ItemTypeEnum ItemType { get; private set; }

        [DataSourceProperty]
        public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty]
        public string CountText { get => _countText; set { if (_countText == value) return; _countText = value; OnPropertyChanged(); } }

        public MeritArmoryBagItemVM(MeritArmoryPanelVM owner, EquipmentElement element, int amount)
        {
            _owner = owner;
            Element = element;
            Amount = amount;
            ItemType = element.Item != null ? element.Item.ItemType : ItemObject.ItemTypeEnum.Invalid;
            string nm = element.Item != null && element.Item.Name != null ? element.Item.Name.ToString() : "?";
            var mod = element.ItemModifier;
            if (mod != null && mod.Name != null) nm = nm + "（" + mod.Name.ToString() + "）";
            NameText = nm;
            CountText = "×" + amount;
        }

        /// <summary>存入当前兵种组军械库（整格数量；父 VM 统一刷新与提示）。</summary>
        public void ExecuteDeposit()
        {
            if (_owner != null) _owner.DepositItem(this);
        }
    }

    /// <summary>军械库面板 · 军械库池行（当前兵种组池）。右栏 = 军械库。</summary>
    public class MeritArmoryPoolItemVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private string _countText = "";
        private string _disableText = "";
        public string ItemId { get; private set; }
        public string ModifierId { get; private set; }
        public int Count { get; private set; }
        public ItemObject.ItemTypeEnum ItemType { get; private set; }

        [DataSourceProperty]
        public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty]
        public string CountText { get => _countText; set { if (_countText == value) return; _countText = value; OnPropertyChanged(); } }
        [DataSourceProperty]
        public string DisableText { get => _disableText; set { if (_disableText == value) return; _disableText = value; OnPropertyChanged(); } }

        public MeritArmoryPoolItemVM(MeritArmoryPanelVM owner, string roleId, RetainerPoolEntry entry)
        {
            _owner = owner;
            ItemId = entry.ItemId;
            ModifierId = entry.ModifierId;
            Count = entry.Count;
            ItemObject item = RetainerPoolService.GetItemObject(entry.ItemId);
            ItemType = item != null ? item.ItemType : ItemObject.ItemTypeEnum.Invalid;
            string nm = item != null && item.Name != null ? item.Name.ToString() : "（物品无法解析）";
            ItemModifier mod = RetainerPoolService.GetItemModifier(entry.ModifierId);
            if (mod != null && mod.Name != null) nm = nm + "（" + mod.Name.ToString() + "）";
            NameText = nm;
            CountText = "×" + entry.Count;
            bool disabled = false;
            try { disabled = RetainerPoolService.IsItemTypeDisabled(roleId, ItemType); } catch { }
            DisableText = disabled ? "恢复本类随机" : "禁用本类随机";
        }

        public void ExecuteWithdraw()
        {
            if (_owner != null) _owner.WithdrawItem(this);
        }

        public void ExecuteToggleRandom()
        {
            if (_owner != null) _owner.ToggleDisableRandom(this);
        }
    }

    /// <summary>
    /// 【军械库】面板 VM（旧视觉）：
    /// · 顶部四兵种组页签（步兵 / 弓箭手 / 骑兵 / 骑射）+ 刷新；
    /// · 左栏 = 玩家自己的背包（装备类，只显示玩家自己的内容）；右栏 = 当前兵种组军械库（池）；
    /// · 存入/取回真实移动玩家背包物品（RetainerPoolService）；按种类禁用随机；一键卸下本组（装备退回组池）。
    /// · 配装 / 小组管理页签在下一步接入。
    /// </summary>
    /// <summary>配装 · 亲兵行</summary>
    public class MeritArmoryRetainerVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private bool _isSelected;
        public object Record { get; private set; }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }
        public MeritArmoryRetainerVM(MeritArmoryPanelVM owner, object record, string name, bool selected)
        { _owner = owner; Record = record; _nameText = name; _isSelected = selected; }
        public void ExecuteSelect() { if (_owner != null) _owner.SelectRetainer(this); }
    }

    /// <summary>配装 · 槽位行（槽名 + 当前物品 + 锁 + 卸下）</summary>
    public class MeritArmorySlotVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _slotItemText = "";
        private string _lockText = "";
        private bool _isLocked;
        private bool _isSelected;
        public int SlotIndex { get; private set; }
        [DataSourceProperty] public string SlotItemText { get => _slotItemText; set { if (_slotItemText == value) return; _slotItemText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string LockText { get => _lockText; set { if (_lockText == value) return; _lockText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsLocked { get => _isLocked; set { if (_isLocked == value) return; _isLocked = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }
        public MeritArmorySlotVM(MeritArmoryPanelVM owner, int slot, string slotItemText, bool locked, bool selected)
        { _owner = owner; SlotIndex = slot; _slotItemText = slotItemText; _isLocked = locked; _lockText = locked ? "锁" : "锁"; _isSelected = selected; }
        public void ExecuteSelect() { if (_owner != null) _owner.SelectSlot(this); }
        public void ExecuteToggleLock() { if (_owner != null) _owner.ToggleSlotLock(this); }
        public void ExecuteUnequip() { if (_owner != null) _owner.UnequipSlot(this); }
    }

    /// <summary>配装 · 可装备到当前槽的池物品行</summary>
    public class MeritArmoryEquipItemVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private string _countText = "";
        public string ItemId { get; private set; }
        public string ModifierId { get; private set; }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string CountText { get => _countText; set { if (_countText == value) return; _countText = value; OnPropertyChanged(); } }
        public MeritArmoryEquipItemVM(MeritArmoryPanelVM owner, RetainerPoolEntry entry, string name)
        { _owner = owner; ItemId = entry.ItemId; ModifierId = entry.ModifierId; _nameText = name; _countText = "×" + entry.Count; }
        public void ExecuteEquip() { if (_owner != null) _owner.EquipItem(this); }
    }

    /// <summary>配装 · 方案行</summary>
    public class MeritArmorySchemeVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private bool _isSelected;
        public string SchemeId { get; private set; }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }
        public MeritArmorySchemeVM(MeritArmoryPanelVM owner, string schemeId, string name, bool selected)
        { _owner = owner; SchemeId = schemeId; _nameText = name; _isSelected = selected; }
        public void ExecuteSelect() { if (_owner != null) _owner.SelectScheme(this); }
        public void ExecuteRename() { if (_owner != null) _owner.RenameScheme(this); }
        public void ExecuteApplyCurrent() { if (_owner != null) _owner.ApplySchemeToCurrent(this); }
        public void ExecuteApplyRole() { if (_owner != null) _owner.ApplySchemeToRole(this); }
        public void ExecuteDelete() { if (_owner != null) _owner.DeleteScheme(this); }
    }

    /// <summary>配装 · 小组行（本兵种组）</summary>
    public class MeritArmorySquadVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        public string SquadId { get; private set; }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        public MeritArmorySquadVM(MeritArmoryPanelVM owner, string squadId, string name)
        { _owner = owner; SquadId = squadId; _nameText = name; }
        public void ExecuteRename() { if (_owner != null) _owner.RenameSquad(this); }
        public void ExecuteDelete() { if (_owner != null) _owner.DeleteSquad(this); }
    }

    /// <summary>搬运页中栏 · 组列表项（始祖组标题行 / 子组行）</summary>
    public class MeritArmoryGroupItemVM : ViewModel
    {
        private readonly MeritArmoryPanelVM _owner;
        private string _nameText = "";
        private bool _isGroupHeader = false;
        private bool _isSelected = false;
        public string RoleId { get; private set; }
        public string SquadId { get; private set; }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsGroupHeader { get => _isGroupHeader; set { if (_isGroupHeader == value) return; _isGroupHeader = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSquadRow { get { return !_isGroupHeader; } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsTarget)); } }
        /// <summary>仅当前实际选中的子组行做强高亮；始祖组标题只作弱标题，不与子组同时亮。</summary>
        [DataSourceProperty] public bool IsTarget => _isSelected && !_isGroupHeader;
        public MeritArmoryGroupItemVM(MeritArmoryPanelVM owner, string roleId, string squadId, string name, bool header, bool selected)
        { _owner = owner; RoleId = roleId; SquadId = squadId; _nameText = name; _isGroupHeader = header; _isSelected = selected; }
        public void ExecuteSelect()
        {
            if (_owner == null) return;
            if (_isGroupHeader) _owner.SelectRoleExternal(RoleId);
            else _owner.SelectSquadExternal(SquadId);
        }
        public void ExecuteRename() { if (_owner != null && !_isGroupHeader) _owner.RenameSquadById(SquadId); }
    }

    /// <summary>
    /// 【军械库】面板 VM（旧视觉 1100×720）：
    /// · 页签 A 搬运：四兵种组 + 左玩家背包（装备类）/右军械库（池）→ 存入/取回/禁用随机/一键卸下本组；
    /// · 页签 B 配装：左本组亲兵（+小组管理）/中 12 槽（按原版装备界面三分区：武器 / 防具 / 坐骑）/右可装备到当前槽的池物品；
    ///   锁槽 / 卸下 / 装备到槽 / 保存方案 / 套用当前亲兵 / 套用本组 / 删除方案。
    /// </summary>
    public class MeritArmoryPanelVM : ViewModel
    {
        public static MeritArmoryPanelVM Current { get; private set; }


        private string _roleId = RetainerConstants.RoleInfantry;
        private string _squadId = null; // 当前选中子组（始祖组下的默认/自建子组）
        private int _tab; // 0 搬运 / 1 配装
        private string _roleNameText = "步兵";
        private string _bagTitleText = "玩家背包（装备类）";
        private string _poolTitleText = "军械库";
        private string _disabledTypesText = "";
        private string _feedbackText = "";

        // 背包搜索/类型筛选状态（只作用于玩家背包装备列表；组池不过滤；刷新与切换页签保留）
        private string _bagSearchText = "";
        private int _bagTypeFilter; // 0 全部 / 1 武器 / 2 盾 / 3 远程与弹药 / 4 防具 / 5 坐骑马具
        private bool _isBagEmpty;
        private string _bagEmptyText = "";
        private bool _isPoolEmpty;
        private string _poolEmptyText = "";
        private bool _canReturnAllToPool;

        private VeteranRecord _selectedRecord;
        private int _selectedSlotIndex = 0;
        private string _selectedRetainerNameText = "未选亲兵";
        private string _selectedSlotText = "当前槽：武器1";
        private string _selectedSchemeId = null;

        private MBBindingList<MeritArmoryBagItemVM> _bagItems = new MBBindingList<MeritArmoryBagItemVM>();
        private MBBindingList<MeritArmoryPoolItemVM> _poolItems = new MBBindingList<MeritArmoryPoolItemVM>();
        private MBBindingList<MeritArmoryRetainerVM> _retainers = new MBBindingList<MeritArmoryRetainerVM>();
        private MBBindingList<MeritArmorySlotVM> _weaponSlots = new MBBindingList<MeritArmorySlotVM>();
        private MBBindingList<MeritArmorySlotVM> _armorSlots = new MBBindingList<MeritArmorySlotVM>();
        private MBBindingList<MeritArmorySlotVM> _mountSlots = new MBBindingList<MeritArmorySlotVM>();
        private MBBindingList<MeritArmoryEquipItemVM> _equipItems = new MBBindingList<MeritArmoryEquipItemVM>();
        private MBBindingList<MeritArmorySchemeVM> _schemes = new MBBindingList<MeritArmorySchemeVM>();
        private MBBindingList<MeritArmorySquadVM> _squads = new MBBindingList<MeritArmorySquadVM>();
        private MBBindingList<MeritArmoryGroupItemVM> _groupItems = new MBBindingList<MeritArmoryGroupItemVM>();

        [DataSourceProperty] public bool IsArmoryTab => _tab == 0;
        [DataSourceProperty] public bool IsGearTab => _tab == 1;
        [DataSourceProperty] public string RoleNameText { get => _roleNameText; set { if (_roleNameText == value) return; _roleNameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string BagTitleText { get => _bagTitleText; set { if (_bagTitleText == value) return; _bagTitleText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string PoolTitleText { get => _poolTitleText; set { if (_poolTitleText == value) return; _poolTitleText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string DisabledTypesText { get => _disabledTypesText; set { if (_disabledTypesText == value) return; _disabledTypesText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string FeedbackText { get => _feedbackText; set { if (_feedbackText == value) return; _feedbackText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string SelectedRetainerNameText { get => _selectedRetainerNameText; set { if (_selectedRetainerNameText == value) return; _selectedRetainerNameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string SelectedSlotText { get => _selectedSlotText; set { if (_selectedSlotText == value) return; _selectedSlotText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmoryBagItemVM> BagItems { get => _bagItems; set { _bagItems = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmoryPoolItemVM> PoolItems { get => _poolItems; set { _poolItems = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmoryRetainerVM> Retainers { get => _retainers; set { _retainers = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmorySlotVM> WeaponSlots { get => _weaponSlots; set { _weaponSlots = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmorySlotVM> ArmorSlots { get => _armorSlots; set { _armorSlots = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmorySlotVM> MountSlots { get => _mountSlots; set { _mountSlots = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmoryEquipItemVM> EquipItems { get => _equipItems; set { _equipItems = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmorySchemeVM> Schemes { get => _schemes; set { _schemes = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmorySquadVM> Squads { get => _squads; set { _squads = value; OnPropertyChanged(); } }
        [DataSourceProperty] public MBBindingList<MeritArmoryGroupItemVM> GroupItems { get => _groupItems; set { _groupItems = value; OnPropertyChanged(); } }

        [DataSourceProperty] public bool IsRoleInfantry => string.Equals(_roleId, RetainerConstants.RoleInfantry, StringComparison.Ordinal);
        [DataSourceProperty] public bool IsRoleArcher => string.Equals(_roleId, RetainerConstants.RoleArcher, StringComparison.Ordinal);
        [DataSourceProperty] public bool IsRoleCavalry => string.Equals(_roleId, RetainerConstants.RoleCavalry, StringComparison.Ordinal);
        [DataSourceProperty] public bool IsRoleHorseArcher => string.Equals(_roleId, RetainerConstants.RoleHorseArcher, StringComparison.Ordinal);

        [DataSourceProperty] public string BagSearchText
        {
            get => _bagSearchText;
            set
            {
                string v = value ?? "";
                if (_bagSearchText == v) return;
                _bagSearchText = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BagSearchLabel));
                OnPropertyChanged(nameof(HasBagSearch));
                RefreshBagPool();
            }
        }
        [DataSourceProperty] public string BagSearchLabel => string.IsNullOrEmpty(_bagSearchText) ? "搜索装备名（点此输入）" : ("搜索：" + _bagSearchText);
        [DataSourceProperty] public bool HasBagSearch => !string.IsNullOrEmpty(_bagSearchText);
        [DataSourceProperty] public bool IsBagTypeAll => _bagTypeFilter == 0;
        [DataSourceProperty] public bool IsBagTypeWeapon => _bagTypeFilter == 1;
        [DataSourceProperty] public bool IsBagTypeShield => _bagTypeFilter == 2;
        [DataSourceProperty] public bool IsBagTypeRanged => _bagTypeFilter == 3;
        [DataSourceProperty] public bool IsBagTypeArmor => _bagTypeFilter == 4;
        [DataSourceProperty] public bool IsBagTypeMount => _bagTypeFilter == 5;
        [DataSourceProperty] public bool IsBagEmpty => _isBagEmpty;
        [DataSourceProperty] public string BagEmptyText => _bagEmptyText;
        [DataSourceProperty] public bool IsPoolEmpty => _isPoolEmpty;
        [DataSourceProperty] public string PoolEmptyText => _poolEmptyText;
        [DataSourceProperty] public bool CanReturnAllToPool => _canReturnAllToPool;
        [DataSourceProperty] public bool IsReturnAllDisabled => !_canReturnAllToPool;
        [DataSourceProperty] public string ReturnAllHintText => _canReturnAllToPool ? "" : "当前子组没有可卸的在役亲兵已穿装备";
        [DataSourceProperty] public string ReturnAllText => _canReturnAllToPool ? "一键卸下本组（退回组池）" : "暂无可卸装备";
        [DataSourceProperty] public bool IsEquipItemsEmpty => EquipItems == null || EquipItems.Count == 0;
        [DataSourceProperty] public bool IsSchemesEmpty => Schemes == null || Schemes.Count == 0;

        public MeritArmoryPanelVM()
        {
            Current = this;
            RefreshAll();
        }

        [DataSourceMethod] public void ExecuteRoleInfantry() { SelectRole(RetainerConstants.RoleInfantry); }
        [DataSourceMethod] public void ExecuteRoleArcher() { SelectRole(RetainerConstants.RoleArcher); }
        [DataSourceMethod] public void ExecuteRoleCavalry() { SelectRole(RetainerConstants.RoleCavalry); }
        [DataSourceMethod] public void ExecuteRoleHorseArcher() { SelectRole(RetainerConstants.RoleHorseArcher); }
        [DataSourceMethod] public void ExecuteTabArmory() { _tab = 0; OnPropertyChanged(nameof(IsArmoryTab)); OnPropertyChanged(nameof(IsGearTab)); RefreshAll(); }
        [DataSourceMethod] public void ExecuteTabGear() { _tab = 1; OnPropertyChanged(nameof(IsArmoryTab)); OnPropertyChanged(nameof(IsGearTab)); RefreshAll(); }
        [DataSourceMethod] public void ExecuteRefresh() { RefreshAll(); }
        [DataSourceMethod] public void ExecuteClose() { MeritArmoryPanelManager.Close(); }

        private void SelectRole(string roleId)
        {
            string role = RetainerGroupService.NormalizeRoleId(roleId);
            if (role == null) return;
            _roleId = role;
            _squadId = RetainerGroupService.DefaultSquadIdForRole(role);
            _selectedRecord = null;
            _selectedSlotIndex = 0;
            _selectedSchemeId = null;
            RefreshAll();
        }

        public void SelectRoleExternal(string roleId) { SelectRole(roleId); }
        public void SelectSquadExternal(string squadId) { SelectSquad(squadId); }

        private void SelectSquad(string squadId)
        {
            RetainerSquad sq = RetainerGroupService.GetSquad(squadId);
            if (sq == null) return;
            _roleId = sq.Role;
            _squadId = sq.Id;
            _selectedRecord = null;
            _selectedSlotIndex = 0;
            _selectedSchemeId = null;
            RefreshAll();
        }

        /// <summary>保证 _roleId 合法、_squadId 属于该始祖组（默认回退到默认子组）。</summary>
        private void EnsureSquad()
        {
            _roleId = RetainerGroupService.NormalizeRoleId(_roleId) ?? RetainerConstants.RoleInfantry;
            string valid = RetainerPoolService.NormalizePoolKey(_squadId);
            RetainerSquad sq = valid == null ? null : RetainerGroupService.GetSquad(valid);
            if (sq == null || !string.Equals(sq.Role, _roleId, StringComparison.Ordinal))
                _squadId = RetainerGroupService.DefaultSquadIdForRole(_roleId);
            else _squadId = sq.Id;
        }

        private string BuildTitleText()
        {
            RetainerSquad sq = RetainerGroupService.GetSquad(_squadId);
            string rn = RetainerGroupService.GetRoleDisplayName(_roleId);
            return sq == null ? rn : (rn + " · " + (sq.Name ?? "子组"));
        }

        private void RefreshGroupItems()
        {
            try
            {
                GroupItems = new MBBindingList<MeritArmoryGroupItemVM>();
                var roles = RetainerGroupService.GetRoleIds();
                for (int i = 0; i < roles.Length; i++)
                {
                    string r = RetainerGroupService.NormalizeRoleId(roles[i]);
                    if (r == null) continue;
                    GroupItems.Add(new MeritArmoryGroupItemVM(this, r, null, RetainerGroupService.GetRoleDisplayName(r), true, r == _roleId));
                    var squads = RetainerGroupService.GetSquads(r);
                    if (squads == null) continue;
                    for (int k = 0; k < squads.Count; k++)
                    {
                        RetainerSquad sq = squads[k];
                        if (sq == null) continue;
                        GroupItems.Add(new MeritArmoryGroupItemVM(this, r, sq.Id, "  " + (sq.Name ?? "子组"), false, sq.Id == _squadId));
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：刷新组列表异常", ex); }
        }

        private void NotifyRoleProps()
        {
            OnPropertyChanged(nameof(IsRoleInfantry));
            OnPropertyChanged(nameof(IsRoleArcher));
            OnPropertyChanged(nameof(IsRoleCavalry));
            OnPropertyChanged(nameof(IsRoleHorseArcher));
        }

        private void NotifyBagTypeProps()
        {
            OnPropertyChanged(nameof(IsBagTypeAll));
            OnPropertyChanged(nameof(IsBagTypeWeapon));
            OnPropertyChanged(nameof(IsBagTypeShield));
            OnPropertyChanged(nameof(IsBagTypeRanged));
            OnPropertyChanged(nameof(IsBagTypeArmor));
            OnPropertyChanged(nameof(IsBagTypeMount));
        }

        private void NotifyReturnAllProps()
        {
            OnPropertyChanged(nameof(CanReturnAllToPool));
            OnPropertyChanged(nameof(IsReturnAllDisabled));
            OnPropertyChanged(nameof(ReturnAllHintText));
            OnPropertyChanged(nameof(ReturnAllText));
        }

        private void NotifyBagEmptyProps()
        {
            OnPropertyChanged(nameof(IsBagEmpty));
            OnPropertyChanged(nameof(BagEmptyText));
            OnPropertyChanged(nameof(IsPoolEmpty));
            OnPropertyChanged(nameof(PoolEmptyText));
        }

        [DataSourceMethod]
        public void ExecuteSearchBag()
        {
            try
            {
                var data = new TextInquiryData(
                    titleText: "搜索背包装备",
                    text: "输入装备名关键词（留空显示全部）；只过滤玩家背包装备列表，不改变组池。",
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "搜索",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(s => { BagSearchText = (s ?? "").Trim(); }),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s => new Tuple<bool, string>(true, "")),
                    soundEventPath: "",
                    defaultInputText: _bagSearchText ?? "");
                InformationManager.ShowTextInquiry(data, false, false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：搜索背包异常", ex); FeedbackText = "搜索异常：" + ex.Message; }
        }

        [DataSourceMethod]
        public void ExecuteClearBagSearch() { BagSearchText = ""; }

        private void SetBagType(int index)
        {
            if (_bagTypeFilter == index) return;
            _bagTypeFilter = index;
            NotifyBagTypeProps();
            RefreshBagPool();
        }
        [DataSourceMethod] public void ExecuteBagTypeAll() { SetBagType(0); }
        [DataSourceMethod] public void ExecuteBagTypeWeapon() { SetBagType(1); }
        [DataSourceMethod] public void ExecuteBagTypeShield() { SetBagType(2); }
        [DataSourceMethod] public void ExecuteBagTypeRanged() { SetBagType(3); }
        [DataSourceMethod] public void ExecuteBagTypeArmor() { SetBagType(4); }
        [DataSourceMethod] public void ExecuteBagTypeMount() { SetBagType(5); }

        private bool BagMatchesFilter(ItemObject item)
        {
            if (item == null) return false;
            if (!string.IsNullOrEmpty(_bagSearchText))
            {
                string nm = item.Name != null ? item.Name.ToString() : "";
                if (nm.IndexOf(_bagSearchText, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            ItemObject.ItemTypeEnum t = item.ItemType;
            switch (_bagTypeFilter)
            {
                case 1:
                    return t == ItemObject.ItemTypeEnum.OneHandedWeapon || t == ItemObject.ItemTypeEnum.TwoHandedWeapon
                        || t == ItemObject.ItemTypeEnum.Polearm || t == ItemObject.ItemTypeEnum.Thrown;
                case 2:
                    return t == ItemObject.ItemTypeEnum.Shield;
                case 3:
                    return t == ItemObject.ItemTypeEnum.Bow || t == ItemObject.ItemTypeEnum.Crossbow
                        || t == ItemObject.ItemTypeEnum.Sling || t == ItemObject.ItemTypeEnum.SlingStones
                        || t == ItemObject.ItemTypeEnum.Arrows || t == ItemObject.ItemTypeEnum.Bolts
                        || t == ItemObject.ItemTypeEnum.Bullets || t == ItemObject.ItemTypeEnum.Pistol
                        || t == ItemObject.ItemTypeEnum.Musket;
                case 4:
                    return t == ItemObject.ItemTypeEnum.HeadArmor || t == ItemObject.ItemTypeEnum.BodyArmor
                        || t == ItemObject.ItemTypeEnum.LegArmor || t == ItemObject.ItemTypeEnum.HandArmor
                        || t == ItemObject.ItemTypeEnum.ChestArmor || t == ItemObject.ItemTypeEnum.Cape;
                case 5:
                    return t == ItemObject.ItemTypeEnum.Horse || t == ItemObject.ItemTypeEnum.HorseHarness;
                default:
                    return true;
            }
        }

        private bool ComputeHasReturnableEquipment()
        {
            try
            {
                List<VeteranRecord> members = RetainerGroupService.GetSquadMembers(_squadId);
                if (members == null) return false;
                for (int m = 0; m < members.Count; m++)
                {
                    VeteranRecord rec = members[m];
                    if (rec == null || !rec.IsRetainer || rec.IsPromoted || !rec.IsAlive) continue;
                    foreach (TaleWorlds.Core.EquipmentIndex idx in RetainerEquipmentService.DisplaySlotOrder)
                    {
                        var slot = RetainerEquipmentService.GetEquippedSlot(rec, idx);
                        if (slot != null && !string.IsNullOrEmpty(slot.ItemId)) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        [DataSourceMethod]
        public void ExecuteReturnAllToPool()
        {
            try
            {
                if (!ComputeHasReturnableEquipment())
                {
                    FeedbackText = "当前子组没有可卸的在役亲兵已穿装备";
                    return;
                }
                // 一键卸下按当前子组：{0} 件（默认子组含该兵种未分组的亲兵）
                int n = RetainerEquipmentService.ReturnAllToPoolForSquad(_squadId);
                FeedbackText = n > 0 ? string.Format("一键卸下：本子组亲兵装备已退回军械库（{0} 件）", n) : "本子组没有穿装备的亲兵";
                RefreshAll();
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：一键卸下异常", ex); FeedbackText = "一键卸下异常：" + ex.Message; }
        }

        internal void DepositItem(MeritArmoryBagItemVM it)
        {
            try
            {
                if (it == null || it.Element.Item == null) return;
                string reason;
                if (RetainerPoolService.TryDepositFromInventory(_squadId, it.Element, it.Amount, out reason))
                {
                    FeedbackText = "已存入军械库：" + it.NameText + " ×" + it.Amount;
                    RefreshAll();
                }
                else { FeedbackText = "存入失败：" + (reason ?? "未知原因"); }
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：存入异常", ex); FeedbackText = "存入异常：" + ex.Message; }
        }

        internal void WithdrawItem(MeritArmoryPoolItemVM it)
        {
            try
            {
                if (it == null) return;
                string reason;
                if (RetainerPoolService.TryWithdrawToInventory(_squadId, it.ItemId, it.ModifierId, it.Count, out reason))
                {
                    FeedbackText = "已取回背包：" + it.NameText + " ×" + it.Count;
                    RefreshAll();
                }
                else { FeedbackText = "取回失败：" + (reason ?? "未知原因"); }
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：取回异常", ex); FeedbackText = "取回异常：" + ex.Message; }
        }

        internal void ToggleDisableRandom(MeritArmoryPoolItemVM it)
        {
            try
            {
                if (it == null) return;
                bool cur = RetainerPoolService.IsItemTypeDisabled(_squadId, it.ItemType);
                RetainerPoolService.SetItemTypeDisabled(_squadId, it.ItemType, !cur);
                FeedbackText = string.Format("{0}：{1}", ItemTypeName(it.ItemType), cur ? "恢复随机" : "禁用随机");
                RefreshAll();
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：禁用随机异常", ex); FeedbackText = "禁用随机异常：" + ex.Message; }
        }

        // ===================== 配装 =====================

        internal void SelectRetainer(MeritArmoryRetainerVM vm)
        {
            if (vm == null) return;
            _selectedRecord = vm.Record as VeteranRecord;
            _selectedSlotIndex = 0;
            RefreshGear();
        }

        internal void SelectSlot(MeritArmorySlotVM vm)
        {
            if (vm == null) return;
            _selectedSlotIndex = vm.SlotIndex;
            RefreshGear();
        }

        internal void ToggleSlotLock(MeritArmorySlotVM vm)
        {
            try
            {
                if (vm == null || _selectedRecord == null) { FeedbackText = "先选一位亲兵"; return; }
                string reason;
                if (RetainerEquipmentService.SetSlotLocked(_selectedRecord, (EquipmentIndex)vm.SlotIndex, !vm.IsLocked, out reason))
                {
                    FeedbackText = string.Format("{0}：{1}", RetainerEquipmentService.GetDisplaySlotName((EquipmentIndex)vm.SlotIndex), vm.IsLocked ? "解锁" : "锁定");
                    RefreshGear();
                }
                else FeedbackText = "锁槽失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：锁槽异常", ex); FeedbackText = "锁槽异常：" + ex.Message; }
        }

        internal void UnequipSlot(MeritArmorySlotVM vm)
        {
            try
            {
                if (vm == null || _selectedRecord == null) { FeedbackText = "先选一位亲兵"; return; }
                string reason;
                if (RetainerEquipmentService.TryUnequipSlotToPool(_selectedRecord, (EquipmentIndex)vm.SlotIndex, out reason))
                {
                    FeedbackText = "已卸下：" + RetainerEquipmentService.GetDisplaySlotName((EquipmentIndex)vm.SlotIndex);
                    RefreshGear();
                }
                else FeedbackText = "卸下失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：卸下异常", ex); FeedbackText = "卸下异常：" + ex.Message; }
        }

        internal void EquipItem(MeritArmoryEquipItemVM vm)
        {
            try
            {
                if (vm == null || _selectedRecord == null) { FeedbackText = "先选一位亲兵"; return; }
                var entry = new RetainerPoolEntry { ItemId = vm.ItemId, ModifierId = vm.ModifierId, Count = 1 };
                string reason;
                if (RetainerEquipmentService.TryAssignPoolEntryToSlot(_selectedRecord, (EquipmentIndex)_selectedSlotIndex, entry, out reason))
                {
                    FeedbackText = string.Format("已装备：{0} → {1}", vm.NameText, RetainerEquipmentService.GetDisplaySlotName((EquipmentIndex)_selectedSlotIndex));
                    RefreshGear();
                }
                else FeedbackText = "装备失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：装备异常", ex); FeedbackText = "装备异常：" + ex.Message; }
        }

        [DataSourceMethod]
        public void ExecuteSaveScheme()
        {
            try
            {
                if (_selectedRecord == null) { FeedbackText = "先选一位亲兵"; return; }
                string name = "方案 " + (RetainerSchemeService.GetSchemes().Count + 1);
                RetainerScheme scheme; string reason;
                if (RetainerSchemeService.TrySaveScheme(name, _selectedRecord, out scheme, out reason))
                {
                    _selectedSchemeId = scheme != null ? scheme.Id : _selectedSchemeId;
                    FeedbackText = "已保存方案：" + name;
                    RefreshGear();
                }
                else FeedbackText = "保存方案失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：保存方案异常", ex); FeedbackText = "保存方案异常：" + ex.Message; }
        }

        internal void SelectScheme(MeritArmorySchemeVM vm)
        {
            if (vm == null) return;
            _selectedSchemeId = vm.SchemeId;
            RefreshGear();
        }

        internal void ApplySchemeToCurrent(MeritArmorySchemeVM vm)
        {
            try
            {
                if (vm == null || _selectedRecord == null) { FeedbackText = "先选一位亲兵"; return; }
                string reason;
                int n = RetainerSchemeService.ApplySchemeToRecord(vm.SchemeId, _selectedRecord, out reason);
                FeedbackText = n >= 0 ? string.Format("已套用「{0}」到当前亲兵（{1} 件）", vm.NameText, n) : "套用失败：" + (reason ?? "未知原因");
                RefreshGear();
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：套用方案异常", ex); FeedbackText = "套用方案异常：" + ex.Message; }
        }

        internal void ApplySchemeToRole(MeritArmorySchemeVM vm)
        {
            try
            {
                if (vm == null) return;
                string reason;
                int n = RetainerSchemeService.ApplySchemeToSquad(vm.SchemeId, _squadId, out reason);
                FeedbackText = n >= 0 ? string.Format("已套用「{0}」到本子组（{1} 件）", vm.NameText, n) : "套用失败：" + (reason ?? "未知原因");
                RefreshGear();
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：套用方案到本组异常", ex); FeedbackText = "套用方案异常：" + ex.Message; }
        }

        internal void DeleteScheme(MeritArmorySchemeVM vm)
        {
            try
            {
                if (vm == null) return;
                string reason;
                if (RetainerSchemeService.TryDeleteScheme(vm.SchemeId, out reason)) { FeedbackText = "已删除方案：" + vm.NameText; if (_selectedSchemeId == vm.SchemeId) _selectedSchemeId = null; RefreshGear(); }
                else FeedbackText = "删除方案失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：删除方案异常", ex); FeedbackText = "删除方案异常：" + ex.Message; }
        }

        /// <summary>通用改名输入框（TextInquiryData：标题 + 当前名 + 确定/取消；最多 20 字）</summary>
        private void ShowRenameDialog(string title, string currentName, Action<string> onOk)
        {
            try
            {
                var data = new TextInquiryData(
                    titleText: title,
                    text: "输入新名字（最多 20 字）",
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(s =>
                    {
                        try
                        {
                            if (string.IsNullOrWhiteSpace(s)) { FeedbackText = "名字不能为空"; return; }
                            onOk(s.Trim());
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("军械库：改名回调异常", ex); }
                    }),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s != null && s.Length <= 20 ? new Tuple<bool, string>(true, "") : new Tuple<bool, string>(false, "名字不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: currentName ?? "");
                InformationManager.ShowTextInquiry(data, false, false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：打开改名输入框异常", ex); }
        }

        internal void RenameScheme(MeritArmorySchemeVM vm)
        {
            if (vm == null) return;
            string id = vm.SchemeId;
            ShowRenameDialog("方案改名", vm.NameText, s =>
            {
                string reason;
                if (RetainerSchemeService.TryRenameScheme(id, s, out reason)) { FeedbackText = "已改名：" + s; RefreshGear(); }
                else FeedbackText = "方案改名失败：" + (reason ?? "未知原因");
            });
        }

        internal void RenameSquad(MeritArmorySquadVM vm)
        {
            if (vm == null) return;
            string id = vm.SquadId;
            ShowRenameDialog("小组改名", vm.NameText, s =>
            {
                string reason;
                if (RetainerGroupService.TryRenameSquad(id, s, out reason)) { FeedbackText = "小组已改名：" + s; RefreshAll(); }
                else FeedbackText = "小组改名失败：" + (reason ?? "未知原因");
            });
        }

        /// <summary>选中方案 → 套用当前亲兵 / 套用本组 / 套用小组（固定按钮行）</summary>
        private MeritArmorySchemeVM FindScheme(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Schemes.Count; i++) { if (Schemes[i] != null && Schemes[i].SchemeId == id) return Schemes[i]; }
            return null;
        }

        [DataSourceMethod]
        public void ExecuteApplySchemeCurrent()
        {
            var vm = FindScheme(_selectedSchemeId);
            if (vm == null) { FeedbackText = "先在方案列表点选一个方案"; return; }
            ApplySchemeToCurrent(vm);
        }

        [DataSourceMethod]
        public void ExecuteApplySchemeRole()
        {
            var vm = FindScheme(_selectedSchemeId);
            if (vm == null) { FeedbackText = "先在方案列表点选一个方案"; return; }
            ApplySchemeToRole(vm);
        }

        [DataSourceMethod]
        public void ExecuteApplySchemeSquad()
        {
            var vm = FindScheme(_selectedSchemeId);
            if (vm == null) { FeedbackText = "先在方案列表点选一个方案"; return; }
            ApplySchemeToSquad(vm);
        }

        internal void ApplySchemeToSquad(MeritArmorySchemeVM vm)
        {
            try
            {
                if (vm == null) return;
                var squads = RetainerGroupService.GetSquads(_roleId);
                if (squads == null || squads.Count == 0) { FeedbackText = "本组还没有小组（配装页左栏可新建小组）"; return; }
                var elements = new List<InquiryElement>();
                for (int i = 0; i < squads.Count; i++)
                {
                    var sq = squads[i];
                    if (sq == null) continue;
                    elements.Add(new InquiryElement(sq.Id, sq.Name ?? "（未命名）", null));
                }
                if (elements.Count == 0) { FeedbackText = "本组还没有小组（配装页左栏可新建小组）"; return; }
                string schemeId = vm.SchemeId; string schemeName = vm.NameText;
                var data = new MultiSelectionInquiryData("套用方案到小组", "把「" + schemeName + "」套用到哪个小组？", elements, true, 1, 1, "确定", "取消",
                    new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string sid = chosen[0].Identifier as string;
                            string reason;
                            int n = RetainerSchemeService.ApplySchemeToSquad(schemeId, sid, out reason);
                            FeedbackText = n >= 0 ? string.Format("已套用「{0}」到小组（{1} 人）", schemeName, n) : "套用失败：" + (reason ?? "未知原因");
                            RefreshGear();
                        }
                        catch (Exception ex2) { MeritModSubModule.LogError("军械库：套用方案到小组回调异常", ex2); }
                    }), null, "", false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：套用方案到小组异常", ex); }
        }

        [DataSourceMethod]
        public void ExecuteCreateSquad()
        {
            try
            {
                var elements = new List<InquiryElement>();
                var roles = RetainerGroupService.GetRoleIds();
                for (int i = 0; i < roles.Length; i++)
                {
                    string r = RetainerGroupService.NormalizeRoleId(roles[i]);
                    if (r == null) continue;
                    elements.Add(new InquiryElement(r, RetainerGroupService.GetRoleDisplayName(r), null));
                }
                var data = new MultiSelectionInquiryData("新建子组", "选这个子组属于哪个兵种（始祖组）？", elements, true, 1, 1, "下一步", "取消",
                    new Action<List<InquiryElement>>(chosen =>
                    {
                        try
                        {
                            if (chosen == null || chosen.Count == 0) return;
                            string role = chosen[0].Identifier as string;
                            if (string.IsNullOrEmpty(role)) return;
                            int n = RetainerGroupService.GetSquads(role).Count + 1;
                            string name = RetainerGroupService.GetRoleDisplayName(role) + n;
                            RetainerSquad squad; string reason;
                            if (RetainerGroupService.TryCreateSquad(role, name, out squad, out reason) && squad != null)
                            {
                                FeedbackText = "已新建子组：" + squad.Name + "（可点改名）";
                                SelectSquad(squad.Id);
                            }
                            else FeedbackText = "新建子组失败：" + (reason ?? "未知原因");
                        }
                        catch (Exception ex2) { MeritModSubModule.LogError("军械库：新建子组回调异常", ex2); }
                    }), null, "", false);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：新建子组异常", ex); FeedbackText = "新建子组异常：" + ex.Message; }
        }

        [DataSourceMethod]
        public void ExecuteRenameCurrentSquad() { RenameSquadById(_squadId); }

        public void RenameSquadById(string squadId)
        {
            try
            {
                RetainerSquad sq = RetainerGroupService.GetSquad(squadId);
                if (sq == null) { FeedbackText = "先选一个子组"; return; }
                string id = sq.Id;
                ShowRenameDialog("子组改名", sq.Name ?? "", s =>
                {
                    string reason;
                    if (RetainerGroupService.TryRenameSquad(id, s, out reason)) { FeedbackText = "子组已改名：" + s; RefreshAll(); }
                    else FeedbackText = "子组改名失败：" + (reason ?? "未知原因");
                });
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：子组改名异常", ex); }
        }

        internal void DeleteSquad(MeritArmorySquadVM vm)
        {
            try
            {
                if (vm == null) return;
                string reason;
                if (RetainerGroupService.TryDeleteSquad(vm.SquadId, out reason)) { FeedbackText = "已删除小组：" + vm.NameText; RefreshAll(); }
                else FeedbackText = "删除小组失败：" + (reason ?? "未知原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("军械库：删除小组异常", ex); FeedbackText = "删除小组异常：" + ex.Message; }
        }

        private static bool IsEquipmentType(ItemObject.ItemTypeEnum t)
        {
            switch (t)
            {
                case ItemObject.ItemTypeEnum.Horse:
                case ItemObject.ItemTypeEnum.OneHandedWeapon:
                case ItemObject.ItemTypeEnum.TwoHandedWeapon:
                case ItemObject.ItemTypeEnum.Polearm:
                case ItemObject.ItemTypeEnum.Arrows:
                case ItemObject.ItemTypeEnum.Bolts:
                case ItemObject.ItemTypeEnum.SlingStones:
                case ItemObject.ItemTypeEnum.Shield:
                case ItemObject.ItemTypeEnum.Bow:
                case ItemObject.ItemTypeEnum.Crossbow:
                case ItemObject.ItemTypeEnum.Sling:
                case ItemObject.ItemTypeEnum.Thrown:
                case ItemObject.ItemTypeEnum.HeadArmor:
                case ItemObject.ItemTypeEnum.BodyArmor:
                case ItemObject.ItemTypeEnum.LegArmor:
                case ItemObject.ItemTypeEnum.HandArmor:
                case ItemObject.ItemTypeEnum.Pistol:
                case ItemObject.ItemTypeEnum.Musket:
                case ItemObject.ItemTypeEnum.Bullets:
                case ItemObject.ItemTypeEnum.ChestArmor:
                case ItemObject.ItemTypeEnum.Cape:
                case ItemObject.ItemTypeEnum.HorseHarness:
                    return true;
                default: return false;
            }
        }

        private static string ItemTypeName(ItemObject.ItemTypeEnum t)
        {
            switch (t)
            {
                case ItemObject.ItemTypeEnum.Horse: return "马匹";
                case ItemObject.ItemTypeEnum.HorseHarness: return "马具";
                case ItemObject.ItemTypeEnum.HeadArmor:
                case ItemObject.ItemTypeEnum.BodyArmor:
                case ItemObject.ItemTypeEnum.LegArmor:
                case ItemObject.ItemTypeEnum.HandArmor:
                case ItemObject.ItemTypeEnum.ChestArmor:
                case ItemObject.ItemTypeEnum.Cape:
                case ItemObject.ItemTypeEnum.Shield: return "防具";
                default: return "武器";
            }
        }

        public void RefreshAll()
        {
            EnsureSquad();
            NotifyRoleProps();
            RefreshGroupItems();
            RefreshBagPool();
            RefreshGear();
            _canReturnAllToPool = ComputeHasReturnableEquipment();
            NotifyReturnAllProps();
        }

        private void RefreshBagPool()
        {
            try
            {
                EnsureSquad();
                RoleNameText = BuildTitleText();
                BagItems = new MBBindingList<MeritArmoryBagItemVM>();
                PoolItems = new MBBindingList<MeritArmoryPoolItemVM>();

                int bagCount = 0;
                int bagTotal = 0;
                bool filterActive = !string.IsNullOrEmpty(_bagSearchText) || _bagTypeFilter != 0;
                var roster = MobileParty.MainParty != null ? MobileParty.MainParty.ItemRoster : null;
                if (roster != null)
                {
                    int n = roster.Count;
                    for (int i = 0; i < n; i++)
                    {
                        ItemRosterElement re = roster.GetElementCopyAtIndex(i);
                        EquipmentElement el = re.EquipmentElement;
                        if (el.Item == null) continue;
                        if (!IsEquipmentType(el.Item.ItemType)) continue;
                        int amount = re.Amount;
                        if (amount <= 0) continue;
                        bagTotal += amount;
                        if (!BagMatchesFilter(el.Item)) continue;
                        BagItems.Add(new MeritArmoryBagItemVM(this, el, amount));
                        bagCount += amount;
                    }
                }
                BagTitleText = filterActive
                    ? string.Format("玩家背包（装备类 {0}/{1} 件）", bagCount, bagTotal)
                    : string.Format("玩家背包（装备类 {0} 件）", bagCount);
                _isBagEmpty = BagItems.Count == 0;
                _bagEmptyText = !_isBagEmpty ? "" : (filterActive ? "没有符合搜索/类型条件的装备" : "背包暂无可搬运装备");

                var entries = RetainerPoolService.GetEntries(_squadId);
                int poolCount = 0;
                if (entries != null)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var e = entries[i];
                        if (e == null || string.IsNullOrEmpty(e.ItemId) || e.Count <= 0) continue;
                        PoolItems.Add(new MeritArmoryPoolItemVM(this, _squadId, e));
                        poolCount += e.Count;
                    }
                }
                RetainerSquad curSq = RetainerGroupService.GetSquad(_squadId);
                PoolTitleText = string.Format("军械库 · {0}（{1} 件）", curSq != null ? (curSq.Name ?? "子组") : RoleNameText, poolCount);
                _isPoolEmpty = PoolItems.Count == 0;
                _poolEmptyText = _isPoolEmpty ? "当前子组装备池为空：可从玩家背包装入，或从亲兵卸下退回。" : "";
                NotifyBagEmptyProps();

                var disabled = RetainerPoolService.GetDisabledItemTypes(_squadId);
                if (disabled != null && disabled.Count > 0)
                {
                    var nm = new List<string>();
                    for (int i = 0; i < disabled.Count; i++)
                    {
                        ItemObject.ItemTypeEnum dt;
                        if (Enum.TryParse(disabled[i], true, out dt)) nm.Add(ItemTypeName(dt));
                        else nm.Add(disabled[i]);
                    }
                    DisabledTypesText = "已禁用随机：" + string.Join("、", nm.ToArray());
                }
                else DisabledTypesText = "已禁用随机：无";
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("军械库：刷新搬运异常", ex);
                FeedbackText = "刷新异常：" + ex.Message;
            }
        }

        private void RefreshGear()
        {
            try
            {
                EnsureSquad();
                RoleNameText = BuildTitleText();
                Retainers = new MBBindingList<MeritArmoryRetainerVM>();
                // 本子组亲兵（在役、未晋升；默认子组含该兵种未显式分组的亲兵）
                List<VeteranRecord> list = RetainerGroupService.GetSquadMembers(_squadId);
                if (_selectedRecord == null || !list.Contains(_selectedRecord)) _selectedRecord = list.Count > 0 ? list[0] : null;
                for (int i = 0; i < list.Count; i++)
                {
                    var v = list[i];
                    string nm = !string.IsNullOrEmpty(v.CustomName) ? v.CustomName : (!string.IsNullOrEmpty(v.GivenName) ? v.GivenName : (v.TroopId ?? "亲兵"));
                    Retainers.Add(new MeritArmoryRetainerVM(this, v, nm, ReferenceEquals(v, _selectedRecord)));
                }
                SelectedRetainerNameText = _selectedRecord == null ? "本组暂无亲兵" : ("亲兵：" + (!string.IsNullOrEmpty(_selectedRecord.CustomName) ? _selectedRecord.CustomName : (!string.IsNullOrEmpty(_selectedRecord.GivenName) ? _selectedRecord.GivenName : _selectedRecord.TroopId)));
                if (_selectedRecord == null) SelectedRetainerNameText = "本组暂无亲兵";

                // 槽位：界面只列 11 个显示槽（武器1~4 + 防具5 + 坐骑2）；原生 ExtraWeaponSlot(4) 不在界面显示（数据/自动配装仍保留）
                WeaponSlots = new MBBindingList<MeritArmorySlotVM>();
                ArmorSlots = new MBBindingList<MeritArmorySlotVM>();
                MountSlots = new MBBindingList<MeritArmorySlotVM>();
                if (!RetainerEquipmentService.IsDisplayedSlot((EquipmentIndex)_selectedSlotIndex)) _selectedSlotIndex = 0;
                for (int di = 0; di < RetainerEquipmentService.DisplaySlotOrder.Length; di++)
                {
                    EquipmentIndex slotIdx = RetainerEquipmentService.DisplaySlotOrder[di];
                    int s = (int)slotIdx;
                    string itemName = "（空）"; bool locked = false;
                    if (_selectedRecord != null)
                    {
                        var slot = RetainerEquipmentService.GetEquippedSlot(_selectedRecord, slotIdx);
                        if (slot != null && !string.IsNullOrEmpty(slot.ItemId))
                        {
                            var it = RetainerPoolService.GetItemObject(slot.ItemId);
                            itemName = it != null && it.Name != null ? it.Name.ToString() : "（物品无法解析）";
                            locked = slot.Locked;
                        }
                    }
                    var vm = new MeritArmorySlotVM(this, s, RetainerEquipmentService.GetDisplaySlotName(slotIdx) + ": " + itemName + (locked ? " [锁]" : ""), locked, s == _selectedSlotIndex);
                    if (slotIdx <= EquipmentIndex.Weapon3) WeaponSlots.Add(vm);
                    else if (slotIdx <= EquipmentIndex.Cape) ArmorSlots.Add(vm);
                    else MountSlots.Add(vm);
                }
                SelectedSlotText = "当前槽：" + RetainerEquipmentService.GetDisplaySlotName((EquipmentIndex)_selectedSlotIndex);

                // 可装备到当前槽的池物品（当前子组的池）
                EquipItems = new MBBindingList<MeritArmoryEquipItemVM>();
                var entries = RetainerPoolService.GetEntries(_squadId);
                if (entries != null)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var e = entries[i];
                        if (e == null || string.IsNullOrEmpty(e.ItemId) || e.Count <= 0) continue;
                        var it = RetainerPoolService.GetItemObject(e.ItemId);
                        if (it == null) continue;
                        bool fits = false;
                        try { fits = Equipment.IsItemFitsToSlot((EquipmentIndex)_selectedSlotIndex, it); } catch { }
                        if (!fits) continue;
                        string nm = it.Name != null ? it.Name.ToString() : "?";
                        var mod = RetainerPoolService.GetItemModifier(e.ModifierId);
                        if (mod != null && mod.Name != null) nm += "（" + mod.Name.ToString() + "）";
                        EquipItems.Add(new MeritArmoryEquipItemVM(this, e, nm));
                    }
                }

                // 方案
                Schemes = new MBBindingList<MeritArmorySchemeVM>();
                var schemes = RetainerSchemeService.GetSchemes();
                if (schemes != null)
                {
                    for (int i = 0; i < schemes.Count; i++)
                    {
                        var sc = schemes[i];
                        if (sc == null) continue;
                        Schemes.Add(new MeritArmorySchemeVM(this, sc.Id, sc.Name ?? "（未命名）", _selectedSchemeId == sc.Id));
                    }
                }

                // 小组（本兵种组）
                Squads = new MBBindingList<MeritArmorySquadVM>();
                var squads = RetainerGroupService.GetSquads(_roleId);
                if (squads != null)
                {
                    for (int i = 0; i < squads.Count; i++)
                    {
                        var sq = squads[i];
                        if (sq == null) continue;
                        Squads.Add(new MeritArmorySquadVM(this, sq.Id, sq.Name ?? "（未命名）"));
                    }
                }
                OnPropertyChanged(nameof(IsEquipItemsEmpty));
                OnPropertyChanged(nameof(IsSchemesEmpty));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("军械库：刷新配装异常", ex);
                FeedbackText = "刷新配装异常：" + ex.Message;
            }
        }

        public override void OnFinalize()
        {
            if (ReferenceEquals(Current, this)) Current = null;
            base.OnFinalize();
        }
    }
}
