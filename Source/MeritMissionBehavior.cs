using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 实战MissionBehavior
    /// 参考ProwessMod KillStatMissionBehavior：OnAgentRemoved实时记录到私有session，
    /// OnBattleEnded时Flush到CurrentBattle，避免直接写共享状态导致的重复/丢失
    /// </summary>
    public class MeritMissionBehavior : MissionLogic, IAgentStateDecider
    {
        public override MissionBehaviorType BehaviorType => MissionBehaviorType.Logic;

        // ══════════  探针：IAgentStateDecider（"老兵命硬"的唯一正规入口）══════════
        private static bool _loggedAgentStateProbe;

        // ── 每场统计（实例字段：本 behavior 每场一个）──
        private int _agentStateCalls;      // 本场 GetAgentState 被调了多少次
        private int _agentStateOwn;        // 其中我方
        private int _agentStateEnemy;      // 其中敌方/中立
        private int _agentStateHero;       // 其中英雄
        private bool _agentStateSummaryLogged;

        // ── 老兵命硬（P2 · ）本场统计 ──
        private int _plotArmorDecisions;   // 我们插手判了多少次生死（我方、已绑定、够格的兵）
        private int _plotArmorSaves;       // 其中"本来会死、被救下来"的次数

        /// <summary>
        /// ⚠️ **探针版，对游戏行为零影响**：恒定返回 <see cref="AgentState.None"/> = 交还原生掷骰。
        ///
        /// 为什么要先打这一枪：引擎里"倒下之后算不算真死"只有一处决断点 ——
        /// `Mission.GetAgentState(affector, agent, damageType, weaponFlags)`（反编译 `Mission.cs:5011`），
        /// 它会遍历 `MissionBehaviors`、**第一个实现 `IAgentStateDecider` 的行为接管**，只有返回 `None` 才落回原生随机。
        /// 原生自己在**两处**实现过它：竞技场（`ArenaAgentStateDeciderLogic`，恒 `Unconscious`）
        /// 与海战（`DefaultNavalMissionLogic.GetNavalAgentState`，落水恒死）——
        /// 但**单人野战到底会不会走这条路，本项目从没验证过**。
        ///
        /// ⇒ 本探针只做一件事：被调到就打一行**永久级**日志（与 rgl 双写）。
        ///    · 日志出现 ⇒ "老兵命硬"（逐人降真死概率）可以安全落在这里（P2）；
        ///    · 日志不出现 ⇒ 这条路在单人野战不可达，P2 整批作废，别浪费时间。
        /// ⚠️ 本方法**不消费随机数、也不改 `usedSurgery`**（原生在 `None` 分支会自己重算）⇒ 与"不实现该接口"完全等价。
        /// </summary>
        public AgentState GetAgentState(Agent affectedAgent, float deathProbability, out bool usedSurgery)
        {
            usedSurgery = false;
            try
            {
                _agentStateCalls++;
                if (affectedAgent != null)
                {
                    if (affectedAgent.IsHero) _agentStateHero++;
                    if (IsAgentOnPlayerSide(affectedAgent)) _agentStateOwn++; else _agentStateEnemy++;
                }
                if (!_loggedAgentStateProbe)
                {
                    _loggedAgentStateProbe = true;
                    MeritDebug.LogPermanent("生死判定探针", string.Format(
                        "★探针到达★ Mission.GetAgentState 在单人战斗里被调用了（首例：{0}，原生真死概率 {1:0.###}）⇒ 老兵命硬有正规入口，P2 可开工",
                        affectedAgent != null && affectedAgent.Character != null
                            ? affectedAgent.Character.StringId : "(null)",
                        deathProbability));
                }

                // ⭐⭐ （**全体士兵**的受伤/命硬，见 `SoldierSurvivalRules`）：有修正项就由我们判生死，
                //   其余（敌人 / 英雄 / 没绑定 / 受伤 0 且无保护）一律 None 交还原生。
                //   ⚠️ 必须在返回 None 之前 —— 一旦返回 None 原生就自己掷骰了，没我们的事了。
                try
                {
                    if (IsAgentOnPlayerSide(affectedAgent))
                    {
                        AgentState decided;
                        VeteranRecord soldierRec;
                        bool saved;
                        float protect, woundPenalty;
                        if (SoldierSurvivalRules.TryDecide(affectedAgent, deathProbability,
                                out decided, out soldierRec, out saved, out protect, out woundPenalty))
                        {
                            _plotArmorDecisions++;
                            if (saved)
                            {
                                _plotArmorSaves++;
                                if (soldierRec != null) soldierRec.AddScar();   // 只作"被救次数"记录，不再参与衰减
                                MeritDebug.Log("受伤与命硬", string.Format(
                                    "  {0} 本来会阵亡 ⇒ 命硬救下（保护 {1:P0}｜受伤 {2} 次 ⇒ ×{3:0.##}｜战功 {4}｜判定 {5:0.###}→{6:0.###}）",
                                    MeritCombatRoleService.DescribeVeteran(soldierRec), protect,
                                    soldierRec != null ? soldierRec.WoundCount : 0, woundPenalty,
                                    soldierRec != null ? soldierRec.MeritScore : 0,
                                    deathProbability,
                                    deathProbability * (1f - protect) * woundPenalty));

                                // 【救回横幅】 维护者：「这个战场横幅加一条救回播报。触发我们的救活的话」
                                // ⚠️ **只在 saved（本来会死、被命硬救下）时弹**：普通打晕本来就不会死，弹了会刷屏。
                                // ⚠️ 横幅只是氛围 ⇒ 单独 try-catch，任何异常都不许影响生死判定本身的返回值。
                                try
                                {
                                    MeritBattleNotification.NotifySavedFromDeath(
                                        affectedAgent,
                                        MeritBattleNotification.LabelForSoldier(soldierRec, affectedAgent));
                                }
                                catch { }
                            }
                            // ⚠️⚠️ `usedSurgery` 必须是 true：Sandbox 模型的 `useSurgeryProbability` 恒为 1f，
                            //   原生几乎每次都置真并据此给**医术经验**（`BattleSurgeonLogic.OnGetAgentState`）；
                            //   我们接管后若报 false，玩家会白丢那份经验。同队误伤那条由引擎自己归零。
                            usedSurgery = true;
                            return decided;
                        }
                    }
                }
                catch { }


            }
            catch { }
            return AgentState.None;
        }

        /// <summary>
        /// 【探针汇总】本场 Mission.GetAgentState 被调了几次（**只在真的发生过时打，一场一次**）。
        /// ⭐ 这是"老兵命硬（P2）能不能开工"的判据：有次数 ⇒ 这条路在单人战斗里是通的；
        ///    0 次却确实打了一场 ⇒ 这条路不通，P2 整批作废。
        /// ⚠️ 由 OnMissionResultReady / OnEndMissionInternal 两个落盘点各调一次（幂等）。
        /// </summary>
        private void LogAgentStateProbeSummary(string from)
        {
            try
            {
                if (_agentStateSummaryLogged) return;
                if (_agentStateCalls <= 0) return;

                _agentStateSummaryLogged = true;
                // 只在"真的打过一场"时才值得永久级；其它场景（城镇/村庄里）不必刷 rgl
                bool battle = false;
                try
                {
                    Mission m = Mission.Current;
                    battle = m != null && (m.IsFieldBattle || m.IsSiegeBattle || m.IsSallyOutBattle || m.IsNavalBattle);
                }
                catch { }

                string msg = string.Format(
                    "★探针统计★ 本场 Mission.GetAgentState 被调用 {0} 次（我方 {1} / 敌方 {2} / 英雄 {3}）｜受伤/命硬：插手 {4} 次、救回 {5} 次（落盘点={6}）",
                    _agentStateCalls, _agentStateOwn, _agentStateEnemy, _agentStateHero,
                    _plotArmorDecisions, _plotArmorSaves, from);

                if (battle) MeritDebug.LogPermanent("生死判定探针", msg);
                else MeritDebug.Log("生死判定探针", msg);
            }
            catch { }
        }

        /// <summary>本场战斗各兵种击杀数（私有session，OnAgentRemoved写入，OnBattleEnded flush）</summary>
        private readonly Dictionary<string, int> _sessionKills = new Dictionary<string, int>();

        /// <summary>本场战斗各兵种阵亡数（私有session）</summary>
        private readonly Dictionary<string, int> _sessionDeaths = new Dictionary<string, int>();

        /// <summary>本场战斗各兵种斩杀敌将：troopId -> List<lordName>（仅实际战斗）</summary>
        private readonly Dictionary<string, List<string>> _sessionLordKills = new Dictionary<string, List<string>>();

        /// <summary>本场战斗侍从（英雄）击杀数：hero.StringId -> kills</summary>
        private readonly Dictionary<string, int> _sessionHeroKills = new Dictionary<string, int>();

        /// <summary>本场战斗侍从（英雄）斩将：hero.StringId -> List<lordName></summary>
        private readonly Dictionary<string, List<string>> _sessionHeroLordKills = new Dictionary<string, List<string>>();

        /// <summary>队长带队击杀：阵型队长(侍从)heroId -> 本场其小队击杀数</summary>
        private readonly Dictionary<string, int> _sessionCaptainKills = new Dictionary<string, int>();

        /// <summary>本场担任过玩家方阵型队长的侍从 heroId（不要求有击杀）</summary>
        private readonly HashSet<string> _sessionCaptainBattles = new HashSet<string>();

        // ───────── 分级击杀 / 夺旗 / 先登─────────

        /// <summary>本场各兵种**击杀对象的等阶分布**：troopId -> int[6]（索引 0=T1 … 5=T6）</summary>
        private readonly Dictionary<string, int[]> _sessionKillsByTier = new Dictionary<string, int[]>();

        /// <summary>本场侍从击杀对象的等阶分布：heroId -> int[6]</summary>
        private readonly Dictionary<string, int[]> _sessionHeroKillsByTier = new Dictionary<string, int[]>();

        /// <summary>本场各兵种**阵斩敌方掌旗官**次数：troopId -> count</summary>
        private readonly Dictionary<string, int> _sessionBannerKills = new Dictionary<string, int>();

        /// <summary>本场侍从阵斩敌方掌旗官次数：heroId -> count</summary>
        private readonly Dictionary<string, int> _sessionHeroBannerKills = new Dictionary<string, int>();

        /// <summary>本场「先登」归属的兵种 id（我方攻方第一个进城的普通兵）</summary>
        private string _sessionFirstOverWallTroopId;

        /// <summary>先登扫描的下一次检查时刻（Environment.TickCount，真实毫秒；内部节流）</summary>
        private int _firstOverWallNextCheckTick;
        /// <summary>本场已记录先登（记录到就早退）</summary>
        private bool _firstOverWallRecorded;
        /// <summary>本场不适用先登（非攻城战 / 我方不是攻方）⇒ 本场不再扫描</summary>
        private bool _firstOverWallUnsupported;
        /// <summary>先登扫描异常日志节流</summary>
        private int _firstOverWallErrNextTick;

        /// <summary>队长身份采样（战斗中每 1 秒一次）的下一次时刻（Environment.TickCount）</summary>
        private int _captainNextSampleTick;
        /// <summary>队长采样异常日志节流（同因 10 秒一行）</summary>
        private int _captainErrNextTick;

        /// <summary>本场是否已打过"逐帧落盘已启用"那一行（一场一行，不刷屏）</summary>
        private bool _realTimeFlushLogged;

        /// <summary>英雄映射缓存（CharacterObject -> Hero），避免每次击杀遍历AliveHeroes</summary>
        private readonly Dictionary<BasicCharacterObject, Hero> _heroCache = new Dictionary<BasicCharacterObject, Hero>();
        private bool _heroCacheInitialized = false;

        /// <summary>已处理的Agent引用，防止OnAgentRemoved重复触发</summary>
        private readonly HashSet<Agent> _processedAgents = new HashSet<Agent>();

        /// <summary>探针：限制局内击杀诊断日志条数</summary>
        private int _probeCount = 0;
        /// <summary>原始OnAgentRemoved触发计数（最前置探针）</summary>
        private int _rawProbe = 0;

        /// <summary>
        /// 【武器探针结论 ·  已归档】
        /// 原 `_weaponProbe` 字段与 `OnAgentRemoved` 里的采集代码**已删除**（不该进发布版），
        /// 结论保留在这里，免得后人再摸一遍：
        ///   · ⭐ **25/25 条都能拿到真名**（`affectorAgent.WieldedWeapon.Item.Name`），
        ///     **远程击杀也一样**（实测 `草原反曲弓`/`猎弓`/`草原战弓`）⇒ `{weapon}` 这条路成立；
        ///   · ⛔ 远程时 `KillingBlow.WeaponClass` 给的是**弹药**（`Arrow`）而不是弓
        ///     ⇒ 近战/远程判据必须用 **`KillingBlow.IsMissile`**；
        ///   · ⚠️ `KillingBlow.VictimBodyPart` 会出现 `CriticalBodyPartsBegin`（枚举边界值、非真实部位）
        ///     ⇒ **部位不可靠**，不要拿它做"斩落首级"这类文案；
        ///   · ⛔ `OnAgentRemoved` 会因**马匹**死亡触发（实测出现过「目标=马匹」）
        ///     ⇒ 横幅必须加 `!affectedAgent.IsMount` 门，否则文案会变成"XX 的马被射穿"；
        ///   · `KillingBlow.DamageType` 可靠（远程 `Pierce`、刀 `Cut`），可用来区分利器/钝器。
        /// </summary>

        public MeritMissionBehavior()
        {
            MeritDebug.Log("Mission挂载探针", "MeritMissionBehavior 被构造");
        }

        /// <summary>
        /// 模块 H-3：驱动荣军院巡逻队的队形（内部按 0.2s 节流，只在村庄场景、且队里有人时才干活）。
        /// ⚠️ 全程 try-catch —— 这里在 Mission 每帧热路径上，任何异常都不能往外抛。
        /// </summary>
        public override void OnMissionTick(float dt)
        {
            try
            {
                base.OnMissionTick(dt);
                MeritHallPatrolService.TickFormation(dt);

                // ⭐ （真实记账）：**身份层的驱动放在这里**，不放在战斗职位光环那边。
                //   原因：`MeritVeteranBinder` 以前只由光环/名牌两条链驱动，而那两条都受「战斗职位总开关」影响；
                //   记账是所有人都要的，不该被一个"要不要显示头顶圆点"的开关决定绑不绑人。
                //   本类始终被注册（`MeritModSubModule:329`），而且 `EnsureBuilt` 自带三重节流（1 秒 / 连续空转即停 / 有兵生成就唤醒）。
                MeritVeteranBinder.EnsureBuilt();

                TickFirstOverWall();   // 先登检测（内部三重节流，非攻城/非攻方一次判死）
                TickCaptainSampling(); // 队长身份采样（内部 1 秒节流；补救"结算时阵型已拆、抓不到队长"）
                // ⛔  停用：战场喊话（原 `MeritBattleShout.Tick()`）。
                //   维护者要求「把队长和职位喊话去掉，放入废弃功能之中」⇒ 整块喊话已抽离到
                //   `_废弃功能\06_战场喊话_MeritBattleShout.cs`，这里不再每帧轮询移动指令。
                //   ⚠️ 上一行 `TickCaptainSampling()` **保留** —— 它是**战功结算**用的队长身份采样，不属喊话。
                FlushIfDirty();        // ⚠️ 实时落盘：判定成立后还会清场数秒，靠它把那段击杀也收进 CurrentBattle

                // ⭐⭐  深夜（维护者报「你连对话本身都没关闭」）—— **补第二条"下一帧待办"驱动**。
                //
                //   根因：`MeritDeferredAction` 原来只挂 `Campaign.Tick()` 的 Postfix，而
                //   **`Campaign.Tick` 在 Mission（对话 tableau / 场景）期间根本不跑** ⇒ 队列整个冻结。
                //   日志实证（`rgl_log_25668.txt`）：入队 `18:35:41.170` → 真正执行 `18:36:32.933`（**52 秒**）；
                //   另一轮 `18:36:56.256` → `18:37:04.196`（**8 秒**）。而婚配里「关对话」那一步
                //   **恰恰只有在对话场景里做才有意义** ⇒ 每次跑到时对话早已结束
                //   （三次 `[婚配] 结束对话：当前没有进行中的对话，跳过` = 我们一次都没关过对话）。
                //
                //   ⚠️ 这不是野路子：原生 `ConversationMissionLogic.cs:361 OnMissionTick()` 里就是直接调
                //     `Campaign.Current.ConversationManager.EndConversation()`（`:387`），而大地图对话的
                //     mission 里正注册着它（`SandBoxMissions.OpenConversationMission`，`SandBoxMissions.cs:982-995`）
                //     ⇒「在 Mission 的每帧里收尾对话」**是官方自己的写法**。
                //
                //   ⚠️ 两条驱动互补、不重复：**场景里**靠这条，**场景外**靠 `Campaign.Tick`。
                //   ⚠️ `RunPending()` 自带"空队列直接 return" ⇒ 每帧热路径零成本；异常不外抛（本块已有 catch）。
                //   ⚠️⚠️ 补了这条之后，原本靠"队列冻结"意外躲开的重活（婚礼过场 / 改英雄归属）
                //     会**在对话还开着时**被执行 ⇒ 那类重活必须走 `MeritScreenHelper.RunWhenSceneClear(...)`
                //     显式等场景退出（否则回到"卡死 1 分 45 秒"的形态）。
                MeritDeferredAction.RunPending();
            }
            catch { }
        }

        public override void OnBehaviorInitialize()
        {
            base.OnBehaviorInitialize();

            try
            {
                MeritDebug.Log("Mission挂载探针", string.Format("OnBehaviorInitialize: Field={0}, Siege={1}, Sally={2}, Naval={3}",
                    Mission.Current != null && Mission.Current.IsFieldBattle,
                    Mission.Current != null && Mission.Current.IsSiegeBattle,
                    Mission.Current != null && Mission.Current.IsSallyOutBattle,
                    Mission.Current != null && Mission.Current.IsNavalBattle));
                if (Mission.Current == null) return;
                // Custom Battle 等非战役 Mission 没有 Campaign.Current；
                // BattleLedger/MeritDataManager 依赖 CampaignTime.Now，跳过即可。
                if (Campaign.Current == null) return;
                // 不在此处用 IsFieldBattle 等战斗类型早退：本方法在 Mission.AfterStart 极早阶段执行，
                // 此时战斗类型标志可能尚未置位（野战 land_raid 实测仍为 False）。非战斗场景本就不会触发
                // OnAgentRemoved/OnBattleEnded，战斗过滤交给运行时事件；这里只负责尽早建战场数据与英雄缓存，
                // 若此刻还拿不到 MapEvent，则延迟到首次 OnAgentRemoved 时懒建立。
                EnsureBattleReady();

                // ⭐ （0.6.0 · 真实记账）：开一本新的逐人账本。
                // ⚠️ 幂等：同一个 Mission 重复调用不清数据（`Begin` 内部判实例）；换了 Mission 才重置。
                BattleLedger.Begin(Mission.Current, MeritDataManager.GetCurrentDay());

                // ⭐ 【四大战功横幅】：每场清零（弹出条数 / 同文案去重 / 逐人击杀计数）
                MeritBattleNotification.BeginBattle();
                // ⛔  停用：`MeritBattleShout.BeginBattle()`（原清喊话计数/限流/职位已喊表）
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.OnBehaviorInitialize异常", ex);
            }
        }

        public override void OnBattleEnded()
        {
            base.OnBattleEnded();
            MeritDebug.Log("Mission挂载探针", "OnBattleEnded 触发");
            FlushSession("OnBattleEnded");
        }

        /// <summary>
        /// Agent 生成（含我方增援 / 分批入场）⇒ 立刻把这个人绑到档案上。
        /// ⚠️ （真实记账）：以前只有光环行为在 `OnAgentBuild` 里 `NotifyAgentSpawned()`（唤醒节流的那套），
        ///   现在在**这里**也立刻试绑一次单兵 —— 因为记账要的是"第一刀就认得人"，
        ///   等 1 秒节流的下一次扫描会丢掉开场那几秒的击杀归属（那几刀只能落进估算）。
        /// ⚠️ 全程 try-catch：这是每生成一个 Agent 都会走的热路径。
        /// </summary>
        public override void OnAgentBuild(Agent agent, Banner banner)
        {
            base.OnAgentBuild(agent, banner);
            try
            {
                MeritVeteranBinder.NotifyAgentSpawned();
                MeritVeteranBinder.TryBindAgent(agent);
            }
            catch { }
        }

        /// <summary>
        /// 任务**真正拆场**的回调（`Mission.EndMissionInternal()` 会遍历 `MissionBehaviors` 调它，`Mission.cs:4615-4618`）。
        /// 最后一网：补 `OnMissionTick` 最后一次之后、拆场之前可能残留的击杀/阵亡。
        /// ⚠️ 别指望 `OnBattleEnded` 干这活 —— 那个**只在"放弃战斗 / 撤退询问"弹窗的按钮回调**里被调
        ///   （`Mission.OnEndMissionResult()` 的唯一调用者是 `BasicLeaveMissionLogic` / `BaseBattleMissionController` /
        ///    `AlleyFightMissionHandler` 的 InquiryData），常规打完一场根本不触发（5 份日志实测 0 次）。
        /// </summary>
        public override void OnEndMissionInternal()
        {
            base.OnEndMissionInternal();
            FlushSession("OnEndMissionInternal");
            LogAgentStateProbeSummary("OnEndMissionInternal");
            MeritBattleNotification.LogSummary("OnEndMissionInternal");
        }

        public override void OnMissionResultReady(MissionResult result)
        {
            base.OnMissionResultReady(result);
            FlushSession("OnMissionResultReady");
            LogAgentStateProbeSummary("OnMissionResultReady");
        }

        /// <summary>
        /// 【实时落盘】（ 新增，勿回退）
        /// ⚠️⚠️ 根因（实测 33 只算到 21）：`OnMissionResultReady` 是**唯一**有效的落盘点，而它在"战斗判定成立的那一刻"
        ///   就打（`Mission.cs:4786-4801`，`CheckMissionEnded` 命中后 `MissionEnded = true`、后续检查直接 return ⇒ 只触发一次），
        ///   之后玩家还要继续清场好几秒；另一个落盘点 `OnBattleEnded` **永远不会被调用**（只挂在撤退/放弃战斗弹窗上）。
        ///   ⇒ 判定后那几秒的击杀全落进被清空过的**新 session**、又没有第二个落盘点 ⇒ **静默丢失**。
        /// 做法：只要 session 有数据就落一次（搬完即清空 ⇒ 天然幂等、不会重复计数），**最多丢 1 帧**。
        /// ⚠️ 只在**有数据**时才调，避免每帧空转（`FlushSession` 每次都会遍历若干容器）。
        /// </summary>
        private void FlushIfDirty()
        {
            if (_sessionKills.Count == 0 && _sessionDeaths.Count == 0
                && _sessionHeroKills.Count == 0 && _sessionCaptainKills.Count == 0
                && _sessionCaptainBattles.Count == 0 && _sessionBannerKills.Count == 0
                && _sessionHeroBannerKills.Count == 0 && _sessionKillsByTier.Count == 0
                && _sessionHeroKillsByTier.Count == 0
                && string.IsNullOrEmpty(_sessionFirstOverWallTroopId))
                return;
            if (!_realTimeFlushLogged)
            {
                // 一场只打一行：既证明"逐帧落盘真的在跑"，又不刷屏（后续每一趟都静默）
                _realTimeFlushLogged = true;
                MeritDebug.Log("实时落盘", "本场启用逐帧落盘（战斗判定后继续清场的击杀不再丢失）");
            }
            FlushSession("OnMissionTick实时", quiet: true);
        }

        /// <summary>
        /// 把本场session的击杀/阵亡写入CurrentBattle
        /// 参考ProwessMod FlushSessionKills
        /// ⚠️ ：`quiet = true` 用于**每帧实时落盘**（`FlushIfDirty`）—— 只搬数据、不打逐条明细，
        ///   且**不清 `_processedAgents`**（清了就等于给"同一 Agent 被重复 OnAgentRemoved"重开计数）
        ///   也不跑 `CollectCaptainBattles`（队长身份改由 `TickCaptainSampling` 每秒采样）。
        /// </summary>
        private void FlushSession(string source, bool quiet = false)
        {
            try
            {
                // 先收集本场玩家方阵型队长（不依赖击杀：0击杀当队长也要计带队次数）
                // 实时落盘那一趟跳过：此刻阵型还在、TickCaptainSampling 每秒已经在采
                if (!quiet) CollectCaptainBattles();

                // 早退判断必须把侍从击杀/斩将、队长带队也算上
                if (_sessionKills.Count == 0 && _sessionDeaths.Count == 0
                    && _sessionHeroKills.Count == 0 && _sessionHeroLordKills.Count == 0
                    && _sessionCaptainKills.Count == 0 && _sessionCaptainBattles.Count == 0
                    && _sessionBannerKills.Count == 0 && _sessionHeroBannerKills.Count == 0
                    && string.IsNullOrEmpty(_sessionFirstOverWallTroopId))
                {
                    MeritDebug.Log("实战Mission", source + "：本场无击杀/阵亡/侍从/队长记录");
                    return;
                }

                if (MeritDataManager.CurrentBattle != null)
                {
                    foreach (var kv in _sessionKills)
                    {
                        if (kv.Value > 0)
                        {
                            for (int i = 0; i < kv.Value; i++)
                                MeritDataManager.CurrentBattle.AddKill(kv.Key);
                        }
                    }
                    foreach (var kv in _sessionLordKills)
                    {
                        if (kv.Value != null && kv.Value.Count > 0)
                        {
                            foreach (string lordName in kv.Value)
                                MeritDataManager.CurrentBattle.AddLordKill(kv.Key, lordName);
                        }
                    }
                    foreach (var kv in _sessionDeaths)
                    {
                        if (kv.Value > 0)
                        {
                            for (int i = 0; i < kv.Value; i++)
                                MeritDataManager.CurrentBattle.AddDeath(kv.Key);
                        }
                    }

                    // 侍从（英雄）击杀写入CurrentBattle
                    foreach (var kv in _sessionHeroKills)
                    {
                        if (kv.Value > 0)
                        {
                            MeritDataManager.CurrentBattle.AddHeroKill(kv.Key, kv.Value);
                            var lordKills = _sessionHeroLordKills.TryGetValue(kv.Key, out var lk) ? lk : new List<string>();
                            foreach (string lordName in lordKills)
                                MeritDataManager.CurrentBattle.AddHeroLordKill(kv.Key, lordName);
                        }
                    }

                    // 队长带队：次数 + 小队击杀写入 CurrentBattle
                    foreach (string cid in _sessionCaptainBattles)
                        MeritDataManager.CurrentBattle.MarkCaptainBattle(cid);
                    foreach (var kv in _sessionCaptainKills)
                        if (kv.Value > 0)
                            MeritDataManager.CurrentBattle.AddCaptainKill(kv.Key, kv.Value);

                    // 【分级击杀】把各兵种/各侍从的"击杀对象等阶分布"灌进战场数据（战功结算时按此分档）
                    foreach (var kv in _sessionKillsByTier)
                    {
                        int[] arr = kv.Value;
                        if (arr == null) continue;
                        for (int t = 0; t < arr.Length; t++)
                            for (int c = 0; c < arr[t]; c++)
                                MeritDataManager.CurrentBattle.AddKillTier(kv.Key, MeritTier.ToTier(t));
                    }
                    foreach (var kv in _sessionHeroKillsByTier)
                    {
                        int[] arr = kv.Value;
                        if (arr == null) continue;
                        for (int t = 0; t < arr.Length; t++)
                            for (int c = 0; c < arr[t]; c++)
                                MeritDataManager.CurrentBattle.AddHeroKillTier(kv.Key, MeritTier.ToTier(t));
                    }

                    // 【夺旗】阵斩敌方掌旗官
                    foreach (var kv in _sessionBannerKills)
                        for (int i = 0; i < kv.Value; i++)
                            MeritDataManager.CurrentBattle.AddBannerKill(kv.Key);
                    foreach (var kv in _sessionHeroBannerKills)
                        for (int i = 0; i < kv.Value; i++)
                            MeritDataManager.CurrentBattle.AddHeroBannerKill(kv.Key);

                    // 【先登】本场我方第一个进城的普通兵所属兵种（战功结算时归给该兵种池里的一名成员）
                    if (!string.IsNullOrEmpty(_sessionFirstOverWallTroopId))
                        MeritDataManager.CurrentBattle.FirstOverWallTroopId = _sessionFirstOverWallTroopId;

                    if (!quiet)
                    {
                        int totalKills = _sessionKills.Values.Sum();
                        int totalDeaths = _sessionDeaths.Values.Sum();
                        int totalHeroKills = _sessionHeroKills.Values.Sum();
                        MeritDebug.Log("实战Mission", string.Format(
                            "{0} Flush: 击杀{1}人({2}种), 阵亡{3}人({4}种), 侍从击杀{5}人({6}个)",
                            source, totalKills, _sessionKills.Count, totalDeaths, _sessionDeaths.Count, totalHeroKills, _sessionHeroKills.Count));
                        foreach (var kv in _sessionKills)
                            MeritDebug.Log("实战击杀", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                        foreach (var kv in _sessionDeaths)
                            MeritDebug.Log("实战阵亡", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                        foreach (var kv in _sessionHeroKills)
                            MeritDebug.Log("侍从击杀", string.Format("  {0}: {1}人", kv.Key, kv.Value));
                    }
                }
                else
                {
                    // ⚠️ 失败路径绝不静默：结算已把 CurrentBattle 收走时，本场 session 会被 finally 丢掉。
                    //    以前这里没有 else ⇒ 丢数据连一行日志都没有（"没做"与"做了没生效"同形）。
                    MeritModSubModule.LogInfo(string.Format(
                        "[实战Mission] {0}：CurrentBattle 为 null（结算已收走），本场 session 被丢弃 —— 击杀{1}人({2}种), 阵亡{3}人({4}种), 侍从击杀{5}人",
                        source, _sessionKills.Values.Sum(), _sessionKills.Count,
                        _sessionDeaths.Values.Sum(), _sessionDeaths.Count, _sessionHeroKills.Values.Sum()));
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.FlushSession异常", ex);
            }
            finally
            {
                _sessionKills.Clear();
                _sessionDeaths.Clear();
                _sessionLordKills.Clear();
                _sessionHeroKills.Clear();
                _sessionHeroLordKills.Clear();
                _sessionCaptainKills.Clear();
                _sessionCaptainBattles.Clear();
                _sessionKillsByTier.Clear();
                _sessionHeroKillsByTier.Clear();
                _sessionBannerKills.Clear();
                _sessionHeroBannerKills.Clear();
                _sessionFirstOverWallTroopId = null;
                // ⚠️ 实时落盘那一趟**不清** `_processedAgents`（清了会给重复 OnAgentRemoved 重开计数），
                //    它随 MissionBehavior 实例一起死，本场不清也无害。
                if (!quiet) _processedAgents.Clear();
            }
        }

        /// <summary>遍历玩家方常规阵型，把担任队长的侍从记入本场队长集合（带队次数依据，0击杀也计）</summary>
        private void CollectCaptainBattles()
        {
            try
            {
                if (Mission.Current == null) return;
                CollectFromTeam(Mission.Current.PlayerTeam);
                CollectFromTeam(Mission.Current.PlayerAllyTeam);
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("CollectCaptainBattles异常", ex);
            }
        }

        private void CollectFromTeam(Team team)
        {
            if (team == null) return;
            foreach (Formation f in team.FormationsIncludingEmpty)
            {
                Agent cap = f != null ? f.Captain : null;
                if (cap == null || !cap.IsHero) continue;
                // 只认玩家主力里的英雄当队长；独立带队走"领军"线，不在此统计
                if (GetTrackedPartyKey(cap) != MeritDataManager.PlayerPartyLocation) continue;
                Hero h = GetHeroFromAgentCached(cap);
                // ⚠️  改：原判据是 `SquireManager.IsSquire`（只认侍从）⇒ **玩家/家族/同伴当队长一律不计**。
                //    现在放宽为"英雄功勋追踪范围内的英雄"（玩家/家族/同伴/侍从），与击杀统计同一口径。
                if (h != null && HeroMeritArchiveService.IsHeroMeritTarget(h) && !string.IsNullOrEmpty(h.StringId))
                {
                    if (_sessionCaptainBattles.Add(h.StringId))
                        MeritDebug.Log("队长采样", string.Format("  本场队长：{0}（阵型 {1}）", h.Name, f.FormationIndex));
                }
            }
        }

        /// <summary>
        /// 【队长身份·战斗中采样】
        /// ⚠️ 原来只在 `OnBattleEnded` 的 `FlushSession` 里读一次 `Formation.Captain`，而那一刻阵型/任务正在拆
        ///   ⇒ **历史上一次都没抓到队长身份**（全日志只有 2 条"未抓到队长身份"的结算）。
        ///   改成战斗进行中每 1 秒扫一次我方各阵型的队长（`Formation.Captain` 是 public 属性，
        ///   `GeneralsAndCaptainsAssignmentLogic` 在部署阶段就把它设好了），命中即记（HashSet 幂等）。
        /// </summary>
        private void TickCaptainSampling()
        {
            try
            {
                int now = System.Environment.TickCount;
                if (now < _captainNextSampleTick) return;
                _captainNextSampleTick = now + 1000;   // 1 秒一次（热路径节流）
                CollectCaptainBattles();
            }
            catch (System.Exception ex)
            {
                int now2 = System.Environment.TickCount;
                if (now2 >= _captainErrNextTick)
                {
                    _captainErrNextTick = now2 + 10000;
                    MeritModSubModule.LogError("队长采样异常（同因 10 秒一行）", ex);
                }
            }
        }

        /// <summary>
        /// 幂等地确保战场数据(CurrentBattle)与英雄缓存就绪。OnBehaviorInitialize 与首次 OnAgentRemoved 都会调用。
        /// </summary>
        private void EnsureBattleReady()
        {
            if (Campaign.Current == null) return;
            if (MeritDataManager.CurrentBattle == null)
            {
                MapEvent playerMapEvent = FindPlayerMapEvent();
                if (playerMapEvent != null)
                {
                    MeritDataManager.BeginBattle(playerMapEvent);
                    MeritDebug.Log("实战Mission", "战场数据已从MapEvent初始化(EnsureBattleReady)");
                }
            }
            if (!_heroCacheInitialized) BuildHeroCache();
        }

        /// <summary>
        /// 构建英雄缓存（CharacterObject -> Hero），避免每次击杀遍历AliveHeroes
        /// </summary>
        private void BuildHeroCache()
        {
            _heroCache.Clear();
            if (Campaign.Current == null) return;

            foreach (Hero hero in Campaign.Current.AliveHeroes)
            {
                if (hero != null && hero.CharacterObject != null && !_heroCache.ContainsKey(hero.CharacterObject))
                {
                    _heroCache[hero.CharacterObject] = hero;
                }
            }
            _heroCacheInitialized = true;
        }

        private Hero GetHeroFromAgentCached(Agent agent)
        {
            if (agent == null || agent.Character == null) return null;
            if (!_heroCacheInitialized) BuildHeroCache();
            if (_heroCache.TryGetValue(agent.Character, out Hero hero))
                return hero;
            return null;
        }

        // ══════════  需求 1：世界领主"可记账英雄"缓存 ══════════

        /// <summary>
        /// 本场**有英雄功勋档案**的英雄 id 集合（懒建）。用来回答"这个英雄击杀该不该记战功"。
        /// ⚠️ 为什么要有缓存：`HeroMeritArchiveService.FindRecord` 是 O(Veterans)，战斗里每次击杀都查一次
        ///    ⇒ 世界领主档案铺开后（数百条）会成为热路径上的白开销。档案在战中不会变（建档只在开局/读档/每日），
        ///    所以每场 Mission 建一次集合即可。
        /// </summary>
        private HashSet<string> _archevableHeroIds;

        /// <summary>
        /// 这个英雄的击杀要不要记账：玩家家族/同伴/侍从（`IsHeroMeritTarget`）或**已有英雄档案的世界领主/附庸领主**。
        /// </summary>
        private bool IsArchevableHero(Hero h)
        {
            if (h == null || string.IsNullOrEmpty(h.StringId)) return false;
            try
            {
                if (HeroMeritArchiveService.IsHeroMeritTarget(h)) return true;
                if (_archevableHeroIds == null)
                {
                    var set = new HashSet<string>();
                    try
                    {
                        foreach (VeteranRecord v in MeritDataManager.Veterans)
                            if (v != null && v.IsHeroMeritArchive && !string.IsNullOrEmpty(v.BoundHeroStringId))
                                set.Add(v.BoundHeroStringId);
                    }
                    catch { }
                    _archevableHeroIds = set;
                }
                return _archevableHeroIds.Contains(h.StringId);
            }
            catch { return false; }
        }

        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent,
            AgentState agentState, KillingBlow blow)
        {
            base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, blow);

            try
            {
                // 最前置探针：任何过滤之前，确认引擎是否把移除事件分发到本behavior
                if (_rawProbe < 60)
                {
                    _rawProbe++;
                    MeritDebug.Log("原始移除", string.Format("OnAgentRemoved触发 state={0}, 击杀者null={1}, 被杀null={2}, MissionNull={3}",
                        agentState, affectorAgent == null, affectedAgent == null, Mission.Current == null));
                }

                if (Mission.Current == null) return;
                // 首次击杀时兜底建立战场数据/英雄缓存（防止 OnBehaviorInitialize 时机过早拿不到 MapEvent）
                EnsureBattleReady();

                // 只统计被击杀或击晕的（战斗结算中的击杀数包含击晕）
                if (agentState != AgentState.Killed && agentState != AgentState.Unconscious)
                    return;

                // 坐骑不是士兵：砍敌马不计击杀、我方马被打死不计阵亡（否则局内阵亡会比MapEvent精确阵亡多出马匹数）
                if (affectedAgent != null && affectedAgent.IsMount) return;

                // 去重：同一Agent只处理一次
                if (affectedAgent != null && _processedAgents.Contains(affectedAgent))
                    return;
                if (affectedAgent != null)
                    _processedAgents.Add(affectedAgent);

                // ──探针：定位局内击杀为何没进session（限前40条）──
                if (_probeCount < 40 && affectorAgent != null)
                {
                    _probeCount++;
                    string pOrig = affectorAgent.Origin != null ? affectorAgent.Origin.GetType().Name : "null";
                    string pKey = GetTrackedPartyKey(affectorAgent) ?? "null";
                    MeritDebug.Log("击杀探针", string.Format(
                        "state={0}, 击杀者IsHero={1}, Origin={2}, PartyKey={3}, 击杀者玩家方={4}, 阵亡者IsHero={5}, 阵亡者玩家方={6}, 击杀者队={7}, 玩家队={8}, 盟友队={9}",
                        agentState, affectorAgent.IsHero, pOrig, pKey, IsAgentOnPlayerSide(affectorAgent),
                        affectedAgent != null && affectedAgent.IsHero,
                        affectedAgent != null && IsAgentOnPlayerSide(affectedAgent),
                        affectorAgent.Team != null ? affectorAgent.Team.TeamIndex.ToString() : "null",
                        Mission.Current.PlayerTeam != null ? Mission.Current.PlayerTeam.TeamIndex.ToString() : "null",
                        Mission.Current.PlayerAllyTeam != null ? Mission.Current.PlayerAllyTeam.TeamIndex.ToString() : "null"));
                }

                // 统计阵亡：仅真正属于玩家主力的非英雄士兵（家族带队部队走分桶，驻军/其他盟军不计入玩家档案）
                if (affectedAgent != null &&
                    !affectedAgent.IsHero &&
                    GetTrackedPartyKey(affectedAgent) == MeritDataManager.PlayerPartyLocation)
                {
                    string troopId = affectedAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(troopId))
                    {
                        if (_sessionDeaths.ContainsKey(troopId))
                            _sessionDeaths[troopId]++;
                        else
                            _sessionDeaths[troopId] = 1;

                        // ⭐ （真实记账）：**逐人**记下"谁倒下了"。
                        //   `agentState` 就是这名士兵的最终去向（反编译 `BattleAgentLogic.cs:99-125`）：
                        //     `Unconscious` ⇒ `Origin.SetWounded()`（打晕，人还活着）
                        //     `Killed`      ⇒ `Origin.SetKilled()`  （真死）
                        //   ⇒ 这是本 mod 第一次能区分"打死"和"打晕"（以前只能看 MapEvent 的总数）。
                        //   ⚠️ 这里**只入账本、不改档案**：真正标死/记伤在结算时做，
                        //      因为结算要以 roster 的阵亡总数为准做对平（详见 `BattleLedger` 类注释）。
                        VeteranRecord fallenRec;
                        if (MeritVeteranBinder.TryGet(affectedAgent, out fallenRec) && fallenRec != null)
                        {
                            if (agentState == AgentState.Killed)
                                BattleLedger.MarkDead(fallenRec);
                            else
                                BattleLedger.MarkWounded(fallenRec);
                        }
                    }
                }

                // ⭐⭐ （维护者：「侍从英雄单位也要，这些是统一的」）：
                //   **英雄/侍从的"受伤"也要进同一套账**（WoundCount + 履历）。我们**不改**英雄的生死
                //   （那由 Hero.IsAlive + SyncPromotedSquires 负责），但"他这一场被打晕了"是事实，必须记。
                if (affectedAgent != null && affectedAgent.IsHero
                    && agentState == AgentState.Unconscious
                    && IsAgentOnPlayerSide(affectedAgent))
                {
                    try
                    {
                        Hero woundedHero = GetHeroFromAgentCached(affectedAgent);
                        if (woundedHero != null && !string.IsNullOrEmpty(woundedHero.StringId))
                        {
                            VeteranRecord heroRec = HeroMeritArchiveService.FindRecord(woundedHero);
                            if (heroRec != null) BattleLedger.MarkWounded(heroRec);
                        }
                    }
                    catch { }
                }

                // ⭐⭐ （维护者报「玩家自己触发没有横幅？」）—— 修一个**从未接线**的分支：
                //   下面的士兵段入口有 `!affectorAgent.IsHero`，而玩家 `Mission.Current.MainAgent`
                //   **本身就是英雄** ⇒  深夜加的 `isMainPlayer` 分支写在闸门里面，
                //   **一次都进不去**（代码写了、注释也说"已加"，但永远走不到）。
                //   日志实证：19:04—19:07 那一场整场只有 1 条横幅，还是士兵的（`「楚里格·日丹诺夫」…`）。
                //   ⇒ 这里单独开一条，**只发玩家横幅**；玩家本人的英雄击杀记账统一走下方
                //      「统计侍从（英雄）击杀」段（玩家 MainAgent 也有英雄功勋档案，不再排除）。
                if (affectorAgent != null
                    && Mission.Current != null
                    && affectorAgent == Mission.Current.MainAgent
                    && affectedAgent != null
                    && !IsAgentOnPlayerSide(affectedAgent))
                {
                    try
                    {
                        bool pBannerKilled = IsBannerBearer(affectedAgent);
                        string pLordName = (affectedAgent.IsHero && affectedAgent.Character != null)
                            ? (affectedAgent.Character.Name?.ToString() ?? "未知敌将")
                            : null;

                        string pname = null;
                        try
                        {
                            pname = Hero.MainHero != null && Hero.MainHero.Name != null
                                ? Hero.MainHero.Name.ToString() : null;
                        }
                        catch { }
                        string plabel = MeritBattleNotification.LabelForPlayer(pname);

                        string pWeapon = MeritBattleNotification.ResolveWeaponName(affectorAgent, blow);
                        bool pRanged = blow.IsMissile;

                        if (pLordName != null)
                            MeritBattleNotification.NotifyLordKill(affectorAgent, plabel, pLordName, pWeapon, pRanged);
                        if (pBannerKilled)
                            MeritBattleNotification.NotifyBanner(affectorAgent, plabel, pWeapon, pRanged);
                        MeritBattleNotification.CountKillForPlayerBreakFormation(affectorAgent, plabel, pWeapon, pRanged);
                    }
                    catch (System.Exception pex)
                    {
                        MeritDebug.Log("战功横幅", "玩家横幅异常（已忽略，不影响战功）: " + pex.Message);
                    }
                }

                // 统计击杀：仅玩家主力的非英雄士兵击杀/击晕敌人（家族带队部队走分桶，互不吃战果）
                if (affectorAgent != null &&
                    !affectorAgent.IsHero &&
                    GetTrackedPartyKey(affectorAgent) == MeritDataManager.PlayerPartyLocation &&
                    affectedAgent != null &&
                    !IsAgentOnPlayerSide(affectedAgent))
                {
                    string killerTroopId = affectorAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(killerTroopId))
                    {
                        // 先把"这一刀的战果特征"算一次，供 session（按兵种的总账）与账本（逐人）共用
                        int victimTier = ResolveVictimTier(affectedAgent);
                        bool bannerKilled = IsBannerBearer(affectedAgent);
                        string lordName = (affectedAgent.IsHero && affectedAgent.Character != null)
                            ? (affectedAgent.Character.Name?.ToString() ?? "未知敌将")
                            : null;

                        if (_sessionKills.ContainsKey(killerTroopId))
                            _sessionKills[killerTroopId]++;
                        else
                            _sessionKills[killerTroopId] = 1;

                        // 【分级击杀】记下**击杀对象**的兵种等阶（英雄恒 0、level<=5 的杂兵也是 0 ⇒ 由 MeritTier 钳到 T1）
                        AddTierKill(_sessionKillsByTier, killerTroopId, victimTier);

                        // 【夺旗】阵斩敌方掌旗官（英雄不扛旗 ⇒ 这是独立于"斩将"的一条）
                        if (bannerKilled)
                        {
                            BumpDict(_sessionBannerKills, killerTroopId);
                            MeritDebug.Log("夺旗", string.Format("  {0} 阵斩敌方掌旗官", killerTroopId));
                        }

                        // 斩将：被击杀的是敌方英雄（领主/族长等）
                        if (lordName != null)
                        {
                            if (!_sessionLordKills.ContainsKey(killerTroopId))
                                _sessionLordKills[killerTroopId] = new List<string>();
                            _sessionLordKills[killerTroopId].Add(lordName);
                            MeritDebug.Log("斩将", string.Format("  {0} 斩杀 {1}", killerTroopId, lordName));
                        }

                        // ⭐ （真实记账）：击杀者若已绑定到具体档案 ⇒ **当场记到这个人头上**。
                        //   · 绑定没认出来（开场几秒 / 非主队 / 该兵种还没建档）⇒ 进 `UnassignedKills`，
                        //     结算时并进该兵种的估算余量，**绝不丢账**；
                        //   · `session` 那本"按兵种"的总账照旧写 —— 它是 roster 对平时的总账，不能动。
                        VeteranRecord killerRec;
                        if (MeritVeteranBinder.TryGet(affectorAgent, out killerRec) && killerRec != null)
                            BattleLedger.AddKill(killerRec, victimTier, lordName, bannerKilled);
                        else
                            BattleLedger.AddUnassignedKill(killerTroopId);

                        // ⭐ 【四大战功横幅】（维护者：「头像+士兵名字+兵种名字+触发XXXX，斩将加敌将名、
                        //   陷阵加杀敌数」）：斩将 / 夺旗 / 陷阵三条都在这里，`killerRec` 已在上面拿到，
                        //   人不认得（开场几秒未绑定）时前缀退回兵种名，横幅照弹。
                        try
                        {
                            // ⚠️  探针实测：`OnAgentRemoved` 也会因**马匹**死亡触发
                            //   （日志里出现过「目标=马匹」）⇒ 马匹绝不播报，否则文案会变成"XX 的马被射穿"。
                            if (affectedAgent == null || !affectedAgent.IsMount)
                            {
                                // 武器短语 + 远近判定（ 维护者：「其他战功也得加上武器名」）
                                //   `ResolveWeaponName` 保证非空；`blow.IsMissile` 是**唯一**可靠的远近判据
                                //   （⛔ 远程时 `blow.WeaponClass` 给的是弹药 `Arrow`）。
                                string weapon = MeritBattleNotification.ResolveWeaponName(affectorAgent, blow);
                                bool isRanged = blow.IsMissile;

                                // ⚠️ ：**玩家本人的横幅已移到本方法前面**独立处理（见「玩家横幅」块）。
                                //   原来这里有一段 `if (isMainPlayer) {...}`，但它写在 `!affectorAgent.IsHero`
                                //   这道闸里面 —— 而玩家 MainAgent 就是英雄 ⇒ **一次都进不去**（死分支，已删除）。
                                string meritLabel = MeritBattleNotification.LabelForSoldier(killerRec, affectorAgent);
                                if (lordName != null)
                                    MeritBattleNotification.NotifyLordKill(affectorAgent, meritLabel, lordName, weapon, isRanged);
                                if (bannerKilled)
                                    MeritBattleNotification.NotifyBanner(affectorAgent, meritLabel, weapon, isRanged);
                                MeritBattleNotification.CountKillForBreakFormation(affectorAgent, killerRec, meritLabel, weapon, isRanged);

                                // ⛔  停用：战场喊话**整块**（指令喊话 / 职位喊话 / 战功表彰三类）
                                //   已抽离到 `_废弃功能\06_战场喊话_MeritBattleShout.cs`，这里不再触发任何喊话。
                                //   ⚠️ 四大战功横幅（上面几行的 `NotifyLordKill` / `NotifyBanner`）**不受影响**，
                                //      它们是独立功能，照旧正常推送。
                            }
                        }
                        catch { }
                    }
                }

                // 统计侍从（英雄）击杀：玩家方英雄（含玩家本人 MainAgent）击杀/击晕敌人
                // ⚠️ 玩家 MainAgent 也要进「英雄击杀」账：HeroMeritArchiveService 已给玩家建英雄功勋档案，
                //    不能再排除（否则玩家自己的击杀永远不进英雄击杀计数）。
                //    玩家横幅由上方「玩家横幅」块发；下方横幅处按 isMainPlayer 去重。
                if (affectorAgent != null &&
                    affectorAgent.IsHero &&
                    IsAgentOnPlayerSide(affectorAgent) &&
                    affectedAgent != null &&
                    !IsAgentOnPlayerSide(affectedAgent))
                {
                    bool isMainPlayerKill = Mission.Current != null && affectorAgent == Mission.Current.MainAgent;
                    Hero killerHero = GetHeroFromAgentCached(affectorAgent);
                    if (killerHero != null && HeroMeritArchiveService.IsHeroMeritTarget(killerHero) &&
                        GetTrackedPartyKey(affectorAgent) == MeritDataManager.PlayerPartyLocation)
                    {
                        string heroId = killerHero.StringId;
                        if (!string.IsNullOrEmpty(heroId))
                        {
                            if (_sessionHeroKills.ContainsKey(heroId))
                                _sessionHeroKills[heroId]++;
                            else
                                _sessionHeroKills[heroId] = 1;

                            // 【分级击杀】侍从击杀对象的等阶（同一套钳制）
                            AddTierKill(_sessionHeroKillsByTier, heroId, ResolveVictimTier(affectedAgent));

                            // 【夺旗】侍从阵斩敌方掌旗官
                            if (IsBannerBearer(affectedAgent))
                            {
                                BumpDict(_sessionHeroBannerKills, heroId);
                                MeritDebug.Log("夺旗", string.Format("  侍从 {0} 阵斩敌方掌旗官", killerHero.Name));
                            }

                            // 侍从斩将
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                            {
                                string lordName = affectedAgent.Character.Name?.ToString() ?? "未知敌将";
                                if (!_sessionHeroLordKills.ContainsKey(heroId))
                                    _sessionHeroLordKills[heroId] = new List<string>();
                                _sessionHeroLordKills[heroId].Add(lordName);
                                MeritDebug.Log("侍从斩将", string.Format("  {0} 斩杀 {1}", killerHero.Name, lordName));
                            }

                            // ⭐ 【四大战功横幅】侍从/英雄版：斩将 + 夺旗。
                            //   ⚠️ 英雄没有"兵种"，人话前缀只写名字（`「维护者」`）——
                            //     硬拼兵种名会把同一个名字重复两遍。
                            //   ⚠️ 英雄**没有陷阵/先登**这两条（结算侧只按士兵档案的 `row.Kills` 判）
                            //     ⇒ 这里也绝不编，保持与账本同口径。
                            try
                            {
                                // 玩家本人的斩将/夺旗横幅已由上方玩家块发过 ⇒ 这里只给非玩家英雄发，避免重复。
                                if (!isMainPlayerKill)
                                {
                                    string heroLabel = MeritBattleNotification.LabelForHero(
                                        killerHero.Name != null ? killerHero.Name.ToString() : null);
                                    // ：侍从/英雄也带武器名 + 远近分池
                                    string hWeapon = MeritBattleNotification.ResolveWeaponName(affectorAgent, blow);
                                    bool hRanged = blow.IsMissile;
                                    if (IsBannerBearer(affectedAgent))
                                        MeritBattleNotification.NotifyBanner(affectorAgent, heroLabel, hWeapon, hRanged);
                                    if (affectedAgent.IsHero && affectedAgent.Character != null)
                                        MeritBattleNotification.NotifyLordKill(affectorAgent, heroLabel,
                                            affectedAgent.Character.Name?.ToString() ?? "未知敌将", hWeapon, hRanged);
                                }
                            }
                            catch { }
                        }
                    }
                }

                // 队长带队击杀：击杀者所在阵型的队长若为玩家主力里的侍从，则该小队击杀记到队长头上
                if (affectorAgent != null && affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    try
                    {
                        Formation capFormation = affectorAgent.Formation;
                        Agent capAgent = capFormation != null ? capFormation.Captain : null;
                        if (capAgent != null && capAgent.IsHero && IsAgentOnPlayerSide(capAgent)
                            && affectorAgent.Team != null && capAgent.Team == affectorAgent.Team
                            && GetTrackedPartyKey(capAgent) == MeritDataManager.PlayerPartyLocation)
                        {
                            Hero capHero = GetHeroFromAgentCached(capAgent);
                            // ⚠️  改：原判据是 `SquireManager.IsSquire`（只认侍从）⇒ **玩家/家族/同伴当队长的小队击杀全丢**。
                            //    放宽为"英雄功勋追踪范围内的英雄"，与击杀统计、队长身份采样三处口径一致。
                            if (capHero != null && HeroMeritArchiveService.IsHeroMeritTarget(capHero) && !string.IsNullOrEmpty(capHero.StringId))
                            {
                                string cid = capHero.StringId;
                                if (_sessionCaptainKills.ContainsKey(cid)) _sessionCaptainKills[cid]++;
                                else _sessionCaptainKills[cid] = 1;
                            }
                        }
                    }
                    catch { /* 阵型/队长取值失败不影响主统计 */ }
                }

                // ── 家族带队部队（同伴/侍从）按所属部队精确分桶；玩家主部队仍走上面_session通道 ──
                string killerPartyKey = GetTrackedPartyKey(affectorAgent);
                string victimPartyKey = GetTrackedPartyKey(affectedAgent);

                // 家族部队非英雄士兵击杀（敌人须在玩家方对立面）
                if (affectorAgent != null && !affectorAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(killerPartyKey) &&
                    affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    string killerTroop = affectorAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(killerTroop))
                    {
                        var bucket = MeritDataManager.GetOrCreateLiveBucket(killerPartyKey);
                        if (bucket != null)
                        {
                            bucket.AddKill(killerTroop);
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                                bucket.AddLordKill(killerTroop, affectedAgent.Character.Name?.ToString() ?? "未知敌将");
                        }
                    }
                }

                // 家族部队非英雄士兵阵亡
                if (affectedAgent != null && !affectedAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(victimPartyKey))
                {
                    string deadTroop = affectedAgent.Character?.StringId;
                    if (!string.IsNullOrEmpty(deadTroop))
                        MeritDataManager.GetOrCreateLiveBucket(victimPartyKey)?.AddDeath(deadTroop);
                }

                // 家族带队队长（侍从）个人击杀
                if (affectorAgent != null && affectorAgent.IsHero &&
                    MeritDataManager.IsClanPartyLocation(killerPartyKey) &&
                    affectedAgent != null && !IsAgentOnPlayerSide(affectedAgent))
                {
                    Hero hk = GetHeroFromAgentCached(affectorAgent);
                    if (hk != null && SquireManager.IsSquire(hk) && !string.IsNullOrEmpty(hk.StringId))
                    {
                        var bucket = MeritDataManager.GetOrCreateLiveBucket(killerPartyKey);
                        if (bucket != null)
                        {
                            bucket.AddHeroKill(hk.StringId);
                            if (affectedAgent.IsHero && affectedAgent.Character != null)
                                bucket.AddHeroLordKill(hk.StringId, affectedAgent.Character.Name?.ToString() ?? "未知敌将");
                        }
                    }
                }

                // ⭐⭐  需求 1：**全部领主纳入战功机制** —— 双向记录（补第 ③ 类人）
                //   段 A（玩家主队英雄）与段 B（家族带队侍从）已覆盖两类，这里补：
                //     · 我方/盟友军中**非玩家主队**的英雄（附庸领主、随军团出战的家族领主）；
                //     · **敌方英雄**击杀我方/盟友（对方领主的战功同样要涨，世界战功榜才有意义）。
                //   ⚠️ 判据必须"双方不同方 + 至少一方在玩家方"，否则第三方互殴也会被记。
                //   ⚠️ 排除段 A/B 已覆盖的人，避免同一笔击杀双算（A 记主队英雄、B 记家族带队侍从的 bucket）。
                if (affectorAgent != null && affectorAgent.IsHero &&
                    affectedAgent != null &&
                    IsAgentOnPlayerSide(affectorAgent) != IsAgentOnPlayerSide(affectedAgent) &&
                    (IsAgentOnPlayerSide(affectorAgent) || IsAgentOnPlayerSide(affectedAgent)))
                {
                    bool coveredByA = killerPartyKey == MeritDataManager.PlayerPartyLocation;
                    Hero kh = GetHeroFromAgentCached(affectorAgent);
                    bool coveredByB = kh != null
                                      && MeritDataManager.IsClanPartyLocation(killerPartyKey)
                                      && SquireManager.IsSquire(kh);

                    if (!coveredByA && !coveredByB && kh != null && IsArchevableHero(kh) && !string.IsNullOrEmpty(kh.StringId))
                    {
                        string kid = kh.StringId;
                        if (_sessionHeroKills.ContainsKey(kid)) _sessionHeroKills[kid]++;
                        else _sessionHeroKills[kid] = 1;

                        AddTierKill(_sessionHeroKillsByTier, kid, ResolveVictimTier(affectedAgent));

                        if (IsBannerBearer(affectedAgent))
                        {
                            BumpDict(_sessionHeroBannerKills, kid);
                            MeritDebug.Log("夺旗", string.Format("  {0} 阵斩敌方掌旗官（双向记录）", kh.Name));
                        }

                        if (affectedAgent.IsHero && affectedAgent.Character != null)
                        {
                            string lordName = affectedAgent.Character.Name?.ToString() ?? "未知敌将";
                            if (!_sessionHeroLordKills.ContainsKey(kid))
                                _sessionHeroLordKills[kid] = new List<string>();
                            _sessionHeroLordKills[kid].Add(lordName);
                            MeritDebug.Log("斩将", string.Format("  {0} 斩杀 {1}（双向记录）", kh.Name, lordName));
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritMissionBehavior.OnAgentRemoved异常", ex);
            }
        }

        /// <summary>
        /// 判断Agent是否属于玩家方（含友军）——用于击杀统计（友军击杀也算入玩家，多点击杀是好的）
        /// </summary>
        private bool IsAgentOnPlayerSide(Agent agent)
        {
            if (agent?.Team == null) return false;
            return agent.Team == Mission.Current.PlayerTeam ||
                   agent.Team == Mission.Current.PlayerAllyTeam;
        }

        // ───────── 分级击杀 / 夺旗 / 先登 的小工具─────────

        /// <summary>先登扫描间隔（真实毫秒）</summary>
        private const int FirstOverWallScanIntervalMs = 250;

        /// <summary>字典计数 +1（key 为空就跳过）</summary>
        private static void BumpDict(Dictionary<string, int> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return;
            dict[key] = (dict.TryGetValue(key, out int n) ? n : 0) + 1;
        }

        /// <summary>按「击杀对象等阶」累加（tier 由 `MeritTier.ToIndex` 钳到 0..5，绝不越界）</summary>
        private static void AddTierKill(Dictionary<string, int[]> dict, string key, int nativeTier)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return;
            if (!dict.TryGetValue(key, out int[] arr) || arr == null)
            {
                arr = new int[MeritTier.TierCount];
                dict[key] = arr;
            }
            arr[MeritTier.ToIndex(nativeTier)]++;
        }

        /// <summary>
        /// 取被击杀 agent 的兵种等阶（原生 `CharacterObject.Tier`：英雄恒 0、`level&lt;=5` 的杂兵也是 0）。
        /// ⚠️ `Agent.Character` 的类型是 `BasicCharacterObject`（**没有** Tier）⇒ 必须 `as CharacterObject` 再取，
        ///   直接写 `agent.Character.Tier` **编译不过**（原生自己也是这么转换的：`SandboxBattleBannerBearersModel.cs:84`）。
        /// </summary>
        private static int ResolveVictimTier(Agent a)
        {
            try
            {
                CharacterObject co = a != null ? a.Character as CharacterObject : null;
                return co != null ? co.Tier : 1;
            }
            catch { return 1; }
        }

        /// <summary>
        /// 被击杀者是不是敌方**掌旗官**。
        /// 判据 `Agent.Banner != null` 是原生全库同款（`QueryLibrary` / `BannerBearerLogic` / `Formation` 都这么判）。
        /// ⚠️ 别用 `FormationBanner` —— 那是"编队配发的那面旗的模板"，**编队里所有人都可能非 null**。
        /// ⚠️ 英雄不会扛旗（原生 `CanAgentBecomeBannerBearer` 要求 `!IsHero &amp;&amp; !IsMainAgent &amp;&amp; IsAIControlled`）
        ///   ⇒ 夺旗与斩将是互斥的两条。
        /// </summary>
        private static bool IsBannerBearer(Agent a)
        {
            try { return a != null && a.Banner != null; }
            catch { return false; }
        }

        /// <summary>
        /// 【先登】我方攻方**第一个进入城内导航面**的普通兵。
        ///
        /// 判据 = `GetCurrentNavigationFaceId() % 10 == TeamAISiegeComponent.InsideCastleNavMeshID(=1)`：
        ///   原生把"导航面组个位数 1"定为**城内组**（`TeamAISiegeComponent.cs:9` 的具名常量；
        ///   `SiegeQuerySystem.cs:224` 统计攻方入城人数、`FormationQuerySystem.cs:637` 的
        ///   `InsideCastleUnitCount*` 用的都是这个判据）⇒ 爬梯入城与破门入城都算。
        /// ⚠️ 绝不能用 `SiegeLadder.OnWallNavMeshId`：它的个位数被编辑器**明令禁止为 1**
        ///   （`SiegeLadderSpawner.cs:135`），那是云梯自己的面组、**不属于城内组**。
        ///
        /// ⚠️ 这是**每帧热路径**（`OnMissionTick`）⇒ 三重节流 + 记录到即早退 + 本场不适用即永久跳过。
        /// </summary>
        private void TickFirstOverWall()
        {
            if (_firstOverWallRecorded || _firstOverWallUnsupported) return;
            try
            {
                Mission m = Mission.Current;
                if (m == null || !m.IsSiegeBattle) { _firstOverWallUnsupported = true; return; }

                Team player = m.PlayerTeam;
                if (player == null) { _firstOverWallUnsupported = true; return; }
                if (player.Side != BattleSideEnum.Attacker)
                {
                    _firstOverWallUnsupported = true;
                    MeritDebug.Log("先登", "本场我方不是攻方 ⇒ 本场不记先登");
                    return;
                }

                int now = System.Environment.TickCount;
                if (now < _firstOverWallNextCheckTick) return;
                _firstOverWallNextCheckTick = now + FirstOverWallScanIntervalMs;

                // ① 便宜判据：我方任一阵型"已有单位在城内"（引擎自带的缓存查询，3 秒刷新）⇒ 0 就不必逐个扫
                bool anyoneInside = false;
                MBList<Formation> formations = player.FormationsIncludingEmpty;
                if (formations != null)
                {
                    for (int i = 0; i < formations.Count; i++)
                    {
                        Formation f = formations[i];
                        if (f == null || f.QuerySystem == null) continue;
                        if (f.QuerySystem.InsideCastleUnitCountIncludingUnpositionedReadOnly > 0) { anyoneInside = true; break; }
                    }
                }
                if (!anyoneInside) return;

                // ② 逐个确认：只认**玩家主力**的普通兵（与击杀统计同一口径）
                var agents = m.Agents;
                if (agents == null) return;
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    if (a == null || !a.IsHuman || a.IsHero) continue;
                    if (a.Team != player) continue;
                    if (GetTrackedPartyKey(a) != MeritDataManager.PlayerPartyLocation) continue;
                    string troopId = a.Character?.StringId;
                    if (string.IsNullOrEmpty(troopId)) continue;
                    if (a.GetCurrentNavigationFaceId() % 10 != TeamAISiegeComponent.InsideCastleNavMeshID) continue;

                    _sessionFirstOverWallTroopId = troopId;
                    _firstOverWallRecorded = true;
                    MeritDebug.Log("先登", string.Format("本场先登：{0}（我方第一个进入城内）", troopId));

                    // ⭐ 【四大战功横幅】先登：认到"是谁"时立刻弹一条（本场最多 1 次，天然不刷屏）
                    try
                    {
                        VeteranRecord wallRec;
                        MeritVeteranBinder.TryGet(a, out wallRec);
                        MeritBattleNotification.NotifyFirstOverWall(a, MeritBattleNotification.LabelForSoldier(wallRec, a),
                                    // 先登这里没有 `KillingBlow`（不是被击杀事件）⇒ 用默认 blow 走"真名优先、通名兜底"
                                    MeritBattleNotification.ResolveWeaponName(a, default(KillingBlow)));
                    }
                    catch { }
                    return;
                }
            }
            catch (System.Exception ex)
            {
                int now2 = System.Environment.TickCount;
                if (now2 >= _firstOverWallErrNextTick)
                {
                    _firstOverWallErrNextTick = now2 + 10000;
                    MeritModSubModule.LogError("先登检测异常（同因 10 秒一行）", ex);
                }
            }
        }

        /// <summary>
        /// 取Agent所属可追踪部队的位置键：玩家主力=player_party，家族带队部队=clanparty:队长id，其余=null
        /// </summary>
        private static string GetTrackedPartyKey(Agent agent)
        {
            try
            {
                if (agent?.Origin == null) return null;
                // 兼容两种Origin：单一部队=PartyAgentOrigin；玩家战斗编队=PartyGroupAgentOrigin（实战玩家方常见）。
                // 两者都公开 PartyBase Party，但接口 IAgentOriginBase 未声明 Party，需按具体类型分别取，禁止只认PartyAgentOrigin。
                PartyBase pb = null;
                if (agent.Origin is TaleWorlds.CampaignSystem.AgentOrigins.PartyAgentOrigin paOrigin)
                    pb = paOrigin.Party;
                else if (agent.Origin is TaleWorlds.CampaignSystem.AgentOrigins.PartyGroupAgentOrigin pgOrigin)
                    pb = pgOrigin.Party;
                if (pb == null) return null;
                MobileParty mp = pb.MobileParty;
                if (mp == null) return null;
                if (mp == MobileParty.MainParty) return MeritDataManager.PlayerPartyLocation;
                if (MeritDataManager.IsPlayerClanLedParty(mp) && mp.LeaderHero != null)
                    return MeritDataManager.GetClanPartyLocationId(mp.LeaderHero);
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 判断Agent是否属于玩家主部队（不含友军）——用于阵亡统计，避免友军阵亡被扣除到玩家档案
        /// 城池战斗同样适用：玩家指挥的驻军IsUnderPlayersCommand=true，友军=false
        /// </summary>
        private bool IsAgentUnderPlayerCommand(Agent agent)
        {
            if (agent?.Origin == null) return false;
            return agent.Origin.IsUnderPlayersCommand;
        }

        /// <summary>
        /// 从MapEventManager查找玩家参与的MapEvent
        /// </summary>
        private MapEvent FindPlayerMapEvent()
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
