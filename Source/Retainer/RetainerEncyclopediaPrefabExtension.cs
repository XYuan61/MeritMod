using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>百科兵种页：亲兵小组平均熟练度面板（标题短、固定宽、左对齐空区、两列固定列宽/行高；避开原生图标与3D预览）。</summary>
    [PrefabExtension("EncyclopediaUnitPage", "descendant::ListPanel[@DataSource='{PropertiesList}']")]
    internal sealed class RetainerEncyclopediaPrefabExtension : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                var doc = new XmlDocument();
                string xml = @"
<ListPanel WidthSizePolicy=""Fixed"" SuggestedWidth=""232"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" StackLayout.LayoutMethod=""VerticalTopToBottom"" MarginLeft=""360"" MarginTop=""2"" MarginBottom=""8"">
  <Children>
    <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""232"" HeightSizePolicy=""Fixed"" SuggestedHeight=""24"" HorizontalAlignment=""Center"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""17"" Color=""#FFD86BFF"" Text=""@MeritSquadHeaderText"" IsVisible=""@IsMeritSquadHeaderVisible"" />
    <ListPanel WidthSizePolicy=""Fixed"" SuggestedWidth=""232"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" StackLayout.LayoutMethod=""HorizontalLeftToRight"" MarginTop=""3"">
      <Children>
        <ListPanel WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""CoverChildren"" StackLayout.LayoutMethod=""VerticalTopToBottom"" MarginRight=""16"">
          <Children>
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine1"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine2"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine3"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine4"" />
          </Children>
        </ListPanel>
        <ListPanel WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""CoverChildren"" StackLayout.LayoutMethod=""VerticalTopToBottom"">
          <Children>
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine5"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine6"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine7"" />
            <TextWidget WidthSizePolicy=""Fixed"" SuggestedWidth=""108"" HeightSizePolicy=""Fixed"" SuggestedHeight=""22"" MarginTop=""1"" HorizontalAlignment=""Left"" Brush=""Encyclopedia.Skill.Text"" Brush.FontSize=""16"" Color=""#F0E4C4FF"" Text=""@MeritSkillLine8"" />
          </Children>
        </ListPanel>
      </Children>
    </ListPanel>
  </Children>
</ListPanel>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>升级树：当前节点（IsActiveUnit）叠亮金框；DoNotAcceptEvents 不挡点击；节点名已带人数（由 Presenter 设置）。</summary>
    [PrefabExtension("EncyclopediaUnitTreeNodeItem", "descendant::Widget[@Id='ButtonContainer']/Children/ButtonWidget[@DataSource='{Unit}']/Children/Widget[@Sprite='SelectionBorder@2x_9']")]
    internal sealed class RetainerEncyclopediaTreeGoldExtension : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                var doc = new XmlDocument();
                string xml = @"
<Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Sprite=""SelectionBorder@2x_9"" Color=""#FFD700FF"" AlphaFactor=""0.95"" IsVisible=""@IsActiveUnit"" DoNotAcceptEvents=""true"" />";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
