using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸外交与生存守卫】——  维护者反馈那一串问题的机制层兜底：
    ///
    /// 「在没有王国的情况下分封会导致家族没有归属，然后转头就加入其他帝国了，而且如果没有加入其他帝国
    ///   就有可能失踪覆灭，我们该怎么样让他们作为友方，而不是中立，我现在甚至可以和他们战斗。」
    ///
    /// ⚠️⚠️ **先说清一个原生硬事实（决定了本类为什么只能这么做）**：
    ///   骑砍 2 里「友方」只有一种实现 —— **同一个 `Kingdom`**。而 `FactionManager` 只提供
    ///   `DeclareWar` / `SetNeutral` / `IsAtWarAgainstFaction` / `IsNeutralWithFaction`，**没有 `SetAlly`**；
    ///   `Clan.MapFaction` 的实现是 `Kingdom ?? this`（反编译 `Clan.cs:339`）
    ///   ⇒ **玩家没有王国时，玩家家族与附庸家族是两个各自独立的 map faction，原生不可能让它们"友方"**。
    ///   ⇒ 所以「作为友方」在本 mod 里落成**四件能被验证的事**：
    ///     ① 不许加入**别的**王国（`ChangeKingdomAction` 的三个入口全拦；
    ///        ⚠️ 但**加入玩家自己的王国要放行** —— 那正是"友方"的唯一正解）；
    ///     ② 永远不与你交战（每日巡检强制 `SetNeutral`）；
    ///     ③ **你不能对他们动武**（拦 `BeHostileAction.ApplyEncounterHostileAction`）
    ///        —— ⚠️ **只拦"动手"那一步，绝不拦"遭遇"**：骑砍里跟部队接触/交谈本身就要先建立遭遇，
    ///        拦遭遇会连对话一起废掉（本轮踩过，见 `BlockHostileActionPrefix` 的注释）；
    ///     ④ **他们不会因领袖阵亡而覆灭**（拦 `DestroyClanAction`）。
    ///   ⭐ 玩家**有自己的王国**时一切照原生（分封时就把他们并入你的王国 ⇒ 原生的友军/外交全自动生效）。
    ///   ⭐⭐ ** 边界修正**：本类**只对「玩家的附庸」生效**（判据 `IsPlayerVassalClan` =
    ///     记录 Active + 宗主 = 玩家家族）。AI 领主的附属家族（ T6 起同表登记）
    ///     **完全按原生 + 跟随自己的宗主**，本类一律放行 —— 判据见 `IsPlayerVassalClan` 的注释（含实测后果）。
    /// </summary>
    public static class VassalDiplomacyGuard
    {
        public const string LogTag = "附庸外交";

        private static bool _applied = false;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            int hooked = 0;
            try
            {
                // ══════ ① 「加入其它王国」的三个总入口（反编译 `ChangeKingdomAction.cs:164/169/195`）══════
                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinToKingdom",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(CampaignTime), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinToKingdomByDefection",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(Kingdom), typeof(CampaignTime), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                hooked += PatchPrefix(harmony, typeof(ChangeKingdomAction), "ApplyByJoinFactionAsMercenary",
                    new Type[] { typeof(Clan), typeof(Kingdom), typeof(CampaignTime), typeof(int), typeof(bool) },
                    nameof(BlockJoinKingdomPrefix));

                // ══════ ② 玩家对附庸「动武」（⚠️ 必须拦**动武那一步**，不能拦遭遇本身！见下方注释）══════
                //   · `BeHostileAction.ApplyEncounterHostileAction` = **遭遇 / 对话里动武的统一入口**：
                //     遭遇菜单点「攻击」走它（`MenuHelper.cs:271/578`），
                //     各种对话里的动手也走它（`CaravansCampaignBehavior:1723/2052/2153`、
                //     `VillagerCampaignBehavior:714/735`、`PatrolPartiesCampaignBehavior:185`…）；
                //     它的本体还会顺手 `ChangeRelationAction`（−10）+ `DeclareWarAction.ApplyByPlayerHostility`（宣战）
                //     ⇒ **拦在这里 = 既打不起来、也不会平白宣战掉关系**。
                // ⭐ 探针（只加日志，**永不拦截**）：`EncounterManager.StartPartyEncounter` 是部队遭遇的
                //   **唯一建立入口**。「敌对的附属家族部队打不起来」卡在哪一层，靠这两行分档：
                //     · `[遭遇建立]` 出现了 ⇒ 遭遇确实建起来了 ⇒ 问题在之后的战斗建立；
                //     · 它**没出现**、而 `[动武入口]` 也没有 ⇒ 玩家点上去压根没建立遭遇（不可攻击 / 无反应）。
                // ⭐ 探针：**关系变化的唯一入口**。只在 `VillageAllegianceManager.RelationWatchActive`
                //   （占领流程那十几秒）里记录，其余时间立刻 return —— 全游戏高频方法，这里绝不能有开销。
                //   有了它，"关系到底被扣了几次、每次多少、扣给谁"就不再靠猜。
                hooked += PatchPrefix(harmony, typeof(ChangeRelationAction), "ApplyRelationChangeBetweenHeroes",
                    new Type[] { typeof(Hero), typeof(Hero), typeof(int), typeof(bool) },
                    nameof(ProbeRelationChangePrefix));


                hooked += PatchPrefix(harmony, typeof(EncounterManager), "StartPartyEncounter",
                    new Type[] { typeof(PartyBase), typeof(PartyBase) },
                    nameof(ProbeStartPartyEncounterPrefix));

                hooked += PatchPrefix(harmony, typeof(BeHostileAction), "ApplyEncounterHostileAction",
                    new Type[] { typeof(PartyBase), typeof(PartyBase) },
                    nameof(BlockHostileActionPrefix));

                // ══════ ③ 附庸家族不允许被销毁（反编译 `DestroyClanAction.cs:73/83`）══════
                hooked += PatchPrefix(harmony, typeof(DestroyClanAction), "Apply",
                    new Type[] { typeof(Clan) }, nameof(BlockDestroyClanPrefix));

                hooked += PatchPrefix(harmony, typeof(DestroyClanAction), "ApplyByClanLeaderDeath",
                    new Type[] { typeof(Clan) }, nameof(BlockDestroyClanPrefix));

                // ══════ ④ 拦「原生把附庸家族的无部队成员搬走」+「原生给附庸家族自动建队」══════
                //   ⭐⭐  深夜（维护者实测「配偶蹲在村子里面会被原生拉走」⇒ 拍板 A + B）：
                //   两处都长在 `HeroSpawnCampaignBehavior`（原生专门管"没有部队的英雄"的行为），**每日 tick 各跑一次**；
                //   放行判据第一条就是 `hero.Clan != Clan.PlayerClan` ⇒ **只针对非玩家家族**，
                //   而我们的附庸家族正好整个落在射程里。⚠️ 详见两个 Prefix 自己的注释（含反编译行号与判据原文）。
                hooked += PatchPrefix(harmony, typeof(HeroSpawnCampaignBehavior), "CanHeroMoveToAnotherSettlement",
                    new Type[] { typeof(Hero) }, nameof(BlockVassalHeroRelocatePrefix));

                hooked += PatchPrefix(harmony, typeof(HeroSpawnCampaignBehavior), "ConsiderSpawningLordParties",
                    new Type[] { typeof(Clan), typeof(bool) }, nameof(BlockVassalPartySpawnPrefix));

                // ⚠️  订正：**注册结果必须永远可见** ⇒ 走 `LogInfo`（原先是 `MeritDebug.Log`，
                //   而模块加载期调试门控还没打开 ⇒ 这行在日志里从来就没出现过，"守卫挂上没"无法自证）。
                MeritModSubModule.LogInfo(string.Format(
                    "[附庸外交] 附庸外交守卫已注册（{0} 处）：拦加入他国 3 / 拦玩家遭遇 1 / 拦家族销毁 2 / 拦英雄被搬走 1 / 拦原生建队 1 / ★探针 3★（关系变化 1 + 遭遇建立 1 + 动武入口 1；不足 3 说明有补丁没挂上，往上翻「挂 ... 失败」）", hooked));
            }
            catch (Exception ex) { MeritModSubModule.LogError("VassalDiplomacyGuard注册失败", ex); }
        }

        private static int PatchPrefix(Harmony harmony, Type type, string methodName, Type[] args, string prefixName)
        {
            try
            {
                var mi = AccessTools.Method(type, methodName, args);
                if (mi == null) return 0;
                harmony.Patch(mi, prefix: new HarmonyMethod(typeof(VassalDiplomacyGuard), prefixName));
                return 1;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, string.Format("挂 {0}.{1} 失败: {2}", type.Name, methodName, ex.Message));
                return 0;
            }
        }

        // ══════════════════════ 判据（唯一出口）══════════════════════

        /// <summary>
        /// 这个家族是不是**玩家的**附庸家族（本类所有拦截的唯一判据）。
        ///
        /// ⚠️⚠️ ** 修正（维护者实测：AI 附庸的阵营跟着玩家走）**：
        ///   （T6）起 `VassalClanManager.Vassals` 里**同时装 AI 领主的附属家族**
        ///   （`MeritAiVassalService` 登记，宗主 = AI 家族）—— `VassalClanManager` 里当时就写了规则：
        ///   「凡是按'我的附庸'结算/展示的地方一律走 `PlayerVassals`」。
        ///   本类原先只判「在表里 + Active」，**漏了宗主判据** ⇒ AI 附庸被当成"你的附庸"一起接管，实测后果：
        ///     · 被拦「加入王国」 ⇒ 无法跟随自己的宗主换阵营；
        ///     · 被拦原生建队（`BlockVassalPartySpawnPrefix`）⇒ **整族没有部队**（我方按家族等级发栏位只覆盖玩家附庸）；
        ///     · 被拦家族销毁 / 成员被拦搬走；
        ///     · `DailyGuard` 把它们往**玩家王国**里拉 ⇒ **政治立场跟随玩家而不是宗主**（维护者报的现象）。
        /// ⇒ 本类每一条拦截都是为"玩家附庸"写的（友方 / 不动武 / 不覆灭 / 住骑士领），
        ///   **AI 附庸应当完全按原生 + 跟随自己的宗主**。
        /// </summary>
        private static bool IsPlayerVassalClan(Clan clan)
        {
            try
            {
                if (clan == null) return false;
                if (clan == Clan.PlayerClan) return false;          // 玩家自己的家族不算
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                // 记录在表 + Active + **宗主 = 玩家家族**（AI 附庸在这里被正确排除）
                return VassalClanManager.IsPlayerSuzerain(rec);
            }
            catch { return false; }
        }

        private static string VassalLogName(Clan clan)
        {
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(clan.StringId);
                if (rec != null && !string.IsNullOrEmpty(rec.ClanNameSnapshot)) return rec.ClanNameSnapshot;
                if (clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return "附庸家族";
        }

        // ══════════════════════ ① 拦「加入其它王国」══════════════════════

        /// <summary>
        /// Prefix（三个「加入王国」入口共用，首个参数都是 `Clan clan`）。
        /// ⚠️ 返回 false = 跳过原生 ⇒ 附庸家族**永远不会**加入**别的**王国。
        ///
        /// ⭐ **必须放行"加入玩家自己的王国"**（ 深夜补）：
        ///   玩家**建国之后**，附庸并入玩家王国才是**友方**的唯一正解（`FactionManager` 对"同 faction"
        ///   既不判交战也不判中立 ⇒ 显示友方）。而每日巡检用的正是 `ChangeKingdomAction.ApplyByJoinToKingdom`
        ///   ⇒ 如果这里一概拦死，**连"并入你自己的王国"都做不成**（本轮差点埋下这个坑）。
        /// ⚠️ 我们自己在分封时给附庸设王国是**直接赋 `Clan.Kingdom`**，不走这三个动作，所以不受影响。
        /// </summary>
        private static bool BlockJoinKingdomPrefix(Clan clan, Kingdom newKingdom)
        {
            try
            {
                if (!IsPlayerVassalClan(clan)) return true;

                // ⭐ 目标就是玩家自己的王国 ⇒ 放行（这是"友方"的正解，必须允许）
                Kingdom playerKingdom = null;
                try { if (Clan.PlayerClan != null) playerKingdom = Clan.PlayerClan.Kingdom; } catch { }
                if (playerKingdom != null && newKingdom == playerKingdom) return true;

                MeritDebug.Log(LogTag, string.Format(
                    "[附庸外交] 拦下「加入王国」：{0} 是你的附庸，不允许投靠其他王国（原生动作已跳过）", VassalLogName(clan)));
                return false;
            }
            catch { return true; }
        }

        // ══════════════════════ ② 拦「玩家对附庸动武」══════════════════════

        /// <summary>
        /// Prefix：遭遇 / 对话里对附庸动手 ⇒ 拒绝（维护者：「我现在甚至可以和他们战斗」；补充：「这个动武是在对话中触发的」）。
        ///
        /// ⚠️⚠️ **这是本轮踩过的坑，务必记住**：
        ///   本方法最初拦的是 `EncounterManager.StartPartyEncounter` —— 结果**把对话也一起拦死了**
        ///   （维护者实测：「你现在改成这样我对话不了了」）。原因：**骑砍里"跟一支部队接触 / 交谈"本身就要先建立遭遇**
        ///   （`EncounterGameMenuBehavior` 里 `StartPartyEncounter` 是进入 encounter 菜单的必经之路）
        ///   ⇒ 拦遭遇 = 连对话入口都没了。日志指纹：一秒内连打 3 行
        ///   `[附庸外交] 拦下与附庸「X」的遭遇`，而 `[附庸对话]` 一行都没有。
        ///   ⇒ **正解：放行遭遇（对话照常），只拦"动武"那一步**（即本方法）。
        ///
        /// ⚠️ 只拦"一方是玩家主队、另一方家族是附庸"的组合，其它敌对行为一律放行。
        /// ⚠️ 失败绝不静默：拦下时必打日志 + 屏幕提示。
        /// </summary>
        /// <summary>
        /// 探针（**只读、永不拦截**）：遭遇建立的唯一入口。只在任一方是玩家主队时打一行。
        /// </summary>
        /// <summary>
        /// 探针（**只读、永不拦截**）：关系变化的唯一入口。
        /// 只在占领流程窗口内（`RelationWatchActive`）记录涉及主角的每一笔变化 ⇒ 直接得到"扣了几次、多少、给谁"。
        /// ⚠️ 这是全游戏高频方法：窗口没开时第一行就 return，不拼任何字符串。
        /// </summary>
        private static bool ProbeRelationChangePrefix(Hero hero, Hero gainedRelationWith, int relationChange)
        {
            try
            {
                if (!MeritMod.Core.VillageAllegianceManager.RelationWatchActive) return true;
                if (hero == null || gainedRelationWith == null) return true;
                if (hero != Hero.MainHero && gainedRelationWith != Hero.MainHero) return true;

                string a = "?", b = "?";
                try { a = hero.Name != null ? hero.Name.ToString() : hero.StringId; } catch { }
                try { b = gainedRelationWith.Name != null ? gainedRelationWith.Name.ToString() : gainedRelationWith.StringId; } catch { }
                MeritDebug.Log(LogTag, string.Format(
                    "[关系变化] {0} → {1}：{2}{3}",
                    a, b, relationChange >= 0 ? "+" : "", relationChange));
            }
            catch { }
            return true;   // ⛔ 永不拦截
        }

        private static bool ProbeStartPartyEncounterPrefix(PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                bool mine = attackerParty == PartyBase.MainParty || defenderParty == PartyBase.MainParty;
                if (mine)
                {
                    PartyBase other = attackerParty == PartyBase.MainParty ? defenderParty : attackerParty;
                    string name = "?";
                    try { name = other.Name != null ? other.Name.ToString() : "?"; } catch { }
                    Clan c = null;
                    try { c = ResolvePartyClan(other); } catch { }
                    bool vassal = false;
                    try { vassal = IsPlayerVassalClan(c); } catch { }
                    bool atWar = false;
                    try { atWar = FactionManager.IsAtWarAgainstFaction(Hero.MainHero.MapFaction, other.MapFaction); } catch { }
                    bool isParty = false;
                    try { isParty = other.MobileParty != null; } catch { }
                    MeritDebug.Log(LogTag, string.Format(
                        "[遭遇建立] 我方 ↔「{0}」｜对方家族={1}｜是我方附庸={2}｜已交战={3}｜对方是部队={4}",
                        name, c != null && c.Name != null ? c.Name.ToString() : "null", vassal, atWar, isParty));
                }
            }
            catch { }
            return true;   // ⛔ 永不拦截：这是探针，不是守卫
        }

        private static bool BlockHostileActionPrefix(PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                if (attackerParty == null || defenderParty == null) return true;

                bool attackerIsPlayer = attackerParty == PartyBase.MainParty;
                bool defenderIsPlayer = defenderParty == PartyBase.MainParty;
                if (!attackerIsPlayer && !defenderIsPlayer) return true;      // 与我们无关，放行

                PartyBase other = attackerIsPlayer ? defenderParty : attackerParty;
                Clan otherClan = ResolvePartyClan(other);

                // ⭐ 探针（只加日志，不改行为）：`BeHostileAction.ApplyEncounterHostileAction` 是
                //   「遭遇/对话里动武」的**统一入口**，所有对部队的主动攻击都会经过这里。
                //   ⇒ 「敌对的附属家族部队打不起来」到底是哪一层卡住，靠这一行分档：
                //     · 日志里**没有**这行 ⇒ 问题在上游（遭遇没建立 / 菜单没给攻击项 / 点上去没反应）；
                //     · 有这行且末段 = 放行 ⇒ 我们没拦，问题在原生战斗建立；
                //     · 有这行且末段 = ★拦下★ ⇒ 走错了拦截分支（那就是本类的判据错）。
                bool probeVassal = false;
                try { probeVassal = IsPlayerVassalClan(otherClan); } catch { }
                bool probeAtWar = false;
                try { probeAtWar = FactionManager.IsAtWarAgainstFaction(Hero.MainHero.MapFaction, other.MapFaction); } catch { }
                string probeTarget = "?";
                try { probeTarget = other.Name != null ? other.Name.ToString() : "?"; } catch { }
                MeritDebug.Log(LogTag, string.Format(
                    "[动武入口] 我方攻打「{0}」｜对方家族={1}｜是我方附庸={2}｜已交战={3}｜⇒ {4}",
                    probeTarget,
                    otherClan != null && otherClan.Name != null ? otherClan.Name.ToString() : "null",
                    probeVassal, probeAtWar,
                    probeVassal ? "★拦下★（附庸不能打）" : "放行（交原生）"));

                if (!IsPlayerVassalClan(otherClan)) return true;              // 不是附庸 ⇒ 放行

                string name = VassalLogName(otherClan);
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "「{0}」是你的附庸家族，不能对他动武。", name)));
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸外交] 拦下对附庸「{0}」的敌对行动 —— 他不是你的敌人", name));
                return false;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "敌对行动拦截异常（已放行）: " + ex.Message);
                return true;
            }
        }

        /// <summary>取一支部队所属的家族（`Clan.MapFaction` 在无王国时就是它自己；有王国时退回领袖家族）</summary>
        private static Clan ResolvePartyClan(PartyBase party)
        {
            try
            {
                Clan c = party.MapFaction as Clan;
                if (c != null) return c;
            }
            catch { }
            try
            {
                Hero leader = party.LeaderHero;
                if (leader != null) return leader.Clan;
            }
            catch { }
            return null;
        }

        // ══════════════════════ ③ 拦「附庸家族被销毁」══════════════════════

        /// <summary>
        /// Prefix：附庸家族**不允许被销毁**（维护者：「如果没有加入其他帝国就有可能失踪覆灭」）。
        /// ⚠️ 最常见的触发是**家族领袖阵亡**（`KillCharacterAction:137 ⇒ DestroyClanAction.ApplyByClanLeaderDeath`）
        ///   ⇒ 拦下后家族与骑士领仍在、记录不脏，玩家还能在面板上看到他/收回封地。
        /// ⚠️ 副作用（如实写在这里）：领袖已死时家族会处于**无领袖**状态 ——
        ///   `Clan.Gold => Leader?.Gold ?? 0` ⇒ 金库读作 0（我们的代码本来就 null-safe）。
        ///   真要"传承"（自动选新领袖）是另一件事，需要维护者另外拍板，本类不做。
        /// </summary>
        /// <summary>已经为哪个 AI 侍从家打过"拦下销毁"的永久日志（防每天刷屏；超上限清空重来）</summary>
        private static readonly HashSet<string> _aiBlockLogged = new HashSet<string>();

        private static bool BlockDestroyClanPrefix(Clan destroyedClan)
        {
            try
            {
                if (IsPlayerVassalClan(destroyedClan))
                {
                    // ⭐ 拦下销毁之后必须**立刻补位** —— 否则家族变成"无领袖但仍占名额"的僵尸
                    //   （原生 `KillCharacterAction` 的顺序是 MakeDead ⇒ DestroyClanAction ⇒ OnHeroKilled，
                    //    此刻领袖已死、继承人事件还没派发 ⇒ 这里是唯一能原地继承的时机）。
                    string heir;
                    if (VassalClanManager.TryInheritLeader(destroyedClan, out heir))
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "[附庸外交] 拦下家族销毁：{0} 是你的附庸；领袖已阵亡 ⇒ 继承给 {1}（家族与骑士领继续）",
                            VassalLogName(destroyedClan), heir));
                    }
                    else
                    {
                        VassalClanManager.RetireClan(VassalClanManager.FindByClanId(destroyedClan.StringId),
                            "领袖阵亡且无继承人");
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "[附庸外交] 拦下家族销毁：{0} 是你的附庸；领袖已阵亡且无继承人 ⇒ 家族退出（骑士领回收）",
                            VassalLogName(destroyedClan)));
                    }
                    return false;
                }

                // ⭐⭐  修（维护者报「AI 侍从家读档后整族覆灭、成员已失踪」）：
                //   AI 领主的侍从家以前**没有被这段保护覆盖**（2.0ak 把本类收窄成"只对玩家附庸生效"时漏了这一侧），
                //   于是原生 FactionDiscontinuationCampaignBehavior 那条规矩（无王国 + 无封地 ⇒ 28 天后整族抹掉）
                //   一旦轮到它们，就是家族连同**全部成员**一起消失。
                //   ⇒ 现在只要**宗主还活着、且宗主还有王国**，就一并保住（侍从家本该随宗主存亡；宗主没了就放行）。
                VassalClanRecord aiRec = MeritAiVassalService.FindAiVassalRecord(destroyedClan);
                if (aiRec != null)
                {
                    Clan suzerain = VassalClanManager.ResolveClan(aiRec.SuzerainClanId);
                    var suzKingdom = (suzerain != null) ? suzerain.Kingdom : null;
                    if (suzerain != null && suzKingdom != null)
                    {
                        if (!_aiBlockLogged.Contains(aiRec.ClanId))
                        {
                            if (_aiBlockLogged.Count > 200) _aiBlockLogged.Clear();
                            _aiBlockLogged.Add(aiRec.ClanId);
                            MeritDebug.LogPermanent("AI附属", string.Format(
                                "★拦下销毁★ AI 侍从家「{0}」(ClanId={1}) 被原生要求销毁；宗主 {2} 仍在「{3}」⇒ 已跳过（否则全家成员会被一起抹掉）。调用方栈：{4}",
                                aiRec.ClanNameSnapshot ?? aiRec.ClanId, aiRec.ClanId,
                                VassalLogName(suzerain),
                                suzKingdom.Name != null ? suzKingdom.Name.ToString() : suzKingdom.StringId,
                                CallerFrames()));
                        }
                        // ⭐ AI 侍从家同样补位（宗主还在就继续存在；无继承人 ⇒ 走统一退出出口）
                        string aiHeir;
                        if (VassalClanManager.TryInheritLeader(destroyedClan, out aiHeir))
                        {
                            MeritDebug.Log("AI附属", string.Format(
                                "[AI附属] {0} 领袖阵亡 ⇒ 继承给 {1}（原生化销毁动作已跳过）",
                                aiRec.ClanNameSnapshot ?? aiRec.ClanId, aiHeir));
                        }
                        else
                        {
                            VassalClanManager.RetireClan(aiRec, "领袖阵亡且无继承人");
                        }
                        return false;
                    }
                }

                return true;
            }
            catch { return true; }
        }

        /// <summary>取调用方栈的前几帧（只在我们真的拦下东西时调，不是热路径）</summary>
        private static string CallerFrames()
        {
            try
            {
                var st = new System.Diagnostics.StackTrace(1, false);
                var sb = new System.Text.StringBuilder();
                int n = 0;
                for (int i = 0; i < st.FrameCount && n < 6; i++)
                {
                    var m = st.GetFrame(i)?.GetMethod();
                    if (m == null) continue;
                    string cls = (m.DeclaringType != null) ? m.DeclaringType.Name : "?";
                    if (sb.Length > 0) sb.Append(" ← ");
                    sb.Append(cls).Append('.').Append(m.Name);
                    n++;
                }
                return sb.ToString();
            }
            catch { return "?"; }
        }

        // ══════════════════════ ④ 位置与建队守卫（ 深夜，维护者拍板 A + B）══════════════════════

        /// <summary>
        /// 【A】拦掉原生**每天把附庸家族的无部队成员传送走**。
        ///
        /// 【反编译事实】`HeroSpawnCampaignBehavior.cs:120-142`（`OnHeroDailyTick`）：
        ///   `else if (hero.IsActive && CanHeroMoveToAnotherSettlement(hero))`
        ///   ⇒ `settlement = FindASuitableSettlementToTeleportForHero(hero, 10f);`
        ///   ⇒ `TeleportHeroAction.ApplyImmediateTeleportToSettlement(hero, settlement);` ← **当天就被搬走**
        ///   而 `CanHeroMoveToAnotherSettlement`（`:161-168`）的放行判据里，**第一条就是**
        ///   `hero.Clan != Clan.PlayerClan` ⇒ **只针对非玩家家族**（我们的附庸家族整个在射程内），再叠加
        ///   `PartyBelongedTo == null`（无部队）+ `GovernorOf == null` + `IsPartyLeader == false`
        ///   + `CurrentSettlement?.Town == null`（**住在村庄**）
        ///   ⇒ **正好就是我们设计的「住骑士领的无部队成员」**（配偶 / 流动头人）⇒ 每天被搬走一次。
        ///   ⚠️ 族长没事，是因为他有领主部队（`PartyBelongedTo != null`）⇒ 判据不成立。
        ///
        /// ⇒ 本 Prefix 返回 false = 原生认为"**他不能搬走**"（那条每日传送被跳过）；
        ///   他的位置由我方 `MarriageSpouseService` 的每日巡检统一负责（安置回骑士领）。
        /// ⚠️ 只拦「非玩家家族 + 无部队」的人，**其它英雄一概放行**（原生行为一行不改）。
        /// </summary>
        private static bool BlockVassalHeroRelocatePrefix(Hero hero)
        {
            try
            {
                if (hero == null) return true;
                if (hero.PartyBelongedTo != null) return true;         // 有部队 ⇒ 原生本来也不会搬他
                if (!IsPlayerVassalClan(hero.Clan)) return true;        // 不是附庸家族的人 ⇒ 放行原生
                LogVassalRelocateBlockedOncePerDay(hero);
                return false;
            }
            catch { return true; }                                      // ⚠️ 异常一律放行（绝不吞掉原生行为）
        }

        /// <summary>
        /// 【B】拦掉原生**给附庸家族自动建队**。
        ///
        /// 【反编译事实】`HeroSpawnCampaignBehavior.cs:175-201`（`ConsiderSpawningLordParties`；由
        /// `OnNonBanditClanDailyTick ⇒ TrySpawnHeroesAndParties` 每天调 —— ⚠️ 那条路的开头只排除
        /// `Clan.PlayerClan`，**附庸家族不在此列**）：
        ///   按 `ClanTierModel.GetPartyLimitForTier(clan, clan.Tier)` 算栏位 ⇒ 没满就
        ///   `GetBestAvailableCommander(clan)` 挑一个"**家族里没部队的领主**"
        ///   （`:208-236` 判据含 `PartyBelongedTo == null && Occupation == Lord`）⇒ `SpawnLordParty(那个人)` **直接给他建队**。
        ///   ⚠️ 分数门槛那行 `(hero.GovernorOf == null) ? 500f : 0f` —— 光这 500 分就过 `> 100f` ⇒ **必建**。
        /// ⇒ 这跟我们的「**按家族等级发放带兵栏位**」（`MarriageSpouseService`）是**两套口径打架**：
        ///   我们打算让配偶住骑士领当流动头人，原生却可能直接把他拉去当领主带队。
        /// ⇒ 本 Prefix 返回 false = **附庸家族的建队完全交给我方机制**（原生一行不插手）。
        /// </summary>
        private static bool BlockVassalPartySpawnPrefix(Clan clan, bool isNewGame)
        {
            try
            {
                if (!IsPlayerVassalClan(clan)) return true;             // 不是附庸家族 ⇒ 放行原生
                LogVassalPartySpawnBlockedOncePerDay(clan);
                return false;
            }
            catch { return true; }
        }

        // ── 上面两处的日志节流：`DailyTick` 每天每英雄 / 每家族各调一次，不去重会刷屏（本项目踩过的坑）──
        private static readonly HashSet<string> _relocateBlockedLogged = new HashSet<string>();
        private static readonly HashSet<string> _partySpawnBlockedLogged = new HashSet<string>();
        private static int _positionLogDay = -1;

        private static void ResetPositionLogDayIfNeeded()
        {
            int day = (int)CampaignTime.Now.ToDays;
            if (day == _positionLogDay) return;
            _positionLogDay = day;
            _relocateBlockedLogged.Clear();
            _partySpawnBlockedLogged.Clear();
        }

        /// <summary>给量具：谁被拦下了、他现在住哪（维护者排查"人怎么不在村里"时直接搜这行）</summary>
        private static void LogVassalRelocateBlockedOncePerDay(Hero hero)
        {
            try
            {
                ResetPositionLogDayIfNeeded();
                if (!_relocateBlockedLogged.Add(hero.StringId)) return;
                string where = (hero.StayingInSettlement != null && hero.StayingInSettlement.Name != null)
                    ? hero.StayingInSettlement.Name.ToString() : "（不在任何定居点）";
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 拦下「把 {0} 搬走」：他是附庸家族的无部队成员，位置由我方巡检负责（原生日传送已跳过）｜现在住 {1}",
                    hero.Name != null ? hero.Name.ToString() : hero.StringId, where));
            }
            catch { }
        }

        private static void LogVassalPartySpawnBlockedOncePerDay(Clan clan)
        {
            try
            {
                ResetPositionLogDayIfNeeded();
                if (!_partySpawnBlockedLogged.Add(clan.StringId)) return;
                MeritDebug.Log(LogTag, string.Format(
                    "[附庸] 拦下原生给附庸家族建队：{0} —— 他的带兵栏位由我方按家族等级发放（原生日建队已跳过）",
                    VassalLogName(clan)));
            }
            catch { }
        }

        // ══════════════════════ ⑤ 每日巡检（纠偏 + 量具）══════════════════════

        /// <summary>
        /// 每日巡检（由 `VassalEstateDailyService` 的日结算调用）：
        /// · ① 若某个附庸与玩家家族**处于交战状态** ⇒ 强制 `SetNeutral`（"附庸不打宗主"）；
        /// · ② 若某个附庸**挂在了非玩家的王国**上（旧档遗留 / 我们上线之前跑掉的）⇒ 拉回来
        ///   （玩家有王国 ⇒ 并回玩家王国；玩家无王国 ⇒ 脱离王国回归独立）。
        /// ⚠️ 只在**真的纠偏**时打日志（每日巡检不能刷屏）。
        /// </summary>
        /// <summary>
        /// ⭐ **立即同步**（维护者  要求）：玩家**转换阵营的当场**就把附庸一起带过去 ——
        /// 否则会有"敌对真空期"：玩家进了新王国、附庸还挂旧王国，若新旧王国正交战，
        /// 附庸当场变成敌人，而要等**次日**每日巡检才纠正（那一整天的仗就白打了）。
        ///
        /// ⚠️ **判据完全复用 `DailyGuard`**（交战纠正 + 王国归属纠偏）—— 这里只换入口、多打一行
        ///   "为什么现在跑"，**绝不另写一套判据**（两套口径早晚分裂，这正是本项目反复吃的亏）。
        /// ⚠️ 触发点：`MeritCampaignBehavior.OnClanChangedKingdom`（玩家家族换王国）/ `OnKingdomCreated`（建国）。
        /// ⚠️ 幂等：`DailyGuard` 只在"归属与玩家不一致"时才动手 ⇒ 连调多次无害。
        /// </summary>
        public static void SyncNowForPlayerKingdomChange(string reason)
        {
            try
            {
                MeritModSubModule.LogInfo(string.Format(
                    "[附庸外交] 玩家阵营变化（{0}）⇒ 立即同步全部附庸（不等每日巡检）", reason));
                DailyGuard();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸外交：即时同步异常", ex);
            }
        }

        public static void DailyGuard()
        {
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return;

                int neutralFixed = 0, kingdomFixed = 0;
                // ⚠️⚠️  修正：**只遍历 `PlayerVassals`**（= 宗主是玩家家族的记录）。
                //   原先是 `VassalClanManager.Vassals`（里面同时装 AI 附庸）⇒ 下面的「王国归属纠偏」
                //   会把 AI 附庸的 `expected` 算成**玩家王国**，于是把它们从自己的宗主王国里揪出来、
                //   塞进玩家王国（玩家没王国时则强制脱离）—— 表现就是「附属家族的政治立场跟着玩家走」。
                //   AI 附庸的阵营由 `MeritAiVassalService` 建族时并入宗主王国 + 原生外交负责，本类不得插手。
                foreach (VassalClanRecord rec in VassalClanManager.PlayerVassals)
                {
                    if (rec == null || !rec.IsActive) continue;
                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null) continue;

                    // ① 不允许交战
                    try
                    {
                        if (FactionManager.IsAtWarAgainstFaction(pc, clan))
                        {
                            FactionManager.SetNeutral(pc, clan);
                            neutralFixed++;
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸外交] {0} 与你处于交战状态 ⇒ 已恢复中立（附庸不打宗主）", rec.ClanNameSnapshot));
                        }
                    }
                    catch { }

                    // ② 王国归属纠偏（⭐ 建国之后这一步就是把附庸"变成友方"的关键）
                    //    ⚠️ 必须走原生 `ChangeKingdomAction` 而不是直接赋 `Clan.Kingdom`：
                    //       原生动作才会维护 `Kingdom.Clans` 列表、并同步外交战争状态
                    //       （`FactionHelper.AdjustFactionStancesForClanJoiningKingdom`）。
                    //    ⚠️ `showNotification: false` —— 这是每日巡检，不能天天弹通知。
                    //    ⚠️ 我们自己的守卫对"加入玩家自己的王国"是放行的（见 `BlockJoinKingdomPrefix`）。
                    try
                    {
                        Kingdom expected = pc.Kingdom;                 // ⚠️ 玩家没王国时就是 null
                        if (clan.Kingdom != expected)
                        {
                            string before = clan.Kingdom != null && clan.Kingdom.Name != null
                                ? clan.Kingdom.Name.ToString() : "独立（无王国）";
                            if (expected != null)
                                ChangeKingdomAction.ApplyByJoinToKingdom(clan, expected, default(CampaignTime), false);
                            else
                                ChangeKingdomAction.ApplyByLeaveKingdom(clan, false);
                            kingdomFixed++;
                            MeritDebug.Log(LogTag, string.Format(
                                "[附庸外交] {0} 的归属由「{1}」纠正为「{2}」（{3}）",
                                rec.ClanNameSnapshot, before,
                                expected != null && expected.Name != null ? expected.Name.ToString() : "独立（玩家暂无王国）",
                                expected != null ? "加入你的王国 ⇒ 与你是友军" : "脱离王国"));
                        }
                    }
                    catch (Exception kex)
                    {
                        MeritDebug.Log(LogTag, string.Format("[附庸外交] {0} 归属纠偏失败: {1}", rec.ClanNameSnapshot, kex.Message));
                    }
                }

                if (neutralFixed > 0 || kingdomFixed > 0)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[附庸外交] 每日巡检：纠正交战 {0} 起｜纠正归属 {1} 起", neutralFixed, kingdomFixed));
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "每日巡检异常: " + ex.Message); }
        }
    }
}
