using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【押送车队】（ 维护者定案新增）—— 从荣军院取货后**自建一支队伍**把物资送到玩家处，卸完返航。
    ///
    /// 【与旧机制的关系】旧机制是把护民队的兵**塞进原生村民队伍**护航（`MeritHallEscortDispatchBehavior`，
    ///    已停用拨兵）。本类改成**自建队伍**：不碰原生村民队，队伍形态与识别方式照搬
    ///   项目已验证的 `CustomPartyComponent` 那套（见 `MeritHallEscortService.EnsureEscort`）。
    ///
    /// 【维护者拍板的口径】
    ///   · 每座领地同时**只能有一支**押送车队；
    ///   · 护民队**不足 <see cref="MinEscortSoldiers"/> 名士兵时拒绝押运**，提示「士兵不足，至少 50 名士兵才可以押运」；
    ///   · 兵从**护民队**里抽；物资**全部取走**（手动挑选仍走面板上的「取出…物资」，那是原生免费仓库界面）；
    ///   · 到玩家处**自动逐项并入背包** + 一条局内消息；**卸完立即返航**；
    ///   · 车队**不吃粮、不发饷**（`MeritMobilePartyFoodConsumptionModel` 的豁免条件
    ///     「custom party + 老家是荣军院村」**天然覆盖**本车队 —— 因为它的 `HomeSettlement` 就是那座荣军院村）；
    ///   · 车队**可以被劫**（维护者定案）：被打败时 `MapEvent.LootDefeatedPartyItems` 会把物资判给胜者 ⇒
    ///     玩家真的亏货，这正是"要派兵护送"的意义。覆灭时留永久级日志 + 局内消息。
    ///
    /// 【为什么不需要新存档键】
    ///   队伍实体本身随原生存档走（`CustomPartyComponent` 的 `_name`/`_homeSettlement`/`_customPartyBaseSpeed`
    ///   全是 `[SaveableField]`，且 `MobileParty.CreateParty` 会 `AddMobileParty`）。
    ///   而"这次押运走到哪一步了"**可以从原生状态推导**：
    ///     · 车队存在 ⟺ `FindConvoy(hall) != null`；
    ///     · 还在去程 ⟺ `DefaultBehavior == AiBehavior.EscortParty`；
    ///     · 已经返航 ⟺ `DefaultBehavior == AiBehavior.GoToSettlement`。
    ///   ⇒ 不新增 `SyncData` 键、不引入第二份状态，读档后靠每帧自愈把 AI 指令补回去（原版
    ///     `SnareTheWealthyIssueBehavior.HourlyTick` 就是这么做的）。
    ///
    /// ⚠️ 标记：哨兵值 **0.0002f**（驻军 = 原生默认 0，护民队 = 0.0001f，募兵队 = 0.05f）。
    ///   判定用「`IsCustomParty` + baseSpeed 哨兵 + `HomeSettlement` 是荣军院村」三合一。
    /// </summary>
    internal static class MeritConvoyService
    {
        /// <summary>
        /// 押运最低兵力（维护者  定：不足 50 名就拒绝押运）。
        /// ⚠️ 已知副作用（**已如实告知维护者**）：护民队编制上限 = 一级 25 / 二级 50 / 三级 100
        ///   （`MeritHallEscortService.GetEscortTroopCap`）⇒ **一级院永远凑不够 50 人，无法押运**；
        ///   二级院需要满编才刚好够。若要改口径，只需改这一个常量。
        /// </summary>
        public const int MinEscortSoldiers = 50;

        /// <summary>押送车队最多从护民队抽多少人（不给玩家单独调，维护者定案）</summary>
        private const int MaxConvoySoldiers = 10;

        /// <summary>车队人数上限（登记进 `MeritPartySizeLimitModel` 用；不给它就会被原生卡在 20 上下）</summary>
        private const int ConvoyPartySizeLimit = 20;

        /// <summary>哨兵值（见类注释；必须与驻军/护民队/募兵队都不同）</summary>
        private const float ConvoyBaseSpeedTag = 0.0002f;
        private const float SpeedEpsilon = 0.000001f;

        /// <summary>玩家可见名（同时是排查用标记）</summary>
        public const string ConvoyDisplayName = "荣军院押送车队";

        /// <summary>与玩家多近算"送到了"（地图单位，平方比较）</summary>
        private const float DeliverRadius = 3f;

        /// <summary>与老家多近算"到家了"</summary>
        private const float HomeRadius = 3f;

        private const string Tag = "押送";

        /// <summary>节流：两次状态机之间至少隔多少秒（每帧调用但不每帧干活）</summary>
        private const float TickInterval = 1.0f;

        private static float _sinceLastTick;

        // ══════════════════════════════ 识别 ══════════════════════════════

        /// <summary>这支部队是不是押送车队（不限定村庄）</summary>
        public static bool HasConvoyMark(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return false;
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                return cc != null && Math.Abs(cc.CustomPartyBaseSpeed - ConvoyBaseSpeedTag) < SpeedEpsilon;
            }
            catch { return false; }
        }

        /// <summary>取某座荣军院当前的押送车队（没有返回 null）</summary>
        public static MobileParty FindConvoy(Settlement hall)
        {
            if (hall == null) return null;
            try
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (!HasConvoyMark(mp)) continue;
                    try { if (mp.HomeSettlement == hall) return mp; } catch { }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("押送车队查找异常", ex); }
            return null;
        }

        /// <summary>队伍上限登记入口（供 `MeritPartySizeLimitModel` 调；**返回 0 = 不是我**）</summary>
        public static int GetConvoyPartySizeLimit(MobileParty mp)
        {
            return HasConvoyMark(mp) ? ConvoyPartySizeLimit : 0;
        }

        public static bool HasActiveConvoy(Settlement hall) { return FindConvoy(hall) != null; }

        /// <summary>面板显示用的一句话状态</summary>
        public static string GetStateText(Settlement hall)
        {
            MobileParty c = FindConvoy(hall);
            if (c == null) return "（没有在途车队）";
            try
            {
                return c.DefaultBehavior == AiBehavior.GoToSettlement ? "返航中" : "前往玩家处";
            }
            catch { return "在途"; }
        }

        // ══════════════════════════════ 前置校验 ══════════════════════════════

        /// <summary>
        /// 能不能发起押运。**全部判据都返回可读原因**（失败绝不静默）。
        /// </summary>
        public static bool CanRequest(Settlement hall, out string reason)
        {
            reason = null;
            try
            {
                if (hall == null || hall.Village == null) { reason = "这里不是荣军院。"; return false; }
                if (!MeritHallManager.IsMeritHall(hall)) { reason = "这座村庄已经不是荣军院了。"; return false; }

                // ② 每座领地同时只能有一支
                if (HasActiveConvoy(hall)) { reason = "这座荣军院已经有一支押送车队在路上了。"; return false; }

                // ③ 护民队存在
                MobileParty escort = MeritHallEscortService.GetEscort(hall);
                if (escort == null || !escort.IsActive)
                {
                    reason = "这里还没有护民队。先在「管理护民队」里把兵拨进来。";
                    return false;
                }

                // ④ 押运最低兵力（维护者定：不足 50 名拒绝押运）
                int have = 0;
                try { have = escort.MemberRoster != null ? escort.MemberRoster.TotalManCount : 0; } catch { }
                if (have < MinEscortSoldiers)
                {
                    reason = string.Format("士兵不足，至少 {0} 名士兵才可以押运（护民队现有 {1} 名）。",
                        MinEscortSoldiers, have);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送前置校验异常", ex);
                reason = "校验失败（详见日志）。";
                return false;
            }
        }

        // ══════════════════════════════ 发起 ══════════════════════════════

        /// <summary>
        /// 发起一次押运：建车队 → 抽兵 → 装货 → 下护送指令。
        /// ⚠️ 任一环节失败都**回滚并不留半死状态**：货没装成就不建队（建了也会立刻销毁）。
        /// </summary>
        public static bool Request(Settlement hall, bool fromStash, out string reason)
        {
            reason = null;
            if (!CanRequest(hall, out reason)) return false;

            MobileParty convoy = null;
            try
            {
                // ① 取源 roster
                ItemRoster src = fromStash ? hall.Stash : hall.ItemRoster;
                if (src == null) { reason = "这里没有可取的物资。"; return false; }
                if (CountItems(src) <= 0) { reason = "这里没有可取的物资。"; return false; }

                // ② 建车队（照 EnsureEscort 的创建序列；家属与老家都必须给对，食物豁免与识别都靠它）
                if (hall.OwnerClan == null || hall.OwnerClan.Leader == null)
                {
                    reason = "这座村庄还没有归属，立不起押送车队。";
                    return false;
                }

                convoy = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    hall.GatePosition,
                    0f,
                    hall,
                    new TextObject(ConvoyDisplayName),
                    Clan.PlayerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    Hero.MainHero,
                    "",
                    "",
                    ConvoyBaseSpeedTag);

                if (convoy == null)
                {
                    reason = "建立押送车队失败（详见日志）。";
                    MeritModSubModule.LogError("押送车队创建返回 null",
                        new InvalidOperationException("CreateCustomPartyWithTroopRoster returned null"));
                    return false;
                }

                // ③ 抽兵（先加后扣；失败保留原状）
                MobileParty escort = MeritHallEscortService.GetEscort(hall);
                int moved = MoveTroops(escort, convoy, MaxConvoySoldiers);

                // ⭐ ：家徽设为**玩家家族旗**。
                //   ⚠️ 不设的话 `MobileParty.Banner` 会落到 `MapFaction.Banner`，玩家入国后就是**王国旗**
                //     （`CustomPartyComponent.GetDefaultComponentBanner()` 硬返回 null，见 `MeritPartySelfProtection`）。
                MeritPartySelfProtection.ApplyClanBanner(convoy);

                // ④ 装货（先加后扣）
                int items = MoveAllItems(src, convoy.ItemRoster);

                if (items <= 0)
                {
                    // 货没装上 ⇒ 把兵退回去、拆掉车队，绝不留下空跑的车队
                    if (escort != null && convoy.MemberRoster != null)
                    {
                        MoveAllTroops(convoy, escort);
                    }
                    DestroyConvoy(convoy, "装货失败");
                    reason = "装货失败（详见日志），本次押运已取消。";
                    return false;
                }

                // ⑤ 指令：护送玩家（原版 SnareTheWealthyIssueBehavior:697 同款写法）
                try
                {
                    SetPartyAiAction.GetActionForEscortingParty(
                        convoy, MobileParty.MainParty, MobileParty.NavigationType.All,
                        isFromPort: false, isTargetingPort: false);
                    // 与送兵队同源：禁掉自行决策，保住"护送玩家"这个目标（原版护送先例同款）
                    try { convoy.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                }
                catch (Exception aex)
                {
                    MeritModSubModule.LogError("押送车队下护送指令失败", aex);
                }

                MeritModSubModule.LogInfo(string.Format(
                    "[押送] {0} 押送车队已出发：兵 {1} 人、物资 {2} 件（来源={3}），队 id={4}",
                    hall.StringId, moved, items, fromStash ? "贮藏处" : "村庄库房", convoy.StringId));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "押送车队已从「{0}」出发：{1} 名士兵、{2} 件物资。",
                    hall.Name != null ? hall.Name.ToString() : hall.StringId, moved, items)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("发起押送异常", ex);
                try { if (convoy != null) DestroyConvoy(convoy, "发起异常"); } catch { }
                reason = "发起押送失败（详见日志）。";
                return false;
            }
        }

        // ══════════════════════════════ 状态机 ══════════════════════════════

        /// <summary>
        /// 每帧驱动（由 `MeritModSubModule.OnApplicationTick` 调）。内部节流，不每帧干活。
        /// ⚠️ 本方法**不读 Mission**、只认 Campaign，场景内外都跑。
        /// </summary>
        public static void Tick(float dt)
        {
            try
            {
                _sinceLastTick += dt;
                if (_sinceLastTick < TickInterval) return;
                _sinceLastTick = 0f;

                if (Campaign.Current == null || MobileParty.MainParty == null) return;
                if (MeritHallManager.Halls == null || MeritHallManager.Halls.Count == 0) return;

                for (int i = 0; i < MeritHallManager.Halls.Count; i++)
                {
                    MeritHallRecord rec = MeritHallManager.Halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                    Settlement hall = null;
                    try { hall = Settlement.Find(rec.SettlementId); } catch { }
                    if (hall == null) continue;

                    MobileParty convoy = FindConvoy(hall);
                    if (convoy == null) continue;

                    if (!convoy.IsActive)
                    {
                        // 车队被消灭（多半是被劫）—— 物资与兵都没了，如实告知
                        MeritModSubModule.LogWarn(string.Format(
                            "[押送] {0} 的押送车队已不存在（多半在途中被击溃 ⇒ 物资与押运兵已损失）", hall.StringId));
                        continue;
                    }

                    AiBehavior beh = AiBehavior.None;
                    try { beh = convoy.DefaultBehavior; } catch { }

                    // 心跳（每队每 5 秒一行）：维护者怀疑「运粮也有问题」——
                    // 这里把"车队卡住/走错地方"需要的原始量一次打全，不必再靠猜。
                    LogHeartbeat(hall, convoy, beh);

                    if (beh == AiBehavior.GoToSettlement)
                    {
                        // ⚠️ 同「送兵队」的教训：原生 AI 会把目标换掉。返航段若目标不是本院 ⇒ 重新下令。
                        string tgt = "-";
                        try { tgt = convoy.TargetSettlement != null ? convoy.TargetSettlement.StringId : "-"; } catch { }
                        if (!string.Equals(tgt, hall.StringId, StringComparison.Ordinal))
                        {
                            MeritModSubModule.LogWarn(string.Format(
                                "[押送] {0} 返航目标异常：目标={1}（应为 {2}）⇒ 重新下令", hall.StringId, tgt, hall.StringId));
                            IssueReturnOrder(hall, convoy);
                            continue;
                        }
                        TryFinishReturn(hall, convoy);
                        continue;
                    }

                    // 去程：没在护送就补一次（读档自愈）
                    if (beh != AiBehavior.EscortParty)
                    {
                        try
                        {
                            SetPartyAiAction.GetActionForEscortingParty(
                                convoy, MobileParty.MainParty, MobileParty.NavigationType.All,
                                isFromPort: false, isTargetingPort: false);
                            try { convoy.Ai.SetDoNotMakeNewDecisions(true); } catch { }
                        }
                        catch { }
                        continue;
                    }

                    // 到了 ⇒ 交付
                    if (IsNearMainParty(convoy)) TryDeliver(hall, convoy);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送状态机异常", ex);
            }
        }

        /// <summary>车队是否已到玩家身边（同聚落 或 距离够近）</summary>
        private static bool IsNearMainParty(MobileParty convoy)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null) return false;
                if (main.CurrentSettlement != null && convoy.CurrentSettlement == main.CurrentSettlement) return true;
                return convoy.Position.Distance(main.Position) <= DeliverRadius;
            }
            catch { return false; }
        }

        /// <summary>交付：物资逐项并入玩家背包 + 局内消息，然后转入返航</summary>
        private static void TryDeliver(Settlement hall, MobileParty convoy)
        {
            int kinds = 0, count = 0;
            try
            {
                PartyBase main = MobileParty.MainParty.Party;
                if (main == null) return;
                ItemRoster src = convoy.ItemRoster;
                if (src == null) return;

                var snap = SnapshotItems(src);
                for (int i = 0; i < snap.Count; i++)
                {
                    ItemRosterElement el = snap[i];
                    try
                    {
                        // 先加后扣（跨容器搬兵的固定纪律）
                        main.ItemRoster.AddToCounts(el.EquipmentElement, el.Amount);
                        src.AddToCounts(el.EquipmentElement, -el.Amount);
                        kinds++;
                        count += el.Amount;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("押送交付单项失败：" + (el.EquipmentElement.Item != null ? el.EquipmentElement.Item.StringId : "?"), ex);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送交付异常", ex);
            }

            if (count <= 0) return;   // 一件都没交出去 ⇒ 下次再试（不静默改状态）

            MeritModSubModule.LogInfo(string.Format("[押送] {0} 押送车队已抵达，交付 {1} 类 / {2} 件物资", hall.StringId, kinds, count));
            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                "押送车队已抵达：{0} 类物资（{1} 件）已放进你的行囊，车队返回荣军院。", kinds, count)));

            // 转入返航
            try
            {
                IssueReturnOrder(hall, convoy);
                MeritModSubModule.LogInfo(string.Format("[押送] {0} 押送车队开始返航", hall.StringId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送车队返航指令失败（下一帧重试）", ex);
            }
        }

        /// <summary>
        /// 下「回荣军院村」的返航指令（**唯一出口**）。
        /// ⚠️ 与送兵队同源修正：`SetDoNotMakeNewDecisions(true)` 防止原生 AI 改目标；
        ///   停错聚落时先请出聚落再下令。
        /// </summary>
        private static void IssueReturnOrder(Settlement hall, MobileParty convoy)
        {
            try
            {
                try
                {
                    if (convoy.CurrentSettlement != null && convoy.CurrentSettlement != hall)
                    {
                        LeaveSettlementAction.ApplyForParty(convoy);
                    }
                }
                catch (Exception ex) { MeritModSubModule.LogError("押送车队请出聚落失败", ex); }

                convoy.SetMoveGoToSettlement(hall, MobileParty.NavigationType.All, isTargetingThePort: false);
                try { convoy.Ai.SetDoNotMakeNewDecisions(true); } catch { }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送车队返航下单失败", ex);
            }
        }

        /// <summary>返航到村：兵并回护民队 → 拆掉车队</summary>
        private static void TryFinishReturn(Settlement hall, MobileParty convoy)
        {
            bool atHome;
            try
            {
                atHome = convoy.CurrentSettlement == hall
                    || convoy.Position.Distance(hall.GatePosition) <= HomeRadius;
            }
            catch { atHome = false; }
            if (!atHome) return;   // 还在路上

            MobileParty escort = MeritHallEscortService.GetEscort(hall);
            if (escort == null || !escort.IsActive)
            {
                // ⚠️ 纪律：**绝不擅自销账** —— 护民队不在就把人留在车里，等它回来（或玩家重建）再并回去。
                MeritModSubModule.LogWarn(string.Format(
                    "[押送] {0} 车队已到家但护民队不在 ⇒ 人先留在车里，等护民队重建后再并回（暂不拆队）", hall.StringId));
                return;
            }

            int back = 0;
            try { back = MoveAllTroops(convoy, escort); }
            catch (Exception ex) { MeritModSubModule.LogError("押送车队返航并队失败", ex); }

            DestroyConvoy(convoy, "返航完成");
            MeritModSubModule.LogInfo(string.Format("[押送] {0} 押送车队返航完成，{1} 名士兵已并回护民队", hall.StringId, back));
        }

        // ══════════════════════════════ 搬运（先加后扣）══════════════════════════════

        /// <summary>把护民队的健康兵搬到车队，最多 max 人；返回实际搬走人数</summary>
        private static int MoveTroops(MobileParty src, MobileParty dst, int max)
        {
            if (src == null || dst == null || max <= 0) return 0;
            TroopRoster s, d;
            try { s = src.MemberRoster; d = dst.MemberRoster; } catch { return 0; }
            if (s == null || d == null) return 0;

            var snap = new List<KeyValuePair<CharacterObject, int>>();
            try
            {
                for (int i = 0; i < s.Count && snap.Count < 64; i++)
                {
                    var el = s.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    int healthy = el.Number - el.WoundedNumber;   // 只抽健康兵，伤员留队养着
                    if (healthy <= 0) continue;
                    snap.Add(new KeyValuePair<CharacterObject, int>(el.Character, healthy));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("押送抽兵：读护民队失败", ex); return 0; }

            int moved = 0;
            for (int i = 0; i < snap.Count && moved < max; i++)
            {
                CharacterObject c = snap[i].Key;
                int n = Math.Min(snap[i].Value, max - moved);
                if (n <= 0) continue;
                try
                {
                    d.AddToCounts(c, n);       // 先加
                    s.AddToCounts(c, -n);      // 后扣
                    moved += n;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format("押送抽兵失败：{0} x{1}", c != null ? c.StringId : "?", n), ex);
                }
            }
            return moved;
        }

        /// <summary>车队里的人全部并回（返航用）</summary>
        private static int MoveAllTroops(MobileParty src, MobileParty dst)
        {
            int moved = 0;
            TroopRoster s, d;
            try { s = src.MemberRoster; d = dst.MemberRoster; } catch { return 0; }
            if (s == null || d == null) return 0;

            var snap = new List<KeyValuePair<CharacterObject, int>>();
            try
            {
                for (int i = 0; i < s.Count; i++)
                {
                    var el = s.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    snap.Add(new KeyValuePair<CharacterObject, int>(el.Character, el.Number));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("押送并队：读车队失败", ex); return 0; }

            for (int i = 0; i < snap.Count; i++)
            {
                CharacterObject c = snap[i].Key;
                int n = snap[i].Value;
                try
                {
                    d.AddToCounts(c, n);
                    s.AddToCounts(c, -n);
                    moved += n;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format("押送并队失败：{0} x{1}", c != null ? c.StringId : "?", n), ex);
                }
            }
            return moved;
        }

        /// <summary>源 roster 的全部物品搬进车队；返回件数</summary>
        private static int MoveAllItems(ItemRoster src, ItemRoster dst)
        {
            if (src == null || dst == null) return 0;
            int moved = 0;
            var snap = SnapshotItems(src);
            for (int i = 0; i < snap.Count; i++)
            {
                ItemRosterElement el = snap[i];
                try
                {
                    dst.AddToCounts(el.EquipmentElement, el.Amount);   // 先加
                    src.AddToCounts(el.EquipmentElement, -el.Amount);  // 后扣
                    moved += el.Amount;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("押送装货失败：" +
                        (el.EquipmentElement.Item != null ? el.EquipmentElement.Item.StringId : "?"), ex);
                }
            }
            return moved;
        }

        private static List<ItemRosterElement> SnapshotItems(ItemRoster roster)
        {
            var list = new List<ItemRosterElement>();
            if (roster == null) return list;
            try
            {
                for (int i = 0; i < roster.Count; i++)
                {
                    var el = roster.GetElementCopyAtIndex(i);
                    if (el.Amount <= 0) continue;
                    if (el.EquipmentElement.Item == null) continue;
                    list.Add(el);
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("押送：物品快照失败", ex); }
            return list;
        }

        /// <summary>车队心跳（每队每 5 秒一行）：目标/当前聚落、离玩家与离村门距离、人数、AI 与海上状态</summary>
        private static readonly Dictionary<string, float> _heartbeatElapsed = new Dictionary<string, float>();

        private static void LogHeartbeat(Settlement hall, MobileParty convoy, AiBehavior beh)
        {
            try
            {
                float acc;
                _heartbeatElapsed.TryGetValue(convoy.StringId, out acc);
                acc += TickInterval;
                if (acc < 5f) { _heartbeatElapsed[convoy.StringId] = acc; return; }
                _heartbeatElapsed[convoy.StringId] = 0f;

                string target = "-", current = "-";
                try { target = convoy.TargetSettlement != null ? convoy.TargetSettlement.StringId : "-"; } catch { }
                try { current = convoy.CurrentSettlement != null ? convoy.CurrentSettlement.StringId : "-"; } catch { }

                float toPlayer = -1f, toHall = -1f, speed = -1f;
                bool atSea = false, aiDisabled = false;
                try { if (MobileParty.MainParty != null) toPlayer = convoy.Position.Distance(MobileParty.MainParty.Position); } catch { }
                try { toHall = convoy.Position.Distance(hall.GatePosition); } catch { }
                try { speed = convoy.Speed; } catch { }
                try { atSea = convoy.IsCurrentlyAtSea; } catch { }
                try { aiDisabled = convoy.Ai != null && convoy.Ai.IsDisabled; } catch { }

                MeritModSubModule.LogInfo(string.Format(
                    "[押送] 心跳 {0} 队={1}：Default={2}，目标聚落={3}，当前聚落={4}，离玩家={5:0.0}，离村门={6:0.0}，人数={7}，物资={8} 件，速度={9:0.0}，AI禁用={10}，在海上={11}",
                    hall.StringId, convoy.StringId, beh, target, current, toPlayer, toHall,
                    SafeTroops(convoy), CountItems(convoy.ItemRoster), speed, aiDisabled, atSea));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送心跳异常", ex);
            }
        }

        private static int SafeTroops(MobileParty p)
        {
            try { return p.MemberRoster != null ? p.MemberRoster.TotalManCount : 0; } catch { return 0; }
        }

        private static int CountItems(ItemRoster roster)        {
            int n = 0;
            var snap = SnapshotItems(roster);
            for (int i = 0; i < snap.Count; i++) n += snap[i].Amount;
            return n;
        }

        private static void DestroyConvoy(MobileParty convoy, string why)
        {
            try
            {
                if (convoy == null) return;
                DestroyPartyAction.Apply(null, convoy);
                // ⚠️ 事后回读验证（与 RemoveEscort 同一条纪律）
                if (convoy.IsActive)
                {
                    MeritModSubModule.LogWarn(string.Format("[押送] 车队 {0} 销毁后仍 IsActive=true（{1}）", convoy.StringId, why));
                }
                else
                {
                    MeritDebug.Log(Tag, string.Format("[押送] 车队 {0} 已销毁（{1}）", convoy.StringId, why));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("押送车队销毁失败（" + why + "）", ex);
            }
        }
    }
}
