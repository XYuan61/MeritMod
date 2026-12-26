using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【界面护栏】（⭐  新建，维护者要求「不要靠游戏自己的报错」的同一批治本动作）
    ///
    /// 【要解决什么】
    ///   本项目有 **287 个 `[DataSourceProperty]`**，它们几乎**全都没有 try/catch**。而原生的
    ///   `ViewModel.GetPropertyValue(name)`（`ViewModel.cs:451`）→ `Common.InvokeWithLog(...)`
    ///   （`Common.cs:263`）读到的是这段：
    ///     <code>
    ///     try { return methodInfo.Invoke(obj, args); }
    ///     catch (Exception e) { PrintDynamicInvokeDebugInfo(...); throw; }   // ⚠️ 打完再抛
    ///     </code>
    ///   ⇒ **原生只负责"打一行日志"，然后照抛**。于是**任意一个**绑定属性 getter 里抛一次
    ///   （数据半初始化、集合被并发改、读档中途英雄已销毁……），异常就会穿过 Gauntlet 的绑定刷新，
    ///   直接掀掉整个界面 —— 玩家看到的就是"打开家族界面崩溃"。
    ///
    /// 【本类做什么】
    ///   在 `Common.InvokeWithLog(MethodInfo, object, object[])` 上挂一个 **prefix**：
    ///     · 只对**本程序集（`MeritMod*` 命名空间）的 ViewModel** 生效，**原生 VM 一律原样放行**；
    ///     · 自家 VM 的 getter/setter/命令抛异常时 ⇒ 记一行带堆栈的日志 + **返回默认值**，
    ///       界面继续画（该字段显示空白/0），**不再连锁崩掉整块 UI**。
    ///
    /// 【为什么挂在 `InvokeWithLog` 而不是逐个 getter 加 try/catch】
    ///   287 处逐个加 ⇒ ① 巨量重复代码；② 以后新加的 getter 一定会漏；
    ///   而 `InvokeWithLog` 是**所有绑定读写的唯一漏斗**（`GetPropertyValue` / `SetPropertyValue` /
    ///   `ExecuteCommand` 全走它，v1.3.15 与 v1.4 同一份实现，已核对两侧反编译源码）⇒ 一处护栏，全覆盖。
    ///
    /// 【⚠️ 五条铁律】
    ///   1. **只护自家类型**：`obj.GetType().Namespace` 必须以 `MeritMod` 开头；原生 VM 绝不接管；
    ///   2. **护栏自身绝不抛**：本类任何一步出错就 `return true`（= 交还原生逻辑，行为与没装护栏完全一致）；
    ///   3. **失败不静默**：每次吞掉的异常都写日志（`[界面护栏]`），并按「类型+成员」去重计数，避免刷爆；
    ///   4. **不改返回值语义**：只返回该返回类型的默认值（引用 null / 值类型 0 / bool false）；
    ///   5. **只装一次**：模块级幂等，只在 `OnSubModuleLoad` 装。
    /// </summary>
    internal static class MeritViewModelGuard
    {
        /// <summary>
        /// 总开关（排查"是不是护栏把错误藏了"时置 false 即可复原原生行为；不改配置、不改键名）。
        /// ⚠️ 用 `static readonly` 而非 `const`，否则编译器会把相关分支判成不可达代码并报 CS0162。
        /// </summary>
        public static readonly bool Enabled = true;

        private const string LogTag = "界面护栏";
        private const string OurNamespacePrefix = "MeritMod";

        private static bool _installed;

        /// <summary>已经报过的「类型.成员」⇒ 报一次带完整堆栈，后续只累计次数</summary>
        private static readonly HashSet<string> _reported = new HashSet<string>();

        /// <summary>累计吞掉的异常次数（收尾日志用）</summary>
        private static int _swallowed;

        /// <summary>
        /// 安装护栏。⚠️ 必须在 `HarmonyInstance` 建好之后、且只在 `OnSubModuleLoad` 调一次。
        /// </summary>
        public static void Install(Harmony harmony)
        {
            if (!Enabled) return;
            if (_installed) return;
            if (harmony == null) return;
            _installed = true;

            MethodInfo target = null;
            try
            {
                // ⚠️ 按签名精确取重载：Common 里还有一个 `InvokeWithLog(this Delegate, ...)`（动态调用）
                //    和一个 `InvokeWithLog(this ConstructorInfo, ...)`，只钉住 `MethodInfo` 那个。
                target = AccessTools.Method(typeof(Common), "InvokeWithLog",
                    new Type[] { typeof(MethodInfo), typeof(object), typeof(object[]) });
            }
            catch (Exception ex)
            {
                // ⚠️  实测修正：这里原来用 `MeritDebug.Log`，而它受 MCM「调试日志总开关」门控 ——
                //    `OnSubModuleLoad` 阶段 `MeritModSettings.Instance` 还没就绪 ⇒ 门控判为关闭 ⇒
                //    **成败都静默**（真机日志里一条都没有，无法判断护栏到底装没装）。
                //    ⇒ 装载/挂载这类"必须留下到达证据"的行一律走**不受门控**的 `LogInfo` / `LogError`。
                MeritModSubModule.LogInfo("[界面护栏] 查找 Common.InvokeWithLog 失败（护栏未装，界面 getter 仍无保护）: " + ex.Message);
                return;
            }

            if (target == null)
            {
                MeritModSubModule.LogInfo("[界面护栏] ★失败★ 找不到 Common.InvokeWithLog(MethodInfo, object, object[])（护栏未装）");
                return;
            }

            try
            {
                // ⚠️ 手工 `Patch(...)` 而**不用** `[HarmonyPatch]` 特性：本项目 `OnSubModuleLoad` 里还会跑
                //    `HarmonyInstance.PatchAll(...)` —— 带特性的类会被自动扫到，再加上这里的显式安装
                //    就有"同一前缀被挂两次"的隐患（执行两遍、日志翻倍）。手工挂只有一条路径，确定。
                //
                // ⭐  补：同一个目标上再挂一个 **Finalizer**（见 Finalizer 的注释）——
                //    前缀只护自家 VM；Finalizer 负责「**不管谁的 VM 抛了，都要留下真栈**」。
                //    起因：真机 pid=26544 崩在 `PartyVM.ExecuteDone`（**原生 VM**，前缀按铁律放行），
                //    而首机会异常那一路又被"同类型配额"饿掉 ⇒ 崩溃日志里只剩外壳、没有真栈。
                harmony.Patch(target, prefix: new HarmonyMethod(
                    typeof(MeritViewModelGuard).GetMethod("Prefix",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)),
                    finalizer: new HarmonyMethod(
                    typeof(MeritViewModelGuard).GetMethod("Finalizer",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)));

                // ⭐ 判**结果**不判"函数走完了"：回查 Harmony 的已补丁表，确认它真的登记了这一个目标。
                bool landed = false;
                try
                {
                    foreach (MethodBase m in harmony.GetPatchedMethods())
                        if (m == target) { landed = true; break; }
                }
                catch { }

                if (landed)
                    MeritModSubModule.LogInfo("[界面护栏] 已挂上界面护栏：Common.InvokeWithLog（自检通过：Harmony 已登记；前缀只护 MeritMod 命名空间的 ViewModel，原生 VM 原样放行；Finalizer 负责给**任何**界面异常留真栈）");
                else
                    MeritModSubModule.LogError("[界面护栏] ★失败★ 补丁未生效：Harmony 已补丁表里查不到 Common.InvokeWithLog",
                        new InvalidOperationException("Common.InvokeWithLog 未出现在 GetPatchedMethods()"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[界面护栏] 挂载失败（界面 getter 仍无保护）", ex);
            }
        }

        /// <summary>把抛异常的返回值换成"该返回类型的默认值"</summary>
        internal static object DefaultOf(Type t)
        {
            try
            {
                if (t == null) return null;
                if (!t.IsValueType) return null;
                return Activator.CreateInstance(t);
            }
            catch { return null; }
        }

        /// <summary>是不是我们自己的 ViewModel（只有它们才由护栏接管）</summary>
        internal static bool IsOurType(Type t)
        {
            try
            {
                if (t == null) return false;
                string ns = t.Namespace;
                if (string.IsNullOrEmpty(ns)) return false;
                if (ns == OurNamespacePrefix) return true;
                return ns.Length > OurNamespacePrefix.Length
                    && ns.StartsWith(OurNamespacePrefix, StringComparison.Ordinal)
                    && ns[OurNamespacePrefix.Length] == '.';
            }
            catch { return false; }
        }

        /// <summary>记一次被吞掉的界面异常（同类只带一次完整堆栈，之后只计数）</summary>
        internal static void Report(Type ownerType, string memberName, Exception real)
        {
            try
            {
                _swallowed++;
                string key = (ownerType != null ? ownerType.Name : "?") + "." + (memberName ?? "?");
                if (_reported.Add(key))
                {
                    // 首次：带完整堆栈，便于一次定位
                    // ⚠️ ：改走**永久级**（`LogError` ⇒ 进 rgl + 带堆栈）。原来走 `MeritDebug.Log`
                    //    （调试级、受 MCM 门控）⇒ 维护者真机崩溃时"界面异常"这一类证据在 rgl 里一条都没有。
                    // ⚠️ `MeritModSubModule.LogError` **不解空**（内部直接读 `ex.Message`）⇒ 这里必须自己判空。
                    if (real != null)
                        MeritModSubModule.LogError(string.Format(
                            "[界面护栏] ★吞掉界面异常★ {0}（该字段按默认值显示，界面继续）", key), real);
                    else
                        MeritModSubModule.LogInfo(string.Format(
                            "[界面护栏] ★吞掉界面异常★ {0}（该字段按默认值显示，界面继续；异常对象为空）", key));
                }
                else if (_swallowed <= 50 || _swallowed % 100 == 0)
                {
                    // 重复：只报计数，避免每帧刷屏
                    MeritModSubModule.LogInfo(string.Format(
                        "[界面护栏] 界面异常累计 {0} 次（{1}；细节已在上方首次记录）", _swallowed, key));
                }
            }
            catch { }
        }

        /// <summary>
        /// Harmony **prefix**：`Common.InvokeWithLog(MethodInfo, object, object[])`。
        /// ⚠️ 返回 **false = 跳过原方法**（结果已由本方法给出）；返回 **true = 走原生逻辑**。
        /// ⚠️ 参数名必须与原名一致（`methodInfo` / `obj` / `args`），结果参数必须叫 `__result`。
        /// </summary>
        public static bool Prefix(MethodInfo methodInfo, object obj, object[] args, ref object __result)
        {
            try
            {
                if (methodInfo == null || obj == null) return true;                 // 原生/静态调用 ⇒ 放行
                Type owner = obj.GetType();
                if (!IsOurType(owner)) return true;                                 // 不是自家 VM ⇒ 放行

                try
                {
                    // ⚠️ 还原原方法的语义：`InvokeWithLog(this, null)` 传的是 **null** 参数数组
                    __result = args == null ? methodInfo.Invoke(obj, null) : methodInfo.Invoke(obj, args);
                    return false;
                }
                catch (Exception ex)
                {
                    // TargetInvocationException 只是反射的封装，真正的异常在 InnerException
                    Exception real = (ex is TargetInvocationException && ex.InnerException != null)
                        ? ex.InnerException : ex;
                    __result = DefaultOf(methodInfo.ReturnType);
                    Report(owner, methodInfo.Name, real);
                    return false;
                }
            }
            catch
            {
                // ⚠️ 护栏自身出错 ⇒ 交还原生，绝不改变原有行为
                return true;
            }
        }

        /// <summary>
        /// Harmony **finalizer**：`Common.InvokeWithLog(MethodInfo, object, object[])`。
        ///
        /// 【它解决什么】 真机崩溃（pid=26544）：`PartyVM.ExecuteDone` 里抛了 NRE ⇒ 原生
        ///   `InvokeWithLog` 只打一行 `Exception occurred inside invoke: ExecuteDone`（**没有栈**）就照抛
        ///   ⇒ 异常穿出 `ScreenManager.Update` ⇒ 游戏崩（dump 1.03 GB）。
        ///   而我们的首机会异常那一路当时被"同类型配额"饿掉了 ⇒ **崩溃日志里彻底没有真栈**。
        ///   ⇒ Finalizer 是**唯一 100% 会执行**的位置（原方法抛不抛都会跑），在这里把真实异常
        ///     （含 `InnerException` 全链）写进 `<Mod>\logs\<Mod>_crash.log`，**且不受任何配额限制**。
        ///
        /// 【⚠️ 四条铁律】
        ///   1. **不吞异常**：一律 `return __exception;` 原样抛回 —— 吞掉就是"藏 bug"（本项目明令禁止）；
        ///   2. **热路径第一句就是判空**：每次界面属性读都会经过这里，正常情况必须零成本返回；
        ///   3. **自身绝不抛**：任何一步失败都吞掉，绝不能因为记日志而改变游戏行为；
        ///   4. **限流在 CrashDiag 里**：唯一出口 `MeritModCrashDiag.WriteInterfaceException`（按"成员+类型"
        ///      去重：首次写完整栈，之后只在第 2 / 10 / 100 次写一行）。
        ///
        /// ⚠️ 参数名 `__exception` 是 Harmony 的保留名，别改。
        /// </summary>
        public static Exception Finalizer(Exception __exception, MethodInfo methodInfo, object obj)
        {
            // ① 正常返回（绝大多数情况）⇒ 立刻走人，别做任何事
            if (__exception == null) return null;

            // ② 有异常：先留证据，再原样抛回
            try
            {
                if (methodInfo != null)
                {
                    string ownerName = "(静态/无实例)";
                    try { if (obj != null) ownerName = obj.GetType().FullName; } catch { }

                    bool wroteFull = MeritModCrashDiag.WriteInterfaceException(
                        methodInfo.Name, ownerName, __exception);

                    // 只在"首次那条完整记录"时同步往运行日志（rgl）打一行 —— 重复的只进崩溃日志计数，避免刷爆 rgl
                    if (wroteFull)
                    {
                        Exception real = __exception;
                        int guard = 0;
                        while (real is TargetInvocationException && real.InnerException != null && guard++ < 8)
                            real = real.InnerException;
                        MeritModSubModule.LogError(string.Format(
                            "[界面异常] ★{0} 在 {1} 里抛了异常（{2}: {3}）⇒ 已原样抛回（界面可能被打断、游戏可能崩）；完整栈见 logs\\{4}_crash.log",
                            methodInfo.Name, ownerName, real.GetType().Name, real.Message,
                            MeritModCrashDiag.ModuleIdText),
                            real);
                    }
                }
            }
            catch { }

            // ③ ⚠️ 原样抛回：护栏只负责留证据，绝不替原生吞异常
            return __exception;
        }
    }
}
