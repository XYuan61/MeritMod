using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    public enum BatchPromoteMode { Enlist = 0, Promote = 1, Release = 2 }

    /// <summary>
    /// 【批量三合一自绘面板】Layer 管理器；Open() 无参保留=批量晋升兼容旧调用；Open(mode) 每次关闭旧面板并重置状态。
    /// </summary>
    public static class BatchPromotePanelManager
    {
        private static GauntletLayer _layer;
        private static BatchPromotePanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen { get { return _layer != null; } }
        public static BatchPromoteMode CurrentMode { get; private set; }

        public static void Open() { Open(BatchPromoteMode.Promote); }

        public static void Open(BatchPromoteMode mode)
        {
            if (IsOpen) Close(); // 每次新开都重置（换模式不沿用旧勾选/检索/筛选/身份）
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("BatchPromotePanelManager.Open: TopScreen 为 null", null);
                    return;
                }
                CurrentMode = mode;
                _vm = new BatchPromotePanelVM(mode);
                _layer = new GauntletLayer("BatchPromotePanelLayer", 101, false);
                _layer.LoadMovie("BatchPromotePanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);
                MeritModSubModule.LogInfo("批量面板已打开：" + mode);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BatchPromotePanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null) _hostScreen.RemoveLayer(_layer);
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    _layer = null;
                }
                if (_vm != null) { _vm.OnFinalize(); _vm = null; }
                _hostScreen = null;
                MeritModSubModule.LogInfo("批量面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("BatchPromotePanelManager.Close异常", ex);
                Cleanup();
            }
        }

        private static void Cleanup()
        {
            _layer = null;
            _vm = null;
            _hostScreen = null;
        }
    }
}
