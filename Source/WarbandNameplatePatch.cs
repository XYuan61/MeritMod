using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using SandBox.ViewModelCollection;
using SandBox.ViewModelCollection.Map.Tracker;
using SandBox.ViewModelCollection.Nameplate;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.Map.Tracker;

namespace MeritMod.Core
{
    /// <summary>
    /// 战团大地图名牌补丁（v1.3 / v1.4 / v1.5 签名一致，延迟到 OnGameStart 挂载）：
    /// - 战团队长显示军团样式旗帜框、战团番号与全团健康总兵力；
    /// - 战团队员复刻原生军团附着成员机制（_isInArmyBind=true, _isVisibleOnMapBind=false），
    ///   大地图仅保留 3D 部队与三角形队列，隐藏旗帜、名字与零散人数牌；
    /// - 退出战团、队长离队或加入原生军团时恢复原生显示。
    /// </summary>
    public static class WarbandNameplatePatch
    {
        private static bool _applied;
        private static bool _loggedRuntimeErr;

        private sealed class TagState
        {
            public bool WasWarbandLeader;
            public bool WasWarbandMember;
        }

        private static readonly ConditionalWeakTable<PartyNameplateVM, TagState> _states
            = new ConditionalWeakTable<PartyNameplateVM, TagState>();
        private static readonly Regex _warbandTagRx = new Regex("(?: \\[\\d+队\\])+$", RegexOptions.Compiled);

        private static FieldInfo _fIsArmyBind;
        private static FieldInfo _fIsInArmyBind;
        private static FieldInfo _fIsVisibleOnMapBind;
        private static FieldInfo _fIsShipBannerVisibleBind;
        private static FieldInfo _fCountBind;
        private static FieldInfo _fFullNameBind;
        private static FieldInfo _fExtraInfoBind;
        private static FieldInfo _fFactionColorBind;

        private static FieldInfo _fTrackerNameBind;
        private static FieldInfo _fTrackerIsVisibleBind;

        private static void InitFields()
        {
            var t = typeof(PartyNameplateVM);
            _fIsArmyBind = AccessTools.Field(t, "_isArmyBind");
            _fIsInArmyBind = AccessTools.Field(t, "_isInArmyBind");
            _fIsVisibleOnMapBind = AccessTools.Field(t, "_isVisibleOnMapBind");
            _fIsShipBannerVisibleBind = AccessTools.Field(t, "_isShipBannerVisibleBind");
            _fCountBind = AccessTools.Field(t, "_countBind");
            _fFullNameBind = AccessTools.Field(t, "_fullNameBind");
            _fExtraInfoBind = AccessTools.Field(t, "_extraInfoTextBind");
            _fFactionColorBind = AccessTools.Field(t, "_factionColorBind");

            // 这两个字段声明在基类 MapTrackerItemVM（派生类没有自己的同名字段）
            var tBase = typeof(MapTrackerItemVM);
            _fTrackerNameBind = AccessTools.Field(tBase, "_nameBind");
            _fTrackerIsVisibleBind = AccessTools.Field(tBase, "_isVisibleOnMapBind");
        }

        private static void SetBool(FieldInfo f, object inst, bool val) { if (f != null) f.SetValue(inst, val); }
        private static void SetStr(FieldInfo f, object inst, string val) { if (f != null) f.SetValue(inst, val); }
        private static string GetStr(FieldInfo f, object inst) { return f != null ? (f.GetValue(inst) as string) : null; }

        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null) return;
            try
            {
                InitFields();
                var t = typeof(PartyNameplateVM);
                var mDet = AccessTools.Method(t, "DetermineIsVisibleOnMap");
                var mDyn = AccessTools.Method(t, "RefreshDynamicProperties");
                var mBind = AccessTools.Method(t, "RefreshBinding");

                if (mDet != null)
                {
                    harmony.Patch(mDet, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(DetermineIsVisibleOnMapPostfix))));
                }
                if (mDyn != null)
                {
                    harmony.Patch(mDyn, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(RefreshDynamicPropertiesPostfix))));
                }
                if (mBind != null)
                {
                    harmony.Patch(mBind, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(RefreshBindingPostfix))));
                }
                var tt = typeof(MapMobilePartyTrackItemVM);
                var mTrkVis = AccessTools.Method(tt, "IsVisibleOnMap");
                var mTrkType = AccessTools.Method(tt, "GetTrackerType");
                // ⚠️ RefreshBinding 声明在**基类** MapTrackerItemVM（派生类只实现 OnRefreshBinding）⇒
                //   必须挂基类那个；挂派生类型上 Harmony 会拒绝（"only patch implemented methods"）。
                var mTrkBind = AccessTools.Method(typeof(MapTrackerItemVM), "RefreshBinding");

                // ⚠️ 不挂 OnUpdateProperties：它是 sealed override（声明在 MapTrackerItemVM<T> 基类），
                //   Harmony 会拒绝 patch 派生类型并抛 ArgumentException，一次 PATCH 失败会中断整个 Apply
                //   ⇒ TrkBind 也跟着挂不上（日志实证：一次 PATCH 失败会中断整个 Apply）。
                //   而它的效果（把队长追踪旗帜名改成战团名）RefreshBinding 已经完整覆盖，所以直接不挂。
                if (mTrkVis != null)
                {
                    harmony.Patch(mTrkVis, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(TrackerIsVisiblePostfix))));
                }
                if (mTrkType != null)
                {
                    harmony.Patch(mTrkType, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(WarbandNameplatePatch), nameof(TrackerTypePostfix))));
                }
                if (mTrkBind != null)
                {
                    try
                    {
                        harmony.Patch(mTrkBind, postfix: new HarmonyMethod(
                            AccessTools.Method(typeof(WarbandNameplatePatch), nameof(TrackerRefreshBindingPostfix))));
                    }
                    catch (Exception tex)
                    {
                        MeritModSubModule.LogError("[战团名牌] TrkBind 挂载失败（队员隐藏与队长类型仍生效）", tex);
                    }
                }

                _applied = true;
                MeritModSubModule.LogInfo(string.Format(
                    "[战团名牌] 补丁已挂载：Det={0} Dyn={1} Bind={2} TrkVis={3} TrkType={4} TrkBind={5}｜字段 Vis={6} InArmy={7} Army={8}",
                    mDet != null, mDyn != null, mBind != null, mTrkVis != null, mTrkType != null, mTrkBind != null,
                    _fIsVisibleOnMapBind != null, _fIsInArmyBind != null, _fIsArmyBind != null));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("WarbandNameplatePatch.Apply异常", ex);
            }
        }

        private static string StripTag(string extra)
        {
            if (string.IsNullOrEmpty(extra)) return "";
            return _warbandTagRx.Replace(extra, "");
        }

        private static void LogOnce(string where, Exception ex)
        {
            if (_loggedRuntimeErr) return;
            _loggedRuntimeErr = true;
            MeritModSubModule.LogError("WarbandNameplatePatch." + where + "异常（仅报一次）", ex);
        }

        public static void DetermineIsVisibleOnMapPostfix(PartyNameplateVM __instance)
        {
            try
            {
                if (__instance == null) return;
                MobileParty party = __instance.Party;
                if (party == null || party.Army != null) return;
                string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
                WarbandManager.WarbandNameplateSnapshot snap = null;
                if (!string.IsNullOrEmpty(leaderId) && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap) && !snap.IsLeader)
                {
                    SetBool(_fIsVisibleOnMapBind, __instance, false);
                    SetBool(_fIsShipBannerVisibleBind, __instance, false);
                }
            }
            catch (Exception ex) { LogOnce("DetermineIsVisibleOnMap", ex); }
        }

        public static void RefreshDynamicPropertiesPostfix(PartyNameplateVM __instance, bool forceUpdate)
        {
            try
            {
                if (__instance == null) return;
                MobileParty party = __instance.Party;
                if (party == null) return;

                var st = _states.GetOrCreateValue(__instance);
                if (party.Army != null)
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int armyHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        SetStr(_fCountBind, __instance, party.IsInfoHidden ? "?" : armyHealthy.ToString());
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                    }
                    st.WasWarbandMember = false;
                    return;
                }

                string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
                WarbandManager.WarbandNameplateSnapshot snap = null;
                bool hasSnap = !string.IsNullOrEmpty(leaderId)
                    && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap);

                if (hasSnap && snap.IsLeader)
                {
                    st.WasWarbandLeader = true;
                    st.WasWarbandMember = false;
                    SetBool(_fIsInArmyBind, __instance, false);
                    SetBool(_fIsArmyBind, __instance, true);
                    if (!string.IsNullOrEmpty(PartyNameplateVM.PositiveArmyIndicator))
                        SetStr(_fFactionColorBind, __instance, PartyNameplateVM.PositiveArmyIndicator);

                    SetStr(_fCountBind, __instance, party.IsInfoHidden ? "?" : snap.HealthyTotal.ToString());
                    SetStr(_fFullNameBind, __instance, snap.WarbandName);

                    string cleanExtra = StripTag(GetStr(_fExtraInfoBind, __instance));
                    SetStr(_fExtraInfoBind, __instance, snap.ActiveParties > 1
                        ? (cleanExtra + string.Format(" [{0}队]", snap.ActiveParties))
                        : cleanExtra);
                }
                else if (hasSnap && !snap.IsLeader)
                {
                    st.WasWarbandMember = true;
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        SetBool(_fIsArmyBind, __instance, false);
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                    }
                    SetBool(_fIsInArmyBind, __instance, true);
                    SetBool(_fIsVisibleOnMapBind, __instance, false);
                    SetBool(_fIsShipBannerVisibleBind, __instance, false);
                }
                else
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        SetBool(_fIsArmyBind, __instance, false);
                        if (!string.IsNullOrEmpty(PartyNameplateVM.PositiveIndicator))
                            SetStr(_fFactionColorBind, __instance, PartyNameplateVM.PositiveIndicator);
                        int selfHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        SetStr(_fCountBind, __instance, party.IsInfoHidden ? "?" : selfHealthy.ToString());
                        SetStr(_fFullNameBind, __instance, party.LeaderHero != null && party.LeaderHero.Name != null
                            ? party.LeaderHero.Name.ToString()
                            : (party.Name != null ? party.Name.ToString() : ""));
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                        SetBool(_fIsInArmyBind, __instance, false);
                        __instance.DetermineIsVisibleOnMap();
                    }
                }
            }
            catch (Exception ex) { LogOnce("RefreshDynamicProperties", ex); }
        }

        public static void RefreshBindingPostfix(PartyNameplateVM __instance)
        {
            try
            {
                if (__instance == null) return;
                MobileParty party = __instance.Party;
                if (party == null) return;

                var st = _states.GetOrCreateValue(__instance);
                if (party.Army != null)
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int armyHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        string cntStr = party.IsInfoHidden ? "?" : armyHealthy.ToString();
                        string cleanExtra = StripTag(__instance.ExtraInfoText);
                        SetStr(_fCountBind, __instance, cntStr);
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                        __instance.Count = cntStr;
                        __instance.ExtraInfoText = cleanExtra;
                    }
                    st.WasWarbandMember = false;
                    return;
                }

                string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
                WarbandManager.WarbandNameplateSnapshot snap = null;
                bool hasSnap = !string.IsNullOrEmpty(leaderId)
                    && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap);

                if (hasSnap && snap.IsLeader)
                {
                    st.WasWarbandLeader = true;
                    st.WasWarbandMember = false;
                    SetBool(_fIsInArmyBind, __instance, false);
                    __instance.IsInArmy = false;
                    __instance.IsArmy = true;
                    __instance.Count = party.IsInfoHidden ? "?" : snap.HealthyTotal.ToString();
                    __instance.FullName = snap.WarbandName;
                    string cleanExtra = StripTag(__instance.ExtraInfoText);
                    __instance.ExtraInfoText = snap.ActiveParties > 1
                        ? (cleanExtra + string.Format(" [{0}队]", snap.ActiveParties))
                        : cleanExtra;
                }
                else if (hasSnap && !snap.IsLeader)
                {
                    st.WasWarbandMember = true;
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        SetBool(_fIsArmyBind, __instance, false);
                        __instance.IsArmy = false;
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                        __instance.ExtraInfoText = StripTag(__instance.ExtraInfoText);
                    }
                    SetBool(_fIsInArmyBind, __instance, true);
                    SetBool(_fIsVisibleOnMapBind, __instance, false);
                    SetBool(_fIsShipBannerVisibleBind, __instance, false);
                    __instance.IsInArmy = true;
                    __instance.IsVisibleOnMap = false;
                }
                else
                {
                    if (st.WasWarbandLeader)
                    {
                        st.WasWarbandLeader = false;
                        int selfHealthy = SandBoxUIHelper.GetPartyHealthyCount(party);
                        string cntStr = party.IsInfoHidden ? "?" : selfHealthy.ToString();
                        string origName = party.LeaderHero != null && party.LeaderHero.Name != null
                            ? party.LeaderHero.Name.ToString()
                            : (party.Name != null ? party.Name.ToString() : "");
                        string cleanExtra = StripTag(__instance.ExtraInfoText);
                        SetBool(_fIsArmyBind, __instance, false);
                        SetStr(_fCountBind, __instance, cntStr);
                        SetStr(_fFullNameBind, __instance, origName);
                        SetStr(_fExtraInfoBind, __instance, StripTag(GetStr(_fExtraInfoBind, __instance)));
                        __instance.IsArmy = false;
                        __instance.Count = cntStr;
                        __instance.FullName = origName;
                        __instance.ExtraInfoText = cleanExtra;
                    }
                    if (st.WasWarbandMember)
                    {
                        st.WasWarbandMember = false;
                        SetBool(_fIsInArmyBind, __instance, false);
                        __instance.IsInArmy = false;
                        __instance.DetermineIsVisibleOnMap();
                        object visObj = _fIsVisibleOnMapBind != null ? _fIsVisibleOnMapBind.GetValue(__instance) : null;
                        if (visObj is bool vb) __instance.IsVisibleOnMap = vb;
                    }
                }
            }
            catch (Exception ex) { LogOnce("RefreshBinding", ex); }
        }

        // ── MapTrackers（中远景追踪大旗帜与竖排部队名称）补丁：复刻原生 AttachedTo 隐藏队员、队长显示战团旗帜 ──

        private static bool TryGetTrackerSnapshot(MapMobilePartyTrackItemVM item, out WarbandManager.WarbandNameplateSnapshot snap)
        {
            snap = null;
            if (item == null) return false;
            MobileParty party = item.TrackedObject;
            if (party == null || party.Army != null) return false;
            string leaderId = party.LeaderHero != null ? party.LeaderHero.StringId : null;
            return !string.IsNullOrEmpty(leaderId) && WarbandManager.TryGetNameplateSnapshot(leaderId, out snap);
        }

        public static void TrackerIsVisiblePostfix(MapMobilePartyTrackItemVM __instance, ref bool __result)
        {
            try
            {
                WarbandManager.WarbandNameplateSnapshot snap;
                if (TryGetTrackerSnapshot(__instance, out snap) && !snap.IsLeader)
                    __result = false;
            }
            catch (Exception ex) { LogOnce("TrackerIsVisible", ex); }
        }

        public static void TrackerTypePostfix(MapMobilePartyTrackItemVM __instance, ref string __result)
        {
            try
            {
                WarbandManager.WarbandNameplateSnapshot snap;
                if (TryGetTrackerSnapshot(__instance, out snap) && snap.IsLeader)
                    __result = "Army";
            }
            catch (Exception ex) { LogOnce("TrackerType", ex); }
        }

        /// <summary>
        /// 挂在基类 <c>MapTrackerItemVM.RefreshBinding</c> 上 ⇒ 所有追踪项都会进来，
        /// 先按类型早退（只处理部队追踪项），其余类型零开销。
        /// </summary>
        public static void TrackerRefreshBindingPostfix(MapTrackerItemVM __instance)
        {
            try
            {
                MapMobilePartyTrackItemVM item = __instance as MapMobilePartyTrackItemVM;
                if (item == null) return;
                WarbandManager.WarbandNameplateSnapshot snap;
                if (!TryGetTrackerSnapshot(item, out snap)) return;
                if (snap.IsLeader)
                {
                    string lbl = snap.ActiveParties > 1
                        ? string.Format("{0} ({1}人·{2}队)", snap.WarbandName, snap.HealthyTotal, snap.ActiveParties)
                        : snap.WarbandName;
                    SetStr(_fTrackerNameBind, item, lbl);
                    item.Name = lbl;
                    item.TrackerType = "Army";
                }
                else
                {
                    SetBool(_fTrackerIsVisibleBind, item, false);
                    item.IsEnabled = false;
                }
            }
            catch (Exception ex) { LogOnce("TrackerRefreshBinding", ex); }
        }
    }
}
