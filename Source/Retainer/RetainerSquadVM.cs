using System;
using System.Collections.Generic;
using Bannerlord.UIExtenderEx.Attributes;
using System.Text;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Retainer
{
    /// <summary>部队界面只读亲兵小组宽横条行；点击仅切换选中高亮，从不修改原生 roster。</summary>
    public sealed class RetainerSquadVM : ViewModel
    {
        public string SquadId { get; }
        private readonly Action<RetainerSquadVM> _onSelect;
        private CharacterImageIdentifierVM _portrait;
        private string _nameText;
        private string _roleTagText;
        private string _memberCountText;
        private string _avgSummaryText;
        private HintViewModel _hint;
        private bool _isSelected;

        [DataSourceProperty] public CharacterImageIdentifierVM Portrait { get => _portrait; set { if (_portrait == value) return; _portrait = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string NameText { get => _nameText; set { if (_nameText == value) return; _nameText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string RoleTagText { get => _roleTagText; set { if (_roleTagText == value) return; _roleTagText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string MemberCountText { get => _memberCountText; set { if (_memberCountText == value) return; _memberCountText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public string AvgSummaryText { get => _avgSummaryText; set { if (_avgSummaryText == value) return; _avgSummaryText = value; OnPropertyChanged(); } }
        [DataSourceProperty] public HintViewModel Hint { get => _hint; set { if (_hint == value) return; _hint = value; OnPropertyChanged(); } }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }

        public RetainerSquadVM(RetainerSquadDisplayData data, bool selected = false, Action<RetainerSquadVM> onSelect = null)
        {
            _onSelect = onSelect;
            SquadId = data?.SquadId ?? string.Empty;
            Portrait = data?.Portrait;
            string squadName = data?.SquadName ?? string.Empty;
            NameText = string.IsNullOrEmpty(squadName) ? "未命名小组" : squadName;
            string roleName = string.Empty;
            try { roleName = RetainerGroupService.GetRoleDisplayName(data?.RoleId); } catch { }
            RoleTagText = string.IsNullOrEmpty(roleName) ? "亲兵" : (roleName + " · 亲兵");
            MemberCountText = data == null ? string.Empty : ("人数 " + data.Count);
            AvgSummaryText = data?.AvgSummaryText ?? string.Empty;
            _isSelected = selected;
            Hint = new HintViewModel(new TextObject(BuildHintText(data, roleName)));
        }

        /// <summary>只读点击行为：通知宿主行互斥高亮；不改任何部队或档案数据。</summary>
        [DataSourceMethod]
        public void ExecuteSelect()
        {
            if (_onSelect != null) _onSelect(this);
            else IsSelected = !IsSelected;
        }

        private static string BuildHintText(RetainerSquadDisplayData data, string roleName)
        {
            var sb = new StringBuilder();
            try
            {
                string groupName = data == null || string.IsNullOrEmpty(data.SquadName) ? "未命名小组" : data.SquadName;
                string label = string.IsNullOrEmpty(roleName) ? "亲兵" : (roleName + " · 亲兵");
                sb.Append("亲兵小组：").Append(groupName).Append("（").Append(label).Append("）");
                sb.Append("\n人数：").Append(data == null ? 0 : data.Count).Append(" 人（主队存活在役亲兵）");
                if (data != null && !string.IsNullOrEmpty(data.AvgSummaryText)) sb.Append("\n").Append(data.AvgSummaryText);
                var items = new List<string>();
                if (data != null && data.Equipment != null)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        EquipmentElement el = data.Equipment[(EquipmentIndex)i];
                        if (el.Item != null && el.Item.Name != null) items.Add(el.Item.Name.ToString());
                    }
                }
                sb.Append("\n代表配装：").Append(items.Count == 0 ? "（无）" : string.Join(" / ", items.ToArray()));
                sb.Append("\n点击仅切换本行高亮；不会修改部队或装备。");
            }
            catch
            {
                return "亲兵小组";
            }
            return sb.ToString();
        }
    }
}
