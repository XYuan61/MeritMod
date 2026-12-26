using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 旅行技能空引用防护：侍从独立部队销毁/重建的瞬间，英雄的 PartyBelongedTo 可能先变为 null，
    /// 但该部队的 LeaderHero 仍指向他；原生 MobilePartyTrainingBehavior.CheckMovementSkills 在每小时训练结算里调用
    /// DefaultSkillLevelingManager.OnTravelOnFoot(hero)，里面直接访问 hero.PartyBelongedTo.Speed 会抛 NullReference
    /// （native 表现为 0xC0000005，dump 反汇编已确认：mov rcx,[rsi+0xe0]; cmp [rcx],ecx）。
    /// 本前缀仅在 hero 或 hero.PartyBelongedTo 为空时跳过（正常练级路径完全不变），并首次记录被跳过的英雄。
    /// </summary>
    public static class TravelOnFootGuardPatch
    {
        private static bool _applied;
        private static readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null) return;
            try
            {
                Type t = AccessTools.TypeByName("TaleWorlds.CampaignSystem.CharacterDevelopment.DefaultSkillLevelingManager");
                System.Reflection.MethodInfo method = t != null ? AccessTools.Method(t, "OnTravelOnFoot", new Type[] { typeof(Hero) }) : null;
                if (method == null)
                {
                    MeritDebug.Log("稳定性", "找不到 DefaultSkillLevelingManager.OnTravelOnFoot（空引用防护未挂）");
                    return;
                }
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(TravelOnFootGuardPatch), nameof(OnTravelOnFootPrefix)));
                _applied = true;
                MeritDebug.Log("稳定性", "旅行技能空引用防护已挂：DefaultSkillLevelingManager.OnTravelOnFoot");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("旅行技能空引用防护注册失败", ex);
            }
        }

        private static bool OnTravelOnFootPrefix(Hero hero)
        {
            try
            {
                if (hero == null) return false;
                if (hero.PartyBelongedTo != null) return true;
                try
                {
                    string key = hero.StringId ?? "?";
                    if (_logged.Add(key))
                    {
                        MeritDebug.Log("稳定性", string.Format(
                            "跳过 OnTravelOnFoot 空引用：hero={0}（{1}）PartyBelongedTo=null，LeaderHero 仍残留于旧部队",
                            key, hero.Name != null ? hero.Name.ToString() : "?"));
                    }
                }
                catch { }
                return false;
            }
            catch { return false; }
        }
    }
}
