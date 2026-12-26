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
        /// <summary>单一通用亲兵兵种模板的 StringId（7 级）。</summary>
        public const string TroopId = "merit_retainer";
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