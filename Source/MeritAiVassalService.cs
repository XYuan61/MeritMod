using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【AI 领主的侍从附属家族】（⭐  **计划书 T6**，依据 `_内容设计规范.md` §七）
    ///
    /// 维护者原话：「非玩家的原版领主也可以拥有侍从附属家族，直接给他们添加到对应的阵营中并且作为正常的领主存在。
    ///   只在百科以及身份认同中做出区分」＋「AI 领主的侍从默认为 3 级家族」＋
    ///    定案：「根据**主家族领主的文化**，晋升**同文化中的贵族兵种**作为始祖，并且**下三路熟练度给的充裕一些**」
    ///   ＋ Q3：「**随天数渐现（少量）**」。
    ///
    /// 【三条硬纪律】（规范 §七）
    ///   1. ⛔ **不做 AI 侍从晋升链**：不从士兵模拟晋升，**凭空生一个始祖**然后登记一家附属家族；
    ///   2. ⛔ **AI 侧零逻辑**：附属家族**不成长、不跑每日结算**、决策交还原生 AI；
    ///   3. ⛔ **不改 `Occupation` 枚举**：始祖保持原生值（免得原生逻辑出错），血统差异只体现在**显示层**
    ///      —— 因为他是附属家族成员 ⇒ `MeritNobleRankService.IsSquireBlood` 自动命中 ⇒ 显示「军衔：传奇骑士」。
    ///
    /// 【为什么不需要 `squire_` 前缀】给了他就会被 `SquireManager` 名录接管（跟随 / 带队 / 募兵 / 军饷全来）
    ///   ⇒ 违反"AI 侧零逻辑"。而军衔显示靠的是**家族归属**（`IsSquireBlood` 三条判据之一），不需要前缀。
    ///
    /// ⚠️ **存档影响**：会**新增原生英雄与原生 Clan**（比其它批次危险）⇒ 必须**按名额**控制：
    ///   **每个宗主能养几家 = 按他的原生 `Clan.Tier` 决定**（见 `AllowanceForTier`），每天最多生成 1 家。
    ///   ⛔ ** 维护者取消「全世界软上限 6 家」** ⇒ 总量改由"各家名额之和"自然封顶。
    /// </summary>
    internal static class MeritAiVassalService
    {
        /// <summary>日志标签（搜 `[AI附属]`）</summary>
        public const string LogTag = "AI附属";

        /// <summary>
        /// AI 附属家族的初始等级 = **宗主家族等级低一档**（ 维护者定：「附属家族刷出来的家族等级刚好低于主家族一个等级」）。
        /// ⚠️ 折算口径：宗主是原生 `Clan.Tier`（0~6），我们只有 1~3 档 ⇒ 取 `Tier − 1` 再钳 1~3。
        ///   · Tier ≤2 ⇒ 1 级（村贵族）；Tier 3 ⇒ 2 级（男爵）；Tier ≥4 ⇒ 3 级（子爵）。
        ///   · 生成后**不成长**（规范 §七 第 3 条），玩家侧 `SyncNativeTier` 也不会碰它。
        /// </summary>
        public static int ResolveAiFamilyRank(Clan suzerain)
        {
            int tier = 1;
            try { if (suzerain != null) tier = suzerain.Tier; } catch { }
            int r = tier - 1;
            if (r < 1) r = 1;
            if (r > VassalFamilyRankService.MaxRank) r = VassalFamilyRankService.MaxRank;
            return r;
        }

        /// <summary>AI 附属家族的**成员数**（ 维护者定：一对夫妻 + 两个孩子 = 4 人）</summary>
        public const int FamilyMemberCount = 4;
        /// <summary>夫妻年龄</summary>
        public const int ParentAge = 28;
        /// <summary>两个孩子年龄</summary>
        public const int ChildAgeElder = 10;
        public const int ChildAgeYounger = 6;

        /// <summary>每天最多生成几家（**渐现**：一天一家，不刷爆世界）</summary>
        public const int DailyCreateLimit = 1;

        // ══════════════════════ 名额（⭐  维护者定案）══════════════════════
        //
        // 维护者原话：「取消软上限，……让 6 级家族有 3 个附属，5 级家族有 2 个」，追问后补：「之下不给」。
        //   ⇒ **6 级 = 3 家｜5 级 = 2 家｜4 级及以下 = 0（不给）**。
        // ⚠️ **全世界软上限已取消**（原 `MaxAiVassalFamilies = 6` 删除）⇒ 总量 = Σ 各家名额。
        // ⚠️ 名额按**宗主自己的原生 `Clan.Tier`** 算，和"附属家族的 1~3 档"是两回事：
        //   · 名额看 `Clan.Tier`（原生 0~6，AI 家族我们从不改写）；
        //   · 附属家族自身等级看 `ResolveAiFamilyRank`（Tier − 1 钳 1~3）。
        // ⚠️ 旧档里已生成的家族**保留并计入各自宗主名额**（维护者  选「照旧保留、计入名额」）
        //   ⇒ 旧宗主若已超配（如 Tier≤4 却有 1 家），只是**不再补生**，绝不删除。

        /// <summary>6 级宗主可拥有几家侍从附属家族（⭐ 维护者定：**3**）</summary>
        public const int AllowanceTier6 = 3;

        /// <summary>5 级宗主可拥有几家侍从附属家族（⭐ 维护者定：**2**）</summary>
        public const int AllowanceTier5 = 2;

        /// <summary>
        /// 宗主家族等级 → 可拥有的附属家族**家数名额**（唯一出口）。
        /// · `Tier ≥ 6` ⇒ **3**；`Tier == 5` ⇒ **2**；`Tier ≤ 4` ⇒ **0**（维护者：「之下不给」）。
        /// ⚠️ 名额只看**宗主自己的原生 Tier**，不看我们生成的附属家族等级。
        /// ⚠️ 想调曲线只改这里与上面两个常量（⛔ 别在调用点各写一份）。
        /// </summary>
        public static int AllowanceForTier(int suzerainTier)
        {
            if (suzerainTier >= 6) return AllowanceTier6;
            if (suzerainTier == 5) return AllowanceTier5;
            return 0;
        }

        /// <summary>
        /// ⭐⭐ ** 维护者改口径**：AI 附属家族的**夫妻两人**都要铺熟练度，
        /// 各 **3000 点**，覆盖**全部 21 项**（18 项原生 + 战帆 3 项 `Mariner`/`Boatswain`/`Shipmaster`）。
        /// 期望效果（维护者原话）：「**有三个 250 左右的熟练度，其他纯随机**」。
        ///
        /// ⚠️ 算法**不在本文件重写** —— 唯一出口仍是 `SquirePromotionService.DistributeRandomBase`
        ///   （同一套"洗牌 → 每 3 项一档 → 按比例分池 → 档内逐点随机 → 单点上限"），
        ///   只是把「技能清单」和「档位比例」当参数传进去，**侍从晋升的老口径（9 项 / 50-30-20）一字不变**。
        /// ⚠️ 没装战帆时战帆 3 项查不到 ⇒ 自动退化成 18 项 6 档（按 `ratioSum` 归一，第一档约 275/项，同一量级）。
        /// ⚠️ 孩子**不铺**（沿用 `HeroCreator.CreateChild` 的原生初始值）。
        /// </summary>
        public const string FamilySkillSource =
            "SquirePromotionService.DistributeRandomBase（21 项 / 七档 25-17-15-13-11-10-9 / 档内随机）";

        /// <summary>AI 附属家族**每个大人**的熟练度总池（⭐ 维护者  定：**3000 / 人**）</summary>
        public const int FamilySkillPool = 3000;

        /// <summary>单点上限（⭐ 维护者  定：保持 **300**；每人 3000 时第一档只有 250，上限平时不生效）</summary>
        public const int FamilySkillCap = 300;

        /// <summary>始祖年龄（固定 28，避免 CreateSpecialHero 的 age=-1 走到随机出生日期）</summary>
        public const int FounderAge = 28;

        // ══════════════════════ 每日入口 ══════════════════════

        /// <summary>
        /// 每日巡检：在**名额**内给一个 AI 领主家族生成一家侍从附属家族。
        /// 由 `MeritCampaignBehavior.OnDailyTick()` 调（**一天一次**，紧跟附庸日结算之后）。
        /// ⚠️ 受 **MCM「附庸家族功能总开关」** 门控（关掉就整块不跑）。
        /// ⚠️ 另受 **MCM「AI 领主生成附属家族」**（`MeritModSettings.AiVassalSpawnOn`， 新增）
        ///    单独门控 ⇒ 总开关开着、本开关关掉时不生成新家族（骑士领日结算照跑）。见 `GateSpawnSwitch`。
        /// ⭐ ：全世界软上限已取消 ⇒ 改判「**全世界还有没有空名额**」+「**这个宗主还有没有名额**」两层。
        /// </summary>
        public static void DailyTick()
        {
            try
            {
                if (Clan.PlayerClan == null) return;

                // ⭐ ：**【AI 领主生成附属家族】独立开关**（MCM「基础功能/晋升设置/附庸家族」）。
                //    ⚠️ 闸门放在**服务内部**、不放调用点 —— 本方法就是唯一生成入口，
                //      将来别处再调也一并挡得住（别在 CampaignBehavior 里再写一份判断）。
                //    ⚠️ 关闭只停「新建」：已生成的家族 / 成员 / 名额盘点全部保留（不删、不改名、不接管）。
                // ⭐⭐  修（维护者报「读档后 AI 侍从家全体覆灭、成员已失踪、每次读档名字都不一样」）：
                //   **锚定与失效清理必须在开关闸门之前** —— 这是维护，不是"生成新家族"。
                AnchorAiVassalsToSuzerain();

                // ⭐ （维护者「just do it」）：给没有队伍的 AI 家族补队。
                //   ⚠️ 这是**维护**不是生成 ⇒ 必须放在 `GateSpawnSwitch()` 闸门**之前**：
                //      关掉"生成新家族"开关后，老档里那些"活着但没人给建队"的家族照样要能补上。
                EnsureAllAiClanParties();

                if (!GateSpawnSwitch()) return;

                // ① 全世界层面：还有没有空名额（= Σ 各家名额 − 现有总数）
                //    ⚠️ 状态变化时才打日志（原来这里是"到顶静默返回"，导致日志查不出为什么不生成）
                int allowed = TotalAllowance();
                int have = CountAiVassalFamilies();
                if (have >= allowed)
                {
                    LogCapacityIfChanged(allowed, have,
                        allowed <= 0 ? "全世界没有够格的宗主（只有 Tier 5/6 才有名额）" : "已满额");
                    return;
                }

                int made = 0;
                List<Clan> candidates = GetCandidateSuzerains();
                if (candidates.Count == 0)
                {
                    LogCapacityIfChanged(allowed, have, "有空名额但没有合格宗主");
                    return;
                }
                _lastCapacitySignature = -1;   // 有候选 ⇒ 下次满额时重新报一次

                // ② 随机挑一个（不然总是同一个王国先长出来，世界看着很怪）
                while (made < DailyCreateLimit && candidates.Count > 0)
                {
                    int idx = MBRandom.RandomInt(candidates.Count);
                    Clan suzerain = candidates[idx];
                    candidates.RemoveAt(idx);
                    if (TryCreateOne(suzerain)) made++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalService.DailyTick异常", ex);
            }
        }

        /// <summary>
        /// ⭐ 每日维护（维护者定：**建队兜底退役**，只保留 Occupation/激活自愈与探针）。
        ///
        /// 【为什么退役】真机日志：`[AI附属探针] 观察 29 家｜原生自建=26｜我们补过=1`；
        ///   `补队巡检：新建成 1 家 / 失败 28 家`。28 家失败是「家族里没有可用指挥官」
        ///   （4 人 = 领袖 + 配偶 + 未成年孩子，能带队的都已带队），结构性补不出来；
        ///   而原生会自己建队（26/29）⇒ 建队兜底对「有没有队」几乎零贡献。
        /// 【必须保留】
        ///   · `HealAllAiMemberOccupation`：读档后成员可见性（原生只重建 Occupation==Lord 的人）；
        ///   · 领袖/配偶的 `Occupation` + 激活自愈：老档家族能进原生建队判据的前提；
        ///   · `[AI附属探针]`：继续观察「当前仍零队」是否上涨 —— 若持续涨，恢复兜底（回滚即可）。
        /// </summary>
        private static void EnsureAllAiClanParties()
        {
            try
            {
                HealAllAiMemberOccupation();

                List<VassalClanRecord> snapshot = VassalClanManager.Vassals;
                if (snapshot == null) return;

                foreach (VassalClanRecord rec in new List<VassalClanRecord>(snapshot))
                {
                    if (rec == null || !rec.IsActive) continue;
                    if (VassalClanManager.IsPlayerSuzerain(rec)) continue;   // ⛔ 只管 AI 侧

                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null || clan.IsEliminated) continue;

                    // 旧档修正：始祖/配偶的 Occupation 是 Soldier ⇒ 原生不认他们能带队。
                    // ⚠️ 只修领袖与领袖配偶：孩子未成年，设 Lord 反而不合适（`CanLeadParty` 自己会挡）。
                    try
                    {
                        Hero leaderHero = clan.Leader;
                        if (leaderHero != null)
                        {
                            TrySetLordOccupation(leaderHero);
                            TryActivateHero(leaderHero);
                            if (leaderHero.Spouse != null)
                            {
                                TrySetLordOccupation(leaderHero.Spouse);
                                TryActivateHero(leaderHero.Spouse);
                            }
                        }
                    }
                    catch (Exception oex) { MeritDebug.Log(LogTag, "[AI附属] 旧档 Occupation 修正异常: " + oex.Message); }

                    int have = 0;
                    try { have = clan.WarPartyComponents != null ? clan.WarPartyComponents.Count : 0; } catch { }
                    ProbeObserve(rec.ClanId, have);   // 【只读探针】
                }

                try { MeritDebug.LogPermanent("AI附属探针", ProbeSummarize()); }
                catch (Exception pex) { MeritDebug.Log(LogTag, "[AI附属探针] 汇总异常: " + pex.Message); }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureAllAiClanParties异常", ex);
            }
        }

        // ══════════════════════ ⭐ 每日锚定与失效清理══════════════════════

        /// <summary>已经为哪几个"家族消失"打过永久日志（防每天刷屏；超过上限就整体清空重来）</summary>
        private static readonly HashSet<string> _missingLogged = new HashSet<string>();

        // ══════════════════════════════════════════════════════════════════════
        // 【只读探针】建队兜底退役后的监控项
        // ──────────────────────────────────────────────────────────────────────
        // 【现状】维护者定「建队兜底退役」：原生会自己建队（实测 26/29），
        //   我们的补队 28/29 失败（结构性无可用指挥官）⇒ 建队调用已删。
        // 【现在看什么】退役后「当前仍零队」是否**持续上涨**：
        //   · 稳定在少数几家（还没轮到原生建队）⇒ 正常；
        //   · 持续上涨（≥5 家且每天涨）⇒ 原生在部分家族上确实不建 ⇒ 回滚恢复兜底。
        // 【怎么判】看日志 `[AI附属探针]` 那行的三个数：观察家数 / 原生自建 / 当前仍零队。
        //   `NativeBuilt` 只统计「我们从来没补过、它自己长队」⇒ 退役后它就是纯原生口径。
        // ⚠️ 本探针**只读**：不改任何判定、不拦任何路径、不写存档。
        // ══════════════════════════════════════════════════════════════════════
        private sealed class AiPartyProbeEntry
        {
            /// <summary>见过几次「这家族没队」（≈天数）</summary>
            public int NoPartyDays;
            /// <summary>是否见过「我们没补过、它自己就有队」</summary>
            public bool NativeBuilt;
            /// <summary>上一轮看到它有几支队</summary>
            public int LastHave;
        }
        private static readonly Dictionary<string, AiPartyProbeEntry> _aiPartyProbe =
            new Dictionary<string, AiPartyProbeEntry>();

        /// <summary>探针：记一次观测（只读，不改任何行为）。</summary>
        private static void ProbeObserve(string clanId, int have)
        {
            if (string.IsNullOrEmpty(clanId)) return;
            AiPartyProbeEntry e;
            if (!_aiPartyProbe.TryGetValue(clanId, out e))
            {
                e = new AiPartyProbeEntry();
                _aiPartyProbe[clanId] = e;
            }
            if (have <= 0)
            {
                e.NoPartyDays++;
            }
            else
            {
                // 退役后没有「我们补的」这条路：从无队变为有队 ⇒ 原生自己建的
                if (e.LastHave <= 0) e.NativeBuilt = true;
            }
            e.LastHave = have;
        }

        /// <summary>探针：每日一行汇总（永久级，双写 rgl）。</summary>
        private static string ProbeSummarize()
        {
            int native = 0, stillZero = 0, total = _aiPartyProbe.Count;
            foreach (KeyValuePair<string, AiPartyProbeEntry> kv in _aiPartyProbe)
            {
                AiPartyProbeEntry e = kv.Value;
                if (e.NativeBuilt) native++;
                if (e.LastHave <= 0) stillZero++;
            }
            string verdict = native > 0
                ? "原生会自己建队（建队兜底已退役；零队持续涨 ⇒ 回滚恢复）"
                : "原生自建 0（样本不足或原生不建 ⇒ 继续观察）";
            return string.Format(
                "[AI附属探针] 观察 {0} 家｜原生自建={1}｜当前仍零队={2} ⇒ {3}",
                total, native, stillZero, verdict);
        }

        /// <summary>
        /// 【根因 ·  排查】AI 附属家族**没有任何东西把它拴在宗主的王国上**，而原生有一条会杀它的规矩：
        ///
        /// `FactionDiscontinuationCampaignBehavior`（反编译 `:119-140`）：
        /// <code>
        /// CanClanBeDiscontinued(clan) = clan.Kingdom == null &amp;&amp; !Rebel &amp;&amp; !Bandit &amp;&amp; !Minor &amp;&amp; != PlayerClan
        ///                               &amp;&amp; clan.Settlements.IsEmpty();      // ← 我们这类家族**必然**没有封地
        /// OnClanChangedKingdom(newKingdom == null) ⇒ AddIndependentClan(clan)   // 记 28 天倒计时（进存档）
        /// DailyTickClan: 倒计时到期 ⇒ DiscontinueClan ⇒ DestroyClanAction.Apply
        /// DestroyClanAction: DeactivateClan() + 全员 KillCharacterAction.ApplyByRemove()
        /// </code>
        /// ⇒ 只要某一个瞬间这个家族**没有王国**（宗主换国/王国覆灭/被踢出），28 天后**整族连同成员一起被抹掉**；
        ///   而**玩家**的附庸家族每天都被 `VassalDiplomacyGuard.DailyGuard` 强行拉回"预期王国"，所以从不触发。
        /// ⇒ 这里给 AI 附属家族补上同款待遇：**每天**把家族按回"宗主当前所在王国"。
        ///
        /// 顺带修第二个洞：记录只在**读档**时被 `ValidateAndHeal` 复查过一次，
        ///   中途死掉的家族会**永久占着名额**（`CountAiVassalsOf` 数的是 IsActive 的记录）
        ///   ⇒ 名额再也长不出新家族。现在每天复查，家族没了就把记录作废（与读档同一语义）。
        ///
        /// ⚠️ 只处理 **AI 附属家族**（`SuzerainClanId` 不是玩家家族）：玩家侧有 `DailyGuard` 那套，别重复管。
        /// ⚠️ 宗主没了 / 宗主没有王国 ⇒ **不纠**（让原生按规矩走），只留痕迹。侍从家本该随宗主存亡。
        /// </summary>
        public static void AnchorAiVassalsToSuzerain()
        {
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null || all.Count == 0) return;

                int repaired = 0;
                int buried = 0;

                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (VassalClanManager.IsPlayerSuzerain(rec)) continue;      // 玩家侧另有 DailyGuard

                    Clan clan = VassalClanManager.ResolveClan(rec.ClanId);
                    if (clan == null)
                    {
                        // 家族对象已经不存在（被原生抹掉 / 存档里丢了）⇒ 走统一退出出口（清骑士领 + 撤驻军 + 村庄判据回落）
                        // ⭐ 原来只置 IsActive=false，骑士领会留成"无主领"
                        VassalClanManager.RetireClan(rec, "AI附属：家族已不存在");
                        buried++;
                        if (!_missingLogged.Contains(rec.ClanId))
                        {
                            if (_missingLogged.Count > 200) _missingLogged.Clear();
                            _missingLogged.Add(rec.ClanId);
                            MeritDebug.LogPermanent("AI附属", string.Format(
                                "★家族消失★ 「{0}」(ClanId={1}) 在世界里已经不存在 ⇒ 记录作废、名额归还（原生 DestroyClanAction 会连带抹掉成员；原因见 AnchorAiVassalsToSuzerain 的注释）",
                                rec.ClanNameSnapshot ?? rec.ClanId, rec.ClanId));
                        }
                        continue;
                    }

                    Clan suzerain = VassalClanManager.ResolveClan(rec.SuzerainClanId);
                    if (suzerain == null) continue;                             // 宗主没了 ⇒ 不纠
                    Kingdom k = null;
                    try { k = suzerain.Kingdom; } catch { }
                    if (k == null) continue;                                    // 宗主自己没王国 ⇒ 不纠（会被原生按规矩处理）

                    Kingdom cur = null;
                    try { cur = clan.Kingdom; } catch { }
                    if (cur == k) continue;

                    try
                    {
                        ChangeKingdomAction.ApplyByJoinToKingdom(clan, k, default(CampaignTime), false);
                        repaired++;
                        MeritDebug.LogPermanent("AI附属", string.Format(
                            "★已锚定★ 「{0}」的王国由「{1}」纠正为宗主 {2} 所在的「{3}」（原生会把「无王国且无封地」的家族在 28 天后整族抹掉）",
                            rec.ClanNameSnapshot ?? rec.ClanId,
                            cur != null ? (cur.Name != null ? cur.Name.ToString() : cur.StringId) : "(无)",
                            SafeName(suzerain),
                            k.Name != null ? k.Name.ToString() : k.StringId));
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("AI附属", "[AI附属] 锚定王国失败: " + ex.Message);
                    }
                }

                if (buried > 0)
                    MeritModSubModule.LogInfo(string.Format("[AI附属] 每日复查：{0} 条记录对应的家族已不存在 ⇒ 已作废并归还名额", buried));
                if (repaired > 0)
                    MeritModSubModule.LogInfo(string.Format("[AI附属] 每日锚定：{0} 家侍从家族被拉回宗主所在王国", repaired));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalService.AnchorAiVassalsToSuzerain异常", ex);
            }
        }
        // ══════════════════════ 开关闸门（⭐  独立 MCM 开关）══════════════════════

        /// <summary>上次报过的开关状态（-1 = 还没报过）—— 用来做「只在状态变化时打一行」</summary>
        private static int _lastSpawnSwitchState = -1;

        /// <summary>
        /// 【AI 领主生成附属家族】闸门：返回 **true = 允许继续生成**。
        ///
        /// ⭐ 为什么要它：在此之前 AI 生成只跟着「附庸家族功能总开关」跑 ⇒
        ///   想「骑士领照常结算收入、但世界里不再长新家族」根本做不到（维护者  提出）。
        ///
        /// ⚠️ 关闭**只停「新建」**：已有的 AI 家族 / 成员 / 名额记录与盘点全部原样保留
        ///   （`CountAiVassalFamilies` / `TotalAllowance` 照常算，所以重新打开后不会"补生"一大堆）。
        /// ⚠️ 日志**只在开关状态变化时**打（本方法是每日 tick，天天刷屏没有意义）——
        ///   走 `LogPermanent` 进 rgl，玩家关掉后能在运行日志里看到它确实生效了。
        /// </summary>
        private static bool GateSpawnSwitch()
        {
            bool on = MeritModSettings.AiVassalSpawnOn;
            int state = on ? 1 : 0;
            if (state != _lastSpawnSwitchState)
            {
                _lastSpawnSwitchState = state;
                if (on)
                {
                    MeritDebug.LogPermanent(LogTag,
                        "[AI附属] 生成开关已开启 ⇒ 恢复「随天数渐现」生成附属家族（每天最多 1 家）");
                }
                else
                {
                    MeritDebug.LogPermanent(LogTag,
                        "[AI附属] 生成开关已关闭 ⇒ 不再生成新的附属家族（已生成的家族与成员保留，名额盘点照旧）");
                }
            }
            return on;
        }

        // ══════════════════════ 名额盘点（唯一出口） ══════════════════════

        /// <summary>上次报过的「名额签名」，用来做**状态变化才打**的去重（-1 = 没报过）</summary>
        private static int _lastCapacitySignature = -1;

        /// <summary>
        /// **全世界的 AI 附属家族名额总量** = Σ 所有非玩家家族的 `AllowanceForTier(Tier)`。
        /// ⚠️ 这是我们自己的附属家族**不算宗主**（`IsOurVassalClan`）⇒ 不会"套娃"占名额。
        /// </summary>
        public static int TotalAllowance()
        {
            int sum = 0;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;
                    sum += AllowanceForTier(c.Tier);
                }
            }
            catch { }
            return sum;
        }

        /// <summary>名额盘点日志：**只在数字变化时打一次**（避免每天刷屏，又不会查不出原因）</summary>
        private static void LogCapacityIfChanged(int allowed, int have, string reason)
        {
            try
            {
                int sig = allowed * 100000 + have;
                if (sig == _lastCapacitySignature) return;
                _lastCapacitySignature = sig;
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] {0}：全世界名额 {1} 家（6级 {2} 家×{3} + 5级 {4} 家×{5}），现有 {6} 家 ⇒ 空 {7} 家",
                    reason, allowed, CountSuzerainsByTier(6), AllowanceTier6,
                    CountSuzerainsByTier(5), AllowanceTier5, have, Math.Max(0, allowed - have)));
            }
            catch { }
        }

        /// <summary>某原生 Tier 的非玩家、非我方氏族的家族数（只给盘点日志用）</summary>
        private static int CountSuzerainsByTier(int tier)
        {
            int n = 0;
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;
                    if (c.Tier == tier) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 这个 `Clan` 是不是**我们自己生成的侍从附属家族**（⇒ 不能当宗主、不占名额）。
        /// ⚠️ 为什么不只靠 Tier 判断：我们的家族 Tier 被硬钳 ≤3 ⇒ 按当前名额曲线自然是 0，
        ///   但那是"两条规则凑巧一致"；万一以后改曲线或原生重算 Tier，就会长出"侍从家族再养侍从家族"。
        ///   ⇒ 按登记表判是**结构上**关掉这条路。
        /// </summary>
        public static bool IsOurVassalClan(Clan c)
        {
            if (c == null) return false;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return false;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (rec.ClanId == c.StringId) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 【】这个家族是**AI 领主的**附属家族吗（记录在册且 IsActive，并且宗主不是玩家家族）。
        /// ⚠️ 与 IsOurVassalClan 的区别：那个把**玩家自己的**附庸也算进来，这里只认 AI 那一侧。
        /// </summary>
        public static bool IsAiVassalClan(Clan c)
        {
            return FindAiVassalRecord(c) != null;
        }

        /// <summary>取这个家族的 AI 附属记录（不是 / 已作废 ⇒ null）</summary>
        public static VassalClanRecord FindAiVassalRecord(Clan c)
        {
            if (c == null) return null;
            try
            {
                VassalClanRecord rec = VassalClanManager.FindByClanId(c.StringId);
                if (rec == null || !rec.IsActive) return null;
                if (VassalClanManager.IsPlayerSuzerain(rec)) return null;
                return rec;
            }
            catch { return null; }
        }

        /// <summary>现有 AI 附属家族数量（宗主不是玩家家族的）</summary>
        public static int CountAiVassalFamilies()
        {
            int n = 0;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (!VassalClanManager.IsPlayerSuzerain(rec)) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 某宗主**名下已有几家** AI 附属家族（按 `SuzerainClanId` 数记录）。
        /// ⚠️ 唯一口径 —— 别再写 `HasAiVassal` 那种布尔版本（两份口径必然分叉）。
        /// </summary>
        public static int CountAiVassalsOf(Clan suzerain)
        {
            if (suzerain == null) return 0;
            int n = 0;
            try
            {
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (rec.SuzerainClanId == suzerain.StringId) n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 候选宗主：AI 家族、有活的领主领袖、属于某个王国、**还有名额**、
        /// 且领袖的文化里能取到**贵族兵种**模板。⚠️ 我们自己生成的侍从家族一律排除（不套娃）。
        /// </summary>
        public static List<Clan> GetCandidateSuzerains()
        {
            var list = new List<Clan>();
            try
            {
                Clan playerClan = Clan.PlayerClan;
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == playerClan) continue;
                    if (IsOurVassalClan(c)) continue;             // ⛔ 侍从家族不养侍从家族
                    if (c.Leader == null || !c.Leader.IsAlive) continue;
                    if (!c.Leader.IsLord) continue;
                    if (c.Kingdom == null) continue;              // 只给"正常的王国领主"（规范 §七：作为正常领主存在）
                    int quota = AllowanceForTier(c.Tier);         // Tier ≤4 ⇒ 0 ⇒ 一个 continue 就挡掉
                    if (quota <= 0) continue;
                    if (CountAiVassalsOf(c) >= quota) continue;   // 名额满（旧档已有的也计入）
                    if (GetNobleTroopTemplate(c.Leader) == null) continue;
                    list.Add(c);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "取候选宗主异常（按空处理）: " + ex.Message);
            }
            return list;
        }

        // ══════════════════════ ⭐ Occupation 修正══════════════════════

        /// <summary>
        /// 把 AI 附属家族的**始祖与配偶**设成 `Occupation.Lord`。
        ///
        /// ⚠️ 为什么必须 —— 这一条串起了  全部现象：
        ///   1. `HeroCreator.CreateSpecialHero` **完全没有调 `SetOccupation`**
        ///      （反编译 v1.4 `HeroCreator.cs:189-213` 只设了 名字 / 出生地 / 家族 / 支持者）；
        ///   2. 所以 Occupation **从兵种模板继承**，而我们的模板是 `culture.EliteBasicTroop`（兵种）⇒ `Soldier`；
        ///   3. `Hero.IsLord => Occupation == Occupation.Lord`；**原生建队流程**与我们复用的
        ///      `MarriageSpouseService.FindAvailableCommander`（`Occupation != Lord ⇒ continue`）**都要求 Lord**
        ///      ⇒ **永远建不出队伍**（实测 14 家全部"失败"、探针 `率队0`、成员 100/100 `无队伍`、金库却天天涨）；
        ///   4. 没有队伍的领主在世界地图上是**悬空的**（`CurrentSettlement == null`）⇒ 什么都不做。
        ///   ⇒ 不设 Lord，这家就不是维护者要的「**作为正常的领主存在**」（ 原话）。
        ///
        /// ⚠️ **与"⛔ 不改 Occupation 枚举"那条旧注释的关系**：那条本意是"别为了显示去动枚举"，
        ///   怕碰坏原生。现在的事实正好相反 —— **不改才碰坏原生**（原生从此不认这家族有领主）。
        ///   血统差异仍然只体现在显示层（`IsSquireBlood`），与 Occupation 无关。
        ///
        /// ⚠️ `Hero.Occupation` 是 `{ get; private set; }` ⇒ **只能反射写**（项目已有先例：
        ///   `VassalFamilyRankService.SyncNativeTier` 反射写 `Clan._tier`）。⛔ 写失败必须留痕，不许静默。
        /// </summary>
        private static bool TrySetLordOccupation(Hero h)
        {
            if (h == null) return false;
            try
            {
                if (h.Occupation == Occupation.Lord) return true;
                Occupation before = h.Occupation;

                System.Reflection.PropertyInfo pi = typeof(Hero).GetProperty(
                    "Occupation",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic);

                if (pi == null || !pi.CanWrite)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[AI附属] ★Occupation 不可写★ {0} 仍是 {1} ⇒ 该族可能永远建不出队伍", h.Name, before));
                    return false;
                }

                pi.SetValue(h, Occupation.Lord, null);
                bool ok = h.Occupation == Occupation.Lord;
                MeritDebug.Log(LogTag, string.Format("[AI附属] Occupation 修正：{0}  {1} → {2}（成功={3}）",
                    h.Name, before, h.Occupation, ok));
                return ok;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "[AI附属] ★Occupation 修正异常★ " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 让英雄进入 `CharacterStates.Active`（= `IsActive == true`）。
        ///
        /// ⚠️ ** 最终根因**（逐人诊断打出来的，不是猜的）：
        ///   AI 附属家族的**全部成员都是「非激活」**。日志原文：
        ///   `★找不到指挥官★ …｜奥朗哈尔·富尔尼耶=非激活｜布伦达·菲茨杰拉德=非激活｜拉马克·雷诺=非激活｜科尔桑·索瓦热=非激活`
        ///   —— 4 人 × 10 家，**无一例外**。
        ///   而 `FindAvailableCommander` 第三道闸就是 `!h.IsActive ⇒ continue`（照抄原生判据）
        ///   ⇒ 永远找不到指挥官 ⇒ 永远不建队 ⇒ 永远悬空、`率队0`。
        ///   这也顺带解释了**原生为什么同样不管这个家族**：原生也不会驱动"非激活"的英雄。
        ///
        /// ⚠️ 手法照抄项目自己的 `SquireManager.EnsureSquiresActive`：`hero.ChangeState(Hero.CharacterStates.Active)`
        ///   （原生 `Hero.cs:1693-1695` 是同款写法）。⛔ **不要反射写 `_isActive`** —— 那是状态机的产物，不是开关。
        /// </summary>
        private static bool TryActivateHero(Hero h)
        {
            if (h == null) return false;
            try
            {
                if (h.IsActive) return true;
                if (!h.IsAlive) return false;          // 死人不激活
                Hero.CharacterStates before = h.HeroState;
                h.ChangeState(Hero.CharacterStates.Active);
                bool ok = h.IsActive;
                MeritDebug.Log(LogTag, string.Format("[AI附属] 激活：{0}  {1} → {2}（成功={3}）",
                    h.Name, before, h.HeroState, ok));
                return ok;
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "★激活异常★ " + ex.Message);
                return false;
            }
        }

        // ══════════════════════ ⭐ 全家 Occupation 自愈══════════════════════

        /// <summary>
        /// **读档后自愈入口**：给 AI 附属家族里 `Occupation` 还不是 `Lord` 的成员（主要是孩子）
        /// 补成 Lord，并反射调原生 `Clan.OnLordAdded` 把他们**加回 `clan.Heroes` 缓存**。
        ///
        /// ⚠️ 为什么读档就必须跑：原生重建 `Clan._heroesCache` 只在 `Hero.PreAfterLoad`（Hero.cs:1546）
        ///   里按 `Occupation == Lord` 过滤**那一次**，读档结束之后不会再补 ⇒ 不在这里修，
        ///   孩子要等到"下一次读档"甚至"下一个每日 tick"才可能回百科/家族界面。
        /// ⚠️ 只在 `OnGameLoaded` 调一次（`Clan.All` 那时已完整）；每日 tick 走 `EnsureAllAiClanParties` 里的同一份自愈。
        /// </summary>
        public static void HealAfterLoad()
        {
            HealAllAiMemberOccupation();
            // 顺手把"被 GoToSettlement 钉死在家"的家族部队放回 Hold ——
            // 否则要等到下一个每日 tick 才救，维护者读档后几分钟就退游戏，根本看不到变化。
            MarriageSpouseService.RescueAllPinnedParties();
            // 老档补家族旗：`Clan.CreateClan` 不建旗 ⇒  之前生成的 AI 附属家族都没有旗，
            // 百科家族页纹章与大地图部队旗都是空白（玩家分封的附庸家族一直有旗，不会被重复处理）。
            VassalClanManager.EnsureAllVassalBanners();
        }

        /// <summary>
        /// 把**我们 AI 附属家族全体成员**的 `Occupation` 补成 `Lord`（幂等：已经是 Lord 的直接跳过）。
        ///
        /// ⚠️ 为什么必须是"全家"而不是只看领袖与配偶（旧写法只修这两人）：孩子出生时 `HeroCreator.CreateChild`
        ///   不设 Occupation ⇒ `Hero.Occupation` = `CharacterObject.GetDefaultOccupation()` = 兵种模板值（Soldier）。
        ///   而读档重建 `Clan._heroesCache` 的唯一入口是原生 `Hero.PreAfterLoad`（Hero.cs:1546）里的
        ///   `Occupation == Occupation.Lord ⇒ _clan.OnLordAdded(this)` ⇒ 孩子在读档后**不在 `clan.Heroes` 里**
        ///   ⇒ 百科家族页（EncyclopediaClanPageVM.cs:596）、家族界面、成员体检、英雄功勋建档全都看不到孩子。
        ///   ⚠️ 生成当次是看得见的（`CreateChild(..., clan, ...)` 内部 `hero.Clan = clan` 会进缓存）
        ///   ⇒ 表现成"**读档后才消失**"。这正是维护者  报的现象。
        ///
        /// ⚠️ 改完 Occupation 还要**手动把它加回 `_heroesCache`**（`TryAttachToClanCache` 反射调原生
        ///   `Clan.OnLordAdded`）—— 只改属性不会让当前会话的缓存自己补上，那要等下一次读档。
        /// </summary>
        private static void HealAllAiMemberOccupation()
        {
            try
            {
                List<VassalClanRecord> snapshot = VassalClanManager.Vassals;
                if (snapshot == null || snapshot.Count == 0) return;

                // 先把"我们的 AI 附属家族"收成 id 集（避免每个英雄都翻一遍记录表）
                HashSet<string> aiClanIds = new HashSet<string>();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    VassalClanRecord rec = snapshot[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (VassalClanManager.IsPlayerSuzerain(rec)) continue;      // 玩家附庸走另一套
                    if (!string.IsNullOrEmpty(rec.ClanId)) aiClanIds.Add(rec.ClanId);
                }
                if (aiClanIds.Count == 0) return;

                int healed = 0, reattached = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null) continue;
                    Clan c = null;
                    try { c = h.Clan; } catch { }
                    if (c == null || !aiClanIds.Contains(c.StringId)) continue;
                    if (h.Occupation == Occupation.Lord) continue;

                    if (TrySetLordOccupation(h))
                    {
                        healed++;
                        if (TryAttachToClanCache(c, h)) reattached++;
                    }
                }

                if (healed > 0 || reattached > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[AI附属] 家庭成员 Occupation 自愈：{0} 人补成 Lord（其中 {1} 人已反射重建 clan.Heroes 缓存）—— 读档后家族缓存只重建 Lord，见原生 Hero.PreAfterLoad:1546",
                        healed, reattached));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "[AI附属] 家庭成员 Occupation 自愈异常: " + ex.Message);
            }
        }

        /// <summary>
        /// 反射调原生 `Clan.OnLordAdded(Hero)`（它是 `internal`）把英雄**补回 `clan.Heroes` 缓存**。
        ///
        /// ⚠️ **不改 `Hero.Clan`**：那会派发 `OnHeroChangedClan`、并且把 `_homeSettlement` 清空（原生
        ///   `Hero.Clan` setter 的副作用），副作用太大；这里关系本来就是对的，缺的只是那份缓存。
        /// 失败**不静默**：打 `★家族缓存补不上★` 并说明"要等下一次读档才恢复"。
        /// </summary>
        private static bool TryAttachToClanCache(Clan clan, Hero hero)
        {
            if (clan == null || hero == null) return false;
            try
            {
                try { if (clan.Heroes != null && clan.Heroes.Contains(hero)) return true; } catch { }

                System.Reflection.MethodInfo mi = typeof(Clan).GetMethod(
                    "OnLordAdded",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (mi == null)
                {
                    MeritDebug.LogPermanent(LogTag, string.Format(
                        "★家族缓存补不上★ 反射找不到 Clan.OnLordAdded（{0} 眼下不在成员表里，要等下一次读档才会恢复）",
                        SafeName(hero)));
                    return false;
                }
                mi.Invoke(clan, new object[] { hero });

                bool ok = false;
                try { ok = clan.Heroes != null && clan.Heroes.Contains(hero); } catch { }
                int count = -1;
                try { count = clan.Heroes != null ? clan.Heroes.Count : -1; } catch { }
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] 反射重建家族成员缓存：{0} ⇒ 家族「{1}」成员 {2} 人（成功={3}）",
                    SafeName(hero), SafeName(clan), count, ok));
                return ok;
            }
            catch (Exception ex)
            {
                MeritDebug.LogPermanent(LogTag, "★家族缓存补不上★ " + ex.Message);
                return false;
            }
        }

        // ══════════════════════ 贵族兵种模板 ══════════════════════

        /// <summary>
        /// 取"该英雄文化里的**贵族兵种**"当始祖模板。
        /// ⚠️ 用 `CultureObject.EliteBasicTroop`（原生就是**贵族基础兵**，如 Vlandian Squire）——
        ///   这是原生唯一稳定的"贵族系"入口；取不到就不用这家宗主（绝不退回普通兵，否则"贵族兵种"名不副实）。
        /// </summary>
        public static CharacterObject GetNobleTroopTemplate(Hero leader)
        {
            if (leader == null) return null;
            try
            {
                CultureObject culture = leader.Culture;
                if (culture == null) return null;
                CharacterObject t = culture.EliteBasicTroop;
                if (t != null && t.IsHero == false) return t;
            }
            catch { }
            return null;
        }

        // ══════════════════════ 生成（唯一写入口） ══════════════════════

        /// <summary>
        /// 给一个 AI 领主家族生成一家侍从附属家族。**名额闸门在入口再判一次**（候选池只是预筛）：
        /// 宗主自己没名额 / 名额已满 ⇒ 返回 false。⚠️ 会同时创建**原生英雄 + 原生 Clan** ⇒ 每一步单独兜底。
        /// </summary>
        public static bool TryCreateOne(Clan suzerain)
        {
            if (suzerain == null) return false;
            if (IsOurVassalClan(suzerain)) return false;            // ⛔ 侍从家族不养侍从家族
            int quota = AllowanceForTier(suzerain.Tier);
            if (quota <= 0) return false;                           // Tier ≤4 ⇒ 不给
            int owned = CountAiVassalsOf(suzerain);
            if (owned >= quota) return false;                       // 名额已满（旧档已有的计入）

            // 🔴🔴  真机事故（CrashDoctor 拦下 2 次，玩家 `DESKTOP-1F9P120`）：
            //   原生 `CharacterRelationCampaignBehavior.OnClanChangedKingdom` 里是
            //     `foreach (Clan clan2 in oldKingdom.Clans)` —— **oldKingdom 没有判空**；
            //   一旦有「离开王国」的动作（原生 AI 的 leave-kingdom barter）落到一个**没有王国的家族**上，
            //   就是 **NullReferenceException**（玩家那台没有 CrashDoctor 的话**直接崩游戏**）。
            //   CrashDoctor 原文点名：`clan=戴·科尔坦的侍从家, oldKingdom=NULL` / `芬·登吉尔的侍从家` —— 正是我们的命名。
            //   ⇒ ① **建族前**就必须确认宗主「现在」有王国（候选池那道 `c.Kingdom == null` 是选人时看的，可能已过期）。
            Kingdom joiner = null;
            try { joiner = suzerain.Kingdom; } catch { }
            if (joiner == null)
            {
                MeritModSubModule.LogInfo(string.Format(
                    "[AI附属] 跳过建族：宗主 {0} 当前没有王国 ⇒ 建出来的侍从家会是无王国孤儿（原生 OnClanChangedKingdom 会撞空王国 NRE）",
                    SafeName(suzerain)));
                return false;
            }

            CharacterObject template = GetNobleTroopTemplate(suzerain.Leader);
            if (template == null) return false;

            try
            {
                CultureObject culture = suzerain.Leader.Culture;

                // ① 出生定居点：宗主家族的首个据点（没有就用任意一个属于该家族的）
                Settlement born = null;
                try
                {
                    if (suzerain.HomeSettlement != null) born = suzerain.HomeSettlement;
                    else if (suzerain.Fiefs != null) { Town t0 = suzerain.Fiefs.FirstOrDefault(); if (t0 != null) born = t0.Settlement; }
                }
                catch { }

                // ② 凭空生成**夫妻两人**（⚠️ 用贵族兵种当模板；age 固定，避免随机出生日期）
                //    ⚠️  维护者定：一家 4 人 = 一对夫妻 + 两个孩子。
                Hero founder = HeroCreator.CreateSpecialHero(template, born, null, null, ParentAge);
                if (founder == null)
                {
                    MeritDebug.Log(LogTag, string.Format("[AI附属] CreateSpecialHero 返回 null（宗主 {0}）", SafeName(suzerain)));
                    return false;
                }
                try { founder.IsFemale = false; } catch { }        // 始祖 = 丈夫
                RenameByGender(founder, culture);

                Hero wife = HeroCreator.CreateSpecialHero(template, born, null, null, ParentAge);
                if (wife == null)
                {
                    MeritDebug.Log(LogTag, "[AI附属] 生成妻子失败（只有始祖，家族照建）");
                }
                else
                {
                    try { wife.IsFemale = true; } catch { }
                    RenameByGender(wife, culture);
                }

                // ③ 「下三路」九项熟练度：**总池 2000、单点上限 300、随机分配**（维护者  定）
                // ⭐  维护者改口径：**夫妻两人都铺**（各 3000、全部 21 项，期望"三个 250 左右、其他随机"）
                ApplyFamilySkills(founder, template);
                if (wife != null) ApplyFamilySkills(wife, template);

                // ④ 建家族并把始祖转进去
                string clanId = suzerain.StringId + "_aivassal_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Clan clan = Clan.CreateClan(clanId);
                if (clan == null)
                {
                    MeritDebug.Log(LogTag, "[AI附属] CreateClan 返回 null");
                    return false;
                }
                // ⭐  维护者实测 + 日志铁证：**同一宗主名下的多家必然撞名**
                //   （玩家日志：`已为 瓦罗斯 生成侍从家族「瓦罗斯的侍从家」… 宗主名额 1/2`，一天后又 `2/2` 同一个名字）
                //   ⇒ 名字从「X的侍从家」改成**带序数**：第 1 家 = `X的侍从家`，第 2 家 = `X的第二侍从家`，
                //     第 3 家 = `X的第三侍从家`（名额上限 3）。⚠️ 再叠一层「世界范围内查重」，兜住旧档遗留的同名。
                int startOrdinal = CountAiVassalsOf(suzerain) + 1;
                string clanName = BuildUniqueClanName(suzerain, startOrdinal);
                try
                {
                    var name = new TaleWorlds.Localization.TextObject(clanName);
                    clan.ChangeClanName(name, name);
                }
                catch { }
                if (culture != null) clan.Culture = culture;
                try { clan.IsNoble = true; } catch { }

                // ⭐  修「百科里看不见侍从家族的旗子」：
                //   `Clan.CreateClan` 只 `new Clan()` + 注册，**不会建旗**（原生建旗在 `Clan.Deserialize:891-898`）。
                //   百科家族页的纹章 = `new BannerImageIdentifierVM(_faction.Banner, …)`（`EncyclopediaClanPageVM.cs:608`），
                //   大地图部队旗也读 `MapFaction.Banner` ⇒ 没有 `_banner` 就是**整块空白**。
                //   ⚠️ 玩家分封的附庸家族一直有旗（`VassalClanService.CreateVassalClan` 设过），**AI 侧漏了这一步**。
                //   ⚠️ 判断"有没有自己的旗"必须用 `ClanOriginalBanner`（= `_banner`）；⛔ 不能用 `Banner` ——
                //      那个 getter 对统治家族会返回**王国**的旗，是个会骗人的读数。
                try
                {
                    if (clan.ClanOriginalBanner == null)
                    {
                        Banner flag = VassalClanService.BuildClanBanner(culture, joiner, LogTag);
                        if (flag != null)
                        {
                            clan.Banner = flag;
                            // 地图上的部队旗要重画（`PartyBase.SetVisualAsDirty`，与原生
                            // `Clan.UpdateBannerColorsAccordingToKingdom` 末尾同款）
                            try
                            {
                                foreach (var wpc in clan.WarPartyComponents)
                                {
                                    if (wpc != null && wpc.Party != null) wpc.Party.SetVisualAsDirty();
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch (Exception bex) { MeritDebug.Log(LogTag, "[AI附属] 设家族旗失败（不影响其它）: " + bex.Message); }

                founder.Clan = clan;
                clan.SetLeader(founder);

                // ⭐ ：始祖必须先是 `Occupation.Lord`，否则原生不认他有领主资格 ⇒ 永远不建队。
                //   ⚠️ 放在 `SetLeader` 之后、建队之前 —— 建队判据（`Occupation == Lord`）就靠这一步。
                TrySetLordOccupation(founder);
                TryActivateHero(founder);   // ⭐ ：非激活 = 永远找不到指挥官 ⇒ 必须先激活

                // ③-b 妻子入族 + 结婚（⚠️ `Hero.Spouse` 的 setter **自动双向**，只需设一次）
                if (wife != null)
                {
                    try { wife.Clan = clan; } catch { }
                    TrySetLordOccupation(wife);   // 配偶也要有领主资格，否则她那一栏永远带不了兵
                    TryActivateHero(wife);        // 同上：非激活 ⇒ 带不了兵
                    try { founder.Spouse = wife; } catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 设置夫妻关系失败: " + ex.Message); }
                }

                // ③-c 两个孩子（`CreateChild` 处理婴幼儿初始化；`Father/Mother` 的 setter 会自动写进 `Children`）
                for (int ci = 0; ci < 2; ci++)
                {
                    try
                    {
                        Hero child = HeroCreator.CreateChild(template, born, clan, ci == 0 ? ChildAgeElder : ChildAgeYounger);
                        if (child == null) continue;
                        child.Father = founder;
                        if (wife != null) child.Mother = wife;
                        TryActivateHero(child);   // 孩子也要激活（未成年由 CanLeadParty/Age 自己挡，不必额外判）
                        // ⭐⭐  修（维护者：再次读档后孩子在百科看不见了）：
                        //   孩子必须像原生 DeliverOffSpring（HeroCreator.cs:267）那样继承父/母的 Occupation（=Lord）。
                        //   原生源码逐行：CreateChild 走 HeroInitializationArgs(isOffspring:false) 且从不 SetOccupation
                        //   ⇒ Hero.Occupation = CharacterObject.GetDefaultOccupation() = 兵种模板的 _occupation = Soldier。
                        //   而读档重建 Clan._heroesCache 的唯一入口是 Hero.PreAfterLoad（Hero.cs:1546）里的
                        //   Occupation == Occupation.Lord ⇒ _clan.OnLordAdded(this)
                        //   ⇒ Occupation 不是 Lord 的成员读档后不在 clan.Heroes 里 ⇒ 百科家族页
                        //   （EncyclopediaClanPageVM.cs:596 用 _faction.Heroes.Union(Companions)）、家族界面、
                        //   成员体检、英雄功勋建档全都看不到孩子。
                        //   生成当次看得见（CreateChild 内部 hero.Clan = clan 会进缓存）⇒ 表现成读档后才消失。
                        TrySetLordOccupation(child);
                        RenameByGender(child, culture);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 生成孩子失败（跳过）: " + ex.Message); }
                }

                try { CampaignEventDispatcher.Instance.OnClanCreated(clan, true); } catch { }

                // ⑤ 阵营跟随宗主（⚠️ 必须走原生动作，别直接赋 clan.Kingdom）
                try
                {
                    ChangeKingdomAction.ApplyByJoinToKingdom(clan, joiner, default(CampaignTime), false);
                }
                catch (Exception ex) { MeritDebug.Log(LogTag, "[AI附属] 并入宗主王国失败: " + ex.Message); }

                // ⭐⭐  维护者定：「家园放在宗主的定居点」。
                //   ⚠️ 不加这一步的后果（探针实测 12 家 × 4 人）：**全部 `活·无队伍`**，
                //      `CurrentSettlement == null && PartyBelongedTo == null` ⇒ 英雄在世界地图上**没有位置**，
                //      原生 AI 无从安置 ⇒ 永远不建队、什么都不干。
                //      这违背  维护者的原话「**作为正常的领主存在**」。
                //   玩家附庸侧一直有这一步（`VassalClanService:579/:686` 的 `SetInitialHomeSettlement`），
                //   AI 侧此前**漏了** —— 两边就差了这一行。
                try
                {
                    Settlement home = suzerain != null ? suzerain.HomeSettlement : null;
                    if (home != null)
                    {
                        clan.SetInitialHomeSettlement(home);
                        MeritDebug.Log(LogTag, string.Format("[AI附属] 家园已设为宗主的定居点：{0}（家族 {1}）",
                            home.Name != null ? home.Name.ToString() : home.StringId, clanName));
                    }
                    else
                    {
                        // ⛔ 不静默：设不上要留痕，否则以后又变成"没队伍但不知道为什么"
                        MeritDebug.Log(LogTag, string.Format(
                            "[AI附属] ★家园未设置★ 宗主 {0} 没有 HomeSettlement ⇒ 本族领主可能一直无队伍（家族 {1}）",
                            SafeName(suzerain), clanName));
                    }
                }
                catch (Exception hex)
                {
                    MeritDebug.Log(LogTag, "[AI附属] SetInitialHomeSettlement 失败: " + hex.Message);
                }

                // ② ⭐ 并入后**回查**：仍然没有王国 ⇒ 这就是上面那个 NRE 的窗口。
                //    ⇒ 显式失败 + **不登记记录**（不留半成品家族），避免它在世界地图上变成"无王国孤儿"。
                if (clan.Kingdom == null)
                {
                    string line = null;
                    try { line = joiner.Name != null ? joiner.Name.ToString() : joiner.StringId; } catch { }
                    MeritModSubModule.LogInfo(string.Format(
                        "[AI附属] ★失败★ {0} 建族后仍没有王国（宗主 {1}，目标王国={2}）⇒ 本批**不登记**该家族（避免原生 OnClanChangedKingdom 撞空王国 NRE）",
                        clanName, SafeName(suzerain), line ?? "?"));
                    // ⭐⭐  修（排查「AI 侍从家会莫名其妙出现又全家失踪」时发现）：
                    //   旧代码只 return false，**已经建出来的家族和 4 个英雄就留在世界里了** —— 正好是最危险的那种：
                    //   **无王国 + 无封地** ⇒ 原生 FactionDiscontinuationCampaignBehavior 记 28 天倒计时 ⇒
                    //   到期 DestroyClanAction.Apply ⇒ 家族覆灭 + **全体成员被 KillCharacterAction.ApplyByRemove 抹掉**
                    //   （玩家看到的正是「家族覆灭 / 成员已失踪」）。⇒ 这里必须把它自己拆干净。
                    try
                    {
                        DestroyClanAction.Apply(clan);
                        MeritDebug.LogPermanent("AI附属", string.Format(
                            "★已清理★ 半成品家族「{0}」已就地销毁（不留无王国孤儿；否则 28 天后会被原生整族抹掉）", clanName));
                    }
                    catch (Exception dex)
                    {
                        MeritDebug.LogPermanent("AI附属", string.Format(
                            "★清理失败★ 半成品家族「{0}」销毁异常：{1}（它会成为无王国孤儿，28 天后被原生抹掉）", clanName, dex.Message));
                    }
                    return false;
                }

                // ⑥ 原生 Tier 硬钳（与玩家侧同口径：≤ 3）
                try
                {
                    var field = typeof(Clan).GetField("_tier",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    // ⭐ 原生埋点：`Clan._tier` 反射硬写（与 TitularGovernor / FiefAdministration 共用同一字段）
                    MeritModNativeCrashGuard.MarkNativeStep("MeritAiVassalService 写 Clan._tier");
                    if (field != null) field.SetValue(clan, Math.Min(VassalFamilyRankService.MaxRank, 3));
                }
                catch { }

                // ⑦ 登记记录（**SuzerainClanId = AI 家族** ⇒ 玩家侧结算全部走 PlayerVassals 过滤，不会污染）
                var rec = new VassalClanRecord
                {
                    ClanId = clan.StringId,
                    SuzerainClanId = suzerain.StringId,
                    FounderHeroId = founder.StringId,
                    FounderNameSnapshot = SafeName(founder),
                    ClanNameSnapshot = clanName,
                    FamilyRank = ResolveAiFamilyRank(suzerain),
                    FamilyMerit = 0,
                    IsActive = true,
                    EnfeoffDay = (int)CampaignTime.Now.ToDays,
                    TributeRatio = 0f,          // ⚠️ AI 附属家族**不给玩家纳贡**（0 是合法值）
                };
                rec.EnsureDefaults();
                VassalClanManager.Vassals.Add(rec);

                // ⚠️ 建队兜底已退役（维护者定）：新家族交给原生自己建队；
                //    探针继续观察「仍零队」。退役依据见 `EnsureAllAiClanParties` 的注释。

                int clanRank = ResolveAiFamilyRank(suzerain);
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] 已为 {0} 生成侍从家族「{1}」：{2} 人（夫妻+2孩）｜始祖 {3}（模板 {4}｜文化 {5}｜家族等级 {6} = {7}｜宗主 Tier {8} ⇒ 低一档）｜宗主名额 {9}/{10} ⇒ 不成长、不跑每日",
                    SafeName(suzerain), clanName, FamilyMemberCount, SafeName(founder), template.StringId,
                    culture != null ? culture.StringId : "null",
                    clanRank, VassalFamilyRankService.GetRankName(clanRank), suzerain.Tier,
                    CountAiVassalsOf(suzerain), AllowanceForTier(suzerain.Tier)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritAiVassalService.TryCreateOne异常（宗主 " + SafeName(suzerain) + "）", ex);
                return false;
            }
        }

        /// <summary>
        /// 按性别重新取名（⚠️ `CreateSpecialHero` 内部是**先生名、后改性别**，不重取就会出现"男名女身"）。
        /// 走项目统一入口 `NameLibrary.GetRandomName(cultureId, isFemale)`；取不到就保留原名（绝不抛）。
        ///
        /// 🔴🔴  修（维护者在**百科页 + 人物页**实测到"名字好像被命名了两次：我们的名字 + 另一个名字"）：
        /// <code>
        /// 旧代码：
        ///   string given   = NameLibrary.GetRandomName(cid, h.IsFemale);   // ← 这里返回的**已经是「名·姓」**
        ///   string surname = NameLibrary.GetRandomName(cid, h.IsFemale);   // ← 又一个「名·姓」
        ///   fullName = given + " " + surname;                             // ⇒ 「名·姓 名·姓」= 两次命名
        /// </code>
        /// **为什么 `GetRandomName` 已经是全名**：`NameLibrary.cs:923` 走 `CombineName(pool名字, PickSurname(...))`，
        /// `CombineName` 内部拼 `名 + "·" + 姓`（且名字里已含 `·` 就不再拼）⇒ **返回的是完整姓名**。
        /// ⇒ 正确做法是**只取一次**：全名 = 库返回的完整名；`firstName`（对话/`{FIRSTNAME}` 用）= 「·」前那一段。
        ///
        /// ⚠️ 这就是"侍从名字正常、侍从家族成员名字双份"的差别来源：侍从走 `SquirePromotionService.SetHeroName`
        ///   （**玩家填的名 + 姓**），不会被同一次调用取两个完整名。
        /// ⚠️ **家族名（`X 的侍从家`）不动** —— 维护者  明确"别动，按现在就好"。
        /// </summary>
        private static void RenameByGender(Hero h, CultureObject culture)
        {
            if (h == null) return;
            try
            {
                string cid = culture != null ? culture.StringId : null;

                // ⭐ 只取一次（返回的已是「名·姓」完整姓名）
                string full = NameLibrary.GetRandomName(cid, h.IsFemale);
                if (string.IsNullOrEmpty(full)) return;      // 取不到 ⇒ 保留原生名（绝不抛）

                // 名 = 「·」之前那一段（给对话模板 `{FIRSTNAME}` 用）；没有分隔符就用完整名
                int sep = full.IndexOf('\u00B7');            // U+00B7 间隔号，与 `CombineName` 同一个字符
                string first = (sep > 0) ? full.Substring(0, sep).Trim() : full;
                if (string.IsNullOrEmpty(first)) first = full;

                h.SetName(new TaleWorlds.Localization.TextObject(full, null),
                          new TaleWorlds.Localization.TextObject(first, null));
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] 取名：{0}（全名「{1}」/ 名「{2}」，只取一次库名，不再拼两遍）",
                    SafeName(h), full, first));
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "按性别取名失败（保留原名）: " + ex.Message); }
        }
        /// <summary>
        /// 给**夫妻两人**各铺一次全技能熟练度：**每人 3000 / 21 项 / 七档 25-17-15-13-11-10-9 / 单点上限 300**。
        /// ⚠️ 算法**不在这里重写** —— 一律走 `SquirePromotionService.DistributeRandomBase`（唯一出口），
        ///   同一套"洗牌 → 每 3 项一档 → 按比例分池 → 档内逐点随机 → 单点上限"，
        ///   只是把 **技能清单（21 项）** 与 **档位比例（七档）** 当参数传进去。
        /// ⚠️ `skipExisting = false`：即使贵族兵种模板在这几项上有零星初值，也要**给足 3000**。
        /// ⭐  维护者改口径：**夫妻两人都要铺**（调用点各调一次），每人 3000、覆盖全部 21 项。
        /// </summary>
        private static void ApplyFamilySkills(Hero hero, CharacterObject template)
        {
            if (hero == null || template == null) return;
            try
            {
                Dictionary<string, int> dist = SquirePromotionService.DistributeRandomBase(
                    FamilySkillPool, template, FamilySkillCap, false, LogTag,
                    SquirePromotionService.AllSkillIdsWithNaval,
                    SquirePromotionService.SevenTierRatios);
                if (dist == null || dist.Count == 0)
                {
                    MeritDebug.Log(LogTag, "[AI附属] 全技能分配为空（模板或技能表异常）⇒ 跳过");
                    return;
                }

                int applied = 0;
                foreach (var kv in dist)
                {
                    try
                    {
                        SkillObject skill = Game.Current != null && Game.Current.ObjectManager != null
                            ? Game.Current.ObjectManager.GetObject<SkillObject>(kv.Key) : null;
                        if (skill == null || kv.Value <= 0) continue;
                        try
                        {
                            if (hero.HeroDeveloper != null) hero.HeroDeveloper.SetInitialSkillLevel(skill, kv.Value);
                            else hero.SetSkillValue(skill, kv.Value);
                        }
                        catch
                        {
                            // 兜底：HeroDeveloper 路径失败就直写（与 `SquirePromotionService` 同款回退）
                            try { hero.SetSkillValue(skill, kv.Value); } catch { }
                        }
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log(LogTag, "设九项熟练度失败（" + kv.Key + "）: " + ex.Message);
                    }
                }
                int total = 0;
                foreach (var kv in dist) total += kv.Value;
                MeritDebug.Log(LogTag, string.Format(
                    "[AI附属] {0} 全技能熟练度已铺：{1} 项 / 实分 {2}（池 {3}，单点上限 {4}，21 项·七档）",
                    SafeName(hero), applied, total, FamilySkillPool, FamilySkillCap));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(LogTag, "ApplyFamilySkills异常: " + ex.Message);
            }
        }

        private static string SafeName(Hero h)
        {
            try { if (h != null && h.Name != null) return h.Name.ToString(); } catch { }
            return "（无名）";
        }

        private static string SafeName(Clan c)
        {
            try { if (c != null && c.Name != null) return c.Name.ToString(); } catch { }
            return "（无名家族）";
        }

        /// <summary>
        /// 第 N 家的**中文序数前缀**（第 1 家不带序数）。
        /// 名额上限是 3（`AllowanceTier6`）⇒ 只需 一/二/三，超出走数字兜底（防御性，正常不会到）。
        /// </summary>
        private static string OrdinalPrefix(int ordinal)
        {
            switch (ordinal)
            {
                case 1: return "";          // 第一家：保持老名字「X的侍从家」（旧档玩家看得惯）
                case 2: return "第二";
                case 3: return "第三";
                default: return "第" + ordinal.ToString() + "";
            }
        }

        /// <summary>
        /// 生成**不撞名**的家族名：`X的侍从家` / `X的第二侍从家` / `X的第三侍从家`…
        ///
        /// ⚠️  维护者实测 + 日志铁证：同一个宗主有 2~3 个名额时，老写法 `宗主名 + 的侍从家`
        ///   **必然**让同一宗主名下出现两个一模一样的名字（日志里「瓦罗斯的侍从家」1/2 → 2/2 两次同名）。
        /// ⚠️ 第二层防御：再查一次 `Clan.All` 是否已有同名（旧档遗留、或同一宗主的历史同名家）⇒ 有就继续往后挪。
        /// </summary>
        private static string BuildUniqueClanName(Clan suzerain, int startOrdinal)
        {
            string suzerainName = SafeName(suzerain);
            int begin = startOrdinal < 1 ? 1 : startOrdinal;
            for (int ord = begin; ord <= begin + 8; ord++)
            {
                string candidate = suzerainName + "的" + OrdinalPrefix(ord) + "侍从家";
                if (!ClanNameExists(candidate)) return candidate;
                MeritModSubModule.LogInfo(string.Format(
                    "[AI附属] 家族名「{0}」已被占用 ⇒ 顺延到下一档序数", candidate));
            }
            // 兜底：实在撞满就用序数跑不掉的写法（保证函数一定返回一个名字）
            return suzerainName + "的" + begin.ToString() + "号侍从家";
        }

        /// <summary>世界里是否已有同名家族（按 `Clan.All` 逐条比，纯字符串比较，失败按"不存在"处理）</summary>
        private static bool ClanNameExists(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.Name == null) continue;
                    if (string.Equals(c.Name.ToString(), name, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
