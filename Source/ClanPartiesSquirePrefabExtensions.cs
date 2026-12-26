using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 家族界面-部队页签“侍从部队”折叠头——列表部分。
    /// 插到原生 CaravansHeader（商队表头）之前，即排在“部队(含新建按钮)”之后、商队之前。
    /// 行模板复用原生 ClanPartyTuple，选中/右侧详情/改首领/定位全部走原版逻辑。
    /// </summary>
    [PrefabExtension("ClanPartiesLeftPanel", "descendant::NavigatableListPanel[@Id='ClanElementsListPanel']/Children")]
    internal sealed class ClanSquirePartyListInsertPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Child;
        // 原生直接子序：0部队锚/1部队头/2部队列表/3新建按钮，Index=4=商队表头之前 => 部队→侍从部队→商队→驻军
        public override int Index => 4;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <BrushWidget WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Kingdom.Item.Tuple.Width"" SuggestedHeight=""!Kingdom.Item.Tuple.Height"" Brush=""Kingdom.Item.Tuple"">
    <Children>
      <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.Management.LeftTuple"" Command.Click=""ExecuteMeritCreateSquireParty"" UpdateChildrenStates=""true"">
        <Children>
          <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Text=""@MeritCreateSquirePartyText"" Brush=""Clan.Tuple.Name.Text"" Brush.TextHorizontalAlignment=""Center""/>
        </Children>
      </ButtonWidget>
    </Children>
  </BrushWidget>
  <NavigationAutoScrollWidget TrackedWidget=""..\SquirePartiesHeader"" />
  <ScrollablePanelFixedHeaderWidget Id=""SquirePartiesHeader"" FixedHeader=""..\..\..\SquirePartiesToggleButton"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Clan.Management.Collapser.Width"" HeaderHeight=""!Clan.Management.Collapser.Height""/>
  <NavigatableListPanel Id=""SquirePartiesList"" DataSource=""{SquireParties}"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Right"" StackLayout.LayoutMethod=""VerticalTopToBottom"" UseSelfIndexForMinimum=""true"">
    <ItemTemplate>
      <ClanPartyTuple />
    </ItemTemplate>
  </NavigatableListPanel>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>
    /// 「侍从部队」折叠按钮：Append 到 PartiesToggleButton(部队) 之后，与部队/商队/驻军折叠按钮同列。
    ///
    /// ⚠️ 本条 XML 的 `removeRootNode: true` + `<Children>` 包裹来自  那次崩溃修复，**保留**：
    ///   当时这里塞了第二个按钮（附庸家族）而用的是 `[PrefabExtensionXmlDocument]`（要求单根）
    ///   ⇒ UIExtenderEx 报 `There are multiple root elements` ⇒ **玩家一点家族界面就崩**。
    ///   ⭐ 教训：**一个 patch 里要注入多个节点，必须 removeRootNode + Children 包裹**（单节点才可以裸写）。
    ///   ⭐  晚：附庸家族的按钮已迁到顶层标签栏（`ClanVassalPrefabExtensions`），这里只剩一个节点，
    ///     但包裹写法继续保留（安全、且将来若要加节点不必再踩一次）。
    /// </summary>
    [PrefabExtension("ClanPartiesLeftPanel", "descendant::PartyHeaderToggleWidget[@Id='PartiesToggleButton']")]
    internal sealed class ClanSquirePartyToggleInsertPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
<PartyHeaderToggleWidget Id=""SquirePartiesToggleButton"" DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Clan.Management.Collapser.Width"" SuggestedHeight=""!Clan.Management.Collapser.Height"" CollapseIndicator=""SquirePartiesCollapser\SquirePartiesCollapseIndicator"" ListPanel=""..\ClanElementsRect\ClanElementsListPanel\SquirePartiesList"" HorizontalAlignment=""Left"" VerticalAlignment=""Top"" Brush=""Clan.Management.Collapser"" RenderLate=""true"" WidgetToClose=""..\ClanElementsRect\ClanElementsListPanel\SquirePartiesList"">
  <Children>
    <ListPanel Id=""SquirePartiesCollapser"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"">
      <Children>
        <BrushWidget Id=""SquirePartiesCollapseIndicator"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Party.Toggle.ExpandIndicator.Width"" SuggestedHeight=""!Party.Toggle.ExpandIndicator.Height"" VerticalAlignment=""Center"" PositionYOffset=""-2"" MarginRight=""5"" Brush=""Party.Toggle.ExpandIndicator"" />
        <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" Brush=""Clan.Management.Collapser.Text"" Text=""@SquirePartiesText"" />
      </Children>
    </ListPanel>
  </Children>
</PartyHeaderToggleWidget>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>
    /// 部队右侧详情：在原生“部队行为(进攻/防守/中立)下拉”位置后追加侍从只读状态文本。
    /// 原生下拉对侍从由 ClanPartiesVMPatch 置 IsPartyBehaviorEnabled=false 隐藏；本文本绑定 Mixin 属性。
    /// </summary>
    [PrefabExtension("ClanPartiesRightPanel", "descendant::Widget[@Id='RoleAssignmentWidget']")]
    internal sealed class ClanSquirePartyStateInsertPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" MarginTop=""5"" IsVisible=""@SquireStateVisible"">
    <Children>
      <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" Brush=""Kingdom.TitleSmall.Text"" Text=""@SquireStateText"" ClipContents=""false""/>
    </Children>
  </ListPanel>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
