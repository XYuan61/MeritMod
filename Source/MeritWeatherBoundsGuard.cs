using System;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 天气越界守卫（维护者授权新增；日期与真机记录见 更新日志.md 与 内部交接记录）。
    ///
    /// 【为什么需要】反编译 v1.3 / v1.4 / v1.5 三版一致：`DefaultMapWeatherModel.GetNodePositionForWeather`
    ///   把 `xIndex = (int)(pos.x / 节点宽)`、`yIndex = (int)(pos.y / 节点高)` **直接当数组下标**，
    ///   全程没有任何 clamp。随后 `GetWeatherEventInPosition` 用它索引
    ///   `_weatherDataCache[yIndex * Campaign.Current.DefaultWeatherNodeDimension + xIndex]`。
    ///   ⇒ 只要**任何一支部队**的 `Position` 越界、或是 NaN/∞、或地形尺寸瞬时为 0（除零 ⇒ 转 int 成
    ///   int.MinValue），并行行军 tick（`CampaignTickCacheDataStore.ParallelTickMovingParties →
    ///   MobileParty.IsBaseSpeedCacheInvalid → GetWeatherEffectOnTerrainForPosition`）就会抛
    ///   `IndexOutOfRangeException` 直接崩游戏。
    ///   真机两次同抛出处（日志见 `Modules\MeritMod\logs\MeritMod_crash.log` 与 `rgl_log_*.txt` 末行）。
    ///
    /// 【做法】给这个私有方法挂 Prefix：
    ///   · 下标在界内 ⇒ **原样放行**，行为与不装本守卫完全一致（零玩法改动）；
    ///   · 越界 / NaN / ∞ / 地形或维度无效 ⇒ 把下标夹到 [0, dimension-1]，`__result` 同步为夹后的节点坐标，
    ///     跳过原方法。该模型内部所有取天气节点下标的地方（天气事件 / 雨雪 /
    ///     UpdateWeatherForPosition 两处 / 大气链）都经它取下标，一处守卫全覆盖。
    ///   只夹「天气节点下标与 `__result`」，不改原坐标、**不移动任何部队、不改任何存档数据** ⇒ 无法回收的副作用为零。
    ///
    /// 【日志】只在真夹过时写一行（原始坐标 / 地形 / 维度 / 原始下标 / 线程 / 上层调用），
    ///   每场最多 5 行 + 1 行封顶提示，不随帧刷屏。这一行就是抓「哪支部队 Position 越界」的取证入口：
    ///   把 pos 与当时部队列表对照即可定位元凶。
    /// </summary>
    public static class MeritWeatherBoundsGuard
    {
        /// <summary>每场最多打印几行越界详情（之后只计数，避免并行 tick 刷屏）</summary>
        private const int MaxLogLines = 5;

        private static int _clampedCount;
        private static bool _applied;

        /// <summary>注册补丁；目标方法找不到时安全跳过（不阻断其它补丁）。</summary>
        public static void Apply(Harmony harmony)
        {
            try
            {
                // 每次开局（新战役 / 读档）都从这里过：越界计数按局清零，取证通道不会被上一局用光
                _clampedCount = 0;
                if (_applied)
                {
                    MeritModSubModule.LogInfo("天气越界守卫本次运行已挂载，跳过重复注册");
                    return;
                }

                MethodInfo target = AccessTools.Method(typeof(DefaultMapWeatherModel), "GetNodePositionForWeather");
                if (target == null)
                {
                    MeritModSubModule.LogWarn("天气越界守卫：未找到 DefaultMapWeatherModel.GetNodePositionForWeather，跳过（该版本可能改了方法名）");
                    return;
                }

                MethodInfo prefix = typeof(MeritWeatherBoundsGuard).GetMethod(
                    nameof(Prefix), BindingFlags.Static | BindingFlags.Public);
                if (prefix == null)
                {
                    MeritModSubModule.LogWarn("天气越界守卫：Prefix 方法缺失，跳过");
                    return;
                }

                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                _applied = true;

                // 机器核验：真的出现在 Harmony 已补丁列表里才算挂上（比只打一行字硬）
                bool mounted = false;
                try { mounted = harmony.GetPatchedMethods().Contains(target); } catch { }
                if (mounted)
                {
                    MeritModSubModule.LogInfo("天气越界守卫已挂载：DefaultMapWeatherModel.GetNodePositionForWeather（越界夹回 + 记录元凶坐标，界内零影响）");
                }
                else
                {
                    MeritModSubModule.LogWarn("天气越界守卫★未挂上★：DefaultMapWeatherModel.GetNodePositionForWeather 未出现在已补丁列表");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("天气越界守卫注册失败", ex);
            }
        }

        /// <summary>
        /// 目标签名：<c>private Vec2 GetNodePositionForWeather(Vec2 pos, out int xIndex, out int yIndex)</c>。
        /// 用 ref 接 out 参数、ref __result 接返回值；返回 false 表示跳过原方法。
        /// </summary>
        public static bool Prefix(Vec2 pos, ref int xIndex, ref int yIndex, ref Vec2 __result)
        {
            // 原方法在 MapSceneWrapper 不可用时就是返回 (0,0) + Vec2.Zero，这里保持同一结果
            xIndex = 0;
            yIndex = 0;
            __result = Vec2.Zero;

            try
            {
                Campaign campaign = Campaign.Current;
                if (campaign == null) return false;

                var scene = campaign.MapSceneWrapper;
                if (scene == null) return false;

                int dimension = campaign.DefaultWeatherNodeDimension;
                Vec2 terrain = scene.GetTerrainSize();

                // ① 地形或维度无效：原公式会除零 ⇒ Infinity ⇒ 转 int 成 int.MinValue 越界
                if (dimension <= 0 || !(terrain.X > 0f) || !(terrain.Y > 0f))
                {
                    LogClamp(pos, terrain, dimension, -1, -1, "地形/维度无效（除零风险）");
                    return false;
                }

                float nodeWidth = terrain.X / dimension;
                float nodeHeight = terrain.Y / dimension;
                if (!(nodeWidth > 0f) || !(nodeHeight > 0f))
                {
                    LogClamp(pos, terrain, dimension, -1, -1, "节点尺寸无效");
                    return false;
                }

                // ② NaN / ∞：参与比较恒 false，直接按 0 号节点处理
                if (!IsFinite(pos.x) || !IsFinite(pos.y))
                {
                    LogClamp(pos, terrain, dimension, -1, -1, "坐标非有限值（NaN/∞）");
                    return false;
                }

                int rawX = (int)(pos.x / nodeWidth);
                int rawY = (int)(pos.y / nodeHeight);

                // ③ 界内：原样放行（与原方法逐字节同路径，零行为差异）
                if (rawX >= 0 && rawX < dimension && rawY >= 0 && rawY < dimension)
                {
                    return true;
                }

                // ④ 越界：夹到最近节点，跳过原方法
                int clampedX = rawX < 0 ? 0 : (rawX >= dimension ? dimension - 1 : rawX);
                int clampedY = rawY < 0 ? 0 : (rawY >= dimension ? dimension - 1 : rawY);
                xIndex = clampedX;
                yIndex = clampedY;
                __result = new Vec2(clampedX * nodeWidth, clampedY * nodeHeight);
                LogClamp(pos, terrain, dimension, rawX, rawY, "坐标越界 → 夹到最近节点");
                return false;
            }
            catch (Exception ex)
            {
                // 守卫自己绝不许成为事故：异常时退化成 0 号节点，照旧让天气查询拿到合法下标
                xIndex = 0;
                yIndex = 0;
                __result = Vec2.Zero;
                try
                {
                    int n = System.Threading.Interlocked.Increment(ref _clampedCount);
                    if (n <= MaxLogLines)
                    {
                        MeritModSubModule.LogError("天气越界守卫自身异常（已退化为 0 号节点）", ex);
                    }
                }
                catch { }
                return false;
            }
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        /// <summary>越界取证：原始坐标 / 地形 / 维度 / 原始下标 / 线程 / 上层调用，最多 5 行。</summary>
        private static void LogClamp(Vec2 pos, Vec2 terrain, int dimension, int rawX, int rawY, string reason)
        {
            try
            {
                LogClampCore(pos, terrain, dimension, rawX, rawY, reason);
            }
            catch { }
        }

        private static void LogClampCore(Vec2 pos, Vec2 terrain, int dimension, int rawX, int rawY, string reason)
        {
            int n = System.Threading.Interlocked.Increment(ref _clampedCount);
            if (n > MaxLogLines)
            {
                if (n == MaxLogLines + 1)
                {
                    MeritModSubModule.LogWarn("天气越界守卫：本场详情已达 " + MaxLogLines + " 行上限，后续越界只计数不再打印");
                }
                return;
            }

            string caller = n <= 3 ? Callers() : "-";
            MeritModSubModule.LogWarn(string.Format(
                "天气越界守卫：{0}｜pos=({1:F2},{2:F2})｜地形=({3:F1},{4:F1})｜维度={5}｜原始下标=({6},{7})｜线程={8}｜调用={9}",
                reason, pos.x, pos.y, terrain.X, terrain.Y, dimension, rawX, rawY,
                System.Threading.Thread.CurrentThread.ManagedThreadId, caller));
        }

        /// <summary>抓 4 层调用方（跳过本类），用来区分是从天气事件 / 雨雪 / 大气链进来的。</summary>
        private static string Callers()
        {
            try
            {
                var stack = new System.Diagnostics.StackTrace(2, false);
                var sb = new StringBuilder();
                int written = 0;
                for (int i = 0; i < stack.FrameCount && written < 4; i++)
                {
                    MethodBase method = stack.GetFrame(i)?.GetMethod();
                    if (method == null || method.DeclaringType == null) continue;
                    if (method.DeclaringType == typeof(MeritWeatherBoundsGuard)) continue;
                    if (written > 0) sb.Append(" <- ");
                    sb.Append(method.DeclaringType.Name).Append('.').Append(method.Name);
                    written++;
                }
                return sb.Length > 0 ? sb.ToString() : "?";
            }
            catch
            {
                return "?";
            }
        }
    }
}
