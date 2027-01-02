using System.Diagnostics;
using System.Threading;

namespace MeritMod.Retainer
{
    /// <summary>可选的性能计时开关：默认关闭（仅多一次静态 bool 判断）；打开后统计亲兵热路径的调用次数与 Stopwatch ticks，不改变业务结果。供压力探针读取。</summary>
    public static class RetainerPerfProbe
    {
        public static volatile bool Enabled;
        private static long _skillTicks, _skillCalls;
        private static long _growthTicks, _growthCalls;
        private static long _simGrowthTicks, _simGrowthCalls;

        public static void Reset()
        {
            Interlocked.Exchange(ref _skillTicks, 0L); Interlocked.Exchange(ref _skillCalls, 0L);
            Interlocked.Exchange(ref _growthTicks, 0L); Interlocked.Exchange(ref _growthCalls, 0L);
            Interlocked.Exchange(ref _simGrowthTicks, 0L); Interlocked.Exchange(ref _simGrowthCalls, 0L);
            Enabled = true;
        }

        public static void Stop() { Enabled = false; }

        public static void RecordSkill(long startTicks)
        {
            Interlocked.Increment(ref _skillCalls);
            Interlocked.Add(ref _skillTicks, Stopwatch.GetTimestamp() - startTicks);
        }

        public static void RecordGrowth(long startTicks)
        {
            Interlocked.Increment(ref _growthCalls);
            Interlocked.Add(ref _growthTicks, Stopwatch.GetTimestamp() - startTicks);
        }

        public static void RecordSimGrowth(long startTicks)
        {
            Interlocked.Increment(ref _simGrowthCalls);
            Interlocked.Add(ref _simGrowthTicks, Stopwatch.GetTimestamp() - startTicks);
        }

        public static long SkillTicks { get { return Interlocked.Read(ref _skillTicks); } }
        public static long SkillCalls { get { return Interlocked.Read(ref _skillCalls); } }
        public static long GrowthTicks { get { return Interlocked.Read(ref _growthTicks); } }
        public static long GrowthCalls { get { return Interlocked.Read(ref _growthCalls); } }
        public static long SimGrowthTicks { get { return Interlocked.Read(ref _simGrowthTicks); } }
        public static long SimGrowthCalls { get { return Interlocked.Read(ref _simGrowthCalls); } }
    }
}
