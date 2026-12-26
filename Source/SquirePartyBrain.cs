using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.Core;
using Helpers;
using HarmonyLib;
using TaleWorlds.Library;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从独立带队部队的“大脑”（状态机 + 编队 + 位置文本的唯一出口）。
    /// Follow=跟随玩家（扇形编队、每帧实时追踪）；
    /// Idle=空闲，自行前往最近非敌对【城镇/城堡】周边（含附属村庄）巡逻，保留原生避战；
    /// Patrol=巡逻玩家指定的城镇/城堡；Garrison=驻守指定定居点（独立停于城旁、遇攻城参战、不巡逻）；
    /// Raid=烧村任务（目标队列逐个劫掠、遇强敌避让，全部完成后自动回 Follow 并向玩家汇报）。
    /// </summary>
    public static class SquirePartyBrain
    {
        // —— 编队参数（照搬原生军团 Army.GetRelativePositionForParty 的间距量级）——
        private const float SlotSpacing = 0.5f;
        private const float RowGap = 1.25f;
        private static Vec2 _lastFacing = new Vec2(0f, -1f);

        // —— Raid 避战参数 ——
        /// <summary>参战半径内敌军总兵力达到我方多少倍时临时避让（弱敌不逃，直接打/继续烧）</summary>
        public const float RaidFleeStrengthRatio = 1.5f;
        // 强敌龟缩的"被包围"保险：半径内敌队>=SwarmMinParties支且累计>=我方*SwarmRatio才判强敌
        public const float SwarmRatio = 3.0f;
        public const int SwarmMinParties = 3;
        /// <summary>滞回：已进入逃离后，敌军降到我方多少倍以下才解除（避免临界反复横跳导致绕村抽搐）</summary>
        private const float RaidCalmStrengthRatio = 1.0f;
        /// <summary>强敌避战判定半径=原生遭遇参战半径的该倍率（弱敌清剿圈不受影响）</summary>
        private const float ThreatRadiusMul = 1.5f;
        // 滞回状态：是否正在逃离 + 锁定的逃离目标点（不每帧重算，防止方向抖动）
        private static readonly Dictionary<MobileParty, bool> _raidFleeing = new Dictionary<MobileParty, bool>();
        private static readonly Dictionary<MobileParty, CampaignVec2> _raidFleeGoal = new Dictionary<MobileParty, CampaignVec2>();
        // 巡逻/空闲/袭扰通用避战锁定：一旦判定强敌开始规避就锁定，直到拉远到安全距离才解除（锁定期间只避不打）
        private static readonly Dictionary<MobileParty, bool> _avoiding = new Dictionary<MobileParty, bool>();

        // ───────── 募兵避敌（ 维护者需求：募兵路上别跟敌对部队打，专心招兵带回来）─────────
        // 【为什么必须单独一套】募兵模式（`SquirePartyMode.Recruit`）的移动完全由
        //   `DirectIndependentParty → DirectRecruit → TryAutoRecruit` 接管（直接下发「去目标村」），
        //   **路上没有任何避敌层**；而 AI 模型层的避让阈值是「明显更弱（敌方 > 我方 × 1.5）」，
        //   势均力敌时原生照常接战 ⇒ 招募队一打就掉人、带回来的新兵变少。
        /// <summary>【募兵避敌】未逃离阈值：半径内敌军总兵力达到我方该倍率就绕开。
        /// 刻意**低于** Raid 的 1.5 —— 募兵队的目的是「把人带回来」，宁可多绕路也不打。</summary>
        /// <summary>模拟找兵：每个村最多塞这么多人（维护者定案 10）</summary>
        private const int RecruitPerSettlementCap = 10;

        private const float RecruitFleeStrengthRatio = 0.8f;
        /// <summary>【募兵避敌】滞回解除线：已在逃离时，敌军降到我方该倍率以下才恢复赶路（防边界横跳）</summary>
        private const float RecruitCalmStrengthRatio = 0.5f;
        /// <summary>【募兵避敌】是否正在避敌（key = 部队实例；新战役必须清，见 ClearRuntimeState）</summary>
        private static readonly Dictionary<MobileParty, bool> _recruitFleeing = new Dictionary<MobileParty, bool>();

        /// <summary>
        /// 【新开战役必须清】把本类所有**跟战役绑定的静态运行时状态**清空。
        /// ⚠️ 为什么必须清：`_raidFleeing` / `_raidFleeGoal` / `_avoiding` / `_recruitFleeing` 这几个字典
        ///    是**以 `MobileParty` 实例为 key** 的 —— 换档后旧实例已失效，不清会同时造成
        ///    「残留避敌/逃离状态」和「旧实例无法回收」；其余按 `settlementId` 的状态字典
        ///    则会带着旧档的村 id 污染新档（无招募冷却、村庄轮转记录等）。
        /// ⚠️ 这些都是**缓存/滞回状态**，清空没有副作用 —— 顶多让新档第一帧重新算一次。
        /// 由 `MeritCampaignBehavior.OnNewGame` 调用（与 `SquireManager.Clear` / `ValhallaManager.Clear` 同批）。
        /// </summary>
        public static void ClearRuntimeState()
        {
            try
            {
                _raidFleeing.Clear();
                _raidFleeGoal.Clear();
                _avoiding.Clear();
                _recruitFleeing.Clear();

                _wanderPoint.Clear();
                _wanderLockDay.Clear();
                _idleHome.Clear();
                _noRecruitCooldown.Clear();
                _volunteerCheckCache.Clear();
                _volunteerCheckHour.Clear();
                _recruitVisitDay.Clear();
                _recruitMoveTarget.Clear();
                _recruitMoveTick.Clear();
                _loggedRecruitTree.Clear();
                _loggedNoRecruitTarget.Clear();
                _loggedRecruitSkip.Clear();
                _recruitDiagTick.Clear();
                _aiTrace.Clear();
                _lastTraceSig.Clear();
                _consecutiveEmptyCount = 0;
                _recruitRoundVisited.Clear();
                MeritDebug.Log("侍从AI", "[新战役] 已清空侍从AI的运行时状态（避敌/招募冷却/诊断节流等）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquirePartyBrain.ClearRuntimeState异常", ex); }
        }

        // 【返航强制避敌已停用】原先这里有一套「5 格进 / 10 格出」的滞回状态、判定与字典。
        // 停用理由、行为差异与恢复路径 ⇒ `_废弃功能\09_返航强制避敌_已停用.cs`（原实现整份存档）。
        // 现在：返航并入跟随分支，途中避不避交给原生（`ShouldConsiderAvoiding` + 抄来的 Flee 算法）。

        /// <summary>切换任务/部队销毁时清掉避战滞回状态</summary>
        public static void ResetRaidFleeState(MobileParty mp)
        {
            if (mp == null) return;
            _raidFleeing.Remove(mp);
            _raidFleeGoal.Remove(mp);
            _avoiding.Remove(mp);
            // 【募兵避敌】一并清：`ApplyModeOrder` 每小时都会调本方法，
            // 清掉只是让滞回重新判定一次，无副作用；但**不清**会让换任务后沿用旧方向。
            _recruitFleeing.Remove(mp);
            // 【返航强制避敌已停用】原先这里还要清 `_returnFlee` 的滞回状态；状态字典已随功能一起移除
            //（`_废弃功能\09`）。恢复该功能时**必须**把这里的清理一并恢复 —— 以 MobileParty 为 key 的字典
            // 不清既泄漏内存又阻止实例回收（本项目老教训）。
        }

        // 【CleanupNotReturningFleeStates 已随返航强制避敌一起停用】见 `_废弃功能\09`。
        // ⚠️ 它原来顺带调的募兵避敌清理**仍然需要**，已改为由 SquireFollowBehavior 每小时直接调
        //   `CleanupRecruitFleeStates()`（下面那个方法，改成了 public）。

        /// <summary>
        /// 【募兵避敌】清理"已不再募兵"的残留状态：键为 null、部队已不在 `MobileParty.All`、
        /// 或模式已不是 `Recruit` 的条目。
        /// ⚠️ 为什么必须有：`_recruitFleeing` 以 `MobileParty` 实例为 key ——
        ///    不清既会造成"换档后残留避敌状态"，也会让旧实例无法被回收（本项目的老教训）。
        /// </summary>
        internal static int CleanupRecruitFleeStates()
        {
            if (_recruitFleeing.Count == 0) return 0;
            List<MobileParty> stale = null;
            foreach (KeyValuePair<MobileParty, bool> kv in _recruitFleeing)
            {
                MobileParty p = kv.Key;
                bool staleEntry;
                if (p == null) staleEntry = true;
                else
                {
                    bool alive = false;
                    foreach (MobileParty a in MobileParty.All)
                    {
                        if (a == p) { alive = true; break; }
                    }
                    if (!alive) staleEntry = true;
                    else
                    {
                        SquireInfo si = GetInfo(p);
                        staleEntry = si == null || si.PartyMode != SquirePartyMode.Recruit;
                    }
                }
                if (staleEntry)
                {
                    if (stale == null) stale = new List<MobileParty>();
                    stale.Add(p);
                }
            }
            if (stale == null) return 0;
            for (int i = 0; i < stale.Count; i++) _recruitFleeing.Remove(stale[i]);
            return stale.Count;
        }

        /// <summary>击溃后重建：英雄脱身且无归宿时，在玩家参战半径内随机点重建1人队并回随玩家。返回是否发生重建。</summary>
        public static bool TryRebuildAfterRout(SquireInfo info)
        {
            if (info == null || !info.PendingRebuild) return false;
            Hero hero = info.GetHero();
            MobileParty main = MobileParty.MainParty;
            if (hero == null || main == null) return false;

            if (hero.IsDead)
            {
                info.PendingRebuild = false;
                info.NeedLossReport = false;
                return false;
            }
            // 还在坐牢：等待释放，下轮再评估
            if (hero.IsPrisoner)
            {
                // 诊断：把卡住时的完整状态打出来，便于下次一眼定位断点
                if (hero.PartyBelongedToAsPrisoner == null)
                {
                    // 【兜底自愈】状态不一致：仍是 Prisoner 状态、却已无俘虏归属。
                    // 原生 PrisonerReleaseCampaignBehavior.DailyHeroTick 的入口条件是
                    //   !hero.IsPrisoner || hero.PartyBelongedToAsPrisoner == null  → return
                    // （PrisonerReleaseCampaignBehavior.cs:203），两者缺一就【永久跳过】这个英雄，
                    // 表现为：一直显示俘虏、找不到人、家族界面无法召回。
                    // 这属于「释放流程走了一半」，直接按已释放处理让它自愈。
                    MeritDebug.Log("侍从重建", string.Format(
                        "[自愈] {0} 卡在俘虏状态(无俘虏归属)：state={1} 定居点={2} 驻扎={3} 部队={4} → 按释放中断处理",
                        hero.Name, hero.HeroState,
                        hero.CurrentSettlement != null ? hero.CurrentSettlement.Name.ToString() : "无",
                        hero.StayingInSettlement != null ? hero.StayingInSettlement.Name.ToString() : "无",
                        hero.PartyBelongedTo != null ? hero.PartyBelongedTo.Name.ToString() : "无"));
                    try
                    {
                        hero.StayingInSettlement = null;
                        hero.ChangeState(Hero.CharacterStates.Active);
                    }
                    catch (Exception iex) { MeritModSubModule.LogError("俘虏状态自愈异常", iex); }
                    // 不 return，落下去继续走下面的重建流程
                }
                else
                {
                    return false;   // 正常坐牢，等原生释放
                }
            }
            // 已有归宿（回到玩家主力 / 已自行带队 / 被编入别处）：取消重建标记
            if (hero.PartyBelongedTo != null)
            {
                info.PendingRebuild = false;
                if (hero.PartyBelongedTo == main) info.NeedLossReport = false;
                return false;
            }

            // 原生 EndCaptivityAction 会把释放的领主 AddHeroWithoutParty 塞进当前定居点，
            // 并 MakeHeroFugitive 标记逃亡；必须先把人从定居点清出来，否则 CreateLordParty 会冲突
            Settlement curSet = hero.CurrentSettlement;
            if (curSet != null)
            {
                try
                {
                    var mi = typeof(Settlement).GetMethod("RemoveHeroWithoutParty",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    mi?.Invoke(curSet, new object[] { hero });
                }
                catch { }
                hero.StayingInSettlement = null;
            }
            // 对齐原生 MobilePartyHelper.CreateNewClanMobileParty：若仍残留在玩家主力名册先摘除，避免一人两队
            if (main.MemberRoster.Contains(hero.CharacterObject))
                main.MemberRoster.RemoveTroop(hero.CharacterObject);

            CampaignVec2? spawn = FindSpawnNearMainForRebuild(main);
            if (!spawn.HasValue) return false; // 暂无可导航点（如全海域），下轮再试

            string id = hero.CharacterObject.StringId + "_rout_" + MBRandom.RandomInt(0, 1000000);
            MobileParty np = LordPartyComponent.CreateLordParty(id, hero, spawn.Value, 0f, null, hero);
            if (np == null) return false;
            SquireNavalHelper.EnsureShipsForParty(np); // 按等阶自动配船（战帆；未装DLC内部跳过）

            info.PendingRebuild = false;
            info.CapturedAwaitRelease = false;
            info.NeedLossReport = true;
            info.RaidQueueIds?.Clear();
            // 清掉上一次任务遗留的一次性汇报标记 —— 否则重建后回到玩家身边会弹出【旧任务】的汇报。
            // 成因：OnMobilePartyDestroyed 刻意不清 PartyMode（其注释："模式不在此定，重建时统一设为 Returning"），
            // 于是从「部队被打散」到「重建完成」这段窗口里 PartyMode 仍是 Raid，
            // 其间 AbortRaid(兵力不足提前回撤) / FinishRaid(村烧完) 会重新立起 NeedRaidReport
            // 并写入旧任务的 RaidReportFortName（见 SquirePartyBrain.cs 的 AbortRaid/FinishRaid），
            // 而本方法原先只清 RaidQueueIds，漏掉了这些汇报标记 → 重建后弹旧劫掠汇报。
            info.NeedRaidReport = false;
            info.RaidReportIncomplete = false;
            info.RaidReportFortName = null;
            info.RaidAbortedTargets?.Clear();
            info.TargetHeroId = null;
            info.NeedAssassinateReport = false;
            ResetRaidFleeState(np);
            // 返航临时态：逢敌必避、点到点回玩家身边；重建即在参战半径内，下轮检测即汇报后自动转 Follow
            SetMode(hero, SquirePartyMode.Returning);
            // 清除原生赋予的 Fugitive 逃亡状态，使英雄成为正常 Active 领主（有独立部队后原生迁移逻辑不再作用于他）
            hero.ChangeState(Hero.CharacterStates.Active);
            MeritDebug.Log("侍从重建", string.Format("{0} 部队被击溃，已在玩家参战半径内重建1人队", hero.Name));
            return true;
        }

        /// <summary>俘虏状态自检（每小时对"没有独立部队"的侍从调用一次）：
        /// 修复「卡在 Prisoner 状态但已无俘虏归属」的侍从。
        /// 该状态下原生 DailyHeroTick 的入口条件永不成立（PrisonerReleaseCampaignBehavior.cs:203），
        /// 英雄被永久跳过 —— 表现为一直显示俘虏、找不到人、家族界面无法召回。
        /// 本方法不依赖 PendingRebuild 标记（它可能已丢失），会补回标记并触发自愈重建，
        /// 使【已经卡住的存档】里那些侍从也能恢复正常。</summary>
        public static void CheckStuckPrisonerSquire(SquireInfo info)
        {
            try
            {
                if (info == null) return;
                Hero hero = info.GetHero();
                if (hero == null || hero.IsDead) return;
                if (!hero.IsPrisoner) return;
                if (hero.PartyBelongedToAsPrisoner != null) return;   // 真在坐牢，交给原生释放

                MeritDebug.Log("侍从重建", string.Format(
                    "[自检] 侍从 {0} 卡在俘虏状态且无俘虏归属，强制转入重建（state={1}）",
                    hero.Name, hero.HeroState));
                info.PendingRebuild = true;      // 补回可能已丢失的重建标记
                TryRebuildAfterRout(info);
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckStuckPrisonerSquire异常", ex); }
        }

        /// <summary>在玩家参战半径内(0.3~1.0倍)随机找可导航点；玩家在战斗中则以战场位置为中心。
        /// 半径内找不到就逐级向外退兜底(1.0~1.5、1.5~2.5倍)，全失败返回null（下轮再试）。</summary>
        private static CampaignVec2? FindSpawnNearMainForRebuild(MobileParty main)
        {
            // 玩家在战斗中：以战场位置为中心（原生 ArmyMenuOverlayVM 同款取法），使侍从直接落在战斗范围内
            CampaignVec2 centerCv = (main.MapEvent != null) ? main.MapEvent.Position : main.Position;
            Vec2 center = centerCv.ToVec2();
            bool onLand = centerCv.IsOnLand;
            var navType = onLand ? MobileParty.NavigationType.Default : MobileParty.NavigationType.Naval;
            float joinR = Math.Max(1f, Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius);

            float[] loK = { 0.3f, 1.0f, 1.5f };
            float[] hiK = { 1.0f, 1.5f, 2.5f };
            for (int ring = 0; ring < loK.Length; ring++)
            {
                for (int i = 0; i < 8; i++)
                {
                    float ang = MBRandom.RandomFloat * MathF.PI * 2f;
                    float rad = joinR * (loK[ring] + (hiK[ring] - loK[ring]) * MBRandom.RandomFloat);
                    Vec2 off = new Vec2(MathF.Cos(ang) * rad, MathF.Sin(ang) * rad);
                    var cand = new CampaignVec2(center + off, onLand);
                    if (NavigationHelper.IsPositionValidForNavigationType(cand, navType)) return cand;
                }
            }
            return null;
        }

        // Idle 模式下每支部队选定的“待命定居点”缓存：party StringId -> settlement StringId
        private static readonly Dictionary<string, string> _idleHome = new Dictionary<string, string>();

        #region 模式
        public static SquirePartyMode GetMode(Hero leader)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            return info?.PartyMode ?? SquirePartyMode.Idle;
        }

        public static bool IsFollow(MobileParty party)
        {
            Hero leader = party?.LeaderHero;
            if (leader == null || !SquireManager.IsSquire(leader)) return false;
            return GetMode(leader) == SquirePartyMode.Follow;
        }

        /// <summary>是否为侍从独立带队部队（任意我方接管状态）</summary>
        public static bool IsSquireParty(MobileParty party)
        {
            Hero leader = party?.LeaderHero;
            return leader != null && SquireManager.IsSquire(leader);
        }

        public static SquireInfo GetInfo(MobileParty party)
        {
            Hero leader = party?.LeaderHero;
            return leader == null ? null : SquireManager.GetSquireByHero(leader);
        }

        /// <summary>设置模式并立即下发对应移动指令；返回设置后的模式</summary>
        public static SquirePartyMode SetMode(Hero leader, SquirePartyMode mode)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null) return SquirePartyMode.Idle;
            MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
            ResetTaskRuntime(mp, info); // 玩家下达新指令：清战损龟缩/卖俘虏/巡逻遍历态

            // 【募兵诊断】模式变更留痕（带调用栈）。
            // ⚠️ 为什么必须记：募兵期间只要**任何一条路径**把模式改走，白名单就不再命中、
            //    `TryAutoRecruit` 也不再被调用，而症状只是「侍从不动、一个兵都不招」——极难反查
            //    （ 实测就是这样卡了好几轮）。这里把调用栈压成**单行**再记。
            SquirePartyMode was = info.PartyMode;
            if (was != mode)
            {
                try
                {
                    if (SquireRecruitPartyService.HasActiveJob(leader))
                    {
                        string stack = new System.Diagnostics.StackTrace(1, false).ToString();
                        stack = stack.Replace("\r", " ").Replace("\n", " | ");
                        if (stack.Length > 400) stack = stack.Substring(0, 400);
                        MeritDebug.Log("募兵诊断", string.Format(
                            "[募兵诊断] 模式变更：{0} {1} → {2}｜调用栈={3}",
                            leader.Name != null ? leader.Name.ToString() : leader.StringId, was, mode, stack));
                    }
                }
                catch { }
            }

            info.PartyMode = mode;
            if (mp != null) ApplyModeOrder(mp, mode, info);
            return mode;
        }

        /// <summary>
        /// 跟随类模式的初始定向（**Follow / Returning / ReturnHome 共用**）。
        ///
        /// ⚠️⚠️ 玩家**在定居点内**时绝不能调 `SetMoveGoToPoint` —— 这是  实测定位的
        ///   「侍从被挤出城镇、不停进出」的真凶：`MobileParty.SetMoveGoToPoint`（`MobileParty.cs:3950`）
        ///   内部先 `ResetAllMovementParameters()`，**并且显式** `Ai.AiBehaviorInteractable = null` ⇒
        ///   `ShortTermTargetSettlement`（= `Ai.AiBehaviorPartyBase?.Settlement`，`MobileParty.cs:414`）变 null ⇒
        ///   原生 `MobileParty.CheckExitingSettlementParallel`（`MobileParty.cs:4089`）那条免死判据
        ///   `ShortTermTargetSettlement == CurrentSettlement` 不再成立 ⇒ **每帧巡检把侍从请出城**，
        ///   下一个 AI tick 我们的跟随分支又把它塞回去 ⇒ 来回进出。
        ///   （日志物证：17 秒里 19 次「一并进城」，每次都是「进前=野外, ShortTerm=GoToPoint」；
        ///     而本方法被 `SquireFollowBehavior.RefreshAll` 的**每小时兜底**调用 ⇒ 每小时就撕一次金牌。）
        ///
        /// 正解 = 照抄原生蹲城的返回形态：`SetMoveGoToSettlement(玩家所在城, …, false)` ——
        ///   它最后一行是 `DefaultBehavior = AiBehavior.GoToSettlement`，该 setter 会触发
        ///   `RecalculateShortTermBehavior()` ⇒ `SetShortTermBehavior(GoToSettlement, TargetSettlement.Party)`
        ///   ⇒ `AiBehaviorInteractable` **被重设成 `城.Party`** ⇒ 免死金牌持续有效。
        /// 玩家在野外时**维持**原来的 `SetMoveGoToPoint`（那时不需要免死金牌）。
        /// </summary>
        private static void OrderFollowMove(MobileParty mp)
        {
            if (mp == null) return;
            try
            {
                MobileParty main = MobileParty.MainParty;
                Settlement mainStay = main != null ? main.CurrentSettlement : null;
                if (mainStay != null)
                {
                    mp.SetMoveGoToSettlement(mainStay, MobileParty.NavigationType.All, false);
                    return;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OrderFollowMove 判断玩家定居点异常", ex);
            }
            try
            {
                mp.SetMoveGoToPoint(MobileParty.MainParty.Position, MobileParty.NavigationType.All);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OrderFollowMove 下发野外跟随点异常", ex);
            }
        }

        /// <summary>
        /// 【免死金牌自愈】若「侍从与玩家同在一座定居点内」但 `ShortTermTargetSettlement != 该城`
        /// （说明有人/原生把 `Ai.AiBehaviorInteractable` 清掉了），立刻重新钉一次，避免被原生巡检请出城。
        /// ⚠️ 只在**确实掉了**的时候动手（完好时立即返回，零开销、不干扰正常状态机）；
        ///    日志按队伍 StringId 节流 30 秒一行（防每 tick 刷屏），字典超上限整体清空防长局膨胀。
        /// </summary>
        public static void EnsureStayExemptionPinned(MobileParty mp)
        {
            try
            {
                if (mp == null || mp.CurrentSettlement == null) return;
                MobileParty main = MobileParty.MainParty;
                Settlement stay = main != null ? main.CurrentSettlement : null;
                if (stay == null || mp.CurrentSettlement != stay) return;    // 玩家不在城里 / 不是同一座城 ⇒ 不归本自愈管
                if (mp.ShortTermTargetSettlement == stay) return;             // 金牌完好 ⇒ 什么都不做

                mp.SetMoveGoToSettlement(stay, MobileParty.NavigationType.All, false);

                string key = !string.IsNullOrEmpty(mp.StringId) ? mp.StringId : (mp.LeaderHero?.StringId ?? "?");
                int now = Environment.TickCount;
                int last;
                if (_lastPinLogTick.TryGetValue(key, out last) && unchecked(now - last) < 30000) return;
                if (_lastPinLogTick.Count > 64) _lastPinLogTick.Clear();
                _lastPinLogTick[key] = now;

                MeritDebug.Log("侍从AI", string.Format("免死金牌丢失，已重新钉住：{0}（{1}）",
                    stay.Name?.ToString() ?? stay.StringId,
                    mp.LeaderHero != null && mp.LeaderHero.Name != null ? mp.LeaderHero.Name.ToString() : mp.StringId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureStayExemptionPinned异常", ex);
            }
        }

        /// <summary>免死金牌自愈日志的节流表（队伍 StringId → 上次报过的 Environment.TickCount）</summary>
        private static readonly Dictionary<string, int> _lastPinLogTick = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>按模式给部队下发一次移动指令（切换/读档/每小时兜底用）</summary>
        /// <summary>侍从（含未合并的附属）是否已被拉进军团 —— 移动一律让给军团。</summary>
        internal static bool IsInArmy(MobileParty mp)
        {
            return mp != null && mp.Army != null;
        }

        /// <summary>
        /// 在军团里时唯一的「移动」动作：还没合并进军团 ⇒ 主动朝军团长靠拢（EscortParty），
        /// 好让原生 `Army.Tick` 的合并判据（`ShortTermTargetParty == LeaderParty`）成立。
        /// ⚠️ 已合并后什么都不做 —— 军团接管移动，我们再下指令就是抢方向。
        /// </summary>
        internal static void EnsureArmyMove(MobileParty mp)
        {
            try
            {
                if (mp == null) return;
                Army army = mp.Army;
                if (army == null || army.LeaderParty == null || army.LeaderParty == mp) return;
                if (mp.AttachedTo != null) return;
                if (mp.TargetParty == army.LeaderParty && mp.DefaultBehavior == AiBehavior.EscortParty) return;
                mp.SetMoveEscortParty(army.LeaderParty, MobileParty.NavigationType.All, false);
            }
            catch (Exception ex)
            {
                MeritDebug.Log("侍从军团", "军团靠拢指令异常: " + ex.Message);
            }
        }

        public static void ApplyModeOrder(MobileParty mp, SquirePartyMode mode, SquireInfo info = null)
        {
            if (mp == null) return;
            // 军团硬闸：在军团里不自我指挥（任何模式都一样），只确保朝军团长靠拢
            if (mp.Army != null) { EnsureArmyMove(mp); return; }
            if (info == null) info = GetInfo(mp);
            ResetRaidFleeState(mp); // 每次下达新指令清掉避战滞回，避免沿用上一任务的逃离点
            try
            {
                switch (mode)
                {
                    case SquirePartyMode.Follow:
                        // ⚠️ 必须走 OrderFollowMove：玩家在城内时要下 GoToSettlement（保"免死金牌"），
                        //    直接 SetMoveGoToPoint 会把侍从挤出城 ⇒ 来回进出（见 OrderFollowMove 注释）
                        OrderFollowMove(mp);
                        break;
                    case SquirePartyMode.Returning:
                        // 返航初始定向到玩家；逐帧回程由 SquireFollowAiPatch 的跟随分支接管（避敌交给原生，见 `_废弃功能\09`）
                        OrderFollowMove(mp);
                        break;
                    case SquirePartyMode.ReturnHome:
                        // 返航初始定向到玩家；逐帧回程由 SquireFollowAiPatch 的跟随分支接管（Returning/ReturnHome 共用）
                        OrderFollowMove(mp);
                        break;
                    case SquirePartyMode.Patrol:
                    {
                        // 指定领地为主城/城堡；实际巡逻锚点在其与附属村庄之间轮换，
                        // 保证侍从既守大定居点、也会去附属村庄巡一圈（见 PickPatrolAnchorFrom）
                        Settlement target = PickPatrolAnchorFrom(info?.TargetSettlement);
                        if (target != null) mp.SetMovePatrolAroundSettlement(target, MobileParty.NavigationType.All, false);
                        else OrderIdleInternal(mp);
                        break;
                    }
                    case SquirePartyMode.Garrison:
                    {
                        Settlement target = info?.TargetSettlement;
                        if (target == null) { OrderIdleInternal(mp); break; }
                        // 进城驻守（而不是在城边"防御"）：用原生标准入口让部队成为城内守军。
                        // 原先的 SetMoveDefendSettlement 只是"在城周边防御待命"，表现为站在城边。
                        if (mp.CurrentSettlement != target)
                        {
                            EnterSettlementAction.ApplyForParty(mp, target);
                            MeritDebug.Log("侍从AI", string.Format("驻守：进入 {0} 城内", target.Name));
                        }
                        break;
                    }
                    case SquirePartyMode.Raid:
                        RaidOrderNext(mp, info);
                        break;
                    case SquirePartyMode.Harass:
                    {
                        Settlement target = info?.TargetSettlement;
                        if (target != null) mp.SetMovePatrolAroundSettlement(target, MobileParty.NavigationType.All, false);
                        else OrderIdleInternal(mp);
                        break;
                    }
                    case SquirePartyMode.Assassinate:
                    {
                        // 每帧移动由GetBehaviors接管，这里只做下令瞬间的初始定向
                        Hero at = info?.TargetHero;
                        MobileParty ap = at?.PartyBelongedTo;
                        if (ap != null && ap.IsActive) mp.SetMoveEngageParty(ap, MobileParty.NavigationType.All);
                        else if (at?.StayingInSettlement != null) mp.SetMoveGoToSettlement(at.StayingInSettlement, MobileParty.NavigationType.All, false);
                        else OrderIdleInternal(mp);
                        break;
                    }
                    case SquirePartyMode.Recruit:
                        // 【返航交付】募兵任务进入返航/交付阶段后，侍从本人必须回到玩家身边 ——
                        // 募兵队无队长（`Party.LeaderHero == null`），「接收部队」的汇报对话只能由他发起。
                        // 这一步停掉招募、改为跟随玩家；交付完由 `RestoreFinishedModes` 切回原模式。
                        if (info != null && SquireRecruitPartyService.ShouldSquireReturnForDelivery(info.HeroStringId))
                        {
                            SquireRecruitPartyService.OrderSquireEscortMain(mp);
                            break;
                        }
                        // 【专属募兵队】本模式的移动**完全交给每帧的** `DirectIndependentParty → TryAutoRecruit`
                        // （它会下发「前往最近的、有本树志愿兵的定居点」，进村后开招）。
                        // 这里只在它没接管时给一个兜底指令，免得队伍停在原地不动。
                        // 未接管（正常只剩「已招满等返航」）：原地等，**不回待命城**。
                        //   每帧移动由 DirectRecruit 负责；这里只防「停在原地被原生带走」。
                        if (!TryAutoRecruit(mp, info)) mp.SetMoveModeHold();
                        break;
                    default: // Idle
                        OrderIdleInternal(mp);
                        break;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquirePartyBrain.ApplyModeOrder异常", ex); }
        }

        /// <summary>巡逻锚点停留时长（游戏小时）：每过这么久轮换到下一个锚点。
        /// 原生 GetLandPatrolBehavior 是在「单圆内均匀随机」选点（MobilePartyAi.cs:1382-1395），
        /// 单靠半径覆盖不到附属村庄，故把锚点在「主城/城堡 + 各附属村庄」之间按时间切片轮换。</summary>
        private const float PatrolAnchorHours = 6f;

        /// <summary>取当前应巡逻的锚点：主城/城堡与各附属村庄按游戏时间轮换。
        /// 用时间切片而非随机 —— 有序、可预测，不会来回乱跳。</summary>
        internal static Settlement PickPatrolAnchorFrom(Settlement home)
        {
            if (home == null) return null;
            var list = new List<Settlement>();
            list.Add(home);
            if (home.BoundVillages != null)
            {
                foreach (Village v in home.BoundVillages)
                {
                    if (v?.Settlement != null) list.Add(v.Settlement);
                }
            }
            if (list.Count <= 1) return home;
            int slice = (int)(CampaignTime.Now.ToHours / PatrolAnchorHours);
            int idx = ((slice % list.Count) + list.Count) % list.Count;
            return list[idx];
        }

        private static void OrderIdleInternal(MobileParty mp)
        {
            // 原先用 refresh:true，会按「部队当前位置」重选最近的大城 —— 募兵跑去村庄、战斗被打退到
            // 别处后，位置一变最近城就变了，表现为「巡逻地点不断变化」。改用已选定的待命锚点
            // （该城若已不存在，FindIdleHome 内部会自动重算）。
            Settlement home = FindIdleHome(mp, refresh: false);
            if (home != null) mp.SetMovePatrolAroundSettlement(PickPatrolAnchorFrom(home), MobileParty.NavigationType.All, false);
            else mp.SetMoveModeHold();
        }
        #endregion

        #region 玩家下达指令
        /// <summary>巡逻指定定居点（城镇/城堡）</summary>
        public static void OrderPatrol(Hero leader, Settlement target)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null || target == null) return;
            info.TargetSettlementId = target.StringId;
            SetMode(leader, SquirePartyMode.Patrol);
        }

        /// <summary>驻守指定定居点</summary>
        public static void OrderGarrison(Hero leader, Settlement target)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null || target == null) return;
            // 驻守只接受「玩家自己拥有」的据点（逻辑层兜底，防绕过选择列表的其它入口）
            if (target.OwnerClan == null || target.OwnerClan != Clan.PlayerClan)
            {
                InformationManager.DisplayMessage(new InformationMessage(
                    string.Format("{0} 不是我拥有的据点，无法驻守。", target.Name)));
                return;
            }
            info.TargetSettlementId = target.StringId;
            SetMode(leader, SquirePartyMode.Garrison);
        }

        /// <summary>
        /// 烧村任务：目标为敌方城镇/城堡，劫掠其全部附属村庄（已被烧的自动跳过）。
        /// </summary>
        public static void OrderRaid(Hero leader, Settlement fortification)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null || fortification == null) return;
            info.RaidAbortedTargets?.Clear();
            info.RaidReportIncomplete = false;   // 新命令重开口径：上一轮有没有没烧完的村，不再影响本次汇报
            // 收集未被烧的附属村庄，按距离侍从当前位置由近到远排序
            var villages = new List<(string id, float distSq)>();
            Vec2 leaderPos = (leader.PartyBelongedTo?.Position ?? MobileParty.MainParty.Position).ToVec2();
            foreach (Village v in fortification.BoundVillages)
            {
                if (v?.Settlement == null) continue;
                if (v.Settlement.Village?.VillageState == Village.VillageStates.Looted) continue;
                float dSq = leaderPos.DistanceSquared(v.Settlement.Position.ToVec2());
                villages.Add((v.Settlement.StringId, dSq));
            }
            villages.Sort((a, b) => a.distSq.CompareTo(b.distSq));
            var queue = villages.Select(v => v.id).ToList();
            info.TargetSettlementId = fortification.StringId;
            info.RaidQueueIds = queue;
            MeritDebug.Log("侍从任务", string.Format("{0} 接到烧村命令：目标={1}，待烧村={2}个（按距离排序）",
                leader.Name?.ToString() ?? "?", fortification.Name?.ToString() ?? "?", queue.Count));
            SetMode(leader, SquirePartyMode.Raid);
        }

        /// <summary>袭扰：在敌方定居点附近巡逻，主动攻击敌方部队，不烧村</summary>
        public static void OrderHarass(Hero leader, Settlement target)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null || target == null) return;
            info.TargetSettlementId = target.StringId;
            SetMode(leader, SquirePartyMode.Harass);
        }

        /// <summary>斩首：追杀指定敌方领主。城外打其部队，城内以该城为袭扰区，擒获后切回跟随回玩家身边交付</summary>
        public static void OrderAssassinate(Hero leader, Hero target)
        {
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            if (info == null || target == null) return;
            info.TargetHeroId = target.StringId;
            info.AssassinateTargetName = target.Name?.ToString() ?? target.StringId;
            info.NeedAssassinateReport = false;
            MeritDebug.Log("侍从任务", string.Format("{0} 接到斩首命令：目标={1}",
                leader.Name?.ToString() ?? "?", info.AssassinateTargetName));
            SetMode(leader, SquirePartyMode.Assassinate);
        }

        /// <summary>袭扰模式：评估附近可攻击的敌方部队，返回目标MobileParty（null=无合适目标，继续巡逻）</summary>
        public static MobileParty EvaluateHarassTarget(MobileParty mp)
        {
            if (mp == null || mp.MapFaction == null) return null;
            float sightRadius = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * 1.5f;
            float myStrength = mp.Party.NumberOfAllMembers;
            MobileParty best = null;
            float bestDistSq = float.MaxValue;
            Vec2 pos = mp.Position.ToVec2();

            foreach (MobileParty other in MobileParty.All)
            {
                if (other == null || other == mp || !other.IsActive) continue;
                if (other.MapFaction == null || !mp.MapFaction.IsAtWarWith(other.MapFaction)) continue;
                if (other.IsVillager || other.IsCaravan || other.IsMilitia) continue; // 不追村民/商队/民兵
                if (other.ShouldBeIgnored) continue; // 原生标记"请忽略"的任务队伍（任务给它们 IgnoreForHours）⇒ 不当目标
                if (IsStationaryNonEngageable(other)) continue; // 不把藏身处驻守队当斩首/接敌目标
                if (other.LeaderHero == null) continue; // 只打有领主的部队
                if (other.Party.NumberOfAllMembers <= 0) continue;
                // 战力可胜：敌方兵力 < 我方1.5倍
                if (other.Party.NumberOfAllMembers > myStrength * 1.5f) continue;
                float dSq = pos.DistanceSquared(other.Position.ToVec2());
                if (dSq > sightRadius * sightRadius) continue;
                if (dSq < bestDistSq) { bestDistSq = dSq; best = other; }
            }
            return best;
        }

        /// <summary>取消当前任务回到空闲</summary>
        public static void OrderCancel(Hero leader)
        {
            SetMode(leader, SquirePartyMode.Idle);
        }
        #endregion

        #region Raid 队列推进
        /// <summary>为 Raid 部队下发“当前应劫掠村庄”的指令；队列耗尽则结束任务回 Follow</summary>
        public static void RaidOrderNext(MobileParty mp, SquireInfo info)
        {
            if (info == null) { OrderIdleInternal(mp); return; }
            // 清理已烧完的村
            info.RaidQueueIds.RemoveAll(id =>
            {
                Settlement s = FindSettlement(id);
                return s == null || (s.Village != null && s.Village.VillageState == Village.VillageStates.Looted);
            });

            if (info.RaidQueueIds.Count == 0)
            {
                FinishRaid(mp, info);
                return;
            }
            Settlement next = FindSettlement(info.RaidQueueIds[0]);
            if (next == null)
            {
                info.RaidQueueIds.RemoveAt(0);
                RaidOrderNext(mp, info);
                return;
            }
#if VERSION_1_3
            mp.SetMoveRaidSettlement(next, MobileParty.NavigationType.All);
#else
            mp.SetMoveRaidSettlement(next, MobileParty.NavigationType.All, false);
#endif
        }

        /// <summary>Raid 部队每小时推进：兵力不足回撤、被驱赶目标跳过、当前目标烧完切下一个</summary>
        public static void RaidHourlyTick(MobileParty mp, SquireInfo info)
        {
            if (info == null || info.PartyMode != SquirePartyMode.Raid || mp == null) return;

            // 1) 兵力不足提前回撤：可参战兵员/总兵力 < MCM阈值
            int total = mp.Party.NumberOfAllMembers;
            if (total > 0)
            {
                float ratio = (float)mp.Party.NumberOfHealthyMembers / (float)total;
                float retreatRatio = MeritModSettings.Instance?.SquireRaidRetreatRatio ?? 0.5f;
                if (ratio < retreatRatio)
                {
                    AbortRaid(mp, info, string.Format("可参战{0}/总{1}（{2:P0}），兵力不足",
                        mp.Party.NumberOfHealthyMembers, total, ratio));
                    return;
                }
            }

            Settlement cur = mp.TargetSettlement;

            // 2) 当前目标已被驱赶放弃 → 跳过
            if (cur != null && info.RaidAbortedTargets.Contains(cur.StringId))
            {
                info.RaidQueueIds.Remove(cur.StringId);
                MeritDebug.Log("侍从任务", string.Format("{0} 跳过被驱赶目标 {1}",
                    mp.LeaderHero?.Name?.ToString() ?? "?", cur.Name?.ToString() ?? "?"));
                RaidOrderNext(mp, info);
                return;
            }

            // 3) 当前目标已烧完（或部队已不在劫掠状态）→ 推进
            if (cur == null || (cur.Village != null && cur.Village.VillageState == Village.VillageStates.Looted))
            {
                RaidOrderNext(mp, info);
                return;
            }
            // 4) 目标与队首不一致（被外部改动）时重新对齐
            if (info.RaidQueueIds.Count > 0 && cur.StringId != info.RaidQueueIds[0])
            {
                RaidOrderNext(mp, info);
            }
        }

        /// <summary>兵力不足提前回撤：回 Follow 并标记汇报（走与 FinishRaid 相同的汇报线）</summary>
        private static void AbortRaid(MobileParty mp, SquireInfo info, string reason)
        {
            string fortName = info.TargetSettlement?.Name?.ToString() ?? "目标";
            int unburned = info.RaidQueueIds?.Count ?? 0;   // 队列里还没烧的村数（必须清空前取）
            MeritDebug.LogPermanent("侍从任务", string.Format("{0} 劫掠未完·提前回撤（{1}）｜目标={2}｜未烧村庄={3}个",
                mp.LeaderHero?.Name?.ToString() ?? "?", reason, fortName, unburned));
            info.RaidQueueIds.Clear();
            info.RaidAbortedTargets?.Clear();
            info.NeedRaidReport = true;
            info.RaidReportIncomplete = true;               // ⛔ 汇报口径 = 没烧完（对话不许再报「尽数焚毁」）
            info.RaidReportFortName = fortName;
            info.PartyMode = SquirePartyMode.ReturnHome;
            ResetRaidFleeState(mp);
            ApplyModeOrder(mp, SquirePartyMode.ReturnHome, info);
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("{0}因{1}，已停止劫掠并带残部返回您身边。",
                    mp.LeaderHero?.Name?.ToString() ?? "侍从", reason)));
        }

        /// <summary>全部村烧完：回 Follow 并标记需要向玩家汇报</summary>
        private static void FinishRaid(MobileParty mp, SquireInfo info)
        {
            string fortName = info.TargetSettlement?.Name?.ToString() ?? "目标";
            int skipped = info.RaidAbortedTargets?.Count ?? 0;   // 被强敌驱赶放弃的村（必须清空前取）
            MeritDebug.LogPermanent("侍从任务", string.Format("{0} 劫掠队列耗尽（{1}）｜被驱赶放弃={2}个｜返回玩家身边",
                mp.LeaderHero?.Name?.ToString() ?? "?", fortName, skipped));
            info.RaidQueueIds.Clear();
            info.RaidAbortedTargets?.Clear();
            info.NeedRaidReport = true;
            info.RaidReportIncomplete = skipped > 0;   // 有村没烧 ⇒ 对话改播「没烧完」，⛔ 不报「尽数焚毁」
            info.RaidReportFortName = fortName;
            info.PartyMode = SquirePartyMode.ReturnHome;
            ApplyModeOrder(mp, SquirePartyMode.ReturnHome, info);
            InformationManager.DisplayMessage(new InformationMessage(
                skipped > 0
                    ? string.Format("{0}已结束对{1}周边的劫掠（有 {2} 个村没能得手），正在返回您身边。",
                        mp.LeaderHero?.Name?.ToString() ?? "侍从", fortName, skipped)
                    : string.Format("{0}已完成对{1}周边的劫掠，正在返回您身边。",
                        mp.LeaderHero?.Name?.ToString() ?? "侍从", fortName)));
        }

        private static Settlement FindSettlement(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Settlement.All.FirstOrDefault(s => s != null && s.StringId == id);
        }
        #endregion

        #region Raid 避战
        /// <summary>
        /// 评估 Raid 部队附近威胁：视野半径内与我方交战的敌军总兵力 ≥ 我方×倍率时，返回避让目标点；否则返回null。
        /// </summary>
        public static CampaignVec2? EvaluateRaidFleePoint(MobileParty self)
        {
            if (self == null) return null;
            try
            {
                // 检测半径用“敌方参战距离”（可加入战斗的半径），而非我方视野，避免很远就无脑逃
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                int myStrength = Math.Max(1, self.Party.NumberOfAllMembers);
                bool wasFleeing = _raidFleeing.TryGetValue(self, out bool f0) && f0;
                // 滞回：逃离中用 1.5 倍参战半径扫描，且威胁降到 1.0 倍以下才解除，临界不抖动
                float detectR = wasFleeing ? joinR * 1.5f : joinR;
                float detectSq = detectR * detectR;

                int enemyStrength = 0;
                Vec2 nearestEnemy = Vec2.Zero;
                float nearestSq = float.MaxValue;
                foreach (MobileParty other in MobileParty.All)
                {
                    if (other == null || other == self || !other.IsActive) continue;
                    IFaction mf = self.MapFaction;
                    if (mf == null || other.MapFaction == null || !mf.IsAtWarWith(other.MapFaction)) continue;
                    if (other.IsCaravan || other.IsVillager) continue; // 商队/村民不算战斗威胁
                    if (other.ShouldBeIgnored) continue; // 任务队伍被原生标记忽略 ⇒ 不计入威胁
                    if (IsStationaryNonEngageable(other)) continue; // 藏身处驻守队不计入烧村强敌兵力
                    float dSq = self.Position.DistanceSquared(other.Position);
                    if (dSq > detectSq) continue;
                    enemyStrength += other.Party.NumberOfAllMembers;
                    if (dSq < nearestSq) { nearestSq = dSq; nearestEnemy = other.Position.ToVec2(); }
                }

                // 阈值：未逃离时 ≥1.5 倍才逃；已逃离时要 <1.0 倍才停（弱敌直接放行原生劫掠/接战）
                float threshold = wasFleeing ? RaidCalmStrengthRatio : RaidFleeStrengthRatio;
                bool shouldFlee = enemyStrength >= myStrength * threshold;
                if (!shouldFlee)
                {
                    if (wasFleeing) ResetRaidFleeState(self);
                    return null;
                }

                _raidFleeing[self] = true;
                // 首次被驱赶：把当前目标村标记为放弃，威胁解除后不再回头
                if (!wasFleeing && self.TargetSettlement != null && self.TargetSettlement.IsVillage)
                {
                    SquireInfo sInfo = GetInfo(self);
                    if (sInfo != null && !sInfo.RaidAbortedTargets.Contains(self.TargetSettlement.StringId))
                    {
                        sInfo.RaidAbortedTargets.Add(self.TargetSettlement.StringId);
                        MeritDebug.Log("侍从任务", string.Format("{0} 在 {1} 被强敌驱赶，放弃该目标",
                            self.LeaderHero?.Name?.ToString() ?? "?", self.TargetSettlement.Name?.ToString() ?? "?"));
                    }
                }
                // 已锁定逃离点且尚未走到（离目标还远）→ 维持原方向，不每帧重算，杜绝绕圈抽搐
                if (wasFleeing && _raidFleeGoal.TryGetValue(self, out CampaignVec2 locked))
                {
                    if (self.Position.DistanceSquared(locked) > joinR * joinR * 0.25f) return locked;
                }

                Vec2 selfPos = self.Position.ToVec2();
                MobileParty main = MobileParty.MainParty;
                Vec2 dir;
                if (main != null && main != self)
                {
                    // 优先朝玩家方向撤
                    dir = (main.Position.ToVec2() - selfPos).Normalized();
                }
                else
                {
                    // 无玩家则背向最近敌军
                    dir = (selfPos - nearestEnemy).Normalized();
                }
                if (dir.LengthSquared < 1e-6f)
                {
                    // 兜底：任意固定方向，避免目标点与自身重合
                    dir = new Vec2(1f, 0f);
                }
                Vec2 target = selfPos + dir * joinR * 2f;
                var goal = new CampaignVec2(target, !self.IsCurrentlyAtSea);
                _raidFleeGoal[self] = goal;
                return goal;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EvaluateRaidFleePoint异常", ex);
                return null;
            }
        }
        #endregion

        // ========== 自动募兵：无兵员冷却（settlement.StringId -> 冷却到期天数） ==========
        private static readonly Dictionary<string, int> _noRecruitCooldown = new Dictionary<string, int>();

        /// <summary>「这个定居点此刻有没有该偏好树的兵员」的按小时缓存：键 → 结果 / 缓存到的小时数。
        /// ⚠️ `FindNearestRecruitableSettlement` 每帧遍历全地图并逐村查权贵池，
        ///    没有这层缓存会严重拖帧并刷出上千行日志（见 `HasRecruitableVolunteers` 的注释）。</summary>
        private static readonly Dictionary<string, bool> _volunteerCheckCache =
            new Dictionary<string, bool>(StringComparer.Ordinal);
        private static readonly Dictionary<string, long> _volunteerCheckHour =
            new Dictionary<string, long>(StringComparer.Ordinal);
        // 【指令招募】冷却只保留「进村失败」一种：虚空补兵不读村池，没有「无兵员」这回事。
        private const int NoRecruitCooldownHours = 24; // 进村失败定居点的重试冷却（24 游戏小时）
        private static int _consecutiveEmptyCount = 0; // 连续进村失败计数（日志/诊断用）

        #region 自动募兵
        /// <summary>
        /// 自动募兵：非跟随状态下、AutoRecruit开启、人数不足时，就近前往友方/中立定居点招募。
        /// 返回 true 表示已接管移动（正在前往募兵或正在招募），调用方不应再 ApplyModeOrder 覆盖。
        /// 返回 false 表示未接管（人数已满/无条件/已招满），调用方应恢复原模式。
        /// </summary>
        /// <summary>本次募兵任务已经报过的目标树（侍从 id → 树 id），避免每帧重复刷屏</summary>
        private static readonly Dictionary<string, string> _loggedRecruitTree =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>专属募兵队任务的目标树正面日志（同一目标只报一次，可检索「本次募兵目标树」）</summary>
        private static void LogRecruitTargetOnce(string squireHeroId, string treeId)
        {
            try
            {
                string last;
                if (_loggedRecruitTree.TryGetValue(squireHeroId, out last) && last == treeId) return;
                _loggedRecruitTree[squireHeroId] = treeId;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] {0} 本次募兵目标树：{1}（专属募兵队任务，覆盖面板偏好）", squireHeroId, treeId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.LogRecruitTargetOnce异常", ex);
            }
        }

        /// <summary>
        /// 任务树取不到时的告警（同一侍从只报一次）。
        /// ⚠️ **不再退回面板偏好**（指令募兵退回偏好会招错兵、圈也会错）：
        ///    改为「原地等」；这一行日志用来解释为什么队伍不动。
        /// </summary>
        private static void LogRecruitTreeMissingOnce(string squireHeroId)
        {
            try
            {
                string last;
                if (_loggedRecruitTree.TryGetValue(squireHeroId, out last) && last == "!MISSING") return;
                _loggedRecruitTree[squireHeroId] = "!MISSING";
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] {0} 取不到本次募兵任务的目标树 ⇒ 产地圈无法确定，原地等（不退回面板偏好）", squireHeroId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.LogRecruitTreeMissingOnce异常", ex);
            }
        }

        /// <summary>「找不到可去的招募地点」的节流表（队伍 → 最后报过的小时数）</summary>
        private static readonly Dictionary<string, long> _loggedNoRecruitTarget =
            new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// 「范围内没有能招的兵员」的节流日志（每队每游戏小时最多一行）。
        /// ⚠️ 这一行是刚需：没有它的话，「范围收缩后一个候选都没有」表现为侍从**静止不动且日志一片空白**，
        /// 无从分辨是卡住了、还是真的没地方可去（ 排查时正是这个盲区）。
        /// </summary>
        private static void LogNoRecruitTargetOnce(MobileParty mp, List<KeyValuePair<string, int>> prefs)
        {
            try
            {
                if (mp == null) return;
                long nowHour = (long)CampaignTime.Now.ToHours;
                long last;
                if (_loggedNoRecruitTarget.TryGetValue(mp.StringId, out last) && last == nowHour) return;
                if (_loggedNoRecruitTarget.Count > 512) _loggedNoRecruitTarget.Clear();
                _loggedNoRecruitTarget[mp.StringId] = nowHour;

                var sb = new System.Text.StringBuilder();
                if (prefs != null)
                {
                    for (int i = 0; i < prefs.Count; i++)
                    {
                        if (sb.Length > 0) sb.Append(',');
                        sb.Append(prefs[i].Key);
                    }
                }
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] {0} 的产地圈内暂无可去的定居点（目标树：{1}）—— 可能这棵树在世界里没有产地，或产地全部不可达；原地等轮转（不出圈、不结束）",
                    mp.Name != null ? mp.Name.ToString() : mp.StringId,
                    sb.Length > 0 ? sb.ToString() : "未设置偏好"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.LogNoRecruitTargetOnce异常", ex);
            }
        }

        /// <summary>
        /// 【指令招募·圈】目标树推不出产地圈（兵种不在表里 / 没有文化）⇒ 这棵树在世界里没有产地定居点。
        /// 每小时最多一行，解释队伍为什么原地不动（不结束、不出圈）。
        /// </summary>
        private static void LogRecruitScopeEmptyOnce(MobileParty mp, List<KeyValuePair<string, int>> prefs)
        {
            try
            {
                if (mp == null) return;
                long nowHour = (long)CampaignTime.Now.ToHours;
                long last;
                if (_loggedNoRecruitTarget.TryGetValue(mp.StringId, out last) && last == nowHour) return;
                if (_loggedNoRecruitTarget.Count > 512) _loggedNoRecruitTarget.Clear();
                _loggedNoRecruitTarget[mp.StringId] = nowHour;

                string tree = (prefs != null && prefs.Count > 0) ? prefs[0].Key : "?";
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] {0} 的目标树（{1}）推不出产地圈 —— 这棵树在世界里没有产地定居点，原地等（不结束、不出圈）",
                    mp.Name != null ? mp.Name.ToString() : mp.StringId, tree));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.LogRecruitScopeEmptyOnce异常", ex);
            }
        }

        public static bool TryAutoRecruit(MobileParty mp, SquireInfo info)
        {
            return TryAutoRecruit(mp, info, null);
        }


        /// <summary>
        /// 进村触发：侍从队**进入定居点时**用本方的募兵逻辑招一次（由 `SquireSettlementRecruitPatch` 调用，
        /// 原生同一条进村路径已被跳过）。
        /// <para>**为什么需要单独一个入口**：`TryAutoRecruit` 是"主动赶路"模型，且对
        /// `Follow` / `Raid` / `ReturnHome` 直接排除；跟随状态跟着玩家进城时，原生 `OnBeforeSettlementEntered`
        /// 会跑 7 轮随机招募，而我们一个兵都不招 ⇒ 表现为"进村也不募兵"。</para>
        /// <para>口径与 `TryAutoRecruit` 的村内分支一致：目标 = 上限 × `SquireRecruitTargetRatio`、
        /// 偏好只做**编制裁剪**（不筛选招募）、从队长金库扣钱。⚠️ 不限制产地圈：这是"被动进村"，
        /// 与主动赶路按「兵种树产地圈」选址不同口径。</para>
        /// </summary>
        /// <returns>本次招到的人数（0 = 没招，原生路径同样已被跳过）</returns>
        public static int RecruitOnSettlementEntered(MobileParty mp, Settlement settlement)
        {
            try
            {
                if (mp == null || settlement == null || settlement.Notables == null) return 0;
                if (!MeritModSettings.SquireSystemOn) return 0;
                Hero leader = mp.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return 0;
                SquireInfo info = SquireManager.GetSquireByHero(leader);
                if (info == null) return 0;

                bool jobDriven = info.PartyMode == SquirePartyMode.Recruit;
                if (!info.AutoRecruit && !jobDriven) return 0;   // 开关关 = 不招（任务模式例外，与 TryAutoRecruit 一致）

                int limit = mp.Party.PartySizeLimit;
                float targetRatio = MeritModSettings.Instance?.SquireRecruitTargetRatio ?? 0.8f;
                int target = (int)(limit * targetRatio);
                int current = mp.Party.NumberOfAllMembers;
                if (current >= target) return 0;

                int maxCount = target - current;
                if (jobDriven)
                {
                    int left = SquireRecruitPartyService.GetRecruitingLeft(info.HeroStringId);
                    if (left <= 0) return 0;
                    if (left < maxCount) maxCount = left;
                }

                int recruited = RecruitFromSettlement(mp, info, settlement, maxCount, null, leader);
                if (recruited <= 0)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 进村触发：{0} 在{1}没招到（钱不够/池子空/已达上限）",
                        leader.Name?.ToString() ?? "?", settlement.Name?.ToString() ?? "?"));
                    return 0;
                }

                List<KeyValuePair<string, int>> prefs = SquireRecruitPrefStore.Get(info.HeroStringId);
                int trimmed = TrimToRatio(mp, info, prefs, recruited);
                if (jobDriven) SquireRecruitPartyService.ReportRecruited(info.HeroStringId, recruited);

                MeritDebug.Log("募兵", string.Format("[募兵] 进村触发：{0} 在{1}招 {2} 人{3}",
                    leader.Name?.ToString() ?? "?", settlement.Name?.ToString() ?? "?",
                    recruited,
                    trimmed > 0 ? string.Format("（编制裁剪 {0} 人，净人数不变）", trimmed) : ""));
                return recruited;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.RecruitOnSettlementEntered异常", ex);
                return 0;
            }
        }

        /// <summary>
        /// 自动募兵：非跟随状态下、AutoRecruit开启、人数不足时，就近前往友方/中立定居点招募。
        /// 返回 true 表示已接管移动（正在前往募兵或正在招募），调用方不应再 ApplyModeOrder 覆盖。
        /// 返回 false 表示未接管（人数已满/无条件/已招满），调用方应恢复原模式。
        /// <para>**`buyer` = 本次「出钱的人」与「判定可招募档位的买方」**（默认 null = 本队队长，
        /// 行为与加这个参数之前逐行一致）。专属募兵队那条路传 `Hero.MainHero`（替**玩家**招兵）。</para>
        /// </summary>
        public static bool TryAutoRecruit(MobileParty mp, SquireInfo info, Hero buyer)
        {
            _recruitMoveGoal = null;   // 每次重新判定：本次没接管时绝不能把上一次的目标留给调用方
            _recruitHoldGoal = null;   // 同上：只有本次真的进了村才要求留宿
            if (mp == null || info == null) return false;
            // 【专属募兵队】Recruit 模式是玩家在对话里**明确下达的任务**（还指定了兵种与数量），
            // 所以它不吃 MCM 的自动募兵开关；其余模式仍严格跟随该开关（与改动前逐行一致）。
            bool jobDriven = info.PartyMode == SquirePartyMode.Recruit;
            if (!info.AutoRecruit && !jobDriven) return false;
            // 【维护者定案】指令募兵高于自动募兵：名下有未结束的任务时，自动分支一律让位。
            if (!jobDriven && SquireRecruitPartyService.HasActiveJob(mp.LeaderHero)) return false;
            if (info.PartyMode == SquirePartyMode.Follow || info.PartyMode == SquirePartyMode.Raid
                || info.PartyMode == SquirePartyMode.ReturnHome) return false;
            if (mp.MapEvent != null || mp.SiegeEvent != null) return false;

            // 【指令招募】删掉「无兵员暂停一天」：虚空补兵不读村池，补到 0 人的原因
            //   只剩「队伍满 / 兵种解析失败 / 异常」，而队伍满在上面 `current >= target` 已截住
            //   ⇒ 暂停一天只会让招募任务白停一天，与「跑一圈不够就接着跑」冲突。

            float targetRatio = MeritModSettings.Instance?.SquireRecruitTargetRatio ?? 0.8f;
            int limit = mp.Party.PartySizeLimit;
            // ⚠️ **下面这个「双保险」已失效，别再当成生效的闸**（ 维护者取消侍从人数上限）：
            //    `SquireRank.GetLeaderCap` 现**恒返回 -1** ⇒ `rankCap > 0` 永不成立，整段是死保护。
            // ⛔ 也别把 25/50/100 当现行口径 —— 那是 `Rank1Cap/Rank2Cap/Rank3Cap` 的**历史常量**（已退役、仅为对旧日志），
            //    侍从队的实际上限走**原生 `PartySizeLimitModel`**（20 + 0.25×管理技能 + perk + 家族/政策加成）。
            // ⚠️ 【募兵任务】期间必须**跳过这个压缩** —— 任务给的临时上限（`GetCapGrant`）在
            //    `MeritSquireGameModels.MeritPartySizeLimitModel` 那边**另行撑开**；在这里压回去会让侍从永远招不满。
            Hero recruitLeader = mp.LeaderHero;
            if (!jobDriven && recruitLeader != null && SquireManager.IsSquire(recruitLeader))
            {
                int rankCap = SquireRank.GetLeaderCap(recruitLeader);
                if (rankCap > 0 && rankCap < limit) limit = rankCap;
            }
            // 【旧口径专属募兵队】那支无队长队由他出去招，它的名额不占本队 ⇒ 需求要另算一遍。
            // 新口径没有这支队，`GetSubordinateDemand` 恒为 0。
            int subDemand = SquireRecruitPartyService.GetSubordinateDemand(mp);
            int current = mp.Party.NumberOfAllMembers;

            // 目标人数：
            // · 新口径 = **下令那一刻的队伍人数 + 本次需求**（玩家点的是确数，不走 0.8 比例）
            // · 其余情况 = 沿用原行为（上限 × 比例 + 旧口径募兵队需求）
            int target;
            if (jobDriven)
            {
                int baseCount = SquireRecruitPartyService.GetJobBaseCount(info.HeroStringId);
                int need = SquireRecruitPartyService.GetJobNeed(info.HeroStringId);
                if (baseCount <= 0 || need <= 0) return NoTakeover(mp, "任务行异常（基准人数/需求没落上）");
                // ⚠️ 这里是 `BaseCount + Need`（**绝对目标人数**），不是 `BaseCount + subDemand`：
                //    新口径的 `subDemand` 恒为 0，写成那样就等价于「目标 = 当前人数」，会立刻判定招满而一趟都不去招。
                // 与临时上限同口径（多给余量）：否则队伍一到「基准 + 需求」就判满，任务差 1 人时死锁。
                target = baseCount + need + SquireRecruitPartyService.RecruitCapSlack;
                // 已经招够 ⇒ 不接管，交给 `TickJob` 判返航
                if (SquireRecruitPartyService.GetRecruitingLeft(info.HeroStringId) <= 0)
                {
                    _consecutiveEmptyCount = 0;
                    return NoTakeover(mp, string.Format("募兵计数已达标（{0}/{1}），等状态机带回返航", baseCount + need, baseCount + need));
                }
            }
            else
            {
                target = (int)(limit * targetRatio) + subDemand;
            }
            if (current >= target)
            {
                _consecutiveEmptyCount = 0;
                // 【满额死锁】队伍先满、任务计数还差人 ⇒ 提前结束并返航。
                //   不这么做就只有「不接管 + 不返航」两条路，侍从会站在村里逐帧 Hold。
                if (jobDriven) SquireRecruitPartyService.FinishRecruitByCapacity(mp, info.HeroStringId, current, target);
                return NoTakeover(mp, string.Format("队伍人数已达目标（{0}/{1}）", current, target));
            }

            Hero leader = mp.LeaderHero;
            if (leader == null) return false;

            // 自动募兵的偏好兵种与权重（空表 = 未设置 = 完全沿用改动前的行为）。
            // 只在本方法取一次再往下传：这段跑在「每小时 + 每帧 AI」两条高频路径上，
            // 不能在定居点循环里反复取（SquireRecruitPrefStore.Get 每次都要新建一个 List）。
            List<KeyValuePair<string, int>> recruitPrefs = SquireRecruitPrefStore.Get(info.HeroStringId);
            // 【专属募兵队】本次要招的兵种是玩家派队时选的那一棵树 ⇒ 按它覆盖面板里的常规偏好。
            // 不覆盖的话，「面板偏好」与「派队时选的兵种」不一致时侍从会招回一堆用不上的兵，
            // 而募兵队那边按树收货，永远等不到自己要的人。
            if (jobDriven)
            {
                string jobTree = SquireRecruitPartyService.GetRecruitingTreeId(info.HeroStringId);
                if (!string.IsNullOrEmpty(jobTree))
                {
                    recruitPrefs = new List<KeyValuePair<string, int>>
                    {
                        new KeyValuePair<string, int>(jobTree, 1)
                    };
                    LogRecruitTargetOnce(info.HeroStringId, jobTree);
                }
                else
                {
                    // 【指令募兵·圈】没有任务树 ⇒ 圈无法确定：**不退回面板偏好**、也不放行全图
                    LogRecruitTreeMissingOnce(info.HeroStringId);
                    return NoTakeover(mp, "指令募兵缺少目标树，产地圈无法确定（原地等）");
                }
            }

            // 【指令募兵·圈 = 该兵种树的产地定居点】（维护者定）
            //   指令募兵：任务行目标树；自动募兵：面板偏好树。圈内轮转，**不出圈、不退回全图**。
            List<TargetScope> targetScopes = BuildTargetScopes(recruitPrefs);
            if (jobDriven && targetScopes.Count == 0)
            {
                // 树解析不出文化（兵种不在表里 / 没有文化）⇒ 这棵树在世界里没有产地定居点
                LogRecruitScopeEmptyOnce(mp, recruitPrefs);
                return NoTakeover(mp, "指令募兵的目标树推不出产地圈（原地等，不结束）");
            }

            // 目标容器：
            // · **新口径** —— 就是侍从自己的队（兵直接进队，招满后玩家在交接界面里拿走）
            // · **旧口径** —— 那支无队长募兵队（只为兼容旧存档里正在跑的任务）
            MobileParty destParty = mp;
            int destMaxCount = target - current;
            Hero destBuyer = buyer;
            if (jobDriven)
            {
                // 「还要招几个」两种口径都按任务计数算（新口径 = `Need - 累计招到`）
                destMaxCount = SquireRecruitPartyService.GetRecruitingLeft(info.HeroStringId);
                MobileParty rp = SquireRecruitPartyService.GetRecruitingParty(info.HeroStringId);
                if (rp != null)
                {
                    // 旧口径：拿得到那支募兵队才改容器
                    destParty = rp;
                    // 募兵队无队长 ⇒ 「出钱的人」与「可招募档位的买方」都必须由调用方给
                    // （只按队长的那个重载会拿到 null 直接返回 0）。
                    destBuyer = leader;
                }
            }

            // 已在定居点内 → 执行招募
            Settlement here = mp.CurrentSettlement;
            // ⭐【被踢量具】上一帧刚进村成功、这一帧又空了 ⇒ 是被原生每帧的「踢出定居点」赶出来的。
            //   一次就把三条留宿判据全打出来，不再靠猜。
            if (here == null)
            {
                string prevGate;
                if (_lastEnteredSettlement.TryGetValue(mp.StringId, out prevGate))
                {
                    _lastEnteredSettlement.Remove(mp.StringId);
                    LogKickedSnapshot(mp, prevGate);
                }
            }
            else
            {
                _lastEnteredSettlement.Remove(mp.StringId);
            }
            if (here != null && here.Notables != null)
            {
                // 当前村不在「这棵树产地的圈」内（例如从 Patrol 切来、人恰在圈外村）：不在此招，先去下一个圈内村
                if (targetScopes.Count > 0 && !IsInTargetScope(here, targetScopes))
                {
                    Settlement outOfScopeNext = PickNextRecruitSettlement(mp, here, buyer ?? leader, targetScopes);
                    if (outOfScopeNext != null)
                    {
                        RecruitDiag(mp, "圈外换村", "下一个=" + (outOfScopeNext.Name?.ToString() ?? outOfScopeNext.StringId));
                        MoveToRecruitSettlement(mp, outOfScopeNext);
                        return true;
                    }
                    return NoTakeover(mp, "当前村不在产地圈内，且圈内没有下一个村（原地等轮转）");
                }
                RecruitDiag(mp, "村内招募", string.Format("定居点={0} 还要招={1} 偏好={2} 种",
                    here.Name != null ? here.Name.ToString() : here.StringId, destMaxCount,
                    recruitPrefs != null ? recruitPrefs.Count : 0));

                int recruited;
                if (destParty == mp)
                {
                    // 【虚空补兵 · 维护者定案】兵从虚空生成：不看村池、不看关系、不清槽。
                    //   指令（下单已付清）⇒ paidByJob=true，执行期不扣钱；自动募兵 ⇒ false，逐兵扣到 0 为止。
                    CharacterObject jobTroop = null;
                    if (jobDriven)
                    {
                        try
                        {
                            string jobTroopId = SquireRecruitPartyService.GetJobTroopId(info.HeroStringId);
                            if (!string.IsNullOrEmpty(jobTroopId)) jobTroop = SquireRecruitPartyService.FindTroopById(jobTroopId);
                            if (jobTroop == null)
                            {
                                MeritDebug.LogPermanent("募兵",
                                    "[募兵] ⚠ 任务兵种取不到，回落按偏好虚空补兵（不会去取村兵）");
                            }
                        }
                        catch { }
                    }
                    string placeName = here.Name != null ? here.Name.ToString() : here.StringId;
                    // 【判据安全】paidByJob 不只信 PartyMode：任务行还在（HasActiveJob）就按「已付清」处理，
                    //   免得模式与任务行不同步时，已付款的任务又被扣一次侍从金库。
                    bool paidByJob = jobDriven || SquireRecruitPartyService.HasActiveJob(mp.LeaderHero);
                    recruited = SquireVirtualRecruit.TryFill(mp, info, destMaxCount, jobTroop,
                        paidByJob, jobDriven ? "指令募兵" : "自动募兵", placeName);
                }
                else
                {
                    // 旧口径（兼容旧档里的无队长募兵队）：保留原来的真招募逻辑。
                    // 招募期间置上下文：`OnTroopRecruited` 事件参数里**没有队伍**，
                    // 只能靠它把档案位置记到收兵的那支队（募兵队）而不是发起侍从的队。
                    SquireRecruitPartyService.ActiveRecruitDestParty = destParty;
                    try
                    {
                        recruited = RecruitFromSettlement(destParty, info, here, destMaxCount, null, destBuyer);
                    }
                    finally
                    {
                        SquireRecruitPartyService.ActiveRecruitDestParty = null;
                    }
                }
                if (recruited > 0)
                {
                    _consecutiveEmptyCount = 0;
                    // 【村庄轮转】记下「这个村这次招到兵了」⇒ 下一轮选址把它的优先级降下来
                    MarkRecruitVisit(mp, here);
                    // 【募兵任务】回报计数：新口径靠它判「招满了没有」（比人数差稳，战斗减员不会冲掉计数）
                    SquireRecruitPartyService.ReportRecruited(info.HeroStringId, recruited);
                    MeritDebug.Log("募兵", string.Format("{0} 在 {1} 招募{2}人{3}",
                        leader.Name?.ToString() ?? "?", here.Name?.ToString() ?? "?", recruited,
                        (destParty != mp) ? "（直接进募兵队）" : "（进本队）"));

                    if (destParty != mp)
                    {
                        // 旧口径：仍做编制比例裁剪（真遣散、净人数不变）
                        int trimmedNow = TrimToRatio(mp, info, recruitPrefs, recruited);
                        if (trimmedNow > 0)
                        {
                            MeritDebug.Log("募兵", string.Format(
                                "[编制裁剪] {0} 本轮招 {1} 人、裁 {2} 人 ⇒ 净人数不变（只做低级换高级）",
                                leader.Name?.ToString() ?? "?", recruited, trimmedNow));
                        }
                    }
                    else
                    {
                        // 【虚空补兵】新口径不再事后裁剪：补兵时已按玩家比例选兵，
                        //   裁掉再补会变成「补 10 裁 10」的永动跑村（净人数不涨、队伍一直在路上）。
                        // 【补完即离村】找不到下一村（scope 只剩本村 / 全在冷却）时也不能停在原地：
                        //   村内分支每帧都会走，不离村就会逐帧补 10 —— 一村几帧把 Need 招满，装样子失效。
                        try { LeaveSettlementAction.ApplyForParty(mp); } catch { }
                    }
                }
                else
                {
                    // 【指令招募】不再按「无兵员」给村子记冷却：虚空补兵与村子无关。
                    //   这里补 0 只可能是兵种解析失败/异常；「进村失败」有它自己的冷却（见村口分支），不混用。
                    RecruitDiag(mp, "村内补0", here.Name?.ToString() ?? here.StringId);
                }
                // 招满了 → 不接管，交给 `TickJob` 判返航
                if (jobDriven && SquireRecruitPartyService.GetRecruitingLeft(info.HeroStringId) <= 0) return false;
                int after = mp.Party.NumberOfAllMembers;
                if (after >= target) return false;
                // 本村本轮已处理过 ⇒ 记下来，换村时不再选它（一圈跑完才清空重来）
                MarkRecruitRoundVisited(mp, here);
                // 没招满 → 下一个村（轮转不停；一圈跑完从第一个重新开始）
                Settlement next = PickNextRecruitSettlement(mp, here, buyer ?? leader, targetScopes);
                if (next == null) { LogNoRecruitTargetOnce(mp, recruitPrefs); return false; }
                RecruitDiag(mp, "换村", "下一个=" + (next.Name != null ? next.Name.ToString() : next.StringId));
                MoveToRecruitSettlement(mp, next);
                return true;
            }

            // 不在定居点 → 下一个村（同一套轮转：跑完一圈从第一个重新开始）
            Settlement targetSettlement = PickNextRecruitSettlement(mp, null, buyer ?? leader, targetScopes);
            if (targetSettlement == null) { LogNoRecruitTargetOnce(mp, recruitPrefs); return false; }

            // ⚠️⚠️ 【走到村口就要**显式进村**】这是「侍从一直待在村庄旁边、却一个兵都不招」的真正原因：
            //    AI 部队光靠 `GoToSettlement` 只会走到村边，`mp.CurrentSettlement` **始终是 null**，
            //    而下面那条「在定居点里招」的分支要求 `CurrentSettlement != null` ⇒ 永远进不去。
            //    项目里早就有同一招：`Garrison` 驻守进城、以及 `EnsureFollowEnterSettlement`（跟随玩家进城）
            //    都用的是 `EnterSettlementAction.ApplyForParty`。这里照抄同一套路。
            if (mp.CurrentSettlement == null && IsAtSettlementGate(mp, targetSettlement))
            {
                // ⚠️⚠️ 【进村重试上限】真机实测：进村失败时这条分支**每帧都进**，
                //   日志 `已到 … 村口，显式进村准备招募` 连刷几十条（140ms/条）⇒ 侍从在村口
                //   "进进出出"却永远招不到兵（维护者报的现象）。
                //   原因是一部分据点（实测：荣军院村）拿不到 `EnterSettlementAction` 的落脚点，
                //   调用返回但 `CurrentSettlement` 仍是 null ⇒ 下一帧又进来，无限循环、且不换村。
                //   ⇒ 同一目标据点最多试 `GateEnterRetryLimit` 次；超了就记该村冷却、**换下一个村**。
                string gateKey = RecruitVisitKey(mp, targetSettlement) ?? "?";
                int tried;
                _gateEnterTries.TryGetValue(gateKey, out tried);
                tried++;
                _gateEnterTries[gateKey] = tried;

                if (tried > GateEnterRetryLimit)
                {
                    _gateEnterTries.Remove(gateKey);
                    MarkNoRecruitCooldown(targetSettlement);
                    _consecutiveEmptyCount++;
                    MeritDebug.Log("募兵", string.Format(
                        "[募兵] ★进村失败★ {0} 在 {1} 村口连试 {2} 次仍进不去 ⇒ 记冷却、换村（连空 {3}）",
                        mp.LeaderHero != null ? mp.LeaderHero.Name?.ToString() ?? mp.StringId : mp.StringId,
                        targetSettlement.Name != null ? targetSettlement.Name.ToString() : targetSettlement.StringId,
                        GateEnterRetryLimit, _consecutiveEmptyCount));
                    // 落到下面「找下一个村」
                }
                else
                {
                    Hero rl = mp.LeaderHero;
                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 已到 {1} 村口，显式进村准备招募（第 {2}/{3} 次）",
                        rl != null && rl.Name != null ? rl.Name.ToString() : mp.StringId,
                        targetSettlement.Name != null ? targetSettlement.Name.ToString() : targetSettlement.StringId,
                        tried, GateEnterRetryLimit));
                    EnterSettlementAction.ApplyForParty(mp, targetSettlement);
                    // ⭐【进村量具】「调用成功」≠「留得下来」：原生每帧都会把不留宿的队伍踢出定居点
                    //   （`CampaignTickCacheDataStore.Tick` → `LeaveSettlementAction.ApplyForParty`），
                    //   留宿判据见 `MobileParty.CheckExitingSettlementParallel`。所以这里直接读回状态，
                    //   把三条留宿判据（ShortTermBehavior / Ai.IsDisabled / ShortTermTargetSettlement）一起打出来。
                    LogEnterSnapshot(mp, targetSettlement, tried);
                    if (mp.CurrentSettlement != null) _lastEnteredSettlement[mp.StringId] = targetSettlement.StringId ?? "?";
                    // ⭐【进村留宿】进村成功还不够，必须**本帧明确输出 Hold**，否则下一帧就被踢出去。
                    //   原因：`MobilePartyAi.SetAiBehavior` 会用 `GetBehaviors` 的输出覆盖 `ShortTermBehavior`
                    //   ⇒ 直接调 `SetMoveModeHold()` 会被同一帧盖掉，只有「我们输出 Hold」才算数。
                    //   不放行的理由：原生接管后见到附近敌人就设 `EngageParty`，
                    //   而留宿三条条件要的正是 `ShortTermBehavior == Hold` —— 于是每帧进、每帧被踢。
                    _recruitHoldGoal = targetSettlement;
                    return true;   // 本帧不动移动；下一帧就会走「村内招募」分支
                }
            }
            else if (mp.CurrentSettlement != null)
            {
                // 已经进村了 ⇒ 清掉重试计数，下次换村从 0 开始
                _gateEnterTries.Remove(RecruitVisitKey(mp, targetSettlement) ?? "?");
            }

            RecruitDiag(mp, "赶路", "目标=" + (targetSettlement.Name != null ? targetSettlement.Name.ToString() : targetSettlement.StringId));
            MoveToRecruitSettlement(mp, targetSettlement);
            return true;
        }

        /// <summary>
        /// 本帧募兵要去的定居点（`MoveToRecruitSettlement` 每次调用都记下当前目标；`TryAutoRecruit` 开头清空）。
        /// 【为什么需要】`DirectIndependentParty` 在 `TryAutoRecruit` 返回 true 时**必须返回一个
        /// `GoToSettlement` directive 来强制接管本帧行为** —— 只设 `DefaultBehavior` 再放行原生是不够的：
        /// 原生会按自己的 initiative 重算行为、把我们设的默认行为盖掉（ 实测：
        /// 日志里目标一直是同一个村、节流后每小时还在重下令，但队伍压根没过去，
        /// `CurrentSettlement` 永远为 null ⇒ 招募分支永远进不去）。
        /// </summary>
        private static Settlement _recruitMoveGoal;

        /// <summary>本帧要不要「进村留宿」：非 null ⇒ 调用方必须输出 `AiBehavior.Hold` 的 directive。
        /// 【为什么需要】只把 `CurrentSettlement` 设上留不住：原生 `CampaignTickCacheDataStore.Tick`
        /// 每帧把「不留宿」的队伍踢出定居点（`MobileParty.CheckExitingSettlementParallel`），
        /// 留宿条件只有 `ShortTermBehavior == Hold` / `Ai.IsDisabled` / `ShortTermTargetSettlement == 当前村`。
        /// 放行原生 ⇒ 原生见到附近敌人就设 `EngageParty` ⇒ 三条全不满足 ⇒ 立刻被踢（真机 `★进村被踢★`）。</summary>
        private static Settlement _recruitHoldGoal;

        /// <summary>节流：队伍 StringId → 最后一次下达的募兵目标定居点 StringId</summary>
        private static readonly Dictionary<string, string> _recruitMoveTarget =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>节流：队伍 StringId → 最后一次下达募兵移动指令的**真实毫秒**（`Environment.TickCount`）</summary>
        private static readonly Dictionary<string, int> _recruitMoveTick = new Dictionary<string, int>();

        /// <summary>
        /// 同一个招募目标至少隔这么多**真实毫秒**才重下一次移动指令（防 initiative 覆盖）。
        /// ⚠️⚠️ 必须是**真实毫秒**（`Environment.TickCount`），绝不能用游戏时间：
        ///    实测大地图时间流速可以快到「一天 8 秒」（1 游戏小时 ≈ 0.33 秒），
        ///    按游戏小时节流**等于没节流** —— 日志里「前往…募兵」每 0.8 秒重下一次，
        ///    把「进村」流程反复打断，侍从永远走不进村、招募分支永远进不去。
        ///    （这正是核心记忆里那条铁律：心跳/节流必须用真实毫秒，不能用游戏时间。）
        /// </summary>
        private const int RecruitMoveRepublishMs = 10000;

        /// <summary>部队是否已经贴到定居点门口（供「显式进村」用）。
        /// 阈值取原生遭遇参战半径（3 格）—— 与 `SquireReportOpener` 判「到位」同一口径。</summary>
        private static bool IsAtSettlementGate(MobileParty mp, Settlement s)
        {
            try
            {
                if (mp == null || s == null) return false;
                float r = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                return mp.Position.DistanceSquared(s.Party.Position) <= r * r;
            }
            catch { return false; }
        }

        /// <summary>进村动作的即时快照（诊断：调用后到底进没进去、原生留宿判据各是什么）。</summary>
        private static void LogEnterSnapshot(MobileParty mp, Settlement s, int tried)
        {
            try
            {
                if (mp == null || s == null) return;
                string cur = "空";
                if (mp.CurrentSettlement != null)
                    cur = mp.CurrentSettlement.Name != null ? mp.CurrentSettlement.Name.ToString() : mp.CurrentSettlement.StringId;
                string stt = "空";
                if (mp.ShortTermTargetSettlement != null)
                    stt = mp.ShortTermTargetSettlement.Name != null ? mp.ShortTermTargetSettlement.Name.ToString() : mp.ShortTermTargetSettlement.StringId;
                string tgt = "空";
                if (mp.TargetSettlement != null)
                    tgt = mp.TargetSettlement.Name != null ? mp.TargetSettlement.Name.ToString() : mp.TargetSettlement.StringId;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵][进村快照] {0} → {1}（第{2}次）｜调用后 CurrentSettlement={3}｜距离={4:F2}（判定阈值 {5:F1}）｜ShortTerm={6}｜ShortTermTarget={7}｜Default={8}｜AiDisabled={9}｜TargetSettlement={10}",
                    mp.LeaderHero != null && mp.LeaderHero.Name != null ? mp.LeaderHero.Name.ToString() : mp.StringId,
                    s.Name != null ? s.Name.ToString() : s.StringId,
                    tried, cur,
                    Math.Sqrt(mp.Position.DistanceSquared(s.Party.Position)),
                    Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius,
                    mp.ShortTermBehavior, stt, mp.DefaultBehavior,
                    mp.Ai != null && mp.Ai.IsDisabled, tgt));
            }
            catch { }
        }

        /// <summary>「上一帧刚进村、这一帧又空了」的快照：打三条留宿判据，定死是谁不满足。</summary>
        private static void LogKickedSnapshot(MobileParty mp, string gateId)
        {
            try
            {
                if (mp == null) return;
                string stt = "空";
                if (mp.ShortTermTargetSettlement != null)
                    stt = mp.ShortTermTargetSettlement.Name != null ? mp.ShortTermTargetSettlement.Name.ToString() : mp.ShortTermTargetSettlement.StringId;
                string tgt = "空";
                if (mp.TargetSettlement != null)
                    tgt = mp.TargetSettlement.Name != null ? mp.TargetSettlement.Name.ToString() : mp.TargetSettlement.StringId;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] ★进村被踢★ {0} 上一步刚进 {1}，本帧 CurrentSettlement=空｜ShortTerm={2}｜ShortTermTarget={3}｜Default={4}｜AiDisabled={5}｜TargetSettlement={6}",
                    mp.LeaderHero != null && mp.LeaderHero.Name != null ? mp.LeaderHero.Name.ToString() : mp.StringId,
                    gateId, mp.ShortTermBehavior, stt, mp.DefaultBehavior,
                    mp.Ai != null && mp.Ai.IsDisabled, tgt));
            }
            catch { }
        }

        /// <summary>
        /// 下达「去这个定居点募兵」的移动指令。
        /// ⚠️⚠️ **不能靠 `DefaultBehavior` / `TargetSettlement` 判「是不是已经在去了」** ——
        ///    原生会在队伍**到达**后把 `DefaultBehavior` 重置回 `Hold`，于是那个判据**永远为假**，
        ///    实测每 14 秒重下 838 次，把「进村」流程反复打断：侍从卡在村口进不去，
        ///    而招募分支要求 `CurrentSettlement != null` ⇒ 一个兵都招不到（ 实测就是这个）。
        /// 所以改成**自己记账**：同一个目标只在「离上次下达满 `RecruitMoveRepublishMs` **真实毫秒**」时才重下一次，
        /// 其余帧一律不下；换目标时立即下（并先离城 —— 在村里 `GoToSettlement` 不生效）。
        /// </summary>
        private static void MoveToRecruitSettlement(MobileParty mp, Settlement target)
        {
            try
            {
                if (mp == null || target == null) return;

                // 记下本帧目标：`DirectIndependentParty` 靠它构造「强制接管」的 directive
                // ⚠️ 不在这里记「本轮已访问」：目标是**去**的村，不是**去过**的村；
                //   在这里记会让下一帧选址立刻跳过它 ⇒ 两秒内换村（违反判据）。
                _recruitMoveGoal = target;

                string id = !string.IsNullOrEmpty(mp.StringId) ? mp.StringId : "?";
                int nowTick = Environment.TickCount;

                string lastTarget;
                bool known = _recruitMoveTarget.TryGetValue(id, out lastTarget);
                if (known && lastTarget == target.StringId)
                {
                    int lastTick;
                    if (_recruitMoveTick.TryGetValue(id, out lastTick)
                        && unchecked(nowTick - lastTick) < RecruitMoveRepublishMs)
                        return;
                }

                if (_recruitMoveTarget.Count > 256) { _recruitMoveTarget.Clear(); _recruitMoveTick.Clear(); }
                _recruitMoveTarget[id] = target.StringId;
                _recruitMoveTick[id] = nowTick;

                // 队伍已经在村里、且要去的是**别的**定居点：必须先离城，否则 `GoToSettlement` 在村内不生效
                //（实测表现就是「卡在村庄里面不动」）。
                // ⚠️ 目标**就是当前所在的村**时绝不能离城 —— 那会变成「出去再回来」的进进出出死循环。
                if (mp.CurrentSettlement != target)
                    EnsureLeaveSettlementForMove(mp, AiBehavior.GoToSettlement);
                mp.SetMoveGoToSettlement(target, MobileParty.NavigationType.All, false);

                // 只在目标变化 / 满一小时重下时走到这里 ⇒ 这条日志天然节流
                Hero lh = mp.LeaderHero;
                MeritDebug.LogPermanent("募兵", string.Format("[募兵] {0} 前往 {1} 募兵",
                    lh != null && lh.Name != null ? lh.Name.ToString() : id,
                    target.Name != null ? target.Name.ToString() : target.StringId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.MoveToRecruitSettlement异常", ex);
            }
        }

        /// <summary>节流：队伍 StringId → 最后一次输出的**真实毫秒**（`Environment.TickCount`）</summary>
        private static readonly Dictionary<string, int> _loggedRecruitSkip = new Dictionary<string, int>();

        /// <summary>节流：队伍 StringId → 最后一次打募兵诊断心跳的真实毫秒</summary>
        private static readonly Dictionary<string, int> _recruitDiagTick = new Dictionary<string, int>();

        /// <summary>通用节流：同一支队在 `ms` **真实毫秒**内只放行一次（返回 true = 这次该输出）。
        /// ⚠️ 一律用真实毫秒，不用游戏时间 —— 大地图时间流速可快到「一天 8 秒」，按游戏时间节流等于没节流。</summary>
        private static bool DiagThrottle(Dictionary<string, int> table, MobileParty mp, int ms)
        {
            return DiagThrottleEx(table, !string.IsNullOrEmpty(mp?.StringId) ? mp.StringId : "?", ms);
        }

        /// <summary>同上，但直接给节流 key —— 带**阶段名**用，避免同一时刻的多个埋点互相吞掉。</summary>
        private static bool DiagThrottleEx(Dictionary<string, int> table, string key, int ms)
        {
            try
            {
                int now = Environment.TickCount;
                int last;
                if (table.TryGetValue(key, out last) && unchecked(now - last) < ms) return false;
                if (table.Count > 512) table.Clear();
                table[key] = now;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【募兵诊断】一条综合状态行（每队每 3 秒**真实时间**最多一行）。
        /// 目的：让「到底卡在哪一步」在日志里一眼可见 —— 之前只有一个静止的「前往 X 募兵」，
        /// 分不清是**还在赶路**、**到了村口进不去**、还是**压根没进招募分支**（维护者  要求细化）。
        /// 只对**正在跑募兵任务**的侍从输出，其他队伍一条都不打（否则日志会被刷爆）。
        /// </summary>
        public static void RecruitDiag(MobileParty mp, string stage, string detail)
        {
            try
            {
                if (mp == null || !MeritDebug.MasterEnabled) return;
                Hero leader = mp.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return;
                if (!SquireRecruitPartyService.HasActiveJob(leader)) return;
                // ⚠️ 节流 key 必须带**阶段**：否则同一次 `GetBehaviors` 里先打的「进入」会把紧随其后的
                //    「被跟随分支拦截 / 已接管」全吞掉 —— 实测日志里就只剩「进入」，
                //    把最关键的「到底走了哪条分支」藏了起来（ 踩过这个坑）。
                string diagKey = (!string.IsNullOrEmpty(mp.StringId) ? mp.StringId : "?") + "|" + stage;
                if (!DiagThrottleEx(_recruitDiagTick, diagKey, 3000)) return;

                string where = mp.CurrentSettlement != null
                    ? "村内:" + (mp.CurrentSettlement.Name != null ? mp.CurrentSettlement.Name.ToString() : "?")
                    : "野外";
                string posText;
                try
                {
                    posText = string.Format("({0:F0},{1:F0})", mp.Position.X, mp.Position.Y);
                    if (mp.TargetSettlement != null)
                        posText += string.Format(" 距目标还要 {0:F0}", mp.Position.Distance(mp.TargetSettlement.Position));
                }
                catch { posText = "?"; }

                // 「到了村旁却进不去」时，真正挡路的往往不是距离，而是这些状态之一 —— 一次全打出来
                string extra;
                try
                {
                    extra = string.Format("mapEvent={0} siege={1} sea={2} army={3} 短行为={4} 可动={5}",
                        mp.MapEvent != null ? "有" : "无",
                        mp.SiegeEvent != null ? "有" : "无",
                        mp.IsCurrentlyAtSea ? "是" : "否",
                        mp.Army != null ? "在军团" : "无",
                        mp.ShortTermBehavior,
                        mp.IsActive ? "是" : "否");
                    // 【临时上限排查】把「上限链」整条打出来：
                    // 生效上限 / 任务授予值 / 位阶上限 / 任务基准人数 / 需求
                    extra += string.Format(" ｜生效上限={0} 授予={1} 位阶={2} 基准={3} 需求={4}",
                        mp.Party.PartySizeLimit,
                        SquireRecruitPartyService.GetCapGrant(leader),
                        SquireRank.GetLeaderCap(leader),
                        SquireRecruitPartyService.GetJobBaseCount(leader.StringId),
                        SquireRecruitPartyService.GetJobNeed(leader.StringId));
                    // 【上限缓存实验】读一次 → 推一次名册版本号 → 再读一次 → 再直调 model 一次。
                    // 三个值一比就能立刻分清：是「model 算错」还是「PartySizeLimit 缓存没失效」。
                    try
                    {
                        int beforePush = mp.Party.PartySizeLimit;
                        // 直接反射读 `PartyBase` 的两个私有字段：看「失效」到底有没有把它们改掉。
                        // 判定版本号被置 -1（或名册版本号变了）才会触发重算 —— 这是唯一能证明缓存是否失效的直接证据。
                        var pbType = typeof(PartyBase);
                        var fVer = pbType.GetField("_partyMemberSizeLastCheckVersion",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var fCap = pbType.GetField("_cachedPartyMemberSizeLimit",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        int verBefore = fVer != null ? (int)fVer.GetValue(mp.Party) : -999;
                        int capBefore = fCap != null ? (int)fCap.GetValue(mp.Party) : -999;

                        SquireRecruitPartyService.InvalidateSizeLimitCache(leader);

                        int verAfter = fVer != null ? (int)fVer.GetValue(mp.Party) : -999;
                        int capAfter = fCap != null ? (int)fCap.GetValue(mp.Party) : -999;
                        int afterPush = mp.Party.PartySizeLimit;
#if VERSION_1_5
                        int modelDirect = (int)Campaign.Current.Models.PartySizeLimitModel
                            .GetPartyMemberSizeLimit(mp.Party, mp.Party.IsMobile && mp.Party.MobileParty.IsCurrentlyAtSea).ResultNumber;
#else
                        int modelDirect = (int)Campaign.Current.Models.PartySizeLimitModel
                            .GetPartyMemberSizeLimit(mp.Party).ResultNumber;
#endif
                        extra += string.Format(
                            " ｜读前={0} 失效后={1} model直调={2}｜内部:判定版本{3}→{4} 缓存值{5}→{6} 名册版本={7} 有字段={8}",
                            beforePush, afterPush, modelDirect,
                            verBefore, verAfter, capBefore, capAfter, mp.MemberRoster.VersionNo,
                            (fVer != null && fCap != null));
                        // 【为什么加这几个】上一轮出现「字段里明明是 56，`PartySizeLimit` 却返回 25」的自相矛盾，
                        // 所以这里把「对象身份」和「绕过缓存的 Explainer」一起打出来，一次定论到底卡在哪：
                        //   · PartyType / PartyStringId ⇒ 我们读的到底是不是那支队的 PartyBase；
                        //   · Explainer ⇒ 原生**绕过缓存**的那条路（`PartyBase.cs:372`）返回多少；
                        //     它 56 而 PartySizeLimit 25 ⇒ 纯缓存；它也是 25 ⇒ model 在那个时刻返回 25（时机问题）。
                        string explainerText = "?";
                        try
                        {
#if VERSION_1_5
                            explainerText = Campaign.Current.Models.PartySizeLimitModel
                                .GetPartyMemberSizeLimit(mp.Party, mp.Party.IsMobile && mp.Party.MobileParty.IsCurrentlyAtSea, true).ResultNumber.ToString("F0");
#else
                            explainerText = Campaign.Current.Models.PartySizeLimitModel
                                .GetPartyMemberSizeLimit(mp.Party, true).ResultNumber.ToString("F0");
#endif
                        }
                        catch { }
                        extra += string.Format(" ｜PartyType={0} Party.MobileParty非空={1} Explainer={2}",
                            mp.Party.GetType().Name,
                            mp.Party.MobileParty != null,
                            explainerText);
                        // 【对象身份核对·最后一击】写缓存用的是 `leader.PartyBelongedTo`，读的是诊断的 `mp`。
                        // 若两者不是同一支（或同一 PartyBase），那「字段 56 / 属性 25」的自相矛盾就解释得通了。
                        MobileParty pb = leader != null ? leader.PartyBelongedTo : null;
                        extra += string.Format(
                            " ｜身份:PartyBelongedTo==mp:{0} mp.StringId={1} pb.StringId={2} hash(mp.Party)={3} hash(pb.Party)={4}",
                            (pb == mp),
                            mp.StringId ?? "?",
                            pb != null ? (pb.StringId ?? "?") : "null",
                            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mp.Party),
                            pb != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pb.Party) : -1);
                    }
                    catch { }
                }
                catch { extra = "?"; }

                MeritDebug.Log("募兵诊断", string.Format(
                    "[募兵诊断] {0} | 阶段={1} | {2} | 模式={3} | 兵员{4}/{5} | 默认行为={6} | 目标村={7} | {8} | {9} | {10}",
                    leader.Name != null ? leader.Name.ToString() : mp.StringId,
                    stage, where, GetMode(leader),
                    mp.Party.NumberOfAllMembers, mp.Party.PartySizeLimit,
                    mp.DefaultBehavior,
                    mp.TargetSettlement != null
                        ? (mp.TargetSettlement.Name != null ? mp.TargetSettlement.Name.ToString() : "?")
                        : "无",
                    posText, extra, detail));
            }
            catch { }
        }

        /// <summary>
        /// 「本次没接管募兵」的**节流日志出口**（每队每 5 秒真实时间最多一行）。
        /// ⚠️ 存在的理由：`TryAutoRecruit` 跑在每帧路径上，原先十几个 `return false` 全是静默的 ——
        ///     查「侍从在村里却不招募」时日志里一条线索都没有，只能靠反推代码，代价太大。
        /// </summary>
        private static bool NoTakeover(MobileParty mp, string reason)
        {
            try
            {
                if (mp != null && MeritDebug.MasterEnabled && DiagThrottle(_loggedRecruitSkip, mp, 5000))
                {
                    Hero lh = mp.LeaderHero;
                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 未接管招募：{1}",
                        lh != null && lh.Name != null ? lh.Name.ToString() : mp.StringId, reason));
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 【募兵·强制行动】停滞时由 `SquireRecruitPartyService` 调用：
        /// 把当前村记入「本轮已访问」⇒ 下一次 `PickNextRecruitSettlement` 换下一个村
        /// （**不再用「无兵员冷却」**：虚空补兵与村子无关）；
        /// 并清掉本队的「移动目标节流」，让新目标**立刻**生效（否则 10 秒内会被节流挡住）。
        ///
        /// ⚠️ **不需要我们手动把它赶出村**：换村后 `MoveToRecruitSettlement` 内部自己会先 `EnsureLeaveSettlementForMove`，所以在
        ///    「目标 ≠ 当前所在村」时会自己先 `EnsureLeaveSettlementForMove` 再下 `GoToSettlement`
        ///    —— 手动再赶一次反而可能与它抢指令。
        /// </summary>
        public static bool ForceRecruitSwitchVillage(MobileParty mp, Settlement current, out string reason)
        {
            reason = null;
            try
            {
                if (current == null || string.IsNullOrEmpty(current.StringId))
                {
                    reason = "没有可标记的定居点（队伍在野外且无目标）";
                    return false;
                }

                // 【指令招募】不再用「无兵员冷却」强制换村：虚空补兵不读村池，
                //   停滞不等于这个村没兵。改为「记为本轮已访问」——轮转选址自然去下一个。
                MarkRecruitRoundVisited(mp, current);

                if (mp != null && !string.IsNullOrEmpty(mp.StringId))
                {
                    _recruitMoveTarget.Remove(mp.StringId);   // 清节流：下次立刻下新目标
                    _recruitMoveTick.Remove(mp.StringId);
                }
                _recruitMoveGoal = null;

                reason = string.Format("已把「{0}」记为本轮已访问，换下一个村",
                    current.Name != null ? current.Name.ToString() : current.StringId);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ForceRecruitSwitchVillage异常", ex);
                reason = "异常：" + ex.Message;
                return false;
            }
        }

        /// <summary>标记定居点为近期无兵员（冷却NoRecruitCooldownHours小时）</summary>
        private static void MarkNoRecruitCooldown(Settlement s)
        {
            if (s == null || string.IsNullOrEmpty(s.StringId)) return;
            int expireDay = (int)CampaignTime.Now.ToDays;
            // 简化：按天计数，冷却1天内不再选
            _noRecruitCooldown[s.StringId] = expireDay + 1;
        }

        /// <summary>检查定居点是否在无兵员冷却中</summary>
        private static bool IsInNoRecruitCooldown(Settlement s)
        {
            if (s == null || string.IsNullOrEmpty(s.StringId)) return false;
            if (!_noRecruitCooldown.TryGetValue(s.StringId, out int expireDay)) return false;
            int nowDay = (int)CampaignTime.Now.ToDays;
            if (nowDay >= expireDay) { _noRecruitCooldown.Remove(s.StringId); return false; }
            return true;
        }

        /// <summary>一个目标兵种树的「产地范围」：属于哪个文化、是不是贵族线</summary>
        private sealed class TargetScope
        {
            public CultureObject Culture;
            public bool NobleLine;
        }

        /// <summary>
        /// 把偏好树列表解析成「产地范围」。
        /// <para>**零硬编码**：树 id 就是该树的**顶级兵 StringId**（`GetTreeIds` 的约定），
        /// 直接反查这个兵种就能拿到它的 `Culture`；贵族线判定 = 该树与 `Culture.EliteBasicTroop` **同树**
        /// （与招募时用的同树判据完全一致）。诺德、阿塞莱这些后续加的文化自动适用，不需要任何配置表。</para>
        /// <para>返回空列表 = 推不出文化 ⇒ 调用方不过滤，退回原来的全量行为（绝不因为解析失败就不招兵）。</para>
        /// </summary>
        private static List<TargetScope> BuildTargetScopes(List<KeyValuePair<string, int>> prefs)
        {
            var list = new List<TargetScope>();
            if (prefs == null || prefs.Count == 0) return list;
            try
            {
                for (int i = 0; i < prefs.Count; i++)
                {
                    string id = prefs[i].Key;
                    if (string.IsNullOrEmpty(id)) continue;

                    CharacterObject top = null;
                    try
                    {
                        var om = TaleWorlds.ObjectSystem.MBObjectManager.Instance;
                        if (om != null) top = om.GetObject<CharacterObject>(id);
                    }
                    catch { }
                    if (top == null || top.Culture == null) continue;

                    bool noble = false;
                    try
                    {
                        CharacterObject elite = top.Culture.EliteBasicTroop;
                        if (elite != null) noble = IsSameTreeOf(elite.StringId, id);
                    }
                    catch { }

                    bool dup = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (list[k] != null && list[k].Culture == top.Culture && list[k].NobleLine == noble)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (!dup) list.Add(new TargetScope { Culture = top.Culture, NobleLine = noble });
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.BuildTargetScopes异常", ex);
            }
            return list;
        }

        /// <summary>两个兵种是否同一棵树（叶子集合有交集）—— 与招募时的同树判据保持一致</summary>
        private static bool IsSameTreeOf(string troopIdA, string troopIdB)
        {
            if (string.IsNullOrEmpty(troopIdA) || string.IsNullOrEmpty(troopIdB)) return false;
            string[] a, b;
            try { a = MeritDataManager.GetTreeIds(troopIdA); } catch { a = null; }
            try { b = MeritDataManager.GetTreeIds(troopIdB); } catch { b = null; }
            if (a == null || b == null || a.Length == 0 || b.Length == 0) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (string.IsNullOrEmpty(a[i])) continue;
                for (int k = 0; k < b.Length; k++)
                    if (a[i] == b[k]) return true;
            }
            return false;
        }

        /// <summary>
        /// 这个定居点**机制上**产不产目标兵。
        /// 范围列表为空（推不出文化）⇒ 一律返回 true，不过滤。
        /// </summary>
        private static bool IsInTargetScope(Settlement s, List<TargetScope> scopes)
        {
            if (scopes == null || scopes.Count == 0) return true;
            if (s == null) return false;

            CultureObject sc;
            try { sc = s.Culture; } catch { sc = null; }

            for (int i = 0; i < scopes.Count; i++)
            {
                TargetScope t = scopes[i];
                if (t == null || t.Culture == null) continue;

                // ── ① 荣军院优先：玩家自己的村子，兵源文化由**驻留头人的文化**决定 ──
                //    `MeritVolunteerModel.GetBasicVolunteer`（模块 E-2）对**三级**荣军院的**贵族头人**
                //    直接返回 `头人文化.EliteBasicTroop` —— 与「定居点文化」「是否城堡附属村庄」**都无关**。
                //    ⇒ 绝不能拿原生那条「文化 + 城堡附属」的规则把它筛掉：
                //      一位巴旦尼亚文化的侍从驻留成贵族头人，这座荣军院就产巴旦尼亚贵族兵，
                //      哪怕它坐落在帝国境内、附属的是城镇。这是玩家最可靠的贵族兵源，漏掉它等于白改。
                if (HallCanProduceCulture(s, t.Culture, t.NobleLine)) return true;

                // ── ② 原生规则：按定居点文化，贵族线只在该文化的附属城堡村庄（`GetBasicVolunteer`）──
                if (sc == null) continue;
                if (sc != t.Culture) continue;
                if (!t.NobleLine) return true;   // 平民线：该文化的村庄/城镇都可能产
                if (s.IsVillage && s.Village != null && s.Village.Bound != null && s.Village.Bound.IsCastle)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 这座荣军院机制上产不产**目标文化**的兵（按驻留头人自己的文化算，与定居点文化无关）。
        /// <para>**贵族线**要求该村有**贵族头人**且荣军院**三级** —— 那是
        /// `MeritVolunteerModel.GetBasicVolunteer`（模块 E-2）的生效条件；
        /// **平民线**只要求有驻留头人（原生 `Culture.BasicTroop` 走的本来就是头人自己的文化）。</para>
        /// </summary>
        private static bool HallCanProduceCulture(Settlement s, CultureObject culture, bool nobleLine)
        {
            try
            {
                if (s == null || culture == null || s.Notables == null) return false;
                if (!MeritHallManager.IsMeritHall(s)) return false;

                if (nobleLine)
                {
                    MeritHallRecord rec = MeritHallManager.FindHall(s);
                    if (rec == null || rec.Level < 3) return false;   // 模块 E-2 只在三级生效
                }

                for (int i = 0; i < s.Notables.Count; i++)
                {
                    Hero h = s.Notables[i];
                    if (h == null || h.Culture != culture) continue;
                    if (!MeritHallStationService.IsHallHeadman(h)) continue;   // 只认我们驻留的头人
                    if (!nobleLine) return true;
                    SquireInfo info = SquireManager.GetSquireByHero(h);
                    if (info != null && info.IsNobleHeadman) return true;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePartyBrain.HallCanProduceCulture异常", ex);
            }
            return false;
        }

        /// <summary>
        /// 【给专属募兵队派队前的预校验用】这个定居点机制上会不会产这棵树的兵。
        /// ⚠️ 预校验必须与真正招募用**同一套范围**，否则又会出现「校验通过、实际找不到」的 96 小时空跑。
        /// </summary>
        public static bool IsSettlementPossibleSourceForTree(Settlement s, string treeId)
        {
            if (s == null || string.IsNullOrEmpty(treeId)) return false;
            var one = new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>(treeId, 1)
            };
            return IsInTargetScope(s, BuildTargetScopes(one));
        }

        /// <summary>检查定居点是否有可招募兵员（有权限+至少一个非null VolunteerType）</summary>
        private static bool HasRecruitableVolunteers(Settlement s, Hero leader)
        {
            return HasRecruitableVolunteers(s, leader, null);
        }

        /// <summary>
        /// 检查定居点是否有可招募兵员。**给了偏好表时，只有「与偏好同树」的兵员才算数** ——
        /// 否则侍从会一路跑去「有兵员但一个都不是玩家要的」村子空跑，既不招兵也白跑路。
        /// 同时顺带记一行「有兵员但没有偏好兵种」，把「为什么一直不招」的现场证据留在日志里
        /// （只在此处打，且该定居点随即进入 1 天空跑冷却，不会刷屏）。
        /// </summary>
        private static bool HasRecruitableVolunteers(Settlement s, Hero leader, List<KeyValuePair<string, int>> prefs)
        {
            if (s == null || s.Notables == null || leader == null) return false;

            // ── 按游戏小时缓存 ──
            // ⚠️ 为什么必须缓存：`FindNearestRecruitableSettlement` 是**每帧**跑的（由 `DirectIndependentParty` 驱动），
            //    而它会遍历 `Settlement.All`（500+ 个）并逐个查权贵池。不缓存的话每帧要读几万次
            //    `VolunteerTypes`，还会刷出上千行「不前往」日志 ——
            //     实测：5 分钟日志 4MB、明显拖帧。
            string ck = VolunteerCheckCacheKey(s, leader, prefs);
            long nowHour = 0;
            try
            {
                nowHour = (long)CampaignTime.Now.ToHours;
                long at;
                if (_volunteerCheckHour.TryGetValue(ck, out at) && at == nowHour)
                {
                    bool hit;
                    return _volunteerCheckCache.TryGetValue(ck, out hit) && hit;
                }
            }
            catch { }

            bool result = HasRecruitableVolunteersCore(s, leader, prefs);
            try
            {
                if (_volunteerCheckCache.Count > 4096) { _volunteerCheckCache.Clear(); _volunteerCheckHour.Clear(); }
                _volunteerCheckCache[ck] = result;
                _volunteerCheckHour[ck] = nowHour;
            }
            catch { }
            return result;
        }

        /// <summary>缓存键：定居点 + 侍从 + 偏好表签名（只有完全相同的偏好表才能复用同一份结果）</summary>
        private static string VolunteerCheckCacheKey(Settlement s, Hero leader, List<KeyValuePair<string, int>> prefs)
        {
            string sign = "-";
            if (prefs != null && prefs.Count > 0)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < prefs.Count; i++)
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(prefs[i].Key).Append(':').Append(prefs[i].Value);
                }
                sign = sb.ToString();
            }
            return (s.StringId ?? "?") + "|" + (leader.StringId ?? "?") + "|" + sign;
        }

        /// <summary>「这个定居点此刻有没有（该偏好树的）可招兵员」的真身。逐帧调用请走上面的缓存版。</summary>
        private static bool HasRecruitableVolunteersCore(Settlement s, Hero leader, List<KeyValuePair<string, int>> prefs)
        {
            if (s == null || s.Notables == null || leader == null) return false;
            try
            {
                bool byPref = false;
                bool anyVolunteer = false;
                Dictionary<string, PrefPick> prefIndex = null;
                if (prefs != null && prefs.Count > 0) byPref = TryBuildPrefTreeIndex(prefs, out prefIndex);

                foreach (Hero notable in s.Notables)
                {
                    if (notable == null || !notable.IsAlive) continue;
                    if (notable.VolunteerTypes == null) continue;
                    // 【无视关系】原生 `MaximumIndexHeroCanRecruitFromHero` 按「招募者与该权贵的关系」限制可招档位
                    //（关系差 ⇒ 只能招最低档，甚至一个都招不了）。侍从不是玩家、跟权贵没有关系积累，
                    // 实测「无兵员」频发、招到的也大多是低级兵，而贵族线（如费奥纳冠军）恰恰卡在高档位志愿兵上。
                    // 维护者  要求：侍从执行招募时**忽略这层限制**，直接放开到全部档位。
                    // ⚠️ 这里（预筛）与 `RecruitFromSettlement` 里那处**必须同时放开**，
                    //    否则预筛会判「村里没有目标兵源」而直接跳过，队伍连去都不去。
                    int maxIndex = notable.VolunteerTypes.Length;
                    for (int i = 0; i < maxIndex && i < notable.VolunteerTypes.Length; i++)
                    {
                        CharacterObject troop = notable.VolunteerTypes[i];
                        if (troop == null) continue;
                        if (!byPref) return true;
                        anyVolunteer = true;
                        string pickKey;
                        if (TryResolvePrefTree(troop, prefIndex, out pickKey)) return true;
                    }
                }

                if (byPref && anyVolunteer)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 不前往：有兵员但无偏好兵种（偏好 {1} 种）",
                        s.Name?.ToString() ?? "?", prefs.Count));
                }
            }
            catch { }
            return false;
        }

        /// <summary>从定居点的 notable 处招募，返回实际招募人数</summary>
        private static int RecruitFromSettlement(MobileParty mp, SquireInfo info, Settlement settlement, int maxCount)
        {
            return RecruitFromSettlement(mp, info, settlement, maxCount, null, null);
        }

        /// <summary>
        /// 从定居点的 notable 处招募，返回实际招募人数。
        /// **prefs 为空表（玩家没设置过兵种与比例）时走的是原逻辑** —— 遍历所有权贵、见一个招一个，
        /// 与加这个参数之前逐行一致（回归保护，见本方法内的分支）。
        /// prefs 非空时只招「与偏好同树」的兵，并按「已持有该树数量 / 权重」比值最小的优先维持比例。
        /// <para>**`buyer` = 出钱的人 + 判定「可招募档位」的买方**（默认 null = 本队队长 `mp.LeaderHero`，
        /// 行为与加这个参数之前逐行一致）。专属募兵队那条路传 `Hero.MainHero`：队伍本身无队长，
        /// 而「替玩家招兵」在语义上也该花玩家的钱、用玩家的关系档位。</para>
        /// </summary>
        // 【 已移除：编制自检清退】此处原为 `PurgeNonStandardTroops(mp, info)` —— 每小时把**不在
        //   「募兵任务目标树 ∪ 玩家偏好面板兵种树」**里的兵从名册清退、档案记「非编制兵员清退」。
        //   维护者拍板：**募兵偏好权重只管招什么人，不再丢弃任何士兵** ⇒ 整块归档 ⇒ `..\_废弃功能\08_编制自检清退_已停用.cs`。
        //   ⚠️ 别再抄回来：想恢复先读那份归档的「若要重做，应走这条路」与「后果」两节。
        /// <summary>
        /// 【编制比例裁剪】按玩家设的兵种比例，把**超编的兵种树**从**最低阶**开始裁掉。
        ///
        /// 维护者定案（三条都定死）：
        ///   · 比例**只做编制**，不做招募筛选（招募一律招所有兵种）；
        ///   · 裁掉的兵 **真消失（遣散）** —— 所以要销账留档，⛔ 不静默丢；
        ///   · 触发条件 = 维护者原话「**在有这样的兵员的情况下**」⇒ 只有**本次在这个据点招到了兵**
        ///     （证明这里有兵源）才裁；而且**上限 = 本次招到的数量** ⇒ 净人数不增不减，
        ///     只做"低级换高级"，绝不净减少队伍。
        ///
        /// 算法：对每棵设了权重的树，`目标 = round(总人数 × 该树权重 / 总权重)`；
        ///   实际人数超目标 ⇒ 从**Tier 最低**的一个个裁，直到达标或预算用完。
        /// </summary>
        private static int TrimToRatio(MobileParty mp, SquireInfo info, List<KeyValuePair<string, int>> prefs, int budget)
        {
            if (mp == null || info == null || prefs == null || prefs.Count == 0 || budget <= 0) return 0;
            try
            {
                Dictionary<string, PrefPick> prefIndex;
                if (!TryBuildPrefTreeIndex(prefs, out prefIndex) || prefIndex.Count == 0) return 0;

                int totalWeight = 0;
                foreach (KeyValuePair<string, PrefPick> kv in prefIndex) totalWeight += Math.Max(1, kv.Value.Weight);
                if (totalWeight <= 0) return 0;

                TroopRoster roster = mp.MemberRoster;
                if (roster == null || roster.Count <= 0) return 0;
                int totalMen = roster.TotalManCount;
                if (totalMen <= 0) return 0;

                // ① 按树汇总：人数 + 每人 Tier（只统计"设了权重"的树）
                Dictionary<string, int> heldByTree = CountRosterByPrefTrees(mp, prefIndex, out _);

                int trimmed = 0;
                for (int guard = 0; guard < 256 && trimmed < budget; guard++)
                {
                    // ② 找一棵"超编最多"的树（每轮重算：裁一个就可能不再超编）
                    string worstTree = null;
                    int worstOver = 0;
                    foreach (KeyValuePair<string, PrefPick> kv in prefIndex)
                    {
                        int held;
                        if (!heldByTree.TryGetValue(kv.Key, out held)) continue;
                        int targetCount = (int)Math.Round((double)totalMen * Math.Max(1, kv.Value.Weight) / totalWeight);
                        int over = held - targetCount;
                        if (over > worstOver) { worstOver = over; worstTree = kv.Key; }
                    }
                    if (worstTree == null || worstOver <= 0) break;

                    // ③ 在这棵树里找**Tier 最低**的兵种，裁 1 个
                    CharacterObject victim = null;
                    int victimCount = 0;
                    for (int i = 0; i < roster.Count; i++)
                    {
                        TroopRosterElement el = roster.GetElementCopyAtIndex(i);
                        if (el.Character == null || el.Number <= 0) continue;
                        string key;
                        if (!TryResolvePrefTree(el.Character, prefIndex, out key)) continue;
                        if (key != worstTree) continue;
                        if (victim == null || el.Character.Tier < victim.Tier)
                        {
                            victim = el.Character;
                            victimCount = el.Number;
                        }
                    }
                    if (victim == null) break;

                    // ④ 销账留档 + 从队里移除（⚠️ 走档案服务，别直接 roster 扣，否则履历里是"凭空消失"）
                    try
                    {
                        MeritDataManager.RemoveTroopsFromBatches(
                            victim.StringId, 1, null, includeVeterans: true,
                            currentDay: MeritDataManager.GetCurrentDay(), dismissReason: "按编制比例遣散");
                    }
                    catch (Exception dex) { MeritModSubModule.LogError("编制裁剪销账异常", dex); }

                    roster.AddToCounts(victim, -1);
                    heldByTree[worstTree] = Math.Max(0, heldByTree[worstTree] - 1);
                    totalMen = Math.Max(0, totalMen - 1);
                    trimmed++;

                    MeritDebug.Log("募兵", string.Format(
                        "[编制裁剪] {0}：裁 {1}（Tier{2}，该树原 {3} 人）⇒ 本轮已裁 {4}/{5}",
                        mp.LeaderHero != null ? mp.LeaderHero.Name?.ToString() ?? mp.StringId : mp.StringId,
                        victim.Name != null ? victim.Name.ToString() : victim.StringId,
                        victim.Tier, victimCount, trimmed, budget));
                }
                return trimmed;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TrimToRatio异常", ex);
                return 0;
            }
        }
        private static int RecruitFromSettlement(MobileParty mp, SquireInfo info, Settlement settlement, int maxCount,
            List<KeyValuePair<string, int>> prefs, Hero buyer = null)
        {
            if (settlement?.Notables == null || maxCount <= 0) return 0;
            Hero leader = buyer ?? (mp != null ? mp.LeaderHero : null);
            if (leader == null) return 0;

            // 【维护者定案】**每村最多 10 个**（模拟找兵的单村上限；两处调用方都从这里走）
            if (maxCount > RecruitPerSettlementCap) maxCount = RecruitPerSettlementCap;

            // ⚠️ 维护者定案：**兵种比例只做「编制」、不做「招募筛选」**。
            //   以前 `prefs` 一设就"只招与偏好同树的兵"；实测只设 1 种兵（日志：`1 种/帝国精英具装骑兵 权重5`）
            //   时几乎招不到 —— 因为绝大多数村根本不产那种兵，白跑一趟还进冷却。
            //   ⇒ **调用方现在一律传 `prefs = null`**（`TryAutoRecruit` 的三处调用），
            //      `byPref` 因此恒为 false，下面那段"按树筛"的分支成了死路径（保留着，别再加调用）。
            //   ⛔ 别指望只改本行 `= false` 就能关掉 —— 下面 `if (prefs != null ...) byPref = ...` 会把它改回去（踩过一次）。
            bool byPref = false;
            Dictionary<string, PrefPick> prefIndex = null;
            Dictionary<string, int> heldByTree = null;
            List<string> keyTrees = null;
            Dictionary<string, int> pickedByTree = null;
            List<PickedTroop> picked = null;
            if (prefs != null && prefs.Count > 0)
            {
                byPref = TryBuildPrefTreeIndex(prefs, out prefIndex);
                if (byPref)
                {
                    heldByTree = CountRosterByPrefTrees(mp, prefIndex, out keyTrees);
                    pickedByTree = new Dictionary<string, int>(StringComparer.Ordinal);
                    picked = new List<PickedTroop>();
                }
            }

            // 【选定兵种】玩家下过募兵指令 ⇒ 一律塞他下单时选的那个兵；自动募兵（没任务）才用村里的兵。
            //   ⚠️ 这一步也保证报价与实物一致（报价用的就是同一个 id）。
            CharacterObject jobTroop = null;
            try
            {
                string jobTroopId = SquireRecruitPartyService.GetJobTroopId(leader.StringId);
                if (!string.IsNullOrEmpty(jobTroopId)) jobTroop = SquireRecruitPartyService.FindTroopById(jobTroopId);
            }
            catch { }

            int recruited = 0;
            try
            {
                foreach (Hero notable in settlement.Notables)
                {
                    if (notable == null || !notable.IsAlive) continue;
                    if (notable.VolunteerTypes == null) continue;

                    // 【无视关系】同上：招募也一并放开到全部档位（两处必须同时放开，理由见 `HasRecruitableVolunteersCore`）
                    int maxIndex = notable.VolunteerTypes.Length;
                    for (int i = 0; i < maxIndex && i < notable.VolunteerTypes.Length; i++)
                    {
                        if (recruited >= maxCount) break;
                        CharacterObject troop = jobTroop ?? notable.VolunteerTypes[i];
                        if (troop == null) continue;
                        if (mp.Party.NumberOfAllMembers >= mp.Party.PartySizeLimit) break;
                        if (byPref)
                        {
                            // 只招「与偏好同树」的兵；池中无偏好兵种 → 本次完全不招（不退回原逻辑）
                            string pickKey;
                            if (!TryResolvePrefTree(troop, prefIndex, out pickKey)) continue;
                            int cost0 = Campaign.Current.Models.PartyWageModel.GetTroopRecruitmentCost(troop, leader).RoundedResultNumber;
                            if (leader.Gold < cost0) continue;
                            picked.Add(new PickedTroop { Troop = troop, TreeKey = pickKey, Cost = cost0 });
                            int n0;
                            pickedByTree.TryGetValue(pickKey, out n0);
                            pickedByTree[pickKey] = n0 + 1;
                            recruited++;
                            continue;
                        }

                        // ── 【维护者定案：模拟找兵，不真招募】 ──
                        //   · 不动村权贵的志愿兵池（`VolunteerTypes` 一行不改）—— 兵是"我们塞的"；
                        //   · 直接进侍从自己的队，并走档案唯一写入口建档（否则新兵没有履历 = 凭空出现）；
                        //   · **付钱分两种**：玩家下过募兵任务 ⇒ 下单时已一次付清，这里不扣；
                        //     自动募兵（没任务）⇒ 当场按数量从**侍从金库**扣，钱不够就一个都不塞并通知玩家。
                        bool jobPaid = false;
                        try { jobPaid = SquireRecruitPartyService.HasActiveJob(leader); } catch { }
                        if (!jobPaid)
                        {
                            int unit = 0;
                            try
                            {
                                // buyerHero 传 null：口径与下单报价一致（不看 perk）
                                unit = Campaign.Current.Models.PartyWageModel
                                    .GetTroopRecruitmentCost(troop, null).RoundedResultNumber;
                            }
                            catch { }
                            if (unit > 0 && leader.Gold < unit)
                            {
                                // 没钱就不塞（维护者定案：不做半批次），并且要让玩家在游戏里看见是哪支部队
                                string who = leader.Name != null ? leader.Name.ToString() : leader.StringId;
                                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                                    "{0} 的募兵队没钱了（每人 {1} 第纳尔，现有 {2}），这次没有招到人。",
                                    who, unit, leader.Gold)));
                                MeritDebug.Log("募兵", string.Format(
                                    "[募兵] 自动募兵缺钱：{0} 现有 {1} < 单价 {2}（{3}）",
                                    who, leader.Gold, unit, settlement.Name != null ? settlement.Name.ToString() : settlement.StringId));
                                break;
                            }
                            if (unit > 0)
                            {
                                try { GiveGoldAction.ApplyBetweenCharacters(leader, null, unit, true); }
                                catch (Exception gex) { MeritModSubModule.LogError("募兵：自动募兵扣款异常", gex); }
                            }
                        }
                        mp.AddElementToMemberRoster(troop, 1);
                        try
                        {
                            MeritDataManager.AddTroops(troop.StringId, 1, settlement.StringId,
                                string.Format("募兵（{0}）", settlement.Name != null ? settlement.Name.ToString() : settlement.StringId),
                                MeritDataManager.GetCurrentDay());
                        }
                        catch (Exception aex) { MeritModSubModule.LogError("募兵：模拟塞兵建档异常", aex); }
                        recruited++;
                    }
                }

                if (byPref && picked.Count > 0)
                {
                    // 先定完要招哪些、各招几个，再统一执行 —— 顺序按「已持有/权重」比值升序，
                    // 比值小（= 相对更缺）的树先招，从而在招兵过程中自然维持玩家设的比例。
                    picked.Sort(delegate (PickedTroop a, PickedTroop b)
                    {
                        float ra = RatioFor(pickedByTree, heldByTree, a.TreeKey, prefIndex);
                        float rb = RatioFor(pickedByTree, heldByTree, b.TreeKey, prefIndex);
                        if (ra < rb) return -1;
                        if (ra > rb) return 1;
                        int ia = IndexOfKeyTree(keyTrees, a.TreeKey);
                        int ib = IndexOfKeyTree(keyTrees, b.TreeKey);
                        return ia.CompareTo(ib);   // 同比值时按偏好表顺序，保证稳定（不抖动）
                    });

                    for (int k = 0; k < picked.Count; k++)
                    {
                        PickedTroop pt = picked[k];
                        CharacterObject troop = pt.Troop;
                        // 定位 + 清位 + 返回该权贵，一个函数做完：`OnTroopRecruited` 的 notable 参数必须是
                        // 「真正被取走这个兵的那个权贵」，分两步做会在清位后查不到人（就变 null 了）。
                        Hero owner = TakeVolunteerFromSettlement(settlement, troop);
                        if (owner == null) continue;                 // 池子已变 → 跳过这人
                        if (leader.Gold < pt.Cost) continue;
                        GiveGoldAction.ApplyBetweenCharacters(leader, null, pt.Cost, true);
                        mp.AddElementToMemberRoster(troop, 1);
                        CampaignEventDispatcher.Instance.OnTroopRecruited(leader, settlement, owner, troop, 1);
                    }

                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 在{1}按偏好招募：{2}",
                        leader.Name?.ToString() ?? "?", settlement.Name?.ToString() ?? "?",
                        DescribePicked(picked, pickedByTree, heldByTree, prefIndex)));
                }
                else if (byPref && recruited <= 0)
                {
                    // 只在这里打一行：真的进了定居点枚举权贵却没招到（=「因偏好而放弃招募」）。
                    // 该定居点随即被调用方加入 1 天空跑冷却，所以不会重复刷。
                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 在{1}放弃招募：池中无偏好兵种（偏好 {2} 种）",
                        leader.Name?.ToString() ?? "?", settlement.Name?.ToString() ?? "?", prefs.Count));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("RecruitFromSettlement异常", ex);
            }
            return recruited;
        }

        #region 自动募兵 · 偏好兵种与比例（阶段 2）

        /// <summary>本次要招的一个兵：哪个兵 + 按哪棵树计比例 + 单价</summary>
        private sealed class PickedTroop
        {
            public CharacterObject Troop;
            public string TreeKey;
            public int Cost;
        }

        /// <summary>一条偏好折算出来的「树」：用该兵种 Upgrades 的**第一个叶子**（含自己）当稳定键</summary>
        private sealed class PrefPick
        {
            public string TreeKey;
            public int Weight = 1;
        }

        /// <summary>
        /// 把玩家的偏好表折算成「树键 → 权重」。
        /// <para>**这不是多余的**：玩家的偏好键可以是兵种树上的**任意一层**，而项目的
        /// `MeritDataManager.GetTreeIds(troopId)` 是**沿 UpgradeTargets 向下递归到叶子**、
        /// 用**顶级兵 StringId** 标识树，叶子兵种（顶级兵）得到的树 id 就是它自己的 id。
        /// 所以「同树」判定 = 两者的树 id 集合**有交集**，不能拿候选的树 id 去和偏好键**字面比相等**
        /// （玩家选了中间层兵种时那样比必然全不匹配）。</para>
        /// <para>键取「第一个叶子」而不是整个集合：集合可能多于一棵（分叉兵种同时属于多棵树），
        /// 需要一个**稳定**的键来记账，而 `GetTreeIds` 返回的数组顺序在同进程内是稳定的。</para>
        /// <para>权重走 `SquireRecruitPrefStore.ClampWeight`（恒 ≥ 1），所以后面做除法不会除零。</para>
        /// </summary>
        private static bool TryBuildPrefTreeIndex(List<KeyValuePair<string, int>> prefs, out Dictionary<string, PrefPick> index)
        {
            index = new Dictionary<string, PrefPick>(StringComparer.Ordinal);
            if (prefs == null) return false;
            for (int i = 0; i < prefs.Count; i++)
            {
                string id = prefs[i].Key;
                if (string.IsNullOrEmpty(id)) continue;
                string key = FirstTreeLeafOf(id);
                if (string.IsNullOrEmpty(key) || index.ContainsKey(key)) continue;
                index[key] = new PrefPick { TreeKey = key, Weight = SquireRecruitPrefStore.ClampWeight(prefs[i].Value) };
            }
            return index.Count > 0;
        }

        /// <summary>兵种 StringId → 它所属树的第一个叶子 id；查不到该兵种时退回它自己的 id（不编造）</summary>
        private static string FirstTreeLeafOf(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try
            {
                string[] ids = MeritDataManager.GetTreeIds(troopId);
                if (ids != null && ids.Length > 0 && !string.IsNullOrEmpty(ids[0])) return ids[0];
            }
            catch { }
            return troopId;
        }

        /// <summary>
        /// 候选兵种是不是玩家要的（**同树即算**），是则给出它的记账树键。
        /// 判据写在 `GetTreeIds` 的语义上：候选的任一叶子出现在偏好叶子集合里 ⇒ 同树。
        /// 志愿者池里的兵基本就是叶子（池子只往上升到 4 阶，`DefaultVolunteerModel.MaxVolunteerTier`），
        /// 此时它第一个叶子就是它自己，等价于「候选的树 id ∈ 玩家设的树的集合」。
        /// </summary>
        private static bool TryResolvePrefTree(CharacterObject troop, Dictionary<string, PrefPick> index, out string treeKey)
        {
            treeKey = null;
            if (troop == null || index == null || index.Count == 0) return false;
            string[] leaves;
            try { leaves = MeritDataManager.GetTreeIds(troop.StringId); }
            catch { leaves = null; }
            if (leaves == null || leaves.Length == 0) return false;
            for (int i = 0; i < leaves.Length; i++)
            {
                if (string.IsNullOrEmpty(leaves[i])) continue;
                if (index.ContainsKey(leaves[i])) { treeKey = leaves[i]; return true; }
            }
            return false;
        }

        /// <summary>
        /// 数本部队当前名册里各「偏好树」已有多少人（含其他来源的兵，只要同树就算）。
        /// 这就是比例公式的「已持有」，也是日志里「该树已招 N」的来源。
        /// </summary>
        private static Dictionary<string, int> CountRosterByPrefTrees(MobileParty mp, Dictionary<string, PrefPick> index,
            out List<string> keyTrees)
        {
            var held = new Dictionary<string, int>(StringComparer.Ordinal);
            keyTrees = new List<string>();
            foreach (string k in index.Keys)
            {
                held[k] = 0;
                keyTrees.Add(k);
            }
            try
            {
                TroopRoster roster = mp != null && mp.Party != null ? mp.Party.MemberRoster : null;
                if (roster == null) return held;
                for (int i = 0; i < roster.Count; i++)
                {
                    TroopRosterElement e = roster.GetElementCopyAtIndex(i);
                    if (e.Character == null || e.Number <= 0) continue;
                    string key;
                    if (TryResolvePrefTree(e.Character, index, out key))
                    {
                        int n;
                        held.TryGetValue(key, out n);
                        held[key] = n + e.Number;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("CountRosterByPrefTrees异常", ex);
            }
            return held;
        }

        /// <summary>比例值 = （已持有 + 本次已挑中）/ 权重 —— 越小越缺、越该优先招</summary>
        private static float RatioFor(Dictionary<string, int> pickedByTree, Dictionary<string, int> heldByTree,
            string treeKey, Dictionary<string, PrefPick> index)
        {
            int held = 0, added = 0;
            if (heldByTree != null) heldByTree.TryGetValue(treeKey, out held);
            if (pickedByTree != null) pickedByTree.TryGetValue(treeKey, out added);
            PrefPick p;
            int w = (index != null && index.TryGetValue(treeKey, out p) && p.Weight > 0) ? p.Weight : 1;
            return (held + added) / (float)w;
        }

        /// <summary>偏好表里的顺序（同比值时的稳定排序依据）；找不到给 int.MaxValue</summary>
        private static int IndexOfKeyTree(List<string> keyTrees, string treeKey)
        {
            if (keyTrees == null) return int.MaxValue;
            int i = keyTrees.IndexOf(treeKey);
            return i < 0 ? int.MaxValue : i;
        }

        /// <summary>
        /// 在定居点权贵池里找**还留着的**指定兵种：同一次遍历里定位 + 清空池位，返回该权贵。
        /// 找不到（池子已变）返回 null，调用方跳过 —— 不依赖事先记下的下标，天然不会错位。
        /// </summary>
        private static Hero TakeVolunteerFromSettlement(Settlement s, CharacterObject troop)
        {
            if (s == null || s.Notables == null || troop == null) return null;
            foreach (Hero notable in s.Notables)
            {
                if (notable == null || notable.VolunteerTypes == null) continue;
                for (int i = 0; i < notable.VolunteerTypes.Length; i++)
                {
                    if (notable.VolunteerTypes[i] != troop) continue;
                    notable.VolunteerTypes[i] = null;
                    return notable;
                }
            }
            return null;
        }

        /// <summary>日志用摘要：逗号分隔的「兵种名 x数量（该树已招 N）」，按招兵顺序、同树只报一条</summary>
        private static string DescribePicked(List<PickedTroop> picked, Dictionary<string, int> pickedByTree,
            Dictionary<string, int> heldByTree, Dictionary<string, PrefPick> index)
        {
            var sb = new System.Text.StringBuilder();
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < picked.Count; i++)
            {
                PickedTroop pt = picked[i];
                if (pt == null || pt.Troop == null) continue;
                if (!emitted.Add(pt.TreeKey)) continue;    // 同一棵树只报一条，避免同树多名重复
                string name = pt.Troop.Name != null ? pt.Troop.Name.ToString() : pt.Troop.StringId;
                int n = 0, held = 0, added = 0;
                pickedByTree.TryGetValue(pt.TreeKey, out n);
                heldByTree.TryGetValue(pt.TreeKey, out held);
                pickedByTree.TryGetValue(pt.TreeKey, out added);
                if (sb.Length > 0) sb.Append("，");
                sb.Append(name).Append(" x").Append(n)
                  .Append("（该树已招 ").Append(held + added).Append("）");
            }
            return sb.ToString();
        }
        #endregion

        /// <summary>兵种 StringId → 显示名；查不到就用 id 兜底（不编造名字）</summary>
        private static string ResolveTroopName(string troopId)
        {
            try
            {
                CharacterObject t = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                if (t != null && t.Name != null) return t.Name.ToString();
            }
            catch { }
            return troopId;
        }

        /// <summary>找最近的可募兵定居点（友方/中立、非被围非被劫、**在产地圈内**、不在冷却），可排除指定定居点。</summary>

        /// <summary>
        /// 【村庄轮转】队伍 StringId + "@" + 定居点 StringId → 最后一次**成功招到兵**的游戏天。
        /// 【为什么需要】原先只有 `MarkNoRecruitCooldown`（**无兵员**的村冷却一天），
        /// 而**招到兵的村一条记录都不留** ⇒ 选址永远是「最近的那个」⇒ 实测全程只跑了 2 个村
        /// （雷姆托伊尔 51 次、克莱格·班 12 次），其它有兵源的村一次都没去过。
        /// 维护者  要求：给村庄排队，招完就把优先级降下来，尽量跑遍所有目标村庄。
        /// </summary>
        private static readonly Dictionary<string, int> _recruitVisitDay =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>同一据点「显式进村」最多试几次（超了就记冷却换村）。
        /// ⚠️ 为什么需要：有些据点（实测荣军院村）`EnterSettlementAction` 调用后 `CurrentSettlement` 仍是 null，
        ///   而这条分支每帧都会命中 ⇒ 无上限重试 = 在村口无限进出、永远招不到（真机）。</summary>
        private const int GateEnterRetryLimit = 5;

        /// <summary>「队伍@据点」→ 已经试过几次进村（进村成功后清除）。</summary>
        private static readonly Dictionary<string, int> _gateEnterTries =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>队伍 StringId → 上一帧刚「显式进村」成功的目标据点。用于量「有没有马上被踢出来」。</summary>
        private static readonly Dictionary<string, string> _lastEnteredSettlement =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static string RecruitVisitKey(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null) return null;
            string pid = !string.IsNullOrEmpty(mp.StringId) ? mp.StringId : "?";
            return pid + "@" + (s.StringId ?? "?");
        }

        /// <summary>该村上一次「成功招到兵」的游戏天；从没招到过返回 -1</summary>
        private static int GetLastRecruitDay(MobileParty mp, Settlement s)
        {
            try
            {
                string k = RecruitVisitKey(mp, s);
                if (k == null) return -1;
                int day;
                return _recruitVisitDay.TryGetValue(k, out day) ? day : -1;
            }
            catch { return -1; }
        }

        /// <summary>记下「这个村这次招到兵了」⇒ 下一轮选址把它的优先级降下来</summary>
        private static void MarkRecruitVisit(MobileParty mp, Settlement s)
        {
            try
            {
                string k = RecruitVisitKey(mp, s);
                if (k == null) return;
                if (_recruitVisitDay.Count > 512) _recruitVisitDay.Clear();
                _recruitVisitDay[k] = (int)CampaignTime.Now.ToDays;
            }
            catch { }
        }

        /// <summary>【指令招募·本轮已访问】队伍 → 本轮已经当过目标的村（跑完一圈就清空重开）。</summary>
        private static readonly Dictionary<string, HashSet<string>> _recruitRoundVisited =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        private static bool IsRecruitRoundVisited(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null) return false;
            HashSet<string> set;
            return _recruitRoundVisited.TryGetValue(mp.StringId ?? "?", out set)
                && set != null && !string.IsNullOrEmpty(s.StringId) && set.Contains(s.StringId);
        }

        /// <summary>记下「本轮已经去过这个村」——只用于轮转，不等于「无兵员」（虚空补兵不读村池）。</summary>
        public static void MarkRecruitRoundVisited(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null || string.IsNullOrEmpty(s.StringId)) return;
            try
            {
                string key = mp.StringId ?? "?";
                HashSet<string> set;
                if (!_recruitRoundVisited.TryGetValue(key, out set) || set == null)
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    _recruitRoundVisited[key] = set;
                }
                if (set.Count > 512) set.Clear();
                set.Add(s.StringId);
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquirePartyBrain.MarkRecruitRoundVisited异常", ex); }
        }

        /// <summary>一圈跑完：清空本轮已访问，从第一个村重新开始（**不是结束任务**）。</summary>
        private static void ResetRecruitRound(MobileParty mp)
        {
            if (mp == null) return;
            _recruitRoundVisited.Remove(mp.StringId ?? "?");
        }

        /// <summary>
        /// 【指令招募·圈内轮转】本帧该去哪个村。候选集 = 该兵种树的产地定居点（`IsInTargetScope`）：
        /// ① 本轮没去过的；② 本轮都去过 ⇒ 清空本轮记录、从第一个村重新开始；
        /// ③ 仍没有（只剩进村失败冷却）⇒ 暂时忽略冷却再选。
        /// ⚠️ 全程**不出圈**：返回 null 只表示圈内这一帧没有合法村（调用方打日志后原地等）。
        /// </summary>
        private static Settlement PickNextRecruitSettlement(MobileParty mp, Settlement exclude, Hero leader, List<TargetScope> scopes)
        {
            Settlement next = FindNearestRecruitableSettlement(mp, exclude, leader, scopes, true);
            if (next != null) return next;

            ResetRecruitRound(mp);   // ② 一圈跑完，从第一个村重新开始
            next = FindNearestRecruitableSettlement(mp, exclude, leader, scopes, true);
            if (next != null)
            {
                MeritDebug.LogPermanent("募兵", "[募兵] 产地圈本轮已跑完，从第一个村重新开始（继续跑，不结束）");
                return next;
            }

            // ③ 只剩「进村失败」冷却中的村：忽略冷却重选（不排除当前村 ⇒ 单点圈也能回到它）
            next = FindNearestRecruitableSettlement(mp, null, leader, scopes, true, true);
            if (next != null) return next;

            // 圈内没有合法定居点：调用方打「这棵树没有产地」日志，原地等下一帧（不出圈、不结束）
            return null;
        }

        private static Settlement FindNearestRecruitableSettlement(MobileParty mp, Settlement exclude, Hero leader,
            List<TargetScope> scopes = null, bool skipThisRound = false, bool ignoreCooldown = false)
        {
            Settlement best = null;
            float bestSq = float.MaxValue;
            int bestLastDay = -1;
            bool bestVisited = false;
            bool hasBest = false;
            int nowDay = (int)CampaignTime.Now.ToDays;
            Vec2 pos = mp.Position.ToVec2();
            IFaction mf = mp.MapFaction;

            // 【产地圈】候选 = 该兵种树的产地定居点（`IsInTargetScope`），不再按「指定据点/领地」。
            // ⚠️ 机制依据（原生 `DefaultVolunteerModel.GetBasicVolunteer`，v1.4 实证）：
            //    权贵池的基础志愿兵 = `Culture.BasicTroop`，**只有**「附属城堡的村庄」的村民权贵
            //    才用 `Culture.EliteBasicTroop` ⇒ **贵族线只在该文化的城堡附属村庄里出现**，
            //    城镇权贵与附属城镇的村庄一律只产平民线；荣军院按驻留头人文化特例放行。
            foreach (Settlement s in Settlement.All)
            {
                if (s == null) continue;
                if (exclude != null && s.StringId == exclude.StringId) continue;
                // 【指令招募·圈】只去「这棵树产地的定居点」；圈为空 = 不过滤（自动募兵未设偏好时）
                if (scopes != null && scopes.Count > 0 && !IsInTargetScope(s, scopes)) continue;
                // 【指令招募·轮转】本轮已当过一次目标的村先跳过；全跳过 ⇒ 调用方清空本轮、从第一个重来
                if (skipThisRound && IsRecruitRoundVisited(mp, s)) continue;
                // 【模拟募兵】圈只回答「这个定居点是不是该树的产地」，**不查村里有没有志愿兵**：
                //   兵是我们自己塞的，村子池子早已无关。
                if (!ignoreCooldown && IsInNoRecruitCooldown(s)) continue;
                if (s.IsUnderSiege) continue;
                if (s.Village != null && (s.Village.VillageState == Village.VillageStates.Looted
                    || s.Village.VillageState == Village.VillageStates.BeingRaided)) continue;
                if (mf != null && s.MapFaction != null && mf.IsAtWarWith(s.MapFaction)) continue;
                if (!s.IsTown && !s.IsVillage) continue;
                // 兵员检查：必须有可招募的志愿者，避免围着空村子打转；设了偏好时只认同树的兵员
                // 【模拟募兵】不再检查村里的志愿兵池（塞兵不看池子）

                float dSq = pos.DistanceSquared(s.Position.ToVec2());

                // 【村庄轮转·选址打分】三级比较，保证「尽量跑遍所有有兵源的村」：
                //   ① **没招到过兵的村优先**（从没去 / 去了一无所获但已过冷却）；
                //   ② 同为「没招到过」⇒ 比距离（近的优先，少跑路）；
                //   ③ 都招到过了 ⇒ 比「多久没去」⇒ **越久没去越优先**，自然形成轮转，
                //      不会像以前那样死守最近的那个村（实测全程只跑 2 个村就是这么来的）。
                int lastDay = GetLastRecruitDay(mp, s);
                bool visited = lastDay >= 0;
                bool better;
                if (!hasBest) better = true;
                else if (visited != bestVisited) better = !visited;
                else if (!visited) better = dSq < bestSq;
                else better = (nowDay - lastDay) > (nowDay - bestLastDay);

                if (better)
                {
                    best = s; bestSq = dSq; bestVisited = visited; bestLastDay = lastDay; hasBest = true;
                }
            }
            return best;
        }
        #endregion

        #region 跟随编队
        public static List<MobileParty> GetOrderedFollowers()
        {
            var list = new List<MobileParty>();
            foreach (SquireInfo info in SquireManager.Squires)
            {
                if (info == null) continue;
                if (info.PartyMode != SquirePartyMode.Follow && info.PartyMode != SquirePartyMode.ReturnHome) continue;
                MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                if (mp == null || !mp.IsActive) continue;
                // 战团队员随战团队长列阵（若队长带队中，不挤占玩家主队的跟随槽位）
                if (mp.LeaderHero != null && WarbandManager.IsMember(mp.LeaderHero))
                {
                    var wb = WarbandManager.GetWarbandByHero(mp.LeaderHero);
                    if (wb != null && WarbandManager.GetLeaderParty(wb) != null) continue;
                }
                list.Add(mp);
            }
            return list.OrderBy(p => p.LeaderHero?.StringId ?? "", StringComparer.Ordinal).ToList();
        }

        public static CampaignVec2 GetFollowTarget(MobileParty self)
        {
            MobileParty main = MobileParty.MainParty;
            if (main == null) return self.Position;

            Vec2 facing = GetPlayerFacing(main);
            List<MobileParty> order = GetOrderedFollowers();
            int n = order.FindIndex(p => p == self);
            if (n < 0) n = 0;
            int total = Math.Max(1, order.Count);

            return ComputeNativeArmySlotTarget(self, main, facing, n, total);
        }

        /// <summary>战团队员的三角形队列目标点：100% 复刻原生 Army.GetRelativePositionForParty 的紧凑矩阵距离与造型</summary>
        public static CampaignVec2 GetWarbandFollowTarget(MobileParty self, SquireWarband wb)
        {
            MobileParty anchor = WarbandManager.GetLeaderParty(wb);
            if (anchor == null || !anchor.IsActive) return self.Position;

            Vec2 facing = GetPartyFacing(anchor);
            List<MobileParty> order = WarbandManager.GetActiveMemberParties(wb)
                .OrderBy(p => p.LeaderHero?.StringId ?? "", StringComparer.Ordinal).ToList();
            int n = order.FindIndex(p => p == self);
            if (n < 0) n = 0;
            int total = Math.Max(1, order.Count);

            return ComputeNativeArmySlotTarget(self, anchor, facing, n, total);
        }

        private static CampaignVec2 ComputeNativeArmySlotTarget(MobileParty self, MobileParty anchor, Vec2 facing, int n, int total)
        {
            // 【跨海陆不拉】一边在海上、一边在陆地时，把队员拉到对方坐标会生成地图外/海陆矛盾的点。
            //  真机：下水瞬间某支队伍 Position 非法 ⇒ DefaultMapWeatherModel.GetWeatherEventInPosition
            // 的 xIndex/yIndex 越界（它对该坐标不做任何 clamp）⇒ IndexOutOfRangeException。
            // ⇒ 直接返回自身位置，交给原生 AI / 脱队重连逻辑自己走港口。
            try
            {
                if (self.IsCurrentlyAtSea != anchor.IsCurrentlyAtSea) return self.Position;
            }
            catch { return self.Position; }

            Vec2 local = FormationSlotLocal(n, total, anchor, facing, self);
            // 【紧贴队长】原生 Army 的 0.1*队数 后退是因为队员都 AttachedTo 叠在队长身上；
            // 我们是独立部队（有 3D 小人+旗帜），40 人后退 4 单位会让三角阵离队长太远（ 维护者截图）。
            // 用队长逻辑位置作基准，三角阵从队长脚下直接向后排。
            Vec2 world = anchor.Position.ToVec2() + facing.TransformToParentUnitF(local);

            // 【夹回地图范围】DefaultMapWeatherModel.GetNodePositionForWeather 对 pos 无 clamp，
            // 地图外点会让 _weatherDataCache[yIndex*dimension+xIndex] 越界。这里先把结果夹进地形内。
            try
            {
                if (Campaign.Current != null && Campaign.Current.MapSceneWrapper != null)
                {
                    Vec2 terrain = Campaign.Current.MapSceneWrapper.GetTerrainSize();
                    if (terrain.X > 2f && terrain.Y > 2f)
                    {
                        float mx = terrain.X - 1f;
                        float my = terrain.Y - 1f;
                        world = new Vec2(
                            MathF.Clamp(world.x, 0.01f, mx),
                            MathF.Clamp(world.y, 0.01f, my));
                    }
                }
            }
            catch { }

            return new CampaignVec2(world, !self.IsCurrentlyAtSea);
        }

        private static readonly Dictionary<string, Vec2> _warbandFacings = new Dictionary<string, Vec2>();

        private static Vec2 GetPartyFacing(MobileParty anchor)
        {
            if (anchor == null) return new Vec2(0f, 1f);
            Vec2 fallback;
            if (!_warbandFacings.TryGetValue(anchor.StringId, out fallback))
                fallback = new Vec2(0f, 1f);
            try
            {
                Vec2 dir = anchor.NextTargetPosition.ToVec2() - anchor.Position.ToVec2();
                if (dir.LengthSquared > 1e-6f)
                {
                    fallback = dir.Normalized();
                    _warbandFacings[anchor.StringId] = fallback;
                }
            }
            catch { }
            return fallback;
        }

        /// <summary>战团队员随队长进驻定居点（复用与玩家随行相同的免死金牌机制）</summary>
        public static Settlement EnsureWarbandMemberEnterSettlement(MobileParty self, MobileParty leaderParty)
        {
            if (self == null || leaderParty == null) return null;
            Settlement ls = leaderParty.CurrentSettlement;
            if (ls == null) return null;
            if (self.CurrentSettlement == ls)
            {
                EnsureStayExemptionPinned(self);
                return ls;
            }
            if (self.MapEvent != null || self.SiegeEvent != null) return null;
            try
            {
                EnterSettlementAction.ApplyForParty(self, ls);
                return self.CurrentSettlement == ls ? ls : null;
            }
            catch { return null; }
        }

        private static Vec2 GetPlayerFacing(MobileParty main)
        {
            try
            {
                Vec2 dir = (main.NextTargetPosition.ToVec2() - main.Position.ToVec2());
                if (dir.LengthSquared > 1e-6f) _lastFacing = dir.Normalized();
            }
            catch { }
            return _lastFacing;
        }

        private static Vec2 FormationSlotLocal(int n, int total, MobileParty anchor, Vec2 facing, MobileParty self)
        {
            float spacing = SlotSpacing;
            float rowGap = RowGap;
            float num4 = MathF.Ceiling(-1f + MathF.Sqrt(1f + 8f * (total - 1))) / 4f * spacing * 0.5f + spacing;
            int row = MathF.Ceiling((-1f + MathF.Sqrt(1f + 8f * (n + 2))) / 2f) - 1;
            int colRaw = n + 1 - row * (row + 1) / 2;
            bool oddRow = (row & 1) != 0;
            int side = (((colRaw & 1) != 0) ? (-1 - colRaw) : colRaw) >> 1;
            if (oddRow) side = -side;

            try
            {
                CampaignVec2 center = new CampaignVec2(anchor.Position.ToVec2(), !anchor.IsCurrentlyAtSea);
                Vec2 edge = center.ToVec2() - MathF.Sign(side - (oddRow ? 0.5f : 0f)) * facing.LeftVec() * num4;
                // ⚠️ 玩家崩溃同源防护：Face 无效时绝不把无效面传给原生（内部按面索引 ⇒ AV，catch 拦不住）
                if (center.Face.IsValid())
                {
                    int[] invalidTypes = Campaign.Current.Models.PartyNavigationModel.GetInvalidTerrainTypesForNavigationType(
                        anchor.IsCurrentlyAtSea ? MobileParty.NavigationType.Naval : MobileParty.NavigationType.Default);
                    if (invalidTypes == null) invalidTypes = new int[0];
                    Vec2 clamped = Campaign.Current.MapSceneWrapper.GetLastPointOnNavigationMeshFromPositionToDestination(
                        center.Face, center.ToVec2(), edge, invalidTypes);
                    if ((edge - clamped).LengthSquared > 2.25E-06f)
                    {
                        float dist = (center.ToVec2() - clamped).Length;
                        spacing = spacing * dist / num4;
                        rowGap = rowGap * dist / (num4 / 1.5f);
                    }
                }
            }
            catch { }

            if (anchor.IsCurrentlyAtSea)
            {
                rowGap *= 3f;
                spacing *= 3f;
            }

            float jitterX = (((n * 37) % 100) / 100f - 0.5f) * 0.3f * spacing;
            float jitterY = (((n * 53) % 100) / 100f - 0.5f) * 0.5f;
            float x = (oddRow ? (-spacing * 0.5f) : 0f) + side * spacing + jitterX;
            float y = (-row + jitterY) * rowGap * 0.3f;
            return new Vec2(x, y);
        }
        #endregion

        #region 巡逻/袭扰/俘虏/战损撤退 统一AI决策
        // —— 参数 ——
        /// <summary>俘虏数超过俘虏上限的该比例时，前往最近非敌对城镇/城堡上交</summary>
        private const float DumpPrisonerRatio = 0.5f;
        /// <summary>可参战/总兵力 低于该比例判定为残血（战损撤退）</summary>
        private const float MaulRetreatRatio = 0.5f;
        /// <summary>残血撤退后，可参战/总兵力 恢复到该比例以上才解除龟缩（滞回，避免临界抖动）</summary>
        private const float RetreatRecoverRatio = 0.6f;
        /// <summary>部队总人数低于该值不触发整方撤退（小队个位数伤亡不判残）</summary>
        private const int MaulMinPartySize = 5;
        /// <summary>每支部队当前锁定的游走坐标（运行时）：锁定后抵达/超时前不重取，避免每帧随机点导致摇摆抽搐</summary>
        private static readonly Dictionary<string, CampaignVec2> _wanderPoint = new Dictionary<string, CampaignVec2>();
        /// <summary>当前游走坐标锁定时刻(天)</summary>
        private static readonly Dictionary<string, double> _wanderLockDay = new Dictionary<string, double>();
        /// <summary>单个游走点锁定超过该天数(=12游戏小时)仍未抵达则重取</summary>
        private const double WanderPointTimeoutDays = 12.0 / 24.0;
        /// <summary>袭扰/斩首在敌方城周边的机动与索敌半径</summary>
        private const float EnemyFortRoamRadius = 18f;
        // 巡逻/空闲主动接敌半径：只打附近的弱敌，避免锁定领地边缘远敌长途追击、看着像原地不动
        private const float SquirePatrolEngageRadius = 12f;
        /// <summary>领地半径=到最远附属村距离+边距，并夹在[Min,Max]</summary>
        private const float TerritoryMargin = 8f, TerritoryMinRadius = 12f, TerritoryMaxRadius = 60f;
        // ── 领地圆（寻敌范围的唯一口径）：主城/城堡一个圆 + 每个附属村庄各一个圆，取并集 ──
        // 取代原先"以主城为心、半径覆盖到最远村"的单一大圆 —— 那个大圆会把城与村之间的空地也算进领地。
        private const float FortCircleRadius = 16f;      // 主城/城堡圆半径
        private const float VillageCircleRadius = 10f;   // 附属村庄圆半径
        /// <summary>追击放弃阈值：目标跑出领地圆 1.5 倍即解除索敌、返回巡逻</summary>
        private const float ChaseExitMul = 1.5f;

        /// <summary>GetBehaviors 决策结果：行为 + 目标对象/坐标</summary>
        public sealed class AiDirective
        {
            public AiBehavior Behavior;
            public IInteractablePoint Object;
            public CampaignVec2 Point;
            public AiDirective(AiBehavior b, IInteractablePoint o, CampaignVec2 p)
            { Behavior = b; Object = o; Point = p; }
        }

        /// <summary>玩家下达新指令时清掉战损/卖俘虏/巡逻遍历的运行时态</summary>
        public static void ResetTaskRuntime(MobileParty mp, SquireInfo info)
        {
            if (info != null)
            {
                info.Retreating = false;
                info.RetreatSettlementId = null;
                info.SellingPrisoners = false;
                info.PatrolVisitedIds?.Clear();
            }
            if (mp != null)
            {
                _wanderPoint.Remove(mp.StringId);
                _wanderLockDay.Remove(mp.StringId);
                // 【指令招募·轮转】新指令 = 新的一圈（换模式/重下招募都从第一个村重新开始）
                ResetRecruitRound(mp);
            }
        }

        // —— AI决策追踪（仅状态变化时打印，用于定位卡分支）——
        private static readonly Dictionary<string, string> _aiTrace = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> _lastTraceSig = new Dictionary<string, string>();
        private static void SetAiTrace(MobileParty mp, string text)
        {
            if (mp != null) _aiTrace[mp.StringId] = text;
        }
        /// <summary>决策出口状态变化时打印一条（相同状态不重复刷屏），dir为null表示放行原生</summary>
        public static void TraceIfChanged(MobileParty mp, AiDirective dir)
        {
            if (mp == null) return;
            string key = mp.StringId;
            if (!_aiTrace.TryGetValue(key, out string tr) || string.IsNullOrEmpty(tr)) return;
            // 门控前置：这是每帧 AI 决策路径，调试日志关闭时直接返回，连 sig 字符串都不拼
            if (!MeritDebug.MasterEnabled) return;
            string sig = tr + " => " + (dir != null ? dir.Behavior.ToString() : "null(放行原生)");
            if (_lastTraceSig.TryGetValue(key, out string last) && last == sig) return;
            _lastTraceSig[key] = sig;
            MeritDebug.Log("侍从AI决策", (mp.LeaderHero?.Name?.ToString() ?? "?") + " " + sig);
        }

        /// <summary>
        /// 巡逻/袭扰/空闲 的每帧AI决策（GetBehaviors 接管用）。返回 null 表示放行原生。
        /// 优先级：战损龟缩 > 俘虏上交 > （巡逻：强敌龟缩/袭扰：强敌拉开）> 弱敌进攻 > 折返/区域机动。
        /// </summary>
        /// <summary>自建移动指令下发前：部队若仍停留在定居点内(CurrentSettlement非空)，原生不会把它移动到野外，
        /// 必须先 LeaveSettlementAction 出城，否则会卡在城门口。仅对需要物理移动到野外的行为生效；战斗/围城中不处理。</summary>
        public static void EnsureLeaveSettlementForMove(MobileParty mp, AiBehavior beh)
        {
            if (mp == null || mp.CurrentSettlement == null) return;
            if (mp.MapEvent != null || mp.SiegeEvent != null) return;
            // ⚠️ `GoToSettlement` 必须放行：募兵让侍从「从这个村去下一个村」时用的就是它，
            //    而队伍**已经在村里**时 `SetMoveGoToSettlement` 不生效 ⇒ 实测表现就是「卡在村庄里面不动」。
            if (beh != AiBehavior.GoToPoint && beh != AiBehavior.FleeToPoint
                && beh != AiBehavior.EngageParty && beh != AiBehavior.GoToSettlement) return;
            try
            {
                // ⚠️ 防护：LeaveSettlementAction.ApplyForParty 内部有一段
                //   if (attachedParty == MobileParty.MainParty && PlayerEncounter.Current != null)
                //       PlayerEncounter.Finish();
                // 即"当 mp 是军团领袖、且其军团里附着着玩家主力"时，会清掉玩家的
                // Campaign.Current.PlayerEncounter / LocationEncounter，破坏玩家当前遭遇（城镇内直接崩）。
                // 侍从部队成为军团领袖的概率很低，但一旦命中就是硬伤：宁可这一轮不出城（最多卡一下），
                // 也不能把玩家的遭遇清掉。
                if (mp.Army != null && mp.Army.LeaderParty == mp)
                {
                    foreach (MobileParty ap in mp.Army.LeaderParty.AttachedParties)
                    {
                        if (ap == MobileParty.MainParty)
                        {
                            MeritDebug.Log("侍从AI", "该部队是含玩家主力的军团领袖，跳过离城（保护玩家遭遇）");
                            return;
                        }
                    }
                }
                string sn = mp.CurrentSettlement.Name?.ToString() ?? "?";
                LeaveSettlementAction.ApplyForParty(mp);
                MeritDebug.Log("侍从AI", string.Format("部队停留于{0}，先离城再执行{1}", sn, beh));
            }
            catch (Exception ex) { MeritModSubModule.LogError("EnsureLeaveSettlementForMove异常", ex); }
        }

        /// <summary>本趟进城累计尝试次数（诊断用：正常应为 1 次；持续增长即"被原生踢出城"）。</summary>
        private static int _followEnterAttempts;

        /// <summary>跟随模式：玩家进城时把侍从一并送入城内，并返回"该留哪座城"。
        /// 原因：Follow 段由自建 GetBehaviors 接管（为保留扇形编队），绕过了原生 GetFollowBehavior
        /// 自带的「玩家进定居点就进城」分支（MobilePartyAi.cs:674-680），导致侍从被指向城内编队点
        /// 却进不去，只能在城门口原地打转。
        /// ⚠️⚠️ 返回**定居点对象**（而不是 bool）：调用方必须照抄原生的返回形态
        ///   `GoToSettlement + 该城.Party`，否则队伍留不住 —— 详见 SquireFollowPatches 跟随分支的注释。</summary>
        public static Settlement EnsureFollowEnterSettlement(MobileParty mp)
        {
            if (mp == null) return null;
            MobileParty main = MobileParty.MainParty;
            if (main == null) return null;
            Settlement ps = main.CurrentSettlement;
            if (ps == null) { _followEnterAttempts = 0; return null; }   // 玩家在野外 → 交给编队跟随
            if (mp.CurrentSettlement == ps)
            {
                // ⭐ 已在同一城内 ⇒ 顺手确认"免死金牌"（`ShortTermTargetSettlement == 该城`）还在；
                //    掉了就立刻重新钉住并打一行日志（ 加的保险，防别处 SetMove* 清掉它）
                EnsureStayExemptionPinned(mp);
                return ps;
            }
            if (mp.MapEvent != null || mp.SiegeEvent != null) return null;
            try
            {
                _followEnterAttempts++;
                // 诊断：这行是"侍从进不去/被踢出来"唯一的物证 ——
                // 正常应只出现 1 次；若次数持续增长，说明又有人/原生把它请出城了。
                // ⚠️  补量具：再加「短期目标城 / 目标城 / 交互点」三件套 ——
                //    原生免死判据是 `ShortTermTargetSettlement == CurrentSettlement`，
                //    而 `ShortTermTargetSettlement` 就是读「交互点」那个 PartyBase 的 Settlement
                //    ⇒ 这三项一看就知道是不是被 `SetMoveGoToPoint`（它会把交互点置 null）清掉的。
                string before = mp.CurrentSettlement != null ? (mp.CurrentSettlement.Name?.ToString() ?? "?") : "野外";
                string st = mp.ShortTermBehavior.ToString();
                string db = mp.DefaultBehavior.ToString();
                bool aiOff = mp.Ai != null && mp.Ai.IsDisabled;
                string stSettle = DescribeSettlement(mp.ShortTermTargetSettlement);
                string tgSettle = DescribeSettlement(mp.TargetSettlement);
                string ia = DescribeInteractable(mp.Ai != null ? mp.Ai.AiBehaviorInteractable : null);
                EnterSettlementAction.ApplyForParty(mp, ps);
                MeritDebug.Log("侍从AI", string.Format(
                    "跟随：玩家在{0}内，侍从一并进城（第{1}次尝试；进前={2}, 进后={3}, ShortTerm={4}, Default={5}, AI禁用={6}, 短期目标城={7}, 目标城={8}, 交互点={9}）",
                    ps.Name?.ToString() ?? "?", _followEnterAttempts, before,
                    mp.CurrentSettlement != null ? (mp.CurrentSettlement.Name?.ToString() ?? "?") : "野外",
                    st, db, aiOff, stSettle, tgSettle, ia));
            }
            catch (Exception ex) { MeritModSubModule.LogError("EnsureFollowEnterSettlement异常", ex); }
            return ps;
        }

        /// <summary>诊断用：把一个 Settlement 打成"名字/空"（不打内部 id，日志给人看）</summary>
        private static string DescribeSettlement(Settlement s)
        {
            if (s == null) return "null";
            return s.Name != null ? s.Name.ToString() : s.StringId;
        }

        /// <summary>诊断用：把 AI 的「交互点」打成"是哪个城的 PartyBase / 哪个队的 PartyBase"</summary>
        private static string DescribeInteractable(IInteractablePoint p)
        {
            if (p == null) return "null";
            try
            {
                PartyBase pb = p as PartyBase;
                if (pb != null)
                {
                    if (pb.Settlement != null) return "PartyBase(城=" + DescribeSettlement(pb.Settlement) + ")";
                    if (pb.MobileParty != null)
                        return "PartyBase(队=" + (pb.MobileParty.Name != null ? pb.MobileParty.Name.ToString() : pb.MobileParty.StringId) + ")";
                    return "PartyBase(?)";
                }
                return p.GetType().Name;
            }
            catch { return "?"; }
        }

        /// <summary>
        /// 去某座定居点该瞄哪个点：**海上走港口、陆上走城门**。
        ///
        /// ⚠️⚠️ **不许再传 `CampaignVec2.Zero`**：原生 `MobilePartyAi.UpdateBehavior()` 对
        ///   `ShortTermBehavior == GoToSettlement`（且 `AiBehaviorPartyBase` 有效）走的是
        ///   `SetNavigationModePoint(BehaviorTarget)` —— **按"点"走，不是按"目标据点"走**。
        ///   传 Zero ⇒ `BehaviorTarget = (0,0)` ⇒ 部队朝**地图原点**直线走。
        ///   真机实测：日志 `[自建AI] …GoToSettlement｜目标点 0.0,0.0` ⇒ 维护者看到的"直线"。
        /// </summary>
        private static CampaignVec2 SettlementApproachPoint(MobileParty mp, Settlement s)
        {
            try
            {
                if (s == null) return mp != null ? mp.Position : CampaignVec2.Zero;
                return (mp != null && mp.IsCurrentlyAtSea && s.HasPort) ? s.PortPosition : s.GatePosition;
            }
            catch { return mp != null ? mp.Position : CampaignVec2.Zero; }
        }
        public static AiDirective DirectIndependentParty(MobileParty mp, SquireInfo info)
        {
            if (mp == null || info == null) return null;
            // 军团硬闸：在军团里不出 directive（移动归军团）
            if (mp.Army != null) { EnsureArmyMove(mp); return null; }
            // 战斗/攻城进行中不接管大地图移动
            if (mp.MapEvent != null || mp.SiegeEvent != null) { SetAiTrace(mp, "战斗/围城中"); return null; }

            SquirePartyMode mode = info.PartyMode;
            SetAiTrace(mp, string.Format("入口 {0} 位于{1} 兵员{2}/{3} 龟缩={4} 卖俘={5} 自募={6}",
                mode, mp.CurrentSettlement != null ? mp.CurrentSettlement.Name?.ToString() : "野外",
                mp.Party.NumberOfHealthyMembers, mp.Party.NumberOfAllMembers,
                info.Retreating, info.SellingPrisoners, info.AutoRecruit));

            // ══════════════════════════════════════════════════════════════════
            // 四层编排（ 拆开，**行为与拆之前逐字等价**）
            // ──────────────────────────────────────────────────────────────────
            //   ① 早退闸   —— 这些 mode 在本函数里明确不接管
            //   ② 全局前置 —— 任何 mode 都先过的四条（龟缩 / 募兵避敌 / 自动募兵 / 俘虏上交）
            //   ③ 情 报    —— 锚点、领地圆集、强敌弱敌、避战锁（跨 mode 共用）
            //   ④ 分 派    —— 各 mode 怎么动
            // ⚠️ 以前这四层混在一条 if 链里，改②会牵动④（同一段代码服务多个 mode）。
            //    现在每层一个方法，改哪层只需看那一层。
            // ⛔ 拆的是**结构**不是行为：顺序、条件、返回值、日志文案一律照旧。
            // ══════════════════════════════════════════════════════════════════

            AiDirective earlyOut;
            if (TryEarlyExit(mp, info, mode, out earlyOut)) return earlyOut;

            AiDirective preOut;
            if (TryGlobalPreamble(mp, info, mode, out preOut)) return preOut;

            // ⭐【指令招募·独立路线】（维护者：「该打破的就打破」）
            //   这是**独立分派**，不是上一轮那种补丁：招募不索敌、不建情报、不回待命城。
            //   合法出口只有两个——① 去下一个村（轮转不停，一圈跑完从第一个重来）② 招满等状态机切返航。
            //   ⚠️ 这里**不调 FindIdleHome**：待命锚点是 Idle 的概念，指令招募没有「待命城」。
            if (mode == SquirePartyMode.Recruit) return DirectRecruit(mp, info);

            ModeIntelligence intel;
            if (TryBuildIntelligence(mp, info, mode, out intel)) return null;   // 追击跑出领地：已在里面下发巡逻令，本帧放行

            return DispatchByMode(mp, info, mode, intel);
        }

        // ───────────────────────── ① 早退闸 ─────────────────────────

        /// <summary>
        /// ① 早退闸：这些 mode 明确"不在本函数接管"。
        /// 返回 true = 已处理（`out result` 为 null 表示放行给链尾）。
        /// ⚠️ 顺序照旧：`Follow`/`Raid` → `Garrison` → 返航。
        /// </summary>
        private static bool TryEarlyExit(MobileParty mp, SquireInfo info, SquirePartyMode mode, out AiDirective result)
        {
            result = null;

            // Follow/Raid 各有专门逻辑，不在此接管
            if (mode == SquirePartyMode.Follow || mode == SquirePartyMode.Raid) return true;

            // Garrison：已进城则由原生管（城内守军，攻城时自动参战）；不在目标城内则自己回去
            if (mode == SquirePartyMode.Garrison)
            {
                Settlement gtarget = info.TargetSettlement;
                if (gtarget == null) return true;
                if (mp.CurrentSettlement == gtarget) { SetAiTrace(mp, "驻守中（城内）"); return true; }
                SetAiTrace(mp, "回城驻守 -> " + (gtarget.Name?.ToString() ?? "?"));
                result = new AiDirective(AiBehavior.GoToSettlement, gtarget.Party, SettlementApproachPoint(mp, gtarget));
                return true;
            }

            // 击溃重建后返航 / 任务回撤：**不再自己避敌**（强制避敌已停用 ⇒ `_废弃功能\09`）。
            //   理由：侍从部队已走自建链（链尾 = 原生决策循环），"避不避"原生侧已有更合理的判据
            //   （`MeritMobilePartyAIModel.ShouldConsiderAvoiding`：明显更弱才避，1.5 倍阈值）。
            //   ⇒ 这里只返回 null 让给链尾；"往玩家身边去"由 `SquireFollowAiPatch` 的跟随分支负责。
            //   ⚠️ 行为差异（维护者已知情）：返航途中遇**弱**敌会先打掉再回家（旧版是无条件绕开）。
            if (mode == SquirePartyMode.Returning || mode == SquirePartyMode.ReturnHome) return true;

            return false;
        }

        // ───────────────────────── ② 全局前置 ─────────────────────────

        /// <summary>
        /// ② 全局前置：**任何 mode** 都先过这四条，顺序不能动。
        /// 返回 true = 已处理（`out result` 为 null 表示放行给链尾）。
        ///
        /// ⚠️⚠️ **顺序铁律**：战损龟缩与募兵避敌**必须排在自动募兵接管之前**。
        ///   以前 `TryAutoRecruit` 排在最前面，导致两条都轮不到：
        ///     ① 募兵中的侍从**路上完全没有避敌**（直接 `GoToSettlement` 直穿敌境）；
        ///     ② 就算被打残也不会进"战损龟缩"，还在硬着头皮跑村攒兵 ⇒ 越打越少。
        /// </summary>
        private static bool TryGlobalPreamble(MobileParty mp, SquireInfo info, SquirePartyMode mode, out AiDirective result)
        {
            result = null;

            // 优先级0：战损撤退龟缩（所有模式通用，含募兵）
            if (info.Retreating)
            {
                int tot0 = mp.Party.NumberOfAllMembers;
                if (tot0 > 0 && (float)mp.Party.NumberOfHealthyMembers / tot0 >= RetreatRecoverRatio)
                {
                    // 兵员恢复 → 解除龟缩，回到当前任务
                    info.Retreating = false;
                    info.RetreatSettlementId = null;
                }
                else
                {
                    Settlement fort = FindSettlement(info.RetreatSettlementId) ?? FindNearestNonHostileFort(mp);
                    if (fort != null)
                    {
                        info.RetreatSettlementId = fort.StringId;
                        SetAiTrace(mp, "战损龟缩->" + (fort.Name?.ToString() ?? "?"));
                        result = new AiDirective(AiBehavior.GoToSettlement, fort.Party, SettlementApproachPoint(mp, fort));
                        return true;
                    }
                }
            }

            // 优先级0.5：【募兵避敌】募兵模式路上遇敌就绕开，专心赶路招兵（维护者  需求）
            if (mode == SquirePartyMode.Recruit)
            {
                CampaignVec2? fleePoint = EvaluateRecruitFleePoint(mp);
                if (fleePoint.HasValue)
                {
                    SetAiTrace(mp, "募兵避敌拉开");
                    result = new AiDirective(AiBehavior.FleeToPoint, null, fleePoint.Value);
                    return true;
                }
            }

            // 自动募兵：由它决定本帧目标，并**直接接管为「去那个定居点」**。
            // ⚠️ 早先这里是「设好 `DefaultBehavior` 就 `return null` 放行原生」，实测**行不通**：
            //    原生会按自己的 initiative 重算行为、把我们设的默认行为盖掉 ⇒ 队伍压根不去招募点，
            //    表现成「只在一个村庄边上进进出出、`CurrentSettlement` 永远为 null、一个兵都招不到」。
            //    所以必须像 Harass/Assassinate 那样**本帧强制返回 directive**。
            // ⚠️ 指令招募（Recruit）不在这里接管：它的每帧唯一入口是 `DirectRecruit`（下面 ④ 之前）。
            //    否则同一帧会调两次 `TryAutoRecruit`，且两处出口容易再次分叉。
            if (mode != SquirePartyMode.Recruit && TryAutoRecruit(mp, info))
            {
                // ⭐【进村留宿】刚显式进村成功 ⇒ 本帧必须出 Hold（见 `_recruitHoldGoal` 的说明）。
                Settlement holdHere = _recruitHoldGoal;
                if (holdHere != null)
                {
                    SetAiTrace(mp, "进村留宿 -> " + (holdHere.Name?.ToString() ?? "?"));
                    result = new AiDirective(AiBehavior.Hold, null, mp.Position);
                    return true;
                }
                Settlement goal = _recruitMoveGoal;
                if (goal == null)
                {
                    // ⭐【募兵期间不索敌】没目标村时也**不能放行原生**：
                    //   放行后原生会按 initiative 去打圈内弱敌（这就是「募兵路上主动开战」的另一条漏口）。
                    SetAiTrace(mp, "自动募兵接管(无目标村，原地待命)");
                    result = new AiDirective(AiBehavior.Hold, null, mp.Position);
                    return true;
                }
                SetAiTrace(mp, "自动募兵接管 -> " + (goal.Name?.ToString() ?? "?"));
                result = new AiDirective(AiBehavior.GoToSettlement, goal.Party, SettlementApproachPoint(mp, goal));
                return true;
            }

            // 优先级1：俘虏超上限50% → 去最近非敌对城镇/城堡上交
            if (ShouldDumpPrisoners(mp)) info.SellingPrisoners = true;
            if (info.SellingPrisoners)
            {
                Settlement here = mp.CurrentSettlement;
                if (here != null && (here.IsTown || here.IsCastle))
                {
                    DumpPrisoners(mp, here);
                    info.SellingPrisoners = false;
                }
                else
                {
                    Settlement fort = FindNearestNonHostileFort(mp);
                    if (fort != null)
                    {
                        SetAiTrace(mp, "上交俘虏前往" + (fort.Name?.ToString() ?? "?"));
                        result = new AiDirective(AiBehavior.GoToSettlement, fort.Party, SettlementApproachPoint(mp, fort));
                        return true;
                    }
                    info.SellingPrisoners = false; // 找不到可去的城，放弃本轮
                }
            }

            return false;
        }

        // ───────────────────────── ③ 情报 ─────────────────────────

        /// <summary>③ 情报层算出来的东西，供 ④ 各 mode 分支共用。</summary>
        private sealed class ModeIntelligence
        {
            /// <summary>巡游锚点（Patrol/Idle 用己方据点、Harass 用目标敌城）</summary>
            public Settlement RoamHome;
            /// <summary>寻敌领地圆集（只对 Patrol/Idle/Harass 建立；其余为 null）</summary>
            public List<TerritoryCircle> SearchCircles;
            /// <summary>避战滞回是否锁定中（锁定中只避不打）</summary>
            public bool Avoid;
            /// <summary>圈内可交战的弱敌（无则 null）</summary>
            public MobileParty WeakTarget;
        }

        /// <summary>
        /// ③ 情报：锚点 → 领地圆集 → 「追击跑出领地就回巡逻」→ 敌情评估 → 避战锁。
        /// 返回 true = **已经处理完**（追击跑出领地那支会在里面直接下巡逻令），调用方本帧放行。
        /// </summary>
        private static bool TryBuildIntelligence(MobileParty mp, SquireInfo info, SquirePartyMode mode, out ModeIntelligence intel)
        {
            intel = new ModeIntelligence();

            // 锚点与寻敌范围：Patrol/Idle 用己方指定的据点（或最近非敌对城），Harass 用目标敌城
            bool isTerritoryPatrol = (mode == SquirePartyMode.Patrol || mode == SquirePartyMode.Idle);
            Settlement roamHome = (mode == SquirePartyMode.Patrol || mode == SquirePartyMode.Harass)
                ? (info.TargetSettlement ?? FindIdleHome(mp, refresh: false))
                : FindIdleHome(mp, refresh: false);
            // 寻敌范围 = 领地圆并集（主城/城堡一个圆 + 每个附属村庄各一个圆），取代原先覆盖最远村的单一大圆。
            // Harass 同样用目标敌城及其附属村的圆集；斩首等其它模式不设圆集（沿用原半径口径）。
            Vec2 homeCenter = roamHome != null ? roamHome.GatePosition.ToVec2() : mp.Position.ToVec2();
            List<TerritoryCircle> searchCircles = (isTerritoryPatrol || mode == SquirePartyMode.Harass)
                ? BuildTerritoryCircles(roamHome)
                : null;
            float engageRadius = EnemyFortRoamRadius;   // 仅在无圆集时作为回退口径

            intel.RoamHome = roamHome;
            intel.SearchCircles = searchCircles;

            // 追击放弃：已锁定目标跑出领地圆 1.5 倍 → 解除索敌、回锚点巡逻
            if (searchCircles != null && searchCircles.Count > 0
                && mp.ShortTermBehavior == AiBehavior.EngageParty
                && mp.ShortTermTargetParty != null && mp.ShortTermTargetParty.IsActive
                && !IsInsideTerritory(mp.ShortTermTargetParty.Position.ToVec2(), searchCircles, ChaseExitMul))
            {
                Settlement back = roamHome ?? FindNearestNonHostileFort(mp);
                if (back != null)
                {
                    SetAiTrace(mp, "追击超出领地1.5倍，回巡逻");
                    // 取消索敌：先 Hold 清掉当前 EngageParty 短期状态，再重新下发原生巡逻指令，然后放行原生。
                    try
                    {
                        mp.SetMoveModeHold();
                        mp.SetMovePatrolAroundSettlement(back, MobileParty.NavigationType.All, false);
                    }
                    catch (Exception ex) { MeritModSubModule.LogError("追击放弃回落巡逻异常", ex); }
                    return true;
                }
            }

            // 敌情评估（找弱敌用领地圆集；强敌仍用函数内部贴身参战半径判定）
            MobileParty weakTarget;
            bool strongThreat;
            int dbgMy, dbgTotal, dbgParties, dbgStrongest;
            EvaluateLocalThreat(mp, engageRadius, out strongThreat, out weakTarget,
                out dbgMy, out dbgTotal, out dbgParties, out dbgStrongest, searchCircles);
            string weakName = weakTarget != null
                ? (weakTarget.LeaderHero != null ? weakTarget.LeaderHero.Name?.ToString() : weakTarget.Name?.ToString())
                : "无";
            float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
            // 避战滞回锁定：贴身圈强敌触发，锁定后扩大半径+降到平静线才解除；锁定中只避不打
            bool avoid = AvoidLockTick(mp, strongThreat);
            SetAiTrace(mp, string.Format("敌情 避战={0} 强敌={1} 弱敌={2} 我健康{3} 贴身R{4:F1}内[最强单支{5} 累计{6}/{7}队 单支阈值{8:F0} 包围需{9}队且{10}人] 清剿R{11:F1} 锚点{12}",
                avoid, strongThreat, weakName, dbgMy, joinR, dbgStrongest, dbgTotal, dbgParties,
                dbgMy * RaidFleeStrengthRatio, SwarmMinParties, (int)(dbgMy * SwarmRatio),
                engageRadius, roamHome != null ? roamHome.Name?.ToString() : "无"));

            intel.Avoid = avoid;
            intel.WeakTarget = weakTarget;
            return false;
        }

        // ───────────────────────── ④ 按 mode 分派 ─────────────────────────

        /// <summary>
        /// 【指令招募·唯一决策出口】每帧在这里调一次 `TryAutoRecruit`，把结果翻译成 directive。
        /// ⚠️ 不索敌、不回待命城、不放行原生：没有目标就原地 Hold，下一帧继续轮转，
        ///   或等状态机判招满后切 `ReturnHome` 返航交付。
        /// </summary>
        private static AiDirective DirectRecruit(MobileParty mp, SquireInfo info)
        {
            bool taken = TryAutoRecruit(mp, info);

            Settlement hold = _recruitHoldGoal;
            if (hold != null)
            {
                SetAiTrace(mp, "募兵留宿 -> " + (hold.Name?.ToString() ?? "?"));
                return new AiDirective(AiBehavior.Hold, null, mp.Position);
            }
            if (taken)
            {
                Settlement goal = _recruitMoveGoal;
                if (goal != null)
                {
                    SetAiTrace(mp, "募兵赶路 -> " + (goal.Name?.ToString() ?? "?"));
                    return new AiDirective(AiBehavior.GoToSettlement, goal.Party, SettlementApproachPoint(mp, goal));
                }
            }
            // 没有目标：只可能是「已招满等返航」「暂无合法村（等下一帧轮转）」或本帧异常
            // ⇒ 原地等，绝不推回待命锚点、也绝不放行原生
            SetAiTrace(mp, "募兵待命（原地，不回首城）");
            return new AiDirective(AiBehavior.Hold, null, mp.Position);
        }

        /// <summary>
        /// ④ 分派：`Harass` → 避战/打弱敌/区域内游走；`Assassinate` → 转 `DirectAssassinate`；
        /// 其余（`Patrol` / `Idle` / 以及任何没被前面截住的 mode）→ 避战龟缩 / 打弱敌 / 放行原生巡逻 / 游走。
        /// ⚠️ 返回 null = 放行给链尾原生逻辑（不是"什么都不做"）。
        /// </summary>
        private static AiDirective DispatchByMode(MobileParty mp, SquireInfo info, SquirePartyMode mode, ModeIntelligence intel)
        {
            // 【指令招募·独立分派】不再掉进下面的 Patrol/Idle 默认段。
            //   正常路径已在 DirectIndependentParty 的情报层之前拦下；这里保留同一条出口做结构兜底。
            if (mode == SquirePartyMode.Recruit) return DirectRecruit(mp, info);

            if (mode == SquirePartyMode.Harass)
            {
                // 袭扰：避战锁定优先拉开(只逃不打)；安全后弱敌进攻；无敌军在目标区域机动搜索
                if (intel.Avoid)
                {
                    CampaignVec2? away = PointAwayFromNearestEnemy(mp);
                    if (away.HasValue) { SetAiTrace(mp, "袭扰避战拉开(锁定)"); return new AiDirective(AiBehavior.FleeToPoint, null, away.Value); }
                }
                if (intel.WeakTarget != null)
                    return new AiDirective(AiBehavior.EngageParty, intel.WeakTarget.Party, CampaignVec2.Zero);
                return new AiDirective(AiBehavior.GoToPoint, null, PickTerritoryWanderPoint(mp, info, intel.RoamHome, EnemyFortRoamRadius));
            }

            if (mode == SquirePartyMode.Assassinate)
            {
                AiDirective assa = DirectAssassinate(mp, info);
                if (assa != null) return assa;
                // 返回null=任务已终结并切回Follow，本帧放行原生
                SetAiTrace(mp, "斩首任务终结(放行原生)");
                return null;
            }

            // Patrol / Idle：避战锁定时龟缩锚点城(无锚点则就近非敌对城)，锁定中不接战；安全后弱敌优先进攻，无敌在领地内锁点游走
            if (intel.Avoid)
            {
                Settlement fort = intel.RoamHome ?? FindNearestNonHostileFort(mp);
                if (fort != null)
                {
                    SetAiTrace(mp, "避战龟缩(锁定)->" + (fort.Name?.ToString() ?? "?"));
                    return new AiDirective(AiBehavior.GoToSettlement, fort.Party, SettlementApproachPoint(mp, fort));
                }
            }
            if (intel.WeakTarget != null)
                return new AiDirective(AiBehavior.EngageParty, intel.WeakTarget.Party, CampaignVec2.Zero);
            // 领地内无敌可打：放行原生，由原生执行"围绕选中大型定居点巡逻"。
            // 巡逻指令本身已由 ApplyModeOrder 的 Patrol 分支下发：mp.SetMovePatrolAroundSettlement(target, …)。
            // ⚠️ 这里绝不能再返回 PatrolAroundPoint —— 那会覆盖掉原生的巡逻状态，且该行为需要原生
            // AIBehaviorData(settlement,…) 上下文配合，我们只从 GetBehaviors 返回"行为名+坐标"给不了 → 部队原地不动。
            // 索敌范围（领地圆集）只用于上面判断"圈内有没有敌人可打"，与巡逻范围无关。
            Settlement patrolHome = intel.RoamHome ?? FindNearestNonHostileFort(mp);
            if (patrolHome != null)
            {
                SetAiTrace(mp, "原生巡逻->" + (patrolHome.Name?.ToString() ?? "?"));
                return null;
            }
            return new AiDirective(AiBehavior.GoToPoint, null, PickTerritoryWanderPoint(mp, info, intel.RoamHome, null));
        }

        // —— 击溃重建后返航（Returning）：**强制避敌已停用** ——
        // 原实现（5 格进 / 10 格出的滞回避敌 + 两个地理辅助）整份存档 ⇒ `_废弃功能\09_返航强制避敌_已停用.cs`。
        // 现在返航并入 `SquireFollowAiPatch` 的跟随分支：回程目标就是玩家身边，
        // 途中避不避交给原生（`MeritMobilePartyAIModel.ShouldConsiderAvoiding` + 抄来的 Flee 算法）。


        // —— 斩首行动 ——
        /// <summary>
        /// 斩首每帧决策：城外带队→全图Engage；龟缩城内→城外机动打周边；已被本队俘虏→切跟随返程交付；
        /// 目标死亡/被他人俘虏→任务终结回跟随。返回null表示任务终结放行原生。
        /// </summary>
        private static AiDirective DirectAssassinate(MobileParty mp, SquireInfo info)
        {
            Hero target = info.TargetHero;
            // AliveHeroes查不到=已死亡；任务终结
            if (target == null) { EndAssassinate(info); return null; }

            // 已被本队俘虏进侍从俘虏栏 → 斩首成功，切跟随回玩家身边（到身边由CheckAssassinateReports交付+开对话）
            if (mp.PrisonRoster != null && mp.PrisonRoster.Contains(target.CharacterObject))
            {
                BeginAssassinateReturn(info, target);
                return new AiDirective(AiBehavior.GoToPoint, null, GetFollowTarget(mp));
            }

            // 目标是囚犯但不在本队（被他人俘虏）→ 无法夺取，任务终结
            if (target.IsPrisoner) { EndAssassinate(info); return null; }

            MobileParty tp = target.PartyBelongedTo;
            // 目标在城外带队（部队活跃 且 当前不驻留任何定居点）：全图追踪接战。
            // 关键：领主龟缩城内时其 MobileParty 仍 IsActive，只是 CurrentSettlement 非空；
            // 这种情况绝不能 EngageParty，否则会一直盯着墙内部队、堵在门口永远接不上战，必须落到城内袭扰分支。
            if (tp != null && tp.IsActive && tp != mp && tp.CurrentSettlement == null)
            {
                return new AiDirective(AiBehavior.EngageParty, tp.Party, CampaignVec2.Zero);
            }

            // 目标龟缩城内：优先取其部队驻留城(CurrentSettlement)，其次英雄本人StayingInSettlement。
            // 以该城+附属村为袭扰区：周边弱敌先打、强敌拉开，无敌时在城外巡逻点机动等其露头（不堵城门）。
            // 一旦目标出城(CurrentSettlement变null)，下一帧自动回到上面的EngageParty全图追击。
            Settlement fort = (tp != null && tp.CurrentSettlement != null)
                ? tp.CurrentSettlement
                : target.StayingInSettlement;
            if (fort != null)
            {
                EvaluateLocalThreat(mp, EnemyFortRoamRadius, out bool strong, out MobileParty weak,
                    out _, out _, out _, out _);
                if (weak != null) return new AiDirective(AiBehavior.EngageParty, weak.Party, CampaignVec2.Zero);
                if (strong)
                {
                    CampaignVec2? away = PointAwayFromNearestEnemy(mp);
                    if (away.HasValue) return new AiDirective(AiBehavior.FleeToPoint, null, away.Value);
                }
                return new AiDirective(AiBehavior.GoToPoint, null, PickTerritoryWanderPoint(mp, info, fort, EnemyFortRoamRadius));
            }

            // 过渡帧（刚脱身/无部队无定居点）：原地等待下一帧重判
            return new AiDirective(AiBehavior.GoToPoint, null, mp.Position);
        }

        /// <summary>斩首成功：标记待汇报交付，切回跟随模式回到玩家身边</summary>
        private static void BeginAssassinateReturn(SquireInfo info, Hero target)
        {
            if (info.NeedAssassinateReport) return;
            info.NeedAssassinateReport = true;
            info.AssassinateTargetName = target.Name?.ToString() ?? info.AssassinateTargetName;
            info.PartyMode = SquirePartyMode.ReturnHome;
            MeritDebug.Log("侍从斩首", string.Format("已生擒{0}，切跟随返程交付玩家", info.AssassinateTargetName));
        }

        /// <summary>斩首任务终结（目标死亡/被他人俘）：清目标、回跟随，不汇报</summary>
        private static void EndAssassinate(SquireInfo info)
        {
            info.TargetHeroId = null;
            info.NeedAssassinateReport = false;
            info.PartyMode = SquirePartyMode.ReturnHome;
        }

        /// <summary>斩首返程到玩家身边、开汇报对话前：把目标领主从侍从俘虏栏转到玩家俘虏栏</summary>
        public static void DeliverAssassinationPrisoner(MobileParty mp, SquireInfo info)
        {
            try
            {
                if (mp?.PrisonRoster == null || MobileParty.MainParty?.PrisonRoster == null) return;
                if (string.IsNullOrEmpty(info.TargetHeroId)) return;
                Hero t = Campaign.Current.AliveHeroes.FirstOrDefault(h => h != null && h.StringId == info.TargetHeroId);
                if (t == null) return;
                CharacterObject co = t.CharacterObject;
                if (mp.PrisonRoster.Contains(co))
                {
                    mp.PrisonRoster.RemoveTroop(co, 1);
                    MobileParty.MainParty.PrisonRoster.AddToCounts(co, 1, false);
                    MeritDebug.Log("侍从斩首", string.Format("已将{0}交付玩家俘虏栏", t.Name));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("DeliverAssassinationPrisoner异常", ex); }
        }

        /// <summary>巡逻实体锚点：城镇/城堡用城门外GatePosition（可达），村庄用其陆地坐标</summary>
        private static CampaignVec2 SettlementAnchor(Settlement s)
        {
            if (s == null) return new CampaignVec2(Vec2.Zero, true);
            if (s.IsTown || s.IsCastle) return s.GatePosition;
            return s.Position;
        }

        /// <summary>领地圆：圆心 + 半径（多圆并集构成寻敌/巡逻领地）</summary>
        internal struct TerritoryCircle
        {
            public Vec2 Center;
            public float Radius;
            public TerritoryCircle(Vec2 center, float radius) { Center = center; Radius = radius; }
        }

        /// <summary>构建领地圆集：主城/城堡一个圆 + 每个附属村庄各一个圆。
        /// 只列大型定居点（城镇/城堡）——传入的 home 本身即由调用方保证是 IsTown/IsCastle。</summary>
        internal static List<TerritoryCircle> BuildTerritoryCircles(Settlement home)
        {
            if (home == null) return new List<TerritoryCircle>();
            // ⭐【性能】本方法原先**每次决策都重建**一遍（每帧路径上），而领地圆集只在
            //   定居点易主 / 附属村变化时才变。缓存 60 游戏秒，命中即复用（调用方只读，不修改返回的 List）。
            int villageCount = (home.BoundVillages != null) ? home.BoundVillages.Count : 0;
            if (_circleCache != null && _circleCacheHomeId == home.StringId
                && _circleCacheVillages == villageCount
                && (CampaignTime.Now - _circleCacheTime).ToSeconds < 60f)
                return _circleCache;

            var circles = new List<TerritoryCircle>();
            circles.Add(new TerritoryCircle(SettlementAnchor(home).ToVec2(), FortCircleRadius));
            if (home.BoundVillages != null)
            {
                foreach (Village v in home.BoundVillages)
                {
                    if (v?.Settlement == null) continue;
                    circles.Add(new TerritoryCircle(v.Settlement.Position.ToVec2(), VillageCircleRadius));
                }
            }
            _circleCache = circles;
            _circleCacheHomeId = home.StringId;
            _circleCacheVillages = villageCount;
            _circleCacheTime = CampaignTime.Now;
            return circles;
        }

        private static List<TerritoryCircle> _circleCache;
        private static string _circleCacheHomeId;
        private static int _circleCacheVillages;
        private static CampaignTime _circleCacheTime;

        /// <summary>点是否落在领地圆集内（mul 用于放大：追击判定用 ChaseExitMul=1.5）</summary>
        internal static bool IsInsideTerritory(Vec2 p, List<TerritoryCircle> circles, float mul = 1f)
        {
            if (circles == null || circles.Count == 0) return false;
            for (int i = 0; i < circles.Count; i++)
            {
                float r = circles[i].Radius * mul;
                if (p.DistanceSquared(circles[i].Center) <= r * r) return true;
            }
            return false;
        }

        /// <summary>领地半径：以锚点为中心覆盖到最远附属村，再加边距，夹在[12,60]；无附属村给基本巡逻圈</summary>
        private static float GetTerritoryRadius(Settlement home, Vec2 center)
        {
            float farthestSq = 0f;
            if (home != null && home.BoundVillages != null)
            {
                foreach (Village v in home.BoundVillages)
                {
                    if (v?.Settlement == null) continue;
                    float dSq = (v.Settlement.Position.ToVec2() - center).LengthSquared;
                    if (dSq > farthestSq) farthestSq = dSq;
                }
            }
            float r = (float)Math.Sqrt(farthestSq) + TerritoryMargin;
            if (r < TerritoryMinRadius) r = TerritoryMinRadius;
            if (r > TerritoryMaxRadius) r = TerritoryMaxRadius;
            return r;
        }

        /// <summary>巡逻游走半径（供原生 MobilePartyAIModel.GetPatrolRadius 使用）：
        /// 以主城/城堡锚点为中心、覆盖全部附属村的等效单圆半径。
        /// 领地圆集(多圆并集)仍专用于索敌与追击判定；本方法只把「巡逻游走范围」折算成一个半径，
        /// 交给原生 GetLandPatrolBehavior / GetNavalPatrolBehavior 去选点与锁点。</summary>
        internal static float GetPatrolTerritoryRadius(Settlement home)
        {
            if (home == null) return 0f;
            return GetTerritoryRadius(home, SettlementAnchor(home).ToVec2());
        }

        /// <summary>领地/区域内锁坐标游走：取一个可达点并锁定，抵达或超时才换，绝不每帧重抽（治摇摆抽搐）。
        /// fixedRadius=null 按己方领地半径；传值=袭扰/斩首在敌方城周边固定半径。
        /// circles 非空时改用【领地圆集】：随机挑一个圆（主城圆或某个附属村圆）在该圆内取点 —— 这是巡逻的正式口径，
        /// 取代原先"围绕主城锚点的大圆环带"（那种取法会让部队跑在城与村之间的空地上）。</summary>
        private static CampaignVec2 PickTerritoryWanderPoint(MobileParty mp, SquireInfo info, Settlement home, float? fixedRadius,
            List<TerritoryCircle> circles = null)
        {
            CampaignVec2 fallback = mp.Position;
            if (home == null) return fallback;
            CampaignVec2 center = SettlementAnchor(home);
            Vec2 c = center.ToVec2();
            float outer = fixedRadius ?? GetTerritoryRadius(home, c);
            float inner = outer * 0.35f;
            string key = mp.StringId;
            float arriveR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * 0.6f;
            float arriveSq = arriveR * arriveR;
            double nowDay = CampaignTime.Now.ToDays;

            bool needNew;
            CampaignVec2 cur;
            if (!_wanderPoint.TryGetValue(key, out cur))
            {
                needNew = true;
            }
            else
            {
                bool closeEnough = mp.Position.DistanceSquared(cur.ToVec2()) <= arriveSq;
                bool timedOut = _wanderLockDay.TryGetValue(key, out double ld) && nowDay - ld > WanderPointTimeoutDays;
                needNew = closeEnough || timedOut;
            }
            if (needNew)
            {
                CampaignVec2 rp;
                if (circles != null && circles.Count > 0)
                {
                    // 领地圆集：随机挑一个圆，在该圆内取可达点（取不到就用圆心兜底）
                    int idx = MBRandom.RandomInt(0, circles.Count);
                    if (idx >= circles.Count) idx = circles.Count - 1;
                    Vec2 cc = circles[idx].Center;
                    float cr = circles[idx].Radius;
                    CampaignVec2 ringCenter = new CampaignVec2(cc, true);
                    rp = TryReachableRing(ringCenter, cr, 0f);
                    if (!rp.IsNonZero() || rp.ToVec2().DistanceSquared(cc) < 1f) rp = ringCenter;
                }
                else
                {
                    rp = TryReachableRing(center, outer, inner);
                    // 环带取不到可达点 → 缩小到内圈再试一次
                    if (!rp.IsNonZero() || rp.ToVec2().DistanceSquared(c) < 1f)
                        rp = TryReachableRing(center, outer * 0.5f, 0f);
                }
                cur = rp.IsNonZero() ? rp : center;
                _wanderPoint[key] = cur;
                _wanderLockDay[key] = nowDay;
                MeritDebug.Log("侍从AI", string.Format("巡逻锁点 {0} -> {1}",
                    circles != null && circles.Count > 0 ? "领地圆集" : string.Format("outer={0:F1}/inner={1:F1}", outer, inner),
                    cur.ToVec2()));
            }
            return cur;
        }

        /// <summary>在中心[inner,outer]环带内取寻路可达点；异常安全返回中心</summary>
        private static CampaignVec2 TryReachableRing(CampaignVec2 center, float outer, float inner)
        {
            try
            {
                return NavigationHelper.FindReachablePointAroundPosition(
                    center, MobileParty.NavigationType.All, outer, inner, true);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TryReachableRing异常", ex);
                return center;
            }
        }

        /// <summary>是否为不可在野外交战的目标（对齐原生 MobileParty.FindNextLocatable 的排除规则）：
        /// 藏身处首领队(IsBanditBossParty)、当前驻在藏身处的队、或驻在据点里且既非驻军也非领主带队的队。
        /// 这些队伍不会出来野战，把它们当目标只会让侍从冲到据点(尤其藏身处)门口钉住不动。</summary>
        private static bool IsStationaryNonEngageable(MobileParty o)
        {
            if (o == null) return true;
            if (o.IsBanditBossParty) return true;
            Settlement cs = o.CurrentSettlement;
            if (cs != null)
            {
                if (cs.IsHideout) return true;
                if (!o.IsGarrison && !o.IsLordParty) return true;
            }
            return false;
        }

        /// <summary>评估参战半径内敌情：strongThreat=敌军总兵力≥我方1.5倍；weakTarget=可战胜(单支&lt;1.5倍)中最近一支</summary>
        /// <summary>统计半径内可交战敌队(排除村民/商队/民兵/藏深处驻守队)的健康兵力：最强单支、累计、队数</summary>
        /// <summary>【募兵避敌】日志用短名</summary>
        private static string RecruitPartyLabel(MobileParty mp)
        {
            try
            {
                if (mp == null) return "?";
                if (mp.LeaderHero != null && mp.LeaderHero.Name != null) return mp.LeaderHero.Name.ToString();
                return mp.StringId;
            }
            catch { return "?"; }
        }

        /// <summary>
        /// 【募兵避敌】返回本帧应撤离到的点；不需要撤离返回 null（调用方继续赶路招兵）。
        ///
        /// 【口径】刻意比 Raid 更保守 —— 募兵的目的是「把人带回来」，宁可多绕路也不打：
        ///   · 扫描半径 = 原生参战半径（**逃离中 ×1.5**，与 Raid 同款滞回做法）；
        ///   · 半径内**敌军合计健康兵力 ≥ 我方健康兵力 × `RecruitFleeStrengthRatio`(0.8)** 即撤离；
        ///   · 已在撤离中时，要降到 `RecruitCalmStrengthRatio`(0.5) 以下才恢复赶路（双阈值防边界横跳）；
        ///   · 敌人扫描复用 `CountHostileInRadius`（已排除村民 / 商队 / 民兵 / 驻守队，且只算敌对阵营）。
        ///
        /// ⚠️ **必须由 `DirectIndependentParty` 在 `TryAutoRecruit` 之前调用**：募兵期间
        ///   `MobilePartyAi.GetBehaviors` 被我们整体接管（`SquireFollowPatches.cs` 里那个 Prefix），
        ///   原生避战**没有机会介入** —— 这里是唯一能救它的地方。
        /// </summary>
        public static CampaignVec2? EvaluateRecruitFleePoint(MobileParty mp)
        {
            if (mp == null || mp.MapFaction == null) return null;
            try
            {
                bool wasFleeing = _recruitFleeing.TryGetValue(mp, out bool f0) && f0;
                // ⚠️ 触发与解除**必须用同一个半径**：以前解除用 1.5 倍半径，敌人在两圈之间时
                //   会「拉开 → 解除 → 拉开」每帧横跳，等于原地没跑（日志里成对刷屏）。
                float detectR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * 1.5f;

                int strongest, total, parties;
                CountHostileInRadius(mp, detectR, out strongest, out total, out parties);

                int my = Math.Max(1, mp.Party.NumberOfHealthyMembers);
                float ratio = wasFleeing ? RecruitCalmStrengthRatio : RecruitFleeStrengthRatio;
                bool shouldFlee = total > 0 && total >= my * ratio;

                if (!shouldFlee)
                {
                    if (wasFleeing && _recruitFleeing.Remove(mp))
                        MeritDebug.Log("募兵", string.Format(
                            "[募兵] 避敌解除：{0} 恢复赶路（{1:F1} 格内敌军 {2} 人 < 我方 {3} × {4}）",
                            RecruitPartyLabel(mp), detectR, total, my, ratio));
                    return null;
                }

                bool entering = !wasFleeing;
                _recruitFleeing[mp] = true;

                CampaignVec2? away = PointAwayFromNearestEnemy(mp);
                if (!away.HasValue) return null;

                if (entering)
                    MeritDebug.Log("募兵", string.Format(
                        "[募兵] 避敌拉开：{0}（{1:F1} 格内敌军合计 {2} 人 / {3} 队，最强单支 {4}，我方 {5} 人，阈值 ×{6}）",
                        RecruitPartyLabel(mp), detectR, total, parties, strongest, my, ratio));

                return away;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EvaluateRecruitFleePoint异常", ex);
                return null;
            }
        }

        private static void CountHostileInRadius(MobileParty mp, float radius, out int strongest, out int total, out int parties)
        {
            strongest = 0; total = 0; parties = 0;
            if (mp?.MapFaction == null) return;
            float rSq = radius * radius;
            Vec2 pos = mp.Position.ToVec2();
            foreach (MobileParty o in MobileParty.All)
            {
                if (o == null || o == mp || !o.IsActive || o.MapFaction == null) continue;
                if (!mp.MapFaction.IsAtWarWith(o.MapFaction)) continue;
                if (o.IsVillager || o.IsCaravan || o.IsMilitia) continue;
                if (o.ShouldBeIgnored) continue; // 任务队伍（原生 IgnoreForHours）不当威胁
                if (IsStationaryNonEngageable(o)) continue;
                int oc = o.Party.NumberOfHealthyMembers;
                if (oc <= 0) continue;
                if (pos.DistanceSquared(o.Position.ToVec2()) > rSq) continue;
                parties++; total += oc; if (oc > strongest) strongest = oc;
            }
        }

        /// <summary>巡逻/空闲/袭扰避战滞回：未锁定时由贴身圈强敌 strongNow 触发；锁定后扩大到 R×2、威胁降到平静线以下才解除。
        /// 返回当前是否应处于避战态；锁定期间调用方只规避、不得 Engage，避免“回城/接敌”相反指令在边界互抢造成卡门。</summary>
        private static bool AvoidLockTick(MobileParty mp, bool strongNow)
        {
            if (mp == null) return false;
            bool was = _avoiding.TryGetValue(mp, out bool a) && a;
            if (!was)
            {
                if (strongNow) { _avoiding[mp] = true; return true; }
                return false;
            }
            float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * ThreatRadiusMul;
            // 解除与触发同口径(参战半径×ThreatRadiusMul)；靠触发1.5/解除1.0兵力双阈值防边界横跳
            CountHostileInRadius(mp, joinR, out int strongest, out int total, out int parties);
            int my = Math.Max(1, mp.Party.NumberOfHealthyMembers);
            bool stillThreat = strongest > my * RaidCalmStrengthRatio
                               || (parties >= SwarmMinParties && total >= my * SwarmRatio);
            if (stillThreat) return true;
            _avoiding.Remove(mp);
            return false;
        }

        #region 领地清剿强锁定
        /// <summary>强锁定阈值：同一支部队被「清剿未接管」打断这么多次后锁死</summary>
        private const int ChaseLockBreakThreshold = 3;
        /// <summary>强锁定最长持续时间（游戏天）：追不上就放弃，避免无限追</summary>
        private const double ChaseLockMaxDays = 0.5;

        /// <summary>取当前强锁定目标；内含两种自动解除：「目标已被打败」与「追不上超时 0.5 天」。
        /// 返回非 null 表示应由我们完全接管追击该目标，且可突破领地限制、不依赖原生评分。</summary>
        public static MobileParty GetChaseLockTarget(SquireInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.ChaseLockTargetId)) return null;
            try
            {
                MobileParty target = Campaign.Current?.CampaignObjectManager?.Find<MobileParty>(info.ChaseLockTargetId);
                if (target == null || !target.IsActive)
                {
                    MeritDebug.LogPermanent("侍从清剿", "锁定目标已被打败，解除强锁定");
                    ClearChaseLock(info);
                    return null;
                }
                if (CampaignTime.Now.ToDays - info.ChaseLockStartDay > ChaseLockMaxDays)
                {
                    MeritDebug.LogPermanent("侍从清剿", string.Format("锁定{0}超过{1}天仍未结束，判定追不上，解除强锁定",
                        target.Name?.ToString() ?? "?", ChaseLockMaxDays));
                    ClearChaseLock(info);
                    return null;
                }
                return target;
            }
            catch (Exception ex) { MeritModSubModule.LogError("GetChaseLockTarget异常", ex); return null; }
        }

        /// <summary>登记一次「清剿成功接管」：同一目标保持计数（仍在追同一支部队），换目标则重开计数。</summary>
        public static void NoteChaseProgress(SquireInfo info, MobileParty weakTarget)
        {
            if (info == null || weakTarget == null || string.IsNullOrEmpty(weakTarget.StringId)) return;
            if (info.ChaseLastTargetId != weakTarget.StringId)
            {
                info.ChaseLastTargetId = weakTarget.StringId;
                info.ChaseBreakCount = 0;
            }
        }

        /// <summary>登记一次「清剿未能接管」（目标跑出领地 / 领地内已无弱敌 / 原生抢走了决策）。
        /// 同一支部队累计达到 ChaseLockBreakThreshold 次即转入强锁定。</summary>
        public static void NoteChaseBreak(SquireInfo info)
        {
            if (info == null) return;
            try
            {
                info.ChaseBreakCount++;
                if (info.ChaseBreakCount >= ChaseLockBreakThreshold && !string.IsNullOrEmpty(info.ChaseLastTargetId))
                {
                    info.ChaseLockTargetId = info.ChaseLastTargetId;
                    info.ChaseLockStartDay = CampaignTime.Now.ToDays;
                    MeritDebug.LogPermanent("侍从清剿", string.Format(
                        "同一目标被中断{0}次，转入强锁定（突破领地，直到打败才停）", info.ChaseBreakCount));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("NoteChaseBreak异常", ex); }
        }

        /// <summary>解除强锁定（目标被击败 / 追不上超时）。</summary>
        private static void ClearChaseLock(SquireInfo info)
        {
            if (info == null) return;
            info.ChaseLockTargetId = null;
            info.ChaseLockStartDay = 0;
            info.ChaseLastTargetId = null;
            info.ChaseBreakCount = 0;
        }
        #endregion

        /// <summary>领地圆集内的可打弱敌 —— 供原生 AI 模型在「原生评分不足以夺权」时主动出击，
        /// 实现「有敌军→战斗，没敌军→原生巡逻」：本方法返回非 null 即表示该出击。
        /// 复用既有 EvaluateLocalThreat 的强弱口径（目标兵力 ≤ 我 × RaidFleeStrengthRatio），
        /// 索敌范围为领地圆集（主城/城堡 + 各附属村庄）；侧翼有强敌时返回 null，不主动挑事。</summary>
        public static MobileParty FindTerritoryWeakTarget(MobileParty mp)
        {
            if (mp == null) return null;
            try
            {
                if (mp.MapEvent != null || mp.SiegeEvent != null) return null;
                SquireInfo info = GetInfo(mp);
                if (info == null) return null;
                // 只在巡逻/空闲模式下清剿：Raid/Harass/Assassinate 各有自己的任务目标
                // （劫掠村庄/袭扰敌境/斩首），若被清剿夺权会打断任务流程。
                if (info.PartyMode != SquirePartyMode.Patrol && info.PartyMode != SquirePartyMode.Idle)
                    return null;
                Settlement home = info.TargetSettlement;
                if (home == null) home = FindIdleHome(mp, refresh: false);   // 空闲侍从用固定待命锚点
                if (home == null) return null;

                List<TerritoryCircle> circles = BuildTerritoryCircles(home);
                EvaluateLocalThreat(mp, EnemyFortRoamRadius, out bool strong, out MobileParty weak,
                    out int _, out int _, out int _, out int _, circles);
                if (strong) return null;      // 有强敌在侧，交给原生避战，不主动挑事
                return weak;
            }
            catch (Exception ex) { MeritModSubModule.LogError("FindTerritoryWeakTarget异常", ex); return null; }
        }

        private static void EvaluateLocalThreat(MobileParty mp, float radius, out bool strongThreat, out MobileParty weakTarget,
            out int dbgMy, out int dbgTotal, out int dbgParties, out int dbgStrongest,
            List<TerritoryCircle> searchCircles = null)
        {
            strongThreat = false;
            weakTarget = null;
            dbgMy = 0; dbgTotal = 0; dbgParties = 0; dbgStrongest = 0;
            if (mp == null || mp.MapFaction == null) return;
            float rSq = radius * radius;
            // 强敌威胁圈=原生可参战(遭遇加入)半径×ThreatRadiusMul：进入此圈的强敌才触发龟缩，圈外大队不影响积极清剿
            float threatR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * ThreatRadiusMul;
            float threatRSq = threatR * threatR;
            // 一律按健康兵员对比战力（不含伤兵）
            int my = Math.Max(1, mp.Party.NumberOfHealthyMembers);
            int threatTotal = 0;     // 贴身圈内敌军健康累计
            int threatParties = 0;   // 贴身圈内敌军队数
            int strongestThreat = 0; // 贴身圈内最强单支健康兵力
            float weakBestSq = float.MaxValue;
            Vec2 pos = mp.Position.ToVec2();
            foreach (MobileParty o in MobileParty.All)
            {
                if (o == null || o == mp || !o.IsActive) continue;
                if (o.MapFaction == null) continue;
                // ⭐【性能】便宜的判定先跑：全场队伍里绝大多数既不在领地圆集、也不在贴身威胁圈，
                //   先用位置筛掉它们，别为它们付 IsAtWarWith / ShouldBeIgnored / NumberOfHealthyMembers 的钱。
                //   （语义与旧顺序逐条等价：inSearchRange 只由几何决定，后面的判定不影响它）
                Vec2 oPos = o.Position.ToVec2();
                float dSq = pos.DistanceSquared(oPos);
                bool inSearchRange = (searchCircles != null && searchCircles.Count > 0)
                    ? IsInsideTerritory(oPos, searchCircles, 1f)
                    : (dSq <= rSq);
                if (!inSearchRange) continue;
                if (!mp.MapFaction.IsAtWarWith(o.MapFaction)) continue;
                if (o.IsVillager || o.IsCaravan || o.IsMilitia) continue; // 村民/商队/民兵不算战斗目标
                if (o.ShouldBeIgnored) continue; // 任务队伍被原生标记忽略 ⇒ 不当战斗目标
                if (IsStationaryNonEngageable(o)) continue; // 藏身处驻守队/驻点不出来的队不当野外目标
                int oc = o.Party.NumberOfHealthyMembers;
                if (oc <= 0) continue;
                // 整个清剿圈(领地)内找最近的可打弱敌 -> 积极清剿
                if (oc <= my * RaidFleeStrengthRatio && dSq < weakBestSq)
                { weakBestSq = dSq; weakTarget = o; }
                // 仅贴身威胁圈内累计强敌
                if (dSq <= threatRSq)
                {
                    threatTotal += oc;
                    threatParties++;
                    if (oc > strongestThreat) strongestThreat = oc;
                }
            }
            // 龟缩口径：贴身圈内有单支打不过(>1.5倍)，或贴身被多支包围(>=3支且累计>=3倍)；圈外敌军不算强敌
            bool singleStrong = strongestThreat > my * RaidFleeStrengthRatio;
            bool swarmed = threatParties >= SwarmMinParties && threatTotal >= my * SwarmRatio;
            strongThreat = singleStrong || swarmed;
            dbgMy = my; dbgTotal = threatTotal; dbgParties = threatParties; dbgStrongest = strongestThreat;
        }

        /// <summary>背向最近敌军的撤离点（袭扰遇强敌拉开距离用）</summary>
        private static CampaignVec2? PointAwayFromNearestEnemy(MobileParty mp)
        {
            if (mp?.MapFaction == null) return null;
            float r = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
            MobileParty nearest = null;
            float nd = float.MaxValue;
            Vec2 pos = mp.Position.ToVec2();
            foreach (MobileParty o in MobileParty.All)
            {
                if (o == null || o == mp || !o.IsActive || o.MapFaction == null) continue;
                if (!mp.MapFaction.IsAtWarWith(o.MapFaction)) continue;
                if (o.IsVillager || o.IsCaravan || o.IsMilitia) continue;
                if (o.ShouldBeIgnored) continue; // 任务队伍被原生标记忽略 ⇒ 不作撤离参照
                if (IsStationaryNonEngageable(o)) continue; // 撤离方向也不以藏身处驻守队为参照
                float dSq = pos.DistanceSquared(o.Position.ToVec2());
                if (dSq < nd) { nd = dSq; nearest = o; }
            }
            if (nearest == null) return null;
            Vec2 dir = (pos - nearest.Position.ToVec2()).Normalized();
            if (dir.LengthSquared < 1e-6f) dir = new Vec2(1f, 0f);
            return new CampaignVec2(pos + dir * r * 2f, !mp.IsCurrentlyAtSea);
        }

        /// <summary>找距部队最近的非敌对（不交战）城镇/城堡，用于卖俘虏/龟缩</summary>
        public static Settlement FindNearestNonHostileFort(MobileParty mp)
        {
            if (mp == null) return null;
            Settlement best = null;
            float bd = float.MaxValue;
            IFaction mf = mp.MapFaction;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || !(s.IsTown || s.IsCastle)) continue;
                if (mf != null && s.MapFaction != null && mf.IsAtWarWith(s.MapFaction)) continue;
                float d = mp.Position.DistanceSquared(s.Position);
                if (d < bd) { bd = d; best = s; }
            }
            return best;
        }

        // —— 俘虏上交 ——
        private static bool ShouldDumpPrisoners(MobileParty mp)
        {
            if (mp?.PrisonRoster == null) return false;
            int lim = mp.Party.PrisonerSizeLimit;
            if (lim <= 0) return false;
            return mp.PrisonRoster.TotalManCount > (int)(lim * DumpPrisonerRatio);
        }

        /// <summary>把部队俘虏全部转入定居点监狱（AI部队无交易界面，走"上交清空"，无第纳尔收入）</summary>
        private static void DumpPrisoners(MobileParty mp, Settlement fort)
        {
            try
            {
                if (mp.PrisonRoster == null || mp.PrisonRoster.TotalManCount == 0) return;
                if (fort?.Party == null) return;      // 买家（据点）必须存在

                // ① 英雄俘虏必须走原生 TransferPrisonerAction：
                //    直接 AddToCounts 塞进地牢只会搬roster数据，不会更新 Hero.IsPrisoner / CaptorParty
                //    等状态，领主会变成「关在牢里的自由人」。原生样板见 PatrolPartiesCampaignBehavior.cs:558-564。
                //    先收集再转移 —— Apply 会改动 PrisonRoster，不能在遍历中直接调。
                var heroPrisoners = new List<CharacterObject>();
                foreach (TroopRosterElement e in mp.PrisonRoster.GetTroopRoster())
                {
                    if (e.Character != null && e.Character.HeroObject != null) heroPrisoners.Add(e.Character);
                }
                foreach (CharacterObject co in heroPrisoners)
                {
                    try { TransferPrisonerAction.Apply(co, mp.Party, fort.Party); }
                    catch (Exception hex) { MeritModSubModule.LogError("DumpPrisoners英雄转移异常", hex); }
                }

                // ② 其余普通俘虏走原生 SellPrisonersAction（ 维护者确认接受赎金收入）：
                //    SellPrisonersAction.cs:68-84 对 IsMobile 的 seller 取 sellerParty.LeaderHero 作收款人
                //    —— 赎金直接进侍从队长口袋（非移动部队才会归据点）；同时白拿
                //    SkillLevelingManager.OnPrisonerSell 技能经验与 OnPrisonerSold /
                //    OnPrisonerDonatedToSettlement 两个事件。原生样板见 PatrolPartiesCampaignBehavior.cs:565-568。
                int n = mp.PrisonRoster.TotalManCount;
                if (n > 0)
                {
                    SellPrisonersAction.ApplyForAllPrisoners(mp.Party, fort.Party);
                    // 兜底：原生正常会清空 roster，这里只防意外残留
                    if (mp.PrisonRoster.TotalManCount > 0) mp.PrisonRoster.Clear();
                }
                MeritDebug.Log("侍从俘虏", string.Format("{0} 在{1}上交俘虏{2}人(其中英雄{3}名，赎金归自己)",
                    mp.LeaderHero?.Name?.ToString() ?? "?", fort.Name?.ToString() ?? "?", n, heroPrisoners.Count));
            }
            catch (Exception ex) { MeritModSubModule.LogError("DumpPrisoners异常", ex); }
        }

        /// <summary>
        /// 战损整方撤退（所有模式通用，高频Tick调用）：侍从在【非玩家亲战】的坐镇战斗中
        /// 可参战/总兵力&lt;50%时，反射复刻原生 CheckSideRunAway，令其所在整方撤退并标记战后龟缩。
        /// </summary>
        public static void ForceSideRetreatIfMauled()
        {
            MobileParty main = MobileParty.MainParty;
            foreach (SquireInfo info in SquireManager.Squires)
            {
                if (info == null) continue;
                MobileParty mp = SquireFollowBehavior.GetIndependentParty(info);
                if (mp == null || !mp.IsActive) continue;
                if (mp.Army != null) continue; // 在军团里由军团长统一指挥，不单独逼退
                MapEvent ev = mp.MapEvent;
                if (ev == null) continue;
                if (main != null && ev == main.MapEvent) continue;      // 玩家亲自参战的那场不干预
                if (ev.RetreatingSide != BattleSideEnum.None) continue; // 已有一方在撤
                int total = mp.Party.NumberOfAllMembers;
                if (total < MaulMinPartySize) continue;
                int healthy = mp.Party.NumberOfHealthyMembers;
                if ((float)healthy / total >= MaulRetreatRatio) continue;
                try
                {
                    MapEventSide sideData = mp.Party.MapEventSide;
                    if (sideData == null) continue;
                    BattleSideEnum side = sideData.MissionSide;
                    int pursuit = Campaign.Current.Models.CombatSimulationModel.GetPursuitRoundCount(ev);
                    AccessTools.PropertySetter(typeof(MapEvent), "RetreatingSide")?.Invoke(ev, new object[] { side });
                    AccessTools.PropertySetter(typeof(MapEvent), "PursuitRoundNumber")?.Invoke(ev, new object[] { pursuit });
                    info.Retreating = true;
                    Settlement fort = FindNearestNonHostileFort(mp);
                    info.RetreatSettlementId = fort?.StringId;
                    MeritDebug.Log("侍从战损", string.Format(
                        "{0} 可参战{1}/{2}低于{3:P0}，令所部整方撤退，战后龟缩{4}",
                        mp.LeaderHero?.Name?.ToString() ?? "?", healthy, total, MaulRetreatRatio,
                        fort?.Name?.ToString() ?? "最近城"));
                }
                catch (Exception ex) { MeritModSubModule.LogError("ForceSideRetreatIfMauled异常", ex); }
            }
        }
        #endregion

        #region Idle 待命定居点（只选城镇/城堡）
        /// <summary>找距部队最近的非敌对、非藏身处【城镇/城堡】作为 Idle 巡逻/待命锚点</summary>
        public static Settlement FindIdleHome(MobileParty self, bool refresh)
        {
            string key = self?.StringId ?? "";
            if (!refresh && _idleHome.TryGetValue(key, out var cached))
            {
                Settlement cs = Settlement.All.FirstOrDefault(x => x != null && x.StringId == cached);
                if (cs != null) return cs;
            }
            Settlement best = null;
            float bestD = float.MaxValue;
            try
            {
                IFaction playerFaction = Clan.PlayerClan?.MapFaction;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || s.IsHideout) continue;
                    if (!(s.IsTown || s.IsCastle)) continue; // 只在大型定居点周边待命
                    if (playerFaction != null && s.MapFaction != null && playerFaction.IsAtWarWith(s.MapFaction)) continue;
                    float d = s.Position.DistanceSquared(self.Position);
                    if (d < bestD) { bestD = d; best = s; }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("FindIdleHome异常", ex); }
            if (best != null) _idleHome[key] = best.StringId;
            return best;
        }
        #endregion

        /// <summary>调度台只读快照：只读运行时缓存与敌军原始量，不执行避敌/选锚点决策。</summary>
        public static string GetCommandSnapshot(MobileParty party)
        {
            if (party == null || !party.IsActive) return "当前没有独立部队";
            try
            {
                SquireInfo info = GetInfo(party);
                if (info == null) return "侍从档案不可用";
                bool raid = _raidFleeing.TryGetValue(party, out bool rf) && rf;
                bool avoid = _avoiding.TryGetValue(party, out bool af) && af;
                bool recruit = _recruitFleeing.TryGetValue(party, out bool cf) && cf;
                // 返航强制避敌已停用（`_废弃功能\09`）⇒ 不再有"返航避敌"这个状态可报
                string state = info.Retreating ? "战损撤退" : info.SellingPrisoners ? "运送俘虏" :
                    raid ? "劫掠避敌" : avoid ? "巡逻/袭扰避敌" : recruit ? "募兵避敌" : "未记录避敌状态";
                float radius = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius * ThreatRadiusMul;
                CountHostileInRadius(party, radius, out int strongest, out int total, out int count);
                string position = party.CurrentSettlement != null ? party.CurrentSettlement.Name.ToString() : "野外";
                string target = info.TargetSettlement != null ? info.TargetSettlement.Name.ToString() : "无定居点目标";
                return string.Format("位置：{0}；目标：{1}\n运行状态：{2}\n附近敌军：{3} 队，健康兵力合计 {4}，最强单队 {5}\n扫描半径：{6:F1} 地图单位（敌情快照）",
                    position, target, state, count, total, strongest, radius);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍从调度快照读取失败", ex);
                return "态势读取失败，请查看运行日志";
            }
        }

        #region 家族界面位置文本
        public static string GetLocationText(MobileParty party)
        {
            if (party == null) return "";
            Hero leader = party.LeaderHero;
            if (leader == null || !SquireManager.IsSquire(leader)) return null;
            SquireInfo info = SquireManager.GetSquireByHero(leader);
            SquirePartyMode mode = info?.PartyMode ?? SquirePartyMode.Idle;
            if (info.Retreating)
            {
                Settlement rt = FindSettlement(info.RetreatSettlementId);
                return rt != null ? string.Format("战损撤退至{0}", rt.Name) : "战损撤退中";
            }
            switch (mode)
            {
                case SquirePartyMode.Follow:
                    return "跟随玩家部队";
                case SquirePartyMode.ReturnHome:
                    return "返回玩家身边";
                case SquirePartyMode.Patrol:
                {
                    Settlement t = info.TargetSettlement;
                    return t != null ? string.Format("巡逻于{0}", t.Name) : "巡逻中";
                }
                case SquirePartyMode.Garrison:
                {
                    Settlement t = info.TargetSettlement;
                    return t != null ? string.Format("驻守{0}", t.Name) : "驻守中";
                }
                case SquirePartyMode.Raid:
                {
                    Settlement t = info.TargetSettlement;
                    int remain = info.RaidQueueIds?.Count ?? 0;
                    return t != null ? string.Format("劫掠{0}周边(余{1})", t.Name, remain) : "劫掠中";
                }
                case SquirePartyMode.Harass:
                {
                    Settlement ht = info.TargetSettlement;
                    return ht != null ? string.Format("袭扰{0}周边", ht.Name) : "袭扰中";
                }
                case SquirePartyMode.Assassinate:
                {
                    string tn = info.AssassinateTargetName;
                    if (info.NeedAssassinateReport) return string.Format("押解{0}返回", tn);
                    return string.IsNullOrEmpty(tn) ? "斩首行动中" : string.Format("追杀{0}", tn);
                }
                case SquirePartyMode.Returning:
                    return "返回玩家身边";
                case SquirePartyMode.Recruit:
                    return SquireRecruitPartyService.DescribeModeForSquire(info.HeroStringId);
                default:
                {
                    Settlement home = FindIdleHome(party, refresh: false);
                    return home != null ? string.Format("在{0}待命", home.Name) : "空闲待命";
                }
            }
        }

        /// <summary>家族右侧状态行用的短状态词</summary>
        public static string GetStateShortText(SquireInfo info)
        {
            if (info == null) return "";
            if (info.Retreating) return "撤退";
            switch (info.PartyMode)
            {
                case SquirePartyMode.Follow: return "跟随玩家";
                case SquirePartyMode.ReturnHome: return "返回中";
                case SquirePartyMode.Patrol: return "巡逻";
                case SquirePartyMode.Garrison: return "驻守";
                case SquirePartyMode.Raid: return "劫掠";
                case SquirePartyMode.Harass: return "袭扰";
                case SquirePartyMode.Assassinate: return info.NeedAssassinateReport ? "押解" : "斩首";
                case SquirePartyMode.Returning: return "返回中";
                case SquirePartyMode.Recruit: return "募兵";
                default: return "待命";
            }
        }
        #endregion
    }
}
