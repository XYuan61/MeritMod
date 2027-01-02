using System;
using MeritMod.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 「自动募兵 · 兵种与比例」面板的 Layer 管理器。
    ///
    /// ⚠️⚠️ **必须用【全局层】（`ScreenManager.AddGlobalLayer`），不能用 Screen 层** ——
    ///   与 `MeritIndustryPanelManager`（Screen 层）的关键差别就在这里：
    ///   · 本面板是**从侍从对话里点进来的**，打开时机可能紧挨着退对话 / 退遭遇 / 退定居点场景，
    ///     `ScreenManager.TopScreen` 那一刻可能指向**马上要被销毁的 Screen**（典型症状：面板不显示，
    ///     或刚显示就被一起销毁）。
    ///   · 全局层挂在 ScreenManager 上、**不属于任何 Screen**，Screen 切换带不走它。
    ///   写法照抄 `SquireTitleInputManager`（含 order 取极大值、`GlobalLayer.Layer` 是 protected set
    ///   所以要用子类在构造里装入 `GauntletLayer`）。
    ///
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// </summary>
    public static class SquireRecruitPrefPanelManager
    {
        /// <summary>远高于原生对话/面板层(通常几十~几百)，保证面板恒在最顶</summary>
        private const int TopLayerOrder = 1_000_000;

        private static GauntletLayer _layer;
        private static RecruitPrefGlobalLayer _global;
        private static MeritMod.Core.SquireRecruitPrefPanelVM _vm;

        public static bool IsOpen { get { return _layer != null; } }

        /// <summary>按侍从档案打开面板（对话里拿到的就是它）</summary>
        public static void Open(MeritMod.Core.SquireInfo info)
        {
            if (IsOpen) return;
            try
            {
                if (info == null)
                {
                    MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Open: 侍从档案为 null", null);
                    return;
                }

                _vm = new MeritMod.Core.SquireRecruitPrefPanelVM(info);

                _layer = new GauntletLayer("SquireRecruitPrefPanelLayer", TopLayerOrder, false);
                _layer.LoadMovie("SquireRecruitPrefPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                _global = new RecruitPrefGlobalLayer(_layer);
                ScreenManager.AddGlobalLayer(_global, true);
                ScreenManager.TrySetFocus(_layer);

                string heroName = "?";
                try
                {
                    TaleWorlds.CampaignSystem.Hero h = info.GetHero();
                    if (h != null && h.Name != null) heroName = h.Name.ToString();
                }
                catch { }

                MeritDebug.Log("募兵", string.Format("[募兵] 打开兵种比例面板：{0}，已设置 {1} 种",
                    heroName, MeritMod.Core.SquireRecruitPrefStore.Get(info.HeroStringId).Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 按侍从 Hero 打开（**给下一步的对话入口用**：对话里只有 `Hero.OneToOneConversationHero`，
        /// 先 `SquireManager.GetSquireByHero(hero)` 再进来也行，这里只是省事）。
        /// </summary>
        public static void OpenByHero(TaleWorlds.CampaignSystem.Hero squireHero)
        {
            try
            {
                if (squireHero == null) return;
                MeritMod.Core.SquireInfo info = MeritMod.Core.SquireManager.GetSquireByHero(squireHero);
                if (info == null)
                {
                    MeritModSubModule.LogError(string.Format(
                        "SquireRecruitPrefPanelManager.OpenByHero: {0} 不是侍从", squireHero.StringId), null);
                    return;
                }
                Open(info);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelManager.OpenByHero异常", ex);
            }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            try
            {
                string heroName = "";
                if (_vm != null) heroName = _vm.SquireNameText ?? "";
                MeritDebug.Log("募兵", string.Format("[募兵] 关闭兵种比例面板：{0}", heroName));

                if (_global != null) ScreenManager.RemoveGlobalLayer(_global);
                if (_layer != null) ScreenManager.TryLoseFocus(_layer);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefPanelManager.Close异常", ex);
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
        private sealed class RecruitPrefGlobalLayer : GlobalLayer
        {
            public RecruitPrefGlobalLayer(GauntletLayer layer)
            {
                Layer = layer;
            }
        }
    }
}
