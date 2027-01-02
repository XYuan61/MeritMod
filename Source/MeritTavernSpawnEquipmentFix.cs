using System;
using System.Reflection;
using HarmonyLib;
using SandBox;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【荣军院酒馆 · 跟随英雄民用装备 + 不骑马】
    ///
    /// 【现象】驻守者已是民用，但跟着玩家进酒馆的主队英雄仍穿军用、还骑着马（维护者实拍截图）。
    ///
    /// 【现场证据】（`MeritTavernEquipmentProbe` 只读日志）：
    ///   `LC前 …/squire_df9df21296c0 跟随登记=True 跟随开场=True Civilian=False 参数NoHorses=False DataNoHorses=True`
    ///   `Spawn前 … Civilian=False NoHorses=False Override=[null]`
    ///   `Spawn后 … Mount=2 SpawnEquipment=[10件…马/马具]`
    ///   调用栈 = `SpawnCharactersAccompanyingPlayer` ← `CampaignEvents.OnPlayerAgentSpawned`
    /// ⇒ 实际生成的对象来自**原生随行缓存**（`ClanMemberRolesCampaignBehavior` 走
    ///   `LocationCharacter.CreateBodyguardHero` 造的），**不是** `HeroAgentSpawnCampaignBehavior`
    ///   `CreateLocationCharacterForHero` 的产物。这是 11-01 晚改 `UseCivilianEquipment`、
    ///   替换 `Location` 里对象都无效的原因：生成读的是随行缓存里那份对象。
    ///
    /// 【为什么是军用 + 有马】（两处独立原因，都要治）
    ///   · 装备：`CreateBodyguardHero` 传 `!Settlement.IsVillage`；荣军院在村庄 ⇒ false ⇒ 原生选 `FirstBattleEquipment`。
    ///   · 坐骑：`MissionLocationLogic.SpawnCharactersAccompanyingPlayer` 的 `noHorse` 只在**城镇/城堡**才为 true
    ///     （`_noHorsesforCharactersAccompanyingPlayer`）⇒ 村庄传 false；而 `MissionAgentHandler`
    ///     用该**参数**调 `.NoHorses(noHorses)`，直接盖掉 LC 的 `AgentData.NoHorses=True`（日志里两者相反即此）。
    ///
    /// 【为什么钉在 `Mission.SpawnAgent`】（最终、唯一选装备点）
    ///   `Mission.SpawnAgent` 在显式 override 为空时按 `AgentCivilianEquipment` 选
    ///   `FirstCivilianEquipment` / `FirstBattleEquipment`，并在选完后按 `AgentNoHorses`
    ///   清马与马具槽 ⇒ 只在这一处把两个标志改对，装备和坐骑一起解决，不用重建场景人物。
    ///   ⚠️ 每次 spawn 前 `MissionAgentHandler` 都会重新写一遍 LC 的真值，故本改动**只作用于
    ///   本次生成**，不会把民用/无马残留到其它场景（例如村庄中心本该军用）。
    ///
    /// 【边界】
    ///   · 只认 `CampaignMission.Current.Location.StringId == MeritHallTavernService.TavernLocationId`，
    ///     原生城镇酒馆 / 村庄中心 / 战场 / 对话一律不碰。
    ///   · 只改**英雄**；普通兵与原生 NPC（老板/侍女/乐师）不动。
    ///   · 已经民用（`AgentCivilianEquipment == true`）的不重复写，避免无意义副作用。
    ///   · 异常一律吞掉并放行原生（宁可维持原状，不阻断生成）。
    /// </summary>
    internal static class MeritTavernSpawnEquipmentFix
    {
        private const string LogTag = "酒馆民用";

        /// <summary>
        /// 找 `Mission.SpawnAgent`。1.5.7 起签名从 2 参扩成 4 参
        /// （`AgentBuildData, bool, Equipment, ItemObject`）⇒ 固定参数表匹配会落空、
        /// 补丁**静默不挂**（只有一行错误日志）。这里改成"名字 + 前两个参数类型"匹配；
        /// Prefix 只声明 `AgentBuildData`，多出来的参数 Harmony 会自动忽略。
        /// </summary>
        internal static MethodInfo FindSpawnAgent()
        {
            try
            {
                MethodInfo exact = AccessTools.Method(typeof(Mission), "SpawnAgent", new[] { typeof(AgentBuildData), typeof(bool) });
                if (exact != null) return exact;

                foreach (MethodInfo m in typeof(Mission).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (m == null || m.Name != "SpawnAgent") continue;
                    System.Reflection.ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length >= 2
                        && ps[0].ParameterType == typeof(AgentBuildData)
                        && ps[1].ParameterType == typeof(bool))
                    {
                        MeritModSubModule.LogInfo("[酒馆民用] Mission.SpawnAgent 参数已变（" + ps.Length + " 参），按前两参匹配挂载");
                        return m;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("查找 Mission.SpawnAgent 失败", ex);
            }
            return null;
        }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                MethodInfo mi = FindSpawnAgent();
                if (mi == null)
                {
                    MeritModSubModule.LogError("酒馆民用：找不到 Mission.SpawnAgent（修复未挂）",
                        new MissingMethodException("Mission.SpawnAgent(AgentBuildData, bool)"));
                    return;
                }

                // 优先级 High：必须早于只读取证探针，日志才打得出"改之后"的值。
                harmony.Patch(mi, prefix: new HarmonyMethod(typeof(MeritTavernSpawnEquipmentFix), nameof(SpawnAgentPrefix))
                {
                    priority = Priority.High,
                });

                // 注册结果走 LogInfo（永远可见）：只在真挂上时才说已启用。
                bool mounted = false;
                var info = Harmony.GetPatchInfo(mi);
                if (info != null)
                {
                    foreach (var patch in info.Prefixes)
                    {
                        if (patch.PatchMethod.DeclaringType == typeof(MeritTavernSpawnEquipmentFix)) { mounted = true; break; }
                    }
                }
                if (!mounted)
                {
                    MeritModSubModule.LogError("酒馆民用：★未挂上★ Mission.SpawnAgent",
                        new InvalidOperationException("Prefix not found in Harmony.GetPatchInfo"));
                    return;
                }
                MeritModSubModule.LogInfo("[酒馆民用] 已启用：荣军院酒馆内的英雄改为民用装备 + 不骑马（Mission.SpawnAgent · Prefix，优先级 High）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("酒馆民用注册失败", ex);
            }
        }

        private static bool IsMeritTavern()
        {
            var mission = CampaignMission.Current;
            if (mission == null || mission.Location == null) return false;
            return mission.Location.StringId == MeritHallTavernService.TavernLocationId;
        }

        /// <summary>只读判定 + 两个标志改写；不重建 LocationCharacter、不碰存档。</summary>
        private static void SpawnAgentPrefix(AgentBuildData agentBuildData)
        {
            try
            {
                if (agentBuildData == null) return;
                if (agentBuildData.AgentCivilianEquipment) return;   // 已经民用 ⇒ 不动

                var character = agentBuildData.AgentCharacter as CharacterObject;
                if (character == null || !character.IsHero) return;

                if (!IsMeritTavern()) return;

                bool noHorsesBefore = agentBuildData.AgentNoHorses;

                // CivilianEquipment 决定装备套（TaskResult 的选装备分支），NoHorses 决定马/马具槽是否清空。
                agentBuildData.CivilianEquipment(true).NoHorses(true);

                Hero hero = character.HeroObject;
                MeritModSubModule.LogInfo(string.Format(
                    "[酒馆民用] {0}｜民用=True（原 False）｜不骑马={1}（原 {2}）⇒ 装备走 FirstCivilianEquipment、马与马具槽清空",
                    SafeName(hero, character), true, noHorsesBefore));
            }
            catch (Exception ex)
            {
                // 绝不把异常抛回原生：宁可维持原样，也不能让生成失败。
                try { MeritDebug.Log(LogTag, "改写失败（已按原样放行）: " + ex.Message); } catch { }
            }
        }

        private static string SafeName(Hero hero, CharacterObject character)
        {
            try
            {
                if (hero != null && hero.Name != null) return hero.Name.ToString();
            }
            catch { }
            try { return character.Name != null ? character.Name.ToString() : character.StringId; }
            catch { return character.StringId; }
        }
    }
}
