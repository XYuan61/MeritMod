using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 在部队界面右面板的升级按钮所在水平容器最前面，插入**唯一一个**「军务台」按钮。
    ///
    /// ⚠️ （UI-HUB）改造：以前这里一次并排输出 4 个按钮
    ///   （英雄功勋 / 侍从档案 / 士兵功勋 / 战斗职位）⇒ 现在**收拢成 1 个入口**，
    ///   点它打开【军务台】Hub（`MeritHubPanelManager.Open()`）—— 5 个功能都在 Hub 的卡片墙上。
    ///   ⚠️ 只改"入口形态"：四个旧面板与它们的 Manager/母本**一个都没动**，行为零改动。
    /// ⚠️ 尺寸沿用升级按钮同款 80×40 + 同名 Brush，保证与原生那一排不错位、不遮挡。
    /// </summary>
    [PrefabExtension("PartyScreen", "descendant::ListPanel[.//ButtonWidget[@Command.Click='ExecuteOpenUpgradePopUp']]/Children")]
    internal sealed class PartyScreenMeritButtonExtension : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Child;
        // 插入到Children最前面（索引0），即升级按钮左边
        public override int Index => 0;

        [PrefabExtensionXmlDocument]
        public XmlDocument ButtonContent
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                // 与升级按钮同尺寸(80x40)、同 Brush 的单个入口按钮
                string xml = @"
<ButtonWidget
    Id=""MeritHubButton""
    DoNotPassEventsToChildren=""true""
    WidthSizePolicy=""Fixed""
    HeightSizePolicy=""Fixed""
    SuggestedWidth=""80""
    SuggestedHeight=""40""
    Command.Click=""ExecuteOpenMeritHub""
    Brush=""Inventory.Tuple.Extension.StockButton""
    UpdateChildrenStates=""true"">
  <Children>
    <TextWidget
      WidthSizePolicy=""StretchToParent""
      HeightSizePolicy=""StretchToParent""
      Brush.FontSize=""16""
      Brush.TextHorizontalAlignment=""Center""
      Brush.TextVerticalAlignment=""Center""
      Text=""军务台"" />
  </Children>
</ButtonWidget>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
