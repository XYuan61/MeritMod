using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Retainer
{
    /// <summary>坐镇与行路的亲兵成长挂点。坐镇仅玩家模拟命中结算；行路每四小时结算一次。</summary>
    [HarmonyPatch(typeof(MapEventParty), "OnTroopScoreHit")]
    public static class RetainerGrowthPatches
    {
        private const int ActiveCacheTtlMs = 2000;
        private static readonly List<VeteranRecord> _activeRetainers = new List<VeteranRecord>();
        private static bool _activeCacheValid;
        private static int _activeCacheTick;

        /// <summary>战斗/状态切换时让活跃亲兵缓存失效（列表复用，不重新 new）。</summary>
        public static void InvalidateActiveCache()
        {
            _activeCacheValid = false;
        }

        [HarmonyPostfix]
        private static void MapEventPartyOnTroopScoreHitPostfix(MapEventParty __instance,
            UniqueTroopDescriptor attackerTroopDesc, CharacterObject attackedTroop, int damage,
            bool isFatal, bool isTeamKill, WeaponComponentData attackerWeapon, bool isSimulatedHit)
        {
            if (__instance == null || isTeamKill) return;
            if (__instance.Party != PartyBase.MainParty) return;
            // 方案 §2/§6 步 1：仅玩家坐镇的模拟命中才发成长；实时战斗 isSimulatedHit=false 直接跳过。
            if (!isSimulatedHit) return;
            MapEvent mapEvent = __instance.Party != null ? __instance.Party.MapEvent : null;
            if (mapEvent == null || !mapEvent.IsPlayerSimulation) return;
            bool probe = RetainerPerfProbe.Enabled;
            long t0 = probe ? Stopwatch.GetTimestamp() : 0L;
            try
            {
                List<VeteranRecord> retainers = GetActiveRetainers();
                if (retainers.Count == 0) return;
                int level = attackedTroop != null ? attackedTroop.Level : 1;
                float xp = Math.Max(1f, ((level + 6) * (level + 6)) / 3f) * 0.9f;
                string skill = null;
                VeteranRecord attackerRecord;
                if (RetainerSimulationBinding.TryGetBound(attackerTroopDesc, out attackerRecord) && attackerRecord != null)
                    skill = RetainerCombatPower.GetPrimaryWeaponSkillId(attackerRecord);
                if (string.IsNullOrEmpty(skill) && attackerWeapon != null && attackerWeapon.RelevantSkill != null)
                    skill = attackerWeapon.RelevantSkill.StringId;
                if (string.IsNullOrEmpty(skill)) skill = "Athletics";
                float each = xp / retainers.Count;
                for (int i = 0; i < retainers.Count; i++)
                {
                    VeteranRecord record = retainers[i];
                    RetainerProgression.AddSkillXp(record, skill, each);
                    RetainerProgression.AddSkillXp(record, HasHorse(record) ? "Riding" : "Athletics", each * 0.3f);
                }
                // 热路径日志门控：关闭时先判开关，不拼字符串、不写日志。
                if (MeritDebug.MasterEnabled)
                {
                    MeritDebug.Log("亲兵", string.Format("坐镇成长：XP={0:F1}｜亲兵={1}｜每人={2:F1}｜技能={3}", xp, retainers.Count, each, skill));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵坐镇成长异常", ex); }
            finally { if (probe) RetainerPerfProbe.RecordSimGrowth(t0); }
        }

        private static List<VeteranRecord> GetActiveRetainers()
        {
            int now = Environment.TickCount;
            if (_activeCacheValid && unchecked(now - _activeCacheTick) >= 0 && unchecked(now - _activeCacheTick) < ActiveCacheTtlMs)
                return _activeRetainers;
            _activeRetainers.Clear();
            List<VeteranRecord> all = MeritDataManager.Veterans;
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord r = all[i];
                    if (RetainerCombatPower.IsActiveMainPartyRetainer(r)) _activeRetainers.Add(r);
                }
            }
            _activeCacheTick = now;
            _activeCacheValid = true;
            return _activeRetainers;
        }

        private static bool HasHorse(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return false;
            for (int i = 0; i < record.RetainerEquipment.Count; i++)
                if (record.RetainerEquipment[i] != null && record.RetainerEquipment[i].Slot == (int)EquipmentIndex.Horse)
                    return !string.IsNullOrEmpty(record.RetainerEquipment[i].ItemId);
            return false;
        }
    }

    /// <summary>大地图行路 XP：只处理玩家主队亲兵，四小时一次，避免高频刷经验。</summary>
    public sealed class RetainerTravelCampaignBehavior : CampaignBehaviorBase
    {
        private int _hours;
        public override void RegisterEvents() { CampaignEvents.HourlyTickPartyEvent.AddNonSerializedListener(this, OnHourlyTickParty); }
        public override void SyncData(IDataStore dataStore) { dataStore.SyncData("Merit_RetainerTravelHours", ref _hours); }
        private void OnHourlyTickParty(MobileParty party)
        {
            if (party == null || party != MobileParty.MainParty) return;
            // 讨底：任务/系统/事件如果扣了亲兵模板名册，每小时对账补回差额（只补不删；战斗中跳过）
            try { RetainerService.ReconcileMainPartyRetainerCount(); } catch { }
            if (!party.IsMoving) return;
            _hours++;
            if ((_hours % 4) != 0) return;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord r = all[i];
                    if (r == null || !r.IsRetainer || !r.IsAlive || r.IsPromoted || r.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                    float speed = Math.Max(0f, party.Speed);
                    if (HasHorse(r)) RetainerProgression.AddSkillXp(r, "Riding", (float)Math.Floor(0.3f * speed));
                    else RetainerProgression.AddSkillXp(r, "Athletics", (float)Math.Floor(0.2f * speed) + 1f);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("亲兵行路成长异常", ex); }
        }
        private static bool HasHorse(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return false;
            for (int i = 0; i < record.RetainerEquipment.Count; i++)
                if (record.RetainerEquipment[i] != null && record.RetainerEquipment[i].Slot == (int)EquipmentIndex.Horse)
                    return !string.IsNullOrEmpty(record.RetainerEquipment[i].ItemId);
            return false;
        }
    }
}
