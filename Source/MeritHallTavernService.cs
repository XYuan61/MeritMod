using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院酒馆·场景服务（模块2 第二步）
    ///
    /// 【需求】维护者 ：**不固定文化，按村庄文化来**；并且要有一个
    ///   **绕过 mod 直接获得原生文化**的方法（别的 mod 可能改写 `Settlement.Culture`）。
    ///
    /// 【原生文化怎么拿（关键）】不看 `Settlement.Culture`，而是**从村庄自己的场景名反解**：
    ///   六文化的村庄场景目录一律是 `&lt;文化id&gt;_village_*`（实测 `Modules\SandBox\SceneObj\`：
    ///   `empire_village_a` / `aserai_village_k` / `battania_village_e` …），
    ///   场景名是**资源标识**、对应实体场景目录，是"这个村庄本来长什么样"的物理事实，
    ///   不是 `Settlement.Culture` 那种可被 XML patch / 反射改写的属性 ⇒ 用它反解最稳。
    ///
    /// 【为什么是"借城镇酒馆场景"而不是新建村庄 location】
    ///   村庄的 `LocationComplex` 只有 `village_center` 一个 location
    ///   （`location_complex_templates.xml` 的 `village_complex`，`&lt;Passages&gt;` 为空），
    ///   要真加一个必须改 location_complex_templates.xml + settlements.xml，会与所有地图 mod 冲突。
    ///   ⇒ 直接 `CampaignMission.OpenIndoorMission(scene, ...)` 开 Mission，**完全绕过 LocationEncounter**。
    ///
    /// 【出口】酒馆场景唯一的门 `_barrier_passage_center` 的 ToLocationId 是 "center"，
    ///   而村庄没有叫 `center` 的 location ⇒ `MissionAgentHandler.DisableUnavailableWaypoints`
    ///   会把那扇门禁用。而村庄中心场景本身也一个 passage 都没有
    ///   ⇒ **用原生「离开」键出场景本来就是村庄的原生方式**（`Mission.OnEndMissionRequest`
    ///   + `BasicLeaveMissionLogic`，定居点场景 `canPlayerLeave = true`）。
    ///
    /// 【原生 NPC 为什么不会进来】所有酒馆 NPC 生成者都有双重门槛：
    ///   要么要求 `settlement.IsTown`（酒馆老板 / 佣兵 / 赌桌），要么要求 `Location.StringId`
    ///   恰好是 `"tavern"` / `"center"` / `"village_center"`。荣军院是村庄 + 我们的 location 用自定义
    ///   StringId ⇒ 一个原生 NPC 都不会被触发。
    /// </summary>
    public static class MeritHallTavernService
    {
        /// <summary>我们酒馆 location 的 StringId。
        /// ⚠️ **绝不能**叫 `tavern` / `center` / `village_center`——那会触发原生 NPC 生成者。</summary>
        public const string TavernLocationId = "merit_hall_tavern_loc";

        /// <summary>文化 id → 该文化的城镇酒馆场景名。
        /// 实测自 `settlements.xml` 各城镇对 `tavern` location 的 `scene_name` 覆盖，且场景目录均存在。</summary>
        private static readonly Dictionary<string, string> CultureToTavernScene = new Dictionary<string, string>
        {
            { "empire",   "empire_house_c_tavern_a" },
            { "vlandia",  "vlandia_tavern_interior_a" },
            { "aserai",   "aserai_tavern_interior" },
            { "sturgia",  "sturgia_house_b_interior_tavern" },
            { "khuzait",  "khuzait_tavern_a" },
            { "battania", "battania_town_house_a_interior_a_tavern" },
            // 海战 DLC 的诺德文化（nord_town_a/b/c/d 的 tavern 均指向 nord_tavern）。
            // ⚠️ 没装 DLC 时既不存在 nord 村庄、也不存在该场景，这条永远不会被命中，缺席时无影响。
            { "nord",     "nord_tavern" },
        };

        /// <summary>兜底场景（= location_complex_templates.xml 里 town_complex 的 tavern 模板默认值）</summary>
        private const string FallbackScene = "empire_interior_tavern_a";

        // ───────────────────────── 原生文化解析 ─────────────────────────

        /// <summary>
        /// 从村庄的 `village_center` 场景名反解**原生文化 id**（如 "empire"）。
        /// ⚠️ 这是"绕过 mod 改写 Settlement.Culture"的那条路：场景名是资源标识，改它等于换村庄外观。
        /// 解析失败返回 null（调用方走兜底）。
        /// </summary>
        public static string ResolveNativeCultureId(Settlement s)
        {
            try
            {
                if (s == null || s.LocationComplex == null) return null;
                Location vc = s.LocationComplex.GetLocationWithId("village_center");
                if (vc == null) return null;

                // GetSceneName 内部：_sceneNames[level] 为空则回退 [0]（Location.cs:277-285）
                string scene = vc.GetSceneName(1);
                if (string.IsNullOrEmpty(scene)) return null;

                int i = scene.IndexOf('_');
                string culture = i > 0 ? scene.Substring(0, i) : scene;
                return string.IsNullOrEmpty(culture) ? null : culture.ToLowerInvariant();
            }
            catch { return null; }
        }

        /// <summary>按原生文化取酒馆场景名；解析不到就用兜底场景</summary>
        public static string GetTavernScene(Settlement s)
        {
            try
            {
                string culture = ResolveNativeCultureId(s);
                if (!string.IsNullOrEmpty(culture))
                {
                    string scene;
                    if (CultureToTavernScene.TryGetValue(culture, out scene)) return scene;
                }
            }
            catch { }
            return FallbackScene;
        }

        // ───────────────────────── 开酒馆场景 ─────────────────────────

        /// <summary>
        /// 打开荣军院酒馆场景。
        /// ⚠️ 用 `CampaignMission.OpenIndoorMission(scene, upgradeLevel, location, talkToChar)`
        ///   （CampaignMission.cs:149）走 SandBox 层的 Indoor 装配，`upgradeLevel` 传 1
        ///   ⇒ 内部 `GetCivilianUpgradeLevelTag(1)` = `"civilian level_1"`，与原生城镇酒馆一致
        ///   （酒馆场景的点位带 level_1..3 限制，这个值必须给对）。
        /// </summary>
        public static bool OpenHallTavern(Settlement hall, out string reason)
        {
            reason = null;
            try
            {
                if (hall == null || hall.LocationComplex == null)
                {
                    reason = "据点无效";
                    return false;
                }

                // 【老档自愈】：早期版本把侍女当"私人头人"驻留（Occupation.Headman + 进村庄名流）。
                // 现在侍女是**职位**、不是头人 ⇒ 发现旧形态就降回普通英雄（顺带把名流缓存重建掉）。
                try { MeritHallMaidService.DemoteHeadmanMaidIfNeeded(hall); }
                catch (Exception dex) { MeritModSubModule.LogError("侍女老档自愈异常", dex); }

                string scene = GetTavernScene(hall);
                Location loc = BuildTavernLocation(hall, scene);
                if (loc == null)
                {
                    reason = "酒馆场景创建失败";
                    return false;
                }

                MeritModSubModule.LogInfo("[酒馆装备取证] 请求打开 scene=" + scene + " Location=" + loc.StringId);
                CampaignMission.OpenIndoorMission(scene, 1, loc, null);
                MeritModSubModule.LogInfo("[酒馆装备取证] 打开返回 Current=" + (CampaignMission.Current != null)
                    + " Location=" + (CampaignMission.Current == null || CampaignMission.Current.Location == null ? "null" : CampaignMission.Current.Location.StringId));

                MeritDebug.Log("荣军院", string.Format("打开荣军院酒馆：文化={0} 场景={1}",
                    ResolveNativeCultureId(hall) ?? "(未知)", scene));
                return true;
            }
            catch (Exception ex)
            {
                reason = "打开酒馆时发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallTavernService.OpenHallTavern异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 手工构造酒馆 Location（不走 XML，见调研 §3）。
        /// ⚠️ `ownerComplex` **不能为 null** —— `Location.AddCharacter` 对英雄会调
        ///   `_ownerComplex.RemoveCharacterIfExists(...)`（Location.cs:249-252），传 null 会 NRE。
        ///   这里传村庄自己的 Complex（该 Location 并不在它的字典里，仅作 owner 用）。
        /// </summary>
        private static Location BuildTavernLocation(Settlement hall, string scene)
        {
            try
            {
                // sceneNames 是 string[4]：索引 0..3 对应 XML 的 scene_name / scene_name_1/2/3
                var sceneNames = new string[4];
                for (int i = 0; i < 4; i++) sceneNames[i] = scene;

                var name = new TextObject("荣军院酒馆");
                Location loc = new Location(
                    TavernLocationId,
                    name,
                    name,
                    30,               // prosperityMax
                    true,             // isIndoor（酒馆是室内场景）
                    false,            // canBeReserved
                    "CanAlways",      // playerCanEnter
                    "CanAlways",      // playerCanSee
                    "CanAlways",      // aiCanExit
                    "CanAlways",      // aiCanEnter
                    sceneNames,
                    hall.LocationComplex);

                // 把驻留在这座荣军院的侍从摆进酒馆（第一版：统一用通用位）
                AddStationedHeroes(loc, hall);
                return loc;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTavernService.BuildTavernLocation异常", ex);
                return null;
            }
        }

        /// <summary>手动指派岗位（玩家在面板上选的四个）</summary>
        private static readonly MeritHallTavernRole[] ManualRoles =
        {
            MeritHallTavernRole.Tavernkeeper,
            MeritHallTavernRole.Wench,
            MeritHallTavernRole.Musician,
            MeritHallTavernRole.Mercenary,
            MeritHallTavernRole.Gambler,
        };

        // ═══════════════ 岗位口径的唯一出口（ 收口）═══════════════
        // 【为什么收口】岗位名原先在 `TavernPanelVM.RoleName` 与 `MeritHallMaidService.TavernRoleText`
        //   各写了一份（**同一概念两处判据 = 实际等于没判据**）。新增「驻留角色管理」还要第三处
        //   ⇒ 现在统一成下面两个公开出口，任何地方都不许再写第三份岗位名表。

        /// <summary>玩家可手动指派的四个酒馆岗位（只读）。</summary>
        public static MeritHallTavernRole[] GetManualRoles()
        {
            return new MeritHallTavernRole[]
            {
                MeritHallTavernRole.Tavernkeeper,
                MeritHallTavernRole.Wench,
                MeritHallTavernRole.Musician,
                MeritHallTavernRole.Mercenary,
            MeritHallTavernRole.Gambler,
            };
        }

        /// <summary>岗位 → 玩家可见名（⚠️ **唯一出口**，别处不许再写一份 switch）。</summary>
        public static string GetRoleName(MeritHallTavernRole role)
        {
            switch (role)
            {
                case MeritHallTavernRole.Tavernkeeper: return "老板";
                case MeritHallTavernRole.Wench: return "侍女";
                case MeritHallTavernRole.Musician: return "乐师";
                case MeritHallTavernRole.Mercenary: return "佣兵";
                case MeritHallTavernRole.Gambler: return "赌客";
                case MeritHallTavernRole.Customer: return "顾客";
                default: return "未指派";
            }
        }

        /// <summary>岗位原始值 → 玩家可见名（调用方常只有 `int`）。</summary>
        public static string GetRoleName(int raw)
        {
            return GetRoleName((MeritHallTavernRole)raw);
        }

        /// <summary>
        /// 【岗位占用】本院该岗位**现在是谁在当值**（没有返回 null）。
        /// ⚠️ 只认**驻留本院的侍从**；空位由原生 NPC 顶班（那是场景表现，不算"有人当值"）。
        /// </summary>
        public static SquireInfo GetRoleHolder(Settlement hall, MeritHallTavernRole role)
        {
            if (hall == null) return null;
            try
            {
                if (SquireManager.Squires == null) return null;
                for (int i = 0; i < SquireManager.Squires.Count; i++)
                {
                    SquireInfo info = SquireManager.Squires[i];
                    if (info == null) continue;
                    if (info.StationedHallId != hall.StringId) continue;
                    if (!MeritHallStationService.IsStationed(info)) continue;
                    if (info.TavernRoleRaw == (int)role) return info;
                }
            }
            catch { }
            return null;
        }

        /// <summary>本院某岗位是否已有人当值（`GetRoleHolder != null` 的薄封装，便于调用方读起来顺）。</summary>
        public static bool IsRoleTaken(Settlement hall, MeritHallTavernRole role)
        {
            return GetRoleHolder(hall, role) != null;
        }

        /// <summary>岗位 → 场景站位点 tag。权威清单：SpawnPointDebugView.cs:483-491（SceneType.Tavern）</summary>
        private static string GetSpawnTag(MeritHallTavernRole role)
        {
            switch (role)
            {
                case MeritHallTavernRole.Tavernkeeper: return "spawnpoint_tavernkeeper";
                case MeritHallTavernRole.Wench: return "sp_tavern_wench";
                case MeritHallTavernRole.Musician: return "musician";
                case MeritHallTavernRole.Mercenary: return "spawnpoint_mercenary";
                case MeritHallTavernRole.Gambler: return "gambler_npc";
                default: return "npc_common";
            }
        }

        private static bool IsManualRole(int raw)
        {
            for (int i = 0; i < ManualRoles.Length; i++)
                if ((int)ManualRoles[i] == raw) return true;
            return false;
        }

        /// <summary>
        /// 摆放酒馆里的所有人（**必须在开 Mission 之前**调用）：
        ///   ① 玩家指派了岗位的驻留侍从 → 站到对应岗位位；
        ///   ② **老板 / 侍女（以及乐师）若无人担任 → 用原生文化模板 NPC 顶班**
        ///      （维护者 ：这两个作为预设，玩家没安排就默认放正常 NPC）；
        ///   ③ 其余驻留侍从 → 随机岗：第一个补赌客位，其余当顾客。
        ///
        /// ⚠️ 要求 Mission 之前加人的原因：`MissionAgentHandler.SpawnLocationCharacters`
        ///   遍历的就是 `CampaignMission.Current.Location.GetCharacterList()`（MissionAgentHandler.cs:554）。
        /// 【装备】侍从与顶班 NPC **都用民用装备**（`useCivilianEquipment: true`，维护者  指定）。
        ///   注：原生日程对"无队英雄"自动生成时给的也是便装（HeroAgentSpawnCampaignBehavior.cs:203-213）。
        /// </summary>
        private static void AddStationedHeroes(Location loc, Settlement hall)
        {
            if (loc == null || hall == null) return;

            // ── 收集驻留在该荣军院的侍从 ──
            var stationed = new List<SquireInfo>();
            try
            {
                if (SquireManager.Squires != null)
                {
                    for (int i = 0; i < SquireManager.Squires.Count; i++)
                    {
                        SquireInfo info = SquireManager.Squires[i];
                        if (info == null || info.StationedHallId != hall.StringId) continue;
                        if (string.IsNullOrEmpty(info.HeroStringId)) continue;
                        stationed.Add(info);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("AddStationedHeroes 收集驻留者异常", ex);
            }

            // ── ① 手动岗位 ──
            var filled = new List<MeritHallTavernRole>();
            var used = new List<string>();
            for (int i = 0; i < ManualRoles.Length; i++)
            {
                MeritHallTavernRole role = ManualRoles[i];
                for (int j = 0; j < stationed.Count; j++)
                {
                    SquireInfo info = stationed[j];
                    if (info.TavernRoleRaw != (int)role) continue;
                    if (used.Contains(info.HeroStringId)) continue;

                    Hero hero = FindHero(info.HeroStringId);
                    if (hero != null)
                    {
                        if (AddHeroToTavern(loc, hero, role)) { filled.Add(role); used.Add(info.HeroStringId); }
                    }
                    break;
                }
            }

            // ── ② 老板 / 侍女 / 乐师 空位 → 原生 NPC 顶班 ──
            if (!filled.Contains(MeritHallTavernRole.Tavernkeeper)) AddNativeNpc(loc, hall, MeritHallTavernRole.Tavernkeeper);
            if (!filled.Contains(MeritHallTavernRole.Wench)) AddNativeNpc(loc, hall, MeritHallTavernRole.Wench);
            if (!filled.Contains(MeritHallTavernRole.Musician)) AddNativeNpc(loc, hall, MeritHallTavernRole.Musician);

            // ── ③ 随机岗：未被指派的驻留者（第一个补赌客位，其余当顾客）──
            bool gamblerTaken = false;
            int randomAdded = 0;
            for (int j = 0; j < stationed.Count; j++)
            {
                SquireInfo info = stationed[j];
                if (used.Contains(info.HeroStringId)) continue;
                if (IsManualRole(info.TavernRoleRaw)) continue;   // 指派了但没排上（如该岗位已满）

                MeritHallTavernRole role;
                if (info.TavernRoleRaw == (int)MeritHallTavernRole.Gambler) { role = MeritHallTavernRole.Gambler; gamblerTaken = true; }
                else if (info.TavernRoleRaw == (int)MeritHallTavernRole.Customer) role = MeritHallTavernRole.Customer;
                else if (!gamblerTaken) { role = MeritHallTavernRole.Gambler; gamblerTaken = true; }
                else role = MeritHallTavernRole.Customer;

                Hero hero = FindHero(info.HeroStringId);
                if (hero != null && AddHeroToTavern(loc, hero, role)) { randomAdded++; used.Add(info.HeroStringId); }
            }

            MeritDebug.Log("荣军院", string.Format("酒馆内摆放：指派 {0} 人 / 随机岗 {1} 人 / 补位NPC {2} 个",
                filled.Count, randomAdded,
                (filled.Contains(MeritHallTavernRole.Tavernkeeper) ? 0 : 1)
                + (filled.Contains(MeritHallTavernRole.Wench) ? 0 : 1)
                + (filled.Contains(MeritHallTavernRole.Musician) ? 0 : 1)));
        }

        private static Hero FindHero(string heroStringId)
        {
            try
            {
                return Campaign.Current.AliveHeroes
                    .FirstOrDefault(h => h != null && h.IsAlive && h.StringId == heroStringId);
            }
            catch { return null; }
        }

        private static bool AddHeroToTavern(Location loc, Hero hero, MeritHallTavernRole role)
        {
            try
            {
                // ⚠️ 必须用带 "_settlement" 后缀的骨架：定居点的动作集（含手持道具）是绑在这个骨架上的，
                //    不设 Monster 就没有酒壶/乐器、动作也不对（原生同款见 TavernEmployeesCampaignBehavior.cs:140）。
                Monster monster = FaceGen.GetMonsterWithSuffix(hero.CharacterObject.Race, "_settlement");
                AgentData agentData = new AgentData(new PartyAgentOrigin(null, hero.CharacterObject))
                    .Monster(monster);
                var lc = new LocationCharacter(
                    agentData,
                    SandBoxManager.Instance.AgentBehaviorManager.AddFixedCharacterBehaviors,
                    GetSpawnTag(role),
                    true,                                             // fixedLocation：钉在自己的岗位上
                    LocationCharacter.CharacterRelations.Friendly,
                    null,                                             // actionSetCode：null 由原生按性别/文化生成
                    true);                                            // useCivilianEquipment=true ⇒ **民用装备**（维护者  指定）
                loc.AddCharacter(lc);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("AddHeroToTavern异常", ex);
                return false;
            }
        }

        /// <summary>用原生的**文化模板 NPC** 顶班（老板/侍女/乐师）。
        /// 做法照抄原生 `TavernEmployeesCampaignBehavior.cs:140-169`：取 `Culture.Tavernkeeper / TavernWench / Musician`，
        /// 配对应的动作集后缀与站位 tag。这些是 `CharacterObject`（非 Hero），所以用 `SimpleAgentOrigin`。</summary>
        private static void AddNativeNpc(Location loc, Settlement hall, MeritHallTavernRole role)
        {
            try
            {
                CultureObject culture = hall.Culture;
                if (culture == null) return;

                CharacterObject co = null;
                string actionSuffix = null;
                switch (role)
                {
                    case MeritHallTavernRole.Tavernkeeper:
                        co = culture.Tavernkeeper; actionSuffix = "_tavern_keeper"; break;
                    case MeritHallTavernRole.Wench:
                        co = culture.TavernWench; actionSuffix = "_barmaid"; break;
                    case MeritHallTavernRole.Musician:
                        co = culture.Musician; actionSuffix = "_musician"; break;
                    default:
                        return;
                }
                if (co == null) return;   // 该文化没配这个模板 → 就空着

                // ① 骨架带 "_settlement" 后缀（定居点动作集绑在它上面）+ 随机年龄 —— 原生同款
                Monster monster = FaceGen.GetMonsterWithSuffix(co.Race, "_settlement");
                int minAge = 20, maxAge = 45;
                try
                {
                    Campaign.Current.Models.AgeModel.GetAgeLimitForLocation(co, out minAge, out maxAge);
                }
                catch { }

                AgentData agentData = new AgentData(new SimpleAgentOrigin(co))
                    .Monster(monster)
                    .Age(TaleWorlds.Core.MBRandom.RandomInt(minAge, maxAge));

                string actionSet = string.IsNullOrEmpty(actionSuffix)
                    ? null
                    : ActionSetCode.GenerateActionSetNameWithSuffix(
                        agentData.AgentMonster, agentData.AgentIsFemale, actionSuffix);

                var lc = new LocationCharacter(
                    agentData,
                    SandBoxManager.Instance.AgentBehaviorManager.AddWandererBehaviors,
                    GetSpawnTag(role),
                    true,
                    LocationCharacter.CharacterRelations.Neutral,
                    actionSet,
                    true);    // NPC 穿便装（原生同款）

                // ② 侍女的酒壶：手持道具要**显式**绑到骨骼上（乐师的琴则由动作集自带，不用手写）
                //    原生同款：TavernEmployeesCampaignBehavior.cs:144-150 的 PrefabNamesForBones
                if (role == MeritHallTavernRole.Wench)
                {
                    try
                    {
                        lc.PrefabNamesForBones.Add(
                            monster.OffHandItemBoneIndex, "kitchen_pitcher_b_tavern");
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("AddNativeNpc 绑定酒壶异常", ex);
                    }
                }

                loc.AddCharacter(lc);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTavernService.AddNativeNpc异常", ex);
            }
        }
    }
}
