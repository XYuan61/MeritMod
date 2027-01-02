using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 侍从称呼输入面板管理器：用【全局层】(ScreenManager.AddGlobalLayer)承载输入Movie。
    /// 全局层独立于任何Screen、与Screen层统一按order排序——对话进行中(无论大地图MapScreen还是
    /// 遭遇/定居点MissionScreen)都能稳定压在对话UI之上；order取极大值，确保不被对话层遮挡、优先吃输入。
    /// </summary>
    public static class SquireTitleInputManager
    {
        // 远高于原生对话/面板层(通常几十~几百)，保证输入框恒在最顶
        private const int TopLayerOrder = 1_000_000;

        private static GauntletLayer _layer;
        private static TitleGlobalLayer _global;
        private static SquireTitleInputVM _vm;

        public static bool IsOpen => _layer != null;

        public static void Open(string currentTitle, Action<string> onConfirm, Action onCancel)
        {
            if (IsOpen) Close();
            try
            {
                _vm = new SquireTitleInputVM();
                _vm.OnConfirm = (t) => { Close(); onConfirm?.Invoke(t); };
                _vm.OnCancel = () => { Close(); onCancel?.Invoke(); };

                _layer = new GauntletLayer("SquireTitleInputLayer", TopLayerOrder, false);
                _layer.LoadMovie("SquireTitleInput", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _global = new TitleGlobalLayer(_layer);
                ScreenManager.AddGlobalLayer(_global, true);
                ScreenManager.TrySetFocus(_layer);
                _vm.Open(currentTitle);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireTitleInputManager.Open异常", ex);
                Cleanup();
                onCancel?.Invoke();
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                if (_global != null)
                {
                    ScreenManager.RemoveGlobalLayer(_global);
                }
                if (_layer != null)
                {
                    ScreenManager.TryLoseFocus(_layer);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireTitleInputManager.Close异常", ex);
            }
            finally
            {
                Cleanup();
            }
        }

        private static void Cleanup()
        {
            _layer = null;
            _global = null;
            _vm = null;
        }

        /// <summary>GlobalLayer.Layer 为 protected set，须用子类在构造时装入 GauntletLayer</summary>
        private sealed class TitleGlobalLayer : GlobalLayer
        {
            public TitleGlobalLayer(GauntletLayer layer)
            {
                Layer = layer;
            }
        }
    }
}