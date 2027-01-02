using System;
using System.Diagnostics;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Retainer
{
    /// <summary>战场命中给亲兵技能经验；挂在稳定 MissionBehavior 回调，不替换原版技能管理器。</summary>
    public sealed class RetainerGrowthMissionBehavior : MissionBehavior
    {
        public override MissionBehaviorType BehaviorType { get { return MissionBehaviorType.Other; } }

        public override void OnBehaviorInitialize()
        {
            RetainerProgression.RunStartupSelfCheck();
        }

        public override void OnAgentBuild(Agent agent, Banner banner)
        {
            MeritVeteranBinder.NotifyAgentSpawned();
            // 亲兵由 SpawnAgent 补丁使用同一 AgentBuildData 预留档案；此处不能再走随机池，避免错绑。
            if (agent != null && agent.Character != null && RetainerConstants.IsRetainerTroopId(agent.Character.StringId)) return;
            if (agent != null) MeritVeteranBinder.TryBindAgent(agent);
        }

        public override void OnScoreHit(Agent affectedAgent, Agent affectorAgent, WeaponComponentData attackerWeapon,
            bool isBlocked, bool isSiegeEngineHit, in Blow blow, in AttackCollisionData collisionData,
            float damagedHp, float hitDistance, float shotDifficulty)
        {
            if (affectorAgent == null || affectedAgent == null || isBlocked || isSiegeEngineHit) return;
            VeteranRecord record;
            if (!MeritVeteranBinder.TryGet(affectorAgent, out record) || record == null || !record.IsRetainer) return;
            bool probe = RetainerPerfProbe.Enabled;
            long t0 = probe ? Stopwatch.GetTimestamp() : 0L;
            try
            {
                if (affectedAgent.Character == null || affectorAgent.Character == null) return;
                int damage = Math.Max(0, Math.Min((int)Math.Round((double)blow.InflictedDamage), (int)Math.Max(1f, affectedAgent.HealthLimit)));
                if (damage <= 0) return;
                float raw = Math.Max(0.5f, damage * 0.4f);
                if (shotDifficulty > 0f && attackerWeapon != null && attackerWeapon.RelevantSkill == DefaultSkills.Bow)
                    raw *= 0.5f;
                string skill = GetWeaponSkill(attackerWeapon, affectorAgent.MountAgent != null, isSiegeEngineHit);
                RetainerProgression.AddSkillXp(record, skill, raw);
                if (affectorAgent.MountAgent != null && attackerWeapon != null)
                    RetainerProgression.AddSkillXp(record, "Riding", raw * (0.5f + Math.Max(0f, blow.MovementSpeedDamageModifier)));
                else if (attackerWeapon != null)
                    RetainerProgression.AddSkillXp(record, "Athletics", raw * (1f + Math.Max(0f, blow.MovementSpeedDamageModifier)));
            }
            finally
            {
                if (probe) RetainerPerfProbe.RecordGrowth(t0);
            }
        }

        private static string GetWeaponSkill(WeaponComponentData weapon, bool mounted, bool siege)
        {
            if (siege || weapon == null) return mounted ? "Riding" : "Athletics";
            SkillObject skill = weapon.RelevantSkill;
            return skill == null ? (mounted ? "Riding" : "Athletics") : skill.StringId;
        }
    }
}
