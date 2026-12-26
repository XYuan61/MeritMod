using System;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【英雄外观 + 装备体检】—— 量具，用来定位"角色模型部件透明 / 缺部件"（维护者  报）。
    ///
    /// ⚠️ 为什么要它：维护者实测「衣服部分变成透明的，模型脑袋还在，其他部位有的在有的不在」，
    ///   而且**每个场景都是**、**新建英雄与原生转来的都可能**、**玩家自己从没出过错**。
    ///   我按三条线排查（位置↔民用/军用、词缀装备实例、我方写装备的两处代码）**都不成立**，
    ///   而"哪些槽位空着 / 体型参数是什么"这类现场数据**只有发生现场才有** ⇒ 只能先补量具。
    ///
    /// 【两条可能的成因，都体现在本体检的输出里】
    ///   · **装备侧**：`Hero.BodyProperties` 与装备无关，但**渲染时按槽位取装备**；
    ///     某一槽 `Item == null` ⇒ 那个部位就不渲染（= 透明）；
    ///   · **体型侧**：`Hero.cs:178` 的
    ///     `public BodyProperties BodyProperties => new BodyProperties(new DynamicBodyProperties(Age, Weight, Build), StaticBodyProperties);`
    ///     ⇒ **`Age` / `Weight` / `Build` 或 `StaticBodyProperties` 异常，身体网格就会出问题**（脑袋通常还在，与维护者描述的形态一致）。
    ///
    /// ⚠️ 本类**只读不写**（纯量具）。打日志一律走 `MeritDebug.Log`（受调试门控），
    ///   因为它属于"排查用"而不是"功能结果"。
    /// </summary>
    internal static class MeritHeroProbe
    {
        private const string LogTag = "体检";

        /// <summary>
        /// 槽位名 —— **必须与 `EquipmentIndex` 的真实值严格对齐**：
        /// `eq[i]` 里的 `i` 就是 `(int)EquipmentIndex`（反编译 `Equipment.cs:56`：`this[int index] → _itemSlots[index]`；
        /// `:69`：`this[EquipmentIndex index] → _itemSlots[(int)index]`）。
        ///
        /// ⚠️⚠️ ** 订正（本数组原来整体错位一格，害我误判了两轮）**：
        ///   `EquipmentIndex` 真实顺序 = `0~3 武器0-3` / **`4 ExtraWeaponSlot`（备用 = 旗帜位）** / `5 Head` / `6 Body` /
        ///   `7 Leg` / `8 Gloves` / `9 Cape` / `10 Horse` / `11 HorseHarness`；
        ///   而旧数组写成 `武器0-3, 头, 身, 腿, 手, 披风, 马, 马具, 备用` ⇒ **从 index 4 起全体错位一格**：
        ///   日志里的「头」其实是**备用槽**、「身」其实是**头**、「腿」其实是**身**……以此类推。
        ///   实证（`rgl_log_10480.txt` 第五十一轮那次测试）：受封族长在「建家族后」多出来的那一件被显示成「头」，
        ///   而它真身是 `Hero.BannerItem` = `BattleEquipment[EquipmentIndex.ExtraWeaponSlot]`（`Hero.cs:779-789`）
        ///   —— 也就是"多了一件头"其实是"原生给族长补了一面旗"。
        /// ⚠️ 由这一处错位引发的错误归因已订正 ⇒ `内部经验记录` （第十一批·订正）。
        /// </summary>
        private static readonly string[] SlotNames =
        {
            //    0        1        2        3        4         5      6      7      8      9        10     11
            //                                             (备用)   (头)   (身)   (腿)   (手)   (披风)   (马)   (马具)
            "武器0", "武器1", "武器2", "武器3", "备用", "头", "身", "腿", "手", "披风", "马", "马具"
        };

        /// <summary>打一行体检（`tag` 用来标明是从哪个流程调用的：身份转换 / 安置 / 分封…）</summary>
        public static void Log(string tag, Hero h)
        {
            try
            {
                if (h == null) return;
                MeritDebug.Log(LogTag, string.Format("[体检:{0}] {1}", tag, Describe(h)));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "体检输出异常: " + ex.Message);
            }
        }

        /// <summary>把关键信息压成一行（装备逐槽 + 体型参数 + CharacterObject 模板对照）</summary>
        public static string Describe(Hero h)
        {
            if (h == null) return "（空英雄）";
            var sb = new StringBuilder();

            try { sb.Append(h.Name != null ? h.Name.ToString() : h.StringId); } catch { sb.Append(h.StringId); }
            try { sb.Append("｜id=").Append(h.StringId); } catch { }
            try { sb.Append("｜家族=").Append(h.Clan != null ? h.Clan.StringId : "null"); } catch { }

            // ── 体型（`Hero.BodyProperties` 实时合成用的三项）──
            try
            {
                sb.Append(string.Format("｜Age={0:0.##} Weight={1:0.###} Build={2:0.###}",
                    h.Age, h.Weight, h.Build));
            }
            catch (Exception ex) { sb.Append("｜体型读取异常:").Append(ex.Message); }

            // ── StaticBodyProperties 的 8 个 KeyPart ──
            try
            {
                var sbp = h.StaticBodyProperties;
                int nz = 0;
                string zeros = "";
                if (sbp.KeyPart1 == 0) zeros += "1,"; else nz++;
                if (sbp.KeyPart2 == 0) zeros += "2,"; else nz++;
                if (sbp.KeyPart3 == 0) zeros += "3,"; else nz++;
                if (sbp.KeyPart4 == 0) zeros += "4,"; else nz++;
                if (sbp.KeyPart5 == 0) zeros += "5,"; else nz++;
                if (sbp.KeyPart6 == 0) zeros += "6,"; else nz++;
                if (sbp.KeyPart7 == 0) zeros += "7,"; else nz++;
                if (sbp.KeyPart8 == 0) zeros += "8,"; else nz++;
                // ⭐⭐ （第五十八轮）：维护者指出「**只有我们额外家族的角色有这个 bug**，怀疑是我们的建立流程
                //   不被原生认可」⇒ 这一条正好有一个一直没做对照的字段：**静态体型**。
                //   ⚠️ 原生建英雄时静态体型是**生成**出来的（`HeroCreator.cs:306`：
                //     `hero.StaticBodyProperties = Campaign.Current.Models.HeroCreationModel.GetStaticBodyProperties(hero, …)`）；
                //   而我们的角色一直是 **6/8**（两个键为 0）⇒ 所以这里要**打出"哪几个键是 0"**，
                //   并提供**原生基线对照**（每日巡检里会对玩家 `Hero.MainHero` 打一行）⇒ 一眼就能判"是不是我们缺"。
                sb.Append(string.Format("｜静态体型非零键={0}/8｜零键={1}",
                    nz, zeros.Length > 0 ? "[" + zeros.TrimEnd(',') + "]" : "无"));
                try
                {
                    // 指纹：前两键的十六进制，便于"同一个脸"对照（改了静态体型一定会变）
                    sb.Append(string.Format("｜k1={0:X} k2={1:X}", sbp.KeyPart1, sbp.KeyPart2));
                }
                catch { }
            }
            catch (Exception ex) { sb.Append("｜静态体型读取异常:").Append(ex.Message); }

            // ── 装备：Hero 的两套 + CharacterObject 模板的两套 ──
            try { sb.Append("｜军用[").Append(DescribeEquipment(h.BattleEquipment)).Append("]"); }
            catch (Exception ex) { sb.Append("｜军用异常:").Append(ex.Message); }

            try { sb.Append("｜民用[").Append(DescribeEquipment(h.CivilianEquipment)).Append("]"); }
            catch (Exception ex) { sb.Append("｜民用异常:").Append(ex.Message); }

            try
            {
                CharacterObject co = h.CharacterObject;
                if (co == null) sb.Append("｜CharacterObject=null");
                else
                {
                    sb.Append("｜模板军用[").Append(DescribeEquipment(co.FirstBattleEquipment)).Append("]");
                    sb.Append("｜模板民用[").Append(DescribeEquipment(co.FirstCivilianEquipment)).Append("]");

                    // ⭐⭐ （量具乙）：**头像 / 面板 / 百科读的那一份** ——
                    //   `CharacterViewModel.FillFrom`（`CharacterViewModel.cs:474-490`）用的是 `character.Equipment`，
                    //   而 `BasicCharacterObject.Equipment => _equipmentRoster.DefaultEquipment`（`:94-103`），
                    //   `MBEquipmentRoster.DefaultEquipment => _equipments.FirstOrDefault()`（`:32-42`）
                    //   ⇒ **是"roster 里的第一套"，与 First* 不一定同一份**（`OrderEquipments` 只在 XML 解析路径上调过）。
                    //   ⚠️ 维护者报「驻留领主**头像**透明」，所以这一份**必须进日志**（以前从来没打过）。
                    Equipment portrait = co.Equipment;
                    sb.Append("｜头像套[").Append(DescribeEquipment(portrait)).Append("]");

                    bool rosterEmpty = false;
                    try { rosterEmpty = ReferenceEquals(portrait, MBEquipmentRoster.EmptyEquipment); } catch { }
                    if (rosterEmpty) sb.Append("｜⚠️头像套=EmptyEquipment（roster 为空 ⇒ 头像必然透明）");

                    int nb = 0, nc = 0;
                    try { foreach (Equipment e in co.BattleEquipments) nb++; } catch { }
                    try { foreach (Equipment e in co.CivilianEquipments) nc++; } catch { }
                    // ⭐⭐ 量具乙′：**总套数**是关键 —— 实测发现 `bat_bat_template_heavy` 的 XML 有 **3 套**、
                    //   `bat_civ_template_default` 有 **2 套**，而运行时这里只数到 `军=1 民=1`
                    //   ⇒ 必须知道"总共还剩几套"（`AllEquipments` 是 protected ⇒ 反射读 `_equipments`）。
                    int nAll = -1;
                    try
                    {
                        var fr = typeof(BasicCharacterObject).GetField("_equipmentRoster",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        MBEquipmentRoster r = fr != null ? fr.GetValue(co) as MBEquipmentRoster : null;
                        if (r != null)
                        {
                            var fl = typeof(MBEquipmentRoster).GetField("_equipments",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            var list = fl != null ? fl.GetValue(r) as System.Collections.ICollection : null;
                            if (list != null) nAll = list.Count;
                        }
                    }
                    catch { }
                    sb.Append(string.Format("｜套数[总={0} 军={1} 民={2}]", nAll, nb, nc));

                    // ⭐ 量具乙′：**id 自证** —— 我们改过英雄的 StringId（注销→改→重注册），
                    //   而头像控件是**按这个 id 认人**的 ⇒ 反查拿不回自己就是"透明"的直接嫌疑。
                    try
                    {
                        bool idOk = true;
                        MBObjectManager om = MBObjectManager.Instance;
                        if (om != null) idOk = om.GetObject<CharacterObject>(co.StringId) == co;
                        sb.Append(idOk ? "｜id自证=OK" : "｜⚠️id自证失败(按id反查拿不到自己)");
                    }
                    catch { sb.Append("｜id自证=读异常"); }

                    try { sb.Append("｜Race=").Append(co.Race); } catch { }
                    try { sb.Append(co.IsFemale ? " 女" : " 男"); } catch { }
                    try
                    {
                        string bp = co.GetBodyProperties(co.Equipment, -1).ToString();
                        if (!string.IsNullOrEmpty(bp) && bp.Length > 28) bp = bp.Substring(0, 28) + "…";
                        sb.Append("｜头像体型串=").Append(bp);
                    }
                    catch (Exception ex) { sb.Append("｜头像体型串异常:").Append(ex.Message); }

                    // ⭐⭐ 量具丙（第五十七轮）：维护者报「**只有个脑袋悬空，还有手套和剑悬空**」
                    //   ⇒ 说明**身体网格没画出来**（身甲/腿甲蒙在身体网格上，头/手/武器挂在骨骼上）
                    //   ⇒ 这里把"身体为什么没画出来"的直接判据一次打全：
                    //   ① 两套各自的**类型标记**（`Equipment.ItemEquipmentType`）；
                    //   ② `SyncEquipments` 标志（`CharacterObject.AfterRegister` 会置它 —— 而**我们改 id 时会重新注册**）；
                    //   ③ ⭐ **民用「身」那件的渲染字段**：`BodyMeshType`/`BodyDeformType`/`MultiMeshHasGenderVariations`/`MeshesMask`
                    //      （`covers_body` 就体现在 `MeshesMask` 里）。
                    try
                    {
                        Equipment be = h.BattleEquipment, ce = h.CivilianEquipment;
                        // ⚠️ `ItemEquipmentType` 是 **1.4 才有的属性**（1.3 的参考 DLL 里没有 ⇒ v1.3.15 编译会 CS1061）
                        //    ⇒ 必须用条件编译符号隔开（本项目：`VERSION_1_3` / `VERSION_1_4`）。
#if VERSION_1_4
                        sb.Append("｜套类型[军=").Append(be != null ? be.ItemEquipmentType.ToString() : "null")
                          .Append(" 民=").Append(ce != null ? ce.ItemEquipmentType.ToString() : "null").Append(']');
#else
                        sb.Append("｜套类型[1.3 无 ItemEquipmentType 属性]");
#endif
                        sb.Append("｜Sync[军=").Append(be != null && be.SyncEquipments ? "Y" : "N")
                          .Append(" 民=").Append(ce != null && ce.SyncEquipments ? "Y" : "N").Append(']');
                    }
                    catch (Exception ex) { sb.Append("｜套类型读取异常:").Append(ex.Message); }

                    try
                    {
                        ItemObject bodyItem = null;
                        try { if (h.CivilianEquipment != null) bodyItem = h.CivilianEquipment[EquipmentIndex.Body].Item; } catch { }
                        if (bodyItem == null) sb.Append("｜民用身=空（无物品）");
                        else
                        {
                            ArmorComponent ac = bodyItem.ArmorComponent;
                            sb.Append("｜民用身件[").Append(SafeId(bodyItem));
                            if (ac == null) sb.Append("｜ArmorComponent=null]");
                            else
                                sb.Append(string.Format("｜BodyMeshType={0}｜BodyDeform={1}｜性别变体={2}｜MeshesMask={3}]",
                                    ac.BodyMeshType, ac.BodyDeformType, ac.MultiMeshHasGenderVariations, ac.MeshesMask));
                        }
                    }
                    catch (Exception ex) { sb.Append("｜民用身件读取异常:").Append(ex.Message); }
                }
            }
            catch (Exception ex) { sb.Append("｜模板装备异常:").Append(ex.Message); }

            return sb.ToString();
        }

        /// <summary>
        /// 一套装备的摘要：**先列"有东西的槽"，再列"空的槽"** ——
        /// 排查"哪个部位透明"时，看空槽列表最快。
        /// </summary>
        public static string DescribeEquipment(Equipment eq)
        {
            if (eq == null) return "null（getter 会退回空装备 ⇒ 整身不渲染）";
            var has = new StringBuilder();
            var empty = new StringBuilder();
            int hasCount = 0;
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    string name = (i < SlotNames.Length) ? SlotNames[i] : ("槽" + i);
                    try
                    {
                        EquipmentElement el = eq[i];
                        if (el.Item != null)
                        {
                            hasCount++;
                            if (has.Length > 0) has.Append('/');
                            // ⭐ （方案 C）：**"有/空"不够用** —— 已经知道"民用是齐的"却仍然透明，
                            //   就必须看**槽里到底是哪件物品**（材质/网格对不上、或是个"看不见"的道具都会这样）。
                            has.Append(name).Append('(').Append(SafeId(el.Item));
                            try
                            {
                                if (el.ItemModifier != null) has.Append('*');
                            }
                            catch { }
                            // ⚠️ 渲染器可能**优先用 `CosmeticItem`**（`Equipment.cs:88/101`：头/胡子覆盖那条路就是 `CosmeticItem ?? Item`）
                            //   ⇒ 它非空且与 `Item` 不同时，表现就可能与"槽里有东西"不符 ⇒ 必须一并打出来。
                            try
                            {
                                if (el.CosmeticItem != null && el.CosmeticItem != el.Item)
                                    has.Append("~cos:").Append(SafeId(el.CosmeticItem));
                            }
                            catch { }
                            // ⭐⭐ （量具乙）：**标出 Banner 类型的物品**（`⚑`）。
                            //   ⚠️ 原生自己在建对话模型前会**专门把 Banner 类型的槽清成 Invalid**
                            //     （`MapConversationTableau.cs:330-336`：`if (item.Type == ItemObject.ItemTypeEnum.Banner) equipment[i] = Invalid;`），
                            //   而**头像那条路（`CharacterViewModel.FillFrom`）不清** ⇒ 这是"头像 vs 对话表现不一致"的头号嫌疑。
                            try
                            {
                                if (el.Item.Type == ItemObject.ItemTypeEnum.Banner) has.Append("⚑");
                            }
                            catch { }
                            has.Append(')');
                        }
                        else
                        {
                            if (empty.Length > 0) empty.Append('/');
                            empty.Append(name);
                        }
                    }
                    catch
                    {
                        if (empty.Length > 0) empty.Append('/');
                        empty.Append(name).Append("(读异常)");
                    }
                }
            }
            catch (Exception ex) { return "读取异常: " + ex.Message; }

            return string.Format("{0}件＝{1}｜空={2}", hasCount, has.Length > 0 ? has.ToString() : "无", empty.ToString());
        }

        /// <summary>
        /// 物品 id（拿不到就退回显示名；截断到 34 字符，免得一行日志失控）。
        /// ⚠️ **public**：`MeritEquipmentGuard` 的修正日志也要用同一份实现（唯一出口，别各写一份）。
        /// </summary>
        public static string SafeId(ItemObject item)
        {
            try
            {
                if (item == null) return "null";
                string id = item.StringId;
                if (string.IsNullOrEmpty(id))
                {
                    try { id = item.Name != null ? item.Name.ToString() : ""; } catch { }
                }
                if (string.IsNullOrEmpty(id)) id = "无id";
                if (id.Length > 34) id = id.Substring(0, 34) + "…";
                return id;
            }
            catch { return "读id异常"; }
        }

        // ══════════════════════ 装备变更审计（只读探针 ·  方案 B）══════════════════════

        /// <summary>
        /// 【装备变更审计】—— 维护者  拍板：查「角色变成透明」这条线时，
        /// **先把"装备到底有没有被改、被谁改"钉死**，再谈修法（"没有现场数据无法凭空定位"）。
        ///
        /// ⚠️ **本方法挂的两个 Prefix 都只读**：只打日志、**绝不返回 false**、绝不改任何字段 ⇒ 原生行为一字不变。
        ///
        /// ⚠️ 为什么只盯这两个方法（ 把"我们调用的原生路径"逐条核过之后的结论）：
        ///   · `Hero.ResetEquipments()`（`Hero.cs:2287-2292`）= **全项目唯一**会把英雄"整套装备"换成
        ///     兵种模板装备的地方：`_battleEquipment = Template.FirstBattleEquipment.Clone()`、
        ///     `_civilianEquipment = Template.FirstCivilianEquipment.Clone()`；
        ///     而 `Template => CharacterObject.OriginalCharacter`（`Hero.cs:299`）
        ///     ⇒ **兵种模板缺件 ⇒ 英雄当场缺件**。
        ///     它的调用点在**整棵反编译树里只有 1 个**：`RemoveCompanionAction.cs:49`。
        ///   · `RemoveCompanionAction.ApplyInternal`（`RemoveCompanionAction.cs:15-57`）= 上面那个调用点所在的方法；
        ///     重置**只在 `detail == Fire` 且 `companion.IsWanderer` 时发生**（`:47-50`）
        ///     ⇒ 把 detail / IsWanderer / CompanionOf 一起打出来，**一眼能判是不是它干的**。
        ///
        /// ⚠️ 顺带排除掉的方向（同样逐条核过，写在这里免得以后重查）：
        ///   · 原生「分封换装备」的真身 `CompanionRolesCampaignBehavior.AdjustCompanionsEquipment`
        ///     （`CompanionRolesCampaignBehavior.cs:291-318`）**只有一个调用点** = 原生自己那条
        ///     「同伴转领主」对话链（`:283`），而它的唯一出口 `Clan.CreateCompanionToLordClan` 也只有那一个调用者；
        ///     我们的分封走自建 `VassalClanService.CreateVassalClan`，**没走那条链**；
        ///   · 而且它的算法是**逐槽取"更好的那件"**（`:299-313`：模板那件 Tier 更高才替换，否则保留英雄身上的）
        ///     ⇒ **只会升级、永远清不空已占的槽** ⇒ **造不出"缺件/透明"**。
        /// </summary>
        public static void RegisterEquipmentAuditPatches(Harmony harmony)
        {
            int hooked = 0;
            try
            {
                // ① 唯一会"整身换装"的入口
                var resetMi = AccessTools.Method(typeof(Hero), "ResetEquipments", Type.EmptyTypes);
                if (resetMi != null)
                {
                    harmony.Patch(resetMi, prefix: new HarmonyMethod(typeof(MeritHeroProbe), nameof(ResetEquipmentsPrefix)));
                    hooked++;
                }
                else MeritModSubModule.LogError("装备审计：找不到 Hero.ResetEquipments（探针未挂）",
                    new MissingMethodException("Hero.ResetEquipments()"));

                // ② 那个调用点所在的方法（注意是 private static ⇒ 用 AccessTools 反射拿）
                var remMi = AccessTools.Method(typeof(RemoveCompanionAction), "ApplyInternal",
                    new Type[] { typeof(Clan), typeof(Hero), typeof(RemoveCompanionAction.RemoveCompanionDetail) });
                if (remMi != null)
                {
                    harmony.Patch(remMi, prefix: new HarmonyMethod(typeof(MeritHeroProbe), nameof(RemoveCompanionPrefix)));
                    hooked++;
                }
                else MeritModSubModule.LogError("装备审计：找不到 RemoveCompanionAction.ApplyInternal（探针未挂）",
                    new MissingMethodException("RemoveCompanionAction.ApplyInternal(Clan, Hero, RemoveCompanionDetail)"));

                // ⚠️⚠️  订正：**注册行必须走 `LogInfo`（永远可见），不能走 `MeritDebug.Log`**。
                //   实证（`rgl_log_10480.txt`）：模块加载期调试门控**还没打开**（同一窗口内 `[调试]` 只有 2 行、
                //   且都在会话启动之后）⇒ 原先这行走 `MeritDebug.Log` ⇒ **整行在日志里根本不存在**，
                //   于是"探针挂上没"**无法自证**，`[装备审计]` 一条都没有时也说不清是"没发生"还是"没挂上"。
                //   规范要求：**静默让位 / 注册结果必须留永远可见的证据**。判据 = 这行出现且 `2/2 处`。
                MeritModSubModule.LogInfo(string.Format(
                    "[体检] 装备变更审计探针已注册（{0}/2 处）：Hero.ResetEquipments / RemoveCompanionAction.ApplyInternal", hooked));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("装备变更审计探针注册失败", ex);
            }
        }

        /// <summary>谁在调 `Hero.ResetEquipments`（唯一会"整身换装"的入口）—— 打出人和调用来源。</summary>
        public static void ResetEquipmentsPrefix(Hero __instance)
        {
            try
            {
                string caller = "未知";
                try
                {
                    var st = new System.Diagnostics.StackTrace(1, false);
                    if (st.FrameCount > 0)
                    {
                        var fr = st.GetFrame(0);
                        var m = fr != null ? fr.GetMethod() : null;
                        if (m != null)
                            caller = (m.DeclaringType != null ? m.DeclaringType.Name : "?") + "." + m.Name;
                    }
                }
                catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[装备审计] ⚠️ 有人调用 Hero.ResetEquipments（会把整套装备换成兵种模板的）｜来源={0}｜{1}",
                    caller, Describe(__instance)));
            }
            catch { }
        }

        /// <summary>
        /// 摘除同伴身份时留痕（只在 `detail == Fire` 这条**可能重置装备**的分支打）。
        /// ⚠️ 热路径纪律：先判 detail（一次枚举比较）再拼串；非 Fire 一律直接返回，零开销。
        /// </summary>
        public static void RemoveCompanionPrefix(Clan clan, Hero companion, RemoveCompanionAction.RemoveCompanionDetail detail)
        {
            try
            {
                if (companion == null) return;
                if (detail != RemoveCompanionAction.RemoveCompanionDetail.Fire) return;

                bool wanderer = false;
                try { wanderer = companion.IsWanderer; } catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[装备审计] 摘除同伴身份(Fire)：{0}｜IsWanderer={1}｜CompanionOf={2}｜有部队={3}{4}",
                    companion.Name != null ? companion.Name.ToString() : companion.StringId,
                    wanderer,
                    companion.CompanionOf != null ? companion.CompanionOf.StringId : "null",
                    companion.PartyBelongedTo != null ? companion.PartyBelongedTo.StringId : "null",
                    wanderer ? "｜⚠️ 命中 Fire+Wanderer ⇒ 原生会紧跟着 ResetEquipments，装备将被换成兵种模板" : "｜IsWanderer=false ⇒ 原生**不会**重置装备"));
            }
            catch { }
        }
    }
}
