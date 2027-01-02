using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 城市 / 城堡忠诚度模型接管：在原生算出的「忠诚度每日变化量」上，
    /// 追加一行**荣军院贡献**。
    ///
    /// 【为什么走模型接管，而不是 Harmony 或自建 UI】
    ///   反编译实证：
    ///     · `DefaultSettlementLoyaltyModel.CalculateLoyaltyChange(Town, bool)`（:92）是个 override 的虚方法，
    ///       原生把它返回的 `ExplainedNumber` 直接拿去结算每日忠诚度；
    ///     · 管理城镇 / 管理城堡 / 管理村庄（点村庄进的界面）**共用同一个 `TownManagementVM`**
    ///       （`GameMenuEventHandler` 的 town / town_keep / castle / village 四处都调 `OpenTownManagement()`），
    ///       它读的就是 `SettlementLoyaltyModel.CalculateLoyaltyChange(town)`；
    ///     · 忠诚度提示框走 `CampaignUIHelper.GetTownLoyaltyTooltip(town)` →
    ///       `town.LoyaltyChangeExplanation`（内部 `includeDescriptions: true`）⇒ **明细按行自动展开**。
    ///   ⇒ 只要 `Add(bonus, 新 TextObject)`，面板与提示框里就**自动多出一行**，
    ///     不需要写任何 Gauntlet 面板、也没有任何 Harmony 补丁。
    ///
    /// ⚠️ **绝不在本方法里产生副作用**（它被 UI 每帧反复调用）：纯计算 + 读缓存。
    /// ⚠️ 家族封地面板（`ClanFinanceTownItemVM`）原生**没有忠诚度字段**，维护者已确认不做。
    /// ⚠️ 修正值来自 `MeritHallLoyaltyService`（每日缓存 + 增删改即时失效），保证不会每帧遍历全部部队。
    /// </summary>
    public class MeritSettlementLoyaltyModel : DefaultSettlementLoyaltyModel
    {
#if !VERSION_1_5
        // P0 批次：旧版(1.3/1.4)基类仍有此文化总督项 → 纯转发 BaseModel（独立重入守卫）
        [ThreadStatic] private static bool _fw_GovernorDifferentCultureLoyaltyEffect;
        public override float GovernorDifferentCultureLoyaltyEffect
        {
            get
            {
                if (_fw_GovernorDifferentCultureLoyaltyEffect) return base.GovernorDifferentCultureLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.GovernorDifferentCultureLoyaltyEffect;
                bool prev = _fw_GovernorDifferentCultureLoyaltyEffect;
                _fw_GovernorDifferentCultureLoyaltyEffect = true;
                try { return p.GovernorDifferentCultureLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.GovernorDifferentCultureLoyaltyEffect 异常（回落原生）", ex);
                    return base.GovernorDifferentCultureLoyaltyEffect;
                }
                finally { _fw_GovernorDifferentCultureLoyaltyEffect = prev; }
            }
        }
#endif

#if !VERSION_1_5
        // P0 批次：旧版(1.3/1.4)基类仍有此文化总督项 → 纯转发 BaseModel（独立重入守卫）
        [ThreadStatic] private static bool _fw_GovernorSameCultureLoyaltyEffect;
        public override float GovernorSameCultureLoyaltyEffect
        {
            get
            {
                if (_fw_GovernorSameCultureLoyaltyEffect) return base.GovernorSameCultureLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.GovernorSameCultureLoyaltyEffect;
                bool prev = _fw_GovernorSameCultureLoyaltyEffect;
                _fw_GovernorSameCultureLoyaltyEffect = true;
                try { return p.GovernorSameCultureLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.GovernorSameCultureLoyaltyEffect 异常（回落原生）", ex);
                    return base.GovernorSameCultureLoyaltyEffect;
                }
                finally { _fw_GovernorSameCultureLoyaltyEffect = prev; }
            }
        }
#endif

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_HighLoyaltyProsperityEffect;
        public override float HighLoyaltyProsperityEffect
        {
            get
            {
                if (_fw_HighLoyaltyProsperityEffect) return base.HighLoyaltyProsperityEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.HighLoyaltyProsperityEffect;
                bool prev = _fw_HighLoyaltyProsperityEffect;
                _fw_HighLoyaltyProsperityEffect = true;
                try { return p.HighLoyaltyProsperityEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.HighLoyaltyProsperityEffect 异常（回落原生）", ex);
                    return base.HighLoyaltyProsperityEffect;
                }
                finally { _fw_HighLoyaltyProsperityEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_LowLoyaltyProsperityEffect;
        public override int LowLoyaltyProsperityEffect
        {
            get
            {
                if (_fw_LowLoyaltyProsperityEffect) return base.LowLoyaltyProsperityEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.LowLoyaltyProsperityEffect;
                bool prev = _fw_LowLoyaltyProsperityEffect;
                _fw_LowLoyaltyProsperityEffect = true;
                try { return p.LowLoyaltyProsperityEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.LowLoyaltyProsperityEffect 异常（回落原生）", ex);
                    return base.LowLoyaltyProsperityEffect;
                }
                finally { _fw_LowLoyaltyProsperityEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForTaxBoost;
        public override int ThresholdForTaxBoost
        {
            get
            {
                if (_fw_ThresholdForTaxBoost) return base.ThresholdForTaxBoost;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForTaxBoost;
                bool prev = _fw_ThresholdForTaxBoost;
                _fw_ThresholdForTaxBoost = true;
                try { return p.ThresholdForTaxBoost; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForTaxBoost 异常（回落原生）", ex);
                    return base.ThresholdForTaxBoost;
                }
                finally { _fw_ThresholdForTaxBoost = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForTaxCorruption;
        public override int ThresholdForTaxCorruption
        {
            get
            {
                if (_fw_ThresholdForTaxCorruption) return base.ThresholdForTaxCorruption;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForTaxCorruption;
                bool prev = _fw_ThresholdForTaxCorruption;
                _fw_ThresholdForTaxCorruption = true;
                try { return p.ThresholdForTaxCorruption; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForTaxCorruption 异常（回落原生）", ex);
                    return base.ThresholdForTaxCorruption;
                }
                finally { _fw_ThresholdForTaxCorruption = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForHigherTaxCorruption;
        public override int ThresholdForHigherTaxCorruption
        {
            get
            {
                if (_fw_ThresholdForHigherTaxCorruption) return base.ThresholdForHigherTaxCorruption;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForHigherTaxCorruption;
                bool prev = _fw_ThresholdForHigherTaxCorruption;
                _fw_ThresholdForHigherTaxCorruption = true;
                try { return p.ThresholdForHigherTaxCorruption; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForHigherTaxCorruption 异常（回落原生）", ex);
                    return base.ThresholdForHigherTaxCorruption;
                }
                finally { _fw_ThresholdForHigherTaxCorruption = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForProsperityBoost;
        public override int ThresholdForProsperityBoost
        {
            get
            {
                if (_fw_ThresholdForProsperityBoost) return base.ThresholdForProsperityBoost;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForProsperityBoost;
                bool prev = _fw_ThresholdForProsperityBoost;
                _fw_ThresholdForProsperityBoost = true;
                try { return p.ThresholdForProsperityBoost; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForProsperityBoost 异常（回落原生）", ex);
                    return base.ThresholdForProsperityBoost;
                }
                finally { _fw_ThresholdForProsperityBoost = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForProsperityPenalty;
        public override int ThresholdForProsperityPenalty
        {
            get
            {
                if (_fw_ThresholdForProsperityPenalty) return base.ThresholdForProsperityPenalty;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForProsperityPenalty;
                bool prev = _fw_ThresholdForProsperityPenalty;
                _fw_ThresholdForProsperityPenalty = true;
                try { return p.ThresholdForProsperityPenalty; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForProsperityPenalty 异常（回落原生）", ex);
                    return base.ThresholdForProsperityPenalty;
                }
                finally { _fw_ThresholdForProsperityPenalty = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_AdditionalStarvationPenaltyStartDay;
        public override int AdditionalStarvationPenaltyStartDay
        {
            get
            {
                if (_fw_AdditionalStarvationPenaltyStartDay) return base.AdditionalStarvationPenaltyStartDay;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.AdditionalStarvationPenaltyStartDay;
                bool prev = _fw_AdditionalStarvationPenaltyStartDay;
                _fw_AdditionalStarvationPenaltyStartDay = true;
                try { return p.AdditionalStarvationPenaltyStartDay; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.AdditionalStarvationPenaltyStartDay 异常（回落原生）", ex);
                    return base.AdditionalStarvationPenaltyStartDay;
                }
                finally { _fw_AdditionalStarvationPenaltyStartDay = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_AdditionalStarvationLoyaltyEffect;
        public override int AdditionalStarvationLoyaltyEffect
        {
            get
            {
                if (_fw_AdditionalStarvationLoyaltyEffect) return base.AdditionalStarvationLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.AdditionalStarvationLoyaltyEffect;
                bool prev = _fw_AdditionalStarvationLoyaltyEffect;
                _fw_AdditionalStarvationLoyaltyEffect = true;
                try { return p.AdditionalStarvationLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.AdditionalStarvationLoyaltyEffect 异常（回落原生）", ex);
                    return base.AdditionalStarvationLoyaltyEffect;
                }
                finally { _fw_AdditionalStarvationLoyaltyEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_RebellionStartLoyaltyThreshold;
        public override int RebellionStartLoyaltyThreshold
        {
            get
            {
                if (_fw_RebellionStartLoyaltyThreshold) return base.RebellionStartLoyaltyThreshold;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.RebellionStartLoyaltyThreshold;
                bool prev = _fw_RebellionStartLoyaltyThreshold;
                _fw_RebellionStartLoyaltyThreshold = true;
                try { return p.RebellionStartLoyaltyThreshold; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.RebellionStartLoyaltyThreshold 异常（回落原生）", ex);
                    return base.RebellionStartLoyaltyThreshold;
                }
                finally { _fw_RebellionStartLoyaltyThreshold = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_RebelliousStateStartLoyaltyThreshold;
        public override int RebelliousStateStartLoyaltyThreshold
        {
            get
            {
                if (_fw_RebelliousStateStartLoyaltyThreshold) return base.RebelliousStateStartLoyaltyThreshold;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.RebelliousStateStartLoyaltyThreshold;
                bool prev = _fw_RebelliousStateStartLoyaltyThreshold;
                _fw_RebelliousStateStartLoyaltyThreshold = true;
                try { return p.RebelliousStateStartLoyaltyThreshold; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.RebelliousStateStartLoyaltyThreshold 异常（回落原生）", ex);
                    return base.RebelliousStateStartLoyaltyThreshold;
                }
                finally { _fw_RebelliousStateStartLoyaltyThreshold = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_LoyaltyBoostAfterRebellionStartValue;
        public override int LoyaltyBoostAfterRebellionStartValue
        {
            get
            {
                if (_fw_LoyaltyBoostAfterRebellionStartValue) return base.LoyaltyBoostAfterRebellionStartValue;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.LoyaltyBoostAfterRebellionStartValue;
                bool prev = _fw_LoyaltyBoostAfterRebellionStartValue;
                _fw_LoyaltyBoostAfterRebellionStartValue = true;
                try { return p.LoyaltyBoostAfterRebellionStartValue; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.LoyaltyBoostAfterRebellionStartValue 异常（回落原生）", ex);
                    return base.LoyaltyBoostAfterRebellionStartValue;
                }
                finally { _fw_LoyaltyBoostAfterRebellionStartValue = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MilitiaBoostPercentage;
        public override int MilitiaBoostPercentage
        {
            get
            {
                if (_fw_MilitiaBoostPercentage) return base.MilitiaBoostPercentage;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.MilitiaBoostPercentage;
                bool prev = _fw_MilitiaBoostPercentage;
                _fw_MilitiaBoostPercentage = true;
                try { return p.MilitiaBoostPercentage; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.MilitiaBoostPercentage 异常（回落原生）", ex);
                    return base.MilitiaBoostPercentage;
                }
                finally { _fw_MilitiaBoostPercentage = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_ThresholdForNotableRelationBonus;
        public override float ThresholdForNotableRelationBonus
        {
            get
            {
                if (_fw_ThresholdForNotableRelationBonus) return base.ThresholdForNotableRelationBonus;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.ThresholdForNotableRelationBonus;
                bool prev = _fw_ThresholdForNotableRelationBonus;
                _fw_ThresholdForNotableRelationBonus = true;
                try { return p.ThresholdForNotableRelationBonus; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.ThresholdForNotableRelationBonus 异常（回落原生）", ex);
                    return base.ThresholdForNotableRelationBonus;
                }
                finally { _fw_ThresholdForNotableRelationBonus = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_DailyNotableRelationBonus;
        public override int DailyNotableRelationBonus
        {
            get
            {
                if (_fw_DailyNotableRelationBonus) return base.DailyNotableRelationBonus;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.DailyNotableRelationBonus;
                bool prev = _fw_DailyNotableRelationBonus;
                _fw_DailyNotableRelationBonus = true;
                try { return p.DailyNotableRelationBonus; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.DailyNotableRelationBonus 异常（回落原生）", ex);
                    return base.DailyNotableRelationBonus;
                }
                finally { _fw_DailyNotableRelationBonus = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_SettlementLoyaltyChangeDueToSecurityThreshold;
        public override int SettlementLoyaltyChangeDueToSecurityThreshold
        {
            get
            {
                if (_fw_SettlementLoyaltyChangeDueToSecurityThreshold) return base.SettlementLoyaltyChangeDueToSecurityThreshold;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.SettlementLoyaltyChangeDueToSecurityThreshold;
                bool prev = _fw_SettlementLoyaltyChangeDueToSecurityThreshold;
                _fw_SettlementLoyaltyChangeDueToSecurityThreshold = true;
                try { return p.SettlementLoyaltyChangeDueToSecurityThreshold; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.SettlementLoyaltyChangeDueToSecurityThreshold 异常（回落原生）", ex);
                    return base.SettlementLoyaltyChangeDueToSecurityThreshold;
                }
                finally { _fw_SettlementLoyaltyChangeDueToSecurityThreshold = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_MaximumLoyaltyInSettlement;
        public override int MaximumLoyaltyInSettlement
        {
            get
            {
                if (_fw_MaximumLoyaltyInSettlement) return base.MaximumLoyaltyInSettlement;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.MaximumLoyaltyInSettlement;
                bool prev = _fw_MaximumLoyaltyInSettlement;
                _fw_MaximumLoyaltyInSettlement = true;
                try { return p.MaximumLoyaltyInSettlement; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.MaximumLoyaltyInSettlement 异常（回落原生）", ex);
                    return base.MaximumLoyaltyInSettlement;
                }
                finally { _fw_MaximumLoyaltyInSettlement = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_LoyaltyDriftMedium;
        public override int LoyaltyDriftMedium
        {
            get
            {
                if (_fw_LoyaltyDriftMedium) return base.LoyaltyDriftMedium;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.LoyaltyDriftMedium;
                bool prev = _fw_LoyaltyDriftMedium;
                _fw_LoyaltyDriftMedium = true;
                try { return p.LoyaltyDriftMedium; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.LoyaltyDriftMedium 异常（回落原生）", ex);
                    return base.LoyaltyDriftMedium;
                }
                finally { _fw_LoyaltyDriftMedium = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_HighSecurityLoyaltyEffect;
        public override float HighSecurityLoyaltyEffect
        {
            get
            {
                if (_fw_HighSecurityLoyaltyEffect) return base.HighSecurityLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.HighSecurityLoyaltyEffect;
                bool prev = _fw_HighSecurityLoyaltyEffect;
                _fw_HighSecurityLoyaltyEffect = true;
                try { return p.HighSecurityLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.HighSecurityLoyaltyEffect 异常（回落原生）", ex);
                    return base.HighSecurityLoyaltyEffect;
                }
                finally { _fw_HighSecurityLoyaltyEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_LowSecurityLoyaltyEffect;
        public override float LowSecurityLoyaltyEffect
        {
            get
            {
                if (_fw_LowSecurityLoyaltyEffect) return base.LowSecurityLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.LowSecurityLoyaltyEffect;
                bool prev = _fw_LowSecurityLoyaltyEffect;
                _fw_LowSecurityLoyaltyEffect = true;
                try { return p.LowSecurityLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.LowSecurityLoyaltyEffect 异常（回落原生）", ex);
                    return base.LowSecurityLoyaltyEffect;
                }
                finally { _fw_LowSecurityLoyaltyEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_SettlementOwnerDifferentCultureLoyaltyEffect;
        public override float SettlementOwnerDifferentCultureLoyaltyEffect
        {
            get
            {
                if (_fw_SettlementOwnerDifferentCultureLoyaltyEffect) return base.SettlementOwnerDifferentCultureLoyaltyEffect;
                SettlementLoyaltyModel p = null;
                try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
                if (p == null) return base.SettlementOwnerDifferentCultureLoyaltyEffect;
                bool prev = _fw_SettlementOwnerDifferentCultureLoyaltyEffect;
                _fw_SettlementOwnerDifferentCultureLoyaltyEffect = true;
                try { return p.SettlementOwnerDifferentCultureLoyaltyEffect; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 SettlementLoyaltyModel.SettlementOwnerDifferentCultureLoyaltyEffect 异常（回落原生）", ex);
                    return base.SettlementOwnerDifferentCultureLoyaltyEffect;
                }
                finally { _fw_SettlementOwnerDifferentCultureLoyaltyEffect = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateGoldGainDueToHighLoyalty;
        public override void CalculateGoldGainDueToHighLoyalty(Town town, ref ExplainedNumber explainedNumber)
        {
            if (_fw_CalculateGoldGainDueToHighLoyalty) return;
            SettlementLoyaltyModel p = null;
            try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
            if (p == null) { base.CalculateGoldGainDueToHighLoyalty(town, ref explainedNumber); return; }
            ExplainedNumber original = explainedNumber;
            bool prev = _fw_CalculateGoldGainDueToHighLoyalty;
            _fw_CalculateGoldGainDueToHighLoyalty = true;
            try { p.CalculateGoldGainDueToHighLoyalty(town, ref explainedNumber); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 SettlementLoyaltyModel.CalculateGoldGainDueToHighLoyalty 异常（回落原生）", ex);
                explainedNumber = original;
                base.CalculateGoldGainDueToHighLoyalty(town, ref explainedNumber);
            }
            finally { _fw_CalculateGoldGainDueToHighLoyalty = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateGoldCutDueToLowLoyalty;
        public override void CalculateGoldCutDueToLowLoyalty(Town town, ref ExplainedNumber explainedNumber)
        {
            if (_fw_CalculateGoldCutDueToLowLoyalty) return;
            SettlementLoyaltyModel p = null;
            try { p = BaseModel; if (p is MeritSettlementLoyaltyModel) p = null; } catch { }
            if (p == null) { base.CalculateGoldCutDueToLowLoyalty(town, ref explainedNumber); return; }
            ExplainedNumber original = explainedNumber;
            bool prev = _fw_CalculateGoldCutDueToLowLoyalty;
            _fw_CalculateGoldCutDueToLowLoyalty = true;
            try { p.CalculateGoldCutDueToLowLoyalty(town, ref explainedNumber); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 SettlementLoyaltyModel.CalculateGoldCutDueToLowLoyalty 异常（回落原生）", ex);
                explainedNumber = original;
                base.CalculateGoldCutDueToLowLoyalty(town, ref explainedNumber);
            }
            finally { _fw_CalculateGoldCutDueToLowLoyalty = prev; }
        }

        // ⭐ 接链：先问上家（别的忠诚度 mod），我们只追加荣军院驻军那一行。
        [ThreadStatic] private static int _chainDepth;

        private SettlementLoyaltyModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                SettlementLoyaltyModel b = BaseModel;
                if (b == null || b is MeritSettlementLoyaltyModel) return null;
                return b;
            }
            catch { return null; }
        }

        private ExplainedNumber FwdCalculateLoyaltyChange(Town town, bool includeDescriptions)
        {
            SettlementLoyaltyModel p = Prev();
            if (p == null) return base.CalculateLoyaltyChange(town, includeDescriptions);
            _chainDepth++;
            try { return p.CalculateLoyaltyChange(town, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 SettlementLoyaltyModel.CalculateLoyaltyChange异常（回落原生）", ex);
                return base.CalculateLoyaltyChange(town, includeDescriptions);
            }
            finally { _chainDepth--; }
        }
        /// <summary>明细里那一行的名字（纯中文，禁止 Markdown 记号；全项目展示文本统一口径）</summary>
        private static readonly TextObject LoyaltyBonusText = new TextObject(MeritHallLoyaltyService.BonusDisplayName);

        public override ExplainedNumber CalculateLoyaltyChange(Town town, bool includeDescriptions = false)
        {
            ExplainedNumber result = FwdCalculateLoyaltyChange(town, includeDescriptions);

            // ⚠️ 整段必须兜底：本方法抛异常 = 忠诚度界面整个打不出来（比不加这一行严重得多）
            try
            {
                int troops;
                int bonus = MeritHallLoyaltyService.GetLoyaltyBonus(town, out troops);
                if (bonus > 0)
                {
                    result.Add(bonus, LoyaltyBonusText);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritSettlementLoyaltyModel.CalculateLoyaltyChange 异常", ex);
            }

            return result;
        }
    }
}
