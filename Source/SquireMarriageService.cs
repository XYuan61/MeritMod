using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.SceneInformationPopupTypes;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 【侍从婚配服务】——  维护者要求：「给侍从一个『安排婚姻』的功能，
    /// 让只有一个人的附庸家族能繁衍下去」，适用范围 = **所有侍从状态**
    /// （分封前还在玩家家族的侍从 + 分封后已是附庸家族领袖的骑士）。
    ///
    /// ⚠️⚠️ **动手前必须知道的原生硬门槛（决定了本类做不到什么）**：
    ///   最终裁决权在原生 `MarriageModel.IsCoupleSuitableForMarriage`
    ///   （反编译 `DefaultMarriageModel.cs:17-38`），它内部要求**双方都 `CanMarry()`**，
    ///   而 `CanMarry()` ⇒ `IsSuitableForMarriage()`
    ///   （`DefaultMarriageModel.cs:143-159`）要求：
    ///     `IsActive && Spouse == null && IsLord && !IsMinorFactionHero && !IsNotable && !IsTemplate`
    ///     `&& PartyBelongedTo?.MapEvent == null && PartyBelongedTo?.Army == null`
    ///     `&& 年龄 ≥ MinimumMarriageAgeMale/Female（两者都是 18）`
    ///   ⇒ ⭐ **本服务只能给「Occupation = Lord 的成年单身者」牵线**。
    ///     侍从在我们这边确实被设成 `Occupation.Lord`（`SquirePromotionService.cs:203`）⇒ 满足；
    ///     但**平民 / 头人（notable）/ 小势力英雄一律不可能是候选人**，这不是我们的 bug，是原生规则。
    ///   ⇒ 所以候选池天然落在「领主阶层」，而领主**几乎不住在定居点里**
    ///     ⇒ 「本地」必须以**定居点周边半径**归拢，不能只查 `Settlement.HeroesWithoutParty`
    ///     （那张表里只有 notable / 流浪者，恰好全是原生不允许婚配的人）。
    ///
    /// ⚠️ 另一个原生事实（决定了提示文案）：`DefaultMarriageModel.GetClanAfterMarriage`
    ///   （`DefaultMarriageModel.cs:161-184`）的判据顺序是
    ///   「玩家本人 ⇒ 玩家家族；先手是族长 ⇒ 先手家族；再手是族长 ⇒ 再手家族；否则男方家族」。
    ///   ⇒ **侍从若是附庸家族领袖（`knight_`），他/她会留在自家**，是**配偶离开玩家家族进来**；
    ///     若侍从还在玩家家族（分封前），则按"男方家族"走。所以提示必须**按实际结果**生成，
    ///     不能硬写"她会加入他的家族"（万一是女骑士娶男夫就反了）。
    ///
    /// 本类**只提供能力**，不自己弹菜单、不挂补丁：对话树里调 `GetCandidates` 列选项、
    /// 调 `Marry` 落地。
    ///
    /// ⚠️⚠️ **日志分级（本类踩过的一个真坑，务必照此办理）**：
    ///   `MeritDebug.Log` 受 MCM「基础功能/开发者选项 → 调试日志总开关」门控，而该开关**默认是关的**
    ///   （`MeritDebug.cs:9/69/78`）⇒ 如果失败路径也走它，默认设置下**一行都不会产生**，
    ///   "绝不静默"这条铁律会变成一句空话。所以本类的口径是：
    ///     · **失败 / 异常 / 放弃 / 状态级摘要** ⇒ `MeritModSubModule.LogInfo` / `LogError`（**永远输出**）；
    ///     · **成功记录**（维护者点名的 `[婚配] A 与 B 成婚（X ⇄ Y）`）与逐个体细节 ⇒ `MeritDebug.Log`。
    /// </summary>
    public static class SquireMarriageService
    {
        public const string LogTag = "婚配";

        /// <summary>本地搜索半径系数（相对"最近两座城镇的平均距离"）。
        /// ⚠️ 抄的原生先例 `HeroHelper.cs:59`（`averageDistanceBetweenClosestTwoTowns * 1.5f`），
        /// 不自己发明数值。</summary>
        private const float LocalRadiusFactor = 1.5f;

        /// <summary>本地扫描时最多看几个定居点（防止在城镇密集区无谓地遍历整张图）。</summary>
        private const int MaxLocalSettlements = 12;

        /// <summary>`NearbySettlements` 的**硬迭代上限**（防止锚点被反复跳过时空转）。</summary>
        private const int MaxLocalScanIterations = 64;

        /// <summary>
        /// 「原生终审驳回」的原因计数（**进程级**，故意不做存档序列化）。
        /// 用途：候选被原生静默驳回时，至少能把"为什么一个都没有"讲清楚
        /// （否则"池子里没异性"和"原生全驳回"在日志里同形 —— 这正是本项目最忌讳的静默失败）。
        /// </summary>
        private static readonly Dictionary<string, int> _nativeRejectTally = new Dictionary<string, int>();

        /// <summary>「我们自己的筛选」驳回计数（同 `_nativeRejectTally`，只为人话摘要）</summary>
        private static readonly Dictionary<string, int> _filterRejectTally = new Dictionary<string, int>();

        /// <summary>`_nativeRejectTally` / `_filterRejectTally` 所属的那个战役。
        /// ⚠️ 项目铁律：静态缓存**必须在换战役时清**（`SyncData` 只在存读档调，跨战役固定值必撞车）
        ///   ⇒ 每次读写计数前都比一次 `Campaign.Current`，一换就清空。否则新档第一次
        ///   「0 位候选人」的驳回摘要里会掺上一次战役的数字 —— 日志会骗人。</summary>
        private static object _tallyCampaign;

        /// <summary>换战役就清驳回计数（每个入口调一次，开销是一层 try + 一次引用比较）。</summary>
        private static void EnsureTallyForCurrentCampaign()
        {
            try
            {
                object now = Campaign.Current;
                if (now == null) return;          // 读档中途拿不到 ⇒ 先不动，下次再说
                if (ReferenceEquals(now, _tallyCampaign)) return;
                _tallyCampaign = now;
                _nativeRejectTally.Clear();
                _filterRejectTally.Clear();
            }
            catch { }
        }

        /// <summary>把原生驳回原因记一笔。⚠️ 只为出人话摘要，绝不参与任何判定。</summary>
        private static void NoteNativeReject(string reason, ref int countGuarded)
        {
            try
            {
                if (string.IsNullOrEmpty(reason)) return;
                EnsureTallyForCurrentCampaign();
                countGuarded++;
                Bump(_nativeRejectTally, reason);
            }
            catch { }
        }

        /// <summary>把我们自己的筛选驳回原因记一笔（只为人话摘要）。</summary>
        private static void NoteReject(string reason)
        {
            try
            {
                if (string.IsNullOrEmpty(reason)) return;
                EnsureTallyForCurrentCampaign();
                Bump(_filterRejectTally, reason);
            }
            catch { }
        }

        private static void Bump(Dictionary<string, int> tally, string key)
        {
            int old;
            tally.TryGetValue(key, out old);
            tally[key] = old + 1;
        }

        /// <summary>
        /// 把驳回计数拼成一行人话（取前 3 条，按次数从多到少）。
        /// ⚠️ 这是"给量具"的落实：维护者看到"0 位候选人"时，必须能同时看到**为什么是 0**。
        /// </summary>
        private static string NativeRejectSummary()
        {
            try
            {
                // ⚠️ 读取侧也要清（写入侧在 `NoteReject` / `NoteNativeReject`）。
                //    漏了这行就有个刁钻场景：新战役里"池子直接是空的、一次驳回都没记过"
                //    ⇒ 摘要会把**上一战役**的计数念出来 —— 正是本机制要根治的"日志会骗人"。
                EnsureTallyForCurrentCampaign();
                string s = TallySummary(_filterRejectTally, "筛选");
                string n = TallySummary(_nativeRejectTally, "原生");
                if (s == null && n == null) return "没有可驳回的对象（池子是空的）";
                if (s == null) return n;
                if (n == null) return s;
                return s + "；" + n;
            }
            catch { return "（驳回统计失败）"; }
        }

        private static string TallySummary(Dictionary<string, int> tally, string label)
        {
            try
            {
                if (tally == null || tally.Count == 0) return null;
                List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>(tally);
                list.Sort(delegate (KeyValuePair<string, int> a, KeyValuePair<string, int> b)
                {
                    return b.Value.CompareTo(a.Value);
                });
                string outStr = label + "驳回：";
                int take = list.Count < 3 ? list.Count : 3;
                for (int i = 0; i < take; i++)
                {
                    if (i > 0) outStr += "、";
                    outStr += string.Format("{0}×{1}", list[i].Key, list[i].Value);
                }
                return outStr;
            }
            catch { return null; }
        }

        // ════════════════════════════════════════════════════════════════
        //  对外接口（对话树调用）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 彩礼单价：**人物等级 × 本值**（ 维护者定：外族亲事要缴彩礼 = 人物等级 × **1000**）。
        /// ⚠️ 维护者先给的系数是 ×10，随后更正为 **×1000** ⇒ 只改这一处即可：
        ///   面板行内金额、右栏金额、点「完成」的预检提示、`Marry` 的扣款日志**全部读这个常量**，
        ///   没有任何硬编码数字（这正是"判据/数值唯一出口"要买到的效果）。
        /// ⚠️ 上限检查：`Hero.Level` 实测几十量级，×1000 最大约几万 ⇒ `int` 安全，不会溢出。
        /// </summary>
        public const int DowryPerLevel = 1000;

        /// <summary>
        /// 「娶这个人要不要彩礼、要多少」—— 返回 0 表示**不需要**。**唯一出口**：
        /// 面板显示 / 面板点「完成」前的预检 / `Marry` 里真正的扣款，三处都调它，不许各写一套
        /// （否则会出现"面板说不花钱、实际扣了"这类零报错的口径分裂）。
        ///
        /// 口径（维护者原话"结婚如果是**家族外**的人，需要缴纳大额彩礼"）：
        ///   · 候选人**不在你的家族** ⇒ 外族 ⇒ 彩礼 = `Hero.Level × DowryPerLevel`；
        ///   · 候选人**在你家族**里 ⇒ 自家人 ⇒ 免费。
        /// ⚠️ 判据锚在 **`Clan.PlayerClan`**，不是"被安排者（侍从）的家族"：
        ///   分封后的附庸以**他自己**为家族，若拿他当锚，"娶你自家的人"也会被算成外族，
        ///   与"自家人不要彩礼"的初衷正好相反。
        /// ⚠️ `Hero.Level` 是 public **字段**（反编译核实 `Hero.cs:79` `public int Level;`），不是属性。
        /// </summary>
        /// <summary>
        /// **家族等级修正系数**（维护者  定）：**下标 = 家族等级，0 = 未分封/无等级**。
        /// `1.0 / 1.1 / 1.2 / 1.3 / 1.5 / 2.0` —— 我方家族越显赫，娶亲越贵。
        /// ⚠️ 长度固定 6（0~5 级）；越界一律夹到两端，绝不抛。
        /// </summary>
        public static readonly float[] DowryRankMultiplier = { 1.0f, 1.1f, 1.2f, 1.3f, 1.5f, 2.0f };

        /// <summary>
        /// 取"我方被安排者"的家族等级修正（唯一出口）。
        /// ⚠️ 侍从（未分封）⇒ 查不到 `VassalClanRecord` ⇒ 用 **0 档（1.0）**，不报错也不拦。
        /// </summary>
        public static float GetDowryRankMultiplier(Hero ourHero)
        {
            try
            {
                int rank = 0;
                if (ourHero != null && ourHero.Clan != null)
                {
                    VassalClanRecord rec = VassalClanManager.FindByClanId(ourHero.Clan.StringId);
                    if (rec != null && rec.FamilyRank > 0) rank = rec.FamilyRank;
                }
                if (rank < 0) rank = 0;
                if (rank >= DowryRankMultiplier.Length) rank = DowryRankMultiplier.Length - 1;
                return DowryRankMultiplier[rank];
            }
            catch { return 1.0f; }
        }

        public static int GetDowry(Hero ourHero, Hero candidate)
        {
            try
            {
                if (candidate == null) return 0;
                Clan playerClan = Clan.PlayerClan;
                if (playerClan != null && candidate.Clan != null && candidate.Clan == playerClan) return 0;   // 自家人，免费

                int level = candidate.Level;
                if (level < 1) level = 1;   // 防御：等级异常时也别算出 0 或负数

                // ⭐  维护者要求：再乘一个**家族等级修正**（1.0/1.1/1.2/1.3/1.5/2.0）
                float mult = GetDowryRankMultiplier(ourHero);
                int amount = (int)((float)level * DowryPerLevel * mult);
                return amount < 0 ? 0 : amount;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireMarriageService.GetDowry异常（按不需要彩礼处理）", ex);
                return 0;
            }
        }

        /// <summary>玩家当前金币（拿不到就 0）。⚠️ 只读，不参与任何判定以外的副作用。</summary>
        public static int MainHeroGold()
        {
            try { return Hero.MainHero != null ? Hero.MainHero.Gold : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// 彩礼收款人 = **候选人所在家族的领袖**（彩礼按习俗是给对家的）；
        /// 他自己就是家主、或没有家族时 ⇒ 给他本人。
        /// </summary>
        private static Hero ResolveDowryReceiver(Hero candidate)
        {
            try
            {
                Clan c = candidate != null ? candidate.Clan : null;
                if (c != null && c.Leader != null && c.Leader != candidate) return c.Leader;
            }
            catch { }
            return candidate;
        }

        /// <summary>取最多 max 个候选人（家族内优先，不够再从本地补）。返回的列表可能为空（没合适的）。</summary>
        public static List<Hero> GetCandidates(Hero hero, int max, out string logSummary)
        {
            List<Hero> result = new List<Hero>();
            logSummary = string.Empty;
            int nativeRejected = 0;
            try
            {
                if (hero == null)
                {
                    logSummary = "目标为空，无法检索候选人";
                    MeritModSubModule.LogInfo("[婚配] 候选检索放弃：" + logSummary);
                    return result;
                }
                if (max <= 0) max = 8;   // ⚠️ 不用 Math.Clamp（C# 7.3 / 旧框架里不存在），手写

                if (!IsTargetEligible(hero, out string why))
                {
                    logSummary = string.Format("{0} 目前不符合婚配条件：{1}", HeroName(hero), why);
                    // ⭐ 失败路径**永不静默**：这条走 `LogInfo`（不受"调试日志总开关"影响）
                    MeritModSubModule.LogInfo("[婚配] 候选检索放弃：" + logSummary);
                    return result;
                }

                // ① **玩家家族优先**（维护者定案的第一优先）。
                // ⚠️⚠️ 这里**不能**写 `hero.Clan` —— 分封后的骑士 `hero.Clan` 就是他自己那个光杆附庸家族，
                //    只会收到他本人（又被"不能介绍给自己"排除）⇒ 第①轮恒为空，
                //    "玩家家族内的适龄单身异性"这条需求会整条落空（本类第一稿就是这么错的，已修）。
                int playerClanCount = 0;
                CollectFromClan(hero, Clan.PlayerClan, result, max, ref playerClanCount, ref nativeRejected);

                // ①b 目标自己家族（分封后的附庸家族；与玩家家族去重）
                int ownClanCount = 0;
                if (hero.Clan != null && hero.Clan != Clan.PlayerClan && result.Count < max)
                    CollectFromClan(hero, hero.Clan, result, max, ref ownClanCount, ref nativeRejected);

                // ② 不够 ⇒ 本地范围补（见 `CollectLocal` 的注释：这是**简化版**的"本地"）
                int localCount = 0;
                Settlement anchor = null;
                if (result.Count < max)
                {
                    anchor = ResolveAnchorSettlement(hero);
                    CollectLocal(hero, anchor, result, max, ref localCount, ref nativeRejected);
                }

                logSummary = string.Format(
                    "为{0}检索到 {1} 位候选人（玩家家族内 {2} / 自家 {3} / 本地 {4}；本地锚点：{5}；原生驳回 {6}）",
                    HeroName(hero), result.Count, playerClanCount, ownClanCount, localCount,
                    anchor != null && anchor.Name != null ? anchor.Name.ToString() : "无（目标不在任何定居点）",
                    nativeRejected);

                // ⭐  新增：**把候选名单原样列出来**（给量具）。
                //   起因：维护者报"候选里出了好多同一个人名"，而旧日志只打了**数量**、没打**名字**
                //   ⇒ "到底是不是同一个人"当时只能靠反编译推断。有了这一行，下次一眼可核对。
                if (result.Count > 0)
                {
                    List<string> names = new List<string>();
                    for (int i = 0; i < result.Count; i++) names.Add(HeroName(result[i]));
                    logSummary += "；名单：" + string.Join("、", names.ToArray());
                }

                // ⚠️ 一条都没找到时，把"为什么"讲清楚：否则"池子里没异性"与"原生全驳回"在日志里同形
                if (result.Count == 0)
                    logSummary += "；驳回原因：" + NativeRejectSummary();

                // ⭐ 状态级摘要走 `LogInfo`（永远输出）——`MeritDebug.Log` 受 MCM「调试日志总开关」门控，
                //    默认关闭 ⇒ 只靠它的话"0 位候选人"将不留任何痕迹。
                MeritModSubModule.LogInfo("[婚配] " + logSummary);
                return result;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireMarriageService.GetCandidates异常", ex);
                logSummary = "检索候选人时发生异常（详见运行日志）";
                return result;
            }
        }

        /// <summary>执行婚配。detail 是人话结果（屏幕提示与日志共用）。</summary>
        public static bool Marry(Hero hero, Hero spouse, out string detail)
        {
            detail = string.Empty;
            try
            {
                if (hero == null || spouse == null)
                {
                    detail = "婚配失败：当事人不存在。";
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // ⚠️  兜底：本功能是"给侍从 / 附庸领袖安排亲事"，**玩家本人不是当事人**
                //    （玩家自己的婚事走原生那条路）。一旦玩家混进来，后面的"配偶安置"会去动玩家
                //    （`StayingInSettlement` / 队伍归属）⇒ 状态自相矛盾，是必错的。
                if (hero == Hero.MainHero || spouse == Hero.MainHero)
                {
                    detail = "婚配失败：玩家本人不走这条流程（请用原生的婚配对话）。";
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // ⭐ 再走一遍筛选（防止对话打开后对象状态变了：结了婚 / 死了 / 被俘 / 进战场）
                if (!IsTargetEligible(hero, out string whyHero))
                {
                    detail = string.Format("婚配失败：{0} 已不符合婚配条件（{1}）。", HeroName(hero), whyHero);
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }
                if (!IsTargetEligible(spouse, out string whySpouse))
                {
                    detail = string.Format("婚配失败：{0} 已不符合婚配条件（{1}）。", HeroName(spouse), whySpouse);
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // ⭐ 双保险：重新跑一遍我们的候选判据（异性 / 单身 / 非小孩），失败给具体原因
                if (!IsPairFiltered(hero, spouse, out string whyPair))
                {
                    detail = "婚配失败：" + whyPair + "。";
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // ⭐ 终审交给原生（近亲 / 年龄 / 交战 / 族间关系 / 求婚状态… 全部由原生判，我们不自己写规则）
                // ⚠️ `MarriageAction.Apply` 内部**自己**也会再判一次 `IsCoupleSuitableForMarriage`，
                //    不通过就只 `Debug.Print` 一行然后静默 return（`MarriageAction.cs:11-15`）
                //    ⇒ 所以我们**必须**自己先判，否则"没结成"与"结成了"在下游同形。
                bool passed;
                string guardReason;
                IsNativeCheckIndeterminate(hero, spouse, out passed, out guardReason);
                if (!passed)
                {
                    detail = "婚配失败：" + (guardReason != null ? guardReason : "原生裁定不合适") + "。";
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // ⭐⭐ 彩礼（ 维护者要求）：**家族外的人要缴彩礼**，金额 = **人物等级 × 10**。
                //    ⚠️ 判据的唯一出口是 `GetDowry`（面板显示 / 面板预检 / 这里扣款 三处共用），不许各写一套。
                //    ⚠️ 扣款放在**原生终审通过之后、过场与 `MarriageAction.Apply` 之前** ——
                //       终审已经把"根本结不成"的组合挡掉了，此时扣款不会白扣；
                //       放太早会出现"钱扣了、婚没结成"（本项目最忌讳的静默副作用）。
                int dowry = GetDowry(hero, spouse);
                Hero dowryReceiver = null;
                if (dowry > 0)
                {
                    int gold = MainHeroGold();
                    if (gold < dowry)
                    {
                        detail = string.Format("婚配失败：彩礼不够（{0} 是外族，需要 {1} 金币，你只有 {2}）。",
                            HeroName(spouse), dowry, gold);
                        MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                        return false;
                    }
                    dowryReceiver = ResolveDowryReceiver(spouse);
                }

                // 记录"婚配前"的家族与带队状态，供提示与婚后安置使用（原生动作会迁人/摘人，事后再读就晚了）
                // ⚠️ 归属判据必须是**Apply 之前的对象快照**：`MarriageAction.Apply` 会按原生性别规则改写
                //    `hero.Clan`；若事后才读，就会把原生结果当成"她本来就有家族"，归属纠正随之失效。
                Clan playerClanBeforeApply = Clan.PlayerClan;          // 只在这里读一次，之后用这个对象
                string heroClanBeforeName = ClanName(hero.Clan);
                string spouseClanBeforeName = ClanName(spouse.Clan);
                Clan heroClanBefore = hero.Clan;
                bool heroWasPlayerClan = heroClanBefore != null
                    && playerClanBeforeApply != null
                    && heroClanBefore == playerClanBeforeApply;
                bool spouseFromPlayerClan = spouse.Clan != null
                    && playerClanBeforeApply != null
                    && spouse.Clan == playerClanBeforeApply;

                // ⭐ 婚后归属目标家族**在这里冻结**（MarriageAction.Apply 之前）：
                //   · 婚前在玩家家族（侍从）⇒ 当时的 Clan.PlayerClan 对象；
                //   · 婚前已有自己家族（骑士 / 封臣）⇒ 该家族对象；都取不到才回落到当时的玩家家族。
                //   ⚠️ 之后不再读 Clan.PlayerClan / hero.Clan 判归属 —— 原生动作会改写它们。
                Clan targetClanBeforeApply = heroWasPlayerClan
                    ? playerClanBeforeApply
                    : (heroClanBefore ?? playerClanBeforeApply);
                TaleWorlds.CampaignSystem.Party.MobileParty heroPartyBefore = hero.PartyBelongedTo;
                bool heroLeadingOwnParty = heroPartyBefore != null
                    && heroPartyBefore != TaleWorlds.CampaignSystem.Party.MobileParty.MainParty
                    && heroPartyBefore.LeaderHero == hero;

                // ⭐ ③ 原生结婚过场动画（反编译先例：`MarriageOfferCampaignBehavior.cs:127-134`）
                //    ⚠️ **必须放在 `MarriageAction.Apply` 之前** —— 两个理由：
                //      ① 原生就是这个顺序（先 `ShowSceneNotification` 再 `Apply`），照抄最安全；
                //      ② `MarriageSceneNotificationItem.GetBanners()` 会读**双方父亲的家族旗**
                //         （`MarriageSceneNotificationItem.cs:38-47`），婚后新娘已改籍 ⇒ 两面旗会变成同一面。
                //         婚前播才拿得到"两家联姻"的画面。
                //    · 只有**玩家不是当事人**时才播（原生同款判断），否则会打断玩家自己的节奏
                //    · 新郎/新娘必须按性别摆位，否则过场里站位是反的
                //    · 构造签名 = `MarriageSceneNotificationItem(Hero groomHero, Hero brideHero,
                //      CampaignTime creationTime, RelevantContextType relevantContextType = ...Any)`
                //      （`MarriageSceneNotificationItem.cs:89`）⇒ 原生就是传 3 个参数，我们照抄。
                if (hero != Hero.MainHero && spouse != Hero.MainHero)
                {
                    Hero groom = hero.IsFemale ? spouse : hero;
                    Hero bride = hero.IsFemale ? hero : spouse;
                    // ⚠️ 不再有任何"开关 / 跳过"分支：**照原生默认播**（维护者  定案）。
                    //   历史：第五十九轮曾因实测崩溃而临时默认关掉，第六十轮查明真因并修好 ——
                    //   崩的原因是**旧场景（大地图对话 tableau）没退干净就加载 `scn_cutscene_wedding`**，
                    //   与过场本身无关；判据已由 `MeritScreenHelper.IsClearForCutscene()`（段 2 那里）保证。
                    try
                    {
                        MBInformationManager.ShowSceneNotification(
                            new MarriageSceneNotificationItem(groom, bride, CampaignTime.Now));
                    }
                    catch (Exception sex)
                    {
                        // ⚠️ 过场动画失败**不影响婚配结果**（下面照样成婚），所以只记日志、不返回失败。
                        // 走 `LogError` 而非 `MeritDebug.Log`：这是异常，必须**永远**留痕（调试总开关默认关着）。
                        MeritModSubModule.LogError(
                            "SquireMarriageService.Marry 结婚过场动画播放失败（婚配仍会继续）", sex);
                    }
                }
                else
                {
                    MeritDebug.Log(LogTag, "[婚配] 当事人含玩家本人 ⇒ 按原生惯例不播结婚过场动画");
                }

                // ⭐ ①② 入籍 / 关系 / 通知全部交给原生动作（⚠️ 第三个参数 showNotification 必须显式 true）
                MarriageAction.Apply(hero, spouse, true);

                // 原生 MarriageAction.Apply 二审不通过时会静默 return；必须核对双方互为配偶后再改家族/扣彩礼/安置
                if (hero.Spouse != spouse || spouse.Spouse != hero)
                {
                    detail = string.Format("婚配未生效：原生婚配检查未通过（{0} 与 {1} 未成婚）。",
                        HeroName(hero), HeroName(spouse));
                    MeritModSubModule.LogInfo("[婚配] 放弃：" + detail);
                    return false;
                }

                // 确认成婚后再扣除彩礼，避免原生静默拒绝时扣错金币
                if (dowry > 0)
                {
                    Hero receiver = dowryReceiver ?? ResolveDowryReceiver(spouse);
                    try
                    {
                        GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, receiver, dowry, false);
                        MeritModSubModule.LogInfo(string.Format(
                            "[婚配] 彩礼：{0} 金币（{1}，人物等级 {2} × {3}）⇒ 支付给 {4}",
                            dowry, HeroName(spouse), spouse.Level, DowryPerLevel, HeroName(receiver)));
                    }
                    catch (Exception dex)
                    {
                        MeritModSubModule.LogError("SquireMarriageService 彩礼支付异常（成婚已完成）", dex);
                    }
                }

                // ⭐⭐⭐  维护者定案：**婚后归属由我们指定，不交给原生的性别规则** ——
                //   · **侍从（未分封，还在玩家家族）** ⇒ 双方**都归玩家家族**（无论男女）；
                //   · **已分封的骑士（自己是族长）** ⇒ 配偶进**他自己的家族**（骑士领所在那个家族）。
                // ⚠️ 原生 `GetClanAfterMarriage` 只按「玩家 / 族长 / 男方」三条判，**根本不看我们的设计**
                //   （所以"女侍从未分封"时它会**把她带走**）⇒ 婚后必须**复核并按我们的规则纠正**。
                // ⚠️ 纠正时机放在原生动作**之后**：那时原生已经把"摘人出队 / fugitive / 解散领主部队 /
                //   卸总督"这一整套副作用做完了 ⇒ 我们**只需改归属**，绝不能再重复那套
                //   （重复摘人会让原队伍的领袖变 null —— 本项目记过这条）。
                // 原生动作后的实际归属（只用于日志；判据用上面冻结的快照）
                string heroClanAfterNative = ClanName(hero.Clan);
                string spouseClanAfterNative = ClanName(spouse.Clan);

                Clan targetClan = targetClanBeforeApply;
                EnsureClanAfterMarriage(hero, targetClan);
                EnsureClanAfterMarriage(spouse, targetClan);

                // ⭐ 永远可见的三段判据：事前 / 原生后 / 强制。下一轮排查"她为什么进了别人家"直接看这一行。
                MeritModSubModule.LogInfo(string.Format(
                    "[婚配] 归属：事前={0}:{1}｜{2}:{3}；原生后={4}:{5}｜{6}:{7}；强制={8}",
                    HeroName(hero), heroClanBeforeName,
                    HeroName(spouse), spouseClanBeforeName,
                    HeroName(hero), heroClanAfterNative,
                    HeroName(spouse), spouseClanAfterNative,
                    ClanName(targetClan)));

                // ⭐⭐⭐  维护者定案：**配偶的身份跟随我方**（侍从结婚 ⇒ 对象也是侍从）。
                //   已受封骑士的 Lord 配偶专用转换会暂时把 Clan 落回玩家家族（原生身份步骤），
                //   所以身份转换后必须再次按冻结的 targetClan 纠正归属；普通侍从/同伴路径保持原顺序。
                ApplyIdentityToSpouse(spouse, hero);
                if (HeroIdentitySwapService.IsOurLord(hero))
                {
                    try { EnsureClanAfterMarriage(spouse, targetClan); }
                    catch (Exception rex) { MeritModSubModule.LogError("婚配：Lord 配偶身份转换后归属复核异常", rex); }
                }

                // ⭐⭐⭐  维护者定的机制：**成婚后立刻安置配偶**（清状态 → 进骑士领 / 进玩家队伍）。
                //   ⚠️ 必须在 `MarriageAction.Apply` **之后** —— 那一步才会把她变成 fugitive 并解散她的部队，
                //     我们要清理的正是它留下的烂摊子（详见 `MarriageSpouseService` 类注释）。
                //   ⚠️ 它自己 try-catch：安置失败**不该**把已经完成的成婚报成失败。
                try { MarriageSpouseService.PlaceSpouseAfterMarriage(spouse, hero); }
                catch (Exception pex) { MeritModSubModule.LogError("婚配：安置配偶异常（成婚本身已完成）", pex); }

                // ⭐⭐⭐  维护者实测报"她脱离我的队伍"后补上：**我方自己也会被原生波及**
                //   （被从当前队伍摘出 + 变 fugitive）⇒ 必须一并收拾，否则她卡在"无队无住处 + 状态异常"。
                try { MarriageSpouseService.SettleOurHeroAfterMarriage(hero, heroPartyBefore, heroLeadingOwnParty); }
                catch (Exception hex) { MeritModSubModule.LogError("婚配：重整我方异常（成婚本身已完成）", hex); }

                // 婚后安置完成且双方已成婚后，只清理仍存在的重复名册项（不对正常队长做逃亡动作）
                try
                {
                    if (spouse.PartyBelongedTo != null)
                        MeritStateSelfHealService.EnsureHeroUniqueInParties(spouse, spouse.PartyBelongedTo, "婚后安置");
                    if (hero.PartyBelongedTo != null)
                        MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, hero.PartyBelongedTo, "婚后安置");
                }
                catch { }

                // ⭐ 婚后状态审计（只读）：把"游戏认不认"变成一行可检索日志。
                try { MarriageSpouseService.LogMarriageStateAudit(hero, spouse); }
                catch (Exception aex) { MeritModSubModule.LogError("婚配：状态审计异常（成婚本身已完成）", aex); }

                // ④ 人话结果（屏幕提示与日志共用）+ 记录"婚配后"的实际归属
                string heroClanAfter = ClanName(hero.Clan);
                string spouseClanAfter = ClanName(spouse.Clan);

                detail = string.Format("{0} 与 {1} 成婚了。",
                    HeroName(hero), HeroName(spouse));

                // ⚠️ 维护者特意要求：**配偶来自玩家家族**时必须明说这个副作用
                if (spouseFromPlayerClan && spouse.Clan != playerClanBeforeApply)
                {
                    detail += string.Format("（{0}会离开你的家族，加入{1}的家族）",
                        HeroName(spouse), HeroName(hero));
                }
                else if (heroClanAfter != heroClanBeforeName || spouseClanAfter != spouseClanBeforeName)
                {
                    // 反向 / 其它归属变化也照实说，不硬写"她加入他"
                    detail += string.Format("（家族归属：{0} {1}→{2}；{3} {4}→{5}）",
                        HeroName(hero), heroClanBeforeName, heroClanAfter,
                        HeroName(spouse), spouseClanBeforeName, spouseClanAfter);
                }

                InformationManager.DisplayMessage(new InformationMessage(detail));

                // ⑤ 日志：家族用 ⇄ 连起来，方便事后回溯"谁被并到谁家"
                MeritDebug.Log(LogTag, string.Format("[婚配] {0} 与 {1} 成婚（{2} ⇄ {3}）",
                    HeroName(hero), HeroName(spouse), heroClanBeforeName, spouseClanBeforeName));
                MeritDebug.Log(LogTag, string.Format("[婚配] 归属结果：{0} ⇒ {1}｜{2} ⇒ {3}",
                    HeroName(hero), heroClanAfter, HeroName(spouse), spouseClanAfter));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireMarriageService.Marry异常", ex);
                detail = "婚配过程发生异常，已中止（详见运行日志）。";
                return false;
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  候选来源 ① 家族内
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 从家族里收人（`clan` 由调用方给：**玩家家族** / 目标自己家族）。
        /// ⚠️ 汇总用 `players/own` 两个计数器，就是为了让日志能分辨
        ///   "玩家家族里没人"与"本地没人" —— 维护者排查时要的第一件事就是这个。
        /// </summary>
        private static void CollectFromClan(Hero hero, Clan clan, List<Hero> result, int max,
            ref int count, ref int nativeRejected)
        {
            try
            {
                if (clan == null) return;
                foreach (Hero candidate in clan.Heroes)
                {
                    if (result.Count >= max) break;
                    if (result.Contains(candidate)) continue;
                    string reason;
                    if (!IsPairFiltered(hero, candidate, out reason)) { NoteReject(reason); continue; }
                    if (!PassesNativeFinalCheck(hero, candidate, out reason)) { NoteNativeReject(reason, ref nativeRejected); continue; }
                    result.Add(candidate);
                    count++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireMarriageService.家族内候选收集异常", ex);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  候选来源 ② 本地范围（⚠️ 简化版，见注释）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// ⚠️⚠️ **如实说明：「本地」是简化实现**。
        ///
        /// 维护者原本的说法是"目标英雄当前所在定居点 / 该村周边范围内的适龄单身者"。
        /// 但仅取"**同一个定居点里的人**"在实际游戏里**必然几乎为空** ——
        /// 因为原生只允许 `IsLord` 的人婚配（见类头注释），而领主**几乎从不留在定居点内**
        /// （`Settlement.HeroesWithoutParty` 里装的是头人 / 流浪者，恰好全被原生排除）。
        ///
        /// ⇒ 本方法落成**两步**，两步都只用原生现成的手段、不做地理寻路：
        ///   ① **锚点定居点内**的人（`anchor.HeroesWithoutParty`）—— 覆盖"侍从恰好站在城里"的情况；
        ///   ② **锚点周边半径内**各定居点**所属家族**的成员 —— 半径 = 原生同款
        ///      `GetAverageDistanceBetweenClosestTwoTownsWithNavigationType(All) × 1.5`
        ///      （先例 `HeroHelper.cs:55-59`），搜索用原生 `Settlement.StartFindingLocatablesAroundPosition`
        ///      / `FindNextLocatable`（`Settlement.cs:1161/1166`）。
        ///   ⚠️ **不在"同文化 / 同势力"上再做限制**：附庸家族常常是玩家无王国时的独立家族，
        ///      用势力过滤会把唯一能延续香火的候选人也滤掉（维护者要的是"能繁衍下去"，不是"门当户对"）。
        ///   ⚠️ 这是"范围内"而非"严格邻接"；定居点之间的联系/敌对关系**没有判**，
        ///      真要严谨得走 `MapDistanceModel`，成本高且对"安排婚姻"这个玩法没有必要 ⇒ 明确简化为半径。
        /// </summary>
        private static void CollectLocal(Hero hero, Settlement anchor, List<Hero> result, int max,
            ref int count, ref int nativeRejected)
        {
            try
            {
                if (anchor == null) return;

                // ① 锚点定居点内的人
                try
                {
                    foreach (Hero candidate in anchor.HeroesWithoutParty)
                    {
                        if (result.Count >= max) break;
                        if (result.Contains(candidate)) continue;
                        string reason;
                        if (!IsPairFiltered(hero, candidate, out reason)) { NoteReject(reason); continue; }
                        if (!PassesNativeFinalCheck(hero, candidate, out reason)) { NoteNativeReject(reason, ref nativeRejected); continue; }
                        result.Add(candidate);
                        count++;
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("SquireMarriageService.锚点定居点内候选收集异常", ex);
                }

                // ② 锚点周边半径内各定居点所属家族的成员
                if (result.Count < max)
                {
                    List<Settlement> nearby = NearbySettlements(anchor);
                    foreach (Settlement s in nearby)
                    {
                        if (result.Count >= max) break;
                        Clan c = null;
                        try { c = s.OwnerClan; }
                        catch (Exception oex)
                        {
                            // ⚠️ 失败不静默，但这个"退化"无害且可能高频 ⇒ 只打调试日志
                            MeritDebug.Log(LogTag, string.Format("[婚配] 读取「{0}」的所属家族失败，该定居点跳过: {1}",
                                s != null && s.Name != null ? s.Name.ToString() : "?", oex.Message));
                            continue;
                        }
                        if (c == null || c == hero.Clan) continue;   // 自家已经收过了，不重复
                        foreach (Hero candidate in c.Heroes)
                        {
                            if (result.Count >= max) break;
                            if (result.Contains(candidate)) continue;
                            string reason;
                            if (!IsPairFiltered(hero, candidate, out reason)) { NoteReject(reason); continue; }
                            if (!PassesNativeFinalCheck(hero, candidate, out reason)) { NoteNativeReject(reason, ref nativeRejected); continue; }
                            result.Add(candidate);
                            count++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireMarriageService.本地候选收集异常", ex);
            }
        }

        /// <summary>
        /// 锚点定居点 = 「目标英雄"所在"的地方」，按可靠性依次退化：
        ///   ① `CurrentSettlement`（他此刻真在的据点 / 城）；
        ///   ② `HomeSettlement`（原生 `Hero.HomeSettlement`，分封时由我们/原生设过）；
        ///   ③ 他家族名下的第一个定居点（附庸的**骑士领**就在家族身上）；
        ///   ④ 玩家当前所在地（最兜底：保证对话在玩家眼皮底下发生时一定能给出人选）。
        /// 全部拿不到 ⇒ 返回 null，`CollectLocal` 会直接跳过（并留日志说明）。
        /// </summary>
        private static Settlement ResolveAnchorSettlement(Hero hero)
        {
            try
            {
                if (hero.CurrentSettlement != null) return hero.CurrentSettlement;
            }
            catch { }
            try
            {
                if (hero.HomeSettlement != null) return hero.HomeSettlement;
            }
            catch { }
            try
            {
                Clan c = hero.Clan;
                if (c != null && c.Settlements != null && c.Settlements.Count > 0)
                    return c.Settlements[0];
            }
            catch { }
            try
            {
                Settlement fromMainParty = MobilePartyMainPartyAnchor();
                if (fromMainParty != null) return fromMainParty;
            }
            catch { }
            return null;
        }

        /// <summary>玩家主队当前所在定居点（拿不到就 null）</summary>
        private static Settlement MobilePartyMainPartyAnchor()
        {
            try
            {
                if (TaleWorlds.CampaignSystem.Party.MobileParty.MainParty != null)
                    return TaleWorlds.CampaignSystem.Party.MobileParty.MainParty.CurrentSettlement;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 锚点周边半径内的定居点（⚠️ **不含锚点自己** —— 锚点已由 `CollectLocal` 第①步单独处理）。
        /// ⚠️ 用原生 `Settlement.StartFindingLocatablesAroundPosition` + `FindNextLocatable`
        ///   （`Settlement.cs:1161-1169`；用法先例见 `HeroHelper.cs:59-68`）。
        /// ⚠️ 上限 `MaxLocalSettlements`，防止在图中心位置无谓遍历。
        /// </summary>
        private static List<Settlement> NearbySettlements(Settlement anchor)
        {
            List<Settlement> list = new List<Settlement>();
            try
            {
                float radius = 30f;   // 拿不到"平均城镇间距"时的保守兜底值
                try
                {
                    radius = Campaign.Current.GetAverageDistanceBetweenClosestTwoTownsWithNavigationType(
                        TaleWorlds.CampaignSystem.Party.MobileParty.NavigationType.All) * LocalRadiusFactor;
                }
                catch (Exception rex)
                {
                    // ⚠️ 失败不静默：半径静默缩水会让"本地范围"变得莫名其妙地小
                    MeritDebug.Log(LogTag, string.Format(
                        "[婚配] 取不到「平均城镇间距」，本地半径退化为 {0}: {1}", radius, rex.Message));
                }

                LocatableSearchData<Settlement> data = Settlement.StartFindingLocatablesAroundPosition(
                    anchor.Position.ToVec2(), radius);
                Settlement s = Settlement.FindNextLocatable(ref data);
                // ⚠️ 双重退出条件：`list` 满 或 **迭代次数** 满。
                //   只判 `list.Count` 不够（锚点自身被跳过时不入表），得用独立计数器兜住；
                //   同时 `s == null` 是原生迭代器的正常终点，必须判，否则死循环。
                int guard = 0;
                while (s != null && list.Count < MaxLocalSettlements && guard < MaxLocalScanIterations)
                {
                    guard++;
                    if (s != anchor) list.Add(s);
                    s = Settlement.FindNextLocatable(ref data);
                }
            }
            catch (Exception ex)
            {
                // ⚠️ 这条**必须**是 LogError：本地检索异常会让"本地范围"整块消失，
                //    如果用受门控的 MeritDebug.Log，默认设置下会表现成"莫名其妙没人选"。
                MeritModSubModule.LogError("SquireMarriageService.NearbySettlements异常（本地范围退化为仅锚点）", ex);
            }
            return list;
        }

        // ════════════════════════════════════════════════════════════════
        //  判据（唯一出口：筛选 / 终审 / 资格，别的分支不许各写一套）
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 维护者定的筛选条件（**唯一出口**，候选收集与 `Marry` 复核共用）：
        /// 异性 / 单身（**两边都判**）/ 不是小孩。
        /// ⚠️ **近亲与年龄规则不在这里写** —— 那是原生 `IsCoupleSuitableForMarriage` 的活
        ///   （见类头注释），我们再写一套只会和原生判据分裂。
        /// </summary>
        private static bool IsPairFiltered(Hero hero, Hero candidate, out string reason)
        {
            reason = null;
            if (candidate == null) { reason = "候选人为空"; return false; }
            if (candidate == hero) { reason = "不能介绍给自己"; return false; }
            // ⚠️  补：**玩家本人绝不能进候选**（维护者报"老兵娶我"时暴露的洞）。
            //    漏掉这条时，玩家（若单身且异性）会被当成普通领主收进来 ⇒ 点到就变成"侍从娶玩家"，
            //    而后续的配偶安置会去动**玩家**（设 `StayingInSettlement` / 队伍归属）⇒ 必出乱子。
            if (candidate == Hero.MainHero) { reason = "是你自己（玩家不由本功能安排亲事）"; return false; }
            if (candidate.IsFemale == hero.IsFemale) { reason = "不是异性"; return false; }
            if (hero.Spouse != null) { reason = HeroName(hero) + "已有配偶"; return false; }
            if (candidate.Spouse != null) { reason = HeroName(candidate) + "已有配偶"; return false; }
            // ⚠️ 原生 `IsChild` = `Age < AgeModel.HeroComesOfAge`（`Hero.cs:488`），不用自己写年龄
            if (candidate.IsChild) { reason = HeroName(candidate) + "尚未成年"; return false; }
            return true;
        }

        /// <summary>
        /// ⭐ **配偶的身份跟随我方**（维护者  定案）：
        /// 我方是**侍从** ⇒ 配偶也转成侍从；我方是**我们的领主**（骑士）⇒ 配偶也是领主；同伴 ⇒ 同伴。
        ///
        /// ⚠️ 走 `HeroIdentitySwapService.TrySwap`（**第三十四轮已验收**的那条链：
        ///   先注销 → 改 `StringId` 前缀 → 再注册 + **回读自证**，不过就自动回滚）
        ///   —— **绝不自己拼 `StringId`**（那条链里还带着 6 项引用同步，自己拼必漏）。
        /// ⚠️ **换身份 ≠ 换归属**：归属由上一条定案决定（侍从双方归玩家家族 / 分封骑士进自家）。
        /// ⚠️ 我方若**不属于我们的编制**（比如原生流浪者），就不做转换 —— 但要留一行日志说明
        ///   （静默让位必须留痕）。
        /// </summary>
        private static void ApplyIdentityToSpouse(Hero spouse, Hero ourHero)
        {
            try
            {
                if (spouse == null || ourHero == null) return;

                SquireManager.PromoteIdentity target;
                if (HeroIdentitySwapService.IsOurLord(ourHero)) target = SquireManager.PromoteIdentity.Lord;
                else if (HeroIdentitySwapService.IsOurCompanion(ourHero)) target = SquireManager.PromoteIdentity.Companion;
                else if (HeroIdentitySwapService.IsOurSquire(ourHero)) target = SquireManager.PromoteIdentity.Squire;
                else
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[婚配] 身份跟随：{0} 不属于我们的编制（{1}）⇒ 配偶不做身份转换",
                        HeroName(ourHero), HeroIdentitySwapService.DescribeIdentity(ourHero)));
                    return;
                }

                string detail;
                bool ok = HeroIdentitySwapService.IsOurLord(ourHero)
                    ? HeroIdentitySwapService.TrySwapMarriageSpouseToLord(spouse, out detail)
                    : HeroIdentitySwapService.TrySwap(spouse, target, out detail);

                // ⭐ 成功与失败都走 `LogInfo`（永远可见）：身份是"这个人归哪套体系"，
                //   出问题时必须能在默认设置下查到（`MeritDebug.Log` 受调试总开关门控）。
                MeritModSubModule.LogInfo(string.Format("[婚配] 身份跟随：{0} ⇒ {1}（随 {2}）｜{3}",
                    HeroName(spouse), target, HeroName(ourHero),
                    ok ? "成功" : ("失败：" + (detail ?? "原因未知"))));
            }
            catch (Exception ex) { MeritModSubModule.LogError("婚配：配偶身份跟随异常", ex); }
        }

        /// <summary>
        /// **婚后把某人纠正到目标家族**（维护者定案的落地）。
        ///
        /// ⚠️ 必须在 `MarriageAction.Apply` **之后**调 —— 那时原生已经把
        ///   "摘人出队 / `MakeHeroFugitiveAction` / 解散领主部队 / 卸总督"整套副作用做完了
        ///   ⇒ 我们**只改归属**，绝不重复那套（重复摘人会让原队伍的领袖变 null，本项目记过这条）。
        /// ⚠️ 改完刷一次 `UpdateHomeSettlement()`（原生同款收尾）。
        /// ⚠️ 成功路径也留一行**永远可见**的日志：归属是"人的去向"，事后必须能查。
        /// </summary>
        private static void EnsureClanAfterMarriage(Hero h, Clan target)
        {
            try
            {
                if (h == null || target == null) return;
                if (h.Clan == target) return;      // 已经对 ⇒ 不动（原生多数情况已满足）

                string before = ClanName(h.Clan);
                h.Clan = target;

                // ⚠️ `Hero.Clan` 的 setter 会清 `_homeSettlement`（原生 `Hero.cs` 同款）；
                //    这里先对 h 本人补一次，避免 h 不在 `target.Heroes`（如 companion）时留下空 HomeSettlement。
                try { h.UpdateHomeSettlement(); }
                catch (Exception hex) { MeritModSubModule.LogError("婚配：归属后刷新 HomeSettlement 异常", hex); }

                try
                {
                    foreach (Hero m in target.Heroes) m.UpdateHomeSettlement();
                }
                catch { }

                MeritModSubModule.LogInfo(string.Format(
                    "[婚配] 归属纠正：{0}「{1}」⇒「{2}」（按定案：侍从双方归我方 / 分封骑士进自家）",
                    HeroName(h), before, ClanName(target)));
            }
            catch (Exception ex) { MeritModSubModule.LogError("婚配：归属纠正异常（该人的归属可能不符设计）", ex); }
        }

        /// <summary>
        /// 「这个人本身能不能被安排婚姻」—— 维护者说的**适用所有侍从状态**（分封前 / 后）在这里落地。
        /// ⚠️⚠️ **本方法同时是「对话入口可不可见」的唯一出口**（ 提为 public）：
        ///   `SquireMarriageDialogHelper.CanOfferMarriage` 直接调它来决定「我想给你安排一门亲事。」
        ///   要不要出现 —— 维护者点名的**「已婚侍从没有这个选项」**就是 `Spouse != null` 这一条落的。
        ///   收在这里的理由：入口可见性、候选池、成婚前复核**必须共用同一套判据**，
        ///   各写一套会出现"入口看得到但池子是空的"这种**零报错**的口径分裂。
        /// ⚠️ `IsSquire` 是唯一身份判据（`SquireManager.IsSquire` 已同时覆盖 `squire_` 与 `knight_`），
        ///   我们只是**提示性**检查（对不上就打一行日志），不做硬拦截 ——
        ///   免得对话树那边传进来一个非侍从却死活不干活、又不告诉为什么。
        /// </summary>
        public static bool IsTargetEligible(Hero hero, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "英雄为空"; return false; }
            if (hero.IsDead) { reason = "已阵亡"; return false; }
            if (!hero.IsActive) { reason = "当前不在场上（被俘 / 未激活）"; return false; }
            if (hero.Spouse != null) { reason = "已有配偶"; return false; }
            if (hero.IsChild) { reason = "尚未成年"; return false; }
            if (!hero.IsLord)
            {
                // ⚠️ 原生硬门槛：非 Lord 一律不可能通过 `CanMarry()`，早点说清楚，别让上游以为"没人选"
                reason = "不是领主（原生只允许 Occupation=Lord 者婚配）";
                return false;
            }
            if (hero.IsNotable || hero.IsMinorFactionHero) { reason = "头人 / 小势力英雄，原生不允许婚配"; return false; }

            try
            {
                if (!SquireManager.IsSquire(hero))
                    MeritDebug.Log(LogTag, string.Format(
                        "[婚配] 提示：{0} 不是侍从身份（Id={1}），仍按普通领主处理", HeroName(hero), hero.StringId));
            }
            catch { }
            return true;
        }

        /// <summary>
        /// 原生终审：`Campaign.Current.Models.MarriageModel.IsCoupleSuitableForMarriage`
        /// （接口 `MarriageModel`，实现 `DefaultMarriageModel.cs:17`）。
        /// ⚠️ 用 try/catch 包住：模型内部会摸 `Campaign.Current`，读档中途为 null 时不能把上层炸掉。
        /// ⚠️ **读两个 out、别用返回值**：返回值是"有没有出岔子（异常 / 模型没就绪）"，
        ///   而 `passed` 才是"能不能结婚"。这两件事**必须分开**，混用会写出
        ///   「抛异常 = 通过」这种反逻辑（本类第一稿就是这么错的，已修）。
        /// </summary>
        /// <param name="passed">原生是否裁定"可以结婚"</param>
        /// <param name="reason">被拒的**人话原因**（通过时为 null）</param>
        /// <returns>拿不到裁定（异常 / 模型未就绪）时为 true —— 此时 `passed` 一律为 false</returns>
        private static bool IsNativeCheckIndeterminate(Hero a, Hero b, out bool passed, out string reason)
        {
            passed = false;
            reason = null;
            try
            {
                if (Campaign.Current == null || Campaign.Current.Models == null
                    || Campaign.Current.Models.MarriageModel == null)
                {
                    reason = "婚姻模型尚未就绪（读档中？）";
                    return true;
                }
                if (Campaign.Current.Models.MarriageModel.IsCoupleSuitableForMarriage(a, b))
                {
                    passed = true;
                    return false;
                }
                reason = "原生裁定不合适（近亲 / 未成年 / 已有婚约 / 双方都是族长 / 家族不合格等）";
                return false;
            }
            catch (Exception ex)
            {
                // ⚠️ 终审抛异常 = 一对都判不了，必须永远留痕（不能靠受门控的调试日志）
                MeritModSubModule.LogError("SquireMarriageService 原生婚配终审异常（本对按不合适处理）", ex);
                reason = "原生终审异常（已按不合适处理）";
                return true;
            }
        }

        /// <summary>候选收集用的终审：只要 `passed == true` 才收。
        /// ⚠️ 驳回也**必须**给出 `reason`（调用方会记进驳回计数）—— 否则
        ///   "池子里没异性"与"原生把这批人全驳回了"在日志里同形，等于没有量具。</summary>
        private static bool PassesNativeFinalCheck(Hero hero, Hero candidate, out string reason)
        {
            bool passed;
            bool indeterminate = IsNativeCheckIndeterminate(hero, candidate, out passed, out reason);
            if (indeterminate && reason != null)
                MeritDebug.Log(LogTag, "[婚配] " + reason + " ⇒ 本对暂不列入候选");
            if (!passed && string.IsNullOrEmpty(reason)) reason = "原生裁定不合适";
            return passed;
        }

        // ════════════════════════════════════════════════════════════════
        //  小工具（null-safe；不抛异常）
        // ════════════════════════════════════════════════════════════════

        private static string HeroName(Hero hero)
        {
            try
            {
                if (hero == null) return "（未知）";
                if (hero.Name != null) return hero.Name.ToString();
                if (!string.IsNullOrEmpty(hero.StringId)) return hero.StringId;
            }
            catch { }
            return "（无名）";
        }

        private static string ClanName(Clan clan)
        {
            try
            {
                if (clan == null) return "无家族";
                if (clan.Name != null) return clan.Name.ToString();
                if (!string.IsNullOrEmpty(clan.StringId)) return clan.StringId;
            }
            catch { }
            return "（无名家族）";
        }
    }
}
