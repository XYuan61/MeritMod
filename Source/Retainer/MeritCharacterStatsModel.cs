using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 亲兵兵种等阶：原生 DefaultCharacterStatsModel.GetTier 把等级钳到 MaxCharacterTier=6；
    /// 亲兵是唯一通用模板（merit_retainer），只对它返回 7 级，让原版 UI 的 7 级图标（icon_tier_7）直接生效。
    /// 走 AddModel 官方扩展点 + BaseModel 链式转发（上家存在就问上家），不动原生 MaxCharacterTier。
    /// </summary>
    public class MeritCharacterStatsModel : DefaultCharacterStatsModel
    {
        [ThreadStatic] private static bool _chainBusy;

        private CharacterStatsModel Chained()
        {
            try
            {
                CharacterStatsModel b = BaseModel;
                if (b == null || b is MeritCharacterStatsModel) return null;
                return b;
            }
            catch { return null; }
        }

        public override int GetTier(CharacterObject character)
        {
            try
            {
                if (character != null && character.StringId == RetainerConstants.TroopId)
                    return 7;
            }
            catch { }

            CharacterStatsModel b = _chainBusy ? null : Chained();
            if (b == null) return base.GetTier(character);
            _chainBusy = true;
            try { return b.GetTier(character); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CharacterStatsModel.GetTier 异常（回落原生）", ex);
                return base.GetTier(character);
            }
            finally { _chainBusy = false; }
        }
    }
}