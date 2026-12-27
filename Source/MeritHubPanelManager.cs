using System;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台】总控面板（Hub）的 Layer 管理器 —— 做法与 `SquireArchivePanelManager` 同构
    /// （同一套 GauntletLayer 生命周期：Open 叠层 / Close 卸层 / Tick 处理 Esc），
    /// 但**多了两条 Hub 特有的规则**：
    ///
    /// ⚠️⚠️ 规则一：**Hub 自己不吃 ESC**（ESC 栈的裁决权在调用方）。
    ///   本类的 `Tick(float dt, bool childWasOpen, bool canConsumeEscape)` **只在 `canConsumeEscape == true`
    ///   且本帧没有子面板开着**时才响应 ESC。原因：四旧面板 + 调度台的 `Tick` 都用同一个
    ///   `Input.IsKeyPressed(InputKey.Escape)` 判据（同帧同值），如果 Hub 也自己判一次，
    ///   会出现"一下 ESC 连 Hub 一起关"（子面板先跑、把 IsOpen 变 false，Hub 紧接着又看到同一次 ESC）。
    ///   ⇒ `childWasOpen` **必须由调用方（`MeritModSubModule.OnApplicationTick`）在所有面板 Tick 之前采样**，
    ///     本类自己也再查一遍当前状态（`HasOpenChild`）作为兜底（漏采样时宁可"ESC 不关 Hub"，也不可"一下全关"）。
    ///
    /// ⚠️⚠️ 规则二：**焦点只在"转态"时恢复，不每帧抢**。
    ///   `GauntletLayer.OnLoseFocus()` 会 `UIContext.EventManager.ClearFocus()` ⇒ 关掉子面板后 Hub 虽然露出，
    ///   但控件焦点是空的 ⇒ 必须在"子面板从开到关"这一次跳变上 `TrySetFocus(Hub._layer)`。
    ///   若每帧无条件 `TrySetFocus`，会把原生 `MultiSelectionInquiry`（选目标弹窗）的焦点抢掉。
    ///
    /// ⚠️ 层序：Hub = 90，四旧面板 = 100/101/102，调度台 = 103，原生选目标弹窗在最上（走原生 Inquiry，不受本层影响）。
    /// ⚠️ movie 名 = 部署副本 `MeritMod\GUI\Prefabs\` 里的面板 XML 文件名（**不带**版本后缀）。
    /// </summary>
    public static class MeritHubPanelManager
    {
        /// <summary>Hub 层序：**必须低于**所有子面板（100/101/102/103），否则子面板会被压在下面</summary>
        private const int HubLayerOrder = 90;

        private static GauntletLayer _layer;
        private static MeritHubPanelVM _vm;
        private static ScreenBase _hostScreen;

        /// <summary>本类的 movie 句柄 —— 必须在卸层前 `ReleaseMovie`（照 `GauntletLayer.cs:140-155` 的原生签名）</summary>
        private static GauntletMovieIdentifier _movie;

        /// <summary>上采样帧里"有子面板开着"的状态（由 `Tick` 的入参刷新）</summary>
        private static bool _lastTickHadChild;

        public static bool IsOpen => _layer != null;

        /// <summary>
        /// 是否有**任何**子面板正开着（含 Hub 能打开的那 5 个 + 募兵兵种比例面板）。
        /// 调用方在**所有面板 Tick 之前**采样这个值，再传给 <see cref="Tick(float, bool, bool)"/>。
        /// </summary>
        public static bool HasOpenChild()
        {
            bool open = false;
            try
            {
                open = MeritPanelManager.IsOpen
                    || HeroMeritPanelManager.IsOpen
                    || SquireArchivePanelManager.IsOpen
                    || MeritCombatRolePanelManager.IsOpen
                    || SquireCommandPanelManager.IsOpen
                    || TerritoryPanelManager.IsOpen
                    || MeritArmoryPanelManager.IsOpen
                    || SquireRecruitPrefPanelManager.IsOpen;
            }
            catch (Exception ex)
            {
                // 判据异常按"有子面板"处理：宁可 ESC 不关 Hub，也不要一下全关
                open = true;
                MeritModSubModule.LogError("军务台：探测子面板状态异常（按有子面板处理）", ex);
            }
            return open;
        }

        public static void Open()
        {
            if (IsOpen)
            {
                OpenInternal(true);
                return;
            }
            if (!MeritPanelScreenHost.IsHostActive)
            {
                // 所有入口都走全屏宿主：不允许再把 Hub 直接叠到 MapScreen 上（否则会绕开时间冻结与互斥）。
                if (!MeritPanelScreenHost.OpenHub())
                {
                    MeritModSubModule.LogError("MeritHubPanelManager.Open: 全屏宿主未激活且无法进入（需在纯大地图触发）", null);
                    return;
                }
                if (IsOpen) return;   // Host.OpenHub 已经递归调了本方法并装好层
            }
            try
            {
                // ⚠️ 这一层挂的是 Screen 层（不是全局层）⇒ 宿主 Screen 必须现在有效
                _hostScreen = ScreenManager.TopScreen;
                if (_hostScreen == null)
                {
                    MeritModSubModule.LogError("MeritHubPanelManager.Open: TopScreen为null", null);
                    return;
                }

                _vm = new MeritHubPanelVM();
                _layer = new GauntletLayer("MeritHubPanelLayer", HubLayerOrder, false);
                _movie = _layer.LoadMovie("MeritHubPanel", _vm);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);

                ScreenManager.OnPushScreen += OnScreenPushed;
                ScreenManager.OnPopScreen += OnScreenPopped;

                _hostScreen.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);

                _lastTickHadChild = false;
                MeritModSubModule.LogInfo(string.Format(
                    "[军务台] 军务台面板已打开（层序={0}，宿主={1}）",
                    HubLayerOrder, _hostScreen.GetType().Name));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelManager.Open异常", ex);
                Cleanup();
            }
        }

        /// <summary>
        /// 关闭 Hub。**先把子面板全关掉**（四旧 + 调度台；募兵兵种比例面板见 `CloseAll` 的口径说明），
        /// 任何一个子面板没能关掉就**中止并留日志**（绝不把子层孤零零留在宿主上）。
        /// </summary>
        public static void Close()
        {
            if (!IsOpen) return;

            try
            {
                CloseChildren();

                if (HasOpenChild())
                {
                    MeritModSubModule.LogError(
                        "MeritHubPanelManager.Close: 仍有子面板没关掉 ⇒ 中止关闭军务台（避免子层残留在宿主上）", null);
                    return;
                }

                TearDownLayer();
                MeritModSubModule.LogInfo("[军务台] 军务台面板已关闭");
                MeritPanelScreenHost.NotifyHubClosed();   // 收层后再弹出全屏 Screen 回地图，恢复时间档位
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelManager.Close异常", ex);
                Cleanup();
            }
        }

        /// <summary>跳转原生界面 / 宿主 Screen 即将变化前的统一清层（与 <see cref="Close"/> 同一件事）</summary>
        public static void CloseAll()
        {
            Close();
        }

        /// <summary>
        /// 每帧（由 `MeritModSubModule.OnApplicationTick` 调用）。
        /// ⚠️ 本方法**不调用任何子面板的 Tick**（子面板的 Tick 仍由 SubModule 各自调用）。
        /// </summary>
        /// <param name="dt">帧时长（本类不使用，保留原生签名）</param>
        /// <param name="childWasOpen">**调用方在所有面板 Tick 之前**采样的 `HasOpenChild()`</param>
        /// <param name="canConsumeEscape">调用方裁定"这一帧的 ESC 归本层处理"（如 ESC 已被原生 Inquiry 吃掉 ⇒ 传 false）</param>
        public static void Tick(float dt, bool childWasOpen, bool canConsumeEscape)
        {
            if (!IsOpen) return;

            try
            {
                bool wasOpen = childWasOpen || _lastTickHadChild;
                bool childNow = HasOpenChild();
                _lastTickHadChild = childNow;

                // 子面板开着 ⇒ Hub 不吃 ESC；子面板刚关掉（本帧跳变）⇒ 把焦点还给 Hub
                if (childNow)
                {
                    if (!wasOpen) RefreshView();   // 子面板是在本帧被打开的兜底分支（正常由 Open/Close 驱动）
                    return;
                }

                if (wasOpen)
                {
                    ScreenManager.TrySetFocus(_layer);   // ⚠️ 只在"转态"时恢复焦点，绝不每帧抢
                    RefreshView();                       // 子面板可能改了数据 ⇒ 回 Hub 时刷一次
                }

                if (canConsumeEscape && Input.IsKeyPressed(InputKey.Escape))
                {
                    if (!wasOpen) Close();
                }
            }
            catch (Exception ex)
            {
                // 每帧路径：只报一次后自停（含帧参数，避免刷屏）
                MeritModSubModule.LogError("MeritHubPanelManager.Tick异常（已自停，不再响应 ESC）", ex);
                Cleanup();
                MeritModSubModule.LogInfo("[军务台] Tick 异常 ⇒ 已卸掉军务台层，ESC 交还原生");
            }
        }

        /// <summary>子面板全部关闭后的统一收口（关闭子命令用；子面板自己调不到，由 Hub/调度台在合适时机调）</summary>
        public static void NotifyChildClosed()
        {
            if (!IsOpen) return;
            try
            {
                if (HasOpenChild()) return;
                ScreenManager.TrySetFocus(_layer);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelManager.NotifyChildClosed异常", ex);
            }
        }

        // ============================== 内部 ==============================

        /// <summary>Hub 已开着时再点入口：刷新快照 + 把焦点收回来（不重开层）</summary>
        private static void OpenInternal(bool alreadyOpen)
        {
            try
            {
                RefreshView();
                if (!HasOpenChild()) ScreenManager.TrySetFocus(_layer);
                if (alreadyOpen) MeritModSubModule.LogInfo("[军务台] 军务台已开着 ⇒ 已刷新并收回焦点");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelManager.OpenInternal异常", ex);
            }
        }

        private static void RefreshView()
        {
            try
            {
                if (_vm == null) return;
                if (!IsHostUsable()) return;   // 宿主 Screen 已失效 ⇒ 不刷新（收尾交给 screen 事件/Close）
                _vm.Refresh();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHubPanelManager.RefreshView异常", ex);
            }
        }

        /// <summary>
        /// 关闭 Hub 能打开的全部子面板。
        /// ⚠️ 口径（维护者 定）：带队的侍从>0 **必然**要"四旧 + 调度台"。
        ///   `SquireRecruitPrefPanel`（募兵兵种比例）是**全局层**、属于"侍从对话"那条链，不是 Hub 的子面板 ——
        ///   这里只在"**它是 Hub 这一轮操作里打开的**"（打开时它就开着、或刷新后它开着）这种必要情况下才关，
        ///   免得把玩家从别处打开的面板强行拆掉。
        /// </summary>
        private static void CloseChildren()
        {
            string closed = "";

            try
            {
                if (SquireCommandPanelManager.IsOpen) { SquireCommandPanelManager.Close(); closed += "调度台 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭调度台异常", ex); }

            try
            {
                if (TerritoryPanelManager.IsOpen) { TerritoryPanelManager.Close(); closed += "领地管理 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭领地管理面板异常", ex); }

            try
            {
                if (MeritCombatRolePanelManager.IsOpen) { MeritCombatRolePanelManager.Close(); closed += "战斗职位 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭战斗职位面板异常", ex); }

            try
            {
                if (SquireArchivePanelManager.IsOpen) { SquireArchivePanelManager.Close(); closed += "侍从档案 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭侍从档案面板异常", ex); }

            try
            {
                if (HeroMeritPanelManager.IsOpen) { HeroMeritPanelManager.Close(); closed += "英雄功勋 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭英雄功勋面板异常", ex); }

            try
            {
                if (MeritPanelManager.IsOpen) { MeritPanelManager.Close(); closed += "士兵功勋 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭士兵功勋面板异常", ex); }

            // 募兵兵种比例：仅"必要"时关（它开着且本层是 Hub 这一轮的父层）
            try
            {
                if (MeritArmoryPanelManager.IsOpen) { MeritArmoryPanelManager.Close(); closed += "军械库 "; }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭军械库面板异常", ex); }

            try
            {
                if (SquireRecruitPrefPanelManager.IsOpen)
                {
                    SquireRecruitPrefPanelManager.Close();
                    closed += "募兵兵种比例 ";
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] 关闭募兵兵种比例面板异常", ex); }

            if (!string.IsNullOrEmpty(closed))
            {
                MeritModSubModule.LogInfo("[军务台] 关闭军务台时一并关闭的子面板：" + closed.Trim());
            }
        }

        private static void TearDownLayer()
        {
            ScreenManager.OnPushScreen -= OnScreenPushed;
            ScreenManager.OnPopScreen -= OnScreenPopped;
            if (_hostScreen != null && _layer != null)
            {
                if (!IsHostUsable())
                {
                    MeritModSubModule.LogError(
                        "MeritHubPanelManager: 宿主 Screen 已失效 ⇒ 跳过 RemoveLayer，仅做句柄清理", null);
                }
                else
                {
                    _hostScreen.RemoveLayer(_layer);
                }
            }

            if (_layer != null)
            {
                ScreenManager.TryLoseFocus(_layer);
                // ⚠️ 必须 ReleaseMovie（原生签名 GauntletLayer.ReleaseMovie(GauntletMovieIdentifier)）：
                //   否则 GauntletLayer.OnFinalize 会 FailedAssert（Release 版无动作，但句柄会泄漏）
                if (_movie != null)
                {
                    try { _layer.ReleaseMovie(_movie); }
                    catch (Exception ex) { MeritModSubModule.LogError("[军务台] ReleaseMovie异常", ex); }
                }
            }

            _movie = null;
            _layer = null;

            try { _vm?.OnFinalize(); }
            catch (Exception ex) { MeritModSubModule.LogError("[军务台] VM.OnFinalize异常", ex); }
            _vm = null;
            _hostScreen = null;
            _lastTickHadChild = false;
        }

        private static void Cleanup()
        {
            try { ScreenManager.OnPushScreen -= OnScreenPushed; } catch { }
            try { ScreenManager.OnPopScreen -= OnScreenPopped; } catch { }
            _movie = null;
            _layer = null;
            _vm = null;
            _hostScreen = null;
            _lastTickHadChild = false;
        }

        /// <summary>宿主 Screen 是否仍能用（TaleWorlds.ScreenSystem.ScreenBase.IsFinalized 公开）</summary>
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

        private static void OnScreenPushed(ScreenBase screen)
        {
            try
            {
                if (!IsOpen) return;
                if (!HasOpenChild()) return;   // 只有"Hub + 子面板叠着"时才需要抢在压栈前收层
                MeritModSubModule.LogInfo("[军务台] 有新界面压栈 ⇒ 先收起军务台（含子面板）");
                CloseAll();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台] OnPushScreen 收尾异常", ex);
            }
        }

        private static void OnScreenPopped(ScreenBase screen)
        {
            try
            {
                if (!IsOpen) return;
                if (!ReferenceEquals(screen, _hostScreen)) return;
                MeritModSubModule.LogInfo("[军务台] 宿主界面已弹出 ⇒ 卸掉军务台层（防句柄残留）");
                CloseAll();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台] OnPopScreen 收尾异常", ex);
            }
        }
    }
}
