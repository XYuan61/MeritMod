using System;
using HarmonyLib;
using SandBox.ViewModelCollection.Nameplate;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附 · 大地图号牌刷新】（ 晚·十二 维护者真机反馈后的 UI 修复）
    ///
    /// 【维护者原话】「这次触发占领后，大地图号牌没刷新，目前是标红敌对关系，不过功能是正常的，属于 ui 问题。」
    ///
    /// 【根因（反编译 v1.4 逐行核对，不是推测）】
    ///   · 号牌**红色敌对**由 `SettlementNameplateVM._bindRelation` 决定（`RelationType.Enemy = 2`）。
    ///   · `_bindRelation` **只在事件里重算**，⛔ 不随时间自检：
    ///       `SettlementNameplatesVM` 的构造函数只订了 9 个事件 —— `WarDeclared` / `MakePeace` /
    ///       `OnClanChangedKingdomEvent` / `OnSettlementOwnerChangedEvent` / 攻城起止 / 叛乱 / 同盟起止
    ///       （`SettlementNameplatesVM.cs:103-112`）；另加"新建号牌时算一次"（`:291`）。
    ///   · 而**占领刻意不调** `ChangeOwnerOfSettlementAction`（`村庄主权.md` §2 铁律：对村无效且派假事件，
    ///     原生 168 处监听）⇒ **没有任何事件通知号牌重算** ⇒ 红标永远停在占领前那一帧算出的 `Enemy`。
    ///   · 对照：**颜色 / 旗帜**走 `RefreshDynamicProperties`，里面自带
    ///     `_bindIsVisibleOnMap && _currentFaction != Settlement.MapFaction` 的每帧自检（`:471`）
    ///     ⇒ 补丁一改 `Village.get_MapFaction` 它自己就会变。**卡住的只有关系色**，与维护者的观察完全一致。
    ///
    /// 【做法：只做一次"让原生自己重算"的动作，零数据写入、零红标豁免】
    ///   拿 `SettlementNameplatesVM` 实例 ⇒ 调原生 `RefreshRelationStatus()`（重算真实关系）
    ///   + `RefreshDynamicProperties(forceUpdate: true)`（强制重算颜色/旗帜，视野外也刷）
    ///   + `RefreshBindValues()`（把缓存写进绑定，`Relation` 立刻可读 ⇒ 判据当场可查）。
    ///   ⛔ 不伪造 `SettlementOwnerChangedEvent`；⛔ 不改 `Settlement.MapFaction`（那由主权补丁负责，已生效）；
    ///   ⛔ 不在每帧热方法上挂补丁（`UpdateNameplateMT` / `Update` 一个都没碰）。
    ///
    /// 【为什么需要 `_pending`】
    ///   号牌视图 `SettlementNameplatesVM` 随地图屏幕创建，**读档时很可能晚于 `VillageDomainManager.Arm()`**
    ///   ⇒ 那一刻拿不到实例。记一个脏标记，等 `Initialize` 的 Postfix（实例刚建好、`_allNameplates` 已填满）
    ///   进来时补刷一次，保证"读档后进地图也不会是红的"。
    ///
    /// ⚠️ 只刷**我们改过的东西**：`Refresh` 只针对这一座村；`RefreshAll` 只在读档/新局后跑一次（原生 `OnResume`
    ///   同样会全量 `RefreshDynamicPropertiesOfNameplates(true)`，代价同级）。
    /// </summary>
    internal static class VillageNameplateRefresh
    {
        /// <summary>当前地图屏幕的号牌数据源（`GauntletMapSettlementNameplateView` 的 private `_dataSource`，
        /// 我们不反射它内部字段，改为在自己的 Postfix 里收这个实例 ⇒ 不依赖原生私有字段名）。</summary>
        private static SettlementNameplatesVM _vm;

        /// <summary>VM 不在时记下的"待刷"标记（离开地图又回来、读档顺序颠倒都会用到）。</summary>
        private static bool _pending;

        /// <summary>号牌视图刚初始化（`SettlementNameplatesVM.Initialize` 之后）：收下实例，并补刷待刷项。</summary>
        public static void Bind(SettlementNameplatesVM vm)
        {
            try
            {
                if (vm == null) return;
                _vm = vm;
                if (_pending)
                {
                    _pending = false;
                    RefreshAll("号牌视图创建后补刷");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：号牌视图接管异常", ex);
            }
        }

        /// <summary>号牌视图销毁：松开引用（避免离开地图后还指着一个已 `OnFinalize` 的空壳）。</summary>
        public static void Unbind(SettlementNameplatesVM vm)
        {
            if (ReferenceEquals(_vm, vm)) _vm = null;
        }

        /// <summary>
        /// ⭐ **精确刷一座村的号牌**（占领 / 解除归附 / 读档校正都走它）。
        /// 找不到这个村的号牌（比如村子当时不在可见列表里）⇒ 降级全量刷，判据仍可查。
        /// </summary>
        public static void Refresh(Settlement s, string reason)
        {
            try
            {
                if (s == null) return;
                SettlementNameplatesVM vm = _vm;
                if (vm == null)
                {
                    _pending = true;
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 号牌视图未就绪 ⇒ 记为待刷（下次进入大地图时补刷）：{0}｜原因={1}",
                        SafeName(s), reason ?? "?"));
                    return;
                }

                SettlementNameplateVM np = null;
                try { np = vm.GetNameplateOfSettlement(s); } catch { np = null; }

                if (np != null)
                {
                    np.RefreshRelationStatus();                 // 关系色：重算真实敌对/同阵营/同盟
                    np.RefreshDynamicProperties(true);          // 名字色 + 旗帜：强制刷（视野外也刷）
                    np.RefreshBindValues();                     // 把缓存写进绑定 ⇒ Relation / FactionColor 立即可读
                    MeritDebug.LogPermanent(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 号牌已刷新：{0}｜关系={1}｜阵营色={2}｜村阵营={3}｜原因={4}",
                        SafeName(s), DescribeRelation(np.Relation), SafeColor(np),
                        SafeFaction(s), reason ?? "?"));
                }
                else
                {
                    vm.RefreshRelationsOfNameplates();
                    vm.RefreshDynamicPropertiesOfNameplates(true);
                    for (int i = 0; i < vm.AllNameplates.Count; i++) vm.AllNameplates[i].RefreshBindValues();
                    MeritDebug.LogPermanent(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 号牌已刷新（全量 {0} 个号牌，本村号牌不在列表里）：{1}｜村阵营={2}｜原因={3}",
                        vm.AllNameplates.Count, SafeName(s), SafeFaction(s), reason ?? "?"));
                }
            }
            catch (Exception ex)
            {
                // 号牌是表现层：⛔ 绝不让它把归附本身（已经落账的）拖成失败
                MeritModSubModule.LogError("归附村：号牌刷新异常（" + SafeName(s) + "）", ex);
            }
        }

        /// <summary>全量重算（读档 / 新局 `Arm()` 之后，以及 VM 迟到时的补刷）。</summary>
        public static void RefreshAll(string reason)
        {
            try
            {
                SettlementNameplatesVM vm = _vm;
                if (vm == null)
                {
                    _pending = true;
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 号牌视图未就绪 ⇒ 记为待刷（原因={0}）", reason ?? "?"));
                    return;
                }
                int n = vm.AllNameplates.Count;
                vm.RefreshRelationsOfNameplates();
                vm.RefreshDynamicPropertiesOfNameplates(true);
                // ⚠️ 全量路径**故意不调** `RefreshBindValues()`：
                //   它会把 `_bindPosition` 写进 `Position` 绑定，而这个缓存要等原生
                //   `UpdateNameplateMT → RefreshPosition` 才算出来 —— 本方法会在
                //   `Initialize` 的 Postfix（号牌刚建、位置还没算）里被调用 ⇒
                //   强刷会让**所有号牌闪一帧到 (0,0)**。原生下一帧 `Update()` 本来就会写绑定，
                //   ⇒ 这里只需保证 `_bindRelation` 已重算，不抢它的活。
                //   （精确路径 `Refresh` 不在此限：那一个号牌早就跑过 `UpdateNameplateMT`，位置缓存是好的）
                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 号牌关系已全量重算：{0} 个号牌（原因={1}；绑定值由原生下一帧 Update 写入）",
                    n, reason ?? "?"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：号牌全量重算异常", ex);
            }
        }

        /// <summary>
        /// 【挂载自检】—— 项目纪律「横幅/日志不许说假话」：真挂上才打"已挂"，
        /// 没挂上必须打 `★号牌补丁未挂上★`（否则号牌一直红时，日志里一片"已生效"等于误导排查）。
        /// 在 `MeritModSubModule` 的 `PatchAll` 之后调用一次。
        /// </summary>
        public static void VerifyMounted()
        {
            bool ok = false;
            try
            {
                Harmony harmony = MeritModSubModule.HarmonyInstance;
                if (harmony != null)
                {
                    System.Reflection.MethodBase init = AccessTools.Method(typeof(SettlementNameplatesVM), "Initialize");
                    System.Reflection.MethodBase fin = AccessTools.Method(typeof(SettlementNameplatesVM), "OnFinalize");
                    ok = HasOurPostfix(init) && HasOurPostfix(fin);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("归附村：号牌补丁挂载自检异常", ex);
            }

            if (ok)
            {
                MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                    "[归附村] 号牌刷新补丁已挂：SettlementNameplatesVM.Initialize=1｜OnFinalize=1（占领/解除/读档后主动重算关系色）");
            }
            else
            {
                MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                    "★号牌刷新补丁未挂上★ ⇒ 占领后大地图号牌会停在「敌对·红」（功能不受影响），请把这条日志发给助手");
            }
        }

        private static bool HasOurPostfix(System.Reflection.MethodBase target)
        {
            if (target == null) return false;
            Patches info = Harmony.GetPatchInfo(target);   // ⚠️ 本项目 Harmony 版本里是**静态**方法
            if (info == null || info.Postfixes == null) return false;
            for (int i = 0; i < info.Postfixes.Count; i++)
            {
                Patch p = info.Postfixes[i];
                if (p != null && p.PatchMethod != null
                    && p.PatchMethod.DeclaringType == typeof(SettlementNameplatesVMCapturePatch)) return true;
            }
            return false;
        }

        // ══════════════════════ 判据文本 ══════════════════════

        /// <summary>`SettlementNameplateVM.RelationType`：0 中立 / 1 同阵营 / 2 敌对 / 3 同盟。</summary>
        private static string DescribeRelation(int relation)
        {
            switch (relation)
            {
                case 1: return "1(同阵营)";
                case 2: return "2(敌对·红)";
                case 3: return "3(同盟)";
                default: return relation + "(中立)";
            }
        }

        private static string SafeColor(SettlementNameplateVM np)
        {
            try
            {
                string c = np.FactionColor;
                return string.IsNullOrEmpty(c) ? "?" : c;
            }
            catch { return "?"; }
        }

        private static string SafeFaction(Settlement s)
        {
            try
            {
                if (s == null) return "null";
                if (s.MapFaction == null) return "无主";
                return s.MapFaction.Name != null ? s.MapFaction.Name.ToString() : s.MapFaction.StringId;
            }
            catch { return "?"; }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return (s != null && s.StringId != null) ? s.StringId : "（无名）";
        }
    }

    /// <summary>
    /// 【补丁：收下号牌数据源实例】
    ///   挂 `SettlementNameplatesVM.Initialize` 的 **Postfix**（v1.3 / v1.4 签名一致：
    ///   `public void Initialize(IEnumerable&lt;Tuple&lt;Settlement, GameEntity&gt;&gt; settlements)`）——
    ///   Postfix 时 `_allNameplates` 与字典都已填满 ⇒ 补刷拿得到号牌。
    /// ⚠️ 只读实例、**不改任何原生逻辑**；成败都在 `Bind` 内部兜住。
    /// </summary>
    [HarmonyPatch(typeof(SettlementNameplatesVM))]
    internal static class SettlementNameplatesVMCapturePatch
    {
        [HarmonyPatch("Initialize")]
        [HarmonyPostfix]
        private static void InitializePostfix(SettlementNameplatesVM __instance)
        {
            VillageNameplateRefresh.Bind(__instance);
        }

        [HarmonyPatch("OnFinalize")]
        [HarmonyPostfix]
        private static void FinalizePostfix(SettlementNameplatesVM __instance)
        {
            VillageNameplateRefresh.Unbind(__instance);
        }
    }
}
