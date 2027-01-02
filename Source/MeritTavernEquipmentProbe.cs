using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    // Read-only observation at the location and final spawn boundaries.
    // Never change shared AgentData, hero equipment, or spawn arguments.
    internal static class MeritTavernEquipmentProbe
    {
        private static Mission _mission;
        private static int _sequence;

        internal sealed class Sample
        {
            internal string Key;
            internal AgentBuildData Data;
        }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                Install(harmony, AccessTools.Method(typeof(MissionAgentHandler), "SpawnWanderingAgentWithInitialFrame"),
                    nameof(LocationBefore), nameof(LocationAfter));
                Install(harmony, MeritTavernSpawnEquipmentFix.FindSpawnAgent(),
                    nameof(SpawnBefore), nameof(SpawnAfter));
                MeritModSubModule.LogInfo("[酒馆装备取证] 已注册只读探针；仅荣军院酒馆英雄，保持装备与骑马原状");
            }
            catch (Exception ex) { MeritModSubModule.LogError("酒馆装备取证注册失败", ex); }
        }

        private static void Install(Harmony harmony, System.Reflection.MethodInfo target, string before, string after)
        {
            if (target == null) throw new MissingMethodException(before);
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(MeritTavernEquipmentProbe), before) { priority = Priority.Low },
                postfix: new HarmonyMethod(typeof(MeritTavernEquipmentProbe), after));
            var info = Harmony.GetPatchInfo(target);
            bool foundBefore = false, foundAfter = false;
            if (info != null)
            {
                foreach (var patch in info.Prefixes) if (patch.PatchMethod.DeclaringType == typeof(MeritTavernEquipmentProbe)) foundBefore = true;
                foreach (var patch in info.Postfixes) if (patch.PatchMethod.DeclaringType == typeof(MeritTavernEquipmentProbe)) foundAfter = true;
            }
            if (!foundBefore || !foundAfter) throw new InvalidOperationException("Patch verification failed: " + target.Name);
            MeritModSubModule.LogInfo("[酒馆装备取证] 已挂上 " + target.DeclaringType.Name + "." + target.Name);
        }

        private static bool IsTavern()
        {
            return CampaignMission.Current != null && CampaignMission.Current.Location != null
                && CampaignMission.Current.Location.StringId == MeritHallTavernService.TavernLocationId;
        }

        private static string Key(Mission mission, CharacterObject character)
        {
            if (!ReferenceEquals(_mission, mission)) { _mission = mission; _sequence = 0; }
            return RuntimeHelpers.GetHashCode(mission) + "/" + (++_sequence) + "/" + character.StringId;
        }

        private static string EquipmentText(Equipment equipment)
        {
            return equipment == null ? "null" : MeritHeroProbe.DescribeEquipment(equipment);
        }

        private static string BuildText(AgentBuildData data)
        {
            return "Civilian=" + data.AgentCivilianEquipment + " NoHorses=" + data.AgentNoHorses
                + " Fixed=" + data.AgentFixedEquipment + " Override=[" + EquipmentText(data.AgentOverridenSpawnEquipment) + "]";
        }

        private static void LocationBefore(LocationCharacter locationCharacter, bool noHorses, bool hasTorch, out string __state)
        {
            __state = null;
            try
            {
                if (!IsTavern() || locationCharacter == null || !locationCharacter.Character.IsHero) return;
                __state = Key(Mission.Current, locationCharacter.Character);
                var companion = PlayerEncounter.LocationEncounter == null ? null
                    : PlayerEncounter.LocationEncounter.GetAccompanyingCharacter(locationCharacter);
                MeritModSubModule.LogInfo("[酒馆装备取证] LC前 key=" + __state
                    + " LC=" + RuntimeHelpers.GetHashCode(locationCharacter)
                    + " 跟随登记=" + (companion != null) + " 跟随开场=" + (companion != null && companion.IsFollowingPlayerAtMissionStart)
                    + " Civilian=" + locationCharacter.UseCivilianEquipment
                    + " 参数NoHorses=" + noHorses + " Torch=" + hasTorch
                    + " DataRef=" + RuntimeHelpers.GetHashCode(locationCharacter.AgentData)
                    + " DataNoHorses=" + locationCharacter.AgentData.AgentNoHorses
                    + " DataOverride=[" + EquipmentText(locationCharacter.AgentData.AgentOverridenEquipment) + "]");
            }
            catch (Exception ex) { MeritModSubModule.LogError("酒馆装备LC取证失败", ex); }
        }

        private static void LocationAfter(Agent __result, string __state)
        {
            if (__state == null) return;
            try { MeritModSubModule.LogInfo("[酒馆装备取证] LC后 key=" + __state + " " + ResultText(__result)); }
            catch (Exception ex) { MeritModSubModule.LogError("酒馆装备LC结果取证失败", ex); }
        }

        private static void SpawnBefore(Mission __instance, AgentBuildData agentBuildData, out Sample __state)
        {
            __state = null;
            try
            {
                var character = agentBuildData == null ? null : agentBuildData.AgentCharacter as CharacterObject;
                if (!IsTavern() || character == null || !character.IsHero) return;
                __state = new Sample { Key = Key(__instance, character), Data = agentBuildData };
                Hero hero = character.HeroObject;
                MeritModSubModule.LogInfo("[酒馆装备取证] Spawn前 key=" + __state.Key
                    + " DataRef=" + RuntimeHelpers.GetHashCode(agentBuildData.AgentData)
                    + " Name=" + hero.Name + " MainParty=" + (hero.PartyBelongedTo == MobileParty.MainParty)
                    + " Location=" + CampaignMission.Current.Location.StringId
                    + " MissionCivilian=" + __instance.DoesMissionRequireCivilianEquipment
                    + " Origin=" + (agentBuildData.AgentOrigin == null ? "null" : agentBuildData.AgentOrigin.GetType().Name)
                    + " " + BuildText(agentBuildData)
                    + " 军用=[" + EquipmentText(hero.BattleEquipment) + "] 民用=[" + EquipmentText(hero.CivilianEquipment) + "]"
                    + " Stack=" + new System.Diagnostics.StackTrace(1, false).ToString().Replace(Environment.NewLine, " <- "));
            }
            catch (Exception ex) { MeritModSubModule.LogError("酒馆装备Spawn前取证失败", ex); }
        }

        private static void SpawnAfter(Agent __result, Sample __state)
        {
            if (__state == null) return;
            try { MeritModSubModule.LogInfo("[酒馆装备取证] Spawn后 key=" + __state.Key + " " + BuildText(__state.Data) + " " + ResultText(__result)); }
            catch (Exception ex) { MeritModSubModule.LogError("酒馆装备Spawn后取证失败", ex); }
        }

        private static string ResultText(Agent agent)
        {
            return agent == null ? "Agent=null" : "Agent=" + agent.Index
                + " Mount=" + (agent.MountAgent == null ? "null" : agent.MountAgent.Index.ToString())
                + " SpawnEquipment=[" + EquipmentText(agent.SpawnEquipment) + "]";
        }
    }
}
