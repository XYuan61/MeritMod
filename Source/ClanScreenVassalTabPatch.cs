using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」**顶层标签页**的切页补丁。
    ///
    /// ⚠️ **为什么必须 Harmony**：原生只有四个子页，选中态是 `ClanManagementVM` 的私有字段，
    ///   切页逻辑硬编码在 `SetSelectedCategory(int)` 里（反编译 `ClanManagementVM.cs:1263`）：
    ///   ```
    ///   ClanMembers.IsSelected = false; …ClanParties / ClanFiefs / ClanIncome…
    ///   switch (index) { case 0:… case 1:… case 2:… default: _currentCategory = 3; ClanIncome.IsSelected = true; }
    ///   ```
    ///   ⇒ `index = 4` 会掉进 `default` 去**选中「其他」页** ⇒ 我们的标签必须**拦掉**它。
    ///   （`_categoryCount = 4` 是 readonly ⇒ 键位 Tab 循环仍是原生四页，**附庸页不参与**，
    ///     这是刻意的**最小侵入**：改 `_categoryCount` 要反射写 readonly 字段，不值得。）
    ///
    /// 口径（三处，缺一不可）：
    /// 1. `index == 4` ⇒ Prefix 全权处理并 `return false` **跳过原生**；
    /// 2. 其它 index（点原生标签 / 百科跳转 `SelectHero` 系 / 键位切页）⇒ 原生照跑，**Postfix 关掉我们的页**；
    /// 3. `RefreshValues` ⇒ Postfix 刷新一次列表（界面打开时数据就是新的）。
    ///
    /// ⚠️ 页选中态**只有一个出口**：`ClanVassalMixin.SetVassalsSelected`（改值 + 发通知二合一）。
    /// ⚠️ 目标方法都是 VM 的**普通实例方法**（不碰静态成员、不碰构造函数）——与项目里既有的
    ///   `ClanMembersVMPatch` / `ClanPartiesVMPatch` 同构（那两处长期正常）。
    /// </summary>
    public static class ClanScreenVassalTabPatch
    {
        /// <summary>「附庸家族」页在标签栏里的下标（原生：0 成员 / 1 部队 / 2 封地 / 3 其他）</summary>
        public const int VassalTabIndex = 4;

        private static bool _applied = false;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;
            try
            {
                var setCategory = AccessTools.Method(typeof(ClanManagementVM), "SetSelectedCategory", new Type[] { typeof(int) });
                if (setCategory != null)
                {
                    harmony.Patch(setCategory,
                        prefix: new HarmonyMethod(typeof(ClanScreenVassalTabPatch), nameof(SetSelectedCategoryPrefix)),
                        postfix: new HarmonyMethod(typeof(ClanScreenVassalTabPatch), nameof(SetSelectedCategoryPostfix)));
                }

                var refresh = AccessTools.Method(typeof(ClanManagementVM), "RefreshValues", new Type[0]);
                if (refresh != null)
                {
                    harmony.Patch(refresh,
                        postfix: new HarmonyMethod(typeof(ClanScreenVassalTabPatch), nameof(RefreshValuesPostfix)));
                }

                // ⭐⭐ 属性接管（ 晚修复「标签不亮 / 页不显示」的关键补丁）
                var getPropValue = AccessTools.Method(typeof(ViewModel), "GetPropertyValue", new Type[] { typeof(string) });
                if (getPropValue != null)
                {
                    harmony.Patch(getPropValue,
                        prefix: new HarmonyMethod(typeof(ClanScreenVassalTabPatch), nameof(GetPropertyValuePrefix)));
                }
                var getPropType = AccessTools.Method(typeof(ViewModel), "GetPropertyType", new Type[] { typeof(string) });
                if (getPropType != null)
                {
                    harmony.Patch(getPropType,
                        prefix: new HarmonyMethod(typeof(ClanScreenVassalTabPatch), nameof(GetPropertyTypePrefix)));
                }

                MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                    "家族界面「附庸家族」标签页切页补丁注册完成（页下标 {0}；SetSelectedCategory={1}，RefreshValues={2}，属性接管 GetPropertyValue={3}）",
                    VassalTabIndex, setCategory != null ? "已挂" : "未找到", refresh != null ? "已挂" : "未找到",
                    getPropValue != null ? "已挂" : "未找到"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("ClanScreenVassalTabPatch注册失败", ex); }
        }

        // ═══════════════════ 属性接管：把 `ClanVassals` / `IsVassalsSelected` 暴露给 Gauntlet ═══════════════════

        /// <summary>
        /// **为什么需要这一层（ 晚，维护者实测「标签成功但不高亮、页也不显示」的根因）**：
        ///
        /// UIExtenderEx 的 `[ViewModelMixin]` 是把 Mixin 属性 `AddProperty` 进 VM 的**属性字典**
        /// （`ViewModel._propertiesAndMethods.Properties`，按**运行时类型**缓存），而它的 Mixin 表是按
        /// **运行时精确类型**查的（`ViewModelComponent.InitializeMixinsForVMInstance`：
        /// `Mixins.TryGetValue(instance.GetType(), ...)`，**不是** `IsAssignableFrom`）。
        /// `ClanManagementVM` 有派生类 —— NavalDLC 的 `NavalClanManagementVM`（维护者已启用 NavalDLC）
        /// ⇒ 宿主写成 `ClanManagementVM` 时 Mixin 不会被创建 ⇒ 属性没进字典 ⇒
        /// `@IsVassalsSelected` 读成 null ⇒ **按钮不高亮、页 `IsVisible` 恒 false，且全程零报错**（静默失败）。
        ///
        /// ⭐ 修法：`ViewModel.GetPropertyValue(string)` / `GetPropertyType(string)` 都是 **public**
        ///   （反编译 `ViewModel.cs:446/451/462`），Gauntlet 读绑定值只能走这条公开通道
        ///   （真正的字典是 private）⇒ **在这里命中我们的属性名就直接给值**，
        ///   **完全不依赖 Mixin 的注册时机与类型枚举** ⇒ 派生类、以后新增的派生类一律有效。
        /// ⚠️ 取值与 Mixin **同源**（都读 `ClanVassalMixin.GetVassalsVM(vm)`）⇒ 不存在两份状态。
        /// ⚠️ 这是**全局**前缀（`ViewModel` 是所有 VM 的基类）⇒ 先做属性名比较、不匹配立刻放行；
        ///   命中率极低，对其它 VM 的开销只是一次字符串比较。
        /// </summary>
        private static bool GetPropertyValuePrefix(ViewModel __instance, string name, ref object __result)
        {
            try
            {
                bool isVassalProp = (name == ClanVassalMixin.PropClanVassals || name == ClanVassalMixin.PropIsVassalsSelected);
                if (!isVassalProp) return true;
                var vm = __instance as ClanManagementVM;
                if (vm == null) return true;

                ClanVassalsVM sub = ClanVassalMixin.GetVassalsVM(vm);
                __result = (name == ClanVassalMixin.PropClanVassals) ? (object)sub : sub.IsSelected;
                return false;   // 已接管
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "读取附庸页属性失败，已放行原生: " + ex.Message);
                return true;
            }
        }

        /// <summary>同上：绑定求值时会先问属性类型（决定用哪种绑定），所以两个都要接管。</summary>
        private static bool GetPropertyTypePrefix(ViewModel __instance, string name, ref Type __result)
        {
            try
            {
                bool isVassalProp = (name == ClanVassalMixin.PropClanVassals || name == ClanVassalMixin.PropIsVassalsSelected);
                if (!isVassalProp) return true;
                var vm = __instance as ClanManagementVM;
                if (vm == null) return true;

                __result = (name == ClanVassalMixin.PropClanVassals) ? typeof(ClanVassalsVM) : typeof(bool);
                return false;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "读取附庸页属性类型失败，已放行原生: " + ex.Message);
                return true;
            }
        }

        private static bool SetSelectedCategoryPrefix(ClanManagementVM __instance, int index, out bool __state)
        {
            __state = false;
            try
            {
                if (__instance == null) return true;

                if (index != VassalTabIndex) return true;   // 原生下标 ⇒ 原样放行
                __state = true;                             // 通知 Postfix：这一趟由我们接管了

                // 1) 四个原生子页全部收起（原生方法本来就会做，我们跳过它就得自己补上）
                //    ⚠️ 四个 VM **没有共同基类**（反编译实证：各自直接继承 `ViewModel`）
                //       ⇒ 只能逐个写，别想着"按基类统一处理"。
                if (__instance.ClanMembers != null) __instance.ClanMembers.IsSelected = false;
                if (__instance.ClanParties != null) __instance.ClanParties.IsSelected = false;
                if (__instance.ClanFiefs != null) __instance.ClanFiefs.IsSelected = false;
                if (__instance.ClanIncome != null) __instance.ClanIncome.IsSelected = false;

                // 2) 同步四个 public 选中态（原生方法的最后一件事；别处会读它们）
                __instance.IsMembersSelected = false;
                __instance.IsPartiesSelected = false;
                __instance.IsFiefsSelected = false;
                __instance.IsIncomeSelected = false;

                // 3) 打开附庸页 + 拉一次数据（切页是低频动作，这里打一行正面日志便于验收检索）
                ClanVassalsVM sub = ClanVassalMixin.GetVassalsVM(__instance);
                sub.RefreshVassalList();
                ClanVassalMixin.SetVassalsSelected(__instance, true);

                MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                    "切到「附庸家族」标签页：{0} 个家族{1}",
                    sub.Vassals.Count, sub.Vassals.Count == 0 ? "（空状态：与见习骑士对话争取一处封地即可建立）" : ""));

                return false;   // 跳过原生（否则 index=4 会落进 default 去选中"其他"页）
            }
            catch (Exception ex)
            {
                // ⚠️ 失败绝不静默：报错 + 放行原生（我们没接管成功，界面至少还能用）
                MeritDebug.Log(VassalClanManager.LogTag, "切「附庸家族」页失败，已放行原生切页: " + ex.Message);
                __state = false;
                return true;
            }
        }

        /// <summary>
        /// Postfix：原生下标跑完 ⇒ 关掉附庸页（否则会与原生页**叠着显示**）。
        /// ⚠️ `__state == true` 表示这一趟是 Prefix 接管的 ⇒ 不要动。
        /// </summary>
        private static void SetSelectedCategoryPostfix(ClanManagementVM __instance, bool __state)
        {
            try
            {
                if (__state || __instance == null) return;
                ClanVassalsVM sub = ClanVassalMixin.PeekVassalsVM(__instance);
                if (sub != null && sub.IsSelected) ClanVassalMixin.SetVassalsSelected(__instance, false);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "切页后缀（关闭附庸页）异常: " + ex.Message);
            }
        }

        /// <summary>界面 `RefreshValues` ⇒ 顺手把附庸列表也刷一次（界面打开时数据即最新）</summary>
        private static void RefreshValuesPostfix(ClanManagementVM __instance)
        {
            try
            {
                if (__instance == null) return;
                ClanVassalsVM sub = ClanVassalMixin.PeekVassalsVM(__instance);
                if (sub != null) sub.RefreshVassalList();
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "界面刷新时刷新附庸列表异常: " + ex.Message);
            }
        }
    }
}
