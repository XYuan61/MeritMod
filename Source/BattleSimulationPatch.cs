using System;
using System.Collections.Generic;
using HarmonyLib;
using MeritMod.Retainer;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 补丁BattleSimulation.SimulateBattle
    /// 在坐镇指挥/自动战斗开始时注入MeritBattleObserver，结束时统计侍从击杀数
    /// 参考ProwessMod BattleSimulationPatch
    /// 安全设计：用字典按BattleSimulation实例保存状态，避免递归/嵌套调用覆盖
    /// </summary>
    [HarmonyPatch(typeof(BattleSimulation), "SimulateBattle")]
    internal static class BattleSimulationPatch
    {
        // 按BattleSimulation实例保存原observer和我们的装饰器
        private static readonly Dictionary<BattleSimulation, IBattleObserver> _originalObservers
            = new Dictionary<BattleSimulation, IBattleObserver>();
        private static readonly Dictionary<BattleSimulation, MeritBattleObserver> _meritObservers
            = new Dictionary<BattleSimulation, MeritBattleObserver>();
        // 当前活跃的玩家坐镇（同一时间只有一场；用来冻结预览与清理模拟绑定）
        private static MapEvent _activeSimMapEvent;

        static void Prefix(BattleSimulation __instance)
        {
            try
            {
                // ⭐⭐ （坐镇受伤三次修·根因）：**这里才是坐镇真正的"开战瞬间"**。
                //   实测时间戳：本 Prefix 在 22:50:31.070 首次运行，而第一个战伤（挂起减员）在 22:50:31.110
                //   —— 比战伤还早 40 ms；而 `BeginBattle` 直到 22:50:42.174（结算时重建）才被调到。
                //   ⇒ 战前伤员快照只能在这里（或更早的 MapEventStarted）拍，放在 BeginBattle 里等于拍战后。
                //   `CapturePreBattleWounded` 本身幂等 ⇒ 连调多次（坐镇每回合一次）也只拍第一下。
                try
                {
                    MapEvent me = __instance.MapEvent;
                    if (me != null && me.IsPlayerMapEvent)
                        MeritDataManager.CapturePreBattleWounded("坐镇模拟");
                }
                catch (Exception cex) { MeritModSubModule.LogError("坐镇战前快照异常", cex); }

                // 亲兵坐镇强度/成长：进入一场新的玩家坐镇时做一次性准备（预览冻结、缓存失效、清上一场绑定）。
                // SimulateBattle 每轮都进 Prefix/Postfix，以上全部幂等。
                try
                {
                    MapEvent simMapEvent = __instance.MapEvent;
                    if (simMapEvent != null)
                    {
                        if (!ReferenceEquals(simMapEvent, _activeSimMapEvent))
                        {
                            _activeSimMapEvent = simMapEvent;
                            RetainerSimulationBinding.Clear();
                            RetainerCombatPower.InvalidatePoolCache();
                            RetainerGrowthPatches.InvalidateActiveCache();
                        }
                        RetainerDisplayEquipmentService.Suspend();
                    }
                }
                catch (Exception rsex) { MeritModSubModule.LogError("坐镇模拟亲兵准备异常", rsex); }

                // ⭐⭐  幂等（方案 A）：当前挂着的**已经是自己**时直接复用，不再新包一层。
                //   为什么必须幂等：`BattleSimulation.Tick` 的 `SimulationState.Skip` 分支是
                //     `while (!ShouldFinishSimulation()) SimulateBattle();`
                //   ⇒ **同一实例、同一帧内连调多次**；而 Postfix 在我们"让位给别人"时是不还原的
                //   （别人最后才收尾）⇒ 我们上一轮的装饰器会残留在 `BattleObserver` 上，
                //   不做幂等就会 M₃(M₂(M₁(O))) 逐轮嵌套：每层都多跑一次 `Hero.FindFirst` 全表搜索、
                //   各自重复记账（实测：一次跳过式坐镇 3 轮 ⇒ 3 层）。
                //   修完：嵌套最多 1 层（残留那层随 `BattleSimulation` 实例一起被丢弃）。
                IBattleObserver current = __instance.BattleObserver;
                MeritBattleObserver existing = current as MeritBattleObserver;
                if (existing != null)
                {
                    // 复用：还原目标取"被包的那个"（真正的原 observer），
                    // 这样"由我收尾"时能一路还原干净，而不是还原成我自己。
                    _originalObservers[__instance] = existing.Inner;
                    _meritObservers[__instance] = existing;
                    MeritDebug.Log("坐镇模拟", "BattleSimulation.Prefix: 复用已有 MeritBattleObserver（幂等命中，未重复包装）");
                    return;
                }

                // 保存当前实例的原observer
                IBattleObserver original = current;
                _originalObservers[__instance] = original;

                // 创建装饰器包装原observer，注入到当前实例
                MeritBattleObserver meritObserver = new MeritBattleObserver(original);
                _meritObservers[__instance] = meritObserver;
                __instance.BattleObserver = meritObserver;

                MeritDebug.Log("坐镇模拟", "BattleSimulation.Prefix: 已注入MeritBattleObserver（新包装）");
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("BattleSimulationPatch.Prefix异常", ex);
            }
        }

        static void Postfix(BattleSimulation __instance)
        {
            try
            {
                Dictionary<string, int> heroKills = null;

                // 从字典取出当前实例对应的装饰器，获取击杀数据
                if (_meritObservers.TryGetValue(__instance, out MeritBattleObserver meritObserver))
                {
                    heroKills = meritObserver.GetSessionHeroKills();
                    meritObserver.ClearSession();
                    // ⚠️ 这里**不** Remove —— 留到下面"条件还原"时还要拿它做比较，最后统一清
                }

                // 恢复当前实例的原observer
                if (_originalObservers.TryGetValue(__instance, out IBattleObserver original))
                {
                    // ⭐⭐  改为**条件还原**（跨 mod 共用挂点 ⇒ 工作区规范 §二 末条）：
                    //   只在"现在挂着的还是我那个装饰器"时才还原。
                    //   ⚠️ ProwessMod 在**同一个方法**上挂了同款补丁（同样是"保存 → 替换 → 还原"），
                    //   两边都无条件还原时，**先跑的那个会把后跑的那个的装饰器一起抹掉** ⇒ `BattleObserver` 残留
                    //   ⇒ 下一次坐镇会在"已被包过一层"的 observer 上再包一层（**嵌套累积 / 状态泄漏**），
                    //   而两边的击杀都照常结算 ⇒ 功能看着正常、只有状态在悄悄坏。
                    //   ⚠️ 本修法**不依赖执行顺序**（也就不用赌 Harmony 同优先级下 Postfix 的先后）。
                    MeritBattleObserver mine;
                    if (_meritObservers.TryGetValue(__instance, out mine)
                        && ReferenceEquals(__instance.BattleObserver, mine))
                    {
                        __instance.BattleObserver = original;
                        MeritDebug.Log("坐镇模拟", "BattleObserver 已还原（条件还原命中：当前挂着的就是我那个）");
                    }
                    else
                    {
                        MeritDebug.Log("坐镇模拟", "BattleObserver 暂不还原（当前挂着的不是我那个 ⇒ 让位给别人，不覆盖）");
                    }
                    _originalObservers.Remove(__instance);
                }
                _meritObservers.Remove(__instance);   // 兜底清理（无论有没有还原）

                // 坐镇战斗完整结算：遍历所有非玩家MapEvent，找到包含家族部队的战斗并结算
                SettleSettlementClanPartyBattles();

                // 将侍从击杀写入CurrentBattle（供ProcessBattleEnd统一处理）
                if (heroKills != null && heroKills.Count > 0)
                {
                    // 确保CurrentBattle存在
                    if (MeritDataManager.CurrentBattle == null)
                    {
                        MapEvent playerMapEvent = FindPlayerMapEvent();
                        if (playerMapEvent != null)
                        {
                            MeritDataManager.BeginBattle(playerMapEvent);
                            MeritDebug.Log("坐镇模拟", "Postfix: 战场数据已从MapEvent初始化");
                        }
                    }

                    if (MeritDataManager.CurrentBattle != null)
                    {
                        int total = 0;
                        foreach (var kv in heroKills)
                        {
                            if (kv.Value > 0)
                            {
                                MeritDataManager.CurrentBattle.AddHeroKill(kv.Key, kv.Value);
                                total += kv.Value;
                                MeritDebug.Log("坐镇侍从击杀", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                            }
                        }
                        MeritDebug.Log("坐镇模拟", string.Format("Postfix: 共{0}个侍从，总击杀{1}人", heroKills.Count, total));
                    }
                    else
                    {
                        MeritDebug.Log("坐镇模拟", "Postfix: CurrentBattle为null，无法写入侍从击杀");
                    }
                }

                // 亲兵坐镇收尾：整场结束（已有胜者/已终结）时恢复预览、清模拟绑定与缓存；每轮 Postfix 幂等。
                try
                {
                    MapEvent simEndEvent = __instance.MapEvent;
                    if (simEndEvent == null || simEndEvent.HasWinner || simEndEvent.IsFinalized || __instance.IsSimulationFinished)
                    {
                        RetainerDisplayEquipmentService.Resume();
                        RetainerSimulationBinding.Clear();
                        RetainerGrowthPatches.InvalidateActiveCache();
                        RetainerCombatPower.InvalidatePoolCache();
                        _activeSimMapEvent = null;
                    }
                }
                catch (Exception rex) { MeritModSubModule.LogError("坐镇模拟亲兵收尾异常", rex); }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("BattleSimulationPatch.Postfix异常", ex);
            }
        }

        /// <summary>
        /// 坐镇战斗完整结算：遍历所有进行中的非玩家MapEvent，找到包含玩家家族部队的战斗并调用ProcessAllClanPartyBattles。
        /// ProcessAllClanPartyBattles内部会逐支部队结算击杀/伤亡，并通过ProcessLeaderBattleStats给带队侍从加领兵记录。
        /// </summary>
        private static void SettleSettlementClanPartyBattles()
        {
            try
            {
                var mapEvents = Campaign.Current?.MapEventManager?.MapEvents;
                if (mapEvents == null) return;

                foreach (MapEvent mapEvent in mapEvents)
                {
                    if (mapEvent == null || mapEvent.IsPlayerMapEvent) continue;
                    // 检查该MapEvent是否包含玩家家族的部队（同伴/侍从带队）
                    bool hasClanParty = false;
                    var sides = new[] { mapEvent.AttackerSide, mapEvent.DefenderSide };
                    foreach (var side in sides)
                    {
                        if (side?.Parties == null) continue;
                        foreach (var mep in side.Parties)
                        {
                            MobileParty mp = mep?.Party?.MobileParty;
                            if (mp != null && MeritDataManager.IsPlayerClanLedParty(mp))
                            {
                                hasClanParty = true;
                                break;
                            }
                        }
                        if (hasClanParty) break;
                    }
                    if (!hasClanParty) continue;

                    MeritDebug.Log("坐镇模拟", string.Format("发现家族部队坐镇战斗: attacker={0}, defender={1}",
                        mapEvent.AttackerSide?.LeaderParty?.Name?.ToString() ?? "?",
                        mapEvent.DefenderSide?.LeaderParty?.Name?.ToString() ?? "?"));
                    MeritDataManager.ProcessAllClanPartyBattles(mapEvent, false);
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("SettleSettlementClanPartyBattles异常", ex);
            }
        }

        /// <summary>
        /// 从MapEventManager查找玩家参与的MapEvent
        /// </summary>
        private static MapEvent FindPlayerMapEvent()
        {
            var mapEvents = Campaign.Current?.MapEventManager?.MapEvents;
            if (mapEvents == null) return null;

            foreach (MapEvent mapEvent in mapEvents)
            {
                if (mapEvent.IsPlayerMapEvent && !mapEvent.IsFinalized)
                    return mapEvent;
            }
            return null;
        }
    }
}
