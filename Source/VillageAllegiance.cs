using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附】（维护者定案：「先按你说的做出来」）
    ///
    /// 【为什么必须自己记一张表】
    /// 原生**结构上不允许"单独占领一个村庄"** —— 已逐条核实（反编译 v1.4）：
    ///   · `Settlement.OwnerClan`（`Settlement.cs:490-508`）对村庄是 **只读派生**：
    ///       `if (Village != null) return Village.Bound.OwnerClan;` ⇒ 村庄的"主"永远是**它所属城镇**的主；
    ///   · `Village` 类里**根本没有 owner 字段**（`:36-47` 的 SaveableField 只有 `_villageState/_bound/_marketData`）；
    ///   · 连存档反序列化都写着 `if (clan != null && Town != null) Town.OwnerClan = clan;`（`Settlement.cs:1039-1043`）。
    ///   ⇒ 所以"我拥有这个村"只能是**我们自己的登记**，原生归属一行都不碰。
    ///
    /// 【红线（别再有人想走这两条路）】
    ///   · ⛔ **不调 `ChangeOwnerOfSettlementAction`**：它对村庄 100% 无效（改归属那句被
    ///     `settlement.IsFortification` 守住，村庄永远 false），**但它照样派发 `OnSettlementOwnerChanged`**，
    ///     而原生有 168 处监听 ⇒ 等于给一堆系统喂假事实，比不调更糟。
    ///   · ⛔ **不反射改 `Village.Bound`**：会打断贸易绑定 / 关税 / 巡逻缓存，且 `Village.MapFaction`
    ///     （`:124`，`=> Bound.MapFaction`，无判空）会跟着分裂。
    ///
    /// 【收益口径】
    ///   · 每日分成 = `(int)Village.Hearth × TaxBasePerHearth × TaxShareRatio` —— 与骑士领同一套"凭空口径"
    ///     （不是从原生税收里扣，见 `VassalEstateIncomeService` 的既有注释）。
    ///   · 村庄被劫掠/围攻（`VillageState != Normal`）⇒ 当日归零，与骑士领口径一致。
    ///
    /// 【 晚·六 · 维护者定案：只留一条路，而且必须真打】
    ///   · ⛔「要求归附（和平谈判）」这条路**整个取消**（菜单项已撤；`Mode = 0` 只留给旧档只读展示）。
    ///   · ✅「武力接管」= **走原版敌对行动那条路**：`BeHostileAction.ApplyEncounterHostileAction`（原生那个"敌对函数"，
    ///     内部含宣战与关系/犯罪后果）⇒ `PlayerEncounter.ForceRaid = true` ⇒ `GameMenu.SwitchToMenu("encounter")`
    ///     ⇒ **打架与劫掠全由原生跑**。村子**不在点击时登记**，而是等 `VillageStateChanged → Looted` 才落账
    ///     （`VillageCaptureBehavior`）—— 这就是"要有打架的过程"。
    ///   · ⚠️ 只认我们自己发起的那次（`NotePendingCapture` / `HasPendingCapture`，3 天过期、不存档）。
    [Serializable]
    public class VillageAllegianceRecord
    {
        /// <summary>村 `Settlement.StringId`（**主键**）</summary>
        public string VillageId { get; set; }

        /// <summary>宗主家族 id（= 玩家家族 `Clan.PlayerClan.StringId`）</summary>
        public string SuzerainClanId { get; set; }

        /// <summary>归附方式：0=要求归附（和平）｜1=武力接管（ 晚起 = 已与该村所属派系宣战）</summary>
        public int Mode { get; set; }

        /// <summary>归附日（战役天数）</summary>
        public int StartDay { get; set; }

        /// <summary>抽成比例（默认 0.2；改它只影响这一座村）</summary>
        public float TaxShareRatio { get; set; }

        /// <summary>是否允许在此征兵（P0 只记着，消费点留到征兵批次）</summary>
        public bool LevyOn { get; set; }

        /// <summary>经手人 Hero id（要求归附时那位村长；用于"他还在不在"）</summary>
        public string SourceHeroId { get; set; }

        /// <summary>村名快照（防改名/易主后认不出）</summary>
        public string VillageNameSnapshot { get; set; }

        /// <summary>累计已到手的分成（展示用，不是金库）</summary>
        public double TotalIncome { get; set; }

        /// <summary>上次结算的战役天数</summary>
        public int LastSettleDay { get; set; }

        /// <summary>旧档自愈：补默认值</summary>
        public void EnsureDefaults()
        {
            if (TaxShareRatio <= 0f) TaxShareRatio = VillageAllegianceManager.DefaultShareRatio;
            if (TaxShareRatio > 1f) TaxShareRatio = 1f;
        }
    }

    /// <summary>村庄归附：唯一入口 + 唯一判据出口 + 唯一结算出口。</summary>
    internal static class VillageAllegianceManager
    {
        /// <summary>日志标签（搜 `[归附村]`）</summary>
        public const string LogTag = "归附村";

        /// <summary>独立存档键（⛔ 不动 `Merit_Ver`）</summary>
        public const string SaveKey = "Merit_VillageAllegiance";

        /// <summary>全部归附记录（唯一真源）</summary>
        public static List<VillageAllegianceRecord> Records { get; private set; } = new List<VillageAllegianceRecord>();

        // ══════════════════════ 数值口径（改这里，别在调用点各写一份）══════════════════════

        /// <summary>每户每日基准（与骑士领 `VassalTaxBasePerHearth` 同量级）</summary>
        public const float TaxBasePerHearth = 2f;

        /// <summary>默认抽成比例</summary>
        public const float DefaultShareRatio = 0.2f;

        /// <summary>
        /// 归附方式常量。
        /// ⚠️ **`ModePeaceful`（0）已不再产生新值**： 晚·六 维护者定案取消「要求归附」这条路
        ///   （菜单项整个撤掉），但**旧档里可能还有 `Mode = 0` 的记录** ⇒ 常量保留、按旧记录只读展示用。
        /// ⛔ 别再写新的 0。
        /// </summary>
        public const int ModePeaceful = 0;

        /// <summary>归附方式：武力接管（现在唯一产生新值的方式）</summary>
        public const int ModeForced = 1;

        // ══════════════════════ 查询 ══════════════════════

        public static VillageAllegianceRecord FindByVillage(string villageId)
        {
            if (string.IsNullOrEmpty(villageId) || Records == null) return null;
            for (int i = 0; i < Records.Count; i++)
            {
                VillageAllegianceRecord r = Records[i];
                if (r != null && string.Equals(r.VillageId, villageId, StringComparison.Ordinal)) return r;
            }
            return null;
        }

        public static VillageAllegianceRecord FindByVillage(Settlement s)
        {
            if (s == null) return null;
            return FindByVillage(s.StringId);
        }

        /// <summary>⭐ 全项目"这是不是我的归附村"的**唯一判据**（别在调用点各写一份）。</summary>
        public static bool IsAllegiance(Settlement s)
        {
            return FindByVillage(s) != null;
        }

        /// <summary>归附记录里的村对象（读档后靠 id 反解）</summary>
        public static Settlement ResolveVillage(string villageId)
        {
            if (string.IsNullOrEmpty(villageId)) return null;
            try { return Settlement.Find(villageId); } catch { return null; }
        }

        public static int CountActive()
        {
            return Records != null ? Records.Count : 0;
        }

        /// <summary>
        /// ⭐ **"这座村是不是玩家可控的"唯一出口**。
        /// 覆盖两种：① 原生归玩家家族（`OwnerClan == PlayerClan`）② 已归附（本模块）。
        /// ⚠️ 荣军院的 4 处归属门、以及将来任何"玩家领地"判断，都必须调用它 ——
        ///   各写一份就会出现"改造能点、读档又被删"这种半死状态。
        /// </summary>
        public static bool IsPlayerControlledVillage(Settlement s)
        {
            if (s == null || !s.IsVillage) return false;
            if (IsAllegiance(s)) return true;
            try
            {
                Clan pc = Clan.PlayerClan;
                return pc != null && s.OwnerClan != null && s.OwnerClan == pc;
            }
            catch { return false; }
        }

        // ══════════════════════ 判据 ══════════════════════

        /// <summary>村里影响力最高的活名流（"村长"的现实对应物）</summary>
        public static Hero GetLeadingNotable(Settlement s)
        {
            try
            {
                if (s == null || s.Notables == null) return null;
                Hero best = null;
                float bestInfluence = -1f;
                for (int i = 0; i < s.Notables.Count; i++)
                {
                    Hero h = s.Notables[i];
                    if (h == null || !h.IsAlive) continue;
                    float inf = 0f;
                    // ⚠️ Hero 并没有 Influence（影响力是家族级的 Clan.Influence）⇒ 用 Hero.Power 当"村里最有分量"的排序键
                    try { inf = h.Power; } catch { }
                    if (inf > bestInfluence) { bestInfluence = inf; best = h; }
                }
                return best;
            }
            catch { return null; }
        }

        /// <summary>
        /// 能不能**武力接管**。
        ///
        /// ⭐  晚·六【维护者点破「菜单的要求归附没有取消」「武力接管没有打架的过程」】后的新口径：
        ///   · 「要求归附」这条路**整个取消**（菜单项已撤，和平谈判不再存在）；
        ///   · 「武力接管」= **走原版敌对行动那条路**（宣战 + 强制劫掠），打架与劫掠全由原生跑，
        ///     **打完之后**才记到我名下（落账在 `VillageCaptureBehavior`）。
        /// ⇒ 判据只剩"能不能动手"，不再有"能不能谈"：
        ///   ① 是村庄、还不是我的、玩家家族有效；
        ///   ② **不能是你方阵营的村**（原生同一判据：同阵营就没有敌对行动可做）；
        ///   ③ 村子必须 `VillageState == Normal`（正在被劫掠 / 已被劫掠的村，原生 raid 入口本身就不给开）；
        ///   ④ **必须身处村中**（原生敌对行动只能在村庄菜单里发起，`PlayerEncounter.Current != null`）。
        /// ⚠️ 只读、无副作用（菜单条件里会被频繁调）。
        /// </summary>
        public static bool CanForceTake(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage || s.Village == null) { reason = "只有村庄可以武力接管"; return false; }
            if (IsAllegiance(s)) { reason = "这座村庄已经在你的名下了"; return false; }
            if (Clan.PlayerClan == null) { reason = "玩家家族无效"; return false; }

            // ② 同阵营的村不用打（与原生 `village_hostile_action_raid_village_on_condition` 同一口径）
            bool sameFaction = false;
            try
            {
                sameFaction = s.MapFaction != null && Hero.MainHero != null
                    && ReferenceEquals(s.MapFaction, Hero.MainHero.MapFaction);
            }
            catch { }
            if (sameFaction) { reason = "这座村属于你方阵营，不需要动武"; return false; }

            // ③ 村子得是正常状态（被劫掠/正在被劫掠时原生不允许再动手）
            bool normal = true;
            try { normal = s.Village.VillageState == Village.VillageStates.Normal; } catch { }
            if (!normal) { reason = "这座村已经被劫掠（或正在被劫掠），等它恢复正常再来"; return false; }

            // ④ 得站在村里（原生「采取敌对行动」只在村庄菜单里出现）
            if (TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.Current == null)
            {
                reason = "必须身处村中才能动手";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 执行「武力接管」—— **不是登记，是开打**（ 晚·六 维护者定案）。
        ///
        /// 落地顺序**照抄原生** `VillageHostileActionCampaignBehavior.StartHostileAction`（`:738-755`）：
        ///   ① `BeHostileAction.ApplyEncounterHostileAction(PartyBase.MainParty, 村.Party)` —— **原生那个"敌对函数"**
        ///      （内部就含 `DeclareWarAction.ApplyByPlayerHostility` + 关系/犯罪/荣誉后果）；
        ///   ② `PlayerEncounter.Current.ForceRaid = true` —— 让 encounter 走劫掠（打架）这条路；
        ///   ③ 记下"这次接管由我发起"（`NotePendingCapture`）；
        ///   ④ `GameMenu.SwitchToMenu("encounter")` —— 把接下来的**战斗与劫掠全交给原生**。
        /// ⇒ 村子**不会**在这里登记；登记在 `VillageCaptureBehavior`（劫掠完成那一刻）。
        /// </summary>
        public static bool TryForceTake(Settlement s, out string detail)
        {
            detail = null;
            string reason;
            if (!CanForceTake(s, out reason)) { detail = reason; return false; }

            try
            {
                // ⭐ 关系量具（只读）：回答"关系到底被扣了几次、扣在谁身上"。
                //   `BeHostileAction` 的账：和平状态下村长 −24、每个显贵 −24（value=6 时）；
                //   雇佣兵另有"雇主 −12 + 强制解除雇佣合同"（原生 `ApplyGeneralConsequencesOnPeace` 写死）。
                //   ⇒ 点下前 / 敌对函数返回后 / 落账后 各拍一次，一比对就知道有没有第二笔。
                BeginRelationWatch(15000);   // 打开关系监听窗口（点下 → 落账 全程覆盖）
                SnapshotRelations(s, "① 点下占领·调用前");

                // ① 原生敌对函数（与原生「Raid the village」那一行完全同一个调用）
                BeHostileAction.ApplyEncounterHostileAction(PartyBase.MainParty, s.Party);

                SnapshotRelations(s, "② ApplyEncounterHostileAction 返回后");

                // 判结果、不判过程：到底有没有跟这村所属派系打成敌对
                IFaction mine = null, theirs = null;
                try { mine = Hero.MainHero != null ? Hero.MainHero.MapFaction : null; } catch { }
                try { theirs = NativeFactionOf(s); } catch { }
                bool atWar = false;
                try { atWar = FactionManager.IsAtWarAgainstFaction(mine, theirs); } catch { }

                // ② **没有守军就没有架可打** ⇒ 直接占领（ 晚·七 维护者口径："打完架就没事了"）
                //    ⚠️ 这里不进入遭遇、不产生 Raid MapEvent ⇒ 也绝不会掠夺。
                // ⭐⭐ **判据换成原生自己的防守方清单**（维护者口径：「为什么会走到劫掠路径上」）。
                //   ⚠️ 原来只看 `s.Militia`：实测 `Militia=53` 却**根本没接战**（`BattleState=None`、`DefenderSide.TroopCount==0`）
                //      ⇒ 判据用错了对象 ⇒ 仍然 `SwitchToMenu("encounter")` ⇒ 建出 Raid MapEvent
                //      ⇒ `RaidEventComponent` 立刻推进：**村子进 BeingRaided、进度条一闪、户数与耐久被扣**。
                //   ✅ 正解 = `Village.GetDefenderParties(BattleTypes.Raid)` —— 原生决定「谁会站上防守方」的**唯一口径**
                //      （`Settlement.Party` + 同阵营的民兵 / 村民 / 驻留部队，Raid 类型下连民兵村民都算）。
                //      它算出来是 0 ⇒ **根本不建立遭遇** ⇒ 连劫掠路径都不会进，而不是进去后再掐。
                int defenders = 0;
                try
                {
                    if (s.Village != null)
                    {
                        foreach (PartyBase dp in s.Village.GetDefenderParties(MapEvent.BattleTypes.Raid))
                        {
                            if (dp == null) continue;
                            try { defenders += dp.MemberRoster != null ? dp.MemberRoster.TotalManCount : 0; } catch { }
                        }
                    }
                }
                catch { defenders = 0; }

                float militia = 0f;
                try { militia = s.Militia; } catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[归附村] 防守方判定：{0}｜防守方兵数={1}｜民兵={2:0} ⇒ {3}",
                    SafeName(s), defenders, militia,
                    (defenders <= 0 || militia <= 0.01f) ? "无防守方 ⇒ 直接占领（不建遭遇、不进劫掠）" : "有防守方 ⇒ 走村内战斗"));

                if (defenders <= 0 || militia <= 0.01f)
                {
                    string capDetail;
                    bool ok = CompleteForcedCapture(s, "无守军（直接占领）", out capDetail);
                    detail = ok
                        ? capDetail + "（村里没有守军，直接占领）"
                        : "占领过程出错（详见日志）";
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "[归附村] ★开始接管★ {0}｜我方「{1}」↔ 对方「{2}」｜敌方阵营={3}｜守军=0 ⇒ 直接占领（无战斗、无劫掠）",
                        SafeName(s), SafeFactionName(mine), SafeFactionName(theirs), atWar ? "已交战" : "仍和平"));
                    return ok;
                }

                // ③ 有防守方 ⇒ 照抄原生「强迫募兵」那条兄弟线：**只拨 `ForceVolunteers`，不碰 `ForceRaid`**。
                //   ⭐ 为什么换成它而不是 Raid（维护者定的架构）：
                //     原生三条兄弟线共用同一场战斗判定，差别只在**触发时的关系后果**与**结算逻辑**。
                //     我们要的就是"第四条线"：结算换成"占领"。而 Raid 那条线的 `RaidEventComponent`
                //     有 `Update()` 每帧推进（扣户数/耐久、进 BeingRaided），`ForceVolunteers` 的组件**没有**；
                //     而且战斗与不战斗最后**都汇聚到同一个结算菜单** `force_volunteers_village`
                //     （`PlayerEncounter.cs:1783-1813`）⇒ 我们只要拦那一处，结算就完全归我们。
                //   ⛔ 不要再借 `ForceRaid` —— 那会重新把劫掠推进带进来。
                if (TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.Current == null)
                {
                    detail = "必须身处村中才能动手";
                    return false;
                }
                TaleWorlds.CampaignSystem.Encounters.PlayerEncounter.Current.ForceVolunteers = true;   // 照抄「强迫募兵」那条兄弟线的开关

                // ④ 记一笔：这场战斗是我们发起的接管（打完由 VillageCaptureBehavior 落账）
                NotePendingCapture(s);

                // ⑤ 交给原生：村内战斗 → 战斗结束即落账 + 结束遭遇（不劫掠）
                GameMenu.SwitchToMenu("encounter");

                detail = string.Format("已对「{0}」动手{1}：这一战打完（或守军不接战）后，这座村归你",
                    SafeName(s),
                    atWar ? "（已与「" + SafeFactionName(theirs) + "」进入敌对关系）" : "（本来就在交战）");
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[归附村] ★开始占领★ {0}｜我方「{1}」↔ 对方「{2}」｜敌方阵营={3}｜守军={4:0} ⇒ 走原生敌对行动（打/不打两条分支都落成占领，不劫掠）",
                    SafeName(s), SafeFactionName(mine), SafeFactionName(theirs), atWar ? "已交战" : "仍和平", militia));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：发起武力接管异常", ex);
                detail = "发起接管出错（详见日志）";
                return false;
            }
        }

        /// <summary>
        /// 这座村的**原生阵营**（= 它所属城镇的阵营，`Village.MapFaction => Bound.MapFaction`，`Village.cs:124`）。
        /// ⚠️ 不能读 `s.MapFaction`：主权判据层生效后，已经在名下的村会返回我方 ⇒ 判"同阵营"跳过宣战（点了却不宣战）。
        /// </summary>
        public static IFaction NativeFactionOf(Settlement s)
        {
            if (s == null) return null;
            try
            {
                Settlement bound = (s.Village != null) ? s.Village.Bound : null;
                if (bound != null) return bound.MapFaction;
            }
            catch { }
            try { return s.MapFaction; } catch { return null; }
        }

        // ══════════════════════ 接管"待完成"登记（内存态）══════════════════════

        /// <summary>
        /// 「我已对该村动手」的内存登记：村 id → 发起日。
        /// ⚠️ **不存档**（只活在本局内存里）：读档/重开就是没发起过 ⇒ 玩家再点一次即可。
        ///   这样做的理由：落账必须由"这次劫掠完成"驱动，不能靠存档里的历史标记
        ///   （否则"很久以前点过一次"会让以后随便劫掠别的村也归我）。
        /// </summary>
        private static readonly Dictionary<string, int> _pendingCapture = new Dictionary<string, int>();

        /// <summary>过了这么多游戏日还没打完 ⇒ 这次接管失效（玩家可重新点）。</summary>
        public const int PendingCaptureExpireDays = 3;

        public static void NotePendingCapture(Settlement s)
        {
            if (s == null) return;
            try { _pendingCapture[s.StringId] = (int)CampaignTime.Now.ToDays; } catch { }
        }

        public static bool HasPendingCapture(Settlement s)
        {
            if (s == null) return false;
            int day;
            if (!_pendingCapture.TryGetValue(s.StringId, out day)) return false;
            int now = (int)CampaignTime.Now.ToDays;
            if (now - day > PendingCaptureExpireDays)
            {
                _pendingCapture.Remove(s.StringId);
                MeritDebug.Log(LogTag, string.Format("[归附村] 接管登记过期（超过 {0} 天没打完）⇒ 作废：{1}",
                    PendingCaptureExpireDays, SafeName(s)));
                return false;
            }
            return true;
        }

        public static void ClearPendingCapture(Settlement s)
        {
            if (s != null) _pendingCapture.Remove(s.StringId);
        }

        public static void ClearPendingCaptures()
        {
            _pendingCapture.Clear();
        }

        /// <summary>
        /// ⭐ **落账**：打完了（劫掠完成）⇒ 这座村记到我名下。
        /// 由 `VillageCaptureBehavior` 在 `VillageStateChanged → Looted` 时调用。
        /// </summary>
        public static bool CompleteForcedCapture(Settlement s, string reason, out string detail)
        {
            detail = null;
            if (s == null) { detail = "无效据点"; return false; }
            if (IsAllegiance(s)) { ClearPendingCapture(s); detail = "这座村庄已经在你的名下了"; return false; }
            try
            {
                VillageAllegianceRecord rec = BuildRecord(s, ModeForced, GetLeadingNotable(s));
                Records.Add(rec);
                VillageDomainManager.Dirty();                 // ⭐ 主权判据表重建（V1）
                SyncAllegianceBanner(s, true, "武力接管完成"); // ⭐ 挂玩家的旗
                ClearPendingCapture(s);
                // ⭐  晚·十二：判据表已重建 ⇒ 让**大地图号牌**当场重算关系色。
                //   ⛔ 不能靠原生事件：占领刻意不调 `ChangeOwnerOfSettlementAction`（对村无效且派假事件），
                //      而 `SettlementNameplateVM._bindRelation` 只在事件里重算
                //      ⇒ 不主动刷就会一直停在占领前那一帧的「敌对·红」。
                VillageNameplateRefresh.Refresh(s, "武力占领完成");

                detail = string.Format("「{0}」已归你（抽成 {1:P0}）", rec.VillageNameSnapshot, rec.TaxShareRatio);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "[归附村] ★武力接管★ {0}｜触发={1}｜户数={2}｜日分成≈{3}",
                    detail, reason ?? "?", rec.VillageNameSnapshot, EstimateDailyIncome(s, rec)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：接管落账失败", ex);
                detail = "接管落账出错（详见日志）";
                return false;
            }
        }

        /// <summary>
        /// ⭐ **归附村挂 / 摘玩家家族的旗**（ 旗帜机制调研后的落地，唯一出口）。
        ///
        /// 【为什么是 `Party.CustomBanner` 而不是去 patch 显示层】
        ///   `Settlement.Banner`（`Settlement.cs:112-128`）的三个来源里 **第①优先级就是 `Party.CustomBanner`**；
        ///   而 `PartyBase.CustomBanner`（`PartyBase.cs:273-274`）带 **`[SaveableProperty(215)]`** ⇒ 会进存档。
        ///   ⇒ 零 patch 写这一个字段，就让下面这些**一起**变成玩家家族的旗：
        ///     · 地图上**定居点名字牌**的旗（`SettlementNameplateVM.cs:474` 读的正是 `Settlement.Banner`）
        ///     · 该村的**村民队**（`VillagerPartyComponent.cs:91` 读 `HomeSettlement.Banner`）、民兵、驻军、巡逻队
        ///   ⭐ 而且存的是 **`Banner` 对象引用** ⇒ 玩家之后用 BannerForgeMod 改自己家族旗，村庄旗**自动跟着变**。
        ///
        /// ⚠️ `Clan.PlayerClan.Banner` 在「玩家是王国统治家族」时返回 `Kingdom.Banner`（`Clan.cs:282-296`）——
        ///   那也是玩家国家的旗，语义正确。
        /// ⚠️ `CustomBanner` 是 `private set` ⇒ 只能反射写；写失败必须打 `★CustomBanner 写不进★`，不许静默。
        /// ⚠️ **解除归附必须摘掉**（否则村子不归你还挂着你的旗）。
        /// ⚠️ 路线 B（patch `Settlement.Banner` getter）已评估为备选：影响所有读取方（含 AI 判断），不如本路线干净。
        /// </summary>
        public static bool SyncAllegianceBanner(Settlement s, bool on, string reason)
        {
            if (s == null || s.Party == null) return false;
            try
            {
                TaleWorlds.Core.Banner want = null;
                if (on)
                {
                    Clan pc = Clan.PlayerClan;
                    if (pc == null) { MeritDebug.Log(LogTag, "[归附村] 旗帜同步跳过：玩家家族为空"); return false; }
                    want = pc.Banner;
                    if (want == null) { MeritDebug.Log(LogTag, "[归附村] 旗帜同步跳过：玩家家族旗为空"); return false; }
                }

                System.Reflection.PropertyInfo pi = typeof(PartyBase).GetProperty(
                    "CustomBanner",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic);
                if (pi == null || !pi.CanWrite)
                {
                    MeritDebug.LogPermanent(LogTag,
                        "[归附村] ★CustomBanner 写不进★（反射找不到可写属性）⇒ 村庄旗不会跟着变，但归附本身仍然有效");
                    return false;
                }

                pi.SetValue(s.Party, want, null);
                bool ok = on
                    ? ReferenceEquals(s.Party.CustomBanner, want)
                    : (s.Party.CustomBanner == null);
                MeritDebug.Log(LogTag, string.Format("[归附村] 旗帜同步：{0} → {1}（原因：{2}｜成功={3}）",
                    SafeName(s), on ? "玩家家族旗" : "摘掉（还原原主）", reason ?? "?", ok));
                return ok;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：旗帜同步异常（" + SafeName(s) + "）", ex);
                return false;
            }
        }

        /// <summary>
        /// 解除归附（**可逆出口**）：只删我们自己的登记，**原生归属一行都没动过、也不需要还原**。
        /// ⚠️ 没有这个出口的话，玩家误点一次就永远退不回来 —— 那不是"功能"，那是陷阱。
        /// ⚠️ **不会撤销已宣的战**（宣战是原生外交状态，撤不了也不该由我们偷偷撤）；
        ///   玩家想要和平得走原生和谈 —— 读档/面板文案不要写成"解除归附就等于停战"。
        /// </summary>
        public static bool TryRelease(Settlement s, out string detail)
        {
            detail = null;
            if (s == null) { detail = "无效据点"; return false; }
            try
            {
                VillageAllegianceRecord rec = FindByVillage(s);
                if (rec == null) { detail = "这座村没有归附记录"; return false; }

                // ⚠️ 村里还挂着荣军院 / 骑士领 ⇒ 不许解除（否则荣军院会在下一次读档对账时被
                //    "已不属于玩家"那条自愈摘掉 —— 那才是真的把玩家的东西弄没了）。
                try
                {
                    if (MeritHallManager.IsMeritHall(s)) { detail = "这座村上还有一座荣军院，请先撤销荣军院再解除归附"; return false; }
                    if (VassalClanManager.FindEstateByVillage(s.StringId) != null) { detail = "这座村是某个附庸家族的骑士领，不能解除归附"; return false; }
                }
                catch { }
                Records.Remove(rec);
                VillageDomainManager.Dirty();                 // ⭐ 判据表重建（解除后立刻恢复原生表现）
                SyncAllegianceBanner(s, false, "解除归附");   // ⭐ 必须摘掉，否则村不归你还挂你的旗
                VillageNameplateRefresh.Refresh(s, "解除归附"); // ⭐ 号牌关系色/旗子当场回到原生读数
                detail = string.Format("已解除对「{0}」的归附（原生归属从未改变）", rec.VillageNameSnapshot);
                MeritDebug.LogPermanent(LogTag, "[归附村] ★解除归附★ " + detail);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：解除归附失败", ex);
                detail = "解除过程出错（详见日志）";
                return false;
            }
        }

        /// <summary>
        /// ⭐ **玩家可见文案：村被别人烧掉时的那一条局内消息**（ 晚·十三 · 待维护者从候选中选定）。
        ///   · 候选 A（当前）：「你的村子「{0}」被{1}烧毁了，已经不再是你的。」
        ///   · 候选 B（叙事）：「{1}把你的村子「{0}」烧成了废墟 —— 这块地方不再属于你。」
        ///   · 候选 C（简短）：「失去村庄：{0}（被{1}烧毁）。」
        /// ⚠️ {0} = 村名快照、{1} = 掠夺者（领主名 / 阵营名 / 部队名，取不到的写"未知势力"）。
        /// ⚠️ 改这里只改这一行常量，别在方法体里另写一份。
        /// </summary>
        private const string LossNotifyFormat = "你的村子「{0}」被{1}烧毁了，已经不再是你的。";

        /// <summary>
        /// ⭐ **夺走出口（ 晚·十三）**：村子被**别人**烧成荒废（`Looted`）⇒ 直接收走。
        ///
        /// 【维护者原话】「如果要自洽的话，我们缺少一个机制，怎么样算丢失这个村庄？挂载在敌方领主掠夺战之后吧，
        ///   打完掠夺后变成毁坏状态就直接收走。」
        /// 【维护者三条裁定】① 任何非我方势力烧的都算（含土匪/佣兵/敌国正规军）② 弹一条局内消息
        ///   ③ 荒废期间不给抢（已是 `CanForceTake` 第 ③ 条现状，未改）④ 骑士领本轮不动。
        ///
        /// ⚠️ 原生**没有"毁坏"状态**，最接近的是 `VillageStates.Looted`（`Village.cs:22`，
        ///   `IsDeserted => Looted`）；`VillageStateChanged` **自带 `raiderParty`**（`ChangeVillageStateAction.cs:14`）
        ///   ⇒ 能分清是谁烧的，判据就建立在这上面。
        ///
        /// ⚠️ 与 `TryRelease`（解除归附）的区别：那是**玩家自己松手**（可逆、留一切）；
        ///   这是**被打掉**（真正的失去）。动作相似但口径不同 ⇒ ⛔ 不许合并成一个函数。
        /// ⚠️ 本方法**不撤销已宣的战**：战争是原生外交状态，跟归附是两回事。
        /// </summary>
        public static bool TryLoseVillage(Settlement s, string cause, out string detail)
        {
            detail = null;
            if (s == null) { detail = "无效据点"; return false; }
            try
            {
                VillageAllegianceRecord rec = FindByVillage(s);
                if (rec == null) { detail = "这座村没有归附记录"; return false; }

                string who = string.IsNullOrEmpty(cause) ? "未知势力" : cause;

                // ① **先**撤驻军：`GetGarrison` 只认「自定义部队 + 老家=本村」，不依赖判据表，
                //    但顺序仍放在删记录之前 —— 语义上"村还是我的时候先把我的兵撤掉"，不会踩空。
                try { VillageGarrisonService.RemoveGarrison(s, "村子被夺走（" + who + "）"); }
                catch (Exception gex) { MeritModSubModule.LogError("归附村：夺走后撤驻军异常", gex); }

                // ② 删记录 ⇒ 判据表重建（进村/村民队/归属立刻回到原生口径）
                Records.Remove(rec);
                VillageDomainManager.Dirty();

                // ③ 摘掉玩家的旗（村不再是你的，旗必须跟着摘）
                SyncAllegianceBanner(s, false, "被夺走：" + who);

                // ④ 大地图号牌当场刷回原生读数（红标回来）
                VillageNameplateRefresh.Refresh(s, "被夺走");

                // ⑤ 骑士领本轮**不动**（维护者  明确"只收归附记录"）——
                //    但要留可见痕迹，不能悄悄让附庸继续拿一份收入还查不到原因。
                try
                {
                    if (VassalClanManager.FindEstateByVillage(s.StringId) != null)
                    {
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "[归附村] ★骑士领仍在★ {0} 被 {1} 夺走了，但它同时是某个附庸家族的骑士领 —— " +
                            "本轮按维护者裁定**不动封地**（附庸会继续拿到这一份收入），已登记为待办", SafeName(s), who));
                    }
                }
                catch { }

                // ⑥ 玩家可见：一条局内消息（文案常量见上，⛔ 别在别处再写一份）
                try
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        LossNotifyFormat, rec.VillageNameSnapshot, who)));
                }
                catch (Exception mex) { MeritModSubModule.LogError("归附村：失去村庄的局内消息发送失败", mex); }

                detail = string.Format("「{0}」被 {1} 烧毁夺走，已经不再是你的", rec.VillageNameSnapshot, who);
                MeritDebug.LogPermanent(LogTag, "[归附村] ★失去村庄★ " + detail +
                    "｜村子现在是荒废状态，等它恢复正常才能重新武力占领");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：失去村庄处理失败", ex);
                detail = "失去村庄处理出错（详见日志）";
                return false;
            }
        }

        private static VillageAllegianceRecord BuildRecord(Settlement s, int mode, Hero source)
        {
            var rec = new VillageAllegianceRecord
            {
                VillageId = s.StringId,
                SuzerainClanId = Clan.PlayerClan != null ? Clan.PlayerClan.StringId : null,
                Mode = mode,
                StartDay = (int)CampaignTime.Now.ToDays,
                TaxShareRatio = DefaultShareRatio,
                LevyOn = true,
                SourceHeroId = source != null ? source.StringId : null,
                VillageNameSnapshot = SafeName(s),
                TotalIncome = 0,
                LastSettleDay = 0,
            };
            rec.EnsureDefaults();
            return rec;
        }

        // ══════════════════════ 每日结算 ══════════════════════

        /// <summary>单村日分成（只读，供日志/面板复用）。</summary>
        public static int GetDailyIncome(Settlement s, VillageAllegianceRecord rec, out int hearths)
        {
            hearths = 0;
            if (s == null || !s.IsVillage || s.Village == null) return 0;
            try { hearths = (int)s.Village.Hearth; } catch { }
            if (hearths <= 0) return 0;

            bool normal = true;
            try { normal = s.Village.VillageState == Village.VillageStates.Normal; } catch { }
            if (!normal) return 0;      // 被劫掠/断供 ⇒ 当日归零（与骑士领同口径）

            float ratio = rec != null ? rec.TaxShareRatio : DefaultShareRatio;
            int income = (int)Math.Round(hearths * TaxBasePerHearth * ratio);
            return income > 0 ? income : 0;
        }

        private static int EstimateDailyIncome(Settlement s, VillageAllegianceRecord rec)
        {
            int hearths;
            return GetDailyIncome(s, rec, out hearths);
        }

        /// <summary>
        /// 每日结算（唯一入口）。由 `MeritCampaignBehavior.OnDailyTick` 调。
        /// ⚠️ 一天只跑一次 ⇒ 日志一行汇总即可，不刷屏。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (Records == null || Records.Count == 0) return;
                if (Hero.MainHero == null) return;

                int day = (int)CampaignTime.Now.ToDays;
                int total = 0, paidCount = 0, missing = 0, zeroed = 0;

                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord rec = Records[i];
                    if (rec == null) continue;
                    rec.EnsureDefaults();

                    Settlement s = ResolveVillage(rec.VillageId);
                    if (s == null || !s.IsVillage)
                    {
                        missing++;
                        continue;      // 村没了：不删记录（等玩家自己决定），只计数
                    }

                    int hearths;
                    int income = GetDailyIncome(s, rec, out hearths);
                    if (income <= 0) { zeroed++; rec.LastSettleDay = day; continue; }

                    // ⚠️  改口径：**钱不在这里发**。
                    //   已接进 `MeritClanFinanceModel.CalculateClanGoldChange` ⇒ 原生每日结算会真的
                    //   `GiveGoldAction.ApplyBetweenCharacters(null, clan.Leader, num, true)`
                    //   （`ClanVariablesCampaignBehavior.cs:413-414`）。
                    //   ⛔ 这里再给一次就是**双发**。本方法只做统计 + 日志。

                    rec.LastSettleDay = day;
                    rec.TotalIncome += income;
                    total += income;
                    paidCount++;
                }

                if (paidCount > 0 || missing > 0 || zeroed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[归附村] 每日对账：{0} 座在册 / 本日应得合计 {1} 第纳尔（由原生家族结算入账；被劫掠或零户 {2} 座；村已不存在 {3} 座）",
                        paidCount, total, zeroed, missing));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VillageAllegianceManager.DailyTick异常", ex);
            }
        }

        // ══════════════════════ 存档 / 载入 / 清场 ══════════════════════

        public static void Clear()
        {
            try { Records = new List<VillageAllegianceRecord>(); } catch { }
            VillageDomainManager.Dirty();     // ⭐ 判据表跟着清（新游戏 / 换档）
        }

        public static List<string> SaveToStrings()
        {
            var list = new List<string>();
            try
            {
                if (Records == null) return list;
                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord r = Records[i];
                    if (r == null || string.IsNullOrEmpty(r.VillageId)) continue;
                    try { list.Add(JsonConvert.SerializeObject(r)); } catch { }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村存档异常", ex); }
            return list;
        }

        public static void LoadFromStrings(List<string> data)
        {
            try
            {
                Records = new List<VillageAllegianceRecord>();
                if (data == null || data.Count == 0) return;
                int bad = 0;
                for (int i = 0; i < data.Count; i++)
                {
                    string raw = data[i];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        VillageAllegianceRecord r = JsonConvert.DeserializeObject<VillageAllegianceRecord>(raw);
                        if (r == null || string.IsNullOrEmpty(r.VillageId)) { bad++; continue; }
                        r.EnsureDefaults();
                        Records.Add(r);
                    }
                    catch { bad++; }
                }
                MeritDebug.Log(LogTag, string.Format("[归附村] 内嵌加载：{0} 座村（坏条跳过 {1}）", Records.Count, bad));
                VillageDomainManager.Dirty();     // ⭐ 读档后判据表要重建（真正生效在 OnGameLoaded 的 Arm）
            }
            catch (Exception ex) { MeritModSubModule.LogError("归附村读档异常", ex); }
        }

        /// <summary>
        /// 读档体检：记录还在、村还在、村还是村庄。**只报告不改数据**（不动玩家的档）。
        /// 由 `MeritCampaignBehavior.OnGameLoaded` 调（那时 `Settlement.All` 已装完）。
        /// </summary>
        public static void AuditAfterLoad()
        {
            try
            {
                if (Records == null || Records.Count == 0) return;
                int ok = 0, lost = 0, notVillage = 0, bannerFixed = 0;
                for (int i = 0; i < Records.Count; i++)
                {
                    VillageAllegianceRecord r = Records[i];
                    if (r == null) continue;
                    Settlement s = ResolveVillage(r.VillageId);
                    if (s == null) { lost++; continue; }
                    if (!s.IsVillage) { notVillage++; continue; }
                    ok++;

                    // ⭐  旗帜校正（幂等）：`Party.CustomBanner` 存的是 `Banner` **对象引用**，
                    //   读档后可能变成副本或丢失 ⇒ 每次读档把"归附村应当挂玩家家族旗"这件事重新对齐一次。
                    //   ⚠️ 已对齐就不动（`ReferenceEquals` 判），不会每读一次档就改一次存档。
                    try
                    {
                        Clan pc = Clan.PlayerClan;
                        TaleWorlds.Core.Banner want = pc != null ? pc.Banner : null;
                        TaleWorlds.Core.Banner have = s.Party != null ? s.Party.CustomBanner : null;
                        if (want != null && !ReferenceEquals(have, want))
                        {
                            if (SyncAllegianceBanner(s, true, "读档校正")) bannerFixed++;
                        }
                    }
                    catch { }
                }
                MeritModSubModule.LogInfo(string.Format(
                    "[读档体检] 归附村 {0} 座：正常 {1}｜村已不存在 {2}｜已不是村庄 {3}｜旗帜重挂 {4}（记录一律保留，不自动删）",
                    Records.Count, ok, lost, notVillage, bannerFixed));
                if (lost > 0 || notVillage > 0)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★归附村异常★ 有 {0} 座记录指向的村已不在（可能是旧档/别的 mod 删了村）⇒ 这些记录不会发钱，但**不会被自动删除**",
                        lost + notVillage));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("VillageAllegianceManager.AuditAfterLoad异常", ex); }
        }

        /// <summary>英雄名（量具用，只读）。</summary>
        private static string SafeHeroName(Hero h)
        {
            try { if (h != null && h.Name != null) return h.Name.ToString(); } catch { }
            return "（无名）";
        }

        /// <summary>
        /// **关系快照量具（纯只读，不改任何状态）** —— 用来回答"关系是不是被扣了两次"。
        /// 拍的对象：村 owner 家族领袖（村长）、前 5 个显贵、我方势力领袖、对方势力领袖。
        /// ⚠️ 原生 `BeHostileAction.ApplyInternal` 只在**和平状态**下扣关系（村长/显贵各 −24，value=6）；
        ///   已交战直接 return 一点不扣 ⇒ 若前后两次快照差值只有一笔，那"重复扣"就不在它身上。
        /// </summary>
        // ══════ 关系变化监听的开关（只读探针用）══════
        //   占领流程只有几秒，就在这几秒里把**每一次**关系变化都记下来，
        //   才能回答"到底扣了几次、每次多少、扣给谁" —— 其它时间一律不记录（避免全游戏刷屏）。
        private static int _relationWatchUntilTick;

        /// <summary>监听窗口是否打开（用 TickCount 差值判，自动处理 24.8 天回绕）。</summary>
        public static bool RelationWatchActive
        {
            get { try { return unchecked(Environment.TickCount - _relationWatchUntilTick) < 0; } catch { return false; } }
        }

        /// <summary>打开/延长关系监听窗口（毫秒）。</summary>
        public static void BeginRelationWatch(int ms)
        {
            try { _relationWatchUntilTick = unchecked(Environment.TickCount + ms); } catch { }
        }

        public static void SnapshotRelations(Settlement s, string phase)
        {
            try
            {
                Hero me = Hero.MainHero;
                if (s == null || me == null) return;

                var sb = new System.Text.StringBuilder();
                try
                {
                    Hero owner = s.OwnerClan != null ? s.OwnerClan.Leader : null;
                    if (owner != null) sb.AppendFormat("｜村长「{0}」={1}", SafeHeroName(owner), me.GetRelation(owner));
                }
                catch { }
                try
                {
                    var notables = s.Notables;
                    int shown = 0;
                    if (notables != null)
                    {
                        for (int i = 0; i < notables.Count && shown < 5; i++)
                        {
                            Hero no = notables[i];
                            if (no == null || !no.IsAlive) continue;
                            sb.AppendFormat("｜显贵「{0}」={1}", SafeHeroName(no), me.GetRelation(no));
                            shown++;
                        }
                    }
                }
                catch { }
                try
                {
                    IFaction mine = me.MapFaction;
                    Hero myLeader = mine != null ? mine.Leader : null;
                    if (myLeader != null) sb.AppendFormat("｜我方领袖「{0}」={1}", SafeHeroName(myLeader), me.GetRelation(myLeader));
                }
                catch { }
                try
                {
                    IFaction theirs = NativeFactionOf(s);
                    Hero theirLeader = theirs != null ? theirs.Leader : null;
                    if (theirLeader != null) sb.AppendFormat("｜对方领袖「{0}」={1}", SafeHeroName(theirLeader), me.GetRelation(theirLeader));
                }
                catch { }
                try
                {
                    float militia = s.Militia;
                    sb.AppendFormat("｜守军={0}", militia.ToString("F0"));
                }
                catch { }

                MeritDebug.Log(LogTag, string.Format("[归附村] 关系快照【{0}】村={1}{2}", phase, SafeName(s), sb.ToString()));
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：关系快照异常", ex); }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }

        private static string SafeFactionName(IFaction f)
        {
            try { if (f != null && f.Name != null) return f.Name.ToString(); } catch { }
            return "（未知派系）";
        }
    }
}
