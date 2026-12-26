using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【配偶安置 + 附庸家族带兵】——  维护者定的机制。
    ///
    /// **背景（原生婚配的副作用，我们一行没写）**：`MarriageAction.HandleClanChangeAfterMarriageForHero`
    /// 对"换家族"的那一方会**解散她的领主部队**（`DisbandPartyAction.StartDisband`）并
    /// `MakeHeroFugitiveAction`（变逃亡者）⇒ **配偶婚后是"没有部队的领主"**：不在地图上、不巡逻、不参战。
    /// 而原生"给无部队领主自动补队"的机制（`HeroSpawnCampaignBehavior.ConsiderSpawningLordParties`）
    /// 卡在 `GetPartyLimitForTier`（Tier<3 ⇒ 上限 1 支），附庸家族**没有领地 ⇒ Tier 低 ⇒ 上限 1**，
    /// 领袖那 1 支已经占满 ⇒ **配偶永远轮不到**。所以这一整块必须我们自己写。
    ///
    /// **维护者定的规则**：
    ///   · **侍从阶段（未分封，配偶进了玩家家族）** ⇒ 配偶**进玩家队伍**（当名随行成员）。
    ///     ⚠️ 我们用的 `AddHeroToPartyAction` **不改 `Occupation`**（反编译核实：它只动 roster / `StayingInSettlement` /
    ///     `GovernorOf`）⇒ 维护者要求的"**职业不能改**"天然满足。
    ///   · **已分封（有骑士领）** ⇒ 配偶**住进骑士领村**（`Hero.StayingInSettlement`，原生 public setter，
    ///     内部自己 `AddHeroWithoutParty` / `RemoveHeroWithoutParty`）⇒ 她就是"**流动头人**"：
    ///     住村里、能在村里见到、**骑士领转移时跟着走**。
    ///   · **家族等级够了才带兵**：带兵栏位 = **我们自己的家族等级**（`VassalClanRecord.FamilyRank`，1~5），
    ///     与原生 `GetPartyLimitForTier` **取较大者**（"有额外带兵栏位就加一部队"）；
    ///     **栏位不够就空着**（1 级家族只有 1 个栏位 = 领袖自己那支 ⇒ 配偶正好留在村里当流动头人）。
    ///
    /// ⚠️ 本类**不复制婚配判据**（那在 `SquireMarriageService`），也不碰侍从身份（那在 `SquireManager`）；
    ///   只负责"人安置到哪、什么时候给他一支部队"。
    /// </summary>
    public static class MarriageSpouseService
    {
        public const string LogTag = "婚配";

        // ════════════════════════════════════════════════════════════════
        //  对外接口 ①：成婚后立刻安置配偶（由 SquireMarriageService.Marry 在成婚成功后调）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 成婚后安置配偶：**清掉各种异常状态 → 决定归宿**。
        /// ⚠️ 必须在 `MarriageAction.Apply` **之后**调 —— 因为那一步才会把它变 fugitive、并解散她的部队。
        /// </summary>
        public static void PlaceSpouseAfterMarriage(Hero spouse, Hero target)
        {
            if (spouse == null || target == null) return;
            try
            {
                if (spouse.IsDead) return;

                ClearBadStates(spouse);

                Settlement estate = ResolveEstateSettlementForHero(target);
                if (estate != null)
                {
                    MoveToSettlement(spouse, estate, "成婚后安置到封地");
                }
                else if (HasOwnClanOutsidePlayer(spouse))
                {
                    // ⭐ 她已经有自己的家族（骑士 / 封臣）⇒ 留在自己家族，
                    //   绝不拉进玩家队伍（没有骑士领时位置交给每日巡检 / 原生建队，这里只保证状态干净）。
                    MeritDebug.Log(LogTag, string.Format("{0} 婚后留在自己家族（{1}），不进玩家队伍",
                        Name(spouse), ClanName(spouse.Clan)));
                }
                else
                {
                    // 侍从阶段（还没骑士领、也还在玩家家族）⇒ 进玩家队伍（维护者  定）
                    MoveToMainParty(spouse, "成婚后安置进玩家队伍");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.PlaceSpouseAfterMarriage异常", ex);
            }
        }

        /// <summary>
        /// ⭐ **我方（被安排者）在婚后的重整**（维护者  实测报"她脱离我的队伍"）。
        ///
        /// ⚠️⚠️ 原生 `MarriageAction.HandleClanChangeAfterMarriageForHero` 对**换家族的那一方**会做三件事：
        ///   ① `hero.PartyBelongedTo.MemberRoster.RemoveTroop(hero)` —— **把她从"当前所在队伍"里移除**。
        ///      ⚠️ 她若跟在**玩家主队**里，这就是**从玩家队伍被摘出去**；
        ///      ⚠️ **不是"解散她的部队"**（她本来就没有部队 —— 我上一轮说错了，这里更正）。
        ///   ② `MakeHeroFugitiveAction.Apply(hero)` ⇒ **变 fugitive**（状态异常）。
        ///   ③ 只有"她自己是队长 且 那支是领主队"时才 `StartDisband`（她没有部队 ⇒ 不涉及）。
        /// ⇒ 所以**我方的人自己也会被波及**：状态异常 + 无队无住处。本方法就是把她收拾回来。
        ///
        /// ⚠️ 安置方向与配偶一致（有骑士领 ⇒ 回骑士领；否则 ⇒ 回玩家队伍）。
        /// </summary>
        public static void SettleOurHeroAfterMarriage(Hero ourHero, MobileParty partyBefore = null, bool wasLeadingOwnParty = false)
        {
            try
            {
                if (ourHero == null || ourHero.IsDead) return;

                ClearBadStates(ourHero);

                // ⭐ 若婚前正在独立带队（侍从部队/非玩家主队），先撤销原生婚配排入的延迟解散等待表，再保留原队
                if (wasLeadingOwnParty && partyBefore != null && partyBefore.IsActive)
                {
                    if (ourHero.PartyBelongedTo != partyBefore)
                    {
                        AddHeroToPartyAction.Apply(ourHero, partyBefore, true);
                    }
                    if (partyBefore.LeaderHero != ourHero)
                    {
                        partyBefore.ChangePartyLeader(ourHero);
                    }
                    try
                    {
                        DisbandPartyAction.CancelDisband(partyBefore);
                    }
                    catch (Exception cex)
                    {
                        MeritModSubModule.LogError("婚配：CancelDisband 撤销解散等待异常", cex);
                    }
                    MeritModSubModule.LogInfo(string.Format("[婚配] {0} 婚前正在独立带队（{1}），已撤销延迟解散并保留原队，不拉回玩家主队",
                        Name(ourHero), partyBefore.Name != null ? partyBefore.Name.ToString() : partyBefore.StringId));
                    return;
                }

                Settlement estate = ResolveEstateSettlementForHero(ourHero);
                if (estate != null) MoveToSettlement(ourHero, estate, "婚后重整：回封地");
                else if (HasOwnClanOutsidePlayer(ourHero))
                {
                    // ⭐ 她有自己家族 ⇒ 留在自家，进玩家队伍这条只留给"还在玩家家族的侍从"
                    MeritDebug.Log(LogTag, string.Format("{0} 婚后留在自己家族（{1}），不进玩家队伍",
                        Name(ourHero), ClanName(ourHero.Clan)));
                }
                else MoveToMainParty(ourHero, "婚后重整：回玩家队伍");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.SettleOurHeroAfterMarriage异常", ex);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  对外接口 ①b：婚后状态审计（只读，不写）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// [婚配] ★状态★ 审计：把 hero+spouse 的归属 / 位置 / 身份字段拼成一行**永远可见**的日志。
        /// ⚠️ 只读；任一步读取异常只记类型，不抛出，也不写入任何字段。
        /// 用途：把"游戏不认"（家族页看不到 / 编队无记忆 / 生育回退）变成可检索的现场证据。
        /// </summary>
        public static void LogMarriageStateAudit(Hero hero, Hero spouse)
        {
            try
            {
                MeritModSubModule.LogInfo("[婚配] ★状态★ 我方：" + DescribeHeroState(hero)
                    + "；配偶：" + DescribeHeroState(spouse));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("婚配：状态审计异常", ex);
            }
        }

        private static string DescribeHeroState(Hero h)
        {
            if (h == null) return "null";
            try
            {
                return string.Format(
                    "{0}｜id={1}｜Occupation={2}｜Clan={3}｜Spouse={4}｜Party={5}｜Stay={6}｜Home={7}｜Active={8}",
                    Name(h), h.StringId, h.Occupation,
                    h.Clan != null ? h.Clan.StringId : "null",
                    h.Spouse != null ? h.Spouse.StringId : "null",
                    h.PartyBelongedTo != null ? h.PartyBelongedTo.StringId : "null",
                    h.StayingInSettlement != null ? h.StayingInSettlement.StringId : "null",
                    h.HomeSettlement != null ? h.HomeSettlement.StringId : "null",
                    h.IsActive);
            }
            catch (Exception ex)
            {
                return Name(h) + "｜读取异常=" + ex.GetType().Name;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  对外接口 ②：每日巡检（由 VassalEstateDailyService.DailyTick 调，天然受附庸总开关门控）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 每日巡检：① 把"我们家族里没有部队的领主"安置回骑士领（**骑士领转移时靠这里跟着走**）；
        /// ② 按带兵栏位补部队（家族等级够 ⇒ 配偶开始带兵）。
        /// ⚠️ 一天一次，运行在日结算里（不是每帧）⇒ 不会刷屏、也不碰热路径。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                List<VassalClanRecord> recs = VassalClanManager.PlayerVassals;   // ⚠️  T6：彩礼系数只按玩家自己的附庸
                if (recs == null || recs.Count == 0) return;

                for (int i = 0; i < recs.Count; i++)
                {
                    VassalClanRecord rec = recs[i];
                    if (rec == null || !rec.IsActive) continue;

                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null) continue;

                    Settlement estate = ResolveEstateSettlement(rec);
                    if (estate == null) continue;   // 无封地（B4 那条路会重新立）⇒ 本日不插手

                    // ① 无部队的家族领主 ⇒ 安置回骑士领（**迁移靠它实现**：换了村，次日自动搬过去）
                    PlaceLandlessLordsIntoEstate(clan, estate);

                    // ② 按栏位补队（等级够就补 —— 这是"家族等级足够时带兵"的落地处）
                    EnsureClanPartySlots(clan, rec, estate);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.DailyTick异常", ex);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  带兵栏位（**唯一出口**：巡检、日志、以后的面板显示都读这里）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 家族的带兵栏位数 = **max(我们自己的家族等级, 原生 `GetPartyLimitForTier`)**。
        /// ⚠️ 口径（维护者 ）：「**按我们自己的 tier**，2 级家族两个带兵栏位；
        /// **有额外带兵栏位就加一部队**；**家族没人就空着**」——
        /// 前半句 = `FamilyRank`（1 级 1 个 / 2 级 2 个 / …），后半句 = 原生给得更多时就用原生的（取 max）。
        /// ⚠️ 级 1（村贵族家）只有 1 个栏位 = 领袖自己那支 ⇒ 配偶**带不了兵**，正好留在村里当"流动头人"。
        /// </summary>
        public static int GetPartySlotCount(Clan clan, VassalClanRecord rec)
        {
            int ours = 1;
            try { if (rec != null && rec.FamilyRank > 0) ours = rec.FamilyRank; }
            catch { }
            if (ours < 1) ours = 1;
            if (ours > VassalFamilyRankService.MaxRank) ours = VassalFamilyRankService.MaxRank;

            int native = 0;
            try
            {
                if (clan != null && Campaign.Current != null && Campaign.Current.Models != null
                    && Campaign.Current.Models.ClanTierModel != null)
                {
                    native = Campaign.Current.Models.ClanTierModel.GetPartyLimitForTier(clan, clan.Tier);
                }
            }
            catch { }

            return ours > native ? ours : native;
        }

        // ════════════════════════════════════════════════════════════════
        //  状态清理
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 清掉让配偶"动不了"的各种状态（维护者点名："清除他的各种状态，包括被囚禁等等"）：
        ///   ① **被囚** ⇒ `EndCaptivityAction.ApplyByReleasedByChoice`（原生释放路径，不是硬改字段）；
        ///   ② **fugitive / disabled / released 等** ⇒ `Hero.ChangeState(Active)`（public，会派发原生状态事件）；
        ///   ③ **总督职位** ⇒ `ChangeGovernorAction.RemoveGovernorOf`（与原生 `HandleClanChangeAfterMarriageForHero`
        ///      同款处理 —— 否则她"占着某城的 governor 位"却要住去骑士领，两边打架）。
        /// ⚠️ 顺序不能反：**先解囚、再改状态**（囚犯状态下改 Active 是没意义的）。
        /// ⚠️ 每一步都留日志（成功路径也留）—— 这条链子出问题时必须能看出是哪一步没生效。
        /// </summary>
        private static void ClearBadStates(Hero hero)
        {
            // ① 解除囚禁
            try
            {
                if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null)
                {
                    EndCaptivityAction.ApplyByReleasedByChoice(hero, null);
                    MeritModSubModule.LogInfo(string.Format("[婚配] 配偶安置：{0} 已**解除囚禁**", Name(hero)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("配偶安置：解除囚禁失败（继续后面的步骤）", ex); }

            // ② 状态机 ⇒ Active
            try
            {
                if (!hero.IsActive)
                {
                    string old = hero.HeroState.ToString();
                    hero.ChangeState(Hero.CharacterStates.Active);
                    MeritModSubModule.LogInfo(string.Format("[婚配] 配偶安置：{0} 状态 {1} ⇒ Active", Name(hero), old));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("配偶安置：改状态失败（继续后面的步骤）", ex); }

            // ③ 卸掉总督
            try
            {
                if (hero.GovernorOf != null)
                {
                    ChangeGovernorAction.RemoveGovernorOf(hero);
                    MeritModSubModule.LogInfo(string.Format("[婚配] 配偶安置：{0} 已卸下总督职务", Name(hero)));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("配偶安置：卸总督失败（继续后面的步骤）", ex); }
        }

        // ════════════════════════════════════════════════════════════════
        //  安置动作
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 把英雄安置进某个定居点（= 当"住在村里的无部队英雄"）。
        /// ⚠️ 用原生的 `Hero.StayingInSettlement`（**public setter**）—— 它内部会自动
        ///   `旧村.RemoveHeroWithoutParty(this)` / `新村.AddHeroWithoutParty(this)`，
        ///   而那两个方法是 `internal`（我们**不该**、也不需要直接调）。
        /// ⚠️ 只对她**没有部队**时用：她若正带队，`PartyBelongedTo != null` ⇒ 摘出来会让那支队没队长
        ///   （本项目记过这条：`AddHeroToPartyAction` 摘人会让旧队领袖变 null）⇒ 那种情况**跳过、不动**。
        /// </summary>
        private static void MoveToSettlement(Hero hero, Settlement settlement, string reason)
        {
            try
            {
                if (settlement == null) return;
                if (hero.StayingInSettlement == settlement) return;   // 已经在那儿，不刷日志

                if (hero.PartyBelongedTo != null)
                {
                    // ⚠️ 带队中 ⇒ 不当"住村里的头人"，直接放行（尊重她自己的部队）
                    MeritDebug.Log(LogTag, string.Format("[婚配] 配偶安置：{0} 正在带队（{1}），本次不改住处",
                        Name(hero), hero.PartyBelongedTo.StringId));
                    return;
                }

                hero.StayingInSettlement = settlement;
                MeritModSubModule.LogInfo(string.Format("[婚配] 配偶安置：{0} ⇒ 住进「{1}」（{2}）",
                    Name(hero), SettlementName(settlement), reason));

                // ⭐  深夜（维护者报"模型部件透明/缺部件"）：**安置这一刻**顺手做一次外观 + 装备体检。
                //   ⚠️ 打在这里是对的 —— 上面那条 `StayingInSettlement == settlement` 的去重保证了
                //      "只有真的改变住处"才打一行，不会随每日巡检刷屏（见 `MeritHeroProbe` 的说明）。
                MeritHeroProbe.Log("安置", hero);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.MoveToSettlement异常", ex);
            }
        }

        /// <summary>
        /// 把英雄放进玩家队伍（侍从阶段用）。
        /// ⚠️ 原生所有"英雄纳入玩家队伍"的路径都是**先 `ChangeState(Active)` 再 `AddHeroToPartyAction`**
        ///   （本项目 `SquirePartyDisbandService.cs:184` 记过这条）—— 第一步由 `ClearBadStates` 做过。
        /// ⚠️ `AddHeroToPartyAction` **不改 Occupation**、且内部会 `StayingInSettlement = null` ⇒ 与"住村里"互斥，天然正确。
        /// </summary>
        private static void MoveToMainParty(Hero hero, string reason)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || hero == null) return;
                if (hero.PartyBelongedTo == main)
                {
                    MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, main, reason);
                    return;   // 已在队里
                }

                if (hero.CharacterObject != null && main.MemberRoster.GetTroopCount(hero.CharacterObject) > 0)
                {
                    main.MemberRoster.RemoveTroop(hero.CharacterObject);
                }
                AddHeroToPartyAction.Apply(hero, main, false);   // ⚠️ 第三个参数 false：不弹"同伴加入"提示（她不是同伴）
                MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, main, reason);
                MeritModSubModule.LogInfo(string.Format("[婚配] 配偶安置：{0} ⇒ 进入玩家队伍（{1}）", Name(hero), reason));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.MoveToMainParty异常", ex);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  每日巡检的两步
        // ════════════════════════════════════════════════════════════════

        /// <summary>把家族里"没有部队、也没被关着"的领主安置回骑士领（**迁移靠它实现**）。</summary>
        private static void PlaceLandlessLordsIntoEstate(Clan clan, Settlement estate)
        {
            try
            {
                if (clan == null || estate == null) return;
                foreach (Hero h in clan.Heroes)
                {
                    if (h == null || !h.IsAlive) continue;
                    if (h.PartyBelongedTo != null || h.PartyBelongedToAsPrisoner != null) continue;
                    if (h.GovernorOf != null) continue;          // 总督自然住在城里，别拉走
                    if (h.StayingInSettlement == estate) continue;   // 已在骑士领

                    // ⚠️ 状态不对的先修（她可能是 fugitive —— 那是原生婚配留下的）
                    if (!h.IsActive) ClearBadStates(h);
                    if (!h.IsActive) continue;

                    MoveToSettlement(h, estate, "巡检：无部队领主归位封地");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.PlaceLandlessLordsIntoEstate异常", ex);
            }
        }

        /// <summary>
        /// 按栏位给家族补部队（"**家族等级足够时带兵**"的落地处）。
        /// ⚠️ 判据与原生 `HeroSpawnCampaignBehavior.GetBestAvailableCommander` **同一套**（照抄，别自创）：
        ///   活着 / 激活 / 无部队 / 无囚禁 / `CanLeadParty()` / 成年 / `Occupation == Lord`。
        /// ⚠️ 建队照抄受封时那段（`VassalClanService.cs:376-389`）：`LordPartyComponent.CreateLordParty`
        ///   + 文化基础兵 12~15 + 精锐 10~15。
        /// ⚠️ 栏位满 / 没人可带队 ⇒ **什么都不做**（维护者："家族没人就空着"）—— 但不打日志（免得每天刷屏）；
        ///   只在**真的建了队**时打一行永远可见的正面日志。
        /// </summary>

        private static void EnsureClanPartySlots(Clan clan, VassalClanRecord rec, Settlement estate)
        {
            try
            {
                if (clan == null || estate == null) return;

                // ⭐  修「领主部队卡在原地不动」的**存量**部分：
                //   旧建队代码把 spawnSettlement 传成了队伍所在的那座城 ⇒ DefaultBehavior 被钉死成 GoToSettlement
                //   且 TargetSettlement == 自己所在的城 ⇒ 队伍在城里"前往这座城"；MobilePartyAi.GetBehaviors:572
                //   那段在 CurrentSettlement == TargetSettlement 时只走 GetInSettlementBehavior（只管交战、
                //   不改 DefaultBehavior）⇒ **永远不动**。这里把这种自相矛盾的状态改回 Hold，交还原生 AI。
                RescuePinnedParties(clan);

                int slots = GetPartySlotCount(clan, rec);
                int have = clan.WarPartyComponents != null ? clan.WarPartyComponents.Count : 0;
                if (have >= slots) return;   // 栏位已满 ⇒ 空着/已够

                int guard = 0;
                while (have < slots && guard < 8)
                {
                    guard++;
                    Hero commander = FindAvailableCommander(clan);
                    if (commander == null) return;   // 没人 ⇒ 空着

                    MobileParty party = null;
                    try
                    {
                        // ⭐⭐  修「领主部队卡在原地不动」—— 逐条对照原生 MobilePartyHelper.SpawnLordParty(hero, position, radius)（MobilePartyHelper.cs:22-30）：
                        //   ① 出生点必须用 **GatePosition（城门外，必在可通行面上）**。传 estate.Position（城中心）时，
                        //      InitializeMobilePartyAroundPosition 会先调 NavigationHelper.FindReachablePointAroundPosition
                        //      (城中心, Default, 3f, 0f) 找可达点，而那个函数 **250 次都找不到就原样返回中心**
                        //      （NavigationHelper.cs:193 `CampaignVec2 result = center;`）⇒ 队伍会被生成在城的不可通行网格上
                        //      ⇒ 一辈子挪不动。
                        //   ② spawnSettlement 必须传 **null**。非 null 时 LordPartyComponent.InitializationArgs
                        //      .InitializeLordPartyProperties（LordPartyComponent.cs:42-46）会立刻
                        //      SetMoveGoToSettlement(那座城, …) ⇒ DefaultBehavior 被钉死成 GoToSettlement、
                        //      目标点就是自己脚下 ⇒ MobilePartyAi.GetBehaviors:572 那段只走 GetInSettlementBehavior
                        //      （它只管交战，**不改 DefaultBehavior**）⇒ 队伍既不进城也不离城。原生三参重载传的就是 null。
                        //   ③ 出生半径照抄原生：两座最近城的平均距离 / 2（原来写死 3f，等于贴脸生成）。
                        float spawnRadius = 3f;
                        try
                        {
                            spawnRadius = Campaign.Current.GetAverageDistanceBetweenClosestTwoTownsWithNavigationType(
                                MobileParty.NavigationType.Default) / 2f;
                        }
                        catch { }
                        party = LordPartyComponent.CreateLordParty(
                            commander.CharacterObject.StringId, commander, estate.GatePosition, spawnRadius, null, commander);
                    }
                    catch (Exception cex)
                    {
                        MeritModSubModule.LogError("附庸带兵：建队异常（本轮停止补队）", cex);
                        return;
                    }
                    if (party == null)
                    {
                        MeritModSubModule.LogError("附庸带兵：CreateLordParty 返回 null（停止补队）", null);
                        return;
                    }

                    try
                    {
                        CultureObject culture = clan.Culture;
                        if (culture != null)
                        {
                            if (culture.BasicTroop != null)
                                party.MemberRoster.AddToCounts(culture.BasicTroop, MBRandom.RandomInt(12, 15));
                            if (culture.EliteBasicTroop != null)
                                party.MemberRoster.AddToCounts(culture.EliteBasicTroop, MBRandom.RandomInt(10, 15));
                        }
                    }
                    catch (Exception tex)
                    {
                        MeritModSubModule.LogError("附庸带兵：配初始兵力失败（部队已建，留空队）", tex);
                    }

                    have++;
                    // ⭐ 永远可见的正面日志（成功路径也留痕）：家族 / 人 / 部队 / 栏位一起打
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸带兵] {0}（{1} 级）为 {2} 建立家族部队 {3}，初始兵力 {4}｜栏位 {5}/{6}",
                        ClanName(clan), rec != null ? rec.FamilyRank : 0, Name(commander),
                        party.StringId, party.MemberRoster != null ? party.MemberRoster.TotalManCount : 0,
                        have, slots));
                    // ⭐  归属校验量具（维护者：「加个日志就行了」—— **只观察，不加守卫**）
                    //   回答一个问题：**我们建出来的队，到底算谁家的**（会不会变成玩家家族的部队）。
                    //   反编译依据 `LordPartyComponent.cs:120`（在 `OnMobilePartySetOnCreation` 里）：
                    //     `base.MobileParty.ActualClan = Owner.Clan;`
                    //   而我们把 `Owner` 传成 `commander`（只可能来自目标家族）⇒ 理论上恒等于 `clan`。
                    //   ⛔ 本段只读不写：不改 ActualClan、不改 roster、不改行为。
                    try
                    {
                        Clan actual = null;
                        try { actual = party.ActualClan; } catch { }
                        bool ok = (actual == clan);
                        string actualText;
                        if (actual == null) actualText = "null";
                        else
                        {
                            string an = actual.Name != null ? actual.Name.ToString() : actual.StringId;
                            Kingdom ak = null;
                            try { ak = actual.Kingdom; } catch { }
                            actualText = an + ((ak != null && ak.Name != null) ? "／王国 " + ak.Name.ToString() : "／无王国");
                        }
                        string verdict = ok ? "OK" : (actual == Clan.PlayerClan ? "★不符★ 落成了玩家家族部队" : "★不符★");
                        MeritModSubModule.LogInfo(string.Format(
                            "[附庸带兵] 归属校验：部队 {0}｜ActualClan={1}｜期望={2}｜领队={3} ⇒ {4}",
                            party.StringId, actualText, ClanName(clan), Name(party.LeaderHero), verdict));
                    }
                    catch (Exception vx) { MeritModSubModule.LogError("附庸带兵：归属校验异常", vx); }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MarriageSpouseService.EnsureClanPartySlots异常", ex);
            }
        }

        /// <summary>
        /// **读档后调用**：把我们自己的附庸 / AI 附属家族里"被 GoToSettlement 钉死在家"的部队全部放回 Hold。
        ///
        /// ⚠️ 为什么读档就要跑：`RescuePinnedParties` 平时只在每日 tick 的补队流程里被调，
        ///   而维护者读档后往往几分钟就退出游戏 —— 等不到那一天，看到的就是"领主部队还卡在原地"。
        /// ⚠️ 只处理已在城里的（条件见 `RescuePinnedParties`），正在回家路上的队伍一律不动。
        /// </summary>
        public static void RescueAllPinnedParties()
        {
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null || all.Count == 0) return;
                int checkedClans = 0;
                foreach (VassalClanRecord rec in new List<VassalClanRecord>(all))
                {
                    if (rec == null || !rec.IsActive) continue;
                    Clan c = null;
                    try { c = VassalClanManager.ResolveClan(rec.ClanId); } catch { }
                    if (c == null) continue;
                    RescuePinnedParties(c);
                    checkedClans++;
                }
                if (checkedClans > 0)
                {
                    MeritDebug.Log("附庸带兵", string.Format(
                        "读档脱离钉死：已检查 {0} 个附庸/附属家族的全部家族部队（只有\"在城里却仍指向同一座城\"的会被改回 Hold）",
                        checkedClans));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸带兵：读档脱离钉死异常", ex);
            }
        }

        /// <summary>
        /// 把"已经在城里、DefaultBehavior 却仍要求前往**同一座城**"的家族部队改回 Hold。
        ///
        /// ⚠️ 这正是  之前那版建队代码留下的状态（CreateLordParty 的 spawnSettlement 传了队伍
        ///   所在的那座城）：DefaultBehavior 被钉死成 GoToSettlement 且目标点 = 自己脚下，
        ///   MobilePartyAi.GetBehaviors 里 `case AiBehavior.GoToSettlement` 在
        ///   `CurrentSettlement == TargetSettlement` 时只调 GetInSettlementBehavior（只处理交战，
        ///   **不改 DefaultBehavior**）⇒ 队伍既不进城也不出城，玩家看到的就是"领主部队卡在原地"。
        ///
        /// ⚠️ 只碰**我们的附庸 / 附属家族**的部队（调用点已按家族限定），且只碰上面这种自相矛盾的状态；
        ///   正常"正在回家"（人不在城里）一律不动。改回 Hold 后由原生 AI 重新决策（主动性评分仍然生效）。
        /// </summary>
        private static void RescuePinnedParties(Clan clan)
        {
            if (clan == null || clan.WarPartyComponents == null) return;
            try
            {
                for (int i = 0; i < clan.WarPartyComponents.Count; i++)
                {
                    MobileParty mp = null;
                    try
                    {
                        WarPartyComponent wpc = clan.WarPartyComponents[i];
                        mp = wpc != null ? wpc.MobileParty : null;
                    }
                    catch { }
                    if (mp == null) continue;

                    Settlement where;
                    Settlement target;
                    AiBehavior def;
                    try
                    {
                        where = mp.CurrentSettlement;
                        target = mp.TargetSettlement;
                        def = mp.DefaultBehavior;
                    }
                    catch { continue; }

                    if (where == null || target == null) continue;
                    if (def != AiBehavior.GoToSettlement) continue;
                    if (target != where) continue;

                    try { mp.SetMoveModeHold(); } catch { continue; }
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸带兵] 脱离钉死：{0}（家族 {1}）已在 {2}，却仍被 GoToSettlement 指向同一座城 ⇒ 行为改回 Hold，交还原生 AI",
                        Name(mp.LeaderHero), ClanName(clan), SettlementName(where)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸带兵：脱离钉死异常", ex);
            }
        }

        /// <summary>
        /// 找"能带一支部队"的家族成员（判据照抄原生 `HeroSpawnCampaignBehavior.GetBestAvailableCommander`）。
        /// ⚠️ 这个家族不会有玩家（附庸家族），但仍判一次 `IsHumanPlayerCharacter` 兜底。
        /// </summary>
        private static Hero FindAvailableCommander(Clan clan)
        {
            try
            {
                if (clan == null) return null;

                // ⚠️⚠️  **实证修正**（此前我一直用推理，错了三轮）：
                //   **不能只遍历 `clan.Heroes`** —— 读档后这个缓存字段可能是空的
                //   （`Clan._heroesCache` 由 `OnLordAdded/Removed` 维护，读档时英雄的 `Hero.Clan` 恢复了
                //    但这个缓存不一定重建）。日志实证：
                //     · `Occupation 修正` 全部成功（14 条）—— 因为它走的是 `clan.Leader`（单字段，可靠）；
                //     · 补队却一家都没建出来，且**日志里没有 `建队异常`** ⇒ 说明 `commander == null`，
                //       即 `clan.Heroes` 遍历不到任何人。
                //   ⇒ 与 `AuditAfterLoad` / 探针同一兜底口径：按 `Hero.AllAliveHeroes` + `h.Clan == clan` 现数。
                //   ⚠️ 代价是 O(全部英雄)；但只在读档/每日补队时走，且 `clan.Heroes` 非空时**先走快路径**。
                System.Collections.Generic.List<Hero> pool = null;
                try
                {
                    if (clan.Heroes != null && clan.Heroes.Count > 0)
                    {
                        pool = new System.Collections.Generic.List<Hero>(clan.Heroes);
                    }
                }
                catch { }

                if (pool == null || pool.Count == 0)
                {
                    pool = new System.Collections.Generic.List<Hero>();
                    try
                    {
                        foreach (Hero ah in Hero.AllAliveHeroes)
                        {
                            if (ah != null && ah.Clan == clan) pool.Add(ah);
                        }
                    }
                    catch { }
                    MeritDebug.Log("附庸带兵", string.Format(
                        "找指挥官：clan.Heroes 为空 ⇒ 按 Hero.AllAliveHeroes 现数得 {0} 人（家族 {1}）",
                        pool.Count, clan.StringId));
                }

                float best = -1f;
                Hero pick = null;
                foreach (Hero h in pool)
                {
                    if (h == null || !h.IsAlive || !h.IsActive) continue;
                    if (h.IsHumanPlayerCharacter) continue;
                    if (h.PartyBelongedTo != null || h.PartyBelongedToAsPrisoner != null) continue;
                    if (h.GovernorOf != null) continue;
                    if (h.CharacterObject == null || h.CharacterObject.Occupation != Occupation.Lord) continue;
                    if (!h.CanLeadParty()) continue;
                    if (h.Age < Campaign.Current.Models.AgeModel.HeroComesOfAge) continue;

                    float score = h.GetSkillValue(DefaultSkills.Leadership) + h.GetSkillValue(DefaultSkills.Tactics);
                    if (score > best) { best = score; pick = h; }
                }

                // ⭐  诊断（实测：pool 现数 4 人、但补队仍 0 家成功、且无「建立家族部队」正面日志
                //   ⇒ 说明这里返回了 null）。逐人打印**被哪一道闸挡住** —— 这是唯一还没被证实的环节。
                if (pick == null)
                {
                    try
                    {
                        var why = new System.Text.StringBuilder();
                        foreach (Hero dh in pool)
                        {
                            if (dh == null) { why.Append("｜null"); continue; }
                            string r = "OK";
                            try
                            {
                                if (!dh.IsAlive) r = "死";
                                else if (!dh.IsActive) r = "非激活";
                                else if (dh.IsHumanPlayerCharacter) r = "玩家";
                                else if (dh.PartyBelongedTo != null) r = "已有队";
                                else if (dh.PartyBelongedToAsPrisoner != null) r = "被俘";
                                else if (dh.GovernorOf != null) r = "当总督";
                                else if (dh.CharacterObject == null) r = "无CharacterObject";
                                else if (dh.CharacterObject.Occupation != Occupation.Lord) r = "Occ=" + dh.CharacterObject.Occupation;
                                else if (!dh.CanLeadParty()) r = "CanLeadParty=false";
                                else if (dh.Age < Campaign.Current.Models.AgeModel.HeroComesOfAge) r = "未成年(" + dh.Age.ToString("F0") + ")";
                            }
                            catch (Exception iex) { r = "判断异常:" + iex.Message; }
                            why.Append("｜").Append(dh.Name).Append('=').Append(r);
                        }
                        MeritDebug.Log("附庸带兵", string.Format("★找不到指挥官★ 家族 {0}｜pool={1} 人{2}",
                            clan.StringId, pool.Count, why.ToString()));
                    }
                    catch { }
                }
                return pick;
            }
            catch { return null; }
        }

        // ════════════════════════════════════════════════════════════════
        //  小工具
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 「她已经有别于玩家家族的家族」⇒ 婚后**不该**被拉进玩家队伍（维护者定）。
        /// 侍从阶段（还在玩家家族）返回 false —— 那种情况才走"进玩家队伍"。
        /// </summary>
        private static bool HasOwnClanOutsidePlayer(Hero h)
        {
            try
            {
                if (h == null || h.Clan == null) return false;
                return h.Clan != Clan.PlayerClan;
            }
            catch { return false; }
        }

        /// <summary>被安排亲事的那个人（侍从 / 附庸领袖）名下骑士领的定居点；没有就 null。</summary>
        private static Settlement ResolveEstateSettlementForHero(Hero hero)
        {
            try
            {
                if (hero == null || hero.Clan == null) return null;
                VassalClanRecord rec = VassalClanManager.FindByClanId(hero.Clan.StringId);
                return ResolveEstateSettlement(rec);
            }
            catch { return null; }
        }

        private static Settlement ResolveEstateSettlement(VassalClanRecord rec)
        {
            try
            {
                if (rec == null) return null;
                // ① 村庄骑士领优先
                if (!string.IsNullOrEmpty(rec.EstateVillageId))
                {
                    Settlement village = VassalClanManager.ResolveVillage(rec.EstateVillageId);
                    if (village != null) return village;
                }
                // ② 城/堡封臣没有骑士领，取 DomainSettlementIds 的第一处封地
                //    （配偶安置 / 每日归位 / 带兵栏位对两条受封路径同一口径）
                if (rec.DomainSettlementIds != null)
                {
                    for (int i = 0; i < rec.DomainSettlementIds.Count; i++)
                    {
                        Settlement domain = VassalClanManager.ResolveVillage(rec.DomainSettlementIds[i]);
                        if (domain != null) return domain;
                    }
                }
                return null;
            }
            catch { return null; }
        }

        private static string SettlementName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); }
            catch { }
            return "?";
        }

        private static string ClanName(Clan c)
        {
            try { if (c != null && c.Name != null) return c.Name.ToString(); }
            catch { }
            return "?";
        }

        private static string Name(Hero h)
        {
            try
            {
                if (h == null) return "（未知）";
                if (h.Name != null) return h.Name.ToString();
                if (!string.IsNullOrEmpty(h.StringId)) return h.StringId;
            }
            catch { }
            return "（无名）";
        }
    }
}
