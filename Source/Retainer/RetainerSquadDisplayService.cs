using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>主队在役亲兵的小组只读显示投影；不修改模板、Roster 或档案。</summary>
    public sealed class RetainerSquadDisplayData
    {
        public string SquadId { get; set; }
        public string RoleId { get; set; }
        public string SquadName { get; set; }
        public string DisplayName { get; set; }
        public int Count { get; set; }
        public string AvgSummaryText { get; set; }
        public int[] AverageSkills { get; set; }
        public Equipment Equipment { get; set; }
        public CharacterImageIdentifierVM Portrait { get; set; }
        /// <summary>真实代表兵种（只读投影，不注册/不改模板）：SourceTroopId 优先，其次 TroopId，取不到退回 merit_retainer 模板。</summary>
        public CharacterObject Representative { get; set; }
    }

    public static class RetainerSquadDisplayService
    {
        public static List<RetainerSquadDisplayData> BuildMainPartyRows()
        {
            var rows = new List<RetainerSquadDisplayData>();
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return rows;
                string[] roles = RetainerGroupService.GetRoleIds();
                for (int roleIndex = 0; roleIndex < roles.Length; roleIndex++)
                {
                    string role = RetainerGroupService.NormalizeRoleId(roles[roleIndex]);
                    if (role == null) continue;
                    List<RetainerSquad> squads = RetainerGroupService.GetSquads(role);
                    for (int squadIndex = 0; squadIndex < squads.Count; squadIndex++)
                    {
                        RetainerSquad squad = squads[squadIndex];
                        if (squad == null || string.IsNullOrEmpty(squad.Id)) continue;
                        var members = new List<VeteranRecord>();
                        for (int i = 0; i < all.Count; i++)
                        {
                            VeteranRecord record = all[i];
                            if (record == null || !record.IsRetainer || !record.IsAlive || record.IsPromoted) continue;
                            if (record.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                            if (RetainerGroupService.NormalizeRoleId(record.RetainerRole) != role) continue;
                            if (RetainerGroupService.GetEffectiveSquadId(record) != squad.Id) continue;
                            members.Add(record);
                        }
                        if (members.Count == 0) continue;
                        VeteranRecord representative = members[0];
                        Equipment equipment = null;
                        for (int i = 0; i < members.Count; i++)
                        {
                            Equipment candidate = BuildEquipment(members[i]);
                            if (candidate == null) continue;
                            representative = members[i];
                            equipment = candidate;
                            break;
                        }
                        var averages = new int[RetainerConstants.BattleSkillIds.Length];
                        for (int skillIndex = 0; skillIndex < RetainerConstants.BattleSkillIds.Length; skillIndex++)
                        {
                            double sum = 0;
                            for (int i = 0; i < members.Count; i++) sum += RetainerProgression.GetLevel(members[i], RetainerConstants.BattleSkillIds[skillIndex]);
                            averages[skillIndex] = (int)Math.Round(sum / members.Count, MidpointRounding.AwayFromZero);
                        }
                        if (equipment == null) equipment = BuildEquipment(representative);
                        rows.Add(new RetainerSquadDisplayData
                        {
                            SquadId = squad.Id, RoleId = role, SquadName = squad.Name ?? string.Empty,
                            DisplayName = "亲兵（" + (squad.Name ?? string.Empty) + "）", Count = members.Count,
                            AvgSummaryText = BuildAverageSummary(averages), AverageSkills = averages, Equipment = equipment, Portrait = BuildPortrait(representative, equipment),
                            Representative = ResolveRepresentative(representative)
                        });
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵小组显示投影构建异常", ex); }
            return rows;
        }

        /// <summary>解析真实代表兵种（不注册/不改模板）：SourceTroopId 优先，其次 TroopId，取不到退回 merit_retainer。</summary>
        private static CharacterObject ResolveRepresentative(VeteranRecord record)
        {
            try
            {
                string sourceId = record != null ? (string.IsNullOrEmpty(record.SourceTroopId) ? record.TroopId : record.SourceTroopId) : null;
                CharacterObject rep = MBObjectManager.Instance != null && !string.IsNullOrEmpty(sourceId) ? MBObjectManager.Instance.GetObject<CharacterObject>(sourceId) : null;
                if (rep == null && MBObjectManager.Instance != null) rep = MBObjectManager.Instance.GetObject<CharacterObject>(RetainerConstants.TroopId);
                if (rep == null) MeritDebug.Log("亲兵小组显示", "代表兵种解析失败（SourceTroopId/TroopId及模板均不可用）");
                return rep;
            }
            catch (Exception ex) { MeritDebug.Log("亲兵小组显示", "代表兵种解析异常：" + ex.Message); return null; }
        }

        /// <summary>从单个档案构造独立 Battle Equipment；不会读写共享 merit_retainer 模板。</summary>
        public static Equipment BuildEquipment(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return null;
            try
            {
                Equipment result = new Equipment(Equipment.EquipmentType.Battle);
                int placed = 0;
                for (int i = 0; i < record.RetainerEquipment.Count; i++)
                {
                    RetainerEquipSlot slot = record.RetainerEquipment[i];
                    if (slot == null || slot.Slot < 0 || slot.Slot >= 12 || string.IsNullOrEmpty(slot.ItemId)) continue;
                    ItemObject item = MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<ItemObject>(slot.ItemId) : null;
                    if (item == null) continue;
                    ItemModifier modifier = string.IsNullOrEmpty(slot.ModifierId) || MBObjectManager.Instance == null ? null : MBObjectManager.Instance.GetObject<ItemModifier>(slot.ModifierId);
                    result[(EquipmentIndex)slot.Slot] = new EquipmentElement(item, modifier);
                    placed++;
                }
                return placed > 0 ? result : null;
            }
            catch (Exception ex) { MeritDebug.Log("亲兵小组显示", "代表装备构造失败：" + ex.Message); return null; }
        }

        private static CharacterImageIdentifierVM BuildPortrait(VeteranRecord representative, Equipment equipment)
        {
            try
            {
                string sourceId = representative != null ? (representative.SourceTroopId ?? representative.TroopId) : null;
                CharacterObject source = MBObjectManager.Instance != null && !string.IsNullOrEmpty(sourceId) ? MBObjectManager.Instance.GetObject<CharacterObject>(sourceId) : null;
                if (source == null && MBObjectManager.Instance != null) source = MBObjectManager.Instance.GetObject<CharacterObject>(RetainerConstants.TroopId);
                if (source == null) return new CharacterImageIdentifierVM(null);
                CharacterCode code = equipment != null ? CharacterCode.CreateFrom(source, equipment) : CharacterCode.CreateFrom(source);
                return new CharacterImageIdentifierVM(code);
            }
            catch (Exception ex) { MeritDebug.Log("亲兵小组显示", "代表头像构造失败：" + ex.Message); return new CharacterImageIdentifierVM(null); }
        }

        private static string BuildAverageSummary(int[] values)
        {
            return string.Format("均值 单手/双手/长杆/弓/弩/投掷/骑术/跑动 {0}/{1}/{2}/{3}/{4}/{5}/{6}/{7}",
                values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7]);
        }
    }
}