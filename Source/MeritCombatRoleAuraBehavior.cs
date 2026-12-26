using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 一名友军身上**最终生效**的光环加成（由 `MeritCombatRoleAuraBehavior` 每秒重算，由 `MeritAgentStatPatches` 读取后叠加）。
    ///
    /// ⭐ 【叠加规则（ 维护者拍板定稿）】**同一属性只取最强的那一条，不叠加**：
    ///   编队里 1 个还是 12 个同类战斗职位，效果**完全一样**（`Accumulate` 里逐属性取最优，乘算项取更优的一侧）。
    ///   ⚠️ 为什么必须这样：旧实现是"同类相加 / 相乘"，模拟过 12 个同类同队的极端情形 ——
    ///     速度能到 ×192、固定减伤 −132（对普通部队**完全免疫**）、散布 ×1e-12 ⇒ 直接无敌。（减伤后来已改成"加血量"，见下）
    ///   不同属性之间**照旧各自生效**（移速 / 近战伤害 / 护甲 / 散布装填 / 血量上限互不干扰）。
    ///   数值本身在 `MergeKind` 里，全部乘 MCM 的「战斗职位强度倍率」。
    /// </summary>
    public sealed class MeritCombatRoleBuff
    {
        /// <summary>移速乘算（1 = 无加成）</summary>
        public float SpeedMult = 1f;
        /// <summary>近战伤害加算</summary>
        public float MeleeDamageAdd;
        /// <summary>四部位护甲加算</summary>
        public float ArmorAdd;
        /// <summary>命中散布乘算（**小于 1 = 更准**）</summary>
        public float AccuracyMult = 1f;
        /// <summary>装填速度乘算</summary>
        public float ReloadMult = 1f;
        /// <summary>
        /// 【血量上限加成】该单位血量上限 +N（护佑者战斗职位；维护者  定：**基础 5 点 × 战功档**）。
        /// ⚠️ 血量**不在** `AgentDrivenProperties` 里（那 98 个字段没有 MaxHealth）⇒ 由 `MeritAgentStatPatches`
        ///   直接写 `Agent.BaseHealthLimit` / `HealthLimit`（**只补增量**，详见那里的 `ApplyHealthBonus`）。
        /// ⚠️ 为什么把"固定减伤"换成"加血"：减伤是**把伤害抹成 0**，战功一高就"打不死"（模拟过：3 万战功 ⇒ 减伤 31
        ///   ⇒ 25 伤的攻击全部归零）；血量是**有限资源**，加多少都还能被打死。
        /// </summary>
        public float HealthAdd;
        /// <summary>
        /// 【骑乘速度乘算】掠袭者战斗职位（维护者  加）：**马速与起步加速** 各乘一次（1 = 无加成）。
        /// ⚠️ 马速在 `AgentDrivenProperties` 里是**独立字段** `MountSpeed`（`DrivenProperty.MountSpeed = 93`）
        ///   与 `MountDashAccelerationMultiplier` —— 和步兵用的 `MaxSpeedMultiplier` **不是一回事**
        ///   （骑乘时移动主要由马决定，`MaxSpeedMultiplier` 能不能传导到马速属 native 行为、无法从反编译证明）。
        ///   所以想精确加速骑兵，就直接写这两个字段（见 `MeritAgentStatPatches`）。
        /// </summary>
        public float MountSpeedMult = 1f;
        /// <summary>提供这条加成的老兵显示名（日志用）</summary>
        public string Source;

        /// <summary>是否等于"没有加成"（全默认值）</summary>
        public bool IsEmpty
        {
            get
            {
                return SpeedMult == 1f && MeleeDamageAdd == 0f && ArmorAdd == 0f
                       && AccuracyMult == 1f && ReloadMult == 1f && HealthAdd == 0f && MountSpeedMult == 1f;
            }
        }

        /// <summary>数值是否与另一条相同（判断要不要立刻刷新该单位的属性）</summary>
        public bool SameAs(MeritCombatRoleBuff other)
        {
            if (other == null) return false;
            return SpeedMult == other.SpeedMult
                   && MeleeDamageAdd == other.MeleeDamageAdd
                   && ArmorAdd == other.ArmorAdd
                   && AccuracyMult == other.AccuracyMult
                   && ReloadMult == other.ReloadMult
                   && HealthAdd == other.HealthAdd
                   && MountSpeedMult == other.MountSpeedMult;
        }
    }

    /// <summary>
    /// 光环状态的**唯一容器**：行为负责算，属性补丁负责读。两边都只碰这里，避免互相持有引用。
    /// ⚠️ 每个 Mission 一份（`Clear()` 在战后/卸载时调）；键是 Agent 实例 —— 由于战斗内 Agent 不会被回收复用，
    ///   配合 `OnAgentRemoved` 摘除即可，不需要实体指针。
    /// </summary>
    public static class MeritCombatRoleAuraState
    {
        private static Dictionary<Agent, MeritCombatRoleBuff> _buffs = new Dictionary<Agent, MeritCombatRoleBuff>();

        public static int Count
        {
            get { return _buffs.Count; }
        }

        public static bool HasAny
        {
            get { return _buffs.Count > 0; }
        }

        public static bool TryGet(Agent agent, out MeritCombatRoleBuff buff)
        {
            buff = null;
            if (agent == null) return false;
            return _buffs.TryGetValue(agent, out buff);
        }

        public static void Replace(Dictionary<Agent, MeritCombatRoleBuff> next)
        {
            _buffs = next ?? new Dictionary<Agent, MeritCombatRoleBuff>();
        }

        public static void Remove(Agent agent)
        {
            if (agent == null) return;
            _buffs.Remove(agent);
            _healthApplied.Remove(agent);
        }

        // ── 【血量加成的增量登记】⭐ 护佑者用 ──
        //   ⚠️ 为什么必须单独记：属性（护甲/移速那些）每次重算都会被原生覆盖 ⇒ 我们的 Postfix 重新叠加即可，天然幂等；
        //      而**血量上限是直接写在 Agent 上的**（`BaseHealthLimit` / `HealthLimit`），
        //      如果每次重算都 `+=` 就会无限涨 —— 那就又变回无敌了。
        //      ⇒ 这里只记"已经补了多少"，Postfix 里按 **差值** 补/撤。
        private static readonly Dictionary<Agent, float> _healthApplied = new Dictionary<Agent, float>();

        /// <summary>该单位当前已经吃到多少血量上限加成（没吃到返回 0）</summary>
        public static float GetAppliedHealth(Agent agent)
        {
            if (agent == null) return 0f;
            float v;
            return _healthApplied.TryGetValue(agent, out v) ? v : 0f;
        }

        /// <summary>登记/更新"已经补了多少血量上限"</summary>
        public static void SetAppliedHealth(Agent agent, float value)
        {
            if (agent == null) return;
            _healthApplied[agent] = value;
        }

        public static void Clear()
        {
            if (_buffs.Count > 0)
            {
                MeritDebug.Log("职位", string.Format("[职位] 光环状态已清空（覆盖过 {0} 名友军）", _buffs.Count));
            }
            _buffs = new Dictionary<Agent, MeritCombatRoleBuff>();
            _healthApplied.Clear();
        }
    }

    /// <summary>
    /// 【职位加成】老兵按战斗职位给**半径内的友军**加成。
    ///
    /// ⚠️⚠️ **两条硬约束（都是反编译实证，违反就会"buff 时有时无"或卡帧）**：
    /// 1. **绝不能每帧硬写属性**：`AgentDrivenProperties` 会在出生/上马/换装/换武器/队长变更等时机被
    ///    `SandboxAgentStatCalculateModel.UpdateAgentStats` **整体重算覆盖**（它最后是 `= bonuses.ResultNumber`），
    ///    全树**没有**周期性全量重算 ⇒ 每帧硬写的值迟早被打回。**正解**：本类只维护"谁吃到什么加成"，
    ///    真正的属性写入放在 `MeritAgentStatPatches`（Postfix `Agent.UpdateAgentStats`），每次重算后**重新叠加**。
    /// 2. **范围检索不能每帧跑**：`Mission.GetNearbyAllyAgents` 内部走 native 且**持全局锁**
    ///    （`Mission.cs:912/2332`、一次 40 个 id 循环）⇒ 这里按 **1 秒**节流，且只对"有战斗职位的老兵"（有上限）发起。
    ///    返回的 `MBList` 是**复用容器**（原生会 `Clear()` 它）⇒ 只在本方法内用，绝不存引用。
    ///
    /// 【成员变化要立刻生效】进入/离开光环、或加成数值变了 ⇒ 对该 Agent 调一次 `UpdateAgentStats()`
    ///   （重新跑模型 ⇒ 覆盖旧值 ⇒ 我们的 Postfix 再按新表叠加），这样撤销加成也是"重算 + 不叠加"，
    ///   **不需要我们手动回滚任何数值**。
    /// </summary>
    public sealed class MeritCombatRoleAuraBehavior : MissionBehavior
    {
        public override MissionBehaviorType BehaviorType
        {
            get { return MissionBehaviorType.Other; }
        }

        private const float RecalcInterval = 1f;

        /// <summary>范围检索的复用容器（原生约定：调用方提供、被调方 Clear 后填充，**不要存引用**）</summary>

        /// <summary>上一轮"谁吃到了加成"，用于检测进入/离开</summary>
        private readonly Dictionary<Agent, MeritCombatRoleBuff> _previous = new Dictionary<Agent, MeritCombatRoleBuff>();

        private float _timer = RecalcInterval;   // 进场立刻算一次（省得等 1 秒）
        private int _lastLoggedAllies = -1;
        private int _lastLoggedTitled = -1;
        /// <summary>上次打光环日志的时刻（毫秒，Environment.TickCount）—— 用于降噪：最快 10 秒一行</summary>
        private int _lastAuraLogTick;

        public override void OnBehaviorInitialize()
        {
            base.OnBehaviorInitialize();
            try
            {
                // ⚠️ 属性补丁的挂载点：**绝不在模块加载期挂引擎热方法**（本项目踩过崩溃）
                // ⚠️ 光环开关关闭时就**完全不挂**这个补丁 —— 既是省开销，也是给维护者一个"分诊开关"：
                //    万一怀疑属性叠加那条路有问题，把 MCM 的「职位加成加成」关掉再进一场战斗即可隔离
                //    （标记功能不受影响）。
                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg == null || cfg.MeritCombatRoleAuraEnabled)
                {
                    MeritAgentStatPatches.Attach();
                // ⛔ `MeritFlatDamageReductionPatch` **已停用**（ 维护者把护佑者从"固定减伤"改成"加血量上限"）
                //    —— 文件保留不删（静默归档），这里不再挂它。
                }
                else
                {
                    MeritDebug.Log("职位", "[职位] 光环加成已关闭 ⇒ 本场不挂 Agent.UpdateAgentStats 补丁（标记照常显示）");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：补丁挂载异常", ex);
            }
        }

        public override void OnMissionTick(float dt)
        {
            try
            {
                // ① 老兵头顶标记层：**每帧**驱动（Alt 判据、屏幕坐标都要跟手，不能按秒节流）
                //    ⚠️ 战斗里原生没有名牌层（`SandBoxMissionViews` 只在城镇/村庄等任务里创建它），
                //       所以这一层是我们自己建的 —— 见 `MeritVeteranMarkerOverlay` 的头注。
                try
                {
                    TaleWorlds.MountAndBlade.View.Screens.MissionScreen screen =
                        TaleWorlds.ScreenSystem.ScreenManager.TopScreen
                        as TaleWorlds.MountAndBlade.View.Screens.MissionScreen;
                    if (screen != null) MeritVeteranMarkerOverlay.Tick(screen, dt);
                    else MeritVeteranMarkerOverlay.Destroy("已不在战斗屏幕");
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("职位标记层：驱动异常", ex);
                }

                // ② ⛔ **已停用（维护者  拍板）**：不再去改原生那块"友军旗帜牌"的边框贴图
                //    （`MeritVeteranLabelPlate` 那条路：换 `DiffuseMap2` 试了两轮，黑边始终没变金）
                //    ⇒ 老兵标记改走"**绿点/金点**"（`MeritVeteranMarkerProvider` + `MeritSpriteLoader` 的样式负责）。
                //    代码保留在 `MeritVeteranLabelPlate.cs`（含"原生贴图文字图诊断"），需要时再启用。

                // ③ 光环：按秒重算（范围检索内部有全局锁，绝不能每帧跑）
                _timer += dt;
                if (_timer < RecalcInterval) return;
                _timer = 0f;
                Recalculate();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：tick 异常", ex);
            }
        }

        /// <summary>
        /// 有 Agent 被生成（含我方增援）⇒ 唤醒身份层再扫一轮。
        /// ⚠️ 必须在这里唤醒：身份层为了不每帧扫全场，连续几次没认出就会停下；
        ///   而战场上 Agent 是在 `Mission.AfterStart` **之后**才逐个生成的（实测晚约 100ms~数秒）。
        /// </summary>
        public override void OnAgentBuild(Agent agent, Banner banner)
        {
            base.OnAgentBuild(agent, banner);
            try
            {
                MeritVeteranBinder.NotifyAgentSpawned();
            }
            catch { }

        }

        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
        {
            base.OnAgentRemoved(affectedAgent, affectorAgent, agentState, blow);
            try
            {
                MeritVeteranBinder.RemoveAgent(affectedAgent);   // 老兵阵亡 ⇒ 摘下标记
                MeritCombatRoleAuraState.Remove(affectedAgent);
                _previous.Remove(affectedAgent);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：摘除阵亡单位异常", ex);
            }
        }

        public override void OnRemoveBehavior()
        {
            Cleanup("OnRemoveBehavior");
            base.OnRemoveBehavior();
        }

        public override void OnEndMissionInternal()
        {
            Cleanup("OnEndMissionInternal");
            base.OnEndMissionInternal();
        }

        /// <summary>卸补丁 + 拆标记层 + 清状态（幂等：两个生命周期回调都会调）</summary>
        private void Cleanup(string source)
        {
            try
            {
                MeritAgentStatPatches.Detach(source);
                // ⛔ 伤害结算补丁已停用（见 OnBehaviorInitialize 里的说明），不再需要卸
                MeritVeteranMarkerOverlay.Destroy(source);

                MeritCombatRoleAuraState.Clear();
                _previous.Clear();
                MeritVeteranBinder.Clear();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：清理异常", ex);
            }
        }

        /// <summary>每秒重算一次"谁吃到什么加成"；成员或数值变化时立刻刷新受影响单位的属性</summary>
        private void Recalculate()
        {
            Dictionary<Agent, MeritCombatRoleBuff> next = new Dictionary<Agent, MeritCombatRoleBuff>();
            List<string> detailLines = new List<string>();   // 日志用：每位带衔老兵一句人话
            int titled = 0;
            float scaleForLog = 1f;                          // 方法级：日志段也要用（try 里赋值）

            try
            {
                // 身份层可能还没建（首个 tick 常常早于任何标记请求）
                MeritVeteranBinder.EnsureBuilt();

                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                bool auraOn = cfg == null || cfg.MeritCombatRoleAuraEnabled;
                float scale = cfg != null ? cfg.MeritCombatRolePowerScale / 100f : 1f;
                scaleForLog = scale;

                Mission mission = Mission.Current;
                if (auraOn && scale > 0f && mission != null)
                {
                    // ⭐【范围：按编队生效】（维护者 ："就类似队长那种，只在一个队伍生效"）
                    //   每位带衔老兵把加成并进**他自己所在的那个编队**（`veteran.Formation`）；
                    //   同编队里多个老兵 ⇒ **同一属性取最强、不叠加**；**「只加本人」的种类（`kind.SelfOnly`：战狂 / 冠军 / 神选）只加在自己一个人身上**、不发给编队。
                    //   ⚠️ 这类人**照旧吃编队里其他老兵的光环**（他的自加成与编队加成在他身上叠加）。
                    Dictionary<Formation, MeritCombatRoleBuff> byFormation = new Dictionary<Formation, MeritCombatRoleBuff>();
                    Dictionary<Formation, List<string>> namesByFormation = new Dictionary<Formation, List<string>>();

                    foreach (KeyValuePair<Agent, VeteranRecord> kv in MeritVeteranBinder.Pairs)
                    {
                        Agent veteran = kv.Key;
                        VeteranRecord rec = kv.Value;
                        if (veteran == null || !veteran.IsActive() || rec == null) continue;
                        // ：战斗职位只属于亲兵团；侍从/普通士兵即使有残留字段也不生效
                        if (!rec.IsRetainer || rec.IsPromoted) continue;

                        MeritCombatRoleKind kind = MeritCombatRoleData.Find(rec.TitleKindId);
                        if (kind == null) continue;      // 未任命的老兵只挂标记、不给光环
                        titled++;

                        int factor = TierFactor(rec);    // ⭐ 随战功分档：每 1000 战功，效果再 +100%

                        // 只加本人的种类（战狂 / 冠军 / 神选）：五条效果全给 + 上三路熟练度等效 —— **只加在他自己身上**
                        if (kind.SelfOnly)
                        {
                            MeritCombatRoleBuff self;
                            if (!next.TryGetValue(veteran, out self)) { self = new MeritCombatRoleBuff(); next[veteran] = self; }
                            MergeBerserkSelf(self, factor, scale, rec);
                            if (detailLines.Count < 12)
                            {
                                detailLines.Add(string.Format("{0}（{1}·仅本人）：{2}",
                                    MeritCombatRoleService.DescribeVeteran(rec), kind.Name, DescribeEffect(kind, factor, scale)));
                            }
                            continue;
                        }

                        Formation formation = veteran.Formation;
                        if (formation == null)
                        {
                            // 没有编队（落单等）⇒ 只加给自己
                            MeritCombatRoleBuff solo;
                            if (!next.TryGetValue(veteran, out solo)) { solo = new MeritCombatRoleBuff(); next[veteran] = solo; }
                            MergeKind(solo, kind, factor, scale, rec);
                            continue;
                        }

                        MeritCombatRoleBuff fb;
                        if (!byFormation.TryGetValue(formation, out fb)) { fb = new MeritCombatRoleBuff(); byFormation[formation] = fb; }
                        // ⭐ 先算成"这位老兵自己的一条"，再按"**同属性取最强、不叠加**"并进编队表
                        //   （⚠️ 不能直接 MergeKind 进编队表 —— 那是 `+=` / `*=`，会把同编队多个老兵加在一起）
                        MeritCombatRoleBuff one = new MeritCombatRoleBuff();
                        MergeKind(one, kind, factor, scale, rec);
                        Accumulate(fb, one);

                        List<string> names;
                        if (!namesByFormation.TryGetValue(formation, out names)) { names = new List<string>(); namesByFormation[formation] = names; }
                        if (names.Count < 4) names.Add(MeritCombatRoleService.DescribeVeteran(rec) + "（" + DescribeEffect(kind, factor, scale) + "）");
                    }

                    // 把每个编队的加成发给它的全体成员（编队里"只加本人"的那几位身上于是"自加成 + 编队加成"叠加）
                    foreach (KeyValuePair<Formation, MeritCombatRoleBuff> kv in byFormation)
                    {
                        Formation formation = kv.Key;
                        MeritCombatRoleBuff fb = kv.Value;
                        int covered = 0;
                        List<string> names;
                        namesByFormation.TryGetValue(formation, out names);

                        formation.ApplyActionOnEachUnit(delegate(Agent unit)
                        {
                            if (unit == null || !unit.IsActive() || !unit.IsHuman) return;
                            MeritCombatRoleBuff buff;
                            if (!next.TryGetValue(unit, out buff)) { buff = new MeritCombatRoleBuff(); next[unit] = buff; }
                            Accumulate(buff, fb);
                            covered++;
                        });

                        if (covered > 0 && detailLines.Count < 12)
                        {
                            detailLines.Add(string.Format("{0}（{1} 人）：{2}", formation.FormationIndex, covered,
                                names != null && names.Count > 0 ? string.Join("、", names.ToArray()) : "有带衔老兵"));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：重算异常", ex);
            }

            // ① 先换表（补丁读的就是它），② 再挑出"进入 / 离开 / 数值变了"的单位强制刷新属性
            MeritCombatRoleAuraState.Replace(next);
            try
            {
                foreach (KeyValuePair<Agent, MeritCombatRoleBuff> kv in _previous)
                {
                    Agent a = kv.Key;
                    if (a == null || !a.IsActive()) continue;
                    MeritCombatRoleBuff now;
                    bool stillIn = next.TryGetValue(a, out now);
                    if (!stillIn || !now.SameAs(kv.Value)) Refresh(a);
                }
                foreach (KeyValuePair<Agent, MeritCombatRoleBuff> kv in next)
                {
                    Agent a = kv.Key;
                    if (a == null || !a.IsActive()) continue;
                    if (!_previous.ContainsKey(a)) Refresh(a);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：刷新属性异常", ex);
            }

            _previous.Clear();
            foreach (KeyValuePair<Agent, MeritCombatRoleBuff> kv in next) _previous[kv.Key] = kv.Value;

            // ⚠️ 日志降噪（ 维护者反馈"每秒刷一行太吵"）：覆盖人数每帧都在抖（20→21→20…），
            //    所以**只在"带衔老兵数变化"或"距上次 ≥10 秒"时**打一行，其余静默
            bool titledChanged = titled != _lastLoggedTitled;
            int nowTick = Environment.TickCount;
            if (titledChanged || (nowTick - _lastAuraLogTick) >= 10000)
            {
                _lastLoggedTitled = titled;
                _lastLoggedAllies = next.Count;
                _lastAuraLogTick = nowTick;

                if (titled <= 0)
                {
                    MeritDebug.Log("职位", "[职位] 光环：本场没有带衔老兵，未加成任何人");
                }
                else if (next.Count <= 0)
                {
                    MeritDebug.Log("职位", string.Format("[职位] 光环：带衔老兵 {0} 位，但暂时没有任何编队成员吃到加成（老兵可能还没进编队）", titled));
                }
                else
                {
                    MeritDebug.Log("职位", string.Format("[职位] 光环生效：带衔老兵 {0} 位 ⇒ 覆盖我方 {1} 人（按编队生效、**同一属性取最强不叠加**、强度 {2}%）｜{3}",
                        titled, next.Count,
                        MeritMod.MeritModSettings.Instance != null ? MeritMod.MeritModSettings.Instance.MeritCombatRolePowerScale : 100,
                        string.Join("；", detailLines.ToArray())));
                }
            }
        }

        /// <summary>把该战斗职位的效果拼成人话（与 `MergeKind` 的数值一一对应，改数值记得一起改）</summary>
        private static string DescribeEffect(MeritCombatRoleKind kind, int factor, float scale)
        {
            float f = factor * scale;
            if (kind == MeritCombatRoleData.Command) return string.Format("移速 +{0:F0}%（战功档 {1} 倍）", 5f * f, factor);
            if (kind == MeritCombatRoleData.Vanguard) return string.Format("近战伤害 +{0:F2}（战功档 {1} 倍）", 0.10f * f, factor);
            if (kind == MeritCombatRoleData.Bulwark) return string.Format("四部位护甲各 +{0:F0}（战功档 {1} 倍）", 1f * f, factor);
            if (kind == MeritCombatRoleData.Marksman) return string.Format("散布 -{0:F0}%、装填 +{1:F0}%（战功档 {2} 倍）", 10f * f, 10f * f, factor);
            if (kind == MeritCombatRoleData.Inspire) return string.Format("血量上限 +{0:F0}（战功档 {1} 倍）", 5f * f, factor);
            if (kind == MeritCombatRoleData.Raider) return string.Format("骑乘速度 ×{0:F2}（战功档 {1} 倍）", 1f + 0.05f * f, factor);
            if (kind.SelfOnly) return string.Format("本人六条全吃（战功档 {0} 倍）+ 上三路熟练度 +{1:F0}", factor, 10f * f);
            return "效果未知";
        }

        /// <summary>
        /// ⭐ 随战功分档（维护者  拍板）：**每 1000 战功，效果再 +100%**（加法，不是翻番）。
        ///   ⇒ 0 战功 = 1 倍（基础值）、1000 = 2 倍、2000 = 3 倍、3000 = 4 倍……**不封顶**。
        /// </summary>
        public static int TierFactor(VeteranRecord rec)
        {
            if (rec == null) return 1;
            int tier = rec.MeritScore / 1000;
            if (tier < 0) tier = 0;
            return 1 + tier;
        }

        /// <summary>
        /// 把一条加成**并进**目标 —— ⭐ **同一属性取最强，不叠加**（维护者  拍板）。
        ///   · 乘算项：取"对单位更有利"的一侧（移速/装填取更大，散布取更小）；
        ///   · 加算项：取更大的一方。
        ///   ⇒ 编队里 N 个同类战斗职位 = **只按最强的那一个算**；不同属性互不干扰，照旧各自生效。
        ///   ⚠️ 编队内老兵之间、以及"只加本人"种类（战狂/冠军/神选）与编队加成之间，都走这里 ——
        ///     所以那三位**照旧吃得到**编队里更强的那些加成（谁的某项更强就用谁的）。
        ///   `Source`（谁给的加成）跟着"更强的那一条"走，日志才说得清是谁在起作用。
        /// </summary>
        public static void Accumulate(MeritCombatRoleBuff dst, MeritCombatRoleBuff src)
        {
            if (dst == null || src == null) return;
            bool srcWins = false;
            if (src.SpeedMult > dst.SpeedMult) { dst.SpeedMult = src.SpeedMult; srcWins = true; }
            if (src.MeleeDamageAdd > dst.MeleeDamageAdd) { dst.MeleeDamageAdd = src.MeleeDamageAdd; srcWins = true; }
            if (src.ArmorAdd > dst.ArmorAdd) { dst.ArmorAdd = src.ArmorAdd; srcWins = true; }
            if (src.AccuracyMult < dst.AccuracyMult) { dst.AccuracyMult = src.AccuracyMult; srcWins = true; }   // 散布：越小越强
            if (src.ReloadMult > dst.ReloadMult) { dst.ReloadMult = src.ReloadMult; srcWins = true; }
            if (src.HealthAdd > dst.HealthAdd) { dst.HealthAdd = src.HealthAdd; srcWins = true; }
            if (src.MountSpeedMult > dst.MountSpeedMult) { dst.MountSpeedMult = src.MountSpeedMult; srcWins = true; }
            if (srcWins && !string.IsNullOrEmpty(src.Source)) dst.Source = src.Source;
            else if (string.IsNullOrEmpty(dst.Source) && !string.IsNullOrEmpty(src.Source)) dst.Source = src.Source;
        }

        /// <summary>
        /// 【面板用】**单人单战斗职位**的加成（与战斗中完全同一算法 —— 面板显示 == 实战生效，别再另写一套）。
        /// </summary>
        public static MeritCombatRoleBuff BuildSingleBuff(MeritCombatRoleKind kind, int factor, float scale, VeteranRecord source)
        {
            MeritCombatRoleBuff b = new MeritCombatRoleBuff();
            try
            {
                if (kind != null) MergeKind(b, kind, factor, scale, source);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：单人加成计算异常", ex);
            }
            return b;
        }

        /// <summary>【面板用】某个持有职位者自己的效果文案（与战斗日志同一套描述）</summary>
        public static string DescribeHolderEffect(VeteranRecord rec)
        {
            try
            {
                if (rec == null) return "—";
                MeritCombatRoleKind kind = MeritCombatRoleData.Find(rec.TitleKindId);
                if (kind == null) return "未任命";
                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                float scale = cfg != null ? cfg.MeritCombatRolePowerScale / 100f : 1f;
                return DescribeEffect(kind, TierFactor(rec), scale);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：效果描述异常", ex);
                return "—";
            }
        }

        /// <summary>
        /// 【只加本人·战狂 / 冠军 / 神选】前 6 条效果全给一遍 + **上三路熟练度等效**。
        /// ⚠️ 士兵的熟练度来自**兵种模板**（全世界共用 `CharacterObject`，就地改会污染所有同兵种、且读档留不下），
        ///   所以这里用**等效战斗属性**去逼近「活力/控制/耐力 三项属性下的熟练度 +10 × 战功档」：
        ///   · 活力（单手/双手/长杆）→ 近战伤害 +2%；· 控制（弓/弩/投掷）→ 散布 -2%、装填 +2%；· 耐力（骑术/运动/锻造）→ 移速 +1%。
        /// </summary>
        /// ⚠️ 战狂 / 冠军 / 神选三个种类**效果完全相同**，都走本方法（调用方判定入口是 `kind.SelfOnly`，别再按 id 判）。
        private static void MergeBerserkSelf(MeritCombatRoleBuff buff, int factor, float scale, VeteranRecord source)
        {
            MergeKind(buff, MeritCombatRoleData.Command, factor, scale, source);
            MergeKind(buff, MeritCombatRoleData.Vanguard, factor, scale, source);
            MergeKind(buff, MeritCombatRoleData.Bulwark, factor, scale, source);
            MergeKind(buff, MeritCombatRoleData.Marksman, factor, scale, source);
            MergeKind(buff, MeritCombatRoleData.Inspire, factor, scale, source);
            MergeKind(buff, MeritCombatRoleData.Raider, factor, scale, source);

            float f = factor * scale;      // 熟练度也随战功档成长（+10 × 档数），**不封顶**
            buff.MeleeDamageAdd += 0.02f * f;
            float acc = 1f - 0.02f * f;
            if (acc < 0.10f) acc = 0.10f;
            buff.AccuracyMult *= acc;
            buff.ReloadMult *= 1f + 0.02f * f;
            buff.SpeedMult *= 1f + 0.01f * f;
            if (source != null && !string.IsNullOrEmpty(source.DisplayName)) buff.Source = source.DisplayName;
        }

        /// <summary>
        /// 【数值】把某个种类的加成并进目标单位的 buff（**同一属性取最强、不叠加**，见 `Accumulate`）。
        /// 改数值只需要改这里；`scale` = MCM「战斗职位强度倍率」。
        /// </summary>
        private static void MergeKind(MeritCombatRoleBuff buff, MeritCombatRoleKind kind, int factor, float scale, VeteranRecord source)
        {
            string who = source != null ? (!string.IsNullOrEmpty(source.DisplayName) ? source.DisplayName : source.TroopId) : "?";
            float f = factor * scale;      // 战功档 × MCM「战斗职位强度倍率」

            if (kind == MeritCombatRoleData.Command)              // 冲锋者（id 仍是 command）：移速 +5% × 战功档（同类叠加）
            {
                buff.SpeedMult *= 1f + 0.05f * f;
            }
            else if (kind == MeritCombatRoleData.Vanguard)        // 武器工匠：近战伤害 +0.10 × 战功档
            {
                buff.MeleeDamageAdd += 0.10f * f;
            }
            else if (kind == MeritCombatRoleData.Bulwark)         // 盔甲工匠：**四部位各 +1 × 战功档**（维护者 ："+5 改为 +1"）
            {
                buff.ArmorAdd += 1f * f;
            }
            else if (kind == MeritCombatRoleData.Marksman)        // 弓弩匠：散布 -10%、装填 +10%（× 战功档）
            {
                float acc = 1f - 0.10f * f;
                if (acc < 0.10f) acc = 0.10f;               // 守卫：再叠也不会叠到"零散布"
                buff.AccuracyMult *= acc;
                buff.ReloadMult *= 1f + 0.10f * f;
            }
            else if (kind == MeritCombatRoleData.Inspire)         // 护佑者（id 仍是 inspire）：**血量上限 +5 × 战功档**（维护者 ："改为加 5 血量，这样就不是无敌了"）
            {
                buff.HealthAdd += 5f * f;
            }
            else if (kind == MeritCombatRoleData.Raider)          // 掠袭者（raider）：**骑乘速度 ×(1 + 5% × 战功档)**（维护者 ："加一个掠袭者来增加骑兵速度"）
            {
                buff.MountSpeedMult *= 1f + 0.05f * f;
            }

            if (!string.IsNullOrEmpty(who)) buff.Source = who;
        }

        /// <summary>
        /// 让一个单位立刻按当前表重算属性：`UpdateAgentStats()` 会重跑 stat 模型（把原生值算回原样），
        /// 我们的 Postfix 再按新表叠加 ⇒ **加成与撤销走同一条路**，不需要手动回滚。
        /// </summary>
        private static void Refresh(Agent agent)
        {
            try
            {
                if (agent == null || !agent.IsActive()) return;
                agent.UpdateAgentStats();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("职位加成：单兵属性刷新异常", ex);
            }
        }
    }
}