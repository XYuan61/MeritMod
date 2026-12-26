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
    /// 英灵殿 · 场景服务（阶段 2）
    ///
    /// 【做法】照抄荣军院酒馆（`MeritHallTavernService`）那一套：不走 LocationEncounter，
    ///   直接 `CampaignMission.OpenIndoorMission(scene, 1, loc, null)` 开一个 Mission，
    ///   借「当前文化的主楼场景」（城镇 `lordshall` 用的那些 keep 场景）。
    ///
    /// 【主楼场景表（ 实测自 settlements.xml，**不能猜**）】
    ///   帝国     `empire_castle_keep_a_l1_interior`
    ///   瓦兰迪亚 `european_castle_keep_a_l1_interior`  ← ⚠️ 不叫 vlandia_*！
    ///   斯特吉亚 `sturgia_castle_keep_a_l2_interior`
    ///   阿塞莱   `aserai_castle_keep_a_l1_interior`
    ///   库塞特   `khuzait_castle_keep_a_l1_interior`
    ///   巴旦尼亚 `battania_castle_keep_a_l1_interior`
    ///   诺德     `nord_keep_interior_lv1`（海战 DLC；没装 DLC 时不会有 nord 村庄 ⇒ 永不命中）
    ///
    /// 【殿守站位（ 扫描 7 个场景的 `scene.xscene` 得出）】
    ///   `sp_guard_unarmed`（守卫位）6/7 文化有，**诺德没有**；`npc_wait` 7/7 全有 ⇒ 诺德退回 `npc_wait`。
    ///   ⚠️ 网上常见的 `sp_guard_castle` 在**主楼场景里根本不存在**（那是城堡门口用的），用了 NPC 就不会出现。
    ///
    /// 【原生 NPC 为何不会涌进来】与酒馆同理：我们的 location 是自定义 StringId、定居点是村庄，
    ///   原生那些生成者要么要求 `settlement.IsTown`、要么要求 Location.StringId 恰为
    ///   `"tavern"` / `"center"` / `"village_center"` ⇒ 一个都不会被触发。
    /// </summary>
    public static class ValhallaSceneService
    {
        /// <summary>我们英灵殿 location 的 StringId。
        /// ⚠️ **绝不能**叫 `lordshall` / `center` / `village_center` —— 那会唤醒原生 NPC 生成者。</summary>
        public const string ValhallaLocationId = "merit_valhalla_loc";

        /// <summary>文化 id → 该文化的主楼（lordshall）场景名。</summary>
        private static readonly Dictionary<string, string> CultureToKeepScene = new Dictionary<string, string>
        {
            { "empire",   "empire_castle_keep_a_l1_interior" },
            { "vlandia",  "european_castle_keep_a_l1_interior" },
            { "sturgia",  "sturgia_castle_keep_a_l2_interior" },
            { "aserai",   "aserai_castle_keep_a_l1_interior" },
            { "khuzait",  "khuzait_castle_keep_a_l1_interior" },
            { "battania", "battania_castle_keep_a_l1_interior" },
            { "nord",     "nord_keep_interior_lv1" },
        };

        /// <summary>兜底场景（帝国主楼，场景目录确认存在）</summary>
        private const string FallbackScene = "empire_castle_keep_a_l1_interior";

        /// <summary>英灵陈列上限：每次进殿随机挑这么多位站进场景</summary>
        private const int GhostDisplayLimit = 10;

        /// <summary>英灵站位：通用等待位（扫描确认 7/7 文化都有，且数量充足：帝国 22 / 瓦兰 26 / 斯特 11）</summary>
        private const string GhostSpawnTag = "npc_wait";

        /// <summary>
        /// 英灵陈列用的独立角色对象缓存（key = 快照 id）。
        /// 名字每位不同，而兵种模板是**全局共享对象、绝不能改名**（改了所有该兵种部队的名字都会变），
        /// 所以给每位英灵建一个副本并缓存复用，避免每次进殿重复创建。
        /// </summary>
        private static readonly Dictionary<string, CharacterObject> GhostCharacters =
            new Dictionary<string, CharacterObject>();

        /// <summary>殿守首选站位：守卫位</summary>
        private const string KeeperSpawnTag = "sp_guard_unarmed";
        /// <summary>殿守兜底站位：通用等待位（7/7 文化都有，诺德靠它）</summary>
        private const string KeeperFallbackSpawnTag = "npc_wait";

        // ───────────────────────── 场景解析 ─────────────────────────

        /// <summary>按荣军院所在村庄的原生文化取主楼场景名；解析不到用兜底场景</summary>
        public static string GetKeepScene(Settlement hall)
        {
            try
            {
                string culture = MeritHallTavernService.ResolveNativeCultureId(hall);
                if (!string.IsNullOrEmpty(culture))
                {
                    string scene;
                    if (CultureToKeepScene.TryGetValue(culture, out scene)) return scene;
                }
            }
            catch { }
            return FallbackScene;
        }

        /// <summary>殿守站位：诺德的主楼没有守卫位 ⇒ 退回通用等待位</summary>
        private static string GetKeeperSpawnTag(string cultureId)
        {
            if (string.Equals(cultureId, "nord", StringComparison.OrdinalIgnoreCase))
                return KeeperFallbackSpawnTag;
            return KeeperSpawnTag;
        }

        // ───────────────────────── 开场景 ─────────────────────────

        /// <summary>打开英灵殿场景（借当前文化的主楼）</summary>
        public static bool OpenValhalla(Settlement hall, out string reason)
        {
            reason = null;
            try
            {
                if (hall == null || hall.LocationComplex == null)
                {
                    reason = "据点无效";
                    return false;
                }

                string scene = GetKeepScene(hall);
                Location loc = BuildValhallaLocation(hall, scene);
                if (loc == null)
                {
                    reason = "英灵殿场景创建失败";
                    return false;
                }

                CampaignMission.OpenIndoorMission(scene, 1, loc, null);

                MeritDebug.Log("英灵殿", string.Format("打开英灵殿：文化={0} 场景={1} 殿守站位={2}",
                    MeritHallTavernService.ResolveNativeCultureId(hall) ?? "(未知)",
                    scene,
                    GetKeeperSpawnTag(MeritHallTavernService.ResolveNativeCultureId(hall))));
                return true;
            }
            catch (Exception ex)
            {
                reason = "打开英灵殿时发生异常（详见运行日志）";
                MeritModSubModule.LogError("ValhallaSceneService.OpenValhalla异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 手工构造英灵殿 Location（不走 XML）。
        /// ⚠️ `ownerComplex` 不能为 null —— `Location.AddCharacter` 对英雄会调
        ///   `_ownerComplex.RemoveCharacterIfExists(...)`（Location.cs:249-252），传 null 会 NRE。
        /// </summary>
        private static Location BuildValhallaLocation(Settlement hall, string scene)
        {
            try
            {
                // sceneNames 是 string[4]：索引 0..3 对应 XML 的 scene_name / scene_name_1/2/3
                var sceneNames = new string[4];
                for (int i = 0; i < 4; i++) sceneNames[i] = scene;

                var name = new TextObject("英灵殿");
                Location loc = new Location(
                    ValhallaLocationId,
                    name,
                    name,
                    30,               // prosperityMax
                    true,             // isIndoor（主楼是室内场景）
                    false,            // canBeReserved
                    "CanAlways",      // playerCanEnter
                    "CanAlways",      // playerCanSee
                    "CanAlways",      // aiCanExit
                    "CanAlways",      // aiCanEnter
                    sceneNames,
                    hall.LocationComplex);

                AddKeeper(loc, hall);
                AddValhallaGhosts(loc, hall);
                return loc;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaSceneService.BuildValhallaLocation异常", ex);
                return null;
            }
        }

        // ───────────────────────── 英灵陈列 ─────────────────────────

        /// <summary>
        /// 英灵陈列：从名录里**随机**挑至多 `GhostDisplayLimit` 位站进场景（每次进殿都不一样）。
        /// 骨架只负责种族/动作集，**脸和装备全部来自快照**，所以站着的就是英灵本人的样子。
        /// ⚠️ 快照的 `TroopId` 常常是**英雄 StringId**（侍从档案本来就这么记），而英雄本体绝不能摆进场景
        ///   ——`Location.AddCharacter` 对英雄会调 `_ownerComplex.RemoveCharacterIfExists`
        ///   （Location.cs:249-252），会动手那个英雄。此时退回**它自己文化**的非英雄兵种当骨架，
        ///   种族仍与英灵一致，观感无损。
        /// </summary>
        private static int AddValhallaGhosts(Location loc, Settlement hall)
        {
            int placed = 0;
            try
            {
                List<ValhallaHero> all = ValhallaManager.Heroes;
                if (all == null || all.Count == 0)
                {
                    MeritDebug.Log("英灵殿", "陈列为空：名录里还没有英灵");
                    return 0;
                }

                // Fisher-Yates 洗牌：每次进殿随机挑，不会总是同几位
                var pool = new List<ValhallaHero>(all);
                for (int i = pool.Count - 1; i > 0; i--)
                {
                    int j = TaleWorlds.Core.MBRandom.RandomInt(0, i + 1);
                    ValhallaHero tmp = pool[i]; pool[i] = pool[j]; pool[j] = tmp;
                }
                int take = pool.Count < GhostDisplayLimit ? pool.Count : GhostDisplayLimit;

                var om = Game.Current != null ? Game.Current.ObjectManager : null;
                if (om == null) return 0;
                CultureObject hallCulture = hall != null ? hall.Culture : null;

                for (int k = 0; k < take; k++)
                {
                    ValhallaHero snap = pool[k];
                    if (snap == null || string.IsNullOrEmpty(snap.TroopId)) continue;
                    try
                    {
                        // 骨架解析：兵种 id → 直接用；英雄 id → 退回其本文化非英雄兵种；再不行 → 据点文化
                        CharacterObject co = om.GetObject<CharacterObject>(snap.TroopId);
                        if (co != null && co.IsHero)
                        {
                            CultureObject own = co.Culture;
                            co = own != null ? (own.BasicTroop ?? own.Guard) : null;
                        }
                        if (co == null && hallCulture != null) co = hallCulture.BasicTroop ?? hallCulture.Guard;
                        if (co == null) continue;

                        // 用带英灵名字的独立副本当角色（兵种模板是全局共享对象，绝不能改它的名字）
                        CharacterObject ghost = GetOrCreateGhostCharacter(snap, co);
                        if (ghost == null) continue;

                        Monster monster = FaceGen.GetMonsterWithSuffix(ghost.Race, "_settlement");
                        AgentData agentData = new AgentData(new SimpleAgentOrigin(ghost))
                            .Monster(monster)
                            .Age((int)snap.Age)
                            .BodyProperties(ValhallaSnapshotService.BuildBodyProperties(snap))
                            .Equipment(ValhallaSnapshotService.BuildEquipment(snap.BattleEquipment));

                        string actionSet = ActionSetCode.GenerateActionSetNameWithSuffix(
                            agentData.AgentMonster, agentData.AgentIsFemale, "_guard");

                        var lc = new LocationCharacter(
                            agentData,
                            SandBoxManager.Instance.AgentBehaviorManager.AddWandererBehaviors,
                            GhostSpawnTag,
                            true,
                            LocationCharacter.CharacterRelations.Neutral,
                            actionSet,
                            false);   // 穿战装 —— 英灵当然披甲

                        loc.AddCharacter(lc);
                        placed++;
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("英灵殿", string.Format("陈列 {0} 失败: {1}", snap.DisplayName, ex.Message));
                    }
                }

                MeritDebug.Log("英灵殿", string.Format("英灵陈列：名录共 {0} 位，本次随机陈列 {1} 位（站位={2}）",
                    all.Count, placed, GhostSpawnTag));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaSceneService.AddValhallaGhosts异常", ex);
            }
            return placed;
        }

        /// <summary>
        /// 取（或建）该英灵在场景里用的角色对象：以骨架兵种为蓝本做**独立副本**，再把名字改成英灵名。
        /// ⚠️ `BasicCharacterObject.Name` 是只读属性（`=> _basicName`），`SetName` 又是 private，
        ///   只能反射写 `_basicName` 字段（项目里已有 `Traverse` 用法先例）。
        /// </summary>
        private static CharacterObject GetOrCreateGhostCharacter(ValhallaHero snap, CharacterObject template)
        {
            if (snap == null || template == null) return null;

            CharacterObject cached;
            if (!string.IsNullOrEmpty(snap.SnapshotId)
                && GhostCharacters.TryGetValue(snap.SnapshotId, out cached) && cached != null)
                return cached;

            CharacterObject ghost = CharacterObject.CreateFrom(template, null);
            if (ghost == null) return null;

            // 唯一 StringId：无参 CreateObject 会给所有副本同一个 "CharacterObject_1"，容易撞车
            try { ghost.StringId = "vghost_" + snap.SnapshotId; } catch { }

            try
            {
                string name = snap.DisplayName;
                if (!string.IsNullOrEmpty(name))
                {
                    HarmonyLib.Traverse.Create(ghost).Field("_basicName")
                        .SetValue(new TaleWorlds.Localization.TextObject(name));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵殿", "设置英灵名异常: " + ex.Message);
            }

            if (!string.IsNullOrEmpty(snap.SnapshotId)) GhostCharacters[snap.SnapshotId] = ghost;
            return ghost;
        }

        // ───────────────────────── 殿守 NPC ─────────────────────────

        /// <summary>
        /// 放置殿守 NPC（英灵殿的交互对象）。
        /// 用原生**文化守卫模板**（`CultureObject.Guard`）—— 与"守殿者"的身份最贴。
        /// 做法照抄 `MeritHallTavernService.AddNativeNpc`：`_settlement` 骨架 + 随机年龄 + LocationCharacter。
        /// </summary>
        private static void AddKeeper(Location loc, Settlement hall)
        {
            try
            {
                CultureObject culture = hall != null ? hall.Culture : null;
                if (culture == null)
                {
                    MeritDebug.Log("英灵殿", "殿守放置跳过：据点无文化");
                    return;
                }

                CharacterObject co = culture.Guard;
                if (co == null) co = culture.BasicTroop;   // 该文化没配守卫 → 退回基础兵
                if (co == null)
                {
                    MeritDebug.Log("英灵殿", "殿守放置跳过：文化没有可用的守卫/基础兵模板");
                    return;
                }

                // 骨架带 "_settlement" 后缀（定居点动作集绑在它上面）+ 随机年龄 —— 原生同款
                Monster monster = FaceGen.GetMonsterWithSuffix(co.Race, "_settlement");
                int minAge = 30, maxAge = 55;
                try
                {
                    Campaign.Current.Models.AgeModel.GetAgeLimitForLocation(co, out minAge, out maxAge);
                }
                catch { }

                AgentData agentData = new AgentData(new SimpleAgentOrigin(co))
                    .Monster(monster)
                    .Age(TaleWorlds.Core.MBRandom.RandomInt(minAge, maxAge));

                string actionSet = ActionSetCode.GenerateActionSetNameWithSuffix(
                    agentData.AgentMonster, agentData.AgentIsFemale, "_guard");

                var lc = new LocationCharacter(
                    agentData,
                    SandBoxManager.Instance.AgentBehaviorManager.AddWandererBehaviors,
                    GetKeeperSpawnTag(culture.StringId),
                    true,
                    LocationCharacter.CharacterRelations.Neutral,
                    actionSet,
                    false);    // 殿守穿装备（不是便装）

                loc.AddCharacter(lc);
                MeritDebug.Log("英灵殿", string.Format("殿守已放置：兵种={0} 站位={1}",
                    co.StringId, GetKeeperSpawnTag(culture.StringId)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaSceneService.AddKeeper异常", ex);
            }
        }
    }
}
