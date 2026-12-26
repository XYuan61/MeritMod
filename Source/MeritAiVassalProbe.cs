using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【AI 附属家族现况探针】—— 纯量具，回答一个问题：**这些 AI 家族的人现在在干什么**。
    ///
    /// ⚠️ 为什么需要它：`MeritAiVassalService` 按规范 §七「**AI 侧零逻辑**」只负责**生成**，
    ///   生成之后不成长、不结算、决策全交原生 AI ⇒ 这批人**在我们眼里是黑的**：
    ///   他们有没有部队、在打谁、有没有被俘、家族还在不在，全都没有任何日志。
    ///   维护者  原话：「得加点探针看看附属 ai 家族的人都在干什么，应该和监控侍从一样的探针就足够了」。
    ///
    /// 【形状照抄侍从那条探针，不另起炉灶】
    ///   侍从：`SquirePartyBrain.SetAiTrace`（决策出口写意图）+ `TraceIfChanged`（**签名变了才打一行**）
    ///   本类：没有决策出口可挂（决策是原生的）⇒ 改成**每天对全体拍一次快照**，
    ///   **每族一个签名，签名变了才整族重打**。同一条纪律：⛔ 不许每天无条件刷屏。
    ///
    /// 【门控】
    ///   ① `MeritDebug.MasterEnabled` 为假时**直接返回**（连字符串都不拼——本方法一天只跑一次，
    ///      但仍把判断放在最前面，与侍从热路径的写法保持一致）；
    ///   ② 它**不读任何 MCM 开关**：这是量具，不是功能。关掉「AI 领主生成附属家族」只停新建，
    ///      已经在册的家族照样要能看见（对齐 `MeritAiVassalService.DailyTick` 的口径）。
    ///
    /// 【判据】（怎么知道它在工作）
    ///   · 正常：`[AI附属现况]` 出现在 `Modules\MeritMod\logs\MeritMod.log`（调试级），
    ///   · **只在变化时出现**：同一天里状态没变就不该再出现（重复即回归到刷屏）；
    ///   · 一族一行头 + 每成员一行，成员行缩进四空格，便于 grep `[AI附属现况]` 后一眼读完。
    ///
    /// ⛔ 本类只读不写（不改 Tier / Gold / 关系 / 部队），**不许**在这里顺手修数据。
    /// </summary>
    internal static class MeritAiVassalProbe
    {
        /// <summary>日志标签（搜 `[AI附属现况]`）</summary>
        public const string LogTag = "AI附属现况";

        /// <summary>
        /// 每族上一次打印的签名。**签名一变就整族重打**（族内任何一人变了也算）。
        /// 键 = `Clan.StringId`。
        /// </summary>
        private static readonly Dictionary<string, string> _lastSig = new Dictionary<string, string>();

        /// <summary>单次巡检最多扫几族（防御：记录异常时不至于把日志刷爆）</summary>
        private const int MaxFamiliesPerTick = 60;

        /// <summary>
        /// 读档 / 开局时打一条**永久级**就绪日志（`LogPermanent` 双写 rgl），唯一目的是让人一眼看出
        /// 「探针在不在」。
        ///
        /// ⚠️ 为什么必须要它（ 实测踩到）：`DailyTick` 只在**战役日推进**时才跑。
        ///   维护者那一局 17:48:59 读档 → 18:00:47 卸载，12 分钟里全在读档与战斗，`CampaignEvents.DailyTickEvent`
        ///   一次都没触发 ⇒ 日志里一条 `[AI附属现况]` 都没有。而**没有这条就绪行，我无法区分**
        ///   「还没过一天」和「探针根本没编进去 / 被门控吃掉」——这正是"失败路径必须留可见证据"要防的事。
        /// </summary>
        public static void LogReady()
        {
            try
            {
                if (!MeritDebug.MasterEnabled) return;
                if (Clan.PlayerClan == null) return;

                Dictionary<string, List<Hero>> byClan = BuildHeroMapByClan();
                int fam = 0, mem = 0;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.IsEliminated) continue;
                    if (!MeritAiVassalService.IsAiVassalClan(c)) continue;
                    fam++;
                    // ⭐ ：与家族块同一口径 —— **一律按 hero.Clan 现数**，不再信 `clan.Heroes` 缓存。
                    //   （缓存读档时只重建 Occupation==Lord 的人，孩子会被漏掉；详见 MeritAiVassalService.HealAllAiMemberOccupation。）
                    int n = 0;
                    try
                    {
                        List<Hero> list;
                        if (byClan.TryGetValue(c.StringId, out list) && list != null) n = list.Count;
                    }
                    catch { }
                    mem += n;
                }
                MeritDebug.LogPermanent(LogTag, string.Format(
                    "探针已就绪：本档 AI 附属家族 {0} 家 / 成员 {1} 人 —— 快照在每日 tick 打（状态变了才打，0 家也会报一行）",
                    fam, mem));

                // ⭐  补：**读档立刻拍一次**，不等战役日推进。
                //   真机实测两次都是这个形状：维护者读档看两分钟就退了，`DailyTick` 从头到尾没触发过
                //   ⇒ 只有就绪行、没有家族块。而"我想看看他们在干什么"这个需求，等一天是接不上的。
                //   （读档时 `Clan.All` 已装完 —— 本方法就挂在 `AuditAfterLoad()` 之后。）
                DailyTick("读档");
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "LogReady 异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 每天拍一次快照。由 `MeritCampaignBehavior.OnDailyTick()` 调，
        /// **紧跟 `MeritAiVassalService.DailyTick()` 之后**（先让生成/锚定/清理跑完，再拍）。
        /// </summary>
        public static void DailyTick(string reason = "每日")
        {
            // 门控在最前：调试日志关掉时这条路径上什么都不做
            if (!MeritDebug.MasterEnabled) return;

            try
            {
                if (Clan.PlayerClan == null) return;

                int scanned = 0, totalMembers = 0, withParty = 0;
                List<string> seen = new List<string>();

                // ⭐ ：探针改成**按 hero.Clan 现数**（不再信 `clan.Heroes`）。
                //   理由同 `VassalClanManager.AuditAfterLoad`：读档后 `Clan._heroesCache` 只重建
                //   Occupation==Lord 的成员，孩子会被漏掉 ⇒ 只读缓存会"永远看不到孩子"。
                //   ⚠️ 一次遍历建好 map，避免每族都扫一遍全体英雄。
                Dictionary<string, List<Hero>> byClan = BuildHeroMapByClan();

                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.IsEliminated) continue;
                    if (!MeritAiVassalService.IsAiVassalClan(c)) continue;

                    if (scanned >= MaxFamiliesPerTick)
                    {
                        // 超上限要留证据，⛔ 不许静默截断
                        MeritDebug.Log(LogTag, string.Format(
                            "★截断★ 本日巡检已达上限 {0} 族，剩余未扫（家族数异常增长时查这条）", MaxFamiliesPerTick));
                        break;
                    }

                    scanned++;
                    seen.Add(c.StringId);
                    int famMembers = 0, famWithParty = 0;
                    try { ProbeOne(c, byClan, out famMembers, out famWithParty); }
                    catch (Exception ex)
                    {
                        MeritDebug.Log(LogTag, string.Format("家族「{0}」巡检异常: {1}", SafeName(c), ex.Message));
                    }
                    totalMembers += famMembers;
                    withParty += famWithParty;
                }

                // ⭐ 总览行：**0 家也要打**（首次或变化时）。
                //   没有它，"今天跑过了但没有家族"和"今天根本没跑"在日志里长得一模一样。
                //   ⚠️ 键里带 `reason`：读档一次、每日一次是**两件不同的事**，共用键会互相覆盖。
                string overview = string.Format(
                    "巡检（{0}）：AI 附属家族 {1} 家 / 成员 {2} 人（其中有队伍 {3} 人）", reason, scanned, totalMembers, withParty);
                string overviewKey = "__overview__:" + reason;
                if (!_lastSig.TryGetValue(overviewKey, out string lastOverview) || lastOverview != overview)
                {
                    _lastSig[overviewKey] = overview;
                    MeritDebug.Log(LogTag, overview);
                }

                // 记录里已不存在 / 已不再算 AI 附属的族：清掉它的签名，
                // 否则该族哪天回来时会因为"签名没变"而被静默跳过。
                if (_lastSig.Count > 0)
                {
                    List<string> stale = new List<string>();
                    foreach (KeyValuePair<string, string> kv in _lastSig)
                    {
                        // ⚠️ `__overview__:<reason>` 是总览行的键，不对应任何家族 ⇒ 必须排除，
                        //    否则每次都会被当成"已不在册"清掉，总览行就变成天天刷。
                        if (kv.Key.StartsWith("__overview__")) continue;
                        if (!seen.Contains(kv.Key)) stale.Add(kv.Key);
                    }
                    for (int i = 0; i < stale.Count; i++) _lastSig.Remove(stale[i]);
                    if (stale.Count > 0)
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "清理 {0} 条已不在册的家族签名（下次出现会重新打印一次）", stale.Count));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalProbe.DailyTick异常", ex);
            }
        }

        /// <summary>新战役 / 换档：清空签名缓存，让新档第一天的快照一定打得出来。</summary>
        public static void ClearRuntimeState()
        {
            try { _lastSig.Clear(); } catch { }
        }

        /// <summary>
        /// 一次遍历 `Hero.AllAliveHeroes`，按 `Clan.StringId` 归堆（现数，不信缓存）。
        ///
        /// ⚠️ 为什么不信 `clan.Heroes`：那是 `Clan._heroesCache`，**读档时只由原生 `Hero.PreAfterLoad`
        ///   （Hero.cs:1546，`Occupation == Occupation.Lord` 才 `OnLordAdded`）重建** ⇒ 孩子会被漏掉。
        ///   只读缓存的话，探针会永远看不见孩子（ 维护者报「孩子在百科看不见」即此）。
        /// ⚠️ 一天只调一次（每日 tick 或读档），O(全部英雄) 可以接受；**别放进热路径**。
        /// </summary>
        private static Dictionary<string, List<Hero>> BuildHeroMapByClan()
        {
            Dictionary<string, List<Hero>> map = new Dictionary<string, List<Hero>>();
            try
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    Clan hc = null;
                    try { hc = h.Clan; } catch { }
                    if (hc == null || string.IsNullOrEmpty(hc.StringId)) continue;
                    List<Hero> list;
                    if (!map.TryGetValue(hc.StringId, out list))
                    {
                        list = new List<Hero>();
                        map[hc.StringId] = list;
                    }
                    list.Add(h);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "BuildHeroMapByClan 异常: " + ex.Message); }
            return map;
        }

        // ══════════════════════ 单族 ══════════════════════

        private static void ProbeOne(Clan c, Dictionary<string, List<Hero>> byClan, out int members, out int withParty)
        {
            string block = BuildFamilyBlock(c, byClan, out string sig, out members, out withParty);

            if (_lastSig.TryGetValue(c.StringId, out string last) && last == sig) return;
            _lastSig[c.StringId] = sig;

            // 一行头 + 每成员一行，各自独立 Log（每行都带标签，grep 一次能读完）
            string[] lines = block.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                MeritDebug.Log(LogTag, lines[i]);
            }
        }

        /// <summary>
        /// 拼出一族的多行快照，同时产出**不含时间戳的签名**（时间戳进签名会导致天天都"变了"）。
        /// 格式：
        ///   `家族「X」宗主=Y 等级=N 财富=G 成员=4(活3/死1 率队2 被俘0)`
        ///       `米占 活·率队[兵42] 行为=GoToSettlement`
        ///       `某某 活·在XX村`
        /// </summary>
        private static string BuildFamilyBlock(Clan c, Dictionary<string, List<Hero>> byClan, out string sig, out int members, out int withParty)
        {
            StringBuilder sb = new StringBuilder(512);

            int total = 0, alive = 0, dead = 0, leading = 0, prisoner = 0, hasParty = 0;

            // ⭐ ：把 `clan.Heroes` 缓存读数留下来做诊断，成员一律**按 hero.Clan 现数**。
            int cached = -1;
            try { cached = c.Heroes != null ? c.Heroes.Count : -1; } catch { }

            List<Hero> heroes = new List<Hero>();
            try
            {
                List<Hero> fromMap;
                if (byClan != null && byClan.TryGetValue(c.StringId, out fromMap) && fromMap != null) heroes.AddRange(fromMap);
            }
            catch { }

            // ⭐  起：成员一律来自 `byClan`（按 `hero.Clan` 现数的 map，见 `BuildHeroMapByClan`）。
            //   旧的"缓存为 0 才现数"兜底已删 —— 它只能兜"整族丢光"，兜不住"只丢孩子"这种半残读数。

            StringBuilder members2 = new StringBuilder(384);
            for (int i = 0; i < heroes.Count; i++)
            {
                Hero h = heroes[i];
                if (h == null) continue;
                total++;

                bool isDead = false;
                bool isPrisoner = false;
                try
                {
                    isDead = h.IsDead;
                    isPrisoner = h.IsPrisoner;
                }
                catch { }

                if (isDead) dead++;
                else
                {
                    alive++;
                    if (isPrisoner) prisoner++;
                    try
                    {
                        MobileParty p = h.PartyBelongedTo;
                        if (p != null)
                        {
                            hasParty++;
                            if (p.LeaderHero == h) leading++;
                        }
                    }
                    catch { }
                }

                members2.Append('\n').Append("    ").Append(DescribeHero(h));
            }

            members = total;
            withParty = hasParty;

            // 宗主名：记录里只有 SuzerainClanId，必须用 VassalClanManager.ResolveClan 换回原生 Clan
            // （⚠️ FindByClanId 收的是**家族自己的** clanId 并返回 Record，不是 Clan —— 两者别混）
            string suzerain = "?";
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(c.StringId);
                if (rec != null && !string.IsNullOrEmpty(rec.SuzerainClanId))
                {
                    Clan sz = VassalClanManager.ResolveClan(rec.SuzerainClanId);
                    if (sz != null) suzerain = SafeName(sz);
                }
            }
            catch { }

            int tier = -1, gold = -1;
            try { tier = c.Tier; } catch { }
            try { gold = c.Gold; } catch { }

            // ⭐  诊断：`clan.WarPartyComponents`（家族有几支队伍组件）与"成员身上有没有队伍"
            //   **不是一回事** —— 实测出现过 `率队0` 而补队逻辑认为"栏位已满"。
            //   把组件数一起打出来，两个数并排就能定性。
            int warParties = -1;
            try { warParties = c.WarPartyComponents != null ? c.WarPartyComponents.Count : 0; } catch { }

            sb.Append(string.Format(
                "家族「{0}」宗主={1} 等级={2} 财富={3} 成员={4}(活{5}/死{6} 率队{7} 被俘{8})｜队组件={9}｜clan.Heroes缓存={10}",
                SafeName(c), suzerain, tier < 0 ? "?" : tier.ToString(), gold < 0 ? "?" : gold.ToString(),
                total, alive, dead, leading, prisoner, warParties.ToString(), cached.ToString()));
            sb.Append(members2);

            sig = sb.ToString();
            return sig;
        }

        /// <summary>一个成员压成一行：名字 + 状态 + 在哪 + 在干什么</summary>
        private static string DescribeHero(Hero h)
        {
            StringBuilder sb = new StringBuilder(96);
            sb.Append(SafeName(h));

            bool isDead = false, isPrisoner = false, isFugitive = false;
            try
            {
                isDead = h.IsDead;
                isPrisoner = h.IsPrisoner;
                isFugitive = h.IsFugitive;
            }
            catch { }

            if (isDead) sb.Append(" 死");
            else if (isPrisoner) sb.Append(" 被俘");
            else if (isFugitive) sb.Append(" 失踪");
            else sb.Append(" 活");

            MobileParty p = null;
            try { p = h.PartyBelongedTo; } catch { }

            if (p == null)
            {
                Settlement st = null;
                try { st = h.CurrentSettlement; } catch { }
                sb.Append(st != null ? "·在" + SafeName(st) : "·无队伍");
                return sb.ToString();
            }

            try
            {
                sb.Append(p.LeaderHero == h ? "·率队" : "·随队");

                int men = 0;
                try { if (p.MemberRoster != null) men = p.MemberRoster.TotalManCount; } catch { }
                sb.Append("[兵").Append(men).Append(']');

                bool inMap = false, inSiege = false;
                try { inMap = p.MapEvent != null; inSiege = p.SiegeEvent != null; } catch { }

                if (inMap) sb.Append(" 交战中");
                else if (inSiege) sb.Append(" 围城中");
                else
                {
                    string def = null;
                    try { def = p.DefaultBehavior.ToString(); } catch { }
                    if (!string.IsNullOrEmpty(def)) sb.Append(" 行为=").Append(def);

                    try
                    {
                        string shortBeh = p.ShortTermBehavior.ToString();
                        if (!string.IsNullOrEmpty(shortBeh) && shortBeh != def) sb.Append('/').Append(shortBeh);
                    }
                    catch { }
                }

                bool active = true;
                try { active = p.IsActive; } catch { }
                if (!active) sb.Append(" ★未激活★");
            }
            catch
            {
                sb.Append("·部队异常");
            }

            return sb.ToString();
        }

        // ══════════════════════ 工具 ══════════════════════

        private static string SafeName(Clan c)
        {
            try { return c != null && c.Name != null ? c.Name.ToString() : "?"; }
            catch { return "?"; }
        }

        private static string SafeName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "?"; }
            catch { return "?"; }
        }

        private static string SafeName(Settlement s)
        {
            try { return s != null && s.Name != null ? s.Name.ToString() : "?"; }
            catch { return "?"; }
        }
    }
}
