using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从部队航海支持（战帆 NavalDLC）：
    /// 1) 建队/击溃重建时按侍从等阶自动配船（1阶Light/2阶Medium/3阶Heavy），保证总运力≥部队人数；幂等，已有船不覆盖。
    /// 2) 大地图指令目标点修正：去定居点时在海上走 PortPosition、陆地走 GatePosition；自算点吸附到当前导航能力可通行面，杜绝直线卡山/卡岸。
    /// 航海基础类型(Ship/ShipHull/ChangeShipOwnerAction)位于游戏核心程序集、v1.3-v1.4 全版本存在；
    /// 未装战帆时文化 AvailableShipHulls 为空，配船整体自动跳过，不会因缺 DLC 崩溃。
    /// </summary>
    internal static class SquireNavalHelper
    {
        private const int MaxShipsPerParty = 20;

        /// <summary>为侍从独立带队部队自动配船。MobilePartyCreated 事件与击溃重建后各调用一次，内部幂等。</summary>
        public static void EnsureShipsForParty(MobileParty mp)
        {
            try
            {
                if (mp == null || !mp.IsActive || mp.LeaderHero == null || !mp.IsLordParty) return;
                Hero hero = mp.LeaderHero;
                if (!SquireManager.IsSquire(hero)) return;
                CultureObject culture = hero.Culture;
                if (culture == null || culture.AvailableShipHulls == null || culture.AvailableShipHulls.Count == 0)
                    return; // 未安装战帆或该文化无船型：无航海能力，整体跳过

                int needed = Math.Max(1, mp.Party.NumberOfAllMembers);
                // 已有船则以其总运力为起点：只增不换（不覆盖玩家手配船），运力已够直接返回
                int capacity = 0, existing = 0;
                if (mp.Ships != null)
                    foreach (Ship es in mp.Ships) { capacity += Math.Max(1, es.TotalCrewCapacity); existing++; }
                if (capacity >= needed) return;

                int rank = SquireRank.GetRank(hero);
                // ShipType 枚举顺序 Light=0/Medium=1/Heavy=2（反编译确认）；该枚举在部分版本核心程序集不可直接引用，用整型比较规避
                int wantIdx = rank >= 3 ? 2 : (rank == 2 ? 1 : 0);
                List<ShipHull> pool = culture.AvailableShipHulls.Where(h => h != null && (int)h.Type == wantIdx).ToList();
                if (pool.Count == 0)
                    pool = culture.AvailableShipHulls.Where(h => h != null).ToList(); // 该档次缺失则用本文化全部船型兜底
                if (pool.Count == 0) return;

                int made = 0;
                while (capacity < needed && (existing + made) < MaxShipsPerParty)
                {
                    ShipHull hull = pool[MBRandom.RandomInt(pool.Count)];
                    Ship ship = new Ship(hull);
                    ChangeShipOwnerAction.ApplyByMobilePartyCreation(mp.Party, ship);
                    capacity += Math.Max(1, ship.TotalCrewCapacity);
                    made++;
                }

                // 已有船却无锚地、且正停在港口：绑定锚地（对齐原生加船流程）
                if (!mp.Anchor.IsValid && mp.CurrentSettlement != null && mp.CurrentSettlement.HasPort)
#if VERSION_1_5
                    mp.Anchor.Settlement = mp.CurrentSettlement;
#else
                    mp.Anchor.SetSettlement(mp.CurrentSettlement);
#endif

                if (made > 0)
                {
                    string[] tierName = { "轻型", "中型", "重型" };
                    MeritDebug.Log("侍从航海", string.Format("{0} 按{1}阶({2})新增配船{3}艘(原有{4})，运力{5}/兵员{6}",
                        hero.Name, rank, tierName[wantIdx], made, existing, capacity, needed));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureShipsForParty异常", ex);
            }
        }

        /// <summary>去定居点的正确交互点：部队当前在海上且该点有港→PortPosition，否则 GatePosition（陆地城门）。</summary>
        public static CampaignVec2 GateOrPortPoint(MobileParty mp, Settlement s)
        {
            if (s == null) return (mp != null && mp.Position.IsValid()) ? mp.Position : CampaignVec2.Zero;
            if (mp != null && mp.IsCurrentlyAtSea && s.HasPort) return s.PortPosition;
            return s.GatePosition;
        }

        /// <summary>
        /// 把任意自算目标点吸附到部队当前导航能力(陆/海/两栖)可通行的导航面；失败回退自身位置，绝不返回无效点/山体。
        ///
        /// 🔴🔴  **真机崩溃修复**（CrashDoctor 完整栈，玩家 pid=14736 / 19:45:04）：
        /// <code>
        /// System.AccessViolationException（读/写受保护内存）
        ///   at ManagedCallbacks.ScriptingInterfaceOfIMBMapScene.GetNearestFaceCenterForPositionWithPath
        ///   at SandBox.MapScene.GetNearestFaceCenterForPositionWithPath
        ///   at MeritMod.Core.SquireNavalHelper.SnapNavigable            ← 我们
        ///   at MeritMod.Core.SquireNavalHelper.FixDirectivePoint        ← 我们
        ///   at MeritMod.Core.SquireFollowAiPatch.Prefix                 ← 我们
        ///   at MobilePartyAi.GetBehaviors_Patch1 → TickInternal → Campaign.PartiesThink
        /// </code>
        /// **根因**：`MBMapScene` 把 `pathFaceRecord.FaceIndex` **原样**传给原生当 `startFaceIndex`
        /// （`MBMapScene.cs:20`），而 `MobileParty.CurrentNavigationFace` 就是 `Position.Face`
        /// （`MobileParty.cs:988`），后者在**位置没有对应网格面时**是 `PathFaceRecord.NullFaceRecord` = **-1**
        /// （`CampaignVec2.Face` 懒算 `MapSceneWrapper.GetFaceIndex`，拿不到就是 -1）。
        /// ⇒ 原生拿 `-1` 去索引面表 = `faces[-1]` ⇒ **访问违例**。
        /// ⚠️⚠️ **托管 try/catch 拦不住**：跨 P/Invoke 的 AV 在 .NET 4 默认策略下直接终结进程
        ///   （不是普通异常，`catch` 里那一行永远执行不到）⇒ 唯一防线是**根本不发起这次调用**。
        ///
        /// **修法**（三道闸门，任何一道不过就回退，且**留一次可见日志**）：
        ///   ① `MapSceneWrapper` 必须可用；② **`CurrentNavigationFace.IsValid()` 必须为真**（本次崩溃就是它）；
        ///   ③ `excludedFaceIds` 不能为 null（`MBMapScene` 里会取 `.Length`）。
        /// **顺带对齐原生口径**：原生三处调用（`MobileParty.MovePartyToTheClosestLand` /
        ///   `MobilePartyAi:458` / `AIMoveToNearestLandBehavior:32`）**一律传 `targetIsLand: true`**，
        ///   全游戏没有任何一处传 `false`；我们原来传 `!mp.IsCurrentlyAtSea` ⇒ 队伍在海上时会去找
        ///   "另一张区域图"，而**没装 NavalDLC 时那张图根本不存在**（玩家这就是无 DLC 环境）。
        ///   ⇒ 现在只有「真的在海上 **且** 模型确认它有航海能力」才传 `false`。
        /// </summary>
        public static CampaignVec2 SnapNavigable(MobileParty mp, CampaignVec2 target)
        {
            if (mp == null) return target;
            try
            {
                Campaign campaign = Campaign.Current;
                if (campaign == null || campaign.MapSceneWrapper == null)
                {
                    NoteSkip("MapSceneWrapper 不可用");
                    return Fallback(mp, target);
                }

                MobileParty.NavigationType nav = mp.NavigationCapability;
                if (target.IsValid() && NavigationHelper.IsPositionValidForNavigationType(target, nav))
                    return target;

                // ② 本次崩溃的直接原因：FaceIndex = -1 传给原生 ⇒ faces[-1] ⇒ AV（catch 不住）
                PathFaceRecord face = mp.CurrentNavigationFace;
                if (!face.IsValid())
                {
                    NoteSkip("CurrentNavigationFace 无效(FaceIndex=-1)");
                    return Fallback(mp, target);
                }

                int[] invalid = campaign.Models.PartyNavigationModel.GetInvalidTerrainTypesForNavigationType(nav);
                if (invalid == null) invalid = _noInvalidTerrain;   // MBMapScene 会取 .Length

                // 只有「真在海上 + 模型确认有航海能力」才允许指向另一张区域图（无 NavalDLC 时恒为 true）
                bool navalRegion = false;
                try
                {
                    navalRegion = mp.IsCurrentlyAtSea
                        && campaign.Models.PartyNavigationModel.HasNavalNavigationCapability(mp);
                }
                catch { navalRegion = false; }

                CampaignVec2 near = campaign.MapSceneWrapper.GetNearestFaceCenterForPositionWithPath(
                    face, !navalRegion, Campaign.MapDiagonal * 0.5f, invalid);
                if (near.IsValid()) return near;
                return Fallback(mp, target);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SnapNavigable异常", ex);
                return Fallback(mp, target);
            }
        }

        /// <summary>`excludedFaceIds` 的空表（`int[]` 不能传 null —— `MBMapScene` 会取 `.Length`）</summary>
        private static readonly int[] _noInvalidTerrain = new int[0];

        /// <summary>回退：优先部队自身位置，其次原目标点</summary>
        private static CampaignVec2 Fallback(MobileParty mp, CampaignVec2 target)
        {
            try
            {
                if (mp != null && mp.Position.IsValid()) return mp.Position;
            }
            catch { }
            return target;
        }

        /// <summary>跳过吸附的留痕：**按"部队+原因"去重**，同一支部队同一原因只打一行（避免每 tick 刷屏）。</summary>
        private static void NoteSkip(string reason)
        {
            try
            {
                string key = reason ?? "?";
                if (!_skipReasons.Add(key)) return;
                MeritDebug.LogPermanent("侍从航海", string.Format(
                    "导航吸附已跳过（{0}）：该原因本局只报一次。⚠️ 传 -1 面索引给原生会直接 AV（2026-10-19 玩家崩溃根因）",
                    key));
            }
            catch { }
        }

        private static readonly HashSet<string> _skipReasons = new HashSet<string>();

        /// <summary>GetBehaviors 出口统一修正指令目标点：GoToSettlement 补门/港点，点类指令吸附可通行面；EngageParty 等跟部队指令不动。</summary>
        public static void FixDirectivePoint(MobileParty mp, SquirePartyBrain.AiDirective dir)
        {
            if (mp == null || dir == null) return;
            switch (dir.Behavior)
            {
                case AiBehavior.GoToSettlement:
                    if (!dir.Point.IsValid())
                    {
                        Settlement s = (dir.Object as PartyBase)?.Settlement;
                        if (s != null) dir.Point = GateOrPortPoint(mp, s);
                    }
                    break;
                case AiBehavior.GoToPoint:
                case AiBehavior.FleeToPoint:
                case AiBehavior.PatrolAroundPoint:
                    dir.Point = SnapNavigable(mp, dir.Point);
                    break;
            }
        }
    }
}
