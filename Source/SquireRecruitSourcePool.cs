using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia.Pages;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 「侍从募兵偏好」面板右栏候选池的**真实可招募来源**口径（第二版，）。
    ///
    /// **第一版（旧口径，已旁置）= 「与百科『部队』页一致的正规军」**：把全大陆所有
    ///   `Occupation == Soldier` 且过百科判定的兵种都列出来 ⇒ 实测 284 个，但其中**没有一个**是
    ///   民兵 / 守卫 / 剧情阴谋 / 竞技大赛对手 / DLC 海军 / 雇佣兵家族树这类**永远招不到**的兵。
    ///
    /// **第二版（本类）= 「本世界权贵志愿兵池里真能拿到的东西」**，逐条依据：
    ///   ① **唯一源头**：`RecruitmentCampaignBehavior.UpdateVolunteersOfNotablesInSettlement`
    ///      （v1.4 反编译 215-289 行，v1.3 逐行零差异）是**唯一**写 `Hero.VolunteerTypes` 的地方，
    ///      写进去的值只有两种：`VolunteerModel.GetBasicVolunteer(notable)`（= 种子）与
    ///      `UpgradeTargets[随机]`（= 池内就地升阶）⇒ **池里所有兵种 = 种子 ∪ 种子的后代**。
    ///   ② **种子**：`DefaultVolunteerModel.GetBasicVolunteer`（同文件 111-118 行）：
    ///        `sellerHero.IsRuralNotable && sellerHero.CurrentSettlement.Village.Bound.IsCastle
    ///             ? Culture.EliteBasicTroop : Culture.BasicTroop`
    ///      ⚠️ 两支**都会真的走到**（本项目实测纠正）：`Village.Bound` 是 `Settlement`，**绑到城堡的村庄
    ///      `Bound.IsCastle == true`**（`Village.cs:86-98`；`TradeBound` 的实现 107-111 行明确区分
    ///      「Bound 是镇 / Bound 是堡」），原图 274 个村庄里 **132 个绑在城堡上** ⇒ 这些村的
    ///      `RuralNotable`（`Hero.IsRuralNotable` = `Occupation == RuralNotable`，`Hero.cs:346`）
    ///      给的是 `EliteBasicTroop`。所以 **两个种子都要收**，这不是「防 mod 的冗余」。
    ///   ③ **枚举入口**（全 public、零反射）：`Settlement.All`（`Settlement.cs:483`）
    ///      → `s.IsVillage || s.IsTown`（只有这两类有权贵；城堡不产生权贵）
    ///      → `s.Notables`（`Settlement.cs:267`，`CollectNotablesToCache` 只装 `IsNotable`）
    ///      → `notable.CanHaveRecruits && notable.IsAlive`
    ///      → `notable.VolunteerTypes[0..length-1]`（定长 `CharacterObject[]`，可能短于 6，**必须判 Length**）。
    ///   ⚠️ **刻意不调** `VolunteerModel.MaximumIndexHeroCanRecruitFromHero`：它内部有 `GetRelation` /
    ///      `IsAtWarWith` / 多次 `GetPerkValue`，每权贵一次 × 全图 688 个权贵 = 明确指出的成本陷阱；
    ///      而**池的键集（有哪些兵）与关系无关**（写入值只由数据决定），标了反而误导玩家
    ///      （同一个兵在 A 权贵那里能拿、B 权贵那里不能拿，标哪个？）。
    ///   ⚠️ **范围 = 全世界全部定居点**（`Settlement.All`）。`Campaign.Current.AllVillages` /
    ///      `AllTowns` 是 **`internal`，用不了**（`Campaign.cs:550/552/554`）。
    ///   ⚠️ **文化分组继续零硬编码**：文化集合从**兵种自身** `CharacterObject.Culture` 归并，代码里不出现
    ///      任何文化 id / 名字字面量；组间排序沿用旧口径的三级 tie-breaker（本文化第一 → 文化本地化名 → CultureId）。
    ///
    /// **环检测（R1 风险，本类必须自带）**：`UpgradeTargets` 的方向是「低 → 高」，`MeritDataManager.FindTopTierTrees`
    ///   （`MeritDataManager.cs:94-107`）沿它递归**没有 visited、没有深度上限**，一旦数据里出现 A→B→A
    ///   （mod 加长兵种树 / 手改 XML / 多 mod 交叉引用）就会无限递归，而 `.NET` 的 `StackOverflowException`
    ///   **不可捕获**、进程直接消失（CTD 不进托管异常路径）。本类：
    ///     ① 建图期直接丢掉**自环**（A→A）；
    ///     ② 展开用**迭代版显式 `Stack` + `visited`**（抄 `SquirePromotionService.ComputeTroopTier:691-709`
    ///        的 `visiting` 手法，但闭包语义下用「全局已访问」而不是「路径级」——闭包只需要每个节点展开一次，
    ///        既是正确的环保护也避免重复展开；另外单独维护 `onPath` 把**回边**数出来，只作日志诊断）；
    ///     ③ 图缓存只按 `Campaign.Current.UniqueGameId` 重建（一局之内 mod 数据不会变）。
    ///   ⚠️ `MeritDataManager.GetTreeIds` 的语义（叶子集合、`ids[0]` 当稳定键）**本类一行不改**（阶段 2 依赖它）。
    ///
    /// **缓存**：
    ///   · 图（`childrenOf` + 种子可达闭包）：进程静态，键 = `UniqueGameId`，只有换档才重建。
    ///   · 池快照：进程静态，键 = `UniqueGameId + 游戏日 + 玩家家族 id`，另外由
    ///     `InvalidateSnapshot()` 在**每次打开面板**时丢掉 —— 玩家招募（把槽位置 null）不触发任何
    ///     `CampaignEvent`、日号也不变，纯日号缓存会让「招光某村的兵后重开面板，N 处没变」（验收点 6 会挂）。
    ///     同一面板存活期间的折叠 / 展开仍然命中缓存，不重复遍历。
    ///
    /// **与阶段 2 的关系（天然兼容，零改动）**：阶段 2 的「同树折算」两侧走的都是
    ///   `MeritDataManager.GetTreeIds`（= 沿 `UpgradeTargets` 到叶子），本类的候选集 ⊆ 池 ∪ 池的后代，
    ///   同一条升级链上的兵叶子集合必然相交 ⇒ 自动算同一棵树。反过来本类还**顺带修掉一个现存死路**：
    ///   旧口径允许玩家选 `conspiracy_*` 这类永远不在任何池里的兵，它的树键 = 自己 ⇒
    ///   `SquirePartyBrain.TryResolvePrefTree` 对它永远 false ⇒ 侍从在村里一粒兵都不招；新口径从根上不放它进来。
    /// </summary>
    internal static class SquireRecruitSourcePool
    {
        /// <summary>右栏的一行兵种</summary>
        public sealed class Candidate
        {
            public string Id;
            public string Name;
            public int Tier;
            public string Detail;                        // 「可招 · 档位 2 · 3 处」/「升级 · 档位 5」/「无来源 · 档位 5」
            public string CultureId;
            public string CultureName;
            public bool IsDirectlyRecruitable;            // 此刻真的躺在某个权贵的池里
            public bool IsReachableFromPool;              // 不在池里，但池里某个兵沿升级链能长到它
            public int SourceSlots;                       // 出现在几个池槽（同一权贵的 6 格分开算）
            public int SourceSettlements;                 // 出现在几个定居点（同一村多格只算 1 个）
            public bool InReachableGraph;                 // 在「种子可达闭包」里（仅「显示全部」模式有意义）
        }

        /// <summary>
        /// 右栏的一个文化组。**文化来自兵种自身**（每个 `CharacterObject.Culture`），不是硬编码表 ——
        /// 手上真有可达兵种的文化才会出现在结果里。
        /// </summary>
        public sealed class TroopGroup
        {
            public string CultureId;                            // CultureObject.StringId：只作标识 / 排序 tie-breaker
            public string CultureName;                          // CultureObject.Name（本地化名），取不到回退 StringId
            public List<Candidate> Troops = new List<Candidate>();
        }

        /// <summary>一次构建的原始计数（那一行汇总日志用；也给顶部口径文字用）</summary>
        public sealed class Stats
        {
            public int SettlementsAll;              // Settlement.All 总数（含匪巢 / 城堡）
            public int SettlementsSource;           // 其中村庄 + 城镇（= 真有权贵的）
            public int Notables;                    // 通过 CanHaveRecruits && IsAlive 的权贵数
            public int NonNullSlots;                // 这些权贵池里的非空槽位数
            public int PoolTroops;                  // 池内出现的不同兵种数
            public int PoolDescendants;             // 池 ∪ 池后代的规模（未过滤）
            public int CandidateTotal;              // 最终候选兵种数
            public int DirectCount;                 // 其中「可招」
            public int UpgradeOnlyCount;            // 其中「只能升级」
            public int GroupCount;                  // 文化组数
            public int SeedCount;                   // 种子兵种数（各文化 BasicTroop + EliteBasicTroop 去重）
            public int SeedCultureCount;            // 有 basic/elite 的文化数
            public int ReachableCount;              // 种子可达闭包规模
            public int SkippedNotSoldier;           // 排除：非正规军（NPC / 村民 / 匪帮 …）
            public int SkippedMercenary;            // 排除：雇佣兵（维护者既定要求）
            public int SkippedNotTrackable;         // 排除：项目统一入口判不可追踪
            public int BackEdges;                   // 展开时命中的回边数（>0 ⇒ 数据里有环，已被 visited 挡住）
            public int SelfLoopEdges;               // 建图时直接丢掉的自环数
        }

        /// <summary>一次候选池构建的全部结果</summary>
        public sealed class Pool
        {
            public List<TroopGroup> Groups = new List<TroopGroup>();
            public string OwnCultureId = "";
            public string OwnCultureName = "";
            public int Total;
            /// <summary>当前模式下真正的候选 id 集合（含「显示全部」模式额外并入的部分）</summary>
            public HashSet<string> CandidateIds = new HashSet<string>(StringComparer.Ordinal);
            /// <summary>
            /// **真实来源** id 集合（池 ∪ 池的后代，且过正规军 / 可追踪过滤）——**与口径开关无关**。
            /// 左栏「当前世界无来源」提示用它判定：哪怕玩家切到「显示全部」，
            /// 「这个兵其实招不到」这件事也不会因此变成能招到。
            /// </summary>
            public HashSet<string> RealSourceIds = new HashSet<string>(StringComparer.Ordinal);
            public Stats Stats = new Stats();
        }

        // ════════════════════════════════════════════════════════════════
        // 缓存
        // ════════════════════════════════════════════════════════════════

        private sealed class GraphCache
        {
            public string CampaignKey = "";
            public Dictionary<string, CharacterObject> Objects = new Dictionary<string, CharacterObject>(StringComparer.Ordinal);
            public Dictionary<string, string[]> ChildrenOf = new Dictionary<string, string[]>(StringComparer.Ordinal);
            public HashSet<string> ReachableFromSeeds = new HashSet<string>(StringComparer.Ordinal);
            public int SeedCount;
            public int SeedCultureCount;
            public int SelfLoopEdges;
            public int BackEdges;
        }

        private sealed class SnapshotCache
        {
            public string Key = "";
            public HashSet<string> PoolIds = new HashSet<string>(StringComparer.Ordinal);
            public Dictionary<string, int> SlotCount = new Dictionary<string, int>(StringComparer.Ordinal);
            public Dictionary<string, int> SettlementCount = new Dictionary<string, int>(StringComparer.Ordinal);
            public int SettlementsAll;
            public int SettlementsSource;
            public int Notables;
            public int NonNullSlots;
        }

        private static GraphCache _graph;
        private static SnapshotCache _snapshot;

        /// <summary>
        /// 丢弃池快照。**每次打开面板调一次**（`SquireRecruitPrefPanelVM` 构造函数里）。
        /// 理由见类文档「缓存」一节：玩家招走一格兵既不改日号、也不触发任何 `CampaignEvent`，
        /// 纯日号缓存会让面板显示过期来源（验收点 6）。同一面板存活期间的折叠 / 展开仍命中缓存。
        /// </summary>
        public static void InvalidateSnapshot()
        {
            _snapshot = null;
        }

        // ════════════════════════════════════════════════════════════════
        // 对外入口
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 构建右栏候选池。`includeAll == false` = **真实来源**口径（默认）；
        /// `includeAll == true` = **显示全部**（额外并入「种子可达闭包」与「旧百科口径的正规军」，
        /// 让玩家能看到招不到的兵，由右栏顶部那个复用组头的开关行切换）。
        /// **组内排序**：档位升序 → 名字 → id。
        /// **组间顺序**：该侍从所属文化排第一，其余按文化本地化名（CompareOrdinal），同名再用 CultureId 兜底。
        /// </summary>
        public static Pool Build(SquireInfo info, bool includeAll, out Stats stats)
        {
            var pool = new Pool();
            stats = pool.Stats;
            try
            {
                string campaignKey = SafeCampaignKey();
                CultureObject own = GetSquireCulture(info);
                pool.OwnCultureId = own != null ? (own.StringId ?? "") : "";
                pool.OwnCultureName = SafeCultureName(own);

                GraphCache graph = EnsureGraph(campaignKey);
                bool snapshotRebuilt;
                SnapshotCache snap = EnsureSnapshot(campaignKey, out snapshotRebuilt);

                stats.SettlementsAll = snap.SettlementsAll;
                stats.SettlementsSource = snap.SettlementsSource;
                stats.Notables = snap.Notables;
                stats.NonNullSlots = snap.NonNullSlots;
                stats.PoolTroops = snap.PoolIds.Count;
                stats.SeedCount = graph.SeedCount;
                stats.SeedCultureCount = graph.SeedCultureCount;
                stats.ReachableCount = graph.ReachableFromSeeds.Count;
                stats.SelfLoopEdges = graph.SelfLoopEdges;
                stats.BackEdges = graph.BackEdges;

                // ── 池 ∪ 池的后代（带环检测）──
                int backEdges = 0;
                var fromPool = new HashSet<string>(StringComparer.Ordinal);
                CollectDescendants(ToStringArray(snap.PoolIds), graph.ChildrenOf, fromPool, out backEdges);
                stats.BackEdges = graph.BackEdges + backEdges;
                stats.PoolDescendants = fromPool.Count;

                // ── 真实来源（= 默认口径；左栏「当前世界无来源」提示也用它）──
                var real = new HashSet<string>(StringComparer.Ordinal);
                foreach (string id in fromPool) CountExclusion(graph, id, stats);
                foreach (string id in fromPool) if (IsSoldierTrackable(graph, id)) real.Add(id);
                pool.RealSourceIds = real;

                // ── 本次要列的候选 ──
                var cand = new HashSet<string>(real, StringComparer.Ordinal);
                if (includeAll)
                {
                    // 「显示全部」= 真实来源 ∪ 种子可达闭包里的正规军 ∪ 旧百科口径的正规军
                    foreach (string id in graph.ReachableFromSeeds)
                        if (IsSoldierTrackable(graph, id)) cand.Add(id);

                    DefaultEncyclopediaUnitPage page = CreateEncyclopediaUnitPage();
                    foreach (KeyValuePair<string, CharacterObject> kv in graph.Objects)
                    {
                        if (kv.Value == null) continue;
                        if (!PassesEncyclopediaRule(page, kv.Value)) continue;
                        if (IsSoldierTrackable(graph, kv.Key)) cand.Add(kv.Key);
                    }
                }
                pool.CandidateIds = cand;

                // ── 分组（文化来自兵种自身，零硬编码）──
                var groupsById = new Dictionary<string, TroopGroup>(StringComparer.Ordinal);
                foreach (string id in cand)
                {
                    CharacterObject t;
                    if (!graph.Objects.TryGetValue(id, out t) || t == null) continue;

                    CultureObject tc = SafeCulture(t);
                    if (tc == null || string.IsNullOrEmpty(tc.StringId)) continue;

                    int slots = 0, settlements = 0;
                    snap.SlotCount.TryGetValue(id, out slots);
                    snap.SettlementCount.TryGetValue(id, out settlements);

                    bool direct = snap.PoolIds.Contains(id);
                    bool reachable = !direct && fromPool.Contains(id);

                    // 文案：可招 / 升级可达 / 只在「显示全部」里出现的无来源兵
                    string detail;
                    if (direct)
                        detail = string.Format("可招 · 档位 {0} · {1} 处", SafeTier(t), settlements);
                    else if (reachable)
                        detail = string.Format("升级 · 档位 {0}", SafeTier(t));
                    else
                        detail = string.Format("无来源 · 档位 {0}", SafeTier(t));

                    TroopGroup group;
                    if (!groupsById.TryGetValue(tc.StringId, out group))
                    {
                        group = new TroopGroup { CultureId = tc.StringId, CultureName = SafeCultureName(tc) };
                        groupsById.Add(tc.StringId, group);
                    }

                    group.Troops.Add(new Candidate
                    {
                        Id = id,
                        Name = SafeTroopName(t, id),
                        Tier = SafeTier(t),
                        Detail = detail,
                        CultureId = tc.StringId,
                        CultureName = group.CultureName,
                        IsDirectlyRecruitable = direct,
                        IsReachableFromPool = reachable,
                        SourceSlots = slots,
                        SourceSettlements = settlements,
                        InReachableGraph = graph.ReachableFromSeeds.Contains(id)
                    });
                }
                pool.Groups.AddRange(groupsById.Values);

                // 组内：档位升序 → 名字 → Id（末位兜底，保证顺序稳定可复现）
                // 同档同名的「可招」排在「升级可达」前面 —— 玩家先看到现在就能拿的
                for (int i = 0; i < pool.Groups.Count; i++)
                {
                    List<Candidate> troops = pool.Groups[i].Troops;
                    troops.Sort(delegate (Candidate a, Candidate b)
                    {
                        if (a.IsDirectlyRecruitable != b.IsDirectlyRecruitable) return a.IsDirectlyRecruitable ? -1 : 1;
                        if (a.Tier != b.Tier) return a.Tier.CompareTo(b.Tier);
                        int byName = string.CompareOrdinal(a.Name, b.Name);
                        if (byName != 0) return byName;
                        return string.CompareOrdinal(a.Id, b.Id);
                    });
                    for (int k = 0; k < troops.Count; k++)
                    {
                        if (troops[k].IsDirectlyRecruitable) stats.DirectCount++;
                        else if (troops[k].IsReachableFromPool) stats.UpgradeOnlyCount++;
                    }
                    pool.Total += troops.Count;
                }

                // 组间：本文化第一 → 其余按文化本地化名 → CultureId 兜底（不依赖字典的偶然遍历顺序）
                pool.Groups.Sort(delegate (TroopGroup a, TroopGroup b)
                {
                    bool aOwn = a.CultureId == pool.OwnCultureId;
                    bool bOwn = b.CultureId == pool.OwnCultureId;
                    if (aOwn != bOwn) return aOwn ? -1 : 1;
                    int byName = string.CompareOrdinal(a.CultureName, b.CultureName);
                    if (byName != 0) return byName;
                    return string.CompareOrdinal(a.CultureId, b.CultureId);
                });

                stats.CandidateTotal = pool.Total;
                stats.GroupCount = pool.Groups.Count;

                // 开面板才跑一次，打一行汇总即可（**不逐兵种打日志**；折叠 / 展开也刻意不打，那是高频交互）。
                // 只有**真的重读了一遍世界**（= 开面板 / 跨天）才打，改权重触发的 Refresh 不再重复刷。
                if (snapshotRebuilt) LogSummary(pool, includeAll);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitSourcePool.Build异常", ex);
            }
            return pool;
        }

        /// <summary>该侍从所属文化的中文名（取不到返回空串，调用方负责兜底）</summary>
        public static string GetCultureName(SquireInfo info)
        {
            try
            {
                CultureObject c = GetSquireCulture(info);
                if (c != null && c.Name != null) return c.Name.ToString();
            }
            catch { }
            return "";
        }

        // ════════════════════════════════════════════════════════════════
        // 图：childrenOf + 种子可达闭包
        // ════════════════════════════════════════════════════════════════

        private static GraphCache EnsureGraph(string campaignKey)
        {
            GraphCache cached = _graph;
            if (cached != null && cached.CampaignKey == campaignKey) return cached;

            var g = new GraphCache();
            g.CampaignKey = campaignKey;
            try
            {
                // ── 沿 UpgradeTargets 建「向下」图 ──
                var all = Campaign.Current != null && Campaign.Current.ObjectManager != null
                    ? Campaign.Current.ObjectManager.GetObjectTypeList<CharacterObject>()
                    : null;
                var childList = new Dictionary<string, List<string>>(StringComparer.Ordinal);

                if (all != null)
                {
                    foreach (CharacterObject t in all)
                    {
                        if (t == null) continue;
                        string id = SafeId(t);
                        if (string.IsNullOrEmpty(id)) continue;
                        if (!g.Objects.ContainsKey(id)) g.Objects.Add(id, t);   // 同 id 多条时先见优先

                        CharacterObject[] ups = SafeUpgrades(t);
                        if (ups == null || ups.Length == 0) continue;

                        List<string> kids;
                        if (!childList.TryGetValue(id, out kids)) { kids = new List<string>(); childList[id] = kids; }
                        for (int i = 0; i < ups.Length; i++)
                        {
                            string kidId = ups[i] != null ? SafeId(ups[i]) : null;
                            if (string.IsNullOrEmpty(kidId)) continue;
                            if (kidId == id) { g.SelfLoopEdges++; continue; }        // ← 自环：建图期直接丢
                            if (!kids.Contains(kidId)) kids.Add(kidId);
                        }
                    }
                }

                foreach (KeyValuePair<string, List<string>> kv in childList)
                    g.ChildrenOf[kv.Key] = kv.Value.ToArray();

                // ── 种子 = 每个文化的 BasicTroop + EliteBasicTroop ──
                // ⚠️ 文化列表**不硬编码**：直接问对象管理器要，mod 加文化 / DLC 加文化都自动跟上。
                //    （本项对 nord 特别关键：NavalDLC 的 `XSLT/NavalDLC_SandBoxCore_SPCultures.xslt`
                //      在加载期把 nord 文化的 basic_troop 改成 `nord_youngling`、elite 改成 `nord_ungmann`，
                //      所以运行时 `Culture.BasicTroop` 拿到的就是诺德自家的兵 —— 不需要任何 nord 特例。）
                var seeds = new List<string>();
                var cultures = Campaign.Current != null && Campaign.Current.ObjectManager != null
                    ? Campaign.Current.ObjectManager.GetObjectTypeList<CultureObject>()
                    : null;
                if (cultures != null)
                {
                    foreach (CultureObject c in cultures)
                    {
                        if (c == null) continue;
                        string b = SafeId(c.BasicTroop);
                        string e = SafeId(c.EliteBasicTroop);
                        if (string.IsNullOrEmpty(b) && string.IsNullOrEmpty(e)) continue;
                        g.SeedCultureCount++;
                        AddSeed(seeds, b);
                        AddSeed(seeds, e);
                    }
                }
                // 取不到文化时**不硬造兜底**：种子为空 ⇒ 闭包为空，但「池 ∪ 池的后代」这条主路径照常工作，
                // 面板退化成纯真实来源口径（功能不残废）。汇总日志里的「种子 0」就是提示。
                g.SeedCount = seeds.Count;

                int backEdges = 0;
                CollectDescendants(seeds.ToArray(), g.ChildrenOf, g.ReachableFromSeeds, out backEdges);
                g.BackEdges = backEdges;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitSourcePool.EnsureGraph异常", ex);
            }

            _graph = g;
            return g;
        }

        private static void AddSeed(List<string> seeds, string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (seeds.Contains(id)) return;
            seeds.Add(id);
        }

        /// <summary>
        /// 迭代式「向下收集全部后代（含自身）」，**带环检测**。
        /// 手法来源：`SquirePromotionService.ComputeTroopTier`（`Source\SquirePromotionService.cs:691-709`）
        /// 的 `visiting` 集合思路；这里为了彻底避免深链把线程栈打爆，改成**显式 `Stack` 的迭代版**：
        ///   · `result` 既是「闭包成员」也是「已展开过」的标记 ⇒ 每个节点只展开一次（闭包语义下这就是正确的环保护）；
        ///   · `onPath` 单独维护「当前这条 DFS 路径」，用于**数回边**（只作日志诊断，不参与剪枝）；
        ///   · 自环（A→A）在建图期已被丢弃，这里不会看到。
        /// `StackOverflowException` 在 .NET 里**不可捕获**（进程直接消失），所以这里绝不用递归。
        /// </summary>
        private static void CollectDescendants(string[] roots, Dictionary<string, string[]> childrenOf,
            HashSet<string> result, out int backEdges)
        {
            backEdges = 0;
            if (roots == null || roots.Length == 0 || childrenOf == null) return;

            var onPath = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<WalkFrame>();

            for (int r = 0; r < roots.Length; r++)
            {
                string root = roots[r];
                if (string.IsNullOrEmpty(root)) continue;
                if (!result.Add(root)) continue;                 // 已被别的种子展开过

                onPath.Add(root);
                stack.Push(new WalkFrame(root, 0));

                while (stack.Count > 0)
                {
                    WalkFrame frame = stack.Pop();

                    string[] kids;
                    if (string.IsNullOrEmpty(frame.Id) || !childrenOf.TryGetValue(frame.Id, out kids) || kids == null || kids.Length == 0)
                    {
                        onPath.Remove(frame.Id);
                        continue;
                    }

                    bool descended = false;
                    for (int k = frame.Next; k < kids.Length; k++)
                    {
                        string kid = kids[k];
                        if (string.IsNullOrEmpty(kid)) continue;
                        if (onPath.Contains(kid)) { backEdges++; continue; }   // ← 回边：真环，已挡住
                        if (!result.Add(kid)) continue;                        // 已展开过（DAG 共享节点）

                        frame.Next = k + 1;
                        stack.Push(frame);                                     // 记住进度，回来继续这个节点的兄弟
                        onPath.Add(kid);
                        stack.Push(new WalkFrame(kid, 0));
                        descended = true;
                        break;
                    }

                    if (!descended) onPath.Remove(frame.Id);                   // 该节点子树走完，离开路径
                }
            }
        }

        private struct WalkFrame
        {
            public string Id;
            public int Next;
            public WalkFrame(string id, int next) { Id = id; Next = next; }
        }

        // ════════════════════════════════════════════════════════════════
        // 池快照：遍历全世界权贵的 VolunteerTypes
        // ════════════════════════════════════════════════════════════════

        private static SnapshotCache EnsureSnapshot(string campaignKey, out bool rebuilt)
        {
            string key = string.Format("{0}|{1}|{2}", campaignKey, SafeDay(), SafeClanId());
            SnapshotCache cached = _snapshot;
            if (cached != null && cached.Key == key) { rebuilt = false; return cached; }

            rebuilt = true;                 // 只有「真的重读了一遍世界」才值得打汇总日志
            var snap = new SnapshotCache();
            snap.Key = key;
            try
            {
                var all = Settlement.All;
                if (all != null)
                {
                    var settlementTroops = new HashSet<string>(StringComparer.Ordinal);

                    foreach (Settlement s in all)
                    {
                        if (s == null) continue;
                        snap.SettlementsAll++;

                        bool isVillage = false, isTown = false;
                        try { isVillage = s.IsVillage; isTown = s.IsTown; } catch { }
                        if (!isVillage && !isTown) continue;          // 城堡 / 匪巢 / 藏身处：不产生权贵
                        snap.SettlementsSource++;

                        var notables = s.Notables;
                        if (notables == null) continue;

                        settlementTroops.Clear();                     // 「几个定居点有」按定居点去重
                        foreach (Hero nb in notables)
                        {
                            if (nb == null) continue;

                            bool ok = false;
                            try { ok = nb.IsAlive && nb.CanHaveRecruits; } catch { ok = false; }
                            if (!ok) continue;
                            snap.Notables++;

                            CharacterObject[] arr = SafeVolunteers(nb);
                            if (arr == null) continue;

                            // ⚠️ 全程判 Length：原生 `VolunteerTypes` 是定长 6，但老档 / mod 可能更短
                            //    （项目 `SquirePartyBrain.cs:895/961` 已经写了 `i < ...Length`，照做）
                            for (int i = 0; i < arr.Length; i++)
                            {
                                CharacterObject t = arr[i];
                                if (t == null) continue;              // 空槽是常态（玩家招走 / 概率未命中）
                                string id = SafeId(t);
                                if (string.IsNullOrEmpty(id)) continue;

                                snap.NonNullSlots++;
                                int c;
                                if (snap.SlotCount.TryGetValue(id, out c)) snap.SlotCount[id] = c + 1;
                                else snap.SlotCount[id] = 1;

                                snap.PoolIds.Add(id);
                                settlementTroops.Add(id);
                            }
                        }

                        foreach (string id in settlementTroops)
                        {
                            int c;
                            if (snap.SettlementCount.TryGetValue(id, out c)) snap.SettlementCount[id] = c + 1;
                            else snap.SettlementCount[id] = 1;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitSourcePool.EnsureSnapshot异常", ex);
            }

            _snapshot = snap;
            return snap;
        }

        // ════════════════════════════════════════════════════════════════
        // 过滤 / 判定
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 候选门槛：**只认 `Occupation.Soldier`**（雇佣兵是维护者既定要求排除的，单独计数）
        /// ∩ 项目统一入口 `MeritDataManager.IsTrackableTroop`（排除英雄 / 部队面板不可转移 / 剧情临时兵）。
        /// </summary>
        private static bool IsSoldierTrackable(GraphCache graph, string id)
        {
            CharacterObject t;
            if (graph == null || !graph.Objects.TryGetValue(id, out t) || t == null) return false;
            bool mercenary;
            if (!IsRegularArmyTroop(t, out mercenary)) return false;
            return MeritDataManager.IsTrackableTroop(t);
        }

        /// <summary>只数排除原因（口径诊断用），判定逻辑与 <see cref="IsSoldierTrackable"/> 完全一致</summary>
        private static void CountExclusion(GraphCache graph, string id, Stats stats)
        {
            if (stats == null) return;
            CharacterObject t;
            if (graph == null || !graph.Objects.TryGetValue(id, out t) || t == null) return;
            bool mercenary;
            if (!IsRegularArmyTroop(t, out mercenary))
            {
                if (mercenary) stats.SkippedMercenary++;
                else stats.SkippedNotSoldier++;
                return;
            }
            if (!MeritDataManager.IsTrackableTroop(t)) stats.SkippedNotTrackable++;
        }

        /// <summary>
        /// 「正规军」判定：**只认 `Occupation.Soldier`**。
        /// 旧口径的百科白名单里 Mercenary / Bandit / Gangster / CaravanGuard / Villager 全部排除
        /// （雇佣兵计数单独给日志用）。
        /// </summary>
        private static bool IsRegularArmyTroop(CharacterObject t, out bool isMercenary)
        {
            isMercenary = false;
            try
            {
                Occupation o = t.Occupation;
                if (o == Occupation.Mercenary) { isMercenary = true; return false; }
                return o == Occupation.Soldier;
            }
            catch { return false; }
        }

        /// <summary>
        /// 造一个百科「部队」页实例，**只用于「显示全部」模式下复用它的 `IsValidEncyclopediaItem`**
        /// （= 旧口径）。刻意不缓存实例（跨存档会残留旧 Culture 引用）；构造失败返回 null，
        /// 调用方自动回退到等价手写条件。
        /// </summary>
        private static DefaultEncyclopediaUnitPage CreateEncyclopediaUnitPage()
        {
            try { return new DefaultEncyclopediaUnitPage(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitSourcePool 构造百科部队页异常（将回退等价条件）", ex);
                return null;
            }
        }

        private static bool PassesEncyclopediaRule(DefaultEncyclopediaUnitPage page, CharacterObject t)
        {
            if (page != null)
            {
                try { return page.IsValidEncyclopediaItem(t); }
                catch { }
            }
            return MatchesEncyclopediaRule(t);
        }

        /// <summary>
        /// 与百科 `DefaultEncyclopediaUnitPage.IsValidEncyclopediaItem` **逐条等价**的兜底实现
        /// （口径来源：v1.4 反编译 186-201 行 / v1.3 同名文件 184-199 行，两版逐字一致）。
        /// </summary>
        private static bool MatchesEncyclopediaRule(CharacterObject t)
        {
            try
            {
                if (t == null) return false;
                if (t.IsTemplate) return false;                 // 百科条件①：模板兵
                if (t.HiddenInEncyclopedia) return false;       // 百科条件②：百科隐藏的剧情 / 特殊兵
                if (t.HeroObject != null) return false;         // 百科条件③：英雄

                Occupation o = t.Occupation;                    // 百科条件④：职业白名单
                if (o == Occupation.Soldier || o == Occupation.Mercenary || o == Occupation.Bandit
                    || o == Occupation.Gangster || o == Occupation.CaravanGuard) return true;
                if (o == Occupation.Villager) return t.UpgradeTargets != null && t.UpgradeTargets.Length != 0;
                return false;
            }
            catch { return false; }
        }

        // ════════════════════════════════════════════════════════════════
        // 日志 / 安全取值
        // ════════════════════════════════════════════════════════════════

        /// <summary>
        /// 一行汇总（**开面板才跑一次**，不逐兵种打；折叠 / 展开不打）。
        /// 七项：定居点 / 权贵 / 非空槽 / 池兵种 / 可达后代 / 各文化分布 / 各类排除计数。
        /// </summary>
        private static void LogSummary(Pool pool, bool includeAll)
        {
            try
            {
                var summary = new System.Text.StringBuilder();
                for (int i = 0; i < pool.Groups.Count; i++)
                {
                    if (i > 0) summary.Append('/');
                    summary.Append(pool.Groups[i].CultureName).Append(pool.Groups[i].Troops.Count);
                }

                Stats s = pool.Stats;
                MeritDebug.Log("募兵", string.Format(
                    "[募兵] 可招募来源池（{0}）：定居点 {1}/{2} · 权贵 {3} · 非空槽 {4} · 池兵种 {5} · 池后代 {6} · 候选 {7}（可招 {8} / 升级 {9}）· 文化 {10}（{11}）· 种子 {12}/{13} 文化 · 可达 {14} · 排除 非正规军 {15} / 雇佣兵 {16} / 不可追踪 {17} · 环 回边 {18} 自环 {19}",
                    includeAll ? "显示全部" : "真实来源",
                    s.SettlementsSource, s.SettlementsAll, s.Notables, s.NonNullSlots,
                    s.PoolTroops, s.PoolDescendants, s.CandidateTotal, s.DirectCount, s.UpgradeOnlyCount,
                    s.GroupCount, summary.ToString(),
                    s.SeedCount, s.SeedCultureCount, s.ReachableCount,
                    s.SkippedNotSoldier, s.SkippedMercenary, s.SkippedNotTrackable,
                    s.BackEdges, s.SelfLoopEdges));
            }
            catch { }
        }

        private static string[] ToStringArray(HashSet<string> set)
        {
            if (set == null || set.Count == 0) return new string[0];
            var arr = new string[set.Count];
            set.CopyTo(arr);
            return arr;
        }

        private static string SafeCampaignKey()
        {
            try
            {
                if (Campaign.Current != null && !string.IsNullOrEmpty(Campaign.Current.UniqueGameId))
                    return Campaign.Current.UniqueGameId;
            }
            catch { }
            return "no_campaign";
        }

        private static int SafeDay()
        {
            try { return (int)CampaignTime.Now.ToDays; }
            catch { return -1; }
        }

        private static string SafeClanId()
        {
            try
            {
                Clan c = Clan.PlayerClan;
                if (c != null && !string.IsNullOrEmpty(c.StringId)) return c.StringId;
            }
            catch { }
            return "";
        }

        private static string SafeId(CharacterObject t)
        {
            try { return t != null ? t.StringId : null; }
            catch { return null; }
        }

        private static CharacterObject[] SafeUpgrades(CharacterObject t)
        {
            try { return t.UpgradeTargets; }
            catch { return null; }
        }

        private static CharacterObject[] SafeVolunteers(Hero h)
        {
            try { return h.VolunteerTypes; }
            catch { return null; }
        }

        private static CultureObject SafeCulture(CharacterObject t)
        {
            try { return t.Culture; }
            catch { return null; }
        }

        private static int SafeTier(CharacterObject t)
        {
            try { return t.Tier; }
            catch { return 1; }
        }

        private static string SafeTroopName(CharacterObject t, string fallbackId)
        {
            try
            {
                if (t != null && t.Name != null)
                {
                    string n = t.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            return fallbackId;
        }

        /// <summary>
        /// 文化的显示名：**优先 `CultureObject.Name`（游戏已本地化的那个）**，取不到才回退 `StringId`。
        /// 绝不硬编码任何文化 id / 名字 —— 文化集合本身就是从兵种数据归并出来的（见类文档）。
        /// </summary>
        private static string SafeCultureName(CultureObject c)
        {
            try
            {
                if (c != null && c.Name != null)
                {
                    string n = c.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            catch { }
            try { return c != null ? (c.StringId ?? "") : ""; }
            catch { return ""; }
        }

        private static CultureObject GetSquireCulture(SquireInfo info)
        {
            try
            {
                Hero h = info != null ? info.GetHero() : null;
                if (h == null) return null;
                return h.Culture;
            }
            catch { return null; }
        }
    }
}
