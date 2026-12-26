using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace MeritMod.Core
{
    /// <summary>
    /// 【驻留英雄被"外部路径"带回队伍】的看守（ 维护者报的 bug）。
    ///
    /// 【现象】维护者在村里时，用原生那个「接受英雄入队」把侍女 / 头人带回部队 ⇒ 人确实回队了，
    ///   但**我们的状态没刷新**：`SquireInfo` 还挂着 `StationedHallId`、`PartyModeRaw` 还是 `Stationed`
    ///   ⇒ 系统一直以为他还在村里当值（维护者原话："英雄状态没有刷新"）。
    ///
    /// 【证据】原生那条路 = 大地图覆盖层的上下文菜单（`GameMenuOverlay.cs:321-334`，`MenuOverlayContextList.TakeToParty`）：
    ///   只做 `LeaveSettlementAction.ApplyForCharacterOnly` + `AddHeroToPartyAction.Apply`，**全程不碰我们的档案**。
    ///   对照我们的正门（侍从对话「别留在村子」= `SquireDialogCampaignBehavior` → `MeritHallStationService.Recall`）
    ///   一共 6 步，原生这条只做了第 3、4 步。
    ///
    /// 【挂点判据】**不打在 UI 上**，打在**唯一官方出口** `AddHeroToPartyAction.Apply(Hero, MobileParty, bool)`：
    ///   全量搜 v1.4 反编译源码，**整个游戏只有 11 处**调用它（原生 TakeToParty / 领主对话 / 同伴归队 /
    ///   囚禁释放 …）⇒ 挂这一处就能覆盖以后新增的任何入口（铁律：挂点看"谁调用它"，不看"名字像不像"）。
    ///
    /// ⚠️ **手动挂**（`Apply(HarmonyInstance)`），不走 `PatchAll` 自动挂（照项目惯例）。
    /// ⚠️ Postfix 一律 try-catch 放行原生；只在"加进玩家主队"时动手。
    /// ⚠️ 挂载成功 / 命中各留一行**永远可见**的正面日志（否则"没执行"与"执行了没命中"在日志里同形）。
    /// </summary>
    public static class HallStationExternalRecallPatch
    {
        /// <summary>手动挂载（由 `MeritModSubModule` 在补丁注册段调用）</summary>
        public static void Apply(Harmony harmony)
        {
            try
            {
                var mi = AccessTools.Method(typeof(AddHeroToPartyAction), "Apply",
                    new[] { typeof(Hero), typeof(MobileParty), typeof(bool) });
                if (mi == null)
                {
                    MeritModSubModule.LogInfo("[驻留] ⚠️ 找不到 AddHeroToPartyAction.Apply ⇒ 外部入队看守**未挂上**");
                    return;
                }

                harmony.Patch(mi, postfix: new HarmonyMethod(
                    AccessTools.Method(typeof(HallStationExternalRecallPatch), "Postfix")));

                MeritModSubModule.LogInfo("[驻留] 外部入队看守已挂载：AddHeroToPartyAction.Apply（覆盖原生全部入队入口）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("外部入队看守挂载失败", ex);
            }
        }

        /// <summary>原生把英雄加进队伍之后：如果他本该还在荣军院驻留，就补做召回收尾。</summary>
        private static void Postfix(Hero hero, MobileParty party)
        {
            try
            {
                if (hero == null || party == null) return;
                if (party != MobileParty.MainParty) return;

                SquireInfo info = SquireManager.GetSquireByHero(hero);
                if (info == null) return;
                if (!MeritHallStationService.IsStationed(info)) return;

                if (MeritHallStationService.FinishExternalRecall(hero, info, "外部入队路径 AddHeroToPartyAction"))
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[驻留] ⭐ 命中外部入队路径 ⇒ 已补做召回收尾：{0}（档案原先仍挂着驻留标记）", hero.StringId));
                }
            }
            catch (Exception ex)
            {
                // ⚠️ 一律放行原生：我们的收尾失败不该影响"英雄已经进队"这个既成事实
                MeritModSubModule.LogError("外部入队看守 Postfix 异常", ex);
            }
        }
    }
}
