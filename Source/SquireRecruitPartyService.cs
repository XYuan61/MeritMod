using System;
using System.Collections.Generic;
using System.Globalization;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameState;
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
    /// 「为玩家主动招募指定兵种」——派一支**无队长的专属募兵队**跟随募兵侍从，
    /// 招满「同树」士兵后**侍从与募兵队一起返航**，侍从本人主动开「接收部队」汇报对话、
    /// 玩家点了才打开原生部队管理界面交付，界面关掉后销毁募兵队并把没接走的兵记遣散
    /// （募兵扩展 · 功能 2，方案文档 H 节）。
    ///
    /// 【交互链路】
    ///   带队侍从对话 →「募兵指令」→「替我招募一批士兵。」（非独立带队侍从不出现该选项）
    ///   → `OnSquireConversationLeave()` 后同一调用栈里弹**原生**多选弹窗（`MBInformationManager
    ///     .ShowMultiSelectionInquiry`，照 `SquireOrderPicker` 的写法；它自己处理 Screen 时机，
    ///     没有自建面板「退对话时 TopScreen 可能是将要销毁的 Screen」那个时序坑）
    ///   → 选中一个兵种（列表 = `SquireRecruitSourcePool` 的**真实可招募来源**口径，
    ///     天然「可招募」且含顶级招牌兵）→ `InformationManager.ShowTextInquiry` 填数量（≤100）
    ///   → 建无队长募兵队 → `SetMoveEscortParty(募兵侍从的队)` 跟随 → 侍从在定居点自动募兵
    ///   → 队内总人数 ≥ 需求 → 侍从 + 募兵队一起改跟随玩家返航
    ///   → 双方都进参战半径 → **侍从本人发起汇报对话**（整段只有「接收部队」一个选项）
    ///   → 玩家点「接收部队」→ 关对话、同栈打开原生部队界面（左 = 募兵队、右 = 玩家）
    ///   → 关闭界面（无论接没接人）→ 销毁募兵队 + 剩余兵在士兵档案里记遣散。
    ///
    /// 【为什么汇报对话只能由侍从本人发起】
    ///   募兵队**没有队长**（`CustomPartyComponent`，`Party.LeaderHero == null`），
    ///   而 `SquireReportOpener.TryOpenConversation` 里有一条「队长非空」的硬校验 ⇒
    ///   募兵队自己永远开不了对话。所以返航期间必须把**发起募兵的侍从**一起拉回玩家身边
    ///   （移动由 `SquirePartyBrain` 的 Recruit 分支每帧接管，见 `ShouldSquireReturnForDelivery`），
    ///   他本人所在队有队长，汇报对话才开得起来。
    ///
    /// 【为什么不需要自己写「去哪招」】
    ///   募兵侍从本来就是「自主募兵」的执行者（`SquirePartyBrain.TryAutoRecruit`，每小时 + 每帧两条路径），
    ///   它的目标人数取自 `mp.Party.PartySizeLimit`。我们给募兵队一个**等于本次需求**的人数上限
    ///   （见 `GetRecruitPartySizeLimit`），而侍从队只要「本队 + 本队下属募兵队」还没到需求就会继续招
    ///   ⇒ 侍从去哪、招什么，全部由**既有逻辑**决定，本类一行都不用重写「找村 / 挑兵」。
    ///
    /// 【无队长队的三条硬事实（照 `MeritHallEscortService` / `MeritHallGarrisonService` 的范式）】
    ///   ① `CustomPartyComponent.CreateCustomPartyWithTroopRoster(...)` 那个重载**没有 leader 参数**
    ///      ⇒ 建出来天然 `LeaderHero == null`。**绝不**调 `Ai.DisableAi()`：小募兵队需要原生避战兜底。
    ///   ② `CustomPartyComponent` 的 `StringId` 被原生写死成 `quest_party_template_N`
    ///      （`CustomPartyComponent.cs:66`）⇒ **不能靠 StringId 认队**。本类用**双标记**：
    ///      独立 `customPartyBaseSpeed` 标记值 + 创建时写死的显示名（两者都是原生 `SaveableField`，随档持久）。
    ///   ③ 给它独立的 baseSpeed 还有第二个作用：`SquireFollowPatches` 的加速补丁第一句就按
    ///      `LeaderHero` 判定（`SquireFollowPatches.cs:25-115`），无队长队拿不到侍从那个 ×1.2，
    ///      会被要跟的侍从甩开 ⇒ 用 baseSpeed 补一点基础速度。
    ///
    /// 【雷区（已确认不进）】`SquireFollowBehavior.GetIndependentParty` 末尾有一处裸访问
    ///   `mp.LeaderHero` 的补回逻辑（`SquireFollowBehavior.cs` 里 `HeroPrisonerReleased` 那段）。本队**不在
    ///   `SquireManager.Squires` 里**（它不是侍从队），且本类自始至终不调用 `GetIndependentParty`
    ///   ⇒ 天然不进那条路径。
    /// </summary>
    internal static class SquireRecruitPartyService
    {
        // ───────────────────────── 常量与标记 ─────────────────────────

        /// <summary>玩家可见的队名（同时是**识别标记①**；`CustomPartyComponent._name` 是原生 SaveableField(10)，随档持久）</summary>
        public const string RecruitPartyName = "募兵队";

        /// <summary>
        /// **识别标记②**：专属 `customPartyBaseSpeed`。
        /// ⚠️ 必须与荣军院两支同型自定义队都不同：驻军 = 原生默认 `0`，护民队 = `0.0001f`（`EscortBaseSpeedTag`）。
        /// 这里取 `0.05f`：既当标记，又给无队长队一点基础速度补偿（原生会把它并进部队速度）。
        /// </summary>
        private const float RecruitBaseSpeedTag = 0.05f;
        private const float SpeedEpsilon = 0.000001f;

        /// <summary>数量下限</summary>
        public const int MinNeed = 1;
        /// <summary>数量上限（维护者明确要求：最多 100）</summary>
        public const int MaxNeed = 100;

        /// <summary>
        /// 【 维护者拍板：**取消 30 天超时判定**】
        /// 原 `TimeoutDays = 30`（到天数就强制返航）已删除 —— 它会把**正常在跑**的募兵任务白召回。
        /// 现在只剩「停滞判定」，且停滞也**不返航**：先"强制行动"换村（见下）。
        /// 【维护者更正】指令招募只有「继续跑」与「招满回」两个出口 ⇒
        /// 连续多次强制行动仍零进展时也只记日志、重置计数，继续轮转，**不自动返航**。
        /// </summary>
        /// <summary>【强制行动】停滞一次，强制行动这么多**游戏小时**（0.25 游戏天 = 6 小时）：
        /// 期间不累计停滞检查，让队伍有时间换村赶路。</summary>
        private const int ForceActHours = 6;
        /// <summary>【日志节流】**连续**这么多次「强制行动之后仍然零进展」打一行日志并重置计数
        /// （8 次 × 6 小时 = 2 游戏天）。招到兵就清零。⚠️ 不再返航：只用来提醒「还在跑」。</summary>
        private const int MaxForceActCount = 8;
        /// <summary>停滞兜底：连续这么多次「进了定居点却一个都没多」+「在路上空转」的整点检查 ⇒ 触发强制行动</summary>
        private const int MaxStallChecks = 96;   // 96 游戏小时 = 4 游戏天

        /// <summary>【交付兜底】到位后这么多游戏天还没把交付界面开出来（侍从追不上 / 对话条件一直不满足）
        /// ⇒ 不等汇报对话了，直接弹原生交付界面（保证人一定能交付，不会永久卡在半路）</summary>
        private const int DeliverTimeoutDays = 3;

        /// <summary>【返航兜底】开始返航后这么多游戏天，侍从本人仍未回到玩家身边 ⇒ 不再等他，募兵队单独交付。
        /// 正常情况下他在几小时内就会跟上（`SquirePartyBrain` 每帧给他下跟随指令）。</summary>
        private const int ReturnWaitDays = 15;

        /// <summary>【汇报节流】同一个募兵任务两次**自动**开汇报对话之间至少间隔的游戏小时数。
        /// 玩家关掉对话没点「接收部队」时，隔一小时侍从会再来汇报一次（不会刷屏）。</summary>
        private const int ReportRetryHours = 1;

        // 任务状态（存进 SquireInfo 的扁平字符串）
        public const int StateRecruiting = 1;    // 去招募（跟随募兵侍从）
        public const int StateReturning = 2;     // 已招满，返航（跟随玩家主力）
        public const int StateDelivering = 3;    // 已到位，交付界面已弹出（等玩家接完人）
        private const int StateDelivered = 4;    // 交付界面已关闭 ⇒ 销毁募兵队并清任务

        // ───────────────────────── 任务记录 ─────────────────────────

        /// <summary>
        /// 一条「专属募兵任务」。
        /// **存储**：整体序列化成一行扁平字符串，放进 **`SquireInfo.RecruitPartyLines`**
        /// （`List&lt;string&gt;`，随侍从档案一起 JSON 化进现有分片存档流）。
        /// 【为什么状态必须挂发起方】`CustomPartyComponent` 没有自定义槽位（StringId 被写死），
        /// 只能挂在「下令的那个侍从」身上 —— 这同时天然解决了「存哪个侍从身上」的问题。
        /// 行格式：`squireHeroId|partyStringId|treeId|need|got|startDay|state`
        /// 读档后 `MobileParty` 引用要重解析：按 `partyStringId` 在 `MobileParty.All` 里找。
        /// </summary>
        private sealed class Job
        {
            public string SquireHeroId;
            public string PartyStringId;
            public string TreeId;
            public int Need;
            public int StartDay;
            public int State;

            /// <summary>**累计招到的数量**（不是人数快照）。
            /// ⚠️ 必须用累计计数：侍从队中途打仗减员会把人数据冲掉，用人数差判「招满了没有」会误判。
            /// 由 `ReportRecruited` 每次招募成功后累加。</summary>
            public int Got;

            /// <summary>【新口径】下令那一刻侍从队的人数。临时上限与招募目标都以它为准
            /// （目标人数 = `BaseCount + Need`），保证侍从队装得下要招的人。旧口径恒为 0。</summary>
            public int BaseCount;

            /// <summary>是不是**旧口径**任务（兵进那支无队长募兵队）。
            /// 只为兼容旧存档里正在跑的任务 —— 它们照旧口径收尾（返航 → 交付 → 销毁募兵队 + 剩余兵记遣散）；
            /// 新下达的任务一律 `false`，兵直接进侍从自己的队。</summary>
            public bool IsLegacy { get { return !string.IsNullOrEmpty(PartyStringId); } }

            /// <summary>运行时：连续多少次整点检查没有进展 / 没有出过定居点（不序列化，读档后从零开始）</summary>
            public int StallChecks;

            /// <summary>运行时：**强制行动窗口的截止游戏小时**（0 = 不在窗口中）。
            /// 停滞触发时开窗（`ForceActHours` 小时），窗内不累计停滞检查。不落档。</summary>
            public int ForceActUntilHour;

            /// <summary>运行时：**连续**多少次「强制行动之后仍然零进展」。
            /// 招到兵就清零；累计到 `MaxForceActCount` 打一行日志并重置（**不返航**）。不落档。</summary>
            public int ForceActCount;

            /// <summary>运行时：进入交付状态时的游戏天（-1 = 未进入）。用来给「界面弹不出来」兜底重试。</summary>
            public int DeliverWaitDay = -1;

            /// <summary>运行时：**开始返航**的游戏天（-1 = 未进入返航）。侍从本人迟迟追不上来时用它兜底放行交付。</summary>
            public int ReturnStartDay = -1;

            /// <summary>运行时：**交付界面是否真的开过**（不落档）。
            /// ⚠️ 必须有这个标志：`StateDelivering` 里「`IsPartyScreenOpen() == false` ⇒ 玩家已关掉界面」
            /// 在**汇报对话期间**就成立（那时界面压根还没开），会把队伍连同没接走的兵提前销毁。</summary>
            public bool ScreenOpened;

            /// <summary>运行时：上次成功开启汇报对话的游戏小时（-1 = 还没开过）。
            /// 玩家关掉对话又不点「接收部队」时，由 `CheckDeliverReports` 隔一段时间再开一次。</summary>
            public int LastReportHour = -1;

            /// <summary>运行时：上次给玩家屏幕提示「在等谁」的游戏天（-1 = 还没提示过）。
            /// 纯节流用，不参与状态机 —— 免得两个等待分支每小时刷一次屏。</summary>
            public int NoticeDay = -1;

            public MobileParty Party()
            {
                if (string.IsNullOrEmpty(PartyStringId)) return null;
                try
                {
                    foreach (MobileParty mp in MobileParty.All)
                    {
                        if (mp != null && mp.StringId == PartyStringId) return mp;
                    }
                }
                catch { }
                return null;
            }
        }

        private static readonly List<Job> _jobs = new List<Job>();

        /// <summary>
        /// 本会话**是否已经从存档恢复过任务表**。
        /// ⚠️ `RestoreFinishedModes` 必须靠它兜住：`_jobs` 为空既可能是「真的没有任务」，
        ///    也可能是「任务表还没加载」—— 后者一旦被当成前者，就会把**正在跑的募兵任务**
        ///    误判成「已结束」并把侍从的模式切走（ 实测：读档后侍从变成跟随，
        ///    但任务行还在、对话仍是募兵状态，任务与行为对不上）。
        /// </summary>
        private static bool _jobsLoaded;

        /// <summary>
        /// 【新开战役必须清】`_jobs` 是**静态**任务表，而「开新档」在**同一游戏进程**里做：
        /// 不清的话，旧档的募兵任务会带着**旧档的侍从 id / 队伍 id** 留到新档，
        /// 新档里既找不到对应部队、又会误判状态。`_jobsLoaded` 也一并复位，
        /// 让下一次 `LoadJobs`（新档没有任务行 ⇒ 空表）重新建立基线。
        /// 由 `MeritCampaignBehavior.OnNewGame` 调用。
        /// </summary>
        public static void Clear()
        {
            try
            {
                int n = _jobs.Count;
                _jobs.Clear();
                _jobsLoaded = false;
                if (n > 0)
                    MeritDebug.Log("募兵", string.Format("[新战役] 已清空残留的募兵任务 {0} 条（防跨战役串档）", n));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SquireRecruitPartyService.Clear异常", ex); }
        }

        private const char Sep = '|';

        /// <summary>「选兵种 → 填数量」两步之间的上下文（同一次对话流程内有效，跨帧不需要）</summary>
        private static string _pickTreeId;
        private static string _pickSquireHeroId;

        // ───────────────────────── 识别 ─────────────────────────

        /// <summary>
        /// 这支部队是不是我们的**专属募兵队**。双标记命中任一即可（照 `MeritHallEscortService.HasEscortMark`）。
        /// ⚠️ 绝不用 StringId（被原生写死）；也绝不靠 `LeaderHero`（它本来就是 null）。
        /// </summary>
        public static bool HasRecruitPartyMark(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                if (!mp.IsCustomParty) return false;

                // ① 显示名标记
                try
                {
                    TextObject n = mp.Name;
                    if (n != null && n.ToString() == RecruitPartyName) return true;
                }
                catch { }

                // ② baseSpeed 标记（兜底：万一名子被本地化折腾，这一条仍认得出）
                try
                {
                    CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                    if (cc != null && Math.Abs(cc.CustomPartyBaseSpeed - RecruitBaseSpeedTag) < SpeedEpsilon)
                        return true;
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 若该部队是募兵队，返回它对应的人数上限；否则返回 0（= 不拦截，交给原生）。
        /// 供 `MeritPartySizeLimitModel` 与 `SquirePartyBrain` 共用（普通部队上限只有 20 上下，装不下 100）。
        /// </summary>
        public static int GetRecruitPartySizeLimit(MobileParty mp)
        {
            try
            {
                if (mp == null || !mp.IsCustomParty) return 0;
                if (!HasRecruitPartyMark(mp)) return 0;

                Job job = FindJobByParty(mp);
                // 找不到任务记录（极少数：读档后任务行丢了）也给一个保底，免得 100 人塞不进去
                int need = (job != null && job.Need > 0) ? job.Need : MaxNeed;
                return need < MaxNeed ? MaxNeed : need;
            }
            catch { return 0; }
        }

        /// <summary>募兵队当前人数（拿不到返回 0）</summary>
        public static int CountRecruitParty(MobileParty mp)
        {
            try { return mp != null ? mp.MemberRoster.TotalManCount : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 【给 `SquirePartyBrain.TryAutoRecruit` 用】本侍从名下专属募兵队**还没招满的剩余需求**。
        /// 侍从的募兵目标 = 本队目标 + 本值：募兵队的名额不占侍从队自己的 `PartySizeLimit`，
        /// 不加这一项，侍从会认为「我的人已经够了」而停下，募兵队就永远招不满。
        /// 返回 0 表示该侍从没有在跑的募兵任务（**绝大多数侍从都是这个分支，零影响**）。
        /// </summary>
        public static int GetSubordinateDemand(MobileParty squireParty)
        {
            try
            {
                if (squireParty == null || _jobs.Count == 0) return 0;
                Hero leader = squireParty.LeaderHero;
                if (leader == null || !SquireManager.IsSquire(leader)) return 0;

                int demand = 0;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    // ⚠️ 只算**旧口径**（兵进那支无队长募兵队、不占本队名额）的需求。
                    //    新口径的兵本来就招进本队，名额已由临时上限体现，再加一遍会招过头。
                    if (!j.IsLegacy) continue;
                    if (j.State != StateRecruiting) continue;      // 已经在返航/交付的不再算需求
                    if (j.SquireHeroId != leader.StringId) continue;
                    int left = j.Need - j.Got;
                    if (left > 0) demand += left;
                }
                return demand;
            }
            catch { return 0; }
        }

        // ───────────────────────── 发布指令：对话入口 ─────────────────────────

        /// <summary>
        /// 第一步：弹「选兵种」原生多选弹窗（**在 `OnSquireConversationLeave()` 之后调用**）。
        /// 列表 = `SquireRecruitSourcePool` 的**真实可招募来源**口径（本世界权贵志愿兵池 ∪ 池的后代），
        /// 所以「可招募」这件事是数据保证的；口径本身含顶级招牌兵（它们虽不在池里，
        /// 但池里的兵沿升级链真能长上去，玩家选的就是「兵种树」）。
        /// </summary>
        public static void OpenTroopPicker(Hero squireHero)
        {
            try
            {
                if (squireHero == null) return;
                SquireInfo info = SquireManager.GetSquireByHero(squireHero);
                if (info == null) return;

                if (FindJobBySquire(info.HeroStringId) != null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("{0} 手上的募兵任务还没结束，等他回来再说吧。", squireHero.Name)));
                    return;
                }

                // 开面板前丢一次池快照：玩家刚在别处招过兵不触发任何事件、日号也不变（照面板 VM 的注释）
                SquireRecruitSourcePool.InvalidateSnapshot();
                SquireRecruitSourcePool.Stats stats;
                // 【虚空补兵】候选列表改为「全部可达兵种」：兵是我们生成的，不再要求「当前世界真有来源」。
                SquireRecruitSourcePool.Pool pool = SquireRecruitSourcePool.Build(info, true, out stats);

                var elements = new List<InquiryElement>();
                int n = 0;
                for (int gi = 0; gi < pool.Groups.Count; gi++)
                {
                    SquireRecruitSourcePool.TroopGroup g = pool.Groups[gi];
                    if (g == null || g.Troops == null) continue;
                    for (int i = 0; i < g.Troops.Count; i++)
                    {
                        SquireRecruitSourcePool.Candidate c = g.Troops[i];
                        if (c == null || string.IsNullOrEmpty(c.Id)) continue;
                        // 【虚空补兵·文案】不再显示「可招 / 升级 · N 处」：兵是我们生成的，
                        //   世界池里有没有这个兵早已无关；只剩「档位」对玩家有意义（排序也按它）。
                        string detail = string.Format("（档位 {0}）", c.Tier);
                        elements.Add(new InquiryElement(c.Id, c.Name + detail, null));
                        n++;
                    }
                }

                if (n == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "没有可选的兵种，这次募兵派不出去。"));
                    MeritDebug.LogPermanent("募兵", "[募兵] 候选池为空：没有任何可选兵种");
                    return;
                }

                // 名单很长（几十~几百项）而玩家要的是「树上的最高位阶」⇒ 档位降序，招牌兵在最上面
                elements.Sort(delegate (InquiryElement a, InquiryElement b)
                {
                    int ta = TierOfElementId(a.Identifier as string);
                    int tb = TierOfElementId(b.Identifier as string);
                    if (ta != tb) return tb.CompareTo(ta);
                    return string.CompareOrdinal(a.Title ?? "", b.Title ?? "");
                });

                string squireName = squireHero.Name != null ? squireHero.Name.ToString() : "?";
                var data = new MultiSelectionInquiryData(
                    titleText: "要我替您招募哪种兵？",
                    descriptionText: string.Format(
                        "选定一个兵种，我这就带弟兄们去招这棵树上的兵，招满就回来交给您。\n兵由我备齐，我只去这棵树的产地跑；按档位从高到低排列，共 {0} 种可选。", elements.Count),
                    inquiryElements: elements,
                    isExitShown: true,
                    minSelectableOptionCount: 1,
                    maxSelectableOptionCount: 1,
                    affirmativeText: "确定",
                    negativeText: "取消",
                    affirmativeAction: new Action<List<InquiryElement>>(chosen =>
                    {
                        if (chosen == null || chosen.Count == 0) return;
                        string treeId = chosen[0] != null ? (chosen[0].Identifier as string) : null;
                        if (string.IsNullOrEmpty(treeId)) return;

                        // ⚠️ 跨帧只传 id（StringId），不传对象引用
                        _pickTreeId = treeId;
                        _pickSquireHeroId = squireHero.StringId;
                        MeritDebug.Log("募兵", string.Format("[募兵] {0} 选定了募兵兵种：{1}",
                            squireName, ResolveTroopName(treeId)));
                        OpenQuantityInput();
                    }),
                    negativeAction: null,
                    soundEventPath: "",
                    isSeachAvailable: true);
                MBInformationManager.ShowMultiSelectionInquiry(data, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OpenTroopPicker异常", ex);
            }
        }

        /// <summary>
        /// 第二步：填数量（**原生文本输入**；旧版本没有 `ShowTextInputPrompt`，统一走
        /// `InformationManager.ShowTextInquiry` + `TextInquiryData`，与荣军院改名同一套）。
        /// 上限 100；非法输入由 `textCondition` 当场退回并给提示，不进回调。
        /// </summary>
        private static void OpenQuantityInput()
        {
            try
            {
                string treeId = _pickTreeId;
                string squireId = _pickSquireHeroId;
                if (string.IsNullOrEmpty(treeId) || string.IsNullOrEmpty(squireId)) return;

                string troopName = ResolveTroopName(treeId);
                var inquiryData = new TextInquiryData(
                    titleText: "派多少人出去招募？",
                    text: string.Format("最多 {0} 人。招募的是「{1}」所在的整棵兵种树（同树士兵都算数）。",
                        MaxNeed, troopName),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "派出去",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(input => OnQuantityConfirmed(input)),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(ValidateNeed),
                    soundEventPath: "",
                    defaultInputText: "50");
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OpenQuantityInput异常", ex);
                ClearPick();
            }
        }

        /// <summary>数量校验：必须是 1~100 的整数，否则当场退回并给中文提示</summary>
        private static Tuple<bool, string> ValidateNeed(string input)
        {
            string s = input != null ? input.Trim() : "";
            if (s.Length == 0) return new Tuple<bool, string>(false, "请输入 1 到 100 之间的数字");
            int v;
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                return new Tuple<bool, string>(false, "只能填数字");
            if (v < MinNeed) return new Tuple<bool, string>(false, "至少 1 人");
            if (v > MaxNeed) return new Tuple<bool, string>(false, "最多只能派 100 人");
            return new Tuple<bool, string>(true, "");
        }

        /// <summary>
        /// 兵种 id → `CharacterObject`（下单算价、塞兵都用它）。
        /// ⚠️ 候选池给的 id 就是**兵种 StringId**（不是升级树键）—— 曾经按树键反查，
        ///   结果找到的是树上另一个兵，报价与实物对不上（贵族之子被算成基础兵的价）。
        /// </summary>
        internal static CharacterObject FindTroopById(string troopId)
        {
            try
            {
                if (string.IsNullOrEmpty(troopId)) return null;
                return Game.Current.ObjectManager.GetObject<CharacterObject>(troopId);
            }
            catch { }
            return null;
        }

        /// <summary>任务里记的兵种 id（玩家下单时选的那一个）；没有在跑的任务 ⇒ null。</summary>
        public static string GetJobTroopId(string squireHeroId)
        {
            try
            {
                Job job = FindJobBySquire(squireHeroId);
                return job != null ? job.TreeId : null;
            }
            catch { }
            return null;
        }

        /// <summary>下单前的报价：单价 = 原生招募价，总价 = 单价 × 人数。</summary>
        private static void QuoteAndConfirm(string treeId, string squireId, Hero squire, int need, Action<int> onConfirmed)
        {
            try
            {
                CharacterObject troop = FindTroopById(treeId);
                int unit = 0;
                try
                {
                    // ⚠️ buyerHero 传 null：维护者定案「不管 perk，直接给数字」。
                    //   传 MainHero 时原生会按他一大堆投掷/单双手 perk 一路 AddFactor 打折，
                    //   结果同一档兵有时报一百多、有时报七百多，和实物对不上。
                    unit = SquireVirtualRecruit.UnitPrice(troop);   // 单价唯一出口（与内核同口径，不吃 perk）
                }
                catch { }
                int total = unit * need;
                int gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
                string name = squire != null && squire.Name != null ? squire.Name.ToString() : "?";
                string troopName = troop != null && troop.Name != null ? troop.Name.ToString() : "该兵种";

                if (total > gold)
                {
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "第纳尔不够：{0} 人 × {1} = {2}，你现在只有 {3}。", need, unit, total, gold)));
                    ClearPick();
                    return;
                }
                string text = string.Format("{0} 带 {1} 人去募兵：{2} × 每人 {3} 第纳尔 = 共 {4}。\n你现在有 {5} 第纳尔。",
                    name, need, troopName, unit, total, gold);
                InformationManager.ShowInquiry(new InquiryData("确认募兵", text, true, true, "确认", "取消",
                    delegate
                    {
                        try
                        {
                            onConfirmed(total);
                        }
                        catch (Exception ex) { MeritModSubModule.LogError("募兵：确认后扣款/下单异常", ex); }
                    },
                    delegate { ClearPick(); },
                    ""));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("募兵：报价异常", ex);
                ClearPick();
            }
        }
        private static void OnQuantityConfirmed(string input)
        {
            try
            {
                string treeId = _pickTreeId;
                string squireId = _pickSquireHeroId;

                string s = input != null ? input.Trim() : "";
                int need;
                if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out need))
                {
                    InformationManager.DisplayMessage(new InformationMessage("数量只能填数字，这次募兵没有派出去。"));
                    ClearPick();
                    return;
                }
                if (need < MinNeed) { InformationManager.DisplayMessage(new InformationMessage("至少要派 1 人。")); ClearPick(); return; }
                if (need > MaxNeed) { InformationManager.DisplayMessage(new InformationMessage("最多只能派 100 人。")); ClearPick(); return; }

                if (string.IsNullOrEmpty(treeId) || string.IsNullOrEmpty(squireId)) { ClearPick(); return; }
                Hero squire = FindHero(squireId);
                if (squire == null || !squire.IsAlive)
                {
                    InformationManager.DisplayMessage(new InformationMessage("那位侍从已经不在了，这次募兵没有派出去。"));
                    ClearPick();
                    return;
                }
                // 【虚空补兵】兵的来源与村子无关：不再预校验「当前世界有没有这种兵」，
                //   只校验兵种 id 还能取到对象（取不到 ⇒ 报价为 0、CreateJob 判失败）。
                if (FindTroopById(treeId) == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("这个兵种已经不存在了，换一个吧。"));
                    MeritDebug.LogPermanent("募兵", string.Format("[募兵] 放弃派队：兵种 {0} 取不到对象", treeId));
                    ClearPick();
                    return;
                }

                // 下单要先报价、玩家确认后扣第纳尔；扣款放在 `CreateJob` **成功之后**，
                //   失败一分不扣（中止/召回才按「不退钱」处理）。
                QuoteAndConfirm(treeId, squireId, squire, need, delegate (int total)
                {
                    // 【新口径】不再建那支无队长募兵队 —— 兵直接招进**侍从自己的队**，
                    // 名额由 `GetCapGrant` 给的临时上限撑开（见 `MeritPartySizeLimitModel`）。
                    if (!CreateJob(squire, treeId, need))
                    {
                        InformationManager.DisplayMessage(new InformationMessage("这次募兵没能下达，没有扣钱。"));
                        ClearPick();
                        return;
                    }
                    try
                    {
                        if (total > 0 && Hero.MainHero != null) Hero.MainHero.ChangeHeroGold(-total);
                        MeritDebug.Log("募兵", string.Format("[募兵] 下单付费 {0} 第纳尔（余额 {1}）",
                            total, Hero.MainHero != null ? Hero.MainHero.Gold : 0));
                    }
                    catch (Exception gex) { MeritModSubModule.LogError("募兵：扣款异常", gex); }
                    EnterRecruitMode(squire);
                    ClearPick();
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OnQuantityConfirmed异常", ex);
                ClearPick();
            }
        }

        private static void ClearPick()
        {
            _pickTreeId = null;
            _pickSquireHeroId = null;
        }

        /// <summary>
        /// 「这棵树上有没有当前世界真能招到的兵」：候选集里同树且此刻**真的躺在某个权贵池里**的项。
        /// 没有 ⇒ 提示玩家而不是派一支永远招不满的队（方案文档阶段 3 的最后一条验收点）。
        /// </summary>
        private static bool CheckTreeRecruitable(string treeId)
        {
            try
            {
                if (string.IsNullOrEmpty(treeId)) return false;
                Hero squire = FindHero(_pickSquireHeroId);
                if (squire == null) return false;

                // ⚠️ 判据必须与「真正招募时」的 `SquirePartyBrain.HasRecruitableVolunteers` **完全一致**：
                //    只看这位侍从**按自己的档位真能看到的那些槽位** ——
                //    `VolunteerModel.MaximumIndexHeroCanRecruitFromHero` 会按关系/声望把可见范围截断，
                //    池子后几格里躺着的高级兵他看不到、也招不走。
                //
                //     实测踩到的坑：这里原先用的是 `SquireRecruitSourcePool` 的
                //    「权贵池快照 ∪ 后代」**全量**口径（`snap.PoolIds`，6 个槽位全算），比实际可招范围**宽** ⇒
                //    预校验放行了一个永远招不到的任务：侍从把全地图扫一遍、逐村判定「有兵员但无偏好兵种」
                //    之后原地不动，直到连续 96 小时无进展才超时返航，募兵队始终 0 人。
                HashSet<string> want = new HashSet<string>(StringComparer.Ordinal);
                string[] prefLeaves;
                try { prefLeaves = MeritDataManager.GetTreeIds(treeId); } catch { prefLeaves = null; }
                if (prefLeaves != null)
                {
                    for (int i = 0; i < prefLeaves.Length; i++)
                        if (!string.IsNullOrEmpty(prefLeaves[i])) want.Add(prefLeaves[i]);
                }
                if (want.Count == 0) want.Add(treeId);   // 兵种查不到时退回字面比较（不编造树）

                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || (!s.IsVillage && !s.IsTown) || s.Notables == null) continue;
                    // 机制上不可能产这棵树的定居点直接跳过：
                    // 贵族线只在该文化的「城堡附属村庄」出现（原生 `GetBasicVolunteer`），
                    // 城镇与附属城镇的村庄一律只产平民线。判据与真正招募时共用同一套。
                    if (!SquirePartyBrain.IsSettlementPossibleSourceForTree(s, treeId)) continue;
                    foreach (Hero notable in s.Notables)
                    {
                        if (notable == null || !notable.IsAlive) continue;
                        CharacterObject[] pool = notable.VolunteerTypes;
                        if (pool == null) continue;
                        int maxIndex = Campaign.Current.Models.VolunteerModel
                            .MaximumIndexHeroCanRecruitFromHero(squire, notable);
                        for (int i = 0; i < maxIndex && i < pool.Length; i++)
                        {
                            CharacterObject t = pool[i];
                            if (t == null) continue;
                            string[] leaves;
                            try { leaves = MeritDataManager.GetTreeIds(t.StringId); } catch { leaves = null; }
                            if (leaves == null || leaves.Length == 0) continue;
                            for (int k = 0; k < leaves.Length; k++)
                                if (!string.IsNullOrEmpty(leaves[k]) && want.Contains(leaves[k])) return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.CheckTreeRecruitable异常", ex);
            }
            return false;
        }

        /// <summary>
        /// **同树判定**（与阶段 2 的 `TryResolvePrefTree` 同一判据）：两侧都走
        /// `MeritDataManager.GetTreeIds`（沿 `UpgradeTargets` 递归到叶子、用顶级兵 StringId 标识树），
        /// 集合**有交集**即同树 —— 不能拿两边的树 id 字面比相等（玩家可能选中间层兵种）。
        /// </summary>
        private static bool IsSameTree(string troopIdA, string troopIdB)
        {
            if (string.IsNullOrEmpty(troopIdA) || string.IsNullOrEmpty(troopIdB)) return false;
            string[] a, b;
            try { a = MeritDataManager.GetTreeIds(troopIdA); } catch { a = null; }
            try { b = MeritDataManager.GetTreeIds(troopIdB); } catch { b = null; }
            if (a == null || b == null || a.Length == 0 || b.Length == 0) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (string.IsNullOrEmpty(a[i])) continue;
                for (int j = 0; j < b.Length; j++)
                    if (a[i] == b[j]) return true;
            }
            return false;
        }

        // ───────────────────────── 下达任务 ─────────────────────────

        /// <summary>
        /// 下达一条募兵任务（**新口径**：不建队，兵直接招进**侍从自己的队**）。
        /// `BaseCount` 记下令那一刻他队里的人数 —— 临时上限与招募目标都由它推出：
        /// 侍从队届时能装到 `BaseCount + Need`，累计招满 `Need` 人就返航交付。
        /// ⚠️ 不建任何新部队：这样档案落在**被跟踪的容器**（`clanparty:`）里、参与对账，
        ///    也就没有「无队长队怎么配船 / 海上速度 / other_party 记账」那三摊事。
        /// </summary>
        private static bool CreateJob(Hero squire, string treeId, int need)
        {
            try
            {
                if (squire == null || !squire.IsAlive) return false;

                // ⚠️ 必须他**本人在独立带队**：兵要招进他自己的队，人在玩家主力里就没处招。
                MobileParty sp = squire.PartyBelongedTo;
                if (sp == null || !sp.IsActive || sp.LeaderHero != squire)
                {
                    MeritDebug.LogPermanent("募兵", string.Format("[募兵] 下令失败：{0} 当前没有自己的独立部队",
                        squire.Name != null ? squire.Name.ToString() : squire.StringId));
                    return false;
                }

                // 同一个侍从只允许一条在跑的任务（重复下令先收掉旧的，免得临时上限叠加）
                AbortJob(squire, "下达新指令");

                int baseCount = 0;
                try { baseCount = sp.MemberRoster.TotalManCount; } catch { }

                Job job = new Job
                {
                    SquireHeroId = squire.StringId,
                    PartyStringId = null,          // 新口径：目标容器 = 侍从自己的队
                    TreeId = treeId,
                    Need = need,
                    Got = 0,
                    BaseCount = baseCount,
                    StartDay = SafeDay(),
                    State = StateRecruiting
                };
                _jobs.Add(job);
                SaveJobs(SquireManager.GetSquireByHero(squire));
                // 临时上限刚生效 ⇒ 立刻让 PartySizeLimit 缓存失效，否则它会一直停在旧上限（详见该方法注释）
                InvalidateSizeLimitCache(squire);

                string name = squire.Name != null ? squire.Name.ToString() : squire.StringId;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 新募兵任务已下达：{0} 招 {1} 人（树 {2}）；队内现 {3} 人 ⇒ 临时上限 {4}",
                    name, need, treeId, baseCount, baseCount + need + RecruitCapSlack));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已领命，带 {1} 人去找兵源，招满就回来。", name, need)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.CreateJob异常", ex);
                return false;
            }
        }

        // ───────────────────────── 建队（旧口径遗留，新任务不再走这里） ─────────────────────────

        /// <summary>
        /// 【旧口径遗留，已被 `CreateJob` 取代、**不再被调用**】建无队长募兵队并让它开始跟随该侍从。
        /// 保留下来的原因：旧存档里可能还有正在跑这种任务的募兵队（维护者定：让它照旧口径跑完），
        /// 而它一旦存在就不需要重建；这里只留个可查的来龙去脉，稳定后整体归档进 `_废弃功能\`。
        /// ⚠️ 逐项独立 try：任何一项失败都不该让部队半死不活（照荣军院两支队伍的写法）。
        /// ⚠️ **不调 `Ai.DisableAi()`** —— 小募兵队需要原生避战/逃跑兜底（方案 E-3 路线甲）。
        /// </summary>
        private static MobileParty CreateRecruitParty(Hero squire, string treeId, int need)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(squire);
                if (info == null) return null;

                MobileParty main = MobileParty.MainParty;
                if (main == null) return null;

                string squireName = squire.Name != null ? squire.Name.ToString() : "?";
                string troopName = ResolveTroopName(treeId);

                // ⚠️ 11 个参数逐个对照 `CustomPartyComponent.cs:202-206`：
                //    第 9/10 个是坐骑与挽具（留空）、第 11 个就是**识别标记②**（这里兼作速度补偿）。
                //    这个重载**没有 leader 参数** ⇒ 建出来天然无队长。
                MobileParty party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    main.Position,
                    0f,
                    main.CurrentSettlement,     // 老家（识别辅助锚点）；玩家在野外时为 null，原生允许
                    new TextObject(RecruitPartyName),
                    Clan.PlayerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    Hero.MainHero,
                    "",
                    "",
                    RecruitBaseSpeedTag);

                if (party == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("派出募兵任务失败，详见运行日志。"));
                    MeritModSubModule.LogError("SquireRecruitPartyService.CreateRecruitParty：CreateCustomParty 返回 null",
                        new InvalidOperationException("CustomPartyComponent.CreateCustomPartyWithTroopRoster returned null"));
                    return null;
                }

                try { party.Aggressiveness = 0f; } catch { }
                try { party.DesiredAiNavigationType = MobileParty.NavigationType.All; } catch { }
                // ⚠️ 这里**刻意不做** EnterSettlementAction：募兵队是在野外/城中门口集合后跟着侍从走的，
                //    进定居点交给原生「被跟的队进城我也进城」那条路（`MobilePartyAi.GetFollowBehavior`）。

                if (!FollowSquire(party, squire))
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 募兵队 {0} 一时找不到要跟的侍从（他可能没有独立部队），稍后每小时重下指令",
                        party.StringId));
                }

                var job = new Job
                {
                    SquireHeroId = info.HeroStringId,
                    PartyStringId = party.StringId,
                    TreeId = treeId,
                    Need = need,
                    Got = 0,
                    StartDay = SafeDay(),
                    State = StateRecruiting
                };
                _jobs.Add(job);
                SaveJobs(info);

                // R3.1 的显式断言日志：便于事后对照「有没有被别的系统当成侍从队/驻军」
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 派专属募兵队：{0} 要招 {1} x{2}（树 {3}）；队 {4} 无队长={5} 自定义队={6} 老家={7} baseSpeed={8}",
                    squireName, troopName, need, treeId, party.StringId,
                    party.LeaderHero == null, party.IsCustomParty,
                    party.HomeSettlement != null ? party.HomeSettlement.StringId : "无",
                    party.PartyComponent is CustomPartyComponent
                        ? ((CustomPartyComponent)party.PartyComponent).CustomPartyBaseSpeed.ToString(CultureInfo.InvariantCulture)
                        : "?"));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已出发，替您招募 {1}，共 {2} 人。", squireName, troopName, need)));
                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.CreateRecruitParty异常", ex);
                InformationManager.DisplayMessage(new InformationMessage("派出募兵任务失败，详见运行日志。"));
                return null;
            }
        }

        /// <summary>
        /// 让募兵队跟随该侍从的**独立部队**。
        /// ⚠️ 原生 `SetMoveEscortParty`（`MobileParty.cs:3981`，v1.3 签名一致）⇒ `DefaultBehavior = EscortParty`，
        ///    原生自带「被跟的队进城我也进城」与海陆转换，比自建 GoToPoint 省事得多。
        /// ⚠️ 这里**只用 `squire.PartyBelongedTo`**，绝不用 `SquireFollowBehavior.GetIndependentParty`
        ///    （那条路径末尾会裸访问 `mp.LeaderHero`，见类文档「雷区」）。
        /// </summary>
        private static bool FollowSquire(MobileParty recruitParty, Hero squire)
        {
            try
            {
                if (recruitParty == null || squire == null) return false;
                MobileParty target = squire.PartyBelongedTo;
                if (target == null || !target.IsActive) return false;
                if (target.LeaderHero != squire) return false;   // 侍从本人没在带队 ⇒ 不跟

                // 已经和侍从待在同一个定居点里 ⇒ 原地待命。
                // ⚠️ 为什么必须挡这一下：`GetFollowBehavior` 对「被跟的队进了定居点」是每帧返回
                //    `GoToSettlement(那个村)`，于是队伍会**每小时往村里钻一次**（已在村里时
                //    `EncounterManager` 的 `CurrentSettlement != null` 分支又会再走一遍进入流程）。
                //    侍从出村后 `target.CurrentSettlement` 变 null，下一小时这里自动恢复跟随。
                if (target.CurrentSettlement != null && recruitParty.CurrentSettlement == target.CurrentSettlement)
                {
                    recruitParty.SetMoveModeHold();
                    return true;
                }

                recruitParty.SetMoveEscortParty(target, MobileParty.NavigationType.All, false);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.FollowSquire异常", ex);
                return false;
            }
        }

        /// <summary>返航：改跟玩家主力（原生自动处理进城 / 海陆）</summary>
        private static bool FollowMain(MobileParty recruitParty)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (recruitParty == null || main == null || !main.IsActive) return false;
                recruitParty.SetMoveEscortParty(main, MobileParty.NavigationType.All, false);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.FollowMain异常", ex);
                return false;
            }
        }

        // ───────────────────────── 每小时驱动 ─────────────────────────

        /// <summary>
        /// 本次任务的**目标容器**（兵最终要交到玩家手上的那支队）。
        /// · 新口径（`PartyStringId` 为空）= **侍从自己的独立部队** —— 兵从招募起就在里面，交付时也是它。
        /// · 旧口径 = 那支无队长募兵队（按 StringId 重解析），仅为兼容旧存档里正在跑的任务。
        /// </summary>
        private static MobileParty ResolveTargetParty(Job job, Hero squire)
        {
            try
            {
                if (job == null) return null;
                if (job.IsLegacy) return job.Party();
                return squire != null ? squire.PartyBelongedTo : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 进入返航段。
        /// · 新口径：让**侍从本人返航**（`ReturnHome`；逐帧回程由跟随分支接管，避敌交给原生，到位自动转 Follow），
        ///   他就是那支队，回来就等于兵回来了。
        /// · 旧口径：募兵队跟玩家主力；侍从本人由 `SquirePartyBrain` 的 Recruit 分支每帧带回
        ///   （`ShouldSquireReturnForDelivery`），因为汇报对话只能由他发起。
        /// </summary>
        private static void EnterReturning(Job job, MobileParty party, Hero squire, int nowDay)
        {
            job.State = StateReturning;
            job.StallChecks = 0;
            job.ReturnStartDay = nowDay;
            job.NoticeDay = -1;
            SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));

            if (job.IsLegacy) FollowMain(party);
            else OrderSquireReturnHome(squire);
        }

        /// <summary>让侍从本人避敌返航（`ReturnHome`：逐帧避战，进参战半径由 `CheckReturnHomeArrivals` 自动转 Follow）</summary>
        private static void OrderSquireReturnHome(Hero squire)
        {
            try
            {
                if (squire == null || !squire.IsAlive) return;
                SquirePartyBrain.SetMode(squire, SquirePartyMode.ReturnHome);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OrderSquireReturnHome异常", ex);
            }
        }

        /// <summary>
        /// 每小时驱动（由 `SquireFollowBehavior.RefreshAll` 调用，与侍从队同一节流）。
        /// 做四件事：① 清无效任务 ② 重下跟随指令（防 `DefaultBehavior` 被 initiative 覆盖）
        /// ③ 判定招满 → 侍从与募兵队一起返航 ④ 判定到位 → 等侍从开汇报对话 / 点「接收部队」后开界面 /
        /// 关界面后销毁 + 剩余兵记遣散。
        /// ⚠️ 只在**真的招到兵**时打进度日志，其余状态变化各一行，绝不在逐帧路径打日志。
        /// </summary>
        public static void TickHourly()
        {
            try
            {
                if (_jobs.Count > 0)
                {
                    for (int i = _jobs.Count - 1; i >= 0; i--)
                    {
                        Job job = _jobs[i];
                        TickJob(job, i);
                    }
                }
                // ⚠️ **无任务时也必须扫**：任务可能因读档丢失、或募兵队被外部销毁，
                //    此时侍从会卡在「募兵」模式里出不来 —— 这一扫是唯一的出口。
                RestoreFinishedModes();
                // 反向纠偏：任务还在招募中、模式却被别处改走的，切回来（详见该方法注释）
                EnsureRecruitModes();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.TickHourly异常", ex);
            }
        }

        private static void TickJob(Job job, int index)
        {
            // ① 解析侍从与目标容器：队没了 / 侍从没了 ⇒ 直接清（**绝不清侍从的 AutoRecruit**，那是玩家自己的设置）
            Hero squire = FindHero(job.SquireHeroId);
            MobileParty party = ResolveTargetParty(job, squire);
            bool partyGone = party == null || !party.IsActive;

            // 临时上限兜底刷新：名册版本号一变缓存就会按 model 重算，这里每小时主动推一次，
            // 免得被别处的名册变动带回过期值（详见 `InvalidateSizeLimitCache`）
            if (squire != null && !job.IsLegacy) InvalidateSizeLimitCache(squire);

            if (job.State == StateDelivered)
            {
                // ⚠️ 只有**旧口径**才销毁容器 —— 新口径的容器就是侍从自己的队，销毁它等于把人和兵全抹掉。
                //    新口径在这里无需任何收尾：临时上限是从任务行推出来的，任务行一消失它就自动归零。
                if (job.IsLegacy && !partyGone) DestroyRecruitParty(party, "交付完毕");
                RemoveJobAt(index, "交付完毕");
                return;
            }

            if (squire == null || !squire.IsAlive)
            {
                if (!partyGone) DestroyRecruitParty(party, "侍从已不在");
                RemoveJobAt(index, "侍从已不在");
                return;
            }

            if (partyGone)
            {
                MeritDebug.LogPermanent("募兵", string.Format("[募兵] 目标部队已不在地图上，清掉任务（侍从 {0}，已招 {1}/{2}）",
                    squire.Name != null ? squire.Name.ToString() : "?", job.Got, job.Need));
                RemoveJobAt(index, "目标部队已不存在");
                return;
            }

            // 进度口径：新口径用**累计招募计数**（战斗减员不会把它冲掉）；旧口径仍看募兵队实际人数。
            int now = job.IsLegacy ? CountRecruitParty(party) : job.Got;

            // ④ 已到位：先由募兵侍从本人开「汇报对话」（里面只有「接收部队」一个选项），
            //    玩家点了才打开交付界面；界面关掉后（不论还剩没剩兵）销毁募兵队并给剩余兵记遣散。
            if (job.State == StateDelivering)
            {
                if (now != job.Got)
                {
                    if (now > job.Got)
                    {
                        MeritDebug.Log("募兵", string.Format("[募兵] 募兵队 {0} 招到兵（进度 {1}/{2}）",
                            party.Name != null ? party.Name.ToString() : party.StringId, now, job.Need));
                    }
                    job.Got = now;
                    SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));
                }

                // ① 交付界面还没开出来：等 `CheckDeliverReports` 把汇报对话开起来。
                //    ⚠️ 这里**绝不能**用 `IsPartyScreenOpen()` 判「玩家关掉了界面」——界面压根还没开，它恒为 false，
                //       会把队伍连同没接走的兵当场销毁。
                if (!job.ScreenOpened)
                {
                    if (job.DeliverWaitDay >= 0 && SafeDay() - job.DeliverWaitDay >= DeliverTimeoutDays)
                    {
                        MeritDebug.Log("募兵", string.Format(
                            "[募兵] 到位已 {0} 天仍未开成汇报对话（侍从追不上/对话条件不满足），改为直接打开交付界面",
                            DeliverTimeoutDays));
                        OpenDeliveryScreenFor(squire, false);
                    }
                    return;
                }

                // ② 界面已经开过：等玩家关掉原生部队界面（`GameStateManager.ActiveState` 不再是 PartyState）
                if (!IsPartyScreenOpen())
                {
                    job.State = StateDelivered;
                    SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));
                    MeritDebug.Log("募兵", "[募兵] 交付界面已关闭，销毁募兵队（未接走的兵记遣散）");
                }
                else if (job.DeliverWaitDay >= 0 && SafeDay() - job.DeliverWaitDay >= 1)
                {
                    // 兜底：界面开着但一整天都没关（玩家挂机 / 界面被原生顶掉没回来）⇒ 退回返航态重新到位，
                    // 免得永远卡在「已到位」。人不会丢，队伍还在原地等。
                    job.State = StateReturning;
                    job.DeliverWaitDay = -1;
                    job.ScreenOpened = false;
                    job.ReturnStartDay = SafeDay();
                    SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));
                    MeritDebug.Log("募兵", "[募兵] 交付界面开着超过 1 天，退回返航态重新到位");
                }
                return;
            }

            int nowDay = SafeDay();

            // ③ 招满 → 返航（**先于**更新 Got 判定，下面还要用上一次的 Got 算「本次有没有进展」）
            if (job.State == StateRecruiting && now >= job.Need)
            {
                job.Got = now;
                EnterReturning(job, party, squire, nowDay);
                MeritDebug.Log("募兵", string.Format("[募兵] 已招满 {0}/{1}，开始返航交付", now, job.Need));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "兵已招满 {0} 人，正在返航向您复命。", now)));
                return;
            }

            // 【】30 天超时判定已按维护者要求**删除**（它会把正常在跑的任务白召回）。
            //   现在唯一的兜底是下面的「停滞 ⇒ 强制行动」，配一条"连续多次无效才返航"的软兜底。

            // 进展停滞：① 每次整点检查都在定居点里
            // ⚠️ ② 「跟上一次的人数比」**必须在这里判**（判完才允许更新 job.Got），
            //    否则 `now == job.Got` 恒成立，这个兜底会每支队伍都误触发。
            bool noProgress = (now <= job.Got);
            if (now != job.Got)
            {
                if (now > job.Got)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 募兵队 {0} 招到兵（进度 {1}/{2}）",
                        party.Name != null ? party.Name.ToString() : party.StringId, now, job.Need));
                    // ⭐ 有进展 ⇒ 连续无进展计数与窗口一并清零（软兜底只针对"真的招不到"）
                    job.ForceActCount = 0;
                    job.ForceActUntilHour = 0;
                }
                job.Got = now;
                SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));
            }

            if (job.State == StateRecruiting)
            {
                int nowHour = NowHour();

                // 【强制行动窗口】窗内不累计停滞检查 —— 给它时间换村赶路（维护者要求 0.25 游戏天）
                if (job.ForceActUntilHour > 0 && nowHour >= 0 && nowHour < job.ForceActUntilHour)
                {
                    FollowSquire(party, squire);
                    return;
                }
                if (job.ForceActUntilHour > 0)
                {
                    job.ForceActUntilHour = 0;
                    MeritDebug.Log("募兵", "[募兵] 强制行动窗口结束，恢复停滞计数");
                }

                bool inSettlement = party.CurrentSettlement != null;
                if (inSettlement || noProgress) job.StallChecks++;
                else job.StallChecks = 0;

                if (job.StallChecks >= MaxStallChecks)
                {
                    job.StallChecks = 0;
                    job.ForceActCount++;

                    // 【维护者更正】删掉「连续多次零进展就返航」这个第三出口：
                    //   指令招募只有「继续跑」与「招满回」两个出口 ⇒ 这里只留一行日志并重置计数，
                    //   然后照常走下面的「强制换村」继续跑，不自动返航。
                    if (job.ForceActCount >= MaxForceActCount)
                    {
                        MeritDebug.LogPermanent("募兵", string.Format(
                            "[募兵] 已连续 {0} 轮强制换村仍零进展（当前 {1}/{2}），继续轮转（指令招募不自动返航）",
                            MaxForceActCount, now, job.Need));
                        job.ForceActCount = 0;
                    }

                    // 【强制行动】不再直接返航：把"当前所在的村"标记成近期无兵源（强制换村）+
                    //   开 0.25 天窗口让它赶路。换村后 `MoveToRecruitSettlement` 会自动先离城再下新目标。
                    Settlement here = party.CurrentSettlement ?? party.TargetSettlement;
                    string why;
                    bool forced = SquirePartyBrain.ForceRecruitSwitchVillage(party, here, out why);
                    job.ForceActUntilHour = nowHour >= 0 ? nowHour + ForceActHours : 0;

                    MeritDebug.Log("募兵", string.Format(
                        "[募兵] 停滞 ⇒ 强制行动 {0} 小时（第 {1}/{2} 次）：{3}｜已招 {4}/{5}",
                        ForceActHours, job.ForceActCount, MaxForceActCount,
                        forced ? why : ("换村未生效（" + (why ?? "未知") + "）"), now, job.Need));
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "招不到更多人了（现在 {0} 人），让他换个村子再跑一趟。", now)));

                    FollowSquire(party, squire);
                    return;
                }

                // ② 每小时重下跟随指令（防 initiative 行为覆盖 `DefaultBehavior`）
                FollowSquire(party, squire);
                return;
            }

            // 返航段每小时重下「跟玩家」；到位判定用原生参战半径（3 格）
            if (job.State == StateReturning)
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return;

                // 「到位」= 进原生参战半径（3 格）。玩家若在定居点里，原生部队界面的左队会被
                // `PartyScreenHelper.InitializePartyScreenLogic` 换掉（`PlayerEncounter.Current != null`
                // 那条分支），此时**不交付**，等他出城再交付 —— 否则只会交付给错误的队伍。
                bool playerInSettlement = false;
                try { playerInSettlement = main.CurrentSettlement != null || TaleWorlds.CampaignSystem.Settlements.Settlement.CurrentSettlement != null; }
                catch { }

                bool partyHere = party.Position.DistanceSquared(main.Position) <= JoinRadiusSq();

                if (partyHere && !playerInSettlement)
                {
                    // ⚠️ 交付必须由**募兵侍从本人**发起：募兵队无队长（`Party.LeaderHero == null`），
                    //    `SquireReportOpener.TryOpenConversation` 里那条「队长非空」的校验它永远过不了。
                    //    所以他本人在返航期间必须一起回玩家身边（移动由 `SquirePartyBrain` 的 Recruit
                    //    分支每帧接管，见 `ShouldSquireReturnForDelivery`）。
                    // 旧口径：容器无队长，「接收部队」的汇报只能由侍从本人发起 ⇒ 他也得回到玩家身边。
                    // 新口径：容器就是侍从自己的队，他到位即代表一切到位，不需要再等谁。
                    bool squireHere = !job.IsLegacy || IsSquirePartyNear(squire, main);
                    bool waitedEnough = job.ReturnStartDay >= 0 && nowDay - job.ReturnStartDay >= ReturnWaitDays;

                    if (squireHere || waitedEnough)
                    {
                        job.State = StateDelivering;
                        job.StallChecks = 0;
                        job.DeliverWaitDay = nowDay;
                        job.LastReportHour = -1;
                        job.NoticeDay = -1;
                        SaveJobs(SquireManager.GetSquireByStringId(job.SquireHeroId));
                        MeritDebug.Log("募兵", string.Format(
                            "[募兵] 已返航到位（{0}/{1}），等待 {2} 发起汇报对话交付（{3}）",
                            now, job.Need,
                            squire.Name != null ? squire.Name.ToString() : job.SquireHeroId,
                            job.IsLegacy
                                ? (squireHere ? "侍从已到位" : "侍从未到位，返航超时放行")
                                : "侍从带回自己的队"));
                        InformationManager.DisplayMessage(new InformationMessage(string.Format(
                            "兵带回来了，共 {0} 人，{1}这就来向您复命。", now,
                            squire.Name != null ? squire.Name.ToString() + " " : "带队侍从")));
                        // 当场试一次，别让玩家白等半小时的报告节流
                        CheckDeliverReports();
                        return;
                    }

                    // 旧口径：部队到了、侍从还在路上 ⇒ 原地等（提示一次，不刷屏）
                    if (job.NoticeDay < 0)
                    {
                        job.NoticeDay = nowDay;
                        MeritDebug.Log("募兵", string.Format("[募兵] 部队已到位，但侍从 {0} 还没回来，等他到位再交付",
                            squire.Name != null ? squire.Name.ToString() : job.SquireHeroId));
                        InformationManager.DisplayMessage(new InformationMessage(
                            "部队已经到了，正等带队侍从赶过来复命。"));
                    }
                    party.SetMoveModeHold();
                    return;
                }

                if (partyHere)
                {
                    // 到位了但玩家在定居点里：原地等，提示一次（最多提示到他自己出城）
                    if (job.NoticeDay < 0)
                    {
                        job.NoticeDay = nowDay;
                        MeritDebug.Log("募兵", string.Format("[募兵] 部队已到玩家身边，但玩家在定居点内，等他出城再交付（{0}/{1}）", now, job.Need));
                        InformationManager.DisplayMessage(new InformationMessage(
                            "部队已在大地图上等您交付，出城后会自动打开界面。"));
                    }
                    party.SetMoveModeHold();
                    return;
                }

                // 未到位：**旧口径**每小时重下「跟玩家」（防 `DefaultBehavior` 被 initiative 覆盖）。
                // ⚠️ 新口径**不能**在这里下 EscortParty —— 那会覆盖 `ReturnHome` 的逐帧避敌，
                //    变成直线冲向玩家、遇敌不躲（召回按钮的注释警告过同一件事）。
                if (job.IsLegacy) FollowMain(party);
            }
        }

        private static float JoinRadiusSq()
        {
            try
            {
                float r = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                return r * r;
            }
            catch { return 9f; }   // 3 格
        }

        /// <summary>原生部队界面是不是还开着（`PartyScreenHelper` 用的就是 `GameStateManager.ActiveState is PartyState`）</summary>
        private static bool IsPartyScreenOpen()
        {
            try
            {
                GameStateManager gsm = GameStateManager.Current;
                if (gsm == null) return false;
                return gsm.ActiveState is PartyState;
            }
            catch { return false; }
        }

        /// <summary>玩家可见的遣散原因（写进士兵履历）</summary>
        private const string DismissReasonRecruitParty = "募兵队遣散";

        /// <summary>销毁募兵队。
        /// ⚠️ **销毁前必须把玩家没接走的剩余兵在士兵档案里标记遣散**，否则他们永远停在「在役」。</summary>
        private static void DestroyRecruitParty(MobileParty party, string reason)
        {
            try
            {
                if (party == null || !party.IsActive) return;
                int count = CountRecruitParty(party);
                if (count > 0) DismissRemainingTroops(party, reason);
                DestroyPartyAction.Apply(null, party);
                MeritDebug.LogPermanent("募兵", string.Format("[募兵] 已销毁募兵队（剩 {0} 人，原因：{1}）", count, reason ?? "-"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.DestroyRecruitParty异常", ex);
            }
        }

        /// <summary>
        /// 把募兵队里**还没被玩家接走**的兵逐个在士兵档案里标记遣散。
        /// 【为什么必须做】兵在募兵队期间档案位置是 `other_party`（刻意设计：不参与对账、
        /// 不会被误判成遣散），但队伍一销毁，这些档案就成了没人管的孤儿 ——
        /// 「招了 20 人只接走 5 人」剩下那 15 人会在功勋面板上永久显示为在役。
        /// ⚠️ 必须**按募兵队当前实际名册**逐个兵种精确扣：`other_party` 这个位置上可能还躺着
        ///    别的原因落下来的档案，不能用总人数去泛扣。
        /// </summary>
        private static void DismissRemainingTroops(MobileParty party, string reason)
        {
            try
            {
                int day = SafeDay();
                int total = 0;
                foreach (TroopRosterElement elem in party.MemberRoster.GetTroopRoster())
                {
                    CharacterObject ch = elem.Character;
                    if (ch == null || ch.IsHero) continue;   // 英雄不走士兵档案
                    if (elem.Number <= 0) continue;
                    total += MeritDataManager.RemoveTroopsFromBatches(
                        ch.StringId, elem.Number, "other_party", includeVeterans: true,
                        currentDay: day, dismissReason: DismissReasonRecruitParty);
                }
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 募兵队销毁前的遣散记账完成：{0} 人标记遣散（原因：{1}，档案位置：other_party）",
                    total, reason ?? "-"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.DismissRemainingTroops异常", ex);
            }
        }

        // ───────────────────────── 返航交付：汇报对话 → 交付界面 ─────────────────────────

        /// <summary>募兵侍从本人是不是已经在玩家身边（原生参战半径内）。
        /// ⚠️ 取队一律用 `squire.PartyBelongedTo`，**绝不用 `SquireFollowBehavior.GetIndependentParty`**
        ///    （那条路径末尾会裸访问 `mp.LeaderHero`，见类文档「雷区」）。
        /// ⚠️ 他**没有独立部队**时一律算到位 —— 人在玩家队里，汇报对话照样开得起来，不该拿这个卡交付。</summary>
        private static bool IsSquirePartyNear(Hero squire, MobileParty main)
        {
            try
            {
                if (squire == null) return false;
                MobileParty sp = squire.PartyBelongedTo;
                if (sp == null || !sp.IsActive) return true;
                if (sp.LeaderHero != squire) return true;       // 他没在带队 ⇒ 不阻塞交付
                return sp.Position.DistanceSquared(main.Position) <= JoinRadiusSq();
            }
            catch { return true; }
        }

        /// <summary>
        /// 【给 `SquirePartyBrain` 的 Recruit 分支用】该侍从的募兵任务是否已进入**返航 / 交付**阶段。
        /// 为 true 时他必须回玩家身边 —— 募兵队无队长，交付汇报只能由他本人发起，
        /// 所以这一步要停下招募、改为跟随玩家。
        /// </summary>
        public static bool ShouldSquireReturnForDelivery(string squireHeroId)
        {
            try
            {
                Job j = FindJobBySquire(squireHeroId);
                return j != null && (j.State == StateReturning || j.State == StateDelivering);
            }
            catch { return false; }
        }

        /// <summary>给返航/交付中的侍从下「跟随玩家」指令（由 `SquirePartyBrain` 每帧调用，防 initiative 覆盖）。
        /// ⚠️ 已经处在 `EscortParty` 行为下时**不重下**，免得每帧重置移动目标、队伍原地打转。</summary>
        public static void OrderSquireEscortMain(MobileParty squireParty)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (squireParty == null || !squireParty.IsActive || main == null) return;
                if (squireParty.CurrentSettlement != null) return;
                if (squireParty.DefaultBehavior == AiBehavior.EscortParty) return;
                squireParty.SetMoveEscortParty(main, MobileParty.NavigationType.All, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OrderSquireEscortMain异常", ex);
            }
        }

        /// <summary>该侍从名下是否有**已经到位、正等交付**的募兵队（对话条件与自动开对话都靠它判）</summary>
        public static bool IsAwaitingDelivery(Hero squireHero)
        {
            try
            {
                if (squireHero == null) return false;
                Job j = FindJobBySquire(squireHero.StringId);
                return j != null && j.State == StateDelivering;
            }
            catch { return false; }
        }

        /// <summary>募兵进度文本「（已招/需求）」（没有任务返回空串）—— 给对话台词与部队状态行用。</summary>
        public static string DescribeProgress(Hero squireHero)
        {
            try
            {
                if (squireHero == null) return string.Empty;
                Job j = FindJobBySquire(squireHero.StringId);
                if (j == null) return string.Empty;
                return string.Format("（{0}/{1}）", j.Got, j.Need);
            }
            catch { return string.Empty; }
        }

        /// <summary>汇报对话里给玩家看的一句话（「20 人」/「8/20 人」这种），拿不到就返回空串。</summary>
        public static string DescribePendingDelivery(Hero squireHero)
        {
            try
            {
                if (squireHero == null) return string.Empty;
                Job j = FindJobBySquire(squireHero.StringId);
                if (j == null) return string.Empty;
                // 新口径看**累计招募计数**；旧口径仍看募兵队实际人数
                int now = j.IsLegacy ? CountRecruitParty(j.Party()) : j.Got;
                return string.Format("{0} 人", now);
            }
            catch { return string.Empty; }
        }

        /// <summary>
        /// 打开交接界面（左 = 目标部队、右 = 玩家主力）。由「接收部队」对话选项的 consequence 调用
        /// （由部署这个动作的同一次对话流程调用，在关对话之后立即打开），或由交付超时兜底直接调用。
        /// ⚠️ `OpenScreenAsManageTroops` 内部走 `CreateBasicInitDataWithMainPartyAndOther`，
        ///    天然就是「左 = 传入队、右 = 玩家」，不需要额外指定两侧。
        /// </summary>
        public static bool OpenDeliveryScreenFor(Hero squireHero, bool fromDialog)
        {
            try
            {
                if (squireHero == null) return false;
                Job j = FindJobBySquire(squireHero.StringId);
                if (j == null)
                {
                    MeritDebug.Log("募兵", "[募兵] 打开交付界面失败：该侍从名下没有募兵任务");
                    return false;
                }
                MobileParty p = ResolveTargetParty(j, squireHero);
                if (p == null || !p.IsActive)
                {
                    MeritDebug.Log("募兵", "[募兵] 打开交付界面失败：目标部队已不存在");
                    return false;
                }
                j.ScreenOpened = true;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 打开交接界面（{0}）——左=目标部队、右=玩家主力；关掉之后：{1}",
                    fromDialog ? "对话「接收部队」" : "交付超时兜底",
                    j.IsLegacy
                        ? "销毁募兵队，未接走的兵记遣散"
                        : "不做任何销毁（兵留在侍从队里），临时上限立刻取消"));

                // ⚠️⚠️  修「士兵面板弹出后被直接关闭」（维护者实测，日志铁证）：
                //   对话里点「接收部队」⇒ 对话结束会 `MarkOurConversationEnded()` 打上"拦界面"标记；
                //   而我们**在同一次对话流程里主动打开**部队界面 ⇒ 界面一激活就被那条"拦界面恢复"
                //   逻辑当成"引擎恢复的界面"当场关掉（日志：`已排入「拦界面恢复」：PartyState` →
                //   `拦下界面恢复 … ⇒ 已关闭`）。
                //   ⚠️ 纪律：**"要开界面"与"要拦界面"互斥** —— 主动开界面前必须显式撤销标记
                //      （与 「带队开分兵界面」同一个坑，那次只修了带队那条路，这里漏了）。
                MeritScreenHelper.CancelSuppressNextOverlay();

                PartyScreenHelper.OpenScreenAsManageTroops(p);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OpenDeliveryScreenFor异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 由 `SquireFollowBehavior` 每 0.5 游戏小时调用：对「募兵队已到位、界面还没开」的任务，
        /// 让**募兵侍从本人**主动开汇报对话。
        /// ⚠️ 只有他能开：募兵队无队长，`SquireReportOpener` 里那条队长校验它过不了。
        /// 节流 `ReportRetryHours` 游戏小时 —— 玩家关掉对话没点「接收部队」时，过一小时他再来。
        /// </summary>
        public static void CheckDeliverReports()
        {
            try
            {
                if (_jobs.Count == 0) return;
                if (MobileParty.MainParty == null) return;

                int hour = (int)CampaignTime.Now.ToHours;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    if (j == null || j.State != StateDelivering || j.ScreenOpened) continue;
                    if (j.LastReportHour >= 0 && hour - j.LastReportHour < ReportRetryHours) continue;

                    Hero squire = FindHero(j.SquireHeroId);
                    if (squire == null || !squire.IsAlive) continue;

                    // ⚠️ 取队用 `PartyBelongedTo`，**不用 `GetIndependentParty`**（那条路径末尾裸访问 `LeaderHero`，见类文档「雷区」）
                    MobileParty sp = squire.PartyBelongedTo;
                    if (sp == null || !sp.IsActive) continue;    // 他没带队 ⇒ 让玩家自己点他交谈，这里不自动开口
                    if (sp.LeaderHero != squire) continue;
                    if (sp.Position.DistanceSquared(MobileParty.MainParty.Position) > JoinRadiusSq()) continue;

                    if (SquireReportOpener.TryOpenConversation(sp))
                    {
                        j.LastReportHour = hour;
                        MeritDebug.Log("募兵", string.Format("[募兵] {0} 发起返航交付汇报对话（{1}/{2}）",
                            squire.Name != null ? squire.Name.ToString() : j.SquireHeroId,
                            j.IsLegacy ? CountRecruitParty(j.Party()) : j.Got, j.Need));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.CheckDeliverReports异常", ex);
            }
        }

        // ───────────────────────── 侍从「募兵」模式 ─────────────────────────

        /// <summary>
        /// 【专属募兵队】正在往募兵队招募时置为那支队（其余时刻恒为 null）。
        /// `CampaignEventDispatcher.OnTroopRecruited` 的参数里**没有队伍**，而
        /// `MeritCampaignBehavior.OnTroopRecruited` 是按 `recruiterHero`（发起侍从）算档案位置的
        /// ⇒ 会把兵记到 `clanparty:squire_xxx`，与兵实际所在的募兵队不符：
        /// 对账时侍从队就成了「档案多于名册」，照样被误判成遣散。
        /// 所以招募期间用本字段把位置改成**收兵那支队**的实际位置（募兵队 = `other_party`，不参与对账）。
        /// ⚠️ 招募是**同步**调用（事件在同一调用栈里触发），静态字段足够；
        ///    写入方必须在 `finally` 里清空，否则会污染后续别的队伍的招募记账。
        /// </summary>
        internal static MobileParty ActiveRecruitDestParty;

        /// <summary>
        /// 某支募兵队的**发起侍从**（不是队长 —— 募兵队无队长）。给速度补丁用：
        /// 它要靠发起侍从找到「要跟的那支队」才能算目标速度。
        /// </summary>
        public static Hero GetOwnerSquire(MobileParty mp)
        {
            try
            {
                if (mp == null) return null;
                Job j = FindJobByParty(mp);
                return j != null ? FindHero(j.SquireHeroId) : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 该侍从名下**正在招募**的那支募兵队（没有 / 不在地图上则 null）。
        /// 给 `SquirePartyBrain.TryAutoRecruit` 用：Recruit 模式下招募的兵**直接进这支队伍**，
        /// 侍从队一格都不动 —— 这样既没有搬兵、也没有减员，自然不会触发档案对账的遣散误判。
        /// </summary>
        public static MobileParty GetRecruitingParty(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return null;
                Job j = FindJobBySquire(squireHeroId);
                if (j == null || j.State != StateRecruiting) return null;
                MobileParty p = j.Party();
                return (p != null && p.IsActive) ? p : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 该侍从名下**正在招募**的募兵队还差多少人（没有任务返回 0）。
        /// 直接当 `RecruitFromSettlement` 的 `maxCount` 用。
        /// </summary>
        /// <summary>
        /// 【给 `SquirePartyBrain.TryAutoRecruit` 用】本次招募成功后回报计数。
        /// 只在**新口径**累加 —— 新口径用累计计数判「招满没有」，这样侍从队中途打仗减员也不会把计数冲掉。
        /// 旧口径仍以募兵队实际人数为准（`TickJob` 每小时取快照），直接忽略。
        /// </summary>
        public static void ReportRecruited(string squireHeroId, int count)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId) || count <= 0) return;
                Job j = FindJobBySquire(squireHeroId);
                if (j == null || j.IsLegacy || j.State != StateRecruiting) return;

                j.Got += count;
                SaveJobs(SquireManager.GetSquireByStringId(squireHeroId));
                MeritDebug.Log("募兵", string.Format("[募兵] 招募计数 +{0} ⇒ {1}/{2}", count, j.Got, j.Need));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.ReportRecruited异常", ex);
            }
        }

        /// <summary>
        /// 该侍从因**在跑的募兵任务**获得的临时带队上限（没有任务返回 0）。
        /// 公式：`下令那一刻队伍人数 + 本次需求` —— 保证侍从队一定装得下要招的人。
        /// ⚠️ 上限**完全由任务行推导**、不落任何独立状态：任务行一消失（交付完 / 中止 / 超时 / 读档丢失），
        ///    这里立刻归零 ⇒ 维护者要的「交付完立即撤掉」天然成立，也省掉一处读档自愈逻辑。
        /// ⚠️ 旧口径（兵进那支无队长募兵队）不占侍从队名额，一律返回 0。
        /// </summary>
        /// <summary>募兵任务的临时上限余量：不只用「基准 + 需求」刚好卡住，多给一截，
        /// 免得中途有外兵并入/升级叠加时队伍先满、任务却还差人（真机：113/113 而 49/50 ⇒ 站在村里不动）。
        /// 只有任务在跑时生效，任务行消失立刻归零。</summary>
        public const int RecruitCapSlack = 999;

        public static int GetCapGrant(Hero squire)
        {
            try
            {
                if (squire == null) return 0;
                Job j = FindJobBySquire(squire.StringId);
                if (j == null || j.IsLegacy) return 0;
                if (j.State != StateRecruiting && j.State != StateReturning && j.State != StateDelivering) return 0;
                int grant = j.BaseCount + j.Need + RecruitCapSlack;
                return grant > 0 ? grant : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 让该侍从队的「部队人数上限」缓存**立刻失效**、按最新的临时上限重算。
        /// 【为什么要做】原生 `PartyBase.PartySizeLimit` **带缓存**（反编译 `PartyBase.cs:344-356`）：
        /// ```csharp
        /// int versionNo = MemberRoster.VersionNo;
        /// if (_partyMemberSizeLastCheckVersion != versionNo || _cachedPartyMemberSizeLimit == 0) { ...重算... }
        /// ```
        /// 而我们的临时上限（`GetCapGrant`）**不改名册** ⇒ 缓存停在旧值（25）⇒ 招募时
        /// `NumberOfAllMembers >= PartySizeLimit` 一到旧上限就 break，且**批量招募会超编、被原生踢人**
        /// （实测 `兵员=27/25 → 26/25 → 25/25`，这就是维护者看到的「士兵丢失」）。
        /// 【为什么不用 `TroopRoster.UpdateVersion()`（修 11 的做法）】实测无效 ——
        /// 诊断打出 `读前=25 推版本后=25 model直调=56`：model 明明算得出 56，`PartySizeLimit` 却死活不更新，
        /// 说明「`VersionNo++`」这条路在 `PartyBase` 的缓存判定上不起作用。
        /// 【正解】反射调 `PartyBase.InitCache()`（`internal`，`PartyBase.cs:782`）——
        /// 那正是原生自己**读档后重置这批判定版本号**的入口（把 5 个 `*LastCheckVersion` 全置 -1）。
        /// </summary>
        public static void InvalidateSizeLimitCache(Hero squire)
        {
            try
            {
                if (squire == null) return;
                MobileParty mp = squire.PartyBelongedTo;
                if (mp == null || !mp.IsActive) return;
                // 两条路一起走：先说动原生的缓存（读档等场景下可能够用），再硬写兜底
                InvalidateSizeLimitCacheNative(mp.Party);
                ForceSizeLimitCacheNative(mp.Party);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.InvalidateSizeLimitCache异常", ex);
            }
        }

        /// <summary>`PartyBase` 两个私有缓存字段的反射缓存</summary>
        private static System.Reflection.FieldInfo _fPartySizeVer;
        private static System.Reflection.FieldInfo _fPartySizeCap;
        private static bool _partySizeFieldsProbed;

        /// <summary>`PartyBase.InitCache` 的反射缓存（找不到只报一次，不刷屏）</summary>
        private static System.Reflection.MethodInfo _partyInitCacheMethod;
        private static bool _partyInitCacheProbed;

        /// <summary>
        /// 【上限缓存·最终方案】把 `PartyBase` 的人数上限缓存**直接写成模型算出来的值**，并同步判定版本号。
        /// 【为什么走到这一步】前面两条路都**实测无效**（诊断打出 `读前=25 失效后=25 model直调=56`）：
        ///   · `TroopRoster.UpdateVersion()`（`VersionNo++`）—— 不触发重算；
        ///   · 反射 `PartyBase.InitCache()`（把 `*LastCheckVersion` 置 -1）—— 也不触发重算。
        /// 而反编译已确认 `PartySizeLimit` **只有一处实现、没有 setter**（`PartyBase.cs:344`），
        /// 所以只能硬写这两个字段：
        ///   · `_cachedPartyMemberSizeLimit` = 模型当前返回的值（本次立刻生效）；
        ///   · `_partyMemberSizeLastCheckVersion` = 当前 `MemberRoster.VersionNo`（避免下一帧就被判为过期而重算回旧值）。
        /// 之后等名册版本号真的变化触发重算时，模型仍会返回同一个正确值（`GetCapGrant`），所以**不会回退**。
        /// </summary>
        private static void ForceSizeLimitCacheNative(PartyBase party)
        {
            try
            {
                if (party == null) return;
                if (!_partySizeFieldsProbed)
                {
                    _partySizeFieldsProbed = true;
                    const System.Reflection.BindingFlags F =
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var t = typeof(PartyBase);
                    _fPartySizeVer = t.GetField("_partyMemberSizeLastCheckVersion", F);
                    _fPartySizeCap = t.GetField("_cachedPartyMemberSizeLimit", F);
                    if (_fPartySizeVer == null || _fPartySizeCap == null)
                    {
                        MeritModSubModule.LogError("找不到 PartyBase 的人数上限缓存字段，临时上限将无法生效",
                            new MissingFieldException("_partyMemberSizeLastCheckVersion / _cachedPartyMemberSizeLimit"));
                    }
                }
                if (_fPartySizeVer == null || _fPartySizeCap == null) return;

#if VERSION_1_5
                int want = (int)Campaign.Current.Models.PartySizeLimitModel
                    .GetPartyMemberSizeLimit(party, party.IsMobile && party.MobileParty.IsCurrentlyAtSea).ResultNumber;
#else
                int want = (int)Campaign.Current.Models.PartySizeLimitModel
                    .GetPartyMemberSizeLimit(party).ResultNumber;
#endif
                // ⭐ 原生埋点：崩溃时这份标记会写进 logs\native_crash.log（见 MeritModNativeCrashGuard）
                MeritModNativeCrashGuard.MarkNativeStep("ForceSizeLimitCacheNative 写 _cachedPartyMemberSizeLimit");
                _fPartySizeCap.SetValue(party, want);
                MeritModNativeCrashGuard.MarkNativeStep("ForceSizeLimitCacheNative 写 _partyMemberSizeLastCheckVersion");
                _fPartySizeVer.SetValue(party, party.MemberRoster.VersionNo);
                MeritModNativeCrashGuard.MarkNativeStep("ForceSizeLimitCacheNative 已完成");

                int now = (int)_fPartySizeCap.GetValue(party);
                if (now != want)
                {
                    MeritModSubModule.LogError("人数上限缓存写入未生效",
                        new InvalidOperationException(string.Format("期望 {0}，实际 {1}", want, now)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.ForceSizeLimitCacheNative异常", ex);
            }
        }

        private static void InvalidateSizeLimitCacheNative(PartyBase party)
        {
            try
            {
                if (party == null) return;
                if (!_partyInitCacheProbed)
                {
                    _partyInitCacheProbed = true;
                    _partyInitCacheMethod = HarmonyLib.AccessTools.Method(typeof(PartyBase), "InitCache");
                    if (_partyInitCacheMethod == null)
                    {
                        MeritModSubModule.LogError("找不到 PartyBase.InitCache，临时上限将无法主动生效",
                            new MissingMethodException("PartyBase.InitCache"));
                    }
                }
                // ⭐ 原生埋点：`InitCache` 是 internal 反射调用，崩了就靠这一行定位
                MeritModNativeCrashGuard.MarkNativeStep("InvalidateSizeLimitCacheNative 调 PartyBase.InitCache");
                _partyInitCacheMethod?.Invoke(party, null);
                MeritModNativeCrashGuard.MarkNativeStep("InvalidateSizeLimitCacheNative 已完成");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.InvalidateSizeLimitCacheNative异常", ex);
            }
        }

        /// <summary>本次任务要招的人数（`Need`）；没有任务返回 0。</summary>
        public static int GetJobNeed(string squireHeroId)
        {
            try
            {
                Job j = FindJobBySquire(squireHeroId);
                return j != null ? j.Need : 0;
            }
            catch { return 0; }
        }

        /// <summary>本次任务的**基准人数**（下令那一刻侍从队的人数）；没有任务返回 0。
        /// `SquirePartyBrain.TryAutoRecruit` 用它算「招到多少算够」= `BaseCount + Need`。</summary>
        public static int GetJobBaseCount(string squireHeroId)
        {
            try
            {
                Job j = FindJobBySquire(squireHeroId);
                return j != null ? j.BaseCount : 0;
            }
            catch { return 0; }
        }

        /// <summary>该侍从名下有没有**未结束**的募兵任务（招募中 / 返航中 / 待交付）。
        /// 「募兵状态」的各种判定一律用它，而不用 `PartyMode == Recruit` —— 返航段模式已经切走了
        /// （见 `RestoreFinishedModes` 的注释）。</summary>
        public static bool HasActiveJob(Hero squire)
        {
            try
            {
                if (squire == null) return false;
                Job j = FindJobBySquire(squire.StringId);
                return j != null && j.State != StateDelivered;
            }
            catch { return false; }
        }

        /// <summary>
        /// 中止该侍从名下的募兵任务（家族界面「召回部队」按钮与对话「中止任务」两个入口共用）。
        /// 做三件事：旧口径销毁那支募兵队 → 清掉任务行（⇒ 临时上限立刻归零）→ 立即把模式切回原任务。
        /// ⚠️ 新口径**绝不碰侍从的队**：兵留在他队里，玩家照样能通过「管理士兵」拿走，一个都不会丢。
        /// </summary>
        public static bool AbortJob(Hero squire, string reason)
        {
            try
            {
                if (squire == null) return false;
                for (int i = _jobs.Count - 1; i >= 0; i--)
                {
                    Job j = _jobs[i];
                    if (j == null || j.SquireHeroId != squire.StringId) continue;

                    MobileParty p = j.Party();
                    if (j.IsLegacy && p != null && p.IsActive) DestroyRecruitParty(p, reason ?? "任务中止");
                    RemoveJobAt(i, reason ?? "任务中止");

                    string name = squire.Name != null ? squire.Name.ToString() : squire.StringId;
                    MeritDebug.Log("募兵", string.Format(
                        "[募兵] {0} 的募兵任务已中止（{1}）；临时上限随之取消", name, reason ?? "-"));

                    // 立刻切回原模式，不等下一个整点（`RestoreFinishedModes` 本身是每小时兜底）
                    RestoreFinishedModes();

                    // ⚠️ 兜底②：实测「中止之后侍从仍停在 Recruit 模式里继续下募兵移动指令」
                    //    （日志：14 秒 838 次 `前往…募兵`，且**没有** `模式切回` 那一行 ⇒ 上面那条兜底没吃到）。
                    //    中止是玩家主动操作，必须自己收干净 —— 这里再用**模式本身**判一次。
                    SquireInfo si = SquireManager.GetSquireByHero(squire);
                    if (si != null && si.PartyMode == SquirePartyMode.Recruit)
                    {
                        int prevRec = si.RecruitPrevMode;
                        si.RecruitPrevMode = -1;
                        SquirePartyBrain.SetMode(squire, SquirePartyMode.Follow);
                        MeritDebug.Log("募兵", string.Format(
                            "[募兵] {0} 中止后仍停在募兵模式（RecruitPrevMode={1}），已强制切回跟随",
                            name, prevRec));
                    }
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.AbortJob异常", ex);
                return false;
            }
        }

        /// <summary>队伍已达临时上限、任务却还差人 ⇒ 对齐计数并返航。
        /// 【为什么需要】两套计数不同源：`TryAutoRecruit` 按**队伍人数**判满（`BaseCount + Need`），
        /// 任务按 `Need - Got` 判满。中途有外兵并入/升级叠加时队伍先满、计数还差 1 ⇒ 旧逻辑「不接管 + 不返航」
        /// 死锁，表现是侍从站在村里逐帧 Hold（真机：队伍 113/113 而任务 49/50）。</summary>
        public static bool FinishRecruitByCapacity(MobileParty party, string squireHeroId, int current, int target)
        {
            try
            {
                Job j = FindJobBySquire(squireHeroId);
                if (j == null || j.State != StateRecruiting) return false;
                int left = j.Need - j.Got;
                if (left <= 0) return false;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] {0} 队伍已达临时上限（{1}/{2}），任务提前结束（差 {3} 人未招）⇒ 返航交付",
                    party != null && party.Name != null ? party.Name.ToString() : squireHeroId, current, target, left));
                j.Got = j.Need;   // 计数对齐 ⇒ GetRecruitingLeft = 0，不再重进招募
                EnterReturning(j, party, party != null ? party.LeaderHero : null, (int)CampaignTime.Now.ToDays);
                return true;
            }
            catch (Exception ex) { MeritModSubModule.LogError("FinishRecruitByCapacity异常", ex); return false; }
        }

        public static int GetRecruitingLeft(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return 0;
                Job j = FindJobBySquire(squireHeroId);
                if (j == null || j.State != StateRecruiting) return 0;
                int left = j.Need - j.Got;
                return left > 0 ? left : 0;
            }
            catch { return 0; }
        }

        // 【 已移除】此处原为 `GetJobTreeId(squireHeroId)` —— 只供已删除的「编制自检清退」使用
        //   （返回该侍从名下**未结束**任务的目标树，用于把刚招的兵留在清退白名单里）。
        //   清退整块归档 ⇒ `..\_废弃功能\08_编制自检清退_已停用.cs`（连同该方法原文）。
        //   ⚠️ 别和下面的 `GetRecruitingTreeId` 搞混：那一条是**招募口径**（只认 `StateRecruiting`），仍然在用。
        /// <summary>
        /// 该侍从名下**正在招募**的募兵队要的兵种树 id（没有则 null）。
        /// 给 `SquirePartyBrain.TryAutoRecruit` 用：Recruit 模式下本次招募目标以它为准，
        /// 而不是玩家在面板里设的常规偏好。
        /// </summary>
        public static string GetRecruitingTreeId(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId) || _jobs.Count == 0) return null;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    if (j == null || j.SquireHeroId != squireHeroId) continue;
                    if (j.State != StateRecruiting) continue;
                    if (!string.IsNullOrEmpty(j.TreeId)) return j.TreeId;
                }
            }
            catch { }
            return null;
        }

        /// <summary>家族/部队界面状态行用的**长**文本（`SquirePartyBrain.GetStateLongText` 调）。
        /// 没有任何任务时返回「募兵中」，绝不返回 null/空串。</summary>
        public static string DescribeModeForSquire(string squireHeroId)
        {
            try
            {
                if (!string.IsNullOrEmpty(squireHeroId) && _jobs.Count > 0)
                {
                    for (int i = 0; i < _jobs.Count; i++)
                    {
                        Job j = _jobs[i];
                        if (j == null || j.SquireHeroId != squireHeroId) continue;
                        string troop = ResolveTroopName(j.TreeId);
                        if (j.State == StateRecruiting)
                            return string.Format("募兵中 {0}/{1}（{2}）", j.Got, j.Need, troop);
                        if (j.State == StateReturning) return string.Format("募兵返航中 {0}/{1}", j.Got, j.Need);
                        return string.Format("募兵待交付 {0}/{1}", j.Got, j.Need);
                    }
                }
            }
            catch { }
            return "募兵中";
        }

        /// <summary>
        /// 下达任务成功后把发起侍从切进 `SquirePartyMode.Recruit`，并记下原模式以备恢复。
        /// ⚠️ 只在**任务真的建好之后**调用（见 `OnQuantityConfirmed`）；已经在募兵模式时不覆盖记录。
        /// </summary>
        private static void EnterRecruitMode(Hero squire)
        {
            try
            {
                if (squire == null) return;
                SquireInfo info = SquireManager.GetSquireByHero(squire);
                if (info == null) return;

                if (info.PartyMode != SquirePartyMode.Recruit)
                {
                    info.RecruitPrevMode = (int)info.PartyMode;
                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 进入募兵模式（原模式 {1}，任务完成后自动切回）",
                        squire.Name != null ? squire.Name.ToString() : squire.StringId, info.PartyMode));
                }
                SquirePartyBrain.SetMode(squire, SquirePartyMode.Recruit);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.EnterRecruitMode异常", ex);
            }
        }

        /// <summary>
        /// 每小时兜底：把「已经没有任何募兵任务、却还停在募兵模式」的侍从切回各自的原模式。
        /// ⚠️ **这是唯一的出口** —— 任务可能在读档时丢失、募兵队可能被外部销毁（战斗全灭/被解散），
        ///    没有这一扫，侍从会永远卡在「募兵」状态里不动。
        /// </summary>
        public static void RestoreFinishedModes()
        {
            try
            {
                // ⚠️ 任务表还没从存档恢复时（`LoadJobs` 未跑完），**绝不能**判「任务结束了没有」——
                //    这时 `_jobs` 恒为空，会把所有在跑的募兵任务误判成已完成、把侍从的模式切走。
                if (!_jobsLoaded) return;

                List<SquireInfo> all = SquireManager.Squires;
                if (all == null || all.Count == 0) return;
                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    // ⚠️ 判据用 `RecruitPrevMode` 而**不是** `PartyMode == Recruit`：
                    //    新口径达标后会把模式切成 `ReturnHome` 避敌返航，到位后 `CheckReturnHomeArrivals`
                    //    又切成 `Follow` —— 那时 `PartyMode` 早就不是 Recruit 了。若按 PartyMode 判，
                    //    任务结束后就永远切不回原模式，侍从会平白丢掉原来的巡逻 / 驻守任务。
                    if (info == null || info.RecruitPrevMode < 0) continue;
                    if (FindJobBySquire(info.HeroStringId) != null) continue;   // 还有任务在跑，别动

                    int prev = info.RecruitPrevMode;
                    info.RecruitPrevMode = -1;
                    // 原模式越界 / 就是募兵模式本身 / 是「驻留」⇒ 一律退回跟随玩家（最安全的默认）
                    SquirePartyMode back = (prev >= 0 && prev <= (int)SquirePartyMode.ReturnHome
                                            && prev != (int)SquirePartyMode.Recruit
                                            && prev != (int)SquirePartyMode.Stationed)
                        ? (SquirePartyMode)prev
                        : SquirePartyMode.Follow;

                    Hero h = FindHero(info.HeroStringId);
                    if (h != null && SquireManager.IsSquire(h))
                        SquirePartyBrain.SetMode(h, back);
                    else
                        info.PartyMode = back;   // 英雄暂时不在场（驻留/离队）⇒ 只改字段，等他回来自然生效

                    MeritDebug.Log("募兵", string.Format("[募兵] {0} 募兵任务已结束，模式切回「{1}」",
                        (h != null && h.Name != null) ? h.Name.ToString() : info.HeroStringId, back));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.RestoreFinishedModes异常", ex);
            }
        }

        /// <summary>
        /// 【募兵交付·即时收尾】原生部队界面关闭时由补丁 `SquireRecruitDeliverClosePatch` 调用。
        /// 把「已经开过交付界面、正等玩家关界面」的任务**当场**清掉，省掉 `TickJob` 那一拍轮询延迟
        /// （不然玩家取完兵再对话，他还会让你「接收部队」——因为任务还没清、`HasActiveJob` 仍为 true，
        /// 模式也还没切回 `Follow`；维护者  报的就是这个）。
        /// ⚠️ 两种口径分开处理：
        ///   · **新口径**（容器 = 侍从自己的队）⇒ 直接 `RemoveJobAt`：任务一清，临时上限立刻归零，无任何销毁动作；
        ///   · **旧口径**（兵在那支无队长募兵队）⇒ 只置 `StateDelivered`，**交给每小时 `TickJob` 去销毁部队** ——
        ///     不在界面关闭的同一调用栈里动部队，那是危险时机。
        /// 最后 `RestoreFinishedModes()` 立刻把侍从模式切回原任务（通常是 Follow）。
        /// </summary>
        public static void OnPartyScreenClosed()
        {
            try
            {
                if (_jobs.Count == 0) return;
                bool touched = false;
                for (int i = _jobs.Count - 1; i >= 0; i--)
                {
                    Job j = _jobs[i];
                    if (j == null) continue;
                    if (!j.ScreenOpened) continue;                 // 界面没开过 ⇒ 与我们无关
                    if (j.State != StateDelivering) continue;

                    if (j.IsLegacy)
                    {
                        j.State = StateDelivered;
                        SaveJobs(SquireManager.GetSquireByStringId(j.SquireHeroId));
                    }
                    else
                    {
                        RemoveJobAt(i, "交付完毕");
                    }
                    touched = true;
                    MeritDebug.Log("募兵", string.Format("[募兵] 交付界面已关闭（即时收尾）：{0}",
                        j.SquireHeroId));
                }
                if (touched) RestoreFinishedModes();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.OnPartyScreenClosed异常", ex);
            }
        }

        /// <summary>
        /// **反向纠偏**：任务还在招募中（`StateRecruiting`）、但侍从的模式不是 `Recruit` 时，强制纠回 `Recruit`。
        /// ⚠️ 为什么需要：任务行与模式是**两份独立落档的数据**，只要任何一条路径顺手改了模式，
        ///    侍从就会「任务在、对话是募兵状态，却不走募兵 AI」⇒ 表现为「只在村边打转、一个兵都不招」
        ///    （ 实测正是如此：`[募兵诊断] 进入` 之后什么都不发生，因为模式已不是 Recruit）。
        ///    这道每小时跑一次，既兜底、也在日志里留痕（配合 `SetMode` 的调用栈日志可定位真凶）。
        /// ⚠️ **只纠 `StateRecruiting`**：返航 / 交付阶段模式本来就该是 `ReturnHome`，纠回来反而会打断返航。
        /// </summary>
        public static void EnsureRecruitModes()
        {
            try
            {
                if (!_jobsLoaded || _jobs.Count == 0) return;
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    if (j == null || j.IsLegacy) continue;
                    if (j.State != StateRecruiting) continue;

                    Hero h = FindHero(j.SquireHeroId);
                    if (h == null || !h.IsAlive) continue;
                    SquireInfo info = SquireManager.GetSquireByHero(h);
                    if (info == null) continue;
                    if (info.PartyMode == SquirePartyMode.Recruit) continue;

                    if (info.RecruitPrevMode < 0) info.RecruitPrevMode = (int)SquirePartyMode.Follow;
                    SquirePartyMode was = info.PartyMode;
                    SquirePartyBrain.SetMode(h, SquirePartyMode.Recruit);
                    MeritDebug.Log("募兵诊断", string.Format(
                        "[募兵诊断] 纠偏：{0} 正在募兵但模式是「{1}」，已强制切回 Recruit",
                        h.Name != null ? h.Name.ToString() : j.SquireHeroId, was));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.EnsureRecruitModes异常", ex);
            }
        }

        // ───────────────────────── 任务存取 ─────────────────────────

        private static Job FindJobByParty(MobileParty mp)
        {
            if (mp == null) return null;
            for (int i = 0; i < _jobs.Count; i++)
                if (_jobs[i].PartyStringId == mp.StringId) return _jobs[i];
            return null;
        }

        private static Job FindJobBySquire(string squireHeroId)
        {
            if (string.IsNullOrEmpty(squireHeroId)) return null;
            for (int i = 0; i < _jobs.Count; i++)
                if (_jobs[i].SquireHeroId == squireHeroId) return _jobs[i];
            return null;
        }

        private static void RemoveJobAt(int index, string reason)
        {
            try
            {
                if (index < 0 || index >= _jobs.Count) return;
                Job job = _jobs[index];
                _jobs.RemoveAt(index);
                SquireInfo info = SquireManager.GetSquireByStringId(job.SquireHeroId);
                SaveJobs(info);
                // 任务结束 ⇒ 临时上限随之取消，**立刻**让上限缓存失效，队伍上限即时回落到**原生 PartySizeLimit**
                if (!job.IsLegacy) InvalidateSizeLimitCache(FindHero(job.SquireHeroId));
                MeritDebug.Log("募兵", string.Format("[募兵] 募兵任务结束：{0}（{1}/{2}）",
                    reason ?? "-", job.Got, job.Need));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.RemoveJobAt异常", ex);
            }
        }

        /// <summary>把 `_jobs` 全量写回**发起方侍从档案**（`SquireInfo.RecruitPartyLines`，随档保存）。
        /// ⚠️ 每行只属于一个侍从 ⇒ 写回时按 HeroStringId 过滤，不动别人的行。</summary>
        private static void SaveJobs(SquireInfo info)
        {
            try
            {
                if (info == null) return;
                if (info.RecruitPartyLines == null) info.RecruitPartyLines = new List<string>();

                var lines = new List<string>();
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    if (j.SquireHeroId != info.HeroStringId) continue;
                    lines.Add(string.Join(Sep.ToString(), new[]
                    {
                        j.SquireHeroId ?? "",
                        j.PartyStringId ?? "",
                        j.TreeId ?? "",
                        j.Need.ToString(CultureInfo.InvariantCulture),
                        j.Got.ToString(CultureInfo.InvariantCulture),
                        j.StartDay.ToString(CultureInfo.InvariantCulture),
                        j.State.ToString(CultureInfo.InvariantCulture),
                        j.BaseCount.ToString(CultureInfo.InvariantCulture)   // 第 8 项：新口径的基准人数
                    }));
                }
                info.RecruitPartyLines = lines;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.SaveJobs异常", ex);
            }
        }

        /// <summary>
        /// 会话启动 / 读档后重建内存任务表（由 `SquireFollowBehavior.OnSessionLaunched` → `RefreshAll` 的路径调用）。
        /// **幂等**：每次全量重建，不在原表上追加。
        /// ⚠️ 读档后 `MobileParty` 引用要重解析（按 `partyStringId` 在 `MobileParty.All` 里找）——找得到就是重生，
        ///    找不到就是那支队已经不在了，任务在下次 TickHourly 里被自动清掉。
        /// </summary>
        public static void LoadJobs()
        {
            try
            {
                _jobs.Clear();
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || info.RecruitPartyLines == null) continue;
                    for (int i = 0; i < info.RecruitPartyLines.Count; i++)
                    {
                        Job j = ParseLine(info.RecruitPartyLines[i], info.HeroStringId);
                        if (j == null) continue;

                        // 「交付中」是跨不了档的瞬时态：读档后回到「返航」，等下次到位再弹界面
                        if (j.State == StateDelivering || j.State == StateDelivered) j.State = StateReturning;
                        // 旧口径（兵进那支无队长募兵队）：`Got` 存的是队内人数快照，读回来按实际人数对齐，
                        // 免得进度在「存档里的旧读数」与「实时人数」之间来回跳。
                        if (j.IsLegacy)
                        {
                            MobileParty legacyParty = j.Party();
                            if (legacyParty != null) j.Got = CountRecruitParty(legacyParty);
                        }
                        // 「招募中」的队伍若读档后已不在（极少数），下面 TickHourly 会清
                        _jobs.Add(j);
                    }
                }

                int meaningful = 0;
                for (int i = 0; i < _jobs.Count; i++)
                    if (_jobs[i].State == StateRecruiting || _jobs[i].State == StateReturning) meaningful++;

                if (meaningful > 0)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 读档恢复募兵任务：{0} 支", meaningful));
                    // 任务行与模式是**两份独立落档的数据**，读档后必须对齐一次：
                    // 有任务就该在 Recruit 模式（否则侍从会像 Follow 那样跟着玩家跑，而对话仍是募兵状态）。
                    ReAlignModesForRestoredJobs();
                    TickHourly();   // 立刻对齐一次状态（重下跟随指令）
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.LoadJobs异常", ex);
            }
            finally
            {
                // 无论解析成功与否都放行 `RestoreFinishedModes` —— 否则一次异常会让那条兜底整个会话失效
                _jobsLoaded = true;
            }
        }

        /// <summary>
        /// 读档恢复任务后，把「有任务但模式不是 `Recruit`」的侍从**对齐回募兵模式**。
        /// ⚠️ 为什么需要：`SquireInfo.PartyMode` 与任务行是两份独立落档的数据，
        ///    只要历史上出现过一次「任务已清、模式没切」或「模式被别的路径改掉」，读档后就会错位 ——
        ///    表现为「任务在、对话是募兵状态，但人却像跟随时一样跟着玩家跑」。
        /// 顺带补 `RecruitPrevMode`：它若丢了（-1），任务结束时就没法切回原模式。
        /// </summary>
        private static void ReAlignModesForRestoredJobs()
        {
            try
            {
                for (int i = 0; i < _jobs.Count; i++)
                {
                    Job j = _jobs[i];
                    // 旧口径：兵进的是那支独立募兵队，侍从本人不需要切模式
                    if (j == null || j.IsLegacy) continue;

                    Hero h = FindHero(j.SquireHeroId);
                    if (h == null || !h.IsAlive) continue;
                    SquireInfo info = SquireManager.GetSquireByHero(h);
                    if (info == null) continue;

                    if (info.RecruitPrevMode < 0) info.RecruitPrevMode = (int)SquirePartyMode.Follow;

                    if (info.PartyMode == SquirePartyMode.Recruit) continue;

                    SquirePartyMode was = info.PartyMode;
                    SquirePartyBrain.SetMode(h, SquirePartyMode.Recruit);
                    MeritDebug.Log("募兵", string.Format(
                        "[募兵] 读档对齐：{0} 有募兵任务但模式是「{1}」，已切回募兵模式",
                        h.Name != null ? h.Name.ToString() : j.SquireHeroId, was));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.ReAlignModesForRestoredJobs异常", ex);
            }
        }

        /// <summary>解析一行 `squireHeroId|partyStringId|treeId|need|got|startDay|state[|baseCount]`。
        /// ⚠️ 第 8 项 `baseCount` 是**新口径**才有的：旧存档的行只有 7 项，缺它就说明那是一条旧口径任务
        ///    （`PartyStringId` 非空），由 `LoadJobs` 按募兵队实际人数对齐。格式非法返回 null（跳过）。</summary>
        private static Job ParseLine(string line, string fallbackSquireId)
        {
            try
            {
                if (string.IsNullOrEmpty(line)) return null;
                string[] p = line.Split(Sep);
                if (p.Length < 4) return null;

                var j = new Job();
                j.SquireHeroId = string.IsNullOrEmpty(p[0]) ? fallbackSquireId : p[0];
                j.PartyStringId = p[1];
                j.TreeId = p[2];
                int need;
                if (!int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out need)) return null;
                if (need < MinNeed) need = MinNeed;
                if (need > MaxNeed) need = MaxNeed;
                j.Need = need;

                int got = 0, startDay = 0, state = StateRecruiting, baseCount = 0;
                if (p.Length > 4) int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out got);
                if (p.Length > 5) int.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out startDay);
                if (p.Length > 6) int.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out state);
                if (p.Length > 7) int.TryParse(p[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out baseCount);
                j.Got = got;
                j.StartDay = startDay;
                j.State = state;
                j.BaseCount = baseCount;
                j.DeliverWaitDay = -1;
                return j;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPartyService.ParseLine异常", ex);
                return null;
            }
        }

        // ───────────────────────── 小工具 ─────────────────────────

        private static int SafeDay()
        {
            try { return (int)CampaignTime.Now.ToDays; }
            catch { return 0; }
        }

        /// <summary>当前游戏**小时**刻度（取不到返回 -1）。
        /// 用于 0.25 天（= 6 小时）这类**小时级**窗口 —— 天数刻度太粗，装不下四分之一天。</summary>
        private static int NowHour()
        {
            try { return (int)CampaignTime.Now.ToHours; }
            catch { return -1; }
        }

        private static Hero FindHero(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return null;
            try { return Hero.FindFirst(h => h != null && h.StringId == heroId); }
            catch { return null; }
        }

        private static int TierOfElementId(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return 0;
            try
            {
                CharacterObject t = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                return t != null ? t.Tier : 0;
            }
            catch { return 0; }
        }

        private static string ResolveTroopName(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return "?";
            try
            {
                CharacterObject t = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                if (t != null && t.Name != null)
                {
                    string n = t.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            return troopId;
        }
    }
}
