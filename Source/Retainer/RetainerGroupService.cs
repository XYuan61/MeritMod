using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 兵种组与小组编组服务（ 方案 §5.1 / §5.4）。
    /// · 四大兵种组 = 固定 RetainerConstants.RoleIds（infantry / archer / cavalry / horse_archer），不落盘。
    /// · 组内小组（只一层）{Id, Name, Role}，独立存档键 Merit_RetainerSquads；成员关系挂 VeteranRecord.RetainerGroupId。
    /// · 移动成员/换组只改 VeteranRecord.RetainerRole 与 RetainerGroupId，不动 RetainerEquipment、熟练度、装备池。
    /// · 默认组按原兵种原生编队（CharacterObject.GetFormationClass → 四大 FormationClass；v1.5.7 已核）。
    /// </summary>
    public static class RetainerGroupService
    {
        public const string SaveKey = "Merit_RetainerSquads";
        private const string LogTag = "亲兵编组";
        private const int MaxNameLength = 40;

        private static List<RetainerSquad> _squads = new List<RetainerSquad>();
        private static readonly object _sync = new object();

        /// <summary>四大兵种组的固定顺序（副本）。</summary>
        public static string[] GetRoleIds()
        {
            return RetainerConstants.RoleIds == null ? new string[0] : (string[])RetainerConstants.RoleIds.Clone();
        }

        /// <summary>本地兵种组归一（不依赖 RetainerPoolService，避免静态构造互相触发）；非法返回 null。</summary>
        public static string NormalizeRoleId(string roleId)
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

        /// <summary>默认子组 id 前缀：四个始祖兵种组各自带一个默认子组（如「步兵1」），可改名、不可删，军械库池按子组存。</summary>
        public const string DefaultSquadIdPrefix = "sq_default_";

        /// <summary>某始祖兵种组的默认子组 id（固定 = sq_default_{role}）。</summary>
        public static string DefaultSquadIdForRole(string roleId)
        {
            string role = NormalizeRoleId(roleId);
            return role == null ? null : DefaultSquadIdPrefix + role;
        }

        public static bool IsDefaultSquadId(string squadId)
        {
            return !string.IsNullOrEmpty(squadId) && squadId.StartsWith(DefaultSquadIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>确保四个始祖兵种组各有默认子组（旧档/新战役/清档后）：无则建，默认名「{兵种}1」。幂等。</summary>
        public static void EnsureDefaultSquads()
        {
            try
            {
                lock (_sync)
                {
                    string[] roles = RetainerConstants.RoleIds;
                    if (roles == null) return;
                    for (int i = 0; i < roles.Length; i++)
                    {
                        string role = NormalizeRoleId(roles[i]);
                        if (role == null) continue;
                        string id = DefaultSquadIdForRole(role);
                        if (FindLocked(id) != null) continue;
                        _squads.Add(new RetainerSquad { Id = id, Name = NormalizeName(GetRoleDisplayName(role) + "1", role + "1"), Role = role });
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵默认子组初始化异常", ex); }
        }

        /// <summary>成员归属的有效子组 id：RetainerGroupId 合法（存在且同兵种组）用之，否则归该兵种组的默认子组。</summary>
        public static string GetEffectiveSquadId(VeteranRecord record)
        {
            if (record == null) return null;
            string role = NormalizeRoleId(record.RetainerRole);
            if (role == null) return null;
            string gid = record.RetainerGroupId;
            if (!string.IsNullOrEmpty(gid))
            {
                try
                {
                    lock (_sync)
                    {
                        RetainerSquad s = FindLocked(gid.Trim());
                        if (s != null && string.Equals(s.Role, role, StringComparison.Ordinal)) return s.Id;
                    }
                }
                catch { }
            }
            return DefaultSquadIdForRole(role);
        }

        /// <summary>指定子组的在役成员档案（默认子组含未显式分组的该兵种亲兵；不校验存活，由调用方按需筛）。</summary>
        public static List<VeteranRecord> GetSquadMembers(string squadId)
        {
            var result = new List<VeteranRecord>();
            try
            {
                if (string.IsNullOrEmpty(squadId)) return result;
                string sid = squadId.Trim();
                string role;
                lock (_sync)
                {
                    RetainerSquad s = FindLocked(sid);
                    if (s == null) return result;
                    role = s.Role;
                }
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return result;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord r = all[i];
                    if (r == null || r.IsPromoted || !r.IsAlive || !r.IsRetainer) continue;
                    if (NormalizeRoleId(r.RetainerRole) != role) continue;
                    if (string.Equals(GetEffectiveSquadId(r), sid, StringComparison.Ordinal)) result.Add(r);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵取子组成员异常", ex); }
            return result;
        }

        /// <summary>兵种组的中文显示名（仅 UI 用；未知组返回空串）。</summary>
        public static string GetRoleDisplayName(string roleId)
        {
            string role = NormalizeRoleId(roleId);
            if (role == RetainerConstants.RoleInfantry) return "步兵";
            if (role == RetainerConstants.RoleArcher) return "弓箭手";
            if (role == RetainerConstants.RoleCavalry) return "骑兵";
            if (role == RetainerConstants.RoleHorseArcher) return "骑射";
            return string.Empty;
        }

        /// <summary>
        /// 默认兵种组：优先走 RetainerService.DefaultRoleFor（CharacterObject.GetFormationClass；
        /// 非 Hero 时等于模板 XML default_group 解析出的 DefaultFormationClass，见 BasicCharacterObject.cs:494-501、:548-551）；
        /// 若取不到编队则按 IsMounted/IsRanged 兜底，仍失败归步兵。
        /// </summary>
        public static string GetDefaultRole(CharacterObject sourceTroop)
        {
            if (sourceTroop == null) return RetainerConstants.RoleInfantry;
            try
            {
                string role = RetainerService.DefaultRoleFor(sourceTroop);
                if (NormalizeRoleId(role) != null) return NormalizeRoleId(role);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "默认兵种组·GetFormationClass 兜底: " + ex.Message);
            }
            try
            {
                bool mounted = sourceTroop.IsMounted;
                bool ranged = sourceTroop.IsRanged;
                if (mounted) return ranged ? RetainerConstants.RoleHorseArcher : RetainerConstants.RoleCavalry;
                if (ranged) return RetainerConstants.RoleArcher;
            }
            catch { }
            return RetainerConstants.RoleInfantry;
        }

        private static string NormalizeName(string name, string fallback)
        {
            string text = name == null ? string.Empty : name.Trim();
            if (text.Length == 0) text = fallback;
            if (text.Length > MaxNameLength) text = text.Substring(0, MaxNameLength);
            return text;
        }

        private static RetainerSquad Clone(RetainerSquad s)
        {
            return s == null ? null : new RetainerSquad { Id = s.Id, Name = s.Name, Role = s.Role };
        }

        private static RetainerSquad FindLocked(string squadId)
        {
            if (string.IsNullOrEmpty(squadId) || _squads == null) return null;
            for (int i = 0; i < _squads.Count; i++)
            {
                RetainerSquad s = _squads[i];
                if (s != null && string.Equals(s.Id, squadId, StringComparison.Ordinal)) return s;
            }
            return null;
        }

        private static string ResolveTargetLocked(string roleId, string squadId, out string normalizedRole, out string normalizedSquadId, out string reason)
        {
            reason = null;
            normalizedRole = NormalizeRoleId(roleId);
            normalizedSquadId = null;
            if (normalizedRole == null) { reason = "兵种组无效"; return null; }
            if (string.IsNullOrEmpty(squadId)) return string.Empty;
            string sid = squadId.Trim();
            if (sid.Length == 0) return string.Empty;
            RetainerSquad squad = FindLocked(sid);
            if (squad == null) { reason = "小组不存在"; return null; }
            if (!string.Equals(squad.Role, normalizedRole, StringComparison.Ordinal)) { reason = "该小组不属于所选兵种组"; return null; }
            normalizedSquadId = squad.Id;
            return squad.Id;
        }

        /// <summary>所有小组快照（按创建顺序）。</summary>
        public static List<RetainerSquad> GetSquads()
        {
            try
            {
                EnsureDefaultSquads();
                lock (_sync)
                {
                    return _squads.Where(s => s != null && !string.IsNullOrEmpty(s.Id))
                        .OrderByDescending(s => IsDefaultSquadId(s.Id))
                        .Select(Clone).ToList();
                }
            }
            catch { return new List<RetainerSquad>(); }
        }

        /// <summary>指定兵种组的小组快照。</summary>
        public static List<RetainerSquad> GetSquads(string roleId)
        {
            try
            {
                string role = NormalizeRoleId(roleId);
                if (role == null) return new List<RetainerSquad>();
                EnsureDefaultSquads();
                lock (_sync)
                {
                    return _squads.Where(s => s != null && string.Equals(s.Role, role, StringComparison.Ordinal))
                        .OrderByDescending(s => IsDefaultSquadId(s.Id))
                        .Select(Clone).ToList();
                }
            }
            catch { return new List<RetainerSquad>(); }
        }

        public static RetainerSquad GetSquad(string squadId)
        {
            try
            {
                lock (_sync) { return Clone(FindLocked(squadId)); }
            }
            catch { return null; }
        }

        /// <summary>创建小组（只一层，隶属一个兵种组）；name 为空自动取名「小组 N」，超 40 字截断。</summary>
        public static bool TryCreateSquad(string roleId, string name, out RetainerSquad squad, out string reason)
        {
            squad = null;
            reason = null;
            try
            {
                string role = NormalizeRoleId(roleId);
                if (role == null) { reason = "兵种组无效"; return false; }
                lock (_sync)
                {
                    int n = 1;
                    for (int i = 0; i < _squads.Count; i++) if (_squads[i] != null && _squads[i].Role == role) n++;
                    string id;
                    do { id = "sq_" + Guid.NewGuid().ToString("N").Substring(0, 12); } while (FindLocked(id) != null);
                    squad = new RetainerSquad { Id = id, Name = NormalizeName(name, "小组 " + n), Role = role };
                    _squads.Add(squad);
                    MeritDebug.Log(LogTag, string.Format("创建小组: {0}（{1}）属组={2}", squad.Name, squad.Id, role));
                    squad = Clone(squad);
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵创建小组异常", ex);
                reason = "创建小组异常";
                return false;
            }
        }

        public static RetainerSquad CreateSquad(string roleId, string name, out string reason)
        {
            RetainerSquad s;
            return TryCreateSquad(roleId, name, out s, out reason) ? s : null;
        }

        public static bool TryRenameSquad(string squadId, string newName, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(squadId)) { reason = "小组不存在"; return false; }
                lock (_sync)
                {
                    RetainerSquad s = FindLocked(squadId.Trim());
                    if (s == null) { reason = "小组不存在"; return false; }
                    s.Name = NormalizeName(newName, s.Name ?? "小组");
                    return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵小组改名异常", ex);
                reason = "小组改名异常";
                return false;
            }
        }

        /// <summary>删除小组：先把所有挂着该小组 id 的档案的 RetainerGroupId 清空（成员留在原兵种组），再删小组。</summary>
        public static bool TryDeleteSquad(string squadId, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(squadId)) { reason = "小组不存在"; return false; }
                string sid = squadId.Trim();
                lock (_sync)
                {
                    if (IsDefaultSquadId(sid)) { reason = "默认子组不可删除（可改名）"; return false; }
                    RetainerSquad s = FindLocked(sid);
                    if (s == null) { reason = "小组不存在"; return false; }
                    _squads.Remove(s);
                }
                int cleared = 0;
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        VeteranRecord r = list[i];
                        if (r == null || string.IsNullOrEmpty(r.RetainerGroupId)) continue;
                        if (string.Equals(r.RetainerGroupId, sid, StringComparison.Ordinal))
                        {
                            r.RetainerGroupId = null;
                            cleared++;
                        }
                    }
                }
                MeritDebug.Log(LogTag, string.Format("删除小组: {0}｜清成员小组标记={1}", sid, cleared));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵删除小组异常", ex);
                reason = "删除小组异常";
                return false;
            }
        }

        /// <summary>
        /// 移动单个成员到指定兵种组/小组（squadId 为空 = 该组未分组）：只改 RetainerRole 与 RetainerGroupId，
        /// 不动 RetainerEquipment、熟练度与任何其它字段。
        /// </summary>
        public static bool TryMoveMember(VeteranRecord record, string roleId, string squadId, out string reason)
        {
            reason = null;
            try
            {
                if (record == null) { reason = "档案无效"; return false; }
                if (!record.IsRetainer || !record.IsAlive || record.IsPromoted) { reason = "该士兵不在亲兵编制中"; return false; }
                string role;
                string sid;
                lock (_sync)
                {
                    ResolveTargetLocked(roleId, squadId, out role, out sid, out reason);
                }
                if (reason != null) return false;
                string oldRole = RetainerPoolService.NormalizeRole(record.RetainerRole) ?? RetainerConstants.RoleInfantry;
                if (string.Equals(oldRole, role, StringComparison.Ordinal))
                {
                    // 同兵种大类只改组/小组，不动主队人头
                    record.RetainerRole = role;
                    record.RetainerGroupId = sid;
                    return true;
                }
                string oldTid = RetainerService.GetRecordRetainerTroopId(record);
                string newTid = RetainerConstants.GetTroopIdForRole(role);
                MobileParty main = MobileParty.MainParty;
                bool inMain = main != null && main.Party != null && main.MemberRoster != null && record.IsAlive && !record.IsPromoted
                    && record.LocationId == MeritDataManager.PlayerPartyLocation;
                if (inMain && !string.Equals(oldTid, newTid, StringComparison.Ordinal))
                {
                    CharacterObject oldChar = RetainerService.GetCharacterObject(oldTid);
                    CharacterObject newChar = RetainerService.GetCharacterObject(newTid);
                    if (oldChar == null || newChar == null) { reason = "亲兵模板未加载，无法跨兵种移动"; return false; }
                    TroopRoster roster = main.MemberRoster;
                    int idx = -1; TroopRosterElement oldEl = default(TroopRosterElement);
                    for (int i = 0; i < roster.Count; i++) { TroopRosterElement e = roster.GetElementCopyAtIndex(i); if (e.Character == oldChar) { idx = i; oldEl = e; break; } }
                    if (idx < 0 || oldEl.Number <= 0) { reason = "主队里没有该亲兵模板人头，无法跨兵种移动"; return false; }
                    int newBefore = roster.GetTroopCount(newChar);
                    int w = (oldEl.Number - oldEl.WoundedNumber <= 0) ? 1 : 0; // 无健康人头时带走1名伤员，保证总伤员守恒
                    bool oldTouched = false, newTouched = false;
                    try
                    {
                        RosterChangeTracker.EnterHighLevel();
                        try
                        {
                            roster.AddToCountsAtIndex(idx, -1, -w, 0, true);
                            oldTouched = true;
                            if (roster.GetTroopCount(oldChar) != oldEl.Number - 1) throw new InvalidOperationException("旧亲兵模板扣减后数量不符");
                            roster.AddToCounts(newChar, 1, false, w, 0);
                            newTouched = true;
                            if (roster.GetTroopCount(newChar) != newBefore + 1) throw new InvalidOperationException("新亲兵模板增加后数量不符");
                        }
                        finally { RosterChangeTracker.ExitHighLevel(); }
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            RosterChangeTracker.EnterHighLevel();
                            try
                            {
                                if (newTouched) { int nowNew = roster.GetTroopCount(newChar); if (nowNew > newBefore) roster.AddToCounts(newChar, -(nowNew - newBefore), false, -w, 0); }
                                if (oldTouched) { int nowOld = roster.GetTroopCount(oldChar); if (nowOld < oldEl.Number) roster.AddToCounts(oldChar, oldEl.Number - nowOld, false, w, 0); }
                            }
                            finally { RosterChangeTracker.ExitHighLevel(); }
                        }
                        catch (Exception rex) { MeritModSubModule.LogError("亲兵跨兵种移组·名册回滚异常", rex); }
                        MeritModSubModule.LogError("亲兵跨兵种移组异常（已回滚）", ex);
                        reason = "跨兵种移组失败：" + ex.Message;
                        return false;
                    }
                }
                record.RetainerRole = role;
                record.RetainerGroupId = sid;
                record.TroopId = newTid;
                if (inMain) MeritDebug.Log(LogTag, string.Format("跨兵种移组: {0} {1}→{2}｜模板 {3}→{4}｜主队人头已原子 -1/+1（伤员转移={5}）",
                    record.InstanceId, oldRole, role, oldTid, newTid, string.Equals(oldTid, newTid, StringComparison.Ordinal) ? 0 : 1));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵移动成员异常", ex);
                reason = "移动成员异常";
                return false;
            }
        }

        /// <summary>换兵种组（保持目标组下未分组）。</summary>
        public static bool TryMoveMemberToRole(VeteranRecord record, string roleId, out string reason)
        {
            return TryMoveMember(record, roleId, null, out reason);
        }

        /// <summary>批量移动：同一目标组/小组；返回成功移动人数。目标非法返回 0 并给 reason。</summary>
        public static int MoveMembers(IEnumerable<VeteranRecord> records, string roleId, string squadId, out string reason)
        {
            int moved = 0;
            reason = null;
            try
            {
                if (records == null) { reason = "没有可移动的成员"; return 0; }
                string role;
                string sid;
                lock (_sync)
                {
                    ResolveTargetLocked(roleId, squadId, out role, out sid, out reason);
                }
                if (reason != null) return 0;
                foreach (VeteranRecord r in records)
                {
                    if (r == null || !r.IsRetainer || !r.IsAlive || r.IsPromoted) continue;
                    string why;
                    if (!TryMoveMember(r, roleId, squadId, out why)) { reason = why; break; }
                    moved++;
                }
                if (moved == 0 && reason == null) reason = "没有在役亲兵可移动";
                return moved;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵批量移动异常", ex);
                reason = "批量移动异常";
                return moved;
            }
        }

        /// <summary>把某小组内的全部在役成员移到另一个组/小组（可用于整组改属）。</summary>
        public static int MoveSquadMembers(string fromSquadId, string toRoleId, string toSquadId, out string reason)
        {
            int moved = 0;
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(fromSquadId)) { reason = "来源小组不存在"; return 0; }
                string src = fromSquadId.Trim();
                lock (_sync) { if (FindLocked(src) == null) { reason = "来源小组不存在"; return 0; } }
                string role;
                string sid;
                lock (_sync) { ResolveTargetLocked(toRoleId, toSquadId, out role, out sid, out reason); }
                if (reason != null) return 0;
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) { reason = "没有可移动的成员"; return 0; }
                var targets = new List<VeteranRecord>();
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (r == null || !r.IsRetainer || !r.IsAlive || r.IsPromoted) continue;
                    if (!string.Equals(r.RetainerGroupId, src, StringComparison.Ordinal)) continue;
                    targets.Add(r);
                }
                for (int i = 0; i < targets.Count; i++)
                {
                    string why;
                    if (!TryMoveMember(targets[i], toRoleId, toSquadId, out why)) { reason = why; break; }
                    moved++;
                }
                if (moved == 0 && reason == null) reason = "该小组没有在役成员";
                return moved;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵整组移动异常", ex);
                reason = "整组移动异常";
                return moved;
            }
        }

        /// <summary>存档：每个小组一行 JSON；旧档无键时 lead 侧传 null/空列表即可。</summary>
        public static List<string> SaveToStrings()
        {
            var result = new List<string>();
            try
            {
                lock (_sync)
                {
                    for (int i = 0; i < _squads.Count; i++)
                    {
                        RetainerSquad s = _squads[i];
                        if (s == null || string.IsNullOrEmpty(s.Id)) continue;
                        result.Add(JsonConvert.SerializeObject(s, Formatting.None));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵小组.SaveToStrings异常", ex);
            }
            return result;
        }

        /// <summary>读档：先清空再逐行恢复；非法/重复 id/未知兵种组跳过并记日志，不抛。</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            try
            {
                lock (_sync)
                {
                    _squads = new List<RetainerSquad>();
                    if (strings == null) return;
                    for (int i = 0; i < strings.Count; i++)
                    {
                        string s = strings[i];
                        if (string.IsNullOrEmpty(s)) continue;
                        try
                        {
                            RetainerSquad squad = JsonConvert.DeserializeObject<RetainerSquad>(s);
                            if (squad == null || string.IsNullOrEmpty(squad.Id)) continue;
                            string role = NormalizeRoleId(squad.Role);
                            if (role == null) continue;
                            if (FindLocked(squad.Id) != null) continue;
                            squad.Id = squad.Id.Trim();
                            if (squad.Id.Length == 0 || FindLocked(squad.Id) != null) continue;
                            squad.Name = NormalizeName(squad.Name, "小组");
                            squad.Role = role;
                            _squads.Add(squad);
                        }
                        catch (Exception ex)
                        {
                            MeritModSubModule.LogError("亲兵小组读档单行异常（已跳过）", ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵小组.LoadFromStrings异常", ex);
            }
            EnsureDefaultSquads();
        }

        public static void ClearAll()
        {
            try
            {
                lock (_sync) { _squads = new List<RetainerSquad>(); }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵小组.ClearAll异常", ex);
            }
            EnsureDefaultSquads();
        }
    }
}
