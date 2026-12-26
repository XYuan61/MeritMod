using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【附庸家族】—— 由受封的**见习骑士**（三级侍从）建立的独立 Clan，宗主 = 玩家家族。
    /// 数据本体在 `VassalClanRecord`（本文件底部），**不进 `Merit_Ver` 载荷**，走独立存档键
    /// （照 `MeritHallManager.SaveKey` / `SquireManager.SaveToStrings` 的既有模式）。
    ///
    /// ⚠️ 设计依据：`附庸家族系统_最终策划设定.md` §1.3（数据结构）+ §2（分封流程）。
    /// ⚠️ **本版（MVP 第一阶段）只做"能封出去 + 能存读 + 能看到"**；纳贡 / 继承 / 叛乱属后续阶段。
    /// </summary>
    [Serializable]
    public class VassalClanRecord
    {
        /// <summary>附庸家族的 `Clan.StringId`（**主键**；家族对象丢了 ⇒ 本条作废）</summary>
        public string ClanId { get; set; }

        /// <summary>宗主家族（= 玩家家族 `Clan.PlayerClan.StringId`）</summary>
        public string SuzerainClanId { get; set; }

        /// <summary>始祖（原见习骑士）的 `Hero.StringId`（⚠️ 他改身份后 id 会变 ⇒ 由身份转换的引用同步兜住）</summary>
        public string FounderHeroId { get; set; }

        /// <summary>骑士领所在村庄 `Settlement.StringId`（**村庄归属不变**，只是"绑在家族身上"）</summary>
        public string EstateVillageId { get; set; }

        /// <summary>纳贡比例（默认 0.1；MVP 阶段只记录不结算）</summary>
        public float TributeRatio { get; set; } = 0.1f;

        /// <summary>是否有效（家族灭亡 / 被玩家撤销 ⇒ false）</summary>
        public bool IsActive { get; set; } = true;

        /// <summary>受封日（游戏天数）</summary>
        public int EnfeoffDay { get; set; }

        /// <summary>家族名快照（Clan 对象在时以它为准；用于家族丢失时的展示与日志）</summary>
        public string ClanNameSnapshot { get; set; }

        /// <summary>始祖名快照（同上，日志/面板用，免得每次去解 Hero）</summary>
        public string FounderNameSnapshot { get; set; }

        /// <summary>家族战功（= 成员个人战功之和；每日重算且**只增不减**）</summary>
        public int FamilyMerit { get; set; }

        // ── 以下 4 项  加（闭环第二轮：家族等级 / 纳贡）──

        /// <summary>家族等级（**我们自建**的 1~5：村贵族家 / 骑士家 / 男爵家 / 伯爵家 / 公爵家，阈值见 `VassalFamilyRankService`）</summary>
        public int FamilyRank { get; set; } = 1;

        /// <summary>上次纳贡结算的游戏天数（0 = 还没纳过）</summary>
        public int LastTributeDay { get; set; } = 0;

        /// <summary>连续"财政困难"未纳贡的天数（策划 §8.2：连续 7 天 ⇒ 关系 −5；本版只累计与提示）</summary>
        public int TributeArrearsDays { get; set; } = 0;

        /// <summary>累计纳贡（受封至今交给玩家的总额）</summary>
        public long TotalTribute { get; set; } = 0;

        /// <summary>
        /// 【维系费欠款天数】 加：**无封地**的附庸由玩家每日支付维系费（按家族等级），
        /// 玩家付不起时累加这里（⚠️ **不掉关系、不影响家族与行为**，维护者定案：欠着 + 他抱怨两句）。
        /// ⚠️ 新增字段 ⇒ 旧档 JSON 里没有该键 ⇒ 反序列化取默认值 0，**天然兼容、不需要迁移**。
        /// </summary>
        public int MaintenanceArrearsDays { get; set; } = 0;

        /// <summary>
        /// 【领地级封授】（计划书 T7）加：传奇骑士受封的**城镇 / 城堡** `Settlement.StringId` 列表。
        /// ⚠️ 与骑士领（村庄级）**范式不同**：领地被**真的转移主权**（`ChangeOwnerOfSettlementAction.ApplyByGift`），
        ///   所以**必须落档**才知道该剥夺谁；而村庄骑士领**归属不变**、只绑在家族身上（`EstateVillageId`）。
        /// ⚠️ 新增字段 ⇒ 旧档 JSON 里没有该键 ⇒ 反序列化得 null ⇒ `EnsureDefaults()` 补空表（天然兼容、无需迁移）。
        /// </summary>
        public List<string> DomainSettlementIds { get; set; } = new List<string>();

        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(ClanNameSnapshot)) ClanNameSnapshot = "（未命名家族）";
            if (string.IsNullOrEmpty(FounderNameSnapshot)) FounderNameSnapshot = "（未知始祖）";
            // ⚠️ 0 是**合法值**（= 维护者不想纳贡）⇒ 只有非法区间才兜底回默认，别把 0 改成 0.1
            if (TributeRatio < 0f || TributeRatio > 0.3f) TributeRatio = 0.1f;   // 策划 §8.2：0% ~ 30%
            if (FamilyRank < 1) FamilyRank = 1;
            if (FamilyRank > VassalFamilyRankService.MaxRank) FamilyRank = VassalFamilyRankService.MaxRank;
            // ⚠️ 旧档没有领地字段 ⇒ 补空表（别给 null，后面到处要遍历）
            if (DomainSettlementIds == null) DomainSettlementIds = new List<string>();
        }
    }

    /// <summary>
    /// 【骑士领】—— 附庸家族在**某个村庄**上建立的私人设施，功能对标荣军院（经济 + 驻军），
    /// 但上限更低（驻军 50/100/150、产业槽 2 级起 1 个 / 3 级 2 个）。
    ///
    /// ⚠️⚠️ **村庄归属不变**（ 维护者定）：只把村庄**绑在家族身上**（观感上是分封），
    ///   **绝不调用** `ChangeOwnerOfSettlementAction` —— 那是原生 `Clan.CreateCompanionToLordClan`
    ///   的最后一步（`Clan.cs:1352`），会把整村主权送出去，与"村庄行政上仍属原城镇/城堡"的设计冲突。
    /// </summary>
    [Serializable]
    public class KnightEstateRecord
    {
        /// <summary>所在村庄 `Settlement.StringId`（**主键**）</summary>
        public string VillageId { get; set; }

        /// <summary>归属附庸家族 `Clan.StringId`</summary>
        public string VassalClanId { get; set; }

        /// <summary>骑士领名称（默认「XX家族领」，玩家可在受封时改，限 8 字）</summary>
        public string DisplayName { get; set; }

        /// <summary>等级 1~3（受封时为 1）</summary>
        public int Level { get; set; } = 1;

        /// <summary>建立日（游戏天数）</summary>
        public int BuiltDay { get; set; }

        /// <summary>上次升级日</summary>
        public int LastUpgradeDay { get; set; }

        /// <summary>已建产业（MVP 阶段留空，第二阶段才用）</summary>
        public List<string> BuiltIndustries { get; set; } = new List<string>();

        // ── 以下 4 项  加（骑士领 MVP 第二步：1 级实质 + 收入）──

        /// <summary>
        /// 驻军上限（1/2/3 级 = 50 / 100 / 150，策划 §3.1）。
        /// ⚠️ 本轮**只做上限与显示**：真正的驻军部队（建军/军饷/粮草/参战/存档）下一轮做 ⇒ 现在没有兵。
        /// 由 `EnsureDefaults()` 按 `Level` 自动补/跟（旧档没有这个字段 ⇒ 反序列化得 0 ⇒ 这里补齐）。
        /// </summary>
        public int GarrisonLimit { get; set; } = 0;

        /// <summary>最近一次日结算的游戏天数（0 = 还没结算过；出问题时看它就知道"今天结没结"）</summary>
        public int LastIncomeDay { get; set; } = 0;

        /// <summary>最近一次日结算的入账金额（面板显示"昨日入账"用；与金库余额是两回事）</summary>
        public int DailyIncomeSnapshot { get; set; } = 0;

        /// <summary>受封至今累计入账（只增，用于面板/后续纳贡对账）</summary>
        public long TotalIncome { get; set; } = 0;

        public void EnsureDefaults()
        {
            if (Level < 1) Level = 1;
            if (Level > 3) Level = 3;
            if (BuiltIndustries == null) BuiltIndustries = new List<string>();
            if (string.IsNullOrEmpty(DisplayName)) DisplayName = "骑士领";
            // 驻军上限永远跟等级走（等级一变、或旧档缺字段 ⇒ 这里一次补齐）
            int expectedLimit = GetGarrisonLimitForLevel(Level);
            if (GarrisonLimit != expectedLimit) GarrisonLimit = expectedLimit;
        }

        /// <summary>骑士领驻军上限（策划 §3.1：1 级 50 / 2 级 100 / 3 级 150）—— **唯一出口**，别在别处另写一份</summary>
        public static int GetGarrisonLimitForLevel(int level)
        {
            if (level <= 1) return 50;
            if (level == 2) return 100;
            return 150;
        }
    }

    /// <summary>
    /// 附庸家族 / 骑士领的**唯一管理出口**（列表、存读、查询、读档自愈都在这里；别的文件不许自己存一份）。
    ///
    /// 【存档契约】（照 `SquireManager` / `MeritHallManager` 的既有做法，**不改 `Merit_Ver`**）
    ///   · 存：每条记录一个 JSON 字符串 ⇒ `List<string>` ⇒ `ds.SyncData("<独立键>", ref list)`；
    ///     ⚠️ **必须逐条**：原生存档器对**单个字符串**有 32767 字节上限（`WriteShort`），
    ///     整表塞成一个 JSON 迟早会超（内部经验记录 §一）。
    ///   · 读：独立键在旧档里不存在 ⇒ `SyncData` 回填 `null` ⇒ 按空列表处理 ⇒ **天然向后兼容**。
    ///   · 坏条跳过、不连累全档（与 `SquireManager.LoadFromStrings` 同款）。
    ///   · 读档后 `ValidateAndHeal()`：家族 / 村庄 / 英雄任一不存在 ⇒ 记录作废并打日志（绝不静默留脏数据）。
    /// </summary>
    public static class VassalClanManager
    {
        /// <summary>附庸家族记录的存档键（独立键，不进 `Merit_Ver` 载荷）</summary>
        public const string SaveKeyVassals = "Merit_VassalClans";

        /// <summary>骑士领记录的存档键</summary>
        public const string SaveKeyEstates = "Merit_KnightEstates";

        /// <summary>附庸家族列表（**全量**：玩家派系 + AI 派系的附属家族都在这里，用 `SuzerainClanId` 区分）</summary>
        public static List<VassalClanRecord> Vassals { get; private set; } = new List<VassalClanRecord>();

        /// <summary>
        /// **老档补家族旗**：遍历全部附庸 / AI 附属家族，凡 `_banner == null` 的就补一张。
        ///
        /// ⚠️ 为什么需要： 之前生成的 **AI 附属家族**都没建旗（`Clan.CreateClan` 不建），
        ///   百科家族页的纹章、大地图部队的旗全是空白；玩家分封的附庸家族一直有旗，不受影响。
        /// ⚠️ 判据用 `ClanOriginalBanner`（= `_banner`），⛔ 不用 `Banner` —— 后者对统治家族返回王国的旗。
        /// ⚠️ 只读现有记录、**不改任何记录字段**，所以旧档读进来跑一遍是安全的（幂等）。
        /// </summary>
        public static int EnsureAllVassalBanners()
        {
            int fixedCount = 0;
            try
            {
                List<VassalClanRecord> list = Vassals;
                if (list == null || list.Count == 0) return 0;

                foreach (VassalClanRecord rec in new List<VassalClanRecord>(list))
                {
                    try
                    {
                        if (rec == null || !rec.IsActive) continue;
                        Clan clan = ResolveClan(rec.ClanId);
                        if (clan == null || clan.IsEliminated) continue;
                        if (clan.ClanOriginalBanner != null) continue;      // 已经有自己的旗

                        IFaction colorSource = null;
                        try { colorSource = clan.MapFaction ?? clan.Kingdom; } catch { }
                        TaleWorlds.Core.Banner flag = VassalClanService.BuildClanBanner(clan.Culture, colorSource, LogTag);
                        if (flag == null) continue;

                        clan.Banner = flag;
                        fixedCount++;
                        MeritDebug.Log(LogTag, string.Format("[附庸] 老档补家族旗：{0}", rec.ClanNameSnapshot ?? rec.ClanId));

                        try
                        {
                            foreach (var wpc in clan.WarPartyComponents)
                            {
                                if (wpc != null && wpc.Party != null) wpc.Party.SetVisualAsDirty();
                            }
                        }
                        catch { }
                    }
                    catch (Exception iex)
                    {
                        MeritDebug.Log(LogTag, "[附庸] 老档补旗单家异常（跳过）: " + iex.Message);
                    }
                }

                if (fixedCount > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[附庸] 老档家族旗补齐：{0} 家在本次读档补上了自己的旗（之前百科 / 地图上是空白）", fixedCount));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.EnsureAllVassalBanners异常", ex);
            }
            return fixedCount;
        }

        /// <summary>
        /// 该记录是否**归玩家派系管**（宗主 = 玩家家族）。
        /// ⚠️⚠️ **（T6）新增**：从这一版起 `Vassals` 里会同时装**AI 领主的附属家族**（规范 §七）
        ///   ⇒ 凡是"**按我的附庸结算/展示**"的地方（日结算 / 纳贡 / 维系费 / 家族界面 / 彩礼系数 / 家族财务）
        ///   **一律走 `PlayerVassals`**，⛔ 直接遍历 `Vassals` 会把 AI 家族也算进去。
        /// </summary>
        public static bool IsPlayerSuzerain(VassalClanRecord rec)
        {
            if (rec == null || !rec.IsActive) return false;
            try
            {
                Clan pc = Clan.PlayerClan;
                if (pc == null) return false;
                return rec.SuzerainClanId == pc.StringId;
            }
            catch { return false; }
        }

        /// <summary>
        /// ⭐ **玩家自己的附庸家族**（唯一出口，现算过滤、不缓存）。
        /// ⇒ 玩家侧的日结算 / 界面 / 系数**只准用它**；`Vassals` 只给"跨派系聚合"（如 `MeritFactionService`）用。
        /// </summary>
        public static List<VassalClanRecord> PlayerVassals
        {
            get
            {
                var list = new List<VassalClanRecord>();
                try
                {
                    if (Vassals == null) return list;
                    for (int i = 0; i < Vassals.Count; i++)
                    {
                        VassalClanRecord rec = Vassals[i];
                        if (IsPlayerSuzerain(rec)) list.Add(rec);
                    }
                }
                catch { }
                return list;
            }
        }

        /// <summary>骑士领列表（一个家族一个，键是村庄 id）</summary>
        public static List<KnightEstateRecord> Estates { get; private set; } = new List<KnightEstateRecord>();

        /// <summary>日志标签（搜 `[附庸]` 可看全过程）</summary>
        public const string LogTag = "附庸";

        // ══════════════════════ 存 / 读 ══════════════════════

        public static List<string> SaveVassalsToStrings()
        {
            try
            {
                return Vassals.Select(v => JsonConvert.SerializeObject(v, Formatting.None)).ToList();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.SaveVassalsToStrings异常", ex);
                return new List<string>();
            }
        }

        public static List<string> SaveEstatesToStrings()
        {
            try
            {
                return Estates.Select(e => JsonConvert.SerializeObject(e, Formatting.None)).ToList();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.SaveEstatesToStrings异常", ex);
                return new List<string>();
            }
        }

        public static void LoadVassalsFromStrings(List<string> strings)
        {
            Vassals = new List<VassalClanRecord>();
            int bad = 0, dupClan = 0, dupDomain = 0;
            var seenClan = new HashSet<string>(StringComparer.Ordinal);
            if (strings != null)
            {
                foreach (string s in strings)
                {
                    try
                    {
                        var rec = JsonConvert.DeserializeObject<VassalClanRecord>(s);
                        if (rec != null && !string.IsNullOrEmpty(rec.ClanId))
                        {
                            rec.EnsureDefaults();
                            // 同一家族的多个域记录去重（保第一条顺序，只留唯一 id）
                            var distinctDomains = rec.DomainSettlementIds
                                .Where(x => !string.IsNullOrEmpty(x))
                                .Distinct(StringComparer.Ordinal)
                                .ToList();
                            if (distinctDomains.Count != rec.DomainSettlementIds.Count) dupDomain++;
                            rec.DomainSettlementIds = distinctDomains;

                            // ⭐ 一户一地：同一 ClanId 只保第一条（载入期只做去重，不在这里删/改实际家族）
                            if (!seenClan.Add(rec.ClanId))
                            {
                                dupClan++;
                                MeritDebug.LogPermanent(LogTag, string.Format(
                                    "★附庸记录重复★ ClanId={0}（{1}）⇒ 保第一条，跳过后续",
                                    rec.ClanId, rec.ClanNameSnapshot ?? "（无家族名）"));
                                continue;
                            }
                            Vassals.Add(rec);
                        }
                        else bad++;
                    }
                    catch { bad++; }
                }
            }
            MeritDebug.Log(LogTag, string.Format(
                "内嵌附庸家族加载：{0} 个（坏条跳过 {1}｜重复家族跳过 {2}｜域记录去重 {3}）",
                Vassals.Count, bad, dupClan, dupDomain));
        }

        public static void LoadEstatesFromStrings(List<string> strings)
        {
            Estates = new List<KnightEstateRecord>();
            int bad = 0, dupClan = 0, dupVillage = 0;
            var seenClan = new HashSet<string>(StringComparer.Ordinal);
            var seenVillage = new HashSet<string>(StringComparer.Ordinal);
            if (strings != null)
            {
                foreach (string s in strings)
                {
                    try
                    {
                        var rec = JsonConvert.DeserializeObject<KnightEstateRecord>(s);
                        if (rec != null && !string.IsNullOrEmpty(rec.VillageId) && !string.IsNullOrEmpty(rec.VassalClanId))
                        {
                            rec.EnsureDefaults();
                            // ⭐ 一户一地：一村只保第一条、一家族也只保第一条
                            if (!seenVillage.Add(rec.VillageId))
                            {
                                dupVillage++;
                                MeritDebug.LogPermanent(LogTag, string.Format(
                                    "★骑士领重复村★ VillageId={0} ⇒ 保第一条，跳过后续", rec.VillageId));
                                continue;
                            }
                            if (!seenClan.Add(rec.VassalClanId))
                            {
                                dupClan++;
                                MeritDebug.LogPermanent(LogTag, string.Format(
                                    "★骑士领重复家族★ ClanId={0} ⇒ 一户一地，保第一条，跳过后续", rec.VassalClanId));
                                continue;
                            }
                            Estates.Add(rec);
                        }
                        else bad++;
                    }
                    catch { bad++; }
                }
            }
            MeritDebug.Log(LogTag, string.Format(
                "内嵌骑士领加载：{0} 个（坏条跳过 {1}｜重复村跳过 {2}｜重复家族跳过 {3}）",
                Estates.Count, bad, dupVillage, dupClan));
        }

        /// <summary>开新战役时清空（照 `MeritHallManager` 的做法，必须挂到 `OnNewGame`）</summary>
        public static void Clear()
        {
            Vassals = new List<VassalClanRecord>();
            Estates = new List<KnightEstateRecord>();
            MeritDebug.Log(LogTag, "已清空（新战役）");
        }

        // ══════════════════════ 查询 ══════════════════════

        public static VassalClanRecord FindByClanId(string clanId)
        {
            if (string.IsNullOrEmpty(clanId)) return null;
            return Vassals.FirstOrDefault(v => v != null && v.ClanId == clanId);
        }

        public static VassalClanRecord FindByFounder(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return null;
            return Vassals.FirstOrDefault(v => v != null && v.FounderHeroId == heroId);
        }

        /// <summary>这个家族是不是我们的附庸家族（做别的逻辑的门控时用这一处）</summary>
        public static bool IsVassalClan(Clan clan)
        {
            if (clan == null) return false;
            var rec = FindByClanId(clan.StringId);
            return rec != null && rec.IsActive;
        }

        /// <summary>这个英雄所在的家族是不是附庸家族（含非始祖成员）</summary>
        public static VassalClanRecord FindByHero(Hero hero)
        {
            try
            {
                if (hero == null || hero.Clan == null) return null;
                return FindByClanId(hero.Clan.StringId);
            }
            catch { return null; }
        }

        public static KnightEstateRecord FindEstateByVillage(string villageId)
        {
            if (string.IsNullOrEmpty(villageId)) return null;
            return Estates.FirstOrDefault(e => e != null && e.VillageId == villageId);
        }

        public static KnightEstateRecord FindEstateByClan(string clanId)
        {
            if (string.IsNullOrEmpty(clanId)) return null;
            return Estates.FirstOrDefault(e => e != null && e.VassalClanId == clanId);
        }

        /// <summary>该家族名下是否有**村庄骑士领**（`Estates` 是村这一侧的记录源）。</summary>
        public static bool HasVillageEstate(VassalClanRecord rec)
        {
            if (rec == null) return false;
            return FindEstateByClan(rec.ClanId) != null;
        }

        /// <summary>该家族名下的**城镇/城堡**封地数（去重；`DomainSettlementIds` 是域这一侧的记录源）。</summary>
        public static int CountDomains(VassalClanRecord rec)
        {
            if (rec == null || rec.DomainSettlementIds == null) return 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rec.DomainSettlementIds.Count; i++)
            {
                string id = rec.DomainSettlementIds[i];
                if (!string.IsNullOrEmpty(id)) seen.Add(id);
            }
            return seen.Count;
        }

        /// <summary>**一户一地**的唯一计数出口：村庄 1 + 城镇/城堡（去重）0..N。</summary>
        public static int CountFiefsByClan(VassalClanRecord rec)
        {
            if (rec == null) return 0;
            int n = HasVillageEstate(rec) ? 1 : 0;
            return n + CountDomains(rec);
        }

        /// <summary>**一户一地**的唯一布尔出口：村 **或** 城/堡，任意一处即 true。</summary>
        public static bool HasAnyFief(VassalClanRecord rec)
        {
            return CountFiefsByClan(rec) > 0;
        }

        /// <summary>
        /// **「这个附庸家族现在没有任何封地」的唯一判据**（村 + 城镇/城堡合计）。
        ///
        /// 调用点（**全部走这里，别在任何一侧另写一份** —— 同一概念两处判据 = 口径分裂）：
        /// · `VassalEstateDailyService.SettleMaintenanceForLandlessVassals` —— 无地 ⇒ 玩家付维系费；
        /// · `VassalClanService.TryGrantEstate` —— **执行前兜底**（有地就不能再安排）；
        /// · `VassalLordDialogBehavior.CanRegrantEstate` —— 附庸对话里「安排新封地」入口的显示条件。
        ///
        /// ⚠️ 判据本体 = `Estates`（村）+ `DomainSettlementIds`（城/堡）两张记录表；⛔ 别在任何一侧另写一份。
        /// </summary>
        public static bool IsLandless(VassalClanRecord rec)
        {
            return !HasAnyFief(rec);
        }

        /// <summary>有效的**玩家**附庸家族数（"家族等级×2"上限判断、分封入口、日结算都用它）。
        /// ⚠️ **必须过滤 `IsPlayerSuzerain`**：AI 附属家族（`MeritAiVassalService` 造的）也登记在同一份 `Vassals` 里，
        ///    它们的 `SuzerainClanId` 是各个 AI 家族。不过滤就会把 AI 的家族算进**玩家**名额 ——
        ///    真机证据：`附庸家族已达上限（23/10）`，玩家家族等级 5（上限 10）而名下其实**一家都没有**，
        ///    23 家全是 AI 附属 ⇒ 玩家一个侍从都封不了，而且 AI 越多越封不了。
        /// ⛔ 别把这里改回"数全部"：要总数用 `CountActiveAll()`。</summary>
        public static int CountActive()
        {
            return Vassals.Count(v => IsPlayerSuzerain(v) && ResolveClan(v.ClanId) != null);
        }

        /// <summary>有效的附庸家族总数（**玩家 + AI 附属**）—— 只给"加载/体检"这类要看全量的日志与统计用。</summary>
        public static int CountActiveAll()
        {
            return Vassals.Count(v => v != null && v.IsActive && ResolveClan(v.ClanId) != null);
        }

        /// <summary>
        /// 身份转换（改 `Hero.StringId`）时的引用同步 —— 由 `HeroIdentitySwapService.SyncReferences`
        /// 的**第 ⑥ 项**调用。返回改动处数。
        ///
        /// ⚠️ 为什么必须有这一项：始祖受封后**仍可能被"我想让你换个身份"改掉 id**
        ///   （分封后他是 `knight_` 前缀 = 我们体系身份 ⇒ `CanSwap` 放行）⇒ 不同步这里，
        ///   `VassalEstateDailyService` 的日结算就会"找不到始祖"⇒ **骑士领一分钱都进不去**。
        /// </summary>
        public static int SyncFounderHeroId(string oldId, string newId)
        {
            if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) || oldId == newId) return 0;
            int changed = 0;
            try
            {
                foreach (VassalClanRecord v in Vassals)
                {
                    if (v != null && v.FounderHeroId == oldId)
                    {
                        v.FounderHeroId = newId;
                        changed++;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步附庸始祖 id 异常: " + ex.Message); }
            return changed;
        }

        /// <summary>残留体检用：是否还有记录指向这个旧 id（供身份转换的 AuditResidual 调用）</summary>
        public static bool HasFounderReference(string heroId)
        {
            if (string.IsNullOrEmpty(heroId)) return false;
            try
            {
                foreach (VassalClanRecord v in Vassals)
                {
                    if (v != null && v.FounderHeroId == heroId) return true;
                }
            }
            catch { }
            return false;
        }

        // ══════════════════════ 解析（拿回原生对象） ══════════════════════

        public static Clan ResolveClan(string clanId)
        {
            try
            {
                if (string.IsNullOrEmpty(clanId)) return null;
                return Clan.All.FirstOrDefault(c => c != null && c.StringId == clanId);
            }
            catch { return null; }
        }

        public static Settlement ResolveVillage(string villageId)
        {
            try
            {
                if (string.IsNullOrEmpty(villageId)) return null;
                return Settlement.Find(villageId);
            }
            catch { return null; }
        }

        public static Hero ResolveHero(string heroId)
        {
            try
            {
                if (string.IsNullOrEmpty(heroId)) return null;
                return Hero.FindFirst(h => h != null && h.StringId == heroId);
            }
            catch { return null; }
        }

        // ══════════════════════ 读档自愈 ══════════════════════

        /// <summary>
        /// 【读档体检（⭐  从 `SyncData` 挪到这里，并加上"逐家人数体检"）】
        ///
        /// ⚠️⚠️ **为什么必须从 `SyncData` 挪走**：`SyncData` 是在**读档过程当中**执行的
        ///   （`IDataStore` 一边反序列化一边回调）—— 那一刻 `Clan.All` 有没有装完，**没有任何保证**。
        ///   一旦没装完，`ResolveClan` 就会返回 null ⇒ 把活着的家族**误判成"不存在"** ⇒ 记录作废 ⇒
        ///   名额空出 ⇒ 当天又长一批新的 ⇒ 表现成"**每次读档名字都不一样**"，而家族其实活得好好的。
        ///   ⇒ 现在判定统一放在 `OnGameLoaded`（读档真正结束、对象图完整）里做。
        ///
        /// ⚠️ **为什么要加"人数体检"**：原生的
        ///   `KillCharacterAction.cs:137 → DestroyClanAction.ApplyByClanLeaderDeath`
        ///   会在**领袖死亡**时销毁整族（并且**完全不看这个家族有没有王国**），销毁时还会
        ///   `foreach (Hero x in clan.Heroes) KillCharacterAction.ApplyByRemove(x)` ⇒ 全家成员一起"失踪"。
        ///   只查"家族在不在"**根本区分不出**"家族被抹掉"和"领袖先死、家族随后被销毁"这两种情况
        ///   ⇒ 这里把**领袖是否活着 / 成员几个人 / 是否已灭 / 王国是谁 / 封地几块**一起打出来。
        ///
        /// 日志纪律：正常的一律走**调试级**（一行/家）；异常（已灭 / 领袖死 / 成员空）走**永久级** `★成员体检异常★`。
        /// </summary>
        public static void AuditAfterLoad()
        {
            try
            {
                // ① 老判定：家族 / 村庄不存在 ⇒ 记录作废（只标记不删，打永久级日志）
                ValidateAndHeal();

                // ①.5 存量空壳清扫：老档里"已经退役、但 Clan 还挂在王国名单上"的家族。
                //   ⚠️ 为什么必须单独扫：`RetireClan` 开头有幂等早退（`!IsActive && estate == null` ⇒ return），
                //     已经退过的记录再也走不到新逻辑 ⇒ 只改 `RetireClan` 修不好维护者当前存档里的空壳。
                //   ⚠️ 判据用 `IsLeaderlessShell`（无活领袖 + 无封地）收窄，不误伤 `TryEnfeoff` 回滚那批
                //     `IsActive=false` 但领袖还活着的半成品。整段幂等：摘过的 `Kingdom == null` 直接跳过。
                int swept = 0;
                var sweepSnapshot = new List<VassalClanRecord>(Vassals);
                foreach (VassalClanRecord v0 in sweepSnapshot)
                {
                    if (v0 == null || v0.IsActive) continue;
                    try
                    {
                        Clan shell = ResolveClan(v0.ClanId);
                        if (shell == null) continue;
                        string sweepNote;
                        if (!DetachFromKingdom(shell, out sweepNote)) continue;
                        swept++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★空壳清扫★ {0}（{1}）：记录早已作废，但家族仍在王国名单上{2}",
                            v0.ClanNameSnapshot ?? v0.ClanId, v0.ClanId, sweepNote ?? ""));
                    }
                    catch (Exception sex) { MeritModSubModule.LogError("附庸：读档空壳清扫异常", sex); }
                }
                if (swept > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[读档体检] 空壳清扫：{0} 家已退役家族的王国残留已摘除（王国界面重开后干净）", swept));
                }

                // ② 新判定：逐家人数体检
                int checkedCount = 0, leaderDead = 0, noHero = 0, eliminated = 0, noSuzerain = 0;
                foreach (var v in Vassals)
                {
                    if (v == null || !v.IsActive) continue;
                    Clan clan = ResolveClan(v.ClanId);
                    if (clan == null) continue;      // 上一步已作废并打过永久级日志

                    Hero leader = null;
                    int heroes = 0, fiefs = 0;
                    bool elim = false;
                    string kingdom = "(无)";
                    try { leader = clan.Leader; } catch { }
                    try { heroes = clan.Heroes != null ? clan.Heroes.Count : 0; } catch { }
                    try { fiefs = clan.Settlements != null ? clan.Settlements.Count : 0; } catch { }
                    try { if (clan.Kingdom != null) kingdom = clan.Kingdom.Name != null ? clan.Kingdom.Name.ToString() : clan.Kingdom.StringId; } catch { }
                    try { elim = clan.IsEliminated; } catch { }

                    bool isAi = !IsPlayerSuzerain(v);
                    string suzerainName = "";
                    if (isAi)
                    {
                        Clan suz = ResolveClan(v.SuzerainClanId);
                        if (suz != null) suzerainName = "｜宗主=" + SafeHeroOrClanName(suz.Leader, suz.StringId);
                        else noSuzerain++;
                    }

                    bool leaderAlive = leader != null && leader.IsAlive;

                    // ⭐  诊断探针（维护者报「家族里面的人读档就消失了」，实测今天 6 局**每局**都报成员 0 人）。
                    //   📌 **实测结论（19:43:39 那一局，探针读数）**：`领袖Clan==本族(关系在,疑cache或读档时机)`
                    //   ⇒ **人根本没丢**，`Hero.Clan` 关系是好的；是 `clan.Heroes` 这个**缓存**在读档期还没重建。
                    //   （`Clan.Heroes` 是 `MBReadOnlyList<Hero>` 的缓存字段，`Clan.Leader` 却是单独字段
                    //     ⇒ 所以才会出现"领袖有值、Heroes 为 0"这种自相矛盾的读数。）
                    string clanDiag = "";
                    if (heroes <= 0)
                    {
                        try
                        {
                            if (leader == null) clanDiag = "｜诊断=领袖为null";
                            else if (leader.Clan == null) clanDiag = "｜诊断=领袖Clan为null(关系丢失)";
                            else if (leader.Clan.StringId != clan.StringId) clanDiag = "｜诊断=领袖Clan≠本族(实际=" + leader.Clan.StringId + ")";
                            else clanDiag = "｜诊断=领袖Clan==本族(关系在,疑cache或读档时机)";
                        }
                        catch (Exception dex) { clanDiag = "｜诊断异常=" + dex.Message; }
                    }

                    // ⭐⭐  **修误报**（诊断读数定性后）：`clan.Heroes` 这个缓存读档期可能还没重建
                    //   ⇒ 这时改用 `Hero.All` 按 `hero.Clan` **现数一遍**，取较大者。
                    //   ⚠️ 只在**读档体检**这一次用（`Hero.All` 是 O(全部英雄)，几千人一次可接受）；
                    //      热路径（每日 / 战斗）仍用 `clan.Heroes` —— 那时缓存早就稳了，没必要付这个代价。
                    // ⭐⭐  **第二次修**（第一次只兜"缓存为 0"，不够）：真正的问题是**缓存只重建了一半** ——
                    //   原生 `Hero.PreAfterLoad`（Hero.cs:1546）只在 `Occupation == Occupation.Lord` 时调
                    //   `_clan.OnLordAdded(this)` 重建 `Clan._heroesCache` ⇒ 孩子（Occupation 还是兵种模板的 Soldier）
                    //   读档后**不进成员表**，于是"2 个大人"这种**非 0 但不完整**的读数把旧的 `heroes <= 0` 兜底整条绕开。
                    //   ⇒ 现在**每次读档都现数**，并把两个读数并排打出来（`clan.Heroes=` vs `现数=`）。
                    int heroesCounted = heroes;
                    try
                    {
                        int live = 0;
                        // ⚠️ 用 `Hero.AllAliveHeroes`（项目里 `HeroMeritArchiveService:250` 已在用的静态属性），
                        //    ⛔ 不是 `Hero.All`（不存在）。
                        foreach (Hero h in Hero.AllAliveHeroes)
                        {
                            if (h != null && h.Clan == clan) live++;
                        }
                        heroesCounted = live;
                        clanDiag += "｜clan.Heroes=" + heroes + "｜现数=" + live;
                        if (live > heroes)
                        {
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★成员缓存不完整★ {0}：clan.Heroes={1} 而按 Hero.Clan 现数有 {2} 人 ⇒ 少掉的人（多为孩子）Occupation 不是 Lord，读档后原生不会把他们加回家族成员表（百科 / 家族界面看不到）",
                                v.ClanNameSnapshot ?? v.ClanId, heroes, live));
                        }
                    }
                    catch (Exception aex) { clanDiag += "｜现数异常=" + aex.Message; }

                    string line = string.Format(
                        "{0}（{1}）｜已灭={2}｜王国={3}｜领袖={4}(活={5})｜成员{6}人｜封地{7}块{8}{9}",
                        v.ClanNameSnapshot ?? v.ClanId, isAi ? "AI" : "玩家", elim, kingdom,
                        leader != null ? SafeHeroOrClanName(leader, "?") : "(空)", leaderAlive, heroesCounted, fiefs, suzerainName, clanDiag);

                    checkedCount++;
                    bool bad = elim || !leaderAlive || heroesCounted <= 0;
                    if (bad)
                    {
                        if (elim) eliminated++;
                        if (!leaderAlive) leaderDead++;
                        if (heroesCounted <= 0) noHero++;
                        MeritDebug.LogPermanent(LogTag, "★成员体检异常★ " + line);
                    }
                    else
                    {
                        MeritDebug.Log(LogTag, "[成员体检] " + line);
                    }
                }

                if (checkedCount > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[读档体检] 附庸家族 {0} 家已逐家人数体检：已灭 {1}｜领袖死 {2}｜成员空 {3}｜宗主丢失 {4}（正常项明细见调试日志）",
                        checkedCount, eliminated, leaderDead, noHero, noSuzerain));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.AuditAfterLoad异常", ex);
            }
        }

        /// <summary>英雄名 / 家族名 的安全取法（取不到就退回 id，绝不抛）</summary>
        private static string SafeHeroOrClanName(Hero h, string fallbackId)
        {
            try
            {
                if (h == null) return fallbackId;
                if (h.Name != null) { string s = h.Name.ToString(); if (!string.IsNullOrEmpty(s)) return s; }
                return string.IsNullOrEmpty(h.StringId) ? fallbackId : h.StringId;
            }
            catch { return fallbackId; }
        }

        /// <summary>
        /// 读档后体检：家族 / 村庄 / 英雄任一不存在 ⇒ 该记录作废（`IsActive=false`）并打日志。
        /// ⚠️ **只标记、不删除**：附庸家族的历史（战功/纳贡）在后续阶段还要用，删了不可恢复；
        ///   而且"作废了但仍留在列表里"能让玩家在面板上看到"这个家族没了"，比静默消失好。
        /// </summary>
        public static void ValidateAndHeal()
        {
            try
            {
                int dead = 0, multiFief = 0;
                foreach (var v in Vassals)
                {
                    if (v == null || !v.IsActive) continue;
                    // 读档自愈：城/堡已不归该家族 ⇒ 清记录（事件漏掉的兜底；敌城不能再“收回”）
                    if (v.DomainSettlementIds != null && v.DomainSettlementIds.Count > 0)
                    {
                        var keptDomains = new List<string>();
                        int lostDomains = 0;
                        foreach (string id in v.DomainSettlementIds)
                        {
                            if (string.IsNullOrEmpty(id)) continue;
                            Settlement s = null;
                            try { s = Settlement.Find(id); } catch { }
                            // 解析不到 / 暂无归属 ⇒ 先保留，别在载入时序上误删；真正的失地由 owner-change 事件清
                            if (s == null || s.OwnerClan == null) { keptDomains.Add(id); continue; }
                            if (s.OwnerClan.StringId != v.ClanId)
                            {
                                VassalGovernorService.ClearIfGovernorFrom(v, s);
                                lostDomains++;
                                continue;
                            }
                            keptDomains.Add(id);
                        }
                        if (lostDomains > 0)
                        {
                            v.DomainSettlementIds = keptDomains;
                            MeritDebug.LogPermanent(LogTag, string.Format(
                                "★领地失守（读档清理）★ {0}：清掉 {1} 处已不归他的城/堡",
                                v.ClanNameSnapshot ?? v.ClanId, lostDomains));
                        }
                    }
                    int fiefs = CountFiefsByClan(v);
                    if (fiefs > 1)
                    {
                        multiFief++;
                        MeritDebug.LogPermanent(LogTag, string.Format(
                            "★一户多地★ {0}（{1}）：村 {2} + 城/堡 {3} ⇒ 一户一地要求被破坏（只报告，不自动删）",
                            v.ClanNameSnapshot ?? v.ClanId, v.ClanId,
                            HasVillageEstate(v) ? 1 : 0, CountDomains(v)));
                    }
                    bool clanAlive = ResolveClan(v.ClanId) != null;
                    bool villageAlive = string.IsNullOrEmpty(v.EstateVillageId) || ResolveVillage(v.EstateVillageId) != null;

                    if (!clanAlive || !villageAlive)
                    {
                        // ⭐ 从"只标记"改成走**唯一退出出口**（撤驻军 → 清骑士领 → 记录作废 → 村庄判据回落）
                        RetireClan(v, clanAlive ? "读档体检：骑士领村庄已不存在" : "读档体检：家族已不存在");
                        dead++;
                    }
                }

                // 骑士领：家族没了 ⇒ 领也回收（⭐ 从"只计数"改成真正清理）
                int estateDead = 0;
                var orphanEstates = new List<KnightEstateRecord>();
                foreach (var e in Estates)
                {
                    if (e == null) continue;
                    var v2 = FindByClanId(e.VassalClanId);
                    if (v2 == null || !v2.IsActive) orphanEstates.Add(e);
                }
                foreach (var e in orphanEstates)
                {
                    if (e == null) continue;
                    var v3 = FindByClanId(e.VassalClanId);
                    if (v3 != null)
                    {
                        RetireClan(v3, "读档体检：附庸记录已作废");
                    }
                    else
                    {
                        // 孤儿领（记录都不在了）：先撤驻军再移除，业务口径与 RetireClan 一致
                        try
                        {
                            Settlement gv = ResolveVillage(e.VillageId);
                            string gDetail;
                            VassalEstateGarrisonService.DismissGarrison(gv, out gDetail);
                            MeritDebug.Log(LogTag, "[附庸] 读档清理：孤儿骑士领驻军处理 ⇒ " + gDetail);
                        }
                        catch (Exception gex) { MeritModSubModule.LogError("附庸：清理孤儿骑士领驻军异常", gex); }
                        Estates.Remove(e);
                    }
                    estateDead++;
                }

                if (dead > 0 || estateDead > 0 || multiFief > 0)
                    MeritDebug.Log(LogTag, string.Format("读档体检：附庸家族作废 {0} 个、骑士领失去归属 {1} 个、一户多地 {2} 个（已打日志，未删除记录）", dead, estateDead, multiFief));
                else
                    MeritDebug.Log(LogTag, string.Format("读档体检通过：附庸家族 {0} 个（玩家 {1} / AI 附属 {2}，上限按玩家家族等级算）/ 骑士领 {3} 个 / 域 {4} 个",
                        Vassals.Count, CountActive(), CountActiveAll() - CountActive(), Estates.Count,
                        Vassals.Sum(v => v != null && v.IsActive ? CountDomains(v) : 0)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.ValidateAndHeal异常", ex);
            }
        }

        // ══════════════════════ 家族退出（唯一出口）══════════════════════

        /// <summary>
        /// 【家族退出】= 家族灭绝 / 无继承人时的**唯一收尾出口**（记录、骑士领、村庄判据三处一次改齐）。
        ///
        /// ⚠️ 顺序**不能换**：① 先撤骑士领驻军 ⇒ ② 再移除骑士领记录。
        ///   `VassalEstateGarrisonService.DismissGarrison` 靠 `FindEstateByVillage(HomeSettlement)` 认亲，
        ///   记录一移除那支部队就再也认不出来（同 `VassalClanService.TryRevoke` 的教训 = 失联孤儿部队）。
        /// ⚠️ 最后必须 `VillageDomainManager.Dirty()`：村庄主权热点表是**按 `Estates` 算持有家族**的，
        ///   不清就会继续把村判给一个已经不存在的家族（= 维护者报的「村庄判据还认这个家族」）。
        /// ⚠️ 记录本身**不删**（历史纳贡 / 战功还要用），只置 `IsActive=false`。
        /// </summary>
        public static bool RetireClan(VassalClanRecord rec, string reason)
        {
            try
            {
                if (rec == null || string.IsNullOrEmpty(rec.ClanId)) return false;

                string name = string.IsNullOrEmpty(rec.ClanNameSnapshot) ? rec.ClanId : rec.ClanNameSnapshot;
                string garrisonNote = "";

                // 幂等：已经退过（不在册、也没有领）⇒ 直接返回，不刷日志
                KnightEstateRecord estate = FindEstateByClan(rec.ClanId);
                if (!rec.IsActive && estate == null) return false;

                // ① 撤骑士领驻军（必须在 Estates.Remove 之前）
                if (estate != null)
                {
                    try
                    {
                        Settlement gv = ResolveVillage(estate.VillageId);
                        string gDetail;
                        int gMen = VassalEstateGarrisonService.DismissGarrison(gv, out gDetail);
                        if (gMen > 0) garrisonNote = "；骑士领驻军 " + gMen + " 人已撤编";
                        MeritDebug.Log(LogTag, "[附庸] 家族退出：骑士领驻军处理 ⇒ " + gDetail);
                    }
                    catch (Exception gex) { MeritModSubModule.LogError("附庸：家族退出时撤编驻军异常", gex); }

                    // ② 移除骑士领记录
                    Estates.Remove(estate);
                }

                // ③ 交回城镇/城堡封地 —— ⚠️ **必须在 `IsActive=false` 之前**：
                //   `SquireDomainGrantService.RevokeDomain` 靠 `FindRecordByDomain` 认亲，而它只认在册记录
                //   ⇒ 先置 false 就永远收不回来，家族一离国那座城/堡便从玩家王国里跟着消失（修好界面、丢了地）。
                string domainNote = ReturnDomains(rec);

                rec.EstateVillageId = "";
                if (rec.DomainSettlementIds == null) rec.DomainSettlementIds = new List<string>();
                else rec.DomainSettlementIds.Clear();
                rec.IsActive = false;

                // ④ 从王国摘除 —— 王国界面 `KingdomClanVM.RefreshClanList` **零过滤**直读 `Kingdom.Clans`，
                //   不摘就永远显示这个空壳（家族界面 / 村庄判据看的是别的数据源，不受影响）。
                string detachNote = "";
                try
                {
                    Clan clan = ResolveClan(rec.ClanId);
                    if (clan != null) DetachFromKingdom(clan, out detachNote);
                }
                catch (Exception dex) { MeritModSubModule.LogError("附庸：家族退出时从王国摘除异常", dex); }

                // ⑤ 村庄判据回落 + 大地图号牌刷新
                try { VillageDomainManager.Dirty(); } catch { }
                try { VillageNameplateRefresh.RefreshAll("家族退出"); } catch { }

                MeritDebug.LogPermanent(LogTag, string.Format(
                    "★家族退出★ {0}（{1}）⇒ {2}：记录作废、骑士领回收{3}、村庄判据回落{4}{5}",
                    name, rec.ClanId, reason ?? "未注明", garrisonNote, domainNote ?? "", detachNote ?? ""));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.RetireClan异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 【交回封地】退役家族名下的城镇/城堡 ⇒ 归还玩家家族（返回可拼进日志的说明）。
        /// ⚠️ 调用时机：必须在 `rec.IsActive = false` **之前**（理由见 `RetireClan` 第 ③ 步注释）。
        /// ⚠️ 不收回的后果：家族一离国，那座城/堡就从玩家王国的定居点缓存里跟着消失，等于"界面修好了、地丢了"。
        /// ⚠️ 单处失败不连累其他处，失败一律写日志（不静默）。
        /// </summary>
        private static string ReturnDomains(VassalClanRecord rec)
        {
            try
            {
                if (rec == null || rec.DomainSettlementIds == null || rec.DomainSettlementIds.Count == 0) return "";
                var ids = new List<string>(rec.DomainSettlementIds);
                int returned = 0;
                for (int i = 0; i < ids.Count; i++)
                {
                    Settlement s = null;
                    try { s = Settlement.Find(ids[i]); } catch { }
                    if (s == null) continue;
                    string detail;
                    if (SquireDomainGrantService.RevokeDomain(s, out detail)) returned++;
                    else MeritDebug.Log(LogTag, "[附庸] 家族退出：封地收回失败 ⇒ " + (detail ?? "未注明"));
                }
                return returned > 0 ? ("；封地 " + returned + " 处已交回") : "";
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：家族退出时交回封地异常", ex);
                return "";
            }
        }

        /// <summary>
        /// 【空壳判据】= 这个家族已经可以摘出王国了。四连，缺一不摘：
        ///   ① 家族对象在；② 还在某个王国里（已摘过 ⇒ 幂等返回，不做第二次）；
        ///   ③ **没有活着的领袖**（有活领袖的家族一律不碰 —— 读档体检那条「骑士领村庄已不存在」的入口
        ///      会对**活着**的家族也调 RetireClan，不能把它误踢出王国）；
        ///   ④ **名下没有任何城镇/城堡**（有封地先走 `ReturnDomains` 收回；收不回就不摘，宁可留壳）。
        /// ⚠️ 判据本体只看原生 `Clan` 字段，不读我们的记录 —— 记录作废后仍能判定。
        /// </summary>
        private static bool IsLeaderlessShell(Clan clan)
        {
            try
            {
                if (clan == null) return false;
                if (clan.Kingdom == null) return false;
                Hero leader = null;
                try { leader = clan.Leader; } catch { }
                if (leader != null && leader.IsAlive) return false;
                int fiefs = 0;
                try { fiefs = clan.Settlements != null ? clan.Settlements.Count : 0; } catch { return false; }
                return fiefs <= 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 【从王国摘除】+ 标记已消灭。返回是否真摘了；`note` 可以直接拼进日志。
        ///
        /// ⚠️ 为什么**直接赋** `Clan.Kingdom = null` 而不走 `ChangeKingdomAction.ApplyByLeaveKingdomByClanDestruction`：
        ///   1. setter 内部就是 `SetKingdomInternal` ⇒ `LeaveKingdomInternal` ⇒ `Kingdom.RemoveClanInternal`，
        ///      `Kingdom.Clans` 移除、英雄/封地/部队从王国缓存退出、影响力清零、旗帜改色，一步不少；
        ///   2. 它**不派发 `OnClanChangedKingdom`** ⇒ 不会点着原生 `FactionDiscontinuationCampaignBehavior`
        ///      的「独立家族 28 天倒计时」，那条到期会 `DestroyClanAction.Apply` 把**剩余活着的成员**按"失踪"抹掉
        ///      （那正是 `VassalDiplomacyGuard` 拦下来要避免的事）；
        ///   3. 代价：王国界面不会当场重建（它的即时刷新靠的就是那条事件）⇒ 关掉界面重开即干净，
        ///      而 `KingdomManagementVM` 本来就是每次开界面新建，可以接受。
        ///
        /// ⚠️ 落点必须是 `Clan.Kingdom`：`Kingdom._clans` 是 `[CachedData]` **不进存档**，
        ///   读档时 `Clan.PreAfterLoad` 会按 `Clan._kingdom` 把列表重建回来 ⇒ 只删列表项等于没修。
        /// </summary>
        private static bool DetachFromKingdom(Clan clan, out string note)
        {
            note = "";
            try
            {
                if (!IsLeaderlessShell(clan)) return false;

                string kingdomName = "";
                try
                {
                    Kingdom k = clan.Kingdom;
                    if (k != null) kingdomName = k.Name != null ? k.Name.ToString() : k.StringId;
                }
                catch { }

                clan.Kingdom = null;        // 走原生 LeaveKingdomInternal：摘列表 + 退缓存 + 影响力清零
                MarkEliminated(clan);       // 不再进销毁链（见方法注释）

                note = string.IsNullOrEmpty(kingdomName)
                    ? "；已从王国摘除"
                    : ("；已从王国「" + kingdomName + "」摘除");
                MeritDebug.Log(LogTag, string.Format("[附庸] 摘除空壳家族：{0}（{1}）{2}",
                    clan.Name != null ? clan.Name.ToString() : clan.StringId, clan.StringId, note));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：从王国摘除异常", ex);
                note = "";
                return false;
            }
        }

        /// <summary>
        /// 【标记已消灭】`Clan.DeactivateClan()` 是 internal ⇒ 反射写 `_isEliminated`（字段名三版一致）。
        /// 为什么要置：`KillCharacterAction` 里 `!victim.Clan.IsEliminated` 是销毁链的闸门 ——
        ///   记录一作废，`IsPlayerSuzerain` 就不再成立、`VassalDiplomacyGuard` 也不拦了，
        ///   这个家族日后任何一次领袖死亡都会走进原生「整族抹掉」⇒ 置灭把它从销毁链上摘下来。
        /// ⚠️ 副作用（接受）：与全世界的交战判定关闭、百科家族页显示「已毁灭」—— 与"已退出家族"的语义一致。
        /// </summary>
        private static void MarkEliminated(Clan clan)
        {
            if (clan == null) return;
            try
            {
                if (clan.IsEliminated) return;
                FieldInfo f = typeof(Clan).GetField("_isEliminated", BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                {
                    MeritDebug.Log(LogTag, "[附庸] 置已消灭跳过：找不到 Clan._isEliminated");
                    return;
                }
                f.SetValue(clan, true);
            }
            catch (Exception ex) { MeritModSubModule.LogError("附庸：置已消灭异常", ex); }
        }

        /// <summary>
        /// 【领袖继承】家族领袖死了之后的唯一补位出口（拦截销毁 / 每日巡检 / 读档体检共用）。
        ///
        /// 选人交给原生 ChangeClanLeaderAction.ApplyWithoutSelectedNewLeader（GetHeirApparents 血亲/年龄权重），
        /// 它会转移金库、撤总督、给新领袖补建家族队伍（CreateNewClanMobileParty）。
        /// ⚠️ 没有继承人时它**静默 return、不抛错** ⇒ 用「调用后 Leader 是否变成活人」判成败。
        /// ⚠️ 领袖还活着（销毁来自别条链，如灭国）⇒ 不动领袖，返回 true。
        /// </summary>
        public static bool TryInheritLeader(Clan clan, out string newLeaderName)
        {
            newLeaderName = null;
            try
            {
                if (clan == null) return false;

                Hero before = null;
                try { before = clan.Leader; } catch { }
                if (before != null && before.IsAlive) return true;

                TaleWorlds.CampaignSystem.Actions.ChangeClanLeaderAction.ApplyWithoutSelectedNewLeader(clan);

                Hero after = null;
                try { after = clan.Leader; } catch { }
                if (after == null || !after.IsAlive) return false;

                newLeaderName = (after.Name != null) ? after.Name.ToString() : after.StringId;
                MeritDebug.LogPermanent(LogTag, string.Format("★继承★ {0}：领袖已阵亡 ⇒ 新领袖 {1}",
                    clan.Name != null ? clan.Name.ToString() : clan.StringId, newLeaderName));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸：领袖继承异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 【每日巡检】在册附庸逐家过一遍：家族没了 / 已灭亡 ⇒ 退出；领袖死了 ⇒ 继承。
        /// ⚠️ 一天一次（VassalEstateDailyService.DailyTick 调），不是热路径。
        /// ⚠️ 与读档体检口径一致：都走 RetireClan / TryInheritLeader 这两个唯一出口。
        /// </summary>
        public static void DailyAudit()
        {
            try
            {
                if (Vassals == null || Vassals.Count == 0) return;
                int inherited = 0, retired = 0;

                var snapshot = new List<VassalClanRecord>(Vassals);
                foreach (VassalClanRecord rec in snapshot)
                {
                    if (rec == null || !rec.IsActive) continue;

                    Clan clan = ResolveClan(rec.ClanId);
                    if (clan == null) { if (RetireClan(rec, "每日巡检：家族已不存在")) retired++; continue; }

                    bool elim = false;
                    try { elim = clan.IsEliminated; } catch { }
                    if (elim) { if (RetireClan(rec, "每日巡检：家族已灭亡")) retired++; continue; }

                    Hero leader = null;
                    try { leader = clan.Leader; } catch { }
                    if (leader != null && leader.IsAlive) continue;

                    string heir;
                    if (TryInheritLeader(clan, out heir)) inherited++;
                    else if (RetireClan(rec, "每日巡检：领袖阵亡且无继承人")) retired++;
                }

                if (inherited > 0 || retired > 0)
                    MeritDebug.LogPermanent(LogTag, string.Format("★每日巡检★ 继承 {0} 家、退出 {1} 家", inherited, retired));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalClanManager.DailyAudit异常", ex);
            }
        }
    }
}
