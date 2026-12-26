using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>【军械库】面板 Layer 管理器（层序 104，叠在 Hub 90 之上；旧视觉 1100×720）。</summary>
    public static class MeritArmoryPanelManager
    {
        private static GauntletLayer _layer;
        private static MeritArmoryPanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen => _layer != null;

        public static void Open()
        {
            if (IsOpen) return;
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null) { MeritModSubModule.LogError("MeritArmoryPanelManager.Open: TopScreen为null", null); return; }
                _vm = new MeritArmoryPanelVM();
                _layer = new GauntletLayer("MeritArmoryPanelLayer", 104, false);
                _layer.LoadMovie("MeritArmoryPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);
                MeritModSubModule.LogInfo("[军械库] 军械库面板已打开（层序=104，宿主=" + _hostScreen.GetType().Name + "）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritArmoryPanelManager.Open异常", ex); Cleanup(); }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null) _hostScreen.RemoveLayer(_layer);
                if (_layer != null) { ScreenManager.TryLoseFocus(_layer); _layer = null; }
                _vm?.OnFinalize();
                _vm = null;
                _hostScreen = null;
                MeritModSubModule.LogInfo("[军械库] 军械库面板已关闭");
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritArmoryPanelManager.Close异常", ex); Cleanup(); }
        }

        public static void Tick(float dt)
        {
            if (!IsOpen) return;
            if (Input.IsKeyPressed(InputKey.Escape)) Close();
        }

        private static void Cleanup() { _layer = null; _vm = null; _hostScreen = null; }
    }
}
