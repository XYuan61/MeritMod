using System;
using System.Collections.Generic;
using Helpers;                       // `PartyScreenHelper` 在 Helpers 下（与荣军院驻军同款入口）
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V4 · 普通玩家村的驻军】（ 晚·九 维护者定案）
    ///
    /// 【维护者原话】「算了，普通村庄只保留50驻军，不要产业和护民队了」
    ///   ⇒ 普通玩家村（**没有荣军院、也没封给附庸**）只保留一支 **50 人驻军**；
    ///     ⛔ 不做"产业下沉"、⛔ 不做"押送队统一到原生村民队"（方案里 B1/B2 已标停）。
    ///
    /// 【判据（缺一不可）】
    ///   ① `VillageAllegianceManager.IsPlayerControlledVillage(s)` —— 这座村是我的（原生归我 **或** 已归附）
    ///   ② `!MeritHallManager.IsMeritHall(s)` —— 不是荣军院（荣军院有自己的驻军 100/200/300）
    ///   ③ `VassalClanManager.FindEstateByVillage(s.StringId) == null` —— 不是骑士领（骑士领有 50/100/150）
    ///   ⇒ 三者重叠时会**自动撤掉**这支普通驻军（避免一个村两支驻军）。
    ///
    /// 【建队配方】**跟荣军院/骑士领驻军完全同款**（⛔ 别自己发明）：
    ///   `CustomPartyComponent.CreateCustomPartyWithTroopRoster(...)` + `Ai.DisableAi()` + `Aggressiveness = 0`
    ///   + `DesiredAiNavigationType = None` + `EnterSettlementAction.ApplyForParty`
    ///   ⚠️ 必须用 `CustomPartyComponent`（`IsCustomParty`），**不是** `GarrisonPartyComponent`
    ///     （后者会让原生以为部队在城镇里，裸访问 `CurrentSettlement.Town` ⇒ 原生访问违例）。
    ///
    /// 【粮草 / 军饷】（**免粮、不发饷**）
    ///   · 粮草：`MeritMobilePartyFoodConsumptionModel.ShouldExempt` **已覆盖本类** ——
    ///     ⑥「普通村驻军」走 `IsPlainVillageGarrison`、⑦「普通村护民队」走 `HasEscortMark`
    ///     ⇒ `DoesPartyConsumeFood` 恒 false，**不会**被判 `IsStarving` 饿伤减员。
    ///     ⚠️ 那两条都在 `ShouldExempt` 的 `home.IsVillage` 分支里 ⇒ 部队的 `HomeSettlement` 为 null 时会漏（正常不会）。
    ///   · 军饷：**不发**（与荣军院"从贮藏处扣饷 + 军饷走家族金库"不同，普通村没有库房）。
    ///
    /// 【入口】村庄菜单「管理村庄驻军（k/上限）」⇒ 原生部队管理界面（`VillageGarrisonMenuBehavior`，
    ///   与荣军院/骑士领驻军同一套 `PartyScreenHelper.OpenScreenAsManageTroops`）；「自动维持」只是日常维护，不再是无入口。
    /// </summary>
    internal static class VillageGarrisonService
    {
        /// <summary>日志标签（搜 `[村庄驻军]`）</summary>
        public const string LogTag = "村庄驻军";

        /// <summary>普通玩家村驻军的**基础编制**（家族 1 级 = 20）</summary>
        public const int PlainVillageGarrisonBaseLimit = 20;

        /// <summary>普通玩家村驻军的**封顶人数**（5 级及以上 = **60**；= 每档 20 × 3 档）</summary>
        public const int PlainVillageGarrisonMaxLimit = 60;

        /// <summary>**每档**增加的编制（一档 = 两级家族等级）⇒ 20 / 40 / 60。</summary>
        private const int PlainVillageGarrisonPerTier = 20;

        /// <summary>
        /// 普通玩家村驻军的**当前编制上限**（维护者定：**每两级升一档**）：
        ///
        /// | 家族等级 | 编制 |
        /// |---|---|
        /// | 1 ~ 2 级 | **20** |
        /// | 3 ~ 4 级 | **40** |
        /// | **5 级及以上** | **60（封顶）** |
        ///
        /// 护民队编制 = 它的一半 ⇒ 10 / 20 / 30（`MeritHallEscortService.GetVillageEscortCap`）。
        ///
        /// ⚠️ 用**玩家家族**的 `Clan.Tier`（驻军是我们放的，不是原村主的家族）。
        /// ⭐ 这是 O(1) 的**实时读数**：家族一升级，第二天的每日维护就会把驻军补到新上限，不需要额外状态。
        /// ⚠️ 家族等级**下降**时不主动砍兵 —— 砍兵 = 删兵，风险大；只限制"能不能再加"。
        ///   真正会裁兵的只有一种情况：`DailyTick` 里发现人数**已经超过**当前上限（见 `TrimToLimit`，
        ///   那条路径会在永久日志里留证据）。
        /// ⛔ 这个数是**唯一出口**，别在别处再写 20/60 之类的字面量。
        /// </summary>
        public static int GetPlainGarrisonLimit()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                int tier = pc != null ? pc.Tier : 1;
                if (tier < 1) tier = 1;
                // 维护者定：**每两级升一档** ⇒ 1~2 级 20 / 3~4 级 40 / 5 级+ 60（护民队自动取它的一半 10/20/30）
                int step = (tier + 1) / 2;              // 1..2 → 1；3..4 → 2；5.. → 3
                int limit = step * PlainVillageGarrisonPerTier;
                if (limit < PlainVillageGarrisonBaseLimit) limit = PlainVillageGarrisonBaseLimit;
                if (limit > PlainVillageGarrisonMaxLimit) limit = PlainVillageGarrisonMaxLimit;
                return limit;
            }
            catch { return PlainVillageGarrisonBaseLimit; }
        }

        /// <summary>驻军部队显示名（玩家可见）</summary>
        private const string GarrisonDisplayName = "村庄驻军";

        /// <summary>已经报过「一个原生头人都没有 ⇒ 驻军不长兵」的村（每村每会话一次，防每日刷屏）</summary>
        private static readonly HashSet<string> _noNotableLogged = new HashSet<string>();

        // ══════════════════════ 判据 ══════════════════════

        /// <summary>这座村**该有**普通驻军吗（= 我的村 + 不是荣军院 + 不是骑士领）。</summary>
        public static bool ShouldHavePlainGarrison(Settlement s)
        {
            if (s == null || s.Village == null) return false;
            try
            {
                if (!VillageAllegianceManager.IsPlayerControlledVillage(s)) return false;
                if (MeritHallManager.IsMeritHall(s)) return false;
                if (VassalClanManager.FindEstateByVillage(s.StringId) != null) return false;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：判据异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        /// <summary>这支部队是不是某座普通玩家村的驻军（**唯一识别口径**：自定义部队 + 老家就是这座村 + 显示名是「村庄驻军」）。</summary>
        public static bool IsPlainVillageGarrison(MobileParty mp, Settlement s)
        {
            if (mp == null || s == null) return false;
            try
            {
                if (!mp.IsCustomParty) return false;
                if (!ReferenceEquals(mp.HomeSettlement, s)) return false;
                // ⛔ 只认**我们自己命名的**那支：原生任务队伍也是 `CustomPartyComponent`，也把
                //   `HomeSettlement` 挂到任务村 ⇒ 光看「自定义队 + 老家」会把它当成村驻军。
                //   实测：牧场任务的牧民队被 `RunDaily` 当旧驻军撤掉，任务当场失败。
                if (!HasPlainGarrisonMark(mp)) return false;
                // ⭐ **排除护民队** —— 普通村现在也有护民队，它同样是「自定义队 + 老家是这座村」，
                //   不排除就会被当成村驻军（与 `IsHallGarrison` 排除护民队同一先例）。
                //   ⚠️ 粮草豁免那边**单独**给护民队留了一条（`MeritMobilePartyFoodConsumptionModel` ⑦），
                //     别因为这里的排除就让它被饿死。
                if (MeritHallEscortService.HasEscortMark(mp)) return false;
                return ShouldHavePlainGarrison(s);
            }
            catch { return false; }
        }

        /// <summary>
        /// 这支部队是不是**我们建的**普通村驻军（正标记 = 建队时写死的显示名 `村庄驻军`）。
        ///
        /// ⚠️【为什么光靠 `IsCustomParty + HomeSettlement` 不够】原生任务队伍同样用
        ///   `CustomPartyComponent.CreateCustomPartyWithTroopRoster(...)`，并把 `HomeSettlement`
        ///   指向任务村（牧场任务 `LandlordNeedsAccessToVillageCommonsIssueBehavior.cs:722`、
        ///   驱赶逃兵、黑帮武器、商队护送、走私等 7 处）⇒ 与本类锚点完全重合。
        ///   实测（`rgl_log_24068` 20:05:22→20:05:30）：牧场任务的牧民队被
        ///   `RunDaily` 当旧驻军 `DestroyPartyAction` 掉，原生 `OnMobilePartyDestroyed`
        ///   立刻 `CompleteQuestWithFail()` ⇒ 玩家看到「村民队伍出现后突然失败消失」。
        ///   ⇒ 识别必须带**只有我们会写的**特征：显示名（建队时就写死，老档一样有）。
        /// </summary>
        private static bool HasPlainGarrisonMark(MobileParty mp)
        {
            try
            {
                // ⚠️ 读**组件自己的名字**，不读 `mp.Name`：后者优先返回 `Party.CustomName`（别人可能改过），
                //   而建队时写进 `CustomPartyComponent._name` 的那个才是我们的正标记。
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                TextObject n = cc != null ? cc.Name : null;
                if (n == null) return false;
                return string.Equals(n.ToString(), GarrisonDisplayName, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        public static MobileParty GetGarrison(Settlement s)
        {
            if (s == null) return null;
            try
            {
                for (int i = 0; i < MobileParty.All.Count; i++)
                {
                    MobileParty mp = MobileParty.All[i];
                    if (mp == null || !mp.IsActive) continue;
                    if (!mp.IsCustomParty) continue;
                    if (!ReferenceEquals(mp.HomeSettlement, s)) continue;
                    // ⛔⛔ 必须排除护民队：普通村里「自定义队 + 老家是这座村」的有**两支**
                    //   （驻军 + 护民队），而护民队由日流程**自动**建、通常比驻军**先存在**
                    //   ⇒ 裸判会把它当驻军返回：
                    //     · 「管理村庄驻军」打开的是护民队界面（玩家实测报的现象）；
                    //     · `RunDaily` 的"该撤驻军了"分支还会把护民队 `DestroyPartyAction` 掉。
                    //   ⚠️ 识别口径与 `IsPlainVillageGarrison` 保持一致（同一先例：`IsHallGarrison` 排除护民队）。
                    if (MeritHallEscortService.HasEscortMark(mp)) continue;
                    // ⛔ 同理排除**原生任务队伍**（牧场任务的牧民队等）：它们的 `HomeSettlement` 也挂在任务村，
                    //   而本方法正是 `RunDaily`「该撤驻军了」分支的取数口 ⇒ 会被整支撤掉、任务当场失败。
                    if (!HasPlainGarrisonMark(mp)) continue;
                    return mp;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄驻军：查询驻军异常", ex); }
            return null;
        }

        public static int CountGarrison(Settlement s)
        {
            MobileParty mp = GetGarrison(s);
            try { return mp != null ? mp.MemberRoster.TotalManCount : 0; } catch { return 0; }
        }

        /// <summary>
        /// **供 `MeritPartySizeLimitModel` 用**：是普通村驻军 ⇒ 返回它的上限（&gt;0）；否则返回 0（= 不归我管）。
        /// ⚠️ 「返回 0 = 不是我」的约定与荣军院 `GetGarrisonPartySizeLimit` / 骑士领那支**完全一致**，别改成返回负数。
        /// ⚠️ **热路径**（游戏里每支自定义部队都可能被问到）⇒ 只做 O(1) 判定，⛔ 不许遍历 `MobileParty.All`
        ///   （所以这里用 `mp.HomeSettlement` 直接查表，而不是 `GetGarrison`）。
        /// ⚠️ ** 晚·十四 补的**：在此之前本类**没登记上限** ⇒ 这支 50 人的部队在原生眼里
        ///   上限只有 20 上下（`MeritPartySizeLimitModel` 一路 `return result`），等于"硬补到 50、上限却写 20"。
        ///   维护者点名「为什么没有管理的菜单栏位」时一起修的 —— 光开入口不够，上限不登记就等于是假的。
        /// </summary>
        public static int GetPlainGarrisonPartySizeLimit(MobileParty mp)
        {
            if (mp == null) return 0;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return 0;
                Settlement home = mp.HomeSettlement;
                if (home == null || home.Village == null) return 0;
                return ShouldHavePlainGarrison(home) ? GetPlainGarrisonLimit() : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 打开**原生部队管理界面**（与荣军院 / 骑士领驻军同一套入口：`PartyScreenHelper.OpenScreenAsManageTroops`）。
        /// 首次进入会顺手把驻军建起来，之后再来就是纯管理。
        /// ⭐ 人数上限由 `MeritPartySizeLimitModel` → `GetPlainGarrisonPartySizeLimit` 提供
        ///   = `GetPlainGarrisonLimit()`（每两级一档 20/40/60）⇒ 玩家能换兵种、能取兵，但**怎么放都不超过当前档位**。
        /// ⚠️ 每日维护仍会把人数补到 50（`DailyTick`）：你取走的兵，第二天村里会自己补回来 —— 这是
        ///   「村里自筹守备」的语义，⛔ 不是 bug；若要改成"取走后不再自动补"，得先定一个状态存哪里。
        /// </summary>
        public static bool OpenManageScreen(Settlement s)
        {
            try
            {
                MobileParty party = EnsureGarrison(s);
                if (party == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("村庄驻军建立失败，详见运行日志。"));
                    return false;
                }
                MeritDebug.Log(LogTag, string.Format("[村庄驻军] 打开管理界面：{0}（{1} 人 / 上限 {2}）",
                    party.StringId, party.MemberRoster != null ? party.MemberRoster.TotalManCount : 0,
                    GetPlainGarrisonLimit()));
                PartyScreenHelper.OpenScreenAsManageTroops(party);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：打开管理界面异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        // ══════════════════════ 建立 / 撤销 ══════════════════════

        /// <summary>确保这座村有驻军部队（幂等）。返回部队（失败为 null）。</summary>
        public static MobileParty EnsureGarrison(Settlement s)
        {
            try
            {
                if (!ShouldHavePlainGarrison(s)) return null;

                MobileParty exist = GetGarrison(s);
                if (exist != null) return exist;

                Clan ownerClan = Clan.PlayerClan;
                Hero owner = Hero.MainHero;
                if (ownerClan == null || ownerClan.Leader == null || owner == null)
                {
                    MeritDebug.Log(LogTag, "无法建驻军：玩家家族/主角为空");
                    return null;
                }

                MobileParty party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    s.GatePosition,
                    0f,
                    s,
                    new TextObject(GarrisonDisplayName),
                    ownerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    owner);

                if (party == null)
                {
                    MeritModSubModule.LogError("VillageGarrisonService.EnsureGarrison：CreateCustomParty 返回 null",
                        new InvalidOperationException("CustomPartyComponent.CreateCustomPartyWithTroopRoster returned null"));
                    return null;
                }

                // 原地不动四步（与荣军院/骑士领驻军同款，逐项独立 try）
                try { party.Ai.DisableAi(); } catch (Exception e) { MeritDebug.Log(LogTag, "禁用AI失败：" + e.Message); }
                try { party.Aggressiveness = 0f; } catch { }
                try { party.DesiredAiNavigationType = MobileParty.NavigationType.None; } catch { }
                try { EnterSettlementAction.ApplyForParty(party, s); } catch (Exception e) { MeritDebug.Log(LogTag, "驻军进村失败：" + e.Message); }

                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[村庄驻军] 已建立：{0}｜编制上限 {1}｜部队 {2}",
                    SafeName(s), GetPlainGarrisonLimit(), party.StringId));
                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：建立驻军异常（" + SafeName(s) + "）", ex);
                return null;
            }
        }

        /// <summary>撤掉这座村的普通驻军（转成荣军院/骑士领、或不再是玩家的村时调用）。</summary>
        /// <summary>
        /// ⭐⭐ **村庄改造为荣军院时，把普通村驻军的兵转移过去**（数据安全修复）。
        ///
        /// 【为什么必须有它】实测日志（village_N3_2）：
        ///   `14:20:24 ★已改造★` → `14:23:59 [村庄驻军] 已撤销：军事学院` → `14:24:19 已建立荣军院驻军（0 种）`
        ///   改造后 `RunDaily` 发现 `ShouldHavePlainGarrison` 变 false ⇒ 直接 `DestroyPartyAction` 掉旧队，
        ///   **里面的兵跟着一起没了**；而荣军院驻军是玩家点管理界面时才新建的空队
        ///   ⇒ 玩家看到的就是「升级荣军院后驻军清空」。
        ///
        /// ⛔ 铁律：**只有在兵真的搬过去之后才销毁旧队**；荣军院驻军建不出来就**原样保留旧队**（宁可不合，绝不丢兵）。
        /// ⭐ 搬走的那部分必须**逐项从旧队扣减**：本方法会被 `RunDaily` 每天重试（「已是荣军院却还有普通村驻军」
        ///   这个条件在迁移完成前一直成立），不扣减就会把同一批兵反复复制过去。
        /// ⭐ **一次性全搬、不按上限截断**：荣军院驻军与普通村驻军是**升级关系，一个村只能留一种**
        ///   ⇒ 截断会留下"旧队销毁不掉"的共存态。超编交给次日 `TrimToLimit`（上限是真天花板）。
        /// </summary>
        public static int MigrateToHall(Settlement s)
        {
            try
            {
                if (s == null) return 0;
                MobileParty old = GetGarrison(s);
                if (old == null) return 0;

                int men = 0;
                try { men = old.MemberRoster != null ? old.MemberRoster.TotalManCount : 0; } catch { }

                if (men <= 0)
                {
                    try { DestroyPartyAction.Apply(null, old); }
                    catch (Exception dex) { MeritModSubModule.LogError("驻军迁移：销毁空旧队异常", dex); }
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "[村庄驻军] 荣军院迁移：{0} 的旧驻军是空队 ⇒ 直接撤编（无损失）", SafeName(s)));
                    return 0;
                }

                MobileParty hall = MeritHallGarrisonService.EnsureGarrison(s);
                if (hall == null || ReferenceEquals(hall, old))
                {
                    // ⛔ 建不出荣军院驻军 ⇒ **绝不销毁旧队**，把兵留在原处
                    MeritModSubModule.LogError("村庄驻军：荣军院驻军建不出来，旧驻军已保留（兵不会丢）",
                        new InvalidOperationException("hall garrison is null or same as old"));
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "[村庄驻军] ★驻军未迁移★ {0}：荣军院驻军建不出来 ⇒ 旧驻军原样保留（{1} 人还在旧队里，把这条日志发我）",
                        SafeName(s), men));
                    return 0;
                }

                // 先把旧名册读出来（不能边读边写同一个集合）
                var troops = new List<KeyValuePair<CharacterObject, int>>();
                try
                {
                    foreach (TroopRosterElement e in old.MemberRoster.GetTroopRoster())
                    {
                        if (e.Character == null || e.Number <= 0) continue;
                        troops.Add(new KeyValuePair<CharacterObject, int>(e.Character, e.Number));
                    }
                }
                catch (Exception rex) { MeritModSubModule.LogError("驻军迁移：读取旧名册异常", rex); }

                // ⭐ **一次性全搬，不按上限截断**：上限约束的是"每天补员"，不是"改造时的一次性搬迁"。
                //   截断会把超编兵留在旧队 ⇒ 旧队销毁不掉 ⇒ **一个村同时有两支驻军**（违反"升级后只留一种"）。
                //   实测不会真的超编：普通村编制 20/40/60，荣军院 1 级就是 100；真超了由次日 `TrimToLimit` 处理。
                int moved = 0, failed = 0;
                foreach (KeyValuePair<CharacterObject, int> kv in troops)
                {
                    int take = kv.Value;
                    try
                    {
                        hall.MemberRoster.AddToCounts(kv.Key, take);
                        moved += take;
                        // ⭐ 搬走的必须**从旧队扣掉** —— 不扣的话旧队人数一直不变，
                        //   而 `RunDaily` 每天都会对「已是荣军院、却还有普通村驻军」的村再调一次
                        //   本方法 ⇒ 同一批兵被反复复制荣军院驻军（实测一支 39 人的旧驻军
                        //   连续多天被搬，驻军因此涨到远超编制）。
                        //   ⚠️ 用 `AddToCounts` 负数（= 减员）：兵员闸门对减员是放行的，不会误拦。
                        //   ⚠️ 扣减失败只记错误、不回滚新队（宁可多一份，也不能把兵弄丢）。
                        try { old.MemberRoster.AddToCounts(kv.Key, -take); }
                        catch (Exception dex) { MeritModSubModule.LogError("驻军迁移：从旧队扣减异常", dex); }
                    }
                    catch (Exception aex)
                    {
                        MeritModSubModule.LogError("驻军迁移：写入荣军院驻军异常", aex);
                        failed += take;
                    }
                }

                // 只有**真的搬走了**才销毁旧队
                int left = 0;
                try { left = old.MemberRoster != null ? old.MemberRoster.TotalManCount : 0; } catch { }
                if (left <= 0)
                {
                    try { DestroyPartyAction.Apply(null, old); }
                    catch (Exception dex) { MeritModSubModule.LogError("驻军迁移：销毁旧队异常", dex); }
                }

                int limit = 0;
                try { limit = MeritHallGarrisonService.GetGarrisonPartySizeLimit(hall); } catch { }
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[村庄驻军] ★驻军已随改造转移★ {0} ⇒ 荣军院驻军：{1} 人（改造后上限 {2}）{3}",
                    SafeName(s), moved, limit,
                    failed > 0 ? string.Format("，⚠️ {0} 人写入失败仍留在旧队", failed) : ""));
                return moved;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VillageGarrisonService.MigrateToHall异常", ex);
                return 0;
            }
        }

        public static bool RemoveGarrison(Settlement s, string reason)
        {
            try
            {
                MobileParty mp = GetGarrison(s);
                if (mp == null) return false;
                DestroyPartyAction.Apply(null, mp);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[村庄驻军] 已撤销：{0}（原因：{1}）", SafeName(s), reason ?? "?"));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：撤销驻军异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        // ══════════════════════ 每日维护 ══════════════════════

        /// <summary>
        /// 每天一次：给该有的村补驻军、**按原生头人数量增长**、按头人练兵；不该有的村撤掉。
        /// 日志只在**数量变化/建撤**时打。由 `MeritCampaignBehavior.OnDailyTick` 调。
        /// </summary>
        public static void DailyTick()
        {
            RunDaily(true);
        }

        /// <summary>
        /// **读档入口**（⭐  驻军成长改造时新加）：只做「建 / 撤 / 超编裁减」，⛔ **不增长、不练兵**。
        ///
        /// 【为什么必须分成两条路】原实现是"补到上限"（幂等），读档跑几遍结果一样；
        ///   改成**每天增长**以后"跑一遍就长一批" ⇒ 玩家反复读档等于刷兵。
        ///   ⇒ 读档路径只做幂等动作，增长与练兵只走每日 tick。
        /// </summary>
        public static void DailyTickOnLoad()
        {
            RunDaily(false);
        }

        private static void RunDaily(bool grow)
        {
            try
            {
                int ensured = 0, filled = 0, removed = 0, trimmed = 0;

                for (int i = 0; i < Settlement.All.Count; i++)
                {
                    Settlement s = Settlement.All[i];
                    if (s == null || s.Village == null) continue;

                    bool should = ShouldHavePlainGarrison(s);

                    if (!should)
                    {
                        // 只在"有我们的驻军却已经不该有"时撤（别误撤荣军院/骑士领的部队）
                        MobileParty stale = GetGarrison(s);
                        if (stale != null && stale.IsCustomParty && ReferenceEquals(stale.HomeSettlement, s))
                        {
                            // ⭐ 这村已经变成**荣军院** ⇒ 先把兵迁到荣军院驻军再撤；
                            //   迁移不动（建不出新队）⇒ **绝不 Destroy**，兵留在旧队里比丢掉强。
                            bool isHall = false;
                            try { isHall = MeritHallManager.IsMeritHall(s); } catch { }
                            if (isHall)
                            {
                                int before = 0;
                                try { before = stale.MemberRoster != null ? stale.MemberRoster.TotalManCount : 0; } catch { }
                                int migrated = MigrateToHall(s);       // 内部只在搬空后才销毁旧队
                                if (migrated > 0 || before <= 0) removed++;
                                // migrated == 0 且 before > 0 ⇒ 迁移失败，旧队保留，下一轮再试
                                continue;
                            }

                            int staleMen = 0;
                            try { staleMen = stale.MemberRoster != null ? stale.MemberRoster.TotalManCount : 0; } catch { }
                            string staleInfo = SafePartyName(stale) + "(" + SafeText(stale.StringId) + "，" + staleMen + " 人)";
                            DestroyPartyAction.Apply(null, stale);
                            removed++;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "[村庄驻军] 已撤销：{0}（该村已是荣军院/骑士领，或不再是你的村）｜撤掉的是 {1}", SafeName(s), staleInfo));
                        }
                        continue;
                    }

                    MobileParty mp = EnsureGarrison(s);
                    if (mp == null) continue;
                    if (CountGarrison(s) <= 0) ensured++;

                    // ⭐ （驻军成长改造 G 批）：不再"一次刷满"，改成
                    //   **每天按原生头人数量增长 + 头人练兵**（见 `GrowAndDrillDaily`）。
                    //   ⚠️ `grow == false`（读档路径）⇒ 整块跳过，只留下面的超编裁减。
                    if (grow)
                    {
                        int add = GrowAndDrillDaily(s, mp);
                        if (add > 0) filled++;
                    }

                    // ⭐  晚·十四：编制上限改成"按家族等级"以后，可能出现"人数已超上限"
                    //   （数值下调 / 家族等级下降）⇒ 这里裁到上限，走永久日志留证据。
                    int cut = TrimToLimit(mp);
                    if (cut > 0) trimmed++;
                }

                if (ensured > 0 || filled > 0 || removed > 0 || trimmed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[村庄驻军] 每日维护：新建 {0} 支｜补员 {1} 支｜撤销 {2} 支｜超编裁减 {3} 支｜当前编制上限 {4}（家族 {5} 级）",
                        ensured, filled, removed, trimmed, GetPlainGarrisonLimit(),
                        Clan.PlayerClan != null ? Clan.PlayerClan.Tier : -1));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VillageGarrisonService.DailyTick异常", ex);
            }
        }

        /// <summary>
        /// ⭐ （驻军成长改造 G）把 `FillToLimit`（一次刷满）换成**每日增长 + 练兵**。
        /// 待办口径（`内部交接记录` §3.4 / `村庄驻军.md` §9 那六条）：
        ///
        /// | 条 | 口径 |
        /// |---|---|
        /// | G-① | 不再一次刷满 ⇒ 每天只涨一点；上限仍是 `GetPlainGarrisonLimit()`（⛔ 编制规则不跟荣军院/骑士领统一） |
        /// | G-② | 每天增长人数 = **该村原生头人数 × `RecruitPerNotableDaily`**；**没有头人就一个兵都不涨**（刻意） |
        /// | G-③ | 兵种 = **头人 `VolunteerTypes` 那条线的一级兵**（⛔ 不再用文化基础兵，只有兜底时才退） |
        /// | G-④ | 只发初级兵，靠 `MeritHallTroopTraining.TrainParty`（每人 500 经验/天）自己练上去 |
        ///
        /// 返回本次增长了多少人（0 = 没长）。
        /// ⚠️ **只允许每日 tick 调用**；读档路径传 `grow=false` ⇒ 不进来（否则反复读档 = 刷兵）。
        /// </summary>
        private static int GrowAndDrillDaily(Settlement s, MobileParty mp)
        {
            try
            {
                if (s == null || mp == null || mp.MemberRoster == null) return 0;

                List<Hero> notables = GarrisonLocalRecruitService.GetVillageNotables(s);

                // ── ① 练兵：头人每天带经验（与荣军院贵族头人**同一条出口**、同 500 经验/人）──
                //    ⚠️ 刻意排在增长**之前**：先让现有的兵涨经验，再把新兵补进来
                //      ⇒ 当天补进来的新兵当天没有经验，"初级兵慢慢升"这句话才成立。
                if (notables.Count > 0)
                {
                    int pool = notables.Count * MeritHallTroopTraining.XpPerNobleDaily;
                    int upgraded = MeritHallTroopTraining.TrainParty(mp, s.StringId, pool, s);
                    if (upgraded > 0)
                    {
                        MeritDebug.Log("练兵", string.Format(
                            "[练兵] {0}（普通村驻军）：头人 {1} 人 → {2} 经验｜升级 {3} 人",
                            SafeName(s), notables.Count, pool, upgraded));
                    }
                }

                // ── ② 增长：每天只来"头人数"这么几个 ──
                int limit = GetPlainGarrisonLimit();
                int have = 0;
                try { have = mp.MemberRoster.TotalManCount; } catch { return 0; }
                int room = limit - have;
                if (room <= 0) return 0;                     // 已满 ⇒ 不涨（也不打日志）

                int n = notables.Count * GarrisonLocalRecruitService.RecruitPerNotableDaily;
                if (n <= 0)
                {
                    // ⚠️ 没有头人 ⇒ 驻军**不会自己长**。这是刻意的（兵源来自村里的头人），
                    //    但要留永久日志，否则玩家只会觉得"驻军坏了"。每村每会话只报一次。
                    if (_noNotableLogged.Add(s.StringId))
                    {
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "[村庄驻军] {0} 一个原生头人都没有 ⇒ 驻军不会自己长兵（刻意的，不是漏补）",
                            SafeName(s)));
                    }
                    return 0;
                }
                if (n > room) n = room;

                CharacterObject troop = GarrisonLocalRecruitService.PickPlainVillageTroop(s, notables);
                if (troop == null)
                {
                    MeritDebug.Log(LogTag, "增长跳过：取不到兵源（" + SafeName(s) + "）");
                    return 0;
                }

                mp.MemberRoster.AddToCounts(troop, n);
                // ⭐ 无损修：增长必须当场落账，否则下一次读档/每日对账会把差额
                //   当"驻军产出"新建档案（玩家看到"驻军一直爆虚空新兵"）。
                //   来源文案沿用现有的"（驻军产出）"，不改玩家可见文字。
                try
                {
                    MeritDataManager.AddTroops(troop.StringId, n, s.StringId,
                        string.Format("{0}（驻军产出）", SafeName(s)), MeritDataManager.GetCurrentDay());
                }
                catch (Exception lex) { MeritModSubModule.LogError("村庄驻军：增长落账异常", lex); }
                MeritDebug.Log(LogTag, string.Format(
                    "[村庄驻军] {0} 今日增长 {1} 人（头人 {2} 人 × {3}｜{4}｜{5} → {6}/{7} 人）",
                    SafeName(s), n, notables.Count, GarrisonLocalRecruitService.RecruitPerNotableDaily,
                    troop.Name, have, have + n, limit));
                return n;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：每日增长/练兵异常", ex);
                return 0;
            }
        }

        /// <summary>
        /// 人数**超过**当前编制上限时裁到上限。
        /// ⚠️ 唯一实现在 `GarrisonLocalRecruitService.TrimToLimit`（荣军院 / 骑士领 / 普通村三处共用）
        ///   ⇒ ⛔ 别在这里再写一份实现（两套裁减 = 两套口径）。
        /// </summary>
        private static int TrimToLimit(MobileParty mp)
        {
            return GarrisonLocalRecruitService.TrimToLimit(mp, GetPlainGarrisonLimit(), LogTag);
        }

        // ══════════════════════ 读档诊断（纯只读） ══════════════════════

        /// <summary>
        /// 【读档诊断】维护者  报：「昨天改完驻军后，加载存档时会新建驻军，以前的士兵被丢掉」。
        ///
        /// ⚠️ **先说清已知证据**： 那次读档的日志里，`[村庄驻军]` 的
        ///   「每日维护」汇总行 / `已撤销` / `超编裁减` **一条都没有** ⇒ 本类当时**没动过任何驻军**。
        /// ⚠️ 但有一条路**日志照不见**，而且它正好能造出那个现象：
        ///   本类的识别口径是 `ReferenceEquals(mp.HomeSettlement, s)`（**引用相等**）。
        ///   一旦读档后某支驻军的 `HomeSettlement` 指不回那座村：
        ///     ① 每日维护/管理界面以为"这村没驻军" ⇒ `EnsureGarrison` **新建一支空的**；
        ///     ② 老那支变成**孤儿队** —— 兵还在它里面，但没有任何一类驻军认它 ⇒ 界面上就是"老兵不见了"。
        ///   ⇒ 本方法把所有「老家是村」的自定义部队逐支归类，**孤儿队一眼现形**。
        ///
        /// ⛔ **纯只读**：不改状态、不建也不撤。⛔ 不进热路径（只在 `OnGameLoaded` 调一次）。
        /// </summary>
        /// <summary>
        /// **读档瞬间快照（维护之前）** —— 纯只读，回答「老部队到底有没有被读回来」这个唯一的问题。
        ///
        /// ⚠️ 为什么必须放在 `DailyTickOnLoad()` **之前**：`DiagnoseOnLoad` 跑在维护之后，
        ///   那时本类当天新建的驻军已经进了 `MobileParty.All` ⇒ 新旧混在一起，数字永远说不清。
        ///   这里数的是**引擎刚把存档装完、我们一行代码都还没动**的那一刻。
        /// 判读：
        ///   · `quest_party_template_*` ≈ 0 且编号区间为空 ⇒ 老部队**根本没进游戏**（存档侧 / 读档侧）；
        ///   · 数量可观、编号跨大区间 ⇒ 老部队**在**，问题只在我们的识别口径。
        /// </summary>
        /// <summary>**存档前快照**（`CampaignEvents.OnBeforeSaveEvent`）：回答"存的那一刻老部队还在不在"。</summary>
        public static void SnapshotPartiesBeforeSave()
        {
            SnapshotParties("★存档前快照★（即将写入存档）", true);
        }

        public static void SnapshotPartiesBeforeMaintain()
        {
            SnapshotParties("★读档瞬间快照★（维护之前）", true);
        }

        /// <summary>公共实现：数 `quest_party_template_*` 与自定义部队，判"老部队在不在"。</summary>
        private static void SnapshotParties(string phase, bool verbose)
        {
            try
            {
                int total = 0, quest = 0, custom = 0, homeOk = 0, homeNull = 0;
                long min = long.MaxValue, max = long.MinValue;
                try { total = MobileParty.All.Count; } catch { }

                for (int i = 0; i < total; i++)
                {
                    MobileParty mp = null;
                    try { mp = MobileParty.All[i]; } catch { continue; }
                    if (mp == null) continue;

                    string id = null;
                    try { id = mp.StringId; } catch { }
                    if (!string.IsNullOrEmpty(id) && id.StartsWith("quest_party_template", StringComparison.Ordinal))
                    {
                        quest++;
                        int us = id.LastIndexOf('_');
                        long num;
                        if (us > 0 && long.TryParse(id.Substring(us + 1), out num))
                        {
                            if (num < min) min = num;
                            if (num > max) max = num;
                        }
                    }

                    bool isCustom = false;
                    try { isCustom = mp.IsCustomParty; } catch { }
                    if (isCustom) custom++;

                    Settlement h = null;
                    try { h = mp.HomeSettlement; } catch { }
                    if (h != null) homeOk++; else homeNull++;
                }

                MeritModSubModule.LogInfo(string.Format(
                    "[村庄驻军] " + phase + "：部队总数 {0}｜quest_party_template_* {1} 支（编号 {2} ~ {3}）｜IsCustomParty {4} 支｜HomeSettlement 非空 {5} / 为空 {6}",
                    total, quest,
                    quest > 0 ? min.ToString() : "-", quest > 0 ? max.ToString() : "-",
                    custom, homeOk, homeNull));
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄驻军：读档瞬间快照异常", ex); }
        }

        public static void DiagnoseOnLoad()
        {
            // ⭐ 全字段快照版：上一版只统计「老家是村」的自定义部队（`home == null` 直接
            //   `continue`），于是「读档后荣军院驻军 0 支 + 未被认领 0 支」两种可能都解释得通，等于没量到东西。
            //   现在改成：**所有** `IsCustomParty` 的部队都进统计，并按「老家为空 / 老家不是村 / 认领成功 / 未被认领」
            //   四类分开；未被认领与异常族逐支打出 `StringId｜队名｜老家｜兵数｜组件类型｜active`。
            //   ⇒ 下一次读档就能一刀切开两种可能：
            //      ① 老部队**根本不在**（自定义部队总数 == 本类当天新建的支数）
            //      ② 老部队**在但认不出**（出现「老家为空」/「未被认领」且兵数 > 0）
            //   ⛔ 仍然纯只读：不改状态、不建不撤、不进热路径（只在 `OnGameLoaded` 调一次）。
            try
            {
                int hall = 0, patrol = 0, estate = 0, plain = 0, convoy = 0, delivery = 0;
                int orphan = 0, homeNull = 0, homeNotVillage = 0, custom = 0, totalParties = 0;
                int questParties = 0;
                long questMin = long.MaxValue, questMax = long.MinValue;
                var detail = new List<string>();
                var kindOf = new Dictionary<string, int>(StringComparer.Ordinal);
                int shown = 0;

                try { totalParties = MobileParty.All.Count; } catch { }

                for (int i = 0; i < totalParties; i++)
                {
                    MobileParty mp = null;
                    try { mp = MobileParty.All[i]; } catch { continue; }
                    if (mp == null) continue;

                    // ⭐ 决定性指标（不受 `HomeSettlement` 影响）：我们所有自建部队的 id 都以
                    //   `quest_party_template_` 开头（原生 `CreateCustomPartyWithTroopRoster` 硬编码那个前缀 +
                    //   `FindNextUniqueStringId` 加的唯一后缀）。⇒ 数它就能直接回答"老部队到底在不在"：
                    //     · 读档后数量 ≈ 本次新建数 ⇒ 老部队**没被读回来**（存档侧问题）
                    //     · 数量远超新建数、且编号跨很大区间 ⇒ 老部队**在**，只是我们认不出（识别口径问题）
                    string pid = null;
                    try { pid = mp.StringId; } catch { }
                    if (!string.IsNullOrEmpty(pid) && pid.StartsWith("quest_party_template", StringComparison.Ordinal))
                    {
                        questParties++;
                        int us = pid.LastIndexOf('_');
                        long num;
                        if (us > 0 && long.TryParse(pid.Substring(us + 1), out num))
                        {
                            if (num < questMin) questMin = num;
                            if (num > questMax) questMax = num;
                        }
                    }

                    bool isCustom = false;
                    try { isCustom = mp.IsCustomParty; } catch { }
                    if (!isCustom) continue;
                    custom++;

                    Settlement home = null;
                    try { home = mp.HomeSettlement; } catch { }

                    int men = 0;
                    try { men = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0; } catch { }
                    string comp = "?";
                    try { comp = mp.PartyComponent != null ? mp.PartyComponent.GetType().Name : "null"; } catch { }
                    bool active = false;
                    try { active = mp.IsActive; } catch { }

                    string kind;
                    if (home == null)
                    {
                        homeNull++;
                        kind = "★老家为空★";
                    }
                    else if (home.Village == null)
                    {
                        homeNotVillage++;
                        kind = "★老家不是村★";
                    }
                    else
                    {
                        kind = null;
                        try
                        {
                            if (MeritHallEscortService.HasEscortMark(mp)) { kind = "护民队"; patrol++; }
                            else if (MeritConvoyService.HasConvoyMark(mp)) { kind = "押送车队"; convoy++; }
                            else if (MeritTroopDeliveryService.HasDeliveryMark(mp)) { kind = "送兵队"; delivery++; }
                            else if (VassalClanManager.FindEstateByVillage(home.StringId) != null) { kind = "骑士领驻军"; estate++; }
                            else if (MeritHallManager.IsMeritHall(home)) { kind = "荣军院驻军"; hall++; }
                            else if (ShouldHavePlainGarrison(home)) { kind = "普通村驻军"; plain++; }
                        }
                        catch { kind = null; }
                        if (kind == null) { orphan++; kind = "★未被认领★"; }
                    }

                    int seen;
                    if (kindOf.TryGetValue(kind, out seen)) kindOf[kind] = seen + men;
                    else kindOf[kind] = men;

                    bool abnormal = kind.StartsWith("★", StringComparison.Ordinal);
                    if (abnormal && shown < 16)
                    {
                        shown++;
                        detail.Add(string.Format("｜{0}｜{1}｜老家={2}（村={3}）｜{4} 人｜组件={5}｜active={6}",
                            SafeText(mp.StringId),
                            SafePartyName(mp),
                            home != null ? SafeName(home) : "null",
                            home != null && home.Village != null ? "是" : "否",
                            men, SafeText(comp), active));
                    }
                }

                MeritModSubModule.LogInfo(string.Format(
                    "[村庄驻军] 读档诊断：自定义部队 {0} 支（荣军院 {1}｜护民队 {2}｜骑士领 {3}｜普通村 {4}｜押送 {5}｜送兵 {6}｜★未被认领 {7}★｜★老家为空 {8}★｜★老家不是村 {9}★）｜全会话部队总数 {10}",
                    custom, hall, patrol, estate, plain, convoy, delivery, orphan, homeNull, homeNotVillage, totalParties));
                MeritModSubModule.LogInfo(string.Format(
                    "[村庄驻军] ★决定性指标★ quest_party_template_* 部队 {0} 支（编号区间 {1} ~ {2}）—— 与本次新建数对照即可判定老部队在不在",
                    questParties,
                    questParties > 0 ? questMin.ToString() : "-",
                    questParties > 0 ? questMax.ToString() : "-"));

                if (detail.Count > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[村庄驻军] ★异常自定义部队逐支★ {0} 支（最多 16）：{1}    ← 出现在这里 = 部队还在但本类认不出（或老家为空）；不出现而总数等于本次新建数 = 老部队根本没被读回来",
                        detail.Count, string.Join("", detail.ToArray())));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄驻军：读档诊断异常", ex);
            }
        }

        private static string SafeText(string s) { return string.IsNullOrEmpty(s) ? "?" : s; }

        private static string SafePartyName(MobileParty mp)
        {
            try { if (mp != null && mp.Name != null) return mp.Name.ToString(); } catch { }
            return "（无名）";
        }
        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
