using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从部队行为驱动：读档恢复、每小时兜底重下指令、Raid队列推进、任务完成贴近玩家后主动汇报、部队被歼灭时清理。
    /// 具体“该怎么动/编队/去哪个定居点/避战”全部收敛在 SquirePartyBrain；本类只做事件挂载与生命周期。
    /// </summary>
    public class SquireFollowBehavior : CampaignBehaviorBase
    {
        private CampaignTime _lastReportCheck;
        private CampaignTime _lastMaulCheck;
        private static bool _promotionThanksUrgent;

        /// <summary>
        /// 本行为的实例引用，供 `DrivePerFrame` 从 Harmony 补丁里驱动。
        /// ⚠️ 每次开战役/读档都会 `new SquireFollowBehavior()`（`AddBehavior`），所以这里会被刷新；
        ///    `OnSubModuleUnloaded` 里置空。
        /// </summary>
        private static SquireFollowBehavior _instance;

        public SquireFollowBehavior()
        {
            _instance = this;
        }

        /// <summary>卸载/退出时清引用（静态字段跨会话不重置）</summary>
        public static void ClearInstance()
        {
            _instance = null;
        }

        /// <summary>
        /// **每帧驱动入口**（ 修：晋升感谢对话自动不弹的根因就在这）。
        ///
        /// ⚠️⚠️ **绝不能再只挂 `CampaignEvents.TickEvent`** —— 实测它在 v1.4.8 上**从不派发**：
        ///   全项目所有历史 rgl_log 里，本方法独有的日志标记（`下一帧重试` / `已开启…的感谢对话` /
        ///   `返航到位：进入…格参战半径`）**0 命中**，而 `OnTick` 上挂着的是「各类汇报 / 击溃重建 /
        ///   战损撤退 / 晋升感谢」的**唯一驱动源** ⇒ 这一整批功能集体失效（ 维护者报
        ///   「最近几次晋升侍从没有对话」时查出来的）。
        ///   现行改由 `SquireFollowTickPatch`（Postfix `Campaign.Tick()`）驱动：该方法是
        ///   **每帧无条件**被调用的（原生才在内部 `if (_dt > 0)` 分支），所以暂停时也走。
        ///
        /// 注意：`TickEvent` 的注册**保留着**（在部分版本上也许是活的），两条路都调 `OnTick`，
        ///   而 `OnTick` 内部全靠 `CampaignTime` 节流 ⇒ 重复驱动不会重复干活。
        /// </summary>
        public static void DrivePerFrame()
        {
            SquireFollowBehavior inst = _instance;
            if (inst == null) return;
            inst.OnTick(0f);
        }

        /// <summary>主动解散瞬时标记：ApplyForDisbanding 先触发 OnPartyDisbanded 再以 destroyer=null 触发销毁，
        /// 用它在同一同步调用栈内区分“真解散(不重建)”与“突围逃亡(销毁也传null,要重建)”，消费即移除。</summary>
        private static readonly HashSet<string> _disbandedLeaderIds = new HashSet<string>();

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, RefreshAll);
            CampaignEvents.TickEvent.AddNonSerializedListener(this, OnTick);
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, OnMobilePartyDestroyed);
            // 玩家主动解散（独有事件；突围逃亡不触发）——登记后不重建
            CampaignEvents.OnPartyDisbandedEvent.AddNonSerializedListener(this, OnPartyDisbanded);
            // 英雄变逃亡：战后当场突围(自由身)立即重建；获释中途转Fugitive不在此建(等释放事件栈末)
            CampaignEvents.CharacterBecameFugitiveEvent.AddNonSerializedListener(this, OnCharacterBecameFugitive);
            // 侍从被俘释放的瞬间立即重建（抢在原生把逃亡领主塞进定居点/重组部队之前）
            CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this, OnHeroPrisonerReleased);
            // 部队创建：侍从独立带队部队诞生时按等阶自动配船（战帆航海，未装DLC内部自动跳过）
            CampaignEvents.MobilePartyCreated.AddNonSerializedListener(this, OnMobilePartyCreated);
            // 原生建队/总督候选排除侍从：原为 Harmony 补丁，改用官方事件（语义完全等价，见 Hero.cs:1855/1982）
            CampaignEvents.CanHeroLeadPartyEvent.AddNonSerializedListener(this, OnCanHeroLeadParty);
            CampaignEvents.CanBeGovernorOrHavePartyRoleEvent.AddNonSerializedListener(this, OnCanBeGovernorOrHavePartyRole);
            // 军团解散 ⇒ 侍从切回跟随（原生事件，先于成员清空派发）
            CampaignEvents.ArmyDispersed.AddNonSerializedListener(this, OnArmyDispersed);
        }

        public override void SyncData(IDataStore dataStore) { }

        /// <summary>部队创建回调：仅对侍从独立部队自动配船，内部做幂等与DLC守卫</summary>
        private void OnMobilePartyCreated(MobileParty party)
        {
            try { SquireNavalHelper.EnsureShipsForParty(party); }
            catch (Exception ex) { MeritModSubModule.LogError("OnMobilePartyCreated配船异常", ex); }
        }

        /// <summary>
        /// 原生"能否带队"判定回调：未自己带队的侍从不出现在原生建队候选里。
        /// 原为 Harmony Postfix 补丁 Hero.CanLeadParty；改用官方事件后语义完全等价
        /// —— 原生方法体就是 result=true 后派发本事件（Hero.cs:1855）。
        /// </summary>
        private void OnCanHeroLeadParty(Hero hero, ref bool result)
        {
            try
            {
                if (result && hero != null && SquireManager.IsSquire(hero)
                    && !(hero.PartyBelongedTo != null && hero.PartyBelongedTo.LeaderHero == hero))
                    result = false;
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnCanHeroLeadParty异常", ex); }
        }

        /// <summary>
        /// 原生"能否任总督/部队职务/被家族调动"判定回调。
        /// 维护者要求：侍从与原生领主一致 ⇒ 放开这三处候选限制（部队职位 / 总督 / 城镇滞留）。
        /// 事件与回调保留（便于以后按需收紧），此处不再改 result。
        /// </summary>
        private void OnCanBeGovernorOrHavePartyRole(Hero hero, ref bool result)
        {
            // 有意留空：不修改 result ⇒ 原生候选照常包含侍从。
        }

        /// <summary>
        /// 军团解散 ⇒ 军团里的侍从恢复「入军前的模式」（跟随/巡逻/驻守/…原样保留）。
        /// ⚠️ 原生在清空 `Army.Parties` **之前**派发本事件（`Army.DisperseInternal`）⇒ 这里读得到完整成员。
        /// </summary>
        private void OnArmyDispersed(Army army, Army.ArmyDispersionReason reason, bool isPlayersArmy)
        {
            try
            {
                if (army == null || army.Parties == null) return;
                int freed = 0;
                foreach (MobileParty p in army.Parties)
                {
                    if (p == null || p.LeaderHero == null || !SquireManager.IsSquire(p.LeaderHero)) continue;
                    SquireInfo info = SquireManager.GetSquireByHero(p.LeaderHero);
                    if (info == null) continue;
                    _awaitingMerge.Remove(info);   // 解散时不再等「已并入」判据
                    // 不改 PartyMode：入军团期间它一直保持入军前的值（军团硬闸只让位移动、不动模式）
                    // ⇒ 这里只把移动交还给原模式的驱动，解散后自然回到入军前的状态。
                    p.SetMoveModeHold();
                    freed++;
                    MeritDebug.LogPermanent("侍从军团", string.Format(
                        "军团解散（原因 {0}）⇒ {1} 恢复入军前模式（{2}）", reason, p.LeaderHero.Name, info.PartyMode));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnArmyDispersed异常", ex); }
        }

        /// <summary>入军团后等待「真正并入」的侍从（`AttachedTo != null` 才算并入），用于打一条正面判据日志。</summary>
        private static readonly HashSet<SquireInfo> _awaitingMerge = new HashSet<SquireInfo>();

        /// <summary>放行入军团时登记：真正并入那一刻打一行判据（由 CheckAwaitingMerge 每帧轻量检查）。</summary>
        public static void MarkAwaitingMerge(Hero hero)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info != null) _awaitingMerge.Add(info);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MarkAwaitingMerge异常", ex); }
        }

        /// <summary>
        /// 每帧轻量检查：集合空时零开销；只在「有待合并侍从」时遍历（通常 0~1 个）。
        /// 判据 = `mp.AttachedTo != null`（原生 `Army.AddPartyToMergedParties` 里设的**合并**状态，
        /// 与 `mp.Army != null` 的「已加入」不是同一件事）。
        /// </summary>
        private static void CheckAwaitingMerge()
        {
            if (_awaitingMerge.Count == 0) return;
            List<SquireInfo> done = null;
            foreach (SquireInfo info in _awaitingMerge)
            {
                try
                {
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null || mp.Army == null)
                    {
                        if (done == null) done = new List<SquireInfo>();
                        done.Add(info);   // 部队没了 / 已退团 ⇒ 不再等
                        continue;
                    }
                    if (mp.AttachedTo == null) continue;   // 还没真正并入
                    MeritDebug.LogPermanent("侍从军团", string.Format(
                        "已并入军团：{0}（id={1}），军团长={2}",
                        mp.LeaderHero != null ? mp.LeaderHero.Name.ToString() : "?", info.HeroStringId,
                        mp.Army.LeaderParty != null && mp.Army.LeaderParty.LeaderHero != null
                            ? mp.Army.LeaderParty.LeaderHero.Name.ToString() : "null"));
                    if (done == null) done = new List<SquireInfo>();
                    done.Add(info);
                }
                catch (Exception ex)
                {
                    if (done == null) done = new List<SquireInfo>();
                    done.Add(info);
                    MeritDebug.Log("侍从军团", "合并检查异常: " + ex.Message);
                }
            }
            if (done != null) { for (int i = 0; i < done.Count; i++) _awaitingMerge.Remove(done[i]); }
        }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            // ⚠️⚠️ **顺序要紧：必须先恢复募兵任务，再跑 `RefreshAll`**（ 实测踩到）。
            //   `RefreshAll → TickHourly → RestoreFinishedModes` 是按「有 RecruitPrevMode 但没有任务」
            //   判定「任务已结束」并把侍从切回原模式的。若此时任务表还没加载（`_jobs` 是空的），
            //   读档就会把**正在跑的募兵任务**误判成已完成 ⇒ 侍从切回 Follow 跟着玩家跑，
            //   而任务行还在 ⇒ 对话仍显示募兵状态 —— 任务与行为对不上，实测就是这么来的。
            _awaitingMerge.Clear();   // 换档/读档重建：等合并的登记不能跨档
            SquireRecruitPartyService.LoadJobs();
            RefreshAll();
            _lastReportCheck = CampaignTime.Now;
        }

        /// <summary>
        /// 每帧体（**由 `DrivePerFrame` 或 TickEvent 调用**）。
        /// 高频：仅做"任务完成回身边后主动汇报"的轻量距离检测（约每0.5游戏小时一次）。
        /// ⚠️ 因为是每帧路径，**任何失败日志都必须按真实毫秒去重**，否则会刷爆日志（本文件里已处理）。
        /// </summary>
        public void OnTick(float dt)
        {
            try
            {
                if (Campaign.Current == null) return;   // 主菜单/无战役：直接跳过
                CheckAwaitingMerge();                   // 入军团后「真正并入」的正面判据（集合空时零开销）
                // 晋升感谢紧急通道：不等待0.5h节流，晋升后立即尝试开对话
                if (_promotionThanksUrgent)
                {
                    _promotionThanksUrgent = false;
                    CheckPromotionThanks();
                }
                // 战损整方撤退：坐镇战斗逐回合推进，用独立短节流(0.05h≈3分钟)高频检测
                if (CampaignTime.Now >= _lastMaulCheck + CampaignTime.Hours(0.05f))
                {
                    _lastMaulCheck = CampaignTime.Now;
                    SquirePartyBrain.ForceSideRetreatIfMauled();
                }
                if (CampaignTime.Now < _lastReportCheck + CampaignTime.Hours(0.5f)) return;
                _lastReportCheck = CampaignTime.Now;
                WarbandManager.RefreshNameplateSnapshots();
                CheckRebuilds();
                CheckRaidReports();
                CheckLossReports();
                CheckReturnHomeArrivals();
                CheckAssassinateReports();
                CheckPromotionThanks();
                MaintainRaidParties();
                // 【专属募兵队】返航到位后由募兵侍从本人主动开「接收部队」汇报对话
                //（募兵队无队长，这个汇报只能由他发起）
                SquireRecruitPartyService.CheckDeliverReports();
            }
            catch (Exception ex)
            {
                // ⚠️ 本方法是**每帧**路径（由 SquireFollowTickPatch 驱动）⇒ 异常日志必须节流，
                //    否则一个持续性的空引用就能把 rgl_log 刷爆。
                int now = Environment.TickCount;
                if (unchecked(now - _tickErrLogTick) >= TickErrLogIntervalMs)
                {
                    _tickErrLogTick = now;
                    MeritModSubModule.LogError("SquireFollowBehavior.OnTick异常（每10秒最多报一次）", ex);
                }
            }
        }

        private static int _tickErrLogTick;
        private const int TickErrLogIntervalMs = 10000;

        /// <summary>上次「导航面体检」的签名（有效×1000+无效）；-1 = 还没报过 ⇒ 只在数字变化时打一行</summary>
        private static int _lastNavFaceSignature = -1;

        /// <summary>每小时/读档：对所有独立带队的侍从按其模式重新下发指令；Raid额外推进队列</summary>
        public static void RefreshAll()
        {
            try
            {
                if (MobileParty.MainParty == null) return;

                // 【专属募兵队】每小时驱动：清无效任务 / 重下跟随指令（防 initiative 覆盖 DefaultBehavior）
                // / 判定招满 → 侍从与募兵队一起返航 / 判定到位 → 等侍从开汇报对话 / 点「接收部队」后开界面
                // / 界面关掉后销毁 + 剩余兵记遣散。
                // ⚠️ 它**不在** `SquireManager.Squires` 里（不是侍从队）⇒ 天然不进下面那个循环，
                //    也天然不进 `GetIndependentParty`（那里末尾有一处裸访问 `mp.LeaderHero` 的补回逻辑）。
                SquireRecruitPartyService.TickHourly();


                // 清理点②：每小时按「模式是否仍在返航」+「部队是否还在 MobileParty.All」兜底清理避敌状态残留
                //（覆盖：模式被别处改掉、部队已销毁、读档换存档 —— MobileParty 作 key 会阻止实例回收）
                SquirePartyBrain.CleanupRecruitFleeStates();   // 返航避敌已停用（`_废弃功能\09`），这里只剩募兵避敌的清理
                // ⭐  新增：**导航面体检**（只观察、不改行为）
                //   背景：玩家那次原生 AV（CrashDoctor 栈 = `SnapNavigable → GetNearestFaceCenterForPositionWithPath`）
                //   的触发前提是「侍从队当前位置算不出有效网格面」。本地一直复现不出来，就因为看不到这个状态。
                //   ⇒ 每小时数一次"有效 / 无效"，**只在数字变化时打一行**（进 rgl）⇒ 本机也能看到有没有接近危险状态。
                int navValid = 0, navInvalid = 0;
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    MobileParty p = GetIndependentParty(info);
                    if (p == null) continue;
                    try
                    {
                        if (p.CurrentNavigationFace.IsValid()) navValid++;
                        else navInvalid++;
                    }
                    catch { }
                }
                int navSig = navValid * 1000 + navInvalid;
                if (navSig != _lastNavFaceSignature)
                {
                    _lastNavFaceSignature = navSig;
                    MeritDebug.LogPermanent("侍从航海", string.Format(
                        "导航面体检：侍从独立队 {0} 支 ⇒ 面有效 {1} / **面无效 {2}**。面无效=0 说明本机一直碰不到那个 AV 分支（正常）；出现 >0 ⇒ `SnapNavigable` 会跳过吸附并留痕",
                        navValid + navInvalid, navValid, navInvalid));
                }

                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    // 荣军院驻留者：他本来就是"没有带队"的形态（人在荣军院里当私人头人）。
                    // ⚠️ 必须在这里跳过，否则会被下面的俘虏自愈分支当成"需要重建部队"而拉回去。
                    if (MeritHallStationService.IsStationed(info)) continue;
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null)
                    {
                        // 没有独立部队：可能是「卡在 Prisoner 状态但已无俘虏归属」——
                        // 这种状态下原生释放检查会永久跳过它（PrisonerReleaseCampaignBehavior.cs:203），
                        // 必须主动自检拉回来，否则侍从会永久消失（找不到人、无法召回）。
                        SquirePartyBrain.CheckStuckPrisonerSquire(info);
                        continue;
                    }
                    SquireNavalHelper.EnsureShipsForParty(mp); // 每小时兜底：扩员后运力不足自动补船（未装战帆内部跳过）
                    // 在军团里：移动归军团，跳过本小时的全部自主指令（跟随/巡逻/募兵/劫掠…一律让位）
                    if (mp.Army != null) { SquirePartyBrain.EnsureArmyMove(mp); continue; }
                    // 【 已移除「编制自检清退」】维护者拍板：募兵偏好权重**只管招什么人，不再丢弃任何士兵**。
                    //   原 `SquirePartyBrain.PurgeNonStandardTroops(mp, info)`（每小时把不在偏好树/任务树里的兵清退并记遣散）
                    //   整块归档 ⇒ `..\_废弃功能\08_编制自检清退_已停用.cs`。
                    //   ⚠️ 后果（维护者已知情并接受）：战斗收编的杂兵、救出的村民、手动拨给他的兵会**长期留在队里占带队名额**
                    //   ⇒ 自动募兵可能因「人数已达上限 × 0.8」而提前停手。
                    if (info.PartyMode == SquirePartyMode.Raid)
                        SquirePartyBrain.RaidHourlyTick(mp, info);
                    else if (!SquirePartyBrain.TryAutoRecruit(mp, info))
                    {
                        // Patrol/Harass/Idle 的实际移动由 GetBehaviors 每帧决策，这里仅每小时兜底重下一次模式指令
                        // ⚠️⚠️ 例外（ 修「侍从被挤出城镇、不停进出」）：
                        //    「玩家在定居点内、侍从也已在同一城内」时**什么都不要做** ——
                        //    重下指令会走到 `SetMoveGoToPoint`，它内部 `Ai.AiBehaviorInteractable = null`
                        //    ⇒ 原生免死判据 `ShortTermTargetSettlement == CurrentSettlement` 失效
                        //    ⇒ 原生巡检把侍从请出城、下一个 AI tick 又塞回去 ⇒ 来回进出。
                        //    这时只做"金牌自愈"（掉了才重新钉，完好则立即返回）。
                        MobileParty mainParty = MobileParty.MainParty;
                        bool insideSameSettlement = mainParty != null
                            && mainParty.CurrentSettlement != null
                            && mp.CurrentSettlement == mainParty.CurrentSettlement;
                        if (insideSameSettlement) SquirePartyBrain.EnsureStayExemptionPinned(mp);
                        else SquirePartyBrain.ApplyModeOrder(mp, info.PartyMode, info);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireFollowBehavior.RefreshAll异常", ex);
            }
        }


        /// <summary>高频维护Raid模式：每0.5h重发劫掠指令，防止原生AI覆盖导致中断回头</summary>
        private void MaintainRaidParties()
        {
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || info.PartyMode != SquirePartyMode.Raid) continue;
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null || !mp.IsActive) continue;
                    if (mp.Army != null) continue; // 在军团里：不重发劫掠令
                    if (mp.MapEvent != null) continue; // 战斗中不干扰
                    // 正在劫掠中不重发（避免打断劫掠进度）
                    if (mp.ShortTermBehavior == AiBehavior.RaidSettlement) continue;
                    SquirePartyBrain.RaidHourlyTick(mp, info);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MaintainRaidParties异常", ex); }
        }
        /// <summary>Raid完成、处于返回跟随且标记NeedRaidReport的部队，进入玩家相遇半径后主动开对话汇报</summary>
        private void CheckRaidReports()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return;
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                float rSq = joinR * joinR;
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || !info.NeedRaidReport) continue;
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null) continue;
                    if (mp.Position.DistanceSquared(main.Position) <= rSq
                        && SquireReportOpener.TryOpenConversation(mp))
                    {
                        // 对话成功开启时立即清除标志，不依赖对话线consequence（主动开对话时序下consequence可能未执行）
                        info.NeedRaidReport = false;
                        info.RaidReportIncomplete = false;
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckRaidReports异常", ex); }
        }

        /// <summary>玩家主动解散独有事件：登记瞬时标记，供紧随其后(同调用栈)的 OnMobilePartyDestroyed 判定为真解散、不重建</summary>
        private void OnPartyDisbanded(MobileParty party, Settlement related)
        {
            try
            {
                // 清理点③：主动解散 —— 部队即将消失，避敌滞回状态立即作废
                SquirePartyBrain.ResetRaidFleeState(party);
                Hero leader = party?.LeaderHero;
                if (leader != null && SquireManager.IsSquire(leader) && !string.IsNullOrEmpty(leader.StringId))
                    _disbandedLeaderIds.Add(leader.StringId);
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnPartyDisbanded异常", ex); }
        }

        /// <summary>销毁瞬间(尤其被俘销毁)队长常已脱钩：优先 LeaderHero，否则用部队 StringId 剥离
        /// 原生 _party_N 与我方 _rout_N 后缀反查侍从英雄（CreateLordParty 时部队id=队长英雄id+后缀）。</summary>
        private static Hero ResolveRoutLeader(MobileParty party)
        {
            Hero direct = party?.LeaderHero;
            if (direct != null && SquireManager.IsSquire(direct)) return direct;
            try
            {
                string pid = party?.StringId;
                if (!string.IsNullOrEmpty(pid))
                {
                    string id = pid;
                    for (int i = 0; i < 4; i++)
                        id = System.Text.RegularExpressions.Regex.Replace(id, @"_(party|rout)_[0-9]+$", "");
                    Hero h = Hero.FindFirst(x => x != null && x.StringId == id);
                    if (h != null && SquireManager.IsSquire(h)) return h;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("ResolveRoutLeader异常", ex); }
            return null;
        }

        private void OnMobilePartyDestroyed(MobileParty party, PartyBase destroyer)
        {
            try
            {
                // 清理点④：部队销毁 —— 必须在任何 return 之前无条件清（残留会让 MobileParty 实例无法回收，
                // 并在重建后带着旧避敌状态继续返航）
                SquirePartyBrain.ResetRaidFleeState(party);
                Hero leader = ResolveRoutLeader(party);
                if (leader == null) return;
                SquireInfo info = SquireManager.GetSquireByHero(leader) ?? SquireManager.GetSquireByStringId(leader.StringId);
                if (info == null) return;

                // 主动解散：ApplyForDisbanding 先触发 OnPartyDisbanded 登记，此处消费标记，不重建并清任务态
                bool disbanded = !string.IsNullOrEmpty(leader.StringId) && _disbandedLeaderIds.Remove(leader.StringId);
                if (disbanded)
                {
                    info.PendingRebuild = false;
                    info.CapturedAwaitRelease = false;
                    info.NeedLossReport = false;
                    info.PartyMode = SquirePartyMode.Idle;
                    info.RaidQueueIds?.Clear();
                    info.NeedRaidReport = false;
                    info.RaidReportIncomplete = false;
                    info.TargetSettlementId = null;
                    info.TargetHeroId = null;
                    info.NeedAssassinateReport = false;
                    MeritDebug.Log("侍从重建", string.Format("{0} 的部队被主动解散，不重建", leader.Name));
                    return;
                }

                // 被击溃：被抓销毁(destroyer!=null)与当场突围(MakeHeroFugitive内部以null销毁)都算击溃，一律待重建；
                // 此刻是否已被俘决定重建时机——被俘等释放事件栈末，自由身则由 OnCharacterBecameFugitive 立即建
                info.CapturedAwaitRelease = leader.IsPrisoner;
                info.PendingRebuild = true;
                info.NeedLossReport = true;
                // 清一次性任务态；模式不在此定，重建时统一设为 Returning
                info.RaidQueueIds?.Clear();
                info.NeedRaidReport = false;
                info.RaidReportIncomplete = false;
                info.TargetHeroId = null;
                info.NeedAssassinateReport = false;
                MeritDebug.Log("侍从重建", string.Format("{0} 的部队被击溃，待重建(被俘={1})", leader.Name, info.CapturedAwaitRelease));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireFollowBehavior.OnMobilePartyDestroyed异常", ex);
            }
        }

        /// <summary>英雄变逃亡：战后当场突围(自由身、从未被俘)立即重建，抢在原生每日迁移把他瞬移进定居点之前；
        /// 获释流程中途转Fugitive(CapturedAwaitRelease=true)不在此建，交给 OnHeroPrisonerReleased 栈末统一处理</summary>
        private void OnCharacterBecameFugitive(Hero hero, bool showNotification)
        {
            try
            {
                if (hero == null || !SquireManager.IsSquire(hero)) return;
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info == null || !info.PendingRebuild || info.CapturedAwaitRelease) return;
                SquirePartyBrain.TryRebuildAfterRout(info);
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnCharacterBecameFugitive异常", ex); }
        }

        /// <summary>侍从被俘释放：EndCaptivityAction 栈末(状态已稳定、AddHeroWithoutParty之后)触发，
        /// 是获释路径最干净的重建时机；TryRebuild 内部会把人从定居点清出、在玩家参战半径内成军</summary>
        private void OnHeroPrisonerReleased(Hero prisoner, PartyBase party, IFaction capturerFaction, EndCaptivityDetail detail, bool showNotification)
        {
            try
            {
                if (prisoner == null || !SquireManager.IsSquire(prisoner)) return;
                SquireInfo info = SquireManager.GetSquireByHero(prisoner);
                if (info == null || !info.PendingRebuild) return;
                info.CapturedAwaitRelease = false;
                SquirePartyBrain.TryRebuildAfterRout(info);
            }
            catch (Exception ex) { MeritModSubModule.LogError("OnHeroPrisonerReleased异常", ex); }
        }


        /// <summary>扫描待重建侍从：脱身即重建（被俘/逃亡会在Brain内继续等待）</summary>
        private void CheckRebuilds()
        {
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info != null && info.PendingRebuild) SquirePartyBrain.TryRebuildAfterRout(info);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckRebuilds异常", ex); }
        }

        /// <summary>击溃重建即在参战半径内，下一轮检测即主动开对话汇报损失（重建同时直接转跟随，无返航过程）</summary>
        private void CheckLossReports()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return;
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                float rSq = joinR * joinR;
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || !info.NeedLossReport || info.PendingRebuild) continue;
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null) continue;
                    if (mp.Position.DistanceSquared(main.Position) <= rSq
                        && SquireReportOpener.TryOpenConversation(mp))
                    {
                        info.NeedLossReport = false; // 对话成功开启时立即清除，不依赖consequence
                        // 返航到此完成：先汇报损失，随后自动回到跟随，再由玩家对话改令
                        if ((info.PartyMode == SquirePartyMode.Returning || info.PartyMode == SquirePartyMode.ReturnHome)
                            && mp.LeaderHero != null)
                            SquirePartyBrain.SetMode(mp.LeaderHero, SquirePartyMode.Follow);
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckLossReports异常", ex); }
        }

        /// <summary>返航（ReturnHome）到位收尾：不带任何汇报，进入玩家参战半径即切回 Follow。
        /// ⚠️ 不能复用 CheckLossReports —— 那里被 NeedLossReport 门控，而返航携带的是
        /// NeedRaidReport / NeedAssassinateReport，根本进不去。
        /// ⚠️ 到位优先于避敌：编队点本身就在玩家身边，已进参战半径却还继续"逃"是反直觉的，
        /// 且会与返航避敌（已停用 ⇒ `_废弃功能\09`）一起造出"贴着玩家来回抽动、永远进不来"的僵局。
        /// 转 Follow 的同时必须清掉该队的避敌滞回状态，否则下次返航会带着旧状态进来。</summary>
        private void CheckReturnHomeArrivals()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return;
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                float rSq = joinR * joinR;
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    // Returning（击溃重建返航）与 ReturnHome（任务回撤返航）共用同一套返航决策，
                    // 到位优先必须一并覆盖，否则 Returning 会被它的 0.5h 汇报检测拖住继续抽动。
                    if (info.PartyMode != SquirePartyMode.ReturnHome && info.PartyMode != SquirePartyMode.Returning) continue;
                    Hero hero = info.GetHero();
                    if (hero == null || !hero.IsAlive) continue;

                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null)
                    {
                        // 没有独立部队却停在返航态（如荣军院召回把他并进了玩家队伍）：
                        // 且不在「待重建」「坐牢」两种正当无队状态时，自愈为 Follow，避免永久卡「返回中」。
                        if (info.PartyMode == SquirePartyMode.ReturnHome
                            && !info.PendingRebuild && !hero.IsPrisoner
                            && hero.PartyBelongedTo == MobileParty.MainParty)
                            SquirePartyBrain.SetMode(hero, SquirePartyMode.Follow);
                        continue;
                    }
                    if (mp.MapEvent != null) continue;   // 战斗中先不切，打完再收尾
                    if (mp.Position.DistanceSquared(main.Position) <= rSq)
                    {
                        // 到位即收尾，且清掉避敌滞回（Requirement③）
                        SquirePartyBrain.ResetRaidFleeState(mp);
                        SquirePartyBrain.SetMode(hero, SquirePartyMode.Follow);
                        MeritDebug.Log("侍从AI决策", string.Format("{0} 返航到位：进入{1:F0}格参战半径，转跟随（避敌状态已清）",
                            hero.Name?.ToString() ?? "?", joinR));
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckReturnHomeArrivals异常", ex); }
        }


        /// <summary>斩首成功返程：进入玩家相遇半径后先交付俘虏再主动开汇报对话</summary>
        private void CheckAssassinateReports()
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return;
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                float rSq = joinR * joinR;
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || !info.NeedAssassinateReport) continue;
                    MobileParty mp = GetIndependentParty(info);
                    if (mp == null) continue;
                    if (mp.Position.DistanceSquared(main.Position) <= rSq)
                    {
                        // 先把生擒的目标领主转到玩家俘虏栏，再开对话
                        SquirePartyBrain.DeliverAssassinationPrisoner(mp, info);
                        if (SquireReportOpener.TryOpenConversation(mp))
                            info.NeedAssassinateReport = false;
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckAssassinateReports异常", ex); }
        }

        /// <summary>检测晋升后待感谢的侍从，条件满足时开启对话</summary>
        /// <summary>晋升后立即触发感谢对话检测（绕过0.5h节流），由OnProficiencyConfirmed调用</summary>
        public static void TriggerPromotionThanksUrgent()
        {
            _promotionThanksUrgent = true;
        }

        /// <summary>感谢对话重试的失败日志节流（真实毫秒；这是每帧路径，绝不能让日志刷屏）</summary>
        private static int _thanksFailLogTick;
        private static string _thanksFailReason;
        private const int ThanksFailLogIntervalMs = 10000;

        /// <summary>上一次尝试时看到的游戏时间（秒）；用于判断"游戏是否在暂停"</summary>
        private static double _lastThanksAttemptGameSeconds = -1.0;

        private void CheckPromotionThanks()
        {
            try
            {
                Hero hero = SquirePromotionService.ConsumePendingThanksHero();
                if (hero == null) return;

                // ⚠️ 暂停时不尝试开对话：`Campaign.Tick()` 暂停时**也**会调用本补丁，
                //   而开对话需要一个"正常运转"的地图状态 ⇒ 记住上一次看到的游戏时间，
                //   没推进就说明是暂停，直接放回队列（**不刷日志**），等玩家一解除暂停立刻开。
                double nowGameSeconds = CampaignTime.Now.ToSeconds;
                if (nowGameSeconds == _lastThanksAttemptGameSeconds)
                {
                    SquirePromotionService.SetPendingThanksHero(hero, quiet: true);
                    _promotionThanksUrgent = true;
                    return;
                }
                _lastThanksAttemptGameSeconds = nowGameSeconds;

                if (!SquireReportOpener.TryOpenConversationWithHeroInParty(hero))
                {
                    // 条件不满足（在定居点 / 有菜单 / 有遭遇等），放回队列尾部并保持紧急标志，下一帧继续试
                    SquirePromotionService.SetPendingThanksHero(hero, quiet: true);
                    _promotionThanksUrgent = true;
                    LogThanksRetry(hero);
                }
                else
                {
                    MeritDebug.Log("晋升", string.Format("已开启{0}的感谢对话（队列剩 {1}）",
                        hero.Name?.ToString() ?? "?",
                        SquirePromotionService.PendingThanksCount));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("CheckPromotionThanks异常", ex); }
        }

        /// <summary>重试失败日志去重：同原因每 10 秒最多一行（首次立即打）</summary>
        private static void LogThanksRetry(Hero hero)
        {
            try
            {
                string reason = SquireReportOpener.LastOpenFailReason;
                int now = Environment.TickCount;
                if (reason == _thanksFailReason && unchecked(now - _thanksFailLogTick) < ThanksFailLogIntervalMs)
                    return;
                _thanksFailReason = reason;
                _thanksFailLogTick = now;
                MeritDebug.Log("晋升", string.Format(
                    "感谢对话条件未满足（{0}），保持重试：{1}（队列 {2}）",
                    string.IsNullOrEmpty(reason) ? "未知" : reason,
                    hero != null && hero.Name != null ? hero.Name.ToString() : "?",
                    SquirePromotionService.PendingThanksCount));
            }
            catch { }
        }
        /// <summary>该侍从当前是否独立带领一支非玩家主力的活跃部队</summary>
        public static MobileParty GetIndependentParty(SquireInfo info)
        {
            Hero h = info?.GetHero();
            if (h == null) return null;
            MobileParty mp = h.PartyBelongedTo;
            if (mp == null || !mp.IsActive || mp == MobileParty.MainParty) return null;
            if (mp.LeaderHero != h)
            {
                // 【归属自愈 】原生有多条路径会把队伍领袖置空且**都不会恢复**：
                //   战败结算(MapEvent)、被俘(TakePrisonerAction)、传送(TeleportationCampaignBehavior)、
                //   家族界面换领袖(ClanPartiesVM)、关部队界面时用「开界面那一刻的旧快照」覆盖(PartyScreenData)，
                //   以及 **mod 自己的 Recall**（AddHeroToPartyAction 摘出英雄会让旧队伍的领袖变 null）。
                // ⚠️ LeaderHero 是**所有侍从行为的共同地基**：一旦为空，部队类对话选项会整组消失、
                //   模式值改了也不会有任何行为（`SquirePartyBrain.SetMode` 里 `if (mp != null) ApplyOrder` 直接跳过）。
                // 仅在「领袖为空」时补回 —— 绝不动别人正在带的队伍。
                if (mp.LeaderHero == null)
                {
                    try
                    {
                        mp.ChangePartyLeader(h);
                        MeritDebug.Log("侍从AI", string.Format(
                            "部队领袖被原生置空，已补回：{0} → 部队「{1}」",
                            h.Name != null ? h.Name.ToString() : h.StringId,
                            mp.Name != null ? mp.Name.ToString() : mp.StringId));
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("补回部队领袖异常：{0}", h.StringId), ex);
                    }
                }
                if (mp.LeaderHero != h) return null;
            }
            return mp;
        }

        /// <summary>切换 Follow/Idle，返回切换后是否为跟随（供对话 consequence 使用）</summary>
        public static bool ToggleFollow(Hero squireHero)
        {
            SquireInfo info = SquireManager.GetSquireByHero(squireHero);
            if (info == null) return false;
            // ⚠️ 判定必须与对话条件同源：对话用的是 IsFollowing()（模式为 Follow **且** 有独立部队），
            //    这里若只看 PartyMode，会出现「条件显示让他跟随、点了却切到 Idle」的错位。
            bool followingNow = IsFollowing(squireHero);
            SquirePartyMode next = followingNow ? SquirePartyMode.Idle : SquirePartyMode.Follow;
            SquirePartyMode applied = SquirePartyBrain.SetMode(squireHero, next);
            MeritDebug.Log("侍从AI", string.Format(
                "对话切换模式：{0} → {1}（{2}，独立部队={3}）",
                followingNow ? "Follow" : "Idle", applied, squireHero.Name,
                GetIndependentParty(info) != null ? "有" : "无"));
            return applied == SquirePartyMode.Follow;
        }

        /// <summary>某侍从是否处于跟随状态（独立带队且模式为Follow）</summary>
        public static bool IsFollowing(Hero squireHero)
        {
            if (squireHero == null || !SquireManager.IsSquire(squireHero)) return false;
            SquireInfo info = SquireManager.GetSquireByHero(squireHero);
            return info != null && info.PartyMode == SquirePartyMode.Follow && GetIndependentParty(info) != null;
        }

        /// <summary>某部队是否为跟随中的侍从部队（各 patch 统一入口）</summary>
        public static bool IsFollowingParty(MobileParty party)
        {
            return SquirePartyBrain.IsFollow(party);
        }
    }
}
