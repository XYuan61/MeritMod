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
    /// 三合一侍从批量面板 VM（批次 批次C1）：
    /// Enlist=批量编入（主队存活可编入普通士兵）；Promote=批量晋升（主队在役亲兵，保留侍从/领主/同伴三选一+称号）；
    /// Release=批量放回（主队在役亲兵，保留 TryReleaseBatch 安全快照/装备入池回滚纪律）。
    /// 稳定勾选键=InstanceId（HashSet），筛选/检索/排序只改投影，不清隐藏勾选；
    /// 确认时按批准ID与当前权威资格重筛求交（只缩不扩）。数据源只用 MeritDataManager.Veterans + PlayerPartyLocation。
    /// </summary>
    public class BatchPromotePanelVM : ViewModel
    {
        public static BatchPromotePanelVM Current { get; private set; }
        public const int PromotionThreshold = 1000;

        private sealed class Candidate
        {
            public VeteranRecord Record;
            public CharacterObject Character;
            public string InstanceId;
            public string Name;
            public string RoleId;
            public int Tier;
        }

        private readonly BatchPromoteMode _mode;
        private readonly HashSet<string> _selected = new HashSet<string>(StringComparer.Ordinal);
        private MBBindingList<BatchPromoteItemVM> _candidates = new MBBindingList<BatchPromoteItemVM>();
        private List<Candidate> _all = new List<Candidate>();
        private string _searchText = "";
        private int _filter;
        private int _sortMode;
        private int _identity;
        private string _titlePrefix = "";
        private bool _confirming;

        public BatchPromotePanelVM() : this(BatchPromoteMode.Promote) { }

        public BatchPromotePanelVM(BatchPromoteMode mode)
        {
            _mode = mode;
            Current = this;
            ReloadSource();
            RebuildView();
            OnPropertyChanged(nameof(NoCandidates));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(HintText));
        }

        public BatchPromoteMode Mode { get { return _mode; } }

        [DataSourceProperty]
        public MBBindingList<BatchPromoteItemVM> Candidates
        {
            get { return _candidates; }
            set { if (_candidates == value) return; _candidates = value; OnPropertyChanged(nameof(Candidates)); }
        }

        [DataSourceProperty] public bool NoCandidates { get { return _candidates == null || _candidates.Count == 0; } }
        [DataSourceProperty] public bool IsEnlistMode { get { return _mode == BatchPromoteMode.Enlist; } }
        [DataSourceProperty] public bool IsPromoteMode { get { return _mode == BatchPromoteMode.Promote; } }
        [DataSourceProperty] public bool IsReleaseMode { get { return _mode == BatchPromoteMode.Release; } }
        [DataSourceProperty] public string ModeTitle
        {
            get { return _mode == BatchPromoteMode.Enlist ? "批量编入" : (_mode == BatchPromoteMode.Release ? "批量放回" : "批量晋升"); }
        }
        [DataSourceProperty] public string ConfirmText
        {
            get { return _mode == BatchPromoteMode.Enlist ? "确认编入所选" : (_mode == BatchPromoteMode.Release ? "确认放回所选" : "开始晋升所选"); }
        }

        [DataSourceProperty]
        public string SearchText
        {
            get { return _searchText ?? ""; }
            set
            {
                string v = value ?? "";
                if (_searchText == v) return;
                _searchText = v;
                OnPropertyChanged(nameof(SearchText));
                OnPropertyChanged(nameof(HasSearch));
                RebuildView(); // 只改投影；_selected 保留（含隐藏已选）
            }
        }
        [DataSourceProperty] public bool HasSearch { get { return !string.IsNullOrEmpty(_searchText); } }

        [DataSourceProperty]
        public string TitlePrefix
        {
            get { return _titlePrefix ?? ""; }
            set
            {
                string v = value ?? "";
                if (_titlePrefix == v) return;
                _titlePrefix = v;
                OnPropertyChanged(nameof(TitlePrefix));
                OnPropertyChanged(nameof(HintText));
            }
        }

        [DataSourceProperty]
        public string CountText
        {
            get
            {
                int total = _all != null ? _all.Count : 0;
                int visible = _candidates != null ? _candidates.Count : 0;
                return string.Format("已选 {0} 人（含隐藏已选）｜当前可见 {1} / 候选 {2}", _selected.Count, visible, total);
            }
        }

        [DataSourceProperty]
        public string HintText
        {
            get
            {
                try
                {
                    if (_mode == BatchPromoteMode.Enlist)
                    {
                        int cap = MeritMod.Retainer.RetainerService.GetCap();
                        int active = MeritMod.Retainer.RetainerService.CountActiveRetainers();
                        float ratio = MeritMod.Retainer.RetainerService.GetCapRatio() * 100f;
                        int capacity = MeritMod.Retainer.RetainerService.GetPartyMemberCapacity();
                        long cost = 0;
                        foreach (var c in _all) if (c != null && _selected.Contains(c.InstanceId)) cost += (long)MeritMod.Retainer.RetainerService.GetEnlistCost(c.Character);
                        return string.Format("亲兵上限 {0}/{1}（容量{2}·{3:0}%）\n已选 {4} 人｜预计费用 {5} 第纳尔\n逐人结算 · 首错即停（费用/上限）", active, cap, capacity, ratio, _selected.Count, cost);
                    }
                    if (_mode == BatchPromoteMode.Promote)
                    {
                        int qualified = 0;
                        foreach (var c in _all) if (c != null && _selected.Contains(c.InstanceId) && c.Record.MeritScore >= PromotionThreshold) qualified++;
                        string idName = SquireManager.GetIdentityName(_identity == 1 ? SquireManager.PromoteIdentity.Lord : (_identity == 2 ? SquireManager.PromoteIdentity.Companion : SquireManager.PromoteIdentity.Squire));
                        return string.Format("晋升门槛：战功≥{0}\n已选 {1}｜达门槛 {2}｜身份：{3}\n右侧选身份+称号（留空自动·≤20字）", PromotionThreshold, _selected.Count, qualified, idName);
                    }
                    return string.Format("仅放回勾选的玩家主队在役亲兵（已选 {0} 人）\n逐人 TryReleaseBatch · 首错即停\n保留安全快照/装备入池回滚；成功项不回滚", _selected.Count);
                }
                catch (Exception ex)
                {
                    return "提示计算异常：" + ex.Message;
                }
            }
        }

        [DataSourceProperty] public string SquireColor { get { return _identity == 0 ? "#DAA520FF" : "#888888FF"; } }
        [DataSourceProperty] public string LordColor { get { return _identity == 1 ? "#DAA520FF" : "#888888FF"; } }
        [DataSourceProperty] public string CompanionColor { get { return _identity == 2 ? "#DAA520FF" : "#888888FF"; } }
        [DataSourceProperty] public bool IsSquire { get { return _identity == 0; } }
        [DataSourceProperty] public bool IsLord { get { return _identity == 1; } }
        [DataSourceProperty] public bool IsCompanion { get { return _identity == 2; } }

        private string ChipLabel(int i)
        {
            if (_mode == BatchPromoteMode.Enlist) return i == 0 ? "全部" : (i == 1 ? "战功≥1000" : "高阶T5+");
            string[] roleNames = new string[] { "步兵", "弓箭手", "骑兵", "骑射" };
            if (i == 0) return "全部";
            if (i == 1) return _mode == BatchPromoteMode.Promote ? "已达门槛" : "未达门槛";
            int r = i - 2;
            try
            {
                string[] ids = MeritMod.Retainer.RetainerGroupService.GetRoleIds();
                if (r >= 0 && r < ids.Length)
                {
                    string nm = MeritMod.Retainer.RetainerGroupService.GetRoleDisplayName(ids[r]);
                    if (!string.IsNullOrEmpty(nm)) return nm;
                }
            }
            catch { }
            return r >= 0 && r < roleNames.Length ? roleNames[r] : "";
        }
        private string ChipColor(int i) { return _filter == i ? "#FFF2A8FF" : "#A89878FF"; }
        private bool ChipVisible(int i)
        {
            if (_mode == BatchPromoteMode.Enlist) return i >= 0 && i < 3;
            return i >= 0 && i < 6;
        }
        [DataSourceProperty] public string Chip1Label { get { return ChipLabel(0); } }
        [DataSourceProperty] public string Chip2Label { get { return ChipLabel(1); } }
        [DataSourceProperty] public string Chip3Label { get { return ChipLabel(2); } }
        [DataSourceProperty] public string Chip4Label { get { return ChipLabel(3); } }
        [DataSourceProperty] public string Chip5Label { get { return ChipLabel(4); } }
        [DataSourceProperty] public string Chip6Label { get { return ChipLabel(5); } }
        [DataSourceProperty] public string Chip1Color { get { return ChipColor(0); } }
        [DataSourceProperty] public string Chip2Color { get { return ChipColor(1); } }
        [DataSourceProperty] public string Chip3Color { get { return ChipColor(2); } }
        [DataSourceProperty] public string Chip4Color { get { return ChipColor(3); } }
        [DataSourceProperty] public string Chip5Color { get { return ChipColor(4); } }
        [DataSourceProperty] public string Chip6Color { get { return ChipColor(5); } }
        [DataSourceProperty] public bool Chip1Visible { get { return ChipVisible(0); } }
        [DataSourceProperty] public bool Chip2Visible { get { return ChipVisible(1); } }
        [DataSourceProperty] public bool Chip3Visible { get { return ChipVisible(2); } }
        [DataSourceProperty] public bool Chip4Visible { get { return ChipVisible(3); } }
        [DataSourceProperty] public bool Chip5Visible { get { return ChipVisible(4); } }
        [DataSourceProperty] public bool Chip6Visible { get { return ChipVisible(5); } }
        [DataSourceProperty] public bool Chip1Selected { get { return _filter == 0; } }
        [DataSourceProperty] public bool Chip2Selected { get { return _filter == 1; } }
        [DataSourceProperty] public bool Chip3Selected { get { return _filter == 2; } }
        [DataSourceProperty] public bool Chip4Selected { get { return _filter == 3; } }
        [DataSourceProperty] public bool Chip5Selected { get { return _filter == 4; } }
        [DataSourceProperty] public bool Chip6Selected { get { return _filter == 5; } }
        [DataSourceProperty] public bool SortMeritSelected { get { return _sortMode == 0; } }
        [DataSourceProperty] public bool SortKillsSelected { get { return _sortMode == 1; } }
        [DataSourceProperty] public bool SortServiceSelected { get { return _sortMode == 2; } }
        [DataSourceProperty] public string SortMeritColor { get { return _sortMode == 0 ? "#FFF2A8FF" : "#A89878FF"; } }
        [DataSourceProperty] public string SortKillsColor { get { return _sortMode == 1 ? "#FFF2A8FF" : "#A89878FF"; } }
        [DataSourceProperty] public string SortServiceColor { get { return _sortMode == 2 ? "#FFF2A8FF" : "#A89878FF"; } }

        private static int SafeTier(CharacterObject c)
        {
            try { return c != null ? c.Tier : 0; } catch { return 0; }
        }
        private static string SafeName(VeteranRecord r, CharacterObject c, string fallback)
        {
            try { if (!string.IsNullOrEmpty(r.DisplayName)) return r.DisplayName; } catch { }
            try { if (c != null && c.Name != null) { string s = c.Name.ToString(); if (!string.IsNullOrEmpty(s)) return s; } } catch { }
            return !string.IsNullOrEmpty(r.TroopId) ? r.TroopId : fallback;
        }
        private static string SafeRole(VeteranRecord r, CharacterObject c)
        {
            try
            {
                string role = MeritMod.Retainer.RetainerPoolService.NormalizeRole(r.RetainerRole);
                if (!string.IsNullOrEmpty(role)) return role;
                if (r.IsRetainer) return MeritMod.Retainer.RetainerConstants.RoleInfantry;
                return MeritMod.Retainer.RetainerService.DefaultRoleFor(c);
            }
            catch { return ""; }
        }

        private bool ModeEligible(VeteranRecord r)
        {
            if (r == null || string.IsNullOrEmpty(r.InstanceId)) return false;
            if (!r.IsAlive || r.IsPromoted) return false;
            if (r.LocationId != MeritDataManager.PlayerPartyLocation) return false;
            if (_mode == BatchPromoteMode.Enlist) return !r.IsRetainer;
            return r.IsRetainer;
        }

        private void ReloadSource()
        {
            _all = new List<Candidate>();
            try
            {
                IEnumerable<VeteranRecord> src = MeritDataManager.Veterans ?? new List<VeteranRecord>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var r in src)
                {
                    if (!ModeEligible(r)) continue;
                    if (!seen.Add(r.InstanceId)) continue;
                    CharacterObject ch = GetCharacterObject(r.TroopId);
                    if (ch == null) continue;
                    _all.Add(new Candidate { Record = r, Character = ch, InstanceId = r.InstanceId, Name = SafeName(r, ch, r.InstanceId), RoleId = SafeRole(r, ch), Tier = SafeTier(ch) });
                }
                // 清掉已不在权威候选源里的勾选（如已阵亡/离队/已转化）；其余保留
                var eligibleIds = new HashSet<string>(_all.Select(x => x.InstanceId), StringComparer.Ordinal);
                _selected.RemoveWhere(id => !eligibleIds.Contains(id));
                MeritModSubModule.LogInfo(string.Format("[批量面板] 模式={0} 候选={1}", _mode, _all.Count));
            }
            catch (Exception ex) { MeritModSubModule.LogError("[批量面板] 收集候选异常", ex); }
        }

        private bool MatchFilter(Candidate c)
        {
            if (c == null) return false;
            if (_mode == BatchPromoteMode.Enlist)
            {
                if (_filter == 1) return c.Record.MeritScore >= PromotionThreshold;
                if (_filter == 2) return c.Tier >= 5;
                return true;
            }
            if (_mode == BatchPromoteMode.Promote)
            {
                if (_filter == 1) return c.Record.MeritScore >= PromotionThreshold;
            }
            else if (_mode == BatchPromoteMode.Release)
            {
                if (_filter == 1) return c.Record.MeritScore < PromotionThreshold;
            }
            if (_filter >= 2)
            {
                string[] ids;
                try { ids = MeritMod.Retainer.RetainerGroupService.GetRoleIds(); } catch { ids = null; }
                int ri = _filter - 2;
                if (ids == null || ri < 0 || ri >= ids.Length) return false;
                return string.Equals(c.RoleId, ids[ri], StringComparison.Ordinal);
            }
            return true;
        }
        private bool MatchSearch(Candidate c)
        {
            string q = (_searchText ?? "").Trim();
            if (q.Length == 0) return true;
            string nm = c.Name ?? "";
            return nm.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        private List<Candidate> BuildProjection()
        {
            IEnumerable<Candidate> q = _all.Where(c => MatchFilter(c) && MatchSearch(c));
            if (_sortMode == 1) q = q.OrderByDescending(c => c.Record.TotalKills).ThenBy(c => c.InstanceId, StringComparer.Ordinal);
            else if (_sortMode == 2) q = q.OrderByDescending(c => c.Record.ServiceDays).ThenBy(c => c.InstanceId, StringComparer.Ordinal);
            else q = q.OrderByDescending(c => c.Record.MeritScore).ThenBy(c => c.InstanceId, StringComparer.Ordinal);
            return q.ToList();
        }

        private void RebuildView()
        {
            var view = BuildProjection();
            var list = new MBBindingList<BatchPromoteItemVM>();
            foreach (var c in view)
            {
                var item = new BatchPromoteItemVM(c.Record, c.Character);
                item.IsChecked = _selected.Contains(c.InstanceId);
                list.Add(item);
            }
            _candidates = list;
            OnPropertyChanged(nameof(Candidates));
            OnPropertyChanged(nameof(NoCandidates));
            NotifySelectionChanged();
        }
        private void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(HintText));
        }
        private void NotifyChips()
        {
            for (int i = 0; i < 6; i++)
            {
                OnPropertyChanged("Chip" + (i + 1) + "Label");
                OnPropertyChanged("Chip" + (i + 1) + "Color");
                OnPropertyChanged("Chip" + (i + 1) + "Visible");
                OnPropertyChanged("Chip" + (i + 1) + "Selected");
            }
        }

        public void ToggleItem(BatchPromoteItemVM item)
        {
            if (item == null || item.Record == null) return;
            string id = item.Record.InstanceId;
            if (string.IsNullOrEmpty(id)) return;
            if (_selected.Contains(id)) { _selected.Remove(id); item.IsChecked = false; }
            else { _selected.Add(id); item.IsChecked = true; }
            NotifySelectionChanged();
        }

        /// <summary>全选当前筛选：只加当前可见候选的 InstanceId；隐藏已选保留。</summary>
        public void ExecuteSelectAll()
        {
            if (_candidates == null) return;
            foreach (var c in _candidates)
            {
                if (c == null || c.Record == null || string.IsNullOrEmpty(c.Record.InstanceId)) continue;
                _selected.Add(c.Record.InstanceId);
                c.IsChecked = true;
            }
            NotifySelectionChanged();
        }
        /// <summary>反选：只切当前可见候选；隐藏已选原样保留。</summary>
        public void ExecuteInvert()
        {
            if (_candidates == null) return;
            foreach (var c in _candidates)
            {
                if (c == null || c.Record == null || string.IsNullOrEmpty(c.Record.InstanceId)) continue;
                string id = c.Record.InstanceId;
                if (_selected.Contains(id)) { _selected.Remove(id); c.IsChecked = false; }
                else { _selected.Add(id); c.IsChecked = true; }
            }
            NotifySelectionChanged();
        }
        /// <summary>清空=全清（含隐藏已选）。</summary>
        public void ExecuteSelectNone()
        {
            _selected.Clear();
            if (_candidates != null) foreach (var c in _candidates) { if (c != null) c.IsChecked = false; }
            NotifySelectionChanged();
        }
        public void ExecuteClearSearch() { SearchText = ""; }

        public void ExecuteChip1() { SetFilter(0); }
        public void ExecuteChip2() { SetFilter(1); }
        public void ExecuteChip3() { SetFilter(2); }
        public void ExecuteChip4() { SetFilter(3); }
        public void ExecuteChip5() { SetFilter(4); }
        public void ExecuteChip6() { SetFilter(5); }
        private void SetFilter(int f)
        {
            if (!ChipVisible(f) || _filter == f) return;
            _filter = f;
            RebuildView();
            NotifyChips();
        }
        public void ExecuteSortMerit() { SetSort(0); }
        public void ExecuteSortKills() { SetSort(1); }
        public void ExecuteSortService() { SetSort(2); }
        private void SetSort(int s)
        {
            if (_sortMode == s) return;
            _sortMode = s;
            RebuildView();
            OnPropertyChanged(nameof(SortMeritColor));
            OnPropertyChanged(nameof(SortKillsColor));
            OnPropertyChanged(nameof(SortServiceColor));
            OnPropertyChanged(nameof(SortMeritSelected));
            OnPropertyChanged(nameof(SortKillsSelected));
            OnPropertyChanged(nameof(SortServiceSelected));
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
            NotifySelectionChanged();
        }

        private List<VeteranRecord> CurrentEligibleByIds(HashSet<string> approved, bool requireThreshold)
        {
            var result = new List<VeteranRecord>();
            if (approved == null || approved.Count == 0) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<VeteranRecord> src = MeritDataManager.Veterans ?? new List<VeteranRecord>();
            foreach (var r in src)
            {
                if (!ModeEligible(r)) continue;
                if (!approved.Contains(r.InstanceId)) continue;
                if (requireThreshold && r.MeritScore < PromotionThreshold) continue;
                if (!seen.Add(r.InstanceId)) continue;
                result.Add(r);
            }
            return result;
        }

        private void RefreshAfterSubmit()
        {
            _selected.Clear();
            ReloadSource();
            RebuildView();
            try { if (MeritPanelVM.Current != null) MeritPanelVM.Current.RefreshAfterBatchOperation(); } catch (Exception ex) { MeritModSubModule.LogError("[批量面板] 刷新士兵面板异常", ex); }
        }

        public void ExecuteBegin() { ExecuteConfirm(); }
        public void ExecuteConfirm()
        {
            if (_confirming) return;
            _confirming = true;
            try
            {
                if (_mode == BatchPromoteMode.Enlist) ConfirmEnlist();
                else if (_mode == BatchPromoteMode.Promote) ConfirmPromote();
                else ConfirmRelease();
            }
            catch (Exception ex) { MeritModSubModule.LogError("[批量面板] 确认异常 mode=" + _mode, ex); }
            finally { _confirming = false; }
        }

        private void ConfirmEnlist()
        {
            var approved = new HashSet<string>(_selected, StringComparer.Ordinal);
            if (approved.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("先勾选要编入的亲兵候选士兵")); return; }
            var picked = CurrentEligibleByIds(approved, false);
            if (picked.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("勾选的士兵当前已不满足编入条件（可能已离队/阵亡/转化）")); RefreshAfterSubmit(); return; }
            int skipped = approved.Count - picked.Count;
            int ok = 0; string reason = null;
            foreach (var rec in picked)
            {
                string why;
                if (MeritMod.Retainer.RetainerService.TryEnlist(rec, out why)) ok++;
                else { reason = why; break; }
            }
            string msg = string.Format("批量编入：勾选 {0}，确认时合格 {1}，成功编入 {2}{3}{4}", approved.Count, picked.Count, ok,
                skipped > 0 ? "，确认前失效跳过 " + skipped : "",
                string.IsNullOrEmpty(reason) ? "" : "，首错停止：" + reason);
            InformationManager.DisplayMessage(new InformationMessage(msg));
            MeritDebug.Log("批量编入", string.Format("批准={0} | 确认时合格={1} | 尝试={2} | 成功={3} | 首错={4}", approved.Count, picked.Count, Math.Min(picked.Count, ok + (string.IsNullOrEmpty(reason) ? 0 : 1)), ok, reason ?? "无"));
            RefreshAfterSubmit();
        }

        private void ConfirmPromote()
        {
            if (MeritBatchService.IsRunning) { InformationManager.DisplayMessage(new InformationMessage("上一批还在处理中，请稍候")); return; }
            var approved = new HashSet<string>(_selected, StringComparer.Ordinal);
            if (approved.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("先勾选要晋升的亲兵")); return; }
            string prefix = string.IsNullOrEmpty(_titlePrefix) ? "" : _titlePrefix.Trim();
            if (prefix.Length > 20) { InformationManager.DisplayMessage(new InformationMessage("称号不能超过20个字符")); return; }
            var picked = CurrentEligibleByIds(approved, true);
            if (picked.Count == 0)
            {
                InformationManager.DisplayMessage(new InformationMessage(string.Format("所选亲兵当前均未达晋升门槛（战功 ≥ {0}）或已失效", PromotionThreshold)));
                RefreshAfterSubmit();
                return;
            }
            if (picked.Count < approved.Count)
            {
                InformationManager.DisplayMessage(new InformationMessage(string.Format("批量晋升：确认时跳过 {0} 人（战功不足 {1} 或已失效）", approved.Count - picked.Count, PromotionThreshold)));
            }
            var identity = _identity == 1 ? SquireManager.PromoteIdentity.Lord : (_identity == 2 ? SquireManager.PromoteIdentity.Companion : SquireManager.PromoteIdentity.Squire);
            MeritBatchService.BeginPromote(picked, identity, string.IsNullOrEmpty(prefix) ? null : prefix);
            bool started = MeritBatchService.IsRunning;
            MeritDebug.Log("批量晋升", string.Format("批准={0} | 确认时达门槛={1} | 身份={2} | 称号={3} | 已排队={4}", approved.Count, picked.Count, SquireManager.GetIdentityName(identity), string.IsNullOrEmpty(prefix) ? "(自动)" : prefix, started));
            if (started)
            {
                RefreshAfterSubmit();
                BatchPromotePanelManager.Close();
            }
        }

        private void ConfirmRelease()
        {
            var approved = new HashSet<string>(_selected, StringComparer.Ordinal);
            if (approved.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("先勾选要放回在役亲兵")); return; }
            var picked = CurrentEligibleByIds(approved, false);
            if (picked.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("勾选的亲兵当前已不满足放回条件（仅玩家主队在役亲兵）")); RefreshAfterSubmit(); return; }
            int attempted, success, failure; string firstReason;
            MeritMod.Retainer.RetainerService.TryReleaseBatch(picked, out attempted, out success, out failure, out firstReason);
            string msg = string.Format("批量放回：勾选 {0}，确认时合格 {1}，尝试 {2}，成功 {3}，失败 {4}{5}", approved.Count, picked.Count, attempted, success, failure, failure > 0 ? "（首因：" + (firstReason ?? "未知") + "）" : "");
            InformationManager.DisplayMessage(new InformationMessage(msg));
            MeritDebug.Log("批量放回", string.Format("批准={0} | 确认时合格={1} | 尝试={2} | 成功={3} | 失败={4} | 首因={5}", approved.Count, picked.Count, attempted, success, failure, firstReason ?? "无"));
            RefreshAfterSubmit();
        }

        public void ExecuteClose() { BatchPromotePanelManager.Close(); }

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