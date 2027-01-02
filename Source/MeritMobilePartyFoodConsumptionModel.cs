using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// **我方「非玩家直接控制」的部队一律不消耗粮食**（ 晚·八 维护者定案）。
    ///
    /// 【维护者原话】「我们侍从体系下面的所有部队取消饿晕这个东西，侍从部队也是，
    ///   就是说**非玩家直接控制的部队都不消耗粮食**，来避免原生的笨蛋 ai 导致的打架全饿晕的情况」。
    ///
    /// 【为什么必须拦】（ 实测"驻军会饿伤"的根因，本轮扩大到我方全部部队）
    ///   `DefaultMobilePartyFoodConsumptionModel.DoesPartyConsumeFood` 的排除名单是
    ///   **garrison / caravan / bandit / militia / patrol —— 没有 `IsCustomParty`，也没有我们任何一支部队**
    ///   ⇒ 我们自己造的部队被当普通部队，每天从**自己背包**扣食物
    ///   （`NumberOfMenOnMapToEatOneFood = 20`，每 20 人每天 1 份）；背包空着就
    ///   `PartyBase.IsStarving => _remainingFoodPercentage < 0` 成立 ⇒ **每天受伤 / 减员**。
    ///   侍从独立部队更惨：它们长途跑来跑去，按原生吃粮必然半路饿到掉速/减员，
    ///   而 AI（尤其我们没完全接管的分支）不会主动回城补粮 ⇒ 就是维护者说的"打架全饿晕"。
    ///
    /// 【豁免名单（每一支都有自己的判据，⛔ 别用"只要是自定义部队就免"糊过去）】
    ///   · 侍从独立带队部队（`SquirePartyBrain.IsSquireParty`）
    ///   · 侍从专属募兵队（`SquireRecruitPartyService.HasRecruitPartyMark`）
    ///   · 荣军院车队（`MeritConvoyService.HasConvoyMark`）
    ///   · AI 侍从附属家族的部队（`MeritAiVassalService.IsAiVassalClan`）
    ///   · 驻守类：老家是荣军院村（驻军/护民队/巡逻队）或骑士领村（驻军）
    ///
    /// ⚠️ **玩家自己带的队伍（`MobileParty.MainParty`）一律照常吃粮** —— 维护者要的是"非玩家直接控制"那部分。
    /// ⚠️ `DoesPartyConsumeFood` 是**每日**热路径：便宜的类型/标记判断在前，贵的村庄查表在后。
    /// </summary>
    public class MeritMobilePartyFoodConsumptionModel : DefaultMobilePartyFoodConsumptionModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_NumberOfMenOnMapToEatOneFood;
        public override int NumberOfMenOnMapToEatOneFood
        {
            get
            {
                if (_fw_NumberOfMenOnMapToEatOneFood) return base.NumberOfMenOnMapToEatOneFood;
                MobilePartyFoodConsumptionModel p = null;
                try { p = BaseModel; if (p is MeritMobilePartyFoodConsumptionModel) p = null; } catch { }
                if (p == null) return base.NumberOfMenOnMapToEatOneFood;
                bool prev = _fw_NumberOfMenOnMapToEatOneFood;
                _fw_NumberOfMenOnMapToEatOneFood = true;
                try { return p.NumberOfMenOnMapToEatOneFood; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 MobilePartyFoodConsumptionModel.NumberOfMenOnMapToEatOneFood 异常（回落原生）", ex);
                    return base.NumberOfMenOnMapToEatOneFood;
                }
                finally { _fw_NumberOfMenOnMapToEatOneFood = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateDailyBaseFoodConsumptionf;
        public override ExplainedNumber CalculateDailyBaseFoodConsumptionf(MobileParty party, bool includeDescription = false)
        {
            if (_fw_CalculateDailyBaseFoodConsumptionf) return base.CalculateDailyBaseFoodConsumptionf(party, includeDescription);
            MobilePartyFoodConsumptionModel p = null;
            try { p = BaseModel; if (p is MeritMobilePartyFoodConsumptionModel) p = null; } catch { }
            if (p == null) return base.CalculateDailyBaseFoodConsumptionf(party, includeDescription);
            bool prev = _fw_CalculateDailyBaseFoodConsumptionf;
            _fw_CalculateDailyBaseFoodConsumptionf = true;
            try { return p.CalculateDailyBaseFoodConsumptionf(party, includeDescription); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyFoodConsumptionModel.CalculateDailyBaseFoodConsumptionf 异常（回落原生）", ex);
                return base.CalculateDailyBaseFoodConsumptionf(party, includeDescription);
            }
            finally { _fw_CalculateDailyBaseFoodConsumptionf = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateDailyFoodConsumptionf;
        public override ExplainedNumber CalculateDailyFoodConsumptionf(MobileParty party, ExplainedNumber baseConsumption)
        {
            if (_fw_CalculateDailyFoodConsumptionf) return base.CalculateDailyFoodConsumptionf(party, baseConsumption);
            MobilePartyFoodConsumptionModel p = null;
            try { p = BaseModel; if (p is MeritMobilePartyFoodConsumptionModel) p = null; } catch { }
            if (p == null) return base.CalculateDailyFoodConsumptionf(party, baseConsumption);
            bool prev = _fw_CalculateDailyFoodConsumptionf;
            _fw_CalculateDailyFoodConsumptionf = true;
            try { return p.CalculateDailyFoodConsumptionf(party, baseConsumption); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyFoodConsumptionModel.CalculateDailyFoodConsumptionf 异常（回落原生）", ex);
                return base.CalculateDailyFoodConsumptionf(party, baseConsumption);
            }
            finally { _fw_CalculateDailyFoodConsumptionf = prev; }
        }

        // ⭐ 接链：先问上家（别的粮草 mod），我们只追加"免粮"豁免。
        [ThreadStatic] private static int _chainDepth;

        private MobilePartyFoodConsumptionModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                MobilePartyFoodConsumptionModel b = BaseModel;
                if (b == null || b is MeritMobilePartyFoodConsumptionModel) return null;
                return b;
            }
            catch { return null; }
        }

        private bool FwdDoesPartyConsumeFood(MobileParty mobileParty)
        {
            MobilePartyFoodConsumptionModel p = Prev();
            if (p == null) return base.DoesPartyConsumeFood(mobileParty);
            _chainDepth++;
            try { return p.DoesPartyConsumeFood(mobileParty); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MobilePartyFoodConsumptionModel.DoesPartyConsumeFood异常（回落原生）", ex);
                return base.DoesPartyConsumeFood(mobileParty);
            }
            finally { _chainDepth--; }
        }
        public override bool DoesPartyConsumeFood(MobileParty mobileParty)
        {
            try
            {
                if (mobileParty != null)
                {
                    // 玩家本人的队伍：永远照常消耗（口径 = "非玩家直接控制"）
                    if (MobileParty.MainParty != null && ReferenceEquals(mobileParty, MobileParty.MainParty))
                    {
                        return FwdDoesPartyConsumeFood(mobileParty);
                    }

                    if (ShouldExempt(mobileParty)) return false;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritMobilePartyFoodConsumptionModel异常", ex);
            }
            return FwdDoesPartyConsumeFood(mobileParty);
        }

        /// <summary>本 mod 管理/生成的部队是否免粮（**唯一判据出口**：加新部队类型只改这里）。</summary>
        public static bool ShouldExempt(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                // ① 侍从独立带队部队（最便宜：先判标记前缀）
                if (SquirePartyBrain.IsSquireParty(mp)) return true;

                // ② 侍从专属募兵队
                if (SquireRecruitPartyService.HasRecruitPartyMark(mp)) return true;

                // ③ 荣军院车队
                if (MeritConvoyService.HasConvoyMark(mp)) return true;

                // ④ AI 侍从附属家族的部队（按家族判，不做村庄查表）
                try
                {
                    Clan actual = mp.ActualClan;
                    if (actual != null && MeritAiVassalService.IsAiVassalClan(actual)) return true;
                }
                catch { }

                // ⑤ 驻守类：老家是荣军院村 或 骑士领村（村庄查表，放最后）
                Settlement home = null;
                try { home = mp.HomeSettlement; } catch { }
                if (home != null && home.IsVillage)
                {
                    try { if (MeritHallManager.FindHall(home) != null) return true; } catch { }
                    try { if (VassalClanManager.FindEstateByVillage(home.StringId) != null) return true; } catch { }

                    // ⑥ **普通玩家村的驻军**（ 晚·九：普通村只有这 50 人驻军，同样免粮）
                    try { if (VillageGarrisonService.IsPlainVillageGarrison(mp, home)) return true; } catch { }

                    // ⑦ ⭐ **普通玩家村的护民队**同样免粮。
                    //   ⚠️ 必须在这里单独列：⑥ 的判据已把护民队排除（否则村驻军查询会把护民队算成驻军），
                    //     不补这一条，普通村护民队每天会被判 IsStarving 饿伤减员。
                    try { if (MeritHallEscortService.HasEscortMark(mp)) return true; } catch { }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritMobilePartyFoodConsumptionModel.ShouldExempt异常", ex);
            }
            return false;
        }
    }
}
