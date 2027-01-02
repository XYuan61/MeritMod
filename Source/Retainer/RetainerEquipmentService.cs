using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 装备随机与槽位服务（ 方案 §5.4）。
    /// · 槽位口径 = 原版 EquipmentIndex 0..11，适配判据直接用原生 Equipment.IsItemFitsToSlot（不自行复制规则）。
    /// · 自动随机配装只在入编时跑一次（AutoEquipOnEnlist），不提供一键随机入口。
    /// · 手动指定/方案套用按槽从组池拿货：新装备先校验/扣除，旧装备（能解析的）回池；失败整体不变。
    /// · Locked=true 的槽只针对自动随机（不动）；手动指定会写 Locked=true（锁槽），方案套用写 Locked=false。
    /// 备注：RetainerService.TryEnlist 已把兵源全部原装备先放入组池并预填 record.RetainerEquipment；
    ///      随后的 AutoEquipOnEnlist 若用池中其它物品覆盖未锁槽，原预填物品已经在池里，不重复回池。
    /// </summary>
    public static class RetainerEquipmentService
    {
        private const string LogTag = "亲兵装备";
        private const int SlotCount = 12;

        /// <summary>
        /// 界面显示的装备槽顺序（11 个）：武器1~4（原生 Weapon0~Weapon3）+ 头/身/腿/手/披风 + 马/马具。
        /// 原生 ExtraWeaponSlot(4，箭矢/投掷等 Drop 类物品) 仍保留在数据与自动配装里（SlotCount=12），但不在界面列出，
        /// 也不叫「武器栏」——显示口径：武器栏就是四个，写成武器1~4。
        /// </summary>
        public static readonly EquipmentIndex[] DisplaySlotOrder = new EquipmentIndex[]
        {
            EquipmentIndex.Weapon0, EquipmentIndex.Weapon1, EquipmentIndex.Weapon2, EquipmentIndex.Weapon3,
            EquipmentIndex.Head, EquipmentIndex.Body, EquipmentIndex.Leg, EquipmentIndex.Gloves, EquipmentIndex.Cape,
            EquipmentIndex.Horse, EquipmentIndex.HorseHarness
        };

        /// <summary>界面槽名（仅显示槽有名字；ExtraWeaponSlot 不在界面显示，返回「附加」只作日志兜底）。</summary>
        public static string GetDisplaySlotName(EquipmentIndex slot)
        {
            switch (slot)
            {
                case EquipmentIndex.Weapon0: return "武器1";
                case EquipmentIndex.Weapon1: return "武器2";
                case EquipmentIndex.Weapon2: return "武器3";
                case EquipmentIndex.Weapon3: return "武器4";
                case EquipmentIndex.Head: return "头";
                case EquipmentIndex.Body: return "身";
                case EquipmentIndex.Leg: return "腿";
                case EquipmentIndex.Gloves: return "手";
                case EquipmentIndex.Cape: return "披风";
                case EquipmentIndex.Horse: return "马";
                case EquipmentIndex.HorseHarness: return "马具";
                default: return "附加";
            }
        }

        /// <summary>该原生槽是否在界面显示（ExtraWeaponSlot 不显示）。</summary>
        public static bool IsDisplayedSlot(EquipmentIndex slot)
        {
            for (int i = 0; i < DisplaySlotOrder.Length; i++) if (DisplaySlotOrder[i] == slot) return true;
            return false;
        }

        private static string NormalizeModifierId(ItemModifier modifier)
        {
            return modifier == null ? null : RetainerPoolService.NormalizeModifierId(modifier.StringId);
        }

        private static bool IsValidSlot(int slot) => slot >= 0 && slot < SlotCount;

        private static List<RetainerEquipSlot> EnsureSlots(VeteranRecord record)
        {
            if (record.RetainerEquipment == null) record.RetainerEquipment = new List<RetainerEquipSlot>();
            record.RetainerEquipment.RemoveAll(s => s == null);
            return record.RetainerEquipment;
        }

        private static RetainerEquipSlot FindSlot(List<RetainerEquipSlot> slots, int slot)
        {
            if (slots == null) return null;
            for (int i = 0; i < slots.Count; i++)
            {
                RetainerEquipSlot s = slots[i];
                if (s != null && s.Slot == slot) return s;
            }
            return null;
        }

        private static void SetSlotEntry(List<RetainerEquipSlot> slots, int slot, string itemId, string modifierId, bool locked)
        {
            for (int i = slots.Count - 1; i >= 0; i--)
            {
                RetainerEquipSlot s = slots[i];
                if (s == null || s.Slot == slot) slots.RemoveAt(i);
            }
            slots.Add(new RetainerEquipSlot
            {
                Slot = slot,
                ItemId = itemId,
                ModifierId = RetainerPoolService.NormalizeModifierId(modifierId),
                Locked = locked
            });
        }

        private static void RemoveSlotEntry(List<RetainerEquipSlot> slots, int slot)
        {
            for (int i = slots.Count - 1; i >= 0; i--)
            {
                RetainerEquipSlot s = slots[i];
                if (s == null || s.Slot == slot) slots.RemoveAt(i);
            }
        }

        private static bool IsActiveRetainerRecord(VeteranRecord record)
        {
            return record != null && record.IsRetainer && record.IsAlive && !record.IsPromoted;
        }

        /// <summary>取某槽当前条目的副本（界面展示用；找不到返回 null）。</summary>
        public static RetainerEquipSlot GetEquippedSlot(VeteranRecord record, EquipmentIndex slot)
        {
            try
            {
                if (record == null || record.RetainerEquipment == null) return null;
                RetainerEquipSlot s = FindSlot(record.RetainerEquipment, (int)slot);
                if (s == null || string.IsNullOrEmpty(s.ItemId)) return null;
                return new RetainerEquipSlot { Slot = s.Slot, ItemId = s.ItemId, ModifierId = RetainerPoolService.NormalizeModifierId(s.ModifierId), Locked = s.Locked };
            }
            catch { return null; }
        }

        private static List<RetainerPoolEntry> GetEligibleEntriesForSlot(string roleId, EquipmentIndex slot)
        {
            var result = new List<RetainerPoolEntry>();
            List<RetainerPoolEntry> entries = RetainerPoolService.GetEligibleEntries(roleId, false);
            for (int i = 0; i < entries.Count; i++)
            {
                RetainerPoolEntry e = entries[i];
                if (e == null || e.Count <= 0) continue;
                ItemObject item = RetainerPoolService.GetItemObject(e.ItemId);
                if (item == null) continue;
                if (!Equipment.IsItemFitsToSlot(slot, item)) continue;
                result.Add(e);
            }
            return result;
        }

        /// <summary>
        /// 编入时自动配装一次（lead 的 RetainerService.TryEnlist 调用，约定签名）。
        /// 逐槽 0..11：Locked=true 跳过；否则从所属兵种组池未禁用、槽位合规的条目里随机抽 1 件，
        /// 先从池扣 1 再写入槽（Locked=false）；抽不到/不合适就保留该槽现有装备，绝不空槽。
        /// </summary>
        public static void AutoEquipOnEnlist(VeteranRecord record)
        {
            try
            {
                if (record == null) return;
                string role = RetainerGroupService.GetEffectiveSquadId(record);   // 池按子组（默认子组兜底）
                if (role == null)
                {
                    MeritDebug.Log(LogTag, "自动配装跳过：兵种组无效");
                    return;
                }
                List<RetainerEquipSlot> slots = EnsureSlots(record);
                int changed = 0;
                for (int s = 0; s < SlotCount; s++)
                {
                    RetainerEquipSlot current = FindSlot(slots, s);
                    if (current != null && current.Locked) continue;
                    List<RetainerPoolEntry> eligible = GetEligibleEntriesForSlot(role, (EquipmentIndex)s);
                    if (eligible.Count == 0) continue;
                    RetainerPoolEntry pick = eligible[MBRandom.RandomInt(eligible.Count)];
                    if (pick == null) continue;
                    ItemObject item;
                    ItemModifier modifier;
                    if (!RetainerPoolService.TryResolveEntry(pick, out item, out modifier)) continue;
                    if (item == null || !Equipment.IsItemFitsToSlot((EquipmentIndex)s, item)) continue;
                    if (!RetainerPoolService.RemoveItemFromPool(role, pick.ItemId, pick.ModifierId, 1)) continue;
                    SetSlotEntry(slots, s, pick.ItemId, pick.ModifierId, false);
                    changed++;
                }
                if (changed > 0)
                    MeritDebug.Log(LogTag, string.Format("入编自动配装: {0} 槽（组={1}）", changed, role));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵入编自动配装异常", ex);
            }
        }

        /// <summary>
        /// 兼容旧入口：走专用安全退回路径，失败只记错误日志（不再吞掉失败后清空槽位）。
        /// 新调用请用 TryReturnAllToPool 以获得失败原因。
        /// </summary>
        public static void ReturnAllToPool(VeteranRecord record)
        {
            string reason;
            if (!TryReturnAllToPool(record, out reason))
                MeritModSubModule.LogError("亲兵装备退回失败：" + (reason ?? "未知原因"), null);
        }

        /// <summary>退回快照凭证：池内条目精确快照 + 原槽列表引用（仅供同一次提交失败时撤回）。</summary>
        internal sealed class RetainerReturnReceipt
        {
            internal string PoolKey;
            internal List<RetainerPoolEntry> PoolSnapshot;
            internal List<RetainerEquipSlot> SlotsBefore;
        }

        private sealed class ReturnItem
        {
            public ItemObject Item;
            public ItemModifier Modifier;
        }

        private static RetainerPoolEntry FindPoolEntry(List<RetainerPoolEntry> entries, string itemId, string modifierId)
        {
            if (entries == null || string.IsNullOrEmpty(itemId)) return null;
            string mod = RetainerPoolService.NormalizeModifierId(modifierId);
            for (int i = 0; i < entries.Count; i++)
            {
                RetainerPoolEntry e = entries[i];
                if (e == null || string.IsNullOrEmpty(e.ItemId)) continue;
                if (string.Equals(e.ItemId, itemId, StringComparison.Ordinal)
                    && string.Equals(RetainerPoolService.NormalizeModifierId(e.ModifierId), mod, StringComparison.Ordinal))
                    return e;
            }
            return null;
        }

        /// <summary>
        /// 只读预检：兵种组有效、池键有效、每个有物品的槽位都能解析 Item 与（非空时的）Modifier、池可容纳本次全部退回。
        /// 不改池、不改档案；null/空列表视为可退回。
        /// </summary>
        private static bool TryResolveReturnItems(VeteranRecord record, out string poolKey, out List<ReturnItem> items, out string reason)
        {
            poolKey = null;
            items = new List<ReturnItem>();
            reason = null;
            if (record == null) { reason = "士兵档案无效"; return false; }
            List<RetainerEquipSlot> slots = record.RetainerEquipment;
            if (slots == null || slots.Count == 0) return true;
            string role = RetainerGroupService.GetEffectiveSquadId(record);   // 池按子组（默认子组兜底）
            if (role == null) { reason = "兵种组无效"; return false; }
            poolKey = RetainerPoolService.NormalizePoolKey(role);
            if (poolKey == null) { reason = "兵种组池无效"; return false; }
            for (int i = 0; i < slots.Count; i++)
            {
                RetainerEquipSlot s = slots[i];
                if (s == null || string.IsNullOrEmpty(s.ItemId)) continue;
                ItemObject item = RetainerPoolService.GetItemObject(s.ItemId);
                if (item == null) { reason = string.Format("槽位{0}物品不存在（{1}）", s.Slot, s.ItemId); return false; }
                string modId = RetainerPoolService.NormalizeModifierId(s.ModifierId);
                ItemModifier modifier = null;
                if (modId != null)
                {
                    modifier = RetainerPoolService.GetItemModifier(modId);
                    if (modifier == null) { reason = string.Format("槽位{0}物品修饰不存在（{1}/{2}）", s.Slot, s.ItemId, modId); return false; }
                }
                items.Add(new ReturnItem { Item = item, Modifier = modifier });
            }
            // 容量预检：同一 ItemId + 归一 ModifierId 的退回数量累加后不得溢出（AddItemToPool 的失败条件）
            for (int i = 0; i < items.Count; i++)
            {
                ReturnItem r = items[i];
                string rMod = r.Modifier == null ? null : RetainerPoolService.NormalizeModifierId(r.Modifier.StringId);
                string rId = r.Item.StringId;
                bool seen = false;
                for (int k = 0; k < i; k++)
                {
                    string kMod = items[k].Modifier == null ? null : RetainerPoolService.NormalizeModifierId(items[k].Modifier.StringId);
                    if (string.Equals(items[k].Item.StringId, rId, StringComparison.Ordinal) && string.Equals(kMod, rMod, StringComparison.Ordinal)) { seen = true; break; }
                }
                if (seen) continue;
                int needed = 0;
                for (int j = 0; j < items.Count; j++)
                {
                    string jMod = items[j].Modifier == null ? null : RetainerPoolService.NormalizeModifierId(items[j].Modifier.StringId);
                    if (string.Equals(items[j].Item.StringId, rId, StringComparison.Ordinal) && string.Equals(jMod, rMod, StringComparison.Ordinal)) needed++;
                }
                int current = RetainerPoolService.GetItemCount(poolKey, rId, rMod);
                if (current > int.MaxValue - needed)
                { reason = string.Format("军械池数量已达上限（{0}）", rId); return false; }
            }
            return true;
        }

        /// <summary>只读预检入口（不改任何状态）：TryRelease 在动名册前先调用。</summary>
        public static bool TryValidateReturnAllToPool(VeteranRecord record, out string reason)
        {
            try
            {
                string poolKey;
                List<ReturnItem> items;
                return TryResolveReturnItems(record, out poolKey, out items, out reason);
            }
            catch (Exception ex)
            {
                reason = "装备校验异常：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 专用安全退回：先验证兵种组与全部装备，再按 ItemId + 归一 ModifierId 精确快照目标池；
        /// 全部条目入池成功后才把 record.RetainerEquipment 换成空列表；任一失败按快照回滚池并原样保留档案槽位。
        /// </summary>
        public static bool TryReturnAllToPool(VeteranRecord record, out string reason)
        {
            RetainerReturnReceipt ignored;
            return TryReturnAllToPool(record, out ignored, out reason);
        }

        internal static bool TryReturnAllToPool(VeteranRecord record, out RetainerReturnReceipt receipt, out string reason)
        {
            receipt = null;
            reason = null;
            string poolKey = null;
            List<RetainerPoolEntry> poolSnapshot = null;
            bool attemptAdd = false;
            List<RetainerEquipSlot> slotsBefore = record == null ? null : record.RetainerEquipment;
            try
            {
                List<ReturnItem> items;
                if (!TryResolveReturnItems(record, out poolKey, out items, out reason)) return false;
                if (items.Count == 0)
                {
                    if (slotsBefore != null && slotsBefore.Count > 0)
                    {
                        var empty = new List<RetainerEquipSlot>();
                        var emptyReceipt = new RetainerReturnReceipt { PoolKey = poolKey, PoolSnapshot = null, SlotsBefore = slotsBefore };
                        record.RetainerEquipment = empty;
                        receipt = emptyReceipt;
                    }
                    return true;
                }
                poolSnapshot = RetainerPoolService.GetEntries(poolKey);
                if (poolSnapshot == null) poolSnapshot = new List<RetainerPoolEntry>();
                for (int i = 0; i < items.Count; i++)
                {
                    ReturnItem r = items[i];
                    attemptAdd = true;
                    if (!RetainerPoolService.AddItemToPool(poolKey, r.Item, r.Modifier, 1))
                    {
                        string rollbackError;
                        bool restored = RestorePoolSnapshot(poolKey, poolSnapshot, out rollbackError);
                        reason = string.Format("装备退回军械池失败（{0}）", r.Item.StringId);
                        if (!restored) reason += "；池回滚未确认：" + (rollbackError ?? "未知原因");
                        MeritModSubModule.LogError("亲兵安全退装备失败：" + reason + (restored ? "（池已恢复，档案原样保留）" : "（池回滚未确认）"), null);
                        return false;
                    }
                }
                // 全部入池成功后才清槽：这里用新列表替换，原列表引用留给失败撤回
                var cleared = new List<RetainerEquipSlot>();
                var newReceipt = new RetainerReturnReceipt { PoolKey = poolKey, PoolSnapshot = poolSnapshot, SlotsBefore = slotsBefore };
                try { MeritDebug.Log(LogTag, string.Format("装备全退组池: 组={0} 退回={1} 失败=0", poolKey, items.Count)); } catch { }
                record.RetainerEquipment = cleared;
                receipt = newReceipt;
                return true;
            }
            catch (Exception ex)
            {
                string rollbackError = null;
                bool restored = true;
                if (attemptAdd && poolKey != null && poolSnapshot != null)
                    restored = RestorePoolSnapshot(poolKey, poolSnapshot, out rollbackError);
                reason = "装备退回异常：" + ex.Message + (restored ? "（装备原样保留）" : "（池回滚未确认：" + (rollbackError ?? "未知原因") + "）");
                MeritModSubModule.LogError("亲兵安全退装备异常" + (restored ? "（已回滚池）" : "（池回滚未确认）"), ex);
                return false;
            }
        }

        /// <summary>撤回一次已成功的 TryReturnAllToPool（仅用其回执）：先按快照把池恢复并校验，再恢复原槽列表引用。</summary>
        internal static bool TryRollbackReturn(VeteranRecord record, RetainerReturnReceipt receipt, out string error)
        {
            error = null;
            if (receipt == null) { error = "缺少退回快照"; return false; }
            if (receipt.PoolSnapshot != null)
            {
                if (!RestorePoolSnapshot(receipt.PoolKey, receipt.PoolSnapshot, out error)) return false;
            }
            if (record != null) record.RetainerEquipment = receipt.SlotsBefore;
            return true;
        }

        private static bool PoolMatchesSnapshot(string poolKey, List<RetainerPoolEntry> snapshot, out string detail)
        {
            detail = null;
            List<RetainerPoolEntry> current = RetainerPoolService.GetEntries(poolKey);
            if (current == null) current = new List<RetainerPoolEntry>();
            for (int i = 0; i < current.Count; i++)
            {
                RetainerPoolEntry c = current[i];
                if (c == null || string.IsNullOrEmpty(c.ItemId) || c.Count <= 0) continue;
                RetainerPoolEntry s = FindPoolEntry(snapshot, c.ItemId, c.ModifierId);
                int expected = s == null ? 0 : s.Count;
                if (expected != c.Count)
                { detail = string.Format("{0}/{1} 期望{2} 实际{3}", c.ItemId, c.ModifierId ?? "-", expected, c.Count); return false; }
            }
            for (int i = 0; i < snapshot.Count; i++)
            {
                RetainerPoolEntry s = snapshot[i];
                if (s == null || string.IsNullOrEmpty(s.ItemId) || s.Count <= 0) continue;
                RetainerPoolEntry c = FindPoolEntry(current, s.ItemId, s.ModifierId);
                int now = c == null ? 0 : c.Count;
                if (now != s.Count)
                { detail = string.Format("{0}/{1} 期望{2} 实际{3}", s.ItemId, s.ModifierId ?? "-", s.Count, now); return false; }
            }
            return true;
        }

        /// <summary>按 ItemId + 归一 ModifierId 的精确快照恢复目标池并回读校验（多退少补，条目顺序无关）。</summary>
        private static bool RestorePoolSnapshot(string poolKey, List<RetainerPoolEntry> snapshot, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(poolKey)) { error = "池键为空"; return false; }
                if (snapshot == null) snapshot = new List<RetainerPoolEntry>();
                List<RetainerPoolEntry> current = RetainerPoolService.GetEntries(poolKey);
                if (current == null) current = new List<RetainerPoolEntry>();
                for (int i = 0; i < current.Count; i++)
                {
                    RetainerPoolEntry c = current[i];
                    if (c == null || string.IsNullOrEmpty(c.ItemId) || c.Count <= 0) continue;
                    RetainerPoolEntry s = FindPoolEntry(snapshot, c.ItemId, c.ModifierId);
                    int desired = s == null ? 0 : s.Count;
                    if (c.Count > desired)
                    {
                        if (!RetainerPoolService.RemoveItemFromPool(poolKey, c.ItemId, c.ModifierId, c.Count - desired))
                        { error = "扣回多余条目失败：" + c.ItemId; return false; }
                    }
                }
                for (int i = 0; i < snapshot.Count; i++)
                {
                    RetainerPoolEntry s = snapshot[i];
                    if (s == null || string.IsNullOrEmpty(s.ItemId) || s.Count <= 0) continue;
                    int now = RetainerPoolService.GetItemCount(poolKey, s.ItemId, s.ModifierId);
                    if (now >= s.Count) continue;
                    ItemObject item = RetainerPoolService.GetItemObject(s.ItemId);
                    string modId = RetainerPoolService.NormalizeModifierId(s.ModifierId);
                    ItemModifier modifier = modId == null ? null : RetainerPoolService.GetItemModifier(modId);
                    if (item == null || (modId != null && modifier == null)) { error = "快照条目无法解析：" + s.ItemId; return false; }
                    if (!RetainerPoolService.AddItemToPool(poolKey, item, modifier, s.Count - now))
                    { error = "补回快照条目失败：" + s.ItemId; return false; }
                }
                if (!PoolMatchesSnapshot(poolKey, snapshot, out error))
                { error = "恢复后校验不符：" + (error ?? "未知原因"); return false; }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>单槽锁定/解锁（只影响自动随机；空槽不能锁定）。</summary>
        public static bool SetSlotLocked(VeteranRecord record, EquipmentIndex slot, bool locked, out string reason)
        {
            return SetSlotLocked(record, (int)slot, locked, out reason);
        }

        public static bool SetSlotLocked(VeteranRecord record, int slot, bool locked, out string reason)
        {
            reason = null;
            try
            {
                if (!IsActiveRetainerRecord(record)) { reason = "该士兵不在亲兵编制中"; return false; }
                if (!IsValidSlot(slot)) { reason = "槽位无效"; return false; }
                List<RetainerEquipSlot> slots = EnsureSlots(record);
                RetainerEquipSlot entry = FindSlot(slots, slot);
                if (entry == null || string.IsNullOrEmpty(entry.ItemId)) { reason = "该槽没有装备，不能设置锁定"; return false; }
                entry.Locked = locked;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵装备锁定切换异常", ex);
                reason = "锁定切换异常";
                return false;
            }
        }

        /// <summary>
        /// 手动从池指定一件装备到某槽：忽略物品种类禁用（禁用只挡随机），旧装备（可解析时）回池，成功写入 Locked=true。
        /// </summary>
        public static bool TryAssignItemToSlot(VeteranRecord record, EquipmentIndex slot, ItemObject item, ItemModifier modifier, out string reason)
        {
            reason = null;
            if (item == null) { reason = "物品无效"; return false; }
            bool changed;
            return TrySwapCore(record, (int)slot, item, modifier, true, false, out changed, out reason);
        }

        public static bool TryAssignItemToSlot(VeteranRecord record, int slot, ItemObject item, ItemModifier modifier, out string reason)
        {
            return TryAssignItemToSlot(record, (EquipmentIndex)slot, item, modifier, out reason);
        }

        /// <summary>按池条目（StringId）手动指定到槽。</summary>
        public static bool TryAssignPoolEntryToSlot(VeteranRecord record, EquipmentIndex slot, RetainerPoolEntry entry, out string reason)
        {
            reason = null;
            if (entry == null) { reason = "池条目无效"; return false; }
            bool changed;
            return TrySwapSlotWithPoolEntry(record, (int)slot, entry.ItemId, entry.ModifierId, true, false, out changed, out reason);
        }

        /// <summary>
        /// 卸下某槽回所属兵种组池：要求物品/修饰可解析且回池成功；成功才移除槽。
        /// </summary>
        public static bool TryUnequipSlotToPool(VeteranRecord record, EquipmentIndex slot, out string reason)
        {
            return TryUnequipSlotToPool(record, (int)slot, out reason);
        }

        public static bool TryUnequipSlotToPool(VeteranRecord record, int slot, out string reason)
        {
            reason = null;
            try
            {
                if (!IsActiveRetainerRecord(record)) { reason = "该士兵不在亲兵编制中"; return false; }
                string role = RetainerGroupService.GetEffectiveSquadId(record);   // 池按子组（默认子组兜底）
                if (role == null) { reason = "兵种组无效"; return false; }
                if (!IsValidSlot(slot)) { reason = "槽位无效"; return false; }
                List<RetainerEquipSlot> slots = EnsureSlots(record);
                RetainerEquipSlot entry = FindSlot(slots, slot);
                if (entry == null || string.IsNullOrEmpty(entry.ItemId)) { reason = "该槽没有装备"; return false; }
                ItemObject item = RetainerPoolService.GetItemObject(entry.ItemId);
                if (item == null) { reason = "物品不存在（无法回池）"; return false; }
                string modId = RetainerPoolService.NormalizeModifierId(entry.ModifierId);
                ItemModifier modifier = modId == null ? null : RetainerPoolService.GetItemModifier(modId);
                if (modId != null && modifier == null) { reason = "物品修饰不存在（无法回池）"; return false; }
                if (!RetainerPoolService.AddItemToPool(role, item, modifier, 1)) { reason = "回池失败"; return false; }
                RemoveSlotEntry(slots, slot);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵卸下装备异常", ex);
                reason = "卸下装备异常";
                return false;
            }
        }

        /// <summary>
        /// 把手动/方案换装统一走这里：新物品从角色所属组池扣 1，旧物品（可解析时）回池；
        /// 任一校验/回池失败都恢复原状态。调用者已给出 ItemObject/ItemModifier；本方法不查禁用除非 respectDisabled=true。
        /// </summary>
        private static bool TrySwapCore(VeteranRecord record, int slot, ItemObject newItem, ItemModifier newModifier, bool lockSlot, bool respectDisabled, out bool changed, out string reason)
        {
            changed = false;
            reason = null;
            try
            {
                if (!IsActiveRetainerRecord(record)) { reason = "该士兵不在亲兵编制中"; return false; }
                string role = RetainerGroupService.GetEffectiveSquadId(record);   // 池按子组（默认子组兜底）
                if (role == null) { reason = "兵种组无效"; return false; }
                if (!IsValidSlot(slot)) { reason = "槽位无效"; return false; }
                if (newItem == null || string.IsNullOrEmpty(newItem.StringId)) { reason = "物品无效"; return false; }
                EquipmentIndex eqSlot = (EquipmentIndex)slot;
                if (!Equipment.IsItemFitsToSlot(eqSlot, newItem)) { reason = "物品不适合该槽位"; return false; }
                if (respectDisabled && RetainerPoolService.IsItemTypeDisabled(role, newItem.ItemType)) { reason = "该物品种类已在本组池禁用"; return false; }
                string newId = newItem.StringId;
                string newModId = NormalizeModifierId(newModifier);
                List<RetainerEquipSlot> slots = EnsureSlots(record);
                RetainerEquipSlot current = FindSlot(slots, slot);
                if (current != null && !string.IsNullOrEmpty(current.ItemId)
                    && string.Equals(current.ItemId, newId, StringComparison.Ordinal)
                    && string.Equals(RetainerPoolService.NormalizeModifierId(current.ModifierId), newModId, StringComparison.Ordinal))
                {
                    if (lockSlot && !current.Locked) { current.Locked = true; changed = true; }
                    return true;
                }
                if (!RetainerPoolService.HasEnough(role, newId, newModId, 1)) { reason = "军械池中该物品库存不足"; return false; }
                // 旧装备：能解析才回池；解析失败只记日志并跳过回池（避免旧坏数据挡住换装）
                ItemObject oldItem = null;
                ItemModifier oldModifier = null;
                bool hasReturnableOld = false;
                if (current != null && !string.IsNullOrEmpty(current.ItemId))
                {
                    oldItem = RetainerPoolService.GetItemObject(current.ItemId);
                    string oldModId = RetainerPoolService.NormalizeModifierId(current.ModifierId);
                    oldModifier = oldModId == null ? null : RetainerPoolService.GetItemModifier(oldModId);
                    hasReturnableOld = oldItem != null && (oldModId == null || oldModifier != null);
                    if (!hasReturnableOld)
                        MeritDebug.Log(LogTag, string.Format("换装：旧槽{0}物品/修饰无法解析，跳过回池（{1}）", slot, current.ItemId));
                }
                if (!RetainerPoolService.RemoveItemFromPool(role, newId, newModId, 1)) { reason = "军械池中该物品库存不足"; return false; }
                if (hasReturnableOld)
                {
                    if (!RetainerPoolService.AddItemToPool(role, oldItem, oldModifier, 1))
                    {
                        RetainerPoolService.AddItemToPool(role, newItem, newModifier, 1);
                        reason = "旧装备回池失败（已回滚）";
                        return false;
                    }
                }
                SetSlotEntry(slots, slot, newId, newModId, lockSlot);
                changed = true;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵换装异常", ex);
                reason = "换装异常";
                return false;
            }
        }

        /// <summary>
        /// 按池条目的 itemId/modifierId 换装（方案套用入口）：解析物品/修饰 → 调 TrySwapCore。
        /// 池中无货/物品或修饰不存在时返回 false 且不动原槽（供方案跳过）。
        /// </summary>
        internal static bool TrySwapSlotWithPoolEntry(VeteranRecord record, int slot, string itemId, string modifierId, bool lockSlot, bool respectDisabled, out bool changed, out string reason)
        {
            changed = false;
            reason = null;
            if (string.IsNullOrEmpty(itemId)) { reason = "物品无效"; return false; }
            ItemObject item = RetainerPoolService.GetItemObject(itemId);
            if (item == null) { reason = "物品不存在"; return false; }
            string modId = RetainerPoolService.NormalizeModifierId(modifierId);
            ItemModifier modifier = modId == null ? null : RetainerPoolService.GetItemModifier(modId);
            if (modId != null && modifier == null) { reason = "物品修饰不存在"; return false; }
            return TrySwapCore(record, slot, item, modifier, lockSlot, respectDisabled, out changed, out reason);
        }

        private static int CountOccupiedSlots(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return 0;
            int n = 0;
            for (int i = 0; i < record.RetainerEquipment.Count; i++)
            {
                RetainerEquipSlot s = record.RetainerEquipment[i];
                if (s != null && !string.IsNullOrEmpty(s.ItemId)) n++;
            }
            return n;
        }

        /// <summary>一键卸下：指定兵种组内所有在役亲兵的装备回各自组池（返回实际退回的条目数；失败者保持原样且不计入）。</summary>
        public static int ReturnAllToPoolForRole(string roleId)
        {
            try
            {
                string role = RetainerPoolService.NormalizeRole(roleId);
                if (role == null) return 0;
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) return 0;
                int total = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (r == null || !RetainerService.IsActiveRetainer(r)) continue;
                    if (!string.Equals(RetainerPoolService.NormalizeRole(r.RetainerRole), role, StringComparison.Ordinal)) continue;
                    int occupied = CountOccupiedSlots(r);
                    string failReason;
                    if (TryReturnAllToPool(r, out failReason)) total += occupied;
                    else MeritModSubModule.LogError("亲兵一键卸下：一名亲兵的装备未退回（" + (r.InstanceId ?? "?") + "）：" + (failReason ?? "未知原因"), null);
                }
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵一键卸下（组）异常", ex);
                return 0;
            }
        }

        /// <summary>一键卸下：某子组的在役亲兵装备全退回各自子组池（默认子组含未显式分组的该兵种亲兵）。</summary>
        public static int ReturnAllToPoolForSquad(string squadId)
        {
            try
            {
                List<VeteranRecord> list = RetainerGroupService.GetSquadMembers(squadId);
                if (list == null) return 0;
                int total = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (r == null || !RetainerService.IsActiveRetainer(r)) continue;
                    int occupied = CountOccupiedSlots(r);
                    string failReason;
                    if (TryReturnAllToPool(r, out failReason)) total += occupied;
                    else MeritModSubModule.LogError("亲兵一键卸下：一名亲兵的装备未退回（" + (r.InstanceId ?? "?") + "）：" + (failReason ?? "未知原因"), null);
                }
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵一键卸下（子组）异常", ex);
                return 0;
            }
        }

        /// <summary>一键卸下：全部在役亲兵（不区分兵种组）。</summary>
        public static int ReturnAllToPoolForAll()
        {
            try
            {
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) return 0;
                int total = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (r == null || !RetainerService.IsActiveRetainer(r)) continue;
                    int occupied = CountOccupiedSlots(r);
                    string failReason;
                    if (TryReturnAllToPool(r, out failReason)) total += occupied;
                    else MeritModSubModule.LogError("亲兵一键卸下：一名亲兵的装备未退回（" + (r.InstanceId ?? "?") + "）：" + (failReason ?? "未知原因"), null);
                }
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵一键卸下（全员）异常", ex);
                return 0;
            }
        }
    }
}
