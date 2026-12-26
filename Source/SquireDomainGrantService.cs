using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【传奇骑士 · 领地级分封与剥夺】（⭐  **计划书 T7**，依据 `_计划书_侍从体系2.0改造.md` §四 T7）
    ///
    /// 维护者原话：「直到传奇骑士，**接受领地级别分封**，方式和**原版同伴一样**，不过按照中央集权的设想，
    ///   **也可以随时剥夺**。」＋  补充：「**剥夺不扣关系**」。
    ///
    /// 【两条范式，别混】
    ///   · **村庄级 = 骑士领**：只把村庄**绑在家族身上**（`Clan.SetInitialHomeSettlement`），**主权不变**；
    ///     ⛔ 那条路**仍然绝不调** `ChangeOwnerOfSettlementAction`（`KnightEstateRecord` 的铁律只管这一条）。
    ///   · **领地级（城镇/城堡）= 本服务**：**真的转移主权**（`ChangeOwnerOfSettlementAction.ApplyByGift`，
    ///     与原生"同伴分封"**同一个动作**），所以**必须落档**才知道该剥夺谁 ⇒ `VassalClanRecord.DomainSettlementIds`。
    ///
    /// 【拦截补丁现状】（维护者定）
    ///   · 原 `VassalNativeFiefBlockPatch`（拦原生「同伴→领主」对话条件）**已退役删除** ——
    ///     恢复原版同伴的分封；本服务直接调 `ApplyByGift` 本来就不受它影响；
    ///   · `VassalSettlementGrantBlockPatch` 仍只挂 `ApplyByKingDecision`，不拦 `ApplyByGift`；
    ///   ⇒ 本服务直接调 `ApplyByGift` **不会被任何补丁拦住**。
    ///
    /// 【唯一的写入口】`GrantDomain` / `RevokeDomain` —— ⛔ 不许别处直接调 `ApplyByGift`。
    /// </summary>
    internal static class SquireDomainGrantService
    {
        /// <summary>日志标签（搜 `[领地]`）</summary>
        public const string LogTag = "领地";

        /// <summary>接受领地级分封所需的军衔档（**5 = 传奇骑士**）</summary>
        public const int MinRankForDomain = 5;

        // ══════════════════════ 只读查询 ══════════════════════

        /// <summary>该附庸领袖是否够格接受/迁移领地级分封（军衔 ≥ 5、已有附庸家族、玩家宗主、家族领袖）</summary>
        public static bool IsEligible(Hero squire, out string reason)
        {
            reason = null;
            if (squire == null) { reason = "找不到该侍从"; return false; }

            int rank = SquireRank.GetRank(squire);
            if (rank < MinRankForDomain)
            {
                reason = string.Format("他的军衔只有「{0}」（需要「{1}」才能受领地级封地）",
                    SquireRank.GetRankName(rank), SquireRank.GetRankName(MinRankForDomain));
                return false;
            }

            // ⚠️ 领地落到他的**附庸家族**，不是玩家家族；只认玩家宗主的封臣（AI 附属不参与）
            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec == null || !rec.IsActive)
            {
                reason = "他还没有自己的附庸家族（先给他封一处村庄骑士领，再来谈领地）";
                return false;
            }
            if (!VassalClanManager.IsPlayerSuzerain(rec))
            {
                reason = "他不是你的附庸（AI 附属家族不能拿你的领地）";
                return false;
            }
            if (!squire.IsClanLeader)
            {
                reason = "他目前不是自己家族的领袖（领地只能封给家族领袖）";
                return false;
            }
            return true;
        }

        /// <summary>指定据点能不能**直接授予**该附庸（无地才能走这里；有地请走迁移）</summary>
        public static bool CanGrantDomain(Hero squire, Settlement s, out string reason)
        {
            reason = null;
            if (!IsEligible(squire, out reason)) return false;
            // ⭐ 一户一地：村 / 城/堡只能有一处；有地时换地走迁移，不能直接再加
            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec != null && !VassalClanManager.IsLandless(rec))
            {
                reason = "他名下已有封地（村或城/堡）；一户一地，换地请走迁移。";
                return false;
            }
            Hero player = Hero.MainHero;
            if (player == null || player.Gold < VassalClanService.TotalCost)
            {
                reason = string.Format("金币不足（需要 {0} 才能封领地）", VassalClanService.TotalCost);
                return false;
            }
            return CanGrantDomainTarget(s, out reason);
        }

        /// <summary>迁移目标判据：不看“当前有没有地”，只看目标本身（换地由调用方先撤旧）</summary>
        public static bool CanMigrateDomain(Hero squire, Settlement s, out string reason)
        {
            reason = null;
            if (!IsEligible(squire, out reason)) return false;
            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec == null) { reason = "找不到他的附庸家族记录"; return false; }
            if (VassalClanManager.CountFiefsByClan(rec) > 1)
            {
                reason = "一户多地异常：他名下有多处封地，请先清理再迁移。";
                return false;
            }
            Hero player = Hero.MainHero;
            if (player == null || player.Gold < VassalClanService.TotalCost)
            {
                reason = string.Format("金币不足（需要 {0} 才能迁领地）", VassalClanService.TotalCost);
                return false;
            }
            return CanGrantDomainTarget(s, out reason);
        }

        private static bool CanGrantDomainTarget(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "目标据点为空"; return false; }

            if (!s.IsFortification)
            {
                reason = "只能封**城镇 / 城堡**级领地（村庄请走骑士领那条路）";
                return false;
            }
            if (s.OwnerClan == null) { reason = "该据点没有归属家族"; return false; }
            if (s.OwnerClan != Clan.PlayerClan)
            {
                reason = string.Format("「{0}」不属于你的家族，不能拿来封", SafeName(s));
                return false;
            }
            if (s.Town != null && s.Town.IsOwnerUnassigned)
            {
                reason = "该据点当前处于无主状态，暂不能封";
                return false;
            }
            if (IsAlreadyGranted(s))
            {
                reason = "该据点已经封给某个附庸家族了";
                return false;
            }
            return true;
        }

        /// <summary>该侍从现在可以受封的据点清单（城镇/城堡，玩家家族名下，未封出）</summary>
        public static List<Settlement> GetGrantableDomains(Hero squire)
        {
            var list = new List<Settlement>();
            string reason;
            if (!IsEligible(squire, out reason)) return list;
            // 一户一地：已有村/城/堡 ⇒ 不能直接加，换地走迁移（P0-1）
            var existing = VassalClanManager.FindByHero(squire);
            if (existing != null && !VassalClanManager.IsLandless(existing)) return list;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                if (playerClan == null) return list;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (s.OwnerClan != playerClan) continue;
                    if (IsAlreadyGranted(s)) continue;
                    list.Add(s);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取可封据点异常（按空处理）: " + ex.Message);
            }
            return list;
        }

        /// <summary>迁移可选的大定居点（不看当前封地；排除已封出的，含当前所在地则不在列表里）</summary>
        public static List<Settlement> GetMigratableDomains(Hero squire)
        {
            var list = new List<Settlement>();
            string reason;
            if (!IsEligible(squire, out reason)) return list;
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByHero(squire);
                if (rec == null || VassalClanManager.CountFiefsByClan(rec) > 1) return list;
                Clan playerClan = Clan.PlayerClan;
                if (playerClan == null) return list;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (s.OwnerClan != playerClan) continue;
                    if (IsAlreadyGranted(s)) continue;
                    list.Add(s);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取可迁移据点异常（按空处理）: " + ex.Message);
            }
            return list;
        }

        /// <summary>某个附庸家族名下的领地（可剥夺清单）</summary>
        public static List<Settlement> GetGrantedDomains(VassalClanRecord rec)
        {
            var list = new List<Settlement>();
            if (rec == null || rec.DomainSettlementIds == null) return list;
            for (int i = 0; i < rec.DomainSettlementIds.Count; i++)
            {
                string id = rec.DomainSettlementIds[i];
                if (string.IsNullOrEmpty(id)) continue;
                try
                {
                    Settlement s = Settlement.Find(id);
                    if (s != null) list.Add(s);
                }
                catch { }
            }
            return list;
        }

        /// <summary>该据点是否已被某个附庸家族受封（查全部记录）</summary>
        public static bool IsAlreadyGranted(Settlement s)
        {
            if (s == null) return false;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive || rec.DomainSettlementIds == null) continue;
                    for (int j = 0; j < rec.DomainSettlementIds.Count; j++)
                        if (rec.DomainSettlementIds[j] == s.StringId) return true;
                }
            }
            catch { }
            return false;
        }

        // ══════════════════════ 写入口 ══════════════════════

        /// <summary>
        /// ⭐ **授予领地（唯一写入口）**：调原生 `ApplyByGift` 把据点主权交给该侍从的家族 + 落档 + 日志。
        /// ⚠️ 判据一律走 `CanGrantDomain`（⛔ 别在这里另写一份）。
        /// </summary>
        public static bool GrantDomain(Hero squire, Settlement s, out string detail)
        {
            return GrantDomainCore(squire, s, true, out detail);
        }

        /// <summary>领地迁移/回滚共用：`charge=false` 用于回滚旧领地（不二次收费）。</summary>
        private static bool GrantDomainCore(Hero squire, Settlement s, bool charge, out string detail)
        {
            detail = null;
            string reason;
            if (charge)
            {
                if (!CanGrantDomain(squire, s, out reason)) { detail = reason; return false; }
            }
            else
            {
                if (!IsEligible(squire, out reason)) { detail = reason; return false; }
                if (!CanGrantDomainTarget(s, out reason)) { detail = reason; return false; }
            }

            Hero player = Hero.MainHero;
            bool paid = false;
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByHero(squire);
                if (rec == null) { detail = "找不到他的附庸家族记录"; return false; }
                if (charge && !VassalClanManager.IsLandless(rec))
                {
                    detail = "他名下已有封地（村或城/堡）；一户一地，换地请走迁移。";
                    return false;
                }
                if (charge && (player == null || player.Gold < VassalClanService.TotalCost))
                {
                    detail = string.Format("金币不足（需要 {0}）", VassalClanService.TotalCost);
                    return false;
                }

                string before = SafeName(s);
                Clan beforeClan = s.OwnerClan;

                if (charge)
                {
                    GiveGoldAction.ApplyBetweenCharacters(player, null, VassalClanService.TotalCost, true);
                    paid = true;
                }

                // ⭐ 原生动作（与"同伴分封"同一个）：真的把据点主权转给他的家族
                ChangeOwnerOfSettlementAction.ApplyByGift(s, squire);

                if (rec.DomainSettlementIds == null) rec.DomainSettlementIds = new List<string>();
                if (!rec.DomainSettlementIds.Contains(s.StringId)) rec.DomainSettlementIds.Add(s.StringId);

                // 家族首页指向新领地（与村庄骑士领的 `TryGrantEstate` 同口径；失败不拦授予）
                try
                {
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan != null) clan.SetInitialHomeSettlement(s);
                }
                catch (Exception hx) { MeritDebug.Log(LogTag, "[领地] SetInitialHomeSettlement 失败: " + hx.Message); }

                // 带队总督：授予/迁移后直接设（只认始祖本人、只限自己封地）
                try { VassalGovernorService.SetForDomain(rec, s); }
                catch (Exception gx) { MeritDebug.Log(LogTag, "[领地] 设总督失败: " + gx.Message); }

                MeritDebug.Log(LogTag, string.Format(
                    "[领地] {0} 受封领地「{1}」：归属 {2} ⇒ {3}（军衔 {4}；⚠️ 这是**真转移主权**，与村庄骑士领的「只绑定」不同）",
                    squire.Name, before,
                    beforeClan != null && beforeClan.Name != null ? beforeClan.Name.ToString() : "（无）",
                    squire.Clan != null && squire.Clan.Name != null ? squire.Clan.Name.ToString() : "（无）",
                    SquireRank.GetRankName(SquireRank.GetRank(squire))));
                detail = string.Format("已把「{0}」封给他", before);
                return true;
            }
            catch (Exception ex)
            {
                if (paid)
                {
                    try { GiveGoldAction.ApplyBetweenCharacters(null, player, VassalClanService.TotalCost, true); }
                    catch { }
                }
                MeritModSubModule.LogError("SquireDomainGrantService.GrantDomainCore异常", ex);
                detail = "授予异常（已写日志）";
                return false;
            }
        }

        /// <summary>
        /// ⭐ **迁移封地（唯一写入口）**：村→城/堡、城/堡→村、城/堡→城/堡。
        /// ⚠️ 一户一地：迁移 = 先撤旧、再封新；只动记录/主权，**他的队伍原样不动**。
        /// ⚠️ 失败回滚：村庄旧领记录放回（旧村驻军已撤）；领地旧主权尝试重新封回。
        /// </summary>
        public static bool TryMigrateFief(Hero squire, Settlement target, out string detail)
        {
            detail = null;
            if (squire == null || target == null) { detail = "目标为空"; return false; }
            string reason;
            if (!IsEligible(squire, out reason)) { detail = reason; return false; }

            VassalClanRecord rec = VassalClanManager.FindByHero(squire);
            if (rec == null || !rec.IsActive) { detail = "找不到他的附庸家族记录"; return false; }

            bool hasVillage = VassalClanManager.HasVillageEstate(rec);
            int domainCount = VassalClanManager.CountDomains(rec);
            if (!hasVillage && domainCount == 0)
            {
                detail = "他名下没有封地；直接授予即可。";
                return false;
            }
            if (hasVillage && domainCount > 0)
            {
                detail = "一户多地异常：他名下同时有村和城/堡，请先清理再迁移。";
                MeritDebug.LogPermanent(LogTag, "★迁移被拦：一户多地★ " + rec.ClanId);
                return false;
            }

            if (target.IsFortification)
            {
                if (!CanMigrateDomain(squire, target, out reason)) { detail = reason; return false; }

                if (hasVillage)
                {
                    KnightEstateRecord oldEstate = VassalClanManager.FindEstateByClan(rec.ClanId);
                    Settlement oldVillage = oldEstate != null ? VassalClanManager.ResolveVillage(oldEstate.VillageId) : null;
                    string oldName = oldEstate != null ? oldEstate.DisplayName : "旧骑士领";

                    string revokeDetail;
                    if (!VassalClanService.TryRevoke(rec, out revokeDetail, true))
                    {
                        detail = "拆旧骑士领失败：" + revokeDetail;
                        return false;
                    }

                    string grantDetail;
                    if (!GrantDomainCore(squire, target, true, out grantDetail))
                    {
                        RestoreEstate(rec, oldEstate, oldVillage);
                        detail = "迁到大定居点失败，旧骑士领已恢复（旧村驻军已撤）：" + grantDetail;
                        return false;
                    }

                    detail = string.Format("已把「{0}」迁到「{1}」；旧村驻军已撤，他的队伍与家族未动。",
                        oldName, SafeName(target));
                    MeritDebug.Log(LogTag, string.Format(
                        "[领地] 迁移完成（村→城/堡）：{0}｜{1} 撤销 ⇒ {2} 受封",
                        SquireName(squire), oldName, SafeName(target)));
                    return true;
                }

                List<Settlement> domains = GetGrantedDomains(rec);
                if (domains.Count == 0) { detail = "他名下没有可撤的领地"; return false; }
                if (domains.Count > 1) { detail = string.Format("一户多地异常：他名下有 {0} 处领地", domains.Count); return false; }
                Settlement oldDomain = domains[0];
                if (oldDomain.StringId == target.StringId) { detail = "新旧据点相同，不用迁。"; return false; }

                string revokeDetail2;
                if (!RevokeDomain(oldDomain, out revokeDetail2))
                {
                    detail = "撤旧领地失败：" + revokeDetail2;
                    return false;
                }

                string grantDetail2;
                if (!GrantDomainCore(squire, target, true, out grantDetail2))
                {
                    string rollbackDetail;
                    bool rollback = GrantDomainCore(squire, oldDomain, false, out rollbackDetail);
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★迁移回滚★ 城/堡换地失败：{0}；旧领地「{1}」重新封回={2}（{3}）",
                        grantDetail2, SafeName(oldDomain), rollback, rollbackDetail));
                    detail = "换领地失败，已尝试回滚旧领地：" + grantDetail2;
                    return false;
                }

                detail = string.Format("已把「{0}」换成「{1}」；旧领地已回你的家族。", SafeName(oldDomain), SafeName(target));
                MeritDebug.Log(LogTag, string.Format(
                    "[领地] 迁移完成（城/堡→城/堡）：{0}｜{1} 撤销 ⇒ {2} 受封",
                    SquireName(squire), SafeName(oldDomain), SafeName(target)));
                return true;
            }

            if (target.IsVillage)
            {
                Hero player = Hero.MainHero;
                if (player == null || player.Gold < VassalClanService.TotalCost)
                {
                    detail = string.Format("金币不足（需要 {0} 才能换村庄）", VassalClanService.TotalCost);
                    return false;
                }
                string villageReason;
                if (!VassalClanService.CanEnfeoffVillage(target, out villageReason)) { detail = villageReason; return false; }

                if (hasVillage)
                {
                    return VassalClanService.TryMoveEstate(rec, target, out detail);
                }

                List<Settlement> domains = GetGrantedDomains(rec);
                if (domains.Count == 0) { detail = "他名下没有可撤的领地"; return false; }
                if (domains.Count > 1) { detail = string.Format("一户多地异常：他名下有 {0} 处领地", domains.Count); return false; }
                Settlement oldDomain = domains[0];

                string revokeDetail;
                if (!RevokeDomain(oldDomain, out revokeDetail))
                {
                    detail = "撤旧领地失败：" + revokeDetail;
                    return false;
                }

                string grantDetail;
                if (!VassalClanService.TryGrantEstate(squire, target, out grantDetail))
                {
                    string rollbackDetail;
                    bool rollback = GrantDomainCore(squire, oldDomain, false, out rollbackDetail);
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★迁移回滚★ 领地换村庄失败：{0}；旧领地「{1}」重新封回={2}（{3}）",
                        grantDetail, SafeName(oldDomain), rollback, rollbackDetail));
                    detail = "换成村庄失败，已尝试回滚旧领地：" + grantDetail;
                    return false;
                }

                detail = string.Format("已把「{0}」换成村庄骑士领「{1}」（建设费按村庄规则）。", SafeName(oldDomain), SafeName(target));
                MeritDebug.Log(LogTag, string.Format(
                    "[领地] 迁移完成（城/堡→村）：{0}｜{1} 撤销 ⇒ 村庄 {2}",
                    SquireName(squire), SafeName(oldDomain), SafeName(target)));
                return true;
            }

            detail = "目标既不是村庄也不是城镇/城堡";
            return false;
        }

        private static void RestoreEstate(VassalClanRecord rec, KnightEstateRecord estate, Settlement village)
        {
            if (rec == null || estate == null) return;
            try
            {
                if (VassalClanManager.Estates == null) return;
                if (!VassalClanManager.Estates.Contains(estate)) VassalClanManager.Estates.Add(estate);
                rec.EstateVillageId = estate.VillageId;
                Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                if (clan != null && village != null) clan.SetInitialHomeSettlement(village);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★迁移回滚★ 旧骑士领已恢复：{0}｜{1}（旧村驻军已撤，兵未回补）",
                    rec.ClanNameSnapshot ?? rec.ClanId, estate.DisplayName ?? estate.VillageId));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireDomainGrantService.RestoreEstate异常", ex); }
        }

        private static string SquireName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "（他）"; }
            catch { return "（他）"; }
        }

        /// <summary>
        /// ⭐ **剥夺领地（唯一写入口）**：把据点主权交回**玩家家族** + 清档 + 日志。
        /// ⚠️ **不扣关系**（维护者  定；与骑士领"收回封地"的调动语义一致）。
        /// </summary>
        public static bool RevokeDomain(Settlement s, out string detail)
        {
            detail = null;
            if (s == null) { detail = "目标据点为空"; return false; }
            Hero player = Hero.MainHero;
            if (player == null) { detail = "找不到玩家"; return false; }
            if (player.Clan == null) { detail = "玩家没有家族"; return false; }

            VassalClanRecord owner = FindRecordByDomain(s);
            if (owner == null) { detail = "这处领地不是封给附庸家族的（无法剥夺）"; return false; }

            try
            {
                string name = SafeName(s);
                Clan beforeClan = s.OwnerClan;

                // 撤封先清总督（只清确实来自该家族的，避免误清别人）
                VassalGovernorService.ClearIfGovernorFrom(owner, s);

                ChangeOwnerOfSettlementAction.ApplyByGift(s, player);

                if (owner.DomainSettlementIds != null) owner.DomainSettlementIds.Remove(s.StringId);

                MeritDebug.Log(LogTag, string.Format(
                    "[领地] 剥夺「{0}」：归属 {1} ⇒ {2}（★不扣关系，维护者定案；被剥夺家族仍保留家族与骑士领）",
                    name,
                    beforeClan != null && beforeClan.Name != null ? beforeClan.Name.ToString() : "（无）",
                    player.Clan.Name != null ? player.Clan.Name.ToString() : "（你的家族）"));
                detail = string.Format("已收回「{0}」", name);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireDomainGrantService.RevokeDomain异常", ex);
                detail = "剥夺异常（已写日志）";
                return false;
            }
        }

        /// <summary>该据点被哪个附庸家族持有（没有返回 null）</summary>
        public static VassalClanRecord FindRecordByDomain(Settlement s)
        {
            if (s == null) return null;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive || rec.DomainSettlementIds == null) continue;
                    for (int j = 0; j < rec.DomainSettlementIds.Count; j++)
                        if (rec.DomainSettlementIds[j] == s.StringId) return rec;
                }
            }
            catch { }
            return null;
        }

        /// <summary>给他一句话摘要（面板/日志用）：例 `领地：2 处（XX城 / YY堡）`</summary>
        public static string DescribeDomains(VassalClanRecord rec)
        {
            List<Settlement> list = GetGrantedDomains(rec);
            if (list.Count == 0) return "领地：无";
            var sb = new System.Text.StringBuilder();
            sb.Append("领地：");
            sb.Append(list.Count);
            sb.Append(" 处（");
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(" / ");
                sb.Append(SafeName(list[i]));
            }
            sb.Append("）");
            return sb.ToString();
        }

        private static string SafeName(Settlement s)
        {
            try
            {
                if (s != null && s.Name != null) return s.Name.ToString();
            }
            catch { }
            return "（未知据点）";
        }
    }
}
