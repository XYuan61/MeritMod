using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection.GameMenu.Recruitment;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 补丁RecruitmentVM（村庄/城镇招募弹窗）
    /// 在弹窗打开时缓存当前定居点名称，关闭时清除
    /// 招募士兵的实际添加发生在OnDone()中（MemberRoster.AddToCounts），
    /// 由DoneLogic.Postfix/ClosePartyPresentation.Postfix统一对账
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentVM), "RefreshScreen")]
    public static class RecruitmentVMPatch
    {
        static void Postfix(RecruitmentVM __instance)
        {
            try
            {
                // RefreshScreen中直接引用了Settlement.CurrentSettlement，此时一定可用
                var settlement = MobileParty.MainParty?.CurrentSettlement;
                if (settlement != null)
                {
                    string name = settlement.Name?.ToString() ?? settlement.StringId;
                    SoldierChangeTracker.SetRecruitmentSettlement(name);
                    MeritDebug.Log("招募弹窗", string.Format(
                        "RefreshScreen: 缓存定居点「{0}」", name));
                }
                else
                {
                    MeritDebug.Log("招募弹窗", "RefreshScreen: CurrentSettlement为null，不设置缓存");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RecruitmentVMPatch.RefreshScreen异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentVM.ExecuteDone（完成招募）
    /// ExecuteDone内部调用OnDone，OnDone中通过MemberRoster.AddToCounts添加士兵。
    /// Postfix时士兵已添加，且缓存的定居点名仍可用（OnFinalize在更晚才执行）。
    /// 招募弹窗的完成不经过PartyScreenLogic.DoneLogic，必须在此处独立对账。
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentVM), "ExecuteDone")]
    public static class RecruitmentDonePatch
    {
        static void Postfix()
        {
            try
            {
                string settlement = SoldierChangeTracker.RecruitmentSettlementName ?? "null";
                MeritDebug.Log("招募弹窗", string.Format(
                    "ExecuteDone: 完成招募，缓存定居点「{0}」，开始即时对账", settlement));

                MeritDataManager.ReconcileAfterRecruitment();

                MeritDebug.Log("招募弹窗", "ExecuteDone: 即时对账完成");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RecruitmentDonePatch.Postfix异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentVM.ExecuteForceQuit（取消招募）
    /// 取消时清除缓存，不对账（没有士兵添加）
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentVM), "ExecuteForceQuit")]
    public static class RecruitmentForceQuitPatch
    {
        static void Postfix()
        {
            try
            {
                MeritDebug.Log("招募弹窗", "ExecuteForceQuit: 取消招募，清除定居点缓存");
                SoldierChangeTracker.ClearRecruitmentSettlement();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RecruitmentForceQuitPatch.Postfix异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentVM.OnFinalize（弹窗最终清理）
    /// 兜底清除缓存，防止异常路径下缓存残留
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentVM), "OnFinalize")]
    public static class RecruitmentFinalizePatch
    {
        static void Postfix()
        {
            try
            {
                if (SoldierChangeTracker.RecruitmentSettlementName != null)
                {
                    MeritDebug.Log("招募弹窗", "OnFinalize: 兜底清除定居点缓存");
                    SoldierChangeTracker.ClearRecruitmentSettlement();
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RecruitmentFinalizePatch.Postfix异常", ex);
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentCampaignBehavior.ApplyRecruitMercenary（酒馆雇佣兵招募）
    /// 酒馆招募不经过RecruitmentVM，走此私有方法。两条路径都调用它：
    /// 1. 城镇菜单→酒馆→招募雇佣兵选项
    /// 2. 3D酒馆→对话→conversation_mercenary_recruit_accept_on_consequence
    /// Prefix设置雇佣兵标记，Postfix触发即时对账
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "ApplyRecruitMercenary")]
    public static class TavernMercenaryPatch
    {
        static void Prefix(MobileParty side1Party, Settlement side2Party, CharacterObject subject, int number)
        {
            try
            {
                // 只处理玩家招募
                if (side1Party != MobileParty.MainParty) return;
                if (subject == null || subject.IsHero || number <= 0) return;

                string settlementName = side2Party != null
                    ? (side2Party.Name?.ToString() ?? side2Party.StringId)
                    : (MobileParty.MainParty?.CurrentSettlement?.Name?.ToString() ?? "未知");

                SoldierChangeTracker.SetMercenaryRecruitment();
                MeritDebug.Log("酒馆招募", string.Format(
                    "ApplyRecruitMercenary Prefix: {0} x{1} @ {2}",
                    subject.StringId, number, settlementName));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernMercenaryPatch.Prefix异常", ex);
            }
        }

        static void Postfix(MobileParty side1Party)
        {
            try
            {
                if (side1Party != MobileParty.MainParty) return;
                if (!SoldierChangeTracker.IsMercenaryRecruitment) return;

                MeritDebug.Log("酒馆招募", "ApplyRecruitMercenary Postfix: 开始即时对账");
                MeritDataManager.ReconcileAfterRecruitment();
                MeritDebug.Log("酒馆招募", "即时对账完成，清除雇佣兵标记");
                SoldierChangeTracker.ClearMercenaryRecruitment();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TavernMercenaryPatch.Postfix异常", ex);
                SoldierChangeTracker.ClearMercenaryRecruitment();
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentCampaignBehavior.BuyMercenaries
    /// 后巷(town_backstreet)菜单"招募雇佣兵"按钮的核心方法
    /// buy_mercenaries_on_consequence → BuyMercenaries
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "BuyMercenaries")]
    public static class BuyMercenariesPatch
    {
        static void Prefix()
        {
            try
            {
                var settlement = MobileParty.MainParty?.CurrentSettlement;
                string name = settlement != null
                    ? (settlement.Name?.ToString() ?? settlement.StringId)
                    : "未知";
                SoldierChangeTracker.SetMercenaryRecruitment();
                MeritDebug.Log("酒馆招募", string.Format(
                    "BuyMercenaries Prefix: 定居点「{0}」", name));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BuyMercenariesPatch.Prefix异常", ex);
            }
        }

        static void Postfix()
        {
            try
            {
                MeritDebug.Log("酒馆招募", "BuyMercenaries Postfix: 开始即时对账");
                MeritDataManager.ReconcileAfterRecruitment();
                SoldierChangeTracker.ClearMercenaryRecruitment();
                MeritDebug.Log("酒馆招募", "后巷招募对账完成");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BuyMercenariesPatch.Postfix异常", ex);
                SoldierChangeTracker.ClearMercenaryRecruitment();
            }
        }
    }

    /// <summary>
    /// 补丁RecruitmentCampaignBehavior.buy_mercenaries_on_consequence
    /// 后巷菜单招募按钮的consequence —— 实际招募入口（不调用BuyMercenaries）
    /// </summary>
    [HarmonyPatch(typeof(RecruitmentCampaignBehavior), "buy_mercenaries_on_consequence")]
    public static class BuyMercenariesConsequencePatch
    {
        static void Prefix()
        {
            try
            {
                var settlement = MobileParty.MainParty?.CurrentSettlement;
                string name = settlement != null
                    ? (settlement.Name?.ToString() ?? settlement.StringId)
                    : "未知";
                SoldierChangeTracker.SetMercenaryRecruitment();
                MeritDebug.Log("酒馆招募", string.Format(
                    "buy_mercenaries_on_consequence Prefix: 定居点「{0}」", name));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BuyMercenariesConsequencePatch.Prefix异常", ex);
            }
        }

        static void Postfix()
        {
            try
            {
                MeritDebug.Log("酒馆招募", "buy_mercenaries_on_consequence Postfix: 开始即时对账");
                MeritDataManager.ReconcileAfterRecruitment();
                SoldierChangeTracker.ClearMercenaryRecruitment();
                MeritDebug.Log("酒馆招募", "后巷招募对账完成");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BuyMercenariesConsequencePatch.Postfix异常", ex);
                SoldierChangeTracker.ClearMercenaryRecruitment();
            }
        }
    }
}
