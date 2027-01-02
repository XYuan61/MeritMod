using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵身份层】把"战场上的某个 Agent"绑到"档案里的某位老兵"。
    ///
    /// ⚠️⚠️ **为什么必须新做这一层**（反编译 + 现有代码实证）：
    ///   本项目**从来没有** Agent ↔ 档案的对应关系 —— 采集侧只按兵种聚合（`MeritMissionBehavior` 用
    ///   `agent.Character.StringId` 当 troopId 存计数），结算侧才在池子里**随机撒**战果
    ///   （旧 `ProcessKillsRealistic`：`Veterans.Where(IsAlive && !IsPromoted && TroopId==x && LocationId==y)`
    ///   然后 `_rng.Next(pool.Count)`）。⇒ "战场上第 3 个巴旦木精锐弓手是谁"在系统里没有答案。
    ///   战斗职位的**头顶标记**与**光环 buff** 都要先认出"这个兵是老兵"，因此本类是第一块地基。
    ///
    /// ⭐⭐ **（0.6.0 · 真实记账）本类被改造了三处，改动理由都在下面，别退回旧写法**：
    ///   ① **绑"全员"而不是"老兵"**：旧口径只绑 `IsVeteran || TitleKindId 非空`（那是给"头顶绿点/金点"用的）。
    ///      但记账要的是"每场战斗里**每个**我方士兵对应哪条档案"，只绑老兵等于大部分击杀还是没人认领。
    ///      ⇒ 池子改成**该兵种全部存活未晋升档案**；而"要不要画点/给光环"改由**显示层自己过滤**
    ///      （`MeritVeteranMarkerProvider` 判 `IsVeteran`、`MeritCombatRoleAuraBehavior` 判 `TitleKindId`）。
    ///   ② **随机绑定，⛔ 绝不按战功排序**：旧口径按 `MeritScore` 降序取池（为了让最强的老兵在场上被看到）。
    ///      可是**死亡也要落到档案上**了 —— 按战功排序绑定 = 「上场的就是最强的那些」 = **最强的先死**，
    ///      这是个致命偏差（强者恒强在档案上，却在战场上先阵亡）。⇒ 池子先 Fisher–Yates 打乱再弹。
    ///   ③ **不再受「战斗职位总开关」管辖**：旧代码在 `MeritCombatRoleSystemEnabled` 关掉时直接不绑。
    ///      记账是所有人都要的，不该被"要不要显示头顶圆点"决定绑不绑人 ⇒ 那个门控已删。
    ///      驱动也从"光环/名牌两条链"改成 `MeritMissionBehavior.OnMissionTick` + `OnAgentBuild`（本类自带三重节流）。
    ///
    /// 【生命周期】每场战斗建一次（`Mission` 实例作标记）；`OnAgentRemoved` 即时摘除单个；
    ///   战后由 `MeritCombatRoleAuraBehavior` 统一 `Clear()`。**绝不跨场复用**（Agent 是每场新实例）。
    ///
    /// ⚠️⚠️ **必须"重试到成功"（ 实测踩坑，勿回退）**：
    ///   `Mission.AfterStart` 之后**约 1 秒内 Agent 还没生成**（实测指纹：我们扫的时候场上 0 人，
    ///   引擎 100ms 后才开始 `GetRandomBodyPropertyForTroop::Unique troop index …`）
    ///   ⇒ 第一版写成"建一次就记下 mission、失败也不重试"，结果**整场都认不出老兵**（标记与光环全空）。
    ///   现在：每 1 秒重试一次，直到成功；连续 N 次没进展就停，`NotifyAgentSpawned()`（由行为的
    ///   `OnAgentBuild` 调）会把它唤醒 ⇒ 后续增援/晚生成也能被认出来。
    /// ⚠️ **可增长**：每次重试只绑"还没绑的 Agent + 还没用过的档案"，所以分批生成的部队会陆续被认出，
    ///   不会因为第一次只看见 3 个人就永远只认 3 个。
    /// </summary>
    public static class MeritVeteranBinder
    {
        /// <summary>Agent → 老兵档案（每场战斗一份）</summary>
        private static readonly Dictionary<Agent, VeteranRecord> _bound = new Dictionary<Agent, VeteranRecord>();

        /// <summary>已经用掉的档案（防止同一条档案被绑到两个兵身上）</summary>
        private static readonly HashSet<VeteranRecord> _used = new HashSet<VeteranRecord>();

        /// <summary>
        /// 【最近摘除的绑定】（ 加的保险）：RemoveAgent 摘掉之后仍留一份，供**同一帧稍后**的查询用。
        ///
        /// ⚠️ 为什么需要它：阵亡归属要靠 TryGet(affectedAgent) 认人，而 MissionBehaviors 的回调是**按注册顺序**调的 ——
        ///   MeritCombatRoleAuraBehavior（注册在后，MeritModSubModule.cs:332）会在自己的 OnAgentRemoved 里
        ///   RemoveAgent(affectorAgent)。目前 MeritMissionBehavior（:329）先跑，所以查得到；
        ///   但只要哪天注册顺序被调、或者别的 mod 也来摘，账本就会**静默**把这个人当成"没绑定" ⇒ 战果掉进估算。
        ///   有了这张表，顺序就不再是正确性的前提。
        /// ⚠️ 每场清一次（Clear()），不跨场累积。
        /// </summary>
        private static readonly Dictionary<Agent, VeteranRecord> _recentlyRemoved = new Dictionary<Agent, VeteranRecord>();

        /// <summary>
        /// 【】每个兵种的**待绑池**（已打乱）。懒建、随绑定弹出。
        /// ⚠️ 池子里放的是"还能绑的档案"；用完就是 null ⇒ 该兵种的后续 Agent 绑不上（击杀会进 `UnassignedKills`）。
        /// </summary>
        private static readonly Dictionary<string, List<VeteranRecord>> _freePool = new Dictionary<string, List<VeteranRecord>>();
        private static readonly Dictionary<AgentBuildData, VeteranRecord> _spawnReservations = new Dictionary<AgentBuildData, VeteranRecord>();

        /// <summary>随机源（绑定顺序要随机；⛔ 见类注释 ②）</summary>
        private static readonly Random _rng = new Random();

        /// <summary>集合版本号：绑定表任何变化都 +1（供名牌层判断要不要重建标记，避免每帧比对）</summary>
        private static int _version;

        /// <summary>本表是为哪个 Mission 建的（Mission 实例变了 ⇒ 重建，天然支持连打两场）</summary>
        private static Mission _builtFor;

        /// <summary>重试节流（毫秒）：Agent 生成前的那几秒**必须**反复试，但不能每帧扫全场</summary>
        private const int RetryIntervalMs = 1000;

        /// <summary>连续几次"一点都没认出来"就停止扫描（有兵生成时会被 `NotifyAgentSpawned` 唤醒）</summary>
        private const int MaxIdleAttempts = 3;

        /// <summary>
        /// 保险丝：本场最多绑多少人。
        /// ⚠️  从 400 提到 **1200** —— 因为现在绑的是**全员**（含炮灰），
        ///   千人级会战的场上 Agent 数会顶到 400 以上。仍然只是防极端情况的保险丝。
        /// </summary>
        private const int SanityMaxBound = 1200;

        private static int _lastAttemptTick;
        private static int _idleAttempts;
        private static bool _loggedNoAgents;

        /// <summary>
        /// 【本场累计绑定人数】 修"日志说假话"（维护者 10-22 确认，`内部交接记录` §3.6 第 9 条）：
        ///   `Clear()` 原来打的是 `_bound.Count`（**收尾时还剩几个**），却写成「本场认出过 N 人」——
        ///   实测 pid=708 那一场实际绑了 19 人，日志却写 5（10 个死人被 `RemoveAgent` 摘掉了）。
        ///   ⇒ 现在两条日志都改口径：**累计**用本字段，**收尾剩余**单独标出来。
        /// </summary>
        private static int _totalBoundThisBattle;
        private static bool _loggedSanityCap;

        /// <summary>只读遍历用（不要改它）</summary>
        public static Dictionary<Agent, VeteranRecord> Pairs
        {
            get { return _bound; }
        }

        public static int Count
        {
            get { return _bound.Count; }
        }

        public static int Version
        {
            get { return _version; }
        }

        /// <summary>有新的 Agent 生成（由行为的 `OnAgentBuild` 调）⇒ 允许再扫一轮</summary>
        public static void NotifyAgentSpawned()
        {
            _idleAttempts = 0;
            _lastAttemptTick = 0;
        }

        /// <summary>清空（战后 / 卸载时调；幂等）</summary>
        public static void Clear()
        {
            try
            {
                if (_totalBoundThisBattle > 0)
                {
                    // ⚠️ 口径修正：以前这里打 `_bound.Count` 却写"本场认出过 N 人"⇒ 假话。
                    //    现在：累计 = `_totalBoundThisBattle`；收尾仍绑着 = `_bound.Count`（阵亡者已被摘掉）。
                    MeritDebug.Log("职位", string.Format(
                        "[职位] 身份层已清空（本场累计绑定 {0} 人｜收尾仍绑着 {1} 人）", _totalBoundThisBattle, _bound.Count));
                }
                _bound.Clear();
                _used.Clear();
                _freePool.Clear();
                _spawnReservations.Clear();
                _recentlyRemoved.Clear();
                _builtFor = null;
                _idleAttempts = 0;
                _lastAttemptTick = 0;
                _loggedNoAgents = false;
                _totalBoundThisBattle = 0;
                _version++;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：清空异常", ex);
            }
        }

        /// <summary>单个 Agent 阵亡/移除时即时摘除（避免留下悬挂引用与陈旧标记）</summary>
        public static void RemoveAgent(Agent agent)
        {
            try
            {
                if (agent == null) return;
                VeteranRecord rec;
                if (_bound.TryGetValue(agent, out rec))
                {
                    _bound.Remove(agent);
                    if (rec != null) _recentlyRemoved[agent] = rec;   // 见 _recentlyRemoved 的注释
                    _version++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：摘除异常", ex);
            }
        }

        public static bool TryGet(Agent agent, out VeteranRecord record)
        {
            record = null;
            if (agent == null) return false;
            if (_bound.TryGetValue(agent, out record)) return true;
            // 同一帧里可能已经有人先 RemoveAgent 了（见 _recentlyRemoved）⇒ 用备用表兜住
            return _recentlyRemoved.TryGetValue(agent, out record);
        }

        public static bool IsBoundVeteran(Agent agent)
        {
            return agent != null && _bound.ContainsKey(agent);
        }

        /// <summary>
        /// 【单兵即时绑定】：Agent 一生成就试着绑，别等 1 秒节流的下一次扫描。
        /// 记账要"第一刀就认得人"；等扫描会把开场那几秒的战果全推到估算里。
        /// ⚠️ 英雄（侍从）不走这条 —— 他们要靠 `BoundHeroStringId` 在 `EnsureBuilt` 里认。
        /// </summary>
        public static bool TryBindAgent(Agent agent)
        {
            try
            {
                if (agent == null || !agent.IsActive()) return false;
                Mission mission = Mission.Current;
                if (mission == null) return false;
                if (_builtFor != mission) return false;          // 还没为本场建表 ⇒ 交给 EnsureBuilt
                if (mission.Mode != MissionMode.Battle && mission.Mode != MissionMode.Deployment) return false;
                if (agent.Character == null) return false;
                if (agent.Character.IsHero) return false;       // 英雄走侍从那条
                if (_bound.ContainsKey(agent)) return false;
                if (GetPlayerPartyKey(agent) != MeritDataManager.PlayerPartyLocation) return false;

                string troopId = agent.Character.StringId;
                if (string.IsNullOrEmpty(troopId)) return false;
                if (MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(troopId)) return false; // C2：四+旧亲兵模板只走 SpawnAgent 预留路径

                VeteranRecord rec = PopFreeFor(troopId);
                if (rec == null) return false;

                _bound[agent] = rec;
                _used.Add(rec);
                _totalBoundThisBattle++;
                _version++;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>生成前为亲兵模板预留档案；装备补丁与生成后绑定共用同一条档案。</summary>
        public static bool TryReserveRetainer(AgentBuildData buildData, out VeteranRecord record)
        {
            record = null;
            try
            {
                string troopId = buildData == null || buildData.AgentCharacter == null ? null : buildData.AgentCharacter.StringId;
                if (string.IsNullOrEmpty(troopId) || !MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(troopId)) return false;
                if (_spawnReservations.TryGetValue(buildData, out record)) return record != null;
                if (Mission.Current == null) return false;
                EnsureBuilt();
                record = PopFreeFor(troopId);
                if (record == null) return false;
                if (_used.Contains(record)) return false;
                _used.Add(record);   // 先占位：同一批生成中不会被别的 Agent 再弹到
                _spawnReservations[buildData] = record;
                return true;
            }
            catch { record = null; return false; }
        }

        /// <summary>把生成后 Agent 绑定到生成前预留的亲兵档案。</summary>
        public static bool BindReservedAgent(AgentBuildData buildData, Agent agent)
        {
            try
            {
                VeteranRecord record;
                if (buildData == null || agent == null || !_spawnReservations.TryGetValue(buildData, out record) || record == null) return false;
                _spawnReservations.Remove(buildData);
                if (_bound.ContainsKey(agent)) return false;
                _bound[agent] = record;
                _totalBoundThisBattle++;
                _version++;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 幂等建立本场绑定表。**可以在任何时机调用**（名牌 provider 的 CreateMarkers、光环行为的首个 tick、
        /// `MeritMissionBehavior.OnMissionTick` 都会调），因为 `OnBehaviorInitialize` 太早（那时 Agent 还没生成）。
        /// </summary>
        /// <returns>是否绑上了至少一个人</returns>
        public static bool EnsureBuilt()
        {
            try
            {
                Mission mission = Mission.Current;
                if (mission == null) return false;

                // Mission 实例变了 = 新的一场 ⇒ 全部重置（天然支持连打两场）
                if (_builtFor != mission)
                {
                    _bound.Clear();
                    _used.Clear();
                    _freePool.Clear();
                    _spawnReservations.Clear();
                    _recentlyRemoved.Clear();
                    _builtFor = mission;
                    _idleAttempts = 0;
                    _lastAttemptTick = 0;
                    _loggedNoAgents = false;
                    _totalBoundThisBattle = 0;
                    _version++;
                }

                // ⚠️ ：**这里不再看 `MeritCombatRoleSystemEnabled`。** 记账不归"头顶圆点"那个开关管。
                //    显示层自己过滤（名牌判 IsVeteran、光环判 TitleKindId），见类注释 ③。

                // 已经稳定了（连续几次没进展）⇒ 不再扫；有兵生成时 `NotifyAgentSpawned` 会唤醒
                if (_idleAttempts >= MaxIdleAttempts) return _bound.Count > 0;

                // 重试节流：Agent 生成前那几秒要反复试，但不能每帧扫全场
                int now = Environment.TickCount;
                if (_lastAttemptTick != 0 && (now - _lastAttemptTick) < RetryIntervalMs)
                    return _bound.Count > 0;
                _lastAttemptTick = now;

                // 只在战斗/部署里做（村庄、酒馆、藏身处这类场景没有"老兵上阵"可言）
                if (mission.Mode != MissionMode.Battle && mission.Mode != MissionMode.Deployment)
                {
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null || all.Count == 0)
                {
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                int before = _bound.Count;
                int fieldSoldiers = 0;   // 场上我方普通兵 Agent 总数（日志用：说清"筛掉了多少"）
                int newly = 0;           // 本次扫出来几个新的
                int newlyVeteran = 0;    // 其中战功已够老兵线的
                int newlyTitled = 0;     // 其中持有战斗职位的
                int noPool = 0;          // 有 Agent 但该兵种档案池空了的

                // ⭐ 侍从（已晋升的持有职位者）仍然走 `BoundHeroStringId`：
                //    他们在场上就是**英雄 Agent**，没有"兵种池"可言（ 维护者拍板：晋升继承战斗职位 + 照常生效 + 照旧占名额）。
                Dictionary<string, Agent> heroAgents = new Dictionary<string, Agent>();

                var agents = mission.Agents;
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    if (a == null || !a.IsActive() || !a.IsHuman) continue;

                    if (a.Character != null && a.Character.IsHero)
                    {
                        // 英雄不进普通兵那条路；但要收进 heroAgents，供下面"继承战斗职位的侍从"分支认人
                        if (!_bound.ContainsKey(a))
                        {
                            string hid = a.Character.StringId;
                            if (!string.IsNullOrEmpty(hid)) heroAgents[hid] = a;
                            try
                            {
                                // ⚠️ `HeroObject` 在 `CharacterObject` 上（`BasicCharacterObject` 没有）⇒ 必须先转
                                TaleWorlds.CampaignSystem.CharacterObject co = a.Character as TaleWorlds.CampaignSystem.CharacterObject;
                                TaleWorlds.CampaignSystem.Hero hh = co != null ? co.HeroObject : null;
                                if (hh != null && !string.IsNullOrEmpty(hh.StringId)) heroAgents[hh.StringId] = a;
                            }
                            catch { }
                        }
                        continue;
                    }

                    if (a.Character == null) continue;
                    if (_bound.ContainsKey(a)) continue;                        // 已经认过了（支持分批生成）
                    if (GetPlayerPartyKey(a) != MeritDataManager.PlayerPartyLocation) continue;

                    string troopId = a.Character.StringId;
                    if (string.IsNullOrEmpty(troopId)) continue;
                    if (MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(troopId)) continue; // C2：四+旧亲兵模板不在扫描池里抢配
                    fieldSoldiers++;

                    if (before + newly >= SanityMaxBound)
                    {
                        if (!_loggedSanityCap)
                        {
                            _loggedSanityCap = true;
                            MeritModSubModule.LogInfo("[职位] 绑定人数触到保险丝 " + SanityMaxBound
                                + "（极罕见；本场只绑前 " + SanityMaxBound + " 人，记账其余部分会走估算）");
                        }
                        break;
                    }

                    VeteranRecord rec = PopFreeFor(troopId);
                    if (rec == null) { noPool++; continue; }

                    _bound[a] = rec;
                    _used.Add(rec);
                    newly++;
                    if (rec.IsVeteran) newlyVeteran++;
                    if (!string.IsNullOrEmpty(rec.TitleKindId)) newlyTitled++;
                }

                // ③ 侍从（已晋升的持有职位者）：按 `BoundHeroStringId` 认人。
                //    ⚠️ 只绑"**带战斗职位**"的侍从：没战斗职位的侍从不挂标记、也不给光环（与在役老兵同一口径）。
                int newlySquires = 0;
                List<string> squirePicked = new List<string>();
                for (int i = 0; i < all.Count; i++)
                {
                    if (before + newly + newlySquires >= SanityMaxBound) break;   // 保险丝
                    VeteranRecord rec = all[i];
                    if (rec == null || !rec.IsPromoted || !rec.IsAlive) continue;
                    if (string.IsNullOrEmpty(rec.TitleKindId)) continue;          // 没战斗职位 ⇒ 不绑
                    if (string.IsNullOrEmpty(rec.BoundHeroStringId)) continue;
                    if (_used.Contains(rec)) continue;                            // 同一条档案只绑一个人

                    Agent heroAgent;
                    if (!heroAgents.TryGetValue(rec.BoundHeroStringId, out heroAgent)) continue;   // 本人不在场上
                    if (heroAgent == null || !heroAgent.IsActive()) continue;
                    if (_bound.ContainsKey(heroAgent)) continue;

                    _bound[heroAgent] = rec;
                    _used.Add(rec);
                    newlySquires++;
                    if (squirePicked.Count < 12) squirePicked.Add(MeritCombatRoleService.DescribeVeteran(rec));
                }

                if (newly <= 0 && newlySquires <= 0)
                {
                    // 场上有我方兵、但档案池里没有能对上的（例如刚上任的新兵种还没建档 / 该兵种档案全绑完了）
                    // ⚠️  修"日志说假话"：以前**场上一个人都还没生成**时也会打这句"本场没认出人"
                    //    （实测 pid=708 12:33:25 就是开场那一刻），害得排查时以为绑定坏了。
                    //    ⇒ 现在只有"**场上确实有我方单位**却一个都没认出来"才报。
                    if (!_loggedNoAgents && _bound.Count == 0 && (fieldSoldiers > 0 || heroAgents.Count > 0))
                    {
                        _loggedNoAgents = true;
                        MeritDebug.Log("职位", string.Format(
                            "[身份] ★认不出人★ 场上有我方普通兵 {0} 位（其中 {1} 位所属兵种的档案池已空）、英雄 {2} 位，但一个都没匹配上（在役档案需位置=主队；侍从需带衔且本人到场）",
                            fieldSoldiers, noPool, heroAgents.Count));
                    }
                    _idleAttempts++;
                    return _bound.Count > 0;
                }

                _version++;
                _idleAttempts = 0;
                _totalBoundThisBattle += newly + newlySquires;
                if (newly > 0)
                {
                    MeritDebug.Log("职位", string.Format(
                        "[身份] 绑定 {0} 人（本场累计 {1}；场上我方普通兵 {2} 位；其中老兵 {3} / 带职位 {4}）⇒ 记账将按人落账",
                        newly, _bound.Count, fieldSoldiers, newlyVeteran, newlyTitled));
                }
                if (newlySquires > 0)
                {
                    MeritDebug.Log("职位", string.Format(
                        "[职位] 另有 {0} 位侍从**继承**了战斗职位并照常生效（本场累计绑定 {1} 人）：{2}",
                        newlySquires, _bound.Count, string.Join("、", squirePicked.ToArray())));
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("老兵身份层：建立异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 从该兵种的待绑池里弹一条**随机**档案（池懒建 + 已打乱）。
        /// ⚠️ 返回 null = 该兵种没有可绑的档案了 ⇒ 这个 Agent 这一场都绑不上（他的击杀会进 `UnassignedKills`）。
        /// </summary>
        private static VeteranRecord PopFreeFor(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;

            List<VeteranRecord> pool;
            if (!_freePool.TryGetValue(troopId, out pool))
            {
                pool = BuildFreePool(troopId);
                _freePool[troopId] = pool;
            }

            while (pool.Count > 0)
            {
                int last = pool.Count - 1;
                VeteranRecord r = pool[last];
                pool.RemoveAt(last);
                if (r == null) continue;
                if (_used.Contains(r)) continue;
                if (!r.IsAlive || r.IsPromoted) continue;         // 战中可能刚好被标死/晋升 ⇒ 跳过
                if (MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(troopId) ? (!r.IsRetainer || !string.Equals(MeritMod.Retainer.RetainerService.GetRecordRetainerTroopId(r), troopId, StringComparison.Ordinal)) : r.IsRetainer) continue;
                return r;
            }
            return null;
        }

        /// <summary>
        /// 建"该兵种的可绑档案"池：原兵种档案排除亲兵；亲兵模板只取存活未晋升亲兵。全部 **Fisher–Yates 打乱**。
        /// ⛔ 绝不能按 `MeritScore` 排序 —— 死亡现在也落到档案上了，按战功排序绑定等于"最强的先上场、最强的先死"。
        /// </summary>
        private static List<VeteranRecord> BuildFreePool(string troopId)
        {
            var list = new List<VeteranRecord>();
            List<VeteranRecord> all = MeritDataManager.Veterans;
            if (all == null) return list;

            for (int i = 0; i < all.Count; i++)
            {
                VeteranRecord v = all[i];
                if (v == null) continue;
                if (!v.IsAlive || v.IsPromoted) continue;
                if (MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(troopId))
                {
                    if (!v.IsRetainer) continue;
                    if (!string.Equals(MeritMod.Retainer.RetainerService.GetRecordRetainerTroopId(v), troopId, StringComparison.Ordinal)) continue;
                }
                else
                {
                    if (v.IsRetainer || v.TroopId != troopId) continue;
                }
                if (v.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                if (_used.Contains(v)) continue;
                list.Add(v);
            }

            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                VeteranRecord tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
            return list;
        }

        /// <summary>
        /// 取 Agent 所属的"可追踪部队位置键"：玩家主队 = `player_party`，其余一律 null（本层只认主队）。
        /// ⚠️ 判据与 `MeritMissionBehavior.GetTrackedPartyKey` 完全一致（两种 Origin 都要认，
        ///    玩家方实战常见的是 `PartyGroupAgentOrigin`）。
        /// </summary>
        private static string GetPlayerPartyKey(Agent agent)
        {
            try
            {
                if (agent == null || agent.Origin == null) return null;

                PartyBase pb = null;
                PartyAgentOrigin paOrigin = agent.Origin as PartyAgentOrigin;
                if (paOrigin != null) pb = paOrigin.Party;
                else
                {
                    PartyGroupAgentOrigin pgOrigin = agent.Origin as PartyGroupAgentOrigin;
                    if (pgOrigin != null) pb = pgOrigin.Party;
                }
                if (pb == null) return null;

                MobileParty mp = pb.MobileParty;
                if (mp == null) return null;
                return mp == MobileParty.MainParty ? MeritDataManager.PlayerPartyLocation : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
