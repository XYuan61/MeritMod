using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V1 · 村庄菜单】（ 晚·十 维护者纠正后的接入点）
    ///
    /// 【维护者原话】「原生应该是选择敌对行动，劫掠-强迫募兵-强征给养，我们相当于加一个**武力占领**。
    ///   上述三个原生都有战斗和不战斗的流程，意味着我们的接入点应该是在这个战斗或者不战斗的函数前后。」
    ///   ⇒ 所以「武力占领」**不再挂在村庄主菜单**，而是挂进原生子菜单 `village_hostile_action`，
    ///     与「Raid the village / Force notables to give you recruits / Force peasants to give you goods」并列，
    ///     成为**敌对行动的第四个成员**（⛔ 不修改那三个的任何行为）。
    ///   「解除对这座村的归附」仍需常显 ⇒ 留在村庄主菜单 `village`。
    ///
    /// ⚠️ `CampaignGameStarter.AddGameMenuOption` 用 `GetPresumedGameMenu`（菜单不存在会新建），
    ///   所以即使注册次序早于原生，也不会抛异常；若真出问题会打 `★降级★` 并回落到主菜单。
    /// ⚠️ 门控仍挂 `MeritModSettings.VassalSystemOn`（不新增 MCM 键）。
    /// ⚠️ 判据**一律转调 Manager**，本文件不写判定逻辑（唯一出口纪律）。
    /// </summary>
    internal class VillageAllegianceMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>原生村庄主菜单（`PlayerTownVisitCampaignBehavior.cs:153`）</summary>
        private const string MenuId = "village";

        /// <summary>原生「敌对行动」子菜单（`VillageHostileActionCampaignBehavior.cs:94`）—— 武力占领要挂这里</summary>
        private const string HostileMenuId = "village_hostile_action";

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
                    MeritDebug.Log(VillageAllegianceManager.LogTag,
                        "[归附村] 「附庸家族」总开关已关闭 ⇒ 不注册归附菜单入口");
                    return;
                }

                // ① 解除归附（可逆出口）—— 必须常显 ⇒ 留在村庄主菜单
                starter.AddGameMenuOption(MenuId, "merit_village_release", "解除对这座村的归附",
                    ReleaseCondition, ReleaseConsequence);

                // ② 武力占领 —— 挂进原生「敌对行动」子菜单，与三个原生敌对行动并列（index=3，排在它们之后、Forget it 之前）
                bool onHostileMenu = false;
                try
                {
                    starter.AddGameMenuOption(HostileMenuId, "merit_village_occupy", "武力占领这座村庄",
                        ForceCondition, ForceConsequence, isLeave: false, index: 3);
                    onHostileMenu = true;
                }
                catch (Exception hex)
                {
                    MeritModSubModule.LogError("归附村：注册到敌对行动子菜单失败（降级到村庄主菜单）", hex);
                    starter.AddGameMenuOption(MenuId, "merit_village_occupy", "武力占领这座村庄",
                        ForceCondition, ForceConsequence);
                }

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 菜单入口已注册：武力占领 → {0}{1}｜解除归附 → {2}｜（占领 = 敌对行动第四项：不打/打两条分支都会落成占领）",
                    onHostileMenu ? HostileMenuId : MenuId,
                    onHostileMenu ? "" : "（★降级★）",
                    MenuId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：注册村庄菜单入口异常", ex);
            }
        }

        // ══════════════════════ ① 武力占领（敌对行动第四项）══════════════════════

        private bool ForceCondition(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (VillageAllegianceManager.IsAllegiance(s)) return false;   // 已经在名下了

                string reason;
                bool ok = VillageAllegianceManager.CanForceTake(s, out reason);
                args.IsEnabled = ok;
                if (!ok && !string.IsNullOrEmpty(reason))
                {
                    try { args.Tooltip = new TextObject(reason); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：武力占领条件异常", ex);
                return false;
            }
        }

        private void ForceConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string detail;
                if (VillageAllegianceManager.TryForceTake(s, out detail))
                {
                    // detail 说明"已动手 + 是否已开战 + 打不打得起来都不影响结果：最后都归你"
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法占领：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：武力占领执行异常", ex); }
        }

        // ══════════════════════ ② 解除归附（可逆出口）══════════════════════

        private bool ReleaseCondition(MenuCallbackArgs args)
        {
            try
            {
                if (!VillageAllegianceManager.IsAllegiance(Settlement.CurrentSettlement)) return false;
                args.IsEnabled = true;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：解除条件异常", ex);
                return false;
            }
        }

        private void ReleaseConsequence(MenuCallbackArgs args)
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                string detail;
                if (VillageAllegianceManager.TryRelease(s, out detail))
                {
                    InformationManager.DisplayMessage(new InformationMessage(detail));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "无法解除：" + (string.IsNullOrEmpty(detail) ? "原因未知" : detail)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村：解除归附执行异常", ex); }
        }
    }
}
