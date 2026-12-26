using System;
using System.Linq;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣誉MOD调试日志系统（统一日志门面）。
    ///
    /// 总开关：MCM「基础功能/开发者选项 → 调试日志总开关」（MeritModSettings.DebugLogMaster，默认关闭）。
    /// 本门面**只管"开不开"**，不影响任何游戏功能。
    ///
    /// 【分级约定】（照抄 SmithMod 的 DebugLog / ProwessMod 的 ProwessDebugLog 范式，三 Mod 统一）
    /// - 错误  ：`MeritModSubModule.LogError` —— **永远输出**，不受本开关影响。
    /// - 摘要  ：`MeritModSubModule.LogInfo` —— 生命周期 / 存读档 / 自愈等状态级日志，**永远输出**。
    /// - 调试  ：本门面 `Log` / `DumpState` —— **受总开关控制**，关掉后一行也不产生。
    ///
    /// 【性能】开关判定必须发生在**字符串拼接之前**。热路径请这么写：
    ///   `if (MeritDebug.MasterEnabled) MeritDebug.Log("标签", string.Format(...));`
    /// 直接 `MeritDebug.Log("标签", string.Format(...))` 虽然也不会输出，
    /// 但参数字符串在调用前就已经拼好了 —— 那是浪费，热路径禁止。
    ///
    /// 【安全】读取设置包在 try/catch 里，读不到按"关闭"处理且不缓存，绝不因日志本身抛异常影响主流程。
    /// </summary>
    public static class MeritDebug
    {
        // ---------- 总开关读取（带缓存，避免热路径反复取值） ----------

        private static bool _cacheValid;
        private static bool _master;

        private static void Resolve()
        {
            if (_cacheValid) return;
            try
            {
                MeritModSettings s = MeritModSettings.Instance;
                if (s == null) return;   // 尚未就绪，下次再试（不缓存）
                _master = s.DebugLogMaster;
                _cacheValid = true;
            }
            catch
            {
                // 读取失败：保持默认（关闭），不缓存，下次调用再试
            }
        }

        /// <summary>设置变更后调用，让下次判定重新取值（MCM 改开关即时生效）。</summary>
        public static void InvalidateCache()
        {
            _cacheValid = false;
        }

        // ---------- 门控（供调用方在拼接字符串前短路） ----------

        /// <summary>
        /// 调试日志总开关（MCM 基础功能/开发者选项 →「调试日志总开关」）。
        /// 开启后本门面的所有调试输出才产生；关闭时零输出、零拼接。
        /// </summary>
        public static bool MasterEnabled
        {
            get { Resolve(); return _master; }
        }

        /// <summary>
        /// 输出调试日志（受总开关控制）
        /// </summary>
        public static void Log(string message)
        {
            if (!MasterEnabled) return;
            MeritModSubModule.LogTrace("[调试] " + message);
        }

        /// <summary>
        /// 输出带标签的调试日志（受总开关控制）
        /// </summary>
        public static void Log(string tag, string message)
        {
            if (!MasterEnabled) return;
            MeritModSubModule.LogTrace("[调试][" + tag + "] " + message);
        }

        /// <summary>
        /// ⭐ **永久级带标签日志**（`LogInfo` ⇒ 本 mod 文件 + **游戏运行日志 rgl**）。
        ///
        /// 【为什么把它放在调试门面里】调用点原来写的是 `MeritDebug.Log("某标签", ...)`，
        ///   现在只需把方法名换成 `LogPermanent` —— **参数形状完全一致**，改动面最小，
        ///   也不会出现"改完括号配错"这种事故。
        ///
        /// 【什么时候该用它】这条事件是"**排查时要靠它定位**"的事实（状态变化 / 判据结论 /
        ///   接管与让位 / 目标失效），而不是每帧刷屏的过程量。
        ///   ⚠️ 判据：**玩家只看 rgl 也能还原发生了什么** —— 做不到就是还留在调试级。
        ///
        /// 【 的教训】玩家发来 `logs.7z` 时，最关键的证据（菜单体检里 `村庄=(null)`、
        ///   升级成功、清剿锁定）**全都在只有调试级才写的 `MeritMod.log` 里**，
        ///   rgl 里一条都没有 ⇒ 排查者（包括我）白绕了一大圈。
        /// </summary>
        public static void LogPermanent(string tag, string message)
        {
            MeritModSubModule.LogInfo("[" + tag + "] " + message);
        }

        /// <summary>
        /// 输出当前数据状态快照（受总开关控制）
        /// </summary>
        public static void DumpState(string context)
        {
            if (MasterEnabled)
            {
                try
                {
                    MeritModSubModule.LogTrace("[调试][快照] " + context);
                    MeritModSubModule.LogTrace("  批次: " + MeritDataManager.Batches.Count +
                        "  老兵: " + MeritDataManager.Veterans.Count +
                        "(存活" + MeritDataManager.Veterans.Count(v => v.IsAlive) + ")" +
                        "  上次结算: " + MeritDataManager.LastSettlementDay +
                        "  当前天: " + MeritDataManager.GetCurrentDay());

                    // 按位置统计
                    var byLoc = MeritDataManager.Batches
                        .GroupBy(b => b.LocationId)
                        .Select(g => new { Loc = g.Key, Troops = g.Sum(b => b.Count), BatchCount = g.Count() });
                    foreach (var loc in byLoc)
                    {
                        MeritModSubModule.LogTrace("    [" + loc.Loc + "] " + loc.BatchCount + "批次, " + loc.Troops + "人");
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("DumpState异常", ex);
                }
            }
        }
    }
}
