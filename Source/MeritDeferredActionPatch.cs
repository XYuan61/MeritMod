using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 「下一帧待办」的**每帧驱动**。
    ///
    /// ⚠️ 挂 `Campaign.Tick()`（`internal void Tick()`）而不是 `CampaignEvents.TickEvent`：
    ///   后者在 v1.4.8 上**实测从不派发**（`SquireFollowTickPatch` 的血泪史），
    ///   而 `Campaign.Tick()` 是**每帧无条件**被调用的（暂停也驱动）。
    ///
    /// ⚠️⚠️ **但它只在"场景之外"**（ 深夜实证）：`Campaign.Tick` 在 Mission
    ///   （对话 tableau / 战斗场景）期间**根本不跑** ⇒ 只靠本补丁时，队列会整段冻结
    ///   （日志：入队到执行差 **8 秒 / 52 秒**）。
    ///   ⇒ **第二条驱动** = `MeritMissionBehavior.OnMissionTick()`（管场景内）。两条互补，缺一不可。
    ///   细节 → `MeritDeferredAction` 的类注释。
    ///
    /// ⚠️ 本补丁**不带任何开关门控** —— 它只负责"把排队的重活挪出 UI 回调栈"，
    ///   与侍从 / 附庸 / 荣军院各系统的总开关无关（那些开关只管各自的业务）。
    /// ⚠️ 这是**每帧**方法：Postfix 只做一次"队列空否"判断 ⇒ 热路径零成本；
    ///   异常**只报一次后自停**，绝不每帧刷屏。
    /// ⚠️ 挂载方式：主入口是 `HarmonyInstance.PatchAll(Assembly.GetExecutingAssembly())`
    ///   ⇒ 带 `[HarmonyPatch]` 的类**自动挂载**，不需要在主入口里额外登记。
    /// </summary>
    [HarmonyPatch(typeof(Campaign), "Tick")]
    internal static class MeritDeferredActionPatch
    {
        private static bool _disabled;

        private static void Postfix()
        {
            if (_disabled) return;
            try
            {
                MeritDeferredAction.RunPending();
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("下一帧待办 Patch 异常（为防每帧刷屏，已停用后续尝试）", ex);
            }
        }
    }

    /// <summary>
    /// 【第三条驱动】Postfix `TaleWorlds.Core.GameStateManager.OnTick(float dt)` ——  深夜补。
    ///
    /// ⚠️⚠️ **为什么非要有第三条：前两条在「大地图对话」里会同时哑火。**
    ///   · 第①条 `Campaign.Tick` 的调用点在 `MapState.OnMapModeTick()` 里（`MapState.cs:189`），
    ///     而大地图对话期间 `GauntletMapConversationView.cs:214` 调了
    ///     `RegisterActiveStateDisableRequest(this)` ⇒ `GameStateManager.OnTick` 改走
    ///     `ActiveState.OnIdleTick(dt)`（`GameStateManager.cs:196-205`）⇒ `MapState.OnIdleTick`
    ///     （`MapState.cs:80-84`）**只转发给 handler、根本不调 `Campaign.Current.Tick()`** ⇒ 哑火；
    ///   · 第②条 `Mission.OnMissionTick` 也哑火：**大地图对话不是 Mission** —— 它是挂在 `MapState`
    ///     上的 `MapConversationTableau`（`SandBox.View.Map`），`ActiveState` 全程仍是 `MapState`。
    ///   ⇒ 实测后果：队列整段冻结（入队 `23:04:40.224` → 首次执行 `23:04:41.899` = **1.67 秒**），
    ///     于是「主动关对话」那一步永远晚到（三次日志都是 `结束对话：当前没有进行中的对话，跳过`
    ///     = **我们一次都没关成过对话**）；骑士（附庸领袖）**只在带队、只在大地图遭遇对话** ⇒
    ///     必然踩这条路，而跟随在队伍里的侍从多在**定居点内**对话（真 Mission，第②条有效）⇒ 正常
    ///     ⇒ 这就是维护者看到的「队内侍从结婚一切正常 / 队外骑士结婚对话关不掉」的真正分界。
    ///
    /// ⭐ 而 `GameStateManager.OnTick` 本身是 **`Game.cs:336` 每帧无条件调用**的
    ///   （挂起与否都调 —— 挂起只改它内部转发给谁）⇒ 挂它的 Postfix，这一类情况就全覆盖了。
    ///   ⚠️ 三条驱动**重叠调用无害**：`RunPending()` 先整批取走再执行（重入只会拿到空队列）。
    /// ⚠️ 主菜单 / 读档阶段这个 Tick 同样会跑 —— 那时队列是空的，`RunPending()` 首行即返回。
    /// ⚠️ 挂载走 `[HarmonyPatch]` 特性，由主入口的 `PatchAll` 统一扫描（与 `Campaign.Tick` 同款）。
    /// </summary>
    [HarmonyPatch(typeof(GameStateManager), "OnTick")]
    internal static class MeritDeferredActionGlobalTickPatch
    {
        private static bool _disabled;

        private static void Postfix()
        {
            if (_disabled) return;
            try
            {
                MeritDeferredAction.RunPending();
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("下一帧待办全局 Tick Patch 异常（为防每帧刷屏，已停用后续尝试）", ex);
            }
        }
    }
}
