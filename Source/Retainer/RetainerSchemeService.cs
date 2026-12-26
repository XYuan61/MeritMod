using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using Newtonsoft.Json;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 命名方案库服务（ 方案 §5.4）。
    /// · 方案 = 12 槽装备选择（只存非空槽 {Slot, ItemId, ModifierId}，无 Locked）；独立存档键 Merit_RetainerSchemes。
    /// · 套用：逐槽从角色所属组池取货换装；缺货/物品或修饰不存在/槽位不合法 ⇒ 该槽跳过并保留原装备；旧装备回池（可解析时）。
    /// · 套用不改 RetainerRole/RetainerGroupId；可用目标：单个亲兵 / 一批亲兵 / 某兵种组 / 某小组。
    /// </summary>
    public static class RetainerSchemeService
    {
        public const string SaveKey = "Merit_RetainerSchemes";
        private const string LogTag = "亲兵方案";
        private const int MaxNameLength = 40;
        private const int SlotCount = 12;

        private static List<RetainerScheme> _schemes = new List<RetainerScheme>();
        private static readonly object _sync = new object();

        private static string NormalizeName(string name, string fallback)
        {
            string text = name == null ? string.Empty : name.Trim();
            if (text.Length == 0) text = fallback;
            if (text.Length > MaxNameLength) text = text.Substring(0, MaxNameLength);
            return text;
        }

        private static List<RetainerSchemeSlot> CloneSlots(List<RetainerSchemeSlot> slots)
        {
            var result = new List<RetainerSchemeSlot>();
            if (slots == null) return result;
            for (int i = 0; i < slots.Count; i++)
            {
                RetainerSchemeSlot s = slots[i];
                if (s == null || s.Slot < 0 || s.Slot >= SlotCount || string.IsNullOrEmpty(s.ItemId)) continue;
                result.Add(new RetainerSchemeSlot { Slot = s.Slot, ItemId = s.ItemId, ModifierId = RetainerPoolService.NormalizeModifierId(s.ModifierId) });
            }
            result.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            return result;
        }

        private static RetainerScheme CloneScheme(RetainerScheme s)
        {
            if (s == null) return null;
            return new RetainerScheme { Id = s.Id, Name = s.Name, Slots = CloneSlots(s.Slots) };
        }

        private static RetainerScheme FindLocked(string schemeId)
        {
            if (string.IsNullOrEmpty(schemeId) || _schemes == null) return null;
            for (int i = 0; i < _schemes.Count; i++)
            {
                RetainerScheme s = _schemes[i];
                if (s != null && string.Equals(s.Id, schemeId, StringComparison.Ordinal)) return s;
            }
            return null;
        }

        /// <summary>方案快照列表（按创建顺序）。</summary>
        public static List<RetainerScheme> GetSchemes()
        {
            try
            {
                lock (_sync) { return _schemes.Where(s => s != null && !string.IsNullOrEmpty(s.Id)).Select(CloneScheme).ToList(); }
            }
            catch { return new List<RetainerScheme>(); }
        }

        public static RetainerScheme GetScheme(string schemeId)
        {
            try
            {
                lock (_sync) { return CloneScheme(FindLocked(schemeId)); }
            }
            catch { return null; }
        }

        private static RetainerScheme CreateSchemeLocked(string name, List<RetainerSchemeSlot> rawSlots, out string reason)
        {
            reason = null;
            int n = _schemes.Count + 1;
            string id;
            do { id = "sch_" + Guid.NewGuid().ToString("N").Substring(0, 12); } while (FindLocked(id) != null);
            var scheme = new RetainerScheme
            {
                Id = id,
                Name = NormalizeName(name, "方案 " + n),
                Slots = CloneSlots(rawSlots)
            };
            _schemes.Add(scheme);
            MeritDebug.Log(LogTag, string.Format("保存方案: {0}（{1}）槽数={2}", scheme.Name, scheme.Id, scheme.Slots.Count));
            return scheme;
        }

        /// <summary>把某亲兵当前 RetainerEquipment 保存为命名方案（名字为空自动「方案 N」）。</summary>
        public static bool TrySaveScheme(string name, VeteranRecord source, out RetainerScheme scheme, out string reason)
        {
            scheme = null;
            reason = null;
            try
            {
                if (source == null) { reason = "来源亲兵无效"; return false; }
                var raw = new List<RetainerSchemeSlot>();
                if (source.RetainerEquipment != null)
                {
                    for (int i = 0; i < source.RetainerEquipment.Count; i++)
                    {
                        RetainerEquipSlot s = source.RetainerEquipment[i];
                        if (s == null || s.Slot < 0 || s.Slot >= SlotCount || string.IsNullOrEmpty(s.ItemId)) continue;
                        raw.Add(new RetainerSchemeSlot { Slot = s.Slot, ItemId = s.ItemId, ModifierId = RetainerPoolService.NormalizeModifierId(s.ModifierId) });
                    }
                }
                lock (_sync)
                {
                    scheme = CloneScheme(CreateSchemeLocked(name, raw, out reason));
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("保存亲兵方案异常", ex);
                reason = "保存方案异常";
                return false;
            }
        }

        /// <summary>直接由槽列表（RetainerEquipSlot）保存方案；忽略 Locked 字段。</summary>
        public static bool TrySaveScheme(string name, IEnumerable<RetainerEquipSlot> slots, out RetainerScheme scheme, out string reason)
        {
            scheme = null;
            reason = null;
            try
            {
                var raw = new List<RetainerSchemeSlot>();
                if (slots != null)
                {
                    foreach (RetainerEquipSlot s in slots)
                    {
                        if (s == null || s.Slot < 0 || s.Slot >= SlotCount || string.IsNullOrEmpty(s.ItemId)) continue;
                        raw.Add(new RetainerSchemeSlot { Slot = s.Slot, ItemId = s.ItemId, ModifierId = RetainerPoolService.NormalizeModifierId(s.ModifierId) });
                    }
                }
                lock (_sync)
                {
                    scheme = CloneScheme(CreateSchemeLocked(name, raw, out reason));
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("保存亲兵方案异常", ex);
                reason = "保存方案异常";
                return false;
            }
        }

        public static bool TryRenameScheme(string schemeId, string newName, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(schemeId)) { reason = "方案不存在"; return false; }
                lock (_sync)
                {
                    RetainerScheme s = FindLocked(schemeId.Trim());
                    if (s == null) { reason = "方案不存在"; return false; }
                    s.Name = NormalizeName(newName, s.Name ?? "方案");
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵方案改名异常", ex);
                reason = "方案改名异常";
                return false;
            }
        }

        public static bool TryDeleteScheme(string schemeId, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(schemeId)) { reason = "方案不存在"; return false; }
                lock (_sync)
                {
                    RetainerScheme s = FindLocked(schemeId.Trim());
                    if (s == null) { reason = "方案不存在"; return false; }
                    _schemes.Remove(s);
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵方案删除异常", ex);
                reason = "方案删除异常";
                return false;
            }
        }

        private static bool IsActiveRetainer(VeteranRecord record)
        {
            return record != null && record.IsRetainer && record.IsAlive && !record.IsPromoted;
        }

        /// <summary>把方案套到一个亲兵：逐槽按池换装；缺货/不合法的槽跳过保留原装备；返回实际换掉的槽数。</summary>
        private static int ApplyToRecord(RetainerScheme scheme, VeteranRecord record)
        {
            if (scheme == null || scheme.Slots == null || scheme.Slots.Count == 0) return 0;
            if (!IsActiveRetainer(record)) return 0;
            if (RetainerPoolService.NormalizeRole(record.RetainerRole) == null) return 0;
            int applied = 0;
            for (int i = 0; i < scheme.Slots.Count; i++)
            {
                RetainerSchemeSlot s = scheme.Slots[i];
                if (s == null || s.Slot < 0 || s.Slot >= SlotCount || string.IsNullOrEmpty(s.ItemId)) continue;
                bool changed;
                string ignore;
                // 锁槽(false)：方案是手动/批量动作，会把槽设为未锁的按方案结果；同一物品时不改动原 Locked。
                if (RetainerEquipmentService.TrySwapSlotWithPoolEntry(record, s.Slot, s.ItemId, s.ModifierId, false, false, out changed, out ignore))
                {
                    if (changed) applied++;
                }
                else
                {
                    MeritDebug.Log(LogTag, string.Format("方案槽跳过: 组={0} 槽={1} 物品={2} 原因={3}", record.RetainerRole, s.Slot, s.ItemId, ignore));
                }
            }
            return applied;
        }

        /// <summary>方案套到单个亲兵；方案不存在/参数非法返回 0 并给 reason。</summary>
        public static int ApplySchemeToRecord(string schemeId, VeteranRecord record, out string reason)
        {
            reason = null;
            try
            {
                if (record == null) { reason = "亲兵档案无效"; return 0; }
                RetainerScheme scheme;
                lock (_sync) { scheme = CloneScheme(FindLocked(schemeId)); }
                if (scheme == null) { reason = "方案不存在"; return 0; }
                int applied = ApplyToRecord(scheme, record);
                if (applied > 0) MeritDebug.Log(LogTag, string.Format("套用方案: [{0}] → {1}｜换槽={2}", scheme.Name, record.InstanceId, applied));
                return applied;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵套用方案异常", ex);
                reason = "套用方案异常";
                return 0;
            }
        }

        /// <summary>方案套到一批亲兵（跳过无效/非在役）；返回总换槽数。</summary>
        public static int ApplySchemeToRecords(string schemeId, IEnumerable<VeteranRecord> records, out string reason)
        {
            reason = null;
            try
            {
                if (records == null) { reason = "没有可套用的亲兵"; return 0; }
                RetainerScheme scheme;
                lock (_sync) { scheme = CloneScheme(FindLocked(schemeId)); }
                if (scheme == null) { reason = "方案不存在"; return 0; }
                int total = 0;
                int targets = 0;
                foreach (VeteranRecord r in records)
                {
                    if (!IsActiveRetainer(r)) continue;
                    targets++;
                    total += ApplyToRecord(scheme, r);
                }
                if (targets > 0) MeritDebug.Log(LogTag, string.Format("套用方案: [{0}] → {1} 名｜换槽合计={2}", scheme.Name, targets, total));
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵批量套用方案异常", ex);
                reason = "批量套用方案异常";
                return 0;
            }
        }

        /// <summary>方案套到某兵种组全部在役亲兵；返回总换槽数。</summary>
        public static int ApplySchemeToRole(string schemeId, string roleId, out string reason)
        {
            reason = null;
            try
            {
                string role = RetainerPoolService.NormalizeRole(roleId);
                if (role == null) { reason = "兵种组无效"; return 0; }
                RetainerScheme scheme;
                lock (_sync) { scheme = CloneScheme(FindLocked(schemeId)); }
                if (scheme == null) { reason = "方案不存在"; return 0; }
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) return 0;
                int total = 0;
                int targets = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (!IsActiveRetainer(r)) continue;
                    if (!string.Equals(RetainerPoolService.NormalizeRole(r.RetainerRole), role, StringComparison.Ordinal)) continue;
                    targets++;
                    total += ApplyToRecord(scheme, r);
                }
                if (targets > 0) MeritDebug.Log(LogTag, string.Format("套用方案: [{0}] → 组 {1}（{2} 名）｜换槽合计={3}", scheme.Name, role, targets, total));
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵按组套用方案异常", ex);
                reason = "按组套用方案异常";
                return 0;
            }
        }

        /// <summary>方案套到某小组的全部在役成员；小组不存在/方案不存在返回 0 并给 reason。</summary>
        public static int ApplySchemeToSquad(string schemeId, string squadId, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(squadId)) { reason = "小组不存在"; return 0; }
                RetainerSquad squad = RetainerGroupService.GetSquad(squadId.Trim());
                if (squad == null) { reason = "小组不存在"; return 0; }
                RetainerScheme scheme;
                lock (_sync) { scheme = CloneScheme(FindLocked(schemeId)); }
                if (scheme == null) { reason = "方案不存在"; return 0; }
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) return 0;
                int total = 0;
                int targets = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (!IsActiveRetainer(r)) continue;
                    if (!string.Equals(RetainerGroupService.GetEffectiveSquadId(r), squad.Id, StringComparison.Ordinal)) continue;
                    targets++;
                    total += ApplyToRecord(scheme, r);
                }
                if (targets > 0) MeritDebug.Log(LogTag, string.Format("套用方案: [{0}] → 小组 {1}（{2} 名）｜换槽合计={3}", scheme.Name, squad.Name, targets, total));
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵按小组套用方案异常", ex);
                reason = "按小组套用方案异常";
                return 0;
            }
        }

        /// <summary>存档：每个方案一行 JSON；旧档无键时 lead 侧传 null/空列表即可。</summary>
        public static List<string> SaveToStrings()
        {
            var result = new List<string>();
            try
            {
                lock (_sync)
                {
                    for (int i = 0; i < _schemes.Count; i++)
                    {
                        RetainerScheme s = _schemes[i];
                        if (s == null || string.IsNullOrEmpty(s.Id)) continue;
                        result.Add(JsonConvert.SerializeObject(CloneScheme(s), Formatting.None));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵方案.SaveToStrings异常", ex);
            }
            return result;
        }

        /// <summary>读档：先清空再逐行恢复；非法/重复 id 跳过并记日志，不抛。</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            try
            {
                lock (_sync)
                {
                    _schemes = new List<RetainerScheme>();
                    if (strings == null) return;
                    for (int i = 0; i < strings.Count; i++)
                    {
                        string s = strings[i];
                        if (string.IsNullOrEmpty(s)) continue;
                        try
                        {
                            RetainerScheme scheme = JsonConvert.DeserializeObject<RetainerScheme>(s);
                            if (scheme == null) continue;
                            string id = scheme.Id == null ? string.Empty : scheme.Id.Trim();
                            if (id.Length == 0) id = "sch_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                            if (FindLocked(id) != null) continue;
                            scheme.Id = id;
                            scheme.Name = NormalizeName(scheme.Name, "方案");
                            scheme.Slots = CloneSlots(scheme.Slots);
                            _schemes.Add(scheme);
                        }
                        catch (Exception ex)
                        {
                            MeritModSubModule.LogError("亲兵方案读档单行异常（已跳过）", ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵方案.LoadFromStrings异常", ex);
            }
        }

        public static void ClearAll()
        {
            try
            {
                lock (_sync) { _schemes = new List<RetainerScheme>(); }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵方案.ClearAll异常", ex);
            }
        }
    }
}
