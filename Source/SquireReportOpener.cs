using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从任务完成后主动向玩家发起大地图对话（不经过相遇菜单，直接进对话）。
    /// 复刻原生 CompanionGrievanceBehavior 主动谈话的完整前置检查，再 RestartPlayerEncounter + OpenConversation。
    ///
    /// 【主动开对话易错点·必须全部满足】
    /// 1. 玩家必须在 MapState（不在城镇/菜单/对话/战斗过渡帧）
    /// 2. 双方都不在海上（海上要用 CampaignMission.OpenConversationMission）
    /// 3. 双方都不在战斗中（MapEvent == null）
    /// 4. 无正在进行的遭遇（PlayerEncounter.Current == null）
    /// 5. 无正在进行的一对一对话（Hero.OneToOneConversationHero == null）
    /// 6. 玩家不在游戏菜单中（CurrentMenuContext == null）
    /// 7. 侍从不在定居点/围城/劫掠/交战状态中
    /// 8. 双方距离在遭遇参战半径内
    /// 缺任一项都可能把 RestartPlayerEncounter 误判成战斗遭遇。
    /// </summary>
    public static class SquireReportOpener
    {
        /// <summary>
        /// 「本次遭遇是否由我们自己建立」标记（仅 TryOpenConversation 通过 RestartPlayerEncounter 建遭遇后置位）。
        /// 理由：PlayerEncounter.Finish() 会把 Campaign.Current.PlayerEncounter 与
        /// Campaign.Current.LocationEncounter 一并清成 null，而原生有十几处直接访问 LocationEncounter
        /// 且不判空（LocationComplex / PlayerTownVisit / HeroAgentSpawn / DefaultLocationModel …），
        /// 一旦清掉，随后退出/切换场景时必崩（0xC0000005）。
        /// 所以只有"我们建的遭遇"才允许由我们 Finish 收尾；玩家主动对话（大地图/城镇/港口/海上）
        /// 的遭遇属于原生，我们一律不碰。
        /// 带时效：防止"对话没走 OnSquireConversationLeave 就结束"时标记残留到下一次对话。
        /// </summary>
        private static bool _selfOpenedEncounter;
        private static double _selfOpenedAtSeconds;
        private const double SelfOpenedValidSeconds = 60.0;

        private static void MarkSelfOpenedEncounter()
        {
            _selfOpenedEncounter = true;
            _selfOpenedAtSeconds = CampaignTime.Now.ToSeconds;
        }

        /// <summary>消费标记：仅当"是我们建的、且仍在有效期内"返回 true；无论结果如何都会清除（一次即消费）</summary>
        public static bool ConsumeSelfOpenedEncounter()
        {
            bool v = _selfOpenedEncounter
                     && (CampaignTime.Now.ToSeconds - _selfOpenedAtSeconds) <= SelfOpenedValidSeconds;
            _selfOpenedEncounter = false;
            return v;
        }

        /// <summary>对指定侍从部队发起对话；任一前置不满足返回false，等下一tick再试</summary>
        public static bool TryOpenConversation(MobileParty squireParty)
        {
            try
            {
                if (squireParty == null || !squireParty.IsActive) return false;
                if (Campaign.Current == null || MobileParty.MainParty == null) return false;

                // 1. 玩家必须在大地图自由状态
                if (!(GameStateManager.Current?.ActiveState is MapState)) return false;
                // 2. 双方都不在海上
                if (MobileParty.MainParty.IsCurrentlyAtSea || squireParty.IsCurrentlyAtSea) return false;
                // 2b. 玩家不在定居点内：城镇/城堡/村庄里的对话走原生 PlayerEncounter.LocationEncounter 路径，
                //     此时若由我们 RestartPlayerEncounter（内部先 Finish → 清 Campaign.Current.LocationEncounter），
                //     会破坏城镇场景遭遇，导致退出场景时 0xC0000005。主动汇报只应发生在大地图。
                if (MobileParty.MainParty.CurrentSettlement != null) return false;
                // 3. 双方都不在战斗中
                if (squireParty.MapEvent != null || MobileParty.MainParty.MapEvent != null) return false;
                // 4. 无正在进行的遭遇
                if (PlayerEncounter.Current != null) return false;
                // 5. 无正在进行的一对一对话
                if (Hero.OneToOneConversationHero != null) return false;
                // 6. 玩家不在游戏菜单（城镇/酒馆/部队界面等）
                if (Campaign.Current.CurrentMenuContext != null) return false;
                // 7. 侍从不在定居点/围城中
                if (squireParty.CurrentSettlement != null || squireParty.SiegeEvent != null) return false;
                // 7b. 侍从还在劫掠/交战/任何逃离行为中时不开，等AI切换到正常移动状态
                AiBehavior sb = squireParty.ShortTermBehavior;
                if (sb == AiBehavior.RaidSettlement
                    || sb == AiBehavior.EngageParty
                    || sb == AiBehavior.FleeToParty
                    || sb == AiBehavior.FleeToPoint
                    || sb == AiBehavior.FleeToGate)
                    return false;

                PartyBase defender = squireParty.Party;
                if (defender == null || defender.LeaderHero == null) return false;

                // 8. 双方距离在遭遇参战半径内（兜底；调用方通常已查过）
                float joinR = Campaign.Current.Models.EncounterModel.GetEncounterJoiningRadius;
                if (squireParty.Position.DistanceSquared(MobileParty.MainParty.Position) > joinR * joinR)
                    return false;

                // 开对话前强制把侍从AI切到向玩家移动，清除残留的劫掠/逃离状态
                squireParty.SetMoveGoToPoint(MobileParty.MainParty.Position, MobileParty.NavigationType.All);

                // 建立相遇上下文（玩家为攻方、侍从为守方）；该方法只 Start+SetupFields，不会自动弹菜单。
                // ⚠️ 显式传 forcePlayerOutFromSettlement: false —— 该参数默认 true，会让内部先执行的
                // Finish(true) 在定居点内调用 LeaveSettlement() 把玩家强制踢出（与上面第 1 条前置检查
                // 的意图一致：定居点/菜单场景根本不该走到这里；这里再按原生定居点内的用法保守传 false）。
                PlayerEncounter.RestartPlayerEncounter(defender, PartyBase.MainParty, forcePlayerOutFromSettlement: false);

                Campaign.Current.CurrentConversationContext = ConversationContext.PartyEncounter;
                ConversationCharacterData playerData =
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                CharacterObject leaderChar = ConversationHelper.GetConversationCharacterPartyLeader(defender);
                ConversationCharacterData partnerData = new ConversationCharacterData(leaderChar, defender);
                PlayerEncounter.SetMeetingDone();
                CampaignMapConversation.OpenConversation(playerData, partnerData);
                // 记下"当前遭遇由我们建立"，供 OnSquireConversationLeave 判断是否由我们收尾
                MarkSelfOpenedEncounter();
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireReportOpener.TryOpenConversation异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 开对话失败的**去重日志**。
        /// ⚠️ 为什么必须去重：本方法会被**每帧重试**路径调用（晋升感谢对话的紧急通道），
        ///   原来每失败一次就打一行 ⇒ 玩家在定居点里那几分钟会把日志刷成几千行、把真线索埋掉。
        ///   现行：同原因**每 10 秒最多一行**（原因变了立刻打一行）。
        /// </summary>
        private static int _lastFailLogTick;
        private static string _lastFailReason;      // 最近一次的真实原因（供上层日志引用）
        private static string _lastLoggedReason;    // 最近一次**已打日志**的原因
        private const int FailLogIntervalMs = 10000;

        /// <summary>最近一次开对话失败的原因（供上层日志引用）</summary>
        public static string LastOpenFailReason
        {
            get { return _lastFailReason; }
        }

        private static void LogOpenFailure(string reason)
        {
            _lastFailReason = reason;
            int now = Environment.TickCount;
            // 原因变了立刻打一行；原因没变则每 10 秒最多一行
            if (reason == _lastLoggedReason && unchecked(now - _lastFailLogTick) < FailLogIntervalMs) return;
            _lastLoggedReason = reason;
            _lastFailLogTick = now;
            MeritDebug.Log("晋升", "开对话失败：" + reason);
        }

        /// <summary>
        /// 对**玩家部队里的英雄**（如刚晋升的侍从 / 召唤回来的英灵）发起对话；前置不满足返回 false。
        ///
        /// 【 重写：照抄原生「队伍界面『交谈』按钮」的双分支】
        ///
        /// ⚠️⚠️ **旧实现为什么在定居点里永远不生效**：它有两道硬门控
        ///   （`ActiveState is MapState`、`MainParty.CurrentSettlement != null`），而它按的是
        ///   `CampaignMapConversation.OpenConversation` —— 那个 API **只在大地图可用**：
        ///   `ConversationManager.OpenMapConversation`（ConversationManager.cs:1092-1096）第一行就是
        ///   `(GameStateManager.Current?.ActiveState as MapState).OnMapConversationStarts(...)`，
        ///   `as` 之后**不判空** ⇒ 定居点里必 NRE。
        ///   ⇒ 实测现象：在城镇/村庄里点的晋升，永远不会自动来谢恩。
        ///
        /// ✅ **原生正解**（`PartyVM.ExecuteOpenConversation` / `GameMenuOverlay`），
        ///   判据统一是 `LocationComplex.Current != null`（玩家正在某个聚落场景里）：
        ///     ① 人在场景里站着 → `PlayerEncounter.LocationEncounter.CreateAndOpenMissionController(loc, null, hero.CharacterObject)`；
        ///     ② 找不到位置（**队伍里的英雄通常属于这种**）→ `CampaignMission.OpenConversationMission(...)`（独立"对话 mission"）。
        ///   两条路都是 `MissionState` **压栈 / 弹栈**（`MissionState.cs:302-313` 的 `PushState`、`:128` 的 `PopState`）
        ///   ⇒ **聚落菜单与 `LocationEncounter` 全程没被动过**，所以对话结束后照常能关掉、照常能离开定居点。
        ///
        /// ⚠️ 本方法**绝不建遭遇**（不调 `RestartPlayerEncounter`）—— 那才会清掉
        ///   `Campaign.Current.LocationEncounter` 导致退出场景 0xC0000005（见 `TryOpenConversation` 的注释）。
        /// </summary>
        public static bool TryOpenConversationWithHeroInParty(Hero hero)
        {
            try
            {
                if (hero == null || !hero.IsAlive) { LogOpenFailure("英雄无效或已阵亡"); return false; }
                if (Campaign.Current == null || MobileParty.MainParty == null) { LogOpenFailure("战役/玩家部队为空"); return false; }
                if (MobileParty.MainParty.MapEvent != null) { LogOpenFailure("玩家在战斗中"); return false; }
                // ⚠️ 不能把 `PlayerEncounter.Current != null` 一律当拦路虎（ 修正）：
                //   它代表"**队伍遭遇**进行中"（`PlayerEncounter.Start()` 才会 `new PlayerEncounter()`），
                //   而定居点访问只建 `LocationEncounter`；原生 `GameMenuOverlay.cs:219` 更是把
                //   `PlayerEncounter.Current != null` 当作"走 location 路"的条件之一。
                //   ⇒ 只拦「有遭遇、且**没有**定居点上下文」= 真正的野战/攻城中途，不该往里插对话。
                if (PlayerEncounter.Current != null && PlayerEncounter.LocationEncounter == null)
                {
                    LogOpenFailure("已有进行中的队伍遭遇");
                    return false;
                }
                if (Hero.OneToOneConversationHero != null) { LogOpenFailure("已在对话中"); return false; }
                if (hero.PartyBelongedTo != MobileParty.MainParty) { LogOpenFailure("英雄不在玩家部队"); return false; }

                // ①【最轻、原生在"聚落菜单/大地图"下首选】当前状态就是 MapState 且没有 Mission 在跑
                //   ⚠️ 关键事实（ 二次调研纠正）：**聚落菜单本身就属于 MapState**
                //      （`MapState.cs:50-58` 的 GameMenuId、`MenuContext.cs:81`）⇒ 此时 `CampaignMapConversation.OpenConversation`
                //      **是可用的**，而且这是原生的首选写法：
                //        · `LordNeedsGarrisonTroopsIssueQuestBehavior.cs:676/708` —— 注册在 **`town` 菜单**上，直接开地图对话；
                //        · `GameMenuOverlay.cs:248`（菜单人物头像的 QuickConversation）同理。
                //      它**不推 MissionState、不加载场景**，结束由 `MapState.OnMapConversationOver()` → `MenuContext.Refresh()` 回菜单。
                //   ⚠️ 但海上例外：原生一律用 `OpenConversationMission`（海上没有地图对话可言），见 `GameMenuOverlay.cs:360-366`。
                //   ⚠️ 判据只用三条：**没有 Mission 在跑**（= 没进 3D 场景）+ **当前状态确实是 MapState**（API 硬要求）+ **不在海上**。
                bool atSea = false;
                try { atSea = MobileParty.MainParty.IsCurrentlyAtSea; } catch { }

                if (!atSea && Mission.Current == null && GameStateManager.Current?.ActiveState is MapState)
                {
                    ConversationCharacterData mapPlayer = new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                    ConversationCharacterData mapPartner = new ConversationCharacterData(hero.CharacterObject, PartyBase.MainParty);
                    CampaignMapConversation.OpenConversation(mapPlayer, mapPartner);
                    MeritDebug.Log("晋升", "已用地图对话开对话（MapState 且无 Mission：大地图或聚落菜单）");
                    return true;
                }

                // ② 聚落 3D 场景里，且这个人确实在场景里站着 → 原生 location mission（照抄 GameMenuOverlay.cs:219-227）
                if (LocationComplex.Current != null && PlayerEncounter.LocationEncounter != null)
                {
                    Location loc = null;
                    try { loc = LocationComplex.Current.GetLocationOfCharacter(hero); } catch { }
                    // 原生把「alley」改判为「center」（GameMenuOverlay.cs:222-225），照抄
                    if (loc != null && loc.StringId == "alley")
                    {
                        try { loc = LocationComplex.Current.GetLocationWithId("center"); } catch { }
                    }
                    if (loc != null)
                    {
                        try { CampaignEventDispatcher.Instance?.OnPlayerStartTalkFromMenu(hero); } catch { }

                        object mission = null;
                        try
                        {
                            mission = PlayerEncounter.LocationEncounter.CreateAndOpenMissionController(
                                loc, null, hero.CharacterObject);
                        }
                        catch (Exception lex)
                        {
                            MeritModSubModule.LogError("CreateAndOpenMissionController异常", lex);
                        }

                        if (mission != null)
                        {
                            MeritDebug.Log("晋升", string.Format("已用 location mission 开对话（{0} @ {1}）",
                                hero.Name != null ? hero.Name.ToString() : hero.StringId, loc.StringId));
                            return true;
                        }
                        // ⚠️ 返回 null = 该 location 不支持"带人开对话"（例如村里的非 village_center）
                        //    ⇒ 不报错、直接落到下面的③，别让玩家白等
                        MeritDebug.Log("晋升", string.Format(
                            "location「{0}」不支持带人开对话，回退到 conversation mission", loc.StringId));
                    }
                }

                // ③ 万能路：聚落场景里找不到这个人 / 海上 / 其它状态 → 独立"对话 mission"（原生队伍界面同款）
                //   ⚠️ 不建遭遇、不动 LocationEncounter；它是 `MissionState` 压栈，结束自动弹回原状态
                ConversationCharacterData playerData =
                    new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                ConversationCharacterData partnerData = new ConversationCharacterData(hero.CharacterObject, PartyBase.MainParty);
                CampaignMission.OpenConversationMission(playerData, partnerData);
                MeritDebug.Log("晋升", "CampaignMission.OpenConversationMission 已调用");
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TryOpenConversationWithHeroInParty异常", ex);
                return false;
            }
        }
    }
}
