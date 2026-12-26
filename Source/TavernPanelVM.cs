using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>荣军院面板的一行（一个驻留侍从）。控件完全复刻侍从功勋面板的行项：
    /// 头像框 + 选中竖条 + 三段信息；整行可点选。</summary>
    public class TavernRowVM : ViewModel
    {
        /// <summary>绑定的侍从 Hero.StringId（非绑定属性，仅供逻辑用）</summary>
        public string HeroStringId;

        private CharacterImageIdentifierVM _portrait;
        private string _nameText = "";
        private string _hallText = "";
        private string _roleText = "";
        private string _statusText = "";
        private bool _isSelected;

        public TavernRowVM() { }

        /// <summary>用侍从 Hero 建行（头像由 CharacterCode 生成，与功勋面板同一套）</summary>
        public TavernRowVM(Hero hero)
        {
            try
            {
                if (hero != null && hero.CharacterObject != null)
                    Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(hero.CharacterObject));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernRowVM 头像生成异常", ex);
            }
        }

        /// <summary>复刻功勋面板：{Portrait} 子 VM，配合 ImageIdentifierWidget</summary>
        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get { return _portrait; }
            set { if (_portrait != value) { _portrait = value; OnPropertyChangedWithValue(value, "Portrait"); } }
        }

        [DataSourceProperty]
        public string NameText
        {
            get { return _nameText; }
            set { if (_nameText != value) { _nameText = value; OnPropertyChangedWithValue(value, "NameText"); } }
        }

        [DataSourceProperty]
        public string HallText
        {
            get { return _hallText; }
            set { if (_hallText != value) { _hallText = value; OnPropertyChangedWithValue(value, "HallText"); } }
        }

        [DataSourceProperty]
        public string RoleText
        {
            get { return _roleText; }
            set { if (_roleText != value) { _roleText = value; OnPropertyChangedWithValue(value, "RoleText"); } }
        }

        [DataSourceProperty]
        public string StatusText
        {
            get { return _statusText; }
            set { if (_statusText != value) { _statusText = value; OnPropertyChangedWithValue(value, "StatusText"); } }
        }

        /// <summary>是否被选中（控制左侧金色竖条）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChangedWithValue(value, "IsSelected"); } }
        }

        /// <summary>XML 里整行 ButtonWidget 的 Command.Click 指向它</summary>
        public void ExecuteSelect()
        {
            try
            {
                if (TavernPanelVM.Current != null) TavernPanelVM.Current.SelectRow(this);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernRowVM.ExecuteSelect异常", ex);
            }
        }
    }

    /// <summary>
    /// 荣军院面板 VM（模块2 第三步）：左侧点选驻留侍从，右侧指派酒馆岗位。
    /// 行项控件复刻侍从功勋面板（SquireArchivePanel）。根 DataSource。
    /// </summary>
    public class TavernPanelVM : ViewModel
    {
        public static TavernPanelVM Current { get; private set; }

        private string _titleText = "荣军院人手";
        private string _summaryText = "";
        private string _footerText = "";
        private string _selectedNameText = "（未选中）";
        private bool _hasSelected;
        private MBBindingList<TavernRowVM> _rows = new MBBindingList<TavernRowVM>();
        private TavernRowVM _selectedRow;

        [DataSourceProperty]
        public string TitleText
        {
            get { return _titleText; }
            set { if (_titleText != value) { _titleText = value; OnPropertyChangedWithValue(value, "TitleText"); } }
        }

        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set { if (_summaryText != value) { _summaryText = value; OnPropertyChangedWithValue(value, "SummaryText"); } }
        }

        [DataSourceProperty]
        public string FooterText
        {
            get { return _footerText; }
            set { if (_footerText != value) { _footerText = value; OnPropertyChangedWithValue(value, "FooterText"); } }
        }

        /// <summary>
        /// 岗位增益说明（**画在面板上**，不是悬浮提示）。
        /// ⚠️ 为什么不用悬停：Gauntlet 的 `Widget` **没有** `HintText` 属性
        ///    （`Widget.cs` 的 string 属性只有 Id / HoveredCursorState / CurrentState，
        ///    原生 XML 里也没有 `<ButtonWidget HintText=...>` 的先例）⇒ 写了会被静默忽略、界面上什么也不显示。
        ///    所以这里用一块固定文字的 TextWidget，**保证看得见**。
        /// ⚠️ 数字口径与 `MeritTavernRoleService` 的常量保持一致；改常量要同步改这里。
        /// </summary>
        [DataSourceProperty]
        public string RoleBenefitHint
        {
            get
            {
                return "老板 酒馆收入 +" + MeritTavernRoleService.TavernkeeperIncomeBonusPct + "%｜乐师 村庄户数 +"
                     + MeritTavernRoleService.MusicianHearthPerDay + "/天｜佣兵 等级×" + MeritTavernRoleService.MercenaryGoldPerLevel + " 金/天"
                     + Environment.NewLine
                     + "赌客 每天随机 ±" + MeritTavernRoleService.GamblerMaxAbsGold + " 金｜侍女 酒馆收入 +10%";
            }
        }

        [DataSourceProperty]
        public string SelectedNameText
        {
            get { return _selectedNameText; }
            set { if (_selectedNameText != value) { _selectedNameText = value; OnPropertyChangedWithValue(value, "SelectedNameText"); } }
        }

        /// <summary>
        /// 右栏**第二行**：选中者的岗位（ 维护者要求「名字和状态分两行写」）。
        /// ⚠️ 原先名字和岗位挤在 `SelectedNameText` 一行里（`{名字}　当前：{岗位}`），
        ///   而且中间用的是**全角空格** `　` —— 游戏字体里未必有该字形，可能显示成空白/方框。
        ///   现在名字归 `SelectedNameText`、岗位归本属性，各占一行。
        /// ⚠️ 本属性是从 `_selectedRow` 现算的**只读**属性，改动后由 `SelectRow` 手动发通知。
        /// </summary>
        [DataSourceProperty]
        public string SelectedStatusText
        {
            get
            {
                // 未选中时这一行兼作提示 —— 面板里原本就在同一位置印着一行固定提示文案，
                // 合并到同一行显示，可以省掉一次连锁的布局调整（该栏是绝对定位）。
                return _selectedRow != null
                    ? string.Format("当前岗位：{0}", _selectedRow.RoleText)
                    : "未选中侍从时，岗位按钮不可用";
            }
        }

        [DataSourceProperty]
        public bool HasSelected
        {
            get { return _hasSelected; }
            set { if (_hasSelected != value) { _hasSelected = value; OnPropertyChangedWithValue(value, "HasSelected"); } }
        }

        [DataSourceProperty]
        public MBBindingList<TavernRowVM> Rows
        {
            get { return _rows; }
            set { if (_rows != value) { _rows = value; OnPropertyChangedWithValue(value, "Rows"); } }
        }

        /// <summary>本面板服务的那座院（打开时传入）。⚠️ 面板只列这座院的驻留者。</summary>
        private readonly Settlement _hall;

        public TavernPanelVM(Settlement hall)
        {
            _hall = hall;
            Current = this;
            Refresh();
        }

        /// <summary>点选某行（互斥选中）</summary>
        public void SelectRow(TavernRowVM row)
        {
            try
            {
                if (_selectedRow != null) _selectedRow.IsSelected = false;
                _selectedRow = row;
                if (_selectedRow != null) _selectedRow.IsSelected = true;

                HasSelected = _selectedRow != null;
                // 名字与岗位**分行**：这里只放名字，岗位走只读属性 SelectedStatusText
                SelectedNameText = _selectedRow != null ? _selectedRow.NameText : "（未选中）";
                OnPropertyChangedWithValue(SelectedStatusText, "SelectedStatusText");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.SelectRow异常", ex);
            }
        }

        /// <summary>重新汇总所有荣军院的驻留侍从</summary>
        public void Refresh()
        {
            try
            {
                var rows = new MBBindingList<TavernRowVM>();
                int stationed = 0;
                int halls = 0;
                string keepSelected = _selectedRow != null ? _selectedRow.HeroStringId : null;

                if (MeritHallManager.Halls != null)
                {
                    for (int i = 0; i < MeritHallManager.Halls.Count; i++)
                    {
                        MeritHallRecord hall = MeritHallManager.Halls[i];
                        if (hall == null) continue;
                        // ⚠️ 归属过滤：面板是从**某座院**打开的，就只列这座院的人。
                        //    漏掉这一句会让"在 A 院的面板里改到 B 院的岗位"（历史 bug）。
                        if (_hall != null && hall.SettlementId != _hall.StringId) continue;
                        halls++;

                        // 解耦口径：本院**全部驻留者**都能任岗位（不限头人；解耦前只列 `GetStationedHeadmen`）。
                        List<SquireInfo> staff = MeritHallManager.GetStationedStaff(
                            Settlement.Find(hall.SettlementId));
                        for (int j = 0; j < staff.Count; j++)
                        {
                            SquireInfo info = staff[j];
                            if (info == null) continue;
                            stationed++;

                            Hero hero = FindHero(info.HeroStringId);
                            var row = new TavernRowVM(hero);
                            row.HeroStringId = info.HeroStringId;
                            row.NameText = hero != null && hero.Name != null
                                ? hero.Name.ToString()
                                : (info.CustomPrefix ?? info.HeroStringId);
                            row.HallText = hall.DisplayName ?? hall.SettlementId;
                            row.RoleText = RoleName(info.TavernRoleRaw);
                            // ⭐ 身份那一列要同时说清"占不占头人栏位"与"有没有在酒馆当值" ——
                            //   解耦后这两件事彼此独立，只写岗位会让玩家看不出他还是不是头人。
                            row.StatusText = BuildStatusText(info);
                            rows.Add(row);
                        }
                    }
                }

                Rows = rows;
                // ⚠️ 分隔符用 **ASCII `|`**：全角 `｜`(U+FF5C) 在游戏字体里是**方框**
                //    （`TerritoryPanelVM` 已经踩过一次，见 `内部交接记录` §2.0s B）。
                //    （日志里的 `｜` 不受影响 —— 日志是写文件给维护者用编辑器看的。）
                SummaryText = _hall != null
                    ? string.Format("{0} | 驻留侍从 {1} 人", _hall.Name != null ? _hall.Name.ToString() : _hall.StringId, stationed)
                    : string.Format("荣军院 {0} 座 | 驻留侍从 {1} 人", halls, stationed);
                FooterText = "点选左侧侍从 → 右侧指派岗位（老板/侍女/乐师/佣兵/赌客）；顾客由系统随机安排";

                _selectedRow = null;
                if (!string.IsNullOrEmpty(keepSelected))
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].HeroStringId == keepSelected) { SelectRow(rows[i]); break; }
                    }
                }
                if (_selectedRow == null) { HasSelected = false; SelectedNameText = "（未选中）"; }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.Refresh异常", ex);
            }
        }

        /// <summary>左栏「状态」那一行：把**驻留身份**与**酒馆岗位**两件事分开说清。
        /// 解耦后两者独立：占头人栏位的人也可以同时有酒馆岗位。
        /// ⚠️ 控件窄（这是行内的次要信息位）⇒ 文案刻意压短，不写整句说明。</summary>
        private static string BuildStatusText(SquireInfo info)
        {
            try
            {
                if (info == null) return "—";

                string identity;
                if (!MeritHallStationService.HasHeadmanSlot(info))
                {
                    // 只当岗位的人（如侍女）：不占头人栏位
                    identity = MeritHallMaidService.IsStationedMaid(info) ? "侍女岗" : "岗位人员";
                }
                else
                {
                    identity = info.IsNobleHeadman ? "贵族头人" : "平民头人";
                }

                string post = info.TavernRoleRaw != 0
                    ? RoleName(info.TavernRoleRaw)
                    : "未指派";
                // ⚠️ 分隔符用 **ASCII `|`**：全角 `｜`(U+FF5C) 在游戏字体里是**方框**
                //    （`TerritoryPanelVM` 已经踩过一次，见 `内部交接记录` §2.0s B）。
                return string.Format("{0} | 岗位：{1}", identity, post);
            }
            catch { return "—"; }
        }

        private static Hero FindHero(string heroStringId)
        {
            try
            {
                return Campaign.Current.AliveHeroes
                    .FirstOrDefault(h => h != null && h.IsAlive && h.StringId == heroStringId);
            }
            catch { return null; }
        }

        // ── 指派动作（XML 里右侧按钮的 Command.Click）──

        public void ExecuteSetKeeper() { SetRole(MeritHallTavernRole.Tavernkeeper); }
        public void ExecuteSetWench() { SetRole(MeritHallTavernRole.Wench); }
        public void ExecuteSetMusician() { SetRole(MeritHallTavernRole.Musician); }
        public void ExecuteSetMercenary() { SetRole(MeritHallTavernRole.Mercenary); }
        /// <summary>赌客：此前只在“场景随机站位”里出现、从不写回岗位 ⇒ 面板没有这个按钮，赌客观测不到。现并入手动岗位。</summary>
        public void ExecuteSetGambler() { SetRole(MeritHallTavernRole.Gambler); }
        public void ExecuteClearRole() { SetRole(MeritHallTavernRole.None); }

        private void SetRole(MeritHallTavernRole role)
        {
            try
            {
                if (_selectedRow == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("请先选中一位驻留侍从。"));
                    return;
                }

                SquireInfo info = SquireManager.GetSquireByStringId(_selectedRow.HeroStringId);
                if (info == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("找不到该侍从的档案。"));
                    return;
                }

                // 防御：只改本院的人（万一将来又有新入口传错院，这里兜住）。
                if (_hall != null && info.StationedHallId != _hall.StringId)
                {
                    InformationManager.DisplayMessage(new InformationMessage("这位侍从不在本院，无法在这里改派岗位。"));
                    return;
                }

                // 解耦口径：岗位**任何人都能改派**（包括侍女）——
                //    "岗位"与"占不占头人栏位"是两件独立的事，所以这里不再有"侍女的岗位锁死"特判。
                //    改派只动 `TavernRoleRaw`，**绝不碰** `IsStaffOnly` / `IsNobleHeadman`
                //    （那两位是"是不是头人"的口径，由 `MeritHallStationService` 那一侧管）。
                bool wasStationedMaid = MeritHallMaidService.IsStationedMaid(info);
                info.TavernRoleRaw = (int)role;
                MeritDebug.Log("荣军院", string.Format("指派岗位：{0} → {1}",
                    _selectedRow.NameText, RoleName(info.TavernRoleRaw)));

                // 把本院侍女改派去别的岗位 ⇒ 侍女位空缺（她的 +10% 与酒馆里的侍女站位随之失效）。
                // 不拦、只如实提示 —— 维护者定的是"任意人任岗位"。
                if (wasStationedMaid && role != MeritHallTavernRole.Wench)
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "{0} 原是本院侍女，改派后侍女位空缺：酒馆收入里她的那份 +10% 消失，"
                        + "酒馆场景里的侍女站位改由原生 NPC 顶班。", _selectedRow.NameText)));
                }

                Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernPanelVM.SetRole异常", ex);
            }
        }

        /// <summary>岗位名（⚠️ 走 `MeritHallTavernService.GetRoleName` **唯一出口**，
        /// 本类不再自留一份 switch —— 那份重复表  已删除）。</summary>
        private static string RoleName(int raw)
        {
            return MeritHallTavernService.GetRoleName(raw);
        }

        public void ExecuteClose()
        {
            TavernPanelManager.Close();
        }
    }
}
