using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【界面收尾工具】—— 把"盖在大地图上的界面"关掉，让玩家真的回到大地图。
    ///
    /// ⚠️ 为什么需要它（维护者  实测报的：「结婚和分封都关闭了对话，但没有回到大地图，
    ///   而是留在部队或者家族界面」）：
    ///   侍从对话可以从**部队界面**（部队页点侍从）或**家族界面**（家族页点成员）里发起；
    ///   对话关掉之后**底下那个界面还在** ⇒ 玩家看到的是"部队 / 家族界面"（婚礼过场也会被压在它底下）。
    ///
    /// ⚠️ 两类界面**走的是两套体系**，必须分别处理（都有反编译实证）：
    ///   · **部队界面** = `PartyState` ⇒ 走**晋升验证过的那条路**：
    ///     `PartyScreenClosePatch.ForceClosePartyPresentation()`（反射调用**非公开**的
    ///     `PartyScreenHelper.ClosePartyPresentation`，见 `GarrisonAndRescuePatches.cs:130-150`）。
    ///     ⚠️ 原生 public 的 `Helpers.PartyScreenHelper.CloseScreen(true)` **关不掉**（实测）；
    ///   · **家族界面 = `GameState`（`ClanState`）驱动** ⇒ 原生自己关它就是
    ///     `GauntletClanScreen.CloseClanScreen()` ⇒ `Game.Current.GameStateManager.PopState()`
    ///     （`GauntletClanScreen.cs:214-218`）。
    ///
    /// ⭐⭐  深夜【时序复盘后的正解】：**改成"等场景退干净再关"的延迟重试** ——
    ///   实测时序（`rgl_log_4712.txt`）：`ConversationEnded` 触发的那一刻，`ActiveState` **仍然是 `MissionState`**
    ///   （对话场景还没退出）⇒ 若此时直接跳过，等家族 / 部队界面被原生恢复出来时就**没人再管了**
    ///   （实测那 1.1 秒里玩家只能自己关）。
    ///   ⇒ 现在：发现"Mission 还在" ⇒ **排到下一帧再试**（**真实时间上限 15 秒**，**含"放弃"终态**）；
    ///     等场景退掉、界面刚恢复 ⇒ 白名单命中 ⇒ 关掉它。
    ///   ⚠️⚠️ ** 深夜续修（维护者报「你连对话本身都没关闭」）**：重试"排到下一帧"能成立，
    ///     前提是**队列真的在推进** —— 而原来 `MeritDeferredAction` 只挂 `Campaign.Tick` 的 Postfix，
    ///     **`Campaign.Tick` 在 Mission（对话 / 场景）期间根本不跑** ⇒ 队列整个冻结
    ///     （日志实证：入队到执行差 **8 秒 / 52 秒**）⇒ 这里的重试与"关对话"全部晚到。
    ///     根治 = `MeritMissionBehavior.OnMissionTick` 补第二条驱动（原生 `ConversationMissionLogic`
    ///     就是在 `OnMissionTick` 里调 `EndConversation()` 的）。
    ///
    /// ⚠️⚠️ **崩溃教训（务必记牢）**：曾经把判据写成"**不是 `MapState` 就弹**"，结果把
    ///   `MissionState`（对话 / 场景）也弹掉了 ⇒ 日志 `已请求关闭叠加界面（MissionState）` 之后紧跟
    ///   `Voice object for text id is not found:` ⇒ **游戏崩溃**。
    ///   ⇒ **在引擎状态机上，"不在黑名单就动手"等于玩火**：只能**动自己明确认识的那一个**（白名单）。
    ///
    /// ⚠️ 日志纪律：**只在"首次尝试"与"状态变化"时打** —— 重试是每帧级的，逐帧打会刷屏（踩过的坑）。
    /// ⚠️ 全程 try-catch 且**绝不抛**：关不掉界面属于"体验问题"，不该阻断成婚 / 分封（失败留 `LogError`）。
    /// </summary>
    internal static class MeritScreenHelper
    {
        /// <summary>
        /// 收尾重试的**真实时间**上限（秒）。
        /// ⚠️⚠️  深夜：判据从「30 帧」改成「15 秒」—— 给 `MeritDeferredAction` 补了
        ///   `MeritMissionBehavior.OnMissionTick` 这条驱动之后，队列**在场景里也跑得飞快**
        ///   （30 帧 ≈ 半秒就烧完），而"对话 / 场景退干净"实测要 **1~2 秒**
        ///   ⇒ 原来的帧数上限**每次都在场景结束前就放弃**，等于白重试（这本身就违反"重试要有意义"）。
        /// ⚠️ 用 `DateTime.UtcNow` 而不是游戏时间：场景里游戏时间可能停。
        /// </summary>
        private const double RetryDeadlineSeconds = 15;

        /// <summary>收尾重试的截止时刻（⚠️ **真实时间**）。每次 `CloseMapOverlays()` 重新计时。</summary>
        private static DateTime _retryDeadlineUtc = DateTime.MinValue;

        /// <summary>
        /// [ 维护者报 面板开了就关 第二次定案] **收尾重试的中止标志**。
        ///   实测 rgl_log_11100（10:58:23.465~23.629）：Run() 第 1 步那句 ForceClosePartyPresentation
        ///   是 每次重试都调 的，而 Run() 在 场景还忙(MissionState) 时会排下一帧重试 ——
        ///   结果我们刚把**建队界面**打开(23.268)，重试又跑了一次，把新界面当成旧界面关掉(23.542 PopScreen)。
        ///   => 凡是 接下来要主动开界面 的路径，除了撤销待拦标记，**还必须中止这条重试链**。
        /// </summary>
        private static bool _retryAborted;
        private static readonly HashSet<GameState> _closingOverlays = new HashSet<GameState>();
        private static readonly HashSet<GameState> _suppressedOverlays = new HashSet<GameState>();
        private static int _suppressGeneration;

        // Bind cleanup to existing state objects, never to the next state of the same type.
        private static void CaptureOverlays(HashSet<GameState> targets)
        {
            targets.Clear();
            GameState state = Game.Current?.GameStateManager?.ActiveState;
            while (state != null)
            {
                if (state is TaleWorlds.CampaignSystem.GameState.PartyState || IsClanState(state))
                    targets.Add(state);
                state = state.Predecessor;
            }
        }

        /// <summary>「等场景退干净」的等待上限（帧）。600 帧 ≈ 10 秒；到点**照常执行**，绝不丢弃。</summary>
        /// ⚠️  深夜从 300 提到 600：`forCutscene` 现在要等**两段**
        ///   （① 判据变干净 ② 再等 `CutsceneSettleFrames` 帧稳定期）⇒ 原来那 300 帧会不够用。
        private const int MaxSceneWaitFrames = 600;

        /// <summary>
        /// 【过场专用 · 最短稳定期】判据已经干净之后，**再等这么多帧**才真的去播过场。
        ///
        /// ⚠️ 为什么判据之外还要加这一段（实测两个端点）：
        ///   · ✅ 成功那次（21:49，定居点内对话）：从"对话结束"到"加载 `scn_cutscene_wedding`"**隔了 3 秒**；
        ///   · ❌ 崩溃那两次（22:06 / 23:04，大地图对话）：只隔了 **84 / 80 毫秒**，紧接着就是原生访问违例（`0xC0000005`）。
        ///   ⇒ `IsOverlaySuspended()` 落下只证明**界面对象**拆完了，引擎侧的**场景资源释放**可能还有尾巴
        ///     ⇒ 用这 60 帧（60fps 下 ≈ 1 秒）把尾巴兜住。
        /// ⚠️ **只对 `forCutscene: true` 生效** —— 界面收尾（`Run()` 的重试）一秒都不多等。
        /// </summary>
        private const int CutsceneSettleFrames = 60;

        public static void CloseMapOverlays()
        {
            CaptureOverlays(_closingOverlays);
            _retryAborted = false;   // 新的一轮收尾 => 复位中止标志
            _retryDeadlineUtc = DateTime.UtcNow.AddSeconds(RetryDeadlineSeconds);
            Run(firstAttempt: true, attempt: 0);
        }

        /// <summary>
        /// 【唯一出口】场景（对话 / 战斗 / 任何 `Mission*` 场景）是否还压在 GameState 栈顶。
        /// ⚠️ 判据**只能有这一处**：`Run()` 的收尾重试、婚配「段 2 等场景退干净」都读它 ——
        ///   别处再各写一套「ActiveState 名字里有没有 Mission」⇒ 口径分裂且零报错。
        /// ⚠️ 判不出来（拿不到 `Game` / 抛异常）一律返回 **false（= 不忙）**：宁可照常执行，绝不因此卡住业务。
        /// </summary>
        public static bool IsSceneBusy()
        {
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                GameState active = (gsm != null) ? gsm.ActiveState : null;
                if (active == null) return false;
                return active.GetType().Name.IndexOf("Mission", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【大地图对话是否还在】—— ⚠️⚠️ **大地图对话不走 `Mission`**：它是
        ///   `SandBox.View.Map.MapConversationTableau`，**挂在 `MapState` 之下** ⇒ 对话期间
        ///   `ActiveState` 仍是 `MapState` ⇒ 上面的 `IsSceneBusy()` **看不见它**。
        ///
        /// ⭐  深夜（婚礼过场崩溃定案 · `内部经验记录` 第十九批）：
        ///   判据取**原生自己的开关** `MapState.MapConversationActive`（`MapState.cs:64`；
        ///   `:209-218` 由 `OnMapConversationStarts` / `OnMapConversationOver` 置位）
        ///   ⇒ **只有游戏自己宣布对话结束才落下**，正是"等它退干净"要等的那一刻。
        ///   ⚠️ **不能**用 `ConversationManager.IsConversationInProgress`：它在 `EndConversation()`
        ///      （`:780`）里就置回 false 了，**比 tableau 拆完更早**（实测就是这一条把过场放跑了）。
        /// ⚠️ 与 `IsSceneBusy()` 同理：判不出来（拿不到 `Game` / 抛异常）一律返回 **false**。
        /// </summary>
        public static bool IsMapConversationBusy()
        {
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                if (gsm == null) return false;
                TaleWorlds.CampaignSystem.GameState.MapState mapState =
                    gsm.ActiveState as TaleWorlds.CampaignSystem.GameState.MapState;
                return mapState != null && mapState.MapConversationActive;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【地图是不是被叠加层挂起】—— 唯一出口，读 `GameStateManager.ActiveStateDisabledByUser`
        /// （`GameStateManager.cs:74` = `_activeStateDisableRequests.Count > 0`）。
        ///
        /// ⭐⭐  深夜（**队外骑士结婚 · 过场闪退**第二轮定案）：
        ///   **这是"对话界面连同它的场景资源已经拆完"的原生开关**。证据在 `GauntletMapConversationView`：
        ///     · `CreateConversationView()`（`:193-215`）**最后一行** `RegisterActiveStateDisableRequest(this)`；
        ///     · `DestroyConversationView()`（`:229-253`）的顺序是
        ///       `_dataSource.OnFinalize()` → `MapScreen.RemoveLayer` → **`_conversationCategory.Unload()`**
        ///       （这一步才会打出引擎的 `Scene_view::clear_all(scn_conversation_tableau)`）
        ///       → `ConversationManager.Handler = null` → **最后**才 `UnregisterActiveStateDisableRequest(this)`。
        ///   ⇒ **"挂起解除"这个信号必然晚于"对话场景开始清理"**，正是要等的那一刻。
        ///   ⚠️ 而 `MapState.MapConversationActive`（第六十轮用的那个）**太早** ——
        ///     它在 `Conversation End` 那一刻就落下了（比 tableau 拆完早得多）。
        ///
        /// ⚠️ 判不出来（拿不到 `Game` / 抛异常）一律返回 **true（= 当作"还挂着"）** ——
        ///   与 `IsSceneBusy()` 的默认值相反：那边宁可照常执行也别卡业务，**这边宁可多等一会儿也绝不崩**。
        /// </summary>
        public static bool IsOverlaySuspended()
        {
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                if (gsm == null) return true;
                return gsm.ActiveStateDisabledByUser;
            }
            catch { return true; }
        }

        /// <summary>
        /// 【播过场动画专用的唯一出口】= 场景退干净 **且** 大地图对话退干净 **且** 地图不再被叠加层挂起。
        ///
        /// ⭐⭐  深夜（队外骑士 vs 队内侍从的**唯一实质差别**，日志铁证）：
        ///   · **队内侍从**的对话是 **`MissionState`**（真 Mission）—— 实测 `rgl_log_13868`：
        ///     `[界面] 收尾检查：当前 GameState = MissionState` ⇒ `IsSceneBusy()` **为真**
        ///     ⇒ 我们的"主动关对话 → 等它退干净 → 再播"整条链**恰好生效** ⇒ 过场正常播完；
        ///   · **队外骑士**的对话是 `MapState` 上的 `encounter_meeting`（tableau）⇒ 上面那条**恒为假**
        ///     ⇒ 一步不等就播 ⇒ 旧场景（对话 tableau）还没拆完就开始加载 `scn_cutscene_wedding` ⇒ 原生访问违例。
        ///   ⇒ 这个出口就是**把侍从身上"恰好成立"的条件，在骑士这条路上显式补出来**。
        ///
        /// ⚠️⚠️ **只给"会加载新场景的重活"用**（`ShowSceneNotification` 这类）——
        ///   **绝不能**拿它去驱动 `Run()` 的界面收尾：收尾**正是负责关对话 / 关界面**的那一步，
        ///   若判据里含"对话还在"，就变成"**等对话关掉才去关对话**"的**自锁**
        ///   ⇒ 一直空转到 15 秒死线才放弃（这正是当初卡死 1 分 45 秒那一类形态）。
        /// </summary>
        public static bool IsClearForCutscene()
        {
            return !IsSceneBusy() && !IsMapConversationBusy() && !IsOverlaySuspended();
        }

        /// <summary>
        /// 【等场景退干净再执行】—— 把 `action` 排到「`IsSceneBusy()` 变 false」的那一帧调用。
        /// ⚠️ `forCutscene: true` 时判据换成 `IsClearForCutscene()`（**还要等大地图对话退出**）——
        ///    深夜婚礼过场崩溃定案后补：大地图对话压在 `MapState` 之下，`IsSceneBusy()` **看不见它**。
        ///
        /// ⭐⭐  深夜（维护者报「你连对话本身都没关闭」）：给 `MeritDeferredAction` 补了
        ///   `MeritMissionBehavior.OnMissionTick` 这条驱动之后，队列**在对话场景里也能推进**了 ——
        ///   好处是「关对话」终于赶得上；**代价**是原本靠"队列冻结"**意外躲开**的重活
        ///   （婚礼过场 `ShowSceneNotification` / 改英雄归属）现在会**在对话还开着时**被执行 ——
        ///   那正是当初卡死 1 分 45 秒的形态（在 UI 还没拆干净时播过场）。
        ///   ⇒ 这类重活必须**显式等一步**：等 `MissionState` 退掉再播。
        /// ⚠️ 到上限仍没退 ⇒ **照常执行**并留一行正面日志（绝不静默丢弃 —— 否则"过场没播"与
        ///   "根本没排过"在日志里同形）。
        /// ⚠️ 日志只在 **首次等待 / 等到 / 放弃** 三个状态变化点打（本函数是每帧级的）。
        /// </summary>
        public static void RunWhenSceneClear(string tag, Action action, int attempt = 0, bool forCutscene = false)
        {
            try
            {
                if (action == null) return;

                // ⚠️ `forCutscene` **只改判据、不改别的调用方**：
                //   false（默认）= 只看 `IsSceneBusy()`（对话 / 战斗场景 —— 现状不变）；
                //   true = 还要等**大地图对话**退干净（`IsClearForCutscene()`）。
                //   ⚠️ 只有"**会加载新场景**"的重活（婚礼过场 `ShowSceneNotification`）才配 true；
                //     绝不可拿 true 去驱动界面收尾（会自锁，理由见 `IsClearForCutscene()`）。
                string what = forCutscene ? "场景/大地图对话" : "场景";
                bool busy = forCutscene ? !IsClearForCutscene() : IsSceneBusy();

                // ⭐ 过场专用：判据变干净之后**再等一段稳定期**（`CutsceneSettleFrames` 帧）才真的播。
                //   ⚠️ 依据见那个常量的注释：判据只证明**界面对象**拆完，引擎侧的**场景资源释放**可能还有尾巴
                //      （队内侍从那次是 `MissionState`、等到 `IsSceneBusy()` 落下才播 ⇒ 成功；
                //        队外骑士那次判据恒假 ⇒ 0 帧就播 ⇒ 闪退）。
                //   ⚠️ 只对 `forCutscene` 生效：界面收尾（`Run()` 的重试）一秒都不多等。
                bool settling = forCutscene && !busy && attempt < CutsceneSettleFrames;

                if (busy || settling)
                {
                    if (attempt >= MaxSceneWaitFrames)
                    {
                        MeritModSubModule.LogInfo(string.Format(
                            "{0}：等{1}退出已达上限（{2} 帧），**照常执行**（不丢弃）", tag, what, MaxSceneWaitFrames));
                    }
                    else
                    {
                        if (attempt == 0)
                        {
                            if (busy)
                                MeritModSubModule.LogInfo(string.Format(
                                    "{0}：{1}还没退干净 ⇒ 排队等它退出（上限 {2} 帧）", tag, what, MaxSceneWaitFrames));
                            else
                                MeritModSubModule.LogInfo(string.Format(
                                    "{0}：{1}已清空 ⇒ 再等 {2} 帧稳定期后执行（防引擎侧场景资源释放的尾巴）",
                                    tag, what, CutsceneSettleFrames));
                        }
                        MeritDeferredAction.Enqueue(() => RunWhenSceneClear(tag, action, attempt + 1, forCutscene));
                        return;
                    }
                }
                else if (attempt > 0)
                {
                    MeritModSubModule.LogInfo(string.Format("{0}：{1}已退出（等了 {2} 帧）⇒ 开始执行", tag, what, attempt));
                }

                action();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("等场景退出后执行失败（该动作已丢弃）：" + tag, ex);
            }
        }

        /// <summary>
        /// 收尾主体。`attempt` 是"已经重试了几帧"（0 = 首次）。
        /// ⚠️ 重试用 `MeritDeferredAction`（由 `Campaign.Tick` 的 Postfix 每帧驱动，**含暂停**）。
        /// </summary>
        private static void Run(bool firstAttempt, int attempt)
        {
            // ⭐⭐ ：**我们要主动开界面时，这里必须立刻停手** ——
            //   否则下面第 ① 步的 ForceClosePartyPresentation 会把刚打开的新界面当成旧界面关掉
            //   （实测：建队界面打开 361ms 后被关；详见 _retryAborted 的说明）。
            if (_retryAborted) return;

            // ── ② 安全闸：**只有"正在打仗"和"在定居点内"才不动** ──
            //   ⚠️⚠️  深夜修正（维护者报「两个界面一个都没解决」）：原来写的是
            //     `PlayerEncounter.Current != null ⇒ 跳过`，这个判据**太宽** ——
            //     **对话本身就是一种遭遇**（`encounter_meeting`），所以"对话刚结束"那一刻
            //     `PlayerEncounter.Current` **常常还非 null**（日志实证：`[界面] 收尾跳过：当前处于遭遇中`
            //     紧挨着 `[婚配] 成婚前收尾：已调用对话方自己的遭遇收尾`，而遭遇收尾是**之后**才做的）
            //     ⇒ 把关界面的动作**整个跳过了** —— 这才是"两个界面一个都没解决"的真因之一。
            //   ⇒ 收窄成：**只有真在打仗**（`PlayerEncounter.Battle != null`，static 属性）才跳过；
            //     定居点内那条**保留**（`LocationEncounter` 是 `0xC0000005` 的雷区，一个字都别动）。
            try
            {
                if (PlayerEncounter.Battle != null)
                {
                    if (firstAttempt) MeritModSubModule.LogInfo("[界面] 收尾跳过：当前正在战斗遭遇中（保护战斗流程）");
                    return;
                }
                if (MobileParty.MainParty != null && MobileParty.MainParty.CurrentSettlement != null)
                {
                    if (firstAttempt) MeritModSubModule.LogInfo("[界面] 收尾跳过：当前在定居点内（保护 LocationEncounter）");
                    return;
                }
            }
            catch (Exception gex)
            {
                if (firstAttempt)
                    MeritModSubModule.LogError("界面收尾：安全闸判断异常（按「继续」处理）", gex);
            }

            // ── ③ GameState：场景未退 ⇒ 下一帧再试；白名单命中 ⇒ 关 ──
            try
            {
                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                GameState active = (gsm != null) ? gsm.ActiveState : null;
                string activeName = (active != null) ? active.GetType().Name : "null";

                if (firstAttempt)
                    MeritModSubModule.LogInfo(string.Format("[界面] 收尾检查：当前 GameState = {0}", activeName));

                // ⚠️ 场景（对话 / 战斗）还在 ⇒ **绝不碰**（碰了就崩），排下一帧再试（有上限、有放弃终态）
                // ⚠️ 判据走 `IsSceneBusy()`（**唯一出口**），别在这里重写一遍类型名匹配
                bool missionBusy = IsSceneBusy();
                if (missionBusy)
                {
                    // ⚠️ 上限是**真实时间**（15 秒）不是帧数：补了 `OnMissionTick` 驱动之后队列在场景里
                    //    跑得飞快，帧数上限会在场景结束前就烧完 ⇒ 永远重试不到点。
                    if (DateTime.UtcNow < _retryDeadlineUtc)
                    {
                        MeritDeferredAction.Enqueue(() => Run(false, attempt + 1));
                    }
                    else
                    {
                        MeritModSubModule.LogInfo(string.Format(
                            "[界面] 收尾放弃：等了 {0} 秒场景仍未退出（当前 {1}）—— 本次不再管，交给原生",
                            RetryDeadlineSeconds, activeName));
                    }
                    return;
                }

                if (active == null || !_closingOverlays.Remove(active)) return;
                if (active is TaleWorlds.CampaignSystem.GameState.PartyState)
                {
                    PartyScreenClosePatch.ForceClosePartyPresentation(true, false);
                    MeritModSubModule.LogInfo("[界面] 已请求关闭收尾开始时存在的部队界面");
                    return;
                }

                // Only close the captured old clan state after the scene is clear.
                if (active != null && IsClanState(active))
                {
                    gsm.PopState();
                    MeritModSubModule.LogInfo(string.Format(
                        "[界面] 已请求关闭家族界面（{0}）⇒ 回到大地图", activeName));
                }
                else if (!firstAttempt)
                {
                    // ⭐ 量具：重试等到了场景退出，但当前不是家族界面 ⇒ 说明原生自己收拾干净了
                    MeritModSubModule.LogInfo(string.Format(
                        "[界面] 收尾重试生效（第 {0} 帧）：GameState = {1}（无需再动）", attempt, activeName));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面收尾：关闭叠加界面失败（可能仍停留在家族/其它界面）", ex);
            }
        }

        // ══════════════════════ 「拦界面激活」= 封锁"界面被自动恢复"这个渠道 ══════════════════════

        /// <summary>
        /// 待拦标志：**我方对话结束后，下一次被激活的家族 / 部队界面要拦掉**（拦一次即清）。
        /// ⭐⭐  深夜第二版（维护者实测"窗太短"）：
        ///   第一版是"对话结束后 1.5 秒的窗"，**不成立** —— 实测日志（`rgl_log_25668.txt`）里
        ///   `已标记/打封锁窗`（`18:35:42.327`）与界面被激活（`18:36:31.491`）**隔了 48 秒**
        ///   （对话结束后玩家还会停留 / 过场 / 连续对话）⇒ 窗早就过期 ⇒ **一次都没拦住**。
        ///   ⇒ 改成**标志式**：**只认"下一次"激活**，与时间无关。
        /// ⚠️ 只拦**一次**（拦住后立刻清标志）⇒ 玩家之后自己开界面**不受影响**。
        /// </summary>
        private static bool _suppressNextOverlay = false;

        /// <summary>
        /// 兜底时限（秒）：标志最多存活这么久，防止"很久之后的那次激活"被误拦。
        ///
        /// ⚠️⚠️ ** 晚·十五 从 60 秒缩到 3 秒**（维护者：「我刚刚遇到了不该关闭部队界面却关闭的问题」）。
        ///   实测日志（pid=30664）：
        ///   ```
        ///   23:35:54.079 [界面] 已标记：我方对话结束 ⇒ 下一次「家族/部队界面」被激活时当场拦掉（兜底 60 秒）
        ///   23:36:27.465 [调试][部队界面] 打开: 模式=Normal …        ← 33 秒后，玩家自己按开部队界面
        ///   23:36:27.751 [界面] ⭐ 拦下界面恢复：PartyState …        ← 被我们的标记弹掉
        ///   ```
        ///   根因：这个标记**分不清「引擎把界面恢复出来」和「玩家自己打开」** ——
        ///   两种情形下 `PartyState` 都成为栈顶（`GameStateManager.ActiveState => _gameStates[^1]`），
        ///   所以"看栈位置"这条路走不通。而真正的自动恢复紧跟对话结束（10-05 实测链：
        ///   `12.966 标记 → 12.970 界面打开 → 13.065 被拦`，**毫秒级**）⇒ 3 秒足够覆盖它。
        ///   ⚠️ 当年记的"实测隔 48 秒"那次，现在无法判断是"自动恢复"还是"玩家自己开的"——
        ///   而 33 秒这次是**确定误伤**（玩家主动），所以按"宁可少拦"收窄。
        /// ⚠️ 过期后的激活会打一条调试日志（`标记已过期 ⇒ 放行`），不再静默。
        /// </summary>
        private const double SuppressDeadlineSeconds = 3;

        /// <summary>兜底时限的截止时刻（⚠️ **真实时间** —— 游戏时间在场景里可能停）。</summary>
        private static DateTime _suppressDeadlineUtc = DateTime.MinValue;

        /// <summary>
        /// 我方对话结束时**标记"下一次家族 / 部队界面激活要拦掉"**（见 `OnGameStateActivated`）。
        ///
        /// ⚠️ 为什么必须这么干（时序实证：`rgl_log_4712` / `8156` / `25668.txt`）：
        ///   界面（`PartyState` / `ClanState`）**一直躺在 GameState 栈里**，对话只是盖在它上面的
        ///   `MissionState`；对话一结束，引擎 Pop 掉 `MissionState` ⇒ **栈顶自然又轮到那个界面** ⇒
        ///   它被重新激活（日志里 `PopScreen - MissionScreen` 与 `GauntletPartyScreen::HandleActivate`
        ///   是**同一毫秒**，如 `18:36:31.491`）。
        ///   ⇒ "事后关"永远慢一拍（玩家已经看到界面、只能自己关）；
        ///     而"在对话结束时 Pop"**又不能做** —— 那时栈顶是 `MissionState`，弹它 = **崩溃**（已实测）。
        ///   ⇒ 唯一来得及的时机 = **界面被激活的那一帧**，当场把它弹掉（玩家看不到）。
        /// </summary>
        public static void MarkOurConversationEnded()
        {
            try
            {
                ++_suppressGeneration;
                CaptureOverlays(_suppressedOverlays);
                _suppressNextOverlay = _suppressedOverlays.Count > 0;
                if (!_suppressNextOverlay)
                {
                    MeritDebug.Log("界面", "[界面] 对话结束时无旧家族/部队界面，本次不设置恢复拦截");
                    return;
                }
                _suppressDeadlineUtc = DateTime.UtcNow.AddSeconds(SuppressDeadlineSeconds);
                MeritModSubModule.LogInfo(string.Format(
                    "[界面] 已标记现有家族/部队界面对象：仅拦同一对象恢复（兜底 {0} 秒）",
                    SuppressDeadlineSeconds));
            }
            catch (Exception ex) { MeritModSubModule.LogError("界面：标记待拦异常", ex); }
        }

        /// <summary>
        /// ⭐ （维护者实测「战功够了也不能带队，点了直接关闭对话回大地图」）：
        ///   **在"接下来要主动打开界面"的路径上，必须把待拦标记撤掉。**
        ///
        /// 根因（原生日志三行铁证，实测 `rgl_log_23876`）：
        /// ```
        /// 10:41:12.966 [界面] 已标记：我方对话结束 ⇒ 下一次「家族/部队界面」被激活时当场拦掉
        /// 10:41:12.970 [调试][部队界面] 打开: 模式=Normal, 左=null(0种), 右=轩的部队(14种)   ← 建队界面开出来了
        /// 10:41:13.065 [界面] ⭐ 拦下界面恢复：PartyState 在我方对话结束后被激活 ⇒ 当场关闭     ← 95ms 后被我们弹掉
        /// ```
        ///   即：**界面确实打开了，是被我们自己的标记当场弹掉的**。
        ///   ⚠️ 因为"侍从对话里开界面"的几条路径（带队 / 管理部队 / 解散 / 换装备）都先调
        ///      `OnSquireConversationLeave()`（它内部会 `MarkOurConversationEnded()` 打标记），
        ///      而那个标记的本意是拦"**原生自动恢复出来**的界面"（婚配那种收尾回大地图的场景）
        ///      ⇒ **误伤了"本来就要主动开界面"的场景**。
        ///
        /// ⚠️ 纪律（本项目新坑）：**"要开界面"与"要拦界面"是互斥的两种意图** ——
        ///   凡是主动开界面的路径，都要在 `OpenScreenAs*` / `Begin()` **之前**显式撤掉标记。
        /// </summary>
        public static void CancelSuppressNextOverlay()
        {
            try
            {
                ++_suppressGeneration;
                _suppressedOverlays.Clear();
                _closingOverlays.Clear();
                _retryAborted = true;   // Cancel queued cleanup as well as the marker.
                if (!_suppressNextOverlay) return;   // 幂等：本来就没标记 ⇒ 静默（不刷屏）
                _suppressNextOverlay = false;
                MeritModSubModule.LogInfo(
                    "[界面] 已撤销「拦界面恢复」标记 + 中止界面收尾重试（本流程接下来要主动打开界面）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面：撤销待拦标记异常", ex);
            }
        }

        /// <summary>待拦标志是否有效（⚠️ 热路径第一道判据：先看 bool，再看一次时间比较）</summary>
        private static bool IsSuppressArmed()
        {
            return _suppressNextOverlay && _suppressDeadlineUtc > DateTime.UtcNow;
        }

        /// <summary>
        /// ⭐ 由 `MeritGameStateActivatePatch`（Postfix `GameState.OnActivate`）调用：
        /// **待拦标志有效** + 是**我们认识的那两个界面** ⇒ **当场 `PopState` 掉**（随后清标志 ⇒ **只拦一次**）。
        ///
        /// ⚠️ **判据必须严格**：这个 Postfix 会经过**每一个** GameState 的激活
        ///   （`ClanState` / `PartyState` 都没重写 `OnActivate` ⇒ 只能挂基类）⇒
        ///   先看 bool 标志、再看一次时间比较、最后查类型名；任一不过就直接返回。
        /// ⚠️ **只认"家族界面 / 部队界面"两个名字**（白名单）—— 绝不要"不是地图就弹"
        ///   （那会把 `MissionState` 弹掉并**崩溃**，这是已经付过代价的教训）。
        /// ⚠️ `PopState()` 会引发新一轮激活 ⇒ 本方法被再调一次；那时**标志已清**、且被激活的是 `MapState`，
        ///   类型名也不匹配 ⇒ **自然终止**（不会递归）。
        /// </summary>
        public static void OnGameStateActivated(GameState activated)
        {
            try
            {
                if (activated == null) return;
                if (!IsSuppressArmed())
                {
                    // ⚠️ 纪律：静默让位也要留证据。标记还在但已过期 ⇒ 这条激活是"很久之后"的
                    //   （多半是玩家自己打开的）⇒ 放行，并且把标志清掉，别留着误伤下一次。
                    if (_suppressNextOverlay)
                    {
                        _suppressNextOverlay = false;
                        MeritDebug.Log("界面", string.Format(
                            "[界面] 「拦界面恢复」标记已过期（>{0} 秒）⇒ 放行 {1}（多半是玩家自己打开的）",
                            SuppressDeadlineSeconds, activated.GetType().Name));
                    }
                    return;
                }

                string n = activated.GetType().Name;
                bool isClan = n.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isParty = n.IndexOf("PartyState", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isClan && !isParty) return;
                if (!_suppressedOverlays.Contains(activated))
                {
                    MeritDebug.Log("界面", "[界面] 放行新建界面：与对话结束时的旧对象不同");
                    return;
                }

                GameStateManager gsm = (Game.Current != null) ? Game.Current.GameStateManager : null;
                if (gsm == null || gsm.ActiveState != activated) return;

                // ⚠️ **只拦一次**：拦住就清标志 ⇒ 玩家之后自己开界面完全不受影响
                _suppressNextOverlay = false;

                // ⚠️⚠️  加固（维护者实测崩溃：CrashDoctor 报
                //   `GauntletClanScreen.OnDeactivate → ScreenBase.RemoveLayer(null)` NRE）：
                //   根因 = 在 **`OnActivate` 同一帧**就 `PopState` —— 此时界面层还没装配完，
                //   原生 `OnDeactivate` 去 `RemoveLayer` 会拿到 null。异常虽被本方法 catch，
                //   但界面状态已经不干净（CrashDoctor 会弹报告）。
                //   ⇒ 改成**延后一帧**再弹：`MeritDeferredAction` 每帧驱动（Campaign.Tick / Mission tick 两条），
                //     等 `OnActivate` 跑完再关，避开"层未装配"的窗口。
                string target = n;
                int generation = _suppressGeneration;
                MeritDeferredAction.Enqueue(() =>
                {
                    try
                    {
                        GameStateManager g2 = (Game.Current != null) ? Game.Current.GameStateManager : null;
                        if (g2 == null || generation != _suppressGeneration) return;
                        GameState cur = g2.ActiveState;
                        if (!ReferenceEquals(cur, activated)) return;
                        string cn = cur.GetType().Name;
                        bool stillClan = cn.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool stillParty = cn.IndexOf("PartyState", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!stillClan && !stillParty) return;   // 已经自己关了 / 换成别的界面 ⇒ 不动
                        g2.PopState();
                        MeritModSubModule.LogInfo(string.Format(
                            "[界面] ⭐ 拦下界面恢复（延后一帧）：{0} 在我方对话结束后被激活 ⇒ 已关闭（回到大地图）", cn));
                    }
                    catch (Exception ex2)
                    {
                        MeritModSubModule.LogError("界面：延后关闭叠加界面失败（可能仍停留在家族/其它界面）", ex2);
                    }
                });
                MeritModSubModule.LogInfo(string.Format(
                    "[界面] 已排入「拦界面恢复」：{0}（下一帧关，避开界面层未装配的窗口）", target));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("界面：拦界面激活异常（已放行，界面可能仍会显示）", ex);
            }
        }

        /// <summary>
        /// 这个 GameState 是不是"**家族界面**"（`ClanState`）—— ⚠️ **白名单：只认它**。
        /// ⚠️ 按**类型名**匹配而不是直接引类型：家族界面在 NavalDLC 下有派生类（`NavalClanState`），
        ///   直接引类型会把某个 DLC 变成编译期依赖。
        /// ⚠️⚠️ **绝不要再改回"不是地图就弹"** —— 那会把 `MissionState`（对话 / 场景）一起弹掉，
        ///   实测直接**游戏崩溃**（：日志 `已请求关闭叠加界面（MissionState）` 之后紧跟
        ///   `Voice object for text id is not found:` 然后崩）。
        /// </summary>
        private static bool IsClanState(GameState state)
        {
            try
            {
                if (state == null) return false;
                string n = state.GetType().Name;
                return n.IndexOf("ClanState", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 【补丁】`GameState.OnActivate`（`protected virtual`，反编译 `GameState.cs:127`）——
    /// 拦"**家族 / 部队界面被我方对话的收尾重新激活**"。
    ///
    /// ⚠️ 为什么挂**基类**：`ClanState` / `PartyState` **都没有重写 `OnActivate`**
    ///   （反编译核实：它们只 override 了 `IsMenuState`）⇒ 只能挂基类这一个。
    ///   代价 = **每个** GameState 的激活都会经过本 Postfix ⇒ 判据必须**极便宜且严格**
    ///   （先是时间窗的一个时间比较、再是类型名白名单；都不过就直接返回）。
    /// ⚠️ 本补丁走 `PatchAll`（模块启动时统一挂）—— 挂没挂上可在启动日志的
    ///   `补丁调试：共补丁N个方法`（`GetPatchedMethods()`）里核对。
    /// </summary>
    [HarmonyPatch(typeof(GameState), "OnActivate")]
    internal static class MeritGameStateActivatePatch
    {
        static void Postfix(GameState __instance)
        {
            MeritScreenHelper.OnGameStateActivated(__instance);
        }
    }
}
