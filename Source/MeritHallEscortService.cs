using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// **护民队**（兵员池）：一支专门用来「把兵拨给村民队伍护航」的驻军式部队。
    ///
    /// 【它是什么】与驻军（`MeritHallGarrisonService`）**同款**的自定义部队
    ///   （`CustomPartyComponent` + 原生「管理部队」界面），驻扎在一座村庄里。
    ///   士兵在村庄菜单里存进去 → 村民队伍出村时把兵拨过去护航 → 回村时收回。
    ///   ⭐ 荣军院与**普通玩家村**都可以有：荣军院编制按院等级 25/50/100（`GetEscortTroopCap`），
    ///   普通村编制 = 该村驻军上限的一半（`GetVillageEscortCap`）。
    ///   ⭐ 兵源与驻军**同一套**：多选列表 `MeritHallRecord.EscortHeadmanIds`，
    ///   空列表 = 本地自然增长（默认全部招募）—— 见 `GarrisonLocalRecruitService.PickTroopBySource`。
    ///
    /// 【命名 —— 已定案永久冻结，读码别被历史叫法骗了】本类先后叫过四个名字：
    ///   ·「荣军院巡逻队」→「荣军院护民队」→「荣军院押运队」→「**护民队**（现行，维护者最终定案）」
    ///   ⇒ **玩家可见名一律「护民队」**（菜单 / 领地管理面板 / 功勋与侍从档案条目 / 忠诚度明细），
    ///     ⛔ 任何新文案、日志、提示都不许再写旧名。
    ///   ⇒ 源码注释里残留的「巡逻队」「押运队」**都指本类**，**不是** `MeritHallPatrolService`
    ///     （那个是村庄场景里巡逻的 NPC 小队）。⛔ 别按中文名认类，认类型名。
    ///   ⚠️ **刻意不改**的两处：MCM 分组「村庄扩展/荣军院/巡逻队」（改键名会重置玩家配置）、
    ///     存档位置前缀 `meritescort:`（改前缀老档档案全部失联）—— 它们是历史遗留，与命名无关。
    ///
    /// 【为什么必须能和驻军区分开】
    ///   ⚠️ 驻军与护民队都是 `IsCustomParty + HomeSettlement == 同一座村庄`，
    ///     原判定 `IsHallGarrison(mp, s)` **分不开这两支**（会把护民队当成驻军）。
    ///     所以本类用**双标记**：
    ///       ① 创建时写死的名称「护民队」（`CustomPartyComponent._name`，SaveableField(10)）
    ///       ② `CustomPartyBaseSpeed` 特殊值（`_customPartyBaseSpeed`，SaveableField(40)）
    ///     两个字段都进存档、都由创建参数写死、玩家没有任何 UI 能改 ⇒ 读档后依然可判。
    ///   ⇒ `IsHallGarrison` 与 `IsPlainVillageGarrison` 里都已加「排除护民队」，
    ///     于是粮草 / 军饷 / 拆队 / 面板 / 人数上限模型等调用点自动正确。
    ///
    /// 【不吃粮、不发饷】`MeritMobilePartyFoodConsumptionModel` 的原生排除名单里**没有**
    ///   `IsCustomParty`，不拦就会被判 `IsStarving` 每天饿伤减员；护民队靠两条豁免：
    ///   老家是荣军院村（「驻守类」那条）、或老家是普通玩家村（「普通村护民队」那条）。
    ///   而扣粮早已退役（我方部队**全部不吃粮**），军饷（`PayWagesDaily`）走 `GetGarrison(s)`，已被排除
    ///   ⇒ 护民队既不吃粮、也不从家族金库领饷。
    /// </summary>
    internal static class MeritHallEscortService
    {
        /// <summary>
        /// 玩家可见名字（同时是判定标记①）。
        /// ⚠️ 维护者**最终定案「护民队」并永久冻结**（此前叫过荣军院押运队 / 荣军院护民队 / 荣军院巡逻队）；⛔ 不再改名。
        /// </summary>
        public const string EscortDisplayName = "护民队";

        /// <summary>
        /// **历史显示名（全部都要认）** —— 老存档里已经建成的部队，`CustomPartyComponent._name`
        /// 存的是**当时**那个名字，所以每改一次名就要往这里补一条：
        ///   · 第一代：`荣军院巡逻队`
        ///   · 第二代：`荣军院护民队`
        ///   · 第三代：`荣军院押运队`
        /// ⚠️ 漏认任何一个，改名当天老档里那支队伍就会「查无此队」
        ///   （标记② baseSpeed 也能兜住，但双保险更稳）。
        /// </summary>
        private static readonly string[] EscortLegacyNameMarkers =
            new[] { "荣军院押运队", "荣军院护民队", "荣军院巡逻队" };

        /// <summary>是不是历史名（用于迁移判定）</summary>
        private static bool IsLegacyEscortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < EscortLegacyNameMarkers.Length; i++)
                if (name == EscortLegacyNameMarkers[i]) return true;
            return false;
        }

        /// <summary>标记②：护民队的 baseSpeed。驻军用原生默认 0，两者不会撞</summary>
        private const float EscortBaseSpeedTag = 0.0001f;
        private const float SpeedEpsilon = 0.000001f;

        // ───────────────────────────── 识别 ─────────────────────────────

        /// <summary>带没带「护民队」标记（**不限定村庄**）。双标记命中任一即可。</summary>
        public static bool HasEscortMark(MobileParty mp)
        {
            if (mp == null) return false;

            // ① 名称标记（**现名与全部历史名都认**：老档里已建成的部队名字还是当时那个名）
            try
            {
                TextObject n = mp.Name;
                if (n != null)
                {
                    string nm = n.ToString();
                    if (nm == EscortDisplayName || IsLegacyEscortName(nm)) return true;
                }
            }
            catch { }

            // ② baseSpeed 标记（兜底：万一名子被改/本地化折腾，这一条仍认得出）
            try
            {
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                if (cc != null && Math.Abs(cc.CustomPartyBaseSpeed - EscortBaseSpeedTag) < SpeedEpsilon)
                    return true;
            }
            catch { }

            return false;
        }

        /// <summary>这支队伍是不是**该村庄的**护民队（驻军用 `IsHallGarrison`，两者互斥）</summary>
        public static bool IsHallEscort(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null) return false;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return false;
                if (mp.HomeSettlement != s) return false;
                return HasEscortMark(mp);
            }
            catch { return false; }
        }

        // ───────────────────────────── 查询 ─────────────────────────────

        /// <summary>取该村庄的护民队（没有返回 null）。
        /// ⚠️ 与 `GetGarrison` 同理：扫 `MobileParty.All` 而不是 `Settlement.Parties`，
        ///    `HomeSettlement` 才是锚点，部队进出聚落也不会跟丢。</summary>
        public static MobileParty GetEscort(Settlement s)
        {
            try
            {
                if (s == null || s.Village == null) return null;
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (IsHallEscort(mp, s))
                    {
                        MigrateLegacyName(mp);   // 顺手把老档残留的旧名迁成新名（见方法注释）
                        return mp;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortService.GetEscort异常", ex);
            }
            return null;
        }

        /// <summary>
        /// 把老档里残留的旧名（荣军院巡逻队 / 荣军院护民队 / 荣军院押运队）迁成现行名「护民队」。
        ///
        /// ⚠️ 为什么要反射：`CustomPartyComponent.Name` 是**只读**属性
        ///   （`public override TextObject Name => _name;`），名字真实存放在
        ///   `[SaveableField(10)] private TextObject _name` 里，**没有任何公开 setter**。
        ///   不迁的话，点开护民队后**原生管理界面标题**仍显示旧名
        ///   （维护者实测反馈）。反射改这个字段会随存档一起持久化，改一次永久生效。
        /// </summary>
        private static void MigrateLegacyName(MobileParty mp)
        {
            try
            {
                TextObject n = mp.Name;
                string cur = n == null ? null : n.ToString();
                // ⚠️ 历史名有三个（本轮补入押运队）⇒ 只要"当前名不是现名、且是某个历史名"就迁。
                if (string.IsNullOrEmpty(cur) || cur == EscortDisplayName) return;   // 已是现名则不做
                if (!IsLegacyEscortName(cur)) return;

                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                if (cc == null) return;

                var f = typeof(CustomPartyComponent).GetField(
                    "_name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (f == null)
                {
                    MeritDebug.Log("荣军院", "[护民队] 未找到 CustomPartyComponent._name 字段，旧名未能迁移（不影响功能）");
                    return;
                }

                f.SetValue(cc, new TextObject(EscortDisplayName));
                MeritDebug.Log("荣军院", string.Format("[护民队] {0} 旧名「{1}」已迁移为「{2}」",
                    mp.StringId, cur, EscortDisplayName));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队旧名迁移失败", ex);
            }
        }

        /// <summary>护民队总人数（含伤员；没有护民队返回 0）</summary>
        public static int CountEscort(Settlement s)
        {
            MobileParty p = GetEscort(s);
            if (p == null) return 0;
            try { return p.MemberRoster.TotalManCount; }
            catch { return 0; }
        }

        /// <summary>
        /// 护民队**名义总兵力** = 队内留守的（含伤员）+ **外派在村民队伍里护航的**。
        ///
        /// ⚠️⚠️ 「荣军院有多少护民队兵」**必须用这个，不能用 `CountEscort`** ——
        ///   护民队基本常年外派（村民队伍一出村就把**全部健康兵**拨走，只留伤员），
        ///   所以 `CountEscort` 常年只看到零头甚至 0（维护者  指出）。
        ///
        /// ⚠️ 两部分**互斥、不会重复计**：拨走时已从护民队自己的 roster 扣掉
        ///   （`Dispatch` 里 `src.AddToCounts(c, -n)`），详见 `CountLent` 注释。
        /// </summary>
        public static int CountEscortTotal(Settlement s)
        {
            if (s == null) return 0;
            int here = CountEscort(s);
            int lent = 0;
            try { lent = MeritHallEscortDispatchBehavior.CountLent(s.StringId); }
            catch (Exception ex) { MeritModSubModule.LogError("护民队外派人数统计异常", ex); }
            return here + lent;
        }

        /// <summary>
        /// 护民队的人数上限 —— 荣军院按院等级 **25 / 50 / 100**（维护者拍板削弱过一次）；普通玩家村按「驻军上限的一半」（10~50）。
        /// ⚠️ 旧口径是「驻军上限的**一半**」（一级 50、二级 100、三级 150；三级带满 3 位贵族头人时高达 **300**）
        ///   —— 太肥，维护者要求改成固定值，**且不再受贵族头人加成影响**（贵族头人只加驻军上限）。
        /// ⚠️ **超编不裁现役**（维护者同日拍板）：已经超过新上限的队伍**不主动裁**，等自然损耗
        ///   （阵亡 / 外派未归）降到上限以下；新招 / 拨兵一律按新上限卡（`MeritPartySizeLimitModel` 读的就是本方法）。
        /// ⚠️ 连带影响：忠诚度那条「驻军 + 护民队每 100 人 +1、封顶 +6」里，护民队最多只能贡献 +1（旧口径最多 +3）。
        /// 供 `MeritPartySizeLimitModel` 调用（普通部队上限只有 20 上下，装不下护民队）。
        /// </summary>
        public static int GetEscortPartySizeLimit(MobileParty mp)
        {
            try
            {
                if (mp == null || !mp.IsCustomParty) return 0;
                // ⚠️ 必须先认标记：判定条件（custom party + 荣军院老家）与驻军**完全重合**，
                //    不加这一行，驻军也会被算成"护民队"而拿到护民队的上限。
                if (!HasEscortMark(mp)) return 0;

                Settlement home = mp.HomeSettlement;
                if (home == null || home.Village == null) return 0;

                // 荣军院 / 骑士领：按院等级 25 / 50 / 100
                MeritHallRecord rec = MeritHallManager.FindHall(home);
                if (rec != null) return GetEscortTroopCap(rec.Level);

                // ⭐ **普通玩家村的护民队** —— 编制 = 该村驻军上限的一半（10~50）
                if (VillageGarrisonService.ShouldHavePlainGarrison(home)) return GetVillageEscortCap();

                return 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// ⭐ **普通玩家村护民队的编制上限 = 该村驻军上限的一半**（维护者定案）。
        /// 驻军按家族等级 20/40/60/80/100 ⇒ 护民队 10/20/30/40/50。
        /// ⚠️ 与荣军院那条**不是同一口径**（那边按院等级 25/50/100）—— 维护者明确
        ///   荣军院保持 25/50/100 不动，改任一边都别顺手抄另一边。
        /// </summary>
        public static int GetVillageEscortCap()
        {
            int garrison = VillageGarrisonService.GetPlainGarrisonLimit();
            if (garrison <= 0) return 0;
            return garrison / 2;
        }

        /// <summary>各等级护民队编制上限：**一级 25 / 二级 50 / 三级 100**（ 维护者拍板削弱）</summary>
        public static int GetEscortTroopCap(int hallLevel)
        {
            if (hallLevel <= 1) return 25;
            if (hallLevel == 2) return 50;
            return 100;
        }

        // ───────────────────────────── 创建 / 拆除 ─────────────────────────────

        /// <summary>确保该村庄有护民队（已有直接返回）。失败返回 null 并给屏幕提示。</summary>
        public static MobileParty EnsureEscort(Settlement s)
        {
            try
            {
                if (s == null || s.Village == null) return null;

                // ⭐ 只有「荣军院」或「普通玩家村」才建护民队
                //   （骑士领村与非玩家村维持原状：不建。普通村走 ShouldHavePlainGarrison 的排除链）
                if (MeritHallManager.FindHall(s) == null && !VillageGarrisonService.ShouldHavePlainGarrison(s))
                    return null;

                MobileParty exist = GetEscort(s);
                if (exist != null) return exist;

                if (s.OwnerClan == null || s.OwnerClan.Leader == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("这座村庄还没有归属，立不起护民队。"));
                    MeritDebug.Log("荣军院", string.Format("{0} 无法建护民队：OwnerClan 为空", s.StringId));
                    return null;
                }

                // ⚠️ 与驻军同款：CustomPartyComponent（**不是** GarrisonPartyComponent，后者会裸访问
                //    `CurrentSettlement.Town` 导致原生访问违例）。spawnRadius 0 = 先在门口落点再进村。
                //    ⚠️ 第 11 个参数 customPartyBaseSpeed 就是**护民队标记②**，驻军那里用的是默认 0。
                MobileParty party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    s.GatePosition,
                    0f,
                    s,
                    new TextObject(EscortDisplayName),
                    Clan.PlayerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    Hero.MainHero,
                    "",
                    "",
                    EscortBaseSpeedTag);

                if (party == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("建立护民队失败，详见运行日志。"));
                    MeritModSubModule.LogError("MeritHallEscortService.EnsureEscort：CreateCustomParty 返回 null",
                        new InvalidOperationException("CustomPartyComponent.CreateCustomPartyWithTroopRoster returned null"));
                    return null;
                }

                // 逐项独立 try：任何一项失败都不该让部队半死不活（与驻军完全一致）
                try { party.Ai.DisableAi(); } catch (Exception e) { MeritDebug.Log("荣军院", "护民队禁用AI失败：" + e.Message); }
                try { party.Aggressiveness = 0f; } catch { }
                try { party.DesiredAiNavigationType = MobileParty.NavigationType.None; } catch { }
                try { EnterSettlementAction.ApplyForParty(party, s); } catch (Exception e) { MeritDebug.Log("荣军院", "护民队进村失败：" + e.Message); }

                MeritDebug.Log("荣军院", string.Format("{0} 已建立护民队（{1}，人数上限 {2}）",
                    s.StringId, party.StringId, GetEscortPartySizeLimit(party)));
                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortService.EnsureEscort异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("建立护民队失败，详见运行日志。"));
                return null;
            }
        }

        /// <summary>打开原生部队管理界面（与城镇「管理驻军」、荣军院驻军同一套入口）</summary>
        public static bool OpenManageScreen(Settlement s)
        {
            try
            {
                MobileParty party = EnsureEscort(s);
                if (party == null) return false;
                PartyScreenHelper.OpenScreenAsManageTroops(party);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortService.OpenManageScreen异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 拆除该村庄的护民队（撤销荣军院 / 搬迁荣军院时调用）。人不会回到玩家队里。
        /// ⚠️ 外派到村民队伍里的兵由 `MeritHallEscortDispatchBehavior` 负责销账（见那里的注释）。
        /// </summary>
        public static void RemoveEscort(Settlement s, string reason)
        {
            try
            {
                MobileParty p = GetEscort(s);
                if (p == null)
                {
                    // 不许静默 return：撤院/搬迁时"拆不到队"本身是有意义的事件
                    MeritDebug.Log("荣军院", string.Format(
                        "{0} 拆除护民队：找不到护民队（可能已被覆灭）⇒ 无需拆除（原因：{1}）",
                        s != null ? s.StringId : "?", reason ?? "-"));
                    return;
                }

                int count = 0;
                try { count = p.MemberRoster.TotalManCount; }
                catch (Exception cex) { MeritModSubModule.LogError("拆除护民队：读人数失败", cex); }

                if (!p.IsActive)
                {
                    MeritDebug.Log("荣军院", string.Format("{0} 护民队已不活跃，无需拆除", s != null ? s.StringId : "?"));
                    return;
                }

                DestroyPartyAction.Apply(null, p);

                // 「写入了 ≠ 生效了」：拆队会清空 roster 并置 IsActive=false（MobileParty.RemoveParty），
                // 事后回读一次；没生效必须留痕，否则外派登记会挂在一支其实还活着的队伍上。
                bool stillActive = false;
                try { stillActive = p.IsActive; } catch { }
                MeritDebug.Log("荣军院", string.Format("{0} 已拆除护民队（{1} 人，原因：{2}，拆除后 IsActive={3}）",
                    s != null ? s.StringId : "?", count, reason ?? "-", stillActive));
                if (stillActive)
                {
                    MeritModSubModule.LogError(string.Format(
                        "{0} 拆除护民队后仍处于活跃状态 ⇒ DestroyPartyAction 未生效（外派登记保留，不误销）",
                        s != null ? s.StringId : "?"),
                        new InvalidOperationException("escort party still active after DestroyPartyAction"));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallEscortService.RemoveEscort异常", ex);
            }
        }
    }
}
