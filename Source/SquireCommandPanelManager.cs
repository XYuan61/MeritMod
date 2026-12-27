using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【侍从调度台】面板的 Layer 管理器 —— 做法与 `SquireArchivePanelManager` 同构
    /// （同一套 GauntletLayer 生命周期：Open 叠层 / Close 卸层 / Tick 处理 Esc）。
    ///
    /// ⚠️ 层序 = 103：**必须高于**军务台 Hub(90) 与另外三个旧面板(100/101/102)，
    ///   这样从 Hub 点开时是"叠在 Hub 上"，关掉后露出 Hub。
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// ⚠️ 本面板的指令**只调 `SquirePartyBrain` 的既有出口**（与对话同一条路），不自己写第二套逻辑；
    ///   态势是"打开时 + 每次下令后"刷新的**只读快照**，面板自己**不做每帧 tick**。
    /// </summary>
    public static class SquireCommandPanelManager
    {
        private const int PanelLayerOrder = 103;

        private static GauntletLayer _layer;
        private static SquireCommandPanelVM _vm;
        private static ScreenBase _hostScreen;
        private static GauntletMovieIdentifier _movie;
        private static bool _hadOverlay;

        public static void TickOverlay(bool overlay)
        {
            if (!IsOpen) { _hadOverlay = false; return; }
            if (_hadOverlay && !overlay) { RefreshView(); RestoreFocus(); }
            _hadOverlay = overlay;
        }

        public static bool IsOpen => _layer != null;

        public static void Open()
        {
            if (IsOpen) return;

            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("SquireCommandPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new SquireCommandPanelVM();
                _layer = new GauntletLayer("SquireCommandPanelLayer", PanelLayerOrder, false);
                _movie = _layer.LoadMovie("SquireCommandPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo(string.Format("[调度台] 侍从调度台已打开（层序={0}）", PanelLayerOrder));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;

            try
            {
                if (_hostScreen != null && _layer != null)
                {
                    if (IsHostUsable()) _hostScreen.RemoveLayer(_layer);
                    else MeritModSubModule.LogError(
                        "SquireCommandPanelManager: 宿主 Screen 已失效 ⇒ 跳过 RemoveLayer，仅做句柄清理", null);
                }

                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    if (_movie != null)
                    {
                        try { _layer.ReleaseMovie(_movie); }
                        catch (Exception ex) { MeritModSubModule.LogError("[调度台] ReleaseMovie异常", ex); }
                    }
                }

                _movie = null;
                _layer = null;

                try { _vm?.OnFinalize(); }
                catch (Exception ex) { MeritModSubModule.LogError("[调度台] VM.OnFinalize异常", ex); }
                _vm = null;
                _hostScreen = null;

                MeritModSubModule.LogInfo("[调度台] 侍从调度台已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.Close异常", ex);
                Cleanup();
            }
        }

        public static void RequestNative(Hero hero, string action)
        {
            string reason = SquireCommandService.GetBlockedReason(hero, action);
            if (!string.IsNullOrEmpty(reason))
            {
                _vm?.SetFeedback(reason);
                MeritModSubModule.LogInfo("[侍从调度] 原生管理未执行：" + action + "｜" + reason);
                return;
            }
            if (action == SquireCommandService.Disband)
            {
                InformationManager.ShowInquiry(new InquiryData("解散侍从部队",
                    "先接收需要的士兵；关闭交接界面后，剩余士兵就地遣散，侍从回到主队。确定继续？",
                    true, true, "继续", "取消", () => StartNative(hero, action),
                    () => { RefreshView(); RestoreFocus(); }), false);
            }
            else StartNative(hero, action);
        }

        private static void StartNative(Hero hero, string action)
        {
            try
            {
                string reason = SquireCommandService.GetBlockedReason(hero, action);
                if (!string.IsNullOrEmpty(reason)) { _vm?.SetFeedback(reason); return; }
                var state = Game.Current?.GameStateManager?.ActiveState;
                if (state is PartyState)
                {
                    // 旧路径（从原生部队界面里的军务台打开调度台）：先收层 + 关旧部队界面，下一帧再开原生管理。
                    MeritHubPanelManager.CloseAll();
                    Close();
                    PartyScreenClosePatch.ForceClosePartyPresentation(true, false);
                    MeritDeferredAction.Enqueue(() =>
                    {
                        if (ReferenceEquals(Game.Current?.GameStateManager?.ActiveState, state))
                        {
                            MeritModSubModule.LogInfo("[侍从调度] 旧部队界面尚未退出，原生管理未执行：" + action);
                            InformationManager.DisplayMessage(new InformationMessage("部队界面尚未关闭，本次管理未执行。"));
                            return;
                        }
                        SquireCommandService.OpenNative(hero, action);
                    });
                    return;
                }

                // 全屏军务台：调度台现在是从大地图打开的全屏面板（ActiveState=MapState、TopScreen=MeritPanelScreen），
                // 不能再要求"当前在部队界面"。先连军务台 + 本面板 + 全屏宿主一起收回大地图并恢复时间档位，下一帧再开原生部队/物品界面。
                if (!(state is MapState))
                {
                    _vm?.SetFeedback("当前不在大地图或部队界面，管理操作未执行。");
                    MeritModSubModule.LogInfo("[侍从调度] 原生管理未执行：ActiveState=" + (state == null ? "null" : state.GetType().Name));
                    return;
                }
                MeritPanelScreenHost.CloseAllToMap();
                MeritDeferredAction.Enqueue(() =>
                {
                    try
                    {
                        GameStateManager gsm = Game.Current?.GameStateManager;
                        var after = gsm?.ActiveState;
                        if (!(after is MapState))
                        {
                            MeritModSubModule.LogInfo("[侍从调度] 收层后不是 MapState（实际=" + (after == null ? "null" : after.GetType().Name) + "），原生管理未执行：" + action);
                            InformationManager.DisplayMessage(new InformationMessage("军务台尚未完全关闭，本次管理未执行。"));
                            return;
                        }
                        SquireCommandService.OpenNative(hero, action);
                    }
                    catch (Exception ex) { MeritModSubModule.LogError("[侍从调度] 延迟打开原生管理异常", ex); }
                });
            }
            catch (Exception ex) { MeritModSubModule.LogError("侍从调度原生管理跳转失败", ex); }
        }

        public static void HandleEscape()
        {
            if (_vm?.GoBack() == true) return;
            Close();
        }

        public static void RestoreFocus()
        {
            if (_layer != null) ScreenManager.TrySetFocus(_layer);
        }

        /// <summary>刷新态势快照（面板打开后 / 每次下令后由 VM 自己调）</summary>
        public static void RefreshView()
        {
            try
            {
                if (_vm == null) return;
                if (!IsHostUsable()) return;
                _vm.Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireCommandPanelManager.RefreshView异常", ex);
            }
        }

        /// <summary>
        /// ⚠️ ESC 的处理权**不在这里**（由 `MeritModSubModule.OnApplicationTick` 的输入栈统一裁决）：
        /// 本类**没有** `Tick(float dt)`，也**不自行订阅** `Input.IsKeyPressed` ——
        /// 否则会出现"调度台的 ESC 与 Hub/原生各自的 ESC 同帧各关一次"。
        /// 关闭入口 = 面板右上 ✕（`ExecuteClose`）与调用方（Hub 的 `CloseChildren` / `CloseAll`）。
        /// </summary>
        private static void Cleanup()
        {
            _movie = null;
            _layer = null;
            _vm = null;
            _hostScreen = null;
        }

        private static bool IsHostUsable()
        {
            try
            {
                if (_hostScreen == null) return false;
                if (_hostScreen.IsFinalized) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
