using System;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面「附庸家族」**顶层标签页**的子 VM（；仿原生 `ClanPartiesVM` 的精简版）。
    ///
    /// 与原生四个子页 VM（`ClanMembersVM` / `ClanPartiesVM` / `ClanFiefsVM` / `ClanIncomeVM`）同级：
    /// 由 `ClanVassalMixin` 挂在 `ClanManagementVM` 上暴露为 `{ClanVassals}`，
    /// 页可见性由 Mixin 的 `IsVassalsSelected` 控制（切页补丁 = `ClanScreenVassalTabPatch`）。
    ///
    /// ⚠️ 集合变化后**必须** `OnPropertyChanged`：只读集合更新不通知 ⇒ 界面不会重绘（跨项目铁律）。
    /// ⚠️ 列表本体是**实例字段**（不是静态表）：本 VM 的生命周期与 `ClanManagementVM` 绑定
    ///   （由 `ClanVassalMixin` 的 `ConditionalWeakTable` 持有 ⇒ 随 VM 一起回收，不跨界面泄漏）。
    /// </summary>
    public class ClanVassalsVM : ViewModel
    {
        private readonly MBBindingList<VassalClanItemVM> _vassals = new MBBindingList<VassalClanItemVM>();
        private VassalClanItemVM _currentSelected;
        private bool _isSelected;

        public ClanVassalsVM()
        {
        }

        /// <summary>
        /// 「附庸家族」页是否被选中 —— ⚠️ **这是本页选中态的唯一真源**。
        /// `ClanVassalMixin.IsVassalsSelected` 只是它的转发口（读写都走这里），
        /// 切页补丁也**只通过** `ClanVassalMixin.SetVassalsSelected` 改它，避免两份状态口径分裂。
        /// </summary>
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>附庸家族列表（左侧）</summary>
        [DataSourceProperty]
        public MBBindingList<VassalClanItemVM> Vassals
        {
            get { return _vassals; }
        }

        /// <summary>当前选中的附庸家族（右侧详情的数据源；null ⇒ 列表为空）</summary>
        [DataSourceProperty]
        public VassalClanItemVM CurrentSelected
        {
            get { return _currentSelected; }
            set
            {
                if (_currentSelected == value) return;
                _currentSelected = value;
                OnPropertyChanged("CurrentSelected");
                OnPropertyChanged("HasSelection");
            }
        }

        /// <summary>有选中项 ⇒ 显示右侧详情</summary>
        [DataSourceProperty]
        public bool HasSelection
        {
            get { return _currentSelected != null; }
        }

        /// <summary>一个附庸家族都没有 ⇒ 显示右侧空状态</summary>
        [DataSourceProperty]
        public bool HasNoVassals
        {
            get { return _vassals.Count == 0; }
        }

        /// <summary>左侧列表标题（带条数）—— ⭐ （T4 派系）附加"派系共几个家族"</summary>
        [DataSourceProperty]
        public string HeaderText
        {
            get
            {
                MeritFactionService.FactionView fv = MeritFactionService.GetPlayerFaction();
                if (fv == null) return string.Format("附庸家族（{0}）", _vassals.Count);
                return string.Format("附庸家族（{0}）· 派系共 {1} 个家族", _vassals.Count, fv.ClanCount);
            }
        }

        /// <summary>空状态主文案</summary>
        [DataSourceProperty]
        public string EmptyText
        {
            get { return "尚无附庸家族"; }
        }

        /// <summary>空状态提示行</summary>
        [DataSourceProperty]
        public string EmptyHintText
        {
            get { return "与见习骑士对话，为他争取一处封地即可建立"; }
        }

        public override void RefreshValues()
        {
            base.RefreshValues();
            RefreshVassalList();
        }

        /// <summary>
        /// 重建附庸家族列表（ 从 `ClanPartiesVMPatch.RefreshVassalList` 迁来）。
        ///
        /// ⚠️ 家族对象没了（`ResolveClan` 为 null）⇒ **不显示**，等读档体检把它作废
        ///   （不在 UI 里藏脏数据；记录本身保留，见 `VassalClanManager.ValidateAndHeal`）。
        /// ⚠️ 重建后**尽量保持原来的选中项**（按 `ClanId` 认人）——否则玩家每切一次页、
        ///   右侧详情就跳回第一家族。
        /// </summary>
        public void RefreshVassalList()
        {
            try
            {
                string keepClanId = _currentSelected != null && _currentSelected.Record != null
                    ? _currentSelected.Record.ClanId : null;

                foreach (VassalClanItemVM old in _vassals)
                {
                    try { old.OnFinalize(); } catch { }
                }
                _vassals.Clear();

                int skipped = 0;
                foreach (VassalClanRecord rec in VassalClanManager.PlayerVassals)   // ⚠️  T6：只列**玩家自己的**附庸（AI 附属家族不在这里）
                {
                    if (rec == null || !rec.IsActive) continue;
                    if (VassalClanManager.ResolveClan(rec.ClanId) == null) { skipped++; continue; }
                    KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
                    _vassals.Add(new VassalClanItemVM(rec, estate, SelectVassal));
                }

                // 选中项：优先找回原选中家族，否则退回第一项（列表非空却没人选中会让右侧空着）
                VassalClanItemVM next = null;
                if (!string.IsNullOrEmpty(keepClanId))
                {
                    foreach (VassalClanItemVM item in _vassals)
                    {
                        if (item.Record != null && item.Record.ClanId == keepClanId) { next = item; break; }
                    }
                }
                if (next == null && _vassals.Count > 0) next = _vassals[0];

                _currentSelected = next;
                if (_currentSelected != null) _currentSelected.IsSelected = true;

                OnPropertyChanged("Vassals");
                OnPropertyChanged("CurrentSelected");
                OnPropertyChanged("HasSelection");
                OnPropertyChanged("HasNoVassals");
                OnPropertyChanged("HeaderText");

                // ⚠️ 正常刷新**不打日志**（本方法会被界面 RefreshValues 反复调用 ⇒ 打了会刷屏）；
                //    只有"跳过脏记录"才留一行证据（跳过必须可见，跨项目铁律）。
                if (skipped > 0)
                {
                    MeritDebug.Log(VassalClanManager.LogTag, string.Format(
                        "附庸家族面板：跳过 {0} 条「家族已不存在」的记录（等读档体检作废）", skipped));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族面板刷新异常: " + ex.Message);
            }
        }

        /// <summary>行被点击 ⇒ 换选中项（照原生 `ClanPartiesVM.SelectParty`：先关旧的、再开新的）</summary>
        public void SelectVassal(VassalClanItemVM item)
        {
            try
            {
                if (item == null || item == _currentSelected) return;
                if (_currentSelected != null) _currentSelected.IsSelected = false;
                CurrentSelected = item;
                item.IsSelected = true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(VassalClanManager.LogTag, "附庸家族选中异常: " + ex.Message);
            }
        }
    }
}
