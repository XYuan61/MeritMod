using System;
using System.Collections.Generic;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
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

        /// <summary>取唯一通用亲兵兵种模板（merit_retainer）。</summary>
        public static CharacterObject GetTemplate()
        {
            return GetCharacterObject(RetainerConstants.TroopId);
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
                CharacterObject tpl = GetTemplate();
                if (tpl == null) return 0;
                int expected = CountActiveRetainers();
                int actual = main.MemberRoster.GetTroopCount(tpl);
                if (actual < expected)
                {
                    int diff = expected - actual;
                    main.MemberRoster.AddToCounts(tpl, diff, false);
                    MeritDebug.Log("亲兵", string.Format("★亲兵补回★ 主队亲兵名册 {0} < 主队亲兵档案 {1}，补回 {2} 人（疑似任务/系统消耗）", actual, expected, diff));
                    return diff;
                }
                if (actual > expected)
                {
                    MeritDebug.Log("亲兵", string.Format("★亲兵多出★ 主队亲兵名册 {0} > 主队亲兵档案 {1}（未自动删除，待查）", actual, expected));
                }
                return 0;
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵名册对账异常", ex); return 0; }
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
            CharacterObject tpl = GetTemplate();
            if (tpl == null) { reason = "亲兵兵种模板未加载（" + RetainerConstants.TroopId + "）"; return false; }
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
            string role = DefaultRoleFor(src);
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
                        "编为亲兵: {0}（{1}）｜原兵种={2}｜兵种组={3}｜费用={4}｜亲兵={5}/{6}",
                        record.DisplayName ?? record.InstanceId, record.InstanceId, record.TroopId, role, cost,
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
            MobileParty main = MobileParty.MainParty;
            if (main == null) { reason = "找不到玩家部队"; return false; }
            CharacterObject tpl = GetTemplate();
            if (tpl == null) { reason = "亲兵兵种模板未加载"; return false; }
            CharacterObject src = GetCharacterObject(record.SourceTroopId ?? record.TroopId);
            if (src == null) { reason = "找不到原兵种模板：" + (record.SourceTroopId ?? record.TroopId); return false; }
            if (main.MemberRoster.GetTroopCount(tpl) <= 0) { reason = "玩家部队里没有可放回的亲兵"; return false; }
            int templateCountBefore = main.MemberRoster.GetTroopCount(tpl);
            int sourceCountBefore = main.MemberRoster.GetTroopCount(src);
            try
            {
                // 解编是 mod 自己的内部身份转换：退装备 → 名册「亲兵 −1、原兵种 +1」→ 档案身份复位。
                // 整段放进 RosterChangeTracker 的高层窗口：否则亲兵模板 −1 会被挂起、原兵种 +1 被配成「升级」，
                // 退出窗口的瞬间人数兜底还会把 tracked(merit_retainer)=1 / actual=0 当成任务消耗，把这条亲兵档案自己标遣散。
                RosterChangeTracker.EnterHighLevel();
                try
                {
                    // 1) 身上装备退回组池（失败不阻塞解编，但记错误）
                    try { RetainerEquipmentService.ReturnAllToPool(record); }
                    catch (Exception wex) { MeritModSubModule.LogError("亲兵解编·退装备异常", wex); }
                    record.RetainerEquipment = new List<RetainerEquipSlot>();
                    // 2) 名册：亲兵 −1 → 原兵种 +1
                    main.MemberRoster.AddToCounts(tpl, -1, false);
                    main.MemberRoster.AddToCounts(src, 1, false);
                    // 3) 身份与履历（保留熟练度与 RetainerDay）
                    int day = MeritDataManager.GetCurrentDay();
                    record.AddHistory(VeteranHistoryEntry.CreateRetainerRelease(day, SafeTroopName(src, record.SourceTroopId ?? record.TroopId)));
                    record.IsRetainer = false;
                    record.RetainerRole = null;
                    record.RetainerGroupId = null;
                    record.TitleKindId = null;   // 解编回普通士兵 ⇒ 不再持有亲兵专属战斗职位
                    int templateDelta = main.MemberRoster.GetTroopCount(tpl) - templateCountBefore;
                    int sourceDelta = main.MemberRoster.GetTroopCount(src) - sourceCountBefore;
                    MeritDataManager.RecordRetainerRosterDelta(tpl.StringId, templateDelta);
                    MeritDataManager.RecordRetainerRosterDelta(src.StringId, sourceDelta);
                    MeritDebug.Log("亲兵", string.Format("放回原兵种: {0}（{1}）｜原兵种={2}｜熟练度保留",
                        record.DisplayName ?? record.InstanceId, record.InstanceId, record.SourceTroopId ?? record.TroopId));
                    return true;
                }
                finally { RosterChangeTracker.ExitHighLevel(); }
            }
            catch (Exception ex)
            {
                reason = "解编失败：" + ex.Message;
                MeritModSubModule.LogError("亲兵解编异常", ex);
                return false;
            }
        }
    }
}