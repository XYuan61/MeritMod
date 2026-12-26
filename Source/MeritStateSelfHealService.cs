using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 统一状态一致性检测与自愈服务（幂等，读档/每日/建队/面板前按需调用）。
    /// 职责：
    /// 1) 封臣/独立附庸家族成员滞留玩家主队、或残留在侍从名录/squire_前缀时纠偏；
    /// 2) 全图部队名册中同一英雄重复占位（复制人）或侍从名录重复项清理；
    /// 3) 档案生死与 Hero 真实生死反向自愈（含缺 BoundHeroStringId / PromotedDay 的绑定档案）。
    /// </summary>
    public static class MeritStateSelfHealService
    {
        public const string LogTag = "状态自愈";

        public static void RunFullCheck(string source)
        {
            if (Campaign.Current == null) return;
            try
            {
                int vassalsHealed = HealVassalsInMainPartyAndSquireList();
                int dupHeroesHealed = HealDuplicateHeroesInParties();
                int dupSquiresHealed = DeduplicateSquireList();
                int archivesHealed = HealArchiveDeathAndBinding(MeritDataManager.GetCurrentDay());
                WarbandManager.AuditAfterLoad();

                if (vassalsHealed > 0 || dupHeroesHealed > 0 || dupSquiresHealed > 0 || archivesHealed > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[{0}] {1}完成：封臣归位={2}，名册去重={3}，侍从表去重={4}，档案自愈={5}",
                        LogTag, source ?? "巡检", vassalsHealed, dupHeroesHealed, dupSquiresHealed, archivesHealed));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.RunFullCheck异常", ex);
            }
        }

        /// <summary>
        /// 确保单个英雄在全图活跃部队中仅出现于唯一合法位置；
        /// 原生 TroopRoster 对英雄任何负数扣减都会触发 OnHeroRemoved 清空 PartyBelongedTo，
        /// 故清除多余副本后必须显式重建 keep 队的绑定，确保「名册计数 == 1 且 PartyBelongedTo == keep」同时成立。
        /// </summary>
        public static int EnsureHeroUniqueInParties(Hero hero, MobileParty keeperParty, string reason)
        {
            if (hero == null || hero.CharacterObject == null || Campaign.Current == null) return 0;
            int fixedCount = 0;
            try
            {
                CharacterObject co = hero.CharacterObject;
                MobileParty keep = keeperParty ?? hero.PartyBelongedTo;
                List<MobileParty> emptied = new List<MobileParty>();

                if (keep == null)
                {
                    foreach (MobileParty p in MobileParty.All)
                    {
                        if (p == null || !p.IsActive || p.MemberRoster == null) continue;
                        if (p.LeaderHero == hero && p.MemberRoster.GetTroopCount(co) > 0)
                        {
                            keep = p;
                            break;
                        }
                    }
                }

                foreach (MobileParty p in MobileParty.All)
                {
                    if (p == null || !p.IsActive || p.MemberRoster == null) continue;
                    int cnt = p.MemberRoster.GetTroopCount(co);
                    if (cnt <= 0) continue;

                    if (p == keep)
                    {
                        if (cnt > 1)
                        {
                            p.MemberRoster.AddToCounts(co, -(cnt - 1), false);
                            fixedCount += (cnt - 1);
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 部队「{0}」中 {1} 重复占位 x{2} ⇒ 压回 x1（{3}）",
                                SafePartyName(p), SafeHeroName(hero), cnt, reason ?? ""));
                        }
                    }
                    else
                    {
                        p.MemberRoster.RemoveTroop(co, cnt);
                        fixedCount += cnt;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★自愈★ 从非归属部队「{0}」移除重复英雄 {1} x{2}（合法归属={3}｜{4}）",
                            SafePartyName(p), SafeHeroName(hero), cnt,
                            keep != null ? SafePartyName(keep) : "无", reason ?? ""));
                        if (p.MemberRoster != null && p.MemberRoster.TotalManCount == 0
                            && p.LeaderHero == null && p != MobileParty.MainParty)
                            emptied.Add(p);
                    }
                }

                // ：被清空的非归属部队若成了 0 人空壳，立即回收 ——
                // 空壳无队长、无成员，原生遭遇它会走 GetConversationCharacterPartyLeader 返回 null 的路径（会见崩溃）。
                for (int i = 0; i < emptied.Count; i++)
                {
                    MobileParty p = emptied[i];
                    try
                    {
                        if (p == null || !p.IsActive || p == MobileParty.MainParty) continue;
                        if (p.LeaderHero != null || (p.MemberRoster != null && p.MemberRoster.TotalManCount > 0)) continue;
                        DestroyPartyAction.Apply(null, p);
                        MeritDebug.LogPermanent(LogTag, string.Format("★自愈★ 空壳部队已回收：{0}（{1}）", SafePartyName(p), reason ?? ""));
                    }
                    catch (Exception ex) { MeritModSubModule.LogError("空壳部队回收异常", ex); }
                }

                // 清除副本或扣减计数会触发原生 OnHeroRemoved 清空 PartyBelongedTo，这里按双条件统一重绑与回读校验
                if (keep != null && keep.IsActive)
                {
                    int keepCount = keep.MemberRoster != null ? keep.MemberRoster.GetTroopCount(co) : 0;
                    if (hero.PartyBelongedTo != keep || keepCount != 1)
                    {
                        if (keepCount > 0 && keep.MemberRoster != null)
                        {
                            keep.MemberRoster.RemoveTroop(co, keepCount);
                        }
                        AddHeroToPartyAction.Apply(hero, keep, false);
                        if (keep.MemberRoster != null && keep.MemberRoster.GetTroopCount(co) <= 0)
                        {
                            keep.MemberRoster.AddToCounts(co, 1, false);
                            if (hero.PartyBelongedTo != keep)
                                AddHeroToPartyAction.Apply(hero, keep, false);
                        }
                        fixedCount++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★自愈★ 重建 {0} 在部队「{1}」的唯一归属（计数={2}，归属匹配={3}｜{4}）",
                            SafeHeroName(hero), SafePartyName(keep),
                            keep.MemberRoster != null ? keep.MemberRoster.GetTroopCount(co) : -1,
                            hero.PartyBelongedTo == keep, reason ?? ""));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.EnsureHeroUniqueInParties异常", ex);
            }
            return fixedCount;
        }

        /// <summary>
        /// 1) 玩家附庸家族成员（PlayerVassals，Clan != PlayerClan）不应留在玩家主队，也不应留在侍从体系（Squires / squire_前缀）。
        /// 2) 含历史遗留 squire_ 前缀的玩家附庸成员走专用通道补转为 knight_ 前缀（成功后再注销 Squires 记录，失败不动原账）。
        /// </summary>
        public static int HealVassalsInMainPartyAndSquireList()
        {
            if (Campaign.Current == null) return 0;
            int fixedCount = 0;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                MobileParty main = MobileParty.MainParty;
                var targets = new Dictionary<string, Hero>(StringComparer.Ordinal);

                // 唯一资格来源：有效玩家附庸家族（PlayerVassals 中 IsActive，且 Clan != PlayerClan）
                List<VassalClanRecord> playerVassals = VassalClanManager.PlayerVassals;
                if (playerVassals != null)
                {
                    for (int i = 0; i < playerVassals.Count; i++)
                    {
                        VassalClanRecord rec = playerVassals[i];
                        if (rec == null || !rec.IsActive) continue;
                        Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                        if (clan == null || clan == playerClan) continue;
                        if (clan.Heroes == null) continue;
                        foreach (Hero h in clan.Heroes)
                        {
                            if (h != null && h.IsAlive && !string.IsNullOrEmpty(h.StringId))
                                targets[h.StringId] = h;
                        }
                    }
                }

                foreach (Hero h in new List<Hero>(targets.Values))
                {
                    Clan targetClan = h.Clan;
                    if (targetClan == null || targetClan == playerClan) continue;
                    bool touched = false;

                    // ① 从玩家主队移除（若该封臣自身已有合法独立部队，清理主队副本后立即稳固原队归属）
                    if (main != null && main.MemberRoster != null)
                    {
                        int inMain = h.CharacterObject != null ? main.MemberRoster.GetTroopCount(h.CharacterObject) : 0;
                        if (h.PartyBelongedTo == main || inMain > 0)
                        {
                            MobileParty ownParty = (h.PartyBelongedTo != null && h.PartyBelongedTo != main && h.PartyBelongedTo.IsActive)
                                ? h.PartyBelongedTo
                                : null;
                            if (inMain > 0) main.MemberRoster.RemoveTroop(h.CharacterObject, inMain);
                            if (ownParty != null)
                                EnsureHeroUniqueInParties(h, ownParty, "封臣主队去重");
                            touched = true;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 封臣 {0}（家族={1}）异常滞留在玩家主队 ⇒ 已移除",
                                SafeHeroName(h), SafeClanName(targetClan)));
                        }
                    }

                    // ② 历史遗留 squire_ 前缀 ⇒ 必须先成功迁移为 knight_，成功后再注销 Squires 记录；失败则保留原账且不计修复
                    if (SquireManager.IsSquire(h))
                    {
                        string oldId = h.StringId;
                        string detail;
                        bool swapped = HeroIdentitySwapService.TryMigrateVassalPrefixToKnight(h, out detail);
                        if (swapped)
                        {
                            if (SquireManager.Squires != null)
                                SquireManager.Squires.RemoveAll(s => s != null && (s.HeroStringId == oldId || s.HeroStringId == h.StringId));
                            touched = true;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 封臣 {0} 原 squire_ 前缀已迁移为 {1}（家族={2}），侍从名录已同步注销",
                                SafeHeroName(h), h.StringId, SafeClanName(targetClan)));
                        }
                        else
                        {
                            MeritModSubModule.LogError(string.Format(
                                "[{0}] 封臣 {1}（{2}）前缀迁移失败（保留原侍从名录）：{3}",
                                LogTag, SafeHeroName(h), oldId, detail ?? "未知"), null);
                        }
                    }
                    else if (SquireManager.Squires != null)
                    {
                        // 非 squire_ 前缀（已是 knight_）才直接注销残留的 Squires 条目
                        int removedSquires = SquireManager.Squires.RemoveAll(s => s != null && s.HeroStringId == h.StringId);
                        if (removedSquires > 0)
                        {
                            touched = true;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 封臣 {0} 仍残留侍从名录 x{1} ⇒ 已注销",
                                SafeHeroName(h), removedSquires));
                        }
                    }

                    // ③ 若此刻无部队、非囚犯且无定居点停留，安置回其骑士领/封地/主城
                    if (touched && h.PartyBelongedTo == null && !h.IsPrisoner && h.PartyBelongedToAsPrisoner == null && h.StayingInSettlement == null)
                    {
                        if (!h.IsActive)
                        {
                            try { h.ChangeState(Hero.CharacterStates.Active); } catch { }
                        }
                        Settlement home = ResolveVassalHomeSettlement(targetClan);
                        if (home != null && h.IsActive)
                        {
                            try
                            {
                                h.StayingInSettlement = home;
                                MeritDebug.LogPermanent(LogTag, string.Format(
                                    "★自愈★ 封臣 {0} 已安置回封地「{1}」",
                                    SafeHeroName(h), home.Name != null ? home.Name.ToString() : home.StringId));
                            }
                            catch (Exception sex)
                            {
                                MeritModSubModule.LogError("封臣自愈安置定居点异常", sex);
                            }
                        }
                    }

                    if (touched) fixedCount++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.HealVassalsInMainPartyAndSquireList异常", ex);
            }
            return fixedCount;
        }

        private static Settlement ResolveVassalHomeSettlement(Clan clan)
        {
            if (clan == null) return null;
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                if (rec != null)
                {
                    if (!string.IsNullOrEmpty(rec.EstateVillageId))
                    {
                        Settlement v = VassalClanManager.ResolveVillage(rec.EstateVillageId);
                        if (v != null) return v;
                    }
                    if (rec.DomainSettlementIds != null)
                    {
                        for (int i = 0; i < rec.DomainSettlementIds.Count; i++)
                        {
                            Settlement s = Settlement.Find(rec.DomainSettlementIds[i]);
                            if (s != null) return s;
                        }
                    }
                }
                if (clan.Settlements != null && clan.Settlements.Count > 0)
                    return clan.Settlements[0];
                if (clan.HomeSettlement != null)
                    return clan.HomeSettlement;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 扫描全图活跃部队，确保没有任何英雄在名册中数量 &gt; 1 或同时挂在多个部队名册里。
        /// </summary>
        public static int HealDuplicateHeroesInParties()
        {
            if (Campaign.Current == null) return 0;
            int fixedCount = 0;
            try
            {
                // 第一遍只读收集：绝不在选定保留队前修改任何名册，防止原生 OnHeroRemoved 提前清空 PartyBelongedTo
                var partyOccurrences = new Dictionary<Hero, List<MobileParty>>();
                var hasOverCount = new HashSet<Hero>();
                foreach (MobileParty p in MobileParty.All)
                {
                    if (p == null || !p.IsActive || p.MemberRoster == null) continue;
                    for (int i = 0; i < p.MemberRoster.Count; i++)
                    {
                        var el = p.MemberRoster.GetElementCopyAtIndex(i);
                        if (el.Character == null || !el.Character.IsHero || el.Character.HeroObject == null) continue;
                        Hero h = el.Character.HeroObject;
                        if (el.Number > 1) hasOverCount.Add(h);
                        List<MobileParty> list;
                        if (!partyOccurrences.TryGetValue(h, out list))
                        {
                            list = new List<MobileParty>();
                            partyOccurrences[h] = list;
                        }
                        if (!list.Contains(p)) list.Add(p);
                    }
                }

                // 第二遍先确定修改前的合法保留队，再定向执行去重与重绑
                foreach (var kv in partyOccurrences)
                {
                    Hero h = kv.Key;
                    List<MobileParty> list = kv.Value;
                    bool needFix = hasOverCount.Contains(h) || list.Count > 1
                        || (list.Count == 1 && h.PartyBelongedTo != list[0]);
                    if (!needFix) continue;

                    MobileParty keeper = null;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i].LeaderHero == h) { keeper = list[i]; break; }
                    }
                    if (keeper == null && h.PartyBelongedTo != null && list.Contains(h.PartyBelongedTo))
                        keeper = h.PartyBelongedTo;
                    if (keeper == null && list.Count > 0)
                        keeper = list[0];

                    fixedCount += EnsureHeroUniqueInParties(h, keeper, "全图名册去重");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.HealDuplicateHeroesInParties异常", ex);
            }
            return fixedCount;
        }

        /// <summary>侍从名录按 HeroStringId 去重</summary>
        public static int DeduplicateSquireList()
        {
            if (SquireManager.Squires == null || SquireManager.Squires.Count <= 1) return 0;
            int removed = 0;
            try
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = SquireManager.Squires.Count - 1; i >= 0; i--)
                {
                    SquireInfo info = SquireManager.Squires[i];
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId))
                    {
                        SquireManager.Squires.RemoveAt(i);
                        removed++;
                        continue;
                    }
                    if (!seen.Add(info.HeroStringId))
                    {
                        SquireManager.Squires.RemoveAt(i);
                        removed++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★自愈★ 移除重复侍从名录条目：{0}", info.HeroStringId));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.DeduplicateSquireList异常", ex);
            }
            return removed;
        }

        /// <summary>
        /// 扩展版档案生死与绑定修复：
        /// 1) 补齐 SquireInfo.SourceVeteranId 与档案 PromotedDay/BoundHeroStringId 断裂；
        /// 2) 对所有已绑定英雄（无论是否漏了 IsPromoted），若英雄存活且档案标死 ⇒ 恢复在役。
        /// </summary>
        public static int HealArchiveDeathAndBinding(int currentDay)
        {
            if (Campaign.Current == null || MeritDataManager.Veterans == null) return 0;
            int healed = 0;
            try
            {
                var vetById = new Dictionary<string, VeteranRecord>(StringComparer.Ordinal);
                for (int i = 0; i < MeritDataManager.Veterans.Count; i++)
                {
                    VeteranRecord v = MeritDataManager.Veterans[i];
                    if (v != null && !string.IsNullOrEmpty(v.InstanceId))
                        vetById[v.InstanceId] = v;
                }

                // 先对齐 SquireInfo.SourceVeteranId 指向的老兵档案（防止缺 BoundHeroStringId / PromotedDay）
                if (SquireManager.Squires != null)
                {
                    for (int i = 0; i < SquireManager.Squires.Count; i++)
                    {
                        SquireInfo sq = SquireManager.Squires[i];
                        if (sq == null || string.IsNullOrEmpty(sq.SourceVeteranId) || string.IsNullOrEmpty(sq.HeroStringId))
                            continue;
                        VeteranRecord rec;
                        if (!vetById.TryGetValue(sq.SourceVeteranId, out rec) || rec == null) continue;
                        if (string.IsNullOrEmpty(rec.BoundHeroStringId))
                        {
                            rec.BoundHeroStringId = sq.HeroStringId;
                            healed++;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 补齐侍从档案绑定：{0} ⇒ {1}", rec.InstanceId, sq.HeroStringId));
                        }
                        if (!rec.IsPromoted)
                        {
                            rec.PromotedDay = sq.PromotionDay > 0 ? sq.PromotionDay : currentDay;
                            healed++;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★自愈★ 补齐侍从档案 PromotedDay：{0}（{1}）", sq.HeroStringId, rec.InstanceId));
                        }
                    }
                }

                // 对所有绑定了英雄的档案做生死一致校验
                for (int i = 0; i < MeritDataManager.Veterans.Count; i++)
                {
                    VeteranRecord vet = MeritDataManager.Veterans[i];
                    if (vet == null || string.IsNullOrEmpty(vet.BoundHeroStringId)) continue;
                    Hero hero = MeritDataManager.FindBoundHero(vet.BoundHeroStringId);
                    if (hero == null) continue;

                    if (!vet.IsPromoted)
                    {
                        vet.PromotedDay = currentDay;
                        healed++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★自愈★ 补齐英雄绑定档案 PromotedDay：{0}（{1}）", vet.BoundHeroStringId, vet.InstanceId));
                    }

                    if (hero.IsAlive && vet.DeathDay.HasValue)
                    {
                        int wasDay = vet.DeathDay.Value;
                        vet.DeathDay = null;
                        healed++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★自愈★ 档案「{0}」原本标记阵亡(第{1}天)，但英雄仍存活 ⇒ 已恢复在役",
                            vet.BoundHeroStringId, wasDay));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritStateSelfHealService.HealArchiveDeathAndBinding异常", ex);
            }
            return healed;
        }

        private static string SafeHeroName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : (h != null ? h.StringId : "null"); }
            catch { return "Hero"; }
        }

        private static string SafeClanName(Clan c)
        {
            try { return c != null && c.Name != null ? c.Name.ToString() : (c != null ? c.StringId : "null"); }
            catch { return "Clan"; }
        }

        private static string SafePartyName(MobileParty p)
        {
            try { return p != null && p.Name != null ? p.Name.ToString() : (p != null ? p.StringId : "null"); }
            catch { return "Party"; }
        }
    }
}
