using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace MeritMod
{
    /// <summary>
    /// 家族界面「附庸家族」**顶层标签按钮**（；取代旧的「部队」页折叠头）。
    ///
    /// 锚点（原生 `SandBox\GUI\Prefabs\Clan\ClanScreen.xml`）：
    /// 标签栏容器是一个**没有 Id 的 ListPanel**（原生 L206），里面四个按钮唯一的可锚定特征是
    /// `CommandParameter.Click="0/1/2/3"`（L210 / 217 / 224 / 231）⇒ 用封地按钮（值 `2`）当锚点，
    /// **Prepend** 插到它之前 ⇒ 落点正好是「部队」与「封地」之间（设计稿要求的位置）。
    ///
    /// ⚠️ 按钮写法与原生四个标签**逐属性一致**（含 `!Header.Tab.Center.*` 常量与 `SetSelectedCategory` +
    ///   `CommandParameter.Click`）—— 常量来自 `ClanScreen.xml` 自己的 `<Constants>`（注入内容共享目标
    ///   prefab 的常量作用域；`ClanPartiesLeftPanel` 那套常量在这里**不可用**）。
    /// ⚠️ `@IsVassalsSelected` 来自 `ClanVassalMixin`（挂在 `ClanManagementVM` 上），
    ///   与原生 `@IsFiefsSelected` 同源同层，不需要任何 DataSource 切换。
    /// </summary>
    [PrefabExtension("ClanScreen", "descendant::ButtonWidget[@CommandParameter.Click='2']")]
    internal sealed class ClanScreenVassalsTabInsertPatch : PrefabExtensionInsertPatch
    {
        // Prepend = 插到目标节点之前（同级兄弟）⇒ 部队 | 附庸家族 | 封地
        public override InsertType Type => InsertType.Prepend;

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""!Header.Tab.Center.Width.Scaled"" SuggestedHeight=""!Header.Tab.Center.Height.Scaled"" PositionYOffset=""6"" Brush=""Header.Tab.Center"" Command.Click=""SetSelectedCategory"" CommandParameter.Click=""4"" IsSelected=""@IsVassalsSelected"" UpdateChildrenStates=""true"">
  <Children>
    <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" Brush=""Clan.TabControl.Text"" Text=""附庸家族"" />
  </Children>
</ButtonWidget>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }

    /// <summary>
    /// 家族界面「附庸家族」**整页**（左列表 + 右详情）—— 内联注入到 `ClanScreen` 的 Lower Half。
    ///
    /// ⚠️ **锚点为什么是 `ClanIncome`**：原生**没有"子页共用的右侧容器"**（反编译 + prefab 实证：
    ///   每个子页各自是独立 prefab，根都是 `<Widget IsVisible="@IsSelected">`）。唯一的公共容器是
    ///   `ClanScreen.xml` L134 的 Lower Half（`<Widget MarginTop="188" MarginBottom="75">`，内含
    ///   `<ClanMembers/> <ClanParties/> <ClanFiefs/> <ClanIncome/>`，**它也没有 Id**）
    ///   ⇒ 用最后一个子页 `<ClanIncome>` 当锚点 **Append**，我们的页成为第 5 个兄弟。
    ///
    /// ⚠️⚠️ **一个 patch 注入多个节点 ⇒ 必须 `removeRootNode: true` + `<Children>` 包裹**
    ///   （ 家族界面崩溃 `There are multiple root elements` 就是这个：单根 patch 里塞了两个按钮）。
    ///
    /// 布局（照原生 `ClanParties.xml` / `ClanPartiesLeftPanel.xml` / `ClanPartiesRightPanel.xml` 逐段仿写）：
    /// ```
    /// Widget IsVisible=@IsVassalsSelected          ← ClanManagementVM 上下文（Mixin 属性）
    ///   └ Widget DataSource="{ClanVassals}"        ← 切到附庸页子 VM
    ///      └ ListPanel HorizontalRightToLeft       ← 右优先（与原生子页同款）
    ///         ├ 右：详情（IsVisible=@HasSelection）→ 人物模型 + 6 行文字
    ///         ├ 右：空状态（IsVisible=@HasNoVassals）
    ///         └ 左：列表（头像 + 家族名（等级） + 驻军 k/上限）
    /// ```
    ///
    /// ⚠️ 尺寸说明：行宽 585 / 行高 87 = 精灵 `Clan\clan_tuple` 的原始尺寸
    ///   （`SandBoxSpriteData.xml`：`Clan\clan_tuple` = 585×87），
    ///   即原生 `Clan.Item.Tuple` / `Clan.Management.LeftTuple` 的实际值 —— 内联进来后
    ///   **不能引用 `!Clan.Item.Tuple.Width`**（那是 `ClanLordTuple.xml` 的局部常量）。
    /// </summary>
    [PrefabExtension("ClanScreen", "descendant::ClanIncome")]
    internal sealed class ClanScreenVassalsPageInsertPatch : PrefabExtensionInsertPatch
    {
        // Append = 插到原生最后一个子页（其他/收入）之后
        public override InsertType Type => InsertType.Append;

        [PrefabExtensionXmlDocument(removeRootNode: true)]
        public XmlDocument Content
        {
            get
            {
                XmlDocument doc = new XmlDocument();
                string xml = @"
<Children>
  <Widget Id=""MeritVassalsPage"" IsVisible=""@IsVassalsSelected"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" DoNotAcceptEvents=""true"">
    <Children>
      <Widget DataSource=""{ClanVassals}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" DoNotAcceptEvents=""true"">
        <Children>
          <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" StackLayout.LayoutMethod=""HorizontalRightToLeft"" DoNotAcceptEvents=""true"">
            <Children>

              <!--═════════ 右：选中家族的详情 ═════════-->
              <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""10"" MarginRight=""290"" IsVisible=""@HasSelection"">
                <Children>
                  <Widget DataSource=""{CurrentSelected}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"">
                    <Children>

                      <!--首领人物模型（照原生 ClanPartiesRightPanel 的写法）-->
                      <Widget WidthSizePolicy=""Fixed"" HeightSizePolicy=""StretchToParent"" SuggestedWidth=""465"" SuggestedHeight=""512"" DoNotAcceptEvents=""true"">
                        <Children>
                          <CharacterTableauWidget DataSource=""{CharacterModel}"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""600"" SuggestedHeight=""1000"" VerticalAlignment=""Bottom"" PositionXOffset=""-125"" PositionYOffset=""100"" BannerCodeText=""@BannerCodeText"" BodyProperties=""@BodyProperties"" CharStringId=""@CharStringId"" ClipContents=""false"" EquipmentCode=""@EquipmentCode"" IsFemale=""@IsFemale"" MountCreationKey=""@MountCreationKey"" StanceIndex=""@StanceIndex"" ArmorColor1=""@ArmorColor1"" ArmorColor2=""@ArmorColor2"" Race=""@Race"" />
                          <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""Fixed"" SuggestedHeight=""123"" VerticalAlignment=""Bottom"" PositionYOffset=""20"" Sprite=""Clan\clan_portrait_shadow"" IsEnabled=""false"" />
                        </Children>
                      </Widget>

                      <!--═════════ 右侧信息区（2026-10-04 改版：**分段 + 成员头像网格 + 可滚动**）═════════
                          分层手法照抄原生百科家族页（`EncyclopediaClanPage.xml`）：
                            标题 → [家族] 若干 Stat 行 → 分隔线 → [成员] 头像网格 → 分隔线 → [选中成员] 详情
                          ⚠️ 本区**不能**加 DoNotAcceptEvents（2026-10-04 摘掉了）——成员格子要点选，
                            外层拦了事件就是「点了没反应且零报错」。
                          ⚠️ 内容变高 ⇒ 套 ScrollablePanel（与原生 ClanPartiesRightPanel 同款写法）。
                          ⚠️ brush 全部取自**原生 ClanScreen 体系已验证可用**的那批：
                            Clan.RightPanel.Name.Text / Clan.RightPanel.Name.SubText / Clan.Leader.Text /
                            Clan.Item.Tuple / Clan.Tuple.Name.Text / Clan.Tuple.Location.Text / BlankWhiteSquare_9
                            ⇒ 绝不用百科的 `Encyclopedia.*` 系列（那是另一个 brush 表，用了可能空白）。-->
                      <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""352"" MarginRight=""25"">
                        <Children>
                          <ScrollablePanel Id=""MeritVassalScroll"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginRight=""14"" ClipRect=""MeritVassalClip"" InnerPanel=""MeritVassalClip\MeritVassalList"" AutoHideScrollBars=""true"" MouseScrollAxis=""Vertical"" VerticalScrollbar=""..\MeritVassalBar"">
                            <Children>
                              <Widget Id=""MeritVassalClip"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" ClipContents=""true"">
                                <Children>
                                  <ListPanel Id=""MeritVassalList"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" StackLayout.LayoutMethod=""VerticalTopToBottom"" MarginTop=""30"" MarginBottom=""10"">
                                    <Children>

                                      <!--──── 家族段 ────-->
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""14"" Brush=""Clan.RightPanel.Name.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailNameText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""8"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailLeaderText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""8"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailEstateText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""8"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailWealthText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""8"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailMeritText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""8"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailRelationText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@DetailMilitaryText"" ClipContents=""false"" />

                                      <!--──── 分隔线 ────-->
                                      <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""Fixed"" SuggestedHeight=""2"" Sprite=""BlankWhiteSquare_9"" AlphaFactor=""0.25"" Color=""#FFFFFFFF"" MarginTop=""12"" MarginBottom=""10"" />

                                      <!--──── 成员段：头像网格（照百科家族页）────-->
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" Brush=""Clan.Leader.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@MembersHeaderText"" ClipContents=""false"" IsVisible=""@HasMembers"" />

                                      <NavigatableGridWidget Id=""MeritVassalMembers"" DataSource=""{MemberRows}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" DefaultCellWidth=""108"" DefaultCellHeight=""136"" ColumnCount=""6"" HorizontalAlignment=""Left"" MarginTop=""8"" AutoScrollTopOffset=""35"" AutoScrollBottomOffset=""35"" IsVisible=""@HasMembers"" UseSelfIndexForMinimum=""true"">
                                        <ItemTemplate>
                                          <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" DoNotAcceptEvents=""false"">
                                            <Children>

                                              <!--①【格子】= 头像那一块：96x63、带自己的框（Clan.Item.Tuple）、可点、带选中高亮。
                                                  ⚠️ 尺寸与**婚配面板的头像格同比例**（那边是 97x64 / 右栏 130x86，宽高比约 1.52:1）——
                                                     维护者 2026-10-04 指出这里原先做成 96x96 正方形「有点高了」，家庭界面各处应统一观感。
                                                  ⚠️ 背景 brush 只套这一块，**不套文字** —— 文字要在格子外面、位置在格子下面。-->
                                              <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""96"" SuggestedHeight=""63"" HorizontalAlignment=""Center"" VerticalAlignment=""Top"" MarginTop=""4"" Brush=""Clan.Item.Tuple"" Command.Click=""ExecuteSelect"" IsSelected=""@IsSelected"" UpdateChildrenStates=""true"">
                                                <Children>
                                                  <ImageIdentifierWidget DataSource=""{Visual}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""5"" MarginRight=""5"" MarginTop=""5"" MarginBottom=""5"" AdditionalArgs=""@AdditionalArgs"" ImageId=""@Id"" TextureProviderName=""@TextureProviderName"" />
                                                </Children>
                                              </ButtonWidget>

                                              <!--②【格子外面的文字】：名字（最多两行）+ 状态（一行）。
                                                  ⚠️ 这一层用**全透明的 ButtonWidget**（Brush=BlankWhiteSquare_9 + AlphaFactor=0）
                                                     ⇒ 点文字也能选中，但**不画任何背景框**，视觉上文字就在格子外。
                                                  ⚠️ 内部用**栈式竖排**：名字多高都只把状态往下推，永不重叠。-->
                                              <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""Fixed"" SuggestedHeight=""62"" VerticalAlignment=""Top"" MarginTop=""70"" Brush=""BlankWhiteSquare_9"" AlphaFactor=""0.0"" Command.Click=""ExecuteSelect"" UpdateChildrenStates=""true"">
                                                <Children>
                                                  <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" StackLayout.LayoutMethod=""VerticalTopToBottom"" DoNotAcceptEvents=""true"">
                                                    <Children>

                                                      <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""Fixed"" SuggestedHeight=""40"" ClipContents=""true"" DoNotAcceptEvents=""true"">
                                                        <Children>
                                                          <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" Brush=""Clan.Tuple.Name.Text"" Brush.TextHorizontalAlignment=""Center"" Brush.FontSize=""15"" Text=""@NameText"" Brush.FontColor=""@NameColor"" ClipContents=""false"" />
                                                        </Children>
                                                      </Widget>

                                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Center"" MarginTop=""2"" Brush=""Clan.Tuple.Location.Text"" Brush.TextHorizontalAlignment=""Center"" Brush.FontSize=""13"" Text=""@StateText"" ClipContents=""false"" />

                                                    </Children>
                                                  </ListPanel>
                                                </Children>
                                              </ButtonWidget>

                                            </Children>
                                          </Widget>
                                        </ItemTemplate>
                                      </NavigatableGridWidget>

                                      <!--──── 分隔线 ────-->
                                      <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""Fixed"" SuggestedHeight=""2"" Sprite=""BlankWhiteSquare_9"" AlphaFactor=""0.25"" Color=""#FFFFFFFF"" MarginTop=""12"" MarginBottom=""10"" />

                                      <!--──── 选中成员段（点网格里的头像 ⇒ 这里换人）────-->
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""6"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Text=""@SelectedMemberNameText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginBottom=""6"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Brush.FontSize=""16"" Text=""@SelectedMemberInfoText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Left"" Brush.FontSize=""16"" Text=""@SelectedMemberStateText"" ClipContents=""false"" />

                                    </Children>
                                  </ListPanel>
                                </Children>
                              </Widget>
                            </Children>
                          </ScrollablePanel>

                          <ScrollbarWidget Id=""MeritVassalBar"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""StretchToParent"" SuggestedWidth=""6"" HorizontalAlignment=""Right"" VerticalAlignment=""Center"" MarginRight=""0"" MarginTop=""30"" MarginBottom=""10"" AlignmentAxis=""Vertical"" Handle=""MeritVassalBarHandle"" MaxValue=""100"" MinValue=""0"">
                            <Children>
                              <Widget WidthSizePolicy=""Fixed"" HeightSizePolicy=""StretchToParent"" SuggestedWidth=""3"" HorizontalAlignment=""Center"" Sprite=""BlankWhiteSquare_9"" AlphaFactor=""0.2"" Color=""#5a4033FF"" />
                              <ImageWidget Id=""MeritVassalBarHandle"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""6"" SuggestedHeight=""10"" HorizontalAlignment=""Center"" Brush=""FaceGen.Scrollbar.Handle"" />
                            </Children>
                          </ScrollbarWidget>
                        </Children>
                      </Widget>

                    </Children>
                  </Widget>
                </Children>
              </Widget>

              <!--═════════ 右：空状态（一个附庸家族都没有）═════════-->
              <Widget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""10"" MarginRight=""290"" IsVisible=""@HasNoVassals"">
                <Children>
                  <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" StackLayout.LayoutMethod=""VerticalTopToBottom"" DoNotAcceptEvents=""true"">
                    <Children>
                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" Brush=""Clan.RightPanel.Name.SubText"" Brush.TextHorizontalAlignment=""Center"" Text=""@EmptyText"" ClipContents=""false"" />
                      <TextWidget WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" MarginTop=""12"" Brush=""Kingdom.TitleSmall.Text"" Brush.TextHorizontalAlignment=""Center"" Text=""@EmptyHintText"" ClipContents=""false"" />
                    </Children>
                  </ListPanel>
                </Children>
              </Widget>

              <!--═════════ 左：附庸家族列表 ═════════-->
              <BrushListPanel WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""StretchToParent"" VerticalAlignment=""Bottom"" MarginTop=""6"" MarginBottom=""9"" MarginLeft=""17"" Brush=""Frame1Brush"" StackLayout.LayoutMethod=""VerticalTopToBottom"">
                <Children>
                  <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginLeft=""12"" MarginTop=""12"" MarginBottom=""6"" Brush=""Clan.LeftPanel.Header.Text"" Text=""@HeaderText"" ClipContents=""false"" />

                  <Widget Id=""VassalsRect"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""StretchToParent"" ClipContents=""true"">
                    <Children>
                      <NavigatableListPanel Id=""VassalClansList"" DataSource=""{Vassals}"" WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Right"" StackLayout.LayoutMethod=""VerticalTopToBottom"" UseSelfIndexForMinimum=""true"">
                        <ItemTemplate>
                          <ButtonWidget DoNotPassEventsToChildren=""true"" WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""585"" SuggestedHeight=""87"" Brush=""Clan.Item.Tuple"" Command.Click=""ExecuteSelect"" IsSelected=""@IsSelected"" UpdateChildrenStates=""true"">
                            <Children>
                              <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""8"" MarginRight=""12"" DoNotAcceptEvents=""true"">
                                <Children>

                                  <!--首领头像-->
                                  <Widget WidthSizePolicy=""Fixed"" HeightSizePolicy=""Fixed"" SuggestedWidth=""113"" SuggestedHeight=""84"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"" DoNotAcceptEvents=""true"">
                                    <Children>
                                      <ImageIdentifierWidget DataSource=""{Visual}"" WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""StretchToParent"" MarginLeft=""5"" MarginRight=""5"" MarginTop=""5"" MarginBottom=""5"" AdditionalArgs=""@AdditionalArgs"" ImageId=""@Id"" TextureProviderName=""@TextureProviderName"" />
                                    </Children>
                                  </Widget>

                                  <!--家族名（等级） / 驻军 k/上限-->
                                  <ListPanel WidthSizePolicy=""StretchToParent"" HeightSizePolicy=""CoverChildren"" VerticalAlignment=""Center"" StackLayout.LayoutMethod=""VerticalTopToBottom"" DoNotAcceptEvents=""true"">
                                    <Children>
                                      <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" Brush=""Clan.Tuple.Name.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@NameText"" ClipContents=""false"" />
                                      <TextWidget WidthSizePolicy=""CoverChildren"" HeightSizePolicy=""CoverChildren"" HorizontalAlignment=""Left"" MarginTop=""4"" Brush=""Clan.Tuple.Location.Text"" Brush.TextHorizontalAlignment=""Left"" Text=""@GarrisonText"" ClipContents=""false"" />
                                    </Children>
                                  </ListPanel>

                                </Children>
                              </ListPanel>
                            </Children>
                          </ButtonWidget>
                        </ItemTemplate>
                      </NavigatableListPanel>
                    </Children>
                  </Widget>
                </Children>
              </BrushListPanel>

            </Children>
          </ListPanel>
        </Children>
      </Widget>
    </Children>
  </Widget>
</Children>";
                doc.LoadXml(xml);
                return doc;
            }
        }
    }
}
