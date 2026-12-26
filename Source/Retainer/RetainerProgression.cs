using System;
using System.Collections.Generic;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Retainer
{
    /// <summary>亲兵技能成长的独立算术；不依赖可替换的 Campaign GameModel。</summary>
    public static class RetainerProgression
    {
        private static bool _selfCheckLogged;
        private static readonly int[] XpThresholds = BuildThresholds();
        private static readonly float[] Efficiency = BuildEfficiencyTable();

        private static int[] BuildThresholds()
        {
            var values = new int[1024];
            values[0] = 30;
            int num = 30;
            for (int i = 1; i < values.Length; i++)
            {
                num += 10 + i;
                values[i] = values[i - 1] + num;
            }
            return values;
        }

        private static float[] BuildEfficiencyTable()
        {
            var values = new float[RetainerConstants.SkillCap + 1];
            for (int i = 0; i < RetainerConstants.SkillCap; i++) values[i] = GetEfficiency(i);
            values[RetainerConstants.SkillCap] = 0f;
            return values;
        }

        public static float GetEfficiency(int level)
        {
            if (level < 0 || level >= RetainerConstants.SkillCap) return 0f;
            if (level < 100) return 1f;
            if (level < 200) return 0.75f;
            if (level < 250) return 0.5f;
            return 0.25f;
        }

        /// <summary>补齐缺失技能；已有等级保留，支持解编后再次编入。</summary>
        public static void EnsureState(VeteranRecord record, CharacterObject sourceTroop)
        {
            if (record == null) return;
            if (record.SkillLevels == null) record.SkillLevels = new Dictionary<string, int>();
            if (record.SkillXps == null) record.SkillXps = new Dictionary<string, float>();
            for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++)
            {
                string id = RetainerConstants.BattleSkillIds[i];
                int level;
                if (!record.SkillLevels.TryGetValue(id, out level))
                {
                    SkillObject skill = GetSkill(id);
                    level = sourceTroop != null && skill != null ? sourceTroop.GetSkillValue(skill) : 0;
                    level = ClampLevel(level);
                    record.SkillLevels[id] = level;
                }
                else
                {
                    level = ClampLevel(level);
                    record.SkillLevels[id] = level;
                }
                if (!record.SkillXps.ContainsKey(id)) record.SkillXps[id] = RequiredXp(level);
            }
        }

        /// <returns>本次增加的技能等级数。</returns>
        public static int AddSkillXp(VeteranRecord record, string skillId, float rawXp)
        {
            if (record == null || string.IsNullOrEmpty(skillId) || rawXp <= 0f || float.IsNaN(rawXp) || float.IsInfinity(rawXp)) return 0;
            if (!IsBattleSkill(skillId)) return 0;
            if (record.SkillLevels == null) record.SkillLevels = new Dictionary<string, int>();
            if (record.SkillXps == null) record.SkillXps = new Dictionary<string, float>();
            int level;
            if (!record.SkillLevels.TryGetValue(skillId, out level)) level = 0;
            level = ClampLevel(level);
            if (level >= RetainerConstants.SkillCap) { record.SkillLevels[skillId] = level; return 0; }
            float xp;
            if (!record.SkillXps.TryGetValue(skillId, out xp) || float.IsNaN(xp) || float.IsInfinity(xp) || xp < 0f) xp = RequiredXp(level);
            float mult = 1f;
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s != null && s.RetainerGrowthMultiplier > 0f) mult = s.RetainerGrowthMultiplier;
            }
            catch { }
            xp += rawXp * mult * Efficiency[level];
            int gained = 0;
            while (level < RetainerConstants.SkillCap && xp >= RequiredXp(level + 1))
            {
                level++;
                gained++;
            }
            record.SkillLevels[skillId] = level;
            record.SkillXps[skillId] = level >= RetainerConstants.SkillCap ? RequiredXp(level) : xp;
            if (gained > 0) MeritDebug.Log("亲兵", string.Format("技能成长：{0} +{1} → {2}｜XP={3:F1}｜门槛={4}", skillId, gained, level, xp, RequiredXp(level + 1)));
            return gained;
        }

        public static int GetLevel(VeteranRecord record, string skillId)
        {
            int level;
            return record != null && record.SkillLevels != null && record.SkillLevels.TryGetValue(skillId, out level) ? ClampLevel(level) : 0;
        }

        /// <summary>返回当前等级内已累积的 XP / 升级所需 XP。</summary>
        public static float GetXpProgress(VeteranRecord record, string skillId)
        {
            int level = GetLevel(record, skillId);
            if (level >= RetainerConstants.SkillCap || record == null || record.SkillXps == null) return 0f;
            float xp;
            if (!record.SkillXps.TryGetValue(skillId, out xp)) return 0f;
            int floor = RequiredXp(level);
            int ceiling = RequiredXp(level + 1);
            return Math.Max(0f, Math.Min(1f, (xp - floor) / Math.Max(1, ceiling - floor)));
        }

        public static int RequiredXp(int level)
        {
            if (level <= 0) return 0;
            return XpThresholds[Math.Min(level, XpThresholds.Length) - 1];
        }

        public static void RunStartupSelfCheck()
        {
            if (_selfCheckLogged) return;
            bool valid = XpThresholds.Length == 1024 && XpThresholds[0] == 30 &&
                GetEfficiency(0) == 1f && GetEfficiency(99) == 1f && GetEfficiency(100) == 0.75f &&
                GetEfficiency(200) == 0.5f && GetEfficiency(250) == 0.25f && GetEfficiency(300) == 0f &&
                Efficiency[0] == 1f && Efficiency[299] == 0.25f;
            if (valid) { _selfCheckLogged = true; MeritModSubModule.LogInfo("[亲兵] 成长曲线自检通过：门槛0=" + RequiredXp(1) + "，门槛300=" + RequiredXp(300) + "，效率[0/100/200/250/300]=1/0.75/0.5/0.25/0"); }
            else MeritModSubModule.LogError("[亲兵] 成长曲线自检失败", new InvalidOperationException("XP threshold / efficiency mismatch"));
        }

        private static int ClampLevel(int value) { return Math.Max(0, Math.Min(RetainerConstants.SkillCap, value)); }
        private static bool IsBattleSkill(string id) { for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++) if (RetainerConstants.BattleSkillIds[i] == id) return true; return false; }
        private static SkillObject GetSkill(string id)
        {
            switch (id)
            {
                case "OneHanded": return DefaultSkills.OneHanded;
                case "TwoHanded": return DefaultSkills.TwoHanded;
                case "Polearm": return DefaultSkills.Polearm;
                case "Bow": return DefaultSkills.Bow;
                case "Crossbow": return DefaultSkills.Crossbow;
                case "Throwing": return DefaultSkills.Throwing;
                case "Riding": return DefaultSkills.Riding;
                case "Athletics": return DefaultSkills.Athletics;
                default: return null;
            }
        }
    }
}
