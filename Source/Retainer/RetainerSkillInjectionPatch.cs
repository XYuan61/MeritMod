using System.Diagnostics;
using HarmonyLib;
using MeritMod.Core;
using SandBox.GameComponents;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 亲兵技能注入：在 SandboxAgentStatCalculateModel.GetEffectiveSkill（v1.5.7 的原生覆盖点）之后，
    /// 把已绑定亲兵 Agent 的技能结果改为档案里的 SkillLevels。MissionGameModels 是 sealed，
    /// 不改模型注册、也不动原版 GameModel 链；其他 Agent 原样返回。
    /// </summary>
    [HarmonyPatch(typeof(SandboxAgentStatCalculateModel), "GetEffectiveSkill")]
    public static class RetainerSkillInjectionPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Agent agent, SkillObject skill, ref int __result)
        {
            if (agent == null || skill == null || agent.Character == null) return;
            if (!RetainerConstants.IsRetainerTroopId(agent.Character.StringId)) return;
            bool probe = RetainerPerfProbe.Enabled;
            long t0 = probe ? Stopwatch.GetTimestamp() : 0L;
            try
            {
                VeteranRecord rec;
                if (!MeritVeteranBinder.TryGet(agent, out rec) || rec == null || !rec.IsRetainer) return;
                __result = RetainerProgression.GetLevel(rec, skill.StringId);
            }
            catch { }
            finally
            {
                if (probe) RetainerPerfProbe.RecordSkill(t0);
            }
        }
    }
}
