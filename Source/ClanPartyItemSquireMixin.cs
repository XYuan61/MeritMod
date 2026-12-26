using System;
using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面-部队右侧详情 Mixin：向 ClanPartyItemVM 暴露侍从状态文本 SquireStateText / SquireStateVisible。
    /// 原生“部队行为(进攻/防守/中立)下拉”对侍从隐藏，改由本状态文本显示“跟随/巡逻/驻守/劫掠/待命 + 自动募兵开关”。
    /// 数据存 ConditionalWeakTable，由 ClanPartiesVMPatch.ItemRefreshValuesPostfix 填充。
    /// </summary>
    [ViewModelMixin]
    public class ClanPartyItemSquireMixin : BaseViewModelMixin<ClanPartyItemVM>
    {
        public static readonly ConditionalWeakTable<ClanPartyItemVM, StateBag> Bags
            = new ConditionalWeakTable<ClanPartyItemVM, StateBag>();

        public class StateBag
        {
            public bool Visible;
            public string Text = "";
            public bool RecallVisible;
        }

        public ClanPartyItemSquireMixin(ClanPartyItemVM vm) : base(vm) { }

        [DataSourceProperty]
        public bool SquireStateVisible => Bags.GetOrCreateValue(ViewModel).Visible;

        [DataSourceProperty]
        public string SquireStateText => Bags.GetOrCreateValue(ViewModel).Text;

        /// <summary>选中项是“带独立部队的侍从”时才显示“召回部队”按钮（判定与状态文本同源，由 Postfix 填充）</summary>
        [DataSourceProperty]
        public bool RecallButtonVisible => Bags.GetOrCreateValue(ViewModel).RecallVisible;

        /// <summary>
        /// 召回部队：把选中侍从的独立部队切到 ReturnHome（安全返航，逢敌必避，到位后由 CheckReturnHomeArrivals 自动转 Follow）。
        /// ⚠️ 不要改用 Follow —— Follow 是直线冲向玩家、遇敌不躲，拿它当召回会把部队送掉。
        /// </summary>
        [DataSourceMethod]
        public void ExecuteRecallSquireParty()
        {
            try
            {
                MobileParty mp = ViewModel?.Party?.MobileParty;
                Hero leader = mp?.LeaderHero;
                SquireInfo info = leader == null ? null : SquireManager.GetSquireByHero(leader);
                if (info == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("未选中侍从部队，无法召回。"));
                    return;
                }
                if (SquireFollowBehavior.GetIndependentParty(info) == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("该侍从当前没有独立部队，无法召回。"));
                    return;
                }
                string name = leader.Name != null ? leader.Name.ToString() : leader.StringId;

                // 【募兵任务】召回**兼作「中止募兵」**（维护者  指定这个按钮当中止入口）：
                // 先收掉任务 ⇒ 临时带队上限立刻取消、模式切回原任务；再按下面原有的避敌返航把人带回来。
                bool aborted = SquireRecruitPartyService.AbortJob(leader, "家族界面召回");

                SquirePartyMode applied = SquirePartyBrain.SetMode(leader, SquirePartyMode.ReturnHome);
                MeritDebug.Log("侍从AI", string.Format("家族界面召回：{0} → {1}（避敌返航{2}）",
                    name, applied, aborted ? "，并已中止募兵任务" : ""));
                InformationManager.DisplayMessage(new InformationMessage(aborted
                    ? string.Format("已中止 {0} 的募兵任务，并召回其部队，正在避敌返回你身边。", name)
                    : string.Format("已召回 {0} 的部队，正在避敌返回你身边。", name)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("召回侍从部队异常", ex); }
        }
    }
}
