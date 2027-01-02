using System;
using System.Collections.Generic;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 制式亲兵团 · 编制服务（ 方案）：编为亲兵 / 放回原兵种 / 上限 / 买断费用 / 默认兵种组。
    /// 只管「身份与名册」；装备池/自动配装走 RetainerPoolService / RetainerEquipmentService（T2），
    /// 熟练度初值走 RetainerProgression.EnsureState（T3）。
    /// </summary>
    public static class RetainerService
    {
        /// <summary>当前有效的亲兵（存活、未晋升侍从）。</summary>
        public static bool IsActiveRetainer(VeteranRecord r)
        {
            return r != null && r.IsRetainer && r.IsAlive && !r.IsPromoted;
        }

        /// <summary>旧通用亲兵模板（仅旧档迁移源/百科总览根/兼容兜底；新亲兵不写入此模板）。</summary>
        public static CharacterObject GetTemplate()
        {
            return GetCharacterObject(RetainerConstants.TroopId);
        }
        /// <summary>按兵种组取四静态亲兵模板；未知/缺失回落旧模板。</summary>
        public static CharacterObject GetTemplateForRole(string roleId)
        {
            CharacterObject t = GetCharacterObject(RetainerConstants.GetTroopIdForRole(roleId));
            return t ?? GetTemplate();
        }
        /// <summary>档案在当前名册里应占的亲兵模板 id：优先已写入的新模板 TroopId，其次 RetainerRole 映射，最后旧模板。</summary>
        public static string GetRecordRetainerTroopId(VeteranRecord r)
        {
            if (r == null) return RetainerConstants.TroopId;
            if (RetainerConstants.IsRetainerTroopId(r.TroopId) && !string.Equals(r.TroopId, RetainerConstants.TroopId, StringComparison.Ordinal))
                return r.TroopId;
            string role = r.RetainerRole;
            if (string.IsNullOrEmpty(role)) { string fromTroop; if (RetainerConstants.TryGetRoleForTroopId(r.TroopId, out fromTroop)) role = fromTroop; }
            return RetainerConstants.GetTroopIdForRole(role);
        }

        public static CharacterObject GetCharacterObject(string troopId)
        {
            try
            {
                if (string.IsNullOrEmpty(troopId) || MBObjectManager.Instance == null) return null;
                return MBObjectManager.Instance.GetObject<CharacterObject>(troopId);
            }
            catch { return null; }
        }

        /// <summary>玩家部队成员容量上限（原生 PartySizeLimitModel 的当前值）。</summary>
        public static int GetPartyMemberCapacity()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || main.Party == null || Campaign.Current == null) return 0;
#if VERSION_1_5
                float v = Campaign.Current.Models.PartySizeLimitModel
                    .GetPartyMemberSizeLimit(main.Party, main.IsCurrentlyAtSea, false).ResultNumber;
#else
                float v = Campaign.Current.Models.PartySizeLimitModel
                    .GetPartyMemberSizeLimit(main.Party, false).ResultNumber;
#endif
                if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f) return 0;
                return (int)Math.Floor(v);
            }
            catch { return 0; }
        }

        /// <summary>亲兵上限 = floor(部队容量上限 × 30%)（默认比例见 RetainerConstants.DefaultCapRatio）。</summary>
        public static int GetCap()
        {
            int cap = GetPartyMemberCapacity();
            if (cap <= 0) return 0;
            float ratio = RetainerConstants.DefaultCapRatio;
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s != null && s.RetainerCapPercent > 0) ratio = s.RetainerCapPercent / 100f;
            }
            catch { }
            return (int)Math.Floor(cap * ratio);
        }

        /// <summary>当前生效的亲兵上限比例（MCM 可调；给面板/日志显示用）。</summary>
        public static float GetCapRatio()
        {
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s != null && s.RetainerCapPercent > 0) return s.RetainerCapPercent / 100f;
            }
            catch { }
            return RetainerConstants.DefaultCapRatio;
        }

        /// <summary>玩家主队里当前有效亲兵数。</summary>
        public static int CountActiveRetainers()
        {
            try
            {
                List<VeteranRecord> list = MeritDataManager.Veterans;
                if (list == null) return 0;
                int n = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    VeteranRecord r = list[i];
                    if (IsActiveRetainer(r) && r.LocationId == MeritDataManager.PlayerPartyLocation) n++;
                }
                return n;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 兜底：主队亲兵模板名册数少于「玩家主队里的有效亲兵档案数」时补回差额（疑似被任务/系统/事件扣掉）。
        /// 只补不删；实际多于档案时只记日志待查。战斗中（MapEvent != null）跳过。
        /// </summary>
        public static int ReconcileMainPartyRetainerCount()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || main.Party == null) return 0;
                if (main.MapEvent != null) return 0;
                // C2：四兵种模板分别对账；按档案的应占模板统计期望人数（旧记录按角色映射），只补不删。
                var expectedByTpl = new Dictionary<string, int>(StringComparer.Ordinal);
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        VeteranRecord r = all[i];
                        if (!IsActiveRetainer(r) || r.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                        string tid = GetRecordRetainerTroopId(r);
                        int n; expectedByTpl.TryGetValue(tid, out n); expectedByTpl[tid] = n + 1;
                    }
                }
                int totalAdded = 0;
                for (int i = 0; i < RetainerConstants.RoleIds.Length; i++)
                {
                    string tid = RetainerConstants.GetTroopIdForRole(RetainerConstants.RoleIds[i]);
                    CharacterObject tpl = GetCharacterObject(tid);
                    if (tpl == null) continue;
                    int expected = 0; expectedByTpl.TryGetValue(tid, out expected);
                    int actual = main.MemberRoster.GetTroopCount(tpl);
                    if (actual < expected)
                    {
                        int diff = expected - actual;
                        main.MemberRoster.AddToCounts(tpl, diff, false);
                        totalAdded += diff;
                        MeritDebug.Log("亲兵", string.Format("★亲兵补回★ 模板 {0} 名册 {1} < 档案 {2}，补回 {3} 人", tid, actual, expected, diff));
                    }
                    else if (actual > expected)
                    {
                        MeritDebug.Log("亲兵", string.Format("★亲兵多出★ 模板 {0} 名册 {1} > 档案 {2}（未自动删除，待查）", tid, actual, expected));
                    }
                }
                return totalAdded;
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵名册对账异常", ex); return 0; }
        }


        /// <summary>
        /// C2 旧档幂等无损自动迁移：主队仍挂旧 merit_retainer 的在役亲兵档案与名册人头，按 RetainerRole 映射到四新模板；
        /// 无档案残余旧模板人头兜底转步兵亲兵；保留伤病总数与档案其他字段；已迁移/无旧模板零操作。
        /// </summary>
        public static int MigrateLegacyRetainersIfNeeded()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || main.Party == null) return 0;
                TroopRoster roster = main.MemberRoster;
                if (roster == null) return 0;
                CharacterObject legacy = GetCharacterObject(RetainerConstants.TroopId);
                int legacyIndex = -1; int legacyCount = 0; int legacyWounded = 0;
                if (legacy != null)
                {
                    for (int i = 0; i < roster.Count; i++)
                    {
                        TroopRosterElement el = roster.GetElementCopyAtIndex(i);
                        if (el.Character == legacy) { legacyIndex = i; legacyCount = el.Number; legacyWounded = Math.Max(0, Math.Min(el.WoundedNumber, el.Number)); break; }
                    }
                }
                List<VeteranRecord> all = MeritDataManager.Veterans;
                var oldRecords = new List<VeteranRecord>();   // 所有旧亲兵档案（含 dead/dismissed/他处）：都要规范化 TroopId，防原兵种桶掉落
                var pending = new List<VeteranRecord>();      // 其中主队在役者：对应 MemberRoster 实际人头迁移
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        VeteranRecord r = all[i];
                        if (r == null || !r.IsRetainer || r.IsPromoted) continue;
                        // 已在新模板上的记录（C2 已迁移/新建）跳过；旧记录 TroopId 为原兵种或旧模板，均纳入迁移。
                        if (RetainerConstants.IsRetainerTroopId(r.TroopId) && !string.Equals(r.TroopId, RetainerConstants.TroopId, StringComparison.Ordinal) && GetCharacterObject(r.TroopId) != null) continue;
                        oldRecords.Add(r);
                        if (r.IsAlive && r.LocationId == MeritDataManager.PlayerPartyLocation) pending.Add(r);
                    }
                }
                if (legacyCount <= 0 && oldRecords.Count == 0) return 0; // 已迁移存档/本就无旧模板：零操作静默幂等

                Func<VeteranRecord, string> roleOf = delegate(VeteranRecord rr)
                {
                    string role = RetainerPoolService.NormalizeRole(rr.RetainerRole);
                    if (string.IsNullOrEmpty(role)) { string tr; if (RetainerConstants.TryGetRoleForTroopId(rr.TroopId, out tr)) role = tr; }
                    return string.IsNullOrEmpty(role) ? RetainerConstants.RoleInfantry : role;
                };
                var desiredByRecord = new Dictionary<VeteranRecord, string>();
                var pendingRole = new List<string>();
                for (int i = 0; i < oldRecords.Count; i++) { string rl = roleOf(oldRecords[i]); desiredByRecord[oldRecords[i]] = RetainerConstants.GetTroopIdForRole(rl); }
                for (int i = 0; i < pending.Count; i++) pendingRole.Add(roleOf(pending[i]));
                int budget = Math.Min(pending.Count, legacyCount);
                int residual = Math.Max(0, legacyCount - pending.Count);
                int woundedLeft = legacyWounded;
                var addCount = new Dictionary<string, int>(StringComparer.Ordinal);
                var addWounded = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < budget; i++)
                {
                    string tid = desiredByRecord[pending[i]];
                    int w = 0;
                    if (woundedLeft > 0) { w = 1; woundedLeft--; }
                    int c; addCount.TryGetValue(tid, out c); addCount[tid] = c + 1;
                    int wc; addWounded.TryGetValue(tid, out wc); addWounded[tid] = wc + w;
                }
                string fallbackId = RetainerConstants.TroopIdInfantry;
                if (residual > 0)
                {
                    int c; addCount.TryGetValue(fallbackId, out c); addCount[fallbackId] = c + residual;
                    int rw = Math.Min(residual, woundedLeft); woundedLeft -= rw;
                    int wc; addWounded.TryGetValue(fallbackId, out wc); addWounded[fallbackId] = wc + rw;
                }
                // 若某新模板缺失，映射到可用模板（优先步兵→旧模板），但记录仍尝试写目标模板（可解析时）；此处保证名册总人数守恒。
                var oldCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                var newChars = new Dictionary<string, CharacterObject>(StringComparer.Ordinal);
                for (int i = 0; i < RetainerConstants.RoleIds.Length; i++)
                {
                    string tid = RetainerConstants.GetTroopIdForRole(RetainerConstants.RoleIds[i]);
                    CharacterObject ch = GetCharacterObject(tid);
                    if (ch == null) { MeritModSubModule.LogError("亲兵迁移：模板缺失 " + tid + "，尝试回落旧模板", null); ch = legacy; }
                    if (ch == null) { MeritModSubModule.LogError("亲兵迁移：旧模板也缺失，跳过迁移", null); return 0; }
                    newChars[tid] = ch; oldCounts[tid] = roster.GetTroopCount(ch);
                }
                var savedTroopId = new string[oldRecords.Count]; var savedSourceId = new string[oldRecords.Count];
                for (int i = 0; i < oldRecords.Count; i++) { savedTroopId[i] = oldRecords[i].TroopId; savedSourceId[i] = oldRecords[i].SourceTroopId; }
                bool rosterTouched = false;
                try
                {
                    RosterChangeTracker.EnterHighLevel();
                    try
                    {
                        if (legacyCount > 0)
                        {
                            if (legacyIndex < 0) throw new InvalidOperationException("旧亲兵模板名册索引失效");
                            roster.AddToCountsAtIndex(legacyIndex, -legacyCount, -legacyWounded, 0, true);
                            if (roster.GetTroopCount(legacy) != 0) throw new InvalidOperationException("旧亲兵模板未清零（剩余 " + roster.GetTroopCount(legacy) + "）");
                            rosterTouched = true;
                        }
                        foreach (var kv in addCount)
                        {
                            if (kv.Value <= 0) continue;
                            CharacterObject ch; if (!newChars.TryGetValue(kv.Key, out ch) || ch == null) throw new InvalidOperationException("缺少目标亲兵模板 " + kv.Key);
                            int w; addWounded.TryGetValue(kv.Key, out w);
                            roster.AddToCounts(ch, kv.Value, false, w, 0);
                            if (roster.GetTroopCount(ch) != oldCounts[kv.Key] + kv.Value) throw new InvalidOperationException("新亲兵模板人数不符 " + kv.Key);
                            if (w > kv.Value) throw new InvalidOperationException("伤病数超过迁移人数 " + kv.Key);
                        }
                        // 名册变更成功后再提交档案字段（全部旧亲兵记录含 dead/dismissed/他处；异常时下面统一回滚）
                        for (int i = 0; i < oldRecords.Count; i++)
                        {
                            VeteranRecord r = oldRecords[i];
                            if (string.IsNullOrEmpty(r.SourceTroopId) && !RetainerConstants.IsRetainerTroopId(r.TroopId)) r.SourceTroopId = r.TroopId;
                            r.TroopId = desiredByRecord[r];
                        }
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
                            if (rosterTouched)
                            {
                                string err;
                                TryRestoreRosterCount(roster, legacy, legacyCount, out err);
                                foreach (var kv in oldCounts) { CharacterObject ch; if (newChars.TryGetValue(kv.Key, out ch) && ch != null) TryRestoreRosterCount(roster, ch, kv.Value, out err); }
                            }
                            for (int i = 0; i < oldRecords.Count; i++) { oldRecords[i].TroopId = savedTroopId[i]; oldRecords[i].SourceTroopId = savedSourceId[i]; }
                        }
                        finally { RosterChangeTracker.ExitHighLevel(); }
                    }
                    catch (Exception rex) { MeritModSubModule.LogError("亲兵迁移回滚异常", rex); }
                    MeritModSubModule.LogError("亲兵迁移失败（已回滚名册/档案）", ex);
                    return 0;
                }
                Func<string, string> rosterNW = delegate(string tid)
                {
                    CharacterObject ch; if (!newChars.TryGetValue(tid, out ch) || ch == null) return "?";
                    int n = roster.GetTroopCount(ch); int w = 0;
                    for (int i = 0; i < roster.Count; i++) { TroopRosterElement el = roster.GetElementCopyAtIndex(i); if (el.Character == ch) { w = el.WoundedNumber; break; } }
                    return n.ToString() + "人/" + w.ToString() + "伤";
                };
                int mainMapped = pendingRole.FindAll(x => x == RetainerConstants.RoleInfantry).Count + pendingRole.FindAll(x => x == RetainerConstants.RoleArcher).Count + pendingRole.FindAll(x => x == RetainerConstants.RoleCavalry).Count + pendingRole.FindAll(x => x == RetainerConstants.RoleHorseArcher).Count;
                MeritModSubModule.LogInfo(string.Format(
                    "[亲兵迁移] C2完成：旧merit_retainer {0}人/{1}伤 → 步兵 {2}｜弓 {3}｜骑 {4}｜射 {5}｜迁档记录={6}（主队映射{7}）｜残余无档案兜底步兵={8}",
                    legacyCount, legacyWounded, rosterNW(RetainerConstants.TroopIdInfantry), rosterNW(RetainerConstants.TroopIdArcher), rosterNW(RetainerConstants.TroopIdCavalry), rosterNW(RetainerConstants.TroopIdHorseArcher), oldRecords.Count, pending.Count, residual));
                return oldRecords.Count;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵迁移异常", ex);
                return 0;
            }
        }

        /// <summary>当前生效的入编费用倍率（MCM 0~1，默认 0.80；异常/缺省回退默认值）。</summary>
        public static float GetEnlistCostRatio()
        {
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s != null)
                {
                    float ratio = s.RetainerEnlistCostMultiplier;
                    if (!float.IsNaN(ratio) && !float.IsInfinity(ratio))
                    {
                        if (ratio < 0f) ratio = 0f;
                        if (ratio > 1f) ratio = 1f;
                        return ratio;
                    }
                }
            }
            catch { }
            return RetainerConstants.DefaultEnlistCostRatio;
        }

        /// <summary>入编费用 = 原兵种模板战斗装备的默认价值合计（EquipmentElement.ItemValue，含 modifier 倍率）× 费用倍率（MCM 0~1，默认 0.80；四舍五入到整数第纳尔）。</summary>
        public static int GetEnlistCost(CharacterObject sourceTroop)
        {
            try
            {
                if (sourceTroop == null) return 0;
                Equipment eq = sourceTroop.FirstBattleEquipment;
                if (eq == null) return 0;
                int sum = 0;
                for (int s = 0; s < 12; s++)
                {
                    EquipmentElement el = eq.GetEquipmentFromSlot((EquipmentIndex)s);
                    if (el.Item != null && el.ItemValue > 0) sum += el.ItemValue;
                }
                if (sum <= 0) return 0;
                float ratio = GetEnlistCostRatio();
                if (ratio <= 0f) return 0;
                int cost = (int)Math.Round(sum * ratio, MidpointRounding.AwayFromZero);
                return cost < 0 ? 0 : cost;
            }
            catch { return 0; }
        }

        /// <summary>默认兵种组：按原兵种的原生编队（FormationClass）归类到四大兵种组。</summary>
        public static string DefaultRoleFor(CharacterObject sourceTroop)
        {
            try
            {
                if (sourceTroop == null) return RetainerConstants.RoleInfantry;
                FormationClass fc = sourceTroop.GetFormationClass();
                if (fc == FormationClass.Ranged) return RetainerConstants.RoleArcher;
                if (fc == FormationClass.Cavalry) return RetainerConstants.RoleCavalry;
                if (fc == FormationClass.HorseArcher) return RetainerConstants.RoleHorseArcher;
                return RetainerConstants.RoleInfantry;
            }
            catch { return RetainerConstants.RoleInfantry; }
        }

        private static string SafeTroopName(CharacterObject troop, string fallbackId)
        {
            try { if (troop != null && troop.Name != null) return troop.Name.ToString(); } catch { }
            return fallbackId ?? "未知兵种";
        }

        /// <summary>
        /// 编为亲兵：校验（存活/未晋升/在玩家队/人数上限 30%/第纳尔）→ 扣买断费（全身装备价值）→
        /// 名册原兵种 −1、亲兵模板 +1 → 写档案 → 熟练度初值 → 兵源装备入组池并自动配装一次 → 履历。
        /// 失败时 out reason 给出玩家可读原因；异常时尽力回滚名册与金币。
        /// </summary>
        public static bool TryEnlist(VeteranRecord record, out string reason)
        {
            reason = null;
            if (record == null) { reason = "士兵档案无效"; return false; }
            if (!record.IsAlive) { reason = "该士兵已不在部队"; return false; }
            if (record.IsPromoted) { reason = "已晋升为英雄，不能再编为亲兵"; return false; }
            if (record.IsRetainer) { reason = "该士兵已经是亲兵"; return false; }
            if (record.LocationId != MeritDataManager.PlayerPartyLocation)
            { reason = "只有玩家部队里的士兵才能编为亲兵"; return false; }
            MobileParty main = MobileParty.MainParty;
            if (main == null) { reason = "找不到玩家部队"; return false; }
            CharacterObject src = GetCharacterObject(record.TroopId);
            if (src == null) { reason = "找不到原兵种模板：" + record.TroopId; return false; }
            string role = DefaultRoleFor(src);
            string targetTroopId = RetainerConstants.GetTroopIdForRole(role);
            CharacterObject tpl = GetCharacterObject(targetTroopId);
            if (tpl == null) { reason = "亲兵兵种模板未加载（" + targetTroopId + "）"; return false; }
            if (main.MemberRoster.GetTroopCount(src) <= 0) { reason = "玩家部队里已没有该兵种的士兵"; return false; }

            int cap = GetCap();
            int active = CountActiveRetainers();
            if (active >= cap)
            {
                reason = string.Format("已达亲兵上限（{0}/{1}：部队容量 {2} 的 {3:0}%）",
                    active, cap, GetPartyMemberCapacity(), GetCapRatio() * 100f);
                return false;
            }

            int cost = GetEnlistCost(src);
            int gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
            if (gold < cost)
            {
                reason = string.Format("第纳尔不足：入编需 {0}（全身装备默认价值 × 费用倍率），现有 {1}", cost, gold);
                return false;
            }

            int sourceCountBefore = main.MemberRoster.GetTroopCount(src);
            int templateCountBefore = main.MemberRoster.GetTroopCount(tpl);
            string savedTroopId = record.TroopId;
            string savedSourceTroopId = record.SourceTroopId;
            bool goldTouched = false;
            bool poolTouched = false;
            try
            {
                // 1) 付款（买断全身装备）
                if (cost > 0) { Hero.MainHero.Gold -= cost; goldTouched = true; }
                // 2)~6) 名册转换 + 档案身份 + 装备/履历是 mod 自己的内部身份转换，不是外部减员：
                // 整段压进 RosterChangeTracker 的高层窗口（OnCountChange 不挂起/不配对，OnPartySizeChangedSafe 也不看差值）。
                // 否则原兵种 −1 会挂起成「任务消耗」，下次打开部队界面/每日 tick 冲刷时错遣散同兵种另一名普通士兵档案。
                RosterChangeTracker.EnterHighLevel();
                try
                {
                    // 2) 名册：原兵种 −1 → 亲兵模板 +1
                    main.MemberRoster.AddToCounts(src, -1, false);
                    main.MemberRoster.AddToCounts(tpl, 1, false);
                    // 3) 档案身份
                    record.SourceTroopId = record.TroopId;
                    record.TroopId = targetTroopId; // C2：名册与档案都落到该兵种静态亲兵模板
                    record.IsRetainer = true;
                    record.RetainerDay = MeritDataManager.GetCurrentDay();
                    record.RetainerRole = role;
                    record.RetainerGroupId = null;
                    // 3b) 亲兵背景（0.7.0：背景提前到亲兵阶段；晋升时沿用档案背景）
                    RetainerBackgroundService.Ensure(record, src);
                    // 4) 熟练度初值（已存在的技能值保留：解编后再编入不重置）
                    RetainerProgression.EnsureState(record, src);
                    // 5) 装备：把原兵种战斗装备记为「自带」（兜底），按默认价值买断入组池；再随机配装一次
                    var slots = new List<RetainerEquipSlot>();
                    Equipment srcEq = src.FirstBattleEquipment;
                    if (srcEq != null)
                    {
                        for (int s = 0; s < 12; s++)
                        {
                            EquipmentElement el = srcEq.GetEquipmentFromSlot((EquipmentIndex)s);
                            if (el.Item == null) continue;
                            slots.Add(new RetainerEquipSlot
                            {
                                Slot = s,
                                ItemId = el.Item.StringId,
                                ModifierId = el.ItemModifier != null ? el.ItemModifier.StringId : null,
                                Locked = false
                            });
                            if (RetainerPoolService.AddItemToPool(role, el.Item, el.ItemModifier, 1)) poolTouched = true;
                        }
                    }
                    record.RetainerEquipment = slots;
                    RetainerEquipmentService.AutoEquipOnEnlist(record);
                    // 6) 履历
                    record.AddHistory(VeteranHistoryEntry.CreateRetainerEnlist(record.RetainerDay ?? MeritDataManager.GetCurrentDay(), SafeTroopName(src, record.TroopId)));
                    int sourceDelta = main.MemberRoster.GetTroopCount(src) - sourceCountBefore;
                    int templateDelta = main.MemberRoster.GetTroopCount(tpl) - templateCountBefore;
                    MeritDataManager.RecordRetainerRosterDelta(src.StringId, sourceDelta);
                    MeritDataManager.RecordRetainerRosterDelta(tpl.StringId, templateDelta);
                    MeritDebug.Log("亲兵", string.Format(
                        "编为亲兵: {0}（{1}）｜原兵种={2}｜目标模板={3}｜兵种组={4}｜费用={5}｜亲兵={6}/{7}",
                        record.DisplayName ?? record.InstanceId, record.InstanceId, record.SourceTroopId, targetTroopId, role, cost,
                        CountActiveRetainers(), cap));
                }
                finally { RosterChangeTracker.ExitHighLevel(); }
                return true;
            }
            catch (Exception ex)
            {
                // 回滚与档案复位也在同一个内部转换窗口里做完（窗口内 OnCountChange / 人数兜底都让路）。
                RosterChangeTracker.EnterHighLevel();
                try
                {
                    try
                    {
                        // 按名册实际差量回滚（名册两行只完成一半时也安全）：
                        // 源兵种只补回实际少掉的份数；亲兵模板只扣实际多出来的份数，绝不动到队里原有的亲兵。
                        int sourceMissing = sourceCountBefore - main.MemberRoster.GetTroopCount(src);
                        int templateExcess = main.MemberRoster.GetTroopCount(tpl) - templateCountBefore;
                        if (templateExcess > 0) main.MemberRoster.AddToCounts(tpl, -templateExcess, false);
                        if (sourceMissing > 0) main.MemberRoster.AddToCounts(src, sourceMissing, false);
                    }
                    catch (Exception rex) { MeritModSubModule.LogError("亲兵入编·名册回滚失败", rex); }
                    try
                    {
                        if (goldTouched && Hero.MainHero != null) Hero.MainHero.Gold += cost;
                    }
                    catch (Exception gex) { MeritModSubModule.LogError("亲兵入编·金币回滚失败", gex); }
                    try
                    {
                        record.TroopId = savedTroopId;
                        record.SourceTroopId = savedSourceTroopId;
                        record.IsRetainer = false;
                        record.RetainerDay = null;
                        record.RetainerRole = null;
                        record.RetainerGroupId = null;
                        record.RetainerEquipment = null;
                    }
                    catch { }
                }
                finally { RosterChangeTracker.ExitHighLevel(); }
                reason = "入编失败：" + ex.Message;
                MeritModSubModule.LogError("亲兵入编异常" + (poolTouched ? "（注意：可能有装备已进池）" : ""), ex);
                return false;
            }
        }

        /// <summary>
        /// 放回原兵种（解编）：免费、保留熟练度；身上装备退回所属兵种组池；名册亲兵 −1、原兵种 +1；写履历。
        /// 保留 RetainerDay / SkillLevels / SkillXps（曾为亲兵、档案不裁）。
        /// </summary>
        public static bool TryRelease(VeteranRecord record, out string reason)
        {
            reason = null;
            if (record == null) { reason = "士兵档案无效"; return false; }
            if (!record.IsRetainer) { reason = "该士兵不是亲兵"; return false; }
            if (!record.IsAlive) { reason = "该亲兵已阵亡或遣散，不能放回原兵种"; return false; }
            if (record.IsPromoted) { reason = "已晋升的亲兵不能放回原兵种"; return false; }
            if (record.LocationId != MeritDataManager.PlayerPartyLocation) { reason = "只有玩家主队里的在役亲兵可以放回原兵种"; return false; }
            MobileParty main = MobileParty.MainParty;
            if (main == null) { reason = "找不到玩家部队"; return false; }
            // C2：优先档案 TroopId 对应亲兵模板 → 次按 RetainerRole 映射 → 名册无该模板时兜底旧 merit_retainer。
            string preferId = RetainerConstants.IsRetainerTroopId(record.TroopId) && !string.Equals(record.TroopId, RetainerConstants.TroopId, StringComparison.Ordinal)
                ? record.TroopId : RetainerConstants.GetTroopIdForRole(record.RetainerRole);
            CharacterObject tpl = GetCharacterObject(preferId);
            if (tpl == null) tpl = GetTemplate();
            if (tpl == null) { reason = "亲兵兵种模板未加载"; return false; }
            if (main.MemberRoster.GetTroopCount(tpl) <= 0)
            {
                CharacterObject legacy = GetTemplate();
                if (legacy != null && !ReferenceEquals(legacy, tpl) && main.MemberRoster.GetTroopCount(legacy) > 0) tpl = legacy;
            }
            CharacterObject src = GetCharacterObject(record.SourceTroopId ?? record.TroopId);
            if (src == null) { reason = "找不到原兵种模板：" + (record.SourceTroopId ?? record.TroopId); return false; }
            if (string.Equals(src.StringId, tpl.StringId, StringComparison.Ordinal)) { reason = "原兵种与亲兵模板相同，档案异常，不能放回"; return false; }
            if (main.MemberRoster.GetTroopCount(tpl) <= 0) { reason = "玩家部队里没有可放回的亲兵"; return false; }

            // 0) 只读预检：兵种组/池键/全部装备（Item+Modifier）可解析且池可容纳。未过则未改任何状态，装备与档案原样保留。
            string equipReason;
            if (!RetainerEquipmentService.TryValidateReturnAllToPool(record, out equipReason))
            {
                reason = "解编失败：" + (equipReason ?? "装备校验未通过");
                MeritDebug.Log("亲兵", string.Format("放回原兵种取消（装备校验未通过）: {0}（{1}）｜{2}",
                    record.DisplayName ?? record.InstanceId, record.InstanceId, equipReason ?? "未知原因"));
                return false;
            }

            int day;
            VeteranHistoryEntry historyEntry;
            try
            {
                day = MeritDataManager.GetCurrentDay();
                historyEntry = VeteranHistoryEntry.CreateRetainerRelease(day, SafeTroopName(src, record.SourceTroopId ?? record.TroopId));
            }
            catch (Exception pex)
            {
                reason = "解编失败：" + pex.Message;
                MeritModSubModule.LogError("亲兵解编准备异常", pex);
                return false;
            }

            int templateCountBefore = main.MemberRoster.GetTroopCount(tpl);
            int sourceCountBefore = main.MemberRoster.GetTroopCount(src);

            // 快照：身份字段、履历列表引用/长度（装备槽与池由 RetainerEquipmentService 的快照/回执负责）。
            // 熟练度（SkillLevels/SkillXps）、伤次（WoundCount/ScarCount/LastWoundDay）、RetainerDay 全程不改写。
            bool savedIsRetainer = record.IsRetainer;
            string savedTroopId = record.TroopId;
            string savedSourceTroopId = record.SourceTroopId;
            string savedRole = record.RetainerRole;
            string savedGroupId = record.RetainerGroupId;
            string savedTitleKindId = record.TitleKindId;
            List<VeteranHistoryEntry> savedHistory = record.History;
            int savedHistoryCount = savedHistory == null ? 0 : savedHistory.Count;
            RetainerEquipmentService.RetainerReturnReceipt equipmentReceipt = null;

            bool committed = false;
            // 解编是 mod 自己的内部身份转换：名册/履历/装备/身份全部放进 RosterChangeTracker 高层窗口；
            // 否则亲兵模板 −1 会被挂起、原兵种 +1 被配成「升级」，退出窗口的人数兜底还会误判任务消耗。
            RosterChangeTracker.EnterHighLevel();
            try
            {
                try
                {
                    // 1) 名册阶段：亲兵 −1 → 原兵种 +1；每步核对实际数量，不符即抛入补偿。
                    main.MemberRoster.AddToCounts(tpl, -1, false);
                    if (main.MemberRoster.GetTroopCount(tpl) != templateCountBefore - 1)
                        throw new InvalidOperationException("亲兵模板扣减后名册数量不符");
                    main.MemberRoster.AddToCounts(src, 1, false);
                    if (main.MemberRoster.GetTroopCount(src) != sourceCountBefore + 1)
                        throw new InvalidOperationException("原兵种补回后名册数量不符");

                    // 2) 履历阶段：Type7「放回原兵种」。
                    if (record.History == null) record.History = new List<VeteranHistoryEntry>();
                    record.AddHistory(historyEntry);

                    // 3) 装备阶段：专用安全退回（先验证全部槽与组、按 Item+Modifier 快照池；全部入池才清槽，失败池/档案原样）。
                    string equipFailReason;
                    if (!RetainerEquipmentService.TryReturnAllToPool(record, out equipmentReceipt, out equipFailReason))
                        throw new InvalidOperationException(equipFailReason ?? "装备退回失败");

                    // 4) 身份阶段：纯赋值提交（解编回普通士兵 ⇒ 不再持有亲兵专属战斗职位；TroopId 返还原兵种）。
                    record.TroopId = record.SourceTroopId ?? record.TroopId;
                    record.IsRetainer = false;
                    record.RetainerRole = null;
                    record.RetainerGroupId = null;
                    record.TitleKindId = null;
                    committed = true;
                }
                catch (Exception ex)
                {
                    // 补偿：名册按实际差量回原数；装备（若已退回）按回执恢复池快照与原槽引用；履历只撤本次新增；身份复位。
                    string rollbackError = null;
                    try
                    {
                        string rerr;
                        if (!TryRestoreRosterCount(main.MemberRoster, src, sourceCountBefore, out rerr))
                            rollbackError = AppendRollbackError(rollbackError, "原兵种名册：" + rerr);
                        if (!TryRestoreRosterCount(main.MemberRoster, tpl, templateCountBefore, out rerr))
                            rollbackError = AppendRollbackError(rollbackError, "亲兵模板名册：" + rerr);
                    }
                    catch (Exception rex) { rollbackError = AppendRollbackError(rollbackError, "名册回滚异常：" + rex.Message); }
                    try
                    {
                        if (equipmentReceipt != null)
                        {
                            string eerr;
                            if (!RetainerEquipmentService.TryRollbackReturn(record, equipmentReceipt, out eerr))
                                rollbackError = AppendRollbackError(rollbackError, "装备退回回滚未确认：" + (eerr ?? "未知原因"));
                        }
                        if (savedHistory == null)
                        {
                            record.History = null;
                        }
                        else
                        {
                            record.History = savedHistory;
                            while (savedHistory.Count > savedHistoryCount) savedHistory.RemoveAt(savedHistory.Count - 1);
                        }
                        record.TroopId = savedTroopId;
                        record.SourceTroopId = savedSourceTroopId;
                        record.IsRetainer = savedIsRetainer;
                        record.RetainerRole = savedRole;
                        record.RetainerGroupId = savedGroupId;
                        record.TitleKindId = savedTitleKindId;
                    }
                    catch (Exception aex) { rollbackError = AppendRollbackError(rollbackError, "档案回滚异常：" + aex.Message); }
                    reason = "解编失败：" + ex.Message;
                    if (!string.IsNullOrEmpty(rollbackError)) reason += "（回滚异常：" + rollbackError + "）";
                    MeritModSubModule.LogError("亲兵解编异常" + (string.IsNullOrEmpty(rollbackError) ? "（已补偿，状态复原）" : "（补偿不完整：" + rollbackError + "）"), ex);
                }

                if (!committed) return false;

                // 提交后记账：只报日志，不回滚已提交状态，也不把真实成功报成失败。
                try
                {
                    int templateDelta = main.MemberRoster.GetTroopCount(tpl) - templateCountBefore;
                    int sourceDelta = main.MemberRoster.GetTroopCount(src) - sourceCountBefore;
                    MeritDataManager.RecordRetainerRosterDelta(tpl.StringId, templateDelta);
                    MeritDataManager.RecordRetainerRosterDelta(src.StringId, sourceDelta);
                    MeritDebug.Log("亲兵", string.Format("放回原兵种: {0}（{1}）｜扣除亲兵模板={2}｜原兵种={3}｜熟练度保留",
                        record.DisplayName ?? record.InstanceId, record.InstanceId, tpl.StringId, record.TroopId));
                }
                catch (Exception bex)
                {
                    MeritModSubModule.LogError("亲兵解编已提交，但名册差量/日志登记异常", bex);
                }
                return true;
            }
            finally { RosterChangeTracker.ExitHighLevel(); }
        }

        private static string AppendRollbackError(string current, string add)
        {
            if (string.IsNullOrEmpty(add)) return current;
            return string.IsNullOrEmpty(current) ? add : current + "；" + add;
        }

        private static bool TryRestoreRosterCount(TroopRoster roster, CharacterObject troop, int expected, out string error)
        {
            error = null;
            try
            {
                if (roster == null || troop == null) { error = "名册或兵种为空"; return false; }
                int now = roster.GetTroopCount(troop);
                if (now == expected) return true;
                roster.AddToCounts(troop, expected - now, false);
                int after = roster.GetTroopCount(troop);
                if (after != expected) { error = string.Format("{0} 期望{1} 实际{2}", troop.StringId, expected, after); return false; }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>逐人解编；第一项失败即停止，不回滚已成功项。</summary>
        public static void TryReleaseBatch(IEnumerable<VeteranRecord> records, out int attempted, out int success, out int failure, out string firstReason)
        {
            attempted = 0; success = 0; failure = 0; firstReason = null;
            if (records == null) { firstReason = "没有可放回的亲兵"; return; }
            foreach (VeteranRecord record in records)
            {
                attempted++;
                string reason;
                if (TryRelease(record, out reason)) { success++; continue; }
                failure++;
                firstReason = reason ?? "放回原兵种失败";
                break;
            }
        }
    }
}