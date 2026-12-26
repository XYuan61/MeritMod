using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【战斗职位】面板（维护者要求：「显示当前的总职位加成」）。
    ///
    /// - 母本 = `MeritCombatRolePanel.v1.3/.v1.4.xml`（**从英雄功勋母本复制**，只改了标题/空列表文案/控件 Id 前缀），
    ///   ⇒ 样式与英雄功勋、侍从档案 **1:1**：左列列表（筛选 + 排序）、右列三块详情，履历复用 `MeritHistoryVM`。
    /// - 数据全部来自 `MeritCombatRoleOverviewService`（**只读**，不改任何数据、不碰存档）。
    /// - 右列「总增益」区块 = **当前所有战斗职位的合计加成**（同一属性取最强，与战斗同一算法）；
    ///   选中某人时，上方显示**他本人**的职位信息与战绩（复用 `VeteranItemVM` 那套绑定）。
    /// - ⚠️ 合计增益是「若这些人在同一编队」的口径；实战按编队分别发 —— 面板里写明了，并给出本场实际覆盖人数。
    /// </summary>
    public class MeritCombatRolePanelVM : ViewModel
    {
        public static MeritCombatRolePanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _holders;
        private VeteranItemVM _selected;
        private string _countText;
        private string _identityText;
        private string _combatText;
        private string _lifeText;
        private int _filter;
        private int _sortMode;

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

        /// <summary>列表数据源（母本绑定 `{Heroes}` —— 沿用英雄功勋母本的绑定名，面板 XML 因此零改动）</summary>
        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Heroes
        {
            get => _holders;
            set { _holders = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedHero
        {
            get => _selected;
            set
            {
                _selected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelected));
                BuildDetail();
            }
        }

        [DataSourceProperty]
        public bool HasSelected => _selected != null;

        [DataSourceProperty]
        public string CountText
        {
            get => _countText;
            set { _countText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string IdentityText
        {
            get => _identityText;
            set { _identityText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CombatText
        {
            get => _combatText;
            set { _combatText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LifeText
        {
            get => _lifeText;
            set { _lifeText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool NoHeroes => _holders == null || _holders.Count == 0;

        [DataSourceProperty]
        public MeritHistoryVM History { get; }

        public MeritCombatRolePanelVM()
        {
            Current = this;
            Heroes = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            _filter = 0;
            _sortMode = 0;

            // 打开前先把档案状态同步一次（阵亡/位置），与侍从档案、英雄功勋同一套
            try { MeritDataManager.SyncPromotedSquires(MeritDataManager.GetCurrentDay()); }
            catch (Exception ex) { MeritModSubModule.LogError("战斗职位：状态同步异常", ex); }

            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活持有职位者", "阵亡持有职位者" }, 0, OnFilterSelected);
            SortSelector = new CampaignOptionSelectorVM(
                new List<string> { "按职位", "按战功", "按档位" }, 0, OnSortSelected);

            Refresh();
        }

        private void OnFilterSelected(SelectorVM<SelectorItemVM> selector)
        {
            _filter = selector.SelectedIndex;
            Refresh();
        }

        private void OnSortSelected(SelectorVM<SelectorItemVM> selector)
        {
            _sortMode = selector.SelectedIndex;
            Refresh();
        }

        private void Refresh()
        {
            Heroes.Clear();
            _selected = null;
            OnPropertyChanged(nameof(HasSelected));
            IdentityText = CombatText = "";

            bool wantAlive = _filter == 0;

            try
            {
                var resolved = new List<KeyValuePair<VeteranRecord, CharacterObject>>();
                foreach (VeteranRecord rec in MeritCombatRoleOverviewService.BuildRoster())
                {
                    if (rec == null || string.IsNullOrEmpty(rec.TitleKindId)) continue;
                    if (rec.IsAlive != wantAlive) continue;

                    CharacterObject ch = MeritCombatRoleOverviewService.ResolveCharacter(rec);
                    if (ch == null) continue;      // 拿不到形象就不进列表（同侍从档案/英雄功勋）
                    resolved.Add(new KeyValuePair<VeteranRecord, CharacterObject>(rec, ch));
                }

                var key = SortKey();
                foreach (var kv in resolved
                             .OrderByDescending(p => key(p.Key))
                             .ThenByDescending(p => p.Key.MeritScore)
                             .ThenByDescending(p => p.Key.TotalKills))
                {
                    Heroes.Add(new MeritCombatRoleItemVM(kv.Key, kv.Value));
                }

                if (Heroes.Count > 0) SelectHero(Heroes[0]);

                CountText = string.Format("{0}（{1} 人）｜{2}",
                    wantAlive ? "存活持有职位者" : "阵亡持有职位者", Heroes.Count,
                    MeritCombatRoleOverviewService.BuildQuotaText());
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：刷新异常", ex);
            }

            // ⭐ 总增益区块**始终显示**（不依赖选中谁）：这就是维护者要的"当前总职位加成"
            try
            {
                var sb = new StringBuilder();
                sb.Append(MeritCombatRoleOverviewService.BuildSummaryText());
                string live = MeritCombatRoleOverviewService.BuildLiveText();
                if (!string.IsNullOrEmpty(live))
                {
                    sb.AppendLine();
                    sb.AppendLine(live);
                }
                LifeText = sb.ToString();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：生成总增益异常", ex);
                LifeText = "总增益生成失败，请看运行日志。";
            }

            OnPropertyChanged(nameof(NoHeroes));
        }

        /// <summary>排序键：0 按职位（种类在表里的顺序）1 按战功 2 按档位</summary>
        private Func<VeteranRecord, int> SortKey()
        {
            switch (_sortMode)
            {
                case 1: return v => v.MeritScore;
                case 2: return v => MeritCombatRoleAuraBehavior.TierFactor(v);
                default:
                    return v =>
                    {
                        for (int i = 0; i < MeritCombatRoleData.All.Count; i++)
                            if (MeritCombatRoleData.All[i].Id == v.TitleKindId) return MeritCombatRoleData.All.Count - i;
                        return 0;
                    };
            }
        }

        public void SelectHero(VeteranItemVM item)
        {
            if (_selected != null) _selected.IsSelected = false;
            SelectedHero = item;
            if (_selected != null) _selected.IsSelected = true;
        }

        /// <summary>右列两块：上＝他本人的职位信息，下＝他本人的战绩（与英雄功勋同一排版）</summary>
        private void BuildDetail()
        {
            if (_selected?.Record == null)
            {
                IdentityText = CombatText = "";
                return;
            }

            VeteranRecord r = _selected.Record;

            string state;
            if (!r.IsAlive) state = "已阵亡";
            else if (r.IsPromoted) state = "已晋升";
            else state = "在役";

            var id = new StringBuilder();
            id.AppendLine(string.Format("姓名：{0}", _selected.TroopName));
            id.AppendLine();
            id.AppendLine(string.Format("状态：{0}", state));
            id.AppendLine();
            id.AppendLine(MeritCombatRoleOverviewService.BuildHolderText(r));
            IdentityText = id.ToString();

            var cb = new StringBuilder();
            cb.AppendLine(string.Format("战功：{0}", r.MeritScore));
            cb.AppendLine();
            cb.AppendLine(string.Format("巨大战功：{0}", r.GreatMeritCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("服役天数：{0} 天", r.ServiceDays));
            cb.AppendLine();
            cb.AppendLine(string.Format("总击杀：{0}", r.TotalKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("参战次数：{0}", r.BattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军击杀 / 领军战斗：{0} / {1}", r.LeadKills, r.LeadBattleCount));
            CombatText = cb.ToString();
        }

        /// <summary>打开选中者的履历（复用英雄功勋那套弹窗）</summary>
        public void ExecuteShowHistory()
        {
            if (_selected != null) History?.Show(_selected);
        }

        /// <summary>
        /// 【战斗职位】按钮（维护者要求：这个面板里也要能**管理**，不能只"查看履历"）。
        /// ⚠️ 判据与写入全在 `MeritCombatRolePickerUI` → `MeritCombatRoleService`（唯一写入口）。
        /// ⚠️ 两个面板的入口同款；本面板同时列**在役老兵**与**已晋升的侍从** ⇒ 传 `allowPromoted: true`。
        /// </summary>
        public void ExecuteChangeCombatRole()
        {
            try
            {
                VeteranRecord r = _selected != null ? _selected.Record : null;
                if (r == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位持有职位者"));
                    return;
                }
                MeritCombatRolePickerUI.Show(r, true, Refresh);
            }
            catch (Exception ex) { MeritModSubModule.LogError("战斗职位面板：职位入口异常", ex); }
        }

        /// <summary>【头衔】按钮（= 称呼）—— 只改称谓：无战场效果、不占名额。</summary>
        public void ExecuteChangeTitle()
        {
            try
            {
                VeteranRecord r = _selected != null ? _selected.Record : null;
                if (r == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位持有职位者"));
                    return;
                }
                MeritTitleNameUI.Show(r, true, Refresh);
            }
            catch (Exception ex) { MeritModSubModule.LogError("战斗职位面板：头衔入口异常", ex); }
        }

        public void ExecuteClose()
        {
            MeritCombatRolePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
            base.OnFinalize();
        }
    }
}
