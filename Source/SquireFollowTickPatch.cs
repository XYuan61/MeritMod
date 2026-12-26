using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// `SquireFollowBehavior` 的**每帧驱动**。
    ///
    /// 【为什么必须有这个补丁 —— 一次功能集体失效换来的】
    ///   `SquireFollowBehavior.OnTick` 原本只挂在 `CampaignEvents.TickEvent` 上，
    ///   而**实测该事件在 v1.4.8 上从不派发**：全项目所有历史 `rgl_log` 里，
    ///   `OnTick` 独有的日志标记（`下一帧重试` / `已开启…的感谢对话` / `返航到位：进入…格参战半径`）
    ///   **0 命中**，而这一整批功能**只有它一个驱动源** ⇒ 全部静默失效：
    ///     · 晋升后的自动感谢对话（维护者  报「最近几次晋升侍从没有对话」）
    ///     · 击溃后重建 `CheckRebuilds`
    ///     · 烧村 / 战损 / 斩首押解 / 返航到位 四类主动汇报
    ///     · 战损整方撤退 `ForceSideRetreatIfMauled`
    ///     · 募兵队返航交付汇报（周期性那路）
    ///   ⚠️ 这些汇报的**标志位**（`NeedRaidReport` 等）在**手动对话**时照样会播，
    ///     所以"手动点对话看得到汇报"骗了我们很久 —— **别再用它当"功能正常"的证据**。
    ///
    /// 【为什么挂 `Campaign.Tick()` 而不是别的】
    ///   ① `CampaignEvents.TickEvent`：实测不派发（见上）；
    ///   ② `CampaignEventDispatcher.Tick`：能跑，但被 `Campaign.Tick()` 包在
    ///      `if (_dt > 0f || CurrentTickCount < 3)` 里 ⇒ **暂停时不派发**；
    ///   ③ `Campaign.Tick()`（`internal void Tick()`）**每帧无条件**被调用 ⇒ 暂停也驱动。
    ///      —— 晋升恰恰发生在**面板打开（游戏暂停）**的时候，所以只有③能救它。
    ///   同一套范式在本项目已用于藏兵洞热键（`MeritHideoutHotkeyPatch`），是**验证过**的。
    ///
    /// ⚠️ 这是**每帧**方法：Postfix 只做轻量转发，异常**只报一次后自停**，绝不让它刷日志。
    /// ⚠️ 真正的重活都在 `SquireFollowBehavior.OnTick` 内部按 `CampaignTime` 节流，重复驱动不会重复干活。
    /// </summary>
    [HarmonyPatch(typeof(Campaign), "Tick")]
    internal static class SquireFollowTickPatch
    {
        private static bool _disabled;
        /// <summary>上一次看到的「侍从带队功能总开关」状态（只用于"状态变了才留一行日志"，热路径零成本）</summary>
        private static bool _lastSquireOn = true;

        private static void Postfix()
        {
            if (_disabled) return;
            try
            {
                // ⭐【侍从带队功能总开关】关闭时不驱动（侍从不再跟随/巡逻/募兵/触发对话，保持原状）
                // ⚠️ 每帧只判一个 bool；只有**开关状态变化**那一次才拼字符串打日志（可检索证据，不刷屏）
                bool squireOn = MeritModSettings.SquireSystemOn;
                if (squireOn != _lastSquireOn)
                {
                    _lastSquireOn = squireOn;
                    MeritDebug.Log("侍从", squireOn
                        ? "[侍从] 带队功能总开关已开启：恢复每帧驱动"
                        : "[侍从] 带队功能总开关已关闭：停止每帧驱动（侍从保持原状、不发军饷）");
                }
                if (!squireOn) return;
                SquireFollowBehavior.DrivePerFrame();
            }
            catch (Exception ex)
            {
                _disabled = true;
                MeritModSubModule.LogError("侍从每帧驱动Patch异常（为防每帧刷屏，已停用后续尝试）", ex);
            }
        }
    }
}
