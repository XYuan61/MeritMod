using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>
    /// 【下一帧待办】—— 把"不能在 UI 回调栈里做"的事推迟到下一帧执行。
    ///
    /// ⚠️⚠️ **为什么必须有这个**（ 维护者实测卡死换来的）：
    ///   婚配面板点「完成」后**游戏卡死**，日志停在
    ///   `[婚配] 已结束对话（婚礼过场改在对话之外播放）` 与 `[婚配] 面板完成：成功` 之间，
    ///   **之后 1 分 45 秒零日志**（主线程卡住，不是崩溃）⇒ 随后才是引擎的卸载流程。
    ///
    ///   那两条日志都发生在 **Gauntlet 的 `Command.Click` 回调栈**里 —— 而我在那个栈里干了三件重活：
    ///     ① `ScreenManager.RemoveGlobalLayer`（拆自己的层）
    ///     ② `ConversationManager.EndConversation()`（拆对话 UI）
    ///     ③ `MarriageAction.Apply` + `ShowSceneNotification`（改英雄归属 + 切场景通知）
    ///   ⇒ **在 UI 事件回调里拆 UI / 播过场**，原生从来没有这条路
    ///     （原生结束对话只有两条：走 `close_window` 行、或按 ESC，都由引擎自己收尾）⇒ 卡死。
    ///
    ///   **先例**：`MeritHideoutHotkeyBehavior._pendingOpen`（同样是"等下一帧界面真关了再开"）。
    ///
    ///   ⭐⭐ **驱动有两条，互补**（ 深夜补第二条）：
    ///     ① `MeritDeferredActionPatch`（Postfix **`Campaign.Tick()`**）—— 管**场景之外**（大地图，含暂停）；
    ///     ② `MeritMissionBehavior.OnMissionTick()` —— 管**场景之内**（对话 / 战斗）。
    ///   ⚠️⚠️ **只有 ① 时是整个坏掉的**：`Campaign.Tick` 在 Mission（对话 tableau）期间**根本不跑**
    ///     ⇒ 队列冻结，而婚配里「关对话」恰恰**只有在对话场景里做才有意义**
    ///     ⇒ 每次跑到时对话早已结束（日志实证：入队到执行差 **8 秒 / 52 秒**；三次
    ///     `[婚配] 结束对话：当前没有进行中的对话，跳过` = **我们一次都没关过对话**）。
    ///     补 ② 之后，"下一帧"才真的是一帧（原生 `ConversationMissionLogic.OnMissionTick` 里
    ///     就是直接调 `EndConversation()` 的 ⇒ 这条驱动方式是**照抄原生**）。
    ///   ⚠️ 代价：原本靠"队列冻结"意外躲开的重活（婚礼过场 / 改归属）现在**会**在对话还开着时被跑到
    ///     ⇒ 那类重活必须走 `MeritScreenHelper.RunWhenSceneClear(...)` 显式等场景退出。
    ///
    /// ⚠️ 本类**不做任何业务判断**，只负责"排队 + 下一帧执行 + 异常不扩散"。
    /// ⚠️ 执行异常**绝不静默**（`LogError`），但也不会让整个队列停摆（逐条 try）。
    /// ⚠️ 可重入安全：`RunPending()` 先把整批取走再执行 ⇒ 重入只会拿到空队列。
    /// </summary>
    public static class MeritDeferredAction
    {
        private static readonly List<Action> _pending = new List<Action>();

        /// <summary>排队一个"下一帧做"的动作。⚠️ 绝不在 UI 回调里直接执行重活。</summary>
        public static void Enqueue(Action action)
        {
            try
            {
                if (action == null) return;
                _pending.Add(action);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritDeferredAction.Enqueue异常", ex); }
        }

        /// <summary>
        /// 每帧由**两条驱动**调用：`MeritDeferredActionPatch`（`Campaign.Tick` Postfix，场景外）
        /// 与 `MeritMissionBehavior.OnMissionTick`（场景内）。
        /// ⚠️ 可重入安全：先把整批取走再执行 ⇒ 重入只会拿到空队列，不会重复执行。
        /// </summary>
        public static void RunPending()
        {
            if (_pending.Count == 0) return;   // ⚠️ 热路径：先判空再 try（每帧都会走到这里）
            try
            {
                // ⚠️ **先整批取出再执行**：执行过程中若又入队，留给**下一帧**，
                //    否则"入队 + 本帧又执行"可能在本帧形成长链（极端情况下等价于死循环）。
                Action[] batch = _pending.ToArray();
                _pending.Clear();
                for (int i = 0; i < batch.Length; i++)
                {
                    try { batch[i](); }
                    catch (Exception ex) { MeritModSubModule.LogError("下一帧待办执行异常（该条已丢弃）", ex); }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritDeferredAction.RunPending异常", ex); }
        }
    }
}
