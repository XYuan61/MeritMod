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
    /// 【批量晋升】自建面板 VM（替代原先的原生多选框）。
    /// 左侧 = 玩家部队里可晋升的老兵（勾选，支持全选/全不选）；右侧 = 整批身份三选一；
    /// 底部「开始晋升」⇒ 原生输入称号（与单个晋升第 1 步同一套）⇒ 交给 `MeritBatchService` 排队。
    /// ⚠️ 建人仍只走 `SquirePromotionService.PromoteVeteran`（唯一入口），本 VM 只负责收集与编排。
    /// </summary>
    public class BatchPromotePanelVM : ViewModel
    {
        public static BatchPromotePanelVM Current { get; private set; }

        private MBBindingList<BatchPromoteItemVM> _candidates;

        /// <summary>0=侍从 1=领主 2=同伴（整批统一）</summary>
        private int _identity;

        public BatchPromotePanelVM()
        {
            Current = this;
            _candidates = new MBBindingList<BatchPromoteItemVM>();
            Refresh();
            OnPropertyChanged(nameof(NoCandidates));
            OnPropertyChanged(nameof(CountText));
        }

        [DataSourceProperty]
        public MBBindingList<BatchPromoteItemVM> Candidates
        {
            get { return _candidates; }
            set
            {
                if (_candidates == value) return;
                _candidates = value;
                OnPropertyChanged(nameof(Candidates));
            }
        }

        [DataSourceProperty]
        public bool NoCandidates
        {
            get { return _candidates == null || _candidates.Count == 0; }
        }

        [DataSourceProperty]
        public string CountText
        {
            get
            {
                int total = _candidates != null ? _candidates.Count : 0;
                int picked = 0;
                if (_candidates != null)
                {
                    foreach (var c in _candidates) { if (c != null && c.IsChecked) picked++; }
                }
                return string.Format("已选 {0} / 共 {1}", picked, total);
            }
        }

        // ⭐ 文字变色（维护者实测要求）：绑 `Brush.FontColor`，未选中置灰 —— 照 `MeritIndustryPanel.NameColor` 的写法
        [DataSourceProperty] public string SquireColor { get { return _identity == 0 ? "#DAA520FF" : "#888888FF"; } }
        [DataSourceProperty] public string LordColor { get { return _identity == 1 ? "#DAA520FF" : "#888888FF"; } }
        [DataSourceProperty] public string CompanionColor { get { return _identity == 2 ? "#DAA520FF" : "#888888FF"; } }

        [DataSourceProperty] public bool IsSquire { get { return _identity == 0; } }
        [DataSourceProperty] public bool IsLord { get { return _identity == 1; } }
        [DataSourceProperty] public bool IsCompanion { get { return _identity == 2; } }

        private void Refresh()
        {
            _candidates.Clear();
            try
            {
                var list = MeritDataManager.Veterans
                    .Where(r => r != null && !r.IsPromoted && r.IsAlive && r.IsRetainer
                                && r.LocationId == MeritDataManager.PlayerPartyLocation)
                    .OrderByDescending(r => r.MeritScore)
                    .ToList();
                foreach (var r in list)
                {
                    var ch = GetCharacterObject(r.TroopId);
                    if (ch == null) continue;
                    _candidates.Add(new BatchPromoteItemVM(r, ch));
                }
                MeritModSubModule.LogInfo(string.Format("[批量晋升] 面板候选 {0} 名（玩家部队内可晋升）", _candidates.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[批量晋升] 收集候选异常", ex);
            }
        }

        public void ToggleItem(BatchPromoteItemVM item)
        {
            if (item == null) return;
            item.IsChecked = !item.IsChecked;
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectAll()
        {
            if (_candidates == null) return;
            foreach (var c in _candidates) { if (c != null) c.IsChecked = true; }
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecuteSelectNone()
        {
            if (_candidates == null) return;
            foreach (var c in _candidates) { if (c != null) c.IsChecked = false; }
            OnPropertyChanged(nameof(CountText));
        }

        public void ExecutePickSquire() { PickIdentity(0); }
        public void ExecutePickLord() { PickIdentity(1); }
        public void ExecutePickCompanion() { PickIdentity(2); }

        private void PickIdentity(int which)
        {
            if (_identity == which) return;
            _identity = which;
            OnPropertyChanged(nameof(SquireColor));
            OnPropertyChanged(nameof(LordColor));
            OnPropertyChanged(nameof(CompanionColor));
            OnPropertyChanged(nameof(IsSquire));
            OnPropertyChanged(nameof(IsLord));
            OnPropertyChanged(nameof(IsCompanion));
        }

        /// <summary>开始晋升：校验勾选 → 原生输入称号 → 交给批量服务排队。</summary>
        public void ExecuteBegin()
        {
            try
            {
                var picked = _candidates != null
                    ? _candidates.Where(c => c != null && c.IsChecked).Select(c => c.Record).Where(r => r != null).ToList()
                    : new List<VeteranRecord>();
                if (picked.Count == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先勾选要晋升的亲兵"));
                    return;
                }

                var identity = _identity == 1 ? SquireManager.PromoteIdentity.Lord
                             : _identity == 2 ? SquireManager.PromoteIdentity.Companion
                             : SquireManager.PromoteIdentity.Squire;
                {
                    int before = picked.Count;
                    picked = picked.Where(r => r.MeritScore >= MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold).ToList();
                    if (picked.Count < before)
                    {
                        InformationManager.DisplayMessage(new InformationMessage(string.Format("批量晋升：{0} 人战功不足 {1}，已跳过（士兵变 NPC 需 {1} 战功）",
                            before - picked.Count, MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold)));
                        if (picked.Count == 0) return;
                    }
                }

                var inquiryData = new TextInquiryData(
                    titleText: "批量晋升 · 称号",
                    text: string.Format("将晋升 {0} 名亲兵（身份：{1}）。输入称号前缀，留空 = 按各自文化自动取名（最多 20 字）",
                        picked.Count, SquireManager.GetIdentityName(identity)),
                    isAffirmativeOptionShown: true,
                    isNegativeOptionShown: true,
                    affirmativeText: "开始晋升",
                    negativeText: "取消",
                    affirmativeAction: new Action<string>(prefix =>
                    {
                        MeritBatchService.BeginPromote(picked, identity,
                            string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim());
                        BatchPromotePanelManager.Close();
                    }),
                    negativeAction: null,
                    shouldInputBeObfuscated: false,
                    textCondition: new Func<string, Tuple<bool, string>>(s =>
                        s == null || s.Length <= 20
                            ? new Tuple<bool, string>(true, "")
                            : new Tuple<bool, string>(false, "称号不能超过20个字符")),
                    soundEventPath: "",
                    defaultInputText: "");
                InformationManager.ShowTextInquiry(inquiryData, false, false);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("批量晋升：开始异常", ex);
            }
        }

        public void ExecuteClose()
        {
            BatchPromotePanelManager.Close();
        }

        public override void OnFinalize()
        {
            if (Current == this) Current = null;
        }

        private static CharacterObject GetCharacterObject(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try { return Game.Current != null && Game.Current.ObjectManager != null ? Game.Current.ObjectManager.GetObject<CharacterObject>(troopId) : null; }
            catch { return null; }
        }
    }
}
