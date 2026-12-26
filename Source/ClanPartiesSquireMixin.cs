using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面-部队页签 Mixin：向 ClanPartiesVM 暴露 SquireParties / SquirePartiesText。
    /// 列表数据存于 ConditionalWeakTable（随VM回收），由 ClanPartiesVMPatch 在 RefreshPartiesList 后填充。
    /// </summary>
    [ViewModelMixin]
    public class ClanPartiesSquireMixin : BaseViewModelMixin<ClanPartiesVM>
    {
        public static readonly ConditionalWeakTable<ClanPartiesVM, MBBindingList<ClanPartyItemVM>> SquirePartyLists
            = new ConditionalWeakTable<ClanPartiesVM, MBBindingList<ClanPartyItemVM>>();

        public ClanPartiesSquireMixin(ClanPartiesVM vm) : base(vm) { }

        /// <summary>"组建侍从部队"按钮文本（样式与原生"组建新部队"一致）</summary>
        [DataSourceProperty]
        public string MeritCreateSquirePartyText => "组建侍从部队";

        /// <summary>点击仅左下角提示：侍从部队须经对话建立（含位阶/支数校验），不在家族界面直接建</summary>
        [DataSourceMethod]
        public void ExecuteMeritCreateSquireParty()
        {
            InformationManager.DisplayMessage(new InformationMessage(
                "请前往与侍从对话，在对话中选择“我想让你带领一支部队”来为其建立部队"));
        }

        [DataSourceProperty]
        public MBBindingList<ClanPartyItemVM> SquireParties
        {
            get { return SquirePartyLists.GetOrCreateValue(ViewModel); }
        }

        [DataSourceProperty]
        public string SquirePartiesText
        {
            get { return string.Format("侍从部队（{0}）", SquirePartyLists.GetOrCreateValue(ViewModel).Count); }
        }
    }
}