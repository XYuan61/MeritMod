using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【装备守卫】——  维护者拍板（方案 A：**检测 + 修正**）。
    ///
    /// ⚠️ 为什么挂在**这里**、而不是"写入侧"（ 查证后的结论）：
    ///   · 场景里 agent 的装备**只有一个出口** —— `Mission.cs:4232`：
    ///     `Equipment.GetRandomEquipmentElements(agent.Character, …, Civilian/Battle, seed)`；
    ///     实现见 `Equipment.cs:549-595`：**头 / 身 / 腿 / 手 / 披风全部"逐槽"取自【随机挑中的那一套】**
    ///     （`weaponSetNo3`），而 `GetRandomizedEquipment`（`:604-616`）**没有任何兜底** ——
    ///     选中那套该槽为空，结果就是空。
    ///     ⇒ **同一角色每次 spawn 可能穿不同的套** ⇒ 这就是"衣服透明偶尔出现、触发不稳定"的机制来源。
    ///   · 所以在"装备即将交给 agent 的那一瞬间"检测/修正，**不管根因在谁**（原生模板缺套、我方旧污染、
    ///     别的 mod 覆盖）都能兜住；而且**一个全局热路径都不用碰**（`Equipment` 的槽写入是超高频，碰了风险极大）。
    ///
    /// ⚠️ **改动边界（务必守，别扩大）**：
    ///   · **只处理受管英雄**（`CharacterObject.HeroObject` 且 id 前缀 = `squire_` / `knight_` / `companion_`）；
    ///     其他英雄与所有普通兵 ⇒ **直接返回，零日志零改动**。
    ///   · `GetRandomEquipmentElements` 每次返回的都是 `new Equipment(equipmentType)`（`Equipment.cs:551`）
    ///     —— **全新的对象、不与任何 roster 共享** ⇒ 就地改它**不会污染任何兵种模板**。
    ///   · **修正只补「身」槽**（维护者报的是"衣服位置透明"）；其余空槽（头/披风/马…）**只记录、不补** ——
    ///     民用装备本来就常常没有头盔，补上反而变成"戴头盔的平民"。
    ///   · **修正一律留永远可见的日志**（`LogInfo`）；检测行受调试门控（它每次 spawn 都会打，属诊断）。
    ///   · 守卫自身**绝不把异常抛回原生**（那会让装备生成整条失败）—— 全部 catch 后放行原样。
    /// </summary>
    public static class MeritEquipmentGuard
    {
        public const string LogTag = "装备守卫";

        private static bool _applied = false;

        /// <summary>上一条检测行（抑制"连续重复"刷屏 —— 铁律：日志只在状态变化时打）</summary>
        private static string _lastLine = null;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                var mi = AccessTools.Method(typeof(Equipment), "GetRandomEquipmentElements",
                    new Type[] { typeof(BasicCharacterObject), typeof(bool), typeof(Equipment.EquipmentType), typeof(int) });
                if (mi == null)
                {
                    MeritModSubModule.LogError("装备守卫：找不到 Equipment.GetRandomEquipmentElements（守卫未挂）",
                        new MissingMethodException("Equipment.GetRandomEquipmentElements(BasicCharacterObject, bool, EquipmentType, int)"));
                    return;
                }

                harmony.Patch(mi, postfix: new HarmonyMethod(typeof(MeritEquipmentGuard), nameof(GetRandomEquipmentElementsPostfix)));

                // ⚠️ 注册结果必须走 LogInfo（永远可见）：模块加载期 [调试] 门控还没打开，
                //   走 MeritDebug.Log 的话这行在日志里**根本不会出现**，"守卫挂上没"就没法自证。
                MeritModSubModule.LogInfo(string.Format(
                    "[装备守卫] 已启用：受管前缀 3（{0}/{1}/{2}）｜检测+修正 1 处（Equipment.GetRandomEquipmentElements · Postfix）",
                    SquireManager.SquireIdPrefix, SquireManager.KnightIdPrefix, SquireManager.CompanionIdPrefix));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备守卫注册失败", ex);
            }
        }

        /// <summary>
        /// Postfix：`Equipment.GetRandomEquipmentElements(character, randomModifier, equipmentType, seed)`。
        /// · **检测**：把"这一套到底是哪一套"打成一行（逐槽物品 id + 空槽列表）—— 这就是玩家眼睛看到的那套；
        /// · **修正**：**只补空的「身」槽**（从该角色同类型的其它装备套里取），并打永远可见的日志。
        /// </summary>
        public static void GetRandomEquipmentElementsPostfix(BasicCharacterObject character,
            Equipment.EquipmentType equipmentType, Equipment __result)
        {
            try
            {
                if (character == null || __result == null) return;

                Hero hero = null;
                try
                {
                    var co = character as CharacterObject;
                    if (co != null) hero = co.HeroObject;
                }
                catch { }
                if (hero == null) return;            // 普通兵 / 非英雄 ⇒ 零开销放行
                if (!IsManagedHero(hero)) return;    // 不是我们管辖的人 ⇒ 放行

                // `GetRandomEquipmentElements` 只对 Battle / Civilian 取套（Stealth 会返回空装备）
                // ⇒ 只有这两种类型谈得上"从同类型其它套里补"，其余只记录。
                List<Equipment> sets = SetsOf(character, equipmentType);

                // ── 修正：空的「身」槽，从同类型的其它套里补 ──
                if (sets != null && __result[EquipmentIndex.Body].Item == null)
                {
                    EquipmentElement donor = FindBodyInSets(sets);
                    if (donor.Item != null)
                    {
                        try
                        {
                            __result[EquipmentIndex.Body] = donor;
                            MeritModSubModule.LogInfo(string.Format(
                                "[装备守卫] ⛔ 拦下并修正：{0}｜{1}｜「身」槽本来是空的 ⇒ 补 {2}（取自同类型其它装备套；原生逐槽随机抽套无兜底）",
                                SafeName(hero), TypeName(equipmentType), MeritHeroProbe.SafeId(donor.Item)));
                        }
                        catch (Exception ex)
                        {
                            MeritDebug.Log(LogTag, "补「身」槽失败（已按原样放行）: " + ex.Message);
                        }
                    }
                    else
                    {
                        // 让位也要留痕：想补但同类型里没有可用的身甲 —— 这是硬故障信号。
                        MeritSubModuleLogNoDonor(hero, equipmentType);
                    }
                }

                // ── 检测：一行留痕（连续重复则抑制）──
                string line = string.Format("[装备守卫] {0}｜{1}｜同类型套数={2}｜{3}",
                    SafeName(hero), TypeName(equipmentType),
                    sets != null ? sets.Count.ToString() : "n/a",
                    MeritHeroProbe.DescribeEquipment(__result));
                if (line != _lastLine)
                {
                    _lastLine = line;
                    MeritDebug.Log(LogTag, line);
                }
            }
            catch (Exception ex)
            {
                // ⚠️ 绝不把异常抛回原生
                try { MeritDebug.Log(LogTag, "装备守卫异常（已按原样放行，不影响渲染）: " + ex.Message); } catch { }
            }
        }

        // ══════════════════════ 装备套整理（真修复 ·  维护者「修一下看看」）══════════════════════

        /// <summary>专属 roster 的 id 前缀 —— 兼作"已整理过"的幂等标记</summary>
        public const string OwnRosterPrefix = "merit_own_";

        /// <summary>
        /// 【受管英雄装备整理 · 真修复】（ 第五十七轮）—— **直接改英雄自己那两套**。
        ///
        /// ⚠️ 为什么**不再**动 roster（第五十五/五十六那版已撤）：`CharacterObject` 对**英雄**把装备读取**全部重写**
        ///   成 `HeroObject.BattleEquipment` / `HeroObject.CivilianEquipment`（`CharacterObject.cs:100-172`）：
        ///   · `Equipment` / `FirstBattleEquipment` ⇒ `Hero.BattleEquipment`
        ///   · `FirstCivilianEquipment` ⇒ `Hero.CivilianEquipment`
        ///   · `BattleEquipments` / `CivilianEquipments` ⇒ `{ Hero.xxxEquipment }`（**只有一套，根本不是 roster**）
        ///   ⇒ **roster 对英雄完全用不上**（只有普通兵 `IsHero == false` 才走 base 分支）
        ///   ⇒ 所以"改 roster"对英雄渲染**毫无作用**，那一版是错的。
        ///
        /// ⚠️ 本方法做三件事（**全部只动 `Hero` 自己的对象 ⇒ 不与任何模板共享 ⇒ 零污染**）：
        ///   ① **补空防具槽**（头/身/腿/手/披风）：战斗套从 `Culture.DefaultBattleEquipmentRoster` 取、
        ///      民用套从 `Culture.DefaultCivilianEquipmentRoster` 取（**同类型才补**；武器/马/备用一律不碰）；
        ///   ② **民用套去旗**（照抄原生 `MapConversationTableau.cs:330-336` 对"对话模型"的做法）；
        ///   ③ ⭐ **A/B 试验**：把民用套的「身」换成该文化默认民用 roster 里 **id 最小**的另一件民用身甲
        ///      （规则确定 ⇒ 幂等、不会来回换）—— 目的是**二分**："是这一件物品坏" 还是 "整个民用套/上下文坏"。
        ///
        /// ⚠️ 幂等：三个动作都是"条件成立才改"，改完条件即不成立 ⇒ 反复调用无害。
        /// ⚠️ 任何失败都留日志、**绝不抛回原生**。
        /// </summary>
        public static void SanitizeHeroEquipment(Hero hero)
        {
            if (hero == null) return;
            try
            {
                if (!IsManagedHero(hero)) return;

                CultureObject cul = null;
                try { cul = hero.Culture; } catch { }

                int filled = 0, cleared = 0;
                string swap = "";

                // ① 战斗套：补空防具槽（供体 = 该文化的默认战斗 roster）
                Equipment battle = null;
                try { battle = hero.BattleEquipment; } catch { }
                if (battle != null && cul != null && cul.DefaultBattleEquipmentRoster != null)
                    filled += FillKeySlots(battle, AsDonors(cul.DefaultBattleEquipmentRoster));

                // ② 民用套：补空槽 + A/B 换身甲 + 去旗
                Equipment civil = null;
                try { civil = hero.CivilianEquipment; } catch { }
                if (civil != null)
                {
                    if (cul != null && cul.DefaultCivilianEquipmentRoster != null)
                    {
                        List<Equipment> civilDonors = AsDonors(cul.DefaultCivilianEquipmentRoster);
                        filled += FillKeySlots(civil, civilDonors);
                        swap = TrySwapCivilianBody(civil, civilDonors);
                    }
                    for (int i = 0; i < 12; i++)
                    {
                        try
                        {
                            EquipmentElement el = civil[i];
                            if (!el.IsEmpty && el.Item != null && el.Item.Type == ItemObject.ItemTypeEnum.Banner)
                            {
                                civil[i] = EquipmentElement.Invalid;
                                cleared++;
                            }
                        }
                        catch { }
                    }
                }

                if (filled == 0 && cleared == 0 && string.IsNullOrEmpty(swap)) return;   // 无事可做 ⇒ 静默（幂等）

                MeritModSubModule.LogInfo(string.Format(
                    "[装备守卫] ✅ 已整理英雄装备：{0}｜补空防具槽 {1} 处｜民用去旗 {2} 处｜{3}",
                    SafeName(hero), filled, cleared,
                    string.IsNullOrEmpty(swap) ? "民用身甲未动（已是最小 id 那件或无可换）" : swap));

                // ⭐⭐ 改完装备**必须刷新视觉**（第五十九轮）：否则地图上那个已经建好的模型不会重建，
                //   表现就是"改了不生效，直到离开视野再回来"（维护者实测）。原生 `CharacterData.cs:301-304` 同款。
                RefreshHeroVisual(hero);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备守卫：整理英雄装备失败（已保持原样）", ex);
            }
        }

        /// <summary>把一个 roster 的全部套当成供体（**只读**）</summary>
        private static List<Equipment> AsDonors(MBEquipmentRoster r)
        {
            var list = new List<Equipment>();
            try
            {
                if (r == null || r.AllEquipments == null) return list;
                foreach (Equipment e in r.AllEquipments) if (e != null) list.Add(e);
            }
            catch { }
            return list;
        }

        /// <summary>
        /// A/B 试验：把民用套的「身」换成供体池里 **id 最小**的一件民用身甲（且 ≠ 当前件）。
        /// 规则确定 ⇒ **幂等、不会来回换**。返回一行说明（没换则空串）。
        /// </summary>
        private static string TrySwapCivilianBody(Equipment civil, List<Equipment> donors)
        {
            try
            {
                EquipmentElement cur = civil[EquipmentIndex.Body];
                string curId = cur.Item != null ? cur.Item.StringId : "(空)";

                ItemObject best = null;
                string bestId = null;
                for (int i = 0; i < donors.Count; i++)
                {
                    ItemObject it = null;
                    try { it = donors[i][EquipmentIndex.Body].Item; } catch { }
                    if (it == null) continue;
                    if (it.Type != ItemObject.ItemTypeEnum.BodyArmor) continue;      // 只认身甲
                    if (cur.Item != null && it.StringId == curId) continue;          // 跳过当前这件
                    if (bestId == null || string.CompareOrdinal(it.StringId, bestId) < 0) { best = it; bestId = it.StringId; }
                }
                if (best == null) return "";
                if (cur.Item != null && string.CompareOrdinal(cur.Item.StringId, bestId) <= 0) return "";  // 已是最小 ⇒ 保持
                civil[EquipmentIndex.Body] = new EquipmentElement(best);
                return string.Format("⭐ 民用身甲 A/B 换件：{0} ⇒ {1}（同文化民用身甲·取 id 最小）", curId, bestId);
            }
            catch { return ""; }
        }

        // ══════════════════════ 视觉刷新（唯一出口 · 第五十九轮）══════════════════════

        /// <summary>
        /// 【视觉刷新】**唯一出口** —— 维护者观察：「**大地图的透明是因为出了我视野才恢复的**」
        /// ⇒ 说明**数据改对了、但已经建好的模型没有重建**（离开视野再回来才会重建）。
        ///
        /// ⭐ **原生就是这么干的**（`CharacterData.cs:301-304`，它改完角色数据——装备 / 技能 / 名字 / 百科——之后）：
        ///   `if (GameStateManager.Current.ActiveState is MapState &amp;&amp; target.PartyBelongedTo != null)`
        ///   `    target.PartyBelongedTo.Party.SetVisualAsDirty();`
        ///   另外 `ChangePlayerCharacterAction.cs:60-61` / `ChangeKingdomAction.cs:231` / `Clan.cs:1401` 都是同一套路。
        ///
        /// ⚠️ 我们**不抄它的 `MapState` 条件**：置脏只是个标志，非大地图时置了也无害（回到大地图本来就会重建），
        ///   抄条件反而会漏掉"在村庄 / 场景里改数据"的场合。
        /// ⚠️ **只置脏、不动任何数据**；失败一律 catch（绝不抛回调用方）。
        /// </summary>
        public static void RefreshHeroVisual(Hero hero)
        {
            if (hero == null) return;
            try
            {
                int ok = 0;
                MobileParty mp = null;
                try { mp = hero.PartyBelongedTo; } catch { }
                if (mp != null && mp.Party != null)
                {
                    mp.Party.SetVisualAsDirty();
                    ok++;
                }
                try
                {
                    // 他在玩家队里时，主队也刷一次（原生 `ChangePlayerCharacterAction.cs:60-61` 同款）
                    if (mp != null && mp == MobileParty.MainParty && PartyBase.MainParty != null)
                    {
                        PartyBase.MainParty.SetVisualAsDirty();
                        ok++;
                    }
                }
                catch { }

                // ⭐  深夜（第六十轮）：这两行从 `MeritDebug.Log`（**调试门控**）提到 `LogInfo`
                //   —— "刷新了没"是**维护者验收"透明有没有修好"的唯一判据**，放门控里 = 不开调试就零留痕
                //   （与本项目铁律"静默让位必须留永远可见的日志"相违）。
                //   ⚠️ 不刷屏：`RefreshHeroVisual` 只在"数据真的改了"之后被调用（`SanitizeHeroEquipment` 无事即早返回）。
                if (ok > 0)
                    MeritModSubModule.LogInfo(string.Format("[装备守卫] 🔄 已刷新视觉：{0}（Party.SetVisualAsDirty ×{1}）", SafeName(hero), ok));
                else
                    MeritModSubModule.LogInfo(string.Format("[装备守卫] 🔄 视觉刷新：{0} 当前没有部队（住定居点 ⇒ 无需刷地图模型）", SafeName(hero)));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "视觉刷新异常（忽略，不影响数据）: " + ex.Message);
            }
        }

        // ══════════════════════ 内部工具 ══════════════════════

        /// <summary>受管英雄 = 我们建的人（id 前缀 `squire_` / `knight_` / `companion_`）—— 唯一判据</summary>
        private static bool IsManagedHero(Hero hero)
        {
            try
            {
                string id = hero.StringId;
                if (string.IsNullOrEmpty(id)) return false;
                return id.StartsWith(SquireManager.SquireIdPrefix, StringComparison.Ordinal)
                    || id.StartsWith(SquireManager.KnightIdPrefix, StringComparison.Ordinal)
                    || id.StartsWith(SquireManager.CompanionIdPrefix, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>
        /// 供体池：**同类型**的套（战斗套只喂战斗池、民用套只喂民用池），外加该英雄**文化的默认 roster** 兜底
        /// （`Culture.DefaultBattleEquipmentRoster` / `DefaultCivilianEquipmentRoster` —— 例：巴旦尼亚的默认民用 roster
        /// 就是 `bat_civ_template_default`，见 `SandBoxCore\spcultures.xml:2657-2658`）。
        /// ⚠️ **只读**供体，绝不改它们。
        /// </summary>
        private static List<Equipment> CollectDonors(CharacterObject co, Hero hero, bool battle)
        {
            var donors = new List<Equipment>();
            try
            {
                IEnumerable<Equipment> src = battle ? co.BattleEquipments : co.CivilianEquipments;
                foreach (Equipment e in src) if (e != null) donors.Add(e);

                CultureObject cul = null;
                try { cul = hero.Culture; } catch { }
                if (cul != null)
                {
                    MBEquipmentRoster def = battle ? cul.DefaultBattleEquipmentRoster : cul.DefaultCivilianEquipmentRoster;
                    if (def != null && def.AllEquipments != null)
                        foreach (Equipment e in def.AllEquipments) if (e != null) donors.Add(e);
                }
            }
            catch { }
            return donors;
        }

        /// <summary>
        /// 关键防具槽（**头 / 身 / 腿 / 手 / 披风** = `EquipmentIndex.Head..Cape`）为空时，
        /// 从供体池里补一件**同槽位**的物品。返回补了几处。
        /// ⚠️ 只补这五个槽：武器/马/备用（旗帜位）一律不碰（动它们会影响数值与战斗表现）。
        /// </summary>
        private static int FillKeySlots(Equipment target, List<Equipment> donors)
        {
            if (target == null || donors == null || donors.Count == 0) return 0;
            int filled = 0;
            for (int i = (int)EquipmentIndex.Head; i <= (int)EquipmentIndex.Cape; i++)
            {
                try
                {
                    if (!target[i].IsEmpty) continue;
                    for (int d = 0; d < donors.Count; d++)
                    {
                        EquipmentElement el = donors[d][i];
                        if (el.IsEmpty || el.Item == null) continue;
                        target[i] = el;
                        filled++;
                        break;
                    }
                }
                catch { }   // `IsItemFitsToSlot` 可能拒绝某件 ⇒ 跳过继续试下一件
            }
            return filled;
        }

        /// <summary>
        /// 该角色在**本装备类型**下的所有装备套（与 `GetRandomEquipmentElements` 内部的 list 同源）。
        /// ⚠️ 只支持 `Battle` / `Civilian` —— 原生那个 switch 也只处理这两种，其余返回 null（调用方据此只记录不修正）。
        /// </summary>
        private static List<Equipment> SetsOf(BasicCharacterObject c, Equipment.EquipmentType t)
        {
            try
            {
                IEnumerable<Equipment> src;
                if (t == Equipment.EquipmentType.Battle) src = c.BattleEquipments;
                else if (t == Equipment.EquipmentType.Civilian) src = c.CivilianEquipments;
                else return null;

                var list = new List<Equipment>();
                foreach (var e in src) if (e != null) list.Add(e);
                return list;
            }
            catch { return null; }
        }

        /// <summary>在这些套里找第一件非空的「身」——用于补空槽（找不到返回 `EquipmentElement.Invalid`）</summary>
        private static EquipmentElement FindBodyInSets(List<Equipment> sets)
        {
            try
            {
                for (int i = 0; i < sets.Count; i++)
                {
                    EquipmentElement el = sets[i][EquipmentIndex.Body];
                    if (el.Item != null) return el;
                }
            }
            catch { }
            return EquipmentElement.Invalid;
        }

        private static void MeritSubModuleLogNoDonor(Hero hero, Equipment.EquipmentType t)
        {
            try
            {
                MeritDebug.Log(LogTag, string.Format(
                    "{0}｜{1}｜「身」槽为空，但同类型的所有装备套里也**找不到**可用的身甲 ⇒ 无法修正（这是硬故障信号，请把本行发我）",
                    SafeName(hero), TypeName(t)));
            }
            catch { }
        }

        private static string SafeName(Hero hero)
        {
            try
            {
                if (hero == null) return "（空英雄）";
                if (hero.Name != null) return hero.Name.ToString();
                return hero.StringId;
            }
            catch { return "（名字读异常）"; }
        }

        private static string TypeName(Equipment.EquipmentType t)
        {
            if (t == Equipment.EquipmentType.Battle) return "军用";
            if (t == Equipment.EquipmentType.Civilian) return "民用";
            return t.ToString();
        }
    }
}
