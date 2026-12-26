using System;
using System.Collections.Generic;
using System.Linq;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 【统一称呼】面板 VM（维护者要求：复用侍从控件 + 显示当前称呼 + 面板内筛选与输入，不弹原生框）。
    /// 列表行 = `VeteranItemVM` 那套（头像/名字/战功/出身/服役），只多"当前称呼"与勾选。
    /// </summary>
    public class UnifiedTitlePanelVM : ViewModel
    {
        public static UnifiedTitlePanelVM Current { get; private set; }

        private MBBindingList<UnifiedTitleItemVM> _squires;
        private bool _onlyDefault;
        private string _inputText = "";

        public UnifiedTitlePanelVM()
        {
            Current = this;
            _squires = new MBBindingList<UnifiedTitleItemVM>();
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
            OnPropertyChanged(nameof(InputText));
        }

        [DataSourceProperty]
        public MBBindingList<UnifiedTitleItemVM> Squires
        {
            get { return _squires; }
            set { if (_squires == value) return; _squires = value; OnPropertyChanged(nameof(Squires)); }
        }

        /// <summary>面板内输入框（12 字上限，与对话入口同口径）。</summary>
        [DataSourceProperty]
        public string InputText
        {
            get { return _inputText; }
            set { if (_inputText == value) return; _inputText = value; OnPropertyChanged(nameof(InputText)); }
        }

        [DataSourceProperty] public bool NoSquires { get { return _squires == null || _squires.Count == 0; } }

        [DataSourceProperty]
        public string CountText
        {
            get
            {
                int total = _squires != null ? _squires.Count : 0;
                int picked = 0;
                if (_squires != null) foreach (var s in _squires) if (s != null && s.IsChecked) picked++;
                return string.Format("已选 {0} / 共 {1}", picked, total);
            }
        }

        [DataSourceProperty]
        public string FilterText { get { return _onlyDefault ? "筛选中：仍是默认称呼" : "筛选中：全部侍从"; } }

        private void Refresh()
        {
            _squires.Clear();
            try
            {
                string def = SquireInfo.DefaultPlayerTitle;
                foreach (var info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    if (_onlyDefault)
                    {
                        string t = info.PlayerTitle;
                        if (!(string.IsNullOrEmpty(t) || t == def)) continue;
                    }
                    var hero = SafeFindHero(info.HeroStringId);
                    var rec = SquireRank.ResolveDisplayRecord(info, hero);
                    if (rec == null) continue;
                    var ch = hero != null && hero.CharacterObject != null ? hero.CharacterObject : GetCharacterObject(rec.TroopId);
                    if (ch == null) continue;
                    _squires.Add(new UnifiedTitleItemVM(info, rec, ch));
                }
                MeritModSubModule.LogInfo(string.Format("[统一称呼] 面板载入 {0} 位侍从（{1}）",
                    _squires.Count, _onlyDefault ? "仅默认称呼" : "全部"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[统一称呼] 载入列表异常", ex);
            }
        }

        public void ExecuteFilterAll()
        {
            if (!_onlyDefault) return;
            _onlyDefault = false;
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
        }

        public void ExecuteFilterDefault()
        {
            if (_onlyDefault) return;
            _onlyDefault = true;
            Refresh();
            OnPropertyChanged(nameof(NoSquires));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(FilterText));
        }

        public void ToggleItem(UnifiedTitleItemVM item)
        {
            if (item == null) return;
            item.IsChecked = !item.IsChecked;
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectAll()
        {
            if (_squires == null) return;
            foreach (var s in _squires) if (s != null) s.IsChecked = true;
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectNone()
        {
            if (_squires == null) return;
            foreach (var s in _squires) if (s != null) s.IsChecked = false;
            OnPropertyChanged(nameof(CountText));
        }

        /// <summary>「应用」：直接把输入框内容写给勾选的侍从（面板内完成，不弹原生框）。</summary>
        public void ExecuteApply()
        {
            try
            {
                var picked = _squires != null
                    ? _squires.Where(s => s != null && s.IsChecked && s.Info != null).Select(s => s.Info).ToList()
                    : new List<SquireInfo>();
                if (picked.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先勾选要改称呼的侍从"));
                    return;
                }
                string title = InputText != null ? InputText.Trim() : null;
                if (string.IsNullOrEmpty(title))
                {
                    InformationManager.DisplayMessage(new InformationMessage("称呼不能为空"));
                    return;
                }
                if (title.Length > 12)
                {
                    InformationManager.DisplayMessage(new InformationMessage("称呼最多 12 字"));
                    return;
                }

                MeritBatchService.ApplyPlayerTitle(picked, title);
                Refresh();
                OnPropertyChanged(nameof(NoSquires));
                OnPropertyChanged(nameof(CountText));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[统一称呼] 应用异常", ex);
            }
        }

        public void ExecuteClose()
        {
            UnifiedTitlePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
        }

        private static Hero SafeFindHero(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try { return Hero.Find(id); } catch { return null; }
        }

        private static CharacterObject GetCharacterObject(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try { return Game.Current != null && Game.Current.ObjectManager != null ? Game.Current.ObjectManager.GetObject<CharacterObject>(troopId) : null; }
            catch { return null; }
        }
    }
}
