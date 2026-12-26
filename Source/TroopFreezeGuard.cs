using System;
using System.Collections.Generic;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 部队冻结守卫
    /// 用途：外部剧情 / DLC（海战主线 Cache→Clear→归还、其他 Mod 整队换兵）会在【非玩家操作】下
    /// 把玩家部队整批临时移走、稍后原样归还。此期间对账若按“减少=阵亡/遣散”处理，
    /// 会把存活老兵档案错误标记为阵亡/遣散。冻结守卫在这段窗口内对玩家部队“只增不删”，归还后再对齐。
    ///
    /// 唯一来源：事件接口。由明确的剧情/DLC 补丁(如 NavalStorylineFreezePatch)在事件开始 EnterFreeze、
    /// 事件结束 ExitFreeze，期间玩家部队"只增不删"，事件结束立即回归正常。
    /// EvaluateBeforeReconcile 仅在"已被事件冻结"后做超时/归还兜底解除，绝不靠兵力变化猜测而自行冻结
    /// （否则全队真实阵亡会被误判为外部换兵、吞掉阵亡结算）。
    /// </summary>
    public static class TroopFreezeGuard
    {
        public enum FreezeReason
        {
            None = 0,
            NavalDlc = 1,
            GenericWipe = 2
        }

        public static bool IsFrozen { get; private set; }
        public static FreezeReason Reason { get; private set; } = FreezeReason.None;
        public static int FrozenDay { get; private set; } = -1;
        public static int FrozenTotal { get; private set; }

        /// <summary>冻结前指纹：troopId -&gt; tracked 存活数量（仅玩家部队）</summary>
        private static Dictionary<string, int> _fingerprint = new Dictionary<string, int>();

        // 通用冻结兜底：冻结超过该游戏天数仍未归还，则解除并按真实损失结算，避免永久挂账
        private const int GenericWipeTimeoutDays = 3;
        // DLC 冻结兜底：正常由 DLC 精确退出，这里仅防异常卡死
        private const int DlcFreezeTimeoutDays = 14;
        // 归还判定：指纹内兵种当前实际回归总人数达到冻结前的该比例，即视为归还完成
        private const double ReturnRatio = 0.5;

        /// <summary>当前位置的“减员对账”是否应被抑制（冻结只保护玩家部队）</summary>
        public static bool ShouldSuppressRemoval(string locationId)
        {
            return IsFrozen && locationId == MeritDataManager.PlayerPartyLocation;
        }

        /// <summary>进入冻结。fingerprint 为冻结前 tracked 快照（可为 null，内部重建）</summary>
        public static void EnterFreeze(FreezeReason reason, Dictionary<string, int> fingerprint, int currentDay)
        {
            _fingerprint = fingerprint ?? BuildTrackedFingerprint();
            FrozenTotal = _fingerprint.Values.Sum();
            Reason = reason;
            FrozenDay = currentDay;
            IsFrozen = true;
            MeritModSubModule.LogInfo(string.Format(
                "[冻结] 进入冻结({0})：指纹{1}种共{2}人，第{3}天",
                reason, _fingerprint.Count, FrozenTotal, currentDay));
        }

        /// <summary>解除冻结（DLC 精确挂钩 / 归还检测用）</summary>
        public static void ExitFreeze(string tag)
        {
            if (!IsFrozen) return;
            MeritModSubModule.LogInfo(string.Format(
                "[冻结] 解除冻结({0}/{1})，第{2}天", Reason, tag, MeritDataManager.GetCurrentDay()));
            Reset();
        }

        private static void Reset()
        {
            IsFrozen = false;
            Reason = FreezeReason.None;
            FrozenDay = -1;
            FrozenTotal = 0;
            _fingerprint.Clear();
        }

        /// <summary>
        /// 构建当前玩家部队 tracked 指纹（兵种 -&gt; 批次+存活老兵总数），供进入冻结前快照
        /// </summary>
        public static Dictionary<string, int> BuildTrackedFingerprint()
        {
            var fp = new Dictionary<string, int>();
            foreach (var b in MeritDataManager.Batches)
            {
                if (b.Count <= 0 || b.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                if (!fp.ContainsKey(b.TroopId)) fp[b.TroopId] = 0;
                fp[b.TroopId] += b.Count;
            }
            foreach (var v in MeritDataManager.Veterans)
            {
                if (!v.IsAlive || v.IsPromoted || v.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                string effectiveTroopId = MeritDataManager.GetEffectiveTroopId(v);
                if (string.IsNullOrEmpty(effectiveTroopId)) continue;
                if (!fp.ContainsKey(effectiveTroopId)) fp[effectiveTroopId] = 0;
                fp[effectiveTroopId] += 1;
            }
            return fp;
        }

        /// <summary>
        /// 非面板对账前评估（通用兜底）。playerActual 为【已过滤】的玩家实际兵种数量字典。
        /// 已冻结：检测归还 / 超时；未冻结：检测“整队清空”并自动冻结。
        /// </summary>
        public static void EvaluateBeforeReconcile(Dictionary<string, int> playerActual, int currentDay)
        {
            if (playerActual == null) return;

            if (IsFrozen)
            {
                // 超时兜底
                int timeout = Reason == FreezeReason.NavalDlc ? DlcFreezeTimeoutDays : GenericWipeTimeoutDays;
                if (FrozenDay >= 0 && currentDay - FrozenDay >= timeout)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[冻结] 冻结{0}天未归还，超时解除并按真实损失结算", currentDay - FrozenDay));
                    Reset();
                    return;
                }

                // 归还检测：指纹内兵种当前实际回归人数
                int returned = 0;
                foreach (var kv in _fingerprint)
                {
                    if (playerActual.ContainsKey(kv.Key)) returned += playerActual[kv.Key];
                }
                int actualTotal = playerActual.Values.Sum();
                if (FrozenTotal > 0 && actualTotal > 0 &&
                    returned >= (int)Math.Ceiling(FrozenTotal * ReturnRatio))
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[冻结] 检测到部队归还({0}/{1})，解除冻结", returned, FrozenTotal));
                    Reset();
                }
                return;
            }

            // 未冻结：不再做"整队清空=外部临时移走"的猜测式自动冻结。
            // 真实全队阵亡(>=2兵种归零)必须正常结算，旧逻辑会把它误判为换兵而冻结、吞掉阵亡。
            // 冻结一律走事件接口：由明确的剧情/DLC补丁(如 NavalStorylineFreezePatch)调 EnterFreeze/ExitFreeze，
            // 事件结束即回归；上面只保留"已冻结后的超时/归还"兜底解除，不会自行进入冻结。
        }

        // ── 存档（由 MeritCampaignBehavior 的外部 JSON 统一持久化） ──

        public static void SaveState(out bool isFrozen, out int reason, out int frozenDay,
            out Dictionary<string, int> fingerprint, out int frozenTotal)
        {
            isFrozen = IsFrozen;
            reason = (int)Reason;
            frozenDay = FrozenDay;
            fingerprint = new Dictionary<string, int>(_fingerprint);
            frozenTotal = FrozenTotal;
        }

        public static void LoadState(bool isFrozen, int reason, int frozenDay,
            Dictionary<string, int> fingerprint, int frozenTotal)
        {
            _fingerprint = fingerprint ?? new Dictionary<string, int>();
            FrozenTotal = frozenTotal;
            FrozenDay = frozenDay;
            Reason = isFrozen ? (FreezeReason)reason : FreezeReason.None;
            IsFrozen = isFrozen;
        }

        public static void Clear()
        {
            Reset();
        }
    }
}
