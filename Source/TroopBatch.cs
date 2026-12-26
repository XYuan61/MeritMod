using System;
using Newtonsoft.Json;

namespace MeritMod.Core
{
    /// <summary>
    /// 炮灰组批次记录
    /// 合并键：(TroopId, EnlistDay, LocationId, OriginText)
    /// 所有记录数据完全一致才合并，不同来源（如初始部队vs招募）保持独立
    /// </summary>
    [Serializable]
    public class TroopBatch
    {
        /// <summary>兵种ID（CharacterObject.StringId）</summary>
        public string TroopId { get; set; }

        /// <summary>入伍时的游戏天数（第几天入队）</summary>
        public int EnlistDay { get; set; }

        /// <summary>当前位置ID："player_party" 或定居点StringId</summary>
        public string LocationId { get; set; }

        /// <summary>旧存档服役天数（backing field）</summary>
        [JsonProperty("ServiceDays")]
        private int _serviceDays;

        /// <summary>服役天数：当前天-EnlistDay；EnlistDay=0时回退旧值</summary>
        [JsonIgnore]
        public int ServiceDays
        {
            get
            {
                if (EnlistDay > 0)
                {
                    try { return Math.Max(0, MeritDataManager.GetCurrentDay() - EnlistDay); }
                    catch { return _serviceDays; }
                }
                return _serviceDays;
            }
            set { _serviceDays = value; }
        }

        /// <summary>入伍来源文本</summary>
        public string OriginText { get; set; }

        /// <summary>入伍（招募）所在定居点StringId，用于晋升时确定出生地；野外/未知为null</summary>
        public string OriginSettlementId { get; set; }

        /// <summary>此批次人数</summary>
        public int Count { get; set; }

        public TroopBatch() { }

        public TroopBatch(string troopId, int enlistDay, string locationId,
            int serviceDays, string originText, int count, string originSettlementId = null)
        {
            TroopId = troopId;
            EnlistDay = enlistDay;
            LocationId = locationId;
            ServiceDays = serviceDays;
            OriginText = originText;
            OriginSettlementId = originSettlementId;
            Count = count;
        }

        /// <summary>合并键：所有记录数据一致才合并</summary>
        [JsonIgnore]
        public string MergeKey => TroopId + "|" + EnlistDay + "|" + LocationId + "|" + (OriginText ?? "");

        /// <summary>旧存档兼容：缺失字段补默认值</summary>
        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(OriginText))
                OriginText = "未知来源";
            if (string.IsNullOrEmpty(LocationId))
                LocationId = "player_party";
            if (ServiceDays < 0)
                ServiceDays = 0;
            if (Count < 0)
                Count = 0;
        }
    }
}
