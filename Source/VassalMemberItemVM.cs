using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 附庸家族详情里「**成员头像网格**」的一个格子（ 维护者要求：照搬**百科家族页**的成员展示）。
    ///
    /// ⚠️ 原型是原生的 `EncyclopediaClanSubPageElement`（`SandBox\GUI\Prefabs\Encyclopedia\EncyclopediaSubPages\`）：
    ///   一个格子 = **头像 + 名字 + 悬停提示 + 可点击**，点位是 `NavigatableGridWidget` 的 7 列网格。
    ///   ⚠️ 原生那层**旗帜形状的蒙版**（`MaskedTextureWidget` + `Brush="Encyclopedia.Clan.SubElement.Banner"`）
    ///      依赖 `Encyclopedia.*` 系列 brush，而我们是**内联进家族界面**的、只能确定 `Clan.*` 与通用 brush 可用
    ///      ⇒ 本轮**不用蒙版**（宁可朴素，不能空白/崩）。
    ///
    /// ⚠️ 头像走 `PortraitCodeHelper`（**绕开战争迷雾**）—— 新娶进门的配偶、没谋面的后代也看得见脸。
    /// ⚠️ 玩家可见文本**禁写 Markdown 记号**（骑砍 UI 不解析）。
    /// </summary>
    public class VassalMemberItemVM : ViewModel
    {
        private readonly Action<VassalMemberItemVM> _onSelect;
        private bool _isSelected;

        public VassalMemberItemVM(Hero member, Action<VassalMemberItemVM> onSelect)
        {
            Member = member;
            _onSelect = onSelect;
            Build();
        }

        /// <summary>对应的英雄（点选后详情区读它）</summary>
        public Hero Member { get; private set; }

        [DataSourceProperty]
        public CharacterImageIdentifierVM Visual { get; private set; }

        /// <summary>名字（阵亡的加后缀，一眼可分辨）</summary>
        [DataSourceProperty]
        public string NameText { get; private set; }

        /// <summary>一行状态（带队 / 居村 / 怀孕 / 阵亡 / 总督 / 被俘 …）</summary>
        [DataSourceProperty]
        public string StateText { get; private set; }

        /// <summary>格子的名字颜色：阵亡灰、族长金、其余常规</summary>
        [DataSourceProperty]
        public string NameColor { get; private set; }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (value != _isSelected) { _isSelected = value; OnPropertyChanged("IsSelected"); } }
        }

        /// <summary>⚠️ 方法必须写在**格子 VM** 上：`Command.Click` 是在格子 VM 上找方法的。</summary>
        public void ExecuteSelect()
        {
            try { if (_onSelect != null) _onSelect(this); }
            catch (Exception ex) { MeritModSubModule.LogError("VassalMemberItemVM.ExecuteSelect异常", ex); }
        }

        private void Build()
        {
            Hero h = Member;
            try
            {
                NameText = Name(h);
                StateText = BuildState(h);
                NameColor = ResolveNameColor(h);
                Visual = PortraitCodeHelper.BuildVisual(h);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸成员格子构建异常: " + ex.Message);
                if (string.IsNullOrEmpty(NameText)) NameText = "（未知）";
                if (string.IsNullOrEmpty(StateText)) StateText = "";
                if (string.IsNullOrEmpty(NameColor)) NameColor = "#E0E0E0FF";
            }
        }

        /// <summary>
        /// 状态文案（优先级从"最需要你知道"往下排）：
        /// 已阵亡 &gt; 被俘 &gt; 怀孕 &gt; 带队 &gt; 总督 &gt; 居村 &gt; 在籍。
        /// ⚠️ 判据一律用原生属性（`IsDead` / `PartyBelongedToAsPrisoner` / `IsPregnant` /
        ///   `PartyBelongedTo` / `GovernorOf` / `StayingInSettlement`），不自己造状态。
        /// </summary>
        private static string BuildState(Hero h)
        {
            try
            {
                if (h == null) return "";
                if (h.IsDead) return "已阵亡";
                if (h.PartyBelongedToAsPrisoner != null) return "被俘";

                // ⚠️ `IsPregnant` 是 Hero 的 public 字段（反编译核实）
                if (h.IsPregnant) return "怀孕中";

                if (h.PartyBelongedTo != null)
                {
                    int men = 0;
                    try { men = h.PartyBelongedTo.MemberRoster != null ? h.PartyBelongedTo.MemberRoster.TotalManCount : 0; }
                    catch { }
                    return men > 0 ? string.Format("带队 {0} 人", men) : "带队中";
                }

                if (h.GovernorOf != null) return "总督";
                if (h.StayingInSettlement != null)
                {
                    // ⚠️ 维护者 ：「居 X」太简短 ⇒ 说全「**居住在 X**」
                    string s = "居住骑士领";
                    try { if (h.StayingInSettlement.Name != null) s = "居住在 " + h.StayingInSettlement.Name.ToString(); }
                    catch { }
                    return s;
                }
                return "在籍";
            }
            catch { return ""; }
        }

        private static string ResolveNameColor(Hero h)
        {
            try
            {
                if (h == null) return "#E0E0E0FF";
                if (h.IsDead) return "#8A8A8AFF";                       // 阵亡：灰
                if (h.Clan != null && h.Clan.Leader == h) return "#F0C060FF";   // 族长：金
                if (h.Spouse != null && h.Clan != null && h.Clan.Leader != null
                    && h.Clan.Leader.Spouse == h) return "#B0E0FFFF";   // 族长的配偶：淡蓝（一眼找到她）
            }
            catch { }
            return "#E0E0E0FF";
        }

        private static string Name(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
                if (!string.IsNullOrEmpty(h.StringId)) return h.StringId;
            }
            catch { }
            return "（无名）";
        }
    }
}
