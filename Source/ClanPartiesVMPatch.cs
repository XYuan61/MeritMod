using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面-部队页签“侍从部队”分类补丁：
    /// 1) RefreshPartiesList Postfix：把 LeaderHero 为侍从的部队项从原生 Parties 移到独立 SquireParties（复用同一item，保留原生选中/改首领/定位回调）；
    /// 2) ClanPartyItemVM.RefreshValues Postfix：用我方状态文本覆盖位置（跟随玩家部队 / 在XXX待命），不再显示“XXX附近”。
    ///
    /// ⚠️ ：附庸家族已从本页签**迁出**为顶层标签页（`ClanVassalPrefabExtensions` +
    ///   `ClanVassalsVM` + `ClanScreenVassalTabPatch`），本文件里原先的 `RefreshVassalList` 已随之删除。
    /// </summary>
    public static class ClanPartiesVMPatch
    {
        private static bool _applied = false;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                var refresh = AccessTools.Method(typeof(ClanPartiesVM), "RefreshPartiesList");
                if (refresh != null)
                    harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(ClanPartiesVMPatch), nameof(RefreshPartiesListPostfix)));

                var itemRefresh = AccessTools.Method(typeof(ClanPartyItemVM), "RefreshValues");
                if (itemRefresh != null)
                    harmony.Patch(itemRefresh, postfix: new HarmonyMethod(typeof(ClanPartiesVMPatch), nameof(ItemRefreshValuesPostfix)));
                MeritDebug.Log("家族部队界面", "ClanPartiesVMPatch 注册完成");
            }
            catch (Exception ex) { MeritModSubModule.LogError("ClanPartiesVMPatch注册失败", ex); }
        }

        private static void RefreshPartiesListPostfix(ClanPartiesVM __instance)
        {
            try
            {
                var squireList = ClanPartiesSquireMixin.SquirePartyLists.GetOrCreateValue(__instance);
                // 释放旧项，避免反复开关界面泄漏
                foreach (var old in squireList) { try { old.OnFinalize(); } catch { } }
                squireList.Clear();
                if (__instance.Parties == null) return;

                var moved = new System.Collections.Generic.List<ClanPartyItemVM>();
                foreach (ClanPartyItemVM item in __instance.Parties)
                {
                    MobileParty mp = item?.Party?.MobileParty;
                    if (mp != null && mp.LeaderHero != null && SquireManager.IsSquire(mp.LeaderHero))
                    {
                        moved.Add(item);
                    }
                }
                foreach (var item in moved)
                {
                    __instance.Parties.Remove(item);
                    squireList.Add(item);
                }
                // 刷新折叠头计数文本
                __instance.OnPropertyChanged("SquirePartiesText");
                __instance.OnPropertyChanged("SquireParties");
            }
            catch (Exception ex) { MeritDebug.Log("家族部队界面", "RefreshPartiesListPostfix异常: " + ex.Message); }
        }

        private static void ItemRefreshValuesPostfix(ClanPartyItemVM __instance)
        {
            try
            {
                MobileParty mp = __instance?.Party?.MobileParty;
                if (mp == null) return;
                // 位置文本：侍从用自定义文本
                string text = SquirePartyBrain.GetLocationText(mp);
                if (!string.IsNullOrEmpty(text)) __instance.PartyLocationText = text;

                var bag = ClanPartyItemSquireMixin.Bags.GetOrCreateValue(__instance);
                Hero leader = mp.LeaderHero;
                if (leader != null && SquireManager.IsSquire(leader))
                {
                    // 隐藏原生“进攻/防守/中立”行为下拉，改为我方只读状态文本
                    // （1.5 的 ClanPartyItemVM 已没有 IsPartyBehaviorEnabled 与行为下拉，无需处理）
#if !VERSION_1_5
                    __instance.IsPartyBehaviorEnabled = false;
#endif
                    SquireInfo info = SquireManager.GetSquireByHero(leader);
                    string state = SquirePartyBrain.GetStateShortText(info);
                    string recruit = (info != null && info.AutoRecruit) ? "开" : "关";
                    bag.Visible = true;
                    bag.Text = string.Format("状态：{0}    自动募兵：{1}", state, recruit);
                    // “召回部队”按钮只在真的有一支独立部队可召回时显示
                    bag.RecallVisible = SquireFollowBehavior.GetIndependentParty(info) != null;
                }
                else
                {
                    bag.Visible = false;
                    bag.Text = "";
                    bag.RecallVisible = false;
                }
                __instance.OnPropertyChanged("SquireStateVisible");
                __instance.OnPropertyChanged("SquireStateText");
                __instance.OnPropertyChanged("RecallButtonVisible");
            }
            catch (Exception ex) { MeritDebug.Log("家族部队界面", "ItemRefreshValuesPostfix异常: " + ex.Message); }
        }
    }
}