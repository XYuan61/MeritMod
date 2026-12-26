using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V1 · 主权判据补丁】（ 晚 维护者定案：「直接修改判据 / 加一个判据，让村庄划归到个人名下」）
    ///
    /// 两个 Postfix，**唯一的判据出口**是 `VillageDomainManager.GetEffectiveClan`（O(1) 字典查找）：
    ///   ① `Village.get_MapFaction`      —— 修 `Settlement.MapFaction`（`:293` 委托给组件）与
    ///      `PartyBase.MapFaction`（定居点那支，`PartyBase.cs:236`）；
    ///      ⚠️ 这条**必须**与 ② 一起上：村民队阵营读 `HomeSettlement.OwnerClan.MapFaction`
    ///      （`MobileParty.cs:1100`），而 `Village.GetDefenderParties`（`Village.cs:191`）要求
    ///      `party.MapFaction == Settlement.MapFaction` ⇒ 只改 ② 会让村民队**不再帮村防守**。
    ///   ② `Settlement.get_OwnerClan`    —— 修 `Settlement.Owner`（`:108`）、所有 `== Clan.PlayerClan`
    ///      的相等比较、以及村民队/民兵的 `PartyOwner`（`VillagerPartyComponent.cs:46`）。
    ///
    /// ⛔ 只改"读"：⛔ 不写字段、⛔ 不调 `ChangeOwnerOfSettlementAction`（对村无效且派假事件，168 处监听）、
    ///    ⛔ 不动 `Village.Bound`。
    /// ⛔ 只对**玩家**生效：表里只有玩家/附庸，别的领主的村一行不动（维护者：「不需要给其他领主」）。
    /// ⚠️ 载入全程 `_armed == false`（见 `VillageDomainManager.Arm` 的注释：防 `Clan._villagesCache` 双份登记）。
    /// </summary>
    [HarmonyPatch(typeof(Village))]
    internal static class VillageMapFactionSovereigntyPatch
    {
        [HarmonyPatch("get_MapFaction")]
        [HarmonyPostfix]
        private static void Postfix(Village __instance, ref IFaction __result)
        {
            try
            {
                Clan holder = VillageDomainManager.GetEffectiveClan(__instance);
                if (holder == null) return;
                __result = holder.MapFaction;
            }
            catch
            {
                // 超热 getter：绝不把异常抛回原生（判据层内部已自带一次降级日志）
            }
        }
    }

    [HarmonyPatch(typeof(Settlement))]
    internal static class SettlementOwnerClanSovereigntyPatch
    {
        [HarmonyPatch("get_OwnerClan")]
        [HarmonyPostfix]
        private static void Postfix(Settlement __instance, ref Clan __result)
        {
            try
            {
                // 城镇/城堡：`Village == null` ⇒ 直接放行（一个字节都不影响）
                if (__instance == null || __instance.Village == null) return;
                Clan holder = VillageDomainManager.GetEffectiveClan(__instance);
                if (holder == null) return;
                __result = holder;
            }
            catch { }
        }
    }

    /// <summary>
    /// 【挂载自检】—— 项目纪律："横幅/日志不许说假话"：**真的挂上了才打"已挂"**，
    /// 没挂上必须显式打 `★未挂上★`（否则玩家进村还是敌对时，日志里会一片"已生效"，等于误导排查）。
    /// 在 `MeritModSubModule` 的 `PatchAll` 之后调用一次。
    /// </summary>
    internal static class VillageSovereigntyPatchProbe
    {
        public static void VerifyMounted()
        {
            bool vOk = false, sOk = false;
            try
            {
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony != null)
                {
                    vOk = HasOurPostfix(harmony, AccessTools.Method(typeof(Village), "get_MapFaction"),
                        typeof(VillageMapFactionSovereigntyPatch));
                    sOk = HasOurPostfix(harmony, AccessTools.Method(typeof(Settlement), "get_OwnerClan"),
                        typeof(SettlementOwnerClanSovereigntyPatch));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄主权：补丁挂载自检异常", ex);
            }

            if (vOk && sOk)
            {
                MeritDebug.LogPermanent(VillageDomainManager.LogTag,
                    "[村庄主权] 补丁已挂：Village.get_MapFaction=1｜Settlement.get_OwnerClan=1（载入完成后由 Arm 生效）");
            }
            else
            {
                MeritDebug.LogPermanent(VillageDomainManager.LogTag, string.Format(
                    "★村庄主权补丁未挂上★ Village.get_MapFaction={0}｜Settlement.get_OwnerClan={1} ⇒ 归附村在原生判定里仍是别人的（进村会敌对）",
                    vOk ? "已挂" : "未挂", sOk ? "已挂" : "未挂"));
            }
        }

        private static bool HasOurPostfix(Harmony harmony, System.Reflection.MethodBase target, Type patchClass)
        {
            if (target == null) return false;
            // ⚠️ `GetPatchInfo` 在本项目用的 Harmony 版本里是**静态**方法（实例调用会 CS0176，实测过）。
            Patches info = Harmony.GetPatchInfo(target);
            if (info == null || info.Postfixes == null) return false;
            for (int i = 0; i < info.Postfixes.Count; i++)
            {
                Patch p = info.Postfixes[i];
                if (p != null && p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass) return true;
            }
            return false;
        }
    }
}
