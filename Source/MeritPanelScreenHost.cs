using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 亲兵全屏面板的 Screen（和角色/背包面板一样由 ScreenManager 屏栈压在 MapScreen 之上、占满整屏）。
    /// 为什么不用自建 GameState：实测 NativePerformanceBoost 的 Ui.SkipStateGc 在 GameStateManager.OnPushState 的补丁
    /// 不认第三方 GameState（一压栈就在其前缀里 NRE，见 骑砍测试 记录 T-68 的 [全屏面板] 失败日志）；所以走纯 ScreenBase，
    /// 大地图时间改用 Campaign.TimeControlMode=Stop 显式冻结（关闭时恢复原档位）。
    /// 本类不自己加载层：Hub 与子面板 Manager 仍按原写法把 GauntletLayer 加到 ScreenManager.TopScreen（即本 Screen）上。
    /// </summary>
    public sealed class MeritPanelScreen : ScreenBase
    {
    }

    /// <summary>
    /// 全屏大地图面板的宿主协调器：唯一负责「压/弹 MeritPanelScreen」与军务台的开关配对，
    /// 并负责大地图时间的冻结/恢复。
    /// </summary>
    public static class MeritPanelScreenHost
    {
        private static bool _timeFrozen = false;
        private static CampaignTimeControlMode _savedTimeControlMode = CampaignTimeControlMode.Stop;

        /// <summary>当前顶层 Screen 是否就是我方全屏面板。</summary>
        public static bool IsHostActive
        {
            get { try { return ScreenManager.TopScreen is MeritPanelScreen; } catch { return false; } }
        }

        private static bool IsMapTopScreen()
        {
            ScreenBase top = ScreenManager.TopScreen;
            if (top == null) return false;
            string tn = top.GetType().Name;
            return tn == "MapScreen" || tn == "NavalMapScreen" || tn.EndsWith("MapScreen");
        }

        /// <summary>
        /// 在纯大地图（ActiveState=MapState、顶层=地图屏）打开全屏军务台：压入 MeritPanelScreen + 冻结时间 + 建 Hub 层。
        /// 任一步失败都留 ★ 日志并把屏/时间恢复，绝不留半截状态。
        /// </summary>
        public static bool OpenHub()
        {
            try
            {
                if (Campaign.Current == null || GameStateManager.Current == null) return false;
                if (IsHostActive)
                {
                    MeritHubPanelManager.Open();
                    return MeritHubPanelManager.IsOpen;
                }
                if (!(GameStateManager.Current.ActiveState is MapState)) return false;
                if (!IsMapTopScreen()) return false;

                // 先记住原时间档位再压屏：ScreenManager 压屏会停用 MapScreen，有些路径会在停用瞬间把 TimeControlMode 归 Stop，
                // 若等压完屏再记就记成 Stop，关面板时恢复不回玩家原来的播放/快进档。
                if (!_timeFrozen && Campaign.Current != null)
                {
                    _savedTimeControlMode = Campaign.Current.TimeControlMode;
                    _timeFrozen = true;
                }
                ScreenManager.PushScreen(new MeritPanelScreen());
                ScreenBase top = ScreenManager.TopScreen;
                if (!(top is MeritPanelScreen))
                {
                    MeritModSubModule.LogError("★全屏面板失败★ ScreenManager.PushScreen 后 TopScreen 不是 MeritPanelScreen（实际="
                        + (top == null ? "null" : top.GetType().FullName) + "）", null);
                    return false;
                }
                FreezeTime();
                MeritHubPanelManager.Open();
                if (!MeritHubPanelManager.IsOpen)
                {
                    MeritModSubModule.LogError("★全屏面板失败★ MeritPanelScreen 已就位但军务台层没装上 ⇒ 弹回地图", null);
                    ScreenManager.PopScreen();
                    RestoreTime();
                    return false;
                }
                MeritModSubModule.LogInfo("[全屏面板] 已打开 MeritPanelScreen（ScreenManager 顶层=" + top.GetType().Name
                    + "；大地图时间已冻结 Stop，原档位=" + _savedTimeControlMode + "）");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritPanelScreenHost.OpenHub异常", ex);
                return false;
            }
        }

        private static void FreezeTime()
        {
            try
            {
                if (Campaign.Current == null) return;
                if (!_timeFrozen)
                {
                    _savedTimeControlMode = Campaign.Current.TimeControlMode;
                    _timeFrozen = true;
                }
                Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
                // 只记不猜：被原生 TimeControlModeLock 锁住时 Stop 可能没设进去（正常大地图不会锁）
                if (Campaign.Current.TimeControlMode != CampaignTimeControlMode.Stop)
                    MeritModSubModule.LogError("★全屏面板★ 时间档位没设进 Stop（实际=" + Campaign.Current.TimeControlMode + "，可能被 TimeControlModeLock 锁住）", null);
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPanelScreenHost.FreezeTime异常", ex); }
        }

        private static void RestoreTime()
        {
            try
            {
                if (!_timeFrozen) return;
                _timeFrozen = false;
                if (Campaign.Current != null)
                {
                    Campaign.Current.TimeControlMode = _savedTimeControlMode;
                    MeritModSubModule.LogInfo("[全屏面板] 已恢复大地图时间档位=" + _savedTimeControlMode);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPanelScreenHost.RestoreTime异常", ex); }
        }

        /// <summary>军务台收层完成后调用：若顶层是我们的屏则弹掉并恢复时间档位。</summary>
        public static void NotifyHubClosed()
        {
            try
            {
                if (ScreenManager.TopScreen is MeritPanelScreen)
                {
                    MeritModSubModule.LogInfo("[全屏面板] 军务台已收层 ⇒ PopScreen 回大地图（恢复时间档位 " + _savedTimeControlMode + "）");
                    ScreenManager.PopScreen();
                    RestoreTime();
                }
                else if (_timeFrozen)
                {
                    // 顶层被别的屏压住（例如第三方推进原生界面）：先恢复时间，残留的我们的屏由 Tick 兜底弹掉
                    RestoreTime();
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPanelScreenHost.NotifyHubClosed异常", ex); }
        }

        /// <summary>
        /// 面板内动作要切到原生界面/对话（部队界面、酒馆、对话等）之前用：关掉军务台与全部子面板并回地图。
        /// 与「只关当前子面板回 Hub」区分开。
        /// </summary>
        public static void CloseAllToMap()
        {
            try
            {
                if (MeritHubPanelManager.IsOpen)
                {
                    MeritHubPanelManager.Close();
                    return;
                }
                if (ScreenManager.TopScreen is MeritPanelScreen)
                {
                    ScreenManager.PopScreen();
                    RestoreTime();
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPanelScreenHost.CloseAllToMap异常", ex); }
        }

        /// <summary>每帧兜底（SubModule 调用）：我方 Screen 仍在顶层而军务台层与子面板都不在 ⇒ 孤儿屏，弹回地图。</summary>
        public static void Tick()
        {
            try
            {
                if (ScreenManager.TopScreen is MeritPanelScreen
                    && !MeritHubPanelManager.IsOpen && !MeritHubPanelManager.HasOpenChild())
                {
                    MeritModSubModule.LogInfo("[全屏面板] 兜底：MeritPanelScreen 还在而军务台层已不在 ⇒ PopScreen 回地图");
                    ScreenManager.PopScreen();
                    RestoreTime();
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritPanelScreenHost.Tick异常", ex); }
        }
    }
}
