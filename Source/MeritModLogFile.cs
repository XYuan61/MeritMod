using System;
using System.IO;
using System.Text;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// MeritMod 日志文件出口 —— **本 mod 所有日志的唯一落盘处**（ 维护者定案）。
    ///
    /// 【落点】&lt;游戏目录&gt;\Modules\MeritMod\logs\MeritMod.log
    ///   由**本 dll 自身位置**上溯两级定位 mod 根目录；不用 `BasePath.Name`
    ///   （它在 PC 上只返回相对路径 `"../../"`，依赖当前工作目录，cwd 一变就写歪）。
    /// 【只保留最新】每次进程启动删旧文件重建。⚠️ `Init` **必须幂等** ——
    ///   ModuleLoader 会把 `OnSubModuleLoad` 展开多次，第二次再删一次就会把本次已写的日志删光。
    /// 【双写判据】`MeritModSubModule.LogError` / `LogWarn` / `LogInfo`（摘要档）→ **本文件 + 游戏运行日志**；
    ///   `MeritModSubModule.LogTrace`（`MeritDebug.Log` 走的调试档）→ **只进本文件**（rgl_log 不再被刷屏）。
    /// 【降级链】初始化或写盘失败 ⇒ 整体回落 `Debug.Print`，绝不静默、绝不崩主流程。
    /// </summary>
    public static class MeritModLogFile
    {
        private const string ModName = "MeritMod";
        private const string ModFolderName = "MeritMod";
        private const string LogFileName = "MeritMod.log";
        private const int MaxLines = 200000;

        private static StreamWriter _writer;
        private static bool _initDone;
        private static bool _degraded;
        private static int _lines;

        /// <summary>建目录 → 删掉上次那份 → 开流 → 写文件头。**幂等**，重复调用直接返回。</summary>
        public static void Init()
        {
            if (_initDone) return;   // ⚠️ 重复调用会把本次已写的日志删掉，绝不能去掉这个守卫
            _initDone = true;

            try
            {
                string dir = ResolveLogDir();
                Directory.CreateDirectory(dir);

                string path = Path.Combine(dir, LogFileName);

                // ⚠️ 进程级认领：一包多版本**双加载**时是**两个不同程序集** ⇒ 静态字段互相看不见，
                //    "谁负责删旧文件"必须用 AppDomain 判据；后来者只许**追加**，绝不许再删一次。
                const string claimKey = "DSH.ModLogFile.Owner." + ModFolderName;
                bool firstInProcess = true;
                try
                {
                    if (AppDomain.CurrentDomain.GetData(claimKey) != null) firstInProcess = false;
                    else AppDomain.CurrentDomain.SetData(claimKey, ModName);
                }
                catch { }

                if (firstInProcess)
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                }

                FileStream stream = new FileStream(path,
                    firstInProcess ? FileMode.Create : FileMode.Append,
                    FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                _writer.WriteLine("=== " + ModName + " v" + MeritModSubModule.ModVersion
                    + " | pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                    + " | 启动 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    + " | 本文件只保留本次运行 ===");
            }
            catch (Exception ex)
            {
                _writer = null;
                _degraded = true;
                try
                {
                    Debug.Print("[MeritMod][警告] 日志文件初始化失败，本次全部回落游戏运行日志: " + ex.Message,
                        0, Debug.DebugColor.Yellow);
                }
                catch { }
            }
        }

        /// <summary>关流（模块卸载时调用；平时靠 AutoFlush 已保证崩溃前的行都落了盘）。</summary>
        public static void Shutdown()
        {
            try
            {
                if (_writer != null)
                {
                    _writer.Flush();
                    _writer.Dispose();
                }
            }
            catch { }
            _writer = null;
        }

        /// <summary>调试 / 高频 / 流程细节：**只进本文件**。</summary>
        public static void WriteTrace(string line)
        {
            Emit(line, false, Debug.DebugColor.White);
        }

        /// <summary>生命周期摘要 / 存读档等状态级：**本文件 + 游戏运行日志**。</summary>
        public static void WriteInfo(string line)
        {
            Emit(line, true, Debug.DebugColor.Green);
        }

        /// <summary>警告级：**本文件 + 游戏运行日志**。</summary>
        public static void WriteWarn(string line)
        {
            Emit(line, true, Debug.DebugColor.Yellow);
        }

        /// <summary>错误级：**本文件 + 游戏运行日志**。</summary>
        public static void WriteError(string line)
        {
            Emit(line, true, Debug.DebugColor.Red);
        }

        /// <summary>
        /// 行首时间戳（**只加进本文件**，`Debug.Print` 那条 rgl 路径不加 —— 引擎自己已经加了 `[HH:mm:ss.fff]`）。
        ///
        /// ⚠️  为什么补：玩家发来的 `MeritMod.log` **一行时间都没有** ⇒ 崩溃后只能说
        ///   "日志停在哪一行"，**说不出"崩在最后一条日志之后多久"**，也没法跟 `rgl_log_*.txt` 对齐。
        ///   代价 ≈ 每次写日志多一次 `DateTime.Now.ToString` —— 调试级已经是"开开关才写"，
        ///   永久级本来就要写盘，这点开销可忽略。
        /// </summary>
        private static string Stamp()
        {
            try { return "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] "; } catch { return ""; }
        }

        private static void Emit(string line, bool mirrorToGameLog, Debug.DebugColor color)
        {
            if (line == null) line = string.Empty;

            if (_writer != null && _lines <= MaxLines)
            {
                try
                {
                    _lines++;
                    if (_lines < MaxLines)
                    {
                        _writer.WriteLine(Stamp() + line);
                    }
                    else if (_lines == MaxLines)
                    {
                        _writer.WriteLine(Stamp() + "=== 已达单次运行上限 " + MaxLines
                            + " 行，本文件不再写入（错误/警告仍继续进游戏运行日志） ===");
                        _writer.Flush();
                    }
                }
                catch
                {
                    _degraded = true;
                    _writer = null;
                }
            }

            // ⚠️ Init 尚未执行、或流已降级时，也必须有一条出路 —— 否则这段日志会静默消失
            if (mirrorToGameLog || _degraded || _writer == null)
            {
                try { Debug.Print(line, 0, color); }
                catch { }
            }
        }

        /// <summary>定位日志目录：&lt;游戏目录&gt;\Modules\MeritMod\logs（主路径按 dll 位置上溯两级）。</summary>
        private static string ResolveLogDir()
        {
            try
            {
                string asmPath = typeof(MeritModLogFile).Assembly.Location;
                if (!string.IsNullOrEmpty(asmPath))
                {
                    string binDir = Path.GetDirectoryName(asmPath);          // ...\bin\Win64_Shipping_Client
                    if (!string.IsNullOrEmpty(binDir))
                    {
                        string binRoot = Path.GetDirectoryName(binDir);      // ...\bin
                        if (!string.IsNullOrEmpty(binRoot))
                        {
                            string modRoot = Path.GetDirectoryName(binRoot); // ...\Modules\MeritMod
                            if (!string.IsNullOrEmpty(modRoot))
                                return Path.Combine(modRoot, "logs");
                        }
                    }
                }
            }
            catch { }

            try { return Path.Combine(BasePath.Name, "Modules", ModFolderName, "logs"); }
            catch { }

            return Path.Combine(Path.GetTempPath(), ModFolderName + "_logs");
        }
    }
}
