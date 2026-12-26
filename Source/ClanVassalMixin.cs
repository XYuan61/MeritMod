using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面 Mixin（ 改版）：从 `ClanPartiesVM` **上移到 `ClanManagementVM`**，
    /// 为「附庸家族」**顶层标签页**提供两样东西：
    /// · `ClanVassals`（子 VM，列表 + 详情）—— 内联进 `ClanScreen` 的附庸页用 `DataSource="{ClanVassals}"`；
    /// · `IsVassalsSelected`（页可见性）—— 标签按钮的 `IsSelected` 与页容器的 `IsVisible` 都用它。
    ///
    /// ⚠️ 为什么上移：附庸家族是**第五个子页**（原生四页 = 成员 / 部队 / 封地 / 其他），
    ///   子页的选中态与页容器都挂在 `ClanManagementVM` 上，Mixin 留在 `ClanPartiesVM` 就够不着。
    /// ⚠️ 数据由 `ClanScreenVassalTabPatch` 在**切到附庸页**与**界面 RefreshValues** 两处刷新。
    /// ⚠️ 页可见性只认**这一处状态**（`IsVassalsSelected`）——不再有第二份 `IsSelected`，
    ///   避免"两份状态口径分裂"（跨项目铁律）。
    /// ⚠️ 属性变化必须转发 `OnPropertyChanged` 到宿主 `ClanManagementVM`，否则标签高亮与页切换不重绘。
    ///
    /// ⚠️⚠️  晚 **修复（维护者实测：标签出来了但不亮、页也不显示）**：
    ///   `ClanManagementVM` **有派生类** —— NavalDLC 的 `NavalClanManagementVM : ClanManagementVM`
    ///   （`NavalDLC.ViewModelCollection.dll`，维护者**已启用**该 DLC），而 UIExtenderEx 的
    ///   `ViewModelComponent.InitializeMixinsForVMInstance` 是**按运行时精确类型**查 Mixin 表的
    ///   （`Mixins.TryGetValue(instance.GetType(), ...)`，**不是** `IsAssignableFrom`）⇒
    ///   宿主写成 `ClanManagementVM` 时，实际跑在 `NavalClanManagementVM` 实例上 ⇒
    ///   **Mixin 根本不会被创建 ⇒ 属性没注入 VM 的属性字典 ⇒ 静默失效（无任何报错）**。
    ///   ⇒ 两手一起上：① 本特性加 `handleDerived: true`（正统路径，覆盖"注册时已加载"的派生类）；
    ///     ② `ClanScreenVassalTabPatch` 里**直接接管 `ViewModel.GetPropertyValue/GetPropertyType`**
    ///     （不依赖注册时机 ⇒ 派生类/以后新增的派生类都能读到）。两处取值**同源**（都读这里的 `ClanVassalsVM`），不会口径分裂。
    /// </summary>
    [ViewModelMixin(null, true)]   // (refreshMethodName, handleDerived) —— 两个位置参数，规避与 (bool) 重载的歧义
    public class ClanVassalMixin : BaseViewModelMixin<ClanManagementVM>
    {
        /// <summary>每个 `ClanManagementVM` 实例对应一份附庸页子 VM（随 VM 回收，不跨界面泄漏）</summary>
        private static readonly ConditionalWeakTable<ClanManagementVM, ClanVassalsVM> VassalVms
            = new ConditionalWeakTable<ClanManagementVM, ClanVassalsVM>();

        public ClanVassalMixin(ClanManagementVM vm) : base(vm) { }

        /// <summary>附庸家族页子 VM（惰性创建）</summary>
        [DataSourceProperty]
        public ClanVassalsVM ClanVassals
        {
            get { return GetVassalsVM(ViewModel); }
        }

        /// <summary>
        /// 「附庸家族」页是否被选中（标签高亮 + 页容器可见性）。
        /// ⚠️ **转发口**：真源是 `ClanVassalsVM.IsSelected`，这里不另存一份状态。
        /// ⚠️ 值变化必须转发 `OnPropertyChanged` 到宿主 `ClanManagementVM`，否则标签高亮与页切换不重绘。
        /// </summary>
        [DataSourceProperty]
        public bool IsVassalsSelected
        {
            get { return GetVassalsVM(ViewModel).IsSelected; }
            set { SetVassalsSelected(ViewModel, value); }
        }

        /// <summary>
        /// **改页选中态的唯一出口**（切页补丁 / 任何想切页的地方都走这里）：
        /// 改子 VM 的值 + 在宿主 VM 上发通知（缺一不可：只改值不通知 ⇒ 界面不重绘）。
        ///
        /// ⚠️ 通知**两个都发**：原生 VM 的选中态属性用的是 `OnPropertyChangedWithValue(value, name)`
        ///   （`ClanManagementVM.SetSelectedCategory` 里就是这么发的），而带值事件是 Gauntlet 做"值绑定"的通道；
        ///   只发 `OnPropertyChanged(name)` 在部分控件上不会重绘 ⇒ 两条都发，成本可忽略、覆盖面最大。
        /// </summary>
        public static void SetVassalsSelected(ClanManagementVM vm, bool value)
        {
            if (vm == null) return;
            try
            {
                ClanVassalsVM sub = GetVassalsVM(vm);
                if (sub.IsSelected == value) return;
                sub.IsSelected = value;
                vm.OnPropertyChanged(PropIsVassalsSelected);
                try { vm.OnPropertyChangedWithValue(value, PropIsVassalsSelected); } catch { }
            }
            catch { }
        }

        /// <summary>页选中态属性名（唯一出口；`ClanScreenVassalTabPatch` 的属性接管也用它）</summary>
        public const string PropIsVassalsSelected = "IsVassalsSelected";

        /// <summary>附庸页子 VM 的属性名（同上）</summary>
        public const string PropClanVassals = "ClanVassals";

        /// <summary>取（必要时建）某家族界面 VM 的附庸页子 VM —— 切页补丁用这个</summary>
        public static ClanVassalsVM GetVassalsVM(ClanManagementVM vm)
        {
            return VassalVms.GetOrCreateValue(vm);
        }

        /// <summary>**只读**取附庸页子 VM：没有就返回 null（切页后缀用；不要在这里创建新实例）</summary>
        public static ClanVassalsVM PeekVassalsVM(ClanManagementVM vm)
        {
            try
            {
                ClanVassalsVM found;
                return VassalVms.TryGetValue(vm, out found) ? found : null;
            }
            catch { return null; }
        }
    }
}