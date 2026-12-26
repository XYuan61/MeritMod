using System;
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
    /// 【英雄功勋】面板（维护者要求）：玩家 / 家族成员 / 同伴 的功勋档案。
    ///
    /// - 母本 = `HeroMeritPanel.v1.3/.v1.4.xml`（从侍从档案母本复制，只改了标题与两个绑定名），
    ///   所以整块的**样式与侍从档案 1:1**：顶部两个下拉（存活/阵亡、排序）、左列列表、右列三块详情，
    ///   履历复用 `MeritHistoryVM`。
    /// - 数据来源 = `HeroMeritArchiveService` 建的英雄档案（复用 `VeteranRecord`，靠 `BoundHeroStringId` 绑定英雄）：
    ///   战功/击杀/巨大战功/参战/带队/履历与士兵完全是同一套口径。
    /// - ⚠️ 不含侍从（侍从有独立的「侍从档案」面板）；也不做任何写入，只读展示。
    /// </summary>
    public class HeroMeritPanelVM : ViewModel
    {
        public static HeroMeritPanelVM Current { get; private set; }

        private CampaignOptionSelectorVM _filterSelector;
        private CampaignOptionSelectorVM _sortSelector;
        private MBBindingList<VeteranItemVM> _heroes;
        private VeteranItemVM _selectedHero;
        private string _countText;
        private string _identityText;
        private string _combatText;
        private string _lifeText;
        private int _filter;    // 0=存活, 1=阵亡
        private int _sortMode;  // 0战功 1击杀 2巨大战功 3服役
        // ⭐ 维护者要求：加「家族」筛选 —— **第 1 档固定是玩家家族**（不要"全部"这一档），
        //   其后是各附庸家族。用途：把"英雄功勋面板看不到的人"放出来 ——
        //   原先列表用 `IsTrackedHero` 过滤（侍从被排除、附庸家族成员因 `Clan != PlayerClan` 也被排除），
        //   而这两类人其实都有档案（附庸成员走 `EnsureVassalRecord`，侍从的参战/击杀由
        //   `MeritDataManager.ProcessHeroKills` 维护）⇒ 只要按家族取人就能看到。
        //   ⚠️ `_clanList[i]` 与 `_clanIndex == i` 一一对应；`_clanIndex = 0` 恒为玩家家族。
        private CampaignOptionSelectorVM _clanSelector;
        private int _clanIndex;
        private readonly List<Clan> _clanList = new List<Clan>();
        private readonly List<string> _clanNames = new List<string>();

        // ⭐ 需求 4：家族下拉的**最后一档 = 世界战功榜**（`_clanList` 里放 null 占位）。
        //   `_worldBoardIndex` 在 BuildClanList 里定，`_isWorldBoard` 决定 Refresh 走哪条取人逻辑。
        private int _worldBoardIndex = -1;
        private bool _isWorldBoard;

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

        /// <summary>家族筛选下拉（母本绑定 `{ClanSelector}`）—— 第 1 档 = 玩家家族</summary>
        [DataSourceProperty]
        public CampaignOptionSelectorVM ClanSelector
        {
            get => _clanSelector;
            set { _clanSelector = value; OnPropertyChanged(); }
        }

        /// <summary>列表数据源（母本绑定 `{Heroes}`）</summary>
        [DataSourceProperty]
        public MBBindingList<VeteranItemVM> Heroes
        {
            get => _heroes;
            set { _heroes = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public VeteranItemVM SelectedHero
        {
            get => _selectedHero;
            set
            {
                _selectedHero = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelected));
                BuildDetail();
            }
        }

        [DataSourceProperty]
        public bool HasSelected => _selectedHero != null;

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
        public bool NoHeroes => _heroes == null || _heroes.Count == 0;

        [DataSourceProperty]
        public MeritHistoryVM History { get; }

        public HeroMeritPanelVM()
        {
            Current = this;
            Heroes = new MBBindingList<VeteranItemVM>();
            History = new MeritHistoryVM();
            _filter = 0;

            // 打开前先补齐档案（新招的同伴 / 新加入家族的成员），保证列表不缺人
            try { HeroMeritArchiveService.EnsureAll(); }
            catch (Exception ex) { MeritModSubModule.LogError("英雄功勋面板同步异常", ex); }

            // 再按 Hero 实时状态同步一次生死/位置（与侍从档案同一套；英雄阵亡会写进履历）
            try { MeritDataManager.SyncPromotedSquires(MeritDataManager.GetCurrentDay()); }
            catch (Exception ex) { MeritModSubModule.LogError("英雄功勋面板状态同步异常", ex); }

            FilterSelector = new CampaignOptionSelectorVM(
                new List<string> { "存活英雄", "阵亡英雄" }, 0, OnFilterSelected);
            SortSelector = new CampaignOptionSelectorVM(
                new List<string> { "按战功", "按击杀", "按巨大战功", "按服役" }, 0, OnSortSelected);

            // ⭐ 家族筛选（维护者要求）：第 1 档固定 = **玩家家族**，其后 = 各附庸家族。
            //   ⚠️ 每次打开面板都重建 ⇒ 新分封的家族立刻出现在下拉里。
            BuildClanList();
            // BuildClanList 会为新附庸补档，补档后再做一次轻量档案生死自愈
            try { MeritStateSelfHealService.HealArchiveDeathAndBinding(MeritDataManager.GetCurrentDay()); } catch { }
            ClanSelector = new CampaignOptionSelectorVM(_clanNames, 0, OnClanSelected);
            _clanIndex = 0;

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

        private Func<VeteranRecord, int> SortKey()
        {
            switch (_sortMode)
            {
                case 1: return v => v.TotalKills;
                case 2: return v => v.GreatMeritCount;
                case 3: return v => v.ServiceDays;
                default: return v => v.MeritScore;
            }
        }

        // ══════════════════════ 家族筛选（⭐ 维护者要求）══════════════════════

        /// <summary>
        /// 重建家族下拉：**第 0 档固定 = 玩家家族**（维护者定：不要"全部"这一档），其后按附庸家族顺序追加。
        /// ⚠️ `_clanList[i]` ⇄ `_clanNames[i]` 一一对应（下标即家族）。
        /// ⚠️ 顺手给每个附庸家族**补一次成员档案**（`EnsureMemberArchives` 幂等）——
        ///   否则刚分封出来、当天日结算还没跑过的家族，成员会因"没档案"被跳过（表现为"下拉里有家族、列表却是空的"）。
        /// ⚠️ 家族名取不到就跳过（宁缺勿假），异常只记日志、绝不阻断面板。
        /// </summary>
        private void BuildClanList()
        {
            _clanList.Clear();
            _clanNames.Clear();
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc != null)
                {
                    _clanList.Add(pc);
                    _clanNames.Add(string.Format("玩家家族（{0}）", SafeClanName(pc)));
                }

                // ⚠️ （）**必须走 `PlayerVassals`**：`Vassals` 自 （T6）起
                //   同时装 AI 领主的附属家族（宗主 = AI 家族）⇒ 直接遍历会把**别人家的侍从家**
                //   当成"你的附庸 · N 级"列进下拉，还会对它们跑 `EnsureMemberArchives`（不该我们管）。
                var recs = VassalClanManager.PlayerVassals;
                if (recs != null)
                {
                    for (int i = 0; i < recs.Count; i++)
                    {
                        VassalClanRecord rec = recs[i];
                        if (rec == null || !rec.IsActive) continue;
                        Clan c = VassalClanManager.ResolveClan(rec.ClanId);
                        if (c == null || c == pc || _clanList.Contains(c)) continue;
                        try { VassalFamilyRankService.EnsureMemberArchives(c); }
                        catch (Exception eex) { MeritDebug.Log("英雄功勋", "家族成员补档异常: " + eex.Message); }
                        _clanList.Add(c);
                        _clanNames.Add(string.Format("{0}（附庸 · {1} 级）", SafeClanName(c), rec.FamilyRank));
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("英雄功勋面板：家族列表构建异常", ex); }

            if (_clanNames.Count == 0)
            {
                // 兜底：绝不出现空下拉（此时 `_clanList` 与 `_clanNames` 必须同步加，否则索引错位）
                _clanList.Add(null);
                _clanNames.Add("玩家家族");
            }

            // ⭐ 需求 4：最后一档 =「世界战功榜」（跨家族/跨王国，按战功排序）
            _worldBoardIndex = _clanList.Count;
            _clanList.Add(null);
            _clanNames.Add("世界战功榜（全体领主）");

            MeritModSubModule.LogInfo(string.Format(
                "[英雄功勋] 家族筛选已就绪：{0} 个档位（第 1 档 = 玩家家族，最后一档 = 世界战功榜）", _clanNames.Count));
        }

        private static string SafeClanName(Clan c)
        {
            try { if (c != null && c.Name != null) return c.Name.ToString(); } catch { }
            return "?";
        }

        private void OnClanSelected(SelectorVM<SelectorItemVM> selector)
        {
            _clanIndex = selector.SelectedIndex;
            _isWorldBoard = _clanIndex > 0 && _clanIndex == _worldBoardIndex;
            Refresh();
        }

        /// <summary>当前选中的家族（下标越界一律回退到第 0 档 = 玩家家族）</summary>
        private Clan SelectedClan()
        {
            try
            {
                if (_clanIndex < 0 || _clanIndex >= _clanList.Count)
                    return _clanList.Count > 0 ? _clanList[0] : null;
                return _clanList[_clanIndex];
            }
            catch { return null; }
        }

        private void Refresh()
        {
            Heroes.Clear();
            _selectedHero = null;
            OnPropertyChanged(nameof(HasSelected));
            IdentityText = CombatText = LifeText = "";

            bool wantAlive = _filter == 0;
            Clan wantClan = SelectedClan();

            try
            {
                var resolved = new List<KeyValuePair<VeteranRecord, Hero>>();
                int noArchive = 0;

                // ⭐ ：**按家族取人**取代了原来的 `IsTrackedHero` 过滤 ——
                //   原过滤把两类人双双挡在面板外：① 侍从（`IsTrackedHero` 对侍从恒 false，注释写着"侍从归侍从体系"）；
                //   ② 附庸家族成员（判据是 `h.Clan == Clan.PlayerClan`，而他们的 Clan 是自己那个附庸家族）。
                //   而这两类人**都是有档案的**（附庸走 `EnsureVassalRecord`、侍从的参战/击杀由
                //   `MeritDataManager.ProcessHeroKills` 维护）⇒ 换判据即可全部放出来。
                //   ⚠️ 取人来源要分开：玩家家族用 `CollectHeroes()`（**含家族同伴**），
                //     附庸家族必须直接遍历 `clan.Heroes` —— `CollectHeroes()` **只覆盖玩家家族**，
                //     用它去查附庸家族会恒为空（"下拉里有家族、列表空"的另一种成因）。
                if (_isWorldBoard)
                {
                    // ⭐ 需求 4：**世界战功榜** —— 全世界有"英雄类档案"的人
                    //   （玩家 / 家族 / 同伴 / 侍从 / 附庸 / 世界领主），按战功排序。
                    //   判据用 `IsHeroMeritArchive || IsPromoted`：前者是英雄功勋档案，后者是侍从晋升档案。
                    //   ⚠️ 数据边界：只有**玩家亲身参与过的战斗**会被记录（AI vs AI 没有 Mission），
                    //      所以本榜是"我们打过的仗里谁攒的功最多"，不是全宇宙实时榜。
                    var seenIds = new HashSet<string>();
                    foreach (VeteranRecord rec in MeritDataManager.Veterans)
                    {
                        if (rec == null) continue;
                        if (!rec.IsHeroMeritArchive && !rec.IsPromoted) continue;
                        if (string.IsNullOrEmpty(rec.BoundHeroStringId)) continue;
                        if (!seenIds.Add(rec.BoundHeroStringId)) continue;
                        Hero h = MeritDataManager.FindBoundHero(rec.BoundHeroStringId);
                        if (h == null || h.CharacterObject == null) continue;
                        if (h.IsAlive != wantAlive) continue;
                        resolved.Add(new KeyValuePair<VeteranRecord, Hero>(rec, h));
                    }
                }
                else
                {
                    List<Hero> pool;
                    if (wantClan != null && wantClan != Clan.PlayerClan)
                        pool = new List<Hero>(wantClan.Heroes);
                    else
                        pool = HeroMeritArchiveService.CollectHeroes();

                    foreach (Hero h in pool)
                    {
                        if (h == null || string.IsNullOrEmpty(h.StringId)) continue;
                        if (wantClan != null && h.Clan != wantClan) continue;      // 双保险：去重前再核一次归属

                        VeteranRecord rec = HeroMeritArchiveService.FindRecord(h);
                        if (rec == null) { noArchive++; continue; }               // 没档案 ⇒ 不编假数据，只计数
                        if (h.IsAlive != wantAlive) continue;
                        if (h.CharacterObject == null) continue;                  // 拿不到形象就不进列表（同侍从档案）

                        resolved.Add(new KeyValuePair<VeteranRecord, Hero>(rec, h));
                    }

                    // ⚠️ 失败路径绝不静默：有人因"没档案"被跳过就把家族与人数打出来（永远可见）
                    if (noArchive > 0)
                        MeritModSubModule.LogInfo(string.Format(
                            "[英雄功勋] 家族筛选「{0}」：{1} 人**没有档案**被跳过（侍从若在此列，请把这行发我）",
                            SafeClanName(wantClan), noArchive));
                }

                var key = SortKey();
                foreach (var kv in resolved
                             .OrderByDescending(p => key(p.Key))
                             .ThenByDescending(p => p.Key.MeritScore)
                             .ThenByDescending(p => p.Key.TotalKills))
                {
                    Heroes.Add(new HeroMeritItemVM(kv.Key, kv.Value.CharacterObject));
                }

                if (Heroes.Count > 0) SelectHero(Heroes[0]);

                CountText = _isWorldBoard
                    ? string.Format("世界战功榜 · {0}（{1}人）", wantAlive ? "存活" : "阵亡", Heroes.Count)
                    : (wantAlive
                        ? string.Format("存活英雄（{0}人）", Heroes.Count)
                        : string.Format("阵亡英雄（{0}人）", Heroes.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroMeritPanelVM.Refresh异常", ex);
            }

            OnPropertyChanged(nameof(NoHeroes));
        }

        public void SelectHero(VeteranItemVM item)
        {
            if (_selectedHero != null) _selectedHero.IsSelected = false;
            SelectedHero = item;
            if (_selectedHero != null) _selectedHero.IsSelected = true;
        }

        /// <summary>右侧三块详情（行间留空行由 XML 控制行距）</summary>
        private void BuildDetail()
        {
            if (_selectedHero?.Record == null)
            {
                IdentityText = CombatText = LifeText = "";
                return;
            }

            var r = _selectedHero.Record;
            Hero hero = MeritDataManager.FindBoundHero(r.BoundHeroStringId);

            string role = HeroMeritArchiveService.GetRoleLabel(hero);
            // ⭐ T3：**军衔 / 爵位双轨** —— 标签也由服务决定（国王⇒身份 / 侍从血统⇒军衔 / 其余⇒爵位）
            string rankLabel = hero != null ? MeritNobleRankService.GetRankLabel(hero) : "爵位";
            string noble = hero != null ? MeritNobleRankService.GetRankText(hero) : "未知";
            string clanText = "未知";
            try
            {
                if (hero != null && hero.Clan != null && hero.Clan.Name != null)
                    clanText = hero.Clan.Name.ToString();
            }
            catch { }
            int level = 0;
            try { if (hero != null && hero.CharacterObject != null) level = hero.CharacterObject.Level; } catch { }

            string state;
            if (hero == null) state = "状态未知（英雄未加载）";
            else if (!hero.IsAlive) state = "已阵亡";
            else if (hero.IsPrisoner) state = "被俘中";
            else state = "在世";

            var id = new StringBuilder();
            id.AppendLine(string.Format("姓名：{0}", _selectedHero.TroopName));
            id.AppendLine();
            id.AppendLine(string.Format("身份：{0}", role));
            id.AppendLine();
            id.AppendLine(string.Format("{0}：{1}", rankLabel, noble));
            id.AppendLine();
            id.AppendLine(string.Format("家族：{0}", clanText));
            id.AppendLine();
            id.AppendLine(string.Format("等级：{0}", level));
            id.AppendLine();
            id.AppendLine(string.Format("当前位置：{0}", FormatLocation(r.LocationId)));
            id.AppendLine();
            id.AppendLine(string.Format("状态：{0}", state));
            IdentityText = id.ToString();

            var cb = new StringBuilder();
            cb.AppendLine(string.Format("战功：{0}", r.MeritScore));
            cb.AppendLine();
            cb.AppendLine(string.Format("巨大战功：{0}", r.GreatMeritCount));
            cb.AppendLine();
            cb.AppendLine("—— 个人 ——");
            cb.AppendLine(string.Format("服役天数：{0} 天", r.ServiceDays));
            cb.AppendLine();
            cb.AppendLine(string.Format("总击杀：{0}", r.TotalKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("斩将：{0}", r.TotalLordKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("参战次数：{0}", r.BattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("先登 / 陷阵 / 夺旗：{0} / {1} / {2}",
                r.FirstOverWallCount, r.BreakFormationCount, r.CaptureBannerCount));
            cb.AppendLine();
            cb.AppendLine("—— 带队 ——");
            cb.AppendLine(string.Format("领军击杀：{0}", r.LeadKills));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军战斗次数：{0}", r.LeadBattleCount));
            cb.AppendLine();
            cb.AppendLine(string.Format("领军伤亡：{0}", r.LeadDeaths));
            CombatText = cb.ToString();

            var lf = new StringBuilder();
            lf.AppendLine(string.Format("档案来源：{0}", r.OriginText ?? "未知"));
            if (r.EnlistDay > 0)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("建档时间：{0}", MeritDataManager.FormatDay(r.EnlistDay)));
            }
            if (!r.IsAlive && r.DeathDay.HasValue)
            {
                lf.AppendLine();
                lf.AppendLine(string.Format("阵亡时间：{0}", MeritDataManager.FormatDay(r.DeathDay.Value)));
            }
            LifeText = lf.ToString();
        }

        /// <summary>打开选中英雄的履历</summary>
        public void ExecuteShowHistory()
        {
            if (_selectedHero != null) History?.Show(_selectedHero);
        }

        public void ExecuteClose()
        {
            HeroMeritPanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
            base.OnFinalize();
        }

        /// <summary>把档案位置 id 格式化为中文（与侍从档案同一套口径）</summary>
        private static string FormatLocation(string loc)
        {
            if (string.IsNullOrEmpty(loc)) return "未知";
            if (loc == MeritDataManager.PlayerPartyLocation) return "玩家部队";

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
                if (s != null) return string.Format("{0}（驻守）", s.Name?.ToString() ?? loc);
            }
            catch { }
            return loc;
        }
    }
}
