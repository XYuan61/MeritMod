using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞热键逻辑。
    ///
    /// ⚠️ 每帧驱动来自 `MeritHideoutHotkeyPatch`（挂在**无条件每帧**的 `Campaign.Tick` 上），
    ///   它每帧调用下面的 `HotkeyTick()`。不能用 `CampaignEvents.TickEvent`（死事件），
    ///   也不能挂 `CampaignEventDispatcher.Tick`（游戏暂停时不派发）—— 两次踩坑记录见补丁类注释。
    ///
    /// 键位：**Alt+P**（ 维护者确认此组合工作正常，临时的 Alt+H 已按要求去掉）。
    ///   ⚠️ P 是原生「打开部队」键，且原生检测时**不看修饰键** ⇒ 按 Alt+P 时原生会**先**把部队界面打开；
    ///   本类检测到后请求关掉它、置 `_pendingOpen`，等下一帧界面真关了再打开藏兵洞。
    ///
    /// 门控 `MeritModSettings.Instance.EnableHideout` **默认关闭**。
    /// </summary>
    internal sealed class MeritHideoutHotkeyBehavior : CampaignBehaviorBase
    {
        /// <summary>诊断心跳用真实毫秒（Environment.TickCount）。
        /// ⚠️ 不能用 tick 的 dt —— 那是**游戏时间增量**，累积到 15 遥遥无期（上一版就是这么白打的）。</summary>
        private static int _lastDiagTick;
        private static bool _pendingOpen;

        public override void RegisterEvents()
        {
            MeritModSubModule.LogInfo("[藏兵洞] 热键已就绪：每帧由 Campaign.Tick 补丁驱动（暂停时也有效），键位 Alt+P");
        }

        public override void SyncData(IDataStore dataStore)
        {
            MeritHideoutManager.SyncData(dataStore);
        }

        /// <summary>每帧调用（由 MeritHideoutHotkeyPatch 的 Postfix 驱动）</summary>
        public static void HotkeyTick()
        {
            try
            {
                // ── 诊断心跳（真实 15 秒一行，刻意放在门控**之前**）──
                int nowMs = Environment.TickCount;
                if (_lastDiagTick == 0 || (nowMs - _lastDiagTick) >= 15000)
                {
                    _lastDiagTick = nowMs == 0 ? 1 : nowMs;
                    bool sw = MeritModSettings.Instance != null && MeritModSettings.Instance.EnableHideout;
                    MeritModSubModule.LogInfo(string.Format(
                        "[藏兵洞] 心跳：每帧驱动运行中，MCM开关={0}，部队界面开着={1}",
                        sw ? "开" : "关", PartyScreenSession.IsOpen));
                }

                // ① 关界面落盘 / 清标志 —— 不受 MCM 开关影响，先做
                MeritHideoutManager.Tick();

                // ② MCM 门控（默认关闭）
                if (MeritModSettings.Instance == null || !MeritModSettings.Instance.EnableHideout)
                {
                    _pendingOpen = false;
                    return;
                }

                // ③ 藏兵洞自己开着 → 不做任何事
                if (MeritHideoutManager.IsOpening) return;

                bool altDown = Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt);
                // 键位：Alt+P（ 维护者确认此组合工作正常，临时的 Alt+H 已按维护者要求去掉）
                bool wantOpen = altDown && Input.IsKeyPressed(InputKey.P);

                if (wantOpen)
                {
                    if (PartyScreenSession.IsOpen)
                    {
                        // 原生界面正开着（Alt+P 的必然结果）→ 先请求关闭，下一帧再开藏兵洞
                        _pendingOpen = true;
                        try { PartyScreenHelper.CloseScreen(false); } catch { }
                        MeritDebug.Log("藏兵洞", "[藏兵洞] 检测到其它部队界面已打开（多半是 P 键触发了原生界面），已请求关闭，下一帧打开藏兵洞");
                    }
                    else
                    {
                        _pendingOpen = false;
                        MeritHideoutManager.OpenScreen();
                    }
                    return;
                }

                // ④ 上一帧请求的延迟打开
                if (_pendingOpen)
                {
                    if (PartyScreenSession.IsOpen) return;   // 还没关掉，继续等
                    _pendingOpen = false;
                    MeritHideoutManager.OpenScreen();
                }
            }
            catch (Exception ex)
            {
                _pendingOpen = false;
                MeritModSubModule.LogError("藏兵洞热键异常", ex);
            }
        }
    }
}
