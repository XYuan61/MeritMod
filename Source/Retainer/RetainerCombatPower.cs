using System;
using System.Collections.Generic;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 亲兵坐镇战力系数（方案 §4.1）：
    /// 角色相关加权熟练度 W（0..300）→ C = clamp(0.5, 2.0, 0.5 + W / 200)。
    /// 纯静态、不写回档案；模拟按人系数用 ComputeC(record)，非模拟上下文用 GetPoolAverageC() 池平均。
    /// 装备暂不进 C；主手技能归属由 GetPrimaryWeaponSkillId 从档案装备读取。
    /// </summary>
    public static class RetainerCombatPower
    {
        public const float C_MIN = 0.5f;
        public const float C_MAX = 2.0f;
        public const float C_BASE = 0.5f;
        public const float C_DIVISOR = 200f;
        public const float DamageExponent = 0.7f;
        // 角色权重（方案 §4.1 默认值，可调常量）
        public const float INF_MELEE = 0.55f;
        public const float INF_ATHLETICS = 0.30f;
        public const float INF_RANGED = 0.15f;
        public const float ARC_RANGED = 0.60f;
        public const float ARC_ATHLETICS = 0.25f;
        public const float ARC_MELEE = 0.15f;
        public const float CAV_MELEE = 0.45f;
        public const float CAV_RIDING = 0.30f;
        public const float CAV_ATHLETICS = 0.15f;
        public const float CAV_RANGED = 0.10f;
        public const float HA_RANGED = 0.45f;
        public const float HA_RIDING = 0.30f;
        public const float HA_ATHLETICS = 0.15f;
        public const float HA_MELEE = 0.10f;
        private const int PoolCacheTtlMs = 1500;

        private static bool _poolCacheValid;
        private static int _poolCacheTick;
        private static float _poolCacheAvg = 1f;

        /// <summary>主队当前在役、存活、未晋升的亲兵档案（与坐镇成长同口径）。</summary>
        public static bool IsActiveMainPartyRetainer(VeteranRecord r)
        {
            return r != null && r.IsRetainer && r.IsAlive && !r.IsPromoted
                && r.LocationId == MeritDataManager.PlayerPartyLocation;
        }

        private static float Skill(VeteranRecord record, string skillId)
        {
            return RetainerProgression.GetLevel(record, skillId);
        }

        private static float Max3(VeteranRecord record, string a, string b, string c)
        {
            float x = Skill(record, a);
            float y = Skill(record, b);
            if (y > x) x = y;
            float z = Skill(record, c);
            if (z > x) x = z;
            return x;
        }

        /// <summary>按 RetainerRole 取角色相关加权熟练度 W；未知/空角色按步兵。</summary>
        public static float ComputeWeightedSkill(VeteranRecord record)
        {
            if (record == null) return 0f;
            float melee = Max3(record, "OneHanded", "TwoHanded", "Polearm");
            float ranged = Max3(record, "Bow", "Crossbow", "Throwing");
            float athletics = Skill(record, "Athletics");
            float riding = Skill(record, "Riding");
            string role = record.RetainerRole;
            if (role == RetainerConstants.RoleArcher)
                return ARC_RANGED * ranged + ARC_ATHLETICS * athletics + ARC_MELEE * melee;
            if (role == RetainerConstants.RoleCavalry)
                return CAV_MELEE * melee + CAV_RIDING * riding + CAV_ATHLETICS * athletics + CAV_RANGED * ranged;
            if (role == RetainerConstants.RoleHorseArcher)
                return HA_RANGED * ranged + HA_RIDING * riding + HA_ATHLETICS * athletics + HA_MELEE * melee;
            return INF_MELEE * melee + INF_ATHLETICS * athletics + INF_RANGED * ranged;
        }

        /// <summary>单档案战力系数 C；record 为空返回中性 1。</summary>
        public static float ComputeC(VeteranRecord record)
        {
            if (record == null) return 1f;
            float c = C_BASE + ComputeWeightedSkill(record) / C_DIVISOR;
            if (c < C_MIN) return C_MIN;
            if (c > C_MAX) return C_MAX;
            return c;
        }

        /// <summary>全体主队在役亲兵池平均 C；无亲兵返回中性 1；缓存 1.5 秒。</summary>
        public static float GetPoolAverageC()
        {
            int now = Environment.TickCount;
            if (_poolCacheValid && unchecked(now - _poolCacheTick) >= 0 && unchecked(now - _poolCacheTick) < PoolCacheTtlMs)
                return _poolCacheAvg;
            return RecomputePoolAverage(now);
        }

        public static void InvalidatePoolCache()
        {
            _poolCacheValid = false;
        }

        private static float RecomputePoolAverage(int now)
        {
            float sum = 0f;
            int count = 0;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        VeteranRecord r = all[i];
                        if (!IsActiveMainPartyRetainer(r)) continue;
                        sum += ComputeC(r);
                        count++;
                    }
                }
            }
            catch { }
            _poolCacheAvg = count > 0 ? sum / count : 1f;
            _poolCacheTick = now;
            _poolCacheValid = true;
            return _poolCacheAvg;
        }

        /// <summary>从档案 RetainerEquipment 的主手武器槽（0..3，跳过盾）判断技能 id；无武器返回 null。</summary>
        public static string GetPrimaryWeaponSkillId(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return null;
            try
            {
                for (int i = 0; i < record.RetainerEquipment.Count; i++)
                {
                    RetainerEquipSlot slot = record.RetainerEquipment[i];
                    if (slot == null || slot.Slot < 0 || slot.Slot > 3 || string.IsNullOrEmpty(slot.ItemId)) continue;
                    MBObjectManager manager = MBObjectManager.Instance;
                    if (manager == null) continue;
                    ItemObject item = manager.GetObject<ItemObject>(slot.ItemId);
                    if (item == null) continue;
                    WeaponComponentData weapon = item.PrimaryWeapon;
                    if (weapon == null || weapon.RelevantSkill == null || weapon.IsShield) continue;
                    return weapon.RelevantSkill.StringId;
                }
            }
            catch { }
            return null;
        }
    }
}