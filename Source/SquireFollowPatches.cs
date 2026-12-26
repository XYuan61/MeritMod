using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using Helpers;
using TaleWorlds.Library;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从部队速度修正（直接补丁 MobileParty.CalculateSpeed 返回值，绕过 PartySpeedModel 被其他mod替换的问题）：
    /// · 跟随中且在参战范围内：与玩家同速；
    /// · 跟随中但脱离范围：2倍速度快速靠近；
    /// · 独立行动：玩家速度×独立倍率（MCM可调，默认1.2）；
    /// · 遇敌逃离：玩家速度×逃离倍率（MCM可调，默认1.2）。
    /// </summary>
    [HarmonyPatch(typeof(MobileParty), "CalculateSpeed")]
    public static class SquireFollowSpeedPatch
    {
        private const float DefaultIndependentMult = 1.2f;
        private const float DefaultFleeMult = 1.2f;
        /// <summary>【荣军院村民】固定移速（维护者  定：**固定 6、不做 MCM 滑块**）</summary>
        private const float HallVillagerSpeed = 6f;
        private static bool _recursing;
        private static int _logFrameCounter;

        public static void Postfix(MobileParty __instance, ref float __result)
        {
            if (_recursing || __instance == null) return;
 // 快速分流（Deep 实测本补丁 313 万次/5 分钟、16.4 s）：
            //   ① 村民队只可能走「荣军院村」分支；
            //   ② 无队长队里只有 custom party 可能是送兵/募兵队（村民队/商队/民兵/巡逻队直接放行）；
            //   ③ 有队长队交给 IsSquire 判断。⚠️ 侍从队是 LordPartyComponent（不是 custom party），不能按 custom 过滤
 // —— 第一次分流因此把侍从队速度修正全挡掉了（真机实测确认）。
            if (__instance.IsVillager)
            {
                PostfixForHallVillager(__instance, ref __result);
                return;
            }
            Hero leader0 = __instance.LeaderHero;
            // 【专属募兵队】它**无队长**，所以下面那条侍从判据一句话就把它挡回去了；
            // 而它跟随用的 `SetMoveEscortParty` 只是原生护送指令、**本身不带任何速度**
            // ⇒ 必然被要跟的队伍甩开。单独走一条分支（判据是它身上的募兵队标记，不看队长）。
            // ⭐【侍从带队功能总开关】关闭时侍从队/专属募兵队一律不吃速度接管（走原生速度）
            if (leader0 == null)
            {
                // 【送兵队】同样**无队长**，也走独立分支（判据 = 队上的送兵哨兵值）。
                if (!__instance.IsCustomParty) return;
                if (PostfixForDeliveryParty(__instance, ref __result)) return;
                if (!MeritModSettings.SquireSystemOn) return;
                PostfixForRecruitParty(__instance, ref __result);
                return;
            }
            if (!MeritModSettings.SquireSystemOn) return;
            if (!SquireManager.IsSquire(leader0)) return;
            MobileParty main = MobileParty.MainParty;
            if (main == null || main == __instance) return;

            try
            {
                _recursing = true;
                // 读取玩家当前实际速度（进入补丁后玩家主力不是侍从，直接返回，不会无限递归）
                float playerSpeed = main.Speed;
                _recursing = false;
                if (playerSpeed <= 0.01f) return;

                float current = __result;
                SquireInfo speedInfo = SquireManager.GetSquireByHero(leader0);
                if (speedInfo == null) return;

                // MCM倍率
                float independentMult = DefaultIndependentMult, fleeMult = DefaultFleeMult;
                var ms = MeritMod.MeritModSettings.Instance;
                if (ms != null)
                {
                    independentMult = ms.SquireIndependentSpeedMult;
                    fleeMult = ms.SquireFleeSpeedMult;
                }

                float target;
                bool isFollow = speedInfo.PartyMode == SquirePartyMode.Follow
                    || speedInfo.PartyMode == SquirePartyMode.ReturnHome;
                if (isFollow)
                {
                    // 判断是否脱离参战范围
                    float joinRadius = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                    bool outOfRange = __instance.Position.DistanceSquared(main.Position) > joinRadius * joinRadius;
                    if (outOfRange)
                    {
                        // 脱离范围：2倍速度快速靠近
                        target = playerSpeed * 2f;
                    }
                    else
                    {
                        // 范围内：与玩家同速
                        target = playerSpeed;
                    }
                }
                else
                {
                    bool fleeing = __instance.ShortTermBehavior == AiBehavior.FleeToPoint
                                || __instance.ShortTermBehavior == AiBehavior.FleeToParty
                                || __instance.ShortTermBehavior == AiBehavior.FleeToGate;
                    float mult = fleeing ? fleeMult : independentMult;
                    target = MathF.Max(current, playerSpeed * mult);
                }

                // 跟随直接覆盖为目标速度；独立取较大值
                if (isFollow)
                {
                    __result = target;
                }
                else
                {
                    float delta = target - current;
                    if (delta > 0.01f) __result = target;
                }

                _logFrameCounter++;
                if (_logFrameCounter % 120 == 0)
                {
                    MeritDebug.Log("速度修正", string.Format(
                        "{0}: mode={1}, player={2:F2}, current={3:F2}, result={4:F2}",
                        leader0.Name, isFollow ? "Follow" : "Independent",
                        playerSpeed, current, __result));
                }
            }
            catch (System.Exception ex)
            {
                _recursing = false;
                MeritModSubModule.LogError("SquireFollowSpeedPatch异常", ex);
            }
        }

        /// <summary>
        /// 【荣军院村民】把**荣军院所在村庄**的村民队移速固定成 `HallVillagerSpeed`（6）。
        ///
        /// <para>**为什么**：荣军院产出的那部分按比例投进村庄库房、由村民队拉去城里卖
        /// （见 `MeritHallManager.DistributeOutputs`）⇒ 村民队的往返速度直接决定卖货回款的节奏，
        /// 而原生村民队又慢又容易在野地里被绕。维护者定：**固定 6，不做 MCM 滑块**。</para>
        ///
        /// <para>**判据**：`IsVillager` + 家乡定居点本身是荣军院村（`MeritHallManager.IsMeritHall`）。
        /// 只动我们自己村庄的村民队，别家的村民队一律不碰（返回 false ⇒ 照旧走后面的侍从/募兵队判据）。</para>
        /// </summary>
        private static bool PostfixForHallVillager(MobileParty mp, ref float __result)
        {
            try
            {
                // ⭐【荣军院功能总开关】关闭时村民移速不再接管（走原生速度）
                if (!MeritModSettings.HallSystemOn) return false;
                if (!mp.IsVillager) return false;
                Settlement home = mp.HomeSettlement;
                if (home == null || home.Village == null) return false;
                if (!MeritHallManager.IsMeritHall(home)) return false;
 // IsFishingParty 移到"确认荣军院村"之后 —— 只有真会改速度的分支才判。
                // Deep 实测原调用 122 万次/局（每帧每队伍），调整后只剩荣军院村村民队。
                if (MeritDataManager.IsFishingParty(mp)) return false; // 渔船队不是村庄贸易队（不靠港，别固定移速）

                __result = HallVillagerSpeed;
                return true;
            }
            catch (Exception ex)
            {
                // 失败不静默；但要放行（返回 false ⇒ 原生速度照旧）
                MeritModSubModule.LogError("SquireFollowSpeedPatch.荣军院村民速度异常", ex);
                return false;
            }
        }

        /// <summary>【送兵队】固定移速 5 的补丁（维护者  定：**固定 5，不做 MCM 滑块**）。</summary>
        private static readonly List<string> _deliverySpeedLogged = new List<string>();

        /// <summary>
        /// 【送兵队】把「荣军院送兵队」的移速固定成 `MeritTroopDeliveryService.DeliveryPartySpeed`（5）。
        ///
        /// <para>**为什么**：送兵队是 `CustomPartyComponent` 建的无队长自定义队，它传的
        /// `customPartyBaseSpeed` 是**识别用的哨兵值**（0.0003f 送驻军 / 0.0004f 送护民队），
        /// 不是真实速度 ⇒ 原生速度模型按"空队/无队长"算，实测心跳只有 `速度=1.0`，
        /// 押着 300 人从玩家身边走到荣军院要磨很久。维护者定：**固定 5**。</para>
        ///
        /// <para>**判据**：`MeritTroopDeliveryService.HasDeliveryMark(mp)`（`IsCustomParty` + 哨兵值），
        /// 与识别送兵队用的是**同一处**判据，不另写一份。放在 `LeaderHero` 判空**之前** ——
        /// 这支队正是无队长的。</para>
        ///
        /// <para>**哨兵值不受影响**：`CustomPartyBaseSpeed` 只被我们当标记读，从不写回，
        /// 所以固定速度不会破坏识别。</para>
        /// </summary>
        private static bool PostfixForDeliveryParty(MobileParty mp, ref float __result)
        {
            try
            {
                // ⭐【荣军院功能总开关】关闭时不再接管（与村民那条同口径）
                if (!MeritModSettings.HallSystemOn) return false;
                // 便宜的预筛：送兵队必然是我们自己建的 custom party（避免每帧对全部队伍做组件判空）
                if (!mp.IsCustomParty) return false;
                if (!MeritTroopDeliveryService.HasDeliveryMark(mp)) return false;

                float before = __result;
                __result = MeritTroopDeliveryService.DeliveryPartySpeed;

                // 每支队只留一行正面到达证据（热路径：先查 List 再拼串；送兵队每次都是新队，
                // 用有界 List 就够了 —— 不做无上限的静态集合）
                string id = mp.StringId;
                if (!string.IsNullOrEmpty(id) && !_deliverySpeedLogged.Contains(id))
                {
                    if (_deliverySpeedLogged.Count < 64) _deliverySpeedLogged.Add(id);
                    MeritDebug.Log("送兵", string.Format(
                        "移速接管：{0} 固定为 {1:0.0}（接管前 {2:0.0}）",
                        id, MeritTroopDeliveryService.DeliveryPartySpeed, before));
                }
                return true;
            }
            catch (Exception ex)
            {
                // 失败不静默；但要放行（返回 false ⇒ 原生速度照旧）
                MeritModSubModule.LogError("SquireFollowSpeedPatch.送兵队速度异常", ex);
                return false;
            }
        }

        /// <summary>【专属募兵队】目标速度 = 被跟随队伍速度 × 本倍率（略快一点，用来追上而不是勉强并列）</summary>
        private const float RecruitPartySpeedMult = 1.05f;

        /// <summary>
        /// 【专属募兵队】的速度修正（`SquireRecruitPartyService` 派出去的那支**无队长**小队）。
        ///
        /// <para>**为什么必须单独做**：募兵队是 `CustomPartyComponent` 建的、`LeaderHero` 恒为 null，
        /// 上面那条 `SquireManager.IsSquire(LeaderHero)` 的判据一句话就把它挡回去；
        /// 而它跟随用的 `SetMoveEscortParty` 只是原生护送指令、**本身不带任何速度**
        /// ⇒ 它必然被要跟的侍从队（有 ×1.2 独立倍率）甩在身后，表现为「一直掉队、招不到人」。</para>
        ///
        /// <para>**目标速度**：取「要跟的那支队」的当前速度 × 1.05。
        /// 招募阶段它跟侍从队、返航阶段跟玩家主力 —— 两者取**较大值**即可覆盖，不必分辨当前在跟谁，
        /// 差出来的那一点正好当追上的余量。</para>
        /// </summary>
        private static void PostfixForRecruitParty(MobileParty mp, ref float __result)
        {
            try
            {
                if (!SquireRecruitPartyService.HasRecruitPartyMark(mp)) return;
                Hero squire = SquireRecruitPartyService.GetOwnerSquire(mp);
                if (squire == null) return;

                // ⚠️ 读别的队的速度会**重入本补丁**（`MobileParty.Speed` → `CalculateSpeed`）：
                //    用 `_recursing` 把它挡住，拿到的是未经修正的原始速度 —— 正是要的基准。
                _recursing = true;
                MobileParty squireParty = squire.PartyBelongedTo;
                float baseSpeed = (squireParty != null && squireParty.IsActive && squireParty != mp)
                    ? squireParty.Speed : 0f;
                MobileParty main = MobileParty.MainParty;
                if (main != null && main != mp)
                {
                    float mainSpeed = main.Speed;
                    if (mainSpeed > baseSpeed) baseSpeed = mainSpeed;
                }
                _recursing = false;

                if (baseSpeed <= 0.01f) return;
                float want = baseSpeed * RecruitPartySpeedMult;
                if (want > __result) __result = want;
            }
            catch (Exception ex)
            {
                _recursing = false;   // 卡住的话整条侍从速度链都会失灵，异常时务必复位
                MeritModSubModule.LogError("SquireFollowSpeedPatch.募兵队异常", ex);
            }
        }
    }

        /// 军团拦截：侍从是私兵，默认不加入任何军团；档位由 MCM「侍从部队加入军团」控制。
    /// MobileParty.Army 的 setter 在 value!=null 时执行 OnAddPartyInternal，是所有入军路径的唯一下游，在此一处按档放行/拦截；退团放行。
    /// 档位：0 = 不加入（拦所有）/ 1 = 玩家可以拉（只放行玩家自己当军团长的军团）/ 2 = 全部领主可以拉（全放行）。
    /// ⚠️ 放行 ≠ 一定能拉：原生还有自己的门槛（玩家侧 40% 队伍比例、AI 侧比例/距离/影响力），那些不归我们改。
    /// </summary>
    [HarmonyPatch(typeof(MobileParty), "Army", MethodType.Setter)]
    public static class SquireArmyJoinBlockPatch
    {
        public static bool Prefix(MobileParty __instance, Army value)
        {
            try
            {
                // 退团 / 玩家主力 / 非侍从：一律放行（与旧行为一致）
                if (value == null || __instance == null) return true;
                if (__instance.IsMainParty) return true;
                if (__instance.LeaderHero == null || !SquireManager.IsSquire(__instance.LeaderHero)) return true;

                int mode = MeritModSettings.SquireArmyJoinModeIndex;
                bool playerArmy = value.LeaderParty == MobileParty.MainParty;
                bool allowed = mode >= 2 || (mode == 1 && playerArmy);
                string leaderName = value.LeaderParty?.LeaderHero?.Name?.ToString() ?? "null";
                if (allowed)
                {
                    // 入军本来就是低频事件，放行也留一行（否则"没拦"与"没跑到"同形）
                    MeritDebug.LogPermanent("军团拦截", string.Format(
                        "放行侍从部队加入军团（档位={0}, 玩家军团={1}）: {2} (id={3}), 军团长={4}",
                        mode, playerArmy, __instance.LeaderHero.Name, __instance.LeaderHero.StringId, leaderName));
                    return true;
                }

                // 玩家手动拉被拦时给屏幕提示；AI 军团被拦不打扰玩家
                if (playerArmy)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "侍从是私兵，当前设置不允许加入军团（MCM → 侍从带队功能 → 侍从部队加入军团）", Colors.Yellow));
                }
                MeritDebug.LogPermanent("军团拦截", string.Format(
                    "阻止侍从部队加入军团（档位={0}, 玩家军团={1}）: {2} (id={3}), 军团长={4}",
                    mode, playerArmy, __instance.LeaderHero.Name, __instance.LeaderHero.StringId, leaderName));
                return false;
            }
            catch (Exception ex)
            {
                // 异常放行原生：宁可让它加入，也不能因为拦截逻辑炸掉导致入军流程卡死
                MeritModSubModule.LogError("SquireArmyJoinBlockPatch异常（放行原生）", ex);
                return true;
            }
        }

        /// <summary>
        /// 放行后补一步：立刻朝军团长靠拢，让原生 `Army.Tick` 的合并判据
        /// （`ShortTermTargetParty == LeaderParty`）成立 ⇒ 侍从才会真正并入军团。
        /// ⚠️ Prefix 返回 false（被拦）时本方法也可能执行 ⇒ 必须确认 `Army` 真的设上了。
        /// </summary>
        static void Postfix(MobileParty __instance, Army value)
        {
            try
            {
                if (value == null || __instance == null) return;
                if (__instance.Army != value) return;   // 被 Prefix 拦掉 / 没设上
                if (__instance.LeaderHero == null || !SquireManager.IsSquire(__instance.LeaderHero)) return;
                SquirePartyBrain.EnsureArmyMove(__instance);
                SquireFollowBehavior.MarkAwaitingMerge(__instance.LeaderHero);   // 真正并入那一刻打一行判据
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireArmyJoinBlockPatch.Postfix异常", ex); }
        }
    }

    /// <summary>
    /// 自主决策锁：仅锁"跟随中"的侍从（强制false，原生不重评initiative，保证队形不被回领地/巡逻等覆盖）。
    /// Idle 空闲侍从不锁，原生避战/机动等自主行为正常生效，增强存活率。
    /// </summary>
    // 【已迁移到 GameModel】原 SquireFollowInitiativeLockPatch（Harmony 拦
    // DefaultMobilePartyAIModel.ShouldPartyCheckInitiativeBehavior）已移除，
    // 改为在 MeritMobilePartyAIModel 中覆写同一方法（官方 Model 扩展点）。

    /// <summary>
    /// 自建部队AI（核心）：接管 MobilePartyAi.GetBehaviors。
    /// Follow：输出 GoToPoint 到 Brain 算出的"玩家位置+扇形编队位"，跳过全部原生逻辑，由 SetAiBehavior 直奔该点；
    /// Idle/其他：放行原生（DefaultBehavior 已被设为巡逻最近定居点，且 initiative 不锁，含原生避战）。
    /// </summary>
    [HarmonyPatch(typeof(MobilePartyAi), "GetBehaviors")]
    public static class SquireFollowAiPatch
    {
        private static int _dbg;
        public static bool Prefix(
            MobilePartyAi __instance,
            out AiBehavior bestAiBehavior,
            out IInteractablePoint behaviorObject,
            out CampaignVec2 bestTargetPoint)
        {
            // ⭐【侍从带队功能总开关】关闭时完全放行原生 AI（连诊断日志一并停掉）
            if (!MeritModSettings.SquireSystemOn)
            {
                bestAiBehavior = AiBehavior.Hold;
                behaviorObject = null;
                bestTargetPoint = CampaignVec2.Zero;
                return true;
            }

            MobileParty mp = SquireAiFieldCache.GetParty(__instance);
 // 非侍从队直接放行（原逻辑对它们也走到尾路，但中间会做诊断日志/多次判断；
            // Deep 实测本 Prefix 41 万次/5 分钟 3.3 s）。侍从队以外的最终结果本来就是放行原生。
            if (mp == null || mp.LeaderHero == null || !SquireManager.IsSquire(mp.LeaderHero))
            {
                bestAiBehavior = AiBehavior.Hold;
                behaviorObject = null;
                bestTargetPoint = CampaignVec2.Zero;
                return true;
            }
            // 【募兵诊断】每帧路过这里的证据，并**当场把后面分流要用的判据全打出来**
            //（只对正在跑募兵任务的侍从输出；节流按阶段独立，不会被后续分支日志吞掉）
            if (mp != null)
            {
                SquireInfo enterInfo = SquireManager.GetSquireByHero(mp.LeaderHero);
                SquirePartyBrain.RecruitDiag(mp, "GB-进入",
                    "IsSquireParty=" + SquirePartyBrain.IsSquireParty(mp)
                    + " di=" + (enterInfo != null ? "有" : "null")
                    + " dm=" + (enterInfo != null ? enterInfo.PartyMode.ToString() : "?")
                    + " IsFollow=" + SquireFollowBehavior.IsFollowingParty(mp));
            }
            // ⭐【返航并入跟随】Returning / ReturnHome 也走"往玩家身边去"这一条：
            //   强制避敌停用后（`_废弃功能\09`），返航的"回程"与跟随本质是同一条路 ——
            //   都是朝玩家身边去；途中避不避由原生的 ShouldConsiderAvoiding + Flee 算法决定。
            //   ⚠️ 别把返航排除在这里：排除就会掉到链尾，链尾的原生逻辑并不知道"该跟随玩家"。
            bool returnMode = false;
            if (mp != null && SquirePartyBrain.IsSquireParty(mp))
            {
                SquirePartyMode m0 = SquirePartyBrain.GetMode(mp.LeaderHero);
                returnMode = m0 == SquirePartyMode.Returning || m0 == SquirePartyMode.ReturnHome;
            }
            // 军团保险闸：在军团里一律交还原生（原生 TickInternal 的军团闸本会挡住这条路，
            // 这里再守一层，防止未来有别的路径直接调 GetBehaviors）
            if (mp != null && mp.Army != null)
            {
                bestAiBehavior = AiBehavior.Hold;
                behaviorObject = null;
                bestTargetPoint = CampaignVec2.Zero;
                return true;
            }
            // 战团队员协同：当队长有独立活跃部队时，队员按战团逻辑随行（战斗支援 > 随队长进城 > 三角形队列随行）
            if (mp != null && mp.LeaderHero != null && WarbandManager.IsMember(mp.LeaderHero))
            {
                SquireWarband wb = WarbandManager.GetWarbandByHero(mp.LeaderHero);
                MobileParty wbLeader = wb != null ? WarbandManager.GetLeaderParty(wb) : null;
                if (wbLeader != null && wbLeader.IsActive)
                {
                    if (wbLeader.MapEvent != null && mp.MapEvent == null)
                    {
                        SquirePartyBrain.EnsureLeaveSettlementForMove(mp, AiBehavior.GoToPoint);
                        bestAiBehavior = AiBehavior.GoToPoint;
                        behaviorObject = null;
                        bestTargetPoint = wbLeader.Position;
                        return false;
                    }
                    Settlement stayWb = SquirePartyBrain.EnsureWarbandMemberEnterSettlement(mp, wbLeader);
                    if (stayWb != null)
                    {
                        bestAiBehavior = AiBehavior.GoToSettlement;
                        behaviorObject = stayWb.Party;
                        bestTargetPoint = stayWb.GatePosition;
                        return false;
                    }
                    SquirePartyBrain.EnsureLeaveSettlementForMove(mp, AiBehavior.GoToPoint);
                    bestAiBehavior = AiBehavior.GoToPoint;
                    behaviorObject = null;
                    bestTargetPoint = SquirePartyBrain.GetWarbandFollowTarget(mp, wb);
                    return false;
                }
            }
            // 跟随：完全接管，直奔玩家正后方扇形编队点
            if (SquireFollowBehavior.IsFollowingParty(mp) || returnMode)
            {
                SquirePartyBrain.RecruitDiag(mp, "GB-跟随拦截", "被跟随分支拦截（募兵模式下不该发生）");
                // 玩家在定居点内 → 侍从一并进城并**留在城里**。补回原生 GetFollowBehavior 自带的进城分支
                // （MobilePartyAi.cs:674-680）——它被本补丁的接管绕过了。
                // ⚠️⚠️ 必须**照抄原生的返回形态**：原生返回
                //     `shortTermBehavior = GoToSettlement; shortTermTargetSettlement = 玩家所在城;`
                //   并由 `:606-608` 翻成 `behaviorObject = shortTermTargetSettlement.Party`
                //   ⇒ 于是 `ShortTermTargetSettlement == CurrentSettlement`
                //   ⇒ 拿到原生"离开定居点"巡检的**免死金牌**（`MobileParty.cs:4091` 的豁免判据之一：
                //      `((ShortTermTargetSettlement != null || TargetSettlement == CurrentSettlement)
                //        && ShortTermTargetSettlement == CurrentSettlement)`）。
                // ⚠️ 以前这里只返回 `Hold`：`Hold` 本身也在豁免名单里，但**没有任何原生路径替我们维持它** ——
                //   `DefaultBehavior` 一变就触发 `RecalculateShortTermBehavior()`（`MobileParty.cs:733-740`）
                //   重写 `ShortTermBehavior`（例如 `DefaultBehavior == GoToPoint` ⇒ 直接改回 GoToPoint）
                //   ⇒ 下一轮巡检把队伍请出城、我们再塞回去 ⇒ **来回进出**
                //   （ 实测：26 秒里"一并进城"27 次，约每 0.8 秒一次＝每个 AI tick 一次）。
                Settlement stay = SquirePartyBrain.EnsureFollowEnterSettlement(mp);
                if (stay != null)
                {
                    bestAiBehavior = AiBehavior.GoToSettlement;
                    behaviorObject = stay.Party;
                    bestTargetPoint = stay.GatePosition;
                    return false;
                }
                // 玩家已出城：若侍从仍留在城内，先离城再跟随
                SquirePartyBrain.EnsureLeaveSettlementForMove(mp, AiBehavior.GoToPoint);

                bestAiBehavior = AiBehavior.GoToPoint;
                behaviorObject = null;
                bestTargetPoint = SquirePartyBrain.GetFollowTarget(mp);
                if ((++_dbg % 120) == 0)
                    MeritDebug.Log("侍从AI", "GetBehaviors接管跟随: " + (mp?.LeaderHero?.Name?.ToString() ?? "?") + " -> " + bestTargetPoint.ToVec2());
                return false;
            }
            // Raid 遇压倒性敌军：接管为朝避让点逃离；无威胁时放行原生继续劫掠
            if (mp != null && SquirePartyBrain.IsSquireParty(mp)
                && SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.Raid)
            {
                CampaignVec2? flee = SquirePartyBrain.EvaluateRaidFleePoint(mp);
                if (flee.HasValue)
                {
                    bestAiBehavior = AiBehavior.FleeToPoint;
                    behaviorObject = null;
                    bestTargetPoint = flee.Value;
                    return false;
                }
            }
            // Harass/Assassinate/ReturnHome/Returning/Recruit：走自建决策（遇敌进攻、强敌龟缩/拉开、俘虏上交、
            // 战损龟缩、返航避敌、**募兵**）。
            // ⚠️ `Recruit` 是  补进来的：`TryAutoRecruit` 的**每帧**入口只在这里
            // （另一处是每小时 `RefreshAll → ApplyModeOrder`）。之前漏掉它的实测后果有两条：
            //   ① 募兵期间侍从的移动基本交给原生 AI，与我们每小时下的指令交替 ⇒「走两步回一次头」；
            //   ② 「在定居点里招」那个分支要求 `mp.CurrentSettlement != null`，而 AI 部队进村是**路过式**的，
            //      每小时恰好逮到那一刻的概率极低 ⇒ 侍从只在村口进进出出、一个兵都招不到。
            // ⚠️ `Returning`（击溃重建返航）是同一批补的：`DirectIndependentParty` 内部明明处理了
            //    `Returning`/`ReturnHome` 两种返航，白名单却只放行了后者 ⇒ 那条分支**永远进不去**。
            // Patrol/Idle（阶段二/三改造）：不再接管，放行原生 —— 原生 case AiBehavior.PatrolAroundPoint
            // （MobilePartyAi.cs:542）会自行选择陆地/海上巡逻算法，自带锁点（离目标点还远就不换点）、
            // 朝向偏置、概率门控、海军安全区避让；巡逻半径由 MeritMobilePartyAIModel.GetPatrolRadius
            // 提供（侍从领地半径），巡逻锚点由 SquirePartyBrain.PickPatrolAnchorFrom 在
            // 「主城/城堡 + 各附属村庄」之间轮换；领地圆集仍由 SquirePartyBrain 负责索敌与追击判定。
            // 空闲(Idle)同样表现为原生巡逻 —— ApplyModeOrder 已按固定待命锚点下过巡逻令。
            if (mp != null && SquirePartyBrain.IsSquireParty(mp))
            {
                SquireInfo di = SquireManager.GetSquireByHero(mp.LeaderHero);
                SquirePartyMode dm = di?.PartyMode ?? SquirePartyMode.Idle;
                // ⚠️ ReturnHome / Returning **不在这里**：它们已在上面并入跟随分支
                if (dm == SquirePartyMode.Harass || dm == SquirePartyMode.Assassinate
                    || dm == SquirePartyMode.Recruit)
                {
                    SquirePartyBrain.AiDirective dir = SquirePartyBrain.DirectIndependentParty(mp, di);
                    SquirePartyBrain.TraceIfChanged(mp, dir);
                    SquirePartyBrain.RecruitDiag(mp, "GB-决策",
                        dir != null ? ("已接管 → " + dir.Behavior) : "DirectIndependentParty 返回 null（没出 directive）");
                    if (dir != null)
                    {
                        SquirePartyBrain.EnsureLeaveSettlementForMove(mp, dir.Behavior);
                        SquireNavalHelper.FixDirectivePoint(mp, dir); // 去定居点补门/港点，点类指令吸附可通行面，防直线卡山/卡岸
                        bestAiBehavior = dir.Behavior;
                        behaviorObject = dir.Object;
                        bestTargetPoint = dir.Point;
                        return false;
                    }
                }
            }
            // 【募兵诊断】走到尾路（放行原生）—— 把**所有**关键判据一并打出来，免得再靠推理：
            // `IsSquireParty` / `GetSquireByHero` 是否为 null / `dm` 到底是什么值 / `IsFollowingParty`。
            if (mp != null)
            {
                SquireInfo diagInfo = SquireManager.GetSquireByHero(mp.LeaderHero);
                SquirePartyBrain.RecruitDiag(mp, "GB-放行原生",
                    "IsSquireParty=" + SquirePartyBrain.IsSquireParty(mp)
                    + " di=" + (diagInfo != null ? "有" : "null")
                    + " dm=" + (diagInfo != null ? diagInfo.PartyMode.ToString() : "?")
                    + " IsFollow=" + SquireFollowBehavior.IsFollowingParty(mp)
                    + " Leader=" + (mp.LeaderHero != null ? mp.LeaderHero.StringId : "null"));
            }
            // ⭐【接入自建链】走到这条尾路 = 链头没命中（Patrol / Idle / Garrison 已在城内 / Raid 无威胁…）。
            //   这里**不再放行回原生 `MobilePartyAi`**，而是交给自建链 ——
            //   自建链的链尾就是照抄来的原生 `GetBehaviors`，所以**行为等价**，
            //   但「按 mode 分白名单」这个形状消失了：任何 mode 都由同一条链处理，
            //   漏了就是掉到链尾的原生逻辑（可解释），而不是静默切到另一套实现。
            // ⚠️ 落地仍由原生 `MobilePartyAi.TickInternal` 在拿到本 Prefix 的 out 之后完成
            //   （我们 patch 的是 `GetBehaviors`，那一步天然还在）⇒ 这里只管输出三元组。
            if (mp != null && SquirePartyBrain.IsSquireParty(mp))
            {
                if (SquirePartyAi.TryDecide(mp, out bestAiBehavior, out behaviorObject, out bestTargetPoint))
                    return false;
            }
            // 侍从以外，或自建链拿不到决策（功能关/异常）：赋默认 out 后放行原生
            bestAiBehavior = AiBehavior.Hold;
            behaviorObject = null;
            bestTargetPoint = CampaignVec2.Zero;
            return true;
        }
    }

    /// <summary>MobilePartyAi 私有字段反射缓存（避免依赖 Harmony ___字段名注入的不确定性）</summary>
    internal static class SquireAiFieldCache
    {
        private static FieldInfo _partyField;
        private static FieldInfo _nextCheckField;
 // 反射读 _mobileParty 是每帧热点（Deep 实测两处 AI 钩子合计 433 万次调用），
        // 用弱引用表缓存 AI→Party 映射（字段在 AI 创建时设置，之后不变）。
        private static readonly ConditionalWeakTable<MobilePartyAi, MobileParty> _partyCache =
            new ConditionalWeakTable<MobilePartyAi, MobileParty>();

        public static MobileParty GetParty(MobilePartyAi ai)
        {
            if (ai == null) return null;
            MobileParty cached;
            if (_partyCache.TryGetValue(ai, out cached)) return cached;
            if (_partyField == null) _partyField = AccessTools.Field(typeof(MobilePartyAi), "_mobileParty");
            MobileParty p = _partyField != null ? _partyField.GetValue(ai) as MobileParty : null;
            if (p == null) return null;
            return _partyCache.GetValue(ai, delegate (MobilePartyAi k) { return p; });
        }

        public static void SetNextCheckNow(MobilePartyAi ai)
        {
            if (ai == null) return;
            if (_nextCheckField == null) _nextCheckField = AccessTools.Field(typeof(MobilePartyAi), "_nextAiCheckTime");
            _nextCheckField?.SetValue(ai, CampaignTime.Now);
        }
    }

    /// <summary>
    /// 实时跟随：原生 MobilePartyAi.Tick 内部用 _nextAiCheckTime 门控，约0.25游戏小时才 TickInternal 一次，
    /// 导致跟随部队朝"旧锚点"走、一段段跳。对跟随中的侍从每次 Tick 都把门控时间拨到当前，
    /// 使其每帧都进入 GetBehaviors 刷新编队目标点（Campaign 每帧对所有部队调一次 Ai.Tick）。
    /// </summary>
        [HarmonyPatch(typeof(MobilePartyAi), "Tick")]
        public static class SquireAiRealtimePatch
        {
            public static void Prefix(MobilePartyAi __instance)
            {
                MobileParty mp = SquireAiFieldCache.GetParty(__instance);
                if (mp != null && mp.LeaderHero != null && SquireManager.IsSquire(mp.LeaderHero)
                    && (SquireFollowBehavior.IsFollowingParty(mp)
                        || SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.Raid
                        // Patrol/Idle 已交还原生（阶段二/三）：原生巡逻自带锁点、不需要每帧重算，
                        // 故不再拨门控时间，它们按原生 AiCheckInterval(0.25h) 思考。
                        || SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.Harass
                        || SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.Assassinate
                        || SquirePartyBrain.GetMode(mp.LeaderHero) == SquirePartyMode.ReturnHome))
                {
                    SquireAiFieldCache.SetNextCheckNow(__instance);
                }
            }
        }

    /// <summary>
    /// 部队上限补偿：侍从独立带队部队也计入家族 WarPartyComponents，会占用原生带队名额。
    /// 对玩家家族，把上限 += 当前侍从带队部队数，做到"侍从部队不占正常同伴部队名额"。
    /// </summary>
    // 【已迁移到 GameModel】原 SquirePartyLimitPatch（Harmony 拦 DefaultClanTierModel.GetPartyLimitForTier）
    // 已移除，改为 MeritClanTierModel 覆写同一方法（官方 Model 扩展点）。

    /// <summary>
    /// 阻断"侍从独立部队自动遭遇玩家"：侍从跟随/行动时会永久贴在玩家遭遇半径内，
    /// EncounterManager 每帧做自动遭遇检测，导致对话刚结束、时间流逝又反复弹出与玩家的遭遇/对话。
    /// 根因：CanPartyInteract 只检查"被接近目标(玩家)"的 ShouldBeIgnored，给侍从设 IgnoreForHours 无效。
    /// 这里在自动遭遇入口拦截"发起方=玩家侍从 且 交互目标=玩家主力"的情况。
    /// 玩家主动点击侍从对话、我方任务汇报(RestartPlayerEncounter直接调用)均不走此自动检测，不受影响。
    /// </summary>
    /// <summary>
    /// 侍从等级带兵上限：侍从独立部队的成员上限按等级固定为 一级25/二级50/三级100，
    /// 覆盖原生按领导力/家族等级计算的上限；0级(旧档战功不足1000)不覆盖。
    /// </summary>
    // 【已迁移到原生事件】原 SquireBlockVanillaPartyPatch1 / SquireBlockVanillaPartyPatch2 两个 Harmony 补丁
    // （拦 Hero.CanLeadParty 与 Hero.CanBeGovernorOrHavePartyRole 并用 Postfix 置 false）已移除。
    // 现改为在 SquireFollowBehavior.RegisterEvents 中订阅官方事件：
    //   CampaignEvents.CanHeroLeadPartyEvent / CampaignEvents.CanBeGovernorOrHavePartyRoleEvent
    // 语义完全等价 —— 原生这两个方法体就是「bool result = true; 派发事件(ref result); return result」
    // （Hero.cs:1855 / Hero.cs:1982），我们只是在事件里把 result 改成 false。

    /// <summary>
    /// 【根治】直接改 PartyBase.PartySizeLimit 的 getter 返回值。
    /// 家族界面X/X、右侧详情、部队规模判定全部读这个属性；不依赖 PartySizeLimitModel 具体实现，
    /// 即使其他mod替换了部队规模模型也必定命中（DefaultPartySizeLimitModel补丁作为双保险保留）。
    /// </summary>
    [HarmonyPatch(typeof(PartyBase), "get_PartySizeLimit")]
    public static class SquireRankSizeLimitGetterPatch
    {
        public static void Postfix(PartyBase __instance, ref int __result)
        {
            try
            {
                if (__instance == null || !__instance.IsMobile) return;
                MobileParty mp = __instance.MobileParty;
                if (mp == null) return;

                Hero leader = mp.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader))
                {
                    // ⭐ 不是我方侍从 ⇒ 仍可能是我方**其它**部队（驻军 / 护民队 / 募兵队 / 车队 / 送兵队）：
                    //   引擎 `GetGameModel<T>` 取「最后注册」的模型 ⇒ 只要别的部队上限 mod 比我们后加载，
                    //   我们的 GameModel 就整个不被调用。这条兜底保证**我方上限照样生效、且只作用于我方部队**。
                    //   ⚠️ 便宜的前置筛：这五类全是 CustomParty ⇒ 香草部队在这一行就返回，不进来分类。
                    if (!mp.IsCustomParty) return;
                    int own = MeritPartySizeLimitModel.GetMeritPartyCap(mp);
                    if (own > 0) __result = own;
                    return;
                }

                int cap = SquireRank.GetLeaderCap(leader);
                // ⚠️⚠️【必须在这里也加临时上限】本补丁是 `PartyBase.get_PartySizeLimit` 的 **Postfix**，
                // 它**直接覆盖 `__result`** ⇒ 会把 `MeritPartySizeLimitModel` 算出来的值整个盖掉。
                // 也就是说「只改 model」在这条路上**永远不会生效** ——  为此绕了好几轮：
                // 诊断里 `缓存值=56`、`Explainer=56`、`model直调=56`，唯独 `PartySizeLimit` 坚定返回 25，
                // 就是这里盖的（维护者一句「侍从部队有自己的上限修正」点破了）。
                // 口径与 `MeritPartySizeLimitModel` 保持一致：任务在跑时 = 下令那刻人数 + 本次需求。
                int grant = SquireRecruitPartyService.GetCapGrant(leader);
                if (grant > cap) cap = grant;
                if (cap > 0) __result = cap;
            }
            catch (Exception ex) { MeritModSubModule.LogError("PartySizeLimit 兜底补丁异常", ex); }
        }
    }

    /// <summary>
    /// 【募兵交付·即时收尾】原生部队界面关闭的**同一个调用栈**里，把「已开过交付界面的募兵任务」当场收尾。
    /// 【为什么需要】原先只靠 `SquireRecruitPartyService.TickJob` **每小时**轮询 `IsPartyScreenOpen()`
    /// 来判「玩家关掉界面了没有」，所以关界面到状态刷新之间有一拍延迟 —— 实测表现是：
    /// 「取完兵再跟侍从对话，他**还让玩家接收部队**」（任务没清 ⇒ `HasActiveJob` 仍为 true ⇒
    /// 对话仍走募兵分支；模式也还没切回 `Follow`）。维护者  报的就是这个。
    /// 这里挂原生关闭入口（与 `GarrisonAndRescuePatches.PartyScreenClosePatch` 挂同一个方法，
    /// Harmony 允许多个补丁共存），**当场**收尾；`TickJob` 那条轮询保留作兜底。
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenHelper), "ClosePartyPresentation")]
    public static class SquireRecruitDeliverClosePatch
    {
        public static void Postfix()
        {
            try { SquireRecruitPartyService.OnPartyScreenClosed(); }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitDeliverClosePatch异常", ex); }

            // 【解散部队】同一个"关界面"时机：解散流程也在这里收尾
            // （它自带"有没有待处理解散"的判据，与募兵交付互不干扰）
            try { SquirePartyDisbandService.OnScreenClosed(); }
            catch (Exception ex) { MeritModSubModule.LogError("解散部队收尾异常", ex); }
        }
    }

    /// <summary>家族界面部队列表：侍从部队行在"当前/上限"后追加等级战斗职位与战功升级进度</summary>
#if VERSION_1_5
    // ⚠️ 1.5.7：`ClanPartyItemVM` 变成抽象类、`UpdateProperties()` 是 `public abstract void`
    //    ⇒ Harmony **不能 patch 抽象方法**（"Abstract methods cannot be prepared"），
    //    而那一步会让整个 `PatchAll` 抛异常 ⇒ **同一批里后面的补丁类全部不挂**。
    //    实现分别在 `ClanPartyItemWithPartyVM` / `ClanPartyItemWithHeroVM` ⇒ 两个都挂，逻辑共用。
    [HarmonyPatch(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanPartyItem.ClanPartyItemWithPartyVM), "UpdateProperties")]
    public static class SquireClanPartyRankTextPatch
    {
        public static void Postfix(ClanPartyItemVM __instance) { SquireClanPartyRankText.Apply(__instance); }
    }

    [HarmonyPatch(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.ClanPartyItem.ClanPartyItemWithHeroVM), "UpdateProperties")]
    public static class SquireClanPartyRankTextPatchHero
    {
        public static void Postfix(ClanPartyItemVM __instance) { SquireClanPartyRankText.Apply(__instance); }
    }
#endif

    /// <summary>位阶文本的共用实现（1.5 的两个子类与 1.4 的单一类都调它）</summary>
    public static class SquireClanPartyRankText
    {
        public static void Apply(ClanPartyItemVM __instance)
        {
            try
            {
                PartyBase pb = __instance?.Party;
                Hero leader = pb?.MobileParty?.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return;
                int merit = SquireRank.GetSquireMerit(leader);
                int rank = SquireRank.GetRankByMerit(merit);
                // 仅追加当前位阶名称（见习侍从/熟练侍从/见习骑士）
                __instance.PartySizeText = string.Format("{0}  {1}", __instance.PartySizeText, SquireRank.GetRankName(rank));
            }
            catch { }
        }
    }

#if !VERSION_1_5
    [HarmonyPatch(typeof(ClanPartyItemVM), "UpdateProperties")]
    public static class SquireClanPartyRankTextPatch
    {
        public static void Postfix(ClanPartyItemVM __instance) { SquireClanPartyRankText.Apply(__instance); }
    }
#endif

    // 【已迁移到 GameModel】原 SquireRankPartySizePatch 与 SquireRankAssumedSizePatch
    // （Harmony 分别拦 DefaultPartySizeLimitModel.GetPartyMemberSizeLimit 与
    //   GetAssumedPartySizeForLordParty）已移除，改为 MeritPartySizeLimitModel 覆写这两个方法。

    /// <summary>超编兜底：分兵完成若仍超位阶上限(如其他mod绕过界面限制)，侍从口吻提醒但不返还，由玩家自行调整</summary>
    [HarmonyPatch(typeof(PartyScreenHelper), "OpenScreenAsCreateClanPartyForHeroPartyScreenClosed")]
    public static class SquireCreatePartyOvercapWarnPatch
    {
        public static void Postfix(PartyBase leftOwnerParty, TroopRoster leftMemberRoster, bool fromCancel)
        {
            try
            {
                if (fromCancel || leftMemberRoster == null) return;
                Hero hero = leftOwnerParty?.MobileParty?.LeaderHero;
                if (hero == null)
                {
                    // 新队引用尚未就绪时退化为按待建队长id取
                    string lid = PartyScreenSession.PendingCreatePartyLeaderId;
                    if (!string.IsNullOrEmpty(lid))
                    {
                        // Hero 由 CampaignObjectManager 管理；MBObjectManager.GetObject<Hero> 恒 null
                        // （同一个根因在  的「分封/转职失效」已修过一次，这里是漏网的两处）。
                        try
                        {
                            CampaignObjectManager com = Campaign.Current != null ? Campaign.Current.CampaignObjectManager : null;
                            hero = com != null ? com.Find<Hero>(lid) : null;
                        }
                        catch { hero = null; }
                    }
                }
                if (hero == null || !SquireManager.IsSquire(hero)) return;
                int cap = SquireRank.GetLeaderCap(hero);
                int cnt = leftMemberRoster.TotalManCount;

                // ⭐  维护者要求：**侍从独立带队 ⇒ 自动撤衔、释放职位名额**
                //   （职位名额 = 家族等级 × 2，而"已晋升的侍从"也算持有职位者 —— 他带兵出门就不该再占主队的坑）
                //   ⚠️ 只在"真的建了队"时做：`fromCancel` 已在上面早退，这里的新队领袖就是他本人。
                try
                {
                    VeteranRecord trec = HeroMeritArchiveService.FindRecord(hero);
                    MeritCombatRoleKind had = trec != null ? MeritCombatRoleService.GetKind(trec) : null;
                    if (had != null && MeritCombatRoleService.Revoke(trec))
                    {
                        MeritModSubModule.LogInfo(string.Format(
                            "[职位] 侍从 {0} 独立带队 ⇒ 已撤销职位「{1}」并释放名额（当前 {2}/{3}）",
                            hero.Name, had.Name, MeritCombatRoleService.CountTitledActive(), MeritCombatRoleService.GetTitleCap()));
                    }
                }
                catch (System.Exception tex) { MeritModSubModule.LogError("带队撤衔异常（不影响带队）", tex); }
                if (cap > 0 && cnt > cap)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0}：老大，我眼下最多带得动{1}人，这回分了{2}人，怕是指挥不动，还请您调整。",
                            hero.Name, cap, cnt)));
                }
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("侍从超编提醒异常", ex); }
        }
    }

    /// <summary>
    /// 【带队成功 ⇒ 自动撤衔、释放职位名额】（ 维护者要求）
    ///
    /// ⚠️ 为什么挂这里、而不是 `OpenScreenAsCreateClanPartyForHeroPartyScreenClosed`：
    ///   维护者实测那次（`rgl_log_11456` 11:27）—— 建队界面**确实关闭了**
    ///   （`11:27:54.945 OnPartyScreenClosed: fromCancel=False` → `11:27:55.031 完成关闭`），
    ///   而那个 `...PartyScreenClosed` 回调**一行痕迹都没有** ⇒ **它在这条流程里根本没被调用**
    ///   （它本来是给"超编提醒"用的，历史上也从没见它触发过 —— 我上次是照名字挑的，选错了）。
    ///   ⇒ 改挂**每次关界面都会走**的 `PartyScreenLogic.OnPartyScreenClosed`
    ///     （`GarrisonAndRescuePatches.cs:185` 的 `PartyScreenSnapshotPatch` 就挂在它上面，日志里每次关界面都有）。
    ///
    /// ⚠️ 判据：这次关闭必须是**建队流程**（`PartyScreenSession.PendingCreatePartyLeaderId` 非空，由
    ///   `DoCreateOwnParty` 在开界面前写入）且**不是取消**。
    ///   目的：职位名额 = 家族等级 × 2，而"已晋升的侍从"也算持有职位者 ⇒ 他带兵出门就不该再占主队的坑。
    /// ⚠️ 幂等：`Revoke` 对"本来就没战斗职位"返回 false ⇒ 与上面那处双保险同时触发也不会重复打日志。
    /// </summary>
    [HarmonyPatch(typeof(PartyScreenLogic), "OnPartyScreenClosed")]
    public static class SquireLeadPartyRevokeTitlePatch
    {
        static void Postfix(bool fromCancel)
        {
            try
            {
                if (fromCancel) return;                                  // 取消 ⇒ 没真的建队
                string lid = PartyScreenSession.PendingCreatePartyLeaderId;
                if (string.IsNullOrEmpty(lid)) return;                   // 不是建队流程 ⇒ 放行

                Hero hero = null;
                // Hero 由 CampaignObjectManager 管理；MBObjectManager.GetObject<Hero> 恒 null
                // （同一个根因在  的「分封/转职失效」已修过一次，这里是漏网的两处）。
                try
                {
                    CampaignObjectManager com = Campaign.Current != null ? Campaign.Current.CampaignObjectManager : null;
                    hero = com != null ? com.Find<Hero>(lid) : null;
                }
                catch { hero = null; }

                // ⭐⭐  纪律：**新增补丁 / 关键分支必须有「我跑到了」的正面日志** ——
                //   否则"没执行"与"执行了但判据没过"在日志里**完全同形**（上一轮就是这么白做一轮的）。
                //   本行只在"建队流程"里打 ⇒ 每次带队一行，不刷屏。
                MeritModSubModule.LogInfo(string.Format(
                    "[职位] 建队收尾已进入：leaderId={0}｜取到英雄={1}｜是侍从={2}",
                    lid, hero != null, hero != null && SquireManager.IsSquire(hero)));
                if (hero == null || !SquireManager.IsSquire(hero)) return;

                // 建队后唯一性守卫：若已生成独立部队（!= MainParty），确保主队及其他部队零残留（防复制人）
                if (hero.PartyBelongedTo != null && hero.PartyBelongedTo != MobileParty.MainParty)
                {
                    MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, hero.PartyBelongedTo, "建队后");
                }

                // ⭐ 维护者定：建队后默认把「自动募兵」打开（新队默认就是要募兵的）。
                //   只在真的建了队（fromCancel=false + 建队流程）且原来关着时才改 ⇒ 打一行转换日志。
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info != null && !info.AutoRecruit)
                {
                    info.AutoRecruit = true;
                    MeritModSubModule.LogInfo(string.Format(
                        "[募兵] 建队收尾：{0} 的自动募兵开关已默认打开（建队后默认募兵开）", hero.Name));
                }

                VeteranRecord rec = HeroMeritArchiveService.FindRecord(hero);
                MeritCombatRoleKind had = rec != null ? MeritCombatRoleService.GetKind(rec) : null;
                MeritModSubModule.LogInfo(string.Format("[职位] 建队收尾判据：有档案={0}｜当前战斗职位={1}",
                    rec != null, had != null ? had.Name : "无"));
                if (had != null && MeritCombatRoleService.Revoke(rec))
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[职位] 侍从 {0} 独立带队 ⇒ 已撤销职位「{1}」并释放名额（当前 {2}/{3}）",
                        hero.Name, had.Name, MeritCombatRoleService.CountTitledActive(), MeritCombatRoleService.GetTitleCap()));
                }
            }
            catch (System.Exception ex) { MeritModSubModule.LogError("带队撤衔异常（不影响带队）", ex); }
        }
    }

    /// <summary>
    /// 【自动遭遇：我方侍从部队追着主队时不打扰玩家】
    ///
    /// ⚠️⚠️ ** 晚·十五 修一个真 bug（维护者：「敌对 ai 附属侍从部队不会和我进入战斗」）**
    ///   原来这里对**一切**「领队是侍从」的部队无条件拦掉自动遭遇 —— 而 `SquireManager.IsSquire`
    ///   对"**别人**的侍从"同样为真（`MeritAiVassalService` 给 AI 领主建的 `XX的侍从家`，领主 id 就是 `squire_`）
    ///   ⇒ **敌对的侍从家部队也一起被拦** ⇒ 玩家永远打不到他们。
    ///   日志证据（pid=30664）：`[附庸带兵] 兀儿浑乃特的侍从家（3 级）为 阿真·绰罗斯 建立家族部队 …`
    ///   而 `[AI附属现况] … 活·率队[兵23] 交战中` ⇒ 他们在交战，却进不了战斗。
    ///
    /// 【修法】拦之前先看**是不是真的敌对**：
    ///   交战中（任一方阵营 `IsAtWarAgainstFaction`）⇒ **一律放行**（敌对就打，这条优先级最高）。
    /// ⚠️ 本项目纪律：静默让位不许留白 —— 拦下与放行**都打日志**（这条原来一行都不打，
    ///   所以出问题时日志里查不到任何痕迹）。
    /// </summary>
    [HarmonyPatch(typeof(EncounterManager), "HandleEncounterForMobileParty")]
    public static class SquireAutoEncounterBlockPatch
    {
        public static bool Prefix(MobileParty mobileParty)
        {
            if (mobileParty == null) return true;
            MobileParty main = MobileParty.MainParty;
            if (main == null || mobileParty == main) return true;
            Hero leader = mobileParty.LeaderHero;
            if (leader == null || !SquireManager.IsSquire(leader)) return true;

            // 【募兵拒战已撤回】（维护者定）这里原来对「募兵任务期间」无条件 return false，
            // 把决策问题挡在了遭遇层，而且没有任何判定。现在改为在**决策层**处理：
            //   · SquirePartyBrain.DirectIndependentParty → DirectRecruit（招募独立路线，不索敌）
            //   · MeritMobilePartyAIModel.IsRecruiting（攻击/避战意愿 + 领地清剿门控）
            // 本补丁恢复为只做「阻断侍从自动遭遇玩家」（见上方说明），不再碰募兵。

            // ⭐ 敌对优先放行：交战中就让他打（否则"敌对侍从部队不可攻击"）
            bool atWar = false;
            try
            {
                IFaction theirs = mobileParty.MapFaction;
                IFaction mine = main.MapFaction;
                atWar = theirs != null && mine != null
                        && FactionManager.IsAtWarAgainstFaction(theirs, mine);
            }
            catch { atWar = false; }

            if (atWar)
            {
                MeritDebug.LogPermanent("侍从队",
                    string.Format("[侍从队] 敌对侍从部队放行遭遇（允许进入战斗）：{0}｜领队={1}｜阵营={2}",
                        mobileParty.Name != null ? mobileParty.Name.ToString() : mobileParty.StringId,
                        leader.Name != null ? leader.Name.ToString() : leader.StringId,
                        mobileParty.MapFaction != null && mobileParty.MapFaction.Name != null
                            ? mobileParty.MapFaction.Name.ToString() : "?"));
                return true;
            }

            if (mobileParty.Ai != null
                && mobileParty.Ai.AiBehaviorInteractable is PartyBase pb
                && pb == PartyBase.MainParty)
            {
                // 友方侍从追着主队 ⇒ 不打扰玩家（这是原本的意图，保留）
                MeritDebug.Log("侍从队",
                    string.Format("[侍从队] 拦下友方侍从部队的自动遭遇（避免反复弹遭遇）：{0}｜领队={1}",
                        mobileParty.Name != null ? mobileParty.Name.ToString() : mobileParty.StringId,
                        leader.Name != null ? leader.Name.ToString() : leader.StringId));
                return false;
            }
            return true;
        }
    }
}
