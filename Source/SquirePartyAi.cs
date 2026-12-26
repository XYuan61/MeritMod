using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.LinQuick;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// ⭐【侍从部队自建 AI —— 第一阶段：照抄原生，**不接**】
    ///
    /// <para>【这是干什么的】把原版 <c>MobilePartyAi</c> 的决策循环**搬一份过来**，
    /// 让侍从部队将来可以整支脱离原生 AI（`Harmony Prefix on MobilePartyAi.Tick`），
    /// 在抄来的这套骨架上加我们自己的优先级链。归纳 ⇒ `内部资料\侍从部队AI收编与指令合流_归纳.md` §B。</para>
    ///
    /// <para>【第一阶段纪律（务必先读）】
    ///   ① <b>本类没有任何调用点，也不准接</b> —— 现在它只是一个"可编译的原生副本"；
    ///      ⛔ 在 `MeritMobilePartyAIModel` / `SquireFollowPatches` 里引用它之前，先把未抄完的分支补齐；
    ///   ② <b>抄来的方法体尽量一字不改</b>，改过的每一处都用 `[抄改]` 标出来并写明理由
    ///      （否则将来没人分得清"这是原生的"还是"我们改的"）；
    ///   ③ <b>状态全部自己存</b>（见 <see cref="AiState"/>）—— 原生的 `_fleeingData` 等是 private 字段，
    ///      反射太脆；能公开读的（`AttackInitiative` / `AiBehaviorInteractable` / `DoNotMakeNewDecisions`）仍读原生。</para>
    ///
    /// <para>【源】`版本参考DLL\反编译源码\v1.4\…\TaleWorlds.CampaignSystem.Party\MobilePartyAi.cs`（v1.4.8 基线，1669 行）。
    /// 抄录进度见本类末尾的清单。</para>
    ///
    /// <para>⛔【别在这里做的事】不要改判定阈值、不要加业务分支（巡逻/烧村/斩首都不属于本类）——
    ///   那些属于第二阶段往"链头"插的东西；本类只负责**原生的通用能力**（进村 / 跟随 / 围城 / 逃跑 / 守城 / 绕行 / 找陆点）。</para>
    /// </summary>
    /// <summary>
    /// ⭐【决策所有权】这条决策是**谁写的** —— 不是"谁执行的"。
    ///
    /// <para>【为什么要有这个区分】本类整份照抄自原生 `MobilePartyAi`。照抄之后它**就是我们的代码**了：
    ///   我们能改、该改、也承担它出问题的责任。⛔ 不许再有"这是原生的、别动"这种说法 ——
    ///   那是把责任推给一个我们并不调用的实现。</para>
    ///
    /// <para>但这个区分**必须留着**，因为两类规则的"改动风险"完全不同：</para>
    /// <list type="bullet">
    ///   <item><see cref="Ported"/>：照抄来的原生行为基线。改它 = **偏离原生**，行为差异要能解释；
    ///     原生那套经过百万玩家验证，我们改之前先问"真的必须改吗"。</item>
    ///   <item><see cref="Ours"/>：我们自己发明的业务规则（指令、战损龟缩、领地清剿…）。
    ///     改它 = 改我们自己的产品，只要口径一致即可。</item>
    /// </list>
    ///
    /// <para>【怎么用】决策出口（`GetBehaviors` 的每个 return 点）标注来源，日志里一并打出来。
    ///   排查时一眼能看出"这一帧是原生基线在动，还是我们的规则在动"。</para>
    /// </summary>
    public enum AiDecisionSource
    {
        /// <summary>我们发明/改写过的业务规则（指令行为、战损龟缩、领地清剿…）。</summary>
        Ours = 0,
        /// <summary>照抄自原生 `MobilePartyAi` 的行为基线（进村 / 跟随 / 围城 / 逃跑 / 守城 / 巡逻 / 绕行 / 找陆点）。
        /// ⚠️ 它**同样是我们的代码**，可改；只是改之前要清楚自己正在偏离原生。</summary>
        Ported = 1,
    }

    internal static class SquirePartyAi
    {
        /// <summary>
        /// 原 `MobilePartyAi` 私有字段的替身。**只放"我们确实需要跨帧记住"的东西**，别当成垃圾袋。
        /// 原字段对照：`_fleeingData`（33）/ `_attackInitiative`（13）/ `_avoidInitiative`（14）/
        /// `_initiativeRestoreTime`（15）/ `_nextAiCheckTime`（18）/ `DefaultBehaviorNeedsUpdate`（19）/ `_isDisabled`（2）。
        /// </summary>
        internal sealed class AiState
        {
            /// <summary>⇄ 原生 `_nextAiCheckTime`（下次重新决策的时刻，节流用）。</summary>
            public CampaignTime NextAiCheckTime;

            // ⚠️ 原生的 `_attackInitiative` / `_avoidInitiative` / `_initiativeRestoreTime` **不在这里存**：
            //   那三个都有 public 属性（`MobilePartyAi.AttackInitiative` / `.AvoidInitiative`，
            //   过期的判断在属性内部自己做）⇒ 直接读原生的即可，自己再存一份就是两份真源。

            /// <summary>⇄ 原生 `DefaultBehaviorNeedsUpdate`（默认行为需要重评）。</summary>
            public bool DefaultBehaviorNeedsUpdate;

            /// <summary>⇄ 原生 `IsAlerted`（`MobilePartyAi` 上只有 public getter，setter 是 private ⇒ 自己存）。</summary>
            public bool IsAlerted;

            /// <summary>⇄ 原生 `_fleeingData`。**类型是公开的** `MobilePartyAi.FleeingData`，所以直接 new 一个。</summary>
            public MobilePartyAi.FleeingData Fleeing = new MobilePartyAi.FleeingData();
        }

        // 按部队 StringId 存（不随档：第一阶段的临时态；接入后要评估哪些必须进存档）
        private static readonly Dictionary<string, AiState> _states = new Dictionary<string, AiState>();

        /// <summary>累计接管次数（判据用：这个数在涨 = 侍从部队确实走的是自建链，不是原生）。</summary>
        private static int _decideCount;

        /// <summary>累计接管次数（只读，供诊断/日志）。</summary>
        internal static int DecideCount { get { return _decideCount; } }

        /// <summary>取（必要时新建）该部队的 AI 状态。</summary>
        internal static AiState GetState(MobileParty party)
        {
            if (party == null) return null;
            string id;
            try { id = party.StringId; } catch { return null; }
            if (string.IsNullOrEmpty(id)) return null;
            AiState st;
            if (!_states.TryGetValue(id, out st))
            {
                st = new AiState();
                _states[id] = st;
            }
            return st;
        }

        /// <summary>换档 / 退出战役时清空（静态缓存必须按 `Campaign.Current` 换档清理，见工作区规范 §五）。</summary>
        internal static void Clear()
        {
            _states.Clear();
        }

        /// <summary>丢掉某支部队的运行时状态（部队被毁 / 换了模式时用）。</summary>
        internal static void Reset(MobileParty party)
        {
            if (party == null) return;
            try { _states.Remove(party.StringId); } catch { }
        }

        // ───────────────────────────── ⓪ 对外唯一入口 ─────────────────────────────

        /// <summary>
        /// ⭐【对外唯一入口】让自建链给这支部队做一次决策。
        ///
        /// <para>返回 <c>true</c> = 已给出决策（调用方**必须**跳过原生 `MobilePartyAi.GetBehaviors`）；</para>
        /// <para>返回 <c>false</c> = 拿不到决策（异常 / 没状态 / 功能关了）⇒ 调用方放行原生，部队不会被卡死。</para>
        ///
        /// <para>⚠️ 本方法**只输出三元组，不落地** —— 落地由原生的 `MobilePartyAi.TickInternal`
        /// 在拿到 `GetBehaviors` 的 out 参数后调 `SetAiBehavior` 完成（我们 patch 的正是 `GetBehaviors`，
        /// 所以那一步天然还在）。⛔ 别在这里再调 `SetMove*`，否则同一帧设两次。</para>
        /// </summary>
        internal static bool TryDecide(MobileParty party, out AiBehavior best, out IInteractablePoint obj, out CampaignVec2 point)
        {
            best = AiBehavior.Hold;
            obj = null;
            point = party != null ? party.Position : CampaignVec2.Zero;
            if (party == null) return false;
            if (!MeritModSettings.SquireSystemOn) return false;

            AiState st = GetState(party);
            if (st == null) return false;

            try
            {
                AiDecisionSource source;
                GetBehaviors(party, st, out best, out obj, out point, out source);
                _decideCount++;
                if ((_decideCount % 300) == 1)
                {
                    Vec2 p = point.ToVec2();
                    MeritDebug.Log("侍从AI", string.Format(
                        "[自建AI] 已接管决策：{0}｜{1}｜来源 {2}｜目标点 {3:F1},{4:F1}｜累计 {5} 次",
                        party.Name, best, source == AiDecisionSource.Ours ? "我们" : "原生基线",
                        p.x, p.y, _decideCount));
                }
                return true;
            }
            catch (Exception ex)
            {
                // 自建链出异常 ⇒ 放行原生。⛔ 绝不在这里吞掉后返回 true —— 那会让部队"拿到一个瞎决策"。
                MeritModSubModule.LogError("SquirePartyAi.TryDecide异常（已放行原生）", ex);
                return false;
            }
        }

        // ───────────────────────────── ① Tick（照抄 MobilePartyAi.cs:311-333）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.Tick(float dt)`：**只做节流**，真正的决策在 <see cref="TickInternal"/>。
        ///
        /// <para>【为什么连节流一起抄】这一段决定了"多久重新决策一次"，里面有一串**按处境打折的倍率**
        /// （追玩家 ×0.5、逃跑 ×0.75、海寇追玩家 ×5/×10、双向被堵 ×15、围城中 ×2）。
        /// 自己另发明一套 = 行为节奏与原生不一致，而这类差异极难在日志里看出来。</para>
        /// </summary>
        internal static void Tick(MobileParty party, float dt)
        {
            if (party == null) return;
            AiState st = GetState(party);
            if (st == null) return;

            if (st.DefaultBehaviorNeedsUpdate)
            {
                st.NextAiCheckTime = CampaignTime.Now;
                st.DefaultBehaviorNeedsUpdate = false;
            }
            if (st.NextAiCheckTime.IsFuture) return;

            TickInternal(party, st);

            float num = Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval * (0.6f + 0.1f * MBRandom.RandomFloat);
            num *= ((party.ShortTermTargetParty == MobileParty.MainParty && party.ShortTermBehavior == AiBehavior.EngageParty) ? 0.5f : 1f);
            if (party.IsFleeing())
            {
                num *= ((party.ShortTermTargetParty == MobileParty.MainParty) ? 0.5f : 0.75f);
                num *= ((!party.IsBandit) ? 1f : ((party.ShortTermTargetParty == MobileParty.MainParty) ? 5f : 10f));
                num *= ((!party.IsBandit && st.Fleeing.CcwFleeDirectionIsBlocked && st.Fleeing.CwFleeDirectionIsBlocked) ? 15f : 1f);
            }
            num *= ((party.SiegeEvent != null) ? 2f : 1f);
            long valueInSeconds = (long)(num * (float)CampaignTime.MinutesInHour * (float)CampaignTime.SecondsInMinute);
            st.NextAiCheckTime = CampaignTime.Now + CampaignTime.Seconds(valueInSeconds);
        }

        // ───────────────────────────── ② TickInternal（照抄 MobilePartyAi.cs:427-449）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.TickInternal()`：三条闸（战斗中 / 不活跃 / 军团附属）+ 一次决策。
        /// ⚠️ **军团附属那条闸必须保留**：军团长带的人不自己决策，否则军团里每支队都会跟军团长抢方向。
        /// </summary>
        private static void TickInternal(MobileParty party, AiState st)
        {
            if (party.MapEvent != null || !party.IsActive) return;

            // [抄改] 原生的判断是 `_mobileParty == MobileParty.MainParty`；侍从部队永远不会是主队 ⇒ 省略。
            //   保留注释是为了将来万一有人拿本类去接别的部队。

            if (party.Ai.IsDisabled)
            {
                // [抄改] 原生 `EnableAgainAtHourIsPast()` 读的是私有属性 `_enableAgainAtHour`；
                //   这里用公开的 `IsDisabled` + 时间到期由原生自己处理（我们不自建 enable 时钟）。
                return;
            }

            // ⚠️ 军团附属闸（照抄，别删）
            if (party.Army != null && party.Army.LeaderParty.AttachedParties.Contains(party)) return;

            AiBehavior bestAiBehavior;
            IInteractablePoint behaviorObject;
            CampaignVec2 bestTargetPoint;
            AiDecisionSource source;
            GetBehaviors(party, st, out bestAiBehavior, out behaviorObject, out bestTargetPoint, out source);

            // [抄改] 原生在这里调 `SetAiBehavior(...)`（private）。
            //   我们**不在这里落地**：第一阶段不接；第二阶段由一个统一的"落地"函数把三元组交给
            //   `party.SetMoveXxx(...)`（public 那一套）。⚠️ 别在这里直接调 `SetShortTermBehavior`（internal，够不着）。
        }

        // ───────────────────────────── ③ GetBehaviors（照抄 MobilePartyAi.cs:477-649）─────────────────────────────

        /// <summary>
        /// 照抄原生 `MobilePartyAi.GetBehaviors(...)` —— **唯一决策出口**。
        ///
        /// <para>结构：① 先问 `MobilePartyAIModel.GetBestInitiativeBehavior` 要主动性建议（原生评分）；
        /// ② 再按 `AiBehavior` 分发到各分支；③ 最后统一算 `behaviorObject`。</para>
        ///
        /// <para>⚠️ 第二阶段我们的优先级链要插在 **①之前**（先看我们的指令，再落到 ①）。
        /// 现在保持原样，是为了"抄"这一步可验证。</para>
        /// </summary>
        private static void GetBehaviors(MobileParty party, AiState st,
            out AiBehavior bestAiBehavior, out IInteractablePoint behaviorObject, out CampaignVec2 bestTargetPoint,
            out AiDecisionSource source)
        {
            // ⭐ 默认 = Ported：本方法主体是照抄来的原生行为基线。
            //   下面链头一旦接管，会把 source 改成 Ours。
            source = AiDecisionSource.Ported;
            behaviorObject = null;
            bestAiBehavior = party.DefaultBehavior;
            bestTargetPoint = party.TargetPosition;
            behaviorObject = null;

            // ══════════════════════════════════════════════════════════════════
            // ①【链头 · Ours】我们的指令层
            // ──────────────────────────────────────────────────────────────────
            // 这是**唯一**一处把「指令 / 战损龟缩 / 募兵 / 领地清剿」接进决策的地方。
            // 它返回 `null` = 本帧没接管 ⇒ 落到下面的链尾（照抄来的原生逻辑）。
            //
            // ⚠️ 为什么把整段 `DirectIndependentParty` 原样留在一个方法里、而不在这里摊开：
            //   摊开会把「三层混在一条 if 链里」的问题复制到本类，等于换个地方继续割裂。
            //   下一步（拆四层）单独做，见 `内部资料\指令层梳理_三大类型.md` §五。
            //
            // ⚠️ 顺序铁律仍由 `DirectIndependentParty` 内部保证（龟缩/募兵避敌必须在自动募兵之前），
            //   别在这里提前插手。
            try
            {
                SquireInfo cmdInfo = SquireManager.GetSquireByHero(party.LeaderHero);
                if (cmdInfo != null)
                {
                    SquirePartyBrain.AiDirective cmd = SquirePartyBrain.DirectIndependentParty(party, cmdInfo);
                    if (cmd != null)
                    {
                        bestAiBehavior = cmd.Behavior;
                        behaviorObject = cmd.Object;
                        // ⚠️ 指令层给的 Point 为 Zero 时**不要覆盖**：保留原生初值 `party.TargetPosition`。
                        //    （GoToSettlement 若把 BehaviorTarget 设成 (0,0)，原生会朝地图原点直线走 ——
                        //     真机拍到的"直线"根因。指令层内部已改成传真实据点，这里是双保险。）
                        if (cmd.Point.IsNonZero()) bestTargetPoint = cmd.Point;
                        else if (cmd.Behavior == AiBehavior.GoToSettlement)
                        {
                            // ★永久自检★：GoToSettlement 却没给点 ⇒ 原生会把 BehaviorTarget 设成 (0,0)、
                            //   部队朝地图原点直线走（真机事故）。这里必须喊出来，别再靠翻日志找。
                            MeritDebug.LogPermanent("侍从AI", string.Format(
                                "★指令层零目标点★ {0} 给了 GoToSettlement 但 Point=(0,0) ⇒ 已改用原生 TargetPosition 兜底；请修指令层那一处",
                                party.Name));
                        }
                        source = AiDecisionSource.Ours;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // 指令层出异常 ⇒ 落到链尾原生逻辑。⛔ 绝不在这里吞掉后编一个决策出来。
                MeritModSubModule.LogError("SquirePartyAi 链头（指令层）异常，已落到链尾原生", ex);
                source = AiDecisionSource.Ported;
                behaviorObject = null;
                bestAiBehavior = party.DefaultBehavior;
                bestTargetPoint = party.TargetPosition;
            }
            MobileParty mobileParty = party.TargetParty ?? party.ShortTermTargetParty;
            bestTargetPoint = party.TargetPosition;
            Vec2 averageEnemyVec = new Vec2(0f, 0f);

            if (Campaign.Current.GameStarted && Campaign.Current.Models.MobilePartyAIModel.ShouldPartyCheckInitiativeBehavior(party))
            {
                AiBehavior bestInitiativeBehavior;
                MobileParty bestInitiativeTargetParty;
                float bestInitiativeBehaviorScore;
                Campaign.Current.Models.MobilePartyAIModel.GetBestInitiativeBehavior(party,
                    out bestInitiativeBehavior, out bestInitiativeTargetParty,
                    out bestInitiativeBehaviorScore, out averageEnemyVec);

                if (!party.Ai.DoNotMakeNewDecisions
                    || (bestInitiativeTargetParty != null && party.TargetSettlement != null
                        && ((bestInitiativeTargetParty.MapEvent != null
                             && bestInitiativeTargetParty.MapEvent.MapEventSettlement == party.TargetSettlement)
                            || bestInitiativeTargetParty.BesiegedSettlement == party.TargetSettlement)))
                {
                    if (bestInitiativeBehaviorScore > 1f
                        && (party.DefaultBehavior != AiBehavior.DefendSettlement
                            || bestInitiativeTargetParty != party.TargetSettlement.LastAttackerParty))
                    {
                        bestAiBehavior = bestInitiativeBehavior;
                        mobileParty = bestInitiativeTargetParty;
                        if (bestInitiativeBehavior == AiBehavior.EngageParty
                            && bestInitiativeTargetParty.IsCurrentlyAtSea != party.IsCurrentlyAtSea
                            && !party.IsTransitionInProgress)
                        {
                            party.StartTransitionNextFrameToExitFromPort = true;
                        }
                    }
                    else if (MobileParty.IsFleeBehavior(bestInitiativeBehavior)
                             && MobileParty.IsFleeBehavior(party.ShortTermBehavior))
                    {
                        // [抄改] 原生读的是私有字段 `_lastCalculatedSpeed`，这里用公开的 `party.Speed`
                        //   （语义相同；`Speed` 会走模型计算，本分支极少命中，代价可接受）。
                        float num = party.AiBehaviorTarget.DistanceSquared(party.Position);
                        float lastCalculatedSpeed = party.Speed;
                        if (num >= lastCalculatedSpeed * lastCalculatedSpeed
                                   * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval
                                   * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval)
                        {
                            bestAiBehavior = party.ShortTermBehavior;
                            mobileParty = ((party.ShortTermBehavior != AiBehavior.FleeToGate)
                                ? (party.ShortTermTargetParty ?? bestInitiativeTargetParty)
                                : (party.TargetParty ?? bestInitiativeTargetParty));
                        }
                    }
                    if (MobileParty.IsFleeBehavior(party.ShortTermBehavior) && !MobileParty.IsFleeBehavior(bestAiBehavior))
                    {
                        st.Fleeing.Clear();
                    }
                    if (bestInitiativeBehavior == AiBehavior.DefendSettlement
                        && bestInitiativeTargetParty.DefaultBehavior == AiBehavior.DefendSettlement
                        && bestInitiativeTargetParty.MapEvent != null)
                    {
                        bestAiBehavior = AiBehavior.EngageParty;
                        mobileParty = bestInitiativeTargetParty.ShortTermTargetParty;
                    }
                }
            }

            st.IsAlerted = false;
            AiBehavior shortTermBehavior = bestAiBehavior;
            CampaignVec2 shortTermTargetPoint = bestTargetPoint;
            Settlement shortTermTargetSettlement = party.TargetSettlement;
            MobileParty shortTermTargetParty = mobileParty;

            switch (bestAiBehavior)
            {
                case AiBehavior.GoAroundParty:
                    shortTermTargetParty = party.TargetParty;
                    if (!TryGetGoAroundPartyBehavior(party, party.TargetParty, out shortTermBehavior, out shortTermTargetPoint))
                    {
                        shortTermBehavior = bestAiBehavior;     // 未抄：保持原样（本阶段不会被调用）
                    }
                    break;

                case AiBehavior.EngageParty:
                    shortTermTargetPoint = shortTermTargetParty.Position;
                    if (shortTermTargetParty.SiegeEvent != null && party.IsCurrentlyAtSea && party.IsTargetingPort)
                    {
                        shortTermTargetPoint = shortTermTargetSettlement.PortPosition;
                        shortTermBehavior = AiBehavior.GoToSettlement;
                        // [抄改] 原生这里 `party.SetShortTermBehavior(GoToSettlement, ...BesiegedSettlement.Party)`
                        //   —— `SetShortTermBehavior` 是 internal，我们够不着；改由第二阶段的"统一落地"负责。
                    }
                    else
                    {
                        // [抄改] 同上：原生的 `SetShortTermBehavior(EngageParty, ...)` 省略，落地交给调用方。
                    }
                    break;

                case AiBehavior.PatrolAroundPoint:
                {
                    bool forceUpdate = party.ShortTermBehavior == AiBehavior.FleeToPoint
                        || (!party.IsTransitionInProgress && shortTermTargetPoint.IsOnLand == party.IsCurrentlyAtSea)
                        || party.TargetPosition == party.MoveTargetPoint;
                    bool ok = shortTermTargetPoint.IsOnLand
                        ? TryGetLandPatrolBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint, party.TargetPosition, forceUpdate)
                        : TryGetNavalPatrolBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint, party.TargetPosition, forceUpdate);
                    if (!ok) shortTermBehavior = bestAiBehavior;   // 未抄：保持原样
                    shortTermTargetParty = null;
                    break;
                }

                case AiBehavior.FleeToPoint:
                case AiBehavior.FleeToGate:
                case AiBehavior.FleeToParty:
                    st.IsAlerted = true;
                    if (!TryGetFleeBehavior(party, st, out shortTermBehavior, out shortTermTargetPoint,
                            ref shortTermTargetSettlement, mobileParty, averageEnemyVec))
                    {
                        shortTermBehavior = bestAiBehavior;     // 未抄：保持原样
                        shortTermTargetPoint = bestTargetPoint;
                    }
                    break;

                case AiBehavior.EscortParty:
                    GetFollowBehavior(party, st, ref shortTermBehavior, ref shortTermTargetSettlement, mobileParty, out shortTermTargetPoint);
                    break;

                case AiBehavior.BesiegeSettlement:
                    if (!party.IsMainParty)
                    {
                        GetBesiegeBehavior(party, out shortTermBehavior, out shortTermTargetPoint, out shortTermTargetSettlement);
                    }
                    break;

                case AiBehavior.GoToSettlement:
                    if (party.CurrentSettlement == party.TargetSettlement)
                    {
                        GetInSettlementBehavior(party, ref shortTermBehavior, ref shortTermTargetParty);
                        shortTermTargetPoint = shortTermTargetParty != null ? shortTermTargetParty.Position : party.Position;
                    }
                    break;

                case AiBehavior.DefendSettlement:
                {
                    Settlement targetSettlement = party.TargetSettlement;
                    if (targetSettlement == null) targetSettlement = mobileParty.TargetSettlement;
                    if (targetSettlement.LastAttackerParty != null && targetSettlement.LastAttackerParty.IsActive)
                    {
                        if (!TryGetDefendSettlementBehavior(party, st, targetSettlement, out shortTermBehavior,
                                out shortTermTargetPoint, out shortTermTargetParty))
                        {
                            shortTermBehavior = bestAiBehavior;   // 未抄：保持原样
                        }
                        break;
                    }
                    shortTermBehavior = AiBehavior.GoToPoint;
                    shortTermTargetPoint = ((party.IsCurrentlyAtSea && targetSettlement.HasPort)
                        ? targetSettlement.PortPosition
                        : targetSettlement.GatePosition);
                    break;
                }

                case AiBehavior.MoveToNearestLandOrPort:
                    if (!TryGetBestMoveToNearestLandBehavior(party, out shortTermBehavior, out shortTermTargetPoint, out shortTermTargetSettlement))
                    {
                        shortTermBehavior = bestAiBehavior;       // 未抄：保持原样
                    }
                    break;
            }

            bestAiBehavior = shortTermBehavior;
            bestTargetPoint = shortTermTargetPoint;
            if (shortTermTargetParty != null) mobileParty = shortTermTargetParty;

            // ── 统一算 behaviorObject（照抄 MobilePartyAi.cs:606-648）──
            if (bestAiBehavior == AiBehavior.GoToSettlement || bestAiBehavior == AiBehavior.RaidSettlement
                || bestAiBehavior == AiBehavior.AssaultSettlement || bestAiBehavior == AiBehavior.BesiegeSettlement
                || (bestAiBehavior == AiBehavior.DefendSettlement && mobileParty == null))
            {
                behaviorObject = (shortTermTargetSettlement != null)
                    ? shortTermTargetSettlement.Party
                    : party.TargetSettlement.Party;
            }
            else if (bestAiBehavior == AiBehavior.EngageParty || bestAiBehavior == AiBehavior.FleeToParty
                     || bestAiBehavior == AiBehavior.GoAroundParty || bestAiBehavior == AiBehavior.EscortParty
                     || bestAiBehavior == AiBehavior.JoinParty || bestAiBehavior == AiBehavior.FleeToPoint
                     || (bestAiBehavior == AiBehavior.DefendSettlement && mobileParty != null))
            {
                behaviorObject = mobileParty != null ? mobileParty.Party : null;
            }
            else if (bestAiBehavior == AiBehavior.FleeToGate)
            {
                behaviorObject = shortTermTargetSettlement != null
                    ? shortTermTargetSettlement.Party
                    : party.ShortTermTargetSettlement.Party;
            }
            else if (bestAiBehavior == AiBehavior.MoveToNearestLandOrPort)
            {
                behaviorObject = party.Ai.AiBehaviorInteractable;
            }
            else if (bestAiBehavior == AiBehavior.Hold || bestAiBehavior == AiBehavior.None)
            {
                behaviorObject = null;
            }
            else if (bestAiBehavior == AiBehavior.GoToPoint)
            {
                behaviorObject = (shortTermTargetParty == null)
                    ? party.Ai.AiBehaviorInteractable
                    : (IInteractablePoint)shortTermTargetParty.Party;
            }
            else if (bestAiBehavior == AiBehavior.DoOperation)
            {
                // [抄改] 原生在这里 `Debug.FailedAssert`，我们只留空（该行为本 mod 不产生）
                behaviorObject = null;
            }
            else
            {
                behaviorObject = party.Ai.AiBehaviorInteractable;
            }
        }

        // ───────────────────────────── ④ 已抄的分支 ─────────────────────────────

        /// <summary>照抄原生 `GetInSettlementBehavior`（MobilePartyAi.cs:651-663）：在村里遭遇战 ⇒ 打。</summary>
        private static void GetInSettlementBehavior(MobileParty party, ref AiBehavior shortTermBehavior, ref MobileParty shortTermTargetParty)
        {
            shortTermTargetParty = null;
            if (party.MapEvent == null) return;
            MobileParty attackerLeader = party.MapEvent.AttackerSide.LeaderParty.MobileParty;
            if (FactionManager.IsAtWarAgainstFaction(attackerLeader.MapFaction, party.MapFaction))
            {
                shortTermBehavior = AiBehavior.EngageParty;
                shortTermTargetParty = attackerLeader;
            }
        }

        /// <summary>照抄原生 `GetFollowBehavior`（MobilePartyAi.cs:665-708）：护送某支队伍。</summary>
        private static void GetFollowBehavior(MobileParty party, AiState st, ref AiBehavior shortTermBehavior,
            ref Settlement shortTermTargetSettlement, MobileParty followedParty, out CampaignVec2 shortTermTargetPoint)
        {
            shortTermBehavior = AiBehavior.EscortParty;
            if (followedParty == null || !followedParty.IsActive)
            {
                shortTermBehavior = AiBehavior.Hold;
                shortTermTargetPoint = party.Position;
                return;
            }
            if (followedParty.CurrentSettlement != null)
            {
                shortTermBehavior = AiBehavior.GoToSettlement;
                shortTermTargetSettlement = followedParty.CurrentSettlement;
                shortTermTargetPoint = party.IsTargetingPort
                    ? followedParty.CurrentSettlement.PortPosition
                    : followedParty.CurrentSettlement.GatePosition;
                return;
            }
            shortTermTargetPoint = followedParty.Position;
            if (followedParty.IsCurrentlyAtSea && !party.HasNavalNavigationCapability)
            {
                CampaignVec2 moveTargetPoint = party.MoveTargetPoint;
                if (DistanceHelper.FindClosestDistanceFromMobilePartyToPoint(party, moveTargetPoint, party.NavigationCapability) > Campaign.MapDiagonal)
                {
                    shortTermBehavior = AiBehavior.Hold;
                    shortTermTargetPoint = party.Position;
                }
                else
                {
                    shortTermBehavior = AiBehavior.GoToPoint;
                    shortTermTargetPoint = party.MoveTargetPoint;
                }
            }
            else
            {
                shortTermBehavior = AiBehavior.GoToPoint;
                if (party.IsTransitionInProgress
                    && ((party.IsCurrentlyAtSea && !followedParty.IsCurrentlyAtSea && party.HasLandNavigationCapability)
                        || (!party.IsCurrentlyAtSea && followedParty.IsCurrentlyAtSea && party.HasNavalNavigationCapability)))
                {
                    shortTermTargetPoint = party.EndPositionForNavigationTransition;
                }
                else
                {
                    shortTermTargetPoint = followedParty.Position;
                }
            }
        }

        /// <summary>照抄原生 `GetBesiegeBehavior`（MobilePartyAi.cs:710-736）：围城三态（可攻 / 围住了 / 过去）。</summary>
        private static void GetBesiegeBehavior(MobileParty party, out AiBehavior shortTermBehavior,
            out CampaignVec2 shortTermTargetPoint, out Settlement shortTermTargetSettlement)
        {
            if (party.TargetSettlement != null)
            {
                if (party.TargetSettlement.SiegeEvent != null
                    && party.TargetSettlement.SiegeEvent.BesiegerCamp.LeaderParty == party
                    && party.TargetSettlement.SiegeEvent.BesiegerCamp.IsReadyToBesiege)
                {
                    shortTermTargetSettlement = party.TargetSettlement;
                    shortTermBehavior = AiBehavior.AssaultSettlement;
                }
                else if (party.BesiegedSettlement == party.TargetSettlement)
                {
                    shortTermTargetSettlement = null;
                    shortTermBehavior = AiBehavior.Hold;
                }
                else
                {
                    shortTermTargetSettlement = party.TargetSettlement;
                    shortTermBehavior = AiBehavior.GoToSettlement;
                }
            }
            else
            {
                shortTermTargetSettlement = null;
                shortTermBehavior = AiBehavior.GoToPoint;
            }
            shortTermTargetPoint = party.TargetSettlement.GatePosition;
        }

        // ───────────────────────────── ⑤ 原生分支（全部已抄）─────────────────────────────
        // 收尾：逃跑 / 陆地巡逻 / 海上巡逻 / 守城 / 绕行 / 找最近陆点 **六个分支全部照抄完毕**，
        // 桩已全部替换。返回 bool 的保留 `Try` 前缀只是沿用旧签名（现在恒为 true），
        // ⚠️ 别据此以为"可能失败而让位"—— 真正的让位逻辑在第二阶段由优先级链决定。

        /// <summary>
        /// 照抄原生 `GetFleeBehavior`（MobilePartyAi.cs:738-802）：**逃跑决策**。
        /// 三层：① 在村里且追兵不在同一村 ⇒ 直接进村躲；② 目标是敌人正在打的据点 ⇒ 原地逃；
        /// ③ 否则真算逃跑点（<see cref="CalculateFleePosition"/>），并对领主/商队/村民追加
        /// 「就近投靠友军」「就近投靠据点」两条保命选项。
        /// </summary>
        private static bool TryGetFleeBehavior(MobileParty party, AiState st, out AiBehavior fleeBehaviorInternal,
            out CampaignVec2 fleeTargetPoint, ref Settlement fleeTargetSettlement, MobileParty partyToFleeFrom, Vec2 avarageEnemyVec)
        {
            fleeBehaviorInternal = party.ShortTermBehavior;
            fleeTargetPoint = party.Position;

            if (party.CurrentSettlement != null
                && (partyToFleeFrom == null || partyToFleeFrom.CurrentSettlement != party.CurrentSettlement))
            {
                fleeBehaviorInternal = AiBehavior.GoToSettlement;
                fleeTargetSettlement = party.CurrentSettlement;
                fleeTargetPoint = party.IsCurrentlyAtSea ? fleeTargetSettlement.PortPosition : fleeTargetSettlement.GatePosition;
            }
            else if (partyToFleeFrom != null && party.DefaultBehavior == AiBehavior.GoToSettlement
                     && ((partyToFleeFrom.MapEvent != null && partyToFleeFrom.MapEvent.MapEventSettlement == party.TargetSettlement)
                         || partyToFleeFrom.BesiegedSettlement == party.TargetSettlement))
            {
                fleeBehaviorInternal = AiBehavior.FleeToPoint;
                fleeTargetPoint = party.Position;
            }
            else
            {
                fleeBehaviorInternal = AiBehavior.FleeToPoint;
                fleeTargetPoint = party.Position;
                if (partyToFleeFrom != null && party.DefaultBehavior == AiBehavior.PatrolAroundPoint
                    && partyToFleeFrom.Position.DistanceSquared(party.TargetPosition.ToVec2()) < 4f)
                {
                    if (partyToFleeFrom.IsMoving || partyToFleeFrom.IsGarrison)
                    {
                        if (!party.TargetPosition.IsOnLand)
                        {
                            TryGetNavalPatrolBehavior(party, st, out fleeBehaviorInternal, out fleeTargetPoint, party.TargetPosition, forceUpdate: true);
                        }
                        else
                        {
                            TryGetLandPatrolBehavior(party, st, out fleeBehaviorInternal, out fleeTargetPoint, party.TargetPosition, forceUpdate: true);
                        }
                    }
                    else
                    {
                        fleeBehaviorInternal = AiBehavior.Hold;
                        fleeTargetPoint = party.Position;
                    }
                }
                else
                {
                    CalculateFleePosition(party, st, out fleeTargetPoint, partyToFleeFrom, avarageEnemyVec);
                }
            }

            Vec2 fleeDirection = fleeTargetPoint.ToVec2() - party.Position.ToVec2();
            fleeDirection.Normalize();
            bool isCivilian = party.IsLordParty || party.IsCaravan || party.IsVillager;
            if (partyToFleeFrom != null && isCivilian)
            {
                MobileParty nearby = GetNearbyPartyToFlee(party, partyToFleeFrom, fleeDirection);
                if (nearby != null)
                {
                    fleeBehaviorInternal = AiBehavior.FleeToParty;
                    fleeTargetPoint = nearby.Position;
                }
            }
            if (isCivilian && party.MapFaction.IsKingdomFaction && partyToFleeFrom != null
                && partyToFleeFrom.MapEvent == null && partyToFleeFrom.SiegeEvent == null)
            {
                Settlement fleeSettlement;
                CampaignVec2 targetPoint;
                AiBehavior aiBehavior;
                GetBehaviorForNearbySettlementToFlee(party, partyToFleeFrom, fleeDirection,
                    out fleeSettlement, out targetPoint, out aiBehavior);
                if (fleeSettlement != null)
                {
                    fleeBehaviorInternal = aiBehavior;
                    fleeTargetSettlement = fleeSettlement;
                    fleeTargetPoint = targetPoint;
                    st.Fleeing.CcwFleeDirectionIsBlocked = true;
                    st.Fleeing.CwFleeDirectionIsBlocked = true;
                }
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `CalculateFleePosition`（MobilePartyAi.cs:804-961）：算一个**能跑的**逃跑点。
        /// 这是全类最难的一段：先试直线反向，不行就绕长路径点两侧试，两侧都堵就随机左右各 10m 硬试。
        /// ⚠️ 里面那串系数（0.9424779 = 3π/10、0.66、1.25、0.15…）都是原生调过的，别"优化"。
        /// </summary>
        private static void CalculateFleePosition(MobileParty party, AiState st, out CampaignVec2 fleeTargetPoint,
            MobileParty partyToFleeFrom, Vec2 averageEnemyVec)
        {
            if (st.Fleeing.CcwFleeDirectionIsBlocked && st.Fleeing.CwFleeDirectionIsBlocked)
            {
                st.Fleeing.Clear();
            }
            // ⚠️ v1.3 的 `EncounterModel` **还没有海陆之分**（海战那套是 v1.4 才拆出来的）
            //   ⇒ 老版本只能用合并后的单一距离。这是版本差异，不是简化。
            float num;
#if VERSION_1_3
            num = (partyToFleeFrom == null || partyToFleeFrom.Army == null)
                ? Campaign.Current.Models.EncounterModel.NeededMaximumDistanceForEncounteringMobileParty
                : Campaign.Current.Models.EncounterModel.MaximumAllowedDistanceForEncounteringMobilePartyInArmy;
#else
            if (party.IsCurrentlyAtSea)
            {
                num = (partyToFleeFrom == null || partyToFleeFrom.Army == null)
                    ? Campaign.Current.Models.EncounterModel.NeededMaximumNavalDistanceForEncounteringMobileParty
                    : Campaign.Current.Models.EncounterModel.MaximumAllowedNavalDistanceForEncounteringMobilePartyInArmy;
            }
            else
            {
                num = (partyToFleeFrom == null || partyToFleeFrom.Army == null)
                    ? Campaign.Current.Models.EncounterModel.NeededMaximumLandDistanceForEncounteringMobileParty
                    : Campaign.Current.Models.EncounterModel.MaximumAllowedLandDistanceForEncounteringMobilePartyInArmy;
            }
#endif
            num *= 2f;

            Vec2 vec = (partyToFleeFrom != null) ? partyToFleeFrom.Position.ToVec2() : (party.Position.ToVec2() + averageEnemyVec);
            Vec2 vec2 = vec - party.Position.ToVec2();
            float num2 = vec2.Length;
            Vec2 vec3 = -vec2;
            vec3.Normalize();
            vec2 += 3f * averageEnemyVec;
            vec2.Normalize();
            // [抄改] 原生用私有字段 `_lastCalculatedBaseSpeed`；本类的替代物是同样的公开属性 `LastCalculatedBaseSpeed`
            //   （`MobileParty` 上公开），语义一致。
            float targetDistance = party.LastCalculatedBaseSpeed * 3f;
            bool noStraightPath = !GetAccessibleTargetPointInDirection(party, out fleeTargetPoint, vec3, targetDistance, randomizeTheDirection: false);

            if (!party.IsBandit
                && (partyToFleeFrom == null || party.LastCalculatedBaseSpeed > partyToFleeFrom.LastCalculatedBaseSpeed
                    || partyToFleeFrom.MapEvent != null || partyToFleeFrom.SiegeEvent != null))
            {
                bool noTarget = partyToFleeFrom == null;
                bool targetStanding = partyToFleeFrom != null && !partyToFleeFrom.IsMoving;
                if (noTarget)
                {
                    float shipsRatio = party.Ships.SumQ((Ship x) => x.HitPoints / x.MaxHitPoints) / (float)party.Ships.Count;
                    num2 *= shipsRatio;
                }
                if (!targetStanding && noStraightPath)
                {
                    float angle = 0.01f;
                    float epsilon = num * 0.75f;
                    float maxAngle = 0.9424779f;
                    float step = maxAngle * 0.05f;
                    bool found = false;
                    while (angle <= maxAngle && !found)
                    {
                        angle += step;
                        Vec2 direction = vec3;
                        direction.RotateCCW(new CampaignVec2(vec3.LeftVec(), !party.IsCurrentlyAtSea).Face.IsValid() ? angle : (0f - angle));
                        bool randomize = angle > maxAngle * 0.66f;
                        found = GetAccessibleTargetPointInDirection(party, out fleeTargetPoint, direction, num2, randomize);
                    }
                    if (fleeTargetPoint.NearlyEquals(party.Position, epsilon))
                    {
                        fleeTargetPoint = party.MoveTargetPoint;
                    }
                }
                else if (!st.Fleeing.AlreadyReachedTheDestinationWhileFleeing)
                {
                    if (party.RecalculateLongTermPath())
                    {
                        float num7 = party.NextLongTermPathPoint.Distance(party.Position);
                        float num8 = party.NextLongTermPathPoint.Distance(vec);
                        float num9 = ((party.Position + vec) * 0.5f).Distance(party.NextLongTermPathPoint);
                        if (num7 < num8 && num9 > num7)
                        {
                            bool atDest = party.Position.Distance(party.NextLongTermPathPoint) < num;
                            if (atDest)
                            {
                                party.RecalculateLongTermPath();
                                atDest = party.Path.Size == 1
                                         && party.Path.PathPoints[0].NearlyEquals(party.Position.ToVec2(), num);
                                if (atDest) st.Fleeing.AlreadyReachedTheDestinationWhileFleeing = true;
                            }
                            if (!atDest)
                            {
                                fleeTargetPoint = party.NextLongTermPathPoint;
                            }
                        }
                        else if (!targetStanding || !(partyToFleeFrom.Position.DistanceSquared(party.NextLongTermPathPoint) < 1f))
                        {
                            Vec2 vec4 = party.NextLongTermPathPoint.ToVec2() - vec;
                            CampaignVec2 cwVec = new CampaignVec2(party.Position.ToVec2() + vec2.Normalized().RightVec(), !party.IsCurrentlyAtSea);
                            CampaignVec2 ccwVec = new CampaignVec2(party.Position.ToVec2() + vec2.Normalized().LeftVec(), !party.IsCurrentlyAtSea);
                            Vec2 vec5 = vec4.Normalized();
                            Vec2 vec6 = vec2.Normalized();
                            float num10 = Vec2.Determinant(in vec5, in vec6);
                            st.Fleeing.CcwFleeDirectionIsBlocked = st.Fleeing.CcwFleeDirectionIsBlocked || !ccwVec.Face.IsValid();
                            st.Fleeing.CwFleeDirectionIsBlocked = st.Fleeing.CwFleeDirectionIsBlocked || !cwVec.Face.IsValid();
                            if (!st.Fleeing.CcwFleeDirectionIsBlocked)
                            {
                                bool ok = Campaign.Current.Models.PartyNavigationModel.IsTerrainTypeValidForNavigationType(
                                    Campaign.Current.MapSceneWrapper.GetFaceTerrainType(ccwVec.Face),
                                    (!party.IsCurrentlyAtSea) ? MobileParty.NavigationType.Default : MobileParty.NavigationType.Naval);
                                st.Fleeing.CcwFleeDirectionIsBlocked = !ok;
                            }
                            if (!st.Fleeing.CwFleeDirectionIsBlocked)
                            {
                                bool ok = Campaign.Current.Models.PartyNavigationModel.IsTerrainTypeValidForNavigationType(
                                    Campaign.Current.MapSceneWrapper.GetFaceTerrainType(cwVec.Face),
                                    (!party.IsCurrentlyAtSea) ? MobileParty.NavigationType.Default : MobileParty.NavigationType.Naval);
                                st.Fleeing.CwFleeDirectionIsBlocked = !ok;
                            }
                            bool clockwise = st.Fleeing.ShouldFleeClockWise || st.Fleeing.CcwFleeDirectionIsBlocked
                                             || (!st.Fleeing.CwFleeDirectionIsBlocked && num10 <= 0f);
                            float num11 = noTarget ? (party.LastCalculatedBaseSpeed * 0.75f) : partyToFleeFrom.LastCalculatedBaseSpeed;
                            if (targetStanding)
                            {
                                num11 *= 0.15f;
                                num = 0.5f;
                                num2 *= 0.2f;
                            }
                            float num12 = num2 * num11 / party.LastCalculatedBaseSpeed + num * 1.25f;
                            float num13 = 2f * (float)Math.Asin(num12 * 0.5f / num2);
                            if (!float.IsNaN(num13))
                            {
                                Vec2 vec7 = vec2.Normalized();
                                vec7.RotateCCW(clockwise ? num13 : (0f - num13));
                                vec3 = vec7;
                                vec3.Normalize();
                                Vec2 vec8 = party.NextLongTermPathPoint.ToVec2() - party.Position.ToVec2();
                                Vec2 vec9 = party.Position.ToVec2() + vec3 * num2;
                                if (TaleWorlds.Library.MathF.Abs(vec8.AngleBetween(vec9 - party.Position.ToVec2())) < (targetStanding ? 0.8f : 0.2f))
                                {
                                    fleeTargetPoint = party.NextLongTermPathPoint;
                                }
                                else
                                {
                                    float targetDistance2 = TaleWorlds.Library.MathF.Clamp(num2 * 3f, num, num * 5f);
                                    if (!GetAccessibleTargetPointInDirection(party, out fleeTargetPoint, vec3, targetDistance2, randomizeTheDirection: false))
                                    {
                                        if (clockwise) st.Fleeing.CwFleeDirectionIsBlocked = true;
                                        else st.Fleeing.CcwFleeDirectionIsBlocked = true;
                                        clockwise = !st.Fleeing.ShouldFleeClockWise;
                                    }
                                }
                                st.Fleeing.ShouldFleeClockWise = clockwise;
                            }
                            else if (clockwise)
                            {
                                st.Fleeing.CwFleeDirectionIsBlocked = true;
                            }
                            else
                            {
                                st.Fleeing.CcwFleeDirectionIsBlocked = true;
                            }
                        }
                    }
                }
                else
                {
                    st.Fleeing.CcwFleeDirectionIsBlocked = true;
                    st.Fleeing.CwFleeDirectionIsBlocked = true;
                }
            }

            if (noStraightPath || (st.Fleeing.CcwFleeDirectionIsBlocked && st.Fleeing.CwFleeDirectionIsBlocked))
            {
                if (!GetAccessibleTargetPointInDirection(party, out fleeTargetPoint, vec3.RightVec(), 10f, randomizeTheDirection: true))
                {
                    GetAccessibleTargetPointInDirection(party, out fleeTargetPoint, vec3.LeftVec(), 10f, randomizeTheDirection: true);
                }
                st.Fleeing.CcwFleeDirectionIsBlocked = true;
                st.Fleeing.CwFleeDirectionIsBlocked = true;
            }
        }

        /// <summary>
        /// 照抄原生 `GetLandPatrolBehavior`（MobilePartyAi.cs:1382-1415）：**陆地锁点游走**。
        /// 逻辑要点：离目标点还远（>1m）就不换点（锁点）；否则每拍 50% 概率重选一个可直达的点，
        /// 选点方向 = 朝向中心与自身朝向的加权混合（威胁越高越贴中心），再随机偏转一点避免死板。
        /// </summary>
        private static bool TryGetLandPatrolBehavior(MobileParty party, AiState st, out AiBehavior behavior,
            out CampaignVec2 point, CampaignVec2 patrolPoint, bool forceUpdate)
        {
            float num = party.AiBehaviorTarget.DistanceSquared(party.Position);
            behavior = AiBehavior.GoToPoint;
            point = party.AiBehaviorTarget;
            if (!(num < 1f || forceUpdate) && point.IsNonZero()) return true;

            if (MBRandom.RandomFloat < 0.5f * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval || forceUpdate)
            {
                Vec2 vec = patrolPoint.ToVec2() - party.Position.ToVec2();
                float num2 = vec.Normalize();
                float patrolRadius = Campaign.Current.Models.MobilePartyAIModel.GetPatrolRadius(party, point);
                float num3 = TaleWorlds.Library.MathF.Max(num2 * 0.25f, patrolRadius);
                if (party.IsCurrentlyAtSea == patrolPoint.IsOnLand
                    || num2 > num3 * (3.2f / (party.IsCurrentlyUsedByAQuest ? 1.5f : 1f)))
                {
                    behavior = AiBehavior.GoToPoint;
                    CampaignVec2 center = (party.TargetSettlement == null)
                        ? patrolPoint
                        : (party.IsTargetingPort ? party.TargetSettlement.PortPosition : party.TargetSettlement.GatePosition);
                    point = center;
                    return true;
                }
                float num4 = ((party.TargetSettlement != null && party.TargetSettlement.NearbyLandThreatIntensity > 1f)
                    ? (TaleWorlds.Library.MathF.Sqrt(party.TargetSettlement.NearbyLandThreatIntensity) - 1f) : 0f);
                float num5 = TaleWorlds.Library.MathF.Max(0f, TaleWorlds.Library.MathF.Min(0.9f,
                    num2 / (num3 / (((party.TargetSettlement != null && party.TargetSettlement.MapFaction == party.MapFaction) ? num4 : 0f) + 1f)) - 0.4f));
                Vec2 vec2 = (1f - num5) * party.Bearing + num5 * vec;
                vec2.RotateCCW((-0.3f + MBRandom.RandomFloat) * 0.15f);
                vec2.Normalize();
                point = NavigationHelper.FindReachablePointAroundPosition(patrolPoint,
                    (!party.IsCurrentlyAtSea) ? MobileParty.NavigationType.Default : MobileParty.NavigationType.Naval,
                    num3, num3 * 0.5f, useUniformDistribution: true);
            }
            else
            {
                point = patrolPoint;
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `GetNavalPatrolBehavior`（MobilePartyAi.cs:1327-1380）：**海上巡逻**（含海寇海军安全区规避）。
        /// 要点：领主队要找一个 Coastal/River 面的点；非领主队直接在海面上取点，并避开海盗安全区（最多试 100 次）。
        /// </summary>
        private static bool TryGetNavalPatrolBehavior(MobileParty party, AiState st, out AiBehavior behavior,
            out CampaignVec2 point, CampaignVec2 patrolPoint, bool forceUpdate)
        {
            behavior = AiBehavior.GoToPoint;
            point = forceUpdate ? patrolPoint : party.MoveTargetPoint;
            bool flag = forceUpdate || MBRandom.RandomFloat < 0.1f * Campaign.Current.Models.MobilePartyAIModel.AiCheckInterval;
            if (!flag && party.IsBandit)
            {
                CampaignVec2 position = party.Position + party.Bearing;
                if (!position.IsValid()) position = party.Position;
                flag = Campaign.Current.Models.BanditDensityModel.IsPositionInsideNavalSafeZone(position);
            }
            if (!flag) return true;      // 原生这里是 return（保持原 target point 不动）

            float patrolRadius = Campaign.Current.Models.MobilePartyAIModel.GetPatrolRadius(party, point);
            if (party.IsLordParty)
            {
                if (!party.IsCurrentlyAtSea)
                {
                    behavior = AiBehavior.GoToPoint;
                    point = party.TargetSettlement.PortPosition;
                    return true;
                }
                int num = 0;
                CampaignVec2 zero = CampaignVec2.Zero;
                TerrainType terrainType = TerrainType.Plain;
                do
                {
                    zero = NavigationHelper.FindPointAroundPosition(patrolPoint, party.DesiredAiNavigationType, patrolRadius, patrolRadius * 0.5f);
                    terrainType = Campaign.Current.MapSceneWrapper.GetFaceTerrainType(zero.Face);
                    num++;
                }
                while (num < 100 && terrainType != TerrainType.CoastalSea && terrainType != TerrainType.NonNavigableRiver
                       && terrainType != TerrainType.River && terrainType != TerrainType.UnderBridge);
                behavior = AiBehavior.GoToPoint;
                point = zero;
            }
            else
            {
                CampaignVec2 campaignVec = NavigationHelper.FindPointAroundPosition(patrolPoint, MobileParty.NavigationType.Naval,
                    patrolRadius, 0f, requirePath: true, useUniformDistribution: true);
                int num2 = 0;
                do
                {
                    campaignVec = NavigationHelper.FindPointAroundPosition(patrolPoint, MobileParty.NavigationType.Naval, patrolRadius);
                    num2++;
                }
                while (num2 < 100 && Campaign.Current.Models.BanditDensityModel.IsPositionInsideNavalSafeZone(campaignVec));
                behavior = AiBehavior.GoToPoint;
                point = campaignVec;
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `GetDefendSettlementBehavior`（MobilePartyAi.cs:963-1132）：**守城 / 守村**。
        /// 分支很多（围城中 / 港口封锁 / 有无友军 / 陆侧还是海侧），但都是纯判断 —— 一行都别省，
        /// 省掉哪一支就是"某种情况下守城的部队站着不动"。
        /// </summary>
        private static bool TryGetDefendSettlementBehavior(MobileParty party, AiState st, Settlement targetSettlement,
            out AiBehavior shortTermBehavior, out CampaignVec2 shortTermTargetPoint, out MobileParty goAroundPartyTargetParty)
        {
            goAroundPartyTargetParty = targetSettlement.LastAttackerParty;
            shortTermBehavior = AiBehavior.Hold;
            shortTermTargetPoint = party.Position;

            if (targetSettlement.SiegeEvent != null || targetSettlement.Party.MapEvent != null)
            {
                if (party.CurrentSettlement == targetSettlement)
                {
                    shortTermBehavior = AiBehavior.GoToSettlement;
                    shortTermTargetPoint = party.Position;
                    return true;
                }
                shortTermBehavior = AiBehavior.GoToPoint;
                shortTermTargetPoint = targetSettlement.LastAttackerParty.Position;
                if (targetSettlement.LastAttackerParty.IsCurrentlyAtSea && !party.HasNavalNavigationCapability)
                {
                    shortTermTargetPoint = targetSettlement.GatePosition;
                }
                if (targetSettlement.IsFortification && targetSettlement.HasPort
                    && !targetSettlement.SiegeEvent.IsBlockadeActive && party.HasNavalNavigationCapability)
                {
                    if (!party.IsTargetingPort) party.Ai.RethinkAtNextHourlyTick = true;
                    shortTermBehavior = AiBehavior.GoToSettlement;
                    shortTermTargetPoint = targetSettlement.PortPosition;
                }
                else if (targetSettlement.IsFortification && targetSettlement.HasPort
                         && targetSettlement.SiegeEvent.IsBlockadeActive
                         && targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty.MapEvent != null
                         && (targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty.MapEvent.IsBlockade
                             || targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty.MapEvent.IsBlockadeSallyOut))
                {
                    if (party.HasNavalNavigationCapability)
                    {
                        shortTermBehavior = AiBehavior.GoToSettlement;
                        shortTermTargetPoint = targetSettlement.PortPosition;
                    }
                    else
                    {
                        shortTermBehavior = AiBehavior.Hold;
                        shortTermTargetPoint = party.Position;
                    }
                }
                else
                {
                    bool shouldConsiderJoiningNearbyAllyParties, shouldJoinLandSide, shouldEngage;
                    MobileParty mostPowerfulLandAlly, mostPowerfulNavalAlly;
                    if (!GetNearbyPartyDataWhileDefendingSettlement(party, targetSettlement,
                            out shouldConsiderJoiningNearbyAllyParties, out shouldJoinLandSide, out shouldEngage,
                            out mostPowerfulLandAlly, out mostPowerfulNavalAlly))
                    {
                        return true;      // 原生这里直接 return（保持当前 shortTerm 值）
                    }
                    bool holdingAlly = party.ShortTermTargetParty != null && party.ShortTermTargetParty.IsActive
                        && !party.ShortTermTargetParty.MapFaction.IsAtWarWith(party.MapFaction)
                        && party.ShortTermTargetParty.MapEvent == null;
                    if (!shouldEngage && holdingAlly && !shouldConsiderJoiningNearbyAllyParties)
                    {
                        shortTermBehavior = AiBehavior.GoToPoint;
                        goAroundPartyTargetParty = party.ShortTermTargetParty;
                        GetDefendingPosition(party, party.ShortTermTargetParty.Position, MobileParty.NavigationType.All,
                            1.5f, out shortTermTargetPoint);
                        return true;
                    }
                    if (shouldEngage)
                    {
                        if (shouldJoinLandSide)
                        {
                            if (targetSettlement.IsVillage)
                            {
                                if (mostPowerfulLandAlly != null && mostPowerfulLandAlly != party)
                                {
                                    shortTermBehavior = AiBehavior.GoToPoint;
                                    shortTermTargetPoint = mostPowerfulLandAlly.Position;
                                }
                                else
                                {
                                    shortTermBehavior = AiBehavior.GoToSettlement;
                                    shortTermTargetPoint = targetSettlement.GatePosition;
                                }
                            }
                            else if (mostPowerfulLandAlly != null && mostPowerfulLandAlly != party)
                            {
                                shortTermBehavior = AiBehavior.GoToPoint;
                                shortTermTargetPoint = mostPowerfulLandAlly.Position;
                                if (mostPowerfulLandAlly.MapEvent != null)
                                {
                                    shortTermBehavior = AiBehavior.EngageParty;
                                    goAroundPartyTargetParty = targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty;
                                }
                            }
                            else
                            {
                                shortTermBehavior = AiBehavior.EngageParty;
                                goAroundPartyTargetParty = targetSettlement.LastAttackerParty;
                            }
                        }
                        else if (targetSettlement.IsVillage)
                        {
                            if (targetSettlement.HasPort)
                            {
                                shortTermBehavior = AiBehavior.GoToSettlement;
                                shortTermTargetPoint = targetSettlement.PortPosition;
                            }
                            else
                            {
                                shortTermBehavior = AiBehavior.EngageParty;
                                goAroundPartyTargetParty = targetSettlement.LastAttackerParty;
                            }
                        }
                        else
                        {
                            shortTermBehavior = AiBehavior.GoToSettlement;
                            shortTermTargetPoint = targetSettlement.PortPosition;
                        }
                        return true;
                    }
                    if (shouldConsiderJoiningNearbyAllyParties)
                    {
                        shortTermBehavior = AiBehavior.GoToPoint;
                        CampaignVec2 campaignVec = (targetSettlement.IsVillage
                            ? targetSettlement.Position
                            : targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty.Position);
                        CampaignVec2 targetPosition = (shouldJoinLandSide ? campaignVec : targetSettlement.PortPosition);
                        GetDefendingPosition(party, targetPosition, MobileParty.NavigationType.All,
                            Campaign.Current.Models.MobilePartyAIModel.SettlementDefendingWaitingPositionRadius,
                            out shortTermTargetPoint);
                        return true;
                    }
                    float waitRadius = Campaign.Current.Models.MobilePartyAIModel.SettlementDefendingWaitingPositionRadius;
                    if (party.IsCurrentlyAtSea && targetSettlement.HasPort && targetSettlement.Party.MapEventSide == null)
                    {
                        if (!GetDefendingPosition(party, targetSettlement.PortPosition, MobileParty.NavigationType.Naval,
                                waitRadius, out shortTermTargetPoint))
                        {
                            GetDefendingPosition(party, targetSettlement.PortPosition, MobileParty.NavigationType.Naval,
                                waitRadius * 5f, out shortTermTargetPoint);
                        }
                    }
                    else if (!GetDefendingPosition(party, goAroundPartyTargetParty.Position,
                                 (!party.IsCurrentlyAtSea) ? MobileParty.NavigationType.Default : MobileParty.NavigationType.All,
                                 waitRadius, out shortTermTargetPoint))
                    {
                        if (targetSettlement.IsVillage)
                        {
                            GetDefendingPosition(party, targetSettlement.Position,
                                (!party.IsCurrentlyAtSea) ? MobileParty.NavigationType.Default : MobileParty.NavigationType.All,
                                waitRadius, out shortTermTargetPoint);
                        }
                        else
                        {
                            GetDefendingPosition(party, goAroundPartyTargetParty.Position, MobileParty.NavigationType.All,
                                waitRadius, out shortTermTargetPoint);
                        }
                    }
                }
                return true;
            }

            // ── 没有围城 / 没有战斗：按附近友军情况决定去不去 ──
            {
                bool shouldConsiderJoiningNearbyAllyParties2, shouldJoinLandSide2, shouldEngage2;
                MobileParty mostPowerfulLandAlly2, mostPowerfulNavalAlly2;
                GetNearbyPartyDataWhileDefendingSettlement(party, targetSettlement,
                    out shouldConsiderJoiningNearbyAllyParties2, out shouldJoinLandSide2, out shouldEngage2,
                    out mostPowerfulLandAlly2, out mostPowerfulNavalAlly2);

                if (shouldEngage2)
                {
                    if (shouldJoinLandSide2)
                    {
                        shortTermBehavior = AiBehavior.EngageParty;
                        MobileParty target = targetSettlement.LastAttackerParty;
                        if (target.MapEvent != null && target.MapEvent.IsRaid
                            && target.MapEvent.InvolvedParties.ContainsQ(PartyBase.MainParty))
                        {
                            target = MobileParty.MainParty;
                        }
                        goAroundPartyTargetParty = target;
                        shortTermTargetPoint = target.Position;
                        if (target.IsCurrentlyAtSea && !party.HasNavalNavigationCapability)
                        {
                            shortTermTargetPoint = targetSettlement.GatePosition;
                        }
                    }
                    else
                    {
                        shortTermBehavior = AiBehavior.GoToSettlement;
                        shortTermTargetPoint = targetSettlement.PortPosition;
                    }
                }
                else if (party.IsCurrentlyAtSea == goAroundPartyTargetParty.IsCurrentlyAtSea)
                {
                    TryGetGoAroundPartyBehavior(party, goAroundPartyTargetParty, out shortTermBehavior, out shortTermTargetPoint);
                }
                else
                {
                    shortTermBehavior = AiBehavior.GoToSettlement;
                    shortTermTargetPoint = ((party.IsCurrentlyAtSea && targetSettlement.HasPort)
                        ? targetSettlement.PortPosition
                        : targetSettlement.GatePosition);
                }
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `GetNearbyPartyDataWhileDefendingSettlement`（MobilePartyAi.cs:1134-1255）：
        /// 数一遍目标据点周围**正在来救的友军**，判断"要不要去汇合 / 够不够打 / 走陆侧还是海侧"。
        /// 返回 false = 离得太远（连救援圈都没进），调用方据此保持原行为。
        /// </summary>
        private static bool GetNearbyPartyDataWhileDefendingSettlement(MobileParty party, Settlement targetSettlement,
            out bool shouldConsiderJoiningNearbyAllyParties, out bool shouldJoinLandSide, out bool shouldEngage,
            out MobileParty mostPowerfulLandAlly, out MobileParty mostPowerfulNavalAlly)
        {
            shouldEngage = false;
            shouldConsiderJoiningNearbyAllyParties = false;
            shouldJoinLandSide = false;
            mostPowerfulLandAlly = null;
            mostPowerfulNavalAlly = null;

            CampaignVec2 v = (targetSettlement.SiegeEvent != null)
                ? targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty.Position
                : targetSettlement.GatePosition;
            float num = Campaign.Current.Models.MobilePartyAIModel.SettlementDefendingNearbyPartyCheckRadius;
            if (targetSettlement.HasPort)
            {
                float num2 = (Campaign.Current.Models.MapDistanceModel.GetPortToGateDistanceForSettlement(targetSettlement)
                              - (float)Campaign.Current.Models.MapDistanceModel.RegionSwitchCostFromSeaToLand) * 1.1f;
                if (num2 > num) num = num2;
            }
            bool inRange = party.Position.Distance(v) < num;
            if (!inRange) return false;

            float num3 = 0f;   // 敌方陆战强度
            float num4 = 0f;   // 敌方海战强度
            if (targetSettlement.IsFortification)
            {
                if (targetSettlement.SiegeEvent != null)
                {
                    foreach (PartyBase item in targetSettlement.SiegeEvent.BesiegerCamp.GetInvolvedPartiesForEventType())
                    {
                        num3 += item.GetCustomStrength(BattleSideEnum.Defender, MapEvent.PowerCalculationContext.PlainBattle);
                        num4 += item.GetCustomStrength(BattleSideEnum.Defender, MapEvent.PowerCalculationContext.SeaBattle);
                    }
                }
                else
                {
                    num3 = ((targetSettlement.LastAttackerParty.Army != null
                             && targetSettlement.LastAttackerParty.Army.LeaderParty == targetSettlement.LastAttackerParty)
                        ? targetSettlement.LastAttackerParty.Army.EstimatedStrength
                        : targetSettlement.LastAttackerParty.Party.EstimatedStrength);
                }
            }
            else if (targetSettlement.Party.MapEventSide != null && !targetSettlement.Party.MapEvent.IsFinalized)
            {
                MobileParty attackerLeader = targetSettlement.Party.MapEventSide.OtherSide.LeaderParty.MobileParty;
                num3 = ((attackerLeader.Army != null && attackerLeader.Army.LeaderParty == attackerLeader)
                    ? attackerLeader.Army.EstimatedStrength
                    : attackerLeader.Party.EstimatedStrength);
                num4 = num3;
            }

            LocatableSearchData<MobileParty> data = MobileParty.StartFindingLocatablesAroundPosition(
                v.ToVec2(), Campaign.Current.Models.MobilePartyAIModel.SettlementDefendingNearbyPartyCheckRadius);
            MobileParty other = MobileParty.FindNextLocatable(ref data);
            float allyLandStrength = 0f, allyNavalStrength = 0f;
            float allyLandEstimated = 0f, allyNavalEstimated = 0f;
            float bestLandStrength = 0f, bestNavalStrength = 0f;
            while (other != null)
            {
                if (other.AttachedTo == null
                    && ((other.DefaultBehavior == AiBehavior.DefendSettlement && other.TargetSettlement == targetSettlement)
                        || (other.ShortTermBehavior == AiBehavior.EngageParty
                            && other.ShortTermTargetParty == targetSettlement.LastAttackerParty)))
                {
                    float landPower = other.Army != null
                        ? other.Army.GetCustomStrength(BattleSideEnum.Attacker, MapEvent.PowerCalculationContext.PlainBattle)
                        : other.Party.GetCustomStrength(BattleSideEnum.Attacker, MapEvent.PowerCalculationContext.PlainBattle);
                    if (targetSettlement.HasPort)
                    {
                        float navalPower = other.Army != null
                            ? other.Army.GetCustomStrength(BattleSideEnum.Attacker, MapEvent.PowerCalculationContext.SeaBattle)
                            : other.Party.GetCustomStrength(BattleSideEnum.Attacker, MapEvent.PowerCalculationContext.SeaBattle);
                        allyNavalStrength += navalPower;
                        if (mostPowerfulNavalAlly == null || bestNavalStrength < navalPower)
                        {
                            mostPowerfulNavalAlly = other;
                            bestNavalStrength = navalPower;
                        }
                    }
                    allyLandStrength += landPower;
                    if (mostPowerfulLandAlly == null || bestLandStrength < landPower)
                    {
                        mostPowerfulLandAlly = other;
                        bestLandStrength = landPower;
                    }
                    if (other.IsCurrentlyAtSea)
                    {
                        allyNavalEstimated += other.Army != null ? other.Army.EstimatedStrength : other.Party.EstimatedStrength;
                    }
                    else
                    {
                        allyLandEstimated += other.Army != null ? other.Army.EstimatedStrength : other.Party.EstimatedStrength;
                    }
                }
                other = MobileParty.FindNextLocatable(ref data);
            }

            shouldConsiderJoiningNearbyAllyParties = allyLandStrength > num3 || allyNavalStrength > num4;
            if (shouldConsiderJoiningNearbyAllyParties)
            {
                float landEdge = allyLandStrength - num3;
                float navalEdge = allyNavalStrength - num4;
                bool hasLandBattle = targetSettlement.IsFortification && targetSettlement.Party.MapEventSide != null
                                     && !targetSettlement.Party.MapEvent.IsNavalMapEvent;
                bool hasNavalBattle = targetSettlement.IsFortification && targetSettlement.Party.MapEventSide != null
                                      && targetSettlement.Party.MapEvent.IsNavalMapEvent;
                if (landEdge > 0f && landEdge > navalEdge) shouldJoinLandSide = !hasNavalBattle;
                if (navalEdge > 0f && navalEdge > landEdge) shouldJoinLandSide = hasLandBattle;
                if (targetSettlement.IsVillage && targetSettlement.HasPort) shouldJoinLandSide = landEdge > navalEdge;

                float margin = (targetSettlement.IsFortification ? 1.2f : 1.05f);
                if (shouldJoinLandSide && allyLandEstimated > num3 * margin) shouldEngage = true;
                if (!shouldJoinLandSide && allyNavalEstimated > num4 * margin) shouldEngage = true;

                if ((targetSettlement.SiegeEvent == null
                     || !targetSettlement.SiegeEvent.BesiegerCamp.IsBesiegerSideParty(MobileParty.MainParty))
                    && ((((mostPowerfulLandAlly != null) & shouldJoinLandSide)
                         && mostPowerfulLandAlly != party
                         && (mostPowerfulLandAlly.MapEvent != null
                             || (mostPowerfulLandAlly.ShortTermBehavior == AiBehavior.EngageParty
                                 && mostPowerfulLandAlly.ShortTermTargetParty
                                    == (targetSettlement.SiegeEvent != null ? targetSettlement.SiegeEvent.BesiegerCamp.LeaderParty : null))))
                        || (mostPowerfulNavalAlly != null && !shouldJoinLandSide && mostPowerfulNavalAlly != party
                            && (mostPowerfulNavalAlly.MapEvent != null
                                || (mostPowerfulNavalAlly.ShortTermBehavior == AiBehavior.GoToSettlement
                                    && mostPowerfulNavalAlly.TargetPosition == targetSettlement.PortPosition)))))
                {
                    shouldEngage = true;
                }
                if (!party.HasNavalNavigationCapability && !shouldJoinLandSide)
                {
                    shouldConsiderJoiningNearbyAllyParties = false;
                }
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `GetGoAroundPartyBehavior`（MobilePartyAi.cs:1258-1280）：**绕过目标队伍**。
        /// 能在目标附近找到站得住的点 ⇒ GoToPoint 绕过去；找不到 ⇒ 干脆接战。
        /// </summary>
        private static bool TryGetGoAroundPartyBehavior(MobileParty party, MobileParty targetParty,
            out AiBehavior goAroundPartyBehavior, out CampaignVec2 goAroundPartyTargetPoint)
        {
            goAroundPartyTargetPoint = targetParty.Position;
            CampaignVec2 campaignVec = goAroundPartyTargetPoint;
            float defendRadius = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * 1.15f;
            MobileParty.NavigationType navigationType = campaignVec.IsOnLand
                ? MobileParty.NavigationType.Default
                : MobileParty.NavigationType.Naval;

            CampaignVec2 possibleTargetPoint;
            if (GetDefendingPosition(party, targetParty.Position, navigationType, defendRadius, out possibleTargetPoint))
            {
                // [抄改] 原生这里读两个私有字段 `_lastCalculatedSpeed`（目标队与本队各一次），
                //   这里都改用 public 的 `Speed`（语义相同；该分支极少命中）。
                if (MBRandom.RandomFloat < 0.2f * party.AiBehaviorTarget.DistanceSquared(possibleTargetPoint)
                    || targetParty.Speed > party.Speed)
                {
                    goAroundPartyTargetPoint = possibleTargetPoint;
                }
                else
                {
                    goAroundPartyTargetPoint = party.AiBehaviorTarget;
                }
                goAroundPartyBehavior = AiBehavior.GoToPoint;
            }
            else
            {
                goAroundPartyBehavior = AiBehavior.EngageParty;
                goAroundPartyTargetPoint = targetParty.Position;
            }
            return true;
        }

        /// <summary>
        /// 照抄原生 `GetDefendingPosition`（MobilePartyAi.cs:1282-1325）：在目标点附近**螺旋搜索**一个
        /// 站得住、并且（非 All 时）真有路可走的点。绕行与守城共用这一份。
        /// ⚠️ 别把搜索半径/角度那串系数"简化" —— 它是原生调过的，简化后就是"绕不过去/绕进水里"。
        /// </summary>
        private static bool GetDefendingPosition(MobileParty party, CampaignVec2 targetPosition,
            MobileParty.NavigationType navigationType, float defendRadius, out CampaignVec2 possibleTargetPoint)
        {
            Vec2 vec = party.Position.ToVec2() - targetPosition.ToVec2();
            float length = vec.Length;
            vec.Normalize();
            bool found = false;
            possibleTargetPoint = targetPosition;
            int num = 5;
            while (num >= 0 && !found)
            {
                int num2 = party.RandomInt(-4, 5);
                for (int i = 1; i <= 2; i++)
                {
                    if (found) break;
                    for (int j = num2; j < num2 + 9; j++)
                    {
                        Vec2 vec2 = vec;
                        vec2.RotateCCW((float)j / 9f * (TaleWorlds.Library.MathF.PI / 2f) * (float)i * 0.5f
                            * (TaleWorlds.Library.MathF.Min(
                                TaleWorlds.Library.MathF.Max(0f, length - defendRadius * defendRadius * 0.5f),
                                3f * defendRadius) / (3f * defendRadius)));
                        CampaignVec2 toPoint = targetPosition + vec2 * defendRadius * defendRadius * 0.5f * ((float)num / 5f);
                        if (!toPoint.IsValid() || !NavigationHelper.IsPositionValidForNavigationType(toPoint, navigationType))
                            continue;
                        if (navigationType != MobileParty.NavigationType.All)
                        {
                            MapDistanceModel mapDistanceModel = Campaign.Current.Models.MapDistanceModel;
                            CampaignVec2 fromPoint = party.Position;
                            if (!mapDistanceModel.PathExistBetweenPoints(in fromPoint, in toPoint, navigationType))
                                continue;
                        }
                        found = true;
                        possibleTargetPoint = toPoint;
                        break;
                    }
                }
                num--;
            }
            return found;
        }

        /// <summary>
        /// 照抄原生 `GetBestMoveToNearestLandBehavior`（MobilePartyAi.cs:451-466）：**回最近的陆地 / 港口**。
        /// 能上岸 ⇒ 找最近的可达陆面中心点；只能走海 ⇒ 去目标据点港口。
        /// </summary>
        private static bool TryGetBestMoveToNearestLandBehavior(MobileParty party, out AiBehavior shortTermBehavior,
            out CampaignVec2 shortTermTargetPoint, out Settlement shortTermTargetSettlement)
        {
            shortTermTargetSettlement = null;
            if (party.HasLandNavigationCapability)
            {
                shortTermBehavior = AiBehavior.GoToPoint;
                // ⚠️ 玩家崩溃（0.6.14 正式版日志）：同 SnapNavigable 栈的原生 AV
                //    （GetNearestFaceCenterForPositionWithPath · Attempted to read or write protected memory）。
                //    这里原本是照抄原生的**裸调用**（无面有效性闸门、无 try）：若 CurrentNavigationFace 无效
                //    （FaceIndex=-1/越界）⇒ 原生 faces[faceIndex] ⇒ AV，托管 catch 也拦不住 ⇒ 直接闪退。
                //    防护：面无效/异常时回退「原地 GoToPoint」，绝不把无效面传给原生。
                shortTermTargetPoint = party.Position;
                try
                {
                    if (party.CurrentNavigationFace.IsValid())
                    {
                        int[] invalidTerrainTypes = Campaign.Current.Models.PartyNavigationModel
                            .GetInvalidTerrainTypesForNavigationType(MobileParty.NavigationType.All);
                        if (invalidTerrainTypes == null) invalidTerrainTypes = new int[0];
                        shortTermTargetPoint = Campaign.Current.MapSceneWrapper.GetNearestFaceCenterForPositionWithPath(
                            party.CurrentNavigationFace, targetIsLand: true, Campaign.MapDiagonal / 2f, invalidTerrainTypes);
                    }
                    else
                    {
                        MeritDebug.LogPermanent("侍从航海", "[侍从队] 回岸寻路：CurrentNavigationFace 无效（FaceIndex 非法）⇒ 回退原地，不调用原生 GetNearestFaceCenterForPositionWithPath（防 AV）");
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("侍从队：回岸寻路 GetNearestFaceCenterForPositionWithPath 异常", ex);
                    shortTermTargetPoint = party.Position;
                }
            }
            else
            {
                shortTermBehavior = AiBehavior.GoToSettlement;
                shortTermTargetPoint = party.TargetSettlement.PortPosition;
                shortTermTargetSettlement = party.TargetSettlement;
            }
            return true;
        }

        // ───────────────────────────── ⑥ 逃跑的辅助方法（照抄）─────────────────────────────

        /// <summary>
        /// 照抄原生 `GetNearbyPartyToFlee`（MobilePartyAi.cs:1450-1504）：**就近投靠更强的友军**。
        /// 筛选条件一长串（不是民兵/守军/商队、同阵营或同为海寇、真的走得通、比自己强、方向对、离追兵更近）。
        /// </summary>
        private static MobileParty GetNearbyPartyToFlee(MobileParty party, MobileParty partyToFleeFrom, Vec2 fleeDirection)
        {
            MobileParty best = null;
            float bestScore = 0f;
            float fleeToNearbyPartyRadius = Campaign.Current.Models.MobilePartyAIModel.FleeToNearbyPartyRadius;
            MobileParty.NavigationType navigationType = party.IsCurrentlyAtSea
                ? MobileParty.NavigationType.Naval : MobileParty.NavigationType.Default;
            float myStrength = party.Party.EstimatedStrength;
            float chaserStrength = partyToFleeFrom.Party.EstimatedStrength;

            LocatableSearchData<MobileParty> data = MobileParty.StartFindingLocatablesAroundPosition(
                party.Position.ToVec2(), fleeToNearbyPartyRadius);
            MobileParty other = MobileParty.FindNextLocatable(ref data);
            while (other != null)
            {
                if (!other.IsMilitia && !other.IsGarrison && !other.IsCaravan && other != party
                    && (other.MapFaction == party.MapFaction || (other.IsBandit && party.IsBandit))
                    && DistanceHelper.FindClosestDistanceFromMobilePartyToMobileParty(party, other, navigationType) < Campaign.MapDiagonal)
                {
                    bool skip = false;
                    if (other.AttachedTo != null || other.CurrentSettlement != null || other.MapEvent != null) skip = true;
                    if (!skip && !NavigationHelper.IsPositionValidForNavigationType(other.Position, navigationType)) skip = true;

                    if (!skip)
                    {
                        float otherStrength = (other.Army != null && other.Army.DoesLeaderPartyAndAttachedPartiesContain(party))
                            ? other.Army.EstimatedStrength
                            : other.Party.EstimatedStrength;
                        if (otherStrength > myStrength && (party.IsBandit || otherStrength + myStrength > chaserStrength * 0.5f))
                        {
                            float dist = DistanceHelper.FindClosestDistanceFromMobilePartyToMobileParty(party, other, navigationType);
                            if (dist > Campaign.MapDiagonal) skip = true;
                            // [抄改] 原生读双方私有字段 `_lastCalculatedSpeed`，这里都用 public 的 Speed。
                            if (!skip && dist < 1f && other.Speed < party.Speed) skip = true;

                            if (!skip)
                            {
                                float chaserToOther = (partyToFleeFrom.Position.ToVec2() - other.Position.ToVec2()).Length;
                                CampaignVec2 toOther = other.Position - party.Position;
                                toOther.Normalize();
                                if (toOther.DistanceSquared(fleeDirection)
                                        < 0.3f + 0.1f * (fleeToNearbyPartyRadius - Math.Min(fleeToNearbyPartyRadius, dist))
                                    && dist < chaserToOther * 0.86f)
                                {
                                    float score = dist * 0.66f + otherStrength * 0.34f;
                                    if (bestScore < score)
                                    {
                                        best = other;
                                        bestScore = score;
                                    }
                                }
                            }
                        }
                    }
                }
                other = MobileParty.FindNextLocatable(ref data);
            }
            return best;
        }

        /// <summary>
        /// 照抄原生 `GetBehaviorForNearbySettlementToFlee`（MobilePartyAi.cs:1506-1543）：**就近投靠据点**。
        /// 只挑"不打我的、没被围的（或海上有港的）、路走得通的"，并且方向要对得上逃跑方向（或本来就很近）。
        /// </summary>
        private static void GetBehaviorForNearbySettlementToFlee(MobileParty party, MobileParty partyToFleeFrom,
            Vec2 fleeDirection, out Settlement fleeSettlement, out CampaignVec2 targetPoint, out AiBehavior aiBehavior)
        {
            float num = Campaign.Current.Models.EncounterModel.NeededMaximumDistanceForEncounteringTown * 2f;
            fleeSettlement = null;
            targetPoint = party.Position;
            aiBehavior = AiBehavior.FleeToPoint;
            MobileParty.NavigationType navigationType = party.IsCurrentlyAtSea
                ? MobileParty.NavigationType.Naval : MobileParty.NavigationType.Default;

            // [抄改] 原生用 `Campaign.Current.SettlementLocator`（internal，够不着）；
            //   这里改用 `Settlement` 上等价的 public 静态封装（两者内部走的同一个 LocatorGrid）。
            LocatableSearchData<Settlement> data = Settlement.StartFindingLocatablesAroundPosition(
                party.Position.ToVec2(), Campaign.Current.Models.MobilePartyAIModel.FleeToNearbySettlementRadius);
            for (Settlement settlement = Settlement.FindNextLocatable(ref data);
                 settlement != null;
                 settlement = Settlement.FindNextLocatable(ref data))
            {
                if ((settlement.IsFortification
                     || (settlement.IsVillage && party.IsVillager && party.HomeSettlement == settlement))
                    && !settlement.MapFaction.IsAtWarWith(party.MapFaction)
                    && (!settlement.IsUnderSiege
                        || (settlement.HasPort && !settlement.SiegeEvent.IsBlockadeActive && party.IsCurrentlyAtSea))
                    && (navigationType != MobileParty.NavigationType.Naval || settlement.HasPort)
                    && DistanceHelper.FindClosestDistanceFromMobilePartyToSettlement(party, settlement, navigationType) < Campaign.MapDiagonal)
                {
                    CampaignVec2 v = (party.IsCurrentlyAtSea && settlement.HasPort)
                        ? settlement.PortPosition : settlement.GatePosition;
                    Vec2 vec = v.ToVec2() - party.Position.ToVec2();
                    float length = vec.Length;
                    vec.Normalize();
                    float angle = vec.AngleBetween(fleeDirection.Normalized());
                    // [抄改] 原生用双方私有字段 `_lastCalculatedSpeed`，这里都用 public 的 Speed。
                    bool iAmFaster = partyToFleeFrom.Position.DistanceSquared(v) / partyToFleeFrom.Speed
                                     > party.Position.DistanceSquared(v) / party.Speed;
                    if (TaleWorlds.Library.MathF.Abs(angle) < 0.1f || length < num
                        || (length < Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * 2f && iAmFaster))
                    {
                        if (length > num)
                        {
                            aiBehavior = AiBehavior.FleeToGate;
                            fleeSettlement = settlement;
                        }
                        else
                        {
                            aiBehavior = AiBehavior.GoToSettlement;
                            fleeSettlement = settlement;
                        }
                    }
                }
            }
            if (fleeSettlement != null)
            {
                targetPoint = party.IsCurrentlyAtSea ? fleeSettlement.PortPosition : fleeSettlement.GatePosition;
            }
        }

        /// <summary>
        /// 照抄原生 `GetAccessibleTargetPointInDirection`（MobilePartyAi.cs:1545-1573）：
        /// 沿某方向由近到远试 15 个点，要"真走得通 + 地形对 + 中间没有大山挡着"。
        /// </summary>
        private static bool GetAccessibleTargetPointInDirection(MobileParty party, out CampaignVec2 targetPoint,
            Vec2 direction, float targetDistance, bool randomizeTheDirection)
        {
            float scale = 1f;
            int attempts = 15;
            float maxSq = targetDistance * targetDistance;
            MobileParty.NavigationType navigationType = party.IsCurrentlyAtSea
                ? MobileParty.NavigationType.Naval : MobileParty.NavigationType.Default;

            for (int i = 0; i < attempts; i++)
            {
                Vec2 vec = direction;
                if (randomizeTheDirection)
                {
                    float angleInRadians = 0.3f * MBRandom.RandomFloatNormal;
                    vec.RotateCCW(angleInRadians);
                }
                targetPoint = party.Position + vec * targetDistance * scale;
                scale -= 0.066f;
                if (targetPoint.DistanceSquared(party.Position) < maxSq && targetPoint.Face.IsValid())
                {
                    MapDistanceModel mapDistanceModel = Campaign.Current.Models.MapDistanceModel;
                    CampaignVec2 toPoint = party.Position;
                    if (mapDistanceModel.PathExistBetweenPoints(in targetPoint, in toPoint, navigationType)
                        && NavigationHelper.IsPositionValidForNavigationType(targetPoint.Face, navigationType)
                        && CheckIfThereIsAnyHugeObstacleBetweenPartyAndTarget(party, targetPoint.ToVec2()))
                    {
                        return true;
                    }
                }
            }
            targetPoint = party.Position;
            return false;
        }

        /// <summary>
        /// 照抄原生 `CheckIfThereIsAnyHugeObstacleBetweenPartyAndTarget`（MobilePartyAi.cs:1636-1668）：
        /// 在连线 1/4、1/2、3/4 三个位置各取一个点，三点都必须"有路回得到本队" ⇒ 中间没有断崖/海沟把路切断。
        /// </summary>
        private static bool CheckIfThereIsAnyHugeObstacleBetweenPartyAndTarget(MobileParty party, Vec2 newTargetPosition)
        {
            MobileParty.NavigationType navigationType = party.IsCurrentlyAtSea
                ? MobileParty.NavigationType.Naval : MobileParty.NavigationType.Default;
            Vec2 vec = party.Position.ToVec2();

            Vec2 pos = new Vec2((newTargetPosition.x + vec.x * 3f) * 0.25f, (newTargetPosition.y + vec.y * 3f) * 0.25f);
            CampaignVec2 fromPoint = new CampaignVec2(pos, !party.IsCurrentlyAtSea);
            if (!fromPoint.IsValid()) return false;

            Vec2 pos2 = new Vec2((newTargetPosition.x + vec.x) * 0.5f, (newTargetPosition.y + vec.y) * 0.5f);
            CampaignVec2 fromPoint2 = new CampaignVec2(pos2, !party.IsCurrentlyAtSea);
            if (!fromPoint2.IsValid()) return false;

            Vec2 pos3 = new Vec2((newTargetPosition.x * 3f + vec.x) * 0.25f, (newTargetPosition.y * 3f + vec.y) * 0.25f);
            CampaignVec2 fromPoint3 = new CampaignVec2(pos3, !party.IsCurrentlyAtSea);
            if (!fromPoint3.IsValid()) return false;

            MapDistanceModel mapDistanceModel = Campaign.Current.Models.MapDistanceModel;
            CampaignVec2 toPoint = party.Position;
            if (!mapDistanceModel.PathExistBetweenPoints(in fromPoint, in toPoint, navigationType)) return false;
            CampaignVec2 toPoint2 = party.Position;
            if (!mapDistanceModel.PathExistBetweenPoints(in fromPoint2, in toPoint2, navigationType)) return false;
            CampaignVec2 toPoint3 = party.Position;
            return mapDistanceModel.PathExistBetweenPoints(in fromPoint3, in toPoint3, navigationType);
        }
    }
}
