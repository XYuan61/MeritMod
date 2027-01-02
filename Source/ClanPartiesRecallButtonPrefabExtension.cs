using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 家族界面-部队右侧详情：在原生“更换部队指挥官”按钮右侧追加“召回部队”按钮。
    /// 锚点说明：HeroNameParent/Children 的第 1 个 &lt;Widget&gt; 元素就是包住 ChangeLeaderButton 的 40x40 容器
    /// （第 1 个子节点是 &lt;TextWidget&gt; 姓名，XPath 的 Widget 名称测试不匹配 TextWidget）；
    /// 本库的 InsertType.Append = InsertAfter(目标节点)，故插入后按钮正好落在更换指挥官按钮右侧。
    /// ⚠️ 不可用 descendant::ListPanel[.//ButtonWidget[@Command.Click='ExecuteChangeLeader']]/Children：
    ///    .// 会同时命中 HeroNameParent 和它外层的无名 ListPanel，选中节点不确定。
    /// 按钮的可见性(RecallButtonVisible)与命令(ExecuteRecallSquireParty)由 ClanPartyItemSquireMixin 提供。
    /// </summary>
    [PrefabExtension("ClanPartiesRightPanel", "descendant::Widget[Children/ButtonWidget[@Id='ChangeLeaderButton']]")]
    internal sealed class ClanSquireRecallButtonInsertPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Widget WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""80"" SuggestedHeight=""40"" MarginLeft=""6"" IsVisible=""@RecallButtonVisible"">
  <Children>
    <ButtonWidget
        Id=""RecallSquirePartyButton""
        DoNotPassEventsToChildren=""true""
        WidthSizePolicy=""StretchToParent""
        HeightSizePolicy=""StretchToParent""
        Command.Click=""ExecuteRecallSquireParty""
        Brush=""Inventory.Tuple.Extension.StockButton""
        UpdateChildrenStates=""true"">
      <Children>
        <TextWidget
          WidthSizePolicy=""StretchToParent""
          HeightSizePolicy=""StretchToParent""
          Brush.FontSize=""16""
          Brush.TextHorizontalAlignment=""Center""
          Brush.TextVerticalAlignment=""Center""
          Text=""召回部队"" />
      </Children>
    </ButtonWidget>
  </Children>
</Widget>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
