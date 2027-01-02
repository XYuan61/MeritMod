using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using Newtonsoft.Json;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace MeritMod.Core
{
    /// <summary>
    /// 【一封在途的信鸽】—— 存进独立存档键 `Merit_PigeonDispatches`（逐条 JSON，照 `VassalClanManager` 的既有模式）。
    /// ⚠️ 只存**绝对天数**与**快照名**：英雄对象读档后要重新 `ResolveHero`，不在记录里缓存引用。
    /// </summary>
    [Serializable]
    public class PigeonDispatch
    {
        /// <summary>收信英雄 `Hero.StringId`（主键）</summary>
        public string TargetHeroId { get; set; }

        /// <summary>收信人名字快照（英雄丢失时日志/提示用）</summary>
        public string TargetNameSnapshot { get; set; }

        /// <summary>派出日（战役绝对天数）</summary>
        public int DispatchDay { get; set; }

        /// <summary>回信日（到这一天就弹确认）</summary>
        public int ArriveDay { get; set; }

        /// <summary>当时付的邮资（作废时原路退回）</summary>
        public int Price { get; set; }

        /// <summary>当时算出的距离（取整，只作日志与核对用）</summary>
        public int Distance { get; set; }
    }

    /// <summary>
    /// 【派遣信鸽】—— 业务唯一出口（发信判定 / 计价 / 到点弹确认 / 开远程对话 / 存档全在这里）。
    ///
    /// 维护者的口径（唯一真源，改这里先改它）：
    ///   · 对象：**玩家 ↔ 百科里当前这位英雄**；
    ///   · 到点以后：**远程传书对话**（关掉盖在大地图上的界面，直接开地图对话，人不挪窝）；
    ///   · 路上天数：**随机 1~2 天**；
    ///   · 价格：**甲式线性** `clamp(20 + 距离 × 0.4, 20, 800)`；
    ///   · 按钮文案：「派遣信鸽」。
    ///
    /// ⚠️ 判据只在这里写一份：Mixin 只负责把命令转进来，prefab 只管按钮长什么样。
    /// ⚠️ 本功能**不新增 MCM 键**（新增键 = 动维护者配置，未授权）。
    /// </summary>
    public static class MeritPigeonService
    {
        /// <summary>存档键（独立键，不动 `Merit_Ver`）</summary>
        public const string SaveKey = "Merit_PigeonDispatches";

        private const string LogTag = "信鸽";

        // ── 计价与天数（维护者口径，改之前先问）──
        private const float PriceBase = 20f;
        private const float PricePerUnit = 0.4f;
        private const int PriceMin = 20;
        private const int PriceMax = 800;

        /// <summary>
        /// 「路程算不出来」的门槛。原生 `DefaultMapDistanceModel` 在不连通时返回 `100000000f`（1e8）量级；
        /// 这里取 1e7 是**更保守**的门槛（1e8 > 1e7 ⇒ 判得出来），⛔ 不是"原生同款值"，别按 1e8 改回去。
        /// </summary>
        private const float UnreachableThreshold = 1e7f;

        private static List<PigeonDispatch> _pending = new List<PigeonDispatch>();

        // C3：会话代数 / 在途弹窗锁（owner+gen 比清）/ 顺延日志节流（全内存，不新增存档键）
        private static readonly object _inFlightSync = new object();
        private static int _sessionGeneration;
        private static string _inFlightTargetId;
        private static PigeonDispatch _inFlightOwner;
        private static int _inFlightGen;
        private static string _lastDeferLogKey;
        private static int _lastDeferLogDay = -1;
        private static int _deferRepeatCount;

        /// <summary>在途的信鸽（只读给日志/调试用）</summary>
        public static List<PigeonDispatch> Pending { get { return _pending; } }

        /// <summary>C3 纯内存闸门状态（运行时 BuildArrivalGateState 读真实原生对象；离线可用同一生产纯函数逐条件验真）。</summary>
        internal sealed class PigeonGateState
        {
            public bool CampaignReady = true;
            public bool MapState = true;
            public bool NoMission = true;
            public bool NoEncounter = true;
            public bool MainPartyExists = true;
            public bool MainNotInMapEvent = true;
            public bool MainNotInSiege = true;
            public bool NoPlayerSiege = true;
            public bool MainHeroExists = true;
            public bool MainHeroNotPrisoner = true;
            public bool MainNotAtSea = true;
            public bool NotInConversation = true;
            public bool NoInquiryActive = true;
            public bool NoInFlight = true;
        }

        /// <summary>到点弹框统一安全闸门（纯函数）：仅全部条件满足才 true；任一不满足返回中文原因。</summary>
        internal static bool EvaluateArrivalGate(PigeonGateState s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "闸门状态为空"; return false; }
            if (!s.CampaignReady) { reason = "游戏尚未就绪(Campaign为空)"; return false; }
            if (!s.MapState) { reason = "当前不是大地图状态"; return false; }
            if (!s.NoMission) { reason = "当前处于场景/任务中"; return false; }
            if (!s.NoEncounter) { reason = "当前有遭遇战"; return false; }
            if (!s.MainPartyExists) { reason = "找不到玩家部队"; return false; }
            if (!s.MainNotInMapEvent) { reason = "玩家部队正在战斗(MapEvent)"; return false; }
            if (!s.MainNotInSiege) { reason = "玩家部队正在围城(SiegeEvent)"; return false; }
            if (!s.NoPlayerSiege) { reason = "玩家正在围城(PlayerSiege)"; return false; }
            if (!s.MainHeroExists) { reason = "找不到玩家角色"; return false; }
            if (!s.MainHeroNotPrisoner) { reason = "玩家被俘"; return false; }
            if (!s.MainNotAtSea) { reason = "玩家在海上"; return false; }
            if (!s.NotInConversation) { reason = "正在对话中"; return false; }
            if (!s.NoInquiryActive) { reason = "已有其他询问/弹窗进行中"; return false; }
            if (!s.NoInFlight) { reason = "已有信鸽弹窗在途"; return false; }
            return true;
        }

        /// <summary>目标在途战斗/围城补检（纯函数；PartyBelongedTo==null 的目标不拦）。</summary>
        internal static string EvaluateTargetCombatBlocker(bool hasParty, bool inMapEvent, bool inSiegeEvent)
        {
            if (!hasParty) return null;
            if (inMapEvent) return "他正在战斗里，等打完再传书吧。";
            if (inSiegeEvent) return "他正在围城，顾不上拆信。";
            return null;
        }

        private static string GetTargetCombatBlocker(Hero hero)
        {
            bool hasParty = false, inMap = false, inSiege = false;
            try
            {
                MobileParty p = hero != null ? hero.PartyBelongedTo : null;
                if (p != null) { hasParty = true; inMap = p.MapEvent != null; inSiege = p.SiegeEvent != null; }
            }
            catch { }
            return EvaluateTargetCombatBlocker(hasParty, inMap, inSiege);
        }

        private static bool IsInConversation()
        {
            try { return IsBusyTalking(); } catch { return true; }
        }

        private static PigeonGateState BuildArrivalGateState()
        {
            var s = new PigeonGateState();
            try { s.CampaignReady = Campaign.Current != null; } catch { s.CampaignReady = false; }
            try { s.MapState = GameStateManager.Current != null && GameStateManager.Current.ActiveState is MapState; } catch { s.MapState = false; }
            try { s.NoMission = Mission.Current == null; } catch { s.NoMission = false; }
            try { s.NoEncounter = PlayerEncounter.Current == null; } catch { s.NoEncounter = false; }
            MobileParty main = null;
            try { main = MobileParty.MainParty; } catch { main = null; }
            s.MainPartyExists = main != null;
            try { s.MainNotInMapEvent = main != null && main.MapEvent == null; } catch { s.MainNotInMapEvent = false; }
            try { s.MainNotInSiege = main != null && main.SiegeEvent == null; } catch { s.MainNotInSiege = false; }
            try { s.NoPlayerSiege = PlayerSiege.PlayerSiegeEvent == null; } catch { s.NoPlayerSiege = false; }
            Hero me = null;
            try { me = Hero.MainHero; } catch { me = null; }
            s.MainHeroExists = me != null;
            try { s.MainHeroNotPrisoner = me != null && !me.IsPrisoner; } catch { s.MainHeroNotPrisoner = false; }
            try { s.MainNotAtSea = main != null && !main.IsCurrentlyAtSea; } catch { s.MainNotAtSea = false; }
            try { s.NotInConversation = !IsInConversation(); } catch { s.NotInConversation = false; }
            try { s.NoInquiryActive = !InformationManager.IsAnyInquiryActive(); } catch { s.NoInquiryActive = false; }
            s.NoInFlight = _inFlightTargetId == null;
            return s;
        }

        private static bool CheckArrivalGate(out string reason)
        {
            try { return EvaluateArrivalGate(BuildArrivalGateState(), out reason); }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：安全闸门读取异常", ex); reason = "闸门读取异常"; return false; }
        }

        private static bool IsSessionValid(int gen, PigeonDispatch rec)
        {
            return gen == _sessionGeneration && _pending != null && rec != null && _pending.Contains(rec);
        }

        private static bool TryReserveInFlight(PigeonDispatch rec, int gen)
        {
            lock (_inFlightSync)
            {
                if (rec == null || gen != _sessionGeneration) return false;
                if (_inFlightTargetId != null) return false;
                _inFlightTargetId = rec.TargetHeroId; _inFlightOwner = rec; _inFlightGen = gen;
                return true;
            }
        }

        private static void ReleaseInFlight(PigeonDispatch rec, int gen)
        {
            try
            {
                lock (_inFlightSync)
                {
                    if (rec == null || gen != _sessionGeneration || _inFlightTargetId == null) return;
                    if (ReferenceEquals(_inFlightOwner, rec) && string.Equals(_inFlightTargetId, rec.TargetHeroId, StringComparison.Ordinal) && _inFlightGen == gen)
                    { _inFlightTargetId = null; _inFlightOwner = null; _inFlightGen = 0; }
                }
            }
            catch { }
        }

        private static void ResetDeferLogState()
        {
            _lastDeferLogKey = null; _lastDeferLogDay = -1; _deferRepeatCount = 0;
        }

        private static void LogStaleCallback(string callback, PigeonDispatch rec, int gen)
        {
            try
            {
                MeritDebug.Log(LogTag, string.Format(
                    "[信鸽] 旧回调已丢弃：{0}｜目标={1}（{2}）｜发送代={3}，当前代={4}（或记录已结清）",
                    callback, rec != null ? (rec.TargetNameSnapshot ?? "(未知)") : "(空)", rec != null ? (rec.TargetHeroId ?? "(空)") : "(空)", gen, _sessionGeneration));
            }
            catch { }
        }

        private static void LogDeferThrottled(PigeonDispatch rec, string reason)
        {
            try
            {
                int today = -1; try { today = (int)CampaignTime.Now.ToDays; } catch { }
                string key = (rec != null ? rec.TargetHeroId : "") + "|" + (reason ?? "");
                if (string.Equals(key, _lastDeferLogKey, StringComparison.Ordinal))
                {
                    _deferRepeatCount++;
                    if (today != _lastDeferLogDay)
                    {
                        _lastDeferLogDay = today;
                        MeritDebug.Log(LogTag, string.Format("[信鸽] 顺延持续（同因不刷屏）：目标={0}（{1}）｜原因={2}｜累计重复={3}",
                            rec != null ? rec.TargetNameSnapshot : "(未知)", rec != null ? rec.TargetHeroId : "(空)", reason, _deferRepeatCount));
                    }
                    return;
                }
                _lastDeferLogKey = key; _lastDeferLogDay = today; _deferRepeatCount = 0;
                MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 顺延：目标={0}（{1}）⇒ {2}｜顺延到 {3}",
                    rec != null ? (rec.TargetNameSnapshot ?? "(未知)") : "(空)", rec != null ? rec.TargetHeroId : "(空)", reason, rec != null ? rec.ArriveDay : today + 1));
            }
            catch { }
        }

        private static void LogGateDeferThrottled(string reason)
        {
            try
            {
                int today = -1; try { today = (int)CampaignTime.Now.ToDays; } catch { }
                string key = "(gate)|" + (reason ?? "");
                if (string.Equals(key, _lastDeferLogKey, StringComparison.Ordinal))
                {
                    _deferRepeatCount++;
                    if (today != _lastDeferLogDay) { _lastDeferLogDay = today; MeritDebug.Log(LogTag, "[信鸽] 全局闸门持续顺延（同因不刷屏）：" + reason + "｜累计=" + _deferRepeatCount); }
                    return;
                }
                _lastDeferLogKey = key; _lastDeferLogDay = today; _deferRepeatCount = 0;
                MeritDebug.LogPermanent(LogTag, "[信鸽] 到点弹框全局闸门未满足，安静顺延（记录原样保留）：" + (reason ?? "未知原因"));
            }
            catch { }
        }

        // ══════════════════════ 发信判定 ══════════════════════

        /// <summary>
        /// 能不能给这位英雄发信。**返回 false 时 `reason` 一定是一句能直接给玩家看的话**（不返回 null）。
        /// 出参 `distance` 是路程（地图单位，取整），`price` 是这一封的邮资。
        /// </summary>
        public static bool CanSend(Hero hero, out string reason, out int distance, out int price)
        {
            reason = null; distance = 0; price = PriceMin;
            try
            {
                // ⚠️ 总开关只管**派新信**；已派出的照常回信（`DailyTick` 里**不**判这个开关）。
                if (!MeritModSettings.PigeonSystemOn) { reason = "信鸽功能已关闭（设置 → 百科 → 信鸽 里可以打开）。"; return false; }

                if (hero == null) { reason = "找不到这个人。"; return false; }
                Hero me = Hero.MainHero;
                if (me == null) { reason = "找不到你的角色。"; return false; }
                if (hero == me) { reason = "信鸽没法送给自己。"; return false; }
                if (!hero.IsAlive) { reason = "他不在了。"; return false; }
                if (hero.IsPrisoner) { reason = "他现在是囚犯，信鸽到不了。"; return false; }
                if (hero.IsFugitive) { reason = "他正在逃亡，找不到落脚处。"; return false; }
                try
                {
                    if (hero.PartyBelongedTo != null && hero.PartyBelongedTo == MobileParty.MainParty)
                    { reason = "他就在你的队伍里，直接说话就好。"; return false; }
                }
                catch { }
                if (IsOnTheWay(hero.StringId)) { reason = "你已经给他派过信鸽了，等回信吧。"; return false; }

                // ⚠️ 目标正在打仗 / 围城：信鸽飞得到，但「到点开对话」必然失败 ⇒ 现在就说明白，别收钱。
                try
                {
                    MobileParty tp = hero.PartyBelongedTo;
                    if (tp != null && tp.MapEvent != null) { reason = "他正在战斗里，等打完再说吧。"; return false; }
                    if (tp != null && tp.SiegeEvent != null) { reason = "他正在围城，顾不上拆信。"; return false; }
                }
                catch { }

                float d = ComputeDistance(hero);
                if (d >= UnreachableThreshold || float.IsNaN(d) || d < 0f)
                { reason = "这里没有路能让信鸽飞过去。"; return false; }

                distance = (int)(d + 0.5f);
                price = ComputePrice(d);

                int gold = 0;
                try { gold = me.Gold; } catch { }
                if (gold < price)
                { reason = string.Format("邮资要 {0} 第纳尔，你只有 {1}。", price, gold); return false; }

                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：发信判定异常", ex);
                reason = "出了点问题，这次发不了。";
                return false;
            }
        }

        /// <summary>
        /// 【路程】优先走原生可通行路径（`DistanceHelper`，含海陆切换）；
        /// 目标既不在部队也不在定居点（例如被别的机制挂住）时才退回直线距离。
        /// ⚠️ 直线距离会**低估**隔海的路程，所以只在兜底分支用。
        /// </summary>
        private static float ComputeDistance(Hero hero)
        {
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || hero == null) return float.MaxValue;

                MobileParty targetParty = null;
                try { targetParty = hero.PartyBelongedTo; } catch { }
                if (targetParty != null && targetParty != main)
                {
                    return DistanceHelper.FindClosestDistanceFromMobilePartyToMobileParty(
                        main, targetParty, MobileParty.NavigationType.All);
                }

                Settlement targetSettlement = null;
                try { targetSettlement = hero.CurrentSettlement; } catch { }
                if (targetSettlement == null)
                { try { targetSettlement = hero.StayingInSettlement; } catch { } }
                if (targetSettlement != null)
                {
                    return DistanceHelper.FindClosestDistanceFromMobilePartyToSettlement(
                        main, targetSettlement, MobileParty.NavigationType.All);
                }

                // 兜底：直线距离（`GetMapPoint` 是原生聚合出口：定居点 → 囚禁方 → 所在部队）
                var point = hero.GetMapPoint();
                if (point == null) return float.MaxValue;
                return main.Position.Distance(point.Position);
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "算路程异常，按不可达处理：" + ex.Message);
                return float.MaxValue;
            }
        }

        /// <summary>邮资 = `clamp(20 + 距离 × 0.4, 20, 800)`。⚠️ 老版本没有 `Math.Clamp`，手写。</summary>
        private static int ComputePrice(float distance)
        {
            double p = PriceBase + distance * PricePerUnit;
            if (p < PriceMin) p = PriceMin;
            if (p > PriceMax) p = PriceMax;
            return (int)(p + 0.5);
        }

        /// <summary>是不是已经给他派过一封还在路上的</summary>
        private static bool IsOnTheWay(string heroId)
        {
            if (string.IsNullOrEmpty(heroId) || _pending == null) return false;
            for (int i = 0; i < _pending.Count; i++)
            {
                PigeonDispatch p = _pending[i];
                if (p != null && p.TargetHeroId == heroId) return true;
            }
            return false;
        }

        // ══════════════════════ 发信 ══════════════════════

        /// <summary>
        /// 派出一封。返回是否真的派出去了（钱已扣、记录已落）。
        ///
        /// ⚠️⚠️ **价格以玩家在确认框里看到的那一份为准**（`confirmedPrice` / `confirmedDistance`）。
        ///   确认框不暂停游戏，目标会走、金库会变 ⇒ `Dispatch` 里再算一遍的结果可能不同；
        ///   此时**拒绝并请玩家重新点一次**，绝不"按新价扣、按旧价同意"。
        /// ⚠️ 扣钱与落记录之间必须能回滚：落记录失败 ⇒ 原路退钱，否则玩家付了钱却没有信鸽。
        /// </summary>
        public static bool Dispatch(Hero hero, int confirmedDistance, int confirmedPrice)
        {
            bool paid = false;
            int price = confirmedPrice;
            try
            {
                string reason; int distance; int priceNow;
                if (!CanSend(hero, out reason, out distance, out priceNow))
                {
                    Hint(reason);
                    return false;
                }

                if (priceNow != confirmedPrice)
                {
                    Hint(string.Format("情况变了：邮资已经从 {0} 变成 {1}（他走远了 / 走近了）。请重新点一次「派遣信鸽」。",
                        confirmedPrice, priceNow));
                    MeritDebug.Log(LogTag, string.Format("[信鸽] 拒发：确认价 {0} ≠ 当前价 {1}（目标={2}）",
                        confirmedPrice, priceNow, hero.StringId));
                    return false;
                }

                // ⚠️ 先扣钱再落记录（`GiveGoldAction` 内部按 min(金库, 金额) 夹，所以钱在上面已经查过）；
                //   落记录失败要回滚，见下面的 catch。
                GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, price, false);
                paid = true;

                int today = (int)CampaignTime.Now.ToDays;
                int days = MBRandom.RandomInt(1, 3);          // 1 或 2（右开区间）
                var rec = new PigeonDispatch
                {
                    TargetHeroId = hero.StringId,
                    TargetNameSnapshot = DisplayName(hero),
                    DispatchDay = today,
                    ArriveDay = today + days,
                    Price = price,
                    Distance = confirmedDistance,
                };
                _pending.Add(rec);
                paid = false;                                  // 记录已落，钱就是该付的了

                Hint(string.Format("信鸽已放飞：{0}，邮资 {1} 第纳尔，约 {2} 天后回信。", rec.TargetNameSnapshot, price, days));
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★派出★ 目标={0}（{1}）｜路程={2}｜邮资={3}｜派出日={4}｜回信日={5}｜在途={6}{7}",
                    rec.TargetNameSnapshot, hero.StringId, confirmedDistance, price, today, rec.ArriveDay, _pending.Count,
                    MeritModSettings.PigeonInstantOn ? "｜模式=立即送达" : "｜模式=延时"));

                // ⭐ 立即送达：不提前 Remove；记录只在真正开成对话 RemoveRecord 时结清。
                //   ShowArrivalWhenClear 捕获 rec+gen；下一帧若原确认框/其他询问未退，有限帧等待，不绕过 IsAnyInquiryActive。
                if (MeritModSettings.PigeonInstantOn)
                {
                    int sendGen = _sessionGeneration;
                    MeritDeferredAction.Enqueue(() => ShowArrivalWhenClear(rec, sendGen, 0));
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：派出异常", ex);
                // 钱扣了、记录没落成 ⇒ 原路退回（绝不留下"付了钱却没有信鸽"的状态）
                if (paid)
                {
                    try
                    {
                        GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, price, false);
                        MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 派出失败已退款：邮资 {0} 已退回", price));
                    }
                    catch (Exception rex) { MeritModSubModule.LogError("信鸽：派出失败退款异常", rex); }
                }
                return false;
            }
        }

        // ══════════════════════ 每日到点 ══════════════════════

        /// <summary>
        /// 每日 tick（`MeritCampaignBehavior.OnDailyTick` 里调）：到点的信鸽弹确认。
        /// ⚠️ **一天只弹一封**并 `return`：同一天到点好几封时连弹窗口会盖住玩家（原生只有一个弹窗位）。
        /// ⚠️ 目标已经死了 / 被俘 / 找不到 ⇒ 记一行永久日志 + **原路退钱** + 作废，不留僵尸记录。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                // C3 #1：最前统一安全闸门；任一不满足直接安静 return（不读/改任何记录，不退款，不设锁，不打断暂停/弹窗）
                string gateReason;
                if (!CheckArrivalGate(out gateReason)) { LogGateDeferThrottled(gateReason); return; }
                if (_pending == null || _pending.Count == 0) return;
                int gen = _sessionGeneration;
                int today = (int)CampaignTime.Now.ToDays;
                var snapshot = new List<PigeonDispatch>(_pending);
                for (int n = 0; n < snapshot.Count; n++)
                {
                    if (gen != _sessionGeneration) return;
                    PigeonDispatch rec = snapshot[n];
                    if (rec == null || !_pending.Contains(rec)) continue;
                    if (today < rec.ArriveDay) continue;
                    Hero hero = ResolveHero(rec.TargetHeroId);
                    // C3 #2：目标在途战斗/围城优先于死亡/退款分支判定；只顺延、不删/不退
                    string busy = GetTargetCombatBlocker(hero);
                    if (busy != null) { Postpone(rec, busy, gen); continue; }
                    string why = null;
                    if (hero == null) why = "他不在这个世界上了";
                    else if (!hero.IsAlive) why = "他已经不在了";
                    else if (hero.IsPrisoner) why = "他成了囚犯";
                    else if (hero.IsFugitive) why = "他还在逃亡";
                    if (why != null)
                    {
                        _pending.Remove(rec);
                        ReleaseInFlight(rec, gen);
                        RefundAndVoid(rec, why);
                        return;
                    }
                    // 目标刚并入玩家主队：只安静顺延，绝不当作僵尸记录退款作废
                    if (IsInPlayerParty(hero)) { Postpone(rec, "他已经在你队伍里了，先不弹信鸽，改日再看", gen); continue; }
                    // 弹窗前锁/二次安全复核（ShowArrival 内部再过 CheckArrivalGate 并 TryReserveInFlight）
                    ShowArrival(rec, gen);
                    return; // 一天只弹一封
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：每日到点异常", ex); }
        }

        private static void ShowArrivalWhenClear(PigeonDispatch rec, int gen, int attempt)
        {
            try
            {
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("ShowArrivalWhenClear", rec, gen); return; }
                bool inquiry = false; try { inquiry = InformationManager.IsAnyInquiryActive(); } catch { inquiry = true; }
                if (inquiry || IsInConversation())
                {
                    if (attempt < 90) { int next = attempt + 1; MeritDeferredAction.Enqueue(() => ShowArrivalWhenClear(rec, gen, next)); return; }
                    Postpone(rec, "确认框或其他询问长时间未退，顺延", gen);
                    return;
                }
                ShowArrival(rec, gen);
            }
            catch (Exception ex) { ReleaseInFlight(rec, gen); MeritModSubModule.LogError("信鸽：立即送达等待异常", ex); }
        }

        private static void ShowArrival(PigeonDispatch rec, int gen)
        {
            try
            {
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("ShowArrival", rec, gen); return; }
                string gateReason;
                if (!CheckArrivalGate(out gateReason))
                {
                    Postpone(rec, "到达弹窗安全闸门未满足：" + gateReason, gen);
                    return;
                }
                Hero hero = ResolveHero(rec.TargetHeroId);
                if (hero == null || !hero.IsAlive || hero.IsPrisoner || hero.IsFugitive || IsInPlayerParty(hero))
                { Postpone(rec, "目标暂时不可达，改日再试", gen); return; }
                string targetBusy = GetTargetCombatBlocker(hero);
                if (targetBusy != null) { Postpone(rec, targetBusy, gen); return; }
                if (!TryReserveInFlight(rec, gen)) { Postpone(rec, "已有信鸽弹窗在途", gen); return; }
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("ShowArrival", rec, gen); ReleaseInFlight(rec, gen); return; }

                string name = DisplayName(hero);
                int days = rec.ArriveDay - rec.DispatchDay;
                string text = days <= 0
                    ? string.Format("信鸽已经带到{0}了，回信就在这儿。要现在拆开看吗？", name)
                    : string.Format("信鸽飞了 {0} 天，把{1}的回信带回来了。要现在拆开看吗？", days, name);
                bool alreadyPaused = false;
                try { alreadyPaused = MBCommon.IsPaused; } catch { }

                InformationManager.ShowInquiry(new InquiryData(
                    "信鸽回信", text, true, true, "现在拆信", "改日再说",
                    () =>
                    {
                        if (!IsSessionValid(gen, rec)) { LogStaleCallback("InquiryConfirm", rec, gen); return; }
                        MeritDeferredAction.Enqueue(() => OpenConversation(rec, gen, 0));
                    },
                    () =>
                    {
                        if (!IsSessionValid(gen, rec)) { LogStaleCallback("InquiryPostpone", rec, gen); return; }
                        MeritDeferredAction.Enqueue(() => Postpone(rec, "玩家改日再说", gen));
                    }), !alreadyPaused);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★回信★ 目标={0}（{1}）｜实走={2}天｜路程={3}｜邮资={4}｜已弹确认面板（在途锁={5}）",
                    name, hero.StringId, days, rec.Distance, rec.Price, _inFlightTargetId ?? "(空)"));
            }
            catch (Exception ex) { ReleaseInFlight(rec, gen); MeritModSubModule.LogError("信鸽：弹回信确认异常", ex); }
        }

        // ══════════════════════ 远程传书对话 ══════════════════════

        /// <summary>
        /// 拆信 ⇒ **远程传书对话**：先关掉盖在大地图上的界面（百科/部队/家族页都算），
        /// 再等场景退干净，最后开**地图对话**（`CampaignMapConversation`，不加载场景、人不挪窝）。
        /// ⚠️ 为什么不在点击回调里直接开：那是 Gauntlet 的 `Command.Click` 栈，拆界面 + 切对话会卡死（见 `MeritDeferredAction`）。
        /// </summary>
        private static void OpenConversation(PigeonDispatch rec, int gen, int waitAttempt = 0)
        {
            try
            {
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("OpenConversation", rec, gen); return; }
                bool inquiry = false; try { inquiry = InformationManager.IsAnyInquiryActive(); } catch { inquiry = true; }
                if (inquiry)
                {
                    if (waitAttempt < 90) { int next = waitAttempt + 1; MeritDeferredAction.Enqueue(() => OpenConversation(rec, gen, next)); return; }
                    Postpone(rec, "确认框/其他询问长时间未退出，顺延", gen);
                    return;
                }
                Hero hero = ResolveHero(rec.TargetHeroId);
                string blocker = DescribeBlocker(hero);
                if (blocker != null)
                {
                    Postpone(rec, "开对话前检查未过：" + blocker, gen); // 先释放锁
                    Hint(blocker);
                    return;
                }
                try { CloseEncyclopedia(); } catch { }
                try { MeritScreenHelper.CloseMapOverlays(); } catch { }
                MeritScreenHelper.RunWhenSceneClear("信鸽传书", () =>
                {
                    try
                    {
                        if (!IsSessionValid(gen, rec)) { LogStaleCallback("RunWhenSceneClear", rec, gen); return; }
                        Hero fresh; string why;
                        if (!TryPrepareOpen(rec, gen, out fresh, out why))
                        {
                            MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 等待后复核未过，回退顺延：目标={0}（{1}）⇒ {2}", rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId, why));
                            Postpone(rec, "落地前复核未过：" + why, gen);
                            return;
                        }
                        if (OpenMapConversation(fresh, rec, gen)) RemoveRecord(rec, gen);
                        else Postpone(rec, "地图对话未能开启或超时取消，回退顺延", gen);
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("信鸽：场景清除回调异常", ex);
                        try { Postpone(rec, "开对话回调异常，回退顺延：" + ex.Message, gen); } catch { ReleaseInFlight(rec, gen); }
                    }
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：拆信开对话异常", ex);
                try { Postpone(rec, "拆信开对话异常，回退顺延：" + ex.Message, gen); } catch { ReleaseInFlight(rec, gen); }
            }
        }

        /// <summary>
        /// 【是否正在跟人说话】—— **唯一出口**，`DescribeBlocker` 与 `OpenMapConversation` 共用。
        ///
        /// ⚠️ **不能只看 `OneToOneConversationHero`**：`OneToOneConversationAgent` 只在
        ///   `ConversationAgents.Count == 1` 时返回值，**多方对话时返回 null** ⇒ 只看它会漏判，
        ///   结果是把别人正在进行的对话顶掉。
        /// ⚠️ 两处必须用同一判据：它们之间隔着 `RunWhenSceneClear` 的等待窗口（最多 600 帧），
        ///   多方对话完全可能在这个窗口里起来。
        /// </summary>
        private static bool IsBusyTalking()
        {
            try
            {
                if (Hero.OneToOneConversationHero != null) return true;
                return Campaign.Current?.ConversationManager?.IsConversationInProgress ?? false;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【开对话前置检查 · 唯一出口】返回 `null` = 可以开；否则是一句能直接给玩家看的原因。
        ///
        /// ⚠️⚠️ **判据按三档写，不要混成一锅**（维护者纠正过一次判据漂移：把"原生查不查"当成"安不安全"）：
        ///
        /// ① **硬边界**（不满足会 NRE）—— 只有一条：
        ///    `ConversationManager.OpenMapConversation` 第一句就是
        ///    `(GameStateManager.Current?.ActiveState as MapState).OnMapConversationStarts(...)` **直接解引用**
        ///    ⇒ `ActiveState` 必须是 `MapState`。其余它一概不查（`SetupAndStartMapConversation` 也只赋值不判空）。
        ///
        /// ② **语义前提**（不满足不崩，但这件事本身不成立）——
        ///    · 英雄活着（这封信的对象）；
        ///    · 不在进行中的对话里（用 `IsConversationInProgress`，**不能只看 `OneToOneConversationHero`**：
        ///      多方对话时那个 getter 返回 null，只看它会漏判，结果把别人的对话顶掉）；
        ///    · `Mission.Current == null`（**场景没退干净**时 `ActiveState` 可能已是 `MapState`，这条守那个窗口）；
        ///    · 玩家不是囚犯（俘虏状态收信不合理，未验）；
        ///    · 目标不是囚犯 / 不在玩家队伍（否则 `ResolvePartnerParty` 兜底成 `MainParty`，变成「跟自己营地里的人说话」）。
        ///
        /// ③ **未验路径**（不崩，但没证据支持）——
        ///    · 海上：原生 `GameMenuOverlay` 自己分两条路（`IsCurrentlyAtSea` ⇒ `CampaignMission.OpenConversationMission`，
        ///      否则 `CampaignMapConversation`）⇒ 海上走地图对话是原生**明确避开**的，保留一行顺延。
        ///
        /// 📌 **历史教训**：曾经抄 `SquireReportOpener` 的 8 条前置检查，连续误伤三次（定居点内被「遭遇」/「菜单」拦）。
        ///   那 8 条是**为「主动找人」写的**，不是为「拆信」写的 —— 抄条件必须连语境一起抄。
        ///   ⛔ 但**反过来也不对**：不能因为"原生不查"就全删，海上就是反例。判据要有出处，不是靠"看起来多余"。
        /// </summary>
        private static string DescribeBlocker(Hero hero)
        {
            try
            {
                if (hero == null || !hero.IsAlive) return "……他已经不在了。";
                string targetBusy = GetTargetCombatBlocker(hero);
                if (targetBusy != null) return targetBusy;
                if (hero.IsPrisoner) return "他成了囚犯，这时候传书不合适。";
                if (hero.IsFugitive) return "他正在逃亡，找不到落脚处。";
                if (IsInPlayerParty(hero)) return "他就在你的队伍里，直接说话就好。";
                if (hero.CharacterObject == null) return "找不到他的角色外观数据，明天再试。";
                if (IsBusyTalking()) return "你现在正在和人说话，等说完再拆信吧。";
                if (Mission.Current != null) return "你还在场景里，回到大地图再拆信吧。";
                PigeonGateState gs = BuildArrivalGateState();
                gs.NoInFlight = true; // 自己的在途锁允许；其余环境条件（含 InquiryActive/Encounter/PlayerSiege/MainEvent）全部实测
                string gateReason;
                if (!EvaluateArrivalGate(gs, out gateReason)) return "现在不方便传书：" + gateReason + "。";
                return null;
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：开对话前置检查异常", ex); return "现在不方便传书，明天再试。"; }
        }

        private static bool TryPrepareOpen(PigeonDispatch rec, int gen, out Hero hero, out string reason)
        {
            hero = null; reason = null;
            try
            {
                if (gen != _sessionGeneration) { reason = "会话代数已变"; return false; }
                if (_pending == null || rec == null || !_pending.Contains(rec)) { reason = "记录已结清或不在队列"; return false; }
                hero = ResolveHero(rec.TargetHeroId);
                if (hero == null) { reason = "目标重新解析失败"; return false; }
                if (!hero.IsAlive) { reason = "目标已不在世"; return false; }
                if (hero.IsPrisoner) { reason = "目标成了囚犯"; return false; }
                if (hero.IsFugitive) { reason = "目标正在逃亡"; return false; }
                if (IsInPlayerParty(hero)) { reason = "目标已在玩家队伍"; return false; }
                if (hero.CharacterObject == null) { reason = "目标 CharacterObject 为空"; return false; }
                string busy = GetTargetCombatBlocker(hero);
                if (busy != null) { reason = busy; return false; }
                PigeonGateState gs = BuildArrivalGateState();
                gs.NoInFlight = (_inFlightTargetId == null) || (ReferenceEquals(_inFlightOwner, rec) && _inFlightGen == gen);
                string gateReason;
                if (!EvaluateArrivalGate(gs, out gateReason)) { reason = gateReason; return false; }
                if (ResolvePartnerParty(hero) == null) { reason = "找不到对方落脚处"; return false; }
                return true;
            }
            catch (Exception ex) { reason = "复核异常：" + ex.Message; return false; }
        }

        /// <summary>程序化关百科（⚠️ 先判 `IsEncyclopediaOpen`，否层没建时 `CloseEncyclopedia` 会 NRE）。</summary>
        private static void CloseEncyclopedia()
        {
            MapScreen screen = MapScreen.Instance;
            if (screen == null) return;
            var enc = screen.EncyclopediaScreenManager;
            if (enc != null && enc.IsEncyclopediaOpen) enc.CloseEncyclopedia();
        }

        /// <summary>
        /// 真的开地图对话。**返回是否开成了** —— 调用方靠它决定「删记录」还是「推迟到明天」。
        /// ⚠️ **唯一不能放宽的是 `ActiveState is MapState`**：`ConversationManager.OpenMapConversation`
        ///   第一句就是 `(ActiveState as MapState).OnMapConversationStarts(...)` **直接解引用**。
        ///   ⛔ 这里**不再查 `Mission`**：它只在前置检查（`DescribeBlocker`）查一次，见那里的注释。
        ///      两处都查会让「Mission 到底要不要」出现两种说法，下一个人会照错的那条改。
        /// ⚠️ **这条链上只能有恰好一个 agent**：`StartNew` 里裸解引用 `OneToOneConversationCharacter.Name`，
        ///   而 `OneToOneConversationAgent` **只在 `ConversationAgents.Count == 1` 时返回值，>1 就返回 null** ⇒
        ///   一旦有人在 `SetupAndStartMapConversation` 前后多塞一个 agent，立刻 NRE。现在它自己 `Clear()` + 加一个，安全。
        /// </summary>
        private static bool OpenMapConversation(Hero hero, PigeonDispatch rec, int gen)
        {
            try
            {
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("OpenMapConversation", rec, gen); return false; }
                Hero fresh; string why;
                if (!TryPrepareOpen(rec, gen, out fresh, out why))
                {
                    MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 对话回退：目标={0}（{1}）⇒ 落地前复核未过：{2}", rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId, why));
                    return false;
                }
                hero = fresh;
                if (Campaign.Current == null || Campaign.Current.ConversationManager == null || PartyBase.MainParty == null || CharacterObject.PlayerCharacter == null)
                {
                    MeritDebug.LogPermanent(LogTag, "[信鸽] 对话回退：Campaign/ConversationManager/PartyBase 空守卫命中");
                    return false;
                }
                ConversationCharacterData playerData = new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty);
                PartyBase partnerParty = ResolvePartnerParty(hero);
                if (partnerParty == null)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 对话回退：目标={0}（{1}）⇒ 找不到对方 party", DisplayName(hero), hero.StringId));
                    return false;
                }
                ConversationCharacterData partnerData = new ConversationCharacterData(hero.CharacterObject, partnerParty);
                CampaignMapConversation.OpenConversation(playerData, partnerData);
                MeritDebug.LogPermanent(LogTag, string.Format("★传书★ 已开地图对话：{0}（{1}）｜对方 party={2}", DisplayName(hero), hero.StringId, partyName(partnerParty)));
                return true;
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：开地图对话异常", ex); return false; }
        }

        /// <summary>
        /// 把一封到点的信鸽**推迟到明天**（记录保留、钱不退）。
        /// ⚠️ 这是「玩家暂时不拆 / 这次没能拆成」的唯一出口：**任何不能真的开对话的路径都走这里**，
        ///   绝不删记录 —— 删了就等于"钱付了、信没了"。
        /// </summary>
        private static void Postpone(PigeonDispatch rec, string reason, int gen)
        {
            if (!IsSessionValid(gen, rec)) { LogStaleCallback("Postpone", rec, gen); return; }
            try
            {
                int today = (int)CampaignTime.Now.ToDays;
                rec.ArriveDay = today + 1;
                LogDeferThrottled(rec, reason ?? "未说明原因");
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：推迟异常", ex); }
            finally { ReleaseInFlight(rec, gen); }
        }

        private static void RemoveRecord(PigeonDispatch rec, int gen)
        {
            try
            {
                if (!IsSessionValid(gen, rec)) { LogStaleCallback("RemoveRecord", rec, gen); return; }
                _pending.Remove(rec);
                ResetDeferLogState();
                MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 已拆信、记录结清：目标={0}（{1}）", rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId));
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：结清记录异常", ex); }
            finally { ReleaseInFlight(rec, gen); }
        }

        /// <summary>这个人是不是已经在玩家队伍里（发信判定与到点复查共用同一判据）。</summary>
        private static bool IsInPlayerParty(Hero hero)
        {
            try
            {
                if (hero == null) return false;
                MobileParty main = MobileParty.MainParty;
                if (main == null) return false;
                return hero.PartyBelongedTo == main;
            }
            catch { return false; }
        }

        private static string partyName(PartyBase p)
        {
            try
            {
                if (p == null) return "(空)";
                if (p.MobileParty != null) return "部队:" + (p.MobileParty.Name != null ? p.MobileParty.Name.ToString() : p.MobileParty.StringId);
                if (p.Settlement != null) return "定居点:" + (p.Settlement.Name != null ? p.Settlement.Name.ToString() : p.Settlement.StringId);
                return "(其它)";
            }
            catch { return "(?)"; }
        }

        /// <summary>
        /// 对方的 party：他自己的部队 → 所在定居点 → 他停留的定居点 → **null**。
        /// ⚠️ 兜底是 **null 而不是 `PartyBase.MainParty`**：`ConversationCharacterData` 的 party 决定对话里
        ///   "对方那一边"怎么渲染（旗、装备色、卫兵）；给 MainParty 会让他按**玩家的队伍**渲染，视觉与敌我判定都错。
        ///   原生 `MapConversationTableau` 对 null party 有保护；返回 null 时由调用方判「这次开不了」。
        /// </summary>
        private static PartyBase ResolvePartnerParty(Hero hero)
        {
            try
            {
                if (hero.PartyBelongedTo != null && hero.PartyBelongedTo.Party != null) return hero.PartyBelongedTo.Party;
            }
            catch { }
            try
            {
                if (hero.CurrentSettlement != null && hero.CurrentSettlement.Party != null) return hero.CurrentSettlement.Party;
            }
            catch { }
            try
            {
                if (hero.StayingInSettlement != null && hero.StayingInSettlement.Party != null) return hero.StayingInSettlement.Party;
            }
            catch { }
            return null;
        }

        // ══════════════════════ 退款 / 工具 ══════════════════════

        /// <summary>目标不可达 ⇒ 原路退钱 + 作废 + 永久日志（绝不静默吞掉玩家的钱）。</summary>
        private static void RefundAndVoid(PigeonDispatch rec, string why)
        {
            try
            {
                if (rec.Price > 0)
                {
                    try { GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, rec.Price, false); }
                    catch (Exception gex) { MeritModSubModule.LogError("信鸽：退款异常", gex); }
                }
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★作废退款★ 目标={0}（{1}）⇒ {2}；邮资 {3} 已退回",
                    rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId, why, rec.Price));
                Hint(string.Format("信鸽没能把信送到：{0}。邮资 {1} 第纳尔已退回。", why, rec.Price));
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：作废退款异常", ex); }
        }

        private static Hero ResolveHero(string heroId)
        {
            try
            {
                if (string.IsNullOrEmpty(heroId)) return null;
                return Hero.FindFirst(h => h != null && h.StringId == heroId);
            }
            catch { return null; }
        }

        private static string DisplayName(Hero hero)
        {
            try
            {
                if (hero == null) return "(未知)";
                if (hero.Name != null) { string s = hero.Name.ToString(); if (!string.IsNullOrEmpty(s)) return s; }
                return string.IsNullOrEmpty(hero.StringId) ? "(未知)" : hero.StringId;
            }
            catch { return "(未知)"; }
        }

        private static void Hint(string text)
        {
            try { if (!string.IsNullOrEmpty(text)) InformationManager.DisplayMessage(new InformationMessage(text)); }
            catch { }
        }

        // ══════════════════════ 存档 ══════════════════════

        public static List<string> SaveToStrings()
        {
            try { return _pending.Select(p => JsonConvert.SerializeObject(p, Formatting.None)).ToList(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：保存异常", ex);
                return new List<string>();
            }
        }

        /// <summary>
        /// 读档：独立键在旧档里不存在 ⇒ `SyncData` 回填 null ⇒ 按空列表处理（天然向后兼容，不动 `Merit_Ver`）。
        /// 坏条跳过、不连累全档。
        /// </summary>
        public static void LoadFromStrings(List<string> strings)
        {
            lock (_inFlightSync) { unchecked { _sessionGeneration++; } _inFlightTargetId = null; _inFlightOwner = null; _inFlightGen = 0; ResetDeferLogState(); }
            _pending = new List<PigeonDispatch>();
            int bad = 0;
            if (strings != null)
            {
                foreach (string s in strings)
                {
                    try
                    {
                        var rec = JsonConvert.DeserializeObject<PigeonDispatch>(s);
                        if (rec != null && !string.IsNullOrEmpty(rec.TargetHeroId)) _pending.Add(rec);
                        else bad++;
                    }
                    catch { bad++; }
                }
            }
            MeritDebug.Log(LogTag, string.Format("内嵌信鸽加载：在途 {0} 封（坏条跳过 {1}）", _pending.Count, bad));
        }

        /// <summary>读档体检：目标已经不存在的记录直接作废（退钱），不留在队列里等每天重试。</summary>
        public static void AuditAfterLoad()
        {
            try
            {
                if (_pending == null || _pending.Count == 0) return;
                int voided = 0;
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    PigeonDispatch rec = _pending[i];
                    if (rec == null) { _pending.RemoveAt(i); voided++; continue; }
                    Hero hero = ResolveHero(rec.TargetHeroId);
                    if (hero != null) continue;
                    _pending.RemoveAt(i);
                    ReleaseInFlight(rec, _sessionGeneration);
                    RefundAndVoid(rec, "读档后找不到这个人");
                    voided++;
                }
                if (voided > 0)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format("★读档体检★ 作废 {0} 封在途信鸽（目标已不存在）", voided));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：读档体检异常", ex); }
        }

        /// <summary>开新战役时清空（照其它 Manager 的做法，必须挂到 `OnNewGame`）。</summary>
        public static void Clear()
        {
            lock (_inFlightSync) { unchecked { _sessionGeneration++; } _inFlightTargetId = null; _inFlightOwner = null; _inFlightGen = 0; ResetDeferLogState(); }
            _pending = new List<PigeonDispatch>();
            MeritDebug.Log(LogTag, "已清空（新战役）");
        }
    }
}
