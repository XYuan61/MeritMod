using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院巡逻队：玩家进村时，每位贵族头人带一支 4 人小队站进村庄场景，**成队形行进**。
    ///
    /// 机制（全部复用原生，零 Harmony 补丁）：
    ///   · 落点/生成：往 `village_center` 的 Location 加角色（村民同一个 Location，
    ///     `CommonVillagersCampaignBehavior.cs:84`），原生 `MissionAgentHandler.SpawnLocationCharacters`
    ///     会自动生成 Agent。**必须在菜单里（进村前）加**。
    ///   · 走动：行为工厂用 `AddWandererBehaviors`（`WalkingBehavior`，村民逛村子那个）。
    ///     ⚠️ 别用 `AddPatrollingGuardBehaviors`：`PatrollingGuardBehavior` 要巡逻路线数据，村庄没有 ⇒ 站着不动。
    ///
    /// 【模块 H-3 · 队形】队长排头，4 名队员按 **MCM 选项**排成队形，由我们自己每 0.2s 推位置：
    ///   · 队形 0 = 2×2 尾随（两排两列跟在队长身后）
    ///   · 队形 1 = 两前两后（2 人护在队长前侧、2 人在后侧）
    ///   · 整齐度滑块 0..1：0 = 严丝合缝、步调统一；1 = 目标点加 ±0.3m 随机微抖 + 各人速度差约 5%（更自然）
    ///   ⚠️ **不再用 `FollowAgentBehavior`** —— 它内部硬编码了很小的偏移常量（前后 0.6m / 左右 1m，都是
    ///     `private const` 改不了），4 个人会挤成一坨；改成自己算位置才能真正控制队形。
    ///   ⚠️ ⚠️ **绝不要**用 `EscortAgentBehavior.AddEscortAgentBehavior` —— 它内部把"被护送者"写死成
    ///     `Agent.Main`（玩家），传 (队员, 队长) 会变成"队员跟着玩家跑、队长被当目标点占住"。
    ///
    /// 存档影响：**无** —— 全是运行时场景对象。
    /// </summary>
    internal static class MeritHallPatrolService
    {
        private const string VillageCenterId = "village_center";
        private const string PatrolSpawnTag = "npc_common";
        private const int EscortPerSquad = 4;

        /// <summary>速度上限倍数（1.0 = 原速走路；调大即跑起来）</summary>
        private const float PatrolSpeedMultiplier = 1.0f;

        // ── 队形尺寸（米）──
        private const float LateralOffset = 1.2f;   // 左右半宽
        private const float TailRow1 = 2.0f;        // 队形0：第一排距队长（身后）
        private const float TailRow2 = 3.5f;        // 队形0：第二排
        private const float FlankFront = 1.5f;      // 队形1：前侧距队长（身前）
        private const float FlankBack = 1.5f;       // 队形1：后侧
        private const float MaxJitter = 0.3f;       // 整齐度=1 时的最大随机微抖
        private const float MaxSpeedSpread = 0.05f; // 整齐度=1 时的速度差异
        /// <summary>
        /// 队形目标点的推送间隔。
        /// ⚠️ 别设大（原本 0.2s）：那样 Agent 走到旧目标点就会**停一下**、等下一次推送才继续
        ///   ⇒ 实测「跑跑停停、很鬼畜」。改成 0.05s（20Hz）让目标点连续存在，走起来才顺。
        /// </summary>
        private const float UpdateInterval = 0.05f;

        private static readonly List<LocationCharacter> _added = new List<LocationCharacter>();
        private static readonly Dictionary<LocationCharacter, Agent> _captainAgents =
            new Dictionary<LocationCharacter, Agent>();
        private static string _lastSettlementId;

        /// <summary>待控队形成员（队员 Agent → 队长 Agent + 队形槽位）</summary>
        private sealed class SquadMember
        {
            public Agent Follower;
            public Agent Captain;
            public int Slot;
            public float Seed;
            // ── [卡顿治理] 推送节流用：目标点没怎么动就不推（见 TickFormation）──
            public Vec2 LastPushed;
            public bool HasPushed;
            public float LastPushTime;
            // ⚠️ ：这里原本有个 `Placed` 字段（供"首次 tick 补做一次瞬移"用），
            //   ⚠️⚠️ 那套归位瞬移已在 ** 随 `b574a3c` 整体撤销**（撤销理由见上方 `RegisterFormation`：
            //   `TeleportToPosition` 不做地形/碰撞校验，落点在墙里/树下会让 Agent 卡住、寻路反复重算 = **持续卡顿**）
            //   ⇒ 逻辑删了、字段却留了下来，成了"声明了但从没读写"的死字段（每版都报 `CS0649`）。
            //   **已删除该字段**；开局聚拢仍由 `4e17859` 的"落后超过 3m 就跑着归位"负责 —— **别再把瞬移加回来**。
            public bool LoggedFirstPush;
        }

        private static readonly List<SquadMember> _squad = new List<SquadMember>();
        private static float _tickTimer;

        // ─────────────────────── 刷新 / 清理 ───────────────────────

        public static void Refresh(Settlement s)
        {
            try
            {
                ClearAll();
                if (!IsSceneShowEnabled())
                {
                    // 关闭态也要留一行：否则「没进村 / 进村但开关关 / 开了但没头人」在日志上三态同形
                    MeritDebug.Log("荣军院", string.Format("{0} 村庄场景巡逻队：MCM「村庄内巡逻队表演」已关闭，本次进村不生成", s != null ? s.StringId : "?"));
                    return;
                }
                if (s == null || s.LocationComplex == null) return;
                if (!MeritHallManager.IsMeritHall(s)) return;

                Location loc = s.LocationComplex.GetLocationWithId(VillageCenterId);
                if (loc == null) return;

                List<Hero> captains = FindNobleCaptains(s);
                if (captains.Count == 0)
                {
                    MeritDebug.Log("荣军院", string.Format("{0} 村庄场景巡逻队：暂无贵族头人，不生成小队", s.StringId));
                    _lastSettlementId = s.StringId;
                    return;
                }

                List<CharacterObject> pool = BuildEscortPool(s, captains.Count * EscortPerSquad);

                int squads = 0, placed = 0, idx = 0;
                for (int i = 0; i < captains.Count; i++)
                {
                    Hero cap = captains[i];
                    if (cap == null || cap.CharacterObject == null) continue;

                    LocationCharacter captainLc = AddOne(loc, cap.CharacterObject, null);
                    if (captainLc == null) continue;
                    squads++; placed++;

                    for (int k = 0; k < EscortPerSquad && idx < pool.Count; k++, idx++)
                        if (AddOne(loc, pool[idx], captainLc) != null) placed++;
                }

                _lastSettlementId = s.StringId;
                MeritDebug.Log("荣军院", string.Format(
                    "{0} 村庄场景巡逻队：{1} 支小队，共放置 {2} 人 | 行为=OutdoorWanderer（村民同款）| tag={3} | 队形/整齐度见 MCM「荣军院功能/巡逻队」",
                    s.StringId, squads, placed, PatrolSpawnTag));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.Refresh异常", ex);
            }
        }

        public static void ClearAll()
        {
            _squad.Clear();
            _tickTimer = 0f;
            if (_added.Count == 0 && _captainAgents.Count == 0) return;
            try
            {
                int removed = 0;
                for (int i = 0; i < _added.Count; i++)
                {
                    LocationCharacter lc = _added[i];
                    if (lc == null) continue;
                    try
                    {
                        Location loc = FindOwningLocation(lc);
                        if (loc != null) { loc.RemoveLocationCharacter(lc); removed++; }
                    }
                    catch { }
                }
                MeritDebug.Log("荣军院", string.Format("村庄场景巡逻队：已撤下 {0}/{1} 人", removed, _added.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.ClearAll异常", ex);
            }
            finally
            {
                _added.Clear();
                _captainAgents.Clear();
                _lastSettlementId = null;
            }
        }

        // ─────────────────────── 队形控制（模块 H-3）───────────────────────

        /// <summary>
        /// 把一名队员登记进队形控制（由 `MeritMissionBehavior.OnMissionTick` 每 0.2s 推位置）。
        /// ⚠️ 不再使用 `FollowAgentBehavior` —— 见类顶注释。
        /// </summary>
        private static void RegisterFormation(Agent follower, Agent captain)
        {
            try
            {
                if (follower == null || captain == null) return;

                int slot = 0;
                for (int i = 0; i < _squad.Count; i++)
                    if (_squad[i] != null && _squad[i].Captain == captain) slot++;

                float tidiness = GetTidiness();

                // ⚠️ 这里**曾经**做过"出生即 TeleportToPosition 到队长身边"，已于  撤销：
                //   `TeleportToPosition` 不做地形/碰撞校验，落点若在墙里/树下/地形下方，
                //   Agent 会卡住并让寻路反复重算 ⇒ **持续卡顿**，视觉上还表现为"没移到队长旁边"。
                //   ⇒ 开局分散改由 `4e17859` 的"落后超过 3m 就跑着归位"解决（几秒内自然聚拢）。
                _squad.Add(new SquadMember
                {
                    Follower = follower,
                    Captain = captain,
                    Slot = slot % EscortPerSquad,
                    Seed = (float)(new Random(follower.Index * 7919 + 13).NextDouble() * 6.2831853f)
                });

                // 速度差异制造"步子不一样"（整齐度越低越统一）
                if (PatrolSpeedMultiplier != 1.0f || tidiness > 0f)
                {
                    float spread = tidiness * MaxSpeedSpread * ((slot % 2 == 0) ? 1f : -1f);
                    try { follower.SetMaximumSpeedLimit(PatrolSpeedMultiplier * (1f + spread), true); } catch { }
                }

                MeritDebug.Log("荣军院", string.Format("巡逻队：队员 Agent {0} 入列（第 {1} 位，跟随队长 Agent {2}）",
                    follower.Index, slot, captain.Index));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.RegisterFormation异常", ex);
            }
        }

        /// <summary>MCM「村庄内巡逻队表演」开关；读失败按开启处理（不因配置异常丢表演）</summary>
        private static bool IsSceneShowEnabled()
        {
            try
            {
                var st = MeritModSettings.Instance;
                return st == null || st.PatrolSceneShowEnabled;
            }
            catch { return true; }
        }

        private static float GetTidiness()
        {
            float t = 1f;
            try
            {
                var st = MeritModSettings.Instance;
                if (st != null) t = st.PatrolTidiness;
            }
            catch { }
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return t;
        }

        private static int GetFormation()
        {
            try
            {
                var st = MeritModSettings.Instance;
                if (st != null) return st.PatrolFormation;
            }
            catch { }
            return 0;
        }

        /// <summary>队形槽位 → (前后偏移, 左右偏移)，前后为正表示队长**身前**</summary>
        private static void GetSlotOffset(int slot, int formation, out float forward, out float lateral)
        {
            if (formation == 1)
            {
                // 两前两后
                switch (slot)
                {
                    case 0: forward = FlankFront; lateral = -LateralOffset; return;
                    case 1: forward = FlankFront; lateral = LateralOffset; return;
                    case 2: forward = -FlankBack; lateral = -LateralOffset; return;
                    default: forward = -FlankBack; lateral = LateralOffset; return;
                }
            }
            // 0 = 2×2 尾随
            switch (slot)
            {
                case 0: forward = -TailRow1; lateral = -LateralOffset; return;
                case 1: forward = -TailRow1; lateral = LateralOffset; return;
                case 2: forward = -TailRow2; lateral = -LateralOffset; return;
                default: forward = -TailRow2; lateral = LateralOffset; return;
            }
        }

        /// <summary>每帧由 MissionBehavior 调；内部按 0.2s 节流</summary>
        public static void TickFormation(float dt)
        {
            if (_squad.Count == 0) return;
            _tickTimer -= dt;
            if (_tickTimer > 0f) return;
            _tickTimer = UpdateInterval;

            Mission mission = Mission.Current;
            if (mission == null) { _squad.Clear(); return; }

            int formation = GetFormation();
            float tidiness = GetTidiness();

            for (int i = _squad.Count - 1; i >= 0; i--)
            {
                SquadMember m = _squad[i];
                try
                {
                    if (m == null || m.Follower == null || m.Captain == null
                        || !m.Follower.IsActive() || !m.Captain.IsActive())
                    {
                        _squad.RemoveAt(i);
                        continue;
                    }

                    float fwd, lat;
                    GetSlotOffset(m.Slot, formation, out fwd, out lat);

                    // 整齐度 → 随机微抖（用固定 seed 的正弦，避免每帧乱跳）
                    float t = (float)mission.CurrentTime;
                    if (tidiness > 0f)
                    {
                        fwd += tidiness * MaxJitter * (float)Math.Sin(m.Seed + t * 0.7f);
                        lat += tidiness * MaxJitter * (float)Math.Cos(m.Seed * 1.7f + t * 0.5f);
                    }

                    Vec3 capPos = m.Captain.Position;
                    Vec2 dir = m.Captain.GetMovementDirection();
                    dir = dir.LengthSquared > 0.0001f ? dir.Normalized() : new Vec2(0f, 1f);
                    Vec2 right = new Vec2(-dir.y, dir.x);   // 队长朝向的右手侧

                    // 前后沿朝向、左右沿垂直方向
                    Vec2 target = capPos.AsVec2 + dir * fwd + right * lat;
                    Vec3 pos = new Vec3(target.x, target.y, capPos.z);

                    var wp = new WorldPosition(mission.Scene, pos);
                    // ⚠️ `Agent.AIScriptedFrameFlags.DoNotRun`（0x10）= 只走不跑；不传则 scripted 移动默认全速跑。
                    // ⚠️ 别用 `NeverSlowDown`(0x8) —— 那会让它不减速、直接撞上队长。
                    // 【本次唯一改动】落后太多时**放开 DoNotRun**，让它跑着归位：
                    //   开局 15 人的落点由原生分散在各个 `npc_common` 点（无法指定具体位置），
                    //   只走的话要磨蹭很久才聚到队长身边；超出 CatchUpDistance 就允许跑，归位快得多。
                    const float CatchUpDistance = 3.0f;
                    float gap = m.Follower.Position.AsVec2.Distance(target);

                    // ══════════ [改动1 · 卡顿治理] 目标点没动就不推 ══════════
                    // `SetScriptedPosition` 是 native 调用、每次可能触发寻路重算；
                    // 12 人 × 20Hz = **每秒 240 次**会把帧率拖下去（维护者反馈"卡卡的"）。
                    // 规则：目标点相对上次推送移动超过 PushThreshold 才推；
                    //       另每 PushKeepAlive 秒**强制推一次保活** —— 长时间不推会让控制权
                    //       落回原生行为组（队员变闲逛，之前踩过这个坑，所以保活不能省）。
                    const float PushThreshold = 0.15f;
                    const float PushKeepAlive = 0.5f;
                    float now = (float)mission.CurrentTime;

                    bool moved = !m.HasPushed || m.LastPushed.Distance(target) > PushThreshold;
                    bool keepAlive = !m.HasPushed || (now - m.LastPushTime) > PushKeepAlive;
                    if (!moved && !keepAlive) continue;

                    if (!m.LoggedFirstPush)
                    {
                        m.LoggedFirstPush = true;
                        MeritDebug.Log("荣军院", string.Format(
                            "[队形] 队员 Agent {0} 开始推目标点（位置=({1:F2},{2:F2}) 距队形位 {3:F2}m）",
                            m.Follower.Index, target.x, target.y, gap));
                    }

                    m.LastPushed = target;
                    m.HasPushed = true;
                    m.LastPushTime = now;

                    // ⚠️ "首次 tick 归位瞬移"已于  撤销 —— 同样是 `TeleportToPosition`，
                    //   同样不做地形校验，会造成卡顿（见 RegisterFormation 里的说明）。开局聚拢交给"落后就跑"。
                    Agent.AIScriptedFrameFlags flags = gap > CatchUpDistance
                        ? Agent.AIScriptedFrameFlags.None        // 落后：跑着追
                        : Agent.AIScriptedFrameFlags.DoNotRun;   // 在位：走路
                    m.Follower.SetScriptedPosition(ref wp, false, flags);
                }
                catch { }
            }
        }

        // ─────────────────────── 内部 ───────────────────────

        private static List<Hero> FindNobleCaptains(Settlement s)
        {
            var result = new List<Hero>();
            try
            {
                List<SquireInfo> list = MeritHallManager.GetStationedHeadmen(s);
                for (int i = 0; i < list.Count; i++)
                {
                    SquireInfo info = list[i];
                    if (info == null || !info.IsNobleHeadman) continue;
                    Hero h = Hero.FindFirst(x => x != null && x.StringId == info.HeroStringId);
                    if (h != null && !result.Contains(h)) result.Add(h);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.FindNobleCaptains异常", ex);
            }
            return result;
        }

        private static List<CharacterObject> BuildEscortPool(Settlement s, int want)
        {
            var result = new List<CharacterObject>();
            try
            {
                MobileParty garrison = MeritHallGarrisonService.GetGarrison(s);
                if (garrison != null && garrison.MemberRoster != null)
                {
                    var pool = new List<CharacterObject>();
                    foreach (TroopRosterElement e in garrison.MemberRoster.GetTroopRoster())
                    {
                        if (e.Character == null || e.Character.IsHero || e.Number <= 0) continue;
                        if (!pool.Contains(e.Character)) pool.Add(e.Character);
                    }
                    pool.Sort((a, b) => b.Tier.CompareTo(a.Tier));
                    int k = 0;
                    while (result.Count < want && pool.Count > 0)
                    {
                        result.Add(pool[k % pool.Count]);
                        k++;
                        if (k > want * 4) break;
                    }
                }

                if (result.Count < want && s.Culture != null && s.Culture.MeleeMilitiaTroop != null)
                {
                    while (result.Count < want) result.Add(s.Culture.MeleeMilitiaTroop);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.BuildEscortPool异常", ex);
            }
            return result;
        }

        private static LocationCharacter AddOne(Location loc, CharacterObject co, LocationCharacter followCaptain)
        {
            try
            {
                if (loc == null || co == null) return null;

                Monster monster = TaleWorlds.Core.FaceGen.GetMonsterWithSuffix(co.Race, "_settlement");
                AgentData agentData = new AgentData(new PartyAgentOrigin(null, co)).Monster(monster);

                LocationCharacter self = null;
                var lc = new LocationCharacter(
                    agentData,
                    // ⚠️⚠️ 必须用**村民同款**的 `AddOutdoorWandererBehaviors`，**不是** `AddWandererBehaviors`。
                    //   原生 `CommonVillagersCampaignBehavior.CreateVillageMan` 就是这么配的：
                    //     行为 = `AddOutdoorWandererBehaviors`，tag = `"npc_common"`，fixedLocation = false。
                    //   两者差别（`BehaviorSets`）：
                    //     · `AddWandererBehaviors`        → 只有 `WalkingBehavior`
                    //     · `AddOutdoorWandererBehaviors` → `WalkingBehavior.SetIndoorWandering(false)`
                    //                                       **+ `ChangeLocationBehavior`**
                    //   `ChangeLocationBehavior` 才是"在村子里换地点走动"的那个行为；
                    //   少了它，NPC 就会像站桩一样杵在原地不动（维护者  指出的"站桩 NPC"）。
                    SandBoxManager.Instance.AgentBehaviorManager.AddOutdoorWandererBehaviors,
                    PatrolSpawnTag,
                    false,
                    LocationCharacter.CharacterRelations.Friendly,
                    null,
                    false,
                    isFixedCharacter: false,
                    specialItem: null,
                    isHidden: false,
                    isVisualTracked: false,
                    overrideBodyProperties: true,
                    afterAgentCreated: agent =>
                    {
                        try
                        {
                            if (agent == null) return;
                            Agent a = (Agent)agent;

                            if (followCaptain == null)
                            {
                                if (self != null) _captainAgents[self] = a;      // 队长登记，供本队队员查询
                                try { a.SetMaximumSpeedLimit(PatrolSpeedMultiplier, true); } catch { }
                            }
                            else
                            {
                                Agent cap;
                                if (_captainAgents.TryGetValue(followCaptain, out cap) && cap != null)
                                    RegisterFormation(a, cap);
                                else
                                    MeritDebug.Log("荣军院", "入列跳过：队员生成时队长 Agent 尚未就绪");
                            }
                        }
                        catch { }
                    },
                    forceSpawnOnSpecialTargetTag: false);

                self = lc;
                loc.AddCharacter(lc);
                _added.Add(lc);
                return lc;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallPatrolService.AddOne异常（" + co.StringId + "）", ex);
                return null;
            }
        }

        private static Location FindOwningLocation(LocationCharacter lc)
        {
            try
            {
                if (_lastSettlementId == null) return null;
                Settlement s = Settlement.Find(_lastSettlementId);
                if (s == null || s.LocationComplex == null) return null;
                Location loc = s.LocationComplex.GetLocationWithId(VillageCenterId);
                if (loc != null && loc.ContainsCharacter(lc)) return loc;
            }
            catch { }
            return null;
        }
    }
}
