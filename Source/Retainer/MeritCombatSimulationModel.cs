using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Retainer
{
    /// <summary>
    /// CombatSimulationModel 包装（方案 §4.1 方案 B）：
    /// 对玩家坐镇本次 SelectRandomSimulationTroop 选中的主队亲兵，SimulateHit 结果乘 (C_att / C_def)^0.7。
    /// 绑定由 RetainerSimulationBinding 维护；C 来自档案当前 SkillLevels；无绑定时用池平均兜底。
    /// 全部抽象方法走 BaseModel 链式转发（上家模型如 LAC 的修改保留）。
    /// </summary>
    public class MeritCombatSimulationModel : DefaultCombatSimulationModel
    {
        [ThreadStatic] private static int _chainDepth;

        private CombatSimulationModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                CombatSimulationModel b = BaseModel;
                if (b == null || b is MeritCombatSimulationModel) return null;
                return b;
            }
            catch { return null; }
        }

#if VERSION_1_5
        private ExplainedNumber FwdSimulateHit(CharacterObject strikerTroop, CharacterObject struckTroop, PartyBase strikerParty, PartyBase struckParty, float strikerAdvantage, MapEvent battle, BattleEnvironment battleEnvironment, float strikerSideMorale, float struckSideMorale)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, battleEnvironment, strikerSideMorale, struckSideMorale);
            _chainDepth++;
            try { return p.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, battleEnvironment, strikerSideMorale, struckSideMorale); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.SimulateHit异常（回落原生）", ex);
                return base.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, battleEnvironment, strikerSideMorale, struckSideMorale);
            }
            finally { _chainDepth--; }
        }
#else
        private ExplainedNumber FwdSimulateHit(CharacterObject strikerTroop, CharacterObject struckTroop, PartyBase strikerParty, PartyBase struckParty, float strikerAdvantage, MapEvent battle, float strikerSideMorale, float struckSideMorale)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, strikerSideMorale, struckSideMorale);
            _chainDepth++;
            try { return p.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, strikerSideMorale, struckSideMorale); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.SimulateHit异常（回落原生）", ex);
                return base.SimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, strikerSideMorale, struckSideMorale);
            }
            finally { _chainDepth--; }
        }
#endif

#if VERSION_1_5
        public override ExplainedNumber SimulateHit(CharacterObject strikerTroop, CharacterObject struckTroop, PartyBase strikerParty, PartyBase struckParty, float strikerAdvantage, MapEvent battle, BattleEnvironment battleEnvironment, float strikerSideMorale, float struckSideMorale)
        {
            bool playerSim = battle != null && battle.IsPlayerSimulation;
            bool attIsRetainer = playerSim && strikerParty == PartyBase.MainParty && strikerTroop != null && RetainerConstants.IsRetainerTroopId(strikerTroop.StringId);
            bool defIsRetainer = playerSim && struckParty == PartyBase.MainParty && struckTroop != null && RetainerConstants.IsRetainerTroopId(struckTroop.StringId);
            VeteranRecord attRec = attIsRetainer ? RetainerSimulationBinding.TakePending(strikerParty.Side) : null;
            VeteranRecord defRec = defIsRetainer ? RetainerSimulationBinding.TakePending(struckParty.Side) : null;
            ExplainedNumber result;
            MeritMilitaryPowerModel.BeginSuppressPool();
            try
            {
                result = FwdSimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, battleEnvironment, strikerSideMorale, struckSideMorale);
            }
            finally
            {
                MeritMilitaryPowerModel.EndSuppressPool();
                RetainerSimulationBinding.ClearPending();
            }
            return ApplyRetainerFactor(result, attIsRetainer, attRec, defIsRetainer, defRec);
        }
#else
        public override ExplainedNumber SimulateHit(CharacterObject strikerTroop, CharacterObject struckTroop, PartyBase strikerParty, PartyBase struckParty, float strikerAdvantage, MapEvent battle, float strikerSideMorale, float struckSideMorale)
        {
            bool playerSim = battle != null && battle.IsPlayerSimulation;
            bool attIsRetainer = playerSim && strikerParty == PartyBase.MainParty && strikerTroop != null && RetainerConstants.IsRetainerTroopId(strikerTroop.StringId);
            bool defIsRetainer = playerSim && struckParty == PartyBase.MainParty && struckTroop != null && RetainerConstants.IsRetainerTroopId(struckTroop.StringId);
            VeteranRecord attRec = attIsRetainer ? RetainerSimulationBinding.TakePending(strikerParty.Side) : null;
            VeteranRecord defRec = defIsRetainer ? RetainerSimulationBinding.TakePending(struckParty.Side) : null;
            ExplainedNumber result;
            MeritMilitaryPowerModel.BeginSuppressPool();
            try
            {
                result = FwdSimulateHit(strikerTroop, struckTroop, strikerParty, struckParty, strikerAdvantage, battle, strikerSideMorale, struckSideMorale);
            }
            finally
            {
                MeritMilitaryPowerModel.EndSuppressPool();
                RetainerSimulationBinding.ClearPending();
            }
            return ApplyRetainerFactor(result, attIsRetainer, attRec, defIsRetainer, defRec);
        }
#endif

        private static ExplainedNumber ApplyRetainerFactor(ExplainedNumber result, bool attIsRetainer, VeteranRecord attRec, bool defIsRetainer, VeteranRecord defRec)
        {
            if (!attIsRetainer && !defIsRetainer) return result;
            try
            {
                float attC = 1f;
                float defC = 1f;
                if (attIsRetainer)
                    attC = attRec != null ? RetainerCombatPower.ComputeC(attRec) : RetainerCombatPower.GetPoolAverageC();
                if (defIsRetainer)
                    defC = defRec != null ? RetainerCombatPower.ComputeC(defRec) : RetainerCombatPower.GetPoolAverageC();
                if (attC <= 0f || defC <= 0f) return result;
                float ratio = (float)Math.Pow(attC / defC, RetainerCombatPower.DamageExponent);
                if (float.IsNaN(ratio) || float.IsInfinity(ratio) || ratio <= 0f) return result;
                if (Math.Abs(ratio - 1f) > 0.0001f)
                    result.AddFactor(ratio - 1f);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritCombatSimulationModel 亲兵战力系数异常", ex); }
            return result;
        }

        private ExplainedNumber FwdSimulateHitShip(Ship strikerShip, Ship struckShip, PartyBase strikerParty, PartyBase struckParty, SiegeEngineType siegeEngine, float strikerAdvantage, MapEvent battle, out int troopCasualties)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.SimulateHit(strikerShip, struckShip, strikerParty, struckParty, siegeEngine, strikerAdvantage, battle, out troopCasualties);
            _chainDepth++;
            try { return p.SimulateHit(strikerShip, struckShip, strikerParty, struckParty, siegeEngine, strikerAdvantage, battle, out troopCasualties); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.SimulateHit(Ship)异常（回落原生）", ex);
                return base.SimulateHit(strikerShip, struckShip, strikerParty, struckParty, siegeEngine, strikerAdvantage, battle, out troopCasualties);
            }
            finally { _chainDepth--; }
        }

        public override ExplainedNumber SimulateHit(Ship strikerShip, Ship struckShip, PartyBase strikerParty, PartyBase struckParty, SiegeEngineType siegeEngine, float strikerAdvantage, MapEvent battle, out int troopCasualties)
        {
            return FwdSimulateHitShip(strikerShip, struckShip, strikerParty, struckParty, siegeEngine, strikerAdvantage, battle, out troopCasualties);
        }

        private (int defenderRounds, int attackerRounds) FwdGetSimulationTicksForBattleRound(MapEvent mapEvent)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetSimulationTicksForBattleRound(mapEvent);
            _chainDepth++;
            try { return p.GetSimulationTicksForBattleRound(mapEvent); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetSimulationTicksForBattleRound异常（回落原生）", ex);
                return base.GetSimulationTicksForBattleRound(mapEvent);
            }
            finally { _chainDepth--; }
        }

        public override (int defenderRounds, int attackerRounds) GetSimulationTicksForBattleRound(MapEvent mapEvent)
        {
            return FwdGetSimulationTicksForBattleRound(mapEvent);
        }

        private int FwdGetNumberOfEquipmentsBuilt(Settlement settlement)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetNumberOfEquipmentsBuilt(settlement);
            _chainDepth++;
            try { return p.GetNumberOfEquipmentsBuilt(settlement); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetNumberOfEquipmentsBuilt异常（回落原生）", ex);
                return base.GetNumberOfEquipmentsBuilt(settlement);
            }
            finally { _chainDepth--; }
        }

        public override int GetNumberOfEquipmentsBuilt(Settlement settlement)
        {
            return FwdGetNumberOfEquipmentsBuilt(settlement);
        }

        private float FwdGetMaximumSiegeEquipmentProgress(Settlement settlement)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetMaximumSiegeEquipmentProgress(settlement);
            _chainDepth++;
            try { return p.GetMaximumSiegeEquipmentProgress(settlement); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetMaximumSiegeEquipmentProgress异常（回落原生）", ex);
                return base.GetMaximumSiegeEquipmentProgress(settlement);
            }
            finally { _chainDepth--; }
        }

        public override float GetMaximumSiegeEquipmentProgress(Settlement settlement)
        {
            return FwdGetMaximumSiegeEquipmentProgress(settlement);
        }

        private float FwdGetSettlementAdvantage(Settlement settlement)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetSettlementAdvantage(settlement);
            _chainDepth++;
            try { return p.GetSettlementAdvantage(settlement); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetSettlementAdvantage异常（回落原生）", ex);
                return base.GetSettlementAdvantage(settlement);
            }
            finally { _chainDepth--; }
        }

        public override float GetSettlementAdvantage(Settlement settlement)
        {
            return FwdGetSettlementAdvantage(settlement);
        }

        private void FwdGetBattleAdvantage(MapEvent mapEvent, out ExplainedNumber defenderAdvantage, out ExplainedNumber attackerAdvantage)
        {
            CombatSimulationModel p = Prev();
            if (p == null)
            {
                base.GetBattleAdvantage(mapEvent, out defenderAdvantage, out attackerAdvantage);
                return;
            }
            _chainDepth++;
            try { p.GetBattleAdvantage(mapEvent, out defenderAdvantage, out attackerAdvantage); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetBattleAdvantage异常（回落原生）", ex);
                base.GetBattleAdvantage(mapEvent, out defenderAdvantage, out attackerAdvantage);
            }
            finally { _chainDepth--; }
        }

        public override void GetBattleAdvantage(MapEvent mapEvent, out ExplainedNumber defenderAdvantage, out ExplainedNumber attackerAdvantage)
        {
            FwdGetBattleAdvantage(mapEvent, out defenderAdvantage, out attackerAdvantage);
        }

        private float FwdGetShipSiegeEngineHitChance(Ship ship, SiegeEngineType siegeEngineType, BattleSideEnum battleSide)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetShipSiegeEngineHitChance(ship, siegeEngineType, battleSide);
            _chainDepth++;
            try { return p.GetShipSiegeEngineHitChance(ship, siegeEngineType, battleSide); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetShipSiegeEngineHitChance异常（回落原生）", ex);
                return base.GetShipSiegeEngineHitChance(ship, siegeEngineType, battleSide);
            }
            finally { _chainDepth--; }
        }

        public override float GetShipSiegeEngineHitChance(Ship ship, SiegeEngineType siegeEngineType, BattleSideEnum battleSide)
        {
            return FwdGetShipSiegeEngineHitChance(ship, siegeEngineType, battleSide);
        }

        private int FwdGetPursuitRoundCount(MapEvent mapEvent)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetPursuitRoundCount(mapEvent);
            _chainDepth++;
            try { return p.GetPursuitRoundCount(mapEvent); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetPursuitRoundCount异常（回落原生）", ex);
                return base.GetPursuitRoundCount(mapEvent);
            }
            finally { _chainDepth--; }
        }

        public override int GetPursuitRoundCount(MapEvent mapEvent)
        {
            return FwdGetPursuitRoundCount(mapEvent);
        }

        private float FwdGetBluntDamageChance(CharacterObject strikerTroop, CharacterObject strikedTroop, PartyBase strikerParty, PartyBase strikedParty, MapEvent battle)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetBluntDamageChance(strikerTroop, strikedTroop, strikerParty, strikedParty, battle);
            _chainDepth++;
            try { return p.GetBluntDamageChance(strikerTroop, strikedTroop, strikerParty, strikedParty, battle); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetBluntDamageChance异常（回落原生）", ex);
                return base.GetBluntDamageChance(strikerTroop, strikedTroop, strikerParty, strikedParty, battle);
            }
            finally { _chainDepth--; }
        }

        public override float GetBluntDamageChance(CharacterObject strikerTroop, CharacterObject strikedTroop, PartyBase strikerParty, PartyBase strikedParty, MapEvent battle)
        {
            return FwdGetBluntDamageChance(strikerTroop, strikedTroop, strikerParty, strikedParty, battle);
        }

#if VERSION_1_4
        private CampaignTime FwdGetSimulationTickInterval(MapEvent mapEvent)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetSimulationTickInterval(mapEvent);
            _chainDepth++;
            try { return p.GetSimulationTickInterval(mapEvent); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetSimulationTickInterval异常（回落原生）", ex);
                return base.GetSimulationTickInterval(mapEvent);
            }
            finally { _chainDepth--; }
        }

        public override CampaignTime GetSimulationTickInterval(MapEvent mapEvent)
        {
            return FwdGetSimulationTickInterval(mapEvent);
        }

        private int FwdGetParticipatingTroopCount(MapEventSide side)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetParticipatingTroopCount(side);
            _chainDepth++;
            try { return p.GetParticipatingTroopCount(side); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetParticipatingTroopCount异常（回落原生）", ex);
                return base.GetParticipatingTroopCount(side);
            }
            finally { _chainDepth--; }
        }

        public override int GetParticipatingTroopCount(MapEventSide side)
        {
            return FwdGetParticipatingTroopCount(side);
        }
#endif

#if VERSION_1_4 && !VERSION_1_5
        private MBList<(Ship, MapEventParty)> FwdGetSimulationShips(MapEvent mapEvent, MBList<MapEventParty> battleParties)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetSimulationShips(mapEvent, battleParties);
            _chainDepth++;
            try { return p.GetSimulationShips(mapEvent, battleParties); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetSimulationShips异常（回落原生）", ex);
                return base.GetSimulationShips(mapEvent, battleParties);
            }
            finally { _chainDepth--; }
        }

        public override MBList<(Ship, MapEventParty)> GetSimulationShips(MapEvent mapEvent, MBList<MapEventParty> battleParties)
        {
            return FwdGetSimulationShips(mapEvent, battleParties);
        }
#endif

#if VERSION_1_5
        private float FwdGetShipCombatImportance(Ship ship)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetShipCombatImportance(ship);
            _chainDepth++;
            try { return p.GetShipCombatImportance(ship); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetShipCombatImportance异常（回落原生）", ex);
                return base.GetShipCombatImportance(ship);
            }
            finally { _chainDepth--; }
        }

        public override float GetShipCombatImportance(Ship ship)
        {
            return FwdGetShipCombatImportance(ship);
        }

        private float FwdGetShipCombatScore(Ship ship)
        {
            CombatSimulationModel p = Prev();
            if (p == null) return base.GetShipCombatScore(ship);
            _chainDepth++;
            try { return p.GetShipCombatScore(ship); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CombatSimulationModel.GetShipCombatScore异常（回落原生）", ex);
                return base.GetShipCombatScore(ship);
            }
            finally { _chainDepth--; }
        }

        public override float GetShipCombatScore(Ship ship)
        {
            return FwdGetShipCombatScore(ship);
        }
#endif
    }
}