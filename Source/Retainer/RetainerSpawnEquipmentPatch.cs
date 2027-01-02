using System;
using HarmonyLib;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>亲兵进场装备覆盖：在 Mission 决定装备前写入独立装备，并将预留档案回绑到生成 Agent。</summary>
    [HarmonyPatch]
    public static class RetainerSpawnEquipmentPatch
    {
        private static void ApplyEquipmentAndReserve(AgentBuildData data)
        {
            if (data == null || data.AgentCharacter == null || !RetainerConstants.IsRetainerTroopId(data.AgentCharacter.StringId)) return;
            VeteranRecord record;
            if (!MeritVeteranBinder.TryReserveRetainer(data, out record) || record == null) return;
            // 模板装备会被“亲兵预览代表”临时改写用于界面显示；
            // 进场注入必须从缓存的原模板装备克隆，否则未填槽的亲兵会穿上代表亲兵的装备。
            Equipment baseEq = RetainerDisplayEquipmentService.GetBaseBattleClone(data.AgentCharacter);
            Equipment equipment = baseEq ?? (data.AgentCharacter.FirstBattleEquipment != null
                ? data.AgentCharacter.FirstBattleEquipment.Clone() : new Equipment());
            if (record.RetainerEquipment != null)
            {
                for (int i = 0; i < record.RetainerEquipment.Count; i++)
                {
                    RetainerEquipSlot slot = record.RetainerEquipment[i];
                    if (slot == null || slot.Slot < 0 || slot.Slot >= 12 || string.IsNullOrEmpty(slot.ItemId)) continue;
                    ItemObject item = MBObjectManager.Instance.GetObject<ItemObject>(slot.ItemId);
                    if (item == null) continue;
                    ItemModifier modifier = string.IsNullOrEmpty(slot.ModifierId)
                        ? null : MBObjectManager.Instance.GetObject<ItemModifier>(slot.ModifierId);
                    if (modifier != null || string.IsNullOrEmpty(slot.ModifierId))
                        equipment[(EquipmentIndex)slot.Slot] = new EquipmentElement(item, modifier);
                }
            }
            data.Equipment(equipment).FixedEquipment(true);
            MeritDebug.Log("亲兵", "进场装备已注入：档案=" + (record.InstanceId ?? "<无ID>"));
        }

        private static void BindSpawnedAgent(AgentBuildData agentBuildData, Agent result)
        {
            if (result == null || agentBuildData == null) return;
            if (MeritVeteranBinder.BindReservedAgent(agentBuildData, result))
                MeritDebug.Log("亲兵", "进场身份已绑定：" + (result.Character == null ? "<无兵种>" : result.Character.StringId));
        }

#if VERSION_1_5
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Mission), "SpawnAgent", new Type[] { typeof(AgentBuildData), typeof(bool), typeof(Equipment), typeof(ItemObject) })]
        private static void SpawnAgentPrefix(AgentBuildData agentBuildData)
        {
            try { ApplyEquipmentAndReserve(agentBuildData); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵进场装备注入异常", ex); }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Mission), "GetAgentBuildDataToSpawnTroop")]
        private static void GetAgentBuildDataToSpawnTroopPostfix(ref AgentBuildData __result)
        {
            try { ApplyEquipmentAndReserve(__result); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵进场装备注入异常", ex); }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Mission), "SpawnAgent", new Type[] { typeof(AgentBuildData), typeof(bool), typeof(Equipment), typeof(ItemObject) })]
        private static void SpawnAgentPostfix(AgentBuildData agentBuildData, Agent __result)
        {
            try { BindSpawnedAgent(agentBuildData, __result); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵进场身份绑定异常", ex); }
        }
#else
        // v1.3/v1.4：没有 GetAgentBuildDataToSpawnTroop；SpawnAgent 只有 (AgentBuildData, bool) 两参。
        // v1.5 才是四参（+ Equipment/ItemObject）；两版入口签名不同，必须分开挂。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Mission), "SpawnAgent", new Type[] { typeof(AgentBuildData), typeof(bool) })]
        private static void SpawnAgentPrefix(AgentBuildData agentBuildData)
        {
            try { ApplyEquipmentAndReserve(agentBuildData); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵进场装备注入异常", ex); }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Mission), "SpawnAgent", new Type[] { typeof(AgentBuildData), typeof(bool) })]
        private static void SpawnAgentPostfix(AgentBuildData agentBuildData, Agent __result)
        {
            try { BindSpawnedAgent(agentBuildData, __result); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵进场身份绑定异常", ex); }
        }
#endif
    }
}