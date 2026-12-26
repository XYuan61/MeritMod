using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」**顶层标签页**的一行（ 由折叠头行改版；见 `内部资料\附庸家族面板_设计方案.md`）。
    ///
    /// 一个 VM 同时承载两处显示（与原生 `ClanPartyItemVM` 同款：列表行 + 右侧详情都读同一个 VM）：
    /// · **左侧列表行** = 首领头像 + `家族名（等级）` + `驻军 k/上限`；
    /// · **右侧详情**（选中时）= 首领人物模型 + 6 行文字（家族 / 领袖 / 骑士领 / 金库 / 战功 / 关系）。
    ///
    /// ⚠️ 呈现的都是**已真实存在的数据**，没有任何占位数字；家族金库 / 驻军数 / 战功都是**现算**
    ///   （金库 = `Clan.Gold` ⇒ 始祖 `Hero.Gold`；驻军 = 村里那支部队；战功 = `VassalClanRecord.FamilyMerit`）。
    ///   面板刷新是低频的（切页 / 界面 RefreshValues），不是每帧。
    /// ⚠️ 玩家可见文本**禁 Markdown 记号**（骑砍 UI 不解析，会原样显示）。
    /// ⚠️ 「受封第 N 天」= `KnightEstateRecord.BuiltDay`（**与折叠头时代完全同一个口径**，不新造天数换算）。
    /// </summary>
    public class VassalClanItemVM : ViewModel
    {
        private readonly VassalClanRecord _rec;
        private readonly KnightEstateRecord _estate;
        private readonly Action<VassalClanItemVM> _onSelect;

        private bool _isSelected;

        // ⭐⭐  新增：**成员头像网格**（照搬百科家族页的成员展示方式）与「选中成员」详情。
        private MBBindingList<VassalMemberItemVM> _memberRows = new MBBindingList<VassalMemberItemVM>();
        private VassalMemberItemVM _selectedMember;

        public VassalClanItemVM(VassalClanRecord rec, KnightEstateRecord estate, Action<VassalClanItemVM> onSelect)
        {
            _rec = rec;
            _estate = estate;
            _onSelect = onSelect;
            Rebuild();
        }

        /// <summary>对应的附庸家族记录（详情扩展 / 后续功能用）</summary>
        public VassalClanRecord Record
        {
            get { return _rec; }
        }

        // ══════════════════════ 左侧列表行 ══════════════════════

        /// <summary>首领头像（`CharacterImageIdentifierVM`，与原生 `ClanPartyItemVM.LeaderVisual` 同款）</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM Visual { get; private set; }

        /// <summary>行第一行：家族名 + 家族等级</summary>
        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>行第二行：驻军 现有人数/上限</summary>
        [DataSourceProperty]
        public string GarrisonText { get; private set; }

        /// <summary>行是否被选中（驱动 `Clan.Item.Tuple` 的 Selected 样式）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>
        /// 点击整行 ⇒ 回调父 VM 换选中项（照原生 `ClanPartiesVM.SelectParty` 的做法）。
        /// ⚠️ 命令方法**不加** `[DataSourceMethod]` —— 那是 UIExtenderEx **Mixin 专用**的特性
        ///   （反编译实证：原生 `ClanPartyItemVM.Execute*` 都只是普通 public 方法；`[DataSourceMethod]`
        ///   在原生代码里只出现在 Mixin 上）。Gauntlet 按 `Execute` + 名字匹配 `Command.Click`。
        /// </summary>
        public void ExecuteSelect()
        {
            try
            {
                if (_onSelect != null) _onSelect(this);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族行选中异常: " + ex.Message);
            }
        }

        // ══════════════════════ 成员网格（ 新增，照百科家族页的做法） ══════════════════════

        /// <summary>
        /// 点成员格子 ⇒ 右侧下方换成他的详情（维护者  定的交互）。
        /// ⚠️ 这里只更新"选中成员"那几行，**不动家族列表的选中项**（两个选中态互不干扰）。
        /// </summary>
        public void SelectMember(VassalMemberItemVM row)
        {
            try
            {
                if (row == null) return;
                _selectedMember = row;
                for (int i = 0; i < _memberRows.Count; i++)
                    _memberRows[i].IsSelected = ReferenceEquals(_memberRows[i], row);

                Hero h = row.Member;

                // 名字 + 身份后缀（谁，一眼看出来）
                string suffix = "";
                try
                {
                    if (h.Clan != null && h.Clan.Leader == h) suffix = "（族长）";
                    else if (h.Clan != null && h.Clan.Leader != null && h.Clan.Leader.Spouse == h) suffix = "（族长配偶）";
                }
                catch { }
                SelectedMemberNameText = row.NameText + suffix;

                // 资料行：与你的关系 ｜ 总督 ｜ 配偶 ｜ 位置
                List<string> parts = new List<string>();
                try
                {
                    if (h == Hero.MainHero) parts.Add("就是你");
                    else if (Hero.MainHero != null) parts.Add(string.Format("与你关系 {0}", h.GetRelation(Hero.MainHero)));
                }
                catch { }
                try { if (h.GovernorOf != null) parts.Add("任总督"); } catch { }
                try { if (h.Spouse != null) parts.Add("配偶：" + MemberName(h.Spouse)); } catch { }
                try
                {
                    string loc = null;
                    if (h.StayingInSettlement != null && h.StayingInSettlement.Name != null)
                        loc = h.StayingInSettlement.Name.ToString();
                    else if (h.PartyBelongedTo != null && h.PartyBelongedTo.CurrentSettlement != null
                             && h.PartyBelongedTo.CurrentSettlement.Name != null)
                        loc = h.PartyBelongedTo.CurrentSettlement.Name.ToString();
                    else if (h.CurrentSettlement != null && h.CurrentSettlement.Name != null)
                        loc = h.CurrentSettlement.Name.ToString();
                    parts.Add("位置：" + (string.IsNullOrEmpty(loc) ? "行军中" : loc));
                }
                catch { }
                SelectedMemberInfoText = string.Join("｜", parts.ToArray());

                SelectedMemberStateText = row.StateText;
                SelectedMemberVisual = row.Visual;

                OnPropertyChanged("SelectedMemberVisual");
                OnPropertyChanged("SelectedMemberNameText");
                OnPropertyChanged("SelectedMemberInfoText");
                OnPropertyChanged("SelectedMemberStateText");
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalClanItemVM.SelectMember异常", ex); }
        }

        /// <summary>成员排序权重：族长(0) → 族长配偶(1) → 其余(2)</summary>
        private static int MemberSortKey(Hero h)
        {
            try
            {
                if (h == null) return 9;
                if (h.Clan != null && h.Clan.Leader == h) return 0;
                if (h.Clan != null && h.Clan.Leader != null && h.Clan.Leader.Spouse == h) return 1;
            }
            catch { }
            return 2;
        }

        private static string MemberName(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
            }
            catch { }
            return "（无名）";
        }

        // ══════════════════════ 右侧详情（6 行，顺序为设计稿定稿） ══════════════════════

        /// <summary>首领人物模型（只对**选中项**真正渲染；`CharacterTableauWidget` 的 DataSource）</summary>
        [DataSourceProperty]
        public CharacterViewModel CharacterModel { get; private set; }

        /// <summary>详情 1：家族名（家族等级）</summary>
        [DataSourceProperty]
        public string DetailNameText { get; private set; }

        /// <summary>详情 2：领袖：&lt;始祖名&gt;</summary>
        [DataSourceProperty]
        public string DetailLeaderText { get; private set; }

        /// <summary>详情 3：骑士领：&lt;村名&gt;｜驻军 k/&lt;上限&gt;</summary>
        [DataSourceProperty]
        public string DetailEstateText { get; private set; }

        /// <summary>详情 4：家族金库 &lt;N&gt;｜纳贡 &lt;pct&gt;%（累计 &lt;N&gt;）</summary>
        [DataSourceProperty]
        public string DetailWealthText { get; private set; }

        /// <summary>详情 5：家族战功 &lt;M&gt;（距下一级还差 &lt;X&gt;）</summary>
        [DataSourceProperty]
        public string DetailMeritText { get; private set; }

        /// <summary>详情 6：关系 &lt;R&gt;｜受封第 &lt;N&gt; 天</summary>
        [DataSourceProperty]
        public string DetailRelationText { get; private set; }

        // ══════════════════════  新增：军事 / 成员网格 / 选中成员 ══════════════════════

        /// <summary>详情 7：军事 —— **带兵栏位 k/N** + 配偶去向（本轮机制的状态窗口，维护者要求显示出来）</summary>
        [DataSourceProperty]
        public string DetailMilitaryText { get; private set; }

        /// <summary>成员分段标题：`成员（N）`</summary>
        [DataSourceProperty]
        public string MembersHeaderText { get; private set; }

        /// <summary>成员头像网格的数据源（`NavigatableGridWidget` 的 ItemTemplate 逐格读它）</summary>
        [DataSourceProperty]
        public MBBindingList<VassalMemberItemVM> MemberRows { get { return _memberRows; } }

        /// <summary>有没有成员（空状态互斥用）</summary>
        [DataSourceProperty]
        public bool HasMembers { get { return _memberRows.Count > 0; } }

        /// <summary>选中成员：头像</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM SelectedMemberVisual { get; private set; }

        /// <summary>选中成员：名字（含身份后缀，如"族长 / 配偶"）</summary>
        [DataSourceProperty]
        public string SelectedMemberNameText { get; private set; }

        /// <summary>选中成员：资料行（与你的关系 ｜ 职务 ｜ 最后出现位置）</summary>
        [DataSourceProperty]
        public string SelectedMemberInfoText { get; private set; }

        /// <summary>选中成员：状态行（带队 N 人 / 居 &lt;村名&gt; / 怀孕中 / 被俘 / 已阵亡 …）</summary>
        [DataSourceProperty]
        public string SelectedMemberStateText { get; private set; }

        public override void RefreshValues()
        {
            try
            {
                Rebuild();
                OnPropertyChanged("Visual");
                OnPropertyChanged("NameText");
                OnPropertyChanged("GarrisonText");
                OnPropertyChanged("CharacterModel");
                OnPropertyChanged("DetailNameText");
                OnPropertyChanged("DetailLeaderText");
                OnPropertyChanged("DetailEstateText");
                OnPropertyChanged("DetailWealthText");
                OnPropertyChanged("DetailMeritText");
                OnPropertyChanged("DetailRelationText");
                OnPropertyChanged("DetailMilitaryText");
                OnPropertyChanged("MembersHeaderText");
                OnPropertyChanged("MemberRows");
                OnPropertyChanged("HasMembers");
                OnPropertyChanged("SelectedMemberVisual");
                OnPropertyChanged("SelectedMemberNameText");
                OnPropertyChanged("SelectedMemberInfoText");
                OnPropertyChanged("SelectedMemberStateText");
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族行刷新异常: " + ex.Message);
            }
        }

        private void Rebuild()
        {
            if (_rec == null)
            {
                NameText = "（无效记录）";
                GarrisonText = "";
                DetailNameText = "（无效记录）";
                DetailLeaderText = "";
                DetailEstateText = "";
                DetailWealthText = "";
                DetailMeritText = "";
                DetailRelationText = "";
                return;
            }

            _rec.EnsureDefaults();
            if (_estate != null) _estate.EnsureDefaults();

            // ── 解析家族 / 始祖 / 村庄（任一取不到都不抛，用快照兜底） ──
            Clan clan = null;
            Hero founder = null;
            Settlement village = null;
            try { clan = VassalClanManager.ResolveClan(_rec.ClanId); } catch { }
            try { founder = VassalClanManager.ResolveHero(_rec.FounderHeroId); } catch { }
            try { if (_estate != null) village = VassalClanManager.ResolveVillage(_estate.VillageId); } catch { }

            string clanName = _rec.ClanNameSnapshot;
            if (clan != null && clan.Name != null) clanName = clan.Name.ToString();
            if (string.IsNullOrEmpty(clanName)) clanName = "（未命名家族）";

            string rankName = VassalFamilyRankService.GetRankName(_rec.FamilyRank);
            string founderName = !string.IsNullOrEmpty(_rec.FounderNameSnapshot) ? _rec.FounderNameSnapshot : "（未记录）";
            if (founder != null && founder.Name != null) founderName = founder.Name.ToString();

            // ── 左侧行：家族名（等级） / 驻军 k/上限（城/堡封地显示封地） ──
            NameText = string.Format("{0}（{1}）", clanName, rankName);
            int garrison = (_estate != null && village != null) ? VassalEstateGarrisonService.CountGarrison(village) : 0;
            int garrisonLimit = _estate != null ? _estate.GarrisonLimit : 0;

            List<Settlement> domains = null;
            try { domains = SquireDomainGrantService.GetGrantedDomains(_rec); } catch { }
            bool hasDomain = domains != null && domains.Count > 0;
            Settlement domain = hasDomain ? domains[0] : null;
            string domainName = domain != null && domain.Name != null ? domain.Name.ToString() : "（领地不明）";
            GarrisonText = hasDomain
                ? string.Format("封地：{0}", domainName)
                : string.Format("驻军 {0}/{1}", garrison, garrisonLimit);

            // ── 详情 1/2 ──
            DetailNameText = string.Format("{0}（{1}）", clanName, rankName);
            DetailLeaderText = string.Format("领袖：{0}", founderName);

            // ── 详情 3：封地（城/堡 or 村庄骑士领 or 尚未建立）──
            if (hasDomain)
            {
                bool isGovernor = false;
                try
                {
                    Town town = domain.Town;
                    isGovernor = town != null && town.Governor != null && town.Governor.Clan != null
                        && town.Governor.Clan.StringId == _rec.ClanId;
                }
                catch { }
                DetailEstateText = string.Format("封臣｜封地：{0}｜总督：{1}", domainName, isGovernor ? "是" : "否");
            }
            else if (_estate == null)
            {
                DetailEstateText = "封地：尚未建立";
            }
            else
            {
                string villageName = "（村庄不明）";
                if (village != null && village.Name != null) villageName = village.Name.ToString();
                DetailEstateText = string.Format("封臣｜封地：{0}（骑士领）｜驻军 {1}/{2}",
                    villageName, garrison, garrisonLimit);
            }

            // ── 详情 4：金库与纳贡（金库 = `Clan.Gold` = 始祖 `Hero.Gold`） ──
            int gold = 0;
            try { if (clan != null) gold = clan.Gold; } catch { }
            int tributePct = (int)Math.Round(_rec.TributeRatio * 100f);
            DetailWealthText = string.Format("家族金库 {0}｜纳贡 {1}%（累计 {2}）",
                gold.ToString("N0"), tributePct, _rec.TotalTribute.ToString("N0"));

            // ── 详情 5：家族等级与家族战功（⭐ ：**等级跟随始祖军衔**，家族战功只作展示） ──
            string nextRankName = VassalFamilyRankService.GetNextRankName(_rec.FamilyRank);
            DetailMeritText = nextRankName != null
                ? string.Format("家族战功 {0}｜等级跟随始祖军衔：始祖升到「{1}」即晋「{2}」",
                    _rec.FamilyMerit.ToString("N0"),
                    SquireRank.GetRankName(_rec.FamilyRank + 3),
                    nextRankName)
                : string.Format("家族战功 {0}｜等级跟随始祖军衔，当前「{1}」已是顶点",
                    _rec.FamilyMerit.ToString("N0"),
                    VassalFamilyRankService.GetRankName(_rec.FamilyRank));

            // ── 详情 6：与首领的关系 + 受封时间（⭐  维护者要求：**年月日**，用原生格式） ──
            int relation = 0;
            try
            {
                Hero leader = clan != null ? clan.Leader : null;
                if (leader != null && Hero.MainHero != null && leader != Hero.MainHero)
                    relation = leader.GetRelation(Hero.MainHero);
            }
            catch { }

            // ⚠️ `KnightEstateRecord.BuiltDay` 存的是**战役绝对天数**（`(int)CampaignTime.Now.ToDays`）
            //   ⇒ `CampaignTime.Days(n)` 正好还原成同一时刻；它的 `ToString()` 就是**原生本地化格式**
            //   （反编译 `CampaignTime.cs:357-366`：用 `YEAR` / `DAY` 文本变量拼），不需要我们自己拼年月日。
            string enfeoffDate = "未知";
            try
            {
                int builtDay = _estate != null ? _estate.BuiltDay : 0;
                if (builtDay > 0) enfeoffDate = CampaignTime.Days(builtDay).ToString();
            }
            catch { }

            DetailRelationText = string.Format("关系 {0}｜受封于 {1}", relation, enfeoffDate);

            // ══════════════════  新增：军事 / 成员网格 ══════════════════

            // ── 详情 7：军事（带兵栏位 + 住骑士领人数）──
            //    ⚠️ 栏位口径走**唯一出口** `MarriageSpouseService.GetPartySlotCount` ——
            //       面板上显示的数必须与"实际会不会给他建队"完全一致，否则是骗人的量具。
            try
            {
                int slots = MarriageSpouseService.GetPartySlotCount(clan, _rec);
                int have = (clan != null && clan.WarPartyComponents != null) ? clan.WarPartyComponents.Count : 0;

                string extra = "";
                if (clan != null)
                {
                    int residents = 0;
                    try
                    {
                        foreach (Hero m in clan.Heroes)
                        {
                            if (m != null && m.IsAlive && m.PartyBelongedTo == null
                                && m.PartyBelongedToAsPrisoner == null && m.StayingInSettlement != null) residents++;
                        }
                    }
                    catch { }
                    if (residents > 0) extra = string.Format("｜住骑士领 {0} 人", residents);
                }
                DetailMilitaryText = string.Format("带兵栏位 {0}/{1}{2}", have, slots, extra);
            }
            catch { DetailMilitaryText = ""; }

            // ── 成员头像网格（照搬百科家族页的成员展示：一格 = 头像 + 名字 + 状态）──
            _memberRows.Clear();
            _selectedMember = null;
            try
            {
                if (clan != null)
                {
                    // 排序：族长 → 族长配偶 → 其余按名字 ⇒ 一眼能找到"家主和她"
                    List<Hero> ordered = new List<Hero>();
                    try
                    {
                        foreach (Hero m in clan.Heroes) { if (m != null) ordered.Add(m); }
                        ordered.Sort(delegate (Hero a, Hero b)
                        {
                            int ra = MemberSortKey(a), rb = MemberSortKey(b);
                            if (ra != rb) return ra.CompareTo(rb);
                            return string.Compare(MemberName(a), MemberName(b), StringComparison.Ordinal);
                        });
                    }
                    catch { }

                    for (int i = 0; i < ordered.Count; i++)
                    {
                        try { _memberRows.Add(new VassalMemberItemVM(ordered[i], SelectMember)); }
                        catch (Exception mex) { MeritModSubModule.LogError("附庸家族：建成员格子异常", mex); }
                    }
                }
            }
            catch (Exception mex) { MeritModSubModule.LogError("附庸家族：建成员网格异常", mex); }

            MembersHeaderText = string.Format("成员（{0}）", _memberRows.Count);
            OnPropertyChanged("MemberRows");
            OnPropertyChanged("HasMembers");
            OnPropertyChanged("MembersHeaderText");

            // 默认选中族长 ⇒ 一进页面右侧下方就有内容，不必先点一下
            if (_memberRows.Count > 0)
            {
                SelectMember(_memberRows[0]);
            }
            else
            {
                SelectedMemberVisual = null;
                SelectedMemberNameText = "尚无成员";
                SelectedMemberInfoText = "";
                SelectedMemberStateText = "";
            }

            // ── 头像与人物模型（照原生 `ClanPartyItemVM` 的构造法） ──
            Hero portrait = founder != null ? founder : (clan != null ? clan.Leader : null);
            try
            {
                if (portrait != null && portrait.CharacterObject != null)
                {
                    Visual = new CharacterImageIdentifierVM(CampaignUIHelper.GetCharacterCode(portrait.CharacterObject));
                    CharacterModel = new CharacterViewModel(CharacterViewModel.StanceTypes.None);
                    string bannerCode = (clan != null && clan.Banner != null) ? clan.Banner.BannerCode : null;
                    CharacterModel.FillFrom(portrait.CharacterObject, -1, bannerCode);
                    if (clan != null && clan.MapFaction != null)
                    {
                        CharacterModel.ArmorColor1 = clan.MapFaction.Color;
                        CharacterModel.ArmorColor2 = clan.MapFaction.Color2;
                    }
                }
                else
                {
                    Visual = new CharacterImageIdentifierVM(null);
                    CharacterModel = new CharacterViewModel();
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族头像/模型构建异常: " + ex.Message);
                try
                {
                    Visual = new CharacterImageIdentifierVM(null);
                    CharacterModel = new CharacterViewModel();
                }
                catch { }
            }
        }
    }
}
