using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.UI;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>部队界面VM扩展：军务台按钮现在只提示快捷键（大地图 Ctrl+Z 打开军务台，不再需要关部队界面）。</summary>
    [ViewModelMixin]
    public class PartyScreenVMMixin : BaseViewModelMixin<PartyVM>
    {
        public PartyScreenVMMixin(PartyVM vm) : base(vm) { }

        [DataSourceMethod]
        public void ExecuteOpenMeritHub()
        {
            InformationManager.DisplayMessage(new InformationMessage("按 Ctrl+Z 打开军务台"));
        }
    }
}
