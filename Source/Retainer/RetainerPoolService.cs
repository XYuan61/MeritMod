using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 四兵种组军械池（ 方案 §5.4）。
    /// · 四个池按 RetainerConstants.RoleIds 固定存在；池是玩家库存，条目 {ItemId, ModifierId, Count} 可合并。
    /// · 每池维护一份「按物品种类」禁用列表：只影响随机配装（RetainerEquipmentService 随机路径），不挡手动指定/方案。
    /// · 玩家背包 ↔ 池子双向转移直接操作原生 ItemRoster（保留 ItemModifier 与数量；本服务不做卖出）。
    /// · 独立存档键 Merit_RetainerPools：一行一个兵种组的 JSON；旧档无键/空列表 = 四池为空。
    /// 所有修改先校验再落状态；失败返回 false 并给 out reason（或记日志），绝不半途扣库存。
    /// </summary>
    public static class RetainerPoolService
    {
        public const string SaveKey = "Merit_RetainerPools";
        private const string LogTag = "亲兵军械";

        private sealed class RolePool
        {
            public readonly List<RetainerPoolEntry> Entries = new List<RetainerPoolEntry>();
            /// <summary>ItemObject.ItemTypeEnum.ToString() 集合（忽略大小写，读旧档字符串时安全）。</summary>
            public readonly HashSet<string> DisabledTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Dictionary<string, RolePool> _pools = new Dictionary<string, RolePool>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _sync = new object();
        private static bool _loadedOnce;

        static RetainerPoolService()
        {
            EnsureInitializedLocked();
        }

        private static void EnsureInitializedLocked()
        {
            if (RetainerConstants.RoleIds == null) return;
            // 每个子组（含每始祖兵种组的默认子组）一份池；默认子组 id 先补上，再补已有 squad
            try
            {
                for (int i = 0; i < RetainerConstants.RoleIds.Length; i++)
                {
                    string def = RetainerGroupService.DefaultSquadIdForRole(RetainerConstants.RoleIds[i]);
                    if (!string.IsNullOrEmpty(def) && !_pools.ContainsKey(def)) _pools[def] = new RolePool();
                }
                List<RetainerSquad> squads = RetainerGroupService.GetSquads();
                if (squads != null)
                {
                    for (int i = 0; i < squads.Count; i++)
                    {
                        RetainerSquad sq = squads[i];
                        if (sq != null && !string.IsNullOrEmpty(sq.Id) && !_pools.ContainsKey(sq.Id)) _pools[sq.Id] = new RolePool();
                    }
                }
            }
            catch { }
        }

        /// <summary>池键归一：① 合法子组 id（含默认子组）原样返回；② 旧调用/旧档传兵种组 id（infantry 等）→ 归到该组的默认子组池；非法返回 null。</summary>
        public static string NormalizePoolKey(string squadIdOrRoleId)
        {
            if (string.IsNullOrEmpty(squadIdOrRoleId)) return null;
            string t = squadIdOrRoleId.Trim();
            if (t.Length == 0) return null;
            try { if (RetainerGroupService.GetSquad(t) != null) return t; } catch { }
            string role = NormalizeRole(t);
            if (role != null)
            {
                try { string def = RetainerGroupService.DefaultSquadIdForRole(role); if (!string.IsNullOrEmpty(def)) return def; } catch { }
            }
            return null;
        }

        private static RolePool GetPoolLocked(string key)
        {
            string poolKey = NormalizePoolKey(key);
            if (poolKey == null) return null;
            EnsureInitializedLocked();
            RolePool pool;
            if (!_pools.TryGetValue(poolKey, out pool)) { pool = new RolePool(); _pools[poolKey] = pool; }
            return pool;
        }

        /// <summary>把外部传入的兵种组 id 归一成 RetainerConstants.RoleIds 里的规范值；非法返回 null。</summary>
        public static string NormalizeRole(string roleId)
        {
            try
            {
                if (string.IsNullOrEmpty(roleId) || RetainerConstants.RoleIds == null) return null;
                string trimmed = roleId.Trim();
                if (trimmed.Length == 0) return null;
                for (int i = 0; i < RetainerConstants.RoleIds.Length; i++)
                {
                    string role = RetainerConstants.RoleIds[i];
                    if (string.Equals(role, trimmed, StringComparison.OrdinalIgnoreCase)) return role;
                }
            }
            catch { }
            return null;
        }

        public static bool IsValidRole(string roleId) => NormalizeRole(roleId) != null;

        public static string NormalizeModifierId(string modifierId)
        {
            if (string.IsNullOrEmpty(modifierId)) return null;
            string t = modifierId.Trim();
            return t.Length == 0 ? null : t;
        }

        private static RetainerPoolEntry CloneEntry(RetainerPoolEntry e)
        {
            return e == null ? null : new RetainerPoolEntry { ItemId = e.ItemId, ModifierId = NormalizeModifierId(e.ModifierId), Count = e.Count };
        }

        private static RetainerPoolEntry FindEntry(RolePool pool, string itemId, string modifierId)
        {
            if (pool == null || string.IsNullOrEmpty(itemId)) return null;
            string mod = NormalizeModifierId(modifierId);
            for (int i = 0; i < pool.Entries.Count; i++)
            {
                RetainerPoolEntry e = pool.Entries[i];
                if (e == null || string.IsNullOrEmpty(e.ItemId)) continue;
                if (string.Equals(e.ItemId, itemId, StringComparison.Ordinal) && string.Equals(NormalizeModifierId(e.ModifierId), mod, StringComparison.Ordinal))
                    return e;
            }
            return null;
        }

        private static bool IsTypeDisabledInternal(RolePool pool, ItemObject.ItemTypeEnum itemType)
        {
            if (pool == null) return false;
            string name = itemType.ToString();
            return pool.DisabledTypes != null && pool.DisabledTypes.Contains(name);
        }

        private static bool AddEntryLocked(RolePool pool, string itemId, string modifierId, int count)
        {
            if (pool == null || string.IsNullOrEmpty(itemId) || count <= 0) return false;
            string mod = NormalizeModifierId(modifierId);
            RetainerPoolEntry entry = FindEntry(pool, itemId, mod);
            if (entry == null)
            {
                pool.Entries.Add(new RetainerPoolEntry { ItemId = itemId, ModifierId = mod, Count = count });
                return true;
            }
            if (entry.Count > int.MaxValue - count) return false;
            entry.Count += count;
            return true;
        }

        /// <summary>把物品加入指定兵种组池（lead 的 RetainerService 入编调用；可空 modifier）。</summary>
        public static bool AddItemToPool(string roleId, ItemObject item, ItemModifier modifier, int count)
        {
            try
            {
                if (count <= 0) return false;
                string role = NormalizePoolKey(roleId);
                if (role == null || item == null || string.IsNullOrEmpty(item.StringId)) return false;
                string modId = modifier == null ? null : NormalizeModifierId(modifier.StringId);
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(role);
                    if (pool == null) return false;
                    return AddEntryLocked(pool, item.StringId, modId, count);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池加入异常", ex);
                return false;
            }
        }

        /// <summary>按 StringId 从池中扣减；数量不足/条目不存在直接 false，不产生部分扣减。</summary>
        public static bool RemoveItemFromPool(string roleId, string itemId, string modifierId, int count)
        {
            try
            {
                if (count <= 0 || string.IsNullOrEmpty(itemId)) return false;
                string role = NormalizePoolKey(roleId);
                if (role == null) return false;
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(role);
                    if (pool == null) return false;
                    RetainerPoolEntry entry = FindEntry(pool, itemId, modifierId);
                    if (entry == null || entry.Count < count) return false;
                    entry.Count -= count;
                    if (entry.Count <= 0) pool.Entries.Remove(entry);
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池扣减异常", ex);
                return false;
            }
        }

        public static bool RemoveItemFromPool(string roleId, ItemObject item, ItemModifier modifier, int count)
        {
            if (item == null) return false;
            return RemoveItemFromPool(roleId, item.StringId, modifier == null ? null : modifier.StringId, count);
        }

        public static bool HasEnough(string roleId, string itemId, string modifierId, int count)
        {
            if (count <= 0 || string.IsNullOrEmpty(itemId)) return false;
            lock (_sync)
            {
                RolePool pool = GetPoolLocked(roleId);
                if (pool == null) return false;
                RetainerPoolEntry entry = FindEntry(pool, itemId, modifierId);
                return entry != null && entry.Count >= count;
            }
        }

        public static int GetItemCount(string roleId, string itemId, string modifierId)
        {
            try
            {
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return 0;
                    RetainerPoolEntry entry = FindEntry(pool, itemId, modifierId);
                    return entry == null ? 0 : entry.Count;
                }
            }
            catch { return 0; }
        }

        public static int GetTotalCount(string roleId)
        {
            try
            {
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return 0;
                    int total = 0;
                    for (int i = 0; i < pool.Entries.Count; i++)
                    {
                        RetainerPoolEntry e = pool.Entries[i];
                        if (e != null && e.Count > 0 && !string.IsNullOrEmpty(e.ItemId)) total += e.Count;
                    }
                    return total;
                }
            }
            catch { return 0; }
        }

        /// <summary>取某组池条目快照（展示/存档用；调用方修改副本不影响池）。</summary>
        public static List<RetainerPoolEntry> GetEntries(string roleId)
        {
            try
            {
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return new List<RetainerPoolEntry>();
                    return pool.Entries.Where(e => e != null && !string.IsNullOrEmpty(e.ItemId) && e.Count > 0).Select(CloneEntry).ToList();
                }
            }
            catch { return new List<RetainerPoolEntry>(); }
        }

        /// <summary>
        /// 可参与随机/查询的条目：物品可解析、Count > 0；includeDisabled=false 时按该池禁用种类过滤。
        /// 注意：禁用只影响随机；手动指定/方案请走 ignoreDisabled 或自行解析条目。
        /// </summary>
        public static List<RetainerPoolEntry> GetEligibleEntries(string roleId, bool includeDisabled = false)
        {
            try
            {
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return new List<RetainerPoolEntry>();
                    var result = new List<RetainerPoolEntry>();
                    for (int i = 0; i < pool.Entries.Count; i++)
                    {
                        RetainerPoolEntry e = pool.Entries[i];
                        if (e == null || string.IsNullOrEmpty(e.ItemId) || e.Count <= 0) continue;
                        ItemObject item = GetItemObject(e.ItemId);
                        if (item == null) continue;
                        if (!includeDisabled && IsTypeDisabledInternal(pool, item.ItemType)) continue;
                        result.Add(CloneEntry(e));
                    }
                    return result;
                }
            }
            catch { return new List<RetainerPoolEntry>(); }
        }

        /// <summary>返回该组池当前可参与随机（未禁用且可解析）的物品种类清单。</summary>
        public static List<ItemObject.ItemTypeEnum> GetEligibleItemTypes(string roleId)
        {
            try
            {
                var types = new List<ItemObject.ItemTypeEnum>();
                List<RetainerPoolEntry> entries = GetEligibleEntries(roleId, false);
                for (int i = 0; i < entries.Count; i++)
                {
                    ItemObject item = GetItemObject(entries[i].ItemId);
                    if (item != null && !types.Contains(item.ItemType)) types.Add(item.ItemType);
                }
                return types;
            }
            catch { return new List<ItemObject.ItemTypeEnum>(); }
        }

        /// <summary>按物品种类返回禁用名单（名称字符串，排序稳定，供 UI 打勾）。</summary>
        public static List<string> GetDisabledItemTypes(string roleId)
        {
            try
            {
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return new List<string>();
                    return pool.DisabledTypes.OrderBy(x => x, StringComparer.Ordinal).ToList();
                }
            }
            catch { return new List<string>(); }
        }

        public static bool IsItemTypeDisabled(string roleId, ItemObject.ItemTypeEnum itemType)
        {
            if (itemType == ItemObject.ItemTypeEnum.Invalid) return false;
            lock (_sync)
            {
                RolePool pool = GetPoolLocked(roleId);
                return IsTypeDisabledInternal(pool, itemType);
            }
        }

        public static bool IsItemTypeDisabled(string roleId, ItemObject item)
        {
            return item != null && IsItemTypeDisabled(roleId, item.ItemType);
        }

        /// <summary>设置某兵种组池的物品种类禁用开关；只影响随机，不挡手动指定。</summary>
        public static bool SetItemTypeDisabled(string roleId, ItemObject.ItemTypeEnum itemType, bool disabled)
        {
            try
            {
                if (itemType == ItemObject.ItemTypeEnum.Invalid || !Enum.IsDefined(typeof(ItemObject.ItemTypeEnum), itemType)) return false;
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(roleId);
                    if (pool == null) return false;
                    string name = itemType.ToString();
                    if (disabled) pool.DisabledTypes.Add(name);
                    else pool.DisabledTypes.Remove(name);
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池禁用切换异常", ex);
                return false;
            }
        }

        /// <summary>切换禁用并返回切换后的状态；失败返回 null。</summary>
        public static bool? ToggleItemTypeDisabled(string roleId, ItemObject.ItemTypeEnum itemType)
        {
            bool current = IsItemTypeDisabled(roleId, itemType);
            if (!SetItemTypeDisabled(roleId, itemType, !current)) return null;
            return !current;
        }

        /// <summary>按 StringId 解析物品（找不到返回 null，不抛）。</summary>
        public static ItemObject GetItemObject(string itemId)
        {
            try
            {
                if (string.IsNullOrEmpty(itemId) || MBObjectManager.Instance == null) return null;
                return MBObjectManager.Instance.GetObject<ItemObject>(itemId);
            }
            catch { return null; }
        }

        public static ItemModifier GetItemModifier(string modifierId)
        {
            try
            {
                string mod = NormalizeModifierId(modifierId);
                if (mod == null || MBObjectManager.Instance == null) return null;
                return MBObjectManager.Instance.GetObject<ItemModifier>(mod);
            }
            catch { return null; }
        }

        /// <summary>把池条目解析成运行时对象；ModifierId 非空却找不到对应 ItemModifier 时返回 false（避免装出不同物品）。</summary>
        public static bool TryResolveEntry(RetainerPoolEntry entry, out ItemObject item, out ItemModifier modifier)
        {
            item = null;
            modifier = null;
            if (entry == null || string.IsNullOrEmpty(entry.ItemId)) return false;
            item = GetItemObject(entry.ItemId);
            if (item == null) return false;
            string modId = NormalizeModifierId(entry.ModifierId);
            if (modId != null)
            {
                modifier = GetItemModifier(modId);
                if (modifier == null) return false;
            }
            return true;
        }

        /// <summary>玩家背包 → 指定组池：按原生 ItemRoster 实际条目校验并转移（保留 modifier/数量）。</summary>
        public static bool TryDepositFromInventory(string roleId, EquipmentElement element, int count, out string reason)
        {
            reason = null;
            try
            {
                string role = NormalizePoolKey(roleId);
                if (role == null) { reason = "兵种组无效"; return false; }
                if (count <= 0) { reason = "转移数量必须大于 0"; return false; }
                if (element.Item == null || string.IsNullOrEmpty(element.Item.StringId)) { reason = "物品无效"; return false; }
                MobileParty main = MobileParty.MainParty;
                ItemRoster inv = main == null ? null : main.ItemRoster;
                if (inv == null) { reason = "找不到玩家背包"; return false; }
                int idx = inv.FindIndexOfElement(element);
                if (idx < 0 || idx >= inv.Count || inv.GetElementNumber(idx) < count) { reason = "背包里该物品数量不足"; return false; }
                // 先拿到 roster 里的真实元素（含实际 modifier），再扣背包后入池；入池失败回滚。
                EquipmentElement actual = inv.GetElementCopyAtIndex(idx).EquipmentElement;
                if (actual.Item == null || string.IsNullOrEmpty(actual.Item.StringId)) { reason = "物品无效"; return false; }
                // 先检查池能否接受（避免数量溢出后才失败）；这里用只校验不改状态的辅助：按长期累加仍在 int 内即可。
                lock (_sync)
                {
                    RolePool pool = GetPoolLocked(role);
                    if (pool == null) { reason = "兵种组无效"; return false; }
                    RetainerPoolEntry entry = FindEntry(pool, actual.Item.StringId, actual.ItemModifier == null ? null : actual.ItemModifier.StringId);
                    if (entry != null && entry.Count > int.MaxValue - count) { reason = "军械池数量已达上限"; return false; }
                    inv.AddToCounts(actual, -count);
                    if (!AddEntryLocked(pool, actual.Item.StringId, actual.ItemModifier == null ? null : actual.ItemModifier.StringId, count))
                    {
                        inv.AddToCounts(actual, count);
                        reason = "加入军械池失败";
                        return false;
                    }
                }
                MeritDebug.Log(LogTag, string.Format("背包入池: 组={0} 物品={1} 修饰={2} 数量={3}", role, actual.Item.StringId, actual.ItemModifier == null ? "-" : actual.ItemModifier.StringId, count));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池·背包入池异常", ex);
                reason = "入池异常";
                return false;
            }
        }

        public static bool TryDepositFromInventory(string roleId, ItemObject item, ItemModifier modifier, int count, out string reason)
        {
            if (item == null) { reason = "物品无效"; return false; }
            return TryDepositFromInventory(roleId, new EquipmentElement(item, modifier), count, out reason);
        }

        /// <summary>指定组池 → 玩家背包：先校验池库存，移除后放入背包；加入背包异常时回池。</summary>
        public static bool TryWithdrawToInventory(string roleId, string itemId, string modifierId, int count, out string reason)
        {
            reason = null;
            try
            {
                string role = NormalizePoolKey(roleId);
                if (role == null) { reason = "兵种组无效"; return false; }
                if (count <= 0) { reason = "转移数量必须大于 0"; return false; }
                if (string.IsNullOrEmpty(itemId)) { reason = "物品无效"; return false; }
                string modId = NormalizeModifierId(modifierId);
                ItemObject item = GetItemObject(itemId);
                if (item == null) { reason = "物品不存在（可能来自已卸载的内容）"; return false; }
                ItemModifier modifier = null;
                if (modId != null)
                {
                    modifier = GetItemModifier(modId);
                    if (modifier == null) { reason = "物品修饰不存在"; return false; }
                }
                MobileParty main = MobileParty.MainParty;
                ItemRoster inv = main == null ? null : main.ItemRoster;
                if (inv == null) { reason = "找不到玩家背包"; return false; }
                EquipmentElement element = new EquipmentElement(item, modifier);
                if (!RemoveItemFromPool(role, itemId, modId, count)) { reason = "军械池库存不足"; return false; }
                try
                {
                    inv.AddToCounts(element, count);
                }
                catch (Exception iex)
                {
                    try { AddItemToPool(role, item, modifier, count); } catch { }
                    MeritModSubModule.LogError("亲兵军械池·放入背包异常（已回滚）", iex);
                    reason = "放入背包失败";
                    return false;
                }
                MeritDebug.Log(LogTag, string.Format("池出背包: 组={0} 物品={1} 修饰={2} 数量={3}", role, itemId, modId ?? "-", count));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池·出池异常", ex);
                reason = "出池异常";
                return false;
            }
        }

        public static bool TryWithdrawToInventory(string roleId, ItemObject item, ItemModifier modifier, int count, out string reason)
        {
            if (item == null) { reason = "物品无效"; return false; }
            return TryWithdrawToInventory(roleId, item.StringId, modifier == null ? null : modifier.StringId, count, out reason);
        }

        /// <summary>存档：每兵种组一行 JSON；旧档无键时 lead 侧传入 null/空列表即可。</summary>
        public static List<string> SaveToStrings()
        {
            var result = new List<string>();
            try
            {
                lock (_sync)
                {
                    EnsureInitializedLocked();
                    foreach (RetainerSquad sq in RetainerGroupService.GetSquads())
                    {
                        if (sq == null || string.IsNullOrEmpty(sq.Id)) continue;
                        RolePool pool = GetPoolLocked(sq.Id);
                        if (pool == null) continue;
                        var record = new RetainerPoolSaveRecord
                        {
                            RoleId = sq.Id,
                            Entries = pool.Entries.Where(e => e != null && !string.IsNullOrEmpty(e.ItemId) && e.Count > 0)
                                .Select(e => new RetainerPoolEntry { ItemId = e.ItemId, ModifierId = NormalizeModifierId(e.ModifierId), Count = e.Count }).ToList(),
                            DisabledItemTypes = pool.DisabledTypes.OrderBy(x => x, StringComparer.Ordinal).ToList()
                        };
                        result.Add(JsonConvert.SerializeObject(record, Formatting.None));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池.SaveToStrings异常", ex);
            }
            return result;
        }

        /// <summary>读档：先清空再逐行 JSON 恢复；损坏/未知角色/非法条目跳过并记日志，绝不抛。</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            try
            {
                lock (_sync)
                {
                    EnsureInitializedLocked();
                    foreach (RolePool p in _pools.Values) { p.Entries.Clear(); p.DisabledTypes.Clear(); }
                    if (strings == null) return;
                    for (int i = 0; i < strings.Count; i++)
                    {
                        string s = strings[i];
                        if (string.IsNullOrEmpty(s)) continue;
                        try
                        {
                            RetainerPoolSaveRecord record = JsonConvert.DeserializeObject<RetainerPoolSaveRecord>(s);
                            if (record == null) continue;
                            string poolKey = NormalizePoolKey(record.RoleId);
                            if (poolKey == null) continue;
                            RolePool pool = GetPoolLocked(poolKey);
                            if (pool == null) continue;
                            if (record.Entries != null)
                            {
                                for (int j = 0; j < record.Entries.Count; j++)
                                {
                                    RetainerPoolEntry e = record.Entries[j];
                                    if (e == null || string.IsNullOrEmpty(e.ItemId) || e.Count <= 0) continue;
                                    if (!AddEntryLocked(pool, e.ItemId, e.ModifierId, e.Count))
                                        MeritModSubModule.LogError("亲兵军械池读档条目数量溢出，已跳过", null);
                                }
                            }
                            if (record.DisabledItemTypes != null)
                            {
                                for (int j = 0; j < record.DisabledItemTypes.Count; j++)
                                {
                                    string name = record.DisabledItemTypes[j];
                                    if (string.IsNullOrEmpty(name)) continue;
                                    ItemObject.ItemTypeEnum type;
                                    if (Enum.TryParse(name, true, out type) && type != ItemObject.ItemTypeEnum.Invalid)
                                        pool.DisabledTypes.Add(type.ToString());
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            MeritModSubModule.LogError("亲兵军械池读档单行异常（已跳过）", ex);
                        }
                    }
                    _loadedOnce = true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池.LoadFromStrings异常", ex);
            }
        }

        /// <summary>清空四池（条目与禁用）；新战役/切档清理用；不清常量角色定义。</summary>
        public static void ClearAll()
        {
            try
            {
                lock (_sync)
                {
                    EnsureInitializedLocked();
                    foreach (RolePool p in _pools.Values) { p.Entries.Clear(); p.DisabledTypes.Clear(); }
                    _loadedOnce = false;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵军械池.ClearAll异常", ex);
            }
        }

        /// <summary>启动/自检用：当前活跃缓存是否已加载（仅供参考）。</summary>
        public static bool LoadedOnce => _loadedOnce;
    }
}
