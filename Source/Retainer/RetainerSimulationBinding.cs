using System;
using System.Collections.Generic;
using HarmonyLib;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 玩家坐镇（MapEvent.IsPlayerSimulation）的 UniqueTroopDescriptor → VeteranRecord 懒绑定。
    /// 由 MapEventSide.SelectRandomSimulationTroop 的 Postfix 在每次选人时调用：
    /// 只有主队（PartyBase.MainParty）的 merit_retainer 才从打乱的池里取一条档案；O(1) 字典/数组操作。
    /// 同一时刻只有一场玩家坐镇；清理由 BattleSimulationPatch 在开战/收尾调用 Clear()。
    /// </summary>
    public static class RetainerSimulationBinding
    {
        [ThreadStatic] private static VeteranRecord _pendingAttacker;
        [ThreadStatic] private static VeteranRecord _pendingDefender;

        private static readonly Dictionary<UniqueTroopDescriptor, VeteranRecord> _bindings = new Dictionary<UniqueTroopDescriptor, VeteranRecord>();
        private static readonly List<VeteranRecord> _pool = new List<VeteranRecord>();
        private static readonly Random _rng = new Random();
        private static MapEvent _mapEvent;
        private static int _nextIndex;

        public static int BoundCount { get { return _bindings.Count; } }
        public static int PoolCount { get { return _pool.Count; } }

        public static void Clear()
        {
            _bindings.Clear();
            _pool.Clear();
            _nextIndex = 0;
            _mapEvent = null;
            ClearPending();
        }

        public static void ClearPending()
        {
            _pendingAttacker = null;
            _pendingDefender = null;
        }

        private static void EnsureFor(MapEvent mapEvent)
        {
            if (ReferenceEquals(_mapEvent, mapEvent)) return;
            Clear();
            _mapEvent = mapEvent;
            List<VeteranRecord> all = MeritDataManager.Veterans;
            if (all == null) return;
            for (int i = 0; i < all.Count; i++)
            {
                VeteranRecord r = all[i];
                if (!RetainerCombatPower.IsActiveMainPartyRetainer(r)) continue;
                _pool.Add(r);
            }
            for (int i = _pool.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                VeteranRecord tmp = _pool[i];
                _pool[i] = _pool[j];
                _pool[j] = tmp;
            }
            _nextIndex = 0;
        }

        private static VeteranRecord BindOrGet(UniqueTroopDescriptor descriptor)
        {
            VeteranRecord rec;
            if (_bindings.TryGetValue(descriptor, out rec)) return rec;
            if (_nextIndex >= _pool.Count) return null;
            rec = _pool[_nextIndex++];
            _bindings[descriptor] = rec;
            return rec;
        }

        public static bool TryGetBound(UniqueTroopDescriptor descriptor, out VeteranRecord record)
        {
            return _bindings.TryGetValue(descriptor, out record) && record != null;
        }

        public static VeteranRecord TakePending(BattleSideEnum side)
        {
            if (side == BattleSideEnum.Attacker)
            {
                VeteranRecord rec = _pendingAttacker;
                _pendingAttacker = null;
                return rec;
            }
            if (side == BattleSideEnum.Defender)
            {
                VeteranRecord rec = _pendingDefender;
                _pendingDefender = null;
                return rec;
            }
            return null;
        }

        public static VeteranRecord PeekPending(BattleSideEnum side)
        {
            if (side == BattleSideEnum.Attacker) return _pendingAttacker;
            if (side == BattleSideEnum.Defender) return _pendingDefender;
            return null;
        }

        private static void SetPending(BattleSideEnum side, VeteranRecord rec)
        {
            if (side == BattleSideEnum.Attacker) _pendingAttacker = rec;
            else if (side == BattleSideEnum.Defender) _pendingDefender = rec;
        }

        /// <summary>SelectRandomSimulationTroop Postfix 入口：只处理玩家坐镇 + 主队 merit_retainer。</summary>
        public static void OnSelectRandomSimulationTroop(MapEventSide side, UniqueTroopDescriptor descriptor)
        {
            if (side == null) return;
            MapEvent mapEvent = null;
            try { mapEvent = side.MapEvent; } catch { }
            if (mapEvent == null || !mapEvent.IsPlayerSimulation) return;
            if (!ReferenceEquals(_mapEvent, mapEvent)) EnsureFor(mapEvent);
            VeteranRecord rec = null;
            try
            {
                if (side.GetAllocatedTroopParty(descriptor) == PartyBase.MainParty)
                {
                    CharacterObject troop = side.GetAllocatedTroop(descriptor);
                    if (troop != null && RetainerConstants.IsRetainerTroopId(troop.StringId))
                        rec = BindOrGet(descriptor);
                }
            }
            catch { rec = null; }
            SetPending(side.MissionSide, rec);
        }
    }

    /// <summary>每次模拟选人：把 UniqueTroopDescriptor 懒绑到亲兵档案（只绑主队 merit_retainer）。</summary>
    [HarmonyPatch(typeof(MapEventSide), "SelectRandomSimulationTroop")]
    internal static class RetainerSimulationBindingPatch
    {
        [HarmonyPostfix]
        private static void Postfix(MapEventSide __instance, UniqueTroopDescriptor __result)
        {
            try { RetainerSimulationBinding.OnSelectRandomSimulationTroop(__instance, __result); }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵坐镇绑定异常", ex); }
        }
    }
}