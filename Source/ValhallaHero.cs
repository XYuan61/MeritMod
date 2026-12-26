using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>
    /// 【玩家锻造武器配方】—— 锻造物跨存档还原的**唯一可行方式**。
    ///
    /// 【为什么必须存配方】玩家锻造武器的 StringId 是运行期生成的（形如 `crafted_item_874`），
    /// 物品本身是**那个存档里的对象**，不在任何 mod 的 XML 里 ⇒ 换一个档，`ObjectManager` 里
    /// 根本没有这个物品，`GetObject&lt;ItemObject&gt;` 必然返回 null。
    /// 实测：锻造的杖入殿后换档召唤，那一槽恢复不出来、留着的是**兵种模板给的剑**。
    /// ⇒ 存下配方，换档时用 `Crafting.GenerateItem` **现场重造一把**：伤害/速度/长度/重量等
    /// 属性都由「配件 + 尺寸」决定，因此与原件完全一致。
    ///
    /// 这套做法**照抄原生**：`CraftingCampaignBehavior._craftedItemDictionary` 里存的就是
    /// `CraftedItemInitializationData(WeaponDesign, ItemName, Culture)`，读档时按配方重建。
    /// </summary>
    public class CraftedWeaponRecipe
    {
        /// <summary>`CraftingTemplate.StringId`（决定武器类型与可装配件）</summary>
        public string TemplateId { get; set; }

        /// <summary>
        /// 各槽配件 id，索引与 `WeaponDesign.UsedPieces` 一致
        /// （= `CraftingPiece.PieceTypes`：0 Blade / 1 Guard / 2 Handle / 3 Pommel）；无效槽为 null。
        /// </summary>
        public List<string> PieceIds { get; set; }

        /// <summary>各槽尺寸百分比（**绝对值**，100 = 默认大小），索引同 PieceIds</summary>
        public List<int> Scales { get; set; }

        /// <summary>物品名（玩家自己取的，还原时直接用它，不走本地化）</summary>
        public string ItemName { get; set; }

        /// <summary>生成时的文化 id（影响材质/外观）</summary>
        public string CultureId { get; set; }
    }

    /// <summary>
    /// 【成长层快照】技能经验 / 技能专精点 / 未分配点 / 总经验 / 已解锁特长。
    ///
    /// 【为什么必须单独存】（ 排查发现的**最大缺口**）
    ///   这些东西都在 `HeroDeveloper` 与 `Hero._heroPerks` 里，**不在 `Hero` 的可见属性上**，
    ///   我们之前完全没采 ⇒ 跨档召唤出来的英灵会是：
    ///   「**技能熟练度对、但专精格子空着、技能经验归零、未分配点归零、已解锁特长全没了**」。
    ///   原件活着时会被"原件当模板"掩盖一部分，**跨档时必然露出来**（跨档原件一定找不到）。
    ///
    /// 【可写接口（反编译核实）】
    ///   · 技能经验：`HeroDeveloper.GetSkillXp` 读 / `AddSkillXp(skill, xp, isAffectedByFocusFactor:false, ...)` 写
    ///   · 技能专精：`HeroDeveloper._newFocuses`（`PropertyOwner&lt;SkillObject&gt;`，**私有字段**，反射取；
    ///     但 `GetPropertyValue` / `SetPropertyValue` 本身是公开的）
    ///   · 未分配点：`UnspentFocusPoints` / `UnspentAttributePoints`（**public set**）
    ///   · 总经验：`TotalXp`（**private set** ⇒ 反射写 `_totalXp`）
    ///   · 特长：`Hero.GetPerkValue` 读 / `HeroDeveloper.AddPerk` 写（内部 `Hero.SetPerkValueInternal`）
    /// </summary>
    public class GrowthSnapshot
    {
        /// <summary>是否已采集。⚠️ 旧快照为 false/null ⇒ 整层跳过，**绝不拿 0 去覆盖**</summary>
        public bool Captured { get; set; }

        /// <summary>每个技能的**经验值**（key = `SkillObject.StringId`）</summary>
        public Dictionary<string, float> SkillXps { get; set; }

        /// <summary>每个技能的**专精点**（0-5，key = `SkillObject.StringId`）</summary>
        public Dictionary<string, int> SkillFocuses { get; set; }

        /// <summary>未使用的专精点</summary>
        public int UnspentFocusPoints { get; set; }

        /// <summary>未使用的属性点</summary>
        public int UnspentAttributePoints { get; set; }

        /// <summary>总经验（`HeroDeveloper.TotalXp`）</summary>
        public int TotalXp { get; set; }

        /// <summary>已解锁的特长（`PerkObject.StringId` 列表）</summary>
        public List<string> PerkIds { get; set; }

        public GrowthSnapshot()
        {
            SkillXps = new Dictionary<string, float>();
            SkillFocuses = new Dictionary<string, int>();
            PerkIds = new List<string>();
        }
    }

    /// <summary>
    /// 【模板层快照】`CharacterObject` 上那些「建英雄时会从兵种模板抄进来」的字段。
    ///
    /// ⚠️ **`Hero` 并不继承 `CharacterObject`**（`Hero : MBObjectBase`），所以这些字段挂在
    ///    `hero.CharacterObject` 上；跨档时要写进**那个副本**（`independentChar`）。
    /// 只收「玩家能感知、且快照别处没覆盖」的项 —— 文化 / 性别 / 等级 / 年龄 / 体型 / 三套装备 / 名字
    /// 都已在别处精确存了，这里不重复。
    /// </summary>
    public class TemplateSnapshot
    {
        /// <summary>是否已采集。旧快照为 false ⇒ 整层跳过</summary>
        public bool Captured { get; set; }

        /// <summary>默认阵型编组（步兵 / 弓手 / 骑兵…）—— 决定这个英灵在战场上被编进哪一类</summary>
        public int DefaultFormationClass { get; set; }

        /// <summary>阵型内位置偏好</summary>
        public int FormationPositionPreference { get; set; }

        /// <summary>种族（人形 / 兽人…，影响外观与音效）</summary>
        public int Race { get; set; }

        /// <summary>抗击退抗性</summary>
        public float KnockbackResistance { get; set; }

        /// <summary>抗击倒抗性</summary>
        public float KnockdownResistance { get; set; }

        /// <summary>抗落马抗性</summary>
        public float DismountResistance { get; set; }

        /// <summary>偏好升级阵型（`Hero.PreferredUpgradeFormation`，同样是"建英雄时被默认值顶掉"的一项）</summary>
        public int PreferredUpgradeFormation { get; set; }

        /// <summary>个人金币（`Hero.Gold`；原件身上带的钱，跨档时一并带走）</summary>
        public int Gold { get; set; }
    }

    /// <summary>装备槽快照（逐槽存物品 id + 修饰符 id，还原时可精确复原）</summary>
    public class EquipSlotSnapshot
    {
        /// <summary>EquipmentIndex 的整数值</summary>
        public int Slot { get; set; }
        public string ItemId { get; set; }
        public string ModifierId { get; set; }
        /// <summary>外观覆盖物品（`EquipmentElement.CosmeticItem`）。
        /// ⚠️ 漏掉它会导致头盔等装备**丢外观**（ 踩过：召唤出的英灵光着头）。</summary>
        public string CosmeticItemId { get; set; }

        /// <summary>
        /// 【玩家锻造物】配方（非锻造物为 null）。旧快照没有这个字段 ⇒ 为 null ⇒ 自动退回旧行为。
        /// 有了它，换档时才能把那把锻造武器**重造出来**（见 `CraftedWeaponRecipe` 的说明）。
        /// </summary>
        public CraftedWeaponRecipe Recipe { get; set; }
    }

    /// <summary>
    /// 英灵快照：一个英雄的**完整可重建状态**。
    /// 由 `ValhallaSnapshotService` 从 Hero 读取（Capture），再还原回新 Hero（Restore）。
    /// ⚠️ 与 `SquireInfo`（运行时状态：带队/巡逻/俘虏）是两回事，本类只保存"这个人是谁"。
    /// </summary>
    public class ValhallaHero
    {
        // ───────── 标识 ─────────

        public string SnapshotId { get; set; }
        /// <summary>安放日期（游戏天）</summary>
        public int SavedDay { get; set; }
        /// <summary>原英雄的 StringId（历史溯源用，不参与还原）</summary>
        public string SourceHeroStringId { get; set; }

        /// <summary>
        /// 【一次一召唤】当前召唤在外的那位英雄的 StringId（空 = 可召唤）。
        /// 英灵同时只能有一位在外；玩家「收回」或那位英灵阵亡/被遣散后清空，才能再次召唤。
        /// </summary>
        public string SummonedHeroStringId { get; set; }

        /// <summary>【一次一召唤】本次召唤发生的游戏天数（展示/排查用）</summary>
        public int SummonedDay { get; set; }
        /// <summary>原兵种 id（建 Hero 骨架时要用）</summary>
        public string TroopId { get; set; }

        /// <summary>
        /// 原英雄的文化 id。
        /// ⚠️ 存在的意义（ 健壮化）：Hero 的**文化只从兵种模板带出来**
        /// （`Hero.SetInitialValuesFromCharacter` 里 `Culture = characterObject.Culture`），
        /// 而文化决定名字库 / 外貌 / 兵种树归属 / 默认装备池。
        /// 一旦 `TroopId` 失效（DLC 卸载、别的 mod 删掉该兵种），没有它就只能连文化一起丢掉；
        /// 有它就能退到**同文化的基础兵种**当骨架。旧档此字段为 null ⇒ 自动走老路径。
        /// </summary>
        public string CultureId { get; set; }
        /// <summary>身份：Squire / Knight / Companion（SquireManager.PromoteIdentity 的整数值）</summary>
        public int IdentityRaw { get; set; }

        // ───────── ⚠️「士兵模板影响」专项 ─────────
        // 【背景】英雄是 `HeroCreator` 按**兵种模板**建出来的，`Hero.SetInitialValuesFromCharacter`（Hero.cs:2238）
        //   与 `CharacterObject.CreateFrom` 会把一批字段**直接抄模板**。凡是快照没存的，召唤出来就是模板值
        //   ⇒ 玩家看到的"和保存时不一样"（性格 / 性别 / 血量 / 多出来的装备）全出自这里。
        //   维护者  实测：跨档召唤后**性格变了**（原生对话日志里全是 `persona:PersonaSoftspoken`）。

        /// <summary>
        /// 性格（`CharacterObject._persona`，值形如 `softspoken` / `curt` / `ironic` / `earnest`）。
        /// ⚠️ 原生对话系统每次开对话都会打 `persona:XXX`（`Conversation Start` 那几行），对照日志即可验证。
        ///   旧档为 null ⇒ 跳过（退回旧行为）。
        /// </summary>
        public string PersonaId { get; set; }

        /// <summary>性别（同样源自 `characterObject.IsFemale`）。用可空以区分「旧数据没存」与「真的是 false」</summary>
        public bool? IsFemale { get; set; }

        /// <summary>当前血量（模板给的是 `characterObject.MaxHitPoints()`，未必等于本人当时的血量）</summary>
        public int? HitPoints { get; set; }

        /// <summary>
        /// 【成长层】技能经验 / 专精点 / 未分配点 / 总经验 / 已解锁特长。
        /// ⚠️ 旧快照为 null（或 `Captured=false`）⇒ 整层跳过，**绝不拿 0 去覆盖**。
        /// </summary>
        public GrowthSnapshot Growth { get; set; }

        /// <summary>
        /// 【模板层】`CharacterObject` 上的阵型编组 / 位置偏好 / 种族 / 三项抗性。
        /// ⚠️ 旧快照为 null（或 `Captured=false`）⇒ 整层跳过。
        /// </summary>
        public TemplateSnapshot Template { get; set; }

        // ───────── 名字 ─────────
        // 侍从的名字 = 称号 + 角色名（角色名即维护者说的"后缀名"位置的显示名）

        /// <summary>称号（= SquireInfo.CustomPrefix）</summary>
        public string Title { get; set; }
        /// <summary>角色名（= 晋升时的 suffix；档案里就是 VeteranRecord.GivenName）</summary>
        public string RoleName { get; set; }
        /// <summary>士兵档案里的原名（留档/溯源，还原时作为 RoleName 的兜底）</summary>
        public string SourceGivenName { get; set; }

        // ───────── 外观（4 个值即可完整重建） ─────────

        public float Age { get; set; }
        public float Weight { get; set; }
        public float Build { get; set; }
        /// <summary>StaticBodyProperties 的 8 个 ulong KeyPart，逗号分隔</summary>
        public string StaticBodyKeys { get; set; }

        // ───────── 成长 ─────────

        /// <summary>等级（Hero.Level 是 public 字段）</summary>
        public int Level { get; set; }
        /// <summary>6 个属性：Vigor/Control/Endurance/Cunning/Social/Intelligence（key = StringId）</summary>
        public Dictionary<string, int> Attributes { get; set; }
        /// <summary>18 个技能（key = DefaultSkills 的 StringId）</summary>
        public Dictionary<string, int> Skills { get; set; }
        /// <summary>5 个人格特质：Mercy/Valor/Honor/Generosity/Calculating（key = StringId）</summary>
        public Dictionary<string, int> Traits { get; set; }

        // ───────── 装备（两套） ─────────

        public List<EquipSlotSnapshot> BattleEquipment { get; set; }
        public List<EquipSlotSnapshot> CivilianEquipment { get; set; }
        /// <summary>第三套装备（潜行）。⚠️ 旧档为 null ⇒ 恢复时**不动**（保持原样，不拿模板值去清）</summary>
        public List<EquipSlotSnapshot> StealthEquipment { get; set; }

        // ───────── 背景 ─────────

        /// <summary>百科文本（内含自动生成的背景故事 + 军事履历）</summary>
        public string EncyclopediaText { get; set; }

        // ───────── 功勋留档（不参与 Hero 还原，仅作英灵名录展示） ─────────

        public int ServiceDays { get; set; }
        public int TotalKills { get; set; }
        public int TotalLordKills { get; set; }

        public ValhallaHero()
        {
            Attributes = new Dictionary<string, int>();
            Skills = new Dictionary<string, int>();
            Traits = new Dictionary<string, int>();
            BattleEquipment = new List<EquipSlotSnapshot>();
            CivilianEquipment = new List<EquipSlotSnapshot>();
            StealthEquipment = new List<EquipSlotSnapshot>();
        }

        /// <summary>英灵名录上显示的名字（称号 + 角色名）</summary>
        public string DisplayName
        {
            get
            {
                string title = Title;
                string role = RoleName;

                // 防御：角色名里若已经含了称号（历史污染数据会这样），先剥掉，
                // 免得拼成「方骑队长 阿托巴德 方骑队长 阿托巴德」这种双份。
                if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(role)
                    && role.StartsWith(title, StringComparison.Ordinal))
                {
                    role = role.Substring(title.Length).Trim();
                }

                bool hasTitle = !string.IsNullOrEmpty(title);
                bool hasRole = !string.IsNullOrEmpty(role);
                if (hasTitle && hasRole) return title + " " + role;
                if (hasTitle) return title;
                if (hasRole) return role;
                return !string.IsNullOrEmpty(SourceGivenName) ? SourceGivenName : "无名英灵";
            }
        }
    }
}
