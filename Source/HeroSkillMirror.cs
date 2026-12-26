using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;   // ⚠️ `Skills.All` 在 CampaignSystem.Extensions，不在 TaleWorlds.Core
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【熟练度镜像】（ 新增，勿回退）
    ///
    /// ⚠️⚠️ **原生英雄身上有两份熟练度，界面读的往往不是我们写的那一份**：
    ///   ① `Hero._heroSkills`（`Hero.GetSkillValue`）—— **游戏真正口径**（升级 / AI / 加点 / 学习率都走它）。
    ///      我们的快照还原（`HeroDeveloper.SetInitialSkillLevel`）写的就是这一份。
    ///   ② `CharacterObject.DefaultCharacterSkills`（`BasicCharacterObject.GetSkillValue`）—— **很多界面读它**，
    ///      例如部队界面悬停兵种/英雄的提示 `TooltipRefresherCollection.RefreshCharacterTooltip:438`
    ///      （`foreach (SkillObject item in Skills.All) characterObject.GetSkillValue(item)`）。
    ///   ⇒ 结果：**我们的英雄本人数值是对的，可界面上显示的还是兵种模板那套**（实测就是这个现象）。
    ///
    /// ⚠️⚠️ **第 ② 份绝对不能就地写**：`BasicCharacterObject.FillFrom:208` 是
    ///   `DefaultCharacterSkills = character.DefaultCharacterSkills;` —— **引用赋值**，
    ///   英雄的 `CharacterObject` 与**兵种模板共用同一个 `MBCharacterSkills` 实例** ⇒
    ///   就地写会把**全世界同兵种**的熟练度一起改掉（污染模板）。
    ///   正解 = **克隆一份独立实例**（原生同款入口：`BasicCharacterObject.cs:344` 也是
    ///   `MBObjectManager.Instance.CreateObject<MBCharacterSkills>(id)`）再**反射换掉字段**。
    ///
    /// ⚠️ `DefaultCharacterSkills` **不是 `[SaveableField]`**（`BasicCharacterObject.cs:40` 是裸字段）⇒
    ///   读档时 `CharacterObject.cs:533` 会把它**重新指回 `_originCharacter`（兵种模板）**，
    ///   我们换上去的克隆会被丢掉 ⇒ **每次读档后都要重新镜像一次**（`SyncAllOurHeroes`），
    ///   这也是它必须在 `OnGameLoaded` 里被调用的原因。
    /// </summary>
    public static class HeroSkillMirror
    {
        /// <summary>克隆实例的 id 前缀（带它 = 认出"这是我们建的"，重复同步时优先复用而不是无限新建）</summary>
        public const string CloneIdPrefix = "merit_hskills_";

        /// <summary>`BasicCharacterObject.DefaultCharacterSkills`（protected 裸字段，需沿继承链查）</summary>
        private static FieldInfo _skillsField;
        private static bool _fieldSearched;

        /// <summary>`Hero._heroSkills`（私有字段）—— 用来读出"我们当初写在哪些 SkillObject 实例上"</summary>
        private static FieldInfo _heroSkillsField;

        /// <summary>本次会话累计同步过的英雄数（日志/自检用）</summary>
        public static int SyncCount { get; private set; }

        /// <summary>是否为我们晋升/召唤创建的英雄（StringId 前缀就是晋升时定的三种身份前缀）</summary>
        public static bool IsOurHero(Hero h)
        {
            if (h == null || string.IsNullOrEmpty(h.StringId)) return false;
            return h.StringId.StartsWith("squire_") || h.StringId.StartsWith("knight_")
                || h.StringId.StartsWith("companion_");
        }

        /// <summary>
        /// 把 `hero` 自己那份熟练度（真源 = `GetSkillValue`）镜像进他的 `CharacterObject`，
        /// 供界面读取。返回是否成功；`detail` 是给日志用的一行摘要。
        /// ⚠️ 全程 try-catch：调用点可能在任何时机（召唤 / 读档），失败绝不能让流程炸掉。
        /// </summary>
        public static bool Sync(Hero hero, out string detail)
        {
            detail = null;
            try
            {
                if (hero == null) { detail = "hero 为 null"; return false; }
                CharacterObject co = hero.CharacterObject;
                if (co == null) { detail = "CharacterObject 为 null"; return false; }

                MBCharacterSkills template = co.GetDefaultCharacterSkills();
                if (template == null || template.Skills == null)
                {
                    detail = "角色技能表为 null";
                    return false;
                }

                // ── 1. 先把模板现有值抄下来（既用于克隆的底子，也用于稍后的"未污染"校验）──
                //     ⚠️ 不能直接拿 template 当基准写：它是与兵种模板共用的那个实例。
                var skills = Skills.All;
                if (skills == null) { detail = "Skills.All 为 null"; return false; }

                MBCharacterSkills clone = FindOrCreateClone(hero, template);
                if (clone == null || clone.Skills == null) { detail = "克隆技能表失败"; return false; }

                // ⭐⭐【按 StringId 归一】（ 第二轮修）——
                //   ⚠️ 事故现场：明明 `还原技能：成功 18 项` + `熟练度校验 18/18 一致`，可紧接着的镜像却只看到
                //     `非零 8 项｜与兵种模板不同 0 项` ⇒ 说明**读的时候用到的 SkillObject 实例
                //     和写进去的那批不是同一批**（`PropertyOwner` 的字典是**按对象引用**做键的，
                //     `SetPropertyValue(x,0)` 还会直接删键 ⇒ 实例对不上读出来就是 0）。
                //   做法：把「英雄自己表里的键 ∪ `Skills.All` ∪ `DefaultSkills` 十八项」合起来按 **StringId** 归一，
                //     同一个 id 取**非零的那个值**当准；然后**给每一批实例都写一遍** ⇒
                //     无论界面/原生/我们自己从哪批实例去读，读到的都是同一个数。
                PropertyOwner<SkillObject> table = GetHeroSkillTable(hero);
                var truth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var everyInstance = new List<SkillObject>();
                CollectInstances(skills, table, everyInstance);
                foreach (SkillObject s in everyInstance)
                {
                    if (s == null || string.IsNullOrEmpty(s.StringId)) continue;
                    int hv = hero.GetSkillValue(s);
                    if (hv == 0) { if (!truth.ContainsKey(s.StringId)) truth[s.StringId] = 0; continue; }
                    // 非零优先（先到的非零值即为准）；已有一个非零值时不覆盖，保持稳定
                    int old;
                    if (!truth.TryGetValue(s.StringId, out old) || old == 0) truth[s.StringId] = hv;
                }

                // 把这批归一后的值写回英雄自己的表（每一批实例都写），并写进克隆
                int written = 0, crossFilled = 0;
                foreach (SkillObject s in everyInstance)
                {
                    if (s == null || string.IsNullOrEmpty(s.StringId)) continue;
                    int v;
                    if (!truth.TryGetValue(s.StringId, out v)) continue;
                    if (hero.GetSkillValue(s) != v) { hero.SetSkillValue(s, v); crossFilled++; }
                    clone.Skills.SetPropertyValue(s, v);
                    written++;
                }
                if (crossFilled > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[英灵] 熟练度跨实例补齐：{0} 处（同一个 StringId 在不同批次的 SkillObject 上取值不一致，已按非零值统一）",
                        crossFilled));
                }

                int copied = 0, nonZero = 0, diffFromTemplate = 0;
                var templateBefore = new StringBuilder();   // 形如 "OneHanded=0;TwoHanded=0;…" 的校验串
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    int tv = template.Skills.GetPropertyValue(s);
                    int hv = hero.GetSkillValue(s);          // ⭐ 真源
                    clone.Skills.SetPropertyValue(s, hv);
                    copied++;
                    if (hv != 0) nonZero++;
                    if (hv != tv) diffFromTemplate++;
                    templateBefore.Append(s.StringId).Append('=').Append(tv).Append(';');
                }

                // 一次性诊断（每局只打一次）：把"两张表 + 英雄自己的表键"全 dump 出来，
                // 以后同类问题不用再猜（判据：`All[x].与DefaultSkills同一实例` 与 `key[x].在All里`）。
                DumpSkillTablesOnce(hero, skills, table);

                // ── 2. 反射换字段（克隆独立实例 → 英雄的 CharacterObject，不动模板）──
                if (!SetSkillsField(co, clone)) { detail = "反射写入 DefaultCharacterSkills 失败"; return false; }

                // ── 3. 双重自校验 ──
                //    ① 界面口径回读：`CharacterObject.GetSkillValue` 现在应当等于英雄本人那份；
                //    ② **模板未被污染**：兵种模板那份的值必须与我们抄下来时一模一样。
                int backOk = 0, backBad = 0;
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    if (co.GetSkillValue(s) == hero.GetSkillValue(s)) backOk++; else backBad++;
                }

                bool templateIntact = true;
                var sb = new StringBuilder();
                foreach (SkillObject s in skills)
                {
                    if (s == null) continue;
                    sb.Append(s.StringId).Append('=').Append(template.Skills.GetPropertyValue(s)).Append(';');
                }
                if (!string.Equals(sb.ToString(), templateBefore.ToString(), StringComparison.Ordinal))
                {
                    templateIntact = false;
                    MeritModSubModule.LogError("英灵熟练度镜像：**兵种模板被改动了**（这是我们绝不能做的事）",
                        new InvalidOperationException("troop template skills changed while mirroring"));
                }

                // ── 4. 属性也做同一套归一（两批实例都写）──
                //   `DefaultCharacterAttributes.Vigor => Game.Current.DefaultCharacterAttributes._vigor` 与技能是
                //   **完全一样的静态实例模式** ⇒ 同一个病：只写一批的话，界面/原生从另一批读就是 0。
                int attrFixed = ApplyAttributeTruth(hero);

                SyncCount++;
                detail = string.Format(
                    "熟练度镜像：写入 {0} 项（非零 {1} 项｜与兵种模板不同 {2} 项）｜界面口径回读 {3}/{4} 一致｜"
                    + "兵种模板未被污染={5}｜属性补齐 {6} 处",
                    copied, nonZero, diffFromTemplate, backOk, backOk + backBad, templateIntact ? "是" : "否⚠️", attrFixed);
                return backBad == 0 && templateIntact;
            }
            catch (Exception ex)
            {
                detail = "熟练度镜像异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 读档后批量镜像：`DefaultCharacterSkills` 不是可存档字段 ⇒ 读档会把它指回兵种模板，
        /// 必须整批重做一次（只管我们自己的英雄，别人的英雄不动）。
        /// </summary>
        public static int SyncAllOurHeroes()
        {
            int ok = 0, fail = 0, skip = 0;
            try
            {
                if (Campaign.Current == null) return 0;
                var heroes = Campaign.Current.AliveHeroes;
                if (heroes == null) return 0;

                foreach (Hero h in heroes)
                {
                    if (h == null || h.CharacterObject == null) { skip++; continue; }
                    if (!IsOurHero(h)) continue;
                    string detail;
                    if (Sync(h, out detail)) ok++;
                    else
                    {
                        fail++;
                        MeritDebug.Log("英灵", string.Format("读档镜像失败：{0}（{1}）", h.Name, detail));
                    }
                }
                MeritModSubModule.LogInfo(string.Format(
                    "[英灵] 读档后熟练度镜像：同步 {0} 位（失败 {1} 位，跳过 {2} 位无效对象）", ok, fail, skip));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroSkillMirror.SyncAllOurHeroes异常", ex);
            }
            return ok;
        }

        /// <summary>
        /// 取英雄自己那张技能表（`Hero._heroSkills`，私有字段）——
        /// **只有它能告诉我们"我们当初把值写在哪些 SkillObject 实例上"**。
        /// </summary>
        private static PropertyOwner<SkillObject> GetHeroSkillTable(Hero hero)
        {
            try
            {
                if (_heroSkillsField == null)
                {
                    _heroSkillsField = typeof(Hero).GetField("_heroSkills",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (_heroSkillsField == null)
                        MeritModSubModule.LogError("熟练度镜像：找不到 Hero._heroSkills 字段（原生结构可能变了）",
                            new MissingFieldException("_heroSkills"));
                }
                if (_heroSkillsField == null || hero == null) return null;
                return _heroSkillsField.GetValue(hero) as PropertyOwner<SkillObject>;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("熟练度镜像：取 Hero._heroSkills 异常", ex);
                return null;
            }
        }

        /// <summary>把三批可能的技能实例并起来（按**引用**去重：字典键就是对象引用，实例对不上读出来是 0）</summary>
        private static void CollectInstances(IEnumerable<SkillObject> allSkills,
            PropertyOwner<SkillObject> table, List<SkillObject> outList)
        {
            AddInstances(allSkills, outList);
            if (table != null)
            {
                try { AddInstances(table.GetProperties(), outList); }
                catch (Exception ex) { MeritDebug.Log("英灵", "读英雄技能表键异常: " + ex.Message); }
            }
            AddInstances(DefaultSkillList, outList);
        }

        private static void AddInstances(IEnumerable<SkillObject> src, List<SkillObject> outList)
        {
            if (src == null) return;
            foreach (SkillObject s in src)
            {
                if (s == null) continue;
                bool dup = false;
                for (int i = 0; i < outList.Count; i++)
                {
                    if (ReferenceEquals(outList[i], s)) { dup = true; break; }
                }
                if (!dup) outList.Add(s);
            }
        }

        /// <summary>18 项默认技能（= 我们晋升 / 快照写入用的那批实例）</summary>
        private static readonly SkillObject[] DefaultSkillList =
        {
            DefaultSkills.OneHanded, DefaultSkills.TwoHanded, DefaultSkills.Polearm,
            DefaultSkills.Bow, DefaultSkills.Crossbow, DefaultSkills.Throwing,
            DefaultSkills.Riding, DefaultSkills.Athletics, DefaultSkills.Crafting,
            DefaultSkills.Tactics, DefaultSkills.Scouting, DefaultSkills.Roguery,
            DefaultSkills.Charm, DefaultSkills.Leadership, DefaultSkills.Trade,
            DefaultSkills.Steward, DefaultSkills.Medicine, DefaultSkills.Engineering,
        };

        private static bool _dumpDone;

        /// <summary>
        /// 每局只打一次的熟练度诊断：把 `Skills.All`、`DefaultSkills`、**英雄自己表里的键**三者的
        /// 实例身份与取值全 dump 出来（这一批日志就是为了"以后不用再猜"）。
        /// </summary>
        private static void DumpSkillTablesOnce(Hero hero, IEnumerable<SkillObject> allSkills,
            PropertyOwner<SkillObject> table)
        {
            if (_dumpDone) return;
            _dumpDone = true;
            try
            {
                var sb = new StringBuilder();
                sb.AppendFormat("[熟练度诊断] 英雄={0}｜Skills.All {1} 项｜DefaultSkills {2} 项｜"
                    + "同一 StringId 在两批里是否同一实例见下\n",
                    hero != null ? hero.Name.ToString() : "?", CountOf(allSkills), DefaultSkillList.Length);

                if (allSkills != null)
                {
                    foreach (SkillObject s in allSkills)
                    {
                        if (s == null) continue;
                        SkillObject mine = FindDefaultById(s.StringId);
                        sb.AppendFormat("  All[{0}] hero={1}｜DefaultSkills里={2}\n",
                            s.StringId, hero.GetSkillValue(s),
                            mine == null ? "(无此 id)" : (ReferenceEquals(mine, s) ? "同一实例" : "**不同实例**"));
                    }
                }

                sb.Append("  ── 英雄自己表里的键 ──\n");
                if (table == null)
                {
                    sb.Append("  (取不到 `Hero._heroSkills`)\n");
                }
                else
                {
                    foreach (SkillObject k in table.GetProperties())
                    {
                        if (k == null) continue;
                        sb.AppendFormat("  key[{0}] = {1}｜在 Skills.All 里={2}\n",
                            k.StringId, table.GetPropertyValue(k), ContainsRef(allSkills, k) ? "是" : "**否**");
                    }
                }
                MeritModSubModule.LogInfo("[英灵] " + sb.ToString().TrimEnd());
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("熟练度诊断异常", ex);
            }
        }

        private static int CountOf(IEnumerable<SkillObject> list)
        {
            if (list == null) return -1;
            int n = 0;
            foreach (SkillObject s in list) n++;
            return n;
        }

        private static SkillObject FindDefaultById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (SkillObject s in DefaultSkillList)
            {
                if (s != null && string.Equals(s.StringId, id, StringComparison.OrdinalIgnoreCase)) return s;
            }
            return null;
        }

        private static bool ContainsRef(IEnumerable<SkillObject> list, SkillObject target)
        {
            if (list == null || target == null) return false;
            foreach (SkillObject s in list) if (ReferenceEquals(s, target)) return true;
            return false;
        }

        /// <summary>
        /// ⭐⭐【游戏口径查找】（ 第二轮修，**这是本次真正的根因修复**）
        /// 同一个 StringId 的技能在内存里可能存在**两批实例**：
        ///   · **对象管理器那批** —— `Campaign.Current.AllSkills`（= `Skills.All`），
        ///     **原生代码与界面读的就是它**（`HeroDeveloper` / 悬停提示 `TooltipRefresherCollection:438`）；
        ///   · **`DefaultSkills` 静态那批** —— `DefaultSkills.Bow => Game.Current.DefaultSkills._skillBow`，
        ///     由 `DefaultSkills` 构造时 `RegisterPresumedObject(new SkillObject(id))` 创建，
        ///     `Game` 重建 / 管理器重载后**可能就不是管理器里的那一个了**。
        /// ⇒ 我们过去在英灵还原里用 `DefaultSkills` 那批写数值 ⇒ **原生和界面压根看不见**
        ///   （实测指纹：同一次召唤里 `熟练度校验 18/18 一致`（自家那批对上了），
        ///    而镜像按 `Skills.All` 读却只有 `非零 8 项｜与兵种模板不同 0 项`）。
        /// ⇒ 规矩：**读写一律先走对象管理器**，静态那批只当兜底，并且两批都要写一遍（见 `Sync`）。
        /// </summary>
        public static SkillObject FindCanonicalSkill(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                SkillObject s = Game.Current != null && Game.Current.ObjectManager != null
                    ? Game.Current.ObjectManager.GetObject<SkillObject>(id)
                    : null;
                if (s != null) return s;
            }
            catch { /* 管理器查不到就退兜底 */ }
            return FindDefaultById(id);
        }

        /// <summary>属性同理（`Attributes.All` = 管理器那批；`DefaultCharacterAttributes` 是静态那批）</summary>
        public static CharacterAttribute FindCanonicalAttribute(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                CharacterAttribute a = Game.Current != null && Game.Current.ObjectManager != null
                    ? Game.Current.ObjectManager.GetObject<CharacterAttribute>(id)
                    : null;
                if (a != null) return a;
            }
            catch { }
            foreach (CharacterAttribute a in DefaultAttributeList)
            {
                if (a != null && string.Equals(a.StringId, id, StringComparison.OrdinalIgnoreCase)) return a;
            }
            return null;
        }

        private static readonly CharacterAttribute[] DefaultAttributeList =
        {
            DefaultCharacterAttributes.Vigor, DefaultCharacterAttributes.Control,
            DefaultCharacterAttributes.Endurance, DefaultCharacterAttributes.Cunning,
            DefaultCharacterAttributes.Social, DefaultCharacterAttributes.Intelligence,
        };

        /// <summary>
        /// 读出一名英雄的**熟练度真值**（按 StringId 归一）：把「英雄自己表里的键 ∪ `Skills.All` ∪ `DefaultSkills`」
        /// 三批实例上的取值合起来，同一个 id **取非零的那个**（历史数据可能只有其中一批有值）。
        /// </summary>
        public static Dictionary<string, int> ReadSkillTruth(Hero hero)
        {
            var truth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (hero == null) return truth;
            try
            {
                var every = new List<SkillObject>();
                CollectInstances(Skills.All, GetHeroSkillTable(hero), every);
                foreach (SkillObject s in every)
                {
                    if (s == null || string.IsNullOrEmpty(s.StringId)) continue;
                    int v = hero.GetSkillValue(s);
                    int old;
                    if (!truth.TryGetValue(s.StringId, out old)) truth[s.StringId] = v;
                    else if (old == 0 && v != 0) truth[s.StringId] = v;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("HeroSkillMirror.ReadSkillTruth异常", ex); }
            return truth;
        }

        /// <summary>读出一名英雄的**属性真值**（同一套归一规则：`Attributes.All` 与 `DefaultCharacterAttributes` 两批实例）</summary>
        public static Dictionary<string, int> ReadAttributeTruth(Hero hero)
        {
            var truth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (hero == null) return truth;
            try
            {
                var every = new List<CharacterAttribute>();
                AddAttributes(Attributes.All, every);
                AddAttributes(GetHeroAttributeTable(hero) != null ? GetHeroAttributeTable(hero).GetProperties() : null, every);
                AddAttributes(DefaultAttributeList, every);
                foreach (CharacterAttribute a in every)
                {
                    if (a == null || string.IsNullOrEmpty(a.StringId)) continue;
                    int v = hero.GetAttributeValue(a);
                    int old;
                    if (!truth.TryGetValue(a.StringId, out old)) truth[a.StringId] = v;
                    else if (old == 0 && v != 0) truth[a.StringId] = v;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("HeroSkillMirror.ReadAttributeTruth异常", ex); }
            return truth;
        }

        private static void AddAttributes(IEnumerable<CharacterAttribute> src, List<CharacterAttribute> outList)
        {
            if (src == null) return;
            foreach (CharacterAttribute a in src)
            {
                if (a == null) continue;
                bool dup = false;
                for (int i = 0; i < outList.Count; i++) if (ReferenceEquals(outList[i], a)) { dup = true; break; }
                if (!dup) outList.Add(a);
            }
        }

        private static PropertyOwner<CharacterAttribute> GetHeroAttributeTable(Hero hero)
        {
            try
            {
                if (_heroAttrsField == null)
                {
                    _heroAttrsField = typeof(Hero).GetField("_characterAttributes",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_heroAttrsField == null || hero == null) return null;
                return _heroAttrsField.GetValue(hero) as PropertyOwner<CharacterAttribute>;
            }
            catch { return null; }
        }

        /// <summary>
        /// 把属性真值写回英雄的表（**两批实例都写**）——界面/原生无论从哪批实例去读都能拿到同一个数。
        /// 返回补齐了几处。
        /// </summary>
        public static int ApplyAttributeTruth(Hero hero)
        {
            int fixedUp = 0;
            try
            {
                if (hero == null) return 0;
                Dictionary<string, int> truth = ReadAttributeTruth(hero);
                // ⚠️ 写入必须走 `PropertyOwner<CharacterAttribute>.SetPropertyValue`
                //   （`Hero.SetAttributeValueInternal` 是 internal；`Hero.CharacterAttributes` 转成它即可）
                PropertyOwner<CharacterAttribute> table = GetHeroAttributeTable(hero);
                if (table == null) table = hero.CharacterAttributes as PropertyOwner<CharacterAttribute>;
                if (table == null) return 0;

                var every = new List<CharacterAttribute>();
                AddAttributes(Attributes.All, every);
                AddAttributes(table.GetProperties(), every);
                AddAttributes(DefaultAttributeList, every);
                foreach (CharacterAttribute a in every)
                {
                    if (a == null || string.IsNullOrEmpty(a.StringId)) continue;
                    int v;
                    if (!truth.TryGetValue(a.StringId, out v)) continue;
                    if (table.GetPropertyValue(a) != v) { table.SetPropertyValue(a, v); fixedUp++; }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("HeroSkillMirror.ApplyAttributeTruth异常", ex); }
            return fixedUp;
        }

        /// <summary>`Hero._characterAttributes`（私有字段）</summary>
        private static FieldInfo _heroAttrsField;

        /// <summary>
        /// 取一份**独立**的 `MBCharacterSkills`：
        /// 优先复用本会话里我们自己建过的那份（id 前缀 `merit_hskills_`），否则新建一个。
        /// ⚠️ 绝不复用"不是我们建的"那一份（那正是与兵种模板共用的实例）。
        /// </summary>
        private static MBCharacterSkills FindOrCreateClone(Hero hero, MBCharacterSkills template)
        {
            string id = CloneIdPrefix + hero.StringId;
            try
            {
                if (MBObjectManager.Instance != null)
                {
                    MBCharacterSkills existing = MBObjectManager.Instance.GetObject<MBCharacterSkills>(id);
                    if (existing != null && existing != template && existing.Skills != null)
                        return existing;
                }
            }
            catch { /* 查不到就当没有，走新建 */ }

            // 原生同款建法；若 id 撞车，`RegisterObject` 会自动给新对象改名（`MBObjectManager.RegisterObject:213-233`）
            return MBObjectManager.Instance.CreateObject<MBCharacterSkills>(id);
        }

        /// <summary>反射写入 `BasicCharacterObject.DefaultCharacterSkills`（protected 裸字段，沿继承链逐级查）</summary>
        private static bool SetSkillsField(CharacterObject co, MBCharacterSkills value)
        {
            try
            {
                if (!_fieldSearched)
                {
                    _fieldSearched = true;
                    Type t = typeof(BasicCharacterObject);
                    while (t != null && t != typeof(object))
                    {
                        FieldInfo f = t.GetField("DefaultCharacterSkills",
                            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                        if (f != null) { _skillsField = f; break; }
                        t = t.BaseType;
                    }
                    if (_skillsField == null)
                    {
                        MeritModSubModule.LogError("英灵熟练度镜像：找不到 BasicCharacterObject.DefaultCharacterSkills 字段（原生结构可能变了）",
                            new MissingFieldException("DefaultCharacterSkills"));
                    }
                }
                if (_skillsField == null) return false;
                _skillsField.SetValue(co, value);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵熟练度镜像：写 DefaultCharacterSkills 异常", ex);
                return false;
            }
        }
    }
}
