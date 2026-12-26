using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V4 · 普通村驻军的菜单入口】（ 晚·十四 维护者点名后补）
    ///
    /// 【维护者原话】「我的这个村庄为什么没有驻军的菜单栏位」
    ///   → 追问「荣军院骑士领的驻军应该和这个一样吧？为什么没有管理？等等我们之间口径有区别了」
    ///   → 裁定「封顶按家族等级：最高为20，也按家族等级来，封顶100」+ 菜单文字「与骑士领同格式」。
    ///
    /// 【为什么当初没有 —— 老实说，是我当时的处理不对】
    ///   `村庄驻军.md` §2 写着"本轮不加菜单项（自动维持）"，但**真正的原因是这支驻军当时没有围栏**：
    ///   · 荣军院驻军：靠贮藏处扣饷 + 栏位限制
    ///   · 骑士领驻军：靠上限 50/100/150（`MeritPartySizeLimitModel` 里登记了）
    ///   · **普通村驻军：免粮、不发饷、上限根本没登记** ⇒ 一旦开"放兵"入口 = 零成本无限养兵。
    ///   当时的"不给入口"等于**用缺入口来掩盖缺围栏** —— 口径确实不一致，维护者点得对。
    ///   ⇒ 本轮把两件事一起补：① 上限按家族等级真的登记进 `MeritPartySizeLimitModel`
    ///     （`VillageGarrisonService.GetPlainGarrisonLimit`：1级20 / 2级40 / 3级60 / 4级80 / 5级+封顶100）
    ///     ② 菜单入口与荣军院/骑士领**同一套**（`PartyScreenHelper.OpenScreenAsManageTroops`）。
    ///
    /// ⚠️ 只对**普通村**显示（判据转调 `VillageGarrisonService.ShouldHavePlainGarrison`）：
    ///   荣军院 / 骑士领各有自己的驻军入口，绝不重复出现两个"管理驻军"。
    /// ⚠️ 门控沿用 `MeritModSettings.VassalSystemOn`（不新增 MCM 键）。
    /// ⚠️ 本文件只做菜单，⛔ 不写任何判定逻辑（唯一出口纪律 ⇒ 全部转调 Service）。
    /// </summary>
    internal class VillageGarrisonMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>原生村庄主菜单（`PlayerTownVisitCampaignBehavior.cs:153`）</summary>
        private const string MenuId = "village";

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                if (!MeritModSettings.VassalSystemOn)
                {
                    MeritDebug.Log(VillageGarrisonService.LogTag,
                        "[村庄驻军] 「附庸家族」总开关已关闭 ⇒ 不注册村庄驻军菜单入口");
                    return;
                }

                starter.AddGameMenuOption(MenuId, "merit_village_garrison", "管理村庄驻军",
                    GarrisonCondition, GarrisonConsequence);

                MeritDebug.Log(VillageGarrisonService.LogTag,
                    "[村庄驻军] 村庄菜单项已注册：管理村庄驻军（与荣军院/骑士领同一套管理界面）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：注册村庄菜单入口异常", ex);
            }
        }

        /// <summary>
        /// 显示条件 + **动态文字**（原生 `MenuCallbackArgs.Text` 就是干这个的；
        /// 与骑士领「管理骑士领驻军（k/上限）」完全同格式 —— 维护者  选的）。
        /// </summary>
        private bool GarrisonCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null || s.Village == null) return false;
                // 只有"我的村、且不是荣军院、也不是骑士领"才显示（那两个有自己的入口）
                if (!VillageGarrisonService.ShouldHavePlainGarrison(s)) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.ManageGarrison;   // 原生「管理驻军」同款图标
                int have = VillageGarrisonService.CountGarrison(s);
                int cap = VillageGarrisonService.GetPlainGarrisonLimit();
                args.Text = new TextObject(string.Format("管理村庄驻军（{0}/{1}）", have, cap));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：菜单条件判定异常", ex);
                return false;
            }
        }

        private void GarrisonConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return;
                VillageGarrisonService.OpenManageScreen(s);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：打开管理界面异常", ex);
            }
        }
    }
}
