using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【战斗职位】面板 Layer 管理器 —— 做法与 `HeroMeritPanelManager` / `SquireArchivePanelManager` 完全一致
    /// （同一套 GauntletLayer 生命周期：Open 叠层 / Close 卸层 / Tick 处理 Esc）。
    ///
    /// ⚠️ 层名/优先级与另外两个面板**必须不同**（同名字会互相顶掉）；
    /// ⚠️ 三个面板**同一时刻只开一个**（部队界面按钮各自 `IsOpen` 早退）。
    /// </summary>
    public static class MeritCombatRolePanelManager
    {
        private static GauntletLayer _layer;
        private static MeritCombatRolePanelVM _vm;
        private static ScreenBase _hostScreen;

        public static bool IsOpen => _layer != null;

        public static void Open()
        {
            if (IsOpen) return;
            try
            {
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("MeritCombatRolePanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new MeritCombatRolePanelVM();
                _layer = new GauntletLayer("MeritCombatRolePanelLayer", 102, false);
                _layer.LoadMovie("MeritCombatRolePanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                MeritModSubModule.LogInfo("战斗职位面板已打开");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritCombatRolePanelManager.Open异常", ex);
                Cleanup();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_hostScreen != null && _layer != null)
                    _hostScreen.RemoveLayer(_layer);
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                    _layer = null;
                }
                _vm?.OnFinalize();
                _vm = null;
                _hostScreen = null;
                MeritModSubModule.LogInfo("战斗职位面板已关闭");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritCombatRolePanelManager.Close异常", ex);
                Cleanup();
            }
        }

        public static void Tick(float dt)
        {
            if (!IsOpen) return;
            if (Input.IsKeyPressed(InputKey.Escape))
            {
                if (_vm?.History != null && _vm.History.IsVisible)
                    _vm.History.ExecuteClose();
                else
                    Close();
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
