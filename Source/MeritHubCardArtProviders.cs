using System;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台 · 卡片/按钮贴图】六张卡各一张整图（暗牌 + 嵌徽章），关闭按钮一张。
    ///
    /// ==================== 为什么"一张卡一张整图" ====================
    /// 卡片由「图底 + 图标」两件组成，但**同一个按钮里不放两个 `TextureWidget`** ——
    /// WorkshopMod 实测「同容器内两个 `TextureWidget` 只有一个能显示」，真因至今未查清
    /// （其 `内部资料\图标与Provider与UI.md` §E.4）。所以徽章在出图阶段就合成进卡片里，
    /// 每个按钮**只挂一个** `TextureWidget`。⇒ 换图标 = 重新合成 PNG，不改 prefab。
    ///
    /// ⚠️ 图里**没有 alpha 通道**（直角矩形）：万一引擎读图时丢掉 alpha，透明版本会变成黑块。
    /// ⚠️ 一张图一个类：`TextureProviderName` 只能写**类名**，所以六个卡片就是六个三行的子类。
    /// 图都在 `Modules\MeritMod\GUI\Sprites\MeritHub\`（打包源 `Packaging\GUI\Sprites\MeritHub\`）。
    /// </summary>
    public class MeritHubArtCardHeroProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-hero.png"; } }
        protected override string Tag { get { return "英雄功勋卡"; } }
    }

    public class MeritHubArtCardMeritProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-merit.png"; } }
        protected override string Tag { get { return "士兵功勋卡"; } }
    }

    public class MeritHubArtCardArchiveProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-archive.png"; } }
        protected override string Tag { get { return "侍从档案卡"; } }
    }

    public class MeritHubArtCardCommandProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-command.png"; } }
        protected override string Tag { get { return "侍从调度卡"; } }
    }

    public class MeritHubArtCardCombatProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-combat.png"; } }
        protected override string Tag { get { return "战斗职位卡"; } }
    }

    public class MeritHubArtCardTerritoryProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-territory.png"; } }
        protected override string Tag { get { return "领地管理卡"; } }
    }

    public class MeritHubArtCardArmoryProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "card-armory.png"; } }
        protected override string Tag { get { return "军械库卡"; } }
    }

    public class MeritHubArtCloseProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "close.png"; } }
        protected override string Tag { get { return "关闭按钮"; } }
    }
}
