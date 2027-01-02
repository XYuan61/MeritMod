using System;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 老兵列表项VM —— 头像 + 兵种名 + 击杀数 + 服役天数 + 入伍地 + 状态
    /// </summary>
    public class VeteranItemVM : ViewModel
    {
        private string _troopName;
        private string _killText;
        private string _serviceText;
        private string _originText;
        private string _statusText;
        private bool _isAlive;
        private bool _isSelected;
        private bool _isHeader;
        private string _headerText;
        private string _metaText;

        public VeteranRecord Record { get; }
        public CharacterObject Character { get; }

        private CharacterImageIdentifierVM _portrait;
        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get => _portrait;
            set { _portrait = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TroopName
        {
            get => _troopName;
            set { _troopName = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string KillText
        {
            get => _killText;
            set { _killText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string ServiceText
        {
            get => _serviceText;
            set { _serviceText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string OriginText
        {
            get => _originText;
            set { _originText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        /// <summary>列表行末行：服役天数 · 招募/阵亡日期（合并显示，给名字与战功行让出宽度）。</summary>
        [DataSourceProperty]
        public string MetaText
        {
            get => _metaText;
            set { _metaText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsAlive
        {
            get => _isAlive;
            set { _isAlive = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsDead)); }
        }

        [DataSourceProperty]
        public bool IsDead => !_isAlive;

        [DataSourceProperty]
        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsNotSelected)); }
        }

        /// <summary>未选中态（用于选中行战功数字切成高对比暖白，未选保持红橙）。</summary>
        [DataSourceProperty]
        public bool IsNotSelected => !_isSelected;

        /// <summary>分组标题行（亲兵按四兵种组/小组、士兵按兵种分组）；标题行不参与选中。</summary>
        [DataSourceProperty]
        public bool IsHeader => _isHeader;

        [DataSourceProperty]
        public bool IsNotHeader => !_isHeader;

        [DataSourceProperty]
        public string HeaderText => _headerText;

        [DataSourceProperty]
        public bool IsVeteran => Record != null && Record.IsVeteran;

        [DataSourceProperty]
        public bool IsNamed => Record != null && Record.IsNamed;

        /// <summary>分组标题行（无档案）。</summary>
        public VeteranItemVM(string headerText)
        {
            _isHeader = true;
            _headerText = headerText ?? "";
        }

        public VeteranItemVM(VeteranRecord record, CharacterObject character)
        {
            Record = record;
            Character = character;

            Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(character));
            TroopName = BuildTroopName();

            // 「巨大战功」= 斩将 + 先登 + 陷阵 + 夺旗的**总次数**（明细在履历界面另起一行；此处宽度只有 ~236px，不能展开）
            KillText = string.Format("战功 {0} · 击杀 {1} · 受伤 {2} · 巨大 {3}", record.MeritScore, record.TotalKills, record.WoundCount, record.GreatMeritCount);
            ServiceText = string.Format("服役 {0} 天", record.ServiceDays);
            OriginText = record.OriginText ?? "未知";
            IsAlive = record.IsAlive;
            IsSelected = false;
            StatusText = record.IsAlive
                ? string.Format("招募于 {0}", MeritDataManager.FormatDay(record.EnlistDay))
                : record.IsDismissed
                    ? string.Format("遣散于 {0}", MeritDataManager.FormatDay(record.DismissDay ?? 0))
                    : string.Format("阵亡于 {0}", MeritDataManager.FormatDay(record.DeathDay ?? 0));
            MetaText = string.Format("{0} · {1}", ServiceText, StatusText);
        }

        public virtual void ExecuteSelect()
        {
            // 点击列表项选中（旧面板回退后由 MeritPanelVM 处理；标题行不响应）
            try
            {
                if (IsHeader) return;
                if (MeritPanelVM.Current != null) MeritPanelVM.Current.SelectVeteran(this);
            }
            catch (Exception ex) { MeritModSubModule.LogError("VeteranItemVM.ExecuteSelect异常", ex); }
        }

        /// <summary>
        /// 拼列表里显示的名字。**两条刷新路径（构造 + `RefreshFromRecord`）共用这一处**，
        /// 免得"授勋后列表不更新 / 两处格式不一致"。
        /// 规则（ 维护者定）：**持有职位且存活** ⇒ 名字前加【职位】前缀（撤销职位或本人阵亡后就不带）；
        ///   前缀后面接：侍从 ⇒ 英雄名（晋升时定下的「前缀 + 角色名」）；
        ///   其余 ⇒ 「称号 角色名（兵种）」（无职位时与原样完全一致）。
        /// </summary>
        private string BuildTroopName()
        {
            string baseName = Character != null ? (Character.Name?.ToString() ?? Record.TroopId) : Record.TroopId;

            // 战功职位前缀：只有**本人还活着**才带 —— 撤销职位（`TitleKindId` 变 null）或本人阵亡后都不再显示。
            // ⚠️ 已晋升的侍从**同样要带**：旧实现里"已晋升"分支直接 return 英雄名 ⇒ 晋升后【职位】凭空消失
            //    （维护者  报的那个冲突）。
            string title = MeritCombatRoleData.GetName(Record.TitleKindId);
            string titlePrefix = (!string.IsNullOrEmpty(title) && Record.IsAlive)
                ? string.Format("【{0}】", title)
                : null;

            // 已晋升的侍从：**直接显示他的英雄名**（晋升时定下的「称号 + 角色名」）
            // ⚠️ 绝不能再套「（兵种）」—— 那会变成「盔甲工匠 李四（盔甲工匠 李四）」这种自我重复
            string squireName = (Record.IsPromoted && !string.IsNullOrEmpty(Record.BoundHeroStringId))
                ? GetSquireName(Record.BoundHeroStringId)
                : null;
            // ⚠️ 只加【职位】前缀、绝不加（兵种）：侍从的 `Character.Name` 就是英雄名，套（兵种）会自我重复。
            if (!string.IsNullOrEmpty(squireName))
                return titlePrefix == null ? squireName : titlePrefix + squireName;

            string shown = string.IsNullOrEmpty(Record.DisplayName)
                ? baseName
                : string.Format("{0}（{1}）", Record.DisplayName, baseName);

            return titlePrefix == null ? shown : titlePrefix + shown;
        }

        /// <summary>
        /// 从Record刷新显示（授勋 / 改名后调用）
        /// </summary>
        public void RefreshFromRecord()
        {
            TroopName = BuildTroopName();
            MetaText = string.Format("{0} · {1}", ServiceText, StatusText);
        }

        /// <summary>通过StringId查找侍从Hero并返回名字</summary>
        private static string GetSquireName(string heroStringId)
        {
            try
            {
                var hero = Hero.Find(heroStringId);
                return hero?.Name?.ToString();
            }
            catch { return null; }
        }
    }
}
