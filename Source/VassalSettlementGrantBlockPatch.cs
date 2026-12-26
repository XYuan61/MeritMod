using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸约束】禁止附庸家族**成为领地接收者**（维护者  拍板）。
    ///
    /// 需求原话：「他不参与选举占位，但是可以投票给玩家。就是禁止领地申请」
    ///   ⇒ **保留投票权**（因此**绝不碰** `KingdomDecision.DetermineSupporters`），
    ///   只在**领地落到谁头上那一刻**把他拦下来。
    ///
    /// 【为什么拦"最后一刻"而不是"候选池"】
    ///   候选池那条路（`SettlementClaimantDecision.DetermineInitialCandidates`）要用候选元素类型
    ///   `ClanAsDecisionOutcome`，而它在**编译器里找不到**（`CS0246`，五版本一致 —— 反编译显示 public，
    ///   实际疑为 internal / 嵌套 / 他程序集）⇒ 换到这条**只吃 `Hero` + `Settlement` 的公开 API**，
    ///   语义更准（"他真的要拿到地了"才拦），也不依赖那个类型。
    ///
    /// 【hook 点（反编译实证）】`ChangeOwnerOfSettlementAction.ApplyByKingDecision(Hero hero, Settlement settlement)`
    ///   （`ChangeOwnerOfSettlementAction.cs:102`，**public static**）= "王国裁定把定居点交给某人"。
    ///   ⚠️ 该类公开入口共 8 个（`ApplyByDefault / ApplyByKingDecision / ApplyBySiege / ApplyByLeaveFaction /
    ///   ApplyByBarter / ApplyByRebellion / ApplyByDestroyClan / ApplyByGift`），**没有 `ApplyByElection`**
    ///   ⇒ 领地选举的结果就走 `ApplyByKingDecision` 这条。
    ///
    /// ⚠️ **不选"直接跳过"**：跳过会让这座城**没人接手**（可能留下异常状态）。
    ///   改为**改派给玩家家族领袖**（符合"附庸的地就是宗主的地"的封建观感，也不会出现无主城）。
    ///   ⚠️ 改派后的调用**不会再命中本 Prefix**（玩家家族不是附庸家族）⇒ **无递归**。
    /// </summary>
    [HarmonyPatch(typeof(ChangeOwnerOfSettlementAction))]
    public static class VassalSettlementGrantBlockPatch
    {
        [HarmonyPatch("ApplyByKingDecision")]
        [HarmonyPrefix]
        public static bool Prefix(Hero hero, Settlement settlement)
        {
            try
            {
                if (hero == null || hero.Clan == null) return true;
                if (!VassalClanManager.IsVassalClan(hero.Clan)) return true;   // 不是附庸 ⇒ 完全放行

                Hero player = Hero.MainHero;
                string settlementName = settlement != null && settlement.Name != null
                    ? settlement.Name.ToString() : "（未知据点）";

                if (player != null && player != hero && player.Clan != null)
                {
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "[附庸约束] {0} 本要被授予「{1}」⇒ 附庸家族不占位，已改派给你的家族（{2}）",
                        hero.Name, settlementName, player.Clan.Name));
                    ChangeOwnerOfSettlementAction.ApplyByKingDecision(player, settlement);   // 改派（不会再命中本 Prefix）
                    return false;
                }

                MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                    "[附庸约束] {0} 本要被授予「{1}」⇒ 附庸家族不占位，且找不到可改派对象，本次跳过",
                    hero.Name, settlementName));
                return false;
            }
            catch (Exception ex)
            {
                // 失败一律放行原生（绝不让一个约束把领地分配搞坏）
                MeritModSubModule.LogError("VassalSettlementGrantBlockPatch.Prefix异常（已放行原生）", ex);
                return true;
            }
        }
    }
}
