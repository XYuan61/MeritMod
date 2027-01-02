using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Retainer
{
    /// <summary>
    /// MilitaryPowerModel 包装（方案 §4.1）：merit_retainer 的 GetTroopPower 乘亲兵战力系数 C。
    /// 非模拟上下文（地图估价/GetPowerOfParty/战功经验）用全体主队在役亲兵池平均；
    /// 模拟命中期间由 MeritCombatSimulationModel 置 _suppressPoolDepth 抑制，改在 SimulateHit 里按本次绑定档案乘 (C_att/C_def)^0.7。
    /// 全部抽象方法走 BaseModel 链式转发（上家优先、异常回落原生）。
    /// </summary>
    public class MeritMilitaryPowerModel : DefaultMilitaryPowerModel
    {
        [ThreadStatic] private static int _chainDepth;
        [ThreadStatic] private static int _suppressPoolDepth;

        internal static void BeginSuppressPool() { _suppressPoolDepth++; }
        internal static void EndSuppressPool() { if (_suppressPoolDepth > 0) _suppressPoolDepth--; }

        private MilitaryPowerModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                MilitaryPowerModel b = BaseModel;
                if (b == null || b is MeritMilitaryPowerModel) return null;
                return b;
            }
            catch { return null; }
        }

        private float FwdGetTroopPower(CharacterObject troop, BattleSideEnum side, MapEvent.PowerCalculationContext context, float leaderModifier)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetTroopPower(troop, side, context, leaderModifier);
            _chainDepth++;
            try { return p.GetTroopPower(troop, side, context, leaderModifier); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetTroopPower异常（回落原生）", ex);
                return base.GetTroopPower(troop, side, context, leaderModifier);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetPowerOfParty(PartyBase party, BattleSideEnum side, MapEvent.PowerCalculationContext context)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetPowerOfParty(party, side, context);
            _chainDepth++;
            try { return p.GetPowerOfParty(party, side, context); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetPowerOfParty异常（回落原生）", ex);
                return base.GetPowerOfParty(party, side, context);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetPowerModifierOfHero(Hero leaderHero)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetPowerModifierOfHero(leaderHero);
            _chainDepth++;
            try { return p.GetPowerModifierOfHero(leaderHero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetPowerModifierOfHero异常（回落原生）", ex);
                return base.GetPowerModifierOfHero(leaderHero);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetContextModifier(CharacterObject troop, BattleSideEnum battleSideEnum, MapEvent.PowerCalculationContext context)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetContextModifier(troop, battleSideEnum, context);
            _chainDepth++;
            try { return p.GetContextModifier(troop, battleSideEnum, context); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetContextModifier(CharacterObject)异常（回落原生）", ex);
                return base.GetContextModifier(troop, battleSideEnum, context);
            }
            finally { _chainDepth--; }
        }

        private MapEvent.PowerCalculationContext FwdGetContextForPosition(CampaignVec2 position)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetContextForPosition(position);
            _chainDepth++;
            try { return p.GetContextForPosition(position); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetContextForPosition异常（回落原生）", ex);
                return base.GetContextForPosition(position);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetDefaultTroopPower(CharacterObject troop)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetDefaultTroopPower(troop);
            _chainDepth++;
            try { return p.GetDefaultTroopPower(troop); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetDefaultTroopPower异常（回落原生）", ex);
                return base.GetDefaultTroopPower(troop);
            }
            finally { _chainDepth--; }
        }

        private float FwdGetContextModifier(Ship ship, BattleSideEnum battleSideEnum, MapEvent.PowerCalculationContext context)
        {
            MilitaryPowerModel p = Prev();
            if (p == null) return base.GetContextModifier(ship, battleSideEnum, context);
            _chainDepth++;
            try { return p.GetContextModifier(ship, battleSideEnum, context); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 MilitaryPowerModel.GetContextModifier(Ship)异常（回落原生）", ex);
                return base.GetContextModifier(ship, battleSideEnum, context);
            }
            finally { _chainDepth--; }
        }

        public override float GetTroopPower(CharacterObject troop, BattleSideEnum side, MapEvent.PowerCalculationContext context, float leaderModifier)
        {
            float result = FwdGetTroopPower(troop, side, context, leaderModifier);
            try
            {
                if (troop == null || !RetainerConstants.IsRetainerTroopId(troop.StringId)) return result;
                if (_suppressPoolDepth > 0) return result;
                if (result <= 0f) return result;
                VeteranRecord pending = RetainerSimulationBinding.PeekPending(side);
                float c = pending != null ? RetainerCombatPower.ComputeC(pending) : RetainerCombatPower.GetPoolAverageC();
                if (c < RetainerCombatPower.C_MIN) c = RetainerCombatPower.C_MIN;
                else if (c > RetainerCombatPower.C_MAX) c = RetainerCombatPower.C_MAX;
                result *= c;
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritMilitaryPowerModel.GetTroopPower 附加系数异常", ex); }
            return result;
        }

        /// <summary>转发给上家/原生；池平均 C 由 GetTroopPower 逐兵计入，不在这里二次乘。</summary>
        public override float GetPowerOfParty(PartyBase party, BattleSideEnum side, MapEvent.PowerCalculationContext context)
        {
            return FwdGetPowerOfParty(party, side, context);
        }

        public override float GetPowerModifierOfHero(Hero leaderHero)
        {
            return FwdGetPowerModifierOfHero(leaderHero);
        }

        public override float GetContextModifier(CharacterObject troop, BattleSideEnum battleSideEnum, MapEvent.PowerCalculationContext context)
        {
            return FwdGetContextModifier(troop, battleSideEnum, context);
        }

        public override MapEvent.PowerCalculationContext GetContextForPosition(CampaignVec2 position)
        {
            return FwdGetContextForPosition(position);
        }

        public override float GetDefaultTroopPower(CharacterObject troop)
        {
            return FwdGetDefaultTroopPower(troop);
        }

        public override float GetContextModifier(Ship ship, BattleSideEnum battleSideEnum, MapEvent.PowerCalculationContext context)
        {
            return FwdGetContextModifier(ship, battleSideEnum, context);
        }
    }
}