using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using MeritMod.Retainer;

namespace MeritMod.Core
{
    /// <summary>
    /// 老兵档案（第三层：百战精锐）
    /// 独立个体存储，不与炮灰组合并
    /// 阵亡后档案不删除，标记DeathDay，永久保留履历
    /// </summary>
    [Serializable]
    public class VeteranRecord
    {
        /// <summary>
        /// 英灵殿召唤的档案来源文本。履历据此写成"自英灵殿召唤"而不是"晋升为侍从"——
        /// 召唤复用了同一套 PromoteVeteran 创建流程，默认会被记成晋升。
        /// </summary>
        public const string OriginValhallaSummon = "自英灵殿召唤";

        /// <summary>唯一实例ID（GUID）</summary>
        public string InstanceId { get; set; }

        /// <summary>兵种ID（CharacterObject.StringId）</summary>
        public string TroopId { get; set; }

        /// <summary>入伍时的游戏天数</summary>
        public int EnlistDay { get; set; }

        /// <summary>旧存档服役天数（backing field，新存档用差值计算）</summary>
        [JsonProperty("ServiceDays")]
        private int _serviceDays;

        /// <summary>服役天数：存活=当前天-EnlistDay，阵亡=DeathDay-EnlistDay；EnlistDay=0时回退旧值</summary>
        [JsonIgnore]
        public int ServiceDays
        {
            get
            {
                if (EnlistDay > 0)
                {
                    try
                    {
                        int endDay = DeathDay.HasValue ? DeathDay.Value
                            : (DismissDay.HasValue ? DismissDay.Value : MeritDataManager.GetCurrentDay());
                        return Math.Max(0, endDay - EnlistDay);
                    }
                    catch { return _serviceDays; }
                }
                return _serviceDays;
            }
            set { _serviceDays = value; }
        }

        /// <summary>入伍来源文本</summary>
        public string OriginText { get; set; }

        /// <summary>入伍（招募）所在定居点StringId，晋升为Hero时用作BornSettlement；无则本文化随机</summary>
        public string OriginSettlementId { get; set; }

        /// <summary>当前位置ID："player_party" 或定居点StringId</summary>
        public string LocationId { get; set; }

        /// <summary>历史总击杀数（唯一权威总数；分级明细见 `KillsByTier`，两者由 `AddKills` 同步维护）</summary>
        public int TotalKills { get; set; }

        /// <summary>
        /// 【分级击杀】按**击杀对象**的兵种等阶统计：索引 0 = T1 … 5 = T6。
        /// ⚠️ 与 `TotalKills` 的关系：`TotalKills` 仍是唯一权威总数，本数组是**并列明细**，
        ///   两者都只经 `AddKills(tier, n)` 更新（**绝不要把 TotalKills 改成数组求和**：
        ///   旧档 JSON 里的 `TotalKills` 会因"目标无 setter"被 Newtonsoft 静默丢弃 ⇒ 数组为 null
        ///   ⇒ 求值异常 ⇒ 被 `MeritScore` 的 catch 吞成 0 ⇒ "低战功先死/先遣散"会立刻错杀老兵）。
        /// ⚠️ 旧档读出来可能是 **null**（首次迁移在 `EnsureDefaults` 里补）。
        /// </summary>
        public int[] KillsByTier { get; set; }

        /// <summary>
        /// 分级击杀的**一次性迁移标记**：`&lt; 1` = 还没迁移过（读档时把 `TotalKills` 全计 T1）。
        /// ⚠️ 绝不靠"数组全 0"当判据 —— 那与"这兵真的没杀过人"不可区分，
        ///   而 `EnsureDefaults` **每次读档都会跑**（无版本标记），会重复补一次。
        /// </summary>
        public int TierKillsVersion { get; set; }

        /// <summary>巨大战功次数（阵斩敌将累计次数）</summary>
        public int TotalLordKills { get; set; }

        /// <summary>先登次数（攻城战我方第一个进城的普通兵；一场最多 1 人）</summary>
        public int FirstOverWallCount { get; set; }

        /// <summary>陷阵次数（单人单场击杀达到 MCM 阈值，每次记 1；**一场战斗可多人获得**）</summary>
        public int BreakFormationCount { get; set; }

        /// <summary>夺旗次数（阵斩敌方掌旗官）</summary>
        public int CaptureBannerCount { get; set; }

        /// <summary>参战总次数（无论有无击杀）</summary>
        public int BattleCount { get; set; }

        /// <summary>
        /// 【重伤次数（0.6.0 · 真实记账第一块地基）】
        /// 在战场上**被打晕**（`AgentState.Unconscious`）的累计次数。
        /// ⚠️ 与 `DeathDay` 完全分开：**打晕 = 人还活着、只是这场退场**；只有 `AgentState.Killed` 才算阵亡。
        ///    在此之前本 mod 根本区分不出"打死"和"打晕"（只能看 MapEvent 的总数），所以这个字段以前不存在。
        /// ⚠️ 老档没有这个键 ⇒ JSON 读出来就是 0，**不需要迁移**（与 `TitleKindId` 同一条纪律）。
        /// ⚠️ 目前只做**记录**：谁挨过多少下。让它影响生死（旧伤/命硬）是 P2 的事，别在 P1 里偷偷改概率。
        /// </summary>
        public int WoundCount { get; set; }

        /// <summary>最后一次被打晕的游戏天数（0 = 从未；只给界面显示"上次重伤"用）</summary>
        public int LastWoundDay { get; set; }

        /// <summary>
        /// 【旧伤次数（⭐  · 0.6.0 批·五 · P2「老兵命硬」）】
        ///
        /// 含义：**这一刀本来会死，被"命硬"救了下来**的次数（见 VeteranPlotArmor）。
        ///   ⚠️ 与 WoundCount 是两件事：WoundCount = 挨了多少次打晕（含本来就只是打晕的）——
        ///      **它才是判定生死时用的那一个**（SoldierSurvivalRules.WoundPenaltyFor：受伤越多真死概率越高）。
        ///      ScarCount 只数**"本来会死、被命硬救下"**的次数，目前**纯记录**，不参与任何衰减
        ///      （ 维护者改口径：「记录受伤次数、受伤越多越容易死」，衰减统一交给 WoundCount，避免两套打架）。
        ///   ⚠️ 只增不减（不随时间恢复）；老档没这个键 ⇒ 读出来 0，**不需要迁移**。
        /// </summary>
        public int ScarCount { get; set; }

        /// <summary>领兵击杀：作为部队领袖时部队累计击杀数（坐镇按贡献度估算，玩家参战按精确统计）</summary>
        public int LeadKills { get; set; }

        /// <summary>领兵伤亡：作为部队领袖时部队累计伤亡数</summary>
        public int LeadDeaths { get; set; }

        /// <summary>队长带队击杀：在玩家主力中担任阵型队长时，所辖小队的累计击杀数</summary>
        public int CaptainKills { get; set; }

        /// <summary>队长带队次数：在玩家主力中担任阵型队长参战的累计场数</summary>
        public int CaptainBattleCount { get; set; }

        /// <summary>已达成侍从等阶(0未任命/1见习/2熟练/3骑士)，用于检测跨阶并写等阶晋升履历；旧档读档时静默初始化为当前阶</summary>
        public int AchievedRank { get; set; }

        /// <summary>战斗履历列表</summary>
        public List<VeteranHistoryEntry> History { get; set; }

        /// <summary>阵亡日期（null=未阵亡，有值=阵亡于该天）</summary>
        public int? DeathDay { get; set; }

        /// <summary>遣散日期（null=未遣散，有值=于该天被玩家遣散/丢弃，与阵亡分开记录）</summary>
        public int? DismissDay { get; set; }

        /// <summary>晋升为侍从日期（null=未晋升，有值=已晋升为侍从）</summary>
        public int? PromotedDay { get; set; }

        /// <summary>绑定的侍从Hero.StringId（晋升后设置，用于双向绑定）</summary>
        public string BoundHeroStringId { get; set; }

        /// <summary>
        /// 【英雄功勋档案】标记：本档案属于「玩家 / 家族成员 / 同伴」而不是侍从。
        /// ⚠️ 与 `IsPromoted` 的分工：`IsPromoted` 让人**豁免全部士兵逻辑**（列表/对账/裁剪），
        ///   本标记再区分"侍从档案 vs 英雄档案" —— **等阶晋升只该作用在侍从身上**
        ///   （`CheckAllSquireRankUp` 会跳过本标记为 true 的档案，家族成员不会冒出"晋升为见习侍从"）。
        /// </summary>
        public bool IsHeroMeritArchive { get; set; }

        /// <summary>
        /// 【职位种类 id】（ 新增，战斗职位机制 P2 数据层）。
        /// 取值 = `MeritCombatRoleData.All` 里的 `Id`（`command` / `vanguard` / `bulwark` / `marksman` / `inspire`），
        /// **null / 空 = 未任命**（老档读出来就是 null，行为与以前完全一致）。
        ///
        /// ⚠️ 与 `CustomName` 的分工：**种类决定效果**（光环 buff 打哪几个属性），**名字由玩家命名**（`CustomName`），
        ///   两者互不影响 ⇒ 界面显示形如「武器工匠 · 血蹄」。
        /// ⚠️ **存档零改动**：`Veterans` 整条走 JSON 自动序列化（`MeritCampaignBehavior` → `MeritSaveCodec`），
        ///   加一个 string 字段自动跟随；只有需要给旧档补默认值时才碰 `EnsureDefaults`。
        /// </summary>
        public string TitleKindId { get; set; }

        /// <summary>玩家自定义命名（null/空=显示兵种名）</summary>
        public string CustomName { get; set; }

        /// <summary>是否已赐名（炮灰赐名后死亡保留档案，未赐名炮灰死亡直接删除）</summary>
        public bool IsNamed { get; set; }

        /// <summary>
        /// 角色名（建档时自动生成、随档保存；文化取不到就随机挑一个文化）。
        /// ⚠️ 与 CustomName 是两回事：CustomName 是玩家赐的【称号】，本字段是角色的【名】。
        /// </summary>
        public string GivenName { get; set; }

        /// <summary>
        /// 显示用的「称号 + 角色名」，两者都为空时返回 null（由界面退回兵种名）。
        /// 有称号有名字 → "称号 名字"；只有其一时只显示其一。
        /// </summary>
        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                bool hasTitle = !string.IsNullOrEmpty(CustomName);
                bool hasName = !string.IsNullOrEmpty(GivenName);
                if (hasTitle && hasName) return CustomName + " " + GivenName;
                if (hasTitle) return CustomName;
                if (hasName) return GivenName;
                return null;
            }
        }

        /// <summary>领军战斗次数：独立带队参战场数（数领兵履历条目，实时计算不存储）</summary>
        [JsonIgnore]
        public int LeadBattleCount => History?.Count(h => h.EntryType == 0 && h.IsLeadBattle) ?? 0;

        /// <summary>
        /// 巨大战功总**次数** = 斩将 + 先登 + 陷阵 + 夺旗（界面「巨大战功 N」显示的就是它）。
        /// ⚠️ 战功数值另有权重（斩将×10 / 先登×15 / 陷阵×15 / 夺旗×10，见 `MeritScore`），两者别混。
        /// </summary>
        [JsonIgnore]
        public int GreatMeritCount
            => TotalLordKills + FirstOverWallCount + BreakFormationCount + CaptureBannerCount;

        /// <summary>分级击杀战功 = T1×1 + T2×2 + … + T6×6（权重见 `MeritWeights`）。
        /// ⚠️ 手写循环：这条会被**每帧路径**间接读到（PartySizeLimit → GetSquireMerit），不要用 LINQ。</summary>
        [JsonIgnore]
        public int TierKillMerit
        {
            get
            {
                int[] a = KillsByTier;
                if (a == null)
                {
                    // 迁移前的兜底：按**旧口径** ×2 计（绝不静默归零 —— 那会让本档案被当炮灰优先清掉）
                    return TotalKills * 2;
                }
                int sum = 0;
                int n = a.Length < MeritTier.TierCount ? a.Length : MeritTier.TierCount;
                for (int i = 0; i < n; i++)
                {
                    int c = a[i];
                    if (c > 0) sum += c * (i + 1);
                }
                return sum;
            }
        }

        /// <summary>
        /// 【分级击杀的唯一写入口】同时更新总数与分级明细（tier 会被钳制到 T1..T6，不会越界）。
        /// </summary>
        public void AddKills(int nativeTier, int count)
        {
            if (count <= 0) return;
            TotalKills += count;
            try
            {
                if (KillsByTier == null)
                    KillsByTier = new int[MeritTier.TierCount];
                KillsByTier[MeritTier.ToIndex(nativeTier)] += count;
            }
            catch { /* 数组异常也不能丢总数：TotalKills 已经加上去了 */ }
        }

        /// <summary>
        /// 战功（实时计算，不存储）：
        /// 服役×5 + 分级击杀(T1×1…T6×6) + 巨大战功(斩将×10 + 先登×15 + 陷阵×15 + 夺旗×10)
        /// + 参战×5 + 领军击杀×1 + 领军战斗×3 + 队长带队×2 + 队长小队击杀×1（最后四项按维护者方案不变）
        ///
        /// ⚠️ 权重全部走 MCM（`MeritWeights`）⇒ **改权重会立刻重算全部历史档案**（本属性不落盘）。
        /// ⚠️ 本属性是死亡分配 / 遣散 / 升级 / 取回 / 纪念裁剪 / 等阶判定的**唯一排序键**，
        ///   所以下面那个 catch **不再静默**：异常一次性写进错误日志。
        /// </summary>
        [JsonIgnore]
        public int MeritScore
        {
            get
            {
                try
                {
                    MeritWeights w = MeritWeights.Current;
                    int score = ServiceDays * w.ServiceDay
                        + TierKillMerit
                        + TotalLordKills * w.LordKill
                        + FirstOverWallCount * w.FirstOverWall
                        + BreakFormationCount * w.BreakFormation
                        + CaptureBannerCount * w.CaptureBanner
                        + BattleCount * w.Battle
                        + LeadKills * w.LeadKill
                        + LeadBattleCount * w.LeadBattle
                        + CaptainBattleCount * w.CaptainBattle
                        + CaptainKills * w.CaptainKill;

                    float m = w.GlobalMultiplier;
                    if (m > 0f && m != 1f)
                        score = (int)(score * m + 0.5f);   // 手写四舍五入（C#7.3 无 Math.Clamp/Round 语义差异）

                    return score < 0 ? 0 : score;
                }
                catch (Exception ex)
                {
                    MeritWeights.ReportScoreError(ex);
                    return 0;
                }
            }
        }

        /// <summary>是否为老兵（战功>=1000）</summary>
        [JsonIgnore]
        public bool IsVeteran => MeritScore >= 1000;

        /// <summary>是否存活（既未阵亡也未遣散）</summary>
        [JsonIgnore]
        public bool IsAlive => !DeathDay.HasValue && !DismissDay.HasValue;

        /// <summary>是否已阵亡</summary>
        [JsonIgnore]
        public bool IsDead => DeathDay.HasValue;

        /// <summary>是否已遣散</summary>
        [JsonIgnore]
        public bool IsDismissed => DismissDay.HasValue;

        /// <summary>是否已晋升为侍从</summary>
        [JsonIgnore]
        public bool IsPromoted => PromotedDay.HasValue;

        // ── 制式亲兵团──
        /// <summary>当前是否为亲兵（非 Hero 士兵；解编或晋升侍从后置 false）</summary>
        public bool IsRetainer { get; set; }
        /// <summary>编为亲兵的日子（null = 从未）</summary>
        public int? RetainerDay { get; set; }
        /// <summary>编为亲兵前的原兵种 StringId（解编退回用；TroopId 仍保持原兵种）</summary>
        public string SourceTroopId { get; set; }
        /// <summary>亲兵定位：infantry / archer / cavalry / horse_archer</summary>
        public string RetainerRole { get; set; }
        /// <summary>所属小组 id（空 = 未分组；四大兵种组看 RetainerRole）</summary>
        public string RetainerGroupId { get; set; }
        /// <summary>【亲兵背景】编为亲兵时生成的背景故事段落（0.7.0 起背景提前到亲兵；晋升侍从/领主/同伴直接沿用）。</summary>
        public string RetainerBackgroundText { get; set; }
        /// <summary>【亲兵背景】背景对应的五个人格倾向等级（BgTrait 序：慈悲/勇气/荣誉/慷慨/算计）；晋升时据此写原生特质。</summary>
        public int[] RetainerBackgroundTraits { get; set; }
        /// <summary>亲兵 8 项战斗技能等级（key = SkillObject.StringId）</summary>
        public Dictionary<string, int> SkillLevels { get; set; }
        /// <summary>亲兵 8 项战斗技能累计经验（升级用）</summary>
        public Dictionary<string, float> SkillXps { get; set; }
        /// <summary>亲兵身上装备（槽位 → ItemId + Modifier + 是否锁定）</summary>
        public List<RetainerEquipSlot> RetainerEquipment { get; set; }

        public VeteranRecord()
        {
            History = new List<VeteranHistoryEntry>();
        }

        public VeteranRecord(string troopId, int enlistDay, string locationId,
            int serviceDays, string originText, string originSettlementId = null)
        {
            InstanceId = Guid.NewGuid().ToString("N");
            TroopId = troopId;
            EnlistDay = enlistDay;
            ServiceDays = serviceDays;
            OriginText = originText;
            OriginSettlementId = originSettlementId;
            LocationId = locationId;
            TotalKills = 0;
            History = new List<VeteranHistoryEntry>();
            DeathDay = null;
        }

        /// <summary>追加一条战斗履历</summary>
        public void AddHistory(VeteranHistoryEntry entry)
        {
            if (entry != null)
                History.Add(entry);
        }

        /// <summary>标记阵亡</summary>
        public void MarkDead(int day)
        {
            if (!DeathDay.HasValue)
                DeathDay = day;
        }

        /// <summary>标记遣散（与阵亡分开）</summary>
        public void MarkDismissed(int day)
        {
            if (!DismissDay.HasValue && !DeathDay.HasValue)
                DismissDay = day;
        }

        /// <summary>
        /// 记一次"在战场上被打晕"（**不是阵亡**）。返回累计次数。
        /// 由 `BattleLedger` 在结算时调用（`MeritDataManager.ProcessDeaths`）。
        /// </summary>
        public int MarkWounded(int day)
        {
            WoundCount++;
            if (day > 0) LastWoundDay = day;
            return WoundCount;
        }

        /// <summary>
        /// 记一道**旧伤**："这一刀本来会死，被命硬救下来了"。由 MeritMissionBehavior.GetAgentState
        /// 在 VeteranPlotArmor 判定为 commuted 时立刻调用（当场生效，下一次豁免就更难）。
        /// </summary>
        public int AddScar()
        {
            ScarCount++;
            return ScarCount;
        }

        /// <summary>旧存档兼容</summary>
        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(InstanceId))
                InstanceId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(OriginText))
                OriginText = "未知来源";
            if (string.IsNullOrEmpty(LocationId))
                LocationId = "player_party";
            if (History == null)
                History = new List<VeteranHistoryEntry>();
            if (ServiceDays < 0)
                ServiceDays = 0;
            if (TotalKills < 0)
                TotalKills = 0;
            if (TotalLordKills < 0)
                TotalLordKills = 0;
            if (BattleCount < 0)
                BattleCount = 0;
            if (LeadKills < 0)
                LeadKills = 0;
            if (LeadDeaths < 0)
                LeadDeaths = 0;
            if (CaptainKills < 0)
                CaptainKills = 0;
            if (CaptainBattleCount < 0)
                CaptainBattleCount = 0;
            if (AchievedRank < 0)
                AchievedRank = 0;
            if (WoundCount < 0)
                WoundCount = 0;
            if (ScarCount < 0)
                ScarCount = 0;
            if (LastWoundDay < 0)
                LastWoundDay = 0;
            if (FirstOverWallCount < 0)
                FirstOverWallCount = 0;
            if (BreakFormationCount < 0)
                BreakFormationCount = 0;
            if (CaptureBannerCount < 0)
                CaptureBannerCount = 0;

            // ── 分级击杀──
            // ⚠️ 迁移判据**不是**"数组全 0"（那与"这兵真的没杀过人"不可区分，且 `EnsureDefaults` 每次读档都跑
            //   ⇒ 会重复补）⇒ 改成**比差值**：明细比总数少多少就补多少，天然幂等、绝不重复计入。
            if (ReconcileTierKills()) TierKillsVersion = 1;
            else if (TierKillsVersion < 1) TierKillsVersion = 1;
            // CustomName可以为null，表示未命名
        }

        /// <summary>
        /// 【自愈】让分级击杀明细与 `TotalKills` 对齐：明细比总数少就**按 T1 补齐**（只补不缩）。
        ///
        /// 旧档：击杀全计 T1（保守估算，避免高估战功）。
        /// ⚠️ 任何**直接**写 `TotalKills` 的地方（例如英灵召唤时把快照值回填到档案）之后都应调一次本方法，
        ///   否则会出现"总数 47、分级之和 0"的长期不一致（且没有任何报错）。
        /// </summary>
        /// <returns>是否真的补了（供上层汇总打一行日志，避免逐条刷屏）</returns>
        public bool ReconcileTierKills()
        {
            if (KillsByTier == null || KillsByTier.Length != MeritTier.TierCount)
            {
                int[] fresh = new int[MeritTier.TierCount];
                if (KillsByTier != null)
                {
                    int n = KillsByTier.Length < MeritTier.TierCount ? KillsByTier.Length : MeritTier.TierCount;
                    for (int i = 0; i < n; i++) fresh[i] = KillsByTier[i] < 0 ? 0 : KillsByTier[i];
                }
                KillsByTier = fresh;
            }

            int sum = 0;
            for (int i = 0; i < KillsByTier.Length; i++)
            {
                if (KillsByTier[i] < 0) KillsByTier[i] = 0;
                sum += KillsByTier[i];
            }
            if (TotalKills < 0) TotalKills = 0;

            int missing = TotalKills - sum;
            if (missing <= 0) return false;
            KillsByTier[0] += missing;
            return true;
        }

        /// <summary>读档自愈：EnlistDay缺失(=0)时，先用最早履历天，再退阵亡/遣散天反推入伍天；返回是否修复</summary>
        public bool RepairEnlistDayIfMissing()
        {
            if (EnlistDay > 0) return false;
            int guess = 0;
            if (History != null)
            {
                for (int i = 0; i < History.Count; i++)
                {
                    VeteranHistoryEntry h = History[i];
                    if (h != null && h.Day > 0 && (guess == 0 || h.Day < guess)) guess = h.Day;
                }
            }
            if (guess <= 0 && DeathDay.HasValue && DeathDay.Value > 0) guess = DeathDay.Value;
            if (guess <= 0 && DismissDay.HasValue && DismissDay.Value > 0) guess = DismissDay.Value;
            if (guess <= 0) return false;
            EnlistDay = guess;
            _serviceDays = 0;
            return true;
        }

        /// <summary>保存前快照：把当前服役天数写回兜底字段，避免EnlistDay缺失时兜底值恒为0</summary>
        public void CacheServiceDays()
        {
            _serviceDays = ServiceDays;
        }
    }
}
