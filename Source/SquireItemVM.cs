using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.UI
{
    /// <summary>
    /// 侍从档案列表项VM：复用VeteranItemVM全部显示能力，
    /// 仅把点击选择重定向到侍从档案面板（而非士兵功勋面板）。
    /// </summary>
    public class SquireItemVM : VeteranItemVM
    {
        public SquireItemVM(VeteranRecord record, CharacterObject character) : base(record, character) { }

        public override void ExecuteSelect()
        {
            SquireArchivePanelVM.Current?.SelectSquire(this);
        }
    }
}
