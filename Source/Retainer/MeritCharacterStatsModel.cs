using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Library;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 亲兵兵种等阶：原生 DefaultCharacterStatsModel.GetTier 把等级钳到 MaxCharacterTier；
    /// 亲兵是唯一通用模板（merit_retainer），只对它返回 7 级，让原版 UI 的 7 级图标（icon_tier_7）直接生效。
    /// 走 AddModel 官方扩展点 + BaseModel 链式转发；四个虚成员各有独立 [ThreadStatic] 重入守卫，
    /// 防「上家 GetTier 读全局 MaxCharacterTier → 回到我方」时被跨方法误拦；MaxCharacterTier 原样转发上家（绝不拍回6/硬抬7）。
    /// </summary>
    public class MeritCharacterStatsModel : DefaultCharacterStatsModel
    {
        [ThreadStatic] private static bool _maxCharacterTierBusy;
        [ThreadStatic] private static bool _getTierBusy;
        [ThreadStatic] private static bool _woundedHitPointLimitBusy;
        [ThreadStatic] private static bool _maxHitpointsBusy;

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

        /// <summary>兵种最高等阶：原样转发上家（上家 9/8/7 全部保留）；无上家/异常回落 base（原版普通兵保持 6，绝不硬抬 7）。</summary>
        public override int MaxCharacterTier
        {
            get
            {
                if (_maxCharacterTierBusy) return base.MaxCharacterTier;
                CharacterStatsModel b = Chained();
                if (b == null) return base.MaxCharacterTier;
                bool prev = _maxCharacterTierBusy;
                _maxCharacterTierBusy = true;
                try { return b.MaxCharacterTier; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 CharacterStatsModel.MaxCharacterTier 异常（回落原生）", ex);
                    return base.MaxCharacterTier;
                }
                finally { _maxCharacterTierBusy = prev; }
            }
        }

        public override int WoundedHitPointLimit(Hero hero)
        {
            if (_woundedHitPointLimitBusy) return base.WoundedHitPointLimit(hero);
            CharacterStatsModel b = Chained();
            if (b == null) return base.WoundedHitPointLimit(hero);
            bool prev = _woundedHitPointLimitBusy;
            _woundedHitPointLimitBusy = true;
            try { return b.WoundedHitPointLimit(hero); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CharacterStatsModel.WoundedHitPointLimit 异常（回落原生）", ex);
                return base.WoundedHitPointLimit(hero);
            }
            finally { _woundedHitPointLimitBusy = prev; }
        }

        public override ExplainedNumber MaxHitpoints(CharacterObject character, bool includeDescriptions = false)
        {
            if (_maxHitpointsBusy) return base.MaxHitpoints(character, includeDescriptions);
            CharacterStatsModel b = Chained();
            if (b == null) return base.MaxHitpoints(character, includeDescriptions);
            bool prev = _maxHitpointsBusy;
            _maxHitpointsBusy = true;
            try { return b.MaxHitpoints(character, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CharacterStatsModel.MaxHitpoints 异常（回落原生）", ex);
                return base.MaxHitpoints(character, includeDescriptions);
            }
            finally { _maxHitpointsBusy = prev; }
        }

        public override int GetTier(CharacterObject character)
        {
            try
            {
                if (character != null && RetainerConstants.IsRetainerTroopId(character.StringId))
                    return 7;
            }
            catch { }

            if (_getTierBusy) return base.GetTier(character);
            CharacterStatsModel b = Chained();
            if (b == null) return base.GetTier(character);
            bool prev = _getTierBusy;
            _getTierBusy = true;
            try { return b.GetTier(character); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 CharacterStatsModel.GetTier 异常（回落原生）", ex);
                return base.GetTier(character);
            }
            finally { _getTierBusy = prev; }
        }
    }
}
