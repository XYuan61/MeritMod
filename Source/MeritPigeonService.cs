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

        /// <summary>在途的信鸽（只读给日志/调试用）</summary>
        public static List<PigeonDispatch> Pending { get { return _pending; } }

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

                // ⭐ **立即送达模式**（MCM 开关）：付款即弹确认，不等天数。
                //   ⚠️ 从 `_pending` 里移出去 —— 与 `DailyTick` 取件的语义一致（不能两边都处理同一封）。
                //   ⚠️ 必须走 `MeritDeferredAction`：这里是 Inquiry 的回调栈，直接开弹窗/开对话会卡死。
                if (MeritModSettings.PigeonInstantOn)
                {
                    _pending.Remove(rec);
                    MeritDeferredAction.Enqueue(() => ShowArrival(rec, hero));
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
                if (_pending == null || _pending.Count == 0) return;
                int today = (int)CampaignTime.Now.ToDays;

                var snapshot = new List<PigeonDispatch>(_pending);
                for (int n = 0; n < snapshot.Count; n++)
                {
                    PigeonDispatch rec = snapshot[n];
                    if (rec == null || !_pending.Contains(rec)) continue;
                    if (today < rec.ArriveDay) continue;

                    // ⚠️⚠️ **在 3D 场景里不弹**：那种状态下点"现在拆信"必被 `OpenMapConversation` 的校验拒掉，
                    //   白白消耗一次交互。推到明天即可 —— 记录**不再预删**，推一天是安全的。
                    if (Mission.Current != null)
                    {
                        rec.ArriveDay = today + 1;
                        // ⚠️ 这行日志是**必须**的：不打就是「静默顺延」，而"日志里没有『推迟到明天』"
                        //   会被当成"没被拦"的反证 —— 那是一个假证明（复核指出）。
                        MeritDebug.Log(LogTag, string.Format("[信鸽] 场景未退，顺延到明天：目标={0}（{1}）",
                            rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId));
                        continue;
                    }

                    Hero hero = ResolveHero(rec.TargetHeroId);
                    string why = null;
                    if (hero == null) why = "他不在这个世界上了";
                    else if (!hero.IsAlive) why = "他已经不在了";
                    else if (hero.IsPrisoner) why = "他成了囚犯";
                    else if (hero.IsFugitive) why = "他还在逃亡";
                    else if (IsInPlayerParty(hero)) why = "他已经在你的队伍里了，直接说话就好";

                    if (why != null)
                    {
                        _pending.Remove(rec);
                        RefundAndVoid(rec, why);
                        return;                       // 一天处理一件（连退也一件一件来）
                    }

                    // ⚠️⚠️ **这里绝不删记录**：玩家还没拆信。删了就意味着"钱付了、信没了"
                    //   （旧版在弹窗前 `RemoveAt` 就是这个问题）。删除只在 `OpenMapConversation` 真的开成之后。
                    ShowArrival(rec, hero);
                    return;                           // 一天只弹一封
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：每日到点异常", ex);
            }
        }

        /// <summary>到点弹确认（在每日 tick 里调，不在 UI 回调栈里 —— 安全）。</summary>
        private static void ShowArrival(PigeonDispatch rec, Hero hero)
        {
            try
            {
                string name = DisplayName(hero);
                int days = rec.ArriveDay - rec.DispatchDay;
                // ⚠️ 立即送达模式下 `days == 0`，不能写「飞了 0 天」（玩家会以为出 bug）。
                string text = days <= 0
                    ? string.Format("信鸽已经带到{0}了，回信就在这儿。要现在拆开看吗？", name)
                    : string.Format("信鸽飞了 {0} 天，把{1}的回信带回来了。要现在拆开看吗？", days, name);

                // ⚠️⚠️ **暂停不能硬接管**（维护者审出）：`MBCommon.IsPaused` 是**布尔开关，不是计数**，
                //   而 `GauntletQueryManager.CloseQuery` 在「这个弹窗自己暂停过」时会**无条件** `UnPauseGameEngine()`
                //   ⇒ 若弹窗出现时游戏已被别的系统暂停（场景通知 `GauntletSceneNotification` / 地图事件 `GauntletMapIncidentView`），
                //     我们关窗会把**别人的暂停**解掉 —— 世界在过场还挂着的时候继续跑。
                //   ⇒ 已经暂停着就别再接管：传 false，弹窗照常显示，关闭时不动别人的暂停。
                bool alreadyPaused = false;
                try { alreadyPaused = MBCommon.IsPaused; } catch { }

                InformationManager.ShowInquiry(new InquiryData(
                    "信鸽回信",
                    text,
                    true, true,
                    "现在拆信",
                    "改日再说",
                    () => { MeritDeferredAction.Enqueue(() => OpenConversation(hero, rec)); },
                    () => { MeritDeferredAction.Enqueue(() => Postpone(rec)); }), !alreadyPaused);

                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★回信★ 目标={0}（{1}）｜实走={2}天｜路程={3}｜邮资={4}｜已经弹确认面板",
                    name, hero.StringId, days, rec.Distance, rec.Price));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：弹回信确认异常", ex);
            }
        }

        // ══════════════════════ 远程传书对话 ══════════════════════

        /// <summary>
        /// 拆信 ⇒ **远程传书对话**：先关掉盖在大地图上的界面（百科/部队/家族页都算），
        /// 再等场景退干净，最后开**地图对话**（`CampaignMapConversation`，不加载场景、人不挪窝）。
        /// ⚠️ 为什么不在点击回调里直接开：那是 Gauntlet 的 `Command.Click` 栈，拆界面 + 切对话会卡死（见 `MeritDeferredAction`）。
        /// </summary>
        private static void OpenConversation(Hero hero, PigeonDispatch rec)
        {
            try
            {
                // ① **先做全部前置检查**：不满足就一个字都别关（界面关了却开不成对话 = 玩家什么都看不到）
                string blocker = DescribeBlocker(hero);
                if (blocker != null) { Hint(blocker); Postpone(rec); return; }

                // ② 通过之后才关界面（百科本身就是一层，不关会压在对话上面）
                try { CloseEncyclopedia(); } catch { }
                try { MeritScreenHelper.CloseMapOverlays(); } catch { }

                // ③ 等场景/大地图对话退干净再开（次数上限后照常执行，不静默丢弃）
                MeritScreenHelper.RunWhenSceneClear("信鸽传书", () =>
                {
                    // ⚠️ **只有真的把对话开起来才删记录**；任何被拒 / 异常 ⇒ 推迟到明天，钱不能白花。
                    if (OpenMapConversation(hero, rec)) RemoveRecord(rec);
                    else Postpone(rec);
                });
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：拆信开对话异常", ex);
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

                // ⚠️ 下面两条不是「怕崩」，是**信的对象不成立**：
                //   这两种状态下 `ResolvePartnerParty` 会兜底到 `MainParty`，对话变成「跟自己营地里的人说话」。
                //   （`DailyTick` 到点时查过一次，但**弹窗会排队**——已有别的 inquiry 时 `GauntletQueryManager` 先排队，
                //     排队期间状态会变，所以点「现在拆信」时必须再查一次。）
                bool targetImprisoned = false;
                try { targetImprisoned = hero.IsPrisoner; } catch { }
                if (targetImprisoned) return "他成了囚犯，这时候传书不合适。";
                if (IsInPlayerParty(hero)) return "他就在你的队伍里，直接说话就好。";

                // ⚠️ 用 `IsConversationInProgress` 而不是只看 `OneToOneConversationHero`：
                //   多方对话（`ConversationAgents.Count > 1`）时那个 getter **返回 null** ⇒ 只看它会漏判，
                //   结果是**把进行中的对话顶掉**。
                if (IsBusyTalking()) return "你现在正在和人说话，等说完再拆信吧。";

                // ⚠️ **场景没退干净**：`Mission` 是引擎对象、`ActiveState` 是状态机，**两者不保证同帧一致**——
                //   完全可能「`Mission.Current != null` 而 `ActiveState` 已回到 `MapState`」（mission 卸载中）。
                //   这时开对话会撞在半退的状态上 ⇒ **只在前置检查这里查一次**，开对话处不重复查。
                //   ⛔ 它不是本次误伤的来源（城里菜单 `Mission` 本来就是 null），删它没有收益。
                if (Mission.Current != null) return "你还在场景里，回到大地图再拆信吧。";

                // ⚠️ **玩家自己被俘**：俘虏状态收信不合理，且没验过。
                bool iAmPrisoner = false;
                try { iAmPrisoner = Hero.MainHero.IsPrisoner; } catch { }
                if (iAmPrisoner) return "你现在是囚犯，传不了书。";

                // ⚠️ **海上顺延：理由是「没有既有用例」，不是「原生分了两条路」**。
                //   ⛔ 原先这里写过「`GameMenuOverlay` 自己分 IsCurrentlyAtSea ⇒ OpenConversationMission」——
                //      **那句是错的**（反编译里 GameMenuOverlay 没有这个分叉）。
                //   ✅ 有据的事实只有两条：
                //      · `CampaignMission.OpenConversationMission` 的调用点**全在 NavalDLC 的剧情任务行为里**
                //        （DefeatThePiratesQuest / CaptureTheImperialMerchantPrusas / SpeakToTheSailorsQuest …）；
                //      · 原版没有任何「海上走地图对话」的用例。
                //   ⇒ 没有证据支持就顺延，成本一行、误伤概率≈0。
                bool atSea = false;
                try { atSea = MobileParty.MainParty != null && MobileParty.MainParty.IsCurrentlyAtSea; } catch { }
                if (atSea) return "你在海上，回到陆地再拆信。";

                if (!(GameStateManager.Current?.ActiveState is MapState)) return "现在不是大地图状态，回大地图再拆。";
                return null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：开对话前置检查异常", ex);
                return "现在不方便传书，明天再试。";
            }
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
        private static bool OpenMapConversation(Hero hero, PigeonDispatch rec)
        {
            try
            {
                if (IsBusyTalking()) { Hint("你现在正在和人说话，等说完再拆信吧。"); return false; }
                // ⛔ 不查 `Mission.Current`：3D 场景/战斗时 `ActiveState` 是 `MissionState`，下面这条已经拦住。
                if (!(GameStateManager.Current?.ActiveState is MapState)) { Hint("现在不是大地图状态，回大地图再拆。"); return false; }

                ConversationCharacterData playerData = new ConversationCharacterData(
                    CharacterObject.PlayerCharacter, PartyBase.MainParty);

                // ⚠️ 对方的 party 必须是他自己的（部队 → 所在定居点 → 兜底主队），
                //    不能照抄"队内对话"那套写死 `PartyBase.MainParty` —— 场景与敌我判定都会错。
                PartyBase partnerParty = ResolvePartnerParty(hero);
                if (partnerParty == null) { Hint("找不到他的落脚处，明天再试一次。"); return false; }
                ConversationCharacterData partnerData = new ConversationCharacterData(
                    hero.CharacterObject, partnerParty);

                CampaignMapConversation.OpenConversation(playerData, partnerData);
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★传书★ 已开地图对话：{0}（{1}）｜对方 party={2}",
                    DisplayName(hero), hero.StringId, partyName(partnerParty)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("信鸽：开地图对话异常", ex);
                Hint("传书没能开始，明天再试一次。");
                return false;
            }
        }

        /// <summary>
        /// 把一封到点的信鸽**推迟到明天**（记录保留、钱不退）。
        /// ⚠️ 这是「玩家暂时不拆 / 这次没能拆成」的唯一出口：**任何不能真的开对话的路径都走这里**，
        ///   绝不删记录 —— 删了就等于"钱付了、信没了"。
        /// </summary>
        private static void Postpone(PigeonDispatch rec)
        {
            try
            {
                if (rec == null) return;
                if (_pending == null || !_pending.Contains(rec)) return;   // 已被别处结清
                rec.ArriveDay = (int)CampaignTime.Now.ToDays + 1;
                MeritDebug.Log(LogTag, string.Format("[信鸽] 推迟到明天再拆：目标={0}（{1}）",
                    rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId));
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：推迟异常", ex); }
        }

        /// <summary>**唯一的删除出口**：真的把对话开成了才删记录。</summary>
        private static void RemoveRecord(PigeonDispatch rec)
        {
            try
            {
                if (rec == null || _pending == null) return;
                _pending.Remove(rec);
                MeritDebug.LogPermanent(LogTag, string.Format("[信鸽] 已拆信、记录结清：目标={0}（{1}）",
                    rec.TargetNameSnapshot ?? "(未知)", rec.TargetHeroId));
            }
            catch (Exception ex) { MeritModSubModule.LogError("信鸽：结清记录异常", ex); }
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
            _pending = new List<PigeonDispatch>();
            MeritDebug.Log(LogTag, "已清空（新战役）");
        }
    }
}
