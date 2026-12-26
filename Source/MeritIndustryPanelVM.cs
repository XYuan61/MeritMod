using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院产业面板的 ViewModel（模块 B 深化 · 模拟经营面板）。
    /// 对应母本 `PrefabTemplates\Panels\MeritIndustryPanel.v1.3.xml / .v1.4.xml`。
    ///
    /// 绑定对照（改 Prefab 时务必同步）：
    ///   SummaryText      → 顶部「等级 N · 槽位 已用/总数」
    ///   BuiltRows        → 左栏列表「已建造」
    ///   BuildableRows    → 右栏列表「可建造」（未解锁的也在这里，名称置灰）
    ///   HintText         → 底部提示
    ///   ExecuteSelectBuilt / ExecuteRemove      → 左栏选中 / 底部「拆除」
    ///   ExecuteSelectBuildable / ExecuteBuild   → 右栏选中 / 底部「建造」
    ///   ExecuteClose                            → 关闭
    /// </summary>
    public class MeritIndustryPanelVM : ViewModel
    {
        private readonly Settlement _settlement;

        private MBBindingList<MeritIndustryItemVM> _builtRows = new MBBindingList<MeritIndustryItemVM>();
        private MBBindingList<MeritIndustryItemVM> _buildableRows = new MBBindingList<MeritIndustryItemVM>();
        private string _summaryText = "";
        private string _hintText = "";
        private MeritIndustryItemVM _selectedBuilt;
        private MeritIndustryItemVM _selectedBuildable;

        public MeritIndustryPanelVM(Settlement s)
        {
            _settlement = s;
            Refresh();
        }

        [DataSourceProperty] public MBBindingList<MeritIndustryItemVM> BuiltRows { get { return _builtRows; } }
        [DataSourceProperty] public MBBindingList<MeritIndustryItemVM> BuildableRows { get { return _buildableRows; } }

        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set { if (value != _summaryText) { _summaryText = value; OnPropertyChanged("SummaryText"); } }
        }

        /// <summary>
        /// 表头第三行：**当前头人的增益总效果**（ 维护者要求加在「等级 / 产业槽位」之下）。
        /// 平民头人每人 +10% 产出，这里显示人数与合计（例：平民头人 3 人 · 产出 +30%）。
        ///
        /// ⚠️ 做成**只读计算属性**：该值只在驻留头人变动时改变，而面板每次打开都会重建 VM，
        ///   因此算一次即可，无需去动 `Refresh()` 的赋值区（那里改起来牵扯面更大）。
        /// </summary>
        [DataSourceProperty]
        public string HeadmanBonusText
        {
            get
            {
                try
                {
                    int c = MeritHallManager.CountCommonerHeadmen(_settlement);
                    return c > 0
                        ? string.Format("头人增益：平民头人 {0} 人 · 产出 +{1}%", c, c * 10)
                        : "头人增益：暂无平民头人 · 产出 +0%";
                }
                catch { return ""; }
            }
        }

        [DataSourceProperty]
        public string HintText
        {
            get { return _hintText; }
            set { if (value != _hintText) { _hintText = value; OnPropertyChanged("HintText"); } }
        }

        /// <summary>重建两个列表（建造/拆除后调一次）</summary>
        public void Refresh()
        {
            try
            {
                MeritHallRecord rec = MeritHallManager.FindHall(_settlement);
                int level = rec != null ? rec.Level : 1;
                int slots = MeritIndustryData.GetSlotCount(level);
                int used = MeritIndustryService.GetUsedSlots(_settlement);

                SummaryText = string.Format("等级 {0} · 产业槽位 {1}/{2}（槽位 = 荣军院等级）", level, used, slots);
                HintText = "选中一项后点下方按钮执行。产业每晚产出，产物进荣军院贮藏处；平民头人每人 +10% 产量。";

                _builtRows.Clear();
                _buildableRows.Clear();
                _selectedBuilt = null;
                _selectedBuildable = null;

                List<string> built = MeritIndustryService.GetBuilt(_settlement);
                for (int i = 0; i < built.Count; i++)
                {
                    MeritIndustryData.Industry ind = MeritIndustryData.Find(built[i]);
                    if (ind == null) continue;
                    // ⚠️ 显示**中文物品名**（不要给玩家看 grain/hardwood 这种英文 id）
                    // ⚠️ 不用 emoji（🔒 之类游戏字体没有字形，会显示成方框），也不用全角空格。
                    string itemName = MeritIndustryData.GetItemDisplayName(ind.ItemId);
                    _builtRows.Add(new MeritIndustryItemVM(this, ind.Key, ind.DisplayName,
                        string.Format("产出 {0} x{1}/天", itemName, ind.BaseYield),
                        false));
                }

                // 右栏：可建造 + 未解锁（未解锁排在后面、名称置灰）
                MeritHallRecord r2 = MeritHallManager.FindHall(_settlement);
                for (int i = 0; i < MeritIndustryData.All.Count; i++)
                {
                    MeritIndustryData.Industry ind = MeritIndustryData.All[i];
                    if (built.Contains(ind.Key)) continue;

                    bool locked = r2 != null && ind.RequiredLevel > r2.Level;
                    string itemName = MeritIndustryData.GetItemDisplayName(ind.ItemId);
                    //  维护者要求「右侧产出和花费分两行写」⇒ 产出进 detail(OutputText)、造价单独给 CostText
                    string detail = locked
                        ? string.Format("需要 {0} 级荣军院才能建", ind.RequiredLevel)
                        : string.Format("产出 {0} x{1}/天", itemName, ind.BaseYield);
                    string costText = locked ? null : string.Format("造价 {0} 第纳尔", ind.Cost);

                    _buildableRows.Add(new MeritIndustryItemVM(this, ind.Key, ind.DisplayName, detail, locked, costText));
                }

                OnPropertyChanged("BuiltRows");
                OnPropertyChanged("BuildableRows");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryPanelVM.Refresh异常", ex);
            }
        }

        /// <summary>
        /// 统一的"某一行被点了"入口。
        /// ⚠️⚠️ 关键：`Command.Click` 是在**该行的 DataContext（= 行 VM）** 上找方法，
        ///   所以真正被 Gauntlet 调用的是 `MeritIndustryItemVM.ExecuteSelect()`，
        ///   它再回调到这里（实测：把方法写在根 VM 上时点击完全没有反应，只有音效）。
        /// </summary>
        public void SelectItem(MeritIndustryItemVM item)
        {
            try
            {
                if (item == null) return;

                if (_builtRows.Contains(item))
                {
                    _selectedBuilt = item;
                    for (int i = 0; i < _builtRows.Count; i++)
                        _builtRows[i].IsSelected = ReferenceEquals(_builtRows[i], item);
                    OnPropertyChanged("HasSelectedBuilt");
                    MeritDebug.Log("荣军院", string.Format("[产业面板] 左栏选中 {0}", item.Key));
                }
                else if (_buildableRows.Contains(item))
                {
                    _selectedBuildable = item;
                    for (int i = 0; i < _buildableRows.Count; i++)
                        _buildableRows[i].IsSelected = ReferenceEquals(_buildableRows[i], item);
                    OnPropertyChanged("HasSelectedBuildable");
                    MeritDebug.Log("荣军院", string.Format("[产业面板] 右栏选中 {0}", item.Key));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryPanelVM.SelectItem异常", ex);
            }
        }

        public void ExecuteSelectBuilt(MeritIndustryItemVM item) { SelectItem(item); }

        public void ExecuteSelectBuildable(MeritIndustryItemVM item) { SelectItem(item); }

        [DataSourceProperty] public bool HasSelectedBuilt { get { return _selectedBuilt != null; } }
        [DataSourceProperty] public bool HasSelectedBuildable { get { return _selectedBuildable != null; } }

        public void ExecuteRemove()
        {
            try
            {
                if (_selectedBuilt == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一个已建造的产业。"));
                    return;
                }
                string reason;
                if (!MeritIndustryService.Remove(_settlement, _selectedBuilt.Key, out reason) && !string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage("拆不了：" + reason));
                Refresh();
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteRemove异常", ex); }
        }

        public void ExecuteBuild()
        {
            try
            {
                if (_selectedBuildable == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一个要建造的产业。"));
                    return;
                }
                string reason;
                if (!MeritIndustryService.Build(_settlement, _selectedBuildable.Key, out reason) && !string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage("建不了：" + reason));
                Refresh();
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteBuild异常", ex); }
        }

        public void ExecuteClose()
        {
            // ⚠️ Manager 在 `MeritMod.UI` 命名空间（照抄 TavernPanelManager），这里用全限定名。
            try { MeritMod.UI.MeritIndustryPanelManager.Close(); }
            catch (Exception ex) { MeritModSubModule.LogError("MeritIndustryPanelVM.ExecuteClose异常", ex); }
        }
    }

    /// <summary>面板里的一行（左栏/右栏共用）</summary>
    public class MeritIndustryItemVM : ViewModel
    {
        private bool _isSelected;
        private readonly bool _locked;
        private readonly MeritIndustryPanelVM _owner;

        // ⚠️ 参数不用 `MeritIndustryData.Industry`（它是 internal 嵌套类型，出现在 public 构造函数签名里会报
        //    CS0051「可访问性不一致」）⇒ 拆成基本类型传入。
        public MeritIndustryItemVM(MeritIndustryPanelVM owner, string key, string name, string detail, bool locked,
            string costText = null)
        {
            _owner = owner;
            Key = key ?? "";
            NameText = string.IsNullOrEmpty(name) ? "?" : name;
            // detail = 产出说明、costText = 花费说明
            // （ 维护者要求「右侧产出和花费分两行写」，故拆成两个绑定；
            //   DetailText 保留为产出，兼容其它引用）
            DetailText = detail;
            OutputText = detail;
            CostText = costText;
            _locked = locked;
        }

        /// <summary>
        /// ⚠️⚠️ **这个方法必须留在行 VM 上** —— Prefab 里 `Command.Click="ExecuteSelect"` 是在
        ///   该行的 DataContext（行 VM）上找方法的。写在根 VM 上时点击会静默失败（有音效、无动作）。
        /// </summary>
        public void ExecuteSelect()
        {
            if (_owner != null) _owner.SelectItem(this);
        }

        public string Key { get; private set; }

        [DataSourceProperty]
        public string NameText { get; private set; }

        [DataSourceProperty]
        public string DetailText { get; private set; }

        /// <summary>右侧第一行：产出（ 起与花费分行显示）</summary>
        [DataSourceProperty]
        public string OutputText { get; private set; }

        /// <summary>右侧第二行：花费（已建造的行不含花费，此处为空）</summary>
        [DataSourceProperty]
        public string CostText { get; private set; }

        /// <summary>未解锁的产业名称置灰（Prefab 里用 Brush.FontColor="@NameColor"）</summary>
        [DataSourceProperty]
        public string NameColor { get { return _locked ? "#777777FF" : "#FFFFFFFF"; } }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            // ⚠️ 用**无参** OnPropertyChanged()（与功勋面板 VeteranItemVM 一致）——
            //    Gauntlet 对行内控件的 `@IsSelected` 绑定，走无参通知最稳。
            set { if (value != _isSelected) { _isSelected = value; OnPropertyChanged(); } }
        }
    }
}
