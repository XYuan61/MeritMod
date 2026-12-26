using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄归附 · 武力占领的落账】（ 晚·十 维护者纠正后的架构）
    ///
    /// 【维护者原话】「原生应该是选择敌对行动，劫掠-强迫募兵-强征给养，我们相当于加一个**武力占领**。
    ///   上述三个原生都有**战斗和不战斗**的流程，意味着我们的接入点应该是在这个**战斗或者不战斗的函数前后**，
    ///   目前直接触发的劫掠像是你修改了劫掠的逻辑一样。」
    ///   ⇒ 本类定位：**我们是敌对行动家族的第四个成员**（不修改劫掠/募兵/给养任何一个），
    ///     只在原生"打 / 不打"两条分支的**落点**上把结果改成"占领"：
    ///       · **不打**（守军不接战 ⇒ 原生直接进 `raiding_village` 等待菜单）⇒ `BeforeGameMenuOpened` 拦下来 ⇒ 占领；
    ///       · **打**（守军接战 ⇒ raid 战斗 MapEvent）⇒ `MapEventEnded` 打赢 ⇒ 占领；打输 ⇒ 不占领（3 天内可重来）。
    ///     ⚠️ 两种情况最后都 `ForceRaid=false` + `PlayerEncounter.Finish()`（＝原生 End Raiding 那两行），
    ///        ⇒ **不进入劫掠、村子不会变 Looted**。
    ///
    /// 【为什么必须拦 `raiding_village` 这个菜单】
    ///   实力悬殊时守军不接战（ 晚·十 维护者指出）⇒ **根本没有战斗事件**，原生直接进劫掠等待菜单。
    ///   只挂 `MapEventEnded` 的那一版永远等不到 ⇒ 玩家看到的就是"掠夺"。
    ///   `raiding_village` 正是原生"不战斗分支"的落点 ⇒ 在这里改判，才是维护者说的"分岔之后"。
    ///
    /// ⚠️ 只认**我们自己发起的那次**（`HasPendingCapture`，只存内存、3 天过期）。
    /// ⚠️ 结束遭遇用 `MeritDeferredAction`（下一帧）：在菜单打开 / 战斗结束的回调里直接 `Finish` 容易跟原生菜单栈打架。
    /// </summary>
    internal class VillageCaptureBehavior : CampaignBehaviorBase
    {
        /// <summary>原生"不战斗分支"的落点菜单（`VillageHostileActionCampaignBehavior.cs:99`）</summary>
        private const string RaidingMenuId = "raiding_village";

        // ⭐ 我们这条"占领线"照抄的是原生「强迫募兵」那条兄弟线 ⇒ 它的**结算菜单**是 `force_volunteers_village`
        //   （`PlayerEncounter.cs:1798-1800`：不管打没打，收尾都会 `SwitchToMenu` 到它）。
        //   ⇒ 只要在这一个菜单上拦截，结算就完全归我们，不必再挂 MapEventEnded 改判、也不必拦 Raid 的推进。
        private const string ForceVolunteerMenuId = "force_volunteers_village";

        // ⭐ **刚完成占领的村 + 时刻**：`Capture` 里会先 `ClearPendingCapture`，
        //   而原生紧接着就可能准备进 `raiding_village`（劫掠等待菜单）——
        //   只判 `HasPendingCapture` 的版本会在这一刻**拦不住**，玩家就看到"打完仗又冒出一小段劫掠"。
        //   这里加一个短窗口把这一段也拦掉；窗口只有 8 秒，不会影响玩家之后真正想劫掠这座村。
        // ⚠️ 用 `Environment.TickCount` 差值 + `unchecked` 处理回绕（约 24.8 天一轮）。
        private static Settlement _recentCaptureSettlement;
        private static int _recentCaptureTick;
        private const int RecentCaptureWindowMs = 8000;

        /// <summary>
        /// ⭐⭐ **从源头掐掉劫掠推进**（不是等它跑完再改判）。
        ///
        /// 【为什么必须这么做】打村庄在引擎里**只有一种 MapEvent**（`PlayerEncounter.StartBattleInternal`：
        ///   `else if (_defenderParty.Settlement.IsVillage) → RaidEventComponent.CreateRaidEvent(...)`）——
        ///   设不设 `ForceRaid` 都一样。而 `RaidEventComponent.Update` 在**守军为 0 时每帧推进**：
        ///   扣 `Village.Hearth`、扣 `SettlementHitPoints`、给金币、把村子设成 `BeingRaided`。
        ///   实测（13:40:38）：MapEvent 建起来时有 52 名守军，**6 毫秒后原生就判定"不接战"**，
        ///   劫掠当场开始推进 ⇒ 玩家看到进度条一闪、村子被扣户数/耐久。
        ///   ⇒ 只要这次 Raid 是**我们发起的占领**，就**一次都不许它推进**：直接 `finish = true` 结束它。
        ///
        /// ⚠️ 判据用 `HasPendingCapture`：它在 `Capture` 落账时才清，而守卫要拦的正是"落账前那几帧"。
        /// ⛔ 只拦我们自己发起的那一次（`HasPendingCapture`），玩家自己真去劫掠**完全不受影响**。
        /// </summary>
        private static bool BlockRaidUpdatePrefix(RaidEventComponent __instance, ref bool finish)
        {
            try
            {
                if (__instance == null) return true;
                MapEvent me = __instance.MapEvent;
                if (me == null || !me.IsRaid) return true;

                Settlement s = me.MapEventSettlement;
                if (s == null) { try { s = ResolveSettlement(me); } catch { } }
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return true;

                finish = true;   // 让这次 Raid 立刻结束，一帧都不推进
                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] ★劫掠推进已拦下★ {0}：这次 Raid 是我们的占领 ⇒ 跳过推进并直接结束（不扣户数/耐久、不进 BeingRaided）",
                    SafeName(s)));
                return false;    // 跳过原方法
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄归附：劫掠推进守卫异常（已放行）", ex);
                return true;
            }
        }

        /// <summary>挂「劫掠推进守卫」（幂等）。由 `MeritModSubModule` 在初始化时调。</summary>
        public static void ApplyPatches(Harmony harmony)
        {
            try
            {
                if (harmony == null) return;
                var mi = AccessTools.Method(typeof(RaidEventComponent), "Update");
                if (mi == null)
                {
                    MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                        "[归附村] ★失败★ 劫掠推进守卫没挂上：找不到 RaidEventComponent.Update");
                    return;
                }
                harmony.Patch(mi, prefix: new HarmonyMethod(typeof(VillageCaptureBehavior), nameof(BlockRaidUpdatePrefix)));
                MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                    "[归附村] 劫掠推进守卫已挂：占领中的 Raid 一帧都不推进（从源头不进劫掠，而不是事后改判）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：挂劫掠推进守卫异常", ex); }
        }

        public override void RegisterEvents()
        {
            CampaignEvents.BeforeGameMenuOpenedEvent.AddNonSerializedListener(this, OnBeforeGameMenuOpened);
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, OnMapEventStarted);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
            CampaignEvents.VillageStateChanged.AddNonSerializedListener(this, OnVillageStateChanged);
        }

        public override void SyncData(IDataStore dataStore) { }

        // ══════════════════════ 分支 A：不战斗（守军不接战）══════════════════════

        /// <summary>
        /// ⭐ **"不战斗"分支的落点**：原生准备进 `raiding_village`（劫掠等待）时，如果这次是我们发起的占领，
        ///   就不许它进劫掠 —— 直接占领 + 结束遭遇。
        /// </summary>
        private void OnBeforeGameMenuOpened(MenuCallbackArgs args)
        {
            try
            {
                string menuId = SafeMenuId(args);
                bool isRaidMenu = string.Equals(menuId, RaidingMenuId, StringComparison.Ordinal);
                bool isForceVolunteerMenu = string.Equals(menuId, ForceVolunteerMenuId, StringComparison.Ordinal);
                // ⭐ 主路径 = `force_volunteers_village`（我们照抄募兵那条线）；`raiding_village` 只作旧档/兜底。
                if (!isRaidMenu && !isForceVolunteerMenu) return;

                Settlement s = PlayerEncounter.EncounterSettlement;
                if (s == null) { try { s = Settlement.CurrentSettlement; } catch { } }
                if (s == null) return;
                bool pending = VillageAllegianceManager.HasPendingCapture(s);
                bool justCaptured = _recentCaptureSettlement != null
                    && ReferenceEquals(_recentCaptureSettlement, s)
                    && unchecked(Environment.TickCount - _recentCaptureTick) >= 0
                    && unchecked(Environment.TickCount - _recentCaptureTick) < RecentCaptureWindowMs;
                if (!pending && !justCaptured) return;

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 不战斗分支（守军不接战 ⇒ 原生要进结算菜单 {0}）⇒ 拦下来改判占领：{1}｜村状态={2}",
                    menuId, SafeName(s), SafeVillageState(s)));

                Capture(s, "无战斗（守军不接战）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：不战斗分支拦截异常", ex); }
        }

        // ══════════════════════ 分支 B：战斗 ══════════════════════

        /// <summary>诊断：接管中的战斗一开始就把全字段打出来。</summary>
        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                if (mapEvent == null || (!mapEvent.IsRaid && !mapEvent.IsForcingVolunteers)) return;
                Settlement s = ResolveSettlement(mapEvent);
                if (s == null || !VillageAllegianceManager.HasPendingCapture(s)) return;

                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管战斗开始：{0}｜IsPlayerMapEvent={1}｜我方攻={2}｜攻方={3}｜守方={4}｜攻方人数={5}｜守方人数={6}",
                    SafeName(s), mapEvent.IsPlayerMapEvent, IsPlayerAttacker(mapEvent),
                    DescribeParty(attackerParty), DescribeParty(defenderParty),
                    SafeTroopCount(mapEvent, BattleSideEnum.Attacker),
                    SafeTroopCount(mapEvent, BattleSideEnum.Defender)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：接管战斗开始诊断异常", ex); }
        }

        /// <summary>⭐ 战斗分支的落点：赢了 ⇒ 占领；输了 ⇒ 不占领（可重来）。</summary>
        private void OnMapEventEnded(MapEvent mapEvent)
        {
            try
            {
                // ⭐ 我们这条线照抄「强迫募兵」⇒ 战斗类型是 `IsForcingVolunteers`（不再是 `IsRaid`）。
                //   两种都接受：前者是我们现在的路径，后者只留给旧档 / 兜底。
                if (mapEvent == null || (!mapEvent.IsRaid && !mapEvent.IsForcingVolunteers)) return;

                Settlement s = ResolveSettlement(mapEvent);
                bool pending = s != null && VillageAllegianceManager.HasPendingCapture(s);
                if (!IsPlayerAttacker(mapEvent) && !pending) return;   // 既不关我们的事、也没接管登记

                bool won = IsAttackerWin(mapEvent);
                MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                    "[归附村] 接管战斗结束：{0}｜IsPlayerMapEvent={1}｜我方攻={2}｜BattleState={3}｜WinningSide={4}｜我方胜={5}｜接管中={6}｜村状态={7}",
                    SafeName(s), mapEvent.IsPlayerMapEvent, IsPlayerAttacker(mapEvent),
                    mapEvent.BattleState, mapEvent.WinningSide, won, pending, SafeVillageState(s)));

                if (s == null || !pending) return;

                if (!won)
                {
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 接管中的战斗没打赢：{0} ⇒ 本次接管不生效（3 天内可再点一次）", SafeName(s)));
                    return;
                }

                Capture(s, "战斗胜利");
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：战斗结束后接管异常", ex); }
        }

        /// <summary>
        /// ⭐ **`Looted` 这一个落点上的两条完全不同的语义**（ 晚·十三 拆开；原来只有支路 1）。
        ///   · 支路 1（我方发起）：接管过程中村被劫掠完成 ⇒ 仍按**占领**处理（`★兜底★`，历史行为一字未改）。
        ///   · 支路 2（🆕 别人烧的）：村子在归附表里、这次不是我方发起 ⇒ **村被夺走**（`TryLoseVillage`）。
        ///
        /// 两条都建立在同一个原生事实上：`VillageStateChanged` 自带 `raiderParty`
        /// （`ChangeVillageStateAction.cs:14`），而维护者口中的"毁坏状态"就是 `VillageStates.Looted`（原生无 `Destroyed`）。
        /// ⚠️ 「正在接管、还没登记的村」不在归附表里 ⇒ 支路 2 的 `IsAllegiance` 天然挡住，
        ///   ⇒ 不会出现"敌人烧掉一座我正在抢的村"这种误伤。
        /// </summary>
        private void OnVillageStateChanged(Village village, Village.VillageStates oldState,
            Village.VillageStates newState, MobileParty raiderParty)
        {
            try
            {
                if (village == null || newState != Village.VillageStates.Looted) return;
                Settlement s = village.Settlement;
                if (s == null) return;

                // 「我方发起」= raiderParty 就是主队；⚠️ 两边任一为 null 都不算（避免双双 null 被当成相等）
                bool byMain = raiderParty != null && MobileParty.MainParty != null
                              && ReferenceEquals(raiderParty, MobileParty.MainParty);

                // ── 支路 1：我方接管的兜底占领（现有行为，判据未改）──
                if (byMain)
                {
                    if (!VillageAllegianceManager.HasPendingCapture(s)) return;
                    MeritDebug.LogPermanent(VillageAllegianceManager.LogTag,
                        "[归附村] ★兜底★ 接管中的村庄在落账前就被劫掠完成（前两条钩子都没生效）⇒ 仍按占领处理：" + SafeName(s));
                    Capture(s, "劫掠完成兜底");
                    return;
                }

                // ── 支路 2：🆕 村子被**别人**烧成荒废 ⇒ 直接收走 ──
                //   维护者口径：任何非我方势力烧的都算（土匪 / 佣兵 / 敌国正规军一视同仁）。
                //   ⚠️ `raiderParty == null` 也按失去处理：村确实荒废了，还挂着我的旗反而更不自洽；
                //      日志/局内消息会写"未知势力"，所以不会和"知道是谁烧的"混为一谈。
                if (!VillageAllegianceManager.IsAllegiance(s)) return;   // 不是我的村 ⇒ 一个字都不插手

                string who = DescribeRaider(raiderParty);
                string detail;
                if (VillageAllegianceManager.TryLoseVillage(s, who, out detail))
                {
                    MeritDebug.LogPermanent(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 失去村庄的判定：{0}｜掠夺者={1}｜状态 {2} ⇒ {3}",
                        SafeName(s), who, oldState, newState));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：劫掠完成处理异常", ex); }
        }

        /// <summary>掠夺者的可读名字：领主名 → 阵营名 → 部队名 → "未知势力"（宁可写"未知"也不编一个）。</summary>
        private static string DescribeRaider(MobileParty raider)
        {
            try
            {
                if (raider == null) return "未知势力";
                if (raider.LeaderHero != null && raider.LeaderHero.Name != null)
                {
                    string n = raider.LeaderHero.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
                if (raider.MapFaction != null && raider.MapFaction.Name != null)
                {
                    string n = raider.MapFaction.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
                if (raider.Name != null)
                {
                    string n = raider.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            return "未知势力";
        }

        // ══════════════════════ 唯一落账出口 ══════════════════════

        /// <summary>落账 + 结束这次遭遇（⛔ 不劫掠）。两条分支都走它 ⇒ 口径只有一个。</summary>
        private static void Capture(Settlement s, string reason)
        {
            string detail;
            if (!VillageAllegianceManager.CompleteForcedCapture(s, reason, out detail)) return;

            // 记下"刚占领"的村：紧接着原生可能还要进 `raiding_village`，靠这个短窗口拦住它
            // （`CompleteForcedCapture` 已经把 pending 清掉了，只判 pending 会漏）。
            _recentCaptureSettlement = s;
            _recentCaptureTick = Environment.TickCount;
            VillageAllegianceManager.BeginRelationWatch(15000);   // 落账后再延 15 秒，把收尾也盖住

            // ⭐⭐ **立刻**把村子从 `BeingRaided` 拉回 `Normal`（不等下一帧）。
            //   实测日志（pid 读取 12:42:07）：点下后 100ms 内村状态就已经是 `BeingRaided` ——
            //   原生在我们的拦截之前就把劫掠启动了（进度条一闪而过就是这个）。
            //   原来只在 deferred 里恢复 ⇒ 玩家会先看到那条劫掠进度条。
            //   ⚠️ 与 `RaidEventComponent.OnBeforeFinalize` 不冲突：它按 `SettlementHitPoints`
            //      决定 Looted/Normal，而我们刚占领时耐久几乎满 ⇒ 它也只会设 Normal。
            try
            {
                if (s != null && s.Village != null
                    && (s.Village.VillageState == Village.VillageStates.BeingRaided
                        || s.Village.VillageState == Village.VillageStates.ForcedForVolunteers
                        || s.Village.VillageState == Village.VillageStates.ForcedForSupplies))
                {
                    ChangeVillageStateAction.ApplyBySettingToNormal(s);
                    MeritDebug.Log(VillageAllegianceManager.LogTag,
                        "[归附村] 村子刚进 BeingRaided ⇒ **立刻**拉回 Normal（不等下一帧，避免闪出劫掠进度条）：" + SafeName(s));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("村庄归附：立刻恢复村庄状态异常", ex); }

            // ⭐ 关系量具第 ③ 拍：落账这一刻再拍一次 —— 与"② ApplyEncounterHostileAction 返回后"比，
            //   差值就是**战斗 + 那一小段劫掠**期间额外扣掉的关系（若一道都没少，说明重复扣不在这一层）。
            VillageAllegianceManager.SnapshotRelations(s, "③ 落账完成（战斗/劫掠之后）");

            try
            {
                InformationManager.DisplayMessage(new InformationMessage(
                    string.IsNullOrEmpty(detail) ? "这座村庄已归你所有" : detail));
            }
            catch { }

            // 结束遭遇：⛔ 不在回调里直接 Finish（会跟原生菜单栈打架）⇒ 排到下一帧
            MeritDeferredAction.Enqueue(() =>
            {
                try
                {
                    PlayerEncounter enc = PlayerEncounter.Current;
                    if (enc != null) enc.ForceRaid = false;
                    PlayerEncounter.Finish();
                    MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                        "[归附村] 接管完成（{0}）⇒ 已结束这次遭遇（不劫掠、不掠夺）：{1}", reason ?? "?", SafeName(s)));
                }
                catch (Exception ex) { MeritModSubModule.LogError("村庄归附：结束接管遭遇异常", ex); }

                try
                {
                    if (s != null && s.Village != null && s.Village.VillageState == Village.VillageStates.BeingRaided)
                    {
                        ChangeVillageStateAction.ApplyBySettingToNormal(s);
                        MeritDebug.Log(VillageAllegianceManager.LogTag,
                            "[归附村] 村庄状态 BeingRaided ⇒ 已恢复 Normal（接管不是劫掠）：" + SafeName(s));
                    }
                }
                catch (Exception ex) { MeritModSubModule.LogError("村庄归附：恢复村庄状态异常", ex); }
            });
        }

        // ══════════════════════ 小工具 ══════════════════════

        private static string SafeMenuId(MenuCallbackArgs args)
        {
            try
            {
                return (args != null && args.MenuContext != null && args.MenuContext.GameMenu != null)
                    ? args.MenuContext.GameMenu.StringId : null;
            }
            catch { return null; }
        }

        /// <summary>这场 MapEvent 打的是哪座定居点：**优先 `MapEventSettlement`**（原生专门为此留的属性）。</summary>
        private static Settlement ResolveSettlement(MapEvent mapEvent)
        {
            if (mapEvent == null) return null;
            try { if (mapEvent.MapEventSettlement != null) return mapEvent.MapEventSettlement; } catch { }
            try
            {
                MapEventSide def = mapEvent.GetMapEventSide(BattleSideEnum.Defender);
                if (def != null && def.LeaderParty != null) return def.LeaderParty.Settlement;
            }
            catch { }
            return null;
        }

        private static bool IsPlayerAttacker(MapEvent mapEvent)
        {
            try
            {
                if (MobileParty.MainParty == null) return false;
                MapEventSide atk = mapEvent.GetMapEventSide(BattleSideEnum.Attacker);
                if (atk == null || atk.LeaderParty == null) return false;
                if (ReferenceEquals(atk.LeaderParty, MobileParty.MainParty.Party)) return true;
                MobileParty leaderParty = atk.LeaderParty.MobileParty;
                if (leaderParty != null && ReferenceEquals(leaderParty, MobileParty.MainParty)) return true;
                try
                {
                    if (MobileParty.MainParty.Army != null && MobileParty.MainParty.Army.LeaderParty != null)
                        return ReferenceEquals(MobileParty.MainParty.Army.LeaderParty, leaderParty);
                }
                catch { }
            }
            catch { }
            return false;
        }

        /// <summary>我方是否赢了（`AttackerVictory` / `WinningSide == Attacker` / 守方后撤 都算）。</summary>
        private static bool IsAttackerWin(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent.BattleState == BattleState.AttackerVictory) return true;
                if (mapEvent.WinningSide == BattleSideEnum.Attacker) return true;
                if (mapEvent.BattleState == BattleState.DefenderPullBack) return true;
            }
            catch { }
            return false;
        }

        private static int SafeTroopCount(MapEvent mapEvent, BattleSideEnum side)
        {
            try
            {
                MapEventSide s = mapEvent.GetMapEventSide(side);
                return s != null ? s.HealthyTroopCountAtMapEventStart : -1;
            }
            catch { return -1; }
        }

        private static string DescribeParty(PartyBase p)
        {
            try
            {
                if (p == null) return "null";
                if (p.MobileParty != null)
                    return "队:" + (p.MobileParty.Name != null ? p.MobileParty.Name.ToString() : "?");
                if (p.Settlement != null)
                    return "地:" + (p.Settlement.Name != null ? p.Settlement.Name.ToString() : "?");
                return "?";
            }
            catch { return "?"; }
        }

        private static string SafeVillageState(Settlement s)
        {
            try { return (s != null && s.Village != null) ? s.Village.VillageState.ToString() : "null"; }
            catch { return "?"; }
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return (s != null && s.StringId != null) ? s.StringId : "（无名）";
        }
    }
}
