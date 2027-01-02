using System;

namespace MeritMod.UI
{
    /// <summary>
    /// 【通用面板底图】MeritMod 其它自建面板的整幅底图。
    ///
    /// ==================== 为什么按尺寸分，不按面板分 ====================
    /// `TextureProviderName` 只能写**类名**，一个类 = 一个 PNG；而同一尺寸的面板共用同一张图
    /// （例：1100x720 被 8 个面板共用）。所以这里的划分维度是**像素尺寸**，不是面板名。
    /// 图里已经把关闭按钮的金框 X 画在右上角（与各面板 prefab 的 36x36 / 右12 / 上12 对齐），
    /// prefab 侧只需把关闭按钮的 Brush 换成全透明的 `MeritHub.CloseButton`。
    ///
    /// ==================== 与军务台那张图的关系 ====================
    /// 同一张石纹材质（`mat-stone-warm`）、同一套暗角参数，只是按各面板比例 cover-crop，
    /// **不是拉伸**。设计真源与生成脚本 ⇒ `绘画\内部工具\make_panel_plates.py`。
    /// 图在 `Modules\MeritMod\GUI\Sprites\Panels\`（打包源 `Packaging\GUI\Sprites\Panels\`），
    /// 运行期镜像到 `Documents\Mount and Blade II Bannerlord\MeritMod\Sprites\Panels\`。
    /// ⚠️ 部署 PNG 全部做过 R/B 互换（引擎这条渲染路径按 BGR 采样），**设计真源不能直接对拷**。
    /// ⚠️ 换图 / 加图后必须**完全重启游戏**（provider 首次渲染才读、读一次就缓存）。
    /// </summary>
    public abstract class MeritPanelArtProviderBase : MeritHubArtProviderBase
    {
        protected override string ModuleSubDir { get { return "GUI/Sprites/Panels"; } }
        protected override string UserSubDir { get { return "MeritMod/Sprites/Panels"; } }
        protected override string LogPrefix { get { return "[面板贴图]"; } }
    }

    /// <summary>共享自绘石纹全屏底板；图中不烘焙关闭按钮，交互保持独立。</summary>
    public class MeritPanelArtFullscreenProvider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_fullscreen_1920x1080.png"; } }
        protected override string Tag { get { return "自绘全屏底板"; } }
    }

    /// <summary>面板底图 1100x720 —— `GUI\Sprites\Panels\panel_1100x720.png`。</summary>
    public class MeritPanelArt1100x720Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_1100x720.png"; } }
        protected override string Tag { get { return "面板底图 1100x720"; } }
    }

    /// <summary>面板底图 1180x740 —— `GUI\Sprites\Panels\panel_1180x740.png`。</summary>
    public class MeritPanelArt1180x740Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_1180x740.png"; } }
        protected override string Tag { get { return "面板底图 1180x740"; } }
    }

    /// <summary>面板底图 700x680 —— `GUI\Sprites\Panels\panel_700x680.png`。</summary>
    public class MeritPanelArt700x680Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_700x680.png"; } }
        protected override string Tag { get { return "面板底图 700x680"; } }
    }

    /// <summary>面板底图 440x250 —— `GUI\Sprites\Panels\panel_440x250.png`。</summary>
    public class MeritPanelArt440x250Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_440x250.png"; } }
        protected override string Tag { get { return "面板底图 440x250"; } }
    }

    /// <summary>面板底图 680x580 —— `GUI\Sprites\Panels\panel_680x580.png`。</summary>
    public class MeritPanelArt680x580Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_680x580.png"; } }
        protected override string Tag { get { return "面板底图 680x580"; } }
    }

    /// <summary>面板底图 520x420 —— `GUI\Sprites\Panels\panel_520x420.png`。</summary>
    public class MeritPanelArt520x420Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_520x420.png"; } }
        protected override string Tag { get { return "面板底图 520x420"; } }
    }

    /// <summary>面板底图 600x600 —— `GUI\Sprites\Panels\panel_600x600.png`。</summary>
    public class MeritPanelArt600x600Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_600x600.png"; } }
        protected override string Tag { get { return "面板底图 600x600"; } }
    }

    /// <summary>面板底图 800x680 —— `GUI\Sprites\Panels\panel_800x680.png`。</summary>
    public class MeritPanelArt800x680Provider : MeritPanelArtProviderBase
    {
        protected override string FileName { get { return "panel_800x680.png"; } }
        protected override string Tag { get { return "面板底图 800x680"; } }
    }
}
