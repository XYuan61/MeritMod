using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领分封】—— 分封流程的**唯一出口**（照 `MeritCombatRoleService` / `HeroIdentitySwapService` 的"唯一出口"纪律）。
    ///
    /// 【设计依据】`附庸家族系统_最终策划设定.md` §2（分封条件与流程）+ §13（技术要点）。
    ///
    /// ⭐⭐ **本实现与原生那条路的关键区别（ 维护者拍板）**：
    ///   原生"同伴 → 领主"走 `Clan.CreateCompanionToLordClan`（`Clan.cs:1340`），它**最后一步**是
    ///   `ChangeOwnerOfSettlementAction.ApplyByGift(settlement, hero)`（`Clan.cs:1352`）——
    ///   会把**整个村庄的所有权**送出去。而我们的设计是「**村庄归属不变，只把村庄绑在家族身上**（观感上是分封）」
    ///   ⇒ **只复用它的前半段**（建家族 / 改名 / 文化 / 旗帜 / 王国 / 等级 / 家族首页 / 转英雄 / 设族长 / IsNoble），
    ///   **绝不调用 `ApplyByGift`**，改用 `Clan.SetInitialHomeSettlement(village)` 做绑定。
    ///
    /// 【API 事实（ 逐条反编译 + 编译器验证，别凭记忆改）】
    ///   · `Clan.CreateClan(string)` / `SetLeader(Hero)` / `ChangeClanName(TextObject,TextObject)` /
    ///     `SetInitialHomeSettlement(Settlement)` ⇒ **public** ✅
    ///   · `Clan.Kingdom` / `Culture` / `IsNoble` / `Banner`（setter）⇒ **public** ✅
    ///   · ⚠️ **`Clan.Tier` 是 `private set`** ⇒ 只能**反射写 `_tier`**，且必须自己按
    ///     `ClanTierModel.MinClanTier~MaxClanTier` 钳制（原生 setter 里就是干这个，反射会绕过）
    ///   · ⚠️ **`Village.Bound` 返回的是 `Settlement`**（不是 `Town`）
    ///   · ⚠️ **侍从等阶/战功在 `SquireRank` 类**（`SquireManager.cs:819`，与 `SquireManager` 同文件但**不同类**）：
    ///     `SquireRank.Rank3Merit` / `SquireRank.GetSquireMerit(Hero)`
    ///   · ⚠️ `Banner` **没有** `GetFirstIconMeshId()` ⇒ 图标 id 自己随机
    ///   · 扣钱 `GiveGoldAction.ApplyBetweenCharacters(from, to, amount, show)`；广播 `CampaignEventDispatcher.Instance.OnClanCreated(clan, bool)`（public ✅）
    /// </summary>
    public static class VassalClanService
    {
        public const string LogTag = "附庸";

        /// <summary>仪式费（设计 §2.1；后续可做成 MCM）</summary>
        public const int RitualCost = 5000;

        /// <summary>建设费（设计 §2.1；后续可做成 MCM）</summary>
        public const int BuildCost = 3000;

        /// <summary>受封最低关系（设计 §2.1）</summary>
        public const int MinRelation = 50;

        /// <summary>受封所需个人战功 = 三级侍从（见习骑士）门槛</summary>
        public static int RequiredMerit { get { return SquireRank.Rank3Merit; } }

        public static int TotalCost { get { return RitualCost + BuildCost; } }

        /// <summary>附庸家族数量上限 = 玩家家族等级 × 2（与 `SquireManager.GetSquirePartyCapacity` 同口径）</summary>
        public static int MaxVassals()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                return pc != null ? Math.Max(0, pc.Tier * 2) : 0;
            }
            catch { return 0; }
        }

        // ══════════════════════ 一、可封性检查（对话条件用） ══════════════════════

        /// <summary>
        /// 这个人现在能不能受封。**只读、无副作用**（对话条件里会被频繁调用）。
        /// ⚠️ 失败一律给出人话理由（`reason` 会进日志 / 显示给玩家），**绝不静默 false**。
        /// </summary>
        public static bool CanEnfeoff(Hero squire, out string reason)
        {
            reason = "";
            try
            {
                if (squire == null) { reason = "没有对话对象"; return false; }
                if (!SquireManager.IsSquire(squire)) { reason = "他不在侍从体系内（已受封或已是家族成员）"; return false; }
                if (!squire.IsAlive) { reason = "他已阵亡"; return false; }
                if (squire.IsPrisoner) { reason = "他目前被俘"; return false; }

                // ⭐ 验收调试开关（MCM「分封调试：忽略条件」）：把前置门槛全放宽，只保留"村庄未被占 + 数量上限"。
                //    ⚠️ 开着它测出来的结果**不能当正式验收**（正式门槛见下面各分支）。
                bool debug = false;
                try { var cfg = MeritModSettings.Instance; debug = cfg != null && cfg.VassalEnfeoffDebug; } catch { }
                if (debug)
                {
                    int activeDbg = VassalClanManager.CountActive();
                    int capDbg = MaxVassals();
                    if (activeDbg >= capDbg)
                    {
                        reason = string.Format("附庸家族已达上限（{0}/{1}）——即使开着调试开关也受这条限制", activeDbg, capDbg);
                        return false;
                    }
                    reason = "（调试模式：已忽略战功/关系/金币；**领地归属仍然检查**）";
                    MeritDebug.Log(LogTag, "[附庸] ⚠️ 调试模式生效：本次分封不检查战功/关系/金币/领地归属");
                    return true;
                }

                int merit = SquireRank.GetSquireMerit(squire);
                // ⭐  维护者要求：MCM「解除战功限制」开启时，跳过 10000 战功的受封门槛
                if (merit < RequiredMerit && !MeritModSettings.VassalIgnoreMeritLimitsOn)
                {
                    reason = string.Format("他的个人战功只有 {0}（需要 {1} 才能受封为见习骑士）", merit, RequiredMerit);
                    return false;
                }

                Hero player = Hero.MainHero;
                if (player == null) { reason = "找不到玩家"; return false; }

                // ⭐ （计划书 T5 绝对忠诚）：**侍从血统的关系恒满 100** ⇒ 本判据对侍从**短路**。
                //    保留判据本身，是为了将来若出现"非侍从血统的受封对象"时仍按 50 卡住。
                if (!SquireManager.IsSquire(squire)
                    && SquireLoyaltyService.GetRelation(squire, player) < MinRelation)
                {
                    reason = string.Format("他对你的关系只有 {0}（需要 {1} 以上）",
                        SquireLoyaltyService.GetRelation(squire, player), MinRelation);
                    return false;
                }

                if (player.Gold < TotalCost)
                {
                    reason = string.Format("金币不足（需要 {0}，你现在 {1}）", TotalCost, player.Gold);
                    return false;
                }

                if (VassalClanManager.CountActive() >= MaxVassals())
                {
                    reason = string.Format("附庸家族已达上限（家族等级 {0} × 2 = {1} 个）",
                        Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 0, MaxVassals());
                    return false;
                }

                if (GetAvailableVillages().Count == 0)
                {
                    reason = "你名下没有可用的村庄（需要「你拥有的城镇/城堡」下属、且尚未建骑士领、**也不是荣军院**的村庄）";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                reason = "可封性检查异常（已写日志）";
                MeritModSubModule.LogError("VassalClanService.CanEnfeoff异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 可受封村庄 = **你的地**（原生归玩家家族的村 **或** 已归附的村）里，还没有骑士领、也不是荣军院的那些。
        /// ⚠️  晚：归属口径从 `Village.Bound.OwnerClan` 换成 **唯一出口 `IsPlayerControlledVillage`**
        ///   （村庄扩展定调：村庄是领地最小单元 ⇒ 归附村也能封；否则 V3 断链）。
        /// ⚠️ 逐村判据统一走 `CanEnfeoffVillage`（**唯一出口**）—— 别在这里另写一份（同一概念两处判据 = 口径分裂）。
        /// </summary>
        public static List<Settlement> GetAvailableVillages()
        {
            var result = new List<Settlement>();
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return result;

                foreach (Settlement s in Settlement.All)
                {
                    try
                    {
                        if (s == null || !s.IsVillage) continue;
                        if (s.Village == null) continue;

                        // ⭐ 「村庄归属玩家家族 + 该村没骑士领 + 不是荣军院」**一律由 `CanEnfeoffVillage` 判**（唯一出口）。
                        //    ⚠️ 原来自带一条 `ownedByPlayer` 检查（外加一个写完就没用的 `debug` 局部变量），
                        //        把归属判据**收进 CanEnfeoffVillage**：因为 `TryEnfeoff` 的兜底也走那里，
                        //       留两份就等于「列表排掉了、绕过列表的调用漏掉」。
                        string skipReason;
                        if (!CanEnfeoffVillage(s, out skipReason)) continue;   // ⭐ 唯一判据（已有骑士领 / 已是荣军院 都排除）
                        result.Add(s);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.GetAvailableVillages异常", ex);
            }
            return result;
        }

        /// <summary>
        /// **「这个村庄能不能建骑士领」的唯一判据**
        /// （ 维护者拍板：**骑士领与荣军院是同一种建筑、互斥，不能共存**）。
        ///
        /// 调用点全部走这里（改一处即全局一致）：
        /// · `GetAvailableVillages()` —— 分封时的村庄列表（直接把荣军院村排除掉）；
        /// · `TryEnfeoff()` —— **执行前兜底**（防止绕过列表直接调用）；
        /// · 将来任何新入口。
        /// ⚠️ 反向判据（"这个村能不能改荣军院"）在 `MeritHallManager.CanConvert` 里 ——
        ///   两处**互为对方的检查**，别在任何一边另写第三份。
        /// </summary>
        public static bool CanEnfeoffVillage(Settlement village, out string reason)
        {
            reason = null;
            try
            {
                if (village == null || !village.IsVillage) { reason = "这不是一个村庄"; return false; }

                string villageName = (village.Name != null) ? village.Name.ToString() : "该村";

                // ① 已经是骑士领
                if (VassalClanManager.FindEstateByVillage(village.StringId) != null)
                {
                    reason = string.Format("「{0}」已经建有骑士领了", villageName);
                    return false;
                }

                // ② 已经是荣军院（⭐ 维护者 ：两者互斥）
                if (MeritHallManager.IsMeritHall(village))
                {
                    reason = string.Format("「{0}」已经是荣军院了（骑士领与荣军院不能共存）", villageName);
                    return false;
                }

                // ③ 这座村必须**是我的地** —— ⭐  晚（维护者 D3 定案）：判据从
                //    「你城镇下属的村」放宽到**唯一归属出口** `IsPlayerControlledVillage`
                //    （= 归附村 **或** 原生归玩家家族）。
                //    ⚠️ 为什么必须放宽：村庄扩展的定调是「村庄为领地最小单元」，
                //      卡在 `Bound.OwnerClan` 就等于"归附来的村永远进不了封赏体系"（V3 断链）。
                //    ⛔ 别再写 `bound.OwnerClan == pc`：那是"必须有自己的城"的老口径，且与荣军院 4 处归属门不一致。
                Clan pc = Clan.PlayerClan;
                if (pc == null || !VillageAllegianceManager.IsPlayerControlledVillage(village))
                {
                    reason = string.Format("「{0}」不在你的领地内（只能封你自己的村，含归附村）", villageName);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.CanEnfeoffVillage异常", ex);
                reason = "村庄校验异常（已写日志）";
                return false;
            }
        }

        // ══════════════════════ 二、分封主流程 ══════════════════════

        /// <summary>
        /// 受封：把 `squire` 封为该村骑士领的领主（建立附庸家族）。
        /// ⚠️ **顺序铁律**：① 先换身份（`HeroIdentitySwapService` 会把他设回**玩家家族** + `Occupation.Lord` + 注销侍从档案）
        ///   ⇒ ② 再建家族并把他转进新家族。⛔ 顺序反了会被换身份那一步拉回玩家家族。
        /// ⚠️ 任一步失败 ⇒ **退款**并返回 false（绝不留下"钱扣了、家族没建"）。
        /// </summary>
        // ══════════════════════ 大定居点（P0-2）：无家族 → 建房 + 封城 ══════════════════════

        /// <summary>可封的城镇/城堡（玩家家族名下、未封给任何附庸、非无主）</summary>
        public static List<Settlement> GetAvailableDomains()
        {
            var result = new List<Settlement>();
            try
            {
                Clan playerClan = Clan.PlayerClan;
                if (playerClan == null) return result;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    if (s.OwnerClan != playerClan) continue;
                    if (s.Town != null && s.Town.IsOwnerUnassigned) continue;
                    if (SquireDomainGrantService.IsAlreadyGranted(s)) continue;
                    result.Add(s);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "取可封大定居点异常（按空处理）: " + ex.Message); }
            return result;
        }

        /// <summary>无家族侍从能否走「册封为封臣（先建家族）」：军衔5、无家族、金币/名额/可封地都在</summary>
        public static bool CanEnfeoffDomain(Hero squire, out string reason)
        {
            reason = "";
            try
            {
                if (squire == null) { reason = "没有对话对象"; return false; }
                if (!SquireManager.IsSquire(squire)) { reason = "他不在侍从体系内（已受封或已是家族成员）"; return false; }
                if (!squire.IsAlive) { reason = "他已阵亡"; return false; }
                if (squire.IsPrisoner) { reason = "他目前被俘"; return false; }
                if (VassalClanManager.FindByHero(squire) != null) { reason = "他已有附庸家族"; return false; }

                int rank = SquireRank.GetRank(squire);
                if (rank < SquireDomainGrantService.MinRankForDomain)
                {
                    reason = string.Format("他的军衔只有「{0}」（需要「{1}」才能受领地级封地）",
                        SquireRank.GetRankName(rank), SquireRank.GetRankName(SquireDomainGrantService.MinRankForDomain));
                    return false;
                }

                Hero player = Hero.MainHero;
                if (player == null) { reason = "找不到玩家"; return false; }
                if (player.Gold < TotalCost)
                {
                    reason = string.Format("金币不足（需要 {0}，你现在 {1}）", TotalCost, player.Gold);
                    return false;
                }
                if (VassalClanManager.CountActive() >= MaxVassals())
                {
                    reason = string.Format("附庸家族已达上限（家族等级 {0} × 2 = {1} 个）",
                        Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 0, MaxVassals());
                    return false;
                }
                if (GetAvailableDomains().Count == 0)
                {
                    reason = "你名下没有可封的城镇或城堡";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                reason = "可封性检查异常（已写日志）";
                MeritModSubModule.LogError("VassalClanService.CanEnfeoffDomain异常", ex);
                return false;
            }
        }

        /// <summary>目标大定居点自身能不能封（无家族入口用；人侧判据见 `CanEnfeoffDomain(Hero, out)`）</summary>
        public static bool CanEnfeoffDomain(Hero squire, Settlement s, out string reason)
        {
            if (!CanEnfeoffDomain(squire, out reason)) return false;
            if (s == null) { reason = "目标据点为空"; return false; }
            if (!s.IsFortification) { reason = "只能封城镇 / 城堡"; return false; }
            if (s.OwnerClan == null) { reason = "该据点没有归属家族"; return false; }
            if (s.OwnerClan != Clan.PlayerClan) { reason = string.Format("「{0}」不属于你的家族，不能拿来封", SafeSettlementName(s)); return false; }
            if (s.Town != null && s.Town.IsOwnerUnassigned) { reason = "该据点当前处于无主状态，暂不能封"; return false; }
            if (SquireDomainGrantService.IsAlreadyGranted(s)) { reason = "该据点已经封给某个附庸家族了"; return false; }
            return true;
        }

        /// <summary>
        /// ⭐ **无家族 → 大定居点**：照村庄分封同一套建家族方法，但**不建骑士领**；
        /// 家族以城/堡为家，随后 `GrantDomain` 真迁主权（费用 8000，在 `GrantDomain` 扣）。
        /// </summary>
        public static bool TryEnfeoffDomain(Hero squire, Settlement domain, string clanName, out string detail)
        {
            detail = "";
            try
            {
                if (!CanEnfeoffDomain(squire, domain, out detail)) return false;

                Hero player = Hero.MainHero;
                string displayClanName = string.IsNullOrWhiteSpace(clanName)
                    ? (squire.Name != null ? squire.Name.ToString() : "无名") + "家族"
                    : clanName.Trim();
                if (displayClanName.Length > 8) displayClanName = displayClanName.Substring(0, 8);

                int day = (int)CampaignTime.Now.ToDays;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 开始大定居点受封：{0}（军衔 {1}）⇒ {2}（{3}）｜家族名 {4}｜费用 {5}",
                    SafeName(squire), SquireRank.GetRankName(SquireRank.GetRank(squire)),
                    domain.Name, domain.StringId, displayClanName, TotalCost));

                string swapDetail;
                if (!HeroIdentitySwapService.TrySwap(squire, SquireManager.PromoteIdentity.Lord, out swapDetail))
                {
                    detail = "身份转换失败：" + swapDetail;
                    return false;
                }
                MeritDebug.Log(LogTag, "[附庸] 已换身份（侍从 ⇒ 领主形态）：" + swapDetail);

                Clan created = CreateVassalClan(squire, domain, displayClanName);
                if (created == null) { detail = "创建附庸家族失败（已写日志）"; return false; }
                MeritHeroProbe.Log("受封-建家族后", squire);

                var rec = new VassalClanRecord
                {
                    ClanId = created.StringId,
                    SuzerainClanId = Clan.PlayerClan != null ? Clan.PlayerClan.StringId : "",
                    FounderHeroId = squire.StringId,
                    EstateVillageId = "",
                    TributeRatio = 0.1f,
                    IsActive = true,
                    EnfeoffDay = day,
                    ClanNameSnapshot = displayClanName,
                    FounderNameSnapshot = SafeName(squire),
                    FamilyMerit = SquireRank.GetSquireMerit(squire)
                };
                rec.EnsureDefaults();
                VassalClanManager.Vassals.Add(rec);

                // 费用在 GrantDomain 里扣（8000）；失败会留一个无地家族，可从他对话里重试
                string grantDetail;
                if (!SquireDomainGrantService.GrantDomain(squire, domain, out grantDetail))
                {
                    detail = "建家族后封城失败：" + grantDetail;
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★大定居点受封失败★ {0}｜家族已建但无地，可从他对话里重试：{1}",
                        SafeName(squire), grantDetail));
                    return false;
                }

                FinalizeNewVassalParty(squire, created, domain);
                try { VassalGovernorService.SetForDomain(rec, domain); }
                catch (Exception gx) { MeritDebug.Log(LogTag, "[附庸] 大定居点设总督失败: " + gx.Message); }

                detail = string.Format("{0} 已受封为封臣，家族以「{1}」为家", SafeName(squire), SafeSettlementName(domain));
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 大定居点受封完成：家族 {0}（{1}）｜领地 {2}（{3}）｜无骑士领｜始祖 {4}｜第 {5} 天",
                    displayClanName, created.StringId, SafeSettlementName(domain), domain.StringId, SafeName(squire), day));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.TryEnfeoffDomain异常", ex);
                detail = "受封异常（详见运行日志）";
                return false;
            }
        }

        /// <summary>出列 / 建队 / 配偶随迁 / 装备体检（与村庄分封同一套口径；P0-2 复制，后续可抽公共）</summary>
        private static void FinalizeNewVassalParty(Hero squire, Clan created, Settlement home)
        {
            try
            {
                var hisParty = squire.PartyBelongedTo;
                if (hisParty == MobileParty.MainParty)
                {
                    MobileParty.MainParty.MemberRoster.AddToCounts(squire.CharacterObject, -1);
                    hisParty = null;
                    MeritDebug.Log(LogTag, string.Format("[附庸] {0} 已离开玩家队伍（从主队名册移除）", SafeName(squire)));
                }
                if (hisParty == null)
                {
                    var newParty = TaleWorlds.CampaignSystem.Party.PartyComponents.LordPartyComponent.CreateLordParty(
                        squire.CharacterObject.StringId, squire, MobileParty.MainParty.Position, 3f, home, squire);
                    if (newParty != null)
                    {
                        newParty.MemberRoster.AddToCounts(created.Culture.BasicTroop, MBRandom.RandomInt(12, 15));
                        newParty.MemberRoster.AddToCounts(created.Culture.EliteBasicTroop, MBRandom.RandomInt(10, 15));
                        MeritDebug.Log(LogTag, string.Format("[附庸] 已为 {0} 建立领主部队（{1}，初始兵力 {2}）",
                            SafeName(squire), newParty.StringId, newParty.MemberRoster.TotalManCount));
                    }
                    else MeritDebug.Log(LogTag, "[附庸] 领主部队建立失败（他会以无部队领主身份存在，原生会自行处理）");
                }
                else
                {
                    hisParty.ActualClan = created;
                    try { hisParty.Party.SetVisualAsDirty(); } catch { }
                    MeritDebug.Log(LogTag, string.Format("[附庸] {0} 原有的部队已整支改归新家族（{1}，{2} 人）",
                        SafeName(squire), hisParty.StringId, hisParty.MemberRoster != null ? hisParty.MemberRoster.TotalManCount : 0));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：大定居点出列/建部队失败（分封本身已完成）", ex); }

            try
            {
                Hero spouse = squire.Spouse;
                bool spouseLeadsOtherClan = false;
                try
                {
                    spouseLeadsOtherClan = spouse != null && spouse.IsAlive && spouse.IsClanLeader
                        && spouse.Clan != null && spouse.Clan != created && spouse.Clan != Clan.PlayerClan;
                }
                catch { }
                if (spouseLeadsOtherClan)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸] {0} 的配偶 {1} 是另一个家族的族长（{2}）⇒ 不强行迁入新家族，避免拆散其家族",
                        SafeName(squire), SafeName(spouse),
                        spouse.Clan != null && spouse.Clan.Name != null ? spouse.Clan.Name.ToString() : "?"));
                }
                else if (spouse != null && spouse.IsAlive && spouse.Clan != created)
                {
                    try
                    {
                        if (spouse.PartyBelongedTo == MobileParty.MainParty)
                        {
                            MobileParty.MainParty.MemberRoster.AddToCounts(spouse.CharacterObject, -1);
                            MeritModSubModule.LogInfo(string.Format("[附庸] {0} 的配偶 {1} 已一并离开玩家队伍",
                                SafeName(squire), SafeName(spouse)));
                        }
                    }
                    catch (Exception pex) { MeritModSubModule.LogError("附庸：大定居点配偶出列失败", pex); }

                    string idDetail;
                    bool idOk = HeroIdentitySwapService.TrySwap(spouse, SquireManager.PromoteIdentity.Lord, out idDetail);
                    spouse.Clan = created;
                    try { spouse.UpdateHomeSettlement(); } catch { }
                    try { foreach (Hero m in created.Heroes) m.UpdateHomeSettlement(); } catch { }
                    // ⭐ 随迁后立即安置到新家族封地（村/城/堡同一口径；ResolveEstateSettlement 已补域兜底）
                    try { MarriageSpouseService.PlaceSpouseAfterMarriage(spouse, squire); }
                    catch (Exception plx) { MeritModSubModule.LogError("附庸：大定居点配偶入新家族后安置失败", plx); }
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸] {0} 的配偶 {1} 已随迁入新家族并转为骑士身份｜身份转换：{2}",
                        SafeName(squire), SafeName(spouse), idOk ? "成功" : ("失败：" + (idDetail ?? "原因未知"))));
                    MeritEquipmentGuard.SanitizeHeroEquipment(spouse);
                    MeritHeroProbe.Log("受封后-配偶", spouse);
                }
            }
            catch (Exception sex) { MeritModSubModule.LogError("附庸：大定居点配偶随迁失败（分封本身已完成）", sex); }

            try
            {
                MeritEquipmentGuard.SanitizeHeroEquipment(squire);
                MeritHeroProbe.Log("受封后", squire);
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：大定居点装备体检失败", ex); }
        }

        /// <summary>
        /// 大定居点补封成功后的收尾（无地家族重试封城用）：出列/建队/配偶随迁/装备体检 + 总督。
        /// 与 `TryEnfeoffDomain` 成功路径同一套 `FinalizeNewVassalParty`，避免重试路径漏掉配偶安置。
        /// </summary>
        public static void FinalizeAfterDomainGrant(Hero squire, Settlement domain)
        {
            try
            {
                if (squire == null || domain == null) return;
                Clan clan = squire.Clan;
                if (clan == null) return;
                FinalizeNewVassalParty(squire, clan, domain);
                try
                {
                    VassalClanRecord rec = VassalClanManager.FindByHero(squire);
                    if (rec != null) VassalGovernorService.SetForDomain(rec, domain);
                }
                catch (Exception gx) { MeritDebug.Log(LogTag, "[附庸] 补封收尾设总督失败: " + gx.Message); }
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalClanService.FinalizeAfterDomainGrant异常", ex); }
        }

        public static bool TryEnfeoff(Hero squire, Settlement village, string clanName, out string detail)
        {
            detail = "";
            bool paid = false;
            Clan created = null;

            try
            {
                if (!CanEnfeoff(squire, out detail)) return false;
                if (village == null) { detail = "没有选择村庄"; return false; }

                // ⭐  维护者拍板：骑士领与荣军院**互斥** ⇒ 执行前**兜底校验**
                //    （分封列表已经排除掉了，这里防的是"绕过列表直接调用"）
                //    ⚠️ 必须放在**扣钱之前** —— 否则要么白扣一次、要么得走退款路径
                string villageReason;
                if (!CanEnfeoffVillage(village, out villageReason))
                {
                    detail = villageReason;
                    MeritDebug.Log(LogTag, string.Format(
                        "[附庸] 分封被拦：村庄 {0}（{1}）不能建骑士领 —— {2}",
                        village.Name, village.StringId, villageReason));
                    return false;
                }

                Hero player = Hero.MainHero;
                string displayClanName = string.IsNullOrWhiteSpace(clanName)
                    ? (squire.Name != null ? squire.Name.ToString() : "无名") + "家族"
                    : clanName.Trim();
                if (displayClanName.Length > 8) displayClanName = displayClanName.Substring(0, 8);   // 设计 §2.3：限 8 字

                int day = (int)CampaignTime.Now.ToDays;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 开始受封：{0}（战功 {1}）⇒ 村庄 {2}（{3}）｜家族名 {4}｜费用 {5}",
                    SafeName(squire), SquireRank.GetSquireMerit(squire), village.Name, village.StringId,
                    displayClanName, TotalCost));

                // ① 扣钱（失败要退）
                GiveGoldAction.ApplyBetweenCharacters(player, null, TotalCost, true);
                paid = true;
                MeritDebug.Log(LogTag, string.Format("[附庸] 已扣费 {0}（余额 {1}）", TotalCost, player.Gold));

                // ② 换身份：侍从 ⇒ 我们的"领主"形态（回玩家家族 + Occupation.Lord + 注销侍从档案）
                //    ⚠️ 复用唯一出口，本文件不自己写身份逻辑
                string swapDetail;
                if (!HeroIdentitySwapService.TrySwap(squire, SquireManager.PromoteIdentity.Lord, out swapDetail))
                {
                    detail = "身份转换失败：" + swapDetail;
                    Refund(player, paid);
                    return false;
                }
                MeritDebug.Log(LogTag, "[附庸] 已换身份（侍从 ⇒ 领主形态）：" + swapDetail);

                // ③ 建附庸家族（只复用原生前半段，跳过 ApplyByGift）
                created = CreateVassalClan(squire, village, displayClanName);
                if (created == null)
                {
                    detail = "创建附庸家族失败（已写日志）";
                    Refund(player, paid);
                    return false;
                }

                // ⭐  维护者拍板（方案 A）：**受封流程的第 1 个体检点，就打在「建家族」刚回来**。
                //   要回答的问题 = 维护者的怀疑「我们建家族时，原生会不会按原版逻辑改角色装备」。
                //   对照点：`HeroIdentitySwapService.cs:231` 的「转换后」体检（它在**建家族之前**、流程第一步）
                //   ⇒ 两行一 diff，装备件数/槽位若变了就是这一步干的，没变就排除这一步。
                //   ⚠️ 为什么不能沿用「转换后」那一行：那行打在建家族**之前**，中间隔着建家族 / 建队 / 配偶随迁。
                MeritHeroProbe.Log("受封-建家族后", squire);

                // ④ 建 1 级骑士领 + 家族记录
                var estate = new KnightEstateRecord
                {
                    VillageId = village.StringId,
                    VassalClanId = created.StringId,
                    DisplayName = displayClanName + "领",
                    Level = 1,
                    BuiltDay = day,
                    LastUpgradeDay = day
                };
                estate.EnsureDefaults();
                VassalClanManager.Estates.Add(estate);

                var rec = new VassalClanRecord
                {
                    ClanId = created.StringId,
                    SuzerainClanId = Clan.PlayerClan != null ? Clan.PlayerClan.StringId : "",
                    FounderHeroId = squire.StringId,
                    EstateVillageId = village.StringId,
                    TributeRatio = 0.1f,
                    IsActive = true,
                    EnfeoffDay = day,
                    ClanNameSnapshot = displayClanName,
                    FounderNameSnapshot = SafeName(squire),
                    FamilyMerit = SquireRank.GetSquireMerit(squire)
                };
                rec.EnsureDefaults();
                VassalClanManager.Vassals.Add(rec);

                detail = string.Format("{0} 已受封为骑士，在{1}建立「{2}」", SafeName(squire), village.Name, estate.DisplayName);
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 受封完成：家族 {0}（{1}）｜骑士领 {2}（村 {3}）｜始祖 {4}｜第 {5} 天",
                    displayClanName, created.StringId, estate.DisplayName, village.StringId, SafeName(squire), day));
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 当前附庸家族 {0}/{1} 个｜骑士领 {2} 个",
                    VassalClanManager.CountActive(), MaxVassals(), VassalClanManager.Estates.Count));

                // ⭐ 建一支**空驻军**（玩家随后可用「管理驻军」往里放兵；上限按骑士领等级 50/100/150）
                //    用 CustomPartyComponent（普通部队），不是 GarrisonPartyComponent —— 见 `VassalEstateGarrisonService` 顶部说明
                try
                {
                    var garrison = VassalEstateGarrisonService.EnsureGarrison(rec, estate, village);
                    MeritDebug.Log(LogTag, garrison != null
                        ? string.Format("[附庸] 骑士领驻军已就位：{0}（上限 {1}）", garrison.StringId, VassalEstateGarrisonService.GetPartySizeLimit(estate))
                        : "[附庸] 骑士领驻军未能建立（不影响分封本身，详见日志）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 建立骑士领驻军异常（不影响分封本身）: " + ex.Message); }

                // ⭐⭐  补上「**让他真的出列**」—— 照原生 `CompanionRolesCampaignBehavior.ClanNameSelectionIsDone`
                //    的 ④⑤⑥ 三步（原文件 `CompanionRolesCampaignBehavior.cs:267-282` 原文照抄口径）：
                //      ④ 还在玩家队里 ⇒ 从主队名册移除；
                //      ⑤ 他**没有**自己的部队 ⇒ 建一支领主部队（含文化基础兵/精锐兵，数量同原生 12~15 / 10~15）；
                //      ⑥ 他**已有**部队（= 侍从时期带队那支）⇒ **整支部队改归属到新家族**（维护者  拍板 A：部队跟着他走）。
                //    ⚠️ 为什么之前人还在队里：分封只改了 `Hero.Clan`，而"出列 + 建/收部队"在**调用方**那条链里
                //       （`Clan.CreateCompanionToLordClan` 本身只有 15 行、不含这些）⇒ 上一版漏抄了调用方。
                try
                {
                    var hisParty = squire.PartyBelongedTo;

                    if (hisParty == MobileParty.MainParty)
                    {
                        MobileParty.MainParty.MemberRoster.AddToCounts(squire.CharacterObject, -1);
                        hisParty = null;
                        MeritDebug.Log(LogTag, string.Format("[附庸] {0} 已离开玩家队伍（从主队名册移除）", SafeName(squire)));
                    }

                    if (hisParty == null)
                    {
                        var newParty = TaleWorlds.CampaignSystem.Party.PartyComponents.LordPartyComponent.CreateLordParty(
                            squire.CharacterObject.StringId, squire, MobileParty.MainParty.Position, 3f, village, squire);
                        if (newParty != null)
                        {
                            newParty.MemberRoster.AddToCounts(created.Culture.BasicTroop, MBRandom.RandomInt(12, 15));
                            newParty.MemberRoster.AddToCounts(created.Culture.EliteBasicTroop, MBRandom.RandomInt(10, 15));
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸] 已为 {0} 建立领主部队（{1}，初始兵力 {2}）",
                                SafeName(squire), newParty.StringId, newParty.MemberRoster.TotalManCount));
                        }
                        else MeritDebug.Log(LogTag, "[附庸] 领主部队建立失败（他会以无部队领主身份存在，原生会自行处理）");
                    }
                    else
                    {
                        hisParty.ActualClan = created;
                        try { hisParty.Party.SetVisualAsDirty(); } catch { }
                        MeritDebug.Log(LogTag, string.Format(
                            "[附庸] {0} 原有的部队已整支改归新家族（{1}，{2} 人）",
                            SafeName(squire), hisParty.StringId, hisParty.MemberRoster != null ? hisParty.MemberRoster.TotalManCount : 0));
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("附庸：出列/建部队失败（分封本身已完成）", ex);
                }

                // ⭐⭐⭐  维护者定案：**已婚侍从受封时，配偶一起跟走、并升成骑士**。
                //   背景（维护者问"这条线有没有 bug"时查出来的）：侍从阶段配偶按"婚后归属"定案归在
                //   **玩家家族** ⇒ 若分封只转他本人，夫妻就被拆到两个家族；而她**又不在附庸家族的管辖里**
                //   （住不了骑士领、带兵栏位管不到、子女归属也不可控）。
                //   ⇒ 这里把配偶一并转进新家族，并让她的身份跟上（`squire_` ⇒ `knight_`）。
                try
                {
                    Hero spouse = squire.Spouse;
                    bool spouseLeadsOtherClan = false;
                    try
                    {
                        spouseLeadsOtherClan = spouse != null && spouse.IsAlive && spouse.IsClanLeader
                            && spouse.Clan != null && spouse.Clan != created && spouse.Clan != Clan.PlayerClan;
                    }
                    catch { }
                    if (spouseLeadsOtherClan)
                    {
                        MeritModSubModule.LogInfo(string.Format(
                            "[附庸] {0} 的配偶 {1} 是另一个家族的族长（{2}）⇒ 不强行迁入新家族，避免拆散其家族",
                            SafeName(squire), SafeName(spouse),
                            spouse.Clan != null && spouse.Clan.Name != null ? spouse.Clan.Name.ToString() : "?"));
                    }
                    else if (spouse != null && spouse.IsAlive && spouse.Clan != created)
                    {
                        // ⚠️ 与 `SquireMarriageService.EnsureClanAfterMarriage` 同款：**只改归属**，
                        //    绝不重复"摘人出队 / 解散部队 / fugitive"那套 —— 原生在婚配那一刻已经做过一次了。
                        // ⚠️⚠️  维护者实测补漏：配偶**随迁了家族、人却还挂在玩家队伍里**
                        //    （名义上已是附庸家族成员、实际还在你队里 ⇒ 状态自相矛盾）。
                        //    ⇒ 这里也把他从**主队名册**移除（与始祖出列同款）。
                        //    ⚠️ 移除后他暂时"无队无住处" ⇒ 每日巡检会把他安置到骑士领（栏位不够时当流动头人）。
                        try
                        {
                            if (spouse.PartyBelongedTo == MobileParty.MainParty)
                            {
                                MobileParty.MainParty.MemberRoster.AddToCounts(spouse.CharacterObject, -1);
                                MeritModSubModule.LogInfo(string.Format("[附庸] {0} 的配偶 {1} 已一并离开玩家队伍",
                                    SafeName(squire), SafeName(spouse)));
                            }
                        }
                        catch (Exception pex)
                        {
                            MeritModSubModule.LogError("附庸：配偶出列失败（他可能仍挂在玩家队伍里）", pex);
                        }

                        // ⚠️⚠️  深夜（维护者实测："侍从没跟着族长出去，而且还变成了领主"）：
                        //   **身份转换必须排在设置家族之前** —— `HeroIdentitySwapService.TrySwap` 转"领主"时
                        //   会**无条件** `hero.Clan = Clan.PlayerClan`（`HeroIdentitySwapService.cs:286`）
                        //   ⇒ 原来"先设家族、后转换"的顺序会被它**整个覆盖掉**：
                        //     日志实证 = `开始 …Clan=player_faction_vassal_xxx` ⇒ `完成 …Clan=player_faction`，
                        //     结果配偶明明出了列、却依然挂在**玩家家族**（= 维护者看到的"没跟着族长出去"）。
                        //   ⇒ 现在：**先转换，再把家族钉到新家族上**（这一行的顺序**不能反**）。
                        string idDetail;
                        bool idOk = HeroIdentitySwapService.TrySwap(spouse, SquireManager.PromoteIdentity.Lord, out idDetail);

                        spouse.Clan = created;
                        try { spouse.UpdateHomeSettlement(); } catch { }
                        try { foreach (Hero m in created.Heroes) m.UpdateHomeSettlement(); } catch { }
                        // ⭐ 随迁后立即安置到新家族封地（村/城/堡同一口径；ResolveEstateSettlement 已补域兜底）
                        try { MarriageSpouseService.PlaceSpouseAfterMarriage(spouse, squire); }
                        catch (Exception plx) { MeritModSubModule.LogError("附庸：配偶入新家族后安置失败", plx); }

                        // ⭐ 走 `LogInfo`（永远可见）：这是"人的去向与编制"，默认设置下也必须能查到。
                        MeritModSubModule.LogInfo(string.Format(
                            "[附庸] {0} 的配偶 {1} 已随迁入新家族并转为骑士身份｜身份转换：{2}",
                            SafeName(squire), SafeName(spouse), idOk ? "成功" : ("失败：" + (idDetail ?? "原因未知"))));

                        // 配偶的对照体检（同「受封-建家族后」口径）；⭐ 先整理装备套、再体检
                        MeritEquipmentGuard.SanitizeHeroEquipment(spouse);
                        MeritHeroProbe.Log("受封后-配偶", spouse);
                    }
                }
                catch (Exception sex)
                {
                    MeritModSubModule.LogError("附庸：配偶随迁失败（分封本身已完成，配偶可能仍在玩家家族）", sex);
                }

                // ⭐ 受封流程**末尾**：先"整理装备套"（真修复），再打体检（看的是修完的状态）
                //   ⇒ 与上面「受封-建家族后」对照，能把"是建家族改的"和"是后面某步改的"分开。
                MeritEquipmentGuard.SanitizeHeroEquipment(squire);
                MeritHeroProbe.Log("受封后", squire);

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.TryEnfeoff异常（已尝试退款）", ex);
                Refund(Hero.MainHero, paid);
                if (created != null)
                {
                    try
                    {
                        var r = VassalClanManager.FindByClanId(created.StringId);
                        if (r != null) r.IsActive = false;
                    }
                    catch { }
                }
                detail = "受封失败（已退款，详情见日志）";
                return false;
            }
        }

        /// <summary>
        /// **家族旗的唯一出口**（ 抽出）：玩家附庸与 AI 附属家族都从这儿取。
        ///
        /// ⚠️ 为什么必须有它：`Clan.CreateClan` 只 `new Clan()` + 注册，**不会建旗**（原生建旗在
        ///   `Clan.Deserialize:891-898`：有 `banner_key` 就解，没有就 `Banner.CreateRandomClanBanner(hash)`）。
        ///   而百科家族页的纹章就是 `new BannerImageIdentifierVM(_faction.Banner, …)`（`EncyclopediaClanPageVM.cs:608`），
        ///   大地图部队的旗也读 `MapFaction.Banner` ⇒ **没有 `_banner` 就整块空白**。
        ///
        /// ⚠️ 图标 id **必须**从文化的 `PossibleClanBannerIconsIDs` 里取（原生 `CompanionRolesCampaignBehavior
        ///   .AddBannerIdToUsedIcons` 同款）；取不到就传 **-1** 让引擎随机挑一个合法图标 ——
        ///   ⛔ 别用 `MBRandom.RandomInt(1, 60)`：那多半给无效 id ⇒ 家族旗「**纯单色、没有任何图案**」（ 维护者实测）。
        ///
        /// @param culture     图标候选来源（一般传家族文化）
        /// @param colorSource 底色/图标色来源（一般传所属派系：村庄所属派系 / 宗主王国）
        /// @param logTag      日志标签（玩家走 `附庸`、AI 走 `AI附属`）
        /// </summary>
        public static Banner BuildClanBanner(CultureObject culture, IFaction colorSource, string logTag)
        {
            string tag = string.IsNullOrEmpty(logTag) ? LogTag : logTag;
            try
            {
                uint bgColor = 0u, iconColor = 0u;
                try
                {
                    if (colorSource != null && colorSource.Banner != null)
                    {
                        bgColor = colorSource.Banner.GetPrimaryColor();
                        iconColor = colorSource.Banner.GetFirstIconColor();
                    }
                }
                catch { }

                int iconCount = 0;
                int iconMeshId = -1;        // -1 ⇒ 引擎随机挑合法图标
                try
                {
                    var ids = culture != null ? culture.PossibleClanBannerIconsIDs : null;
                    if (ids != null && ids.Count > 0)
                    {
                        iconCount = ids.Count;
                        iconMeshId = ids.GetRandomElement();
                    }
                }
                catch { }

                Banner flag = Banner.CreateOneColoredBannerWithOneIcon(bgColor, iconColor, iconMeshId);
                MeritDebug.Log(tag, string.Format(
                    "[家族旗帜] 已生成：底色=0x{0:X8} 图标色=0x{1:X8} 图标 id={2}（文化 {3} 的 {4} 个候选）",
                    bgColor, iconColor, iconMeshId, culture != null ? culture.StringId : "null", iconCount));
                return flag;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(tag, "[家族旗帜] ★生成失败★（退回引擎随机旗）: " + ex.Message);
                try { return Banner.CreateRandomClanBanner(); } catch { return null; }
            }
        }

        /// <summary>
        /// 建家族：**照 `Clan.CreateCompanionToLordClan` 的写法，但跳过 `ApplyByGift`**。
        /// ⚠️ `Clan.Tier` 是 private set ⇒ 反射写 `_tier`（自己钳制）。
        /// </summary>
        /// <summary>
        /// 【侍从建家族生成家人 NPC】—— 维护者定：
        ///   · 开关 `VassalClanFamilySpawnEnabled` 默认开启；关闭时只建家族、不生成。
        ///   · 按原版 `CompanionRolesCampaignBehavior.SpawnNewHeroesForNewCompanionClan` 同款：
        ///     生成 2 名同文化 `LordTemplates` 随机 NPC（年龄 HeroComesOfAge~50），各带一套固定技能预设；
        ///     入新家族、激活、住进封地、与玩家及彼此关系 +5~10；不设配偶/父母/子女关系。
        ///   · 覆盖村庄骑士领与城/堡封臣两条建家族路径（都走 `CreateVassalClan`）；
        ///     AI 领主的附属家族走 `MeritAiVassalService` 自己的 4 口之家，不受此开关影响。
        ///   · 已有妻子由 `VassalClanService` 的配偶随迁逻辑另行迁入并升为骑士；
        ///     生成成员不会占用/覆盖配偶身份，也不与配偶建立亲属关系。
        ///   · 整个生成失败只记日志，绝不影响建家族本身。
        /// </summary>
        private static int SpawnFamilyForNewVassalClan(Hero founder, Clan clan, Settlement settlement)
        {
            try
            {
                if (founder == null || clan == null || settlement == null) return 0;
                if (!MeritModSettings.VassalClanFamilySpawnOn)
                {
                    MeritDebug.Log(LogTag, "[附庸] 侍从建家族生成家人 NPC：开关关闭 ⇒ 跳过");
                    return 0;
                }

                CultureObject culture = founder.Culture;
                if (culture == null || culture.LordTemplates == null || culture.LordTemplates.Count == 0)
                {
                    MeritDebug.Log(LogTag, "[附庸] 生成家人 NPC 跳过：文化或领主模板为空");
                    return 0;
                }

                int minAge = 18;
                try { minAge = Campaign.Current.Models.AgeModel.HeroComesOfAge; } catch { }
                int maxAge = 50;
                if (maxAge <= minAge) maxAge = minAge + 1;

                var members = new List<Hero>();
                Hero first = CreateVassalClanFamilyMember(founder, settlement, minAge, maxAge, true);
                if (first != null) members.Add(first);
                Hero second = CreateVassalClanFamilyMember(founder, settlement, minAge, maxAge, false);
                if (second != null) members.Add(second);
                if (members.Count == 0)
                {
                    MeritDebug.Log(LogTag, "[附庸] 生成家人 NPC 失败：两名均创建失败");
                    return 0;
                }

                // 顺序照原版：生成成员 + 始祖一起入族/激活/关系；始祖不重复入定居点
                var group = new List<Hero>(members);
                if (founder != null) group.Add(founder);
                foreach (Hero item in group)
                {
                    if (item == null) continue;
                    if (item != founder)
                    {
                        try { item.Clan = clan; }
                        catch (Exception cex) { MeritModSubModule.LogError("附庸：家人 NPC 入族失败", cex); continue; }
                        try { item.ChangeState(Hero.CharacterStates.Active); } catch { }
                        try { item.UpdateHomeSettlement(); } catch { }
                        try { EnterSettlementAction.ApplyForCharacterOnly(item, settlement); }
                        catch (Exception esx) { MeritDebug.Log(LogTag, "[附庸] 家人 NPC 入定居点失败: " + esx.Message); }
                    }
                    try { ChangeRelationAction.ApplyRelationChangeBetweenHeroes(item, Hero.MainHero, MBRandom.RandomInt(5, 10), false); } catch { }
                    foreach (Hero other in group)
                    {
                        if (other != null && other != item)
                        {
                            try { ChangeRelationAction.ApplyRelationChangeBetweenHeroes(item, other, MBRandom.RandomInt(5, 10), false); } catch { }
                        }
                    }
                }

                var sb = new System.Text.StringBuilder();
                foreach (Hero m in members)
                {
                    if (m == null) continue;
                    if (sb.Length > 0) sb.Append("、");
                    sb.AppendFormat("{0}（{1}，{2} 岁，{3}）",
                        m.Name != null ? m.Name.ToString() : m.StringId, m.StringId,
                        (int)m.Age, m.IsFemale ? "女" : "男");
                }
                MeritModSubModule.LogInfo(string.Format(
                    "[附庸] 已生成家人 NPC {0} 名（同族/同文化 {1}）：{2}｜家族 {3}｜入定居点 {4}",
                    members.Count, culture.StringId, sb.ToString(),
                    clan.Name != null ? clan.Name.ToString() : clan.StringId, settlement.StringId));
                return members.Count;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.SpawnFamilyForNewVassalClan异常（家族已建，忽略）", ex);
                return 0;
            }
        }

        private static Hero CreateVassalClanFamilyMember(Hero founder, Settlement settlement, int minAge, int maxAge, bool firstPreset)
        {
            try
            {
                CultureObject culture = founder.Culture;
                if (culture == null || culture.LordTemplates == null || culture.LordTemplates.Count == 0) return null;
                CharacterObject template = culture.LordTemplates[MBRandom.RandomInt(0, culture.LordTemplates.Count)];
                int age = MBRandom.RandomInt(minAge, maxAge);
                Hero hero = HeroCreator.CreateSpecialHero(template, settlement, null, null, age);
                if (hero == null) return null;
                if (hero.Occupation != Occupation.Lord)
                {
                    try { hero.SetNewOccupation(Occupation.Lord); } catch { }
                }
                if (firstPreset)
                {
                    SetInitialSkillSafe(hero, DefaultSkills.Steward, MBRandom.RandomInt(100, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.Leadership, MBRandom.RandomInt(125, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.OneHanded, MBRandom.RandomInt(125, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.Medicine, MBRandom.RandomInt(100, 175));
                }
                else
                {
                    SetInitialSkillSafe(hero, DefaultSkills.OneHanded, MBRandom.RandomInt(100, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.Leadership, MBRandom.RandomInt(125, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.Tactics, MBRandom.RandomInt(125, 175));
                    SetInitialSkillSafe(hero, DefaultSkills.Engineering, MBRandom.RandomInt(125, 175));
                }
                return hero;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.CreateVassalClanFamilyMember异常", ex);
                return null;
            }
        }

        private static void SetInitialSkillSafe(Hero hero, SkillObject skill, int value)
        {
            try
            {
                if (hero != null && hero.HeroDeveloper != null && skill != null)
                    hero.HeroDeveloper.SetInitialSkillLevel(skill, value);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "[附庸] 家人 NPC 设技能失败: " + ex.Message);
            }
        }

        private static Clan CreateVassalClan(Hero founder, Settlement village, string clanName)
        {
            try
            {
                Clan playerClan = Clan.PlayerClan;
                string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
                string clanId = (playerClan != null ? playerClan.StringId : "player_clan") + "_vassal_" + suffix;

                Clan clan = Clan.CreateClan(clanId);
                if (clan == null) { MeritDebug.Log(LogTag, "[附庸] CreateClan 返回 null"); return null; }

                var name = new TextObject(clanName);
                clan.ChangeClanName(name, name);
                // ⭐  维护者拍板：家族文化 = **始祖本人**的文化（"侍从文化"），不是村庄/玩家文化
                CultureObject founderCulture = null;
                try { founderCulture = founder.Culture; } catch { }
                if (founderCulture == null) founderCulture = village.Culture;   // 兜底：读不到才退回村庄文化
                if (founderCulture != null) clan.Culture = founderCulture;
                MeritDebug.Log(LogTag, string.Format("[附庸] 家族文化 = {0}", founderCulture != null ? founderCulture.StringId : "null"));

                // 旗帜：**走唯一出口 `BuildClanBanner`**（ 抽出来，AI 附属家族走同一套 —— 见 `MeritAiVassalService`）
                try
                {
                    Banner flag = BuildClanBanner(founderCulture, village != null ? village.MapFaction : null, LogTag);
                    if (flag != null) clan.Banner = flag;
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设旗帜失败（用默认，不影响分封）: " + ex.Message); }

                // 加入玩家所在王国（玩家没有王国 ⇒ 保持无王国，不算错误）
                try
                {
                    if (playerClan != null && playerClan.Kingdom != null)
                    {
                        // ⭐  深夜：**必须走原生动作**，不能直接赋 `clan.Kingdom` ——
                        //   原生 `ApplyByJoinToKingdom` 才会维护 `Kingdom.Clans` 列表、
                        //   并同步外交战争状态（`FactionHelper.AdjustFactionStancesForClanJoiningKingdom`）。
                        //   直接赋 setter 会让家族"名义上属于王国、实际不在名单里"，可能出现
                        //   **关系仍显示中立**、王国战事不同步等问题。
                        //   ⚠️ `showNotification: false`：分封本身已有自己的提示，别再叠一条。
                        //   ⚠️ 我们的外交守卫对"加入玩家自己的王国"是放行的，不会被拦。
                        ChangeKingdomAction.ApplyByJoinToKingdom(clan, playerClan.Kingdom, default(CampaignTime), false);
                        MeritDebug.Log(LogTag, string.Format("[附庸] 家族已并入你的王国（{0}）⇒ 关系为友军",
                            playerClan.Kingdom.Name != null ? playerClan.Kingdom.Name.ToString() : playerClan.Kingdom.StringId));
                    }
                    else MeritDebug.Log(LogTag, "[附庸] 玩家家族不属于任何王国 ⇒ 附庸家族同样不加入王国（原生的「友方」只认同一个王国，此时只可能是中立）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设王国失败: " + ex.Message); }

                // ⚠️ Tier 是 private set ⇒ 反射写字段，并自己钳制
                try
                {
                    int tier = 1;
                    var model = Campaign.Current != null ? Campaign.Current.Models.ClanTierModel : null;
                    if (model != null) tier = Math.Max(model.MinClanTier, Math.Min(model.MaxClanTier, tier));
                    var field = typeof(Clan).GetField("_tier",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (field != null)
                    {
                        // ⭐ 原生埋点：`Clan._tier` 反射硬写（与 TitularGovernor / FiefAdministration 共用同一字段）
                        MeritModNativeCrashGuard.MarkNativeStep("VassalClanService 写 Clan._tier");
                        field.SetValue(clan, tier);
                        MeritDebug.Log(LogTag, "[附庸] 家族等级设为 " + tier + "（反射写 _tier）");
                    }
                    else MeritDebug.Log(LogTag, "[附庸] 找不到 _tier 字段 ⇒ 家族等级沿用默认（" + clan.Tier + "）");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 设家族等级失败: " + ex.Message); }

                // ⭐ 绑定村庄（**不改归属**）：这就是"观感上是分封"的落点
                try { clan.SetInitialHomeSettlement(village); }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] SetInitialHomeSettlement 失败: " + ex.Message); }

                // 英雄转入新家族 + 设族长（顺序照原生：先转人，再设领袖）
                founder.Clan = clan;
                clan.SetLeader(founder);
                try { clan.IsNoble = true; } catch { }

                try { CampaignEventDispatcher.Instance.OnClanCreated(clan, true); }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 广播 OnClanCreated 失败: " + ex.Message); }

                // ⭐ 像原版同伴分封一样，在新建家族时生成 2 名同族 NPC（受 MCM 开关控制）
                int familyNpcCount = SpawnFamilyForNewVassalClan(founder, clan, village);

                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 家族已建立：{0}（{1}）｜文化 {2}｜王国 {3}｜家族首页 {4}｜家人 NPC {5} 名｜**未调用 ApplyByGift：村庄归属未变**",
                    clanName, clanId,
                    clan.Culture != null ? clan.Culture.StringId : "null",
                    clan.Kingdom != null ? clan.Kingdom.StringId : "null",
                    village.StringId, familyNpcCount));
                return clan;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.CreateVassalClan异常", ex);
                return null;
            }
        }

        /// <summary>
        /// **给"没有封地的附庸"重新安排一处骑士领**（ B4）。
        ///
        /// 维护者对"收回封地"的定调是**调动**（家族、身份、行为逻辑全不变，只是没地了 ⇒ 改由玩家付维系费）
        /// ⇒ 既然调走了，就必须**能再调回去**，否则收回就是单向操作、家族再无发展（维护者原话）。
        ///
        /// 【与 `TryEnfeoff` 的分工】
        /// · `TryEnfeoff` = **第一次受封**：换身份 + 建家族 + 立骑士领（三件事）；
        /// · 本方法 = **只立骑士领**：家族、身份、纳贡比例、家族等级**一律照旧**，并让纳贡恢复、维系费停付。
        ///
        /// ⚠️ 与受封**共用同一套判据，一处都不另写**（同一概念两处判据 = 口径分裂）：
        /// · 村庄能不能用 ⇒ `CanEnfeoffVillage`（唯一出口，含"归属玩家家族/已有骑士领/已是荣军院"）；
        /// · 他名下有没有地 ⇒ `VassalClanManager.IsLandless`（唯一出口）；
        /// · 费用 ⇒ `TotalCost`（**与受封同价** —— 不同价就能"收回再安排"套利）。
        /// ⚠️ 失败一律**退款**（绝不留下"钱扣了、地没给"）。
        /// </summary>
        public static bool TryGrantEstate(Hero founder, Settlement village, out string detail)
        {
            detail = "";
            bool paid = false;
            try
            {
                if (founder == null) { detail = "找不到这位附庸。"; return false; }
                if (village == null) { detail = "没有选择村庄。"; return false; }

                VassalClanRecord rec = VassalClanManager.FindByFounder(founder.StringId);
                if (rec == null || !rec.IsActive) { detail = "他不是你的附庸。"; return false; }

                // 兜底①：已经有地就不必再安排（防"绕过对话直接调用"）
                // ⭐ 一户一地：村庄与城/堡互斥；有城/堡时不能再加村，换地走迁移
                if (!VassalClanManager.IsLandless(rec))
                {
                    bool hasVillage = VassalClanManager.FindEstateByClan(rec.ClanId) != null;
                    detail = hasVillage
                        ? string.Format("{0} 已经有骑士领了。", SafeName(founder))
                        : string.Format("{0} 名下已有城镇/城堡封地；一户一地，要换村庄请走迁移。", SafeName(founder));
                    MeritDebug.Log(LogTag, "[附庸] 重新安排封地被拦：" + SafeName(founder)
                        + (hasVillage ? " 名下已有骑士领" : " 名下已有城/堡封地（需迁移）"));
                    return false;
                }

                // 兜底②：村庄自身合不合规（唯一判据）
                string villageReason;
                if (!CanEnfeoffVillage(village, out villageReason))
                {
                    detail = villageReason;
                    MeritDebug.Log(LogTag, string.Format(
                        "[附庸] 重新安排封地被拦：村庄 {0}（{1}）—— {2}", village.Name, village.StringId, villageReason));
                    return false;
                }

                Hero player = Hero.MainHero;
                if (player == null) { detail = "找不到玩家角色。"; return false; }

                int day = (int)CampaignTime.Now.ToDays;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 开始重新安排封地：{0}（家族 {1}）⇒ 村庄 {2}（{3}）｜费用 {4}",
                    SafeName(founder), rec.ClanNameSnapshot, village.Name, village.StringId, TotalCost));

                // ① 扣钱（失败要退）
                GiveGoldAction.ApplyBetweenCharacters(player, null, TotalCost, true);
                paid = true;
                MeritDebug.Log(LogTag, string.Format("[附庸] 已扣费 {0}（余额 {1}）", TotalCost, player.Gold));

                // ② 立 1 级骑士领
                string baseName = string.IsNullOrEmpty(rec.ClanNameSnapshot) ? SafeName(founder) : rec.ClanNameSnapshot;
                var estate = new KnightEstateRecord
                {
                    VillageId = village.StringId,
                    VassalClanId = rec.ClanId,
                    DisplayName = baseName + "领",
                    Level = 1,
                    BuiltDay = day,
                    LastUpgradeDay = day
                };
                estate.EnsureDefaults();
                VassalClanManager.Estates.Add(estate);

                // ③ 记录回写：重新有地 ⇒ 纳贡恢复、维系费欠款清零
                rec.EstateVillageId = village.StringId;
                rec.MaintenanceArrearsDays = 0;

                // ④ 家族首页指回这处骑士领（收回时**没有清**它 ⇒ 这里重设一次，家族界面/原生界面才对得上）
                try
                {
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan != null) clan.SetInitialHomeSettlement(village);
                    else MeritDebug.Log(LogTag, "[附庸] 重新安排封地：家族对象已不在（记录照建）⇒ 跳过 SetInitialHomeSettlement");
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[附庸] 重新安排封地：SetInitialHomeSettlement 失败: " + ex.Message); }

                detail = string.Format("已给 {0} 安排新的骑士领「{1}」（纳贡恢复，维系费停付）",
                    string.IsNullOrEmpty(rec.ClanNameSnapshot) ? SafeName(founder) : rec.ClanNameSnapshot, estate.DisplayName);
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 骑士领已重新安排：{0}｜家族 {1}｜纳贡恢复、维系费停付（他仍在你的队伍体系内）",
                    estate.DisplayName, rec.ClanNameSnapshot));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanService.TryGrantEstate异常（已尝试退款）", ex);
                Refund(Hero.MainHero, paid);
                detail = "安排封地失败（详见运行日志）。";
                return false;
            }
        }

        /// <summary>
/// **收回封地 = 调动**（ 维护者定案，语义已纠正）。
///
/// ⚠️⚠️ 维护者原话：「这是**部队人员的调动**，没有实质性的降级发生。收回封地**不改变他现有的家族和行为逻辑**，
///   而是把**纳贡的金额变成玩家给出**以维系这个家族，**不掉好感**。」
/// ⇒ 所以本方法**只做一件事**：拆掉骑士领（`KnightEstateRecord`）。
///   ⛔ **不再作废家族**（`IsActive` 保持 true）、⛔ **不再扣关系**（原来那 −30 已删除）。
///
/// 收回之后：他仍是领主、仍是自己家族的领袖、对话照常、部队照旧；
/// 家族进入**无封地**状态 ⇒ 每日结算改为**玩家向他支付维系费**
/// （`VassalEstateDailyService.SettleMaintenanceForLandlessVassals`，按家族等级 100/200/300/500/800），
/// 并且附庸对话里会出现「**我想给你安排一处新的封地**」。
/// </summary>
/// ⚠️ `dismissGarrison`（ 深夜新增，维护者拍板"一起修"）：要不要顺手把旧村驻军**撤编** ——
///   默认 `true`（玩家点「收回封地」）；**骑士领搬迁**（`TryMoveEstate`）传 `false`（兵要留着搬到新村去）。
public static bool TryRevoke(VassalClanRecord rec, out string detail, bool dismissGarrison = true)
{
    detail = "";
    try
    {
        if (rec == null || !rec.IsActive) { detail = "这个家族已经不在册了。"; return false; }

        KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
        if (estate == null) { detail = "他现在没有封地。"; return false; }

        string estateName = estate.DisplayName;

        // ⭐⭐  深夜（维护者报"收回封地也不管驻军"）：**必须在 `Estates.Remove` 之前**处理驻军 ——
        //   `IsEstateGarrison` 靠 `FindEstateByVillage(mp.HomeSettlement)` 认亲，而 `HomeSettlement` 是**只读**的
        //   ⇒ Estate 一移除，那支部队就再也认不出来 ⇒ 变成停在旧村的「**失联孤儿部队**」
        //   （不扣军饷、任何面板都不显示它、却仍占着村子吃粮）。
        string garrisonNote = "";
        if (dismissGarrison)
        {
            try
            {
                Settlement gv = VassalClanManager.ResolveVillage(estate.VillageId);
                string gDetail;
                int gMen = VassalEstateGarrisonService.DismissGarrison(gv, out gDetail);
                if (gMen > 0) garrisonNote = string.Format("；其驻军 {0} 人已撤编", gMen);
                MeritDebug.Log(LogTag, string.Format("[附庸] 收回封地：驻军处理 ⇒ {0}", gDetail));
            }
            catch (Exception gex) { MeritModSubModule.LogError("附庸：收回封地时撤编驻军异常", gex); }
        }

        VassalClanManager.Estates.Remove(estate);
        rec.MaintenanceArrearsDays = 0;          // 刚变成无封地，欠款天数从 0 起算
        // ⚠️ 顺手把记录里的村庄字段也清掉：`ValidateAndHeal` 的自愈判据看的是 `EstateVillageId`，
        //    而"有没有地"的唯一判据看的是 `Estates` 集合 —— 两个真源不一致时后者说了算，
        //    单清 estate 会让自愈那侧一直以为"他还有地"。这里对齐，避免同一概念两处判据。
        rec.EstateVillageId = "";

        detail = string.Format("已收回 {0} 的封地「{1}」（他仍是你的附庸：家族、部队与对话照旧{2}）",
            rec.ClanNameSnapshot, estateName, garrisonNote);
        MeritDebug.Log(LogTag, string.Format(
            "[附庸] 骑士领已收回（调动）：{0}｜家族保留、关系不变；此后由你支付维系费", estateName));
        return true;
    }
    catch (Exception ex)
    {
        MeritModSubModule.LogError("VassalClanService.TryRevoke异常", ex);
        detail = "收回失败（详见运行日志）。";
        return false;
    }
}

/// <summary>
/// ⭐  深夜新增（维护者报「调整封地里只有收回、没有移动」）：**骑士领搬迁 = 拆旧 + 立新**。
///
/// 与"先收回、再重新安排"的区别 = **一次事务**（费用与"重新安排"**同价**，维护者拍板）：
/// ① **先只读**拿住旧驻军部队的引用（⚠️ 必须在拆之前 —— 拆完就认不出来了，`HomeSettlement` 只读）；
/// ② 拆旧：`TryRevoke(dismissGarrison: false)` ⇒ 骑士领记录移除，但那支部队**先留着**；
/// ③ 立新：`TryGrantEstate`（含扣费；失败时它自己会退款）；
/// ④ ⚠️ **立新失败 ⇒ 把旧骑士领原样放回**（同一个记录对象 Add 回去 + 恢复 `EstateVillageId`
///    + 把家族首页指回旧村）。此时驻军**一格没动** ⇒ 不需要回滚驻军 —— 这个顺序是**刻意选的**；
/// ⑤ 立新成功 ⇒ 把旧驻军的兵**整队倒进新村驻军**（`TransferTroops`），旧队随之撤编。
/// </summary>
public static bool TryMoveEstate(VassalClanRecord rec, Settlement newVillage, out string detail)
{
    detail = "";
    try
    {
        if (rec == null || !rec.IsActive) { detail = "这个家族已经不在册了。"; return false; }
        if (newVillage == null) { detail = "没有选择村庄。"; return false; }

        KnightEstateRecord old = VassalClanManager.FindEstateByClan(rec.ClanId);
        if (old == null)
        {
            detail = "他现在没有骑士领 —— 用「我想给你安排一处新的封地」即可。";
            MeritDebug.Log(LogTag, "[附庸] 搬迁被拦：他名下没有骑士领（应走「重新安排」那条路）");
            return false;
        }
        if (string.Equals(old.VillageId, newVillage.StringId, StringComparison.Ordinal))
        {
            detail = "他就住在那处村庄，不用挪。";
            MeritDebug.Log(LogTag, "[附庸] 搬迁被拦：新旧村庄是同一个");
            return false;
        }

        Hero founder = VassalClanManager.ResolveHero(rec.FounderHeroId);
        if (founder == null) { detail = "找不到这位附庸本人（档案里的始祖 id 失效）。"; return false; }

        Settlement oldVillage = VassalClanManager.ResolveVillage(old.VillageId);
        Clan clan = VassalClanManager.ResolveClan(rec.ClanId);

        // ① 只读：拆之前拿住旧驻军
        MobileParty oldGarrison = oldVillage != null ? VassalEstateGarrisonService.GetGarrison(oldVillage) : null;
        int oldGarrisonMen = 0;
        try
        {
            if (oldGarrison != null && oldGarrison.MemberRoster != null)
                oldGarrisonMen = oldGarrison.MemberRoster.TotalManCount;
        }
        catch { }

        MeritDebug.Log(LogTag, string.Format(
            "[附庸] 开始搬迁骑士领：{0}（家族 {1}）｜{2} ⇒ {3}｜费用 {4}｜旧驻军 {5} 人",
            old.DisplayName, rec.ClanNameSnapshot,
            oldVillage != null ? oldVillage.Name.ToString() : old.VillageId,
            newVillage.Name != null ? newVillage.Name.ToString() : newVillage.StringId,
            TotalCost, oldGarrisonMen));

        // ② 拆旧（驻军先留着）
        string revokeDetail;
        if (!TryRevoke(rec, out revokeDetail, false))
        {
            detail = "拆旧失败：" + revokeDetail;
            return false;
        }

        // ③ 立新
        string grantDetail;
        if (!TryGrantEstate(founder, newVillage, out grantDetail))
        {
            // ④ 回滚：旧骑士领原样放回（驻军没动过 ⇒ 不用管驻军）
            try
            {
                VassalClanManager.Estates.Add(old);
                rec.EstateVillageId = old.VillageId;
                if (clan != null && oldVillage != null) clan.SetInitialHomeSettlement(oldVillage);
                MeritDebug.Log(LogTag, string.Format("[附庸] 搬迁失败 ⇒ 旧骑士领已原样放回：{0}", old.DisplayName));
            }
            catch (Exception rex) { MeritModSubModule.LogError("附庸：搬迁失败后的回滚异常（旧骑士领可能没放回）", rex); }
            detail = "搬迁未完成（原地保留）：" + grantDetail;
            return false;
        }

        // ⑤ 搬兵 + 撤编旧队
        string transferDetail;
        try
        {
            int moved = VassalEstateGarrisonService.TransferTroops(newVillage, oldGarrison, out transferDetail);
            MeritDebug.Log(LogTag, string.Format("[附庸] 搬迁：驻军随迁 {0} 人｜{1}", moved, transferDetail));
        }
        catch (Exception tex)
        {
            MeritModSubModule.LogError("附庸：搬迁时转移驻军异常", tex);
            transferDetail = "驻军随迁异常（详见运行日志）";
        }

        string vassalName = string.IsNullOrEmpty(rec.ClanNameSnapshot) ? SafeName(founder) : rec.ClanNameSnapshot;
        detail = string.Format("已把 {0} 的骑士领从「{1}」迁到「{2}」（{3}）",
            vassalName,
            oldVillage != null ? oldVillage.Name.ToString() : old.VillageId,
            newVillage.Name != null ? newVillage.Name.ToString() : newVillage.StringId,
            transferDetail);
        MeritDebug.Log(LogTag, string.Format(
            "[附庸] 骑士领已搬迁：{0} ⇒ {1}｜家族 / 关系 / 身份全程不变｜{2}",
            old.DisplayName,
            newVillage.Name != null ? newVillage.Name.ToString() : newVillage.StringId, transferDetail));
        return true;
    }
    catch (Exception ex)
    {
        MeritModSubModule.LogError("VassalClanService.TryMoveEstate异常", ex);
        detail = "搬迁失败（详见运行日志）。";
        return false;
    }
}

private static void Refund(Hero player, bool paid)
        {
            if (!paid || player == null) return;
            try
            {
                GiveGoldAction.ApplyBetweenCharacters(null, player, TotalCost, true);
                MeritDebug.Log(LogTag, string.Format("[附庸] 已退款 {0}（余额 {1}）", TotalCost, player.Gold));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalClanService.Refund异常", ex); }
        }

        private static string SafeName(Hero h)
        {
            try
            {
                if (h == null) return "（空）";
                return h.Name != null ? h.Name.ToString() : h.StringId;
            }
            catch { return "（名字读取失败）"; }
        }

        private static string SafeSettlementName(Settlement s)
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
