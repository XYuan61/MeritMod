using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【四大战功横幅】（维护者：「让士兵在触发四大战功时可以弹出这个提示一下，
    /// 比如说'头像+士兵名字+兵种名字+触发XXXX'，斩将可以加敌将名称，陷阵可以加杀敌数量，增加战场氛围」）
    ///
    /// ── 为什么走这条路（不是地图通知条）──
    ///   维护者记忆里"能展示头像的弹窗"实际是**两条不同的线**：
    ///   ① 地图通知条（`MapNotificationItemBaseVM` 28 个子类，含"与 XXX 开战"）—— 实测**没有任何头像位**，
    ///      只有固定 sprite 圆环图标（子类目录全文搜 `ImageIdentifier|CharacterCode` = 0 命中，prefab 里也没有）；
    ///   ② **横幅/快讯**（`MBInformationManager.AddQuickInformation`）—— 第三参数给 `BasicCharacterObject`
    ///      就带头像：`GauntletGameNotification`（GlobalLayer）→ `GameNotificationVM.AddGameNotification`
    ///      → `GameNotificationItemVM.Announcer` = `CharacterImageIdentifierVM(CharacterCode.CreateFrom(...))`，
    ///      prefab 里 `AnnouncerImageIdentifier` 是 127×94.77 的固定头像框、`HideWhenNull=true`（没头像自动隐藏）。
    ///   ⇒ 我们只用 ②，**不新建 UI、不碰 KV/存档**（`AddQuickInformation` 只往队列里加一条，不进 `_mapNotices`）。
    ///
    /// ── 文案（维护者  选定「A 战报式」）──
    ///   · 斩将：`「维护者」（诺德负盾伙友）阵斩敌将加文！`
    ///   · 夺旗：`「维护者」（诺德负盾伙友）阵斩敌方掌旗官，夺旗！`
    ///   · 陷阵：`「维护者」（诺德负盾伙友）单场杀敌12人，陷阵破敌！`
    ///   · 先登：`「维护者」（诺德负盾伙友）率先登上城头，先登！`
    ///   人话前缀复用 `MeritCombatRoleService.DescribeVeteran`（= 职位/「名字」（兵种名）），与日志同一口径。
    ///   ⚠️ 侍从/英雄没有"兵种"，只写 `「名字」`（他们是具体的人，不是兵种单位）。
    ///
    /// ── 三条硬约束 ──
    ///   ① **`{=!}` 前缀**：本工作区既定文本规范（不做本地化查找、原样显示），否则中文会被当本地化键；
    ///   ② **额外时长必须给**：`GameNotificationVM.GetNumberOfWords` 按空白分词 ⇒ 整段中文只算 1 个词 ⇒
    ///      默认只有约 1.1 秒；本类固定 `3000ms` 补偿，不然玩家根本看不清；
    ///   ③ **文案要唯一**：`GameNotificationVM.AddGameNotification` 会**按文本去重**（同文本在队里直接丢弃）
    ///      ⇒ 本类再叠一层"本场同文案只弹一次"，重复的那条**打日志留痕**，不静默。
    ///
    /// ⚠️ 只在 **Mission（实战）** 里有意义：坐镇没有 Agent、也没有战场，天然不弹（结算时战功照记）。
    ///
    /// ── 🔴 抢占：新消息顶掉旧消息（ 维护者：「都想做成横幅，那就新的挤掉旧的吧。其他不变」）──
    ///   病根（实测  15:09—15:11 那场）：原生 `GameNotificationVM` **只有一条槽**
    ///   （`GameNotificationVM.cs:17`），`AddGameNotification` 遇到"当前正在显示"就**无条件塞进队列尾部**
    ///   （`:310`），不顶掉；而单条要占 `0.6 + 3.0 ≈ 3.6 秒`（`:31`），喊话却 1.5 秒就来一条
    ///   ⇒ **生产快于消化，结构性必然积压**。积压的战功横幅要等十几秒才轮到，
    ///   场景一切走还被 `OnFinalize → ClearNotifications` 直接丢弃 —— 这就是维护者看到的"被压住"。
    ///   ⇒ 本版改为**抢占**：推新横幅前，若原生槽正被「非过场对话」占着，就调 `ClearNotifications()`
    ///      （原生 public 方法，行为 = `_items.Clear() + GotNotification=false`）把旧横幅**当场掐掉**；
    ///      新横幅随即成为 Current（`AddGameNotification` 走 `!GotNotification` 分支 `:313-315`）。
    ///
    ///   ⚠️ **优先级三档**（ 第二轮定，常量 `PriorityBattle` / `PriorityShout` / `PriorityPraise`）：
    ///      · `PriorityBattle`（战功横幅：斩将/夺旗/陷阵/先登/救回）—— 最高，**抢**一切非对话横幅；
    ///      · `PriorityShout`（普通喊话：指令/职位/兜底）—— 高频氛围，遇到战功横幅**直接丢**（`│让位│`）；
    ///      · `PriorityPraise`（战功表彰：队长夸立功者）—— 遇到战功横幅**排队等它播完**（`│排队│`），**不丢**。
    ///      🔴 为什么必须有第三档：**斩将横幅和"队长夸他"是同一瞬间发生的**，表彰若按普通喊话处理，
    ///      会被让位规则当场丢掉 ⇒ 那句夸奖永远弹不出来（第一轮这么白改了一次，第二轮踩到并修掉）。
    ///      "当前是不是我们的战功横幅"**不猜标签**，只拿 `CurrentNotification.GameNotificationText`
    ///      与 `_lastPushedText` **文本比对** —— 别人推的横幅文本必然不同 ⇒ 判为非我方 ⇒ 允许抢。
    ///
    ///   ⚠️ **过场对话（`IsDialog`）一律不抢**：那类自带 `+10000 秒` 的时长（`:42-45`），
    ///      抢掉会让剧情对话直接消失。
    ///
    ///   ⚠️ **拿原生 VM 只走反射、不 patch**：`GauntletGameNotification.Current` 是 `protected static`、
    ///      `_dataSource` 是 `protected` 字段（v1.3 反编译 `:13/:19` 与 v1.4 **结构一致**）。
    ///      ⇒ 只缓存 `PropertyInfo`/`FieldInfo`，**不缓存实例**（场景切换会重建 VM，缓存实例会指向废对象）。
    ///      ⛔ 绝不 patch `AddGameNotification` —— 那会连别的 mod 和原生横幅一起改，冲突面太大。
    /// </summary>
    internal static class MeritBattleNotification
    {
        /// <summary>横幅停留时长（毫秒）。⚠️ 中文分词问题见类注释 ②</summary>
        private const int ExtraTimeMs = 3000;

        /// <summary>
        /// 🛡 **兜底上限（不是设计上限）** ——  维护者定：
        /// 「这个上限是必须的吗？按理来说这种有没有上限都无所谓，我觉得你设个50000保底就行」。
        ///
        /// ⚠️ 为什么当初会有 12 条：老口径下三大战功都是**一局只可能触发一两次**的稀有事件，
        ///   设上限纯粹是防"某段代码写错导致每帧刷一条"这种事故。**正常战斗根本碰不到它。**
        /// ⚠️ 为什么现在放开到 50000：陷阵从"一局一次"改成了"每 10 人一条"，
        ///   它天然是高频事件 ⇒ 再用稀有事件的额度去卡它，就是拿错尺子量（实测玩家杀到 380 人，
        ///   12 条额度在第 130 人就到期，后面 26 条全被丢）。
        /// ⚠️ 50000 = 相当于"不设"，但仍留了一道**兜底**：真出事故时 `│超上限跳过│` 还能把日志和
        ///   原生队列按住，不至于一场打下来日志几万行。⇒ **这是保险丝，不是配额。**
        /// </summary>
        private const int SafetyCapPerBattle = 50000;

        /// <summary>一场最多弹几条（= 兜底上限，见 `SafetyCapPerBattle`）；按类别分开计数只为统计可读</summary>
        private const int MaxPerBattle = SafetyCapPerBattle;

        /// <summary>
        /// 「救回」横幅的每场计数上限（**与战功分开计数**，只为让汇总行能分别读出三类各弹了多少）。
        /// ⚠️  起上限统一为兜底值：救回是被动事件，大战几十次完全正常，不该被卡。
        ///    实测参考（ 1 场 73 vs 1780）：插手 47 次、救回 2 次。
        /// </summary>
        private const int SavedPerBattle = SafetyCapPerBattle;

        /// <summary>
        /// 「陷阵」横幅的每场计数上限（每跨 10 人一条 ⇒ 高频，见 `SafetyCapPerBattle` 的说明）。
        /// ⚠️  曾设 40，维护者当场指出"这种有没有上限都无所谓" ⇒ 统一为兜底值。
        /// </summary>
        private const int BreakFormationPerBattle = SafetyCapPerBattle;

        /// <summary>音效：留空 = 用游戏默认；原生关系变化提示用的是 `event:/ui/notification/relation`，这里不抢那个音</summary>
        private const string SoundPath = "";

        private static int _shownThisBattle;
        private static int _savedShownThisBattle;   // 【救回】本场已弹条数（与战功名额分开算）
        private static int _bfShownThisBattle;      // 【陷阵】本场已弹条数（每 10 人一档 ⇒ 独立名额，见 BreakFormationPerBattle）
        private static int _playerKillCount;        // 【玩家本人】本场击杀数（玩家没有 VeteranRecord，单独计数判陷阵）
        private static int _skippedDuplicate;
        private static int _skippedOverLimit;
        private static readonly HashSet<string> _shownTexts = new HashSet<string>();

        // ── 抢占（，见类注释「抢占」段）──
        private static int _skippedByPriority;      // 因优先级让位：当前显示战功横幅时，喊话直接丢
        private static int _skippedByToggle;       // 因「战功横幅通知」总开关关闭而静默（ 晚·九）
        private static int _preemptedCount;         // 抢占次数：真的把上一条掐掉了
        private static string _lastPushedText;      // 最后一条成功推上去的文本（判"当前槽里是不是我们的"）
        private static int _lastPushedPriority;     // 最后一条的优先级（见 Priority* 常量）

        // ── 横幅优先级（ 第二轮）──
        // ⚠️ 为什么要有三档：斩将横幅弹出来时，队长那句"夸奖"如果按普通喊话处理会被**让位规则直接丢掉**
        //   ⇒ 那这句夸奖几乎永远弹不出来（斩将和夸奖是同一瞬间发生的）。所以表彰单独一档：让位但**排队**。
        internal const int PriorityBattle = 0;      // 战功横幅（斩将/夺旗/陷阵/先登/救回）—— 最高，抢一切
        internal const int PriorityShout = 1;       // 普通喊话（指令/职位/兜底）—— 高频氛围，遇到战功横幅直接丢
        internal const int PriorityPraise = 2;      // 战功表彰（队长夸立功者）—— 遇到战功横幅**排队等它播完**，不丢

        // 反射句柄只缓存 PropertyInfo/FieldInfo，**不缓存 VM 实例**（场景切换会重建 VM）
        private static PropertyInfo _nativeCurrentProp;
        private static FieldInfo _nativeDataSourceField;
        private static bool _nativeHandleResolved;

        /// <summary>本场每人击杀计数（判"陷阵"用；与结算侧 `row.Kills >= BreakFormationThreshold` 同一口径）</summary>
        private static readonly Dictionary<VeteranRecord, int> _killsByRec = new Dictionary<VeteranRecord, int>();

        /// <summary>本场是否已打过"横幅不可用"的提示（不刷屏）</summary>
        private static bool _loggedUnavailable;

        /// <summary>本场是否「竞技场类战斗」（锦标赛 / 竞技场练习赛）⇒ 这类战斗**不弹战功横幅**（维护者口径）。
        /// null = 本场还没判过（`BeginBattle` 会清回 null，`Fire` 首次调用时判一次并缓存）。</summary>
        private static bool? _arenaMission;

        /// <summary>本场因「竞技场类战斗」静默掉的横幅条数（只用于收尾统计留痕）</summary>
        private static int _skippedArena;

        /// <summary>
        /// 判「这场是不是竞技场类战斗」。⛔ 维护者口径：**竞技场里不要弹战功横幅**。
        /// 三条判据（任一命中即算）：
        /// ① `Mission.Mode == MissionMode.Tournament`（锦标赛全程）；
        /// ② 存在 `ArenaPracticeFightMissionController`（竞技场练习赛）；
        /// ③ 存在任何类名含 `Tournament` 的 MissionBehavior（射箭 / 骑枪锦标赛等变体）。
        /// ⚠️ 用**类名**判而不直接引用类型：`ArenaPracticeFightMissionController` 在 SandBox 程序集里，
        ///    不为一个"要不要弹横幅"去多挂一个模块依赖。
        /// </summary>
        private static bool IsArenaClassMission()
        {
            if (_arenaMission.HasValue) return _arenaMission.Value;
            bool r = false;
            try
            {
                Mission m = Mission.Current;
                if (m != null)
                {
                    if (m.Mode == MissionMode.Tournament) r = true;
                    else
                    {
                        List<MissionBehavior> bs = m.MissionBehaviors;
                        if (bs != null)
                        {
                            for (int i = 0; i < bs.Count; i++)
                            {
                                MissionBehavior b = bs[i];
                                if (b == null) continue;
                                string tn = b.GetType().Name;
                                if (tn.IndexOf("ArenaPractice", StringComparison.Ordinal) >= 0
                                    || tn.IndexOf("Tournament", StringComparison.Ordinal) >= 0)
                                { r = true; break; }
                            }
                        }
                    }
                }
            }
            catch { r = false; }
            _arenaMission = r;
            return r;
        }

        /// <summary>
        /// 开一场新的：清计数与去重表。由 `MeritMissionBehavior.OnBehaviorInitialize` 调（与 `BattleLedger.Begin` 同处）。
        /// </summary>
        internal static void BeginBattle()
        {
            _shownThisBattle = 0;
            _savedShownThisBattle = 0;
            _bfShownThisBattle = 0;
            _playerKillCount = 0;
            _skippedDuplicate = 0;
            _skippedOverLimit = 0;
            _shownTexts.Clear();
            _killsByRec.Clear();
            // 抢占计数也要清（不然跨场累加，"让位 N 条"会一场比一场多）
            _skippedByPriority = 0;
            _skippedByToggle = 0;
            _preemptedCount = 0;
            _lastPushedText = null;
            _lastPushedPriority = PriorityBattle;
            // 竞技场判定按场重算（同一进程里打完竞技场可能立刻进真战场）
            _arenaMission = null;
            _skippedArena = 0;
        }

        /// <summary>本场收尾统计（只有真弹过/真跳过了才打，避免每场刷一行）。</summary>
        internal static void LogSummary(string from)
        {
            try
            {
                if (_shownThisBattle <= 0 && _savedShownThisBattle <= 0 && _bfShownThisBattle <= 0
                    && _skippedDuplicate <= 0
                    && _skippedOverLimit <= 0 && _skippedByPriority <= 0 && _preemptedCount <= 0
                    && _skippedArena <= 0) return;
                MeritDebug.Log("战功横幅", string.Format(
                    "本场战功横幅：斩将/夺旗/先登 弹出 {0} 条｜陷阵 {1} 条｜救回 {2} 条｜同文案跳过 {3} 条（原生按文本去重）｜超上限跳过 {4} 条｜抢占 {5} 次｜让位 {6} 条（落盘点={7}）｜竞技场静默 {8} 条",
                    _shownThisBattle, _bfShownThisBattle, _savedShownThisBattle, _skippedDuplicate, _skippedOverLimit,
                    _preemptedCount, _skippedByPriority, from, _skippedArena));
            }
            catch { }
        }

        /// <summary>【斩将】击杀者是我方士兵/侍从，被击杀的是敌方英雄。`label` = 人话前缀。</summary>
        internal static void NotifyLordKill(Agent killerAgent, string label, string lordName,
            string weapon, bool isRanged)
        {
            if (string.IsNullOrEmpty(lordName)) return;
            // 文案改由玩家可编辑的横幅库提供（`names\banners.txt`，见 MeritBannerLibrary）
            // ：按 `IsMissile` 分近战/远程池；`weapon` 由 ResolveWeaponName 保证非空
            string tag = isRanged ? MeritBannerLibrary.TagKillLordRanged : MeritBannerLibrary.TagKillLordMelee;
            bool isRiding = killerAgent != null && killerAgent.HasMount;
            Fire(killerAgent, MeritBannerLibrary.Build(tag, label, lordName, 0, weapon, isRiding), "斩将");
        }

        /// <summary>【夺旗】阵斩敌方掌旗官。</summary>
        internal static void NotifyBanner(Agent killerAgent, string label, string weapon, bool isRanged)
        {
            string tag = isRanged ? MeritBannerLibrary.TagBannerRanged : MeritBannerLibrary.TagBannerMelee;
            bool isRiding = killerAgent != null && killerAgent.HasMount;
            Fire(killerAgent, MeritBannerLibrary.Build(tag, label, null, 0, weapon, isRiding), "夺旗");
        }

        /// <summary>
        /// 【陷阵】按"每人本场击杀数"判：**跨过阈值那一刻**弹一次（不是每人一条、也不重复弹）。
        /// ⚠️ 计数口径必须与结算侧一致：结算看 `row.Kills >= MeritWeights.BreakFormationThreshold`
        ///   （含被打晕的目标），所以这里也在**每次击杀事件**里 +1。
        /// </summary>
        internal static void CountKillForBreakFormation(Agent killerAgent, VeteranRecord rec, string label,
            string weapon, bool isRanged)
        {
            try
            {
                if (rec == null) return;
                int n;
                _killsByRec.TryGetValue(rec, out n);
                n++;
                _killsByRec[rec] = n;

                int threshold = MeritWeights.BreakFormationThreshold;
                if (threshold <= 0 || n < threshold) return;
                // ⭐  维护者：「陷阵那个报数，可以每杀10人进行一次，这样更有氛围而且没多多少」
                //   ⇒ 从"只在正好跨过阈值那一次弹"改成**每跨过一整档都弹**（10 / 20 / 30…）。
                //   ⚠️ 文案里的 `{kills}` 就是当前总数 ⇒ 10/20/30 各不相同，不会被 `_shownTexts` 去重掉。
                //   ⚠️ 战功**结算**不受影响：结算侧仍是 `row.Kills >= 阈值` 记 1 次陷阵，这里只加氛围。
                if (n % threshold != 0) return;
                {
                    string tag = isRanged ? MeritBannerLibrary.TagBreakFormationRanged : MeritBannerLibrary.TagBreakFormationMelee;
                    bool isRiding = killerAgent != null && killerAgent.HasMount;
                    Fire(killerAgent, MeritBannerLibrary.Build(tag, label, null, n, weapon, isRiding), "陷阵");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅·陷阵计数异常", ex);
            }
        }

        /// <summary>【先登】第一个进城的我方士兵（由 `MeritMissionBehavior.TickFirstOverWall` 认到人时调）。</summary>
        internal static void NotifyFirstOverWall(Agent agent, string label, string weapon)
        {
            // 先登一般徒步攀城，但攻城时也可能骑马冲到城下 ⇒ 同样带上骑乘判定
            bool isRiding = agent != null && agent.HasMount;
            Fire(agent, MeritBannerLibrary.Build(MeritBannerLibrary.TagFirstOverWall, label, null, 0, weapon, isRiding), "先登");
        }

        /// <summary>
        /// 【救回】我方士兵本来会阵亡、被命硬（`SoldierSurvivalRules.TryDecide` 的 `savedByArmor`）救下时弹一条。
        ///
        /// ⚠️ 这是**被动事件**：走独立名额（`SavedPerBattle`），不吃四大战功的 12 条上限 ——
        ///    否则大战里几十次救回会把斩将/夺旗这些玩家真正想看的成就挤掉。
        /// ⚠️ **只在 `saved == true` 时调**：普通打晕（本来就不会死）不弹，否则一场会刷屏。
        /// </summary>
        internal static void NotifySavedFromDeath(Agent agent, string label)
        {
            if (string.IsNullOrEmpty(label)) return;
            Fire(agent,
                // 救回这一类的文案**刻意不含 {weapon}**（他是挨打没死，不是用武器做了什么）⇒ 传 null；
                // 也没有骑乘/步战之分 ⇒ isRiding = false
                MeritBannerLibrary.Build(MeritBannerLibrary.TagSavedFromDeath, label, null, 0, null, false),
                MeritBannerLibrary.TagSavedFromDeath, true);
        }

        /// <summary>士兵的"人话前缀"：`职位/「名字」（兵种名）`；档案缺失时退回 `「兵种名」` 之外什么都不编。</summary>
        internal static string LabelForSoldier(VeteranRecord rec, Agent agent)
        {
            try
            {
                if (rec != null) return MeritCombatRoleService.DescribeVeteran(rec);
                // 没绑定到档案（开场几秒 / 该兵种没档案）⇒ 只报兵种，别编名字
                if (agent != null && agent.Character != null && agent.Character.Name != null)
                {
                    string troop = agent.Character.Name.ToString();
                    if (!string.IsNullOrEmpty(troop)) return troop;
                }
            }
            catch { }
            return "一名士兵";
        }

        /// <summary>侍从/英雄的人话前缀：`「名字」`（英雄没有兵种，硬写兵种名只会重复一遍）。</summary>
        internal static string LabelForHero(string heroName)
        {
            if (string.IsNullOrEmpty(heroName)) return "一名侍从";
            return "「" + heroName + "」";
        }

        /// <summary>
        /// 【玩家本人】 维护者：「给玩家也加上横幅，这样很好玩」。
        /// 前缀写成 `你「名字」` —— 与士兵/侍从的 `「名字」` 明确区分，玩家一眼看出这是**自己**打出来的。
        /// ⚠️ 玩家走这条就**不再走** `LabelForSoldier`，否则同一击杀会弹两条不同文案（去重挡不住）。
        /// </summary>
        internal static string LabelForPlayer(string playerName)
        {
            if (string.IsNullOrEmpty(playerName)) return "你";
            return "你「" + playerName + "」";
        }

        /// <summary>
        /// 【玩家本人·陷阵】玩家没有 `VeteranRecord`（那是**士兵**档案），所以 `_killsByRec`
        /// 那套按档案索引的计数用不了 ⇒ 单独按"玩家本人"计一个数，
        /// 阈值仍旧复用 MCM 的 `MeritBreakFormationKillThreshold`（**不新开调参口**）。
        /// </summary>
        internal static void CountKillForPlayerBreakFormation(Agent killerAgent, string label,
            string weapon, bool isRanged)
        {
            try
            {
                _playerKillCount++;
                int threshold = MeritWeights.BreakFormationThreshold;
                if (threshold <= 0 || _playerKillCount < threshold) return;
                // ⭐ ：同 `CountKillForBreakFormation` —— 每跨过一整档都弹（10 / 20 / 30…）
                if (_playerKillCount % threshold != 0) return;
                string tag = isRanged ? MeritBannerLibrary.TagBreakFormationRanged : MeritBannerLibrary.TagBreakFormationMelee;
                bool isRiding = killerAgent != null && killerAgent.HasMount;
                Fire(killerAgent,
                    MeritBannerLibrary.Build(tag, label, null, _playerKillCount, weapon, isRiding),
                    "陷阵");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅·玩家陷阵计数异常", ex);
            }
        }

        /// <summary>
        /// 【武器短语】 探针实测结论：**25/25 条都拿到了真名**（含远程击杀，如 `草原反曲弓`）。
        /// ① 优先 `WieldedWeapon.Item.Name`（真名，最个性化）；
        /// ② 拿不到再退回粗分通名（**不查 `WeaponClass` 枚举**，避免枚举名对不上导致编译/运行问题）；
        /// ③ 最差返回"武器" —— ⚠️ **绝不返回 null/空**：`{weapon}` 若被抹掉会把文案弄成
        ///    「XX 的破开了 YY 的防线」这种语法窟窿。
        /// ⚠️ 远程击杀时 `WieldedWeapon.Item` 给的是**弓名**（探针：`武器名=草原反曲弓`），这是对的；
        ///    但**分池判据必须用 `blow.IsMissile`**，⛔ 别用 `WeaponClass`（远程时它给的是弹药 `Arrow`）。
        /// </summary>
        internal static string ResolveWeaponName(Agent killerAgent, KillingBlow blow)
        {
            try
            {
                if (killerAgent != null)
                {
                    MissionWeapon mw = killerAgent.WieldedWeapon;
                    if (!mw.IsEmpty && mw.Item != null && mw.Item.Name != null)
                    {
                        string n = mw.Item.Name.ToString();
                        if (!string.IsNullOrEmpty(n)) return n;
                    }
                }
            }
            catch { }
            return blow.IsMissile ? "弓箭" : "武器";
        }

        /// <summary>
        /// 给 `MeritBattleShout`（战场喊话）用的推送入口。
        /// 喊话与战功横幅**共用同一条原生队列与同一套同文案去重**（`_shownTexts`），
        /// 但不占用四大战功的 12 条名额（喊话自己有限流，见 `MeritBattleShout`）。
        /// </summary>
        internal static void PushRaw(Agent agent, string body, string tag, int priority = PriorityShout)
        {
            Fire(agent, body, tag, false, priority);
        }

        /// <summary>
        /// 唯一出口：真正把横幅推给原生。所有异常都兜住（这是战斗热路径，绝不能把异常抛回引擎）。
        /// </summary>
        private static void Fire(Agent agent, string body, string tag, bool isSaveNotice = false,
            int priority = PriorityBattle)
        {
            try
            {
                if (string.IsNullOrEmpty(body)) return;

                // ⭐ 维护者口径：**竞技场类战斗（锦标赛 / 竞技场练习赛）不弹战功横幅**。
                //    拦在最前 —— 既不占名额、也不进"超上限/同文案"的统计，本场等于整个横幅静默。
                //    ⚠️ 只影响"弹不弹"：竞技场里的战功记账是否发生是另一条链（`BattleLedger`），本闸不管它。
                if (IsArenaClassMission())
                {
                    _skippedArena++;
                    return;
                }

                // ⭐  晚·九：**战功横幅通知**总开关（MCM「基础功能/界面显示」）。
                //   关掉只影响"弹不弹"：战功记账 / 履历 / 面板数字一律照常（与"超上限跳过"同一语义）。
                if (!MeritModSettings.BattleBannerOn)
                {
                    _skippedByToggle++;
                    return;
                }

                // 名额分三档：救回（被动事件，几十次）/ 陷阵（每 10 人一档，玩家能杀到 300+）/
                // 其余四大战功（斩将 / 夺旗 / 先登）。共用 12 条会让陷阵把斩将一起饿死。
                bool isBf = !isSaveNotice
                    && string.Equals(tag, MeritBannerLibrary.TagBreakFormation, StringComparison.Ordinal);
                int shown = isSaveNotice ? _savedShownThisBattle : (isBf ? _bfShownThisBattle : _shownThisBattle);
                int limit = isSaveNotice ? SavedPerBattle : (isBf ? BreakFormationPerBattle : MaxPerBattle);
                if (shown >= limit)
                {
                    _skippedOverLimit++;
                    MeritDebug.Log("战功横幅", string.Format("│超上限跳过│ {0} {1}", tag, body));
                    return;   // 记账照常，只是不弹
                }

                // ⚠️ 去重**只查不加**：抢占/让位会在下面提前 return，若在这里就 Add 进表，
                //    这条文本下次会被当成"重复"**静默丢掉** ⇒ 必须等它真的推上去了才登记。
                if (_shownTexts.Contains(body))
                {
                    _skippedDuplicate++;
                    MeritDebug.Log("战功横幅", string.Format("│同文案跳过│ {0} {1}", tag, body));
                    return;
                }

                // ⭐  抢占：新消息顶掉旧消息（见类注释「抢占」段）。返回 false = 让位，这条不弹。
                if (!TryPreempt(tag, body, priority)) return;

                BasicCharacterObject co = (agent != null) ? agent.Character : null;
                if (co == null && !_loggedUnavailable)
                {
                    _loggedUnavailable = true;
                    MeritDebug.Log("战功横幅", "★无头像★ 本次拿不到 Agent.Character ⇒ 这条横幅只有文字（头像框会自动隐藏）");
                }

                // ⚠️ `{=!}` = 不查本地化表、原样显示（本工作区既定文本规范）
                MBInformationManager.AddQuickInformation(new TextObject("{=!}" + body), ExtraTimeMs, co, null, SoundPath);

                // 真的推上去了才登记：去重表 + "当前槽里是谁"（后者给抢占判优先级用）
                _shownTexts.Add(body);
                _lastPushedText = body;
                _lastPushedPriority = priority;

                if (isSaveNotice) _savedShownThisBattle++;
                else if (isBf) _bfShownThisBattle++;
                else _shownThisBattle++;
                MeritDebug.Log("战功横幅", string.Format("弹出【{0}】{1}（头像={2}）",
                    tag, body, co != null ? "有" : "无"));
            }
            catch (Exception ex)
            {
                // 横幅只是氛围，**绝不能**因为它把战斗搞崩
                MeritModSubModule.LogError("战功横幅异常（已忽略，战斗继续）", ex);
            }
        }

        /// <summary>
        /// 抢占判定：返回 true = 可以推（必要时已把旧横幅掐掉）；false = 让位，这条别弹。
        /// ⚠️ 拿不到原生 VM 时**不阻塞**（返回 true，退回原生排队）——
        ///    横幅只是氛围，不能因为反射失败就一条都不弹。
        /// </summary>
        private static bool TryPreempt(string tag, string body, int priority)
        {
            try
            {
                GameNotificationVM vm = GetNativeNotificationVm();
                if (vm == null || !vm.GotNotification) return true;   // 槽空 ⇒ 不用抢

                GameNotificationItemVM cur = vm.CurrentNotification;
                if (cur == null) return true;

                // ① 过场对话一律不抢：那类自带 +10000 秒时长，抢掉剧情对话就没了
                if (cur.IsDialog)
                {
                    _skippedByPriority++;
                    MeritDebug.Log("战功横幅", string.Format("│让位│ {0}（当前槽是过场对话，不抢）{1}", tag, body));
                    return false;
                }

                // ② 当前槽里是不是**我们的战功横幅**（文本比对，不猜标签）
                bool curIsOurBattle = _lastPushedPriority == PriorityBattle
                    && !string.IsNullOrEmpty(_lastPushedText)
                    && string.Equals(cur.GameNotificationText, _lastPushedText, StringComparison.Ordinal);

                // ③ 战功表彰遇到战功横幅 ⇒ **排队**（不丢！斩将和"队长夸他"是同一瞬间发生的，
                //    按普通喊话丢弃就等于这句夸奖永远弹不出来 ——  第二轮踩到并修掉）
                if (priority == PriorityPraise && curIsOurBattle)
                {
                    MeritDebug.Log("战功横幅", string.Format("│排队│ {0}（等战功横幅播完再上）{1}", tag, body));
                    return true;   // 不抢占，但仍推送 ⇒ 进原生队列顺序播放
                }

                // ④ 普通喊话（指令/职位/兜底）遇到战功横幅 ⇒ **丢弃**：高频氛围，不抢玩家真正想看的
                if (priority == PriorityShout && curIsOurBattle)
                {
                    _skippedByPriority++;
                    MeritDebug.Log("战功横幅", string.Format("│让位│ {0}（当前正在显示战功横幅，喊话不抢）{1}", tag, body));
                    return false;
                }

                // ⑤ 其余一律抢：ClearNotifications = `_items.Clear() + GotNotification=false`
                //    ⇒ prefab 的 `IsVisible="@GotNotification"` 立刻隐藏，旧横幅当场消失；
                //    紧接着 AddQuickInformation 因 `!GotNotification` 走 :313-315 分支，新条目直接成为 Current。
                string oldText = cur.GameNotificationText;
                vm.ClearNotifications();
                _preemptedCount++;
                MeritDebug.Log("战功横幅", string.Format("│抢占│ 顶掉上一条「{0}」→ 换上 {1} {2}", oldText, tag, body));
                return true;
            }
            catch
            {
                return true;   // 抢占只是优化，任何异常都不影响横幅照常弹
            }
        }

        /// <summary>
        /// 拿原生横幅的 `GameNotificationVM`（**纯反射、不 patch** —— 理由见类注释）。
        /// ⚠️ `GauntletGameNotification.Current` 是 `protected static` 属性、`_dataSource` 是 `protected` 字段；
        ///    v1.3 与 v1.4 结构一致（均已反编译核实）。
        /// ⚠️ 只缓存反射句柄、**不缓存实例**：场景切换会 `new` 一个新 VM，缓存实例会指向废对象。
        /// </summary>
        private static GameNotificationVM GetNativeNotificationVm()
        {
            try
            {
                if (!_nativeHandleResolved || _nativeCurrentProp == null)
                {
                    _nativeHandleResolved = true;
                    Type t = Type.GetType(
                        "TaleWorlds.MountAndBlade.GauntletUI.GauntletGameNotification, TaleWorlds.MountAndBlade.GauntletUI");
                    if (t != null)
                    {
                        _nativeCurrentProp = t.GetProperty("Current",
                            BindingFlags.Static | BindingFlags.NonPublic);
                        _nativeDataSourceField = t.GetField("_dataSource",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                    }
                }
                if (_nativeCurrentProp == null || _nativeDataSourceField == null) return null;

                object layer = _nativeCurrentProp.GetValue(null, null);
                if (layer == null) return null;
                return _nativeDataSourceField.GetValue(layer) as GameNotificationVM;
            }
            catch { return null; }
        }
    }
}
