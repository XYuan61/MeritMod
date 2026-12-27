using System;
using System.Collections.Generic;
using System.Text;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 亲兵在外观界面（部队界面 / 兵种/角色预览等）的“随机代表”穿着预览。
    /// 亲兵是唯一通用模板 merit_retainer，界面只能看到模板 CharacterObject 的装备；
    /// 这里随机抓一名在世亲兵，把其 RetainerEquipment 实装写入模板的 FirstBattleEquipment / FirstCivilianEquipment（仅用于界面预览），
    /// 并在首次改动前保存模板原装备（供 RetainerSpawnEquipmentPatch 作为基础克隆，避免预览装泄漏到其他亲兵进场装备）。
    /// </summary>
    public static class RetainerDisplayEquipmentService
    {
        private const string LogTag = "亲兵预览";
        private const int SlotCount = 12;
        private static readonly Random Rng = new Random();
        private static Equipment _baseBattle;
        private static Equipment _baseCivilian;
        private static bool _baseCaptured;
        private static bool _modified;
        private static string _lastRecordId = "";
        private static string _lastSignature = "";
        private static int _lastTick = -100000;
        private static bool _noCandidateLogged;

        private static CharacterObject GetTemplate()
        {
            try { return MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<CharacterObject>(RetainerConstants.TroopId) : null; }
            catch (Exception) { return null; }
        }

        private static void CaptureBase(CharacterObject tpl)
        {
            if (_baseCaptured || tpl == null) return;
            try
            {
                Equipment b = tpl.FirstBattleEquipment;
                Equipment c = tpl.FirstCivilianEquipment;
                _baseBattle = b != null ? b.Clone() : null;
                _baseCivilian = c != null ? c.Clone() : null;
                _baseCaptured = true;
                MeritDebug.Log(LogTag, "亲兵模板原装备已缓存（Battle=" + (_baseBattle != null) + "，Civilian=" + (_baseCivilian != null) + "）");
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "缓存亲兵模板原装备失败: " + ex.Message); }
        }

        /// <summary>供进场装备注入用：亲兵模板原始（未被预览改动）第一套战斗装备的副本。</summary>
        public static Equipment GetBaseBattleClone()
        {
            try
            {
                CharacterObject tpl = GetTemplate();
                if (tpl != null) CaptureBase(tpl);
                if (_baseBattle != null) return _baseBattle.Clone();
                Equipment cur = tpl != null ? tpl.FirstBattleEquipment : null;
                return cur != null ? cur.Clone() : null;
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "取亲兵原始战斗装备失败: " + ex.Message); return null; }
        }

        private static List<VeteranRecord> GetEligible()
        {
            List<VeteranRecord> result = new List<VeteranRecord>();
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return result;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord r = all[i];
                    if (r == null || !r.IsRetainer || !r.IsAlive || r.IsPromoted) continue;
                    if (r.RetainerEquipment == null || r.RetainerEquipment.Count == 0) continue;
                    result.Add(r);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "枚举亲兵档案异常: " + ex.Message); }
            return result;
        }

        private static Equipment BuildEquipment(VeteranRecord record)
        {
            if (record == null || record.RetainerEquipment == null) return null;
            Equipment eq = new Equipment();
            int placed = 0;
            for (int i = 0; i < record.RetainerEquipment.Count; i++)
            {
                RetainerEquipSlot slot = record.RetainerEquipment[i];
                if (slot == null || slot.Slot < 0 || slot.Slot >= SlotCount || string.IsNullOrEmpty(slot.ItemId)) continue;
                ItemObject item = MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<ItemObject>(slot.ItemId) : null;
                if (item == null) continue;
                ItemModifier modifier = string.IsNullOrEmpty(slot.ModifierId) ? null : MBObjectManager.Instance.GetObject<ItemModifier>(slot.ModifierId);
                eq[(EquipmentIndex)slot.Slot] = new EquipmentElement(item, modifier);
                placed++;
            }
            return placed > 0 ? eq : null;
        }

        private static string BuildSignature(VeteranRecord record)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(record.InstanceId == null ? "" : record.InstanceId);
                if (record.RetainerEquipment != null)
                {
                    for (int i = 0; i < record.RetainerEquipment.Count; i++)
                    {
                        RetainerEquipSlot s = record.RetainerEquipment[i];
                        if (s == null) continue;
                        sb.Append("|").Append(s.Slot).Append(":").Append(s.ItemId ?? "").Append(":").Append(s.ModifierId ?? "");
                    }
                }
                return sb.ToString();
            }
            catch (Exception) { return ""; }
        }

        private static void RestoreBase(CharacterObject tpl)
        {
            if (tpl == null || !_baseCaptured) return;
            try
            {
                Equipment b = tpl.FirstBattleEquipment;
                Equipment c = tpl.FirstCivilianEquipment;
                // ★ useSourceEquipmentType:false：保留目标自身的 Battle/Civilian 类型；恢复时源是原装备克隆（类型正确），但仍显式保留更稳
                if (b != null && _baseBattle != null) b.FillFrom(_baseBattle, useSourceEquipmentType: false);
                if (c != null && _baseCivilian != null) c.FillFrom(_baseCivilian, useSourceEquipmentType: false);
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "恢复亲兵模板原装备失败: " + ex.Message); }
        }

        /// <summary>刷新亲兵模板的预览装备。pickNewRandom=true 时随机换一名在世亲兵（每次打开部队界面调用）。</summary>
        public static void RefreshRepresentative(bool pickNewRandom, string reason)
        {
            try
            {
                CharacterObject tpl = GetTemplate();
                if (tpl == null) return;
                CaptureBase(tpl);
                List<VeteranRecord> list = GetEligible();
                if (list.Count == 0)
                {
                    if (_modified) { RestoreBase(tpl); _modified = false; _lastRecordId = ""; _lastSignature = ""; }
                    if (!_noCandidateLogged) { _noCandidateLogged = true; MeritDebug.Log(LogTag, "当前没有可用亲兵档案（或无装备），模板保持默认装备"); }
                    return;
                }
                _noCandidateLogged = false;
                VeteranRecord chosen = null;
                if (!pickNewRandom && !string.IsNullOrEmpty(_lastRecordId))
                {
                    for (int i = 0; i < list.Count; i++) if (list[i].InstanceId == _lastRecordId) { chosen = list[i]; break; }
                }
                if (chosen == null)
                {
                    int idx = Rng.Next(list.Count);
                    if (list.Count > 1 && !string.IsNullOrEmpty(_lastRecordId))
                    {
                        for (int tries = 0; tries < 4 && list[idx].InstanceId == _lastRecordId; tries++) idx = Rng.Next(list.Count);
                    }
                    chosen = list[idx];
                }
                string sig = BuildSignature(chosen);
                if (!pickNewRandom && _modified && chosen.InstanceId == _lastRecordId && sig == _lastSignature) return;
                Equipment eq = BuildEquipment(chosen);
                if (eq == null) return;
                Equipment tb = tpl.FirstBattleEquipment;
                Equipment tc = tpl.FirstCivilianEquipment;
                if (tb == null && tc == null)
                {
                    MeritDebug.Log(LogTag, "亲兵模板 FirstBattle/Civilian 均为空，无法展示预览");
                    return;
                }
                // ★★★ 玩家 crashreport3 根因：eq 是 new Equipment()（EquipmentType.Invalid），
                // FillFrom 默认 useSourceEquipmentType:true 会把模板装备的 _equipmentType 冲成 Invalid ⇒
                // FirstBattleEquipment => AllEquipments.FirstOrDefaultQ(e => e.IsBattle) 恒为 null ⇒
                // 坐镇 MapEventSide.ApplySimulatedHitRewardToSelectedTroop 首行取 FirstBattleEquipment[0] 抛 NRE。
                // 这里必须关掉类型复制：模板仍是 Battle/Civilian，只换槽位里的物品。
                if (tb != null) tb.FillFrom(eq, useSourceEquipmentType: false);
                if (tc != null) tc.FillFrom(eq, useSourceEquipmentType: false);
                if (tb != null && tpl.FirstBattleEquipment == null)
                    MeritDebug.Log(LogTag, "★失败★ 填充后模板 FirstBattleEquipment 为 null（装备类型被破坏），已停止后续预览");
                _modified = true; _lastRecordId = chosen.InstanceId; _lastSignature = sig;
                string shortId = chosen.InstanceId == null ? "?" : chosen.InstanceId.Substring(0, Math.Min(8, chosen.InstanceId.Length));
                MeritDebug.Log(LogTag, "亲兵模板预览 → 随机代表档案=" + shortId + "｜槽位=" + chosen.RetainerEquipment.Count + "｜来源=" + reason + (tb == null ? "｜Battle空" : "") + (tc == null ? "｜Civilian空" : ""));
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "刷新亲兵预览异常: " + ex.Message); }
        }

        /// <summary>每帧调用（内部 2 秒节流）；装备/档案变化时自动刷新，同一代表不重复刷。</summary>
        public static void Tick(float dt)
        {
            try
            {
                int now = Environment.TickCount;
                if (now - _lastTick < 2000) return;
                _lastTick = now;
                RefreshRepresentative(false, "定期同步");
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "Tick 异常: " + ex.Message); }
        }
    }
}
