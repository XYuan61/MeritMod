using System;
using System.Collections.Generic;
using System.Text;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>C2：四兵种静态亲兵模板各自的界面预览装备（按模板独立缓存/恢复/随机代表）；旧模板仅保留基装给百科总览。</summary>
    public static class RetainerDisplayEquipmentService
    {
        private const string LogTag = "亲兵预览";
        private const int SlotCount = 12;
        private sealed class TemplateState
        {
            public Equipment BaseBattle;
            public Equipment BaseCivilian;
            public bool Captured;
            public bool Modified;
            public string LastRecordId = "";
            public string LastSignature = "";
            public bool NoCandidateLogged;
        }
        private static readonly Random Rng = new Random();
        private static readonly Dictionary<string, TemplateState> States = new Dictionary<string, TemplateState>(StringComparer.Ordinal);
        private static bool _suspended;
        private static int _lastTick = -100000;

        private static TemplateState StateOf(string troopId)
        {
            TemplateState s;
            if (!States.TryGetValue(troopId, out s)) { s = new TemplateState(); States[troopId] = s; }
            return s;
        }
        private static CharacterObject GetTemplateForTroopId(string troopId)
        {
            try { return MBObjectManager.Instance != null && !string.IsNullOrEmpty(troopId) ? MBObjectManager.Instance.GetObject<CharacterObject>(troopId) : null; }
            catch { return null; }
        }
        private static CharacterObject GetTemplateForRole(string roleId) { return GetTemplateForTroopId(RetainerConstants.GetTroopIdForRole(roleId)); }

        private static void CaptureBase(TemplateState s, BasicCharacterObject tpl)
        {
            if (s == null || tpl == null || s.Captured) return;
            try
            {
                Equipment b = tpl.FirstBattleEquipment;
                Equipment c = tpl.FirstCivilianEquipment;
                s.BaseBattle = b != null ? b.Clone() : null;
                s.BaseCivilian = c != null ? c.Clone() : null;
                s.Captured = true;
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "缓存亲兵模板原装备失败: " + ex.Message); }
        }
        private static void RestoreBase(TemplateState s, CharacterObject tpl)
        {
            if (s == null || tpl == null || !s.Captured) return;
            try
            {
                Equipment b = tpl.FirstBattleEquipment;
                Equipment c = tpl.FirstCivilianEquipment;
                if (b != null && s.BaseBattle != null) b.FillFrom(s.BaseBattle, useSourceEquipmentType: false);
                if (c != null && s.BaseCivilian != null) c.FillFrom(s.BaseCivilian, useSourceEquipmentType: false);
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "恢复亲兵模板原装备失败: " + ex.Message); }
        }

        /// <summary>兼容旧调用：旧模板原始战斗装备副本（百科总览根/未指定模板时）。</summary>
        public static Equipment GetBaseBattleClone()
        {
            return GetBaseBattleClone(GetTemplateForTroopId(RetainerConstants.TroopId));
        }
        /// <summary>指定亲兵模板（按角色/兵种 CharacterObject）的原始战斗装备副本。</summary>
        public static Equipment GetBaseBattleClone(BasicCharacterObject troop)
        {
            try
            {
                if (troop == null) return null;
                TemplateState s = StateOf(troop.StringId);
                CaptureBase(s, troop);
                if (s.BaseBattle != null) return s.BaseBattle.Clone();
                Equipment cur = troop.FirstBattleEquipment;
                return cur != null ? cur.Clone() : null;
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "取亲兵原始战斗装备失败: " + ex.Message); return null; }
        }

        public static bool IsSuspended { get { return _suspended; } }

        public static void Suspend()
        {
            if (_suspended) return;
            _suspended = true;
            try
            {
                for (int i = 0; i < RetainerConstants.RoleIds.Length; i++)
                {
                    string tid = RetainerConstants.GetTroopIdForRole(RetainerConstants.RoleIds[i]);
                    CharacterObject tpl = GetTemplateForTroopId(tid);
                    if (tpl == null) continue;
                    TemplateState s = StateOf(tid);
                    CaptureBase(s, tpl);
                    if (s.Modified) { RestoreBase(s, tpl); s.Modified = false; s.LastRecordId = ""; s.LastSignature = ""; }
                }
                MeritDebug.Log(LogTag, "已暂停四兵种亲兵模板预览（坐镇开始，各模板已还原基础装备）");
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "暂停亲兵模板预览异常: " + ex.Message); }
        }
        public static void Resume()
        {
            if (!_suspended) return;
            _suspended = false;
            _lastTick = Environment.TickCount - 100000;
            MeritDebug.Log(LogTag, "已恢复四兵种亲兵模板预览");
        }
        private static bool IsPlayerSimulationActive()
        {
            try
            {
                if (PlayerEncounter.Current == null) return false;
                BattleSimulation bs = PlayerEncounter.CurrentBattleSimulation;
                if (bs == null || bs.IsSimulationFinished || bs.IsPlayerRetreated) return false;
                MapEvent me = bs.MapEvent;
                return !(me == null || me.HasWinner || me.IsFinalized);
            }
            catch { return false; }
        }
        private static List<VeteranRecord> GetEligible(string roleId)
        {
            var result = new List<VeteranRecord>();
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return result;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord r = all[i];
                    if (r == null || !r.IsRetainer || !r.IsAlive || r.IsPromoted) continue;
                    if (r.RetainerEquipment == null || r.RetainerEquipment.Count == 0) continue;
                    string role = RetainerPoolService.NormalizeRole(r.RetainerRole);
                    if (string.IsNullOrEmpty(role)) role = RetainerConstants.RoleInfantry;
                    if (!string.Equals(role, roleId, StringComparison.Ordinal)) continue;
                    result.Add(r);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "枚举亲兵档案异常: " + ex.Message); }
            return result;
        }
        private static Equipment BuildEquipment(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return null;
            Equipment eq = new Equipment();
            int placed = 0;
            for (int i = 0; i < record.RetainerEquipment.Count; i++)
            {
                RetainerEquipSlot slot = record.RetainerEquipment[i];
                if (slot == null || slot.Slot < 0 || slot.Slot >= SlotCount || string.IsNullOrEmpty(slot.ItemId)) continue;
                ItemObject item = MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<ItemObject>(slot.ItemId) : null;
                if (item == null) continue;
                ItemModifier modifier = string.IsNullOrEmpty(slot.ModifierId) ? null : MBObjectManager.Instance.GetObject<ItemModifier>(slot.ModifierId);
                eq[(EquipmentIndex)slot.Slot] = new EquipmentElement(item, modifier);
                placed++;
            }
            return placed > 0 ? eq : null;
        }
        private static string BuildSignature(VeteranRecord record)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append(record.InstanceId ?? "");
                if (record.RetainerEquipment != null)
                    for (int i = 0; i < record.RetainerEquipment.Count; i++)
                    {
                        RetainerEquipSlot s = record.RetainerEquipment[i];
                        if (s == null) continue;
                        sb.Append("|").Append(s.Slot).Append(":").Append(s.ItemId ?? "").Append(":").Append(s.ModifierId ?? "");
                    }
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>刷新四兵种模板各自的预览装备；每个模板按本兵种代表亲兵选装，不共用外观。</summary>
        public static void RefreshRepresentative(bool pickNewRandom, string reason)
        {
            if (_suspended) return;
            for (int ri = 0; ri < RetainerConstants.RoleIds.Length; ri++)
            {
                try
                {
                    string roleId = RetainerConstants.RoleIds[ri];
                    string tid = RetainerConstants.GetTroopIdForRole(roleId);
                    CharacterObject tpl = GetTemplateForTroopId(tid);
                    if (tpl == null) continue;
                    TemplateState s = StateOf(tid);
                    CaptureBase(s, tpl);
                    List<VeteranRecord> list = GetEligible(roleId);
                    if (list.Count == 0)
                    {
                        if (s.Modified) { RestoreBase(s, tpl); s.Modified = false; s.LastRecordId = ""; s.LastSignature = ""; }
                        if (!s.NoCandidateLogged) { s.NoCandidateLogged = true; MeritDebug.Log(LogTag, tid + " 暂无可用亲兵档案，保持默认装备"); }
                        continue;
                    }
                    s.NoCandidateLogged = false;
                    VeteranRecord chosen = null;
                    if (!pickNewRandom && !string.IsNullOrEmpty(s.LastRecordId))
                        for (int i = 0; i < list.Count; i++) if (list[i].InstanceId == s.LastRecordId) { chosen = list[i]; break; }
                    if (chosen == null)
                    {
                        int idx = Rng.Next(list.Count);
                        if (list.Count > 1 && !string.IsNullOrEmpty(s.LastRecordId))
                            for (int t = 0; t < 4 && list[idx].InstanceId == s.LastRecordId; t++) idx = Rng.Next(list.Count);
                        chosen = list[idx];
                    }
                    string sig = BuildSignature(chosen);
                    if (!pickNewRandom && s.Modified && chosen.InstanceId == s.LastRecordId && sig == s.LastSignature) continue;
                    Equipment eq = BuildEquipment(chosen);
                    if (eq == null) continue;
                    Equipment tb = tpl.FirstBattleEquipment; Equipment tc = tpl.FirstCivilianEquipment;
                    if (tb == null && tc == null) continue;
                    if (tb != null) tb.FillFrom(eq, useSourceEquipmentType: false);
                    if (tc != null) tc.FillFrom(eq, useSourceEquipmentType: false);
                    s.Modified = true; s.LastRecordId = chosen.InstanceId; s.LastSignature = sig;
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "刷新亲兵预览异常(" + ri + "): " + ex.Message); }
            }
        }
        public static void Tick(float dt)
        {
            try
            {
                if (_suspended && !IsPlayerSimulationActive()) Resume();
                if (_suspended) return;
                int now = Environment.TickCount;
                if (now - _lastTick < 2000) return;
                _lastTick = now;
                RefreshRepresentative(false, "定期同步");
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "Tick 异常: " + ex.Message); }
        }
    }
}
