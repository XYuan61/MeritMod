using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【头像 code 生成 · **唯一出口**】—— 绕开战争迷雾地给英雄生成头像 code。
    ///
    /// ⚠️⚠️ **为什么不能直接用 `CampaignUIHelper.GetCharacterCode`**（反编译 `CampaignUIHelper.cs:2856-2861`）：
    ///   它的第一句就是
    ///   `if (character == null || (character.IsHero && IsHeroInformationHidden(character.HeroObject, out _)))`
    ///   `    return CharacterCode.CreateEmpty();`
    ///   而 `IsHeroInformationHidden`（同文件 `:2265-2270`）转调
    ///   `Campaign.Current.Models.InformationRestrictionModel.DoesPlayerKnowDetailsOf(hero)`
    ///   ⇒ 对"没谋面过的领主"返回**空 code** ⇒ 头像一片黑（连文案都备好了：`You haven't met this hero yet.`）。
    ///
    /// 本方法照抄 `GetCharacterCode` 的领主分支，只**跳过那句隐藏判断**：
    ///   · 清 `EquipmentIndex.NumAllWeaponSlots`（**旗帜槽**）；
    ///   · 摘掉全部**盾牌** —— 否则头像上会顶着一面盾把脸挡住（原生就是为这个才克隆装备的）；
    ///   · 颜色取阵营色、没有阵营退回文化色（与原生同源）。
    /// ⚠️ **只影响我们自己画的界面**：不改游戏状态、不动 `InformationRestrictionModel`、
    ///   **不写 `Hero.IsKnownToPlayer`**（那会永久解锁百科 / 地图信息，等价作弊且进存档）。
    ///
    /// ⚠️  由 `MarriageCandidateItemVM` 提取出来（婚配面板的候选人与附庸面板的成员网格**共用一份**）——
    ///   这类"生成头像"的口径绝不允许各写一套（不然一处改了、另一处还是黑脸）。
    /// </summary>
    public static class PortraitCodeHelper
    {
        public const string LogTag = "头像";

        /// <summary>绕开战争迷雾生成头像 code；失败返回 null（调用方降级为"无头像"）。</summary>
        public static CharacterCode BuildCodeIgnoringFog(Hero h)
        {
            try
            {
                if (h == null) return null;
                CharacterObject character = h.CharacterObject;
                if (character == null) return null;

                // 颜色（与原生同源：阵营色优先 → 文化色 → 白）
                uint color1 = Color.White.ToUnsignedInteger();
                uint color2 = Color.White.ToUnsignedInteger();
                try
                {
                    if (h.MapFaction != null)
                    {
                        color1 = h.MapFaction.Color;
                        color2 = h.MapFaction.Color2;
                    }
                    else if (character.Culture != null)
                    {
                        color1 = character.Culture.Color;
                        color2 = character.Culture.Color2;
                    }
                }
                catch { }

                BodyProperties body = character.GetBodyProperties(character.Equipment);

                string eqCode;
                if (character.IsHero && h.IsLord)
                {
                    // ⚠️ 逐行照抄原生：**克隆**一份装备再改，绝不动角色自己的装备
                    Equipment equipment = character.Equipment.Clone();
                    equipment[EquipmentIndex.NumAllWeaponSlots] = new EquipmentElement(null);
                    for (EquipmentIndex i = EquipmentIndex.WeaponItemBeginSlot; i < EquipmentIndex.NumAllWeaponSlots; i++)
                    {
                        ItemObject item = equipment[i].Item;
                        if (item != null && item.WeaponComponent != null
                            && item.WeaponComponent.PrimaryWeapon != null
                            && item.WeaponComponent.PrimaryWeapon.IsShield)
                        {
                            equipment.AddEquipmentToSlotWithoutAgent(i, default(EquipmentElement));
                        }
                    }
                    eqCode = equipment.CalculateEquipmentCode();
                }
                else
                {
                    // 非领主（士兵 / 同伴等）⇒ 与原生同样的退化路径
                    Equipment src = character.FirstBattleEquipment != null ? character.FirstBattleEquipment : character.Equipment;
                    eqCode = src != null ? src.Clone().CalculateEquipmentCode() : null;
                }

                return CharacterCode.CreateFrom(eqCode, body, character.IsFemale, character.IsHero,
                    color1, color2, character.DefaultFormationClass, character.Race);
            }
            catch (Exception ex)
            {
                // 失败路径绝不静默（但不致命：调用方会降级成"无头像"）
                MeritDebug.Log(LogTag, "生成头像 code 失败（该处显示为无头像）：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 直接给出可绑定的头像 VM（拿不到就是**空头像**，绝不给 null —— `ImageIdentifierWidget` 的
        /// DataSource 为 null 时行为不可预期）。
        /// </summary>
        public static TaleWorlds.Core.ViewModelCollection.ImageIdentifiers.CharacterImageIdentifierVM BuildVisual(Hero h)
        {
            try
            {
                CharacterCode code = BuildCodeIgnoringFog(h);
                return new TaleWorlds.Core.ViewModelCollection.ImageIdentifiers.CharacterImageIdentifierVM(code);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "构造头像 VM 失败（显示为无头像）：" + ex.Message);
                try { return new TaleWorlds.Core.ViewModelCollection.ImageIdentifiers.CharacterImageIdentifierVM(null); }
                catch { return null; }
            }
        }
    }
}
