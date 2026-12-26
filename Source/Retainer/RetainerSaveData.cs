using System;
using System.Collections.Generic;

namespace MeritMod.Retainer
{
    /// <summary>军械池条目（JSON 存档与界面展示共用；ItemId/ModifierId 均为 StringId，ModifierId 可空）。</summary>
    [Serializable]
    public class RetainerPoolEntry
    {
        public string ItemId { get; set; }
        public string ModifierId { get; set; }
        public int Count { get; set; }
    }

    /// <summary>单个兵种组池的存档记录（SaveToStrings 一行一个组）。</summary>
    [Serializable]
    public class RetainerPoolSaveRecord
    {
        public string RoleId { get; set; }
        public List<RetainerPoolEntry> Entries { get; set; } = new List<RetainerPoolEntry>();
        /// <summary>被禁用的物品种类（ItemObject.ItemTypeEnum 名，按字符串存以兼容枚举增删）。</summary>
        public List<string> DisabledItemTypes { get; set; } = new List<string>();
    }

    /// <summary>亲兵小组（只一层，隶属四大兵种组之一；成员关系挂在 VeteranRecord.RetainerGroupId）。</summary>
    [Serializable]
    public class RetainerSquad
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>所属兵种组 id（RetainerConstants.RoleIds 之一）。</summary>
        public string Role { get; set; }
    }

    /// <summary>方案中的单个槽位（无 Locked：方案只管装备选择）。</summary>
    [Serializable]
    public class RetainerSchemeSlot
    {
        public int Slot { get; set; }
        public string ItemId { get; set; }
        public string ModifierId { get; set; }
    }

    /// <summary>命名方案：12 槽装备选择（空槽不写入列表）。</summary>
    [Serializable]
    public class RetainerScheme
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<RetainerSchemeSlot> Slots { get; set; } = new List<RetainerSchemeSlot>();
    }
}
