using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.Map.MapNotificationTypes;

namespace MeritMod.Core
{
    /// <summary>
    /// 【只读探针】地图通知的执行链（ 维护者报的「投票报错」）。
    ///
    /// 【现象】打开王国界面时日志抛：`Exception occurred inside invoke: ExecuteAction`
    ///   Target type = `KingdomVoteNotificationItemVM`，Inner = NullReferenceException。
    /// 【已排除】不是我们的补丁（全工作区搜过：没有任何 mod 碰这条链；日志里我们的
    ///   `ApplyByKingDecision` 拦截与 8 处附庸外交守卫全程零触发）。
    /// 【嫌疑点】原生 `KingdomVoteNotificationItemVM.OnInspect` 会调用
    ///   `NavigationHandler.OpenKingdom(data.Decision)`，而 `NavigationHandler` 是基类上
    ///   **只有被 `SetNavigationHandler` 设过才非 null** 的属性 ⇒ 没设过就是 NRE。
    ///
    /// 【本探针干什么】**只读**，把这条链上的关键状态打出来（谁在触发 / NavigationHandler 是否 null /
    ///   通知数据与决议是否还在未决列表里），一次复现就能定位到到底是哪个 null。
    ///   ⚠️ **绝不改变原生行为**（Prefix 只读、不返回 false、不吞异常）。
    /// ⚠️ 挂在原生 **VM 类型**上 ⇒ **绝不在模块加载期挂**（铁律）：改在 `OnGameStart` 里挂一次
    ///   （那时游戏已启动、类型肯定就绪），并用 `_tried` 守卫只挂一次。
    /// ⚠️ Prefix 全程 try-catch：探针自己出事也绝不影响原生。
    /// </summary>
    public static class VoteNotificationProbe
    {
        private const string Tag = "[探针·通知]";
        private static bool _tried;

        /// <summary>挂一次就够（由 `MeritModSubModule.OnGameStart` 调用）</summary>
        public static void TryApplyLazily(Harmony harmony)
        {
            if (_tried) return;
            _tried = true;
            try
            {
                if (harmony == null) return;
                MethodInfo mi = AccessTools.Method(typeof(MapNotificationItemBaseVM), "ExecuteAction", Type.EmptyTypes);
                if (mi == null)
                {
                    MeritModSubModule.LogInfo(Tag + " ⚠️ 找不到 MapNotificationItemBaseVM.ExecuteAction ⇒ 探针**未挂上**");
                    return;
                }
                harmony.Patch(mi, prefix: new HarmonyMethod(AccessTools.Method(typeof(VoteNotificationProbe), "Prefix")));
                MeritModSubModule.LogInfo(Tag + " 已挂载：MapNotificationItemBaseVM.ExecuteAction（只读探针，不改变任何行为）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("通知探针挂载失败", ex);
            }
        }

        private static void Prefix(MapNotificationItemBaseVM __instance)
        {
            try
            {
                if (__instance == null) return;

                string vmType = __instance.GetType().Name;
                string nav = __instance.NavigationHandler == null ? "**null**" : "有值";
                string data = __instance.Data == null ? "**null**" : __instance.Data.GetType().Name;
                string extra = "";

                // 只在"投票通知"上多打几行（避免刷屏：其它通知只打一行概要）
                if (vmType == "KingdomVoteNotificationItemVM")
                {
                    object decision = ReadField(__instance, "_decision");
                    object kingdomOfDecision = ReadField(__instance, "_kingdomOfDecision");

                    string cancelled = "?";
                    try
                    {
                        if (decision != null)
                        {
                            MethodInfo m = decision.GetType().GetMethod("ShouldBeCancelled", Type.EmptyTypes);
                            if (m != null) cancelled = (m.Invoke(decision, null) ?? "?").ToString();
                        }
                    }
                    catch (Exception e) { cancelled = "取用时异常:" + e.GetType().Name; }

                    string playerKingdom = "?";
                    try
                    {
                        if (Clan.PlayerClan == null) playerKingdom = "PlayerClan=null";
                        else if (Clan.PlayerClan.Kingdom == null) playerKingdom = "Kingdom=null";
                        else playerKingdom = Clan.PlayerClan.Kingdom.Name != null ? Clan.PlayerClan.Kingdom.Name.ToString() : "(无名)";
                    }
                    catch (Exception e) { playerKingdom = "取用时异常:" + e.GetType().Name; }

                    string inList = "?";
                    try
                    {
                        Kingdom k = kingdomOfDecision as Kingdom;
                        if (k == null && Clan.PlayerClan != null) k = Clan.PlayerClan.Kingdom;
                        if (k == null) inList = "拿不到王国";
                        else if (decision == null) inList = "决议=null";
                        else
                        {
                            KingdomDecision d = decision as KingdomDecision;
                            inList = k.UnresolvedDecisions.Any(x => ReferenceEquals(x, d)) ? "在未决列表" : "**不在未决列表**";
                        }
                    }
                    catch (Exception e) { inList = "取用时异常:" + e.GetType().Name; }

                    extra = string.Format(
                        "｜_decision={0}｜_kingdomOfDecision={1}｜ShouldBeCancelled={2}｜玩家王国={3}｜决议{4}",
                        decision == null ? "**null**" : decision.GetType().Name,
                        kingdomOfDecision == null ? "**null**" : "有值",
                        cancelled, playerKingdom, inList);
                }

                MeritModSubModule.LogInfo(string.Format(
                    "{0} ExecuteAction：VM={1}｜NavigationHandler={2}｜Data={3}{4}", Tag, vmType, nav, data, extra));
            }
            catch (Exception ex)
            {
                try { MeritModSubModule.LogError("通知探针 Prefix 异常", ex); } catch { }
            }
        }

        /// <summary>反射读私有字段（含基类链）——探针专用，失败一律返回 null</summary>
        private static object ReadField(object obj, string name)
        {
            try
            {
                Type t = obj.GetType();
                while (t != null)
                {
                    FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (f != null) return f.GetValue(obj);
                    t = t.BaseType;
                }
            }
            catch { }
            return null;
        }
    }
}
