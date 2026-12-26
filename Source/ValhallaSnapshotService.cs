using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 英灵快照服务：Hero ⇄ ValhallaHero 的双向转换。
    ///
    /// 已核实的关键 API（反编译确认，勿凭猜改动）：
    /// · 外观：`Hero.StaticBodyProperties { get; set; }` + `Age/Weight/Build` 均可写；
    ///   `StaticBodyProperties` 有公开构造函数，存 8 个 ulong KeyPart 即可往返。
    /// · 属性：`Hero.CharacterAttributes` 返回的接口对象实际是 `PropertyOwner&lt;CharacterAttribute&gt;`，
    ///   **强转即可调用公开的 `SetPropertyValue`** —— 绕开 internal 的 SetAttributeValueInternal。
    /// · 技能：`GetSkillValue` / `SetSkillValue`；等级：`public int Level` 字段；特质：`SetTraitLevel`。
    /// · Hero **没有** Experience 字段，所以快照只存等级。
    /// </summary>
    public static class ValhallaSnapshotService
    {
        // ───────── 固定清单（原生定义，数量固定） ─────────

        private static readonly CharacterAttribute[] AttributeList =
        {
            DefaultCharacterAttributes.Vigor,
            DefaultCharacterAttributes.Control,
            DefaultCharacterAttributes.Endurance,
            DefaultCharacterAttributes.Cunning,
            DefaultCharacterAttributes.Social,
            DefaultCharacterAttributes.Intelligence,
        };

        private static readonly SkillObject[] SkillList =
        {
            DefaultSkills.OneHanded, DefaultSkills.TwoHanded, DefaultSkills.Polearm,
            DefaultSkills.Bow, DefaultSkills.Crossbow, DefaultSkills.Throwing,
            DefaultSkills.Riding, DefaultSkills.Athletics, DefaultSkills.Crafting,
            DefaultSkills.Tactics, DefaultSkills.Scouting, DefaultSkills.Roguery,
            DefaultSkills.Charm, DefaultSkills.Leadership, DefaultSkills.Trade,
            DefaultSkills.Steward, DefaultSkills.Medicine, DefaultSkills.Engineering,
        };

        private static readonly TraitObject[] TraitList =
        {
            DefaultTraits.Mercy, DefaultTraits.Valor, DefaultTraits.Honor,
            DefaultTraits.Generosity, DefaultTraits.Calculating,
        };

        // ───────────────────────── 捕获：Hero → 快照 ─────────────────────────

        /// <summary>
        /// 把一个英雄的完整状态读成快照。
        /// </summary>
        /// <param name="hero">源英雄</param>
        /// <param name="srcRecord">该英雄对应的士兵档案（名字三段与功勋从这里取，可为 null）</param>
        /// <param name="identityRaw">身份（SquireManager.PromoteIdentity 的整数值）</param>
        public static ValhallaHero Capture(Hero hero, VeteranRecord srcRecord, int identityRaw)
        {
            if (hero == null) return null;
            LastCaptureReject = null;   // 每次采集重新判定

            try
            {
                ValhallaHero snap = new ValhallaHero();
                snap.SnapshotId = Guid.NewGuid().ToString("N");
                snap.SavedDay = MeritDataManager.GetCurrentDay();
                snap.SourceHeroStringId = hero.StringId;
                //
                // ⚠️⚠️ 【兵种 id 绝不能取 `hero.CharacterObject.StringId`】
                //   晋升时会给英雄**新建一个独立 `CharacterObject` 副本**，那个副本的 `StringId`
                //   就是**英雄自己的 id**（`squire_` / `knight_` / `companion_` + 12 位 GUID），
                //   **不是兵种 id**。旧代码在 `srcRecord` 拿不到时直接用了它 ⇒ 快照里存进一个英雄 id
                //   ⇒ 召唤时 `FindCharacterObject(TroopId)` 必然查不到 ⇒ `PromoteVeteran` 返回 null
                //   ⇒ 报「找不到兵种模板 squire_xxxx」，该英灵**永远召唤不出来**（实测两条全中）。
                //   正解：取**原始兵种** `OriginalCharacter`；取不到就宁可留空（`Restore` 会明确报错），
                //   也绝不写一个看似有值、实则永远查不到的英雄 id 进快照。
                string troopId = (srcRecord != null && !string.IsNullOrEmpty(srcRecord.TroopId))
                    ? srcRecord.TroopId
                    : ResolveOriginalTroopId(hero);
                if (!IsValidTroopId(troopId))
                {
                    MeritDebug.Log("英灵", string.Format(
                        "警告：采不到有效的兵种 id（英雄 {0}），快照 TroopId 留空；该英灵将无法被召唤",
                        hero.StringId));
                    troopId = null;
                }
                snap.TroopId = troopId;
                // ⚠️ 文化必须单独存一份：它**只从兵种模板带出来**，兵种 id 一失效文化就跟着丢。
                snap.CultureId = ResolveCultureId(hero);
                snap.IdentityRaw = identityRaw;

                // ── 名字 ──
                // ⚠️ 称号/角色名的**权威来源是侍从记录**（`SquireInfo.CustomPrefix` / `CultureSuffix`
                //    是晋升时写进去的），而档案的 `CustomName` / `GivenName` 可能是老档补的、
                //    或历史上被污染过的数据（曾导致「称号 名字 称号 名字」双份，且会随召唤传染下去）。
                snap.SourceGivenName = srcRecord != null ? srcRecord.GivenName : null;

                SquireInfo squireInfo = null;
                try
                {
                    squireInfo = SquireManager.Squires.Find(s => s != null && s.HeroStringId == hero.StringId);
                }
                catch { }

                if (squireInfo != null
                    && (!string.IsNullOrEmpty(squireInfo.CustomPrefix) || !string.IsNullOrEmpty(squireInfo.CultureSuffix)))
                {
                    snap.Title = squireInfo.CustomPrefix;
                    snap.RoleName = !string.IsNullOrEmpty(squireInfo.CultureSuffix)
                        ? squireInfo.CultureSuffix
                        : ExtractRoleName(hero, snap.Title, snap.SourceGivenName);

                    // ⚠️ 老档污染防御：历史版本曾把"英雄全名"当称号写进 CustomPrefix，
                    //    这里若发现称号尾巴上挂着角色名就剥掉（否则拼出来是三段）。
                    if (!string.IsNullOrEmpty(snap.Title) && !string.IsNullOrEmpty(snap.RoleName)
                        && snap.Title.Length > snap.RoleName.Length
                        && snap.Title.EndsWith(snap.RoleName, StringComparison.Ordinal))
                    {
                        string trimmed = snap.Title.Substring(0, snap.Title.Length - snap.RoleName.Length).Trim();
                        if (!string.IsNullOrEmpty(trimmed)) snap.Title = trimmed;
                    }
                }
                else
                {
                    snap.Title = srcRecord != null ? srcRecord.CustomName : null;
                    snap.RoleName = ExtractRoleName(hero, snap.Title, snap.SourceGivenName);
                }

                // ── 外观 ──
                snap.Age = hero.Age;
                snap.Weight = hero.Weight;
                snap.Build = hero.Build;
                StaticBodyProperties sbp = hero.StaticBodyProperties;
                snap.StaticBodyKeys = string.Join(",", new[]
                {
                    sbp.KeyPart1, sbp.KeyPart2, sbp.KeyPart3, sbp.KeyPart4,
                    sbp.KeyPart5, sbp.KeyPart6, sbp.KeyPart7, sbp.KeyPart8,
                });

                // ── 成长 ──
                snap.Level = hero.Level;
                // ⚠️⚠️ 【读值必须"跨实例归一"】（ 第二轮修，勿回退）
                //   同一个 StringId 的**技能 / 属性**在内存里可能是**两批不同实例**：
                //     · 对象管理器那批（`Skills.All` / `Attributes.All`）—— **原生与界面读的是它**；
                //     · `DefaultSkills` / `DefaultCharacterAttributes` 静态那批 —— 老代码写过的。
                //   只按一批读，会把写在另一批上的真值读成 0（实测指纹：一个弓术 311 的英雄被采成 0）。
                //   ⇒ 统一走 `HeroSkillMirror` 的归一读取（同 id 取非零那个）。
                Dictionary<string, int> attrTruth = HeroSkillMirror.ReadAttributeTruth(hero);
                foreach (KeyValuePair<string, int> kv in attrTruth) snap.Attributes[kv.Key] = kv.Value;
                Dictionary<string, int> skillTruth = HeroSkillMirror.ReadSkillTruth(hero);
                foreach (KeyValuePair<string, int> kv in skillTruth) snap.Skills[kv.Key] = kv.Value;

                // ── ⭐【采集体检门】（ 新增，勿回退）──
                //   背景（实测事故）：曾出现"整条快照属性 + 熟练度全 0"的坏数据，被反复收录、反复召唤，
                //   把本来数值正常的好英雄也带成 0（`英灵名录.json` 两条对比：好的一条技能 16 项非零，
                //   坏的那条整片 0，而同一条里 `总经验` / `特长` 却是非零 —— 说明采到的**就是**一个坏英雄）。
                //   英雄**不可能**属性与熟练度同时全 0（至少该有兵种基础熟练度）⇒ 这种快照一律**拒绝入库**，
                //   并明确告诉玩家是哪位英雄数据异常，而不是静默存一条废物、之后召唤出一个废人。
                //   ⚠️ 顺带纠正一个错误的校验口径：旧的 `熟练度校验：18/18 项一致` 是"英雄 vs 快照"**自证** ——
                //      快照本身是 0 时它照样"全过"。**自证不能代替体检**，这里才是唯一能拦住坏数据的地方。
                int attrNonZero = CountNonZero(snap.Attributes);
                int skillNonZero = CountNonZero(snap.Skills);
                MeritDebug.Log("英灵", string.Format(
                    "采集体检：属性非零 {0}/{1} 项｜技能非零 {2}/{3} 项｜等级={4}｜源英雄={5}",
                    attrNonZero, snap.Attributes != null ? snap.Attributes.Count : 0,
                    skillNonZero, snap.Skills != null ? snap.Skills.Count : 0,
                    snap.Level, hero.StringId));
                if (attrNonZero == 0 && skillNonZero == 0)
                {
                    LastCaptureReject = string.Format(
                        "「{0}」当前属性与熟练度**全为 0**（等级 {1}），已拒绝收录 —— 这位英雄本身的数据已经坏了，请先把他修好（或直接删除对应档案）再来",
                        hero.Name, snap.Level);
                    MeritModSubModule.LogError("英灵采集被体检门拦下：" + LastCaptureReject,
                        new InvalidOperationException("captured attributes & skills are all zero"));
                    return null;
                }
                // 特质：⚠️ **必须遍历 `TraitObject.All`，不能只存那 5 个人格特质**
                //   原因：`Hero.SetInitialValuesFromCharacter` 里是
                //   `foreach (TraitObject item in TraitObject.All) SetTraitLevel(item, characterObject.GetTraitLevel(item));`
                //   —— 它对**每一个**特质都设模板值。而 `TraitObject.All`（= `Campaign.Current.AllTraits`）里
                //   除了 Mercy/Valor/Honor/Generosity/Calculating，还有：
                //     · **政治倾向** Egalitarian / Oligarchic / Authoritarian
                //     · **Persona 特质** curt / ironic / earnest / softspoken
                //     · 其它 mod 注册的特质
                //   只覆盖 5 个 ⇒ 其余**全留在兵种模板的值上**（实测症状：跨档召唤后"性格对不上"）。
                //   ⚠️ 只存**非 0** 的项，省快照体积。
                try
                {
                    var allTraits = TraitObject.All;
                    if (allTraits != null)
                    {
                        foreach (TraitObject t in allTraits)
                        {
                            if (t == null || string.IsNullOrEmpty(t.StringId)) continue;
                            int lv = hero.GetTraitLevel(t);
                            if (lv != 0) snap.Traits[t.StringId] = lv;
                        }
                    }
                }
                catch (Exception tex) { MeritDebug.Log("英灵", "采集全部特质异常: " + tex.Message); }

                // ── 装备 ──
                snap.BattleEquipment = CaptureEquipment(hero.BattleEquipment);
                snap.CivilianEquipment = CaptureEquipment(hero.CivilianEquipment);
                // 第三套（潜行）：⚠️ 之前漏了它 ⇒ 召唤后潜行装备一律是兵种模板给的
                snap.StealthEquipment = CaptureEquipment(hero.StealthEquipment);

                // 【士兵模板影响专项】这些字段原生会从**兵种模板**抄（见 `SetInitialValuesFromCharacter`），
                // 快照必须自己存一份，否则跨档召唤后会被模板值顶掉
                snap.PersonaId = ResolvePersonaId(hero);
                snap.IsFemale = hero.IsFemale;
                snap.HitPoints = hero.HitPoints;

                // 【成长层】技能经验 / 专精 / 未分配点 / 总经验 / 已解锁特长（跨档最容易露出来的一层）
                snap.Growth = CaptureGrowth(hero);

                // 【模板层】`CharacterObject` 上的阵型编组 / 位置偏好 / 种族 / 三项抗性
                snap.Template = CaptureTemplate(hero);

                // ── 背景 ──
                snap.EncyclopediaText = hero.EncyclopediaText != null ? hero.EncyclopediaText.ToString() : null;

                // ── 功勋留档 ──
                if (srcRecord != null)
                {
                    snap.ServiceDays = srcRecord.ServiceDays;
                    snap.TotalKills = srcRecord.TotalKills;
                    snap.TotalLordKills = srcRecord.TotalLordKills;
                }

                MeritDebug.Log("英灵", string.Format(
                    "捕获完成 名字={0} 等级={1} 技能{2}项 特质{3}项 装备{4}+{5}+{6}(潜行)件｜性格={7} 性别={8} 血量={9}",
                    snap.DisplayName, snap.Level, snap.Skills.Count, snap.Traits.Count,
                    snap.BattleEquipment.Count, snap.CivilianEquipment.Count,
                    snap.StealthEquipment != null ? snap.StealthEquipment.Count : 0,
                    string.IsNullOrEmpty(snap.PersonaId) ? "(空)" : snap.PersonaId,
                    snap.IsFemale.HasValue ? (snap.IsFemale.Value ? "女" : "男") : "(空)",
                    snap.HitPoints.HasValue ? snap.HitPoints.Value.ToString() : "(空)"));

                // 【诊断】把采集到的特质**逐个打出来**（含政治倾向/Persona），便于与召唤后对照
                try
                {
                    var tsb = new StringBuilder();
                    foreach (KeyValuePair<string, int> kv in snap.Traits)
                    {
                        tsb.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
                    }
                    MeritDebug.Log("英灵", "采集特质明细：" + (tsb.Length > 0 ? tsb.ToString().Trim() : "(全为 0)"));
                }
                catch { }
                return snap;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaSnapshotService.Capture 异常", ex);
                return null;
            }
        }

        // ───────────────────────── 还原：快照 → 新 Hero ─────────────────────────

        /// <summary>
        /// 用快照**新建**一个英雄（不夺舍、不替换任何现有 NPC），并同时新建对应的士兵档案。
        /// </summary>
        /// <param name="snap">英灵快照</param>
        /// <param name="record">产出的档案（取出时的侍从档案）</param>
        /// <returns>新英雄；失败返回 null</returns>
        public static Hero Restore(ValhallaHero snap, out VeteranRecord record)
        {
            string ignored;
            return Restore(snap, out record, out ignored);
        }

        /// <summary>
        /// 同 <see cref="Restore(ValhallaHero, out VeteranRecord)"/>，额外回传**降级说明**
        /// （原兵种失效、改用同文化兵种当骨架时非空），供调用方给玩家一条局内提示。
        /// </summary>
        public static Hero Restore(ValhallaHero snap, out VeteranRecord record, out string note)
        {
            record = null;
            note = null;
            LastEquipmentMissing = 0;
            LastEquipmentRebuilt = 0;
            LastRestoreCorruptStats = false;   // 每次召唤重新判定
            if (snap == null) return null;

            // ⚠️ 兵种 id 是召唤的命门：没有它 `PromoteVeteran` 必然找不到模板 ⇒ 必然建不出英雄。
            //    这里**绝不静默 return null** —— 玩家必须能在运行日志里看到"是哪一条英灵、为什么召唤不出来"。
            if (!IsValidTroopId(snap.TroopId))
            {
                // 先试一次脏数据修补（旧版本曾把"英雄 id"当兵种 id 写进快照，可自愈）
                TryHealTroopId(snap);
            }

            // 【健壮化】决定骨架兵种：原兵种查不到就**降级**到同文化兵种，而不是直接失败。
            // 之所以必须有个兵种：Hero 的构造函数硬吃一个 CharacterObject（Hero.cs:1474）。
            string fallbackNote;
            CharacterObject skeleton = ResolveTemplateForRestore(snap, out fallbackNote);
            if (skeleton == null)
            {
                MeritDebug.Log("英灵", string.Format(
                    "召唤失败：英灵「{0}」既没有可用的原兵种（{1}），文化兜底也失败（文化={2}｜快照={3}）⇒ 建不出英雄。"
                    + "请删除该英灵后重新采集",
                    snap.DisplayName,
                    string.IsNullOrEmpty(snap.TroopId) ? "(空)" : snap.TroopId,
                    string.IsNullOrEmpty(snap.CultureId) ? "(空)" : snap.CultureId,
                    snap.SnapshotId));
                return null;
            }
            note = fallbackNote;

            // 【一次一召唤】该英灵已在外面时禁止再召唤：必须先「收回」
            if (!string.IsNullOrEmpty(snap.SummonedHeroStringId))
            {
                MeritDebug.Log("英灵", string.Format("拒绝召唤：{0} 已在外面（英雄 {1}）",
                    snap.DisplayName, snap.SummonedHeroStringId));
                return null;
            }

            try
            {
                // ① 新建档案（= 取出这一刻的侍从档案）
                // ⚠️ 兵种 id 一律写**实际用来建骨架的那个兵种**：全项目多处（晋升面板开后缀/装备面板、
                //    功勋面板显示）都拿 `record.TroopId` 去查模板，写一个查不到的 id 会让那些地方一起退化。
                //    降级这件事本身用 OriginText 记下来（只追加文字，不做解析）。
                string originText = VeteranRecord.OriginValhallaSummon;
                if (!string.IsNullOrEmpty(fallbackNote))
                {
                    originText = originText + "（" + fallbackNote + "）";
                }
                record = new VeteranRecord(skeleton.StringId, snap.SavedDay, "player_party", 0,
                    originText, null);
                // 角色名同样做一次"剥称号前缀"的防御 —— 否则污染数据会随召唤一代代传下去
                string roleName = snap.RoleName;
                if (!string.IsNullOrEmpty(snap.Title) && !string.IsNullOrEmpty(roleName)
                    && roleName.StartsWith(snap.Title, StringComparison.Ordinal))
                {
                    roleName = roleName.Substring(snap.Title.Length).Trim();
                }

                record.GivenName = !string.IsNullOrEmpty(roleName) ? roleName : snap.SourceGivenName;
                // 【英灵标识】称号加「英灵·」前缀 —— 召唤出的英雄与原件同名会分不清，
                // 称号本来就是"身份标签"的位置，加在这里最自然（不动角色名）。
                record.CustomName = BuildValhallaTitle(snap.Title);
                record.ServiceDays = snap.ServiceDays;
                record.TotalKills = snap.TotalKills;
                record.TotalLordKills = snap.TotalLordKills;
                // ⚠️ 上面是**直接**写 TotalKills ⇒ 必须让分级明细对齐（否则会出现"总数 N、分级之和 0"
                //   的长期不一致，而且没有任何报错）。这里按 T1 补齐是保守口径。
                try { record.ReconcileTierKills(); }
                catch (Exception rex) { MeritDebug.Log("英灵", "分级击杀对齐异常: " + rex.Message); }
                MeritDataManager.Veterans.Add(record);

                // 【英灵召唤 · 方案 A】找**原件**当模板源（维护者  拍板）
                //   入殿**不消耗原件**（`DepositSquireToValhalla` 的说明 + 实测日志都证实：他一直在队伍里活着），
                //   原件身上带着性格 / 特质 / 三套装备 / 性别 / 血量 / 技能底子等**全套真实特征**。
                //   用它当模板，快照没覆盖到的项也会自动与原人一致 —— 这才是"正确再生"的正解。
                //   原件不在（阵亡 / 被遣散 / 找不到）时自动退回兵种模板 + 文化兜底链。
                Hero sourceHero = null;
                try
                {
                    if (!string.IsNullOrEmpty(snap.SourceHeroStringId))
                    {
                        sourceHero = Hero.Find(snap.SourceHeroStringId);
                        if (sourceHero != null && (!sourceHero.IsAlive || sourceHero.CharacterObject == null))
                            sourceHero = null;
                    }
                }
                catch (Exception shex) { MeritDebug.Log("英灵", "查找原件异常: " + shex.Message); }

                MeritDebug.Log("英灵", sourceHero != null
                    ? "召唤模板源：原件英雄（" + snap.SourceHeroStringId + "）"
                    : "召唤模板源：兵种模板（原件已不在｜记录的源英雄 id = " +
                      (string.IsNullOrEmpty(snap.SourceHeroStringId) ? "(空)" : snap.SourceHeroStringId) +
                      "｜跨档时原件必然不存在，属正常）");

                // 【诊断】把快照里记的"模板影响专项字段"打出来，方便与入殿时那行「捕获完成」逐项对照
                MeritDebug.Log("英灵", string.Format(
                    "快照记录：性格={0} 性别={1} 血量={2}｜装备{3}+{4}+{5}(潜行)件",
                    string.IsNullOrEmpty(snap.PersonaId) ? "(空·旧快照)" : snap.PersonaId,
                    snap.IsFemale.HasValue ? (snap.IsFemale.Value ? "女" : "男") : "(空·旧快照)",
                    snap.HitPoints.HasValue ? snap.HitPoints.Value.ToString() : "(空·旧快照)",
                    snap.BattleEquipment != null ? snap.BattleEquipment.Count : 0,
                    snap.CivilianEquipment != null ? snap.CivilianEquipment.Count : 0,
                    snap.StealthEquipment != null ? snap.StealthEquipment.Count : 0));

                // ② 建 Hero 骨架（复用晋升的创建序列，保证原生事件顺序安全）
                SquireManager.PromoteIdentity identity = SquireManager.PromoteIdentity.Squire;
                try { identity = (SquireManager.PromoteIdentity)snap.IdentityRaw; }
                catch { identity = SquireManager.PromoteIdentity.Squire; }

                Hero hero = SquirePromotionService.PromoteVeteran(
                    record, record.CustomName, record.GivenName, null, null, identity, null, sourceHero, consumeTroop: false);
                if (hero == null)
                {
                    // ⚠️ 失败必须回滚：上面的档案已经 Add 进名录了，不回滚就会留下一条
                    //    「已晋升但英雄不存在」的幽灵记录（面板里看得到、点不动）。
                    try
                    {
                        MeritDataManager.Veterans.Remove(record);
                        MeritDebug.Log("英灵", string.Format(
                            "召唤失败回滚：已移除未能成形的档案（兵种={0} 角色名={1}）",
                            record.TroopId, record.GivenName));
                    }
                    catch (Exception rex) { MeritDebug.Log("英灵", "召唤失败回滚异常: " + rex.Message); }

                    MeritDebug.Log("英灵", string.Format(
                        "还原失败：PromoteVeteran 返回 null（英灵「{0}」｜兵种={1}｜快照={2}）—— 通常紧邻的上一条『找不到兵种模板』就是真因",
                        snap.DisplayName, snap.TroopId, snap.SnapshotId));
                    return null;
                }

                // ③ 用快照逐项覆盖
                ApplySnapshot(hero, snap);

                // ⭐ 坏快照告知：属性/熟练度全 0 ⇒ `ApplySnapshot` 已跳过这两块，
                //   这里必须**明确告诉玩家**（否则他会看到"召唤成功但数值没变"，又是一次静默）。
                if (LastRestoreCorruptStats)
                {
                    string corruptNote = "这份英灵档案的属性与熟练度都是 0（坏数据），本次已保留他的原有数值 —— 建议遣散该英灵后重新采集";
                    note = string.IsNullOrEmpty(note) ? corruptNote : (note + "；" + corruptNote);
                }

                // 装备还原结果并进 note —— 召唤流程会把它作为局内提示显示给玩家
                if (LastEquipmentRebuilt > 0 || LastEquipmentMissing > 0)
                {
                    string eqNote = string.Format("装备：{0} 件按配方重建、{1} 件缺失已空置",
                        LastEquipmentRebuilt, LastEquipmentMissing);
                    note = string.IsNullOrEmpty(note) ? eqNote : (note + "；" + eqNote);
                }

                // 【一次一召唤】登记"这位英灵正在外面"，并给侍从档案打上来历快照。
                // 直到玩家通过「回到英灵殿吧」收回、或这位英灵阵亡/被遣散，才会解锁。
                snap.SummonedHeroStringId = hero.StringId;
                snap.SummonedDay = MeritDataManager.GetCurrentDay();
                try
                {
                    SquireInfo summoned = SquireManager.Squires.Find(
                        s => s != null && s.HeroStringId == hero.StringId);
                    if (summoned != null)
                    {
                        summoned.ValhallaSnapshotId = snap.SnapshotId;
                        // 下一次对话优先播"归来"台词（与晋升的 JustPromoted 同一套机制）
                        summoned.JustSummoned = true;
                        // ⚠️⚠️ **必须清掉 `JustPromoted`**（ 修「召唤后播的是晋升台词」）：
                        //   召唤也走 `PromoteVeteran`，而它内部会 `squireInfo.JustPromoted = true`
                        //   （SquirePromotionService.cs:405）⇒ 两个标志位同时为真时，
                        //   对话按 Priority 取高者：`squire_thanks_promotion`(220) 会**压过**
                        //   `squire_summoned_greeting`(218) ⇒ 玩家听到的是"感谢提拔"而不是"我从英灵殿回来了"。
                        summoned.JustPromoted = false;
                    }
                }
                catch (Exception ex) { MeritDebug.Log("英灵", "登记召唤记录异常: " + ex.Message); }

                MeritDebug.Log("英灵", string.Format("还原完成 名字={0} 等级={1} 装备{2}+{3}件",
                    snap.DisplayName, hero.Level,
                    snap.BattleEquipment.Count, snap.CivilianEquipment.Count));

                // 【诊断】还原后的特质**逐个打出来**，与「采集特质明细」逐项对照（跨档是否真的带齐看这里）
                try
                {
                    var tsb = new StringBuilder();
                    var allTraits = TraitObject.All;
                    if (allTraits != null)
                    {
                        foreach (TraitObject t in allTraits)
                        {
                            if (t == null || string.IsNullOrEmpty(t.StringId)) continue;
                            int lv = hero.GetTraitLevel(t);
                            if (lv != 0) tsb.Append(t.StringId).Append('=').Append(lv).Append(' ');
                        }
                    }
                    MeritDebug.Log("英灵", "召唤后特质明细：" + (tsb.Length > 0 ? tsb.ToString().Trim() : "(全为 0)"));
                }
                catch { }

                // 【诊断】列出所有侍从的实时状态 —— 用于排查"召唤后原件变成停留/不可用"这类问题。
                // 每条会打出：队伍归属 + StayingInSettlement（"停留"状态的直接来源）+ 带队模式。
                try
                {
                    foreach (SquireInfo s in SquireManager.Squires)
                    {
                        if (s == null) continue;
                        Hero h = MeritDataManager.FindBoundHero(s.HeroStringId);
                        MeritDebug.Log("英灵-诊断", string.Format(
                            "侍从 {0} | 名字={1} | 队伍={2} | 停留={3} | 模式={4}",
                            s.HeroStringId,
                            h != null && h.Name != null ? h.Name.ToString() : "(英雄未加载)",
                            h != null && h.PartyBelongedTo != null ? h.PartyBelongedTo.Name.ToString() : "null",
                            h != null && h.StayingInSettlement != null ? h.StayingInSettlement.Name.ToString() : "null",
                            s.PartyModeRaw));
                    }
                }
                catch { /* 诊断失败不影响主流程 */ }

                return hero;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaSnapshotService.Restore 异常", ex);
                return null;
            }
        }

        /// <summary>英灵称号前缀（用于区分召唤出的英灵与原件）</summary>
        public const string ValhallaTitlePrefix = "英灵·";

        /// <summary>把称号加工成英灵称号：加「英灵·」前缀（已带则不重复加）</summary>
        public static string BuildValhallaTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "英灵";
            if (title.StartsWith(ValhallaTitlePrefix, StringComparison.Ordinal)) return title;
            return ValhallaTitlePrefix + title;
        }

        /// <summary>
        /// 从英雄全名里反推角色名（去掉称号前缀）。英雄全名的构成是「称号 + 角色名」
        /// （`SquirePromotionService.SetHeroName(fullPrefix, finalSuffix)`），所以剥掉称号即可。
        /// 反推不出来时才退回档案里的 GivenName。
        /// </summary>
        private static string ExtractRoleName(Hero hero, string title, string fallback)
        {
            try
            {
                string full = (hero != null && hero.Name != null) ? hero.Name.ToString() : null;
                if (!string.IsNullOrEmpty(full))
                {
                    full = full.Trim();
                    if (!string.IsNullOrEmpty(title) && full.StartsWith(title, StringComparison.Ordinal))
                    {
                        string rest = full.Substring(title.Length).Trim();
                        if (!string.IsNullOrEmpty(rest)) return rest;
                    }
                    return full;
                }
            }
            catch { }
            return fallback;
        }

        // ───────── 兵种 id 的取得与校验（英灵召唤能否成功全看这个字段） ─────────

        /// <summary>英雄 id 的三个前缀（`SquireManager.GetIdentityPrefix` 用的就是它们）</summary>
        private static readonly string[] HeroIdPrefixes = { "squire_", "knight_", "companion_" };

        /// <summary>
        /// 判断一个 id 是否"看起来是英雄 id"而不是兵种 id。
        /// 晋升时 `SquirePromotionService` 会 `CreateFrom(兵种)` 造副本并把副本 StringId 改成
        /// `squire_/knight_/companion_ + 12 位 GUID` ⇒ 拿 `hero.CharacterObject.StringId` 当兵种 id
        /// 是错的（曾把两条英灵写坏）。
        /// </summary>
        public static bool LooksLikeHeroId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            for (int i = 0; i < HeroIdPrefixes.Length; i++)
            {
                if (id.StartsWith(HeroIdPrefixes[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 兵种 id 有效性：非空、不像英雄 id ⇒ 有效。
        /// ⚠️ **不要求"当前查得到 CharacterObject"** —— 兵种可能来自未安装的 DLC，查不到不代表 id 错；
        /// 只有"英雄 id"才是绝对错的值。查不到的情况另打警告，不拒绝。
        /// </summary>
        public static bool IsValidTroopId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            return !LooksLikeHeroId(id);
        }

        /// <summary>
        /// 从英雄身上取**真正的兵种 id**：取 `CharacterObject.OriginalCharacter`
        /// （`CreateFrom` 会把它链回原始兵种，这是唯一可靠的取值方式）。
        /// 取不到就返回 null —— 宁可留空，也绝不返回英雄自己的 id。
        /// </summary>
        private static string ResolveOriginalTroopId(Hero hero)
        {
            try
            {
                if (hero == null) return null;
                CharacterObject co = hero.CharacterObject;
                if (co == null) return null;

                CharacterObject origin = co.OriginalCharacter;
                if (origin != null && IsValidTroopId(origin.StringId)) return origin.StringId;

                // 走到这里说明这个 CharacterObject 自己没有 origin（不是 CreateFrom 造的副本），
                // 那它本身就是原始兵种 —— 但只有在它不像英雄 id 时才敢用。
                return IsValidTroopId(co.StringId) ? co.StringId : null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "取原始兵种 id 异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 修补老档脏数据：快照 `TroopId` 是英雄 id 时，用 `SourceHeroStringId` 找回英雄取原始兵种。
        /// 改成功会就地回填 `snap.TroopId`（快照对象是引用，随下次存档落盘）。
        /// </summary>
        /// <returns>是否修补成功</returns>
        private static bool TryHealTroopId(ValhallaHero snap)
        {
            if (snap == null || string.IsNullOrEmpty(snap.SourceHeroStringId)) return false;
            try
            {
                Hero src = Hero.Find(snap.SourceHeroStringId);
                if (src == null) return false;
                string real = ResolveOriginalTroopId(src);
                if (!IsValidTroopId(real)) return false;
                MeritDebug.Log("英灵", string.Format(
                    "脏数据修补：英灵「{0}」的兵种 id 由 {1} 修正为 {2}（旧档写入的是英雄 id）",
                    snap.DisplayName, snap.TroopId, real));
                snap.TroopId = real;
                return true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "脏数据修补异常: " + ex.Message);
                return false;
            }
        }

        // ───────── 性格（persona）：模板影响里最隐蔽的一项 ─────────

        /// <summary>反射写 `CharacterObject._persona`（原生只有 `GetPersona()` 可读，**没有公开 setter**）</summary>
        private static System.Reflection.FieldInfo _personaField;
        private static bool _personaFieldResolved;

        private static bool SetCharacterPersona(Hero hero, TraitObject persona)
        {
            try
            {
                if (hero == null || hero.CharacterObject == null || persona == null) return false;

                if (!_personaFieldResolved)
                {
                    _personaFieldResolved = true;
                    _personaField = typeof(CharacterObject).GetField("_persona",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (_personaField == null)
                        MeritDebug.Log("英灵", "写性格：找不到 CharacterObject._persona 字段（原生结构可能变了）");
                }
                if (_personaField == null) return false;

                _personaField.SetValue(hero.CharacterObject, persona);
                return true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "写性格异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 取英雄的性格 id（如 `softspoken` / `curt` / `ironic` / `earnest`）。
        /// ⚠️ `GetPersona()` 在 `_persona == null` 时**返回默认的 `PersonaSoftspoken`**
        /// （CharacterObject.cs:801-807），所以"取到 softspoken"未必代表他原本就温和 —— 这也正是
        /// 维护者看到"所有召唤出来的英灵性格都一样"的原因。
        /// </summary>
        private static string ResolvePersonaId(Hero hero)
        {
            try
            {
                if (hero == null || hero.CharacterObject == null) return null;
                TraitObject p = hero.CharacterObject.GetPersona();
                return p != null ? p.StringId : null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "取性格异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>取英雄的文化 id（拿不到返回 null）</summary>
        private static string ResolveCultureId(Hero hero)
        {
            try
            {
                if (hero == null) return null;
                CultureObject culture = hero.Culture;
                return culture != null ? culture.StringId : null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "取文化 id 异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>按 id 找文化（⚠️ 原生**没有** `CultureObject.All`，只能走 ObjectManager）</summary>
        private static CultureObject FindCulture(string cultureId)
        {
            if (string.IsNullOrEmpty(cultureId)) return null;
            try
            {
                CultureObject c = Game.Current?.ObjectManager?.GetObject<CultureObject>(cultureId);
                if (c != null) return c;
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "查文化异常: " + ex.Message); }
            return null;
        }

        /// <summary>
        /// 取该文化的第一个**非英雄**兵种（兜底骨架用）。
        /// ⚠️ 必须排除英雄：`CharacterObject.Culture` 在 `IsHero` 时会去读 `HeroObject.Culture`
        /// （CharacterObject.cs:258-267），拿英雄当模板既可能空引用，也会弄脏
        /// 「一个 CharacterObject 只属于一个 Hero」的双向绑定（Hero.cs:1236）。
        /// </summary>
        private static CharacterObject FindFallbackTroopOfCulture(CultureObject culture)
        {
            if (culture == null) return null;
            try
            {
                var all = CharacterObject.All;
                if (all == null) return null;
                foreach (CharacterObject c in all)
                {
                    if (c == null || c.IsHero) continue;
                    if (LooksLikeHeroId(c.StringId)) continue;   // 我们自己造的英雄副本也跳过
                    CultureObject cc;
                    try { cc = c.Culture; } catch { continue; }
                    if (cc == culture && IsValidTroopId(c.StringId)) return c;
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "扫同文化兵种异常: " + ex.Message); }
            return null;
        }

        /// <summary>
        /// 决定这次召唤用**哪个兵种**当骨架。
        /// Hero 只能由 `CharacterObject` 构造出来（`new Hero(stringId, characterObject, …)`，
        /// Hero.cs:1474），所以这一步是硬需求。优先用快照里的原兵种；它已失效
        /// （DLC 卸载 / 别的 mod 删掉该兵种）时**降级**到同文化兵种当骨架 ——
        /// 降级只影响「出生」（文化 / 性别 / 装备池），属性 / 技能 / 等级 / 特质 / 装备随后由快照逐项覆盖。
        /// </summary>
        private static CharacterObject ResolveTemplateForRestore(ValhallaHero snap, out string note)
        {
            note = null;

            CharacterObject exact = SquirePromotionService.FindTroopTemplate(snap.TroopId);
            if (exact != null && !exact.IsHero) return exact;

            // ── 降级链：本文化基础兵种 → 本文化精锐基础兵种 → 本文化任意非英雄兵种 ──
            CultureObject culture = FindCulture(snap.CultureId);
            CharacterObject fallback = null;
            string how = null;
            if (culture != null)
            {
                if (culture.BasicTroop != null && !culture.BasicTroop.IsHero)
                {
                    fallback = culture.BasicTroop; how = "本文化基础兵种";
                }
                else if (culture.EliteBasicTroop != null && !culture.EliteBasicTroop.IsHero)
                {
                    fallback = culture.EliteBasicTroop; how = "本文化精锐基础兵种";
                }
                else
                {
                    fallback = FindFallbackTroopOfCulture(culture);
                    how = "本文化任意兵种";
                }
            }

            if (fallback == null)
            {
                MeritDebug.Log("英灵", string.Format(
                    "兜底失败：原兵种 {0} 已不可用，且文化 {1} 下也没有可用的非英雄兵种当骨架",
                    string.IsNullOrEmpty(snap.TroopId) ? "(空)" : snap.TroopId,
                    string.IsNullOrEmpty(snap.CultureId) ? "(空)" : snap.CultureId));
                return null;
            }

            note = string.Format("原兵种 {0} 在当前游戏里已不可用，改用{1} {2} 作为骨架",
                string.IsNullOrEmpty(snap.TroopId) ? "(空)" : snap.TroopId, how, fallback.StringId);
            MeritDebug.Log("英灵", "兜底降级：" + note);
            return fallback;
        }

        // ───────── 成长层：技能经验 / 专精 / 未分配点 / 总经验 / 已解锁特长 ─────────
        // 【为什么必须单独做】（ 排查出的最大缺口）这些都在 `HeroDeveloper` 与
        //   `Hero._heroPerks` 里、**不在 `Hero` 的可见属性上**，之前完全没采 ⇒ 跨档召唤出来是
        //   「技能熟练度对、专精格子空着、技能经验归零、未分配点归零、已解锁特长全没了」。
        //   原件活着时会被"原件当模板"掩盖，**跨档必然露出来**（跨档原件一定找不到）。

        // `HeroDeveloper._newFocuses`（`PropertyOwner<SkillObject>`）是私有字段，
        // 但它的 `GetPropertyValue` / `SetPropertyValue` 本身是公开的 ⇒ 反射拿到容器即可。
        private static System.Reflection.FieldInfo _skillFocusField;
        private static bool _skillFocusFieldResolved;
        // `HeroDeveloper.TotalXp` 是 `{ get; private set; }` ⇒ 只能反射写 backing field
        private static System.Reflection.FieldInfo _totalXpField;
        private static bool _totalXpFieldResolved;

        // `HeroDeveloper.SetSkillXp(PropertyObject, float)` 是 **internal**（HeroDeveloper.cs:493）⇒ 反射调用。
        //   ⚠️⚠️ 为什么必须用它、不能用公开的 `AddSkillXp`：
        //   `AddSkillXp` 是**累加**语义 —— `num3 = GetSkillXp(skill) + rawXp`（HeroDeveloper.cs:211-216），
        //   而快照里 `Growth.SkillXps` 存的是**绝对经验值**（`CaptureGrowth` 直接读 `dev.GetSkillXp`）。
        //   累加 ⇒ 经验 = "当前值 + 快照值" ⇒ 随后 `GetSkillLevelChange` 判出正数，
        //   `ChangeSkillLevelFromXpChange` 把**熟练度数值直接加上去**（`:217-220`、`:246-247`）
        //   ⇒ 前面刚按快照写好的熟练度被"还原经验"这一步顶高/顶歪。**绝对写才是正确口径。**
        private static System.Reflection.MethodInfo _setSkillXpMethod;
        private static bool _setSkillXpMethodResolved;

        /// <summary>把技能经验**精确写成**给定值（不是累加）。反射失败时回退 `AddSkillXp`（累加口径）。</summary>
        private static void WriteSkillXpExact(HeroDeveloper dev, SkillObject skill, float xp)
        {
            if (dev == null || skill == null) return;
            if (_setSkillXpMethod == null && !_setSkillXpMethodResolved)
            {
                _setSkillXpMethodResolved = true;
                try
                {
                    _setSkillXpMethod = typeof(HeroDeveloper).GetMethod("SetSkillXp",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                        null, new Type[] { typeof(PropertyObject), typeof(float) }, null);
                }
                catch (Exception rex) { MeritDebug.Log("英灵", "解析 HeroDeveloper.SetSkillXp 异常: " + rex.Message); }
                if (_setSkillXpMethod == null)
                    MeritDebug.Log("英灵", "找不到 HeroDeveloper.SetSkillXp（原生结构可能变了）⇒ 回退 AddSkillXp（累加口径）");
            }

            if (_setSkillXpMethod != null)
            {
                _setSkillXpMethod.Invoke(dev, new object[] { skill, xp });
                return;
            }
            dev.AddSkillXp(skill, xp, false, false);
        }

        /// <summary>
        /// 【熟练度自校验】回读英雄实际熟练度，与快照期望值逐项比对并落日志（不一致升为错误级）。
        ///
        /// ⚠️ 为什么需要：维护者报过「召唤出来的英灵熟练度是兵种模板值」，
        ///   而"还原技能"这一层原先**一行日志都没有** ⇒ 日志里看不出到底写没写。
        ///   有了这行 `熟练度校验：N/M 项一致`，下次实测就能一眼定性（内部诊断，零游戏性影响）。
        /// </summary>
        private static void VerifySkillValues(Hero hero, ValhallaHero snap)
        {
            try
            {
                if (hero == null || snap == null || snap.Skills == null || snap.Skills.Count == 0) return;

                // ⚠️ 坏快照保护时这两块本来就没写 ⇒ 比对必然"全不一致"，那行日志只会误导人
                if (LastRestoreCorruptStats)
                {
                    MeritDebug.Log("英灵", "熟练度校验：**已跳过**（坏快照保护生效，本次未写入熟练度）");
                    return;
                }

                int same = 0, diff = 0, miss = 0;
                var sb = new StringBuilder();
                foreach (KeyValuePair<string, int> kv in snap.Skills)
                {
                    SkillObject s = FindSkill(kv.Key);
                    if (s == null) { miss++; continue; }
                    int actual = hero.GetSkillValue(s);
                    if (actual == kv.Value) { same++; continue; }
                    diff++;
                    if (sb.Length < 300)
                        sb.Append(kv.Key).Append(":期望").Append(kv.Value).Append("/实际").Append(actual).Append(' ');
                }

                MeritDebug.Log("英灵", string.Format(
                    "熟练度校验：{0}/{1} 项一致（不一致 {2} 项，找不到 {3} 项）{4}",
                    same, snap.Skills.Count, diff, miss,
                    diff > 0 ? "｜不一致：" + sb.ToString().Trim() : ""));

                if (diff > 0)
                {
                    MeritModSubModule.LogError(string.Format(
                        "英灵还原：熟练度与快照不一致 {0} 项（可能是原生等级/经验联动改写了数值）", diff),
                        new InvalidOperationException(sb.ToString()));
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "熟练度校验异常: " + ex.Message); }
        }

        private static PropertyOwner<SkillObject> ResolveSkillFocuses(HeroDeveloper dev)
        {
            try
            {
                if (dev == null) return null;
                if (_skillFocusField == null && !_skillFocusFieldResolved)
                {
                    _skillFocusFieldResolved = true;
                    _skillFocusField = typeof(HeroDeveloper).GetField("_newFocuses",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (_skillFocusField == null)
                        MeritDebug.Log("英灵", "找不到 HeroDeveloper._newFocuses 字段（原生结构可能变了）");
                }
                if (_skillFocusField == null) return null;
                return _skillFocusField.GetValue(dev) as PropertyOwner<SkillObject>;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "取技能专精容器异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>采集成长层。拿不到 `HeroDeveloper` 时返回 null（整层跳过，不写假数据）。</summary>
        private static GrowthSnapshot CaptureGrowth(Hero hero)
        {
            try
            {
                if (hero == null) return null;
                var g = new GrowthSnapshot();
                g.Captured = true;

                HeroDeveloper dev = hero.HeroDeveloper;
                if (dev != null)
                {
                    g.UnspentFocusPoints = dev.UnspentFocusPoints;
                    g.UnspentAttributePoints = dev.UnspentAttributePoints;
                    g.TotalXp = dev.TotalXp;

                    PropertyOwner<SkillObject> focuses = ResolveSkillFocuses(dev);
                    foreach (SkillObject s in SkillList)
                    {
                        if (s == null) continue;
                        g.SkillXps[s.StringId] = dev.GetSkillXp(s);
                        if (focuses != null) g.SkillFocuses[s.StringId] = focuses.GetPropertyValue(s);
                    }
                }

                // 已解锁特长（`Hero.GetPerkValue` 读；写回要用 `HeroDeveloper.AddPerk`）
                var allPerks = PerkObject.All;
                if (allPerks != null)
                {
                    foreach (PerkObject p in allPerks)
                    {
                        if (p == null) continue;
                        if (hero.GetPerkValue(p)) g.PerkIds.Add(p.StringId);
                    }
                }

                MeritDebug.Log("英灵", string.Format(
                    "采集成长层：技能经验{0}项 专精{1}项 特长{2}个｜未分配专精点{3} 未分配属性点{4} 总经验{5}",
                    g.SkillXps.Count, g.SkillFocuses.Count, g.PerkIds.Count,
                    g.UnspentFocusPoints, g.UnspentAttributePoints, g.TotalXp));
                return g;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵成长层采集异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 还原成长层。
        /// ⚠️ **必须在「技能熟练度」与「等级」都写好之后调用**：`AddSkillXp` 内部会触发升级检查
        ///    （`GainRawXp` → `CheckLevel`），可能改动等级与未分配点 ⇒ 所以顺序是
        ///    「技能(外部已设) → 专精 → 经验 → 未分配点/总经验 → 特长」，且**未分配点最后写**。
        /// </summary>
        private static void ApplyGrowth(Hero hero, GrowthSnapshot g)
        {
            if (hero == null || g == null || !g.Captured)
            {
                // ⚠️ 原来是**静默 return**（ 加日志）：旧快照没有成长层时整层跳过，
                //   技能经验/专精/未分配点会停留在晋升流程给的模板值上 —— 不留痕就没人知道为什么对不上。
                MeritDebug.Log("英灵", g == null
                    ? "成长层还原跳过：快照里没有成长层（旧格式）⇒ 经验/专精/未分配点保持晋升时写入的值"
                    : "成长层还原跳过：Captured=false（采集当时就没取到）");
                return;
            }

            HeroDeveloper dev = hero.HeroDeveloper;
            if (dev == null)
            {
                MeritDebug.Log("英灵", "成长层还原跳过：HeroDeveloper 为空");
                return;
            }

            // ① 技能专精（0-5 格）
            try
            {
                PropertyOwner<SkillObject> focuses = ResolveSkillFocuses(dev);
                if (focuses != null && g.SkillFocuses != null)
                {
                    foreach (KeyValuePair<string, int> kv in g.SkillFocuses)
                    {
                        SkillObject s = FindSkill(kv.Key);
                        if (s != null) focuses.SetPropertyValue(s, kv.Value);
                    }
                    MeritDebug.Log("英灵", "还原技能专精：" + g.SkillFocuses.Count + " 项");
                }
                else if (g.SkillFocuses != null && g.SkillFocuses.Count > 0)
                {
                    MeritDebug.Log("英灵", "技能专精还原跳过：取不到 _newFocuses");
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原技能专精异常: " + ex.Message); }

            // ② 技能经验（⚠️ 快照存的是**绝对经验值**（采集侧直接读 `dev.GetSkillXp`），
            //    所以这里必须**精确写**、不能累加 —— 详见 `WriteSkillXpExact` 的注释）
            try
            {
                int n = 0, zero = 0, miss = 0;
                if (g.SkillXps != null)
                {
                    foreach (KeyValuePair<string, float> kv in g.SkillXps)
                    {
                        if (kv.Value <= 0f) { zero++; continue; }   // 0 是**正常值**（该技能一点经验都没有）
                        SkillObject s = FindSkill(kv.Key);
                        if (s == null) { miss++; continue; }
                        WriteSkillXpExact(dev, s, kv.Value);
                        n++;
                    }
                }
                MeritDebug.Log("英灵", string.Format(
                    "还原技能经验：写 {0} 项（绝对口径）/ 0 值 {1} 项 / 找不到 {2} 项 / 快照共 {3} 项",
                    n, zero, miss, g.SkillXps != null ? g.SkillXps.Count : 0));
            }
            catch (Exception ex) { MeritModSubModule.LogError("英灵还原技能经验异常", ex); }

            // ③ 未分配点（放在最后写，避免被升级检查叠加）
            try
            {
                dev.UnspentFocusPoints = g.UnspentFocusPoints;
                dev.UnspentAttributePoints = g.UnspentAttributePoints;
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原未分配点异常: " + ex.Message); }

            // ④ 总经验（`TotalXp` 是 private set ⇒ 反射写）
            try
            {
                if (_totalXpField == null && !_totalXpFieldResolved)
                {
                    _totalXpFieldResolved = true;
                    _totalXpField = typeof(HeroDeveloper).GetField("_totalXp",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                }
                if (_totalXpField != null) _totalXpField.SetValue(dev, g.TotalXp);
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原总经验异常: " + ex.Message); }

            // ⑤ 已解锁特长
            try
            {
                int n = 0;
                if (g.PerkIds != null)
                {
                    foreach (string pid in g.PerkIds)
                    {
                        if (string.IsNullOrEmpty(pid)) continue;
                        PerkObject p = Game.Current != null && Game.Current.ObjectManager != null
                            ? Game.Current.ObjectManager.GetObject<PerkObject>(pid) : null;
                        if (p == null) continue;
                        if (hero.GetPerkValue(p)) continue;   // 已解锁就跳过
                        dev.AddPerk(p);
                        n++;
                    }
                }
                if (n > 0)
                {
                    // 验证用：打完"新增几个"还要打"现在一共几个"，才能确认真的还原齐了
                    // （`GetPerkValue` 为 true 的会被跳过不计入 n，光看 n 会以为少还原了）
                    int totalPerks = 0;
                    try
                    {
                        var allp = PerkObject.All;
                        if (allp != null)
                        {
                            foreach (PerkObject p in allp)
                            {
                                if (p != null && hero.GetPerkValue(p)) totalPerks++;
                            }
                        }
                    }
                    catch { }
                    MeritDebug.Log("英灵", string.Format(
                        "还原已解锁特长：新增 {0} 个（当前共 {1} 个，快照记录 {2} 个）",
                        n, totalPerks, g.PerkIds != null ? g.PerkIds.Count : 0));
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原特长异常: " + ex.Message); }
        }

        // ───────── 模板层：`CharacterObject` 上的阵型 / 种族 / 抗性 ─────────
        // ⚠️ `Hero` 不继承 `CharacterObject`，这些字段在他们的 `CharacterObject` 上；
        //    建英雄时 `CreateFrom` + `FillFrom` 会从**兵种模板**抄进来 ⇒ 跨档时必须写回副本。

        /// <summary>采集模板层（从 `hero.CharacterObject` 读）</summary>
        private static TemplateSnapshot CaptureTemplate(Hero hero)
        {
            try
            {
                if (hero == null || hero.CharacterObject == null) return null;
                CharacterObject cc = hero.CharacterObject;
                var t = new TemplateSnapshot();
                t.Captured = true;
                t.DefaultFormationClass = (int)cc.DefaultFormationClass;
                t.FormationPositionPreference = (int)cc.FormationPositionPreference;
                t.Race = cc.Race;
                t.KnockbackResistance = cc.KnockbackResistance;
                t.KnockdownResistance = cc.KnockdownResistance;
                t.DismountResistance = cc.DismountResistance;
                // 这两项在 `Hero` 上（不在 CharacterObject），同样属于"建完后会被默认值顶掉"的
                try { t.PreferredUpgradeFormation = (int)hero.PreferredUpgradeFormation; } catch { }
                try { t.Gold = hero.Gold; } catch { }
                MeritDebug.Log("英灵", string.Format(
                    "采集模板层：阵型={0} 位置偏好={1} 种族={2} 抗性={3}/{4}/{5}",
                    t.DefaultFormationClass, t.FormationPositionPreference, t.Race,
                    t.KnockbackResistance, t.KnockdownResistance, t.DismountResistance));
                return t;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "采集模板层异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 把模板层写进英雄的 `CharacterObject`（= 那个 `CreateFrom` 副本）。
        /// ⚠️ 这些属性大多是 `{ get; protected set; }` / `{ get; private set; }`，**只能用反射写**；
        ///    FieldInfo/PropertyInfo 静态缓存一次。
        /// </summary>
        private static void ApplyTemplate(Hero hero, TemplateSnapshot t)
        {
            if (hero == null || hero.CharacterObject == null || t == null || !t.Captured) return;
            CharacterObject cc = hero.CharacterObject;
            int ok = 0;

            ok += SetMemberValue(cc, "DefaultFormationClass", (FormationClass)t.DefaultFormationClass);
            ok += SetMemberValue(cc, "FormationPositionPreference", (FormationClass)t.FormationPositionPreference);
            ok += SetMemberValue(cc, "Race", t.Race);
            ok += SetMemberValue(cc, "KnockbackResistance", t.KnockbackResistance);
            ok += SetMemberValue(cc, "KnockdownResistance", t.KnockdownResistance);
            ok += SetMemberValue(cc, "DismountResistance", t.DismountResistance);
            // 这两项在 `Hero` 上
            ok += SetMemberValue(hero, "PreferredUpgradeFormation", (FormationClass)t.PreferredUpgradeFormation);
            ok += SetMemberValue(hero, "Gold", t.Gold);

            MeritDebug.Log("英灵", string.Format("还原模板层：{0}/8 项写入成功", ok));
        }

        // ───────── 【体检】字段覆盖审计（"别漏了"的保障）─────────

        /// <summary>
        /// 已知**不该带**或**已在别处精确覆盖**的字段 —— 审计时不算"漏"。
        /// 【不该带的】家族血缘 / 位置队伍 / 俘虏 / 职务资产 / 生死标记 / 认知计时：跨档重建时这些都该重新给。
        /// 【别处已覆盖的】文化 / 性别 / 等级 / 年龄 / 体型 / 三套装备 / 血量 / 名字 / 特质 / 技能 / 属性 / 成长层 / 性格。
        /// </summary>
        private static readonly HashSet<string> AuditKnownSkip = new HashSet<string>
        {
            // ── 家族 / 血缘 / 婚姻（不该跨档带）──
            "_clan", "_originClan", "_supporterOf", "_companionOf",
            "_father", "_mother", "_spouse", "_exSpouses", "_children",
            // ── 位置 / 队伍 / 俘虏 ──
            "_partyBelongedTo", "_stayingInSettlement", "PartyBelongedToAsPrisoner", "CaptivityStartTime",
            // ── 职务 / 资产 ──
            "_governorOf", "_ownedWorkshops", "SpecialItems",
            // ── 生死 / 死亡标记 ──
            "_heroState", "_birthDay", "_deathDay", "DeathMark", "DeathMarkKillerHero", "LastKnownClosestSettlement",
            // ── 认知 / 计时 ──
            "_isKnownToPlayer", "_hasMet", "LastMeetingTimeWithPlayer", "LastExaminedLogEntryID",
            "LastTimeStampForActivity", "_passedTimeAtHomeSettlement",
            // ── 已由别处精确覆盖 ──
            "_characterObject", "_firstName", "_name", "_culture", "Culture", "IsFemale", "Level",
            "_defaultAge", "_health", "HitPoints",
            "_battleEquipment", "_civilianEquipment", "_stealthEquipment",
            "StaticBodyProperties", "Weight", "Build", "EncyclopediaText",
            "_heroTraits", "_heroSkills", "_characterAttributes",
            // ── 刻意不动（身份由晋升决定） / 不影响 ──
            "Occupation", "HiddenInEncyclopedia", "IsMinorFactionHero",
            // ── 已纳入本轮新快照 ──
            "_persona", "_heroPerks", "_heroDeveloper", "PreferredUpgradeFormation", "Gold",
            "DefaultFormationClass", "FormationPositionPreference", "Race",
            "KnockbackResistance", "KnockdownResistance", "DismountResistance",
        };

        /// <summary>
        /// 【体检】审计"快照到底覆盖了哪些字段"。
        /// 反射枚举 `Hero` / `CharacterObject` / `HeroDeveloper` 上所有带
        /// `SaveableFieldAttribute` / `SaveablePropertyAttribute` 的成员，分三档：
        /// **已覆盖**（在 `AuditKnownSkip` 或已纳入）/ **⚠️未覆盖**（真正需要关注的缺口）。
        /// ⚠️ 这是"别漏了"的保障：原生升级新增字段时点一下就能发现，不用靠人记。
        /// </summary>
        public static string RunCoverageAudit()
        {
            try
            {
                if (Campaign.Current == null) return "英灵体检：请先进入存档";

                var uncovered = new List<string>();
                int total = 0, covered = 0;

                Type[] types = { typeof(Hero), typeof(CharacterObject), typeof(HeroDeveloper) };
                foreach (Type ty in types)
                {
                    var members = new List<MemberInfo>();
                    members.AddRange(ty.GetFields(System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));
                    members.AddRange(ty.GetProperties(System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));

                    foreach (MemberInfo mi in members)
                    {
                        bool saveable = false;
                        try
                        {
                            foreach (object a in mi.GetCustomAttributes(false))
                            {
                                string an = a.GetType().Name;
                                if (an == "SaveableFieldAttribute" || an == "SaveablePropertyAttribute")
                                { saveable = true; break; }
                            }
                        }
                        catch { }
                        if (!saveable) continue;

                        total++;
                        if (AuditKnownSkip.Contains(mi.Name)) { covered++; continue; }
                        uncovered.Add(ty.Name + "." + mi.Name);
                    }
                }

                var sb = new StringBuilder();
                sb.AppendFormat("英灵体检：可存档成员 {0} 个｜已覆盖 {1} 个｜⚠️未覆盖 {2} 个",
                    total, covered, uncovered.Count);
                if (uncovered.Count > 0)
                {
                    sb.Append("｜未覆盖清单：");
                    sb.Append(string.Join(", ", uncovered.ToArray()));
                }
                string report = sb.ToString();
                MeritDebug.Log("英灵", report);
                return report;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵体检异常", ex);
                return "英灵体检异常：" + ex.Message;
            }
        }

        /// <summary>
        /// 按名字写一个成员（属性 setter 优先，其次字段）。
        /// ⚠️ 允许写 `protected set` / `private set`（反射可访问），失败**打日志不静默**。
        /// </summary>
        private static int SetMemberValue(object target, string name, object value)
        {
            try
            {
                if (target == null || string.IsNullOrEmpty(name)) return 0;

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public
                    | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

                // ⚠️ **必须沿继承链逐级找**（`DeclaredOnly` + 基类循环）——  实测踩过：
                //    `KnockbackResistance` / `KnockdownResistance` / `DismountResistance` 定义在**基类**
                //    `BasicCharacterObject` 上、且 setter 是 private，而 `BindingFlags.NonPublic`
                //    **只对当前类型自己的私有成员有效**（`FlattenHierarchy` 也只管 static 成员）
                //    ⇒ 从派生类型 `CharacterObject` 上直接查会"找不到可写成员"。
                for (Type t = target.GetType(); t != null; t = t.BaseType)
                {
                    PropertyInfo pi = t.GetProperty(name, flags);
                    if (pi != null && pi.CanWrite)
                    {
                        pi.SetValue(target, value, null);
                        return 1;
                    }

                    FieldInfo fi = t.GetField(name, flags);
                    if (fi != null)
                    {
                        fi.SetValue(target, value);
                        return 1;
                    }
                }

                MeritDebug.Log("英灵", string.Format("模板层写入跳过：找不到可写成员 {0}", name));
                return 0;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", string.Format("模板层写入 {0} 异常: {1}", name, ex.Message));
                return 0;
            }
        }

        /// <summary>把快照覆盖到英雄身上（外观/属性/技能/特质/等级/装备/百科）</summary>
        public static void ApplySnapshot(Hero hero, ValhallaHero snap)
        {
            if (hero == null || snap == null) return;

            // 文化（⚠️ 文化**只从兵种模板带出来**（Hero.SetInitialValuesFromCharacter），
            //    所以走了降级路径（骨架兵种不是原兵种）时必须显式写回，
            //    否则名字库 / 外貌 / 兵种树归属会跟着骨架兵种的文化跑偏。`Hero.Culture` 是 public 字段）
            try
            {
                CultureObject culture = FindCulture(snap.CultureId);
                if (culture != null && hero.Culture != culture)
                {
                    hero.Culture = culture;
                    MeritDebug.Log("英灵", "还原文化：" + culture.StringId);
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原文化异常: " + ex.Message); }

            // 外观（⚠️ Hero.Age 是只读计算属性 ⇒ 只能通过 SetBirthDay 反推年龄）
            try
            {
                hero.Weight = snap.Weight;
                hero.Build = snap.Build;
                // Hero.Age 只读 ⇒ 通过生日反推：生日 = 现在 - 年龄（ToYears 是 double，Years() 要 float）
                hero.SetBirthDay(CampaignTime.Years((float)(CampaignTime.Now.ToYears - snap.Age)));
                ulong[] keys = ParseStaticKeys(snap.StaticBodyKeys);
                if (keys != null && keys.Length == 8)
                {
                    hero.StaticBodyProperties = new StaticBodyProperties(
                        keys[0], keys[1], keys[2], keys[3], keys[4], keys[5], keys[6], keys[7]);
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原外观异常: " + ex.Message); }

            // ⭐【坏快照保护】（ 新增，勿回退）：属性与熟练度**同时全 0** ⇒ 判定为坏快照，
            //   下面这两块**都跳过**（保留英雄现值）。宁可数值不还原，也**绝不能把一个好英雄打成 0** ——
            //   实测事故：一条全 0 的坏快照被反复收录/召唤，把原本数值正常的英雄也清零了
            //   （采集侧的"体检门"负责不放它进来，这里负责"万一已经进来了"的兜底）。
            LastRestoreCorruptStats = (CountNonZero(snap.Attributes) == 0 && CountNonZero(snap.Skills) == 0);
            if (LastRestoreCorruptStats)
            {
                MeritModSubModule.LogError(string.Format(
                    "英灵还原：快照「{0}」的属性与熟练度**全为 0**，已跳过这两块写入（保留英雄当前数值）—— 这是坏数据，建议遣散该英灵后重新采集",
                    snap.DisplayName), new InvalidOperationException("snapshot attributes & skills are all zero"));
            }

            // 属性（强转 PropertyOwner 写，绕开 internal 方法）
            try
            {
                if (LastRestoreCorruptStats)
                {
                    MeritDebug.Log("英灵", "还原属性：**已跳过**（坏快照保护）");
                }
                else
                {
                    PropertyOwner<CharacterAttribute> owner =
                        hero.CharacterAttributes as PropertyOwner<CharacterAttribute>;
                    if (owner != null)
                    {
                        foreach (KeyValuePair<string, int> kv in snap.Attributes)
                        {
                            CharacterAttribute attr = FindAttribute(kv.Key);
                            if (attr != null) owner.SetPropertyValue(attr, kv.Value);
                        }
                    }
                    else
                    {
                        MeritDebug.Log("英灵", "属性还原失败：CharacterAttributes 不是 PropertyOwner（原生结构可能变了）");
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原属性异常: " + ex.Message); }

            // 技能熟练度（数值）
            // ⚠️⚠️  两处修改：
            //   ① **必须打日志**（原来成功/失败都不打 —— 这是"静默用模板值"最典型的形态：
            //      `snap.Skills` 一旦是空字典就整块跳过，不抛异常、不留痕，玩家看到的正好是模板值）；
            //   ② 用**公开**的 `HeroDeveloper.SetInitialSkillLevel`（HeroDeveloper.cs:190）而不是裸 `SetSkillValue`
            //      —— 它一次做三件事：`SetSkillXp(该等级所需经验)` + `SetSkillValue` + `InitializeSkillXp`，
            //      让"熟练度 ↔ 经验"口径自洽（随后 `ApplyGrowth` 再按快照把经验**精确**写成绝对值）。
            try
            {
                if (snap.Skills == null || snap.Skills.Count == 0)
                {
                    MeritModSubModule.LogError("英灵还原：快照里没有任何技能项，熟练度会停留在模板值",
                        new InvalidOperationException("snap.Skills is empty"));
                }

                HeroDeveloper dev = hero.HeroDeveloper;
                int ok = 0, miss = 0, fallback = 0;
                var missing = new StringBuilder();
                if (LastRestoreCorruptStats)
                {
                    MeritDebug.Log("英灵", "还原技能：**已跳过**（坏快照保护，保留英雄当前熟练度）");
                }
                else
                {
                    foreach (KeyValuePair<string, int> kv in snap.Skills)
                    {
                        SkillObject skill = FindSkill(kv.Key);
                        if (skill == null)
                        {
                            miss++;
                            if (missing.Length < 200) missing.Append(kv.Key).Append(' ');
                            continue;
                        }
                        if (dev != null) dev.SetInitialSkillLevel(skill, kv.Value);
                        else { hero.SetSkillValue(skill, kv.Value); fallback++; }   // 退路：没有 HeroDeveloper 时只写数值
                        ok++;
                    }
                    MeritDebug.Log("英灵", string.Format(
                        "还原技能：成功 {0} 项 / 本环境找不到 {1} 项 / 快照共 {2} 项{3}{4}",
                        ok, miss, snap.Skills != null ? snap.Skills.Count : 0,
                        missing.Length > 0 ? "｜找不到：" + missing.ToString().Trim() : "",
                        fallback > 0 ? "｜无 HeroDeveloper 走退路 " + fallback + " 项" : ""));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("英灵还原技能异常", ex); }

            // 特质
            try
            {
                // ⚠️⚠️ **先把 `TraitObject.All` 里的特质全部清零，再按快照写入**（ 修「性格对不上」）：
                //   只写"快照里有的项"是不够的 —— 召唤走的是晋升流程，而
                //   `SquireBackgroundGenerator.ApplyTraits`（SquirePromotionService.cs:1324）会给新英雄
                //   **写满 5 个人格特质**；快照里没有的项（原件该特质为 0、因而没被采集）就会**留着它写的值**。
                //   实测：原件 `Mercy=0`，召唤后却是 `Mercy=1`（背景故事生成的）。
                //   ⚠️ 顺带说明：清零也会把政治倾向 / Persona 特质一并归零 —— 这正是我们要的
                //   （它们同样由快照负责还原；旧快照没有这些项时会归零，重新入殿即可带齐）。
                int cleared = 0;
                var allTraits = TraitObject.All;
                if (allTraits != null)
                {
                    foreach (TraitObject t in allTraits)
                    {
                        if (t == null) continue;
                        hero.SetTraitLevel(t, 0);
                        cleared++;
                    }
                }

                int ok = 0, miss = 0;
                foreach (KeyValuePair<string, int> kv in snap.Traits)
                {
                    TraitObject trait = FindAnyTrait(kv.Key);
                    if (trait != null) { hero.SetTraitLevel(trait, kv.Value); ok++; }
                    else miss++;
                }
                MeritDebug.Log("英灵", string.Format(
                    "还原特质：先清零 {0} 项，再按快照写入 {1} 项（{2} 项在本环境找不到）",
                    cleared, ok, miss));
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原特质异常: " + ex.Message); }

            // 等级
            try { hero.Level = snap.Level; }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原等级异常: " + ex.Message); }

            // 【模板层】写进 `hero.CharacterObject`（那个 CreateFrom 副本）：阵型编组/位置偏好/种族/抗性
            try { ApplyTemplate(hero, snap.Template); }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原模板层异常: " + ex.Message); }

            // 【成长层】必须在「技能熟练度」与「等级」都写好之后：`AddSkillXp` 会触发升级检查，
            // 可能改动等级与未分配点，所以未分配点由 `ApplyGrowth` 在最后统一写定。
            try { ApplyGrowth(hero, snap.Growth); }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原成长层异常: " + ex.Message); }

            // ⭐ 熟练度自校验：回读英雄实际值 vs 快照期望值，逐项比对并落日志 ——
            //   这是"自带验收"：以后任何一次召唤，都能在日志里自证熟练度到底写没写对。
            VerifySkillValues(hero, snap);

            // 【性格】persona 只存在 `CharacterObject._persona`（私有字段），而 `CreateFrom` 会把它从
            // **兵种模板**拷过来 ⇒ 不写回的话，跨档召唤后性格就变成模板的性格（实测日志全是 PersonaSoftspoken）
            try
            {
                if (!string.IsNullOrEmpty(snap.PersonaId))
                {
                    TraitObject persona = Game.Current != null && Game.Current.ObjectManager != null
                        ? Game.Current.ObjectManager.GetObject<TraitObject>(snap.PersonaId)
                        : null;
                    if (persona != null && SetCharacterPersona(hero, persona))
                        MeritDebug.Log("英灵", "还原性格：" + snap.PersonaId);
                    else
                        MeritDebug.Log("英灵", "性格还原失败（找不到 persona 特质或写入被拒）：" + snap.PersonaId);
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原性格异常: " + ex.Message); }

            // 性别 / 血量（同样来自兵种模板；可空字段 ⇒ 旧档跳过）
            try { if (snap.IsFemale.HasValue) hero.IsFemale = snap.IsFemale.Value; }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原性别异常: " + ex.Message); }
            try
            {
                if (snap.HitPoints.HasValue)
                {
                    int hp = snap.HitPoints.Value;
                    if (hp > 0) hero.HitPoints = hp;
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原血量异常: " + ex.Message); }

            // 装备
            try
            {
                RestoreEquipment(hero.BattleEquipment, snap.BattleEquipment);
                RestoreEquipment(hero.CivilianEquipment, snap.CivilianEquipment);
                // 第三套（潜行）：旧快照为 null ⇒ 该方法内部直接返回、保持原样
                RestoreEquipment(hero.StealthEquipment, snap.StealthEquipment);
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原装备异常: " + ex.Message); }

            // 百科
            try
            {
                if (!string.IsNullOrEmpty(snap.EncyclopediaText))
                {
                    hero.EncyclopediaText = new TextObject(snap.EncyclopediaText, null);
                }
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原百科异常: " + ex.Message); }

            // 【熟练度镜像】把英雄**本人那份熟练度（真源）**镜像进
            // `CharacterObject.DefaultCharacterSkills` —— 界面读的是那一份（详见 `HeroSkillMirror` 的类注释：
            // 那份表与**兵种模板共用同一个实例**，必须克隆独立实例后反射换字段，绝不能就地写）。
            try
            {
                string mirrorDetail;
                HeroSkillMirror.Sync(hero, out mirrorDetail);
                MeritDebug.Log("英灵", "还原后 " + (mirrorDetail ?? "(无详情)"));
            }
            catch (Exception ex) { MeritDebug.Log("英灵", "还原后熟练度镜像异常: " + ex.Message); }
        }

        // ───────────────────────── 逐字段比对（阶段 1 的验收手段） ─────────────────────────

        /// <summary>比对原英雄与还原英雄，返回人可读的差异报告（无差异时返回"全部一致"）</summary>
        /// <summary>
        /// 【英灵殿陈列用】由快照重建体型：8 个 ulong 静态键 + 年龄/体重/壮实度。
        /// 复用与 `ApplySnapshot` 完全相同的取值方式，保证"场景里站的那个"和"召唤出来的那个"长得一样。
        /// </summary>
        public static BodyProperties BuildBodyProperties(ValhallaHero snap)
        {
            try
            {
                if (snap == null) return BodyProperties.Default;
                ulong[] keys = ParseStaticKeys(snap.StaticBodyKeys);
                if (keys == null || keys.Length != 8) return BodyProperties.Default;
                var sp = new StaticBodyProperties(
                    keys[0], keys[1], keys[2], keys[3], keys[4], keys[5], keys[6], keys[7]);
                return new BodyProperties(
                    new DynamicBodyProperties(snap.Age, snap.Weight, snap.Build), sp);
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "重建体型异常: " + ex.Message);
                return BodyProperties.Default;
            }
        }

        /// <summary>【英灵殿陈列用】由快照重建一套装备（复用已验证的逐槽还原，含外观覆盖项）</summary>
        public static Equipment BuildEquipment(List<EquipSlotSnapshot> snap)
        {
            var eq = new Equipment();
            try { RestoreEquipment(eq, snap); }
            catch (Exception ex) { MeritDebug.Log("英灵", "重建装备异常: " + ex.Message); }
            return eq;
        }

        public static string Compare(Hero a, Hero b)
        {
            if (a == null || b == null) return "比对失败：英雄为空";

            StringBuilder sb = new StringBuilder();
            int diffs = 0;

            DiffF(sb, ref diffs, "Age", a.Age, b.Age);
            DiffF(sb, ref diffs, "Weight", a.Weight, b.Weight);
            DiffF(sb, ref diffs, "Build", a.Build, b.Build);
            DiffI(sb, ref diffs, "Level", a.Level, b.Level);

            if (a.StaticBodyProperties.KeyPart1 != b.StaticBodyProperties.KeyPart1
                || a.StaticBodyProperties.KeyPart8 != b.StaticBodyProperties.KeyPart8)
            {
                sb.Append("外观KeyPart: 不一致; ");
                diffs++;
            }

            foreach (CharacterAttribute attr in AttributeList)
            {
                if (attr == null) continue;
                DiffI(sb, ref diffs, "属性." + attr.StringId,
                    a.GetAttributeValue(attr), b.GetAttributeValue(attr));
            }
            foreach (SkillObject sk in SkillList)
            {
                if (sk == null) continue;
                DiffI(sb, ref diffs, "技能." + sk.StringId,
                    a.GetSkillValue(sk), b.GetSkillValue(sk));
            }
            foreach (TraitObject tr in TraitList)
            {
                if (tr == null) continue;
                DiffI(sb, ref diffs, "特质." + tr.StringId,
                    a.GetTraitLevel(tr), b.GetTraitLevel(tr));
            }

            int eqA = CountEquipment(a.BattleEquipment);
            int eqB = CountEquipment(b.BattleEquipment);
            if (eqA != eqB) { sb.AppendFormat("战斗装备件数 {0}→{1}; ", eqA, eqB); diffs++; }
            eqA = CountEquipment(a.CivilianEquipment);
            eqB = CountEquipment(b.CivilianEquipment);
            if (eqA != eqB) { sb.AppendFormat("民用装备件数 {0}→{1}; ", eqA, eqB); diffs++; }

            if (diffs == 0) return "全部一致 ✅";
            return string.Format("{0} 处差异：{1}", diffs, sb.ToString().TrimEnd(' ', ';'));
        }

        // ───────────────────────── 内部工具 ─────────────────────────

        /// <summary>
        /// 真实的装备槽位（**显式列举**）。
        /// ⚠️ 不要用 `Enum.GetValues(typeof(EquipmentIndex))`：那个枚举里同一槽位有多个别名
        ///   （`Head` / `ArmorItemBeginSlot` / `NonWeaponItemBeginSlot` 都是 5），会重复访问；
        ///   而且还会带出 `None = -1` 这种非槽位值。
        /// </summary>
        private static readonly EquipmentIndex[] RealEquipmentSlots =
        {
            EquipmentIndex.Weapon0, EquipmentIndex.Weapon1,
            EquipmentIndex.Weapon2, EquipmentIndex.Weapon3,
            EquipmentIndex.Head, EquipmentIndex.Body, EquipmentIndex.Leg,
            EquipmentIndex.Gloves, EquipmentIndex.Cape,
            EquipmentIndex.Horse, EquipmentIndex.HorseHarness,
        };

        private static List<EquipSlotSnapshot> CaptureEquipment(Equipment equipment)
        {
            List<EquipSlotSnapshot> list = new List<EquipSlotSnapshot>();
            if (equipment == null) return list;

            foreach (EquipmentIndex idx in RealEquipmentSlots)
            {
                try
                {
                    EquipmentElement el = equipment[idx];
                    if (el.Item == null) continue;
                    list.Add(new EquipSlotSnapshot
                    {
                        Slot = (int)idx,
                        ItemId = el.Item.StringId,
                        ModifierId = el.ItemModifier != null ? el.ItemModifier.StringId : null,
                        // ⚠️ 外观覆盖必须一起存，否则头盔等会丢外观
                        CosmeticItemId = el.CosmeticItem != null ? el.CosmeticItem.StringId : null,
                        // 【玩家锻造物】必须连配方一起存 —— 否则换个存档这件武器就没了
                        // （锻造物的 StringId 是运行期生成的、只属于生成它的那个存档）
                        Recipe = el.Item.IsCraftedByPlayer ? CaptureRecipe(el.Item) : null,
                    });
                }
                catch { /* 个别槽位不可读，跳过 */ }
            }
            return list;
        }

        /// <summary>
        /// 采集玩家锻造武器的配方（= 这把武器的**属性来源**：伤害/速度/长度/重量都由配件+尺寸决定）。
        /// 非锻造物、或读不到配方时返回 null。
        /// </summary>
        private static CraftedWeaponRecipe CaptureRecipe(ItemObject item)
        {
            try
            {
                if (item == null) return null;
                WeaponDesign design = item.WeaponDesign;
                if (design == null || design.Template == null) return null;

                WeaponDesignElement[] pieces = design.UsedPieces;
                if (pieces == null || pieces.Length == 0) return null;

                var r = new CraftedWeaponRecipe
                {
                    TemplateId = design.Template.StringId,
                    ItemName = item.Name != null ? item.Name.ToString() : null,
                    CultureId = item.Culture != null ? item.Culture.StringId : null,
                    PieceIds = new List<string>(pieces.Length),
                    Scales = new List<int>(pieces.Length),
                };

                for (int i = 0; i < pieces.Length; i++)
                {
                    WeaponDesignElement el = pieces[i];
                    bool valid = el != null && el.IsValid && el.CraftingPiece != null;
                    r.PieceIds.Add(valid ? el.CraftingPiece.StringId : null);
                    r.Scales.Add(el != null ? el.ScalePercentage : 100);
                }
                return r;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("英灵", "采集锻造配方异常（该武器将无法跨存档重建）: " + ex.Message);
                return null;
            }
        }

        // ───────── 锻造武器跨存档重建 ─────────

        /// <summary>最近一次还原的装备统计（供召唤流程给玩家一条局内提示）。每次 `Restore` 开头清零。</summary>
        public static int LastEquipmentMissing { get; private set; }
        public static int LastEquipmentRebuilt { get; private set; }

        /// <summary>
        /// 【采集被体检门拦下的原因】。非 null = 这次采集被拒收（坏数据），
        /// 调用方据此给玩家一句**说清楚原因**的提示，而不是笼统的"捕获出错"。
        /// </summary>
        public static string LastCaptureReject { get; private set; }

        /// <summary>
        /// 【还原时发现快照坏数据】。true = 快照的属性与熟练度同时全 0，
        /// 已**跳过这两块覆盖**（保留英雄现值），调用方据此提示玩家。
        /// </summary>
        public static bool LastRestoreCorruptStats { get; private set; }

        /// <summary>统计字典里非 0 的项数（体检用）</summary>
        private static int CountNonZero(Dictionary<string, int> d)
        {
            if (d == null) return 0;
            int n = 0;
            foreach (KeyValuePair<string, int> kv in d) if (kv.Value != 0) n++;
            return n;
        }

        /// <summary>重建缓存：同配方只造一把，避免反复召唤累积垃圾物品（key = 配方指纹）</summary>
        private static readonly Dictionary<string, ItemObject> _rebuildCache = new Dictionary<string, ItemObject>();

        /// <summary>清空重建缓存（新战役必须调 —— 缓存里的物品属于上一个战役）</summary>
        public static void ClearRebuildCache()
        {
            try { _rebuildCache.Clear(); } catch { }
        }

        private static string RecipeKey(CraftedWeaponRecipe r)
        {
            var sb = new StringBuilder();
            sb.Append(r.TemplateId).Append('|');
            int n = r.PieceIds != null ? r.PieceIds.Count : 0;
            for (int i = 0; i < n; i++)
            {
                sb.Append(r.PieceIds[i]).Append(':')
                  .Append(r.Scales != null && i < r.Scales.Count ? r.Scales[i] : 100).Append(';');
            }
            sb.Append('|').Append(r.CultureId).Append('|').Append(r.ItemName);
            return sb.ToString();
        }

        /// <summary>
        /// 按配方**重造**一把玩家锻造武器（跨存档的唯一可行还原方式）。
        /// 装备属性由三部分共同保证：
        ///   ① 配件 id + 尺寸百分比 ⇒ 伤害 / 速度 / 长度 / 重量（与原件同一套公式）；
        ///   ② `ItemName` ⇒ 玩家取的名字原样还原；
        ///   ③ 调用方随后再套上 `ModifierId`（品质修饰符）与 `CosmeticItemId`（外观覆盖）。
        ///
        /// ⚠️ 物品**必须**用 `CreateObject&lt;ItemObject&gt;(id)` 创建（= new + 设 StringId + **注册进 ObjectManager**）：
        ///    `Crafting.GenerateItem` 内部只是 `new ItemObject()`，**不注册**；未注册的对象存档系统不认，
        ///    读档后这件武器就会消失。原生锻造物靠 `CraftingCampaignBehavior._craftedItemDictionary` 兜底，
        ///    我们这条路没有那本字典，所以必须自己注册。
        /// </summary>
        // ───────────────── 原生「可存档锻造物字典」的反射句柄（静态只探测一次） ─────────────────
        //
        // 背景（，维护者报"召唤出来的英灵锻造武器读档后消失"）：
        //   · `ItemObject : MBObjectBase`，**没有 `[SaveableRootClass]`/`[SaveableField]`** ⇒ 物品本体不进存档，
        //     存档里只按 **StringId** 记引用；读档时必须有人**按配方把它原地补齐**。
        //   · 原生的"那个人"是 `CraftingCampaignBehavior`：
        //       `_craftedItemDictionary`（`Dictionary<ItemObject, CraftedItemInitializationData>`）**随存档同步**
        //       （`dataStore.SyncData("_craftedItemDictionary", ref _craftedItemDictionary)`，v1.4 :283 / v1.3 :284），
        //       读档时 `INonReadyObjectHandler.OnBeforeNonReadyObjectsDeleted()`（:421）→ `InitializeCraftedItemData()`（:468）
        //       → `Crafting.InitializePreCraftedWeaponOnLoad`（Crafting.cs:1093）把它补齐并 `IsReady = true`。
        //   · 读档顺序（`Campaign.cs:1433-1446`）：`LoadBehaviorData()` → 上面那个抢救钩子 →
        //     `UnregisterNonReadyObjects()`（**把所有 `IsReady == false` 的对象注销**，MBObjectManager.cs:1437）
        //     → `InitializeCampaignObjectsOnAfterLoad()`。⇒ 不进那本字典 = 读档时被注销 = **武器消失**。
        //   · `CraftedItemInitializationData` 是 **internal** class（构造器 public，参数 `(WeaponDesign, TextObject, CultureObject)`）
        //     ⇒ 只能反射：用**非泛型 `System.Collections.IDictionary`** 接口塞条目，避免在编译期引用 internal 类型。
        private static bool _craftedDictProbed;
        private static FieldInfo _craftedDictField;
        private static ConstructorInfo _craftedInitCtor;

        /// <summary>
        /// 把重造的锻造物登记进原生**可存档**的 `CraftingCampaignBehavior._craftedItemDictionary`。
        /// 成功返回 true；失败返回 false（调用方回退到官方事件路线 + 打日志）。
        /// </summary>
        private static bool RegisterCraftedItemForSave(ItemObject item, WeaponDesign design, TextObject nameObj)
        {
            try
            {
                if (item == null || design == null) return false;
                Campaign camp = Campaign.Current;
                if (camp == null) return false;

                CraftingCampaignBehavior behavior = camp.GetCampaignBehavior<CraftingCampaignBehavior>();
                if (behavior == null)
                {
                    MeritDebug.Log("英灵", "[英灵] 锻造物登记：找不到 CraftingCampaignBehavior，改用事件路线");
                    return false;
                }

                if (!_craftedDictProbed)
                {
                    _craftedDictProbed = true;
                    try
                    {
                        _craftedDictField = typeof(CraftingCampaignBehavior).GetField(
                            "_craftedItemDictionary",
                            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        if (_craftedDictField != null)
                        {
                            Type[] args = _craftedDictField.FieldType.GetGenericArguments();
                            if (args.Length == 2)
                            {
                                _craftedInitCtor = args[1].GetConstructor(new Type[]
                                {
                                    typeof(WeaponDesign), typeof(TextObject), typeof(CultureObject)
                                });
                            }
                        }
                    }
                    catch (Exception pex)
                    {
                        MeritModSubModule.LogError("英灵锻造物：反射探测 _craftedItemDictionary 异常", pex);
                    }

                    if (_craftedDictField == null || _craftedInitCtor == null)
                    {
                        // 探测失败要**明确报一次**（不是静默失败）：字段名或内部类型变了就会走到这
                        MeritModSubModule.LogError("英灵锻造物：原生字段探测失败（将回退官方事件路线）",
                            new InvalidOperationException(
                                "_craftedItemDictionary / CraftedItemInitializationData 未找到，可能游戏版本变了"));
                    }
                }

                if (_craftedDictField == null || _craftedInitCtor == null) return false;

                var dict = _craftedDictField.GetValue(behavior) as System.Collections.IDictionary;
                if (dict == null) return false;
                if (dict.Contains(item)) return true;          // 幂等：同一条目不要重复加

                // 文化：优先物品自身带的文化（与原生 `OnNewItemCrafted` 同源，v1.4 :634）
                CultureObject culture = item.Culture as CultureObject;
                if (culture == null && item.Culture != null && MBObjectManager.Instance != null)
                {
                    try { culture = MBObjectManager.Instance.GetObject<CultureObject>(item.Culture.StringId); }
                    catch { }
                }

                object data = _craftedInitCtor.Invoke(new object[] { design, nameObj, culture });
                dict.Add(item, data);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵锻造物：登记进原生锻造物字典异常", ex);
                return false;
            }
        }

        private static ItemObject RebuildCraftedWeapon(CraftedWeaponRecipe r, out string note)
        {
            note = null;
            if (r == null) return null;

            try
            {
                string key = RecipeKey(r);
                ItemObject cached;
                if (_rebuildCache.TryGetValue(key, out cached) && cached != null)
                {
                    note = "（复用本次会话已重建的那把）";
                    return cached;
                }

                MBObjectManager om = MBObjectManager.Instance;
                if (om == null) return null;

                CraftingTemplate template = om.GetObject<CraftingTemplate>(r.TemplateId);
                if (template == null)
                {
                    MeritDebug.Log("英灵", string.Format(
                        "锻造配方还原失败：找不到锻造模板 {0}（提供它的 mod 可能已卸载）", r.TemplateId));
                    return null;
                }

                int n = r.PieceIds != null ? r.PieceIds.Count : 0;
                if (n <= 0) return null;

                var elements = new WeaponDesignElement[n];
                for (int i = 0; i < n; i++)
                {
                    string pid = r.PieceIds[i];
                    int scale = (r.Scales != null && i < r.Scales.Count) ? r.Scales[i] : 100;
                    if (string.IsNullOrEmpty(pid))
                    {
                        // 无效槽（例如没有护手/配重）—— 用原生占位符
                        elements[i] = WeaponDesignElement.GetInvalidPieceForType((CraftingPiece.PieceTypes)i);
                        continue;
                    }

                    CraftingPiece piece = om.GetObject<CraftingPiece>(pid);
                    if (piece == null)
                    {
                        MeritDebug.Log("英灵", string.Format(
                            "锻造配方还原失败：找不到配件 {0}（槽 {1}，提供它的 mod 可能已卸载）", pid, i));
                        return null;
                    }
                    elements[i] = WeaponDesignElement.CreateUsablePiece(piece, scale);
                }

                string itemName = !string.IsNullOrEmpty(r.ItemName)
                    ? r.ItemName
                    : (template.TemplateName != null ? template.TemplateName.ToString() : template.StringId);
                var nameObj = new TextObject(itemName, null);

                // ⚠️ 唯一 id：注册表按 StringId 建索引，撞名会覆盖别人的物品
                string newId = "merit_valhalla_crafted_" + Guid.NewGuid().ToString("N");
                ItemObject item = om.CreateObject<ItemObject>(newId);

                BasicCultureObject culture = null;
                if (!string.IsNullOrEmpty(r.CultureId))
                {
                    culture = om.GetObject<CultureObject>(r.CultureId);
                }
                if (culture == null && Campaign.Current != null && Hero.MainHero != null)
                {
                    culture = Hero.MainHero.Culture;   // 文化丢了也不至于造不出来
                }

                var design = new WeaponDesign(template, nameObj, elements, newId);

                // ⚠️⚠️ **必须在 `GenerateItem` 之前**标成"玩家锻造物"：
                //   `Crafting.GenerateItem` 结尾是 `if (itemObject.IsCraftedByPlayer) itemObject.IsReady = true;`
                //   （Crafting.cs:859-862）—— 不标的话我们造出来的武器 **`IsReady` 恒为 false**，
                //   而读档时 `MBObjectManager.UnregisterNonReadyObjects()`（MBObjectManager.cs:1437）
                //   会把**所有 `IsReady == false` 的对象注销**（并打印 `Null object reference found with ID: …`）。
                ItemObject.InitAsPlayerCraftedItem(ref item);
                Crafting.GenerateItem(design, nameObj, culture, template.ItemModifierGroup, ref item, newId);
                if (item == null)
                {
                    note = "（重造失败：GenerateItem 返回空）";
                    return null;
                }

                // 兜底：`IsReady` 是 `MBObjectBase.IsReady { get; set; }`，直接置真最保险
                item.IsReady = true;

                // ⚠️⚠️ **登记进原生「可存档」的锻造物字典** —— 这是"读档后这把武器还在"的唯一途径：
                //   存档里物品**只按 StringId 记引用**（`ItemObject` 没有 `[SaveableRootClass]`/`[SaveableField]`），
                //   读档时必须有人按配方把它**原地**补齐。原生那条路的入口链：
                //     `CraftingCampaignBehavior.OnBeforeNonReadyObjectsDeleted()`（:421）
                //     → `InitializeCraftedItemData()`（:468）→ `Crafting.InitializePreCraftedWeaponOnLoad`（Crafting.cs:1093），
                //   而它**只认 `_craftedItemDictionary` 里的条目**（该字段随存档同步：`:283`，v1.3 同）。
                bool registered = RegisterCraftedItemForSave(item, design, nameObj);
                if (!registered)
                {
                    // 回退：派发官方事件，让原生 `OnNewItemCrafted`（:630）替我们写字典。
                    // ⚠️ 有副作用：`StatisticsCampaignBehavior` 的"已锻造武器数"会 +1，且**可能推进"锻造 N 件"类任务**
                    //   ⇒ 只在反射路线失败时走，且必须留下可检索日志（绝不静默）。
                    try
                    {
                        CampaignEventDispatcher.Instance?.OnNewItemCrafted(item, null, false);
                        registered = true;
                        MeritDebug.Log("英灵",
                            "[英灵] 锻造物登记：反射路线失败，已回退官方事件（副作用：统计 +1 / 可能推进锻造类任务）");
                    }
                    catch (Exception eex)
                    {
                        MeritModSubModule.LogError(
                            "英灵锻造物：反射与事件两条登记路线都失败 —— 读档后这把武器会消失", eex);
                    }
                }

                MeritDebug.Log("英灵", string.Format(
                    "[英灵] 锻造物已就绪：id={0} IsReady={1} IsCraftedByPlayer={2} 已登记存档字典={3}",
                    item.StringId, item.IsReady, item.IsCraftedByPlayer, registered));

                _rebuildCache[key] = item;
                note = "（配件与尺寸均按快照还原）";
                return item;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵锻造武器重建异常", ex);
                return null;
            }
        }

        private static void RestoreEquipment(Equipment equipment, List<EquipSlotSnapshot> snap)
        {
            if (equipment == null) return;
            // ⚠️ 旧快照没有这一套（如 stealth 是后加的字段）⇒ **保持原样**，不拿模板值去清。
            if (snap == null) return;

            var om = Game.Current != null ? Game.Current.ObjectManager : null;
            if (om == null) return;

            int okCount = 0, missing = 0, rebuilt = 0;

            // ⚠️⚠️ **先把 11 个真实槽位全部清空**（ 修「侍从装备与保存时有出入」）：
            //    快照只记「有物品的槽」，旧做法只遍历快照 ⇒ **快照里没有的槽会保留英雄"出生"时
            //    由兵种模板给的装备** ⇒ 玩家看到的是"我明明没给他盾，召唤出来却带着盾"。
            //    正确语义：这一套装备**完全由快照决定**（要么是快照那件、要么明确空着）。
            foreach (EquipmentIndex idx in RealEquipmentSlots)
            {
                try { equipment[idx] = default(EquipmentElement); } catch { }
            }
            foreach (EquipSlotSnapshot s in snap)
            {
                if (s == null) continue;
                try
                {
                    // 槽位白名单：只允许我们采集过的那 11 个槽。防的是存档 JSON 被改坏、
                    // 或跨版本槽位语义变化导致 `equipment[(int)index]` 越界（数组越界在开发版
                    // 可能触发 Debug 断言，光靠 try-catch 未必干净）。
                    if (Array.IndexOf(RealEquipmentSlots, (EquipmentIndex)s.Slot) < 0)
                    {
                        missing++;
                        MeritDebug.Log("英灵", string.Format("装备槽位非法，已跳过：槽 {0}", s.Slot));
                        continue;
                    }

                    ItemObject item = om.GetObject<ItemObject>(s.ItemId);
                    if (item == null && s.Recipe != null)
                    {
                        // 【跨档重建】原物品在当前游戏里不存在 —— 典型就是**玩家锻造武器**
                        // （它的 StringId 是运行期生成的，只属于生成它的那个存档）。
                        // 有配方就按配方现场重造一把，属性由「配件 + 尺寸」决定，与原件一致。
                        string rebuildNote;
                        item = RebuildCraftedWeapon(s.Recipe, out rebuildNote);
                        if (item != null)
                        {
                            rebuilt++;
                            MeritDebug.Log("英灵", string.Format(
                                "锻造武器已按配方重建：槽 {0} 的 {1} → {2}（{3}）{4}",
                                s.Slot, s.ItemId, item.Name, item.StringId, rebuildNote));
                        }
                    }
                    if (item == null)
                    {
                        // ⚠️ **必须显式清空这一槽**！不清的话，留着的是英雄"按兵种出生"时由
                        //    `Hero.SetInitialValuesFromCharacter` 从**兵种模板**抄来的默认装备
                        //    ⇒ 玩家会看到「我的杖变成了一把剑」（ 实测就是这个现象）。
                        //    正确语义：要么是快照里那件，要么明确空着。
                        try { equipment[(EquipmentIndex)s.Slot] = default(EquipmentElement); } catch { }
                        missing++;
                        MeritDebug.Log("英灵", string.Format(
                            "装备缺失，该槽已清空：槽 {0} 的 {1}（当前环境找不到这个物品，且没有可用的重建配方）",
                            s.Slot, s.ItemId));
                        continue;
                    }

                    ItemModifier mod = string.IsNullOrEmpty(s.ModifierId)
                        ? null
                        : om.GetObject<ItemModifier>(s.ModifierId);
                    // ⚠️ 外观覆盖要一起还原（漏了头盔等会没模型）
                    ItemObject cosmetic = string.IsNullOrEmpty(s.CosmeticItemId)
                        ? null
                        : om.GetObject<ItemObject>(s.CosmeticItemId);
                    equipment[(EquipmentIndex)s.Slot] = new EquipmentElement(item, mod, cosmetic);
                    okCount++;
                }
                catch (Exception ex)
                {
                    missing++;
                    MeritDebug.Log("英灵", string.Format("还原装备槽 {0} 异常（已跳过该槽）: {1}", s.Slot, ex.Message));
                }
            }

            LastEquipmentMissing += missing;
            LastEquipmentRebuilt += rebuilt;

            if (rebuilt > 0)
            {
                MeritDebug.Log("英灵", string.Format(
                    "本次还原装备：成功 {0} 件、按配方重建 {1} 件、缺失并已清空 {2} 件",
                    okCount, rebuilt, missing));
            }
            if (missing > 0)
            {
                MeritModSubModule.LogError("英灵装备缺失", new Exception(string.Format(
                    "本次还原装备：成功 {0} 件、按配方重建 {1} 件、缺失并已清空 {2} 件"
                    + "（缺失多因：该装备是别的存档里的玩家锻造物、或提供它的 mod 已卸载）",
                    okCount, rebuilt, missing)));
            }
        }

        private static int CountEquipment(Equipment equipment)
        {
            int n = 0;
            if (equipment == null) return 0;
            foreach (EquipmentIndex idx in RealEquipmentSlots)
            {
                try { if (equipment[idx].Item != null) n++; } catch { }
            }
            return n;
        }

        /// <summary>统计一组装备槽里带锻造配方的件数（自检用）</summary>
        private static int CountRecipes(List<EquipSlotSnapshot> list)
        {
            int n = 0;
            if (list == null) return 0;
            foreach (EquipSlotSnapshot s in list)
            {
                if (s != null && s.Recipe != null) n++;
            }
            return n;
        }

        /// <summary>一组装备槽的配方指纹（自检用：JSON 往返后应完全一致）</summary>
        private static string RecipeSignature(List<EquipSlotSnapshot> list)
        {
            if (list == null) return "";
            var sb = new StringBuilder();
            foreach (EquipSlotSnapshot s in list)
            {
                if (s == null) continue;
                sb.Append(s.Slot).Append('=');
                sb.Append(s.Recipe == null ? "-" : RecipeKey(s.Recipe));
                sb.Append('|');
            }
            return sb.ToString();
        }

        private static ulong[] ParseStaticKeys(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] parts = text.Split(',');
            if (parts.Length != 8) return null;

            ulong[] keys = new ulong[8];
            for (int i = 0; i < 8; i++)
            {
                if (!ulong.TryParse(parts[i].Trim(), out keys[i])) return null;
            }
            return keys;
        }

        private static CharacterAttribute FindAttribute(string id)
        {
            // ⭐ 同 `FindSkill`：先走对象管理器那批（`Attributes.All`，界面/原生读的就是它），静态那批只当兜底
            CharacterAttribute canonical = HeroSkillMirror.FindCanonicalAttribute(id);
            if (canonical != null) return canonical;
            foreach (CharacterAttribute a in AttributeList)
            {
                if (a != null && string.Equals(a.StringId, id, StringComparison.OrdinalIgnoreCase)) return a;
            }
            return null;
        }

        private static SkillObject FindSkill(string id)
        {
            // ⭐ 先走**对象管理器**（= `Skills.All` 那批，界面/原生读的就是它）——
            //     第二轮修：老代码只认 `DefaultSkills` 静态那批，写进去的值原生与界面都看不见。
            SkillObject canonical = HeroSkillMirror.FindCanonicalSkill(id);
            if (canonical != null) return canonical;
            foreach (SkillObject s in SkillList)
            {
                if (s != null && string.Equals(s.StringId, id, StringComparison.OrdinalIgnoreCase)) return s;
            }
            return null;
        }

        /// <summary>
        /// 按 id 找**任意**特质（走 `TraitObject.All`，含政治倾向 Egalitarian/Oligarchic/Authoritarian、
        /// Persona（curt/ironic/earnest/softspoken）以及其它 mod 注册的特质）。
        /// ⚠️ 不要用只认 5 个人格特质的 `FindTrait` —— 那会把采集到的其余特质静默丢掉。
        /// </summary>
        private static TraitObject FindAnyTrait(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                TraitObject t = Game.Current != null && Game.Current.ObjectManager != null
                    ? Game.Current.ObjectManager.GetObject<TraitObject>(id) : null;
                if (t != null) return t;
            }
            catch { }
            try
            {
                var all = TraitObject.All;
                if (all != null)
                {
                    foreach (TraitObject t in all)
                    {
                        if (t != null && string.Equals(t.StringId, id, StringComparison.OrdinalIgnoreCase)) return t;
                    }
                }
            }
            catch { }
            return null;
        }

        private static TraitObject FindTrait(string id)
        {
            foreach (TraitObject t in TraitList)
            {
                if (t != null && string.Equals(t.StringId, id, StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        private static void DiffI(StringBuilder sb, ref int diffs, string label, int a, int b)
        {
            if (a != b) { sb.AppendFormat("{0} {1}→{2}; ", label, a, b); diffs++; }
        }

        private static void DiffF(StringBuilder sb, ref int diffs, string label, float a, float b)
        {
            if (Math.Abs(a - b) > 0.01f) { sb.AppendFormat("{0} {1:F2}→{2:F2}; ", label, a, b); diffs++; }
        }

        // ───────────────────────── 阶段 1 自检（MCM 按钮调用） ─────────────────────────

        /// <summary>
        /// 自检：取一名已晋升的侍从 → 捕获快照 → JSON 往返 → 逐字段比对。
        /// **不建新英雄、不改动原英雄**，可反复点。
        /// </summary>
        public static string RunSelfTest()
        {
            try
            {
                if (Campaign.Current == null) return "英灵自检：请先进入存档（主菜单无战役数据）";

                VeteranRecord rec = MeritDataManager.Veterans.FirstOrDefault(
                    v => v != null && v.IsPromoted && !string.IsNullOrEmpty(v.BoundHeroStringId));
                if (rec == null) return "英灵自检：没有已晋升的侍从可供测试";

                Hero hero = Hero.Find(rec.BoundHeroStringId);
                if (hero == null) return "英灵自检：侍从英雄未加载（可能不在队伍中）";

                ValhallaHero snap = Capture(hero, rec, (int)SquireManager.PromoteIdentity.Squire);
                if (snap == null) return "英灵自检：捕获失败（详见运行日志）";

                string json = Newtonsoft.Json.JsonConvert.SerializeObject(snap);
                ValhallaHero back = Newtonsoft.Json.JsonConvert.DeserializeObject<ValhallaHero>(json);
                if (back == null) return "英灵自检：反序列化失败";

                string cmp = CompareSnapshots(snap, back);
                int recipeCount = CountRecipes(snap.BattleEquipment) + CountRecipes(snap.CivilianEquipment);
                string summary = string.Format(
                    "英灵自检：{0}｜等级{1} 属性{2} 技能{3} 特质{4} 装备{5}+{6}｜锻造配方 {7} 件｜成长层 专精{8}/特长{9}｜JSON {10} 字节｜往返比对：{11}",
                    snap.DisplayName, snap.Level, snap.Attributes.Count, snap.Skills.Count,
                    snap.Traits.Count, snap.BattleEquipment.Count, snap.CivilianEquipment.Count,
                    recipeCount,
                    snap.Growth != null ? snap.Growth.SkillFocuses.Count : 0,
                    snap.Growth != null ? snap.Growth.PerkIds.Count : 0,
                    json.Length, cmp);
                MeritDebug.Log("英灵", summary);
                return summary;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英灵自检异常", ex);
                return "英灵自检异常：" + ex.Message;
            }
        }

        /// <summary>比对两个快照的字段（用于 JSON 往返验证）</summary>
        public static string CompareSnapshots(ValhallaHero a, ValhallaHero b)
        {
            if (a == null || b == null) return "快照为空";

            StringBuilder sb = new StringBuilder();
            int diffs = 0;

            if (a.Title != b.Title) { sb.Append("Title; "); diffs++; }
            if (a.RoleName != b.RoleName) { sb.Append("RoleName; "); diffs++; }
            if (a.TroopId != b.TroopId) { sb.Append("TroopId; "); diffs++; }
            if (a.CultureId != b.CultureId) { sb.Append("CultureId; "); diffs++; }
            // 「士兵模板影响」专项字段（跨档召唤是否会被模板顶掉，全看这几个）
            if (a.PersonaId != b.PersonaId) { sb.Append("性格; "); diffs++; }
            if (a.IsFemale != b.IsFemale) { sb.Append("性别; "); diffs++; }
            if (a.HitPoints != b.HitPoints) { sb.Append("血量; "); diffs++; }
            if (Math.Abs(a.Age - b.Age) > 0.01f) { sb.Append("Age; "); diffs++; }
            if (Math.Abs(a.Weight - b.Weight) > 0.001f) { sb.Append("Weight; "); diffs++; }
            if (Math.Abs(a.Build - b.Build) > 0.001f) { sb.Append("Build; "); diffs++; }
            if (a.StaticBodyKeys != b.StaticBodyKeys) { sb.Append("StaticBodyKeys; "); diffs++; }
            if (a.Level != b.Level) { sb.Append("Level; "); diffs++; }
            if ((a.EncyclopediaText ?? "") != (b.EncyclopediaText ?? "")) { sb.Append("百科文本; "); diffs++; }

            diffs += DiffDict(sb, "属性", a.Attributes, b.Attributes);
            diffs += DiffDict(sb, "技能", a.Skills, b.Skills);
            diffs += DiffDict(sb, "特质", a.Traits, b.Traits);

            if (a.BattleEquipment.Count != b.BattleEquipment.Count) { sb.Append("战斗装备件数; "); diffs++; }
            if (a.CivilianEquipment.Count != b.CivilianEquipment.Count) { sb.Append("民用装备件数; "); diffs++; }
            // 锻造配方（跨存档重建那把武器全靠它，往返必须一致）
            if (RecipeSignature(a.BattleEquipment) != RecipeSignature(b.BattleEquipment))
            { sb.Append("战斗装备锻造配方; "); diffs++; }
            if (RecipeSignature(a.CivilianEquipment) != RecipeSignature(b.CivilianEquipment))
            { sb.Append("便装锻造配方; "); diffs++; }

            // 成长层 / 模板层（跨档准确性全看这两层能否正确往返）
            bool ga = a.Growth == null, gb = b.Growth == null;
            if (ga != gb) { sb.Append("成长层有无; "); diffs++; }
            else if (!ga)
            {
                if (a.Growth.SkillXps.Count != b.Growth.SkillXps.Count) { sb.Append("技能经验项数; "); diffs++; }
                if (a.Growth.SkillFocuses.Count != b.Growth.SkillFocuses.Count) { sb.Append("技能专精项数; "); diffs++; }
                if (a.Growth.PerkIds.Count != b.Growth.PerkIds.Count) { sb.Append("已解锁特长数; "); diffs++; }
                if (a.Growth.UnspentFocusPoints != b.Growth.UnspentFocusPoints) { sb.Append("未分配专精点; "); diffs++; }
                if (a.Growth.UnspentAttributePoints != b.Growth.UnspentAttributePoints) { sb.Append("未分配属性点; "); diffs++; }
                if (a.Growth.TotalXp != b.Growth.TotalXp) { sb.Append("总经验; "); diffs++; }
            }

            bool ta = a.Template == null, tb = b.Template == null;
            if (ta != tb) { sb.Append("模板层有无; "); diffs++; }
            else if (!ta)
            {
                if (a.Template.DefaultFormationClass != b.Template.DefaultFormationClass) { sb.Append("阵型编组; "); diffs++; }
                if (a.Template.Race != b.Template.Race) { sb.Append("种族; "); diffs++; }
                if (a.Template.PreferredUpgradeFormation != b.Template.PreferredUpgradeFormation) { sb.Append("偏好阵型; "); diffs++; }
                if (a.Template.Gold != b.Template.Gold) { sb.Append("个人金币; "); diffs++; }
            }

            if (diffs == 0) return "全部一致 ✅";
            return string.Format("{0} 处不一致：{1}", diffs, sb.ToString().TrimEnd(' ', ';'));
        }

        private static int DiffDict(StringBuilder sb, string label,
            Dictionary<string, int> a, Dictionary<string, int> b)
        {
            if (a == null || b == null) return a == b ? 0 : 1;

            int n = 0;
            foreach (KeyValuePair<string, int> kv in a)
            {
                int v;
                if (!b.TryGetValue(kv.Key, out v) || v != kv.Value)
                {
                    sb.Append(label).Append('.').Append(kv.Key).Append("; ");
                    n++;
                }
            }
            if (a.Count != b.Count) n++;
            return n;
        }
    }
}
