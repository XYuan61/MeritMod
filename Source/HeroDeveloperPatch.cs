using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;

namespace MeritMod.Core
{
    /// <summary>
    /// Patch HeroDeveloper.DevelopCharacterStats()
    /// 阻止侍从的未分配属性点/专精点被自动分配，保留为自由点数
    /// </summary>
    [HarmonyPatch(typeof(HeroDeveloper), "DevelopCharacterStats")]
    internal static class HeroDeveloperDevelopCharacterStatsPatch
    {
        private static bool Prefix(HeroDeveloper __instance)
        {
            try
            {
                var hero = __instance.Hero;
                if (hero == null) return true;

                // 侍从跳过自动分配，保留自由点数
                if (SquireManager.IsSquire(hero))
                {
                    MeritDebug.Log("晋升", string.Format(
                        "DevelopCharacterStats跳过侍从: {0} (属性点={1}, 专精点={2})",
                        hero.Name, __instance.UnspentAttributePoints, __instance.UnspentFocusPoints));
                    return false;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroDeveloperDevelopCharacterStatsPatch异常", ex);
            }
            return true; // 非侍从走原逻辑
        }
    }
}
