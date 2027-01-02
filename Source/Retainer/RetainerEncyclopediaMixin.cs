using System;
using System.Runtime.CompilerServices;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using MeritMod.Core;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.List;
using TaleWorlds.CampaignSystem.ViewModelCollection.Encyclopedia.Pages;
using TaleWorlds.Library;

namespace MeritMod.Retainer
{
    /// <summary>百科亲兵页的可见平均熟练度文字（原生 Skills 网格在 prefab 里被注释）。</summary>
    // 裸 Mixin：不挂 RefreshValues hook（挂它会令 UIExtenderX 在 UI 初始化时提前 JIT 百科页→CampaignUIHelper..cctor 崩）。首次显示用延迟动作。
    [ViewModelMixin]
    public class RetainerEncyclopediaMixin : BaseViewModelMixin<EncyclopediaUnitPageVM>
    {
        internal static readonly ConditionalWeakTable<EncyclopediaUnitPageVM, RetainerEncyclopediaMixin> Instances
            = new ConditionalWeakTable<EncyclopediaUnitPageVM, RetainerEncyclopediaMixin>();

        internal string SelectedSquadId = "";
        private bool _visible;
        private bool _headerVisible = true;
        private string _header = "";
        private readonly string[] _lines = new string[8];

        [DataSourceProperty] public bool IsMeritSquadPanelVisible { get { return _visible; } }
        [DataSourceProperty] public bool IsMeritSquadHeaderVisible { get { return _headerVisible; } }
        [DataSourceProperty] public string MeritSquadHeaderText { get { return _header ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine1 { get { return _lines[0] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine2 { get { return _lines[1] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine3 { get { return _lines[2] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine4 { get { return _lines[3] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine5 { get { return _lines[4] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine6 { get { return _lines[5] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine7 { get { return _lines[6] ?? ""; } }
        [DataSourceProperty] public string MeritSkillLine8 { get { return _lines[7] ?? ""; } }

        public RetainerEncyclopediaMixin(EncyclopediaUnitPageVM vm) : base(vm)
        {
            try { Instances.Remove(vm); Instances.Add(vm, this); } catch { }
            try
            {
                string pending; bool forceOverview;
                if (RetainerEncyclopediaPresenter.TryTakePendingToken(out pending, out forceOverview))
                {
                    SelectedSquadId = forceOverview ? "" : (pending ?? "");
                    RetainerEncyclopediaPresenter.InitPageState(vm, SelectedSquadId, forceOverview);
                }
                else RetainerEncyclopediaPresenter.InitPageState(vm, "", false);
            }
            catch { }
            RetainerEncyclopediaLazyPatches.Ensure();
            try { MeritDeferredAction.Enqueue(() => { try { RetainerEncyclopediaPresenter.ApplyPage(vm, this); } catch { } }); } catch { }
        }

        internal void SetLines(bool visible, string header, string[] lines, bool headerVisible = true)
        {
            _visible = visible;
            _headerVisible = headerVisible && !string.IsNullOrEmpty(header);
            _header = header ?? "";
            for (int i = 0; i < 8; i++) _lines[i] = lines != null && i < lines.Length ? (lines[i] ?? "") : "";
            Notify("IsMeritSquadPanelVisible");
            Notify("IsMeritSquadHeaderVisible");
            Notify("MeritSquadHeaderText");
            for (int i = 0; i < 8; i++) Notify("MeritSkillLine" + (i + 1));
        }

        private void Notify(string name)
        {
            try { if (ViewModel != null) ViewModel.OnPropertyChanged(name); } catch { }
        }
    }

    /// <summary>百科兵种列表页的 Mixin：不挂刷新 hook；构造后/延迟一帧把亲兵各小组作为独立虚拟条目注入列表。</summary>
    [ViewModelMixin]
    public class RetainerEncyclopediaListMixin : BaseViewModelMixin<EncyclopediaListVM>
    {
        public RetainerEncyclopediaListMixin(EncyclopediaListVM vm) : base(vm)
        {
            try { RetainerEncyclopediaLazyPatches.Ensure(); } catch { }
            try { RetainerEncyclopediaPresenter.EnsureSquadListItems(vm); } catch { }
            try
            {
                MeritDeferredAction.Enqueue(() =>
                {
                    try { RetainerEncyclopediaPresenter.EnsureSquadListItems(vm); } catch { }
                });
            }
            catch { }
        }
    }
}
