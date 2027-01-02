using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    // 本文件把原先 4 个 Harmony 补丁改为「替换原生 GameModel」这一官方扩展点：
    //   SquirePartyLimitPatch        → MeritClanTierModel
    //   SquireRankPartySizePatch     → MeritPartySizeLimitModel.GetPartyMemberSizeLimit
    //   SquireRankAssumedSizePatch   → MeritPartySizeLimitModel.GetAssumedPartySizeForLordParty
    //   SquireWagePatch(独立文件)     → MeritPartyWageModel
    //
    // 好处：绑定的是 ComponentInterfaces 里的抽象接口（跨版本稳定），不再拦 Default* 实现类的具体方法体。
    // ⚠️ 代价与对策：Model 是**独占式替换** —— 引擎 `GetGameModel<T>` 取**最后注册**的那个，
    //   所以**不接链就等于把别人的模型静默停用**。⇒ 本项目**所有** GameModel（本文件的 Volunteer / ClanTier /
    //   PartySizeLimit / PartyWage 与另外 4 个模型文件）一律走 `Prev()` + `Fwd*` 转发：上家存在就问上家、否则 `base.`，
    //   带 `[ThreadStatic]` 重入守卫与异常回落（判据 = 开局/读档 `[模型链]` 行）。
    // 另：`PartyBase.get_PartySizeLimit` 上的兜底补丁（`SquireRankSizeLimitGetterPatch`）保留，且已扩到我方全部部队。

    /// <summary>
    /// 家族带队名额：侍从独立带队部队也计入 clan.WarPartyComponents，会占用原生带队名额。
    /// 对玩家家族把上限 += 当前侍从带队部队数，做到「侍从部队不占正常同伴部队名额」。
    /// 原生签名见 DefaultClanTierModel.cs:117。
    /// </summary>
    /// <summary>
    /// 荣军院头人的**兵源与练兵**（原模块 C / E-2）——  维护者改口径后的三条：
    ///   ① 池子的兵 = **驻留头人自己兵种树的一级兵**（不再看院等级、不再看贵族标记，见 `GetBasicVolunteer`）；
    ///   ② 练兵速度 = 每个**贵族头人** +100%（1 / 2 / 3 个 ⇒ 2 / 3 / 4 倍，见 `GetDailyVolunteerProductionProbability`）；
    ///   ③ **解除原生 T4 上限**（见 `MaxVolunteerTier`）。
    ///
    /// 走官方扩展点 `VolunteerModel`（同文件其它 Model 的做法），不拦 `Default*` 的方法体 ——
    /// 绑定 ComponentInterfaces 的抽象接口，跨版本更稳。
    /// ⚠️ Model 是**独占式替换**：若其它 mod 也替换 `VolunteerModel`，后注册者生效。
    /// 原生签名见 DefaultVolunteerModel.cs:87。
    /// </summary>
    public class MeritVolunteerModel : DefaultVolunteerModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MaximumIndexGarrisonCanRecruitFromHero;
        public override int MaximumIndexGarrisonCanRecruitFromHero(Settlement settlement, Hero sellerHero)
        {
            if (_fw_MaximumIndexGarrisonCanRecruitFromHero) return base.MaximumIndexGarrisonCanRecruitFromHero(settlement, sellerHero);
            VolunteerModel p = null;
            try { p = BaseModel; if (p is MeritVolunteerModel) p = null; } catch { }
            if (p == null) return base.MaximumIndexGarrisonCanRecruitFromHero(settlement, sellerHero);
            bool prev = _fw_MaximumIndexGarrisonCanRecruitFromHero;
            _fw_MaximumIndexGarrisonCanRecruitFromHero = true;
            try { return p.MaximumIndexGarrisonCanRecruitFromHero(settlement, sellerHero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.MaximumIndexGarrisonCanRecruitFromHero 异常（回落原生）", ex);
                return base.MaximumIndexGarrisonCanRecruitFromHero(settlement, sellerHero);
            }
            finally { _fw_MaximumIndexGarrisonCanRecruitFromHero = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CanHaveRecruits;
        public override bool CanHaveRecruits(Hero hero)
        {
            if (_fw_CanHaveRecruits) return base.CanHaveRecruits(hero);
            VolunteerModel p = null;
            try { p = BaseModel; if (p is MeritVolunteerModel) p = null; } catch { }
            if (p == null) return base.CanHaveRecruits(hero);
            bool prev = _fw_CanHaveRecruits;
            _fw_CanHaveRecruits = true;
            try { return p.CanHaveRecruits(hero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.CanHaveRecruits 异常（回落原生）", ex);
                return base.CanHaveRecruits(hero);
            }
            finally { _fw_CanHaveRecruits = prev; }
        }

        // ═══ ⭐ 接链：引擎 `GetGameModel<T>` 取**最后注册**的模型，
        //     `AddModel<T>` 已把上一个模型注入 `BaseModel` ⇒ ⛔ 直接 `base.` 会把别人的模型静默停用。
        //     所有 override 一律走 `Fwd*`：上家存在就问上家，不存在才 `base.`；带重入守卫与异常兜底。
        [ThreadStatic] private static int _chainDepth;

        private VolunteerModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                VolunteerModel b = BaseModel;
                if (b == null || b is MeritVolunteerModel) return null;
                return b;
            }
            catch { return null; }
        }

        private float FwdGetDailyVolunteerProductionProbability(Hero hero, int index, Settlement settlement)
        {
            VolunteerModel p = Prev();
            if (p == null) return base.GetDailyVolunteerProductionProbability(hero, index, settlement);
            _chainDepth++;
            try { return p.GetDailyVolunteerProductionProbability(hero, index, settlement); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.GetDailyVolunteerProductionProbability异常（回落原生）", ex);
                return base.GetDailyVolunteerProductionProbability(hero, index, settlement);
            }
            finally { _chainDepth--; }
        }

        private int FwdMaximumIndexHeroCanRecruitFromHero(Hero buyerHero, Hero sellerHero, int useValueAsRelation)
        {
            VolunteerModel p = Prev();
            if (p == null) return base.MaximumIndexHeroCanRecruitFromHero(buyerHero, sellerHero, useValueAsRelation);
            _chainDepth++;
            try { return p.MaximumIndexHeroCanRecruitFromHero(buyerHero, sellerHero, useValueAsRelation); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.MaximumIndexHeroCanRecruitFromHero异常（回落原生）", ex);
                return base.MaximumIndexHeroCanRecruitFromHero(buyerHero, sellerHero, useValueAsRelation);
            }
            finally { _chainDepth--; }
        }

        private CharacterObject FwdGetBasicVolunteer(Hero sellerHero)
        {
            VolunteerModel p = Prev();
            if (p == null) return base.GetBasicVolunteer(sellerHero);
            _chainDepth++;
            try { return p.GetBasicVolunteer(sellerHero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.GetBasicVolunteer异常（回落原生）", ex);
                return base.GetBasicVolunteer(sellerHero);
            }
            finally { _chainDepth--; }
        }

        /// <summary>上家的「志愿兵最高档位」（0 = 没有上家）。用 0 表示"取不到"，调用方回落 `base.`。</summary>
        private int FwdMaxVolunteerTierOrZero()
        {
            VolunteerModel p = Prev();
            if (p == null) return 0;
            _chainDepth++;
            try { return p.MaxVolunteerTier; }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 VolunteerModel.MaxVolunteerTier异常（回落原生）", ex);
                return 0;
            }
            finally { _chainDepth--; }
        }

        public override float GetDailyVolunteerProductionProbability(Hero hero, int index, Settlement settlement)
        {
            float result = FwdGetDailyVolunteerProductionProbability(hero, index, settlement);
            try
            {
                if (settlement == null || settlement.Village == null) return result;

                int nobles = MeritHallManager.CountNobleHeadmen(settlement);
                //  维护者定：「每个（贵族）头人加一倍」⇒ 1 个 2×、2 个 3×、3 个 4×（原为每人 +10%）。
                // 这个概率就是原生每天"这一格有没有机会填 / 往上升"的判据（`RecruitmentCampaignBehavior.cs:231`）
                // ⇒ 也就是维护者说的"练兵速度"。**只算贵族头人**；数值证据看每日那行
                // `[荣军院] 兵源口径（院等级 N）：… 贵族 Y ⇒ 练兵×{1+Y}`（`MeritTroopTreeService.LogDailySourceSummary`）。
                if (nobles > 0) result *= 1f + 1f * nobles;
            }
            catch { }
            return result;
        }

        /// <summary>
        /// 【模块E-1】贵族头人提升**玩家从权贵处招募的档位上限**。
        /// 原生：`Min(6, 基础1 + 关系档位(0..7) + 定居点同阵营+1 + ...)`（见 `DefaultVolunteerModel.cs:24`）。
        /// 我方：seller 是荣军院的**贵族头人** ⇒ 再加「本村贵族头人数」档。
        /// ⚠️ 封顶必须保持 `Min(6, ...)` 与原生一致 —— `Hero.VolunteerTypes` 是 **`CharacterObject[6]`**
        ///   （`Hero.cs:1503`，索引 0..5），越界就是新的坑。
        /// </summary>
        public override int MaximumIndexHeroCanRecruitFromHero(Hero buyerHero, Hero sellerHero, int useValueAsRelation = -101)
        {
            int result = FwdMaximumIndexHeroCanRecruitFromHero(buyerHero, sellerHero, useValueAsRelation);
            try
            {
                string sid; int nobles, level;
                if (TryGetNobleHeadmanHall(sellerHero, out sid, out nobles, out level) && nobles > 0)
                {
                    int boosted = result + nobles;
                    if (boosted > 6) boosted = 6;
                    MeritDebug.Log("荣军院", string.Format("{0} 贵族头人 {1} 位 → 招募档位 {2} → {3}",
                        sid, nobles, result, boosted));
                    result = boosted;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritVolunteerModel.档位异常", ex); }
            return result;
        }

        /// <summary>
        /// <summary>
        /// 【兵种树兵源】 维护者改口径 —— **所有等级的荣军院、所有驻留头人（不再看贵族标记）**，
        /// 池子里的兵一律换成「**他本人兵种那条线的一级兵**」，再交给原生按 `UpgradeTargets` 逐级往上练。
        ///
        /// 维护者原话：「读取角色兵种树，然后放他的兵种树士兵，而不依赖是否为贵族头人」+
        ///           「刷新后按原生填为一级兵，然后像原生一样由头人增益作用下升级到更高级别」。
        /// ⚠️ 生效时机：`GetBasicVolunteer` 全项目只在 `RecruitmentCampaignBehavior.cs:228` 一处被调用
        ///   （**权贵志愿兵池填空槽**时）⇒ 老档里已经躺着的旧兵**不动**（维护者  定），
        ///   只有被招空 / 新刷出来的格子才走新口径。
        /// ⚠️ 取不到兵种树（雇佣兵 / 民兵这类没标一级兵的线）⇒ 回退原生，不崩、不猜。
        /// </summary>
        public override CharacterObject GetBasicVolunteer(Hero sellerHero)
        {
            try
            {
                if (IsOurStationedHeadman(sellerHero))
                {
                    CharacterObject entry = MeritTroopTreeService.ResolveHeadmanEntryTroop(sellerHero);
                    if (entry != null) return entry;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritVolunteerModel.兵种树兵源异常", ex); }
            return FwdGetBasicVolunteer(sellerHero);
        }

        /// <summary>
        /// 【解除 T4 上限】原生 `DefaultVolunteerModel.MaxVolunteerTier =&gt; 4`，全项目只被
        /// `RecruitmentCampaignBehavior.cs:241` 读（"池子里的兵还能不能继续往上升"）。
        /// 维护者  拍板**全局解除**（已知连带影响：全世界权贵的池子也会慢慢爬到 T5/T6）
        /// ⇒ 改成 6（= `CharacterStatsModel.MaxCharacterTier`）：T5 还能升到 T6，T6 自然停。
        /// </summary>
        public override int MaxVolunteerTier
        {
            get
            {
                // 原生是 4，我们要 6；上家（别的 mod）若解得更宽就取更高者，绝不把别人压回去。
                int upstream = FwdMaxVolunteerTierOrZero();
                int b = (upstream > 0) ? upstream : base.MaxVolunteerTier;
                return b > 6 ? b : 6;
            }
        }

        /// <summary>
        /// 该权贵是不是**荣军院的贵族头人**：是则返回他所在的荣军院记录，否则 null。
        /// ⚠️ 判定要便宜并**宽松早退** —— `GetDailyVolunteerProductionProbability` 每天对**所有权贵**调用，
        ///   所以先用 `CurrentSettlement?.Village != null` 挡掉绝大多数（城镇/城堡权贵、无据点英雄）。
        /// </summary>
        /// <summary>
        /// 这个英雄是不是「**我们荣军院的驻留头人**」—— **不判院等级、不判贵族标记**（维护者  定）。
        /// ⚠️ 用 `GetStationedHeadmen`（而不是裸 `IsHallHeadman`）才能一起排除：
        ///    · 「正在当值的侍女」（她不是头人，`GetStationedHeadmen` 已跳过）；
        ///    · 只是路过我们村的其它头人；
        ///    · 已晋升但没驻留的侍从（不在名单里）。
        /// </summary>
        private static bool IsOurStationedHeadman(Hero hero)
        {
            if (hero == null) return false;
            Settlement s = hero.CurrentSettlement;
            if (s == null || s.Village == null) return false;
            if (MeritHallManager.FindHall(s) == null) return false;

            List<SquireInfo> list = MeritHallManager.GetStationedHeadmen(s);
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                SquireInfo info = list[i];
                if (info != null && info.HeroStringId == hero.StringId) return true;
            }
            return false;
        }

        private static bool TryGetNobleHeadmanHall(Hero hero, out string settlementId, out int nobleCount, out int level)
        {
            settlementId = null; nobleCount = 0; level = 0;
            if (hero == null) return false;
            Settlement s = hero.CurrentSettlement;
            if (s == null || s.Village == null) return false;
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return false;

            // 只认"本人就在驻留名单里且挂了贵族名分"的 —— 路过的权贵不算
            var list = MeritHallManager.GetStationedHeadmen(s);
            for (int i = 0; i < list.Count; i++)
            {
                var info = list[i];
                if (info != null && info.IsNobleHeadman && info.HeroStringId == hero.StringId)
                {
                    settlementId = rec.SettlementId;
                    level = rec.Level;
                    nobleCount = MeritHallManager.CountNobleHeadmen(s);
                    return true;
                }
            }
            return false;
        }
    }

    public class MeritClanTierModel : DefaultClanTierModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MinClanTier;
        public override int MinClanTier
        {
            get
            {
                if (_fw_MinClanTier) return base.MinClanTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.MinClanTier;
                bool prev = _fw_MinClanTier;
                _fw_MinClanTier = true;
                try { return p.MinClanTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.MinClanTier 异常（回落原生）", ex);
                    return base.MinClanTier;
                }
                finally { _fw_MinClanTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MaxClanTier;
        public override int MaxClanTier
        {
            get
            {
                if (_fw_MaxClanTier) return base.MaxClanTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.MaxClanTier;
                bool prev = _fw_MaxClanTier;
                _fw_MaxClanTier = true;
                try { return p.MaxClanTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.MaxClanTier 异常（回落原生）", ex);
                    return base.MaxClanTier;
                }
                finally { _fw_MaxClanTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MercenaryEligibleTier;
        public override int MercenaryEligibleTier
        {
            get
            {
                if (_fw_MercenaryEligibleTier) return base.MercenaryEligibleTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.MercenaryEligibleTier;
                bool prev = _fw_MercenaryEligibleTier;
                _fw_MercenaryEligibleTier = true;
                try { return p.MercenaryEligibleTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.MercenaryEligibleTier 异常（回落原生）", ex);
                    return base.MercenaryEligibleTier;
                }
                finally { _fw_MercenaryEligibleTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_VassalEligibleTier;
        public override int VassalEligibleTier
        {
            get
            {
                if (_fw_VassalEligibleTier) return base.VassalEligibleTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.VassalEligibleTier;
                bool prev = _fw_VassalEligibleTier;
                _fw_VassalEligibleTier = true;
                try { return p.VassalEligibleTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.VassalEligibleTier 异常（回落原生）", ex);
                    return base.VassalEligibleTier;
                }
                finally { _fw_VassalEligibleTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_BannerEligibleTier;
        public override int BannerEligibleTier
        {
            get
            {
                if (_fw_BannerEligibleTier) return base.BannerEligibleTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.BannerEligibleTier;
                bool prev = _fw_BannerEligibleTier;
                _fw_BannerEligibleTier = true;
                try { return p.BannerEligibleTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.BannerEligibleTier 异常（回落原生）", ex);
                    return base.BannerEligibleTier;
                }
                finally { _fw_BannerEligibleTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_RebelClanStartingTier;
        public override int RebelClanStartingTier
        {
            get
            {
                if (_fw_RebelClanStartingTier) return base.RebelClanStartingTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.RebelClanStartingTier;
                bool prev = _fw_RebelClanStartingTier;
                _fw_RebelClanStartingTier = true;
                try { return p.RebelClanStartingTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.RebelClanStartingTier 异常（回落原生）", ex);
                    return base.RebelClanStartingTier;
                }
                finally { _fw_RebelClanStartingTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CompanionToLordClanStartingTier;
        public override int CompanionToLordClanStartingTier
        {
            get
            {
                if (_fw_CompanionToLordClanStartingTier) return base.CompanionToLordClanStartingTier;
                ClanTierModel p = null;
                try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
                if (p == null) return base.CompanionToLordClanStartingTier;
                bool prev = _fw_CompanionToLordClanStartingTier;
                _fw_CompanionToLordClanStartingTier = true;
                try { return p.CompanionToLordClanStartingTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanTierModel.CompanionToLordClanStartingTier 异常（回落原生）", ex);
                    return base.CompanionToLordClanStartingTier;
                }
                finally { _fw_CompanionToLordClanStartingTier = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateInitialRenown;
        public override int CalculateInitialRenown(Clan clan)
        {
            if (_fw_CalculateInitialRenown) return base.CalculateInitialRenown(clan);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.CalculateInitialRenown(clan);
            bool prev = _fw_CalculateInitialRenown;
            _fw_CalculateInitialRenown = true;
            try { return p.CalculateInitialRenown(clan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.CalculateInitialRenown 异常（回落原生）", ex);
                return base.CalculateInitialRenown(clan);
            }
            finally { _fw_CalculateInitialRenown = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateInitialInfluence;
        public override int CalculateInitialInfluence(Clan clan)
        {
            if (_fw_CalculateInitialInfluence) return base.CalculateInitialInfluence(clan);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.CalculateInitialInfluence(clan);
            bool prev = _fw_CalculateInitialInfluence;
            _fw_CalculateInitialInfluence = true;
            try { return p.CalculateInitialInfluence(clan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.CalculateInitialInfluence 异常（回落原生）", ex);
                return base.CalculateInitialInfluence(clan);
            }
            finally { _fw_CalculateInitialInfluence = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateTier;
        public override int CalculateTier(Clan clan)
        {
            if (_fw_CalculateTier) return base.CalculateTier(clan);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.CalculateTier(clan);
            bool prev = _fw_CalculateTier;
            _fw_CalculateTier = true;
            try { return p.CalculateTier(clan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.CalculateTier 异常（回落原生）", ex);
                return base.CalculateTier(clan);
            }
            finally { _fw_CalculateTier = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_HasUpcomingTier;
        public override (ExplainedNumber, bool) HasUpcomingTier(Clan clan, out TaleWorlds.Localization.TextObject extraExplanation, bool includeDescriptions = false)
        {
            if (_fw_HasUpcomingTier) return base.HasUpcomingTier(clan, out extraExplanation, includeDescriptions);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.HasUpcomingTier(clan, out extraExplanation, includeDescriptions);
            bool prev = _fw_HasUpcomingTier;
            _fw_HasUpcomingTier = true;
            try { return p.HasUpcomingTier(clan, out extraExplanation, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.HasUpcomingTier 异常（回落原生）", ex);
                return base.HasUpcomingTier(clan, out extraExplanation, includeDescriptions);
            }
            finally { _fw_HasUpcomingTier = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetRequiredRenownForTier;
        public override int GetRequiredRenownForTier(int tier)
        {
            if (_fw_GetRequiredRenownForTier) return base.GetRequiredRenownForTier(tier);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.GetRequiredRenownForTier(tier);
            bool prev = _fw_GetRequiredRenownForTier;
            _fw_GetRequiredRenownForTier = true;
            try { return p.GetRequiredRenownForTier(tier); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.GetRequiredRenownForTier 异常（回落原生）", ex);
                return base.GetRequiredRenownForTier(tier);
            }
            finally { _fw_GetRequiredRenownForTier = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetCompanionLimit;
        public override int GetCompanionLimit(Clan clan)
        {
            if (_fw_GetCompanionLimit) return base.GetCompanionLimit(clan);
            ClanTierModel p = null;
            try { p = BaseModel; if (p is MeritClanTierModel) p = null; } catch { }
            if (p == null) return base.GetCompanionLimit(clan);
            bool prev = _fw_GetCompanionLimit;
            _fw_GetCompanionLimit = true;
            try { return p.GetCompanionLimit(clan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.GetCompanionLimit 异常（回落原生）", ex);
                return base.GetCompanionLimit(clan);
            }
            finally { _fw_GetCompanionLimit = prev; }
        }

        // ⚠️ 名称与语义不匹配（历史命名）：本模型管的是**带队名额**，不是家族等级。
        [ThreadStatic] private static int _chainDepth;

        private ClanTierModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                ClanTierModel b = BaseModel;
                if (b == null || b is MeritClanTierModel) return null;
                return b;
            }
            catch { return null; }
        }

        private int FwdGetPartyLimitForTier(Clan clan, int clanTierToCheck)
        {
            ClanTierModel p = Prev();
            if (p == null) return base.GetPartyLimitForTier(clan, clanTierToCheck);
            _chainDepth++;
            try { return p.GetPartyLimitForTier(clan, clanTierToCheck); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanTierModel.GetPartyLimitForTier异常（回落原生）", ex);
                return base.GetPartyLimitForTier(clan, clanTierToCheck);
            }
            finally { _chainDepth--; }
        }

        public override int GetPartyLimitForTier(Clan clan, int clanTierToCheck)
        {
            int result = FwdGetPartyLimitForTier(clan, clanTierToCheck);
            try
            {
                if (clan == null || clan != Clan.PlayerClan || clan.WarPartyComponents == null) return result;
                int squireParties = 0;
                int recruitParties = 0;
                foreach (WarPartyComponent comp in clan.WarPartyComponents)
                {
                    Hero leader = comp?.MobileParty?.LeaderHero;
                    if (leader != null && SquireManager.IsSquire(leader)) squireParties++;

                    // 【专属募兵队】也是 `CustomPartyComponent`（= `WarPartyComponent`）⇒ 原生
                    // `Clan.WarPartyComponents.Count` 会把它算进去、顶掉一个名额
                    // （原生判定就写在 `CompanionRolesCampaignBehavior.cs:798`
                    //  与 `ClanPartiesVM.cs:491`：`WarPartyLimit > WarPartyComponents.Count`）。
                    // 所以这里一并补回，做到「建了募兵队不会少一个侍从队名额」，与侍从队的处理一致。
                    if (comp != null && comp.MobileParty != null
                        && SquireRecruitPartyService.HasRecruitPartyMark(comp.MobileParty))
                        recruitParties++;
                }
                result += squireParties + recruitParties;
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritClanTierModel异常", ex); }
            return result;
        }
    }

    /// <summary>
    /// 部队规模：侍从带队成员上限按位阶固定为 一级25/二级50/三级100（0级旧档战功不足1000时不覆盖）。
    /// 原生签名见 DefaultPartySizeLimitModel.cs:81 / :260。
    /// </summary>
    public class MeritPartySizeLimitModel : DefaultPartySizeLimitModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MinimumNumberOfVillagersAtVillagerParty;
        public override int MinimumNumberOfVillagersAtVillagerParty
        {
            get
            {
                if (_fw_MinimumNumberOfVillagersAtVillagerParty) return base.MinimumNumberOfVillagersAtVillagerParty;
                PartySizeLimitModel p = null;
                try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
                if (p == null) return base.MinimumNumberOfVillagersAtVillagerParty;
                bool prev = _fw_MinimumNumberOfVillagersAtVillagerParty;
                _fw_MinimumNumberOfVillagersAtVillagerParty = true;
                try { return p.MinimumNumberOfVillagersAtVillagerParty; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 PartySizeLimitModel.MinimumNumberOfVillagersAtVillagerParty 异常（回落原生）", ex);
                    return base.MinimumNumberOfVillagersAtVillagerParty;
                }
                finally { _fw_MinimumNumberOfVillagersAtVillagerParty = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetPartyPrisonerSizeLimit;
        public override ExplainedNumber GetPartyPrisonerSizeLimit(PartyBase party, bool includeDescriptions = false)
        {
            if (_fw_GetPartyPrisonerSizeLimit) return base.GetPartyPrisonerSizeLimit(party, includeDescriptions);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.GetPartyPrisonerSizeLimit(party, includeDescriptions);
            bool prev = _fw_GetPartyPrisonerSizeLimit;
            _fw_GetPartyPrisonerSizeLimit = true;
            try { return p.GetPartyPrisonerSizeLimit(party, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.GetPartyPrisonerSizeLimit 异常（回落原生）", ex);
                return base.GetPartyPrisonerSizeLimit(party, includeDescriptions);
            }
            finally { _fw_GetPartyPrisonerSizeLimit = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateGarrisonPartySizeLimit;
        public override ExplainedNumber CalculateGarrisonPartySizeLimit(Settlement settlement, bool includeDescriptions = false)
        {
            if (_fw_CalculateGarrisonPartySizeLimit) return base.CalculateGarrisonPartySizeLimit(settlement, includeDescriptions);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.CalculateGarrisonPartySizeLimit(settlement, includeDescriptions);
            bool prev = _fw_CalculateGarrisonPartySizeLimit;
            _fw_CalculateGarrisonPartySizeLimit = true;
            try { return p.CalculateGarrisonPartySizeLimit(settlement, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.CalculateGarrisonPartySizeLimit 异常（回落原生）", ex);
                return base.CalculateGarrisonPartySizeLimit(settlement, includeDescriptions);
            }
            finally { _fw_CalculateGarrisonPartySizeLimit = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetNextClanTierPartySizeEffectChangeForHero;
        public override int GetNextClanTierPartySizeEffectChangeForHero(Hero hero)
        {
            if (_fw_GetNextClanTierPartySizeEffectChangeForHero) return base.GetNextClanTierPartySizeEffectChangeForHero(hero);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.GetNextClanTierPartySizeEffectChangeForHero(hero);
            bool prev = _fw_GetNextClanTierPartySizeEffectChangeForHero;
            _fw_GetNextClanTierPartySizeEffectChangeForHero = true;
            try { return p.GetNextClanTierPartySizeEffectChangeForHero(hero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.GetNextClanTierPartySizeEffectChangeForHero 异常（回落原生）", ex);
                return base.GetNextClanTierPartySizeEffectChangeForHero(hero);
            }
            finally { _fw_GetNextClanTierPartySizeEffectChangeForHero = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetClanTierPartySizeEffectForHero;
        public override int GetClanTierPartySizeEffectForHero(Hero hero)
        {
            if (_fw_GetClanTierPartySizeEffectForHero) return base.GetClanTierPartySizeEffectForHero(hero);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.GetClanTierPartySizeEffectForHero(hero);
            bool prev = _fw_GetClanTierPartySizeEffectForHero;
            _fw_GetClanTierPartySizeEffectForHero = true;
            try { return p.GetClanTierPartySizeEffectForHero(hero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.GetClanTierPartySizeEffectForHero 异常（回落原生）", ex);
                return base.GetClanTierPartySizeEffectForHero(hero);
            }
            finally { _fw_GetClanTierPartySizeEffectForHero = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetIdealVillagerPartySize;
        public override int GetIdealVillagerPartySize(Village village)
        {
            if (_fw_GetIdealVillagerPartySize) return base.GetIdealVillagerPartySize(village);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.GetIdealVillagerPartySize(village);
            bool prev = _fw_GetIdealVillagerPartySize;
            _fw_GetIdealVillagerPartySize = true;
            try { return p.GetIdealVillagerPartySize(village); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.GetIdealVillagerPartySize 异常（回落原生）", ex);
                return base.GetIdealVillagerPartySize(village);
            }
            finally { _fw_GetIdealVillagerPartySize = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FindAppropriateInitialRosterForMobileParty;
        public override TroopRoster FindAppropriateInitialRosterForMobileParty(MobileParty party, PartyTemplateObject partyTemplate)
        {
            if (_fw_FindAppropriateInitialRosterForMobileParty) return base.FindAppropriateInitialRosterForMobileParty(party, partyTemplate);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.FindAppropriateInitialRosterForMobileParty(party, partyTemplate);
            bool prev = _fw_FindAppropriateInitialRosterForMobileParty;
            _fw_FindAppropriateInitialRosterForMobileParty = true;
            try { return p.FindAppropriateInitialRosterForMobileParty(party, partyTemplate); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.FindAppropriateInitialRosterForMobileParty 异常（回落原生）", ex);
                return base.FindAppropriateInitialRosterForMobileParty(party, partyTemplate);
            }
            finally { _fw_FindAppropriateInitialRosterForMobileParty = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FindAppropriateInitialShipsForMobileParty;
        public override List<Ship> FindAppropriateInitialShipsForMobileParty(MobileParty party, PartyTemplateObject partyTemplate)
        {
            if (_fw_FindAppropriateInitialShipsForMobileParty) return base.FindAppropriateInitialShipsForMobileParty(party, partyTemplate);
            PartySizeLimitModel p = null;
            try { p = BaseModel; if (p is MeritPartySizeLimitModel) p = null; } catch { }
            if (p == null) return base.FindAppropriateInitialShipsForMobileParty(party, partyTemplate);
            bool prev = _fw_FindAppropriateInitialShipsForMobileParty;
            _fw_FindAppropriateInitialShipsForMobileParty = true;
            try { return p.FindAppropriateInitialShipsForMobileParty(party, partyTemplate); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel.FindAppropriateInitialShipsForMobileParty 异常（回落原生）", ex);
                return base.FindAppropriateInitialShipsForMobileParty(party, partyTemplate);
            }
            finally { _fw_FindAppropriateInitialShipsForMobileParty = prev; }
        }

        // ⛔ 防「上家模型反过来再读当前模型」造成的无限递归：真踩上就退化成原生值，绝不栈溢出。
        [ThreadStatic] private static bool _chainBusy;

        /// <summary>
        /// ⭐ **接在上一个注册的模型下面** —— `MBGameModel&lt;PartySizeLimitModel&gt;.BaseModel`，
        /// 由 `CampaignGameStarter.AddModel&lt;T&gt;` 自动注入（= 我们之前注册的那个模型）。
        ///
        /// 【为什么必须有这一层】引擎取模型走 `GameModelsManager.GetGameModel&lt;T&gt;`，实现是
        ///   **从列表末尾往前找第一个** ⇒ **最后注册的那个才是 `Campaign.Current.Models.PartySizeLimitModel`**。
        ///   我们原来是个 `DefaultPartySizeLimitModel` 子类，`base.` 一律打在香草实现上、**从不读 `BaseModel`**
        ///   ⇒ 只要我们在别的「部队上限」mod 之后加载，**它的模型就再也不会被调用**，
        ///   它改的上限全部静默消失（玩家报的「我们的上限修改影响了其他 mod」就是这一条）。
        ///   现在改成装饰器链：**先问上家要值**，只对**我方部队**（`MeritPartyRegistry.Classify`）覆盖上限。
        /// 返回 null = 没有上家（我们是链头）/ 上家就是自己（双加载）⇒ 调用方回落 `base.`。
        /// </summary>
        private PartySizeLimitModel Chained()
        {
            try
            {
                PartySizeLimitModel b = BaseModel;
                if (b == null || b is MeritPartySizeLimitModel) return null;
                return b;
            }
            catch { return null; }
        }

        // 1.5 起原生签名多一个 isCurrentlyAtSea（PartySizeLimitModel.GetPartyMemberSizeLimit）
        // ⇒ 条件编译隔离；1.3 / 1.4 的分支保持原样。
#if VERSION_1_5
        private ExplainedNumber ChainMemberLimit(PartyBase party, bool isCurrentlyAtSea, bool includeDescriptions)
        {
            PartySizeLimitModel b = _chainBusy ? null : Chained();
            if (b == null) return base.GetPartyMemberSizeLimit(party, isCurrentlyAtSea, includeDescriptions);
            _chainBusy = true;
            try { return b.GetPartyMemberSizeLimit(party, isCurrentlyAtSea, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel 取值异常（本部队回落原生上限）", ex);
                return base.GetPartyMemberSizeLimit(party, isCurrentlyAtSea, includeDescriptions);
            }
            finally { _chainBusy = false; }
        }
#else
        private ExplainedNumber ChainMemberLimit(PartyBase party, bool includeDescriptions)
        {
            PartySizeLimitModel b = _chainBusy ? null : Chained();
            if (b == null) return base.GetPartyMemberSizeLimit(party, includeDescriptions);
            _chainBusy = true;
            try { return b.GetPartyMemberSizeLimit(party, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartySizeLimitModel 取值异常（本部队回落原生上限）", ex);
                return base.GetPartyMemberSizeLimit(party, includeDescriptions);
            }
            finally { _chainBusy = false; }
        }
#endif

        private int ChainAssumedSize(Hero leaderHero, IFaction partyMapFaction, Clan actualClan)
        {
            PartySizeLimitModel b = _chainBusy ? null : Chained();
            if (b == null) return base.GetAssumedPartySizeForLordParty(leaderHero, partyMapFaction, actualClan);
            _chainBusy = true;
            try { return b.GetAssumedPartySizeForLordParty(leaderHero, partyMapFaction, actualClan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 GetAssumedPartySizeForLordParty 异常（回落原生）", ex);
                return base.GetAssumedPartySizeForLordParty(leaderHero, partyMapFaction, actualClan);
            }
            finally { _chainBusy = false; }
        }

        /// <summary>
        /// ⭐ **唯一一张「我方部队种类 → 人数上限」表**（0 = 不是我们的 / 取不到 ⇒ 调用方回落原生）。
        /// 两个消费者共用它，⛔ 别各写一份：
        ///   ① 本模型 `GetPartyMemberSizeLimit`（正常路径）；
        ///   ② `SquireRankSizeLimitGetterPatch`（`PartyBase.get_PartySizeLimit` 兜底）——
        ///      别的 mod 的模型抢到「最后注册」位置时，我方上限也不会丢。
        /// ⚠️ 判定顺序由 `MeritPartyRegistry.Classify` 一处维护（唯一分类出口），这里只做 switch。
        /// </summary>
        public static int GetMeritPartyCap(MobileParty mp)
        {
            if (mp == null) return 0;
            try
            {
                switch (MeritPartyRegistry.Classify(mp))
                {
                    case MeritPartyKind.Escort: return MeritHallEscortService.GetEscortPartySizeLimit(mp);
                    case MeritPartyKind.HallGarrison: return MeritHallGarrisonService.GetGarrisonPartySizeLimit(mp);
                    case MeritPartyKind.EstateGarrison: return VassalEstateGarrisonService.GetGarrisonPartySizeLimit(mp);
                    case MeritPartyKind.VillageGarrison: return VillageGarrisonService.GetPlainGarrisonPartySizeLimit(mp);
                    // ⚠️ 募兵队没有队长，必须在下面的侍从分支**之前**返回，否则掉到原生 20 上限、永远招不满。
                    case MeritPartyKind.RecruitParty: return SquireRecruitPartyService.GetRecruitPartySizeLimit(mp);
                    case MeritPartyKind.Convoy: return MeritConvoyService.GetConvoyPartySizeLimit(mp);
                    case MeritPartyKind.Delivery: return MeritTroopDeliveryService.GetDeliveryPartySizeLimit(mp);
                    default: return 0;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("GetMeritPartyCap异常", ex); }
            return 0;
        }

#if VERSION_1_5
        public override ExplainedNumber GetPartyMemberSizeLimit(PartyBase party, bool isCurrentlyAtSea, bool includeDescriptions = false)
        {
            return ApplyMeritMemberLimit(party, ChainMemberLimit(party, isCurrentlyAtSea, includeDescriptions));
        }
#else
        public override ExplainedNumber GetPartyMemberSizeLimit(PartyBase party, bool includeDescriptions = false)
        {
            return ApplyMeritMemberLimit(party, ChainMemberLimit(party, includeDescriptions));
        }
#endif

        /// <summary>先拿链上家 / 原生的值，再按我方部队种类覆盖；没命中就原样返回。</summary>
        private ExplainedNumber ApplyMeritMemberLimit(PartyBase party, ExplainedNumber result)
        {
            try
            {
                if (party == null || !party.IsMobile) return result;

                // 模块H：荣军院驻军用的是 CustomPartyComponent（普通部队，不是 garrison），
                // 原生普通部队上限只有基础 20 上下，根本装不下驻军
                // ⇒ 命中荣军院驻军时直接返回荣军院等级对应的规格。
                // ⚠️ ：同村庄还有一支同型的「巡逻队」，其判定条件与驻军重合，
                //    两个服务内部已用双标记互相排除，这里先问巡逻队（它是驻军上限的一半）。
                // ⭐【唯一识别出口】先问 `MeritPartyRegistry.Classify` 这支部队**是什么**，再按类型给上限。
                //
                //   ⚠️ 以前这里是一串「每个服务都问一遍、返回 0 表示不是我」的 if 链：
                //      · 加一类部队就要再插一段，且**插错位置**就会让某支部队拿到别人的上限；
                //      · 「顺序」本身就是隐性契约（注释里写了三次"顺序要紧"），没人能验证它。
                //   ⇒ 现在顺序由注册表一处维护（`Classify` 的判定顺序 = 唯一真源）。
                //
                //   ⚠️ 每支仍要判 `> 0` 再返回：**"分类成功但取不到上限"必须继续往下走**（落到原生），
                //      ⛔ 不能直接 `return 0` —— 那会让这类队伍变成上限 0、一个兵都加不进去。
                // ⭐ 唯一「种类 → 上限」表（`GetMeritPartyCap`）：GameModel 与 `PartyBase.get_PartySizeLimit`
                //   兜底补丁**共用同一张表**，⛔ 别各写一份（两处各写一份 = 本批正在治的病）。
                //   ⚠️ 每支仍要判 `> 0` 再返回：「分类成功但取不到上限」必须**继续往下走**（落到原生），
                //      ⛔ 不能直接 `return 0` —— 那会让这类队伍变成上限 0、一个兵都加不进去。
                int own = GetMeritPartyCap(party.MobileParty);
                if (own > 0) return new ExplainedNumber(own);

                Hero leader = party.MobileParty?.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return result;
                int cap = SquireRank.GetLeaderCap(leader);
                // 【募兵任务的临时上限】任务在跑时放宽到「下令那一刻的队伍人数 + 本次需求」，
                // 让侍从队装得下要招的人（他招的兵现在直接进自己的队，不再另建募兵队）。
                // ⚠️ 上限**完全由任务行推导**：任务行一消失（交付完 / 中止 / 超时 / 读档丢失）这里立刻归零
                //    ⇒ 维护者要的「交付完立即撤掉」天然成立，不需要任何额外的回收状态或读档自愈。
                int grant = SquireRecruitPartyService.GetCapGrant(leader);
                if (grant > cap) cap = grant;
                if (cap > 0) return new ExplainedNumber(cap);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPartySizeLimitModel异常", ex); }
            return result;
        }

        public override int GetAssumedPartySizeForLordParty(Hero leaderHero, IFaction partyMapFaction, Clan actualClan)
        {
            int result = ChainAssumedSize(leaderHero, partyMapFaction, actualClan);
            try
            {
                if (leaderHero == null || !SquireManager.IsSquire(leaderHero)) return result;
                int cap = SquireRank.GetLeaderCap(leaderHero);
                if (cap > 0) return cap;
            }
            catch (Exception ex) { MeritModSubModule.LogError("GetAssumedPartySizeForLordParty异常", ex); }
            return result;
        }
    }

    /// <summary>
    /// 侍从军饷：原生 DefaultPartyWageModel.GetTotalWage 对「玩家主力 + 属于玩家家族 + Occupation.Lord」
    /// 的英雄故意不计工资（家族领主走封地税收，不领军饷）；而侍从晋升后正是 PlayerClan + Occupation.Lord
    /// （为了能独立带队、不占同伴上限），因此位于玩家主力时会被原生豁免、不扣军饷。
    ///
    /// 注意原生英雄的 CharacterObject.TroopWage 也不能直接用 —— DefaultCharacterStatsModel.GetTier 对英雄
    /// 恒返回 0，走 0 档只值 1 第纳尔（占位）。原生在算英雄战力时用「等效档位 = 等级/4 + 1」
    /// （见 CharacterObject.GetPowerImp），这里复用同一等效档位再查原生档位工资表。
    /// 仅对【玩家主力】中的侍从补薪；侍从自己带队时 IsMainParty=false，原生家族军费本就正常计薪，不重复补。
    /// 可在 MCM「侍从带队功能 - 向侍从发放日薪」一键开关（「侍从带队功能」总开关关掉时一律不发）。
    /// 原生签名见 DefaultPartyWageModel.cs:43。
    /// </summary>
    public class MeritPartyWageModel : DefaultPartyWageModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MaxWagePaymentLimit;
        public override int MaxWagePaymentLimit
        {
            get
            {
                if (_fw_MaxWagePaymentLimit) return base.MaxWagePaymentLimit;
                PartyWageModel p = null;
                try { p = BaseModel; if (p is MeritPartyWageModel) p = null; } catch { }
                if (p == null) return base.MaxWagePaymentLimit;
                bool prev = _fw_MaxWagePaymentLimit;
                _fw_MaxWagePaymentLimit = true;
                try { return p.MaxWagePaymentLimit; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 PartyWageModel.MaxWagePaymentLimit 异常（回落原生）", ex);
                    return base.MaxWagePaymentLimit;
                }
                finally { _fw_MaxWagePaymentLimit = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetCharacterWage;
        public override int GetCharacterWage(CharacterObject character)
        {
            if (_fw_GetCharacterWage) return base.GetCharacterWage(character);
            PartyWageModel p = null;
            try { p = BaseModel; if (p is MeritPartyWageModel) p = null; } catch { }
            if (p == null) return base.GetCharacterWage(character);
            bool prev = _fw_GetCharacterWage;
            _fw_GetCharacterWage = true;
            try { return p.GetCharacterWage(character); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartyWageModel.GetCharacterWage 异常（回落原生）", ex);
                return base.GetCharacterWage(character);
            }
            finally { _fw_GetCharacterWage = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetTroopRecruitmentCost;
        public override ExplainedNumber GetTroopRecruitmentCost(CharacterObject troop, Hero buyerHero, bool withoutItemCost = false)
        {
            if (_fw_GetTroopRecruitmentCost) return base.GetTroopRecruitmentCost(troop, buyerHero, withoutItemCost);
            PartyWageModel p = null;
            try { p = BaseModel; if (p is MeritPartyWageModel) p = null; } catch { }
            if (p == null) return base.GetTroopRecruitmentCost(troop, buyerHero, withoutItemCost);
            bool prev = _fw_GetTroopRecruitmentCost;
            _fw_GetTroopRecruitmentCost = true;
            try { return p.GetTroopRecruitmentCost(troop, buyerHero, withoutItemCost); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartyWageModel.GetTroopRecruitmentCost 异常（回落原生）", ex);
                return base.GetTroopRecruitmentCost(troop, buyerHero, withoutItemCost);
            }
            finally { _fw_GetTroopRecruitmentCost = prev; }
        }

        // ⭐ 接链：先问上家（可能是别的军饷 mod），再在上面加我们自己那份。
        [ThreadStatic] private static int _chainDepth;

        private PartyWageModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                PartyWageModel b = BaseModel;
                if (b == null || b is MeritPartyWageModel) return null;
                return b;
            }
            catch { return null; }
        }

        private ExplainedNumber FwdGetTotalWage(MobileParty mobileParty, TroopRoster troopRoster, bool includeDescriptions)
        {
            PartyWageModel p = Prev();
            if (p == null) return base.GetTotalWage(mobileParty, troopRoster, includeDescriptions);
            _chainDepth++;
            try { return p.GetTotalWage(mobileParty, troopRoster, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 PartyWageModel.GetTotalWage异常（回落原生）", ex);
                try { return base.GetTotalWage(mobileParty, troopRoster, includeDescriptions); }
                catch (Exception ex2)
                {
                    MeritModSubModule.LogError("回落原生 PartyWageModel.GetTotalWage仍异常（按 0 兜底）", ex2);
                    return new ExplainedNumber(0f, includeDescriptions);
                }
            }
            finally { _chainDepth--; }
        }

        // 原生 DefaultPartyWageModel.GetCharacterWage 的档位工资表（下标=等效档位）
        private static readonly int[] TierWageTable = { 1, 2, 3, 5, 8, 12, 17 };
        private const int HighTierWage = 23;

        public override ExplainedNumber GetTotalWage(MobileParty mobileParty, TroopRoster troopRoster, bool includeDescriptions = false)
        {
            ExplainedNumber result = FwdGetTotalWage(mobileParty, troopRoster, includeDescriptions);
            try
            {
                // MCM 总开关
                // MCM 总开关（⭐【侍从带队功能总开关】关闭时整系统都不发军饷，这里一并生效）
                if (!MeritModSettings.SquireSystemOn) return result;
                if (MeritModSettings.Instance != null && !MeritModSettings.Instance.SquireWageEnabled) return result;
                if (mobileParty == null || troopRoster == null) return result;
                // 只补玩家主力被原生豁免的那部分；其它部队原生已正常计算
                if (!mobileParty.IsMainParty) return result;

                for (int i = 0; i < troopRoster.Count; i++)
                {
                    TroopRosterElement element = troopRoster.GetElementCopyAtIndex(i);
                    CharacterObject character = element.Character;
                    if (character == null || !character.IsHero || character.HeroObject == null) continue;
                    if (!SquireManager.IsSquire(character.HeroObject)) continue;

                    int wage = HeroWageByLevel(character.Level);
                    if (wage > 0) result.Add(wage);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPartyWageModel异常", ex); }
            return result;
        }

        /// <summary>按英雄等级计算日薪：等效档位 = 等级/4 + 1（与原生英雄战力等效档位一致），再查原生工资档表</summary>
        private static int HeroWageByLevel(int level)
        {
            int tier = level / 4 + 1;
            if (tier < 0) tier = 0;
            return tier < TierWageTable.Length ? TierWageTable[tier] : HighTierWage;
        }
    }

    /// <summary>
    /// ⭐【模型链探针】每次开局 / 读档打一行，回答一个具体问题：**每个被我们接管的 GameModel，现在谁在生效**。
    ///
    /// 【读法】引擎 `GameModelsManager.GetGameModel&lt;T&gt;` 是**从列表末尾往前找第一个** ⇒ 下标最后一个才是生效者。
    ///   · 显示 `名字=MeritXxx`（没带「共N个」）⇒ 只有我们，本机没有别的同类 mod；
    ///   · 显示 `名字=XxxModel(共2个)` ⇒ **本机有别人也插了这个模型**：
    ///       生效者是我们 ⇒ 我们**已接链**（先问上家再算），对方的算法照旧被调用；
    ///       生效者是别人 ⇒ 我们的 GameModel 不被调用，我方功能只能靠 Harmony 兜底（目前只有队伍上限有兜底）。
    /// ⚠️ 只在会话第一行打（`_reported` 去重）；⛔ 别放到每帧或每支部队的路径上。
    /// </summary>
    public static class MeritModelChainProbe
    {
        private static bool _reported;

        public static void ReportModelChains(string when)
        {
            if (_reported) return;
            try
            {
                if (Campaign.Current == null) return;
                GameModels models = Campaign.Current.Models;
                if (models == null) return;
                _reported = true;

                var sb = new System.Text.StringBuilder();
                Add(models, typeof(PartySizeLimitModel), "队伍上限", sb);
                Add(models, typeof(MobilePartyAIModel), "部队AI", sb);
                Add(models, typeof(ClanTierModel), "带队名额", sb);
                Add(models, typeof(PartyWageModel), "军饷", sb);
                Add(models, typeof(VolunteerModel), "志愿兵", sb);
                Add(models, typeof(MobilePartyFoodConsumptionModel), "粮草", sb);
                Add(models, typeof(ClanFinanceModel), "家族财务", sb);
                Add(models, typeof(SettlementLoyaltyModel), "忠诚度", sb);
                Add(models, typeof(TaleWorlds.CampaignSystem.ComponentInterfaces.SettlementProsperityModel), "村庄繁荣度", sb);
                Add(models, typeof(TaleWorlds.CampaignSystem.ComponentInterfaces.MilitaryPowerModel), "战力", sb);
                Add(models, typeof(TaleWorlds.CampaignSystem.ComponentInterfaces.CombatSimulationModel), "坐镇模拟", sb);

                MeritDebug.LogPermanent("模型链", string.Format(
                    "生效={0}｜(共N个)=本机还有别人插了同一个模型｜触发={1}", sb.ToString(), when));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritModelChainProbe异常", ex); }
        }

        /// <summary>某模型类型：链上有几个、最后一个（= 生效的）叫什么。没有则什么都不写。</summary>
        private static void Add(GameModels models, Type t, string name, System.Text.StringBuilder sb)
        {
            int count = 0;
            string last = null;
            foreach (var gm in models.GetGameModels())
            {
                if (!t.IsInstanceOfType(gm)) continue;
                count++;
                last = gm.GetType().Name;
            }
            if (count == 0) return;
            sb.Append(name).Append("=").Append(last);
            if (count > 1) sb.Append("(共").Append(count).Append("个)");
            sb.Append("｜");
        }
    }
}
