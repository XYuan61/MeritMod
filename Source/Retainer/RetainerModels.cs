using System;
using System.Collections.Generic;

namespace MeritMod.Retainer
{
    /// <summary>亲兵装备槽的一条记录（随 VeteranRecord 存档）。</summary>
    [Serializable]
    public class RetainerEquipSlot
    {
        /// <summary>EquipmentIndex 数值（0..11）。</summary>
        public int Slot { get; set; }
        /// <summary>ItemObject.StringId。</summary>
        public string ItemId { get; set; }
        /// <summary>ItemModifier.StringId（可空）。</summary>
        public string ModifierId { get; set; }
        /// <summary>玩家手动指定（锁定），随机配装不覆盖。</summary>
        public bool Locked { get; set; }
    }

    /// <summary>亲兵模块共享常量（ 方案）。</summary>
    public static class RetainerConstants
    {
        /// <summary>旧单一通用亲兵模板（保留用于旧档反序列化/迁移源/百科总览根；新亲兵不再写入名册）。</summary>
        public const string TroopId = "merit_retainer";
        /// <summary>四兵种静态原生亲兵模板（批次 C2）。</summary>
        public const string TroopIdInfantry = "merit_retainer_infantry";
        public const string TroopIdArcher = "merit_retainer_archer";
        public const string TroopIdCavalry = "merit_retainer_cavalry";
        public const string TroopIdHorseArcher = "merit_retainer_horsearcher";

        /// <summary>是否亲兵兵种模板：四新模板 + 旧 merit_retainer（旧档兼容）。</summary>
        public static bool IsRetainerTroopId(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return false;
            return string.Equals(troopId, TroopIdInfantry, StringComparison.Ordinal)
                || string.Equals(troopId, TroopIdArcher, StringComparison.Ordinal)
                || string.Equals(troopId, TroopIdCavalry, StringComparison.Ordinal)
                || string.Equals(troopId, TroopIdHorseArcher, StringComparison.Ordinal)
                || string.Equals(troopId, TroopId, StringComparison.Ordinal);
        }

        /// <summary>兵种组 → 静态亲兵模板 id；未知/空回落步兵亲兵。</summary>
        public static string GetTroopIdForRole(string roleId)
        {
            if (string.Equals(roleId, RoleArcher, StringComparison.Ordinal)) return TroopIdArcher;
            if (string.Equals(roleId, RoleCavalry, StringComparison.Ordinal)) return TroopIdCavalry;
            if (string.Equals(roleId, RoleHorseArcher, StringComparison.Ordinal)) return TroopIdHorseArcher;
            return TroopIdInfantry;
        }

        /// <summary>静态亲兵模板 id → 兵种组；旧 merit_retainer 不映射（返回 false，调用方应按档案 RetainerRole 兜底）。</summary>
        public static bool TryGetRoleForTroopId(string troopId, out string roleId)
        {
            roleId = null;
            if (string.Equals(troopId, TroopIdInfantry, StringComparison.Ordinal)) { roleId = RoleInfantry; return true; }
            if (string.Equals(troopId, TroopIdArcher, StringComparison.Ordinal)) { roleId = RoleArcher; return true; }
            if (string.Equals(troopId, TroopIdCavalry, StringComparison.Ordinal)) { roleId = RoleCavalry; return true; }
            if (string.Equals(troopId, TroopIdHorseArcher, StringComparison.Ordinal)) { roleId = RoleHorseArcher; return true; }
            return false;
        }
        /// <summary>亲兵上限 = 部队容量上限 * 此比例（默认 30%）。</summary>
        public const float DefaultCapRatio = 0.30f;
        /// <summary>亲兵编入费用倍率默认值（0~1，默认 0.80）。</summary>
        public const float DefaultEnlistCostRatio = 0.80f;
        /// <summary>熟练度硬上限。</summary>
        public const int SkillCap = 300;

        public const string RoleInfantry = "infantry";
        public const string RoleArcher = "archer";
        public const string RoleCavalry = "cavalry";
        public const string RoleHorseArcher = "horse_archer";

        /// <summary>亲兵只涨的 8 项战斗技能（SkillObject.StringId）。</summary>
        public static readonly string[] BattleSkillIds = new string[] {
            "OneHanded", "TwoHanded", "Polearm", "Bow", "Crossbow", "Throwing", "Riding", "Athletics"
        };

        /// <summary>四大兵种组 id（与原生 FormationClass 对应：Infantry / Ranged / Cavalry / HorseArcher）。</summary>
        public static readonly string[] RoleIds = new string[] {
            RoleInfantry, RoleArcher, RoleCavalry, RoleHorseArcher
        };
    }
}