using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从 AI 模型 —— 把侍从的决策接回原生决策链。
    ///
    /// 【为什么要有这个类】
    /// 项目原先用 Harmony Prefix 接管 MobilePartyAi.GetBehaviors（internal 方法）整个夺权，
    /// 于是绕开了原生 MobilePartyAIModel 这一「官方 AI 扩展点」，同时也丢掉了原生决策链里
    /// 一整套保命机制：
    ///   · 导航能力过滤（IsCurrentlyAtSea / HasNavalNavigationCapability）—— 不会去追够不着的海上目标
    ///   · 真实战力评估（Party.EstimatedStrength / GetCustomStrength(SeaBattle)）—— 而非数人头
    ///   · 侵略性性格（MobileParty.Aggressiveness）
    ///   · 绕路真实距离（DistanceHelper.FindClosestDistanceFromMobilePartyToMobileParty）
    ///   · 逃跑仲裁 / 跨介质处理 / 军团与围城上下文
    /// 实测证据（ 日志）：原生扫描半径是 joinR×3（海上×5），我们自建探针只有 joinR×1.5，
    /// 曾出现「我们判定弱敌=海寇、只看到 4 人，原生却在同一时刻看到战力 20 的海寇」的盲区。
    ///
    /// 【阶段一（已完成）】注册模型 + 探针日志，零行为变更。
    /// 【阶段二（本次）】
    ///   1. 覆写 GetPatrolRadius —— 把侍从领地半径喂给原生巡逻算法（只对侍从部队生效，其余 base 透传）。
    ///   2. 探针改为采样输出，避免每帧调用造成的日志洪水（实测曾达 2772 条/分钟）。
    ///   3. Patrol 模式在 SquireFollowPatches.GetBehaviors 中放行原生（见那边注释）。
    /// 领地圆集（多圆并集）仍由 SquirePartyBrain.IsInsideTerritory 负责「索敌与追击」，
    /// 本类只负责「巡逻游走范围」这一个半径口径。
    /// </summary>
    public class MeritMobilePartyAIModel : DefaultMobilePartyAIModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_AiCheckInterval;
        public override float AiCheckInterval
        {
            get
            {
                if (_fw_AiCheckInterval) return base.AiCheckInterval;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.AiCheckInterval;
                bool prev = _fw_AiCheckInterval;
                _fw_AiCheckInterval = true;
                try { return p.AiCheckInterval; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.AiCheckInterval 异常（回落原生）", ex);
                    return base.AiCheckInterval;
                }
                finally { _fw_AiCheckInterval = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FleeToNearbyPartyRadius;
        public override float FleeToNearbyPartyRadius
        {
            get
            {
                if (_fw_FleeToNearbyPartyRadius) return base.FleeToNearbyPartyRadius;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.FleeToNearbyPartyRadius;
                bool prev = _fw_FleeToNearbyPartyRadius;
                _fw_FleeToNearbyPartyRadius = true;
                try { return p.FleeToNearbyPartyRadius; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.FleeToNearbyPartyRadius 异常（回落原生）", ex);
                    return base.FleeToNearbyPartyRadius;
                }
                finally { _fw_FleeToNearbyPartyRadius = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FleeToNearbySettlementRadius;
        public override float FleeToNearbySettlementRadius
        {
            get
            {
                if (_fw_FleeToNearbySettlementRadius) return base.FleeToNearbySettlementRadius;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.FleeToNearbySettlementRadius;
                bool prev = _fw_FleeToNearbySettlementRadius;
                _fw_FleeToNearbySettlementRadius = true;
                try { return p.FleeToNearbySettlementRadius; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.FleeToNearbySettlementRadius 异常（回落原生）", ex);
                    return base.FleeToNearbySettlementRadius;
                }
                finally { _fw_FleeToNearbySettlementRadius = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_HideoutPatrolDistanceAsDays;
        public override float HideoutPatrolDistanceAsDays
        {
            get
            {
                if (_fw_HideoutPatrolDistanceAsDays) return base.HideoutPatrolDistanceAsDays;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.HideoutPatrolDistanceAsDays;
                bool prev = _fw_HideoutPatrolDistanceAsDays;
                _fw_HideoutPatrolDistanceAsDays = true;
                try { return p.HideoutPatrolDistanceAsDays; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.HideoutPatrolDistanceAsDays 异常（回落原生）", ex);
                    return base.HideoutPatrolDistanceAsDays;
                }
                finally { _fw_HideoutPatrolDistanceAsDays = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FortificationPatrolDistanceAsDays;
        public override float FortificationPatrolDistanceAsDays
        {
            get
            {
                if (_fw_FortificationPatrolDistanceAsDays) return base.FortificationPatrolDistanceAsDays;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.FortificationPatrolDistanceAsDays;
                bool prev = _fw_FortificationPatrolDistanceAsDays;
                _fw_FortificationPatrolDistanceAsDays = true;
                try { return p.FortificationPatrolDistanceAsDays; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.FortificationPatrolDistanceAsDays 异常（回落原生）", ex);
                    return base.FortificationPatrolDistanceAsDays;
                }
                finally { _fw_FortificationPatrolDistanceAsDays = prev; }
            }
        }
#if VERSION_1_4

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_FortificationPortPatrolDistanceAsDays;
        public override float FortificationPortPatrolDistanceAsDays
        {
            get
            {
                if (_fw_FortificationPortPatrolDistanceAsDays) return base.FortificationPortPatrolDistanceAsDays;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.FortificationPortPatrolDistanceAsDays;
                bool prev = _fw_FortificationPortPatrolDistanceAsDays;
                _fw_FortificationPortPatrolDistanceAsDays = true;
                try { return p.FortificationPortPatrolDistanceAsDays; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.FortificationPortPatrolDistanceAsDays 异常（回落原生）", ex);
                    return base.FortificationPortPatrolDistanceAsDays;
                }
                finally { _fw_FortificationPortPatrolDistanceAsDays = prev; }
            }
        }
#endif

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_VillagePatrolDistanceAsDays;
        public override float VillagePatrolDistanceAsDays
        {
            get
            {
                if (_fw_VillagePatrolDistanceAsDays) return base.VillagePatrolDistanceAsDays;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.VillagePatrolDistanceAsDays;
                bool prev = _fw_VillagePatrolDistanceAsDays;
                _fw_VillagePatrolDistanceAsDays = true;
                try { return p.VillagePatrolDistanceAsDays; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.VillagePatrolDistanceAsDays 异常（回落原生）", ex);
                    return base.VillagePatrolDistanceAsDays;
                }
                finally { _fw_VillagePatrolDistanceAsDays = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_SettlementDefendingNearbyPartyCheckRadius;
        public override float SettlementDefendingNearbyPartyCheckRadius
        {
            get
            {
                if (_fw_SettlementDefendingNearbyPartyCheckRadius) return base.SettlementDefendingNearbyPartyCheckRadius;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.SettlementDefendingNearbyPartyCheckRadius;
                bool prev = _fw_SettlementDefendingNearbyPartyCheckRadius;
                _fw_SettlementDefendingNearbyPartyCheckRadius = true;
                try { return p.SettlementDefendingNearbyPartyCheckRadius; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.SettlementDefendingNearbyPartyCheckRadius 异常（回落原生）", ex);
                    return base.SettlementDefendingNearbyPartyCheckRadius;
                }
                finally { _fw_SettlementDefendingNearbyPartyCheckRadius = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_SettlementDefendingWaitingPositionRadius;
        public override float SettlementDefendingWaitingPositionRadius
        {
            get
            {
                if (_fw_SettlementDefendingWaitingPositionRadius) return base.SettlementDefendingWaitingPositionRadius;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.SettlementDefendingWaitingPositionRadius;
                bool prev = _fw_SettlementDefendingWaitingPositionRadius;
                _fw_SettlementDefendingWaitingPositionRadius = true;
                try { return p.SettlementDefendingWaitingPositionRadius; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.SettlementDefendingWaitingPositionRadius 异常（回落原生）", ex);
                    return base.SettlementDefendingWaitingPositionRadius;
                }
                finally { _fw_SettlementDefendingWaitingPositionRadius = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_NeededFoodsInDaysThresholdForSiege;
        public override float NeededFoodsInDaysThresholdForSiege
        {
            get
            {
                if (_fw_NeededFoodsInDaysThresholdForSiege) return base.NeededFoodsInDaysThresholdForSiege;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.NeededFoodsInDaysThresholdForSiege;
                bool prev = _fw_NeededFoodsInDaysThresholdForSiege;
                _fw_NeededFoodsInDaysThresholdForSiege = true;
                try { return p.NeededFoodsInDaysThresholdForSiege; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.NeededFoodsInDaysThresholdForSiege 异常（回落原生）", ex);
                    return base.NeededFoodsInDaysThresholdForSiege;
                }
                finally { _fw_NeededFoodsInDaysThresholdForSiege = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_NeededFoodsInDaysThresholdForRaid;
        public override float NeededFoodsInDaysThresholdForRaid
        {
            get
            {
                if (_fw_NeededFoodsInDaysThresholdForRaid) return base.NeededFoodsInDaysThresholdForRaid;
                MobilePartyAIModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
                if (p == null) return base.NeededFoodsInDaysThresholdForRaid;
                bool prev = _fw_NeededFoodsInDaysThresholdForRaid;
                _fw_NeededFoodsInDaysThresholdForRaid = true;
                try { return p.NeededFoodsInDaysThresholdForRaid; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyAIModel.NeededFoodsInDaysThresholdForRaid 异常（回落原生）", ex);
                    return base.NeededFoodsInDaysThresholdForRaid;
                }
                finally { _fw_NeededFoodsInDaysThresholdForRaid = prev; }
            }
        }
#if VERSION_1_4

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_GetSettlementNearbyThreatAndAllyCheckRadius;
        public override float GetSettlementNearbyThreatAndAllyCheckRadius(Settlement settlement, bool isPort)
        {
            if (_fw_GetSettlementNearbyThreatAndAllyCheckRadius) return base.GetSettlementNearbyThreatAndAllyCheckRadius(settlement, isPort);
            MobilePartyAIModel p = null;
            try { p = BaseModel; if (p is MeritMobilePartyAIModel) p = null; } catch { }
            if (p == null) return base.GetSettlementNearbyThreatAndAllyCheckRadius(settlement, isPort);
            bool prev = _fw_GetSettlementNearbyThreatAndAllyCheckRadius;
            _fw_GetSettlementNearbyThreatAndAllyCheckRadius = true;
            try { return p.GetSettlementNearbyThreatAndAllyCheckRadius(settlement, isPort); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.GetSettlementNearbyThreatAndAllyCheckRadius 异常（回落原生）", ex);
                return base.GetSettlementNearbyThreatAndAllyCheckRadius(settlement, isPort);
            }
            finally { _fw_GetSettlementNearbyThreatAndAllyCheckRadius = prev; }
        }
#endif

        // ══════════════════ ⭐ 接链 ══════════════════
        // `CampaignGameStarter.AddModel<T>` 会把**上一个注册的模型**注入 `BaseModel`，
        // 而引擎 `GameModelsManager.GetGameModel<T>` 取的是**最后注册**的那个 ⇒
        // ⛔ 直接 `base.` 会把别人的模型**静默停用**（玩家已反馈过同一类问题）。
        // ⇒ 所有 override 一律走下面的 `Fwd*` 转发：**上家存在就问上家**，不存在才用 `base.`；
        //   带重入守卫（上家若反过来读当前模型 → 不再往上问，避免无限递归）与异常兜底。
        [ThreadStatic] private static int _chainDepth;

        private MobilePartyAIModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                MobilePartyAIModel b = BaseModel;
                if (b == null || b is MeritMobilePartyAIModel) return null;
                return b;
            }
            catch { return null; }
        }

        private bool FwdShouldConsiderAttacking(MobileParty party, MobileParty targetParty)
        {
            MobilePartyAIModel p = Prev();
            if (p == null) return base.ShouldConsiderAttacking(party, targetParty);
            _chainDepth++;
            try { return p.ShouldConsiderAttacking(party, targetParty); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.ShouldConsiderAttacking异常（回落原生）", ex);
                return base.ShouldConsiderAttacking(party, targetParty);
            }
            finally { _chainDepth--; }
        }

        private bool FwdShouldConsiderAvoiding(MobileParty party, MobileParty targetParty)
        {
            MobilePartyAIModel p = Prev();
            if (p == null) return base.ShouldConsiderAvoiding(party, targetParty);
            _chainDepth++;
            try { return p.ShouldConsiderAvoiding(party, targetParty); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.ShouldConsiderAvoiding异常（回落原生）", ex);
                return base.ShouldConsiderAvoiding(party, targetParty);
            }
            finally { _chainDepth--; }
        }

        private bool FwdShouldPartyCheckInitiativeBehavior(MobileParty mobileParty)
        {
            MobilePartyAIModel p = Prev();
            if (p == null) return base.ShouldPartyCheckInitiativeBehavior(mobileParty);
            _chainDepth++;
            try { return p.ShouldPartyCheckInitiativeBehavior(mobileParty); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.ShouldPartyCheckInitiativeBehavior异常（回落原生）", ex);
                return base.ShouldPartyCheckInitiativeBehavior(mobileParty);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetPatrolRadius(MobileParty mobileParty, CampaignVec2 patrolPoint)
        {
            MobilePartyAIModel p = Prev();
            if (p == null) return base.GetPatrolRadius(mobileParty, patrolPoint);
            _chainDepth++;
            try { return p.GetPatrolRadius(mobileParty, patrolPoint); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.GetPatrolRadius异常（回落原生）", ex);
                return base.GetPatrolRadius(mobileParty, patrolPoint);
            }
            finally { _chainDepth--; }
        }

        private void FwdGetBestInitiativeBehavior(MobileParty mobileParty,
            out AiBehavior bestInitiativeBehavior, out MobileParty bestInitiativeTargetParty,
            out float bestInitiativeBehaviorScore, out Vec2 averageEnemyVec)
        {
            bestInitiativeBehavior = AiBehavior.None;
            bestInitiativeTargetParty = null;
            bestInitiativeBehaviorScore = 0f;
            averageEnemyVec = Vec2.Zero;
            MobilePartyAIModel p = Prev();
            if (p == null)
            {
                base.GetBestInitiativeBehavior(mobileParty, out bestInitiativeBehavior,
                    out bestInitiativeTargetParty, out bestInitiativeBehaviorScore, out averageEnemyVec);
                return;
            }
            _chainDepth++;
            try
            {
                p.GetBestInitiativeBehavior(mobileParty, out bestInitiativeBehavior,
                    out bestInitiativeTargetParty, out bestInitiativeBehaviorScore, out averageEnemyVec);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyAIModel.GetBestInitiativeBehavior异常（回落原生）", ex);
                base.GetBestInitiativeBehavior(mobileParty, out bestInitiativeBehavior,
                    out bestInitiativeTargetParty, out bestInitiativeBehaviorScore, out averageEnemyVec);
            }
            finally { _chainDepth--; }
        }
        // ══════════════════════════════════════════════════════════
        /// <summary>探测计数：前若干次调用无条件打日志，用于确认模型注册通路（不依赖场上是否存在侍从部队）</summary>
        private static int _probeCount;

        /// <summary>单次探测上限：超过后仅对侍从部队打日志</summary>
        private const int ProbeAlwaysCount = 3;

        /// <summary>侍从探针采样间隔：原生 GetBestInitiativeBehavior 可能被每帧调用（实测约 10ms/次），
        /// 全量输出曾达 2772 条/分钟。此处每 N 次调用只输出 1 条，保留可读基线又不淹没日志。</summary>
        private const int ProbeSampleInterval = 120;

        private static int _probeTick;

        public MeritMobilePartyAIModel()
        {
            // 构造函数打一条，是最直接的「注册通路已生效」证据：
            // 只要这条日志出现，就说明 AddModel 成功替换了 Campaign.Current.Models.MobilePartyAIModel。
            MeritDebug.LogPermanent("原生AI模型", "MeritMobilePartyAIModel 已实例化，侍从AI已接入原生决策链");
        }

        /// <summary>
        /// 【阶段三】侍从是否明显弱于目标：按我方健康兵力 × RaidFleeStrengthRatio(1.5) 判定。
        /// 沿用项目原有的「数人头」口径，与自建避战阈值保持一致，不引入新口径。
        /// </summary>
        private static bool IsClearlyWeaker(MobileParty me, MobileParty target)
        {
            if (me == null || target == null) return false;
            if (me.Party == null || target.Party == null) return false;
            int my = me.Party.NumberOfHealthyMembers;
            int tp = target.Party.NumberOfHealthyMembers;
            if (my <= 0) return true;
            return tp > my * SquirePartyBrain.RaidFleeStrengthRatio;
        }

        /// <summary>该部队是否为侍从独立部队（异常时按非侍从处理，绝不影响原生默认行为）</summary>
        private static bool IsSquireSafe(MobileParty mp)
        {
            if (mp == null) return false;
            try { return SquirePartyBrain.IsSquireParty(mp); }
            catch { return false; }
        }

        // ───────── 【募兵避敌】 维护者需求：募兵路上别跟敌对部队打，专心招兵带回来 ─────────
        /// <summary>【募兵避敌】压倒性优势阈值：我方健康兵 ≥ 敌方 × 该倍率，才允许不绕路。
        /// 低于该倍率的一切敌情都绕开 —— 募兵队的目的是「把人带回来」。</summary>
        private const float RecruitOverwhelmRatio = 2.0f;

        /// <summary>该部队是否正处在「募兵（去招兵的路上）」模式（`SquirePartyMode.Recruit`）</summary>
        private static bool IsRecruiting(MobileParty mp)
        {
            try
            {
                if (mp == null || mp.LeaderHero == null) return false;
                if (SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.Recruit) return true;
                // 模式已切回、募兵任务还没交的空档也算募兵：退出 Recruit 由 RestoreFinishedModes
                // 按 RecruitPrevMode 切回，中间存在「任务在身、模式已经不是 Recruit」的帧。
                return SquireRecruitPartyService.HasActiveJob(mp.LeaderHero);
            }
            catch { return false; }
        }

        /// <summary>我方是否对目标构成压倒性优势（≥ `RecruitOverwhelmRatio` 倍健康兵）</summary>
        private static bool IsOverwhelminglyStronger(MobileParty me, MobileParty target)
        {
            try
            {
                if (me?.Party == null || target?.Party == null) return false;
                int my = me.Party.NumberOfHealthyMembers;
                int tp = target.Party.NumberOfHealthyMembers;
                return my >= Math.Max(1, tp) * RecruitOverwhelmRatio;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【阶段三】攻击意愿：明显弱于对手时不主动攻击（叠加在原生判定之上）。
        /// 原生实现还含士气 CanPartyAttackWithCurrentMorale、海陆介质、对玩家主力的特殊约束，
        /// 这里只做「我方明显更弱 → 否决进攻」的收窄，其余仍旧交给 base。
        /// ⚠️ 【募兵避敌】募兵中的侍从**一律不主动进攻**（它只该赶路招兵）。
        /// </summary>
        public override bool ShouldConsiderAttacking(MobileParty party, MobileParty targetParty)
        {
            // ⭐【侍从带队功能总开关】关闭时不再收窄原生的攻击意愿判定
            if (!MeritModSettings.SquireSystemOn) return FwdShouldConsiderAttacking(party, targetParty);
            try
            {
                if (IsRecruiting(party)) return false;
                if (IsSquireSafe(party) && IsClearlyWeaker(party, targetParty)) return false;
            }
            catch (Exception ex) { MeritModSubModule.LogError("ShouldConsiderAttacking异常", ex); }
            return FwdShouldConsiderAttacking(party, targetParty);
        }

        /// <summary>
        /// 【阶段三】避战意愿：明显弱于对手时主动躲避（叠加在原生判定之上）。
        /// 原生实现含围城封锁、海盗安全、驻军、侵略性 Aggressiveness 等判断，这里只补「明显更弱 → 躲」，
        /// 使侍从不会像实测中那样「5 人战力去打 20 战力目标」。
        /// ⚠️ 【募兵避敌】募兵中只要**不是压倒性优势**就绕开（比 1.5 倍口径更主动）。
        /// </summary>
        public override bool ShouldConsiderAvoiding(MobileParty party, MobileParty targetParty)
        {
            // ⭐【侍从带队功能总开关】关闭时不再追加避战判定
            if (!MeritModSettings.SquireSystemOn) return FwdShouldConsiderAvoiding(party, targetParty);
            try
            {
                if (IsRecruiting(party) && !IsOverwhelminglyStronger(party, targetParty)) return true;
                if (IsSquireSafe(party) && IsClearlyWeaker(party, targetParty)) return true;
            }
            catch (Exception ex) { MeritModSubModule.LogError("ShouldConsiderAvoiding异常", ex); }
            return FwdShouldConsiderAvoiding(party, targetParty);
        }

        /// <summary>
        /// 自主决策锁：仅锁「跟随中」的侍从（返回 false → 原生不重评 initiative，
        /// 保证编队目标点不被原生的回领地/巡逻等主动性行为覆盖）。
        /// 巡逻(Patrol)/空闲(Idle)/袭扰等侍从不受影响，原生避战与机动正常生效，增强存活率。
        ///
        /// 原生 GetBehaviors 正是用本方法决定要不要调用 GetBestInitiativeBehavior（MobilePartyAi.cs:483）。
        /// 原为 Harmony 补丁 SquireFollowInitiativeLockPatch，改用官方 Model 扩展点。
        /// </summary>
        public override bool ShouldPartyCheckInitiativeBehavior(MobileParty mobileParty)
        {
            bool result = FwdShouldPartyCheckInitiativeBehavior(mobileParty);
            try
            {
                // ⭐【侍从带队功能总开关】关闭时不锁自主决策（跟随中的侍从也照样重评主动性）
                if (result && MeritModSettings.SquireSystemOn
                    && mobileParty != null && SquireFollowBehavior.IsFollowingParty(mobileParty)) return false;
            }
            catch (Exception ex) { MeritModSubModule.LogError("ShouldPartyCheckInitiativeBehavior异常", ex); }
            return result;
        }

        /// <summary>
        /// 【阶段二核心】侍从巡逻半径 —— 原生 GetLandPatrolBehavior(L1395) 与
        /// GetNavalPatrolBehavior(L1345) 都读本方法决定「巡逻游走范围」。
        ///
        /// 原生默认实现 = 巡逻距离天数 × 当前速度（DefaultMobilePartyAIModel.cs:68）。
        /// 我们改为返回侍从领地半径（以主城锚点为中心、覆盖全部附属村的等效单圆半径），
        /// 这样原生会在整个领地范围内锁点游走，而锁点/朝向/威胁加权/海军安全区避让全部由原生完成。
        ///
        /// 只对「侍从部队 + 已设 TargetSettlement」生效，其余一律 base 透传，保证对全图其它部队零影响。
        /// </summary>
        public override float GetPatrolRadius(MobileParty mobileParty, CampaignVec2 patrolPoint)
        {
            // ⭐【侍从带队功能总开关】关闭时巡逻半径完全走原生
            if (!MeritModSettings.SquireSystemOn) return FwdGetPatrolRadius(mobileParty, patrolPoint);
            try
            {
                if (mobileParty == null) return FwdGetPatrolRadius(mobileParty, patrolPoint);
                if (mobileParty.TargetSettlement == null) return FwdGetPatrolRadius(mobileParty, patrolPoint);
                if (!SquirePartyBrain.IsSquireParty(mobileParty)) return FwdGetPatrolRadius(mobileParty, patrolPoint);

                float r = SquirePartyBrain.GetPatrolTerritoryRadius(mobileParty.TargetSettlement);
                return r > 0f ? r : FwdGetPatrolRadius(mobileParty, patrolPoint);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritMobilePartyAIModel.GetPatrolRadius异常", ex);
                return FwdGetPatrolRadius(mobileParty, patrolPoint);
            }
        }

        /// <summary>
        /// 原生主动性行为评分入口（DefaultMobilePartyAIModel.cs:105）。
        /// 本阶段仅透传 + 采样探针；不改写任何 out 参数。
        /// </summary>
        public override void GetBestInitiativeBehavior(
            MobileParty mobileParty,
            out AiBehavior bestInitiativeBehavior,
            out MobileParty bestInitiativeTargetParty,
            out float bestInitiativeBehaviorScore,
            out Vec2 averageEnemyVec)
        {
            FwdGetBestInitiativeBehavior(mobileParty, out bestInitiativeBehavior,
                out bestInitiativeTargetParty, out bestInitiativeBehaviorScore, out averageEnemyVec);

            // ⭐【侍从带队功能总开关】关闭时不接管主动性行为（原生的 out 参数已由 base 填好，直接返回）
            if (!MeritModSettings.SquireSystemOn) return;

 // 非侍从队直接返回（本段只接管侍从队）。Deep 实测本方法 30 万次/5 分钟、9.9 s，
            // 原逻辑对全部队伍跑 IsRecruiting / IsSquireSafe / GetSquireByHero。
            if (mobileParty == null || mobileParty.LeaderHero == null || !SquireManager.IsSquire(mobileParty.LeaderHero))
                return;

            // 【领地清剿】「有敌军→战斗，没敌军→原生巡逻」，并带「强锁定」兜底。
            // 规则（ 维护者定稿）：
            //   · 只打领地内的敌人；追出领地就暂时返回；
            //   · 同一支部队被「清剿未接管」打断累计 ≥3 次 → 强锁定：突破领地限制、由我们完全接管
            //     （不依赖原生评分），直到打败目标才停止；追不上（锁定满 0.5 游戏天）自动解除。
            try
            {
                // ⚠️⚠️ 【募兵避敌】募兵中**整体跳过**本段（领地清剿 + 强锁定追击）：
                //   · 强锁定那条分支原本**没有模式门控** —— 只要该侍从身上留了 `ChaseLockTargetId`
                //     （巡逻时"清剿未接管"累计 ≥3 次就会写），他在**募兵路上也会被强制 `EngageParty`**；
                //   · 而募兵时 `FindTerritoryWeakTarget` 恒返回 null（它只认 Patrol/Idle），
                //     于是每帧都走 `NoteChaseBreak` 给强锁定**攒次数** ⇒ 越跑越容易被锁死。
                if (!IsRecruiting(mobileParty)
                    && IsSquireSafe(mobileParty) && mobileParty.MapEvent == null && mobileParty.SiegeEvent == null)
                {
                    SquireInfo chaseInfo = SquireManager.GetSquireByHero(mobileParty.LeaderHero);

                    // ① 强锁定优先：完全由我们接管，不看原生评分、不受领地限制
                    MobileParty locked = SquirePartyBrain.GetChaseLockTarget(chaseInfo);
                    if (locked != null)
                    {
                        bestInitiativeBehavior = AiBehavior.EngageParty;
                        bestInitiativeTargetParty = locked;
                        bestInitiativeBehaviorScore = 2f;
                    }
                    else if ((bestInitiativeBehavior == AiBehavior.None || bestInitiativeBehaviorScore <= 1f)
                             && !MobileParty.IsFleeBehavior(bestInitiativeBehavior))
                    {
                        // ② 常规领地清剿（只打领地圆集内的弱敌，且同介质）
                        MobileParty weak = SquirePartyBrain.FindTerritoryWeakTarget(mobileParty);
                        if (weak != null && weak.Party != null && weak.IsCurrentlyAtSea == mobileParty.IsCurrentlyAtSea)
                        {
                            bestInitiativeBehavior = AiBehavior.EngageParty;
                            bestInitiativeTargetParty = weak;
                            bestInitiativeBehaviorScore = 2f;
                            SquirePartyBrain.NoteChaseProgress(chaseInfo, weak);   // 接管成功：同一目标保持计数
                        }
                        else
                        {
                            // ③ 清剿没接管（目标跑出领地 / 领地内已无弱敌）→ 记一次中断
                            SquirePartyBrain.NoteChaseBreak(chaseInfo);
                        }
                    }
                    else
                    {
                        // ④ 原生给出了高分决策、我们让位 → 同样算一次「清剿没接管」
                        SquirePartyBrain.NoteChaseBreak(chaseInfo);
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("领地清剿异常", ex); }

            // 热路径纪律：开关判定与部队过滤，一律放在任何字符串拼接之前。
            // MasterEnabled 背后是 MCM「基础功能/开发者选项 → 调试日志总开关」，默认关闭时这里直接返回，零拼接。
            if (!MeritDebug.MasterEnabled || mobileParty == null) return;

            bool isSquire;
            try { isSquire = SquirePartyBrain.IsSquireParty(mobileParty); }
            catch { return; } // 战役早期 SquireManager 可能尚未初始化，静默跳过探测

            if (!isSquire)
            {
                if (_probeCount >= ProbeAlwaysCount) return;
                _probeCount++;
            }
            else
            {
                // 侍从：采样输出，避免每帧调用造成日志洪水
                if ((++_probeTick % ProbeSampleInterval) != 0) return;
            }

            try
            {
                string self = mobileParty.LeaderHero != null
                    ? mobileParty.LeaderHero.Name.ToString()
                    : mobileParty.StringId;

                string target = bestInitiativeTargetParty == null
                    ? "无"
                    : (bestInitiativeTargetParty.LeaderHero != null
                        ? bestInitiativeTargetParty.LeaderHero.Name.ToString()
                        : bestInitiativeTargetParty.StringId);

                float myStrength = mobileParty.Party != null ? mobileParty.Party.EstimatedStrength : 0f;
                float enemyStrength = (bestInitiativeTargetParty != null && bestInitiativeTargetParty.Party != null)
                    ? bestInitiativeTargetParty.Party.EstimatedStrength
                    : 0f;

                MeritDebug.LogPermanent("原生AI模型", string.Format(
                    "{0}{1} 原生决策={2} 目标={3} 评分={4:F2} 我方战力={5:F0} 敌方战力={6:F0} 侵略性={7:F2} 在海上={8}",
                    self,
                    isSquire ? "(侍从)" : "",
                    bestInitiativeBehavior,
                    target,
                    bestInitiativeBehaviorScore,
                    myStrength,
                    enemyStrength,
                    mobileParty.Aggressiveness,
                    mobileParty.IsCurrentlyAtSea));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritMobilePartyAIModel探针异常", ex);
            }
        }
    }
}
