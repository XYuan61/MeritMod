using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 大地图快捷键：Ctrl+Z 打开军务台（全屏 MeritPanelScreen，见 MeritPanelScreenHost）。
    /// · 纯大地图（MapState + 地图屏顶层）：压入全屏 Screen 并显式置大地图时间 Stop（ActiveState 仍是 MapState）。
    /// · 玩家正开着角色/部队/背包/任务/家族/王国等原生界面：先用各自的关闭路径回到地图，下一帧再进全屏面板
    ///   （与原生 MapNavigationHelper.SwitchToANewScreen 的「先弹状态再开新界面」同思路；不再只 PopScreen 留下孤立状态）。
    /// · 其它界面（对话/战斗/弹窗）不抢键；有 Inquiry 时不触发；我们自己的全屏面板开着时 Ctrl+Z 不重复开。
    /// </summary>
    public static class MeritHubHotkey
    {
        private static bool _pendingOpen;

        /// <summary>地图屏：原版 MapScreen 或 NavalDLC 的 NavalMapScreen。</summary>
        private static bool IsMapScreenName(string tn) { return tn == "MapScreen" || tn == "NavalMapScreen" || (tn != null && tn.EndsWith("MapScreen")); }

        /// <summary>玩家打开的角色/部队/背包/任务/家族/王国界面（实际 Screen 类名带 Gauntlet 前缀）。</summary>
        private static bool IsClosableScreenName(string tn)
        {
            if (string.IsNullOrEmpty(tn) || !tn.EndsWith("Screen")) return false;
            return tn.Contains("Party") || tn.Contains("Character") || tn.Contains("Inventory") || tn.Contains("Quest") || tn.Contains("Clan") || tn.Contains("Kingdom");
        }

        private static bool IsMapStateActive() { return GameStateManager.Current != null && GameStateManager.Current.ActiveState is MapState; }

        /// <summary>无输入门控的打开逻辑（Tick 与测试探针共用）。返回是否已处理。</summary>
        public static bool TryOpen()
        {
            try
            {
                if (Campaign.Current == null) return false;
                if (MeritPanelScreenHost.IsHostActive)
                {
                    // 宿主已在：确保 Hub 收焦点（不重复压状态）
                    if (!MeritHubPanelManager.IsOpen) MeritPanelScreenHost.OpenHub();
                    return true;
                }
                ScreenBase top = ScreenManager.TopScreen;
                if (top == null) return false;
                string tn = top.GetType().Name;
                if (IsMapScreenName(tn))
                {
                    if (!IsMapStateActive()) return false;
                    return MeritPanelScreenHost.OpenHub();
                }
                if (!IsClosableScreenName(tn)) return false;
                MeritModSubModule.LogInfo("[军务台] 快捷键：先关闭原生界面 " + tn);
                CloseNativeScreen(tn);
                _pendingOpen = true;
                return true;
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] TryOpen异常", ex); return false; }
        }

        /// <summary>关闭原生面板：部队/背包走各自的正规收尾；其余原生菜单状态按原生切屏做法弹状态（其 Screen 由 GameStateScreenManager 一并弹出）。</summary>
        private static void CloseNativeScreen(string tn)
        {
            try
            {
                GameStateManager gsm = GameStateManager.Current;
                GameState active = gsm != null ? gsm.ActiveState : null;
                if (tn.Contains("Party"))
                {
                    PartyScreenHelper.CloseScreen(false);
                    return;
                }
                if (active is InventoryState)
                {
                    InventoryScreenHelper.CloseScreen(false);
                    return;
                }
                if (active != null && !(active is MapState))
                {
                    gsm.PopState();
                    return;
                }
                // 兜底：只有 Screen 没有对应状态时，按老办法弹屏（正常不应走到）
                ScreenManager.PopScreen();
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭原生界面异常 " + tn, ex); }
        }

        /// <summary>每帧（MeritModSubModule.OnApplicationTick 调用）：Ctrl+Z 检测 + 等原生界面关回地图后补开全屏面板。</summary>
        public static void Tick()
        {
            try
            {
                if (_pendingOpen)
                {
                    ScreenBase top = ScreenManager.TopScreen;
                    if (top != null && IsMapScreenName(top.GetType().Name) && IsMapStateActive())
                    {
                        _pendingOpen = false;
                        if (!MeritPanelScreenHost.OpenHub())
                            MeritModSubModule.LogError("[军务台] 原生界面已关回地图，但全屏军务台打开失败（看紧邻的 [全屏面板] 日志）", null);
                    }
                    else if (top == null) _pendingOpen = false;
                    return;
                }
                if (Campaign.Current == null) return;
                bool ctrl = Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl);
                if (!ctrl || !Input.IsKeyPressed(InputKey.Z)) return;
                // 已经开着（我方全屏面板或旧宿主）：不重复开、不抢键
                if (MeritPanelScreenHost.IsHostActive || MeritHubPanelManager.IsOpen) return;
                // 诊断（仅按键命中时记一行）：说明此刻 top/state/inquiry 是什么，便于定位热键为何不生效
                string dtop = "null";
                try { if (ScreenManager.TopScreen != null) dtop = ScreenManager.TopScreen.GetType().Name; } catch { }
                MeritModSubModule.LogInfo(string.Format("[军务台] 热键命中：top={0} mapState={1} inquiry={2} isOpen={3} pending={4}", dtop, IsMapStateActive(), InformationManager.IsAnyInquiryActive(), MeritHubPanelManager.IsOpen, _pendingOpen));
                if (InformationManager.IsAnyInquiryActive()) return;
                ScreenBase topNow = ScreenManager.TopScreen;
                if (topNow == null) { MeritModSubModule.LogInfo("[军务台] 热键未触发：TopScreen=null"); return; }
                string tnNow = topNow.GetType().Name;
                if (!IsMapScreenName(tnNow) && !IsClosableScreenName(tnNow)) { MeritModSubModule.LogInfo("[军务台] 热键未触发：当前界面不在白名单 " + tnNow); return; }
                if (IsMapScreenName(tnNow) && !IsMapStateActive()) { MeritModSubModule.LogInfo("[军务台] 热键未触发：地图屏但 ActiveState 非 MapState"); return; }
                bool opened = TryOpen();
                MeritModSubModule.LogInfo("[军务台] 热键 TryOpen=" + opened);
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] Ctrl+Z 热键异常", ex); }
        }
    }
}
