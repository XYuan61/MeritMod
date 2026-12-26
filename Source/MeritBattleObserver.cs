using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 战斗模拟观察者（装饰器模式）
    /// 拦截坐镇指挥/自动战斗的击杀数回调，统计侍从（英雄）的击杀数
    /// 包装原有的IBattleObserver，不影响游戏正常逻辑
    /// 参考ProwessMod KillStatBattleObserver
    /// </summary>
    internal class MeritBattleObserver : IBattleObserver
    {
        private readonly IBattleObserver _inner;

        /// <summary>本场战斗侍从击杀数：hero.StringId -> kills</summary>
        private readonly Dictionary<string, int> _sessionHeroKills = new Dictionary<string, int>();

        public MeritBattleObserver(IBattleObserver inner)
        {
            _inner = inner;
        }

        /// <summary>
        /// 被包装的那个 observer（= 真正的原值）。
        /// ⭐ 「幂等复用」用：复用已有装饰器时，还原目标必须是 `Inner`（原值），
        /// 而不是装饰器自己 —— 否则"还原"等于什么都没做。
        /// </summary>
        public IBattleObserver Inner
        {
            get { return _inner; }
        }

        /// <summary>
        /// 部队数量变化回调，killCount为本次增量击杀数
        /// </summary>
        public void TroopNumberChanged(BattleSideEnum side, IBattleCombatant battleCombatant,
            BasicCharacterObject character, int number, int numberKilled,
            int numberWounded, int numberRouted, int killCount, int numberReadyToUpgrade)
        {
            try
            {
                // killCount是增量值，只统计英雄
                if (killCount > 0 && character != null && character.IsHero)
                {
                    // 通过CharacterObject找Hero，IsSquire天然过滤为玩家侍从
                    Hero hero = Hero.FindFirst(h => h.CharacterObject == character);
                    if (hero != null && SquireManager.IsSquire(hero))
                    {
                        string heroId = hero.StringId;
                        if (!string.IsNullOrEmpty(heroId))
                        {
                            if (_sessionHeroKills.ContainsKey(heroId))
                                _sessionHeroKills[heroId] += killCount;
                            else
                                _sessionHeroKills[heroId] = killCount;

                            MeritDebug.Log("坐镇侍从击杀", string.Format(
                                "  {0}: +{1} (累计{2})", hero.Name, killCount, _sessionHeroKills[heroId]));
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                MeritModSubModule.LogError("MeritBattleObserver.TroopNumberChanged异常", ex);
            }

            // 转发给原observer
            _inner?.TroopNumberChanged(side, battleCombatant, character, number,
                numberKilled, numberWounded, numberRouted, killCount, numberReadyToUpgrade);
        }

        public void TroopSideChanged(BattleSideEnum prevSide, BattleSideEnum newSide,
            IBattleCombatant battleCombatant, BasicCharacterObject character)
        {
            _inner?.TroopSideChanged(prevSide, newSide, battleCombatant, character);
        }

        public void HeroSkillIncreased(BattleSideEnum side, IBattleCombatant battleCombatant,
            BasicCharacterObject heroCharacter, SkillObject skill)
        {
            _inner?.HeroSkillIncreased(side, battleCombatant, heroCharacter, skill);
        }

        public void BattleResultsReady()
        {
            _inner?.BattleResultsReady();
        }

        /// <summary>
        /// 获取本场侍从击杀数据（Postfix时调用）
        /// </summary>
        public Dictionary<string, int> GetSessionHeroKills()
        {
            return new Dictionary<string, int>(_sessionHeroKills);
        }

        /// <summary>
        /// 清空本场记录
        /// </summary>
        public void ClearSession()
        {
            _sessionHeroKills.Clear();
        }
    }
}
