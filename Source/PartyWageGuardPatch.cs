using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace MeritMod.Core
{
    /// <summary>
    /// 军饷模型兜底：原生 DefaultPartyWageModel.GetTotalWage 遍历部队名册时，若某条目的角色 / 文化等引用为空，
    /// 会抛 NullReferenceException；MeritPartyWageModel 的「上家异常回落原生」会再次调用同一个 Default 实现而二次抛出，
    /// 读档后家族财务全量重算就会直接让游戏退出。这里给 Default.GetTotalWage 挂 Finalizer：
    /// 只在原方法抛异常时记录队伍与名册摘要，并用带空值检查的保守工资计算替代结果，正常路径完全不变。
    /// </summary>
    public static class PartyWageGuardPatch
    {
        private static bool _applied;
        private static readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null) return;
            try
            {
                System.Reflection.MethodInfo target = AccessTools.Method(
                    typeof(DefaultPartyWageModel), "GetTotalWage",
                    new Type[] { typeof(MobileParty), typeof(TroopRoster), typeof(bool) });
                if (target == null)
                {
                    MeritDebug.Log("稳定性", "找不到 DefaultPartyWageModel.GetTotalWage（军饷兜底未挂）");
                    return;
                }
                harmony.Patch(target, finalizer: new HarmonyMethod(typeof(PartyWageGuardPatch), nameof(GetTotalWageFinalizer)));
                _applied = true;
                MeritDebug.Log("稳定性", "军饷兜底已挂：DefaultPartyWageModel.GetTotalWage Finalizer");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("军饷兜底补丁注册失败", ex);
            }
        }

        private static Exception GetTotalWageFinalizer(Exception __exception, MobileParty mobileParty, TroopRoster troopRoster, bool includeDescriptions, ref ExplainedNumber __result)
        {
            if (__exception == null) return null;
            try
            {
                string pid = mobileParty != null ? (mobileParty.StringId ?? "?") : "null";
                if (_logged.Add(pid))
                {
                    int rosterCount = -1;
                    try { rosterCount = troopRoster != null ? troopRoster.Count : -1; } catch { }
                    MeritModSubModule.LogError(string.Format(
                        "DefaultPartyWageModel.GetTotalWage 空引用（已拦截，队伍={0}，LeaderHero={1}，名册条目={2}）：{3}",
                        pid,
                        mobileParty != null && mobileParty.LeaderHero != null ? (mobileParty.LeaderHero.StringId ?? "?") : "null",
                        rosterCount, __exception.GetType().Name + ": " + __exception.Message), __exception);
                }
            }
            catch { }
            try { __result = SafeFallbackWage(troopRoster, includeDescriptions); }
            catch { __result = new ExplainedNumber(0f, includeDescriptions); }
            return null;
        }

        /// <summary>带空值检查的保守工资：逐条跳过坏角色，只累计可读的 TroopWage × 人数（不应用 perk/文化修正）。</summary>
        private static ExplainedNumber SafeFallbackWage(TroopRoster troopRoster, bool includeDescriptions)
        {
            int total = 0;
            if (troopRoster != null)
            {
                int count = 0;
                try { count = troopRoster.Count; } catch { count = 0; }
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        TroopRosterElement e = troopRoster.GetElementCopyAtIndex(i);
                        CharacterObject c = e.Character;
                        if (c == null) continue;
                        int wage = c.TroopWage;
                        int n = e.Number;
                        if (n < 0) n = 0;
                        if (wage > 0) total += wage * n;
                    }
                    catch { }
                }
            }
            if (total < 0) total = 0;
            return new ExplainedNumber(total, includeDescriptions);
        }
    }
}
