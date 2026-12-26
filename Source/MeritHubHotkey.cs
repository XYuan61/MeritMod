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
    /// 大地图快捷键：Ctrl+Z 打开军务台。
    /// · 玩家正开着角色/部队/背包/任务/家族/王国界面时：先关掉这些界面，回到地图后下一帧再开军务台。
    /// · 其它界面（对话/战斗/弹窗）不抢键；有 Inquiry 时不触发。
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
                if (MeritHubPanelManager.IsOpen) return true;
                ScreenBase top = ScreenManager.TopScreen;
                if (top == null) return false;
                string tn = top.GetType().Name;
                if (IsMapScreenName(tn))
                {
                    if (!IsMapStateActive()) return false;
                    MeritHubPanelManager.Open();
                    return true;
                }
                if (!IsClosableScreenName(tn)) return false;
                MeritModSubModule.LogInfo("[军务台] 快捷键：先关闭界面 " + tn);
                if (tn.Contains("Party"))
                {
                    try { PartyScreenHelper.CloseScreen(false); } catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭部队界面异常", ex); }
                }
                else
                {
                    try { ScreenManager.PopScreen(); } catch (Exception ex) { MeritModSubModule.LogError("[军务台] PopScreen异常", ex); }
                }
                _pendingOpen = true;
                return true;
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] TryOpen异常", ex); return false; }
        }

        /// <summary>每帧（MeritModSubModule.OnApplicationTick 调用）：Ctrl+Z 检测 + 等界面关闭后补开军务台。</summary>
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
                        if (!MeritHubPanelManager.IsOpen) MeritHubPanelManager.Open();
                    }
                    else if (top == null) _pendingOpen = false;
                    return;
                }
                if (Campaign.Current == null) return;
                bool ctrl = Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl);
                if (!ctrl || !Input.IsKeyPressed(InputKey.Z)) return;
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
                if (MeritHubPanelManager.IsOpen) return;
                bool opened = TryOpen();
                MeritModSubModule.LogInfo("[军务台] 热键 TryOpen=" + opened);
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] Ctrl+Z 热键异常", ex); }
        }
    }
}
