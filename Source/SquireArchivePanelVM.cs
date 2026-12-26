using System.Collections.Generic;
using System.Linq;
using System.Text;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Selector;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 侍从档案面板VM：数据源为所有“已晋升”的VeteranRecord（每个侍从一份档案）。
    /// 顶部下拉区分 存活侍从 / 阵亡侍从；左侧列表，右侧分三块详情，履历复用MeritHistoryVM。
    /// 只读取/展示档案，不做晋升，不参与士兵roster对账。
    /// </summary>
    public class SquireArchivePanelVM : ViewModel
    {
        public static SquireArchivePanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _squires;
        private VeteranItemVM _selectedSquire;
        private string _countText;
        private string _identityText;
        private string _combatText;
        private string _lifeText;
        private int _filter; // 0=存活, 1=阵亡
        private int _sortMode; // 0战功 1击杀 2重大战功 3服役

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
        public MBBindingList<VeteranItemVM> Squires
        {
            get => _squires;
            set { _squires = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedSquire
        {
            get => _selectedSquire;
            set
            {
                _selectedSquire = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelected));
                BuildDetail();
            }
        }

        [DataSourceProperty]
        public bool HasSelected => _selectedSquire != null;

        [DataSourceProperty]
        public string CountText
        {
            get => _countText;
            set { _countText = value; OnPropertyChanged(); }
        }

        /// <summary>身份信息块</summary>
        [DataSourceProperty]
        public string IdentityText
        {
            get => _identityText;
            set { _identityText = value; OnPropertyChanged(); }
        }

        /// <summary>战斗数据块</summary>
        [DataSourceProperty]
        public string CombatText
        {
            get => _combatText;
            set { _combatText = value; OnPropertyChanged(); }
        }

        /// <summary>履历时间块</summary>
        [DataSourceProperty]
        public string LifeText
        {
            get => _lifeText;
            set { _lifeText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool NoSquires => _squires == null || _squires.Count == 0;

        [DataSourceProperty]
        public MeritHistoryVM History { get; }

        public SquireArchivePanelVM()
        {
            Current = this;
            Squires = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            _filter = 0;

            // 打开前先按Hero实时状态同步一次位置/生死，保证展示最新
            try { MeritDataManager.SyncPromotedSquires(MeritDataManager.GetCurrentDay()); }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从档案面板同步异常", ex); }

            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活侍从", "阵亡侍从" }, 0, OnFilterSelected);
            SortSelector = new CampaignOptionSelectorVM(
                new List<string> { "按战功", "按击杀", "按重大战功", "按服役" }, 0, OnSortSelected);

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

        /// <summary>
        /// 【修改头衔】按钮（维护者要求：要一个和「服役记录（查看履历）」一样的按钮）。
        /// ⚠️ 改版：原来我在右列放的是"头衔下拉"，维护者指出要的是**按钮** ⇒ 下拉已撤，
        ///    改走 `MeritCombatRolePickerUI`（与士兵功勋面板**共用同一份**弹窗，口径唯一）。
        /// ⚠️ 侍从传 `allowPromoted: true`（侍从本身就是 `IsPromoted`，不能拿它当阻挡判据）。
        /// ⚠️ 失败绝不静默：被拒原因在 `MeritCombatRolePickerUI` 里写日志；按维护者要求**不弹屏幕通知**。
        /// </summary>
        public void ExecuteChangeTitle()
        {
            try
            {
                VeteranRecord r = _selectedSquire != null ? _selectedSquire.Record : null;
                if (r == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先选一位侍从"));
                    return;
                }
                MeritTitleNameUI.Show(r, true, Refresh);
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从档案：修改头衔入口异常", ex); }
        }

        /// <summary>
        /// 【统一称呼】打开自建面板（维护者实测要求：用面板筛选 + 显示每人当前称呼）。
        /// ⚠️ 只改 `SquireInfo.PlayerTitle`（侍从怎么称呼你），不改真名。
        /// </summary>
        public void ExecuteBatchPlayerTitle()
        {
            try
            {
                UnifiedTitlePanelManager.Open();
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从档案：统一称呼入口异常", ex); }
        }

        private System.Func<VeteranRecord, int> SortKey()
        {
            switch (_sortMode)
            {
                case 1: return v => v.TotalKills;
                case 2: return v => v.TotalLordKills;
                case 3: return v => v.ServiceDays;
                default: return v => v.MeritScore;
            }
        }

        /// <summary>
        /// 按筛选刷新侍从列表。权威主表是 SquireManager.Squires（侍从注册表，IsSquire 唯一判断），
        /// 再用 SourceVeteranId/BoundHeroStringId 关联老兵履历档案；关联断裂（读档补建的空壳）时
        /// 合成仅用于展示的临时档案，保证侍从绝不因老兵侧标记丢失而从面板消失。
        /// 存活/阵亡以绑定 Hero 真实状态为准，找不到 Hero 按存活处理。
        /// </summary>
        private void Refresh()
        {
            Squires.Clear();
            _selectedSquire = null;
            OnPropertyChanged(nameof(HasSelected));
            IdentityText = CombatText = LifeText = "";

            bool wantAlive = _filter == 0;
            var resolved = new List<VeteranRecord>();

            foreach (var info in SquireManager.Squires)
            {
                if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                var hero = MeritDataManager.FindBoundHero(info.HeroStringId)
                           ?? SafeFindHero(info.HeroStringId);
                var rec = ResolveDisplayRecord(info, hero);
                if (hero != null && hero.IsAlive && rec.DeathDay.HasValue)
                {
                    rec.DeathDay = null;
                    MeritDebug.LogPermanent("侍从档案", string.Format(
                        "★自愈★ 侍从档案面板展示前修正 {0} 的错误阵亡标记（英雄仍存活）",
                        info.HeroStringId));
                }

                // 以英雄真实生死为准；英雄尚未加载时按存活，不丢显示
                bool alive = hero == null ? rec.IsAlive : hero.IsAlive;
                if (alive != wantAlive) continue;

                CharacterObject character = hero?.CharacterObject ?? GetCharacterObject(rec.TroopId);
                if (character == null) continue;
                resolved.Add(rec);
            }

            var key = SortKey();
            foreach (var vet in resolved
                         .OrderByDescending(key)
                         .ThenByDescending(v => v.MeritScore)
                         .ThenByDescending(v => v.TotalKills))
            {
                var hero = MeritDataManager.FindBoundHero(vet.BoundHeroStringId) ?? SafeFindHero(vet.BoundHeroStringId);
                CharacterObject character = hero?.CharacterObject ?? GetCharacterObject(vet.TroopId);
                if (character == null) continue;
                Squires.Add(new SquireItemVM(vet, character));
            }

            if (Squires.Count > 0)
                SelectSquire(Squires[0]);

            CountText = wantAlive
                ? string.Format("存活侍从（{0}人）", Squires.Count)
                : string.Format("阵亡侍从（{0}人）", Squires.Count);

            OnPropertyChanged(nameof(NoSquires));
        }

        private static Hero SafeFindHero(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Hero.Find(id); } catch { return null; }
        }

        /// <summary>解析侍从对应的展示用老兵档案：精确源档案→绑定档案→合成临时档案（不入数据层）</summary>
        internal static VeteranRecord ResolveDisplayRecord(SquireInfo info, Hero hero)
        {
            VeteranRecord rec = null;
            if (!string.IsNullOrEmpty(info.SourceVeteranId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.InstanceId == info.SourceVeteranId);
            if (rec == null && !string.IsNullOrEmpty(info.HeroStringId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.BoundHeroStringId == info.HeroStringId);
            if (rec != null) return rec;

            // 关联断裂（如读档自愈补建、源老兵档案缺失）：合成临时展示档案
            int nowDay = MeritDataManager.GetCurrentDay();
            var display = new VeteranRecord
            {
                InstanceId = "display_" + info.HeroStringId,
                TroopId = string.IsNullOrEmpty(info.SourceTroopId)
                    ? (hero?.CharacterObject?.StringId ?? "")
                    : info.SourceTroopId,
                EnlistDay = 0,
                BoundHeroStringId = info.HeroStringId,
                // 置一个晋升日让 IsPromoted=true，列表/详情才会按侍从显示名字
                PromotedDay = info.PromotionDay > 0 ? info.PromotionDay : nowDay,
                CustomName = info.CustomPrefix,
                OriginText = "档案关联缺失（读档自愈展示）",
                LocationId = "",
                TotalKills = info.KillsAtPromotion,
                History = new List<VeteranHistoryEntry>()
            };
            display.ServiceDays = info.ServiceDaysAtPromotion;
            return display;
        }

        public void SelectSquire(VeteranItemVM item)
        {
            if (_selectedSquire != null) _selectedSquire.IsSelected = false;
            SelectedSquire = item;
            if (_selectedSquire != null) _selectedSquire.IsSelected = true;
        }

        /// <summary>根据选中档案拼装右侧三块详情（行间留空行，由XML控制左对齐与行距）</summary>
        private void BuildDetail()
        {
            if (_selectedSquire?.Record == null)
            {
                IdentityText = CombatText = LifeText = "";
                return;
            }
            var r = _selectedSquire.Record;

            var hero = MeritDataManager.FindBoundHero(r.BoundHeroStringId);

            string beforeTroop = GetTroopName(r.TroopId);
            string loc = FormatLocation(r.LocationId);
            string state;
            if (hero == null) state = "状态未知（英雄未加载）";
            else if (!hero.IsAlive) state = "已阵亡";
            else state = string.Format("等级 {0}", hero.CharacterObject != null ? hero.CharacterObject.Level : 0);

            // ⭐ 侍女（荣军院职位）：她没有"入伍/服役"这回事（维护者 ：「只有介绍」）
            //   ⇒ 兵种那几行换成"侍女职位"，服役天数整行不显示。
            bool isHallMaid = false;
            try { isHallMaid = hero != null && MeritHallMaidService.IsHallMaid(hero); } catch { }

            var id = new StringBuilder();
            id.AppendLine(string.Format("姓名：{0}", _selectedSquire.TroopName));
            id.AppendLine();
            id.AppendLine(string.Format("侍从等级：{0}（战功 {1}）", SquireRank.GetRankTitleByMerit(r.MeritScore), r.MeritScore));
            id.AppendLine();
            id.AppendLine(isHallMaid
                ? "职位：荣军院侍女（本院固定岗位，酒馆日收入 +10%）"
                : string.Format("晋升前兵种：{0}", beforeTroop));
            id.AppendLine();
            id.AppendLine(string.Format("当前位置：{0}", loc));
            id.AppendLine();
            id.AppendLine(string.Format("状态：{0}", state));
            IdentityText = id.ToString();

            var cb = new StringBuilder();
            if (!isHallMaid)
            {
                cb.AppendLine(string.Format("服役天数：{0} 天", r.ServiceDays));
                cb.AppendLine();
            }
            cb.AppendLine("—— 个人 ——");
            cb.AppendLine(string.Format("总击杀：{0}", r.TotalKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("斩将：{0}", r.TotalLordKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("参战次数：{0}", r.BattleCount));
            cb.AppendLine();
            cb.AppendLine("—— 带队 ——");
            cb.AppendLine(string.Format("领军击杀：{0}", r.LeadKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军战斗次数：{0}", r.LeadBattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军伤亡：{0}", r.LeadDeaths));
            cb.AppendLine();
            cb.AppendLine(string.Format("带队击杀：{0}", r.CaptainKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("队长带队次数：{0}", r.CaptainBattleCount));
            CombatText = cb.ToString();

            var lf = new StringBuilder();
            // ⭐ 侍女只写"来历"，不写"入伍来源"（她没入伍）；其余侍从保持原文案，一字不改
            lf.AppendLine(isHallMaid
                ? string.Format("来历：{0}", r.OriginText ?? "荣军院招募的侍女")
                : string.Format("入伍来源：{0}", r.OriginText ?? "未知"));
            if (r.PromotedDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("晋升时间：{0}", MeritDataManager.FormatDay(r.PromotedDay.Value)));
            }
            if (!r.IsAlive && r.DeathDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("阵亡时间：{0}", MeritDataManager.FormatDay(r.DeathDay.Value)));
            }
            LifeText = lf.ToString();
        }

        /// <summary>打开选中侍从的履历</summary>
        public void ExecuteShowHistory()
        {
            if (_selectedSquire != null) History?.Show(_selectedSquire);
        }

        public void ExecuteClose()
        {
            SquireArchivePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
            base.OnFinalize();
        }

        private static CharacterObject GetCharacterObject(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Game.Current?.ObjectManager?.GetObject<CharacterObject>(id); }
            catch { return null; }
        }

        private static string GetTroopName(string id)
        {
            var c = GetCharacterObject(id);
            return c != null ? (c.Name?.ToString() ?? id) : id;
        }

        /// <summary>把档案位置id格式化为中文显示名</summary>
        private static string FormatLocation(string loc)
        {
            if (string.IsNullOrEmpty(loc)) return "未知";
            if (loc == MeritDataManager.PlayerPartyLocation) return "玩家部队";

            // 【荣军院巡逻队】位置ID是 `meritescort:村庄id`，不是定居点id也不是家族部队前缀，
            // 落到下面会原样显示成 `meritescort:village_V3_4` ⇒ 这里单独翻译。
            if (MeritDataManager.IsEscortLocation(loc))
            {
                string escortVid = MeritDataManager.EscortLocationToSettlementId(loc);
                try
                {
                    var ev = Settlement.FindAll(x => x != null && x.StringId == escortVid).FirstOrDefault();
                    if (ev != null) return string.Format("{0}（护民队）", ev.Name?.ToString() ?? escortVid);
                }
                catch { }
                return "护民队";
            }

            // 【藏兵洞】不分位置，固定显示名
            if (MeritHideoutManager.IsHideoutLocation(loc)) return "藏兵洞";

            if (loc.StartsWith(MeritDataManager.ClanPartyLocPrefix))
            {
                string heroId = loc.Substring(MeritDataManager.ClanPartyLocPrefix.Length);
                var hero = MeritDataManager.FindBoundHero(heroId) ?? Hero.Find(heroId);
                return hero != null ? string.Format("{0}的部队", hero.Name?.ToString() ?? heroId) : "家族部队";
            }
            try
            {
                var s = Settlement.FindAll(x => x != null && x.StringId == loc).FirstOrDefault();
                if (s != null) return string.Format("{0}（驻军）", s.Name?.ToString() ?? loc);
            }
            catch { }
            return loc;
        }
    }
}
