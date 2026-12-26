using System;

namespace MeritMod.Core
{
    /// <summary>
    /// 兵种等阶（原生 `CharacterObject.Tier`）→ 分级击杀索引的换算。
    ///
    /// ⚠️⚠️ 为什么必须钳制（，反编译钉死）：
    ///   原生 `DefaultCharacterStatsModel.GetTier` 是
    ///   `IsHero ? 0 : Clamp(ceil((Level - 5) / 5), 0, MaxCharacterTier(=6))`
    ///   ⇒ **合法取值是 0..6**：英雄恒 0；`Level <= 5` 的杂兵（农民/民兵一类）也是 0。
    ///   直接写 `KillsByTier[tier - 1]` 会得到下标 -1 ⇒ `IndexOutOfRangeException`，
    ///   而它发生在 `MeritMissionBehavior.OnAgentRemoved` 的 catch 里 ⇒
    ///   **表现成"某些击杀莫名不计"**（静默失败，极难查）。
    ///
    /// ⚠️ 另注：项目里还有一套**自建**的"兵种等阶" `SquirePromotionService.GetTroopTier`
    ///   （沿 `UpgradeTargets` 反向递归的升级树深度，1..∞），与本类的原生 Tier **不是一回事**，
    ///   本类一律指**原生那套**。
    /// </summary>
    public static class MeritTier
    {
        /// <summary>分级档位数（T1..T6）</summary>
        public const int TierCount = 6;

        /// <summary>把原生 Tier 换算成分级索引（0..5）：`&lt;= 1` 归 T1、`&gt;= 6` 归 T6</summary>
        public static int ToIndex(int nativeTier)
        {
            if (nativeTier <= 1) return 0;
            if (nativeTier >= TierCount) return TierCount - 1;
            return nativeTier - 1;
        }

        /// <summary>索引 → 显示档位号（1..6）</summary>
        public static int ToTier(int index)
        {
            if (index < 0) return 1;
            if (index >= TierCount) return TierCount;
            return index + 1;
        }
    }

    /// <summary>
    /// 战功权重快照（从 MCM 读一次；异常/未就绪一律回退默认值，绝不抛、绝不静默）。
    ///
    /// ⚠️ `VeteranRecord.MeritScore` 会被**每帧路径**间接读到
    ///   （`PartyBase.get_PartySizeLimit` 的 Postfix → `GetSquireMerit` → 全表线性扫），
    ///   所以这里**不做缓存**：每次读几个属性比"缓存 + 失效"更便宜，也不会读到脏值。
    ///
    /// ⚠️⚠️ 改权重会**立刻重算全部历史档案**（`MeritScore` 是实时计算属性、不落盘）⇒
    ///   老兵分栏线（`IsVeteran` ≥1000）、侍从等阶（1000/3000/10000）、自由点数都会跟着变。
    /// </summary>
    public struct MeritWeights
    {
        public int ServiceDay;
        public int Battle;
        public int LordKill;
        public int FirstOverWall;
        public int BreakFormation;
        public int CaptureBanner;
        public int LeadKill;
        public int LeadBattle;
        public int CaptainBattle;
        public int CaptainKill;
        public float GlobalMultiplier;

        /// <summary>默认值（MCM 取不到时用；与 `MeritModSettings` 的默认值保持一致）</summary>
        public static MeritWeights Defaults()
        {
            return new MeritWeights
            {
                ServiceDay = 5,
                Battle = 5,
                LordKill = 10,
                FirstOverWall = 15,
                BreakFormation = 15,
                CaptureBanner = 10,
                // 领军/队长四项按维护者方案「不变」
                LeadKill = 1,
                LeadBattle = 3,
                CaptainBattle = 2,
                CaptainKill = 1,
                GlobalMultiplier = 1f
            };
        }

        public static MeritWeights Current
        {
            get
            {
                MeritWeights w = Defaults();
                try
                {
                    MeritModSettings s = MeritModSettings.Instance;
                    if (s == null) return w;

                    w.ServiceDay = s.MeritWeightServiceDay;
                    w.Battle = s.MeritWeightBattle;
                    w.LordKill = s.MeritWeightLordKill;
                    w.FirstOverWall = s.MeritWeightFirstOverWall;
                    w.BreakFormation = s.MeritWeightBreakFormation;
                    w.CaptureBanner = s.MeritWeightCaptureBanner;
                    w.GlobalMultiplier = s.MeritGlobalMultiplier;
                }
                catch (Exception ex)
                {
                    // 读设置失败不改变战功口径（继续用默认值），但**必须留痕且只留一次**
                    ReportWeightError(ex);
                }
                return w;
            }
        }

        /// <summary>陷阵阈值（单人单场击杀达到此数即记一次陷阵；一场战斗可多人获得）</summary>
        public static int BreakFormationThreshold
        {
            get
            {
                try
                {
                    MeritModSettings s = MeritModSettings.Instance;
                    if (s != null)
                    {
                        int t = s.MeritBreakFormationKillThreshold;
                        if (t < 1) t = 1;
                        if (t > 100) t = 100;
                        return t;
                    }
                }
                catch (Exception ex) { ReportWeightError(ex); }
                return 10;
            }
        }

        private static bool _weightErrorLogged;
        private static bool _scoreErrorLogged;

        /// <summary>读权重失败：只报一次（这条会在每帧路径上被调到，不能刷屏）</summary>
        internal static void ReportWeightError(Exception ex)
        {
            if (_weightErrorLogged) return;
            _weightErrorLogged = true;
            try
            {
                MeritModSubModule.LogError("战功权重读取失败 ⇒ 本局回退默认权重（本条只报一次）", ex);
            }
            catch { }
        }

        /// <summary>
        /// `MeritScore` 计算抛异常：只报一次。
        /// ⚠️ 战功是**死亡分配 / 遣散 / 升级 / 取回 / 等阶判定**的唯一排序键，
        ///   静默归零会让"低战功先死、先遣散"的逻辑错乱（老档案会被当炮灰优先清掉）。
        /// </summary>
        public static void ReportScoreError(Exception ex)
        {
            if (_scoreErrorLogged) return;
            _scoreErrorLogged = true;
            try
            {
                MeritModSubModule.LogError("战功(MeritScore)计算异常 ⇒ 该档案按 0 计（本条只报一次，请把日志发给助手）", ex);
            }
            catch { }
        }
    }
}
