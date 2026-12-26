using System;
using System.IO;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.TwoDimension;
using IOPath = System.IO.Path;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台 · 自备贴图】把 mod 自己的 PNG 喂给 Gauntlet 控件的公共载图器。
    ///
    /// ==================== 为什么走 TextureProvider（不是 Sprite） ====================
    /// 骑砍的 `Sprite="分类\名字"` 只认**图集资源**：官方图集打在 `AssetPackages\*.tpac` 里，
    /// 松散 PNG（`GUI\SpriteParts\` / `GUI\Sprites\`）在运行期**不是资源**（WorkshopMod 实机推翻过，见其内部经验记录 §十一 / §十四）。
    /// 引擎给控件留的正路是 `TextureWidget` + `TextureProvider`：控件每帧向 provider 要纹理，
    /// provider 自己去读文件 ⇒ 不碰图集、不碰 tpac、换图不必重编。
    /// ⚠️ provider 靠**类名**登记（`TextureProviderFactory.CreateInstance(type.Name)`），
    ///   而本 mod 的 dll 由加载器延后加载、晚于引擎建表 ⇒ 必须自己补登记，
    ///   见 `MeritTextureProviderRegistry`（漏了就是"什么都没画 + 零日志"）。
    ///
    /// ==================== ⚠️ 为什么要先镜像到用户目录（实机踩过） ====================
    /// 第一版图件是**全不对的**：金框变蓝框、深棕底变深蓝底、六张卡还全显示成同一张。
    /// 根因不是贴图本身，是**载图走错了路，而且三条路全静默**：
    ///   · `PlatformFileType.Application` 的基准是 **`C:\ProgramData\Mount and Blade II Bannerlord\`**，
    ///     **不是游戏根目录**（`PlatformFileHelperPC.GetDirectoryFullPath`）⇒
    ///     `Application + "Modules/MeritMod/…"` 指向一个**不存在**的路径 ⇒ `CreateTextureFromPath` 返回 **null**
    ///     （它失败只返回 null、**不抛异常**，所以连我们写的 catch 日志都不会响）⇒ 静默落到下一条；
    ///   · `CreateFromMemory(PNG 字节)` 能出图，但它是"无名纹理"：**R/B 通道颠倒**（金→蓝、棕→深蓝），
    ///     且**同尺寸的多张会互相顶替**（六张 680x300 的卡只剩最后一张、六张卡全显示成领地管理那张）。
    ///     ⇒ 只在单个控件时能用（WorkshopMod 的图标就是这条路，它一个按钮只挂一张图，所以没暴露）。
    /// ⇒ **正解：把 PNG 镜像进用户目录，再用原生 `CreateTextureFromPath` 读**。
    ///   `PlatformFileType.User` 的基准是 `Documents\Mount and Blade II Bannerlord\`（可写），
    ///   而这条路径正是原生 `OnlineImageTextureProvider` 显示联网图片用的路 —— 通道、纹理标识都由引擎保证。
    ///   镜像只在"大小不一致"时重拷一次（8 张 ≈ 1.4 MB，首次一次，之后零成本）。
    /// ⚠️ 镜像写的是**游戏自己的用户目录**（`Documents\Mount and Blade II Bannerlord\MeritMod\Sprites\MeritHub\`），
    ///   不碰存档、不碰游戏安装目录；删掉也会自动重建。
    ///
    /// ==================== 兜底与量具 ====================
    /// · 三条路依次尝试，**每一步都打日志**（路径 / 文件在不在 / 返回 null 还是尺寸）——
    ///   上一版只打"就绪"，结果"走错了路"这件事在日志里完全看不出来，白让维护者重启一次；
    /// · 失败后**不再重试**（`_failed` 闸），只留一条 Error ⇒ 不会每帧刷日志；
    /// · `SetTargetSize` 在尺寸变化时打一行（只在变化时打）—— 这是"控件到底有没有被排版、排成多大"的量具。
    /// </summary>
    public abstract class MeritHubArtProviderBase : TextureProvider
    {
        /// <summary>
        /// 模块内目录（模块根之下）。镜像的**源**。
        /// 默认 = 军务台的 `MeritHub` 目录；其它面板的子类覆盖成自己的子目录
        /// （见 `MeritPanelArtProviders` 的 `Panels`）。
        /// </summary>
        protected virtual string ModuleSubDir { get { return "GUI/Sprites/MeritHub"; } }

        /// <summary>
        /// 镜像目录（相对 `Documents\Mount and Blade II Bannerlord\`）。
        /// ⚠️ 必须是 `PlatformFileType.User` 能解析到的相对路径，且**不带盘符**。
        /// </summary>
        protected virtual string UserSubDir { get { return "MeritMod/Sprites/MeritHub"; } }

        /// <summary>
        /// 日志前缀。军务台的 7 张图沿用「[军务台贴图]」（既有判据不改）；
        /// 其它面板的底图由子类覆盖成「[面板贴图]」，免得日志里把别的面板也叫成军务台。
        /// </summary>
        protected virtual string LogPrefix { get { return "[军务台贴图]"; } }

        private TaleWorlds.Engine.Texture _engineTexture;
        private TaleWorlds.TwoDimension.Texture _wrapped;
        private bool _failed;
        private bool _loggedReady;
        private int _lastLoggedW = -1;
        private int _lastLoggedH = -1;

        /// <summary>要加载的 PNG 文件名（相对 `GUI\Sprites\MeritHub\`）。</summary>
        protected abstract string FileName { get; }

        /// <summary>日志里用的中文名。</summary>
        protected abstract string Tag { get; }

        /// <summary>量具：控件被排版成多大（只在变化时打，稳态零成本）。</summary>
        public override void SetTargetSize(int width, int height)
        {
            try
            {
                if (width != _lastLoggedW || height != _lastLoggedH)
                {
                    _lastLoggedW = width;
                    _lastLoggedH = height;
                    MeritModSubModule.LogInfo(string.Format(
                        LogPrefix + " {0} 控件尺寸 = {1}x{2}（纹理原生 {3}）", Tag, width, height, Describe(_engineTexture)));
                }
            }
            catch
            {
                // 量具绝不影响渲染
            }
            base.SetTargetSize(width, height);
        }

        protected override TaleWorlds.TwoDimension.Texture OnGetTextureForRender(TwoDimensionContext twoDimensionContext, string name)
        {
            try
            {
                if (_failed) return null;
                if (_wrapped != null) return _wrapped;

                TaleWorlds.Engine.Texture tex = null;

                // ① 正路：先镜像到用户目录，再用原生 CreateTextureFromPath 读。
                //    原生这条是 OnlineImageTextureProvider 显示联网图片用的路 —— 通道与纹理标识都由引擎保证。
                try
                {
                    string mirrorAbs;
                    string mirrorErr;
                    if (EnsureUserMirror(FileName, out mirrorAbs, out mirrorErr))
                    {
                        PlatformFilePath path = new PlatformFilePath(
                            new PlatformDirectoryPath(PlatformFileType.User, UserSubDir), FileName);
                        tex = TaleWorlds.Engine.Texture.CreateTextureFromPath(path);
                        MeritModSubModule.LogInfo(string.Format(
                            LogPrefix + " {0} ①原生路径 => {1}（{2}，文件字节={3}）",
                            Tag, Describe(tex), path.FileFullPath, SafeLength(mirrorAbs)));
                    }
                    else
                    {
                        MeritModSubModule.LogError(LogPrefix + " " + Tag + " ①镜像失败：" + mirrorErr, null);
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(LogPrefix + " " + Tag + " ①原生路径异常（改走兜底）", ex);
                }

                // ② 兜底：把 PNG 字节直接交给引擎。
                //    ⚠️ 这条路**只适合单张图**：多张同尺寸时会互相顶替，且通道可能颠倒（实机踩过）。
                if (tex == null)
                {
                    try
                    {
                        string abs = IOPath.Combine(GetModuleRoot(), "GUI", "Sprites", "MeritHub", FileName);
                        if (File.Exists(abs))
                        {
                            byte[] bytes = File.ReadAllBytes(abs);
                            tex = TaleWorlds.Engine.Texture.CreateFromMemory(bytes);
                            MeritModSubModule.LogInfo(string.Format(
                                LogPrefix + " {0} ②内存直读 => {1}（{2} 字节；⚠️此路可能通道颠倒/同尺寸串图）",
                                Tag, Describe(tex), bytes.Length));
                        }
                        else
                        {
                            MeritModSubModule.LogError(LogPrefix + " " + Tag + " 找不到文件：" + abs, null);
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(LogPrefix + " " + Tag + " CreateFromMemory 失败", ex);
                    }
                }

                // ③ 兜底：按"文件夹 + 文件名"载（全源码 0 调用点的冷门入口，只作最后一条）
                if (tex == null)
                {
                    try
                    {
                        tex = TaleWorlds.Engine.Texture.LoadTextureFromPath(
                            FileName, "Modules/MeritMod/GUI/Sprites/MeritHub");
                        MeritModSubModule.LogInfo(LogPrefix + " " + Tag + " ③LoadTextureFromPath => " + Describe(tex));
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(LogPrefix + " " + Tag + " LoadTextureFromPath 失败", ex);
                    }
                }

                if (tex == null)
                {
                    _failed = true;
                    MeritModSubModule.LogError(LogPrefix + " " + Tag + " 三种载图方式全失败（这张图不会显示，面板退回原生画布）", null);
                    return null;
                }

                try { tex.SetTextureAsAlwaysValid(); } catch { /* 尽力而为：防止场景切换被判为可释放 */ }

                _engineTexture = tex;
                _wrapped = new TaleWorlds.TwoDimension.Texture(new EngineTexture(tex));
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    MeritModSubModule.LogInfo(LogPrefix + " " + Tag + " 就绪：" + Describe(tex));
                }
                return _wrapped;
            }
            catch (Exception ex)
            {
                _failed = true;
                MeritModSubModule.LogError(LogPrefix + " " + Tag + " OnGetTextureForRender 异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 把模块里的 PNG 镜像到用户目录（`Documents\Mount and Blade II Bannerlord\MeritMod\Sprites\MeritHub\`）。
        /// 只在"目标不存在"或"大小不一致"时拷贝 ⇒ 稳态零写盘。
        ///
        /// ⚠️ 为什么不能直接读模块目录：`PlatformFileType.Application` 的基准是
        ///    `C:\ProgramData\Mount and Blade II Bannerlord\`，不是游戏根 ⇒ 模块目录读不到（返回 null、不抛异常）。
        /// ⚠️ 用 `FileHelper.GetFileFullPath` 算目标绝对路径，**不要自己拼 Documents** ——
        ///    基准目录由引擎给，自己拼会在换了用户目录配置的机器上错位。
        /// </summary>
        private bool EnsureUserMirror(string fileName, out string targetAbs, out string error)
        {
            targetAbs = null;
            error = null;
            try
            {
                string moduleRoot = GetModuleRoot();
                if (string.IsNullOrEmpty(moduleRoot))
                {
                    error = "拿不到模块根（Assembly.Location 为空）";
                    return false;
                }

                string src = IOPath.Combine(moduleRoot, ModuleSubDir, fileName);
                if (!File.Exists(src))
                {
                    error = "模块内没有源文件：" + src;
                    return false;
                }

                PlatformDirectoryPath dir = new PlatformDirectoryPath(PlatformFileType.User, UserSubDir);
                targetAbs = TaleWorlds.Library.FileHelper.GetFileFullPath(new PlatformFilePath(dir, fileName));

                string folder = IOPath.GetDirectoryName(targetAbs);
                if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);

                long srcLen = new FileInfo(src).Length;
                FileInfo dst = new FileInfo(targetAbs);
                if (!dst.Exists || dst.Length != srcLen)
                {
                    File.Copy(src, targetAbs, true);
                    MeritModSubModule.LogInfo(string.Format(
                        LogPrefix + " 镜像拷贝 {0}（{1} 字节）=> {2}", fileName, srcLen, targetAbs));
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        /// <summary>量具：目标文件多少字节（打日志用，绝不抛）。</summary>
        private static string SafeLength(string absPath)
        {
            try
            {
                if (string.IsNullOrEmpty(absPath)) return "null";
                return File.Exists(absPath) ? new FileInfo(absPath).Length.ToString() : "不存在";
            }
            catch
            {
                return "读取失败";
            }
        }

        private static string Describe(TaleWorlds.Engine.Texture tex)
        {
            if (tex == null) return "null";
            try { return tex.Width + "x" + tex.Height; }
            catch { return "非 null（尺寸读取失败）"; }
        }

        /// <summary>dll 在 `Modules\&lt;Mod&gt;\bin\Win64_Shipping_Client\` ⇒ 上两级 = 模块根。</summary>
        private static string GetModuleRoot()
        {
            try
            {
                string asmPath = typeof(MeritHubArtProviderBase).Assembly.Location;
                if (string.IsNullOrEmpty(asmPath)) return null;
                string dir = IOPath.GetDirectoryName(asmPath);
                if (string.IsNullOrEmpty(dir)) return null;
                return IOPath.GetFullPath(IOPath.Combine(dir, "..", ".."));
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 【军务台】整幅面板底图 —— `GUI\Sprites\MeritHub\hub_panel.png`。
    /// 用法（prefab）：`&lt;TextureWidget TextureProviderName="MeritHubArtPanelProvider" ... /&gt;`
    /// </summary>
    public class MeritHubArtPanelProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "hub_panel.png"; } }
        protected override string Tag { get { return "面板底图"; } }
    }
}
