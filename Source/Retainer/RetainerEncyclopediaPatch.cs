using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.Items;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.List;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.Pages;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Retainer
{
    public static class RetainerEncyclopediaPresenter
    {
        private sealed class PageState
        {
            public string SelectedSquadId = "";
            public bool ForceOverview;
            public readonly Dictionary<EncyclopediaUnitVM, string> NodeTargets = new Dictionary<EncyclopediaUnitVM, string>();
        }
        private sealed class NodeRef
        {
            public EncyclopediaUnitPageVM Page;
            public string SquadId;
        }
        private sealed class NavToken
        {
            public long Id;
            public string SquadId;
            public bool ForceOverview;
            public int Tick;
        }
        private sealed class TupleRefComparer : IEqualityComparer<Tuple<string, object>>
        {
            public bool Equals(Tuple<string, object> a, Tuple<string, object> b) { return ReferenceEquals(a, b); }
            public int GetHashCode(Tuple<string, object> o) { return RuntimeHelpers.GetHashCode(o); }
        }
        private sealed class NavigatorHistoryState
        {
            public readonly Dictionary<Tuple<string, object>, string> SquadByTuple = new Dictionary<Tuple<string, object>, string>(new TupleRefComparer());
        }
        private sealed class QuickNavigationState { public EncyclopediaListVM List; }

        private static readonly ConditionalWeakTable<EncyclopediaUnitPageVM, PageState> PageStates = new ConditionalWeakTable<EncyclopediaUnitPageVM, PageState>();
        private static readonly ConditionalWeakTable<EncyclopediaUnitVM, NodeRef> NodeRefs = new ConditionalWeakTable<EncyclopediaUnitVM, NodeRef>();
        private static readonly ConditionalWeakTable<EncyclopediaNavigatorVM, NavigatorHistoryState> NavigatorStates = new ConditionalWeakTable<EncyclopediaNavigatorVM, NavigatorHistoryState>();
        private static readonly ConditionalWeakTable<EncyclopediaContentPageVM, QuickNavigationState> QuickNavigationLists = new ConditionalWeakTable<EncyclopediaContentPageVM, QuickNavigationState>();
        private static readonly object TokenLock = new object();
        private static readonly List<NavToken> PendingTokens = new List<NavToken>();
        private static long _tokenSeq;
        private static readonly string[] SkillNames = new string[] { "单手", "双手", "长杆", "弓", "弩", "投掷", "骑术", "跑动" };
        internal const string SquadListIdPrefix = "merit_squad_";
        private const int TokenTtlMs = 3000;

        private static PageState StateOf(EncyclopediaUnitPageVM page)
        {
            if (page == null) return null;
            return PageStates.GetValue(page, k => new PageState());
        }
        private static NavigatorHistoryState NavStateOf(EncyclopediaNavigatorVM nav)
        {
            return nav == null ? null : NavigatorStates.GetValue(nav, k => new NavigatorHistoryState());
        }
        private static SkillObject SkillAt(int i)
        {
            switch (i)
            {
                case 0: return DefaultSkills.OneHanded;
                case 1: return DefaultSkills.TwoHanded;
                case 2: return DefaultSkills.Polearm;
                case 3: return DefaultSkills.Bow;
                case 4: return DefaultSkills.Crossbow;
                case 5: return DefaultSkills.Throwing;
                case 6: return DefaultSkills.Riding;
                default: return DefaultSkills.Athletics;
            }
        }
        internal static bool IsRetainerPage(EncyclopediaUnitPageVM page)
        {
            try { var c = page == null ? null : page.Obj as CharacterObject; return c != null && RetainerConstants.IsRetainerTroopId(c.StringId); }
            catch { return false; }
        }
        private static bool IsVirtualSquadPage(EncyclopediaUnitPageVM page)
        {
            try
            {
                if (!IsRetainerPage(page)) return false;
                RetainerEncyclopediaMixin mixin;
                if (RetainerEncyclopediaMixin.Instances.TryGetValue(page, out mixin) && mixin != null && !string.IsNullOrEmpty(mixin.SelectedSquadId)) return true;
                PageState st; return PageStates.TryGetValue(page, out st) && st != null && !string.IsNullOrEmpty(st.SelectedSquadId);
            }
            catch { return false; }
        }
        internal static void InitPageState(EncyclopediaUnitPageVM page, string squadId, bool forceOverview)
        {
            var st = StateOf(page); if (st == null) return;
            st.SelectedSquadId = forceOverview ? "" : (squadId ?? "");
            st.ForceOverview = forceOverview;
        }
        private static void SetSelectedSquad(EncyclopediaUnitPageVM page, RetainerEncyclopediaMixin mixin, string squadId)
        {
            squadId = squadId ?? "";
            if (mixin != null) mixin.SelectedSquadId = squadId;
            var st = StateOf(page); if (st != null) { st.SelectedSquadId = squadId; if (!string.IsNullOrEmpty(squadId)) st.ForceOverview = false; }
        }

        // ---------- navigation token queue (short-lived, one-shot, no single-slot TTL display) ----------
        private static void PurgeTokensLocked()
        {
            int now = Environment.TickCount;
            for (int i = PendingTokens.Count - 1; i >= 0; i--)
            {
                NavToken t = PendingTokens[i]; int age = unchecked(now - t.Tick);
                if (age < 0 || age > TokenTtlMs) { PendingTokens.RemoveAt(i); try { MeritModSubModule.LogInfo("[百科亲兵] 导航令牌超时清理 token=" + t.Id + " squad=" + (t.SquadId ?? "")); } catch { } }
            }
            while (PendingTokens.Count > 8) { NavToken old = PendingTokens[0]; PendingTokens.RemoveAt(0); try { MeritModSubModule.LogInfo("[百科亲兵] 导航令牌队列溢出淘汰 token=" + old.Id); } catch { } }
        }
        private static void QueueToken(string squadId, bool forceOverview)
        {
            lock (TokenLock)
            {
                PurgeTokensLocked();
                PendingTokens.Add(new NavToken { Id = ++_tokenSeq, SquadId = squadId ?? "", ForceOverview = forceOverview, Tick = Environment.TickCount });
            }
        }
        public static bool TryTakePendingToken(out string squadId, out bool forceOverview)
        {
            squadId = ""; forceOverview = false;
            lock (TokenLock)
            {
                PurgeTokensLocked();
                if (PendingTokens.Count == 0) return false;
                NavToken t = PendingTokens[PendingTokens.Count - 1]; PendingTokens.RemoveAt(PendingTokens.Count - 1);
                squadId = t.SquadId ?? ""; forceOverview = t.ForceOverview; return true;
            }
        }
        private static NavToken PeekPendingToken()
        {
            lock (TokenLock)
            {
                PurgeTokensLocked();
                return PendingTokens.Count == 0 ? null : PendingTokens[PendingTokens.Count - 1];
            }
        }
        internal static string PeekPendingForHistory()
        {
            NavToken t = PeekPendingToken();
            return t != null && !t.ForceOverview ? (t.SquadId ?? "") : "";
        }

        // ---------- representative data / list / filter / sort ----------
        private static string BuildSquadInfoText(RetainerSquadDisplayData row, CharacterObject rep)
        {
            if (row == null) return "亲兵小组";
            string name = string.IsNullOrEmpty(row.SquadName) ? "未命名小组" : row.SquadName;
            string role = "";
            try { role = RetainerGroupService.GetRoleDisplayName(row.RoleId); } catch { }
            string s = "亲兵小组：" + name + (string.IsNullOrEmpty(role) ? "" : "（" + role + " · 亲兵）") + "\n人数：" + row.Count + " 人（主队存活在役亲兵）";
            if (!string.IsNullOrEmpty(row.AvgSummaryText)) s += "\n" + row.AvgSummaryText;
            s += "\n代表配装：";
            var items = new List<string>();
            try
            {
                if (row.Equipment != null) for (int i = 0; i < 12; i++) { EquipmentElement el = row.Equipment[(EquipmentIndex)i]; if (el.Item != null && el.Item.Name != null) items.Add(el.Item.Name.ToString()); }
            }
            catch { }
            s += items.Count == 0 ? "（无）" : string.Join(" / ", items.ToArray());
            if (rep != null) s += "\n（筛选/头像按真实代表兵种 " + (rep.Name != null ? rep.Name.ToString() : rep.StringId) + " 显示）";
            return s;
        }
        /// <summary>升级树节点专用清爽 3 行提示（批次 ④）：不劈数字、不列 8 项斜杠、不列装备全名；列表项详细 Tooltip 仍用 BuildSquadInfoText。</summary>
        private static string BuildTreeNodeHint(RetainerSquadDisplayData row)
        {
            if (row == null) return "亲兵小组";
            string nm = !string.IsNullOrEmpty(row.SquadName) ? row.SquadName : (row.DisplayName ?? "亲兵小组");
            string line1 = nm + " · 兵种人数 " + row.Count;
            string line2 = "最高熟练度：";
            try
            {
                int[] vals = row.AverageSkills;
                if (vals != null && vals.Length > 0)
                {
                    int n = Math.Min(8, vals.Length);
                    var idx = new List<int>();
                    for (int i = 0; i < n; i++) idx.Add(i);
                    // 稳定排序：按数值降序，数值相同按原始技能顺序；直接用完整 int 转字符串，绝不截串
                    idx.Sort((a, b) => { int cmp = vals[b].CompareTo(vals[a]); return cmp != 0 ? cmp : a.CompareTo(b); });
                    int take = Math.Min(3, idx.Count);
                    var parts = new List<string>();
                    for (int k = 0; k < take; k++) parts.Add(SkillNames[idx[k]] + " " + vals[idx[k]].ToString());
                    // C2 抛光：全角分隔+尾随留白，3 位数也不贴右框；完整 int 不截串
                    line2 += string.Join("　", parts.ToArray());
                }
                else line2 += "暂无";
            }
            catch { line2 += "暂无"; }
            return line1 + "\n" + line2 + "\n点击查看完整熟练度与 3D 配装";
        }

        private static void ShowCustomHint(string text, CharacterObject rep)
        {
            try { MBInformationManager.ShowHint(text ?? "亲兵小组"); }
            catch
            {
                // 自定义文本接口不可用时也明确标注代表兵种属性，绝不用代表 Tooltip 冒充小组信息
                try { MBInformationManager.ShowHint("代表兵种属性（小组自定义提示不可用）：" + (rep != null && rep.Name != null ? rep.Name.ToString() : "亲兵")); } catch { }
            }
        }
        public static void EnsureSquadListItems(EncyclopediaListVM list)
        {
            try
            {
                if (list == null || list.Items == null || list.Page == null) return;
                if (!list.Page.HasIdentifierType(typeof(CharacterObject))) return;
                CharacterObject tpl = MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<CharacterObject>(RetainerConstants.TroopId) : null;
                if (tpl == null) return;
                // C2 canonicalize：过滤四新模板的原生列表项（只保留旧 canonical“亲兵”+ 虚拟小组），避免 5 个孤立条目；同时清旧虚拟项
                int firstRemoved = -1;
                for (int i = list.Items.Count - 1; i >= 0; i--)
                {
                    EncyclopediaListItemVM old = list.Items[i];
                    if (old == null) continue;
                    bool virtualItem = old.Id != null && old.Id.StartsWith(SquadListIdPrefix, StringComparison.Ordinal);
                    bool newNative = false;
                    try { CharacterObject oc = old.Object as CharacterObject; if (oc != null && RetainerConstants.IsRetainerTroopId(oc.StringId) && !string.Equals(oc.StringId, RetainerConstants.TroopId, StringComparison.Ordinal)) newNative = true; } catch { }
                    if (virtualItem || newNative) { list.Items.RemoveAt(i); if (newNative) firstRemoved = i; }
                }
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                if (rows.Count == 0) { if (firstRemoved >= 0) ResortWithCurrentController(list); return; }
                string typeName = Campaign.Current.EncyclopediaManager.GetIdentifier(typeof(CharacterObject));
                int insertAt = list.Items.Count;
                bool anchored = false;
                for (int i = 0; i < list.Items.Count; i++) if (list.Items[i] != null && object.ReferenceEquals(list.Items[i].Object, tpl)) { insertAt = i + 1; anchored = true; break; }
                if (!anchored && firstRemoved >= 0) insertAt = Math.Max(0, Math.Min(firstRemoved, list.Items.Count));
                for (int i = 0; i < rows.Count; i++)
                {
                    RetainerSquadDisplayData row = rows[i];
                    if (row == null || string.IsNullOrEmpty(row.SquadId)) continue;
                    CharacterObject rep = row.Representative ?? tpl;
                    string id = SquadListIdPrefix + row.SquadId;
                    RetainerSquadDisplayData captured = row; CharacterObject capturedRep = rep;
                    Action tip = () => ShowCustomHint(BuildSquadInfoText(captured, capturedRep), capturedRep);
                    var raw = new EncyclopediaListItem(rep, row.DisplayName ?? "亲兵", "", id, typeName, true, tip);
                    var vm = new EncyclopediaListItemVM(raw);
                    try { vm.IsBookmarked = false; } catch { }
                    try { vm.IsFiltered = list.Page.IsFiltered(rep); } catch { }
                    if (insertAt < 0 || insertAt > list.Items.Count) insertAt = list.Items.Count;
                    list.Items.Insert(insertAt, vm); insertAt++;
                }
                ResortWithCurrentController(list);
            }
            catch (Exception ex) { MeritModSubModule.LogError("百科亲兵列表注入异常", ex); }
        }
        private static void ResortWithCurrentController(EncyclopediaListVM list)
        {
            try
            {
                if (list == null || list.Items == null || list.SortController == null) return;
                var selection = list.SortController.SortSelection;
                if (selection == null || selection.SelectedItem == null) return;
                EncyclopediaListItemComparer comparer = selection.SelectedItem.Comparer;
                if (comparer == null) return;
                // 不调用 SetSortSelection（会重置方向/UI）；用当前 comparer 直接重排并刷新 ComparedValue，保留当前方向与选中。
                list.Items.Sort(comparer);
                for (int i = 0; i < list.Items.Count; i++)
                {
                    EncyclopediaListItemVM it = list.Items[i];
                    if (it == null) continue;
                    try { if (it.ListItem.Id != null && it.ListItem.Id.StartsWith(SquadListIdPrefix, StringComparison.Ordinal)) it.IsBookmarked = false; } catch { }
                    try { it.SetComparedValue(comparer.SortController.Comparer); } catch { }
                }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵列表重排异常", ex); } catch { } }
        }

        // ---------- page / tree / tooltip ----------
        public static void ApplyPage(EncyclopediaUnitPageVM page, RetainerEncyclopediaMixin mixin)
        {
            try
            {
                if (!IsRetainerPage(page)) return;
                if (mixin == null)
                {
                    RetainerEncyclopediaMixin found;
                    if (!RetainerEncyclopediaMixin.Instances.TryGetValue(page, out found)) return;
                    mixin = found;
                }
                var st = StateOf(page);
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                string wanted = mixin.SelectedSquadId ?? "";
                bool forceOverview = st != null && st.ForceOverview;
                if (forceOverview) { SetSelectedSquad(page, mixin, ""); st.ForceOverview = false; ApplyOverview(page, mixin); return; }
                if (rows.Count == 0) { SetSelectedSquad(page, mixin, ""); mixin.SetLines(false, "", null); return; }
                RetainerSquadDisplayData chosen = null;
                if (!string.IsNullOrEmpty(wanted))
                {
                    for (int i = 0; i < rows.Count; i++) if (rows[i] != null && rows[i].SquadId == wanted) { chosen = rows[i]; break; }
                    if (chosen == null)
                    {
                        try { MeritModSubModule.LogInfo("[百科亲兵] 目标小组已不存在，回退模板总览：" + wanted); } catch { }
                        SetSelectedSquad(page, mixin, ""); ApplyOverview(page, mixin); return;
                    }
                }
                if (chosen == null) { SetSelectedSquad(page, mixin, ""); ApplyOverview(page, mixin); return; }
                SetSelectedSquad(page, mixin, chosen.SquadId);
                ApplySquad(page, mixin, rows, chosen);
            }
            catch (Exception ex) { MeritModSubModule.LogError("百科亲兵页应用异常", ex); }
        }
        private static void ApplySquad(EncyclopediaUnitPageVM page, RetainerEncyclopediaMixin mixin, List<RetainerSquadDisplayData> rows, RetainerSquadDisplayData row)
        {
            CharacterObject baseChar = page.Obj as CharacterObject;
            if (baseChar == null || row == null) return;
            SetSelectedSquad(page, mixin, row.SquadId ?? "");
            page.NameText = row.DisplayName ?? "亲兵";
            var skills = new MBBindingList<EncyclopediaSkillVM>();
            for (int i = 0; i < 8; i++)
            {
                int v = row.AverageSkills != null && i < row.AverageSkills.Length ? row.AverageSkills[i] : 0;
                skills.Add(new EncyclopediaSkillVM(SkillAt(i), v));
            }
            page.Skills = skills;
            if (row.Equipment != null) { try { page.UnitCharacter.SetEquipment(row.Equipment); } catch (Exception ex) { MeritModSubModule.LogError("百科亲兵预览装备设置异常", ex); } }
            var lines = new string[8];
            for (int i = 0; i < 8; i++) { int v = row.AverageSkills != null && i < row.AverageSkills.Length ? row.AverageSkills[i] : 0; lines[i] = SkillNames[i] + " " + v; }
            mixin.SetLines(true, "小组平均熟练度", lines);
            BuildTree(page, baseChar, rows, row.SquadId);
            // Phase 1: 虚拟小组页强制非原生收藏态；原生收藏写入被 ExecuteSwitchBookmarkedState 前缀拦截。
            try { page.IsBookmarked = false; } catch { }
            try { var m = typeof(EncyclopediaPageVM).GetMethod("UpdateBookmarkHintText", BindingFlags.NonPublic | BindingFlags.Instance); if (m != null) m.Invoke(page, null); } catch { }
            RefreshQuickNavigation(page);
        }
        private static void BuildTree(EncyclopediaUnitPageVM page, CharacterObject baseChar, List<RetainerSquadDisplayData> rows, string activeSquadId)
        {
            var st = StateOf(page); if (st != null) st.NodeTargets.Clear();
            var root = new EncyclopediaTroopTreeNodeVM(baseChar, baseChar, false);
            root.Unit.NameText = "亲兵总览";
            root.IsActiveUnit = string.IsNullOrEmpty(activeSquadId);
            root.Unit.IsActiveUnit = root.IsActiveUnit;
            RegisterNode(page, root.Unit, "");
            var branches = new MBBindingList<EncyclopediaTroopTreeNodeVM>();
            for (int i = 0; i < rows.Count; i++)
            {
                RetainerSquadDisplayData row = rows[i]; if (row == null) continue;
                var node = new EncyclopediaTroopTreeNodeVM(baseChar, baseChar, false);
                node.Unit.NameText = (row.DisplayName ?? "亲兵") + "\n（" + row.Count + "人）";
                if (row.Portrait != null) node.Unit.ImageIdentifier = row.Portrait;
                node.IsActiveUnit = row.SquadId == activeSquadId;
                node.Unit.IsActiveUnit = node.IsActiveUnit;
                branches.Add(node);
                RegisterNode(page, node.Unit, row.SquadId ?? "");
            }
            root.Branch = branches;
            page.Tree = root;
        }
        private static void RegisterNode(EncyclopediaUnitPageVM page, EncyclopediaUnitVM unit, string squadId)
        {
            if (unit == null) return;
            var st = StateOf(page); if (st != null) st.NodeTargets[unit] = squadId ?? "";
            NodeRefs.Remove(unit); NodeRefs.Add(unit, new NodeRef { Page = page, SquadId = squadId ?? "" });
        }
        private static bool TryResolveNode(EncyclopediaUnitVM unit, out EncyclopediaUnitPageVM page, out string squadId, out bool hit)
        {
            page = null; squadId = ""; hit = false;
            try
            {
                if (unit == null) return false;
                NodeRef r; if (!NodeRefs.TryGetValue(unit, out r) || r == null || r.Page == null) return false;
                page = r.Page; if (!IsRetainerPage(page)) return false;
                PageState st; if (page == null || !PageStates.TryGetValue(page, out st) || st == null) return false;
                string sid; if (!st.NodeTargets.TryGetValue(unit, out sid)) return false;
                squadId = sid ?? ""; hit = true; return true;
            }
            catch { return false; }
        }
        public static bool HandleExecuteLink(EncyclopediaUnitVM unit)
        {
            try
            {
                EncyclopediaUnitPageVM page; string squadId; bool hit;
                if (!TryResolveNode(unit, out page, out squadId, out hit) || !hit) return true;
                RetainerEncyclopediaMixin mixin;
                if (!RetainerEncyclopediaMixin.Instances.TryGetValue(page, out mixin)) return false;
                if (string.IsNullOrEmpty(squadId)) { ApplyOverview(page, mixin); return false; }
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] != null && rows[i].SquadId == squadId) { SetSelectedSquad(page, mixin, squadId); ApplySquad(page, mixin, rows, rows[i]); return false; }
                }
                try { MeritModSubModule.LogInfo("[百科亲兵] 树节点目标小组已不存在，回退模板总览：" + squadId); } catch { }
                ApplyOverview(page, mixin);
                return false;
            }
            catch (Exception ex) { MeritModSubModule.LogError("百科亲兵分支点击异常", ex); return false; }
        }
        private static void ApplyOverview(EncyclopediaUnitPageVM page, RetainerEncyclopediaMixin mixin)
        {
            try
            {
                CharacterObject baseChar = page.Obj as CharacterObject; if (baseChar == null) return;
                SetSelectedSquad(page, mixin, "");
                page.NameText = baseChar.Name != null ? baseChar.Name.ToString() : "亲兵";
                var skills = new MBBindingList<EncyclopediaSkillVM>();
                var lines = new string[8];
                for (int i = 0; i < 8; i++) { int v = baseChar.GetSkillValue(SkillAt(i)); skills.Add(new EncyclopediaSkillVM(SkillAt(i), v)); lines[i] = SkillNames[i] + " " + v; }
                page.Skills = skills;
                Equipment eq = null; try { eq = RetainerDisplayEquipmentService.GetBaseBattleClone(); } catch { }
                if (eq != null) { try { page.UnitCharacter.SetEquipment(eq); } catch { } }
                mixin.SetLines(true, "", lines, false); // 根总览去掉悬空长标题且隐藏标题控件（不留空框压字）
                var rows = RetainerSquadDisplayService.BuildMainPartyRows();
                BuildTree(page, baseChar, rows, "");
                RefreshQuickNavigation(page);
            }
            catch (Exception ex) { MeritModSubModule.LogError("百科亲兵总览应用异常", ex); }
        }
        public static bool HandleHint(EncyclopediaUnitVM unit)
        {
            try
            {
                EncyclopediaUnitPageVM page; string squadId; bool hit;
                if (!TryResolveNode(unit, out page, out squadId, out hit) || !hit) return true;
                if (string.IsNullOrEmpty(squadId))
                {
                    MBInformationManager.ShowHint("点击下方小组，查看完整熟练度与 3D 配装。");
                    return false;
                }
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] != null && rows[i].SquadId == squadId)
                    {
                        ShowCustomHint(BuildTreeNodeHint(rows[i]), rows[i].Representative);
                        return false;
                    }
                }
                return true;
            }
            catch { return true; }
        }

        // ---------- linker / names / bookmark ----------
        public static bool HandleGoToLink(string pageType, ref string stringID)
        {
            try
            {
                // C2 canonicalize：四新模板（及旧模板）的百科链接统一规范到唯一旧根页，再进入亲兵总览/小组树
                if (RetainerConstants.IsRetainerTroopId(stringID))
                {
                    stringID = RetainerConstants.TroopId;
                    return true;
                }
                if (string.IsNullOrEmpty(stringID) || !stringID.StartsWith(SquadListIdPrefix, StringComparison.Ordinal)) return true;
                string squadId = stringID.Substring(SquadListIdPrefix.Length);
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                for (int i = 0; i < rows.Count; i++) if (rows[i] != null && rows[i].SquadId == squadId) { QueueToken(squadId, false); stringID = RetainerConstants.TroopId; return true; }
                try { MeritModSubModule.LogInfo("[百科亲兵] 跳转目标小组已不存在，取消打开：" + squadId); } catch { }
                return false;
            }
            catch (Exception ex) { MeritModSubModule.LogError("百科亲兵列表点击跳转异常", ex); return true; }
        }
        public static bool HandleBookmarkSwitch(EncyclopediaUnitPageVM page)
        {
            try
            {
                if (!IsVirtualSquadPage(page)) return true;
                try { page.IsBookmarked = false; } catch { }
                try { var m = typeof(EncyclopediaPageVM).GetMethod("UpdateBookmarkHintText", BindingFlags.NonPublic | BindingFlags.Instance); if (m != null) m.Invoke(page, null); } catch { }
                try { MeritModSubModule.LogInfo("[百科亲兵] Phase1 已拦截虚拟小组页原生收藏写入（零 ViewDataTracker 变更）"); } catch { }
                return false;
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵收藏拦截异常", ex); } catch { } return false; }
        }
        public static void HandleGetName(EncyclopediaUnitPageVM page, ref string result)
        {
            try
            {
                if (!IsRetainerPage(page)) return;
                RetainerEncyclopediaMixin mixin;
                if (!RetainerEncyclopediaMixin.Instances.TryGetValue(page, out mixin) || mixin == null) return;
                if (string.IsNullOrEmpty(mixin.SelectedSquadId)) return;
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                for (int i = 0; i < rows.Count; i++) if (rows[i] != null && rows[i].SquadId == mixin.SelectedSquadId) { result = rows[i].DisplayName ?? result; return; }
            }
            catch { }
        }

        // ---------- search ----------
        public static void OnPostfixSearch(EncyclopediaNavigatorVM nav, bool isAppending, bool isPasted)
        {
            try
            {
                if (nav == null || nav.SearchResults == null) return;
                string searchText = nav.SearchText ?? "";
                int min = nav.MinCharAmountToShowResults;
                if (searchText.Length < min) return;
                bool isFull = !isAppending || searchText.Length == min || isPasted;
                if (!isFull)
                {
                    // 增量分支：原生已对现有 SearchResults（含上一轮已注入的虚拟结果）按新文本过滤/更新高亮；只清理异常重复，不 append。
                    return;
                }
                for (int i = nav.SearchResults.Count - 1; i >= 0; i--)
                {
                    EncyclopediaSearchResultVM sr = nav.SearchResults[i];
                    if (sr == null) continue;
                    bool drop = false;
                    if (sr.LinkId != null && sr.LinkId.StartsWith(SquadListIdPrefix, StringComparison.Ordinal)) drop = true;
                    // C2 canonicalize：搜索抑制四新模板的原生结果，保留旧 canonical + 虚拟小组；四新模板右键/直接链接由 GoToLink 规范到旧根
                    if (!drop && sr.LinkId != null)
                    {
                        for (int ri = 0; ri < RetainerConstants.RoleIds.Length; ri++)
                        {
                            string nid = RetainerConstants.GetTroopIdForRole(RetainerConstants.RoleIds[ri]);
                            if (sr.LinkId.IndexOf(nid, StringComparison.Ordinal) >= 0) { drop = true; break; }
                        }
                    }
                    if (drop) nav.SearchResults.RemoveAt(i);
                }
                Campaign campaign = Campaign.Current; if (campaign == null || campaign.EncyclopediaManager == null) return;
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                if (rows.Count == 0) return;
                CharacterObject tpl = MBObjectManager.Instance != null ? MBObjectManager.Instance.GetObject<CharacterObject>(RetainerConstants.TroopId) : null;
                string typeName = campaign.EncyclopediaManager.GetIdentifier(typeof(CharacterObject));
                string norm = StringHelpers.RemoveDiacritics(searchText);
                for (int i = 0; i < rows.Count; i++)
                {
                    RetainerSquadDisplayData row = rows[i]; if (row == null || string.IsNullOrEmpty(row.SquadId)) continue;
                    string nm = row.DisplayName ?? "亲兵";
                    int num = StringHelpers.RemoveDiacritics(nm).IndexOf(norm, StringComparison.InvariantCultureIgnoreCase);
                    if (num < 0) continue;
                    CharacterObject rep = row.Representative ?? tpl;
                    var raw = new EncyclopediaListItem(rep, nm, "", SquadListIdPrefix + row.SquadId, typeName, true, null);
                    nav.SearchResults.Add(new EncyclopediaSearchResultVM(raw, norm, num));
                }
                // 用原生同一 SearchResultComparer 排序（私有字段仅反射读取接口）
                try
                {
                    var f = typeof(EncyclopediaNavigatorVM).GetField("_searchResultComparer", BindingFlags.NonPublic | BindingFlags.Instance);
                    var cmp = f == null ? null : f.GetValue(nav) as IComparer<EncyclopediaSearchResultVM>;
                    if (cmp != null) nav.SearchResults.Sort(cmp);
                }
                catch (Exception ex) { try { MeritModSubModule.LogInfo("[百科亲兵] 搜索排序回退默认：" + ex.Message); } catch { } }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵搜索注入异常", ex); } catch { } }
        }

        // ---------- history scheme A ----------
        private static FieldInfo _historyField;
        private static FieldInfo _historyIndexField;
        private static bool EnsureHistoryFields()
        {
            if (_historyField == null) _historyField = typeof(EncyclopediaNavigatorVM).GetField("History", BindingFlags.NonPublic | BindingFlags.Instance);
            if (_historyIndexField == null) _historyIndexField = typeof(EncyclopediaNavigatorVM).GetField("HistoryIndex", BindingFlags.NonPublic | BindingFlags.Instance);
            return _historyField != null && _historyIndexField != null;
        }
        internal static bool HistoryASupported()
        {
            try { return EnsureHistoryFields(); } catch { return false; }
        }
        internal static void RecordHistorySquad(EncyclopediaNavigatorVM nav, string squadId)
        {
            try
            {
                if (nav == null || string.IsNullOrEmpty(squadId) || !EnsureHistoryFields()) return;
                var list = _historyField.GetValue(nav) as IList; if (list == null) return;
                int idx = (int)_historyIndexField.GetValue(nav); if (idx < 0 || idx >= list.Count) return;
                var tuple = list[idx] as Tuple<string, object>; if (tuple == null) return;
                NavStateOf(nav).SquadByTuple[tuple] = squadId;
            }
            catch (Exception ex) { try { MeritModSubModule.LogInfo("[百科亲兵] 历史记录异常：" + ex.Message); } catch { } }
        }
        internal static void PrepareHistoryReplay(EncyclopediaNavigatorVM nav, int delta)
        {
            try
            {
                if (nav == null || !EnsureHistoryFields()) return;
                var list = _historyField.GetValue(nav) as IList; if (list == null) return;
                int idx = (int)_historyIndexField.GetValue(nav); int target = idx + delta;
                if (target < 0 || target >= list.Count) return;
                var tuple = list[target] as Tuple<string, object>; if (tuple == null) return;
                string squadId; if (!NavStateOf(nav).SquadByTuple.TryGetValue(tuple, out squadId) || string.IsNullOrEmpty(squadId)) return;
                List<RetainerSquadDisplayData> rows = RetainerSquadDisplayService.BuildMainPartyRows();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] != null && rows[i].SquadId == squadId) { QueueToken(squadId, false); try { MeritModSubModule.LogInfo("[百科亲兵] 历史回放方案A：目标小组=" + squadId + " 方向=" + (delta < 0 ? "Back" : "Forward")); } catch { } return; }
                }
                QueueToken("", true);
                try { MeritModSubModule.LogInfo("[百科亲兵] 历史回放目标小组已不存在，回退模板总览：" + squadId); } catch { }
            }
            catch (Exception ex) { try { MeritModSubModule.LogInfo("[百科亲兵] 历史回放准备异常：" + ex.Message); } catch { } }
        }

        // ---------- quick navigation (kept) ----------
        public static bool RegisterQuickNavigation(EncyclopediaContentPageVM content, EncyclopediaListVM list)
        {
            if (content == null || list == null) return true;
            try { QuickNavigationLists.Remove(content); QuickNavigationLists.Add(content, new QuickNavigationState { List = list }); } catch { }
            return HandleQuickNavigation(content, list);
        }
        public static void RefreshQuickNavigation(EncyclopediaContentPageVM content)
        {
            if (content == null) return;
            QuickNavigationState state;
            if (QuickNavigationLists.TryGetValue(content, out state) && state != null && state.List != null) HandleQuickNavigation(content, state.List);
        }
        public static bool HandleQuickNavigation(EncyclopediaContentPageVM content, EncyclopediaListVM list)
        {
            try
            {
                EncyclopediaUnitPageVM page = content as EncyclopediaUnitPageVM;
                if (page == null || !IsRetainerPage(page)) return true;
                if (list == null || list.Items == null) return true;
                var pf = typeof(EncyclopediaContentPageVM).GetField("_previousItem", BindingFlags.NonPublic | BindingFlags.Instance);
                var nf = typeof(EncyclopediaContentPageVM).GetField("_nextItem", BindingFlags.NonPublic | BindingFlags.Instance);
                if (pf == null || nf == null) return true;
                CharacterObject baseChar = page.Obj as CharacterObject;
                string wantedId = baseChar != null ? baseChar.StringId : "";
                RetainerEncyclopediaMixin mixin;
                string sel = "";
                if (RetainerEncyclopediaMixin.Instances.TryGetValue(page, out mixin) && mixin != null) sel = mixin.SelectedSquadId ?? "";
                if (string.IsNullOrEmpty(sel)) { var st = StateOf(page); if (st != null) sel = st.SelectedSquadId ?? ""; }
                if (!string.IsNullOrEmpty(sel)) wantedId = SquadListIdPrefix + sel;
                var filtered = new List<EncyclopediaListItemVM>();
                for (int i = 0; i < list.Items.Count; i++) { EncyclopediaListItemVM it = list.Items[i]; if (it != null && !it.IsFiltered) filtered.Add(it); }
                int idx = -1;
                for (int i = 0; i < filtered.Count; i++) if (filtered[i].Id == wantedId) { idx = i; break; }
                if (idx < 0 && string.IsNullOrEmpty(sel)) for (int i = 0; i < filtered.Count; i++) if (object.ReferenceEquals(filtered[i].Object, baseChar)) { idx = i; break; }
                if (idx < 0) return true;
                EncyclopediaListItemVM prev = idx > 0 ? filtered[idx - 1] : null;
                EncyclopediaListItemVM next = idx < filtered.Count - 1 ? filtered[idx + 1] : null;
                pf.SetValue(content, prev); nf.SetValue(content, next);
                content.IsPreviousButtonEnabled = prev != null; content.IsNextButtonEnabled = next != null;
                try { content.PreviousButtonHint = prev != null ? new HintViewModel(new TextObject(prev.Name)) : null; } catch { }
                try { content.NextButtonHint = next != null ? new HintViewModel(new TextObject(next.Name)) : null; } catch { }
                return false;
            }
            catch { return true; }
        }
    }

    /// <summary>懒补丁：不在 OnSubModuleLoad 阶段 patch（MonoMod 编译会提前触发 CampaignUIHelper..cctor）；首次打开百科列表/亲兵页时再挂。</summary>
    internal static class RetainerEncyclopediaLazyPatches
    {
        private static bool _applied;
        internal static bool HistoryAEnabled;

        public static void Ensure()
        {
            if (_applied) return;
            _applied = true;
            var harmony = new Harmony("MeritMod.retainer.encyclopedia");
            // --- node link / tooltip ---
            try
            {
                var link = AccessTools.Method(typeof(EncyclopediaUnitVM), "ExecuteLink");
                if (link != null) harmony.Patch(link, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("ExecuteLinkPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                var hint = AccessTools.Method(typeof(EncyclopediaUnitVM), "ExecuteBeginHint");
                if (hint != null) harmony.Patch(hint, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("ExecuteBeginHintPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵懒补丁（节点）挂载异常", ex); } catch { } }
            // --- list / link / name / quick nav / bookmark ---
            try
            {
                var go = AccessTools.Method(typeof(EncyclopediaManager), "GoToLink", new Type[] { typeof(string), typeof(string) });
                if (go != null) harmony.Patch(go, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("GoToLinkPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                var refresh = AccessTools.Method(typeof(EncyclopediaListVM), "RefreshValues");
                if (refresh != null) harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("ListRefreshPostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                var refresh2 = AccessTools.Method(typeof(EncyclopediaListVM), "Refresh");
                if (refresh2 != null) harmony.Patch(refresh2, postfix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("ListRefreshPostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                var getname = AccessTools.Method(typeof(EncyclopediaUnitPageVM), "GetName");
                if (getname != null) harmony.Patch(getname, postfix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("GetNamePostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                var qnav = AccessTools.Method(typeof(EncyclopediaContentPageVM), "InitializeQuickNavigation");
                if (qnav != null) harmony.Patch(qnav, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("QuickNavPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                var bookmark = AccessTools.Method(typeof(EncyclopediaUnitPageVM), "ExecuteSwitchBookmarkedState");
                if (bookmark != null) harmony.Patch(bookmark, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("BookmarkSwitchPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                else try { MeritModSubModule.LogInfo("[百科亲兵] ExecuteSwitchBookmarkedState 未找到，收藏拦截不可用"); } catch { }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵懒补丁（列表/导航）挂载异常", ex); } catch { } }
            // --- search ---
            try
            {
                var rs = AccessTools.Method(typeof(EncyclopediaNavigatorVM), "RefreshSearch", new Type[] { typeof(bool), typeof(bool) });
                if (rs != null) harmony.Patch(rs, postfix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("SearchPostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                else try { MeritModSubModule.LogInfo("[百科亲兵] 搜索锁定失败：RefreshSearch(bool,bool) 签名未找到，安全退化不提供虚拟搜索"); } catch { }
            }
            catch (Exception ex) { try { MeritModSubModule.LogError("百科亲兵懒补丁（搜索）挂载异常", ex); } catch { } }
            // --- history scheme A (optional per version; fail safely to B) ---
            HistoryAEnabled = false;
            try
            {
                var execLink = AccessTools.Method(typeof(EncyclopediaNavigatorVM), "ExecuteLink", new Type[] { typeof(string), typeof(object) });
                var back = AccessTools.Method(typeof(EncyclopediaNavigatorVM), "ExecuteBack");
                var fwd = AccessTools.Method(typeof(EncyclopediaNavigatorVM), "ExecuteForward");
                if (execLink != null && back != null && fwd != null && RetainerEncyclopediaPresenter.HistoryASupported())
                {
                    harmony.Patch(execLink, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("NavExecuteLinkPrefix", BindingFlags.NonPublic | BindingFlags.Static)), postfix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("NavExecuteLinkPostfix", BindingFlags.NonPublic | BindingFlags.Static)));
                    harmony.Patch(back, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("NavBackPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                    harmony.Patch(fwd, prefix: new HarmonyMethod(typeof(RetainerEncyclopediaLazyPatches).GetMethod("NavForwardPrefix", BindingFlags.NonPublic | BindingFlags.Static)));
                    HistoryAEnabled = true;
                }
                else try { MeritModSubModule.LogInfo("[百科亲兵] 历史采用方案B（安全降级：Back/Forward 返回模板总览，不保证回到原小组；当前版本导航私有签名不匹配）"); } catch { }
            }
            catch (Exception ex) { HistoryAEnabled = false; try { MeritModSubModule.LogError("百科亲兵历史方案A挂载异常，已降级B", ex); } catch { } }
            try { MeritModSubModule.LogInfo("[百科亲兵] 懒补丁已挂（列表/收藏拦截/搜索/导航；历史方案=" + (HistoryAEnabled ? "A" : "B") + "）"); } catch { }
        }

        private static bool ExecuteLinkPrefix(EncyclopediaUnitVM __instance) { try { return RetainerEncyclopediaPresenter.HandleExecuteLink(__instance); } catch { return true; } }
        private static bool ExecuteBeginHintPrefix(EncyclopediaUnitVM __instance) { try { return RetainerEncyclopediaPresenter.HandleHint(__instance); } catch { return true; } }
        private static bool GoToLinkPrefix(string pageType, ref string stringID) { try { return RetainerEncyclopediaPresenter.HandleGoToLink(pageType, ref stringID); } catch { return true; } }
        private static void ListRefreshPostfix(EncyclopediaListVM __instance) { try { RetainerEncyclopediaPresenter.EnsureSquadListItems(__instance); } catch { } }
        private static void GetNamePostfix(EncyclopediaUnitPageVM __instance, ref string __result) { try { RetainerEncyclopediaPresenter.HandleGetName(__instance, ref __result); } catch { } }
        private static bool QuickNavPrefix(EncyclopediaContentPageVM __instance, EncyclopediaListVM list) { try { return RetainerEncyclopediaPresenter.RegisterQuickNavigation(__instance, list); } catch { return true; } }
        private static bool BookmarkSwitchPrefix(EncyclopediaUnitPageVM __instance) { try { return RetainerEncyclopediaPresenter.HandleBookmarkSwitch(__instance); } catch { return false; } }
        private static void SearchPostfix(EncyclopediaNavigatorVM __instance, bool isAppending, bool isPasted) { try { RetainerEncyclopediaPresenter.OnPostfixSearch(__instance, isAppending, isPasted); } catch { } }
        private static void NavExecuteLinkPrefix(EncyclopediaNavigatorVM __instance, string pageId, object target, out string __state)
        {
            __state = null;
            try
            {
                string pending = RetainerEncyclopediaPresenter.PeekPendingForHistory();
                if (!string.IsNullOrEmpty(pending)) { __instance.AddHistory(pageId, target); __state = pending; }
            }
            catch { }
        }
        private static void NavExecuteLinkPostfix(EncyclopediaNavigatorVM __instance, string pageId, object target, string __state)
        {
            try { if (!string.IsNullOrEmpty(__state)) RetainerEncyclopediaPresenter.RecordHistorySquad(__instance, __state); } catch { }
        }
        private static void NavBackPrefix(EncyclopediaNavigatorVM __instance) { try { RetainerEncyclopediaPresenter.PrepareHistoryReplay(__instance, -1); } catch { } }
        private static void NavForwardPrefix(EncyclopediaNavigatorVM __instance) { try { RetainerEncyclopediaPresenter.PrepareHistoryReplay(__instance, 1); } catch { } }
    }
}
