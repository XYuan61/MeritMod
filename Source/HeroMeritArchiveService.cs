using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 【英雄功勋档案】给「玩家 / 家族成员 / 同伴」建与士兵同一套的功勋档案（ 维护者拍板）。
    ///
    /// ⚠️⚠️ 设计要点（都是拿项目里已有的机制接的，没有另造一套）：
    ///   ① **复用 `VeteranRecord`**（`Veterans` 列表，随存档 JSON 一起存）：
    ///      战役里已经有"档案 ↔ 英雄"的绑定机制 = `BoundHeroStringId`，击杀/斩将/夺旗/分级击杀的
    ///      发放路径（`ProcessHeroKills`）本来就是按 `BoundHeroStringId` 匹配的 ⇒ 建了档案就能吃到同一套统计。
    ///   ② **必须置 `PromotedDay`（即 `IsPromoted == true`）**：这是全项目通用的"**英雄档案**"标记 ——
    ///      士兵列表（`MeritPanelVM` `.Where(v => !v.IsPromoted)`）、roster 数量对账
    ///      （`RemoveTroopsFromBatches` / `ProcessDeaths` / `TransferBatchesBetweenLocations`）、
    ///      炮灰纪念裁剪全都是 `!v.IsPromoted` ⇒ 不置位的话，家族成员会被当成士兵参与扣减/阵亡/裁剪。
    ///   ③ 另置 `IsHeroMeritArchive = true`：与**侍从档案**区分开 ——
    ///      等阶晋升（`CheckAllSquireRankUp`）只该作用在侍从身上，家族成员不该冒出"晋升为见习侍从"的履历。
    ///   ④ 服役天数：`EnlistDay` = **建档当天** ⇒ 服役从建档起算（英雄没有"入伍日"这个概念）。
    /// </summary>
    public static class HeroMeritArchiveService
    {
        /// <summary>英雄功勋档案的来源文本（同时用作判定"这是英雄档案"的日志依据）</summary>
        public const string OriginHeroArchive = "英雄功勋档案";

        /// <summary>世界领主档案的来源文本（ 需求 1：全部领主纳入战功机制）</summary>
        public const string OriginWorldLordArchive = "世界领主功勋档案";

        /// <summary>外来收编侍从（非士兵晋升）的来源文本</summary>
        public const string OriginSquireArchive = "外来收编侍从";

        /// <summary>本项目自建的晋升兵种 id 前缀</summary>
        private const string CompanionPrefix = "companion_";
        private const string KnightPrefix = "knight_";

        /// <summary>
        /// 【面板口径】玩家 + 家族成员 + 同伴（**不含侍从**：侍从有独立的「侍从档案」面板）。
        /// </summary>
        public static bool IsTrackedHero(Hero h)
        {
            if (h == null || Campaign.Current == null) return false;
            try
            {
                if (h == Hero.MainHero) return true;
                if (SquireManager.IsSquire(h)) return false;      // 侍从归侍从体系
                if (IsCompanion(h)) return true;
                return h.Clan == Clan.PlayerClan;                 // 家族（含我们自己晋升出的 knight_）
            }
            catch { return false; }
        }

        /// <summary>【采集口径】上面这些人 **加上侍从** —— 击杀统计要覆盖全部"英雄"，侍从原本就在统计里。</summary>
        public static bool IsHeroMeritTarget(Hero h)
        {
            if (h == null) return false;
            try { return IsTrackedHero(h) || SquireManager.IsSquire(h); }
            catch { return false; }
        }

        /// <summary>是不是原生意上的"同伴"（酒馆招的、或我们晋升出的 companion_）
        /// ⚠️ `Occupation` 枚举里**没有** `Companion`（反编译确认，只有 Wanderer/Lord/... ）
        ///   ⇒ 判据用「自建前缀 `companion_`」或「`CompanionOf != null`」（加入某家族当同伴时会置位）。</summary>
        public static bool IsCompanion(Hero h)
        {
            if (h == null) return false;
            try
            {
                if (!string.IsNullOrEmpty(h.StringId) && h.StringId.StartsWith(CompanionPrefix, StringComparison.Ordinal))
                    return true;
                return h.CompanionOf != null;
            }
            catch { return false; }
        }

        /// <summary>界面用的身份标签</summary>
        public static string GetRoleLabel(Hero h)
        {
            try
            {
                if (h == null) return "未知";
                if (h == Hero.MainHero) return "玩家";
                if (SquireManager.IsSquire(h)) return "侍从";
                if (IsCompanion(h)) return "同伴";
                // ⚠️  需求 1 扩展：以前这里只认自建前缀 `knight_`，世界领主（Occupation.Lord）
                //    会落到"家族"、说不通。`IsLord`（原生 Hero.cs:400）才是"是不是领主"的判据。
                if (h.IsLord) return "领主";
                if (!string.IsNullOrEmpty(h.StringId) && h.StringId.StartsWith(KnightPrefix, StringComparison.Ordinal))
                    return "领主";
                return "家族";
            }
            catch { return "未知"; }
        }

        /// <summary>按英雄找档案（找不到返回 null）</summary>
        public static VeteranRecord FindRecord(Hero h)
        {
            if (h == null || string.IsNullOrEmpty(h.StringId)) return null;
            try
            {
                return MeritDataManager.Veterans.Find(v =>
                    v != null && v.BoundHeroStringId == h.StringId);
            }
            catch { return null; }
        }

        /// <summary>取档案；没有就建（不满足条件返回 null）。**幂等**，可反复调用。</summary>
        public static VeteranRecord EnsureRecord(Hero h)
        {
            try
            {
                if (!IsTrackedHero(h) || string.IsNullOrEmpty(h.StringId)) return null;

                VeteranRecord rec = FindRecord(h);
                if (rec != null)
                {
                    // 老档/半成品：把两个关键标记补齐（缺了会被士兵逻辑当士兵处理）
                    if (!rec.IsPromoted) rec.PromotedDay = MeritDataManager.GetCurrentDay();
                    rec.IsHeroMeritArchive = true;
                    if (string.IsNullOrEmpty(rec.LocationId)) rec.LocationId = ResolveLocation(h);
                    return rec;
                }

                return BuildNewRecord(h);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英雄功勋档案建立异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 【外来收编侍从建档】—— 与英雄档案同字段组合，但 **IsHeroMeritArchive=false**：
        ///   侍从的等阶晋升（CheckAllSquireRankUp）与侍从战斗结算都按"非英雄档案"走；
        ///   置 true 会让该侍从被等阶系统跳过（边界：等阶判定按此项分流）。
        /// ⚠️ 幂等：先按 h.StringId 查 BoundHeroStringId；再兜一次 oldBoundId（身份转换时旧 id 的档案
        ///   还没来得及被 SyncReferences 改绑，否则会建出第二份）。
        /// </summary>
        public static VeteranRecord EnsureSquireRecord(Hero h, string oldBoundId = null)
        {
            try
            {
                if (h == null || string.IsNullOrEmpty(h.StringId)) return null;

                // 根因修复：新收编英雄的 CharacterObject 可能没有 BodyPropertyRange；
                // 建档案时先补一次，之后孩子模板（CreateFrom）就有值。开关关掉时本方法直接返回。
                MeritChildbirthGuard.EnsureBodyPropertyRange(h);

                VeteranRecord rec = FindRecord(h);
                if (rec == null && !string.IsNullOrEmpty(oldBoundId))
                {
                    rec = MeritDataManager.Veterans.Find(v =>
                        v != null && v.BoundHeroStringId == oldBoundId);
                    if (rec != null)
                        rec.BoundHeroStringId = h.StringId;   // 先改绑，避免 SyncReferences 前出现双档
                }
                if (rec != null)
                {
                    // ⚠️ 世界领主/英雄预建档（读档或每日巡检产生）默认 IsHeroMeritArchive=true；
                    //    收编为侍从后必须改回 false，否则 CheckAllSquireRankUp 会跳过她、
                    //    ProcessLeaderBattleStats 也会按英雄档案口径结算（两边口径必须一致）。
                    if (!rec.IsPromoted) rec.PromotedDay = MeritDataManager.GetCurrentDay();
                    bool wasHeroArchive = rec.IsHeroMeritArchive;
                    if (wasHeroArchive)
                    {
                        rec.IsHeroMeritArchive = false;
                        MeritModSubModule.LogInfo(string.Format(
                            "[身份转换] 复用已有档并转为侍从档：{0}｜档案={1}｜IsHeroMeritArchive true → false",
                            h.StringId, rec.InstanceId));
                    }
                    return rec;
                }

                return BuildNewRecord(h, OriginSquireArchive, isSquire: true);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("侍从收编建档异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 【建档主体】`EnsureRecord` / `EnsureVassalRecord` / `EnsureWorldLordRecord` / `EnsureSquireRecord` **共用** —— 一处判据：
        /// 以后改 `VeteranRecord` 字段只需改这里（否则多个入口会分裂）。
        /// ⚠️ ：加了 `origin` 参数，只为让「世界领主档案」在来源文本上可区分（日志/面板排查用），
        ///    其余字段与旧口径逐字一致。
        /// ⚠️ `isSquire`（默认 false）—— 侍从收编档案不能置 IsHeroMeritArchive。
        /// </summary>
        private static VeteranRecord BuildNewRecord(Hero h)
        {
            return BuildNewRecord(h, OriginHeroArchive);
        }

        private static VeteranRecord BuildNewRecord(Hero h, string origin, bool isSquire = false)
        {
            int today = MeritDataManager.GetCurrentDay();
            var rec = new VeteranRecord
            {
                InstanceId = Guid.NewGuid().ToString("N"),
                BoundHeroStringId = h.StringId,
                TroopId = ResolveTroopId(h),
                EnlistDay = today,          // 服役从建档起算（英雄没有入伍日）
                PromotedDay = today,        // ⚠️ 置位 = IsPromoted（豁免士兵逻辑）
                IsHeroMeritArchive = !isSquire,
                LocationId = ResolveLocation(h),
                OriginText = origin,
                GivenName = ResolveHeroName(h),
                History = new List<VeteranHistoryEntry>(),
                KillsByTier = new int[MeritTier.TierCount],
                TierKillsVersion = 1
            };
            rec.ServiceDays = 0;
            MeritDataManager.Veterans.Add(rec);

            MeritDebug.Log("英雄功勋", string.Format("新建{0}：{1}（{2}｜兵种 {3}｜第{4}天建档｜来源 {5}）",
                isSquire ? "侍从收编档案" : "英雄功勋档案",
                rec.GivenName, GetRoleLabel(h), string.IsNullOrEmpty(rec.TroopId) ? "-" : rec.TroopId, today, origin));
            return rec;
        }

        /// <summary>
        /// 【附庸家族成员建档】—— 与 `EnsureRecord` **同款建档**，门槛换成"他在某个附庸家族里"。
        ///
        /// ⚠️ 为什么必须单独开一个口：`IsTrackedHero` 只认玩家家族（`h.Clan == Clan.PlayerClan`）
        ///   ⇒ 附庸家族成员**永远建不了档**，而**家族战功是按档案实时算的**（`VeteranRecord.MeritScore`）
        ///   ⇒ 不建档他们的战功恒为 0、家族等级永远升不上去。
        /// ⚠️ **不进**玩家的「英雄功勋」面板（面板口径 `IsTrackedHero` 未改）—— 这些档案只作家族战功的承载，
        ///   呈现走附庸家族那边（折叠头 / 家族详情）。
        /// </summary>
        public static VeteranRecord EnsureVassalRecord(Hero h)
        {
            try
            {
                if (h == null || string.IsNullOrEmpty(h.StringId)) return null;
                if (VassalClanManager.FindByHero(h) == null) return null;   // 不在附庸家族里 ⇒ 不建

                VeteranRecord rec = FindRecord(h);
                if (rec != null)
                {
                    if (!rec.IsPromoted) rec.PromotedDay = MeritDataManager.GetCurrentDay();
                    rec.IsHeroMeritArchive = true;
                    if (string.IsNullOrEmpty(rec.LocationId)) rec.LocationId = ResolveLocation(h);
                    return rec;
                }
                return BuildNewRecord(h);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("附庸家族成员建档异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 【世界领主建档】（ 需求 1，维护者原话：「把全部领主纳入战功机制」）
        ///
        /// 判据 = `Hero.IsLord`（`Occupation.Lord`，反编译 `Hero.cs:400`）——**全世界所有王国的领主**都建档，
        /// 不区分敌我。建档后他们的战功由两类记录累积：
        ///   ① **参战次数**：本场 `MapEvent` 双方每支部队的领队英雄都记一次（`MeritDataManager.ProcessWorldHeroAttendance`）；
        ///   ② **击杀/斩将/夺旗/分级击杀**：`MeritMissionBehavior` 的"英雄击杀"链已扩到**双方**英雄。
        ///
        /// ⚠️ **不进**玩家的「英雄功勋」面板的家族口径（面板靠家族/世界榜筛选，`IsTrackedHero` 未改）。
        /// ⚠️ **不要每场战斗都全量遍历** `Hero.AllAliveHeroes`（几千个英雄）⇒ 只在**开局 / 读档 / 每日巡检**调用
        ///    `EnsureWorldLords()`；战斗路径只做"档案存在就记账"。
        /// </summary>
        public static VeteranRecord EnsureWorldLordRecord(Hero h)
        {
            try
            {
                if (h == null || string.IsNullOrEmpty(h.StringId)) return null;
                if (!h.IsLord) return null;                       // 只认领主（佣兵/商人/村民不建）
                if (Campaign.Current == null) return null;

                VeteranRecord rec = FindRecord(h);
                if (rec != null)
                {
                    if (!rec.IsPromoted) rec.PromotedDay = MeritDataManager.GetCurrentDay();
                    rec.IsHeroMeritArchive = true;
                    if (string.IsNullOrEmpty(rec.LocationId)) rec.LocationId = ResolveLocation(h);
                    return rec;
                }
                return BuildNewRecord(h, OriginWorldLordArchive);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("世界领主建档异常", ex);
                return null;
            }
        }

        /// <summary>
        /// 全量补齐世界领主档案（开局 / 读档 / 每日巡检调用；**不要**放战斗热路径）。
        /// 返回新建条数；`created &gt; 0` 时打一行日志（含世界领主档案总数）。
        /// </summary>
        public static int EnsureWorldLords()
        {
            int created = 0;
            try
            {
                if (Campaign.Current == null) return 0;
                // ⚠️ 迭代副本：建档会往 Veterans 里加元素，但不改 AliveHeroes；仍用 MBReadOnlyList 直接遍历即可。
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || string.IsNullOrEmpty(h.StringId)) continue;
                    if (!h.IsLord) continue;
                    if (FindRecord(h) != null) continue;
                    if (EnsureWorldLordRecord(h) != null) created++;
                }
                if (created > 0)
                {
                    MeritDebug.Log("英雄功勋", string.Format(
                        "本次新建世界领主功勋档案 {0} 份（世界领主档案共 {1} 份）", created, CountWorldLordArchives()));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("世界领主档案补齐异常", ex);
            }
            return created;
        }

        /// <summary>世界领主档案份数（诊断/日志用）</summary>
        public static int CountWorldLordArchives()
        {
            try
            {
                int n = 0;
                foreach (VeteranRecord v in MeritDataManager.Veterans)
                    if (v != null && v.IsHeroMeritArchive && v.OriginText == OriginWorldLordArchive) n++;
                return n;
            }
            catch { return 0; }
        }

        /// <summary>把「玩家 + 家族 + 同伴」里还没建档的都补上；返回新建条数。开局/读档/每日巡检各调一次。</summary>
        public static int EnsureAll()
        {
            int created = 0;
            try
            {
                foreach (Hero h in CollectHeroes())
                {
                    if (h == null || string.IsNullOrEmpty(h.StringId)) continue;
                    if (FindRecord(h) != null) continue;
                    if (EnsureRecord(h) != null) created++;
                }
                if (created > 0)
                {
                    MeritDebug.Log("英雄功勋", string.Format("本次补齐 {0} 份英雄功勋档案（共 {1} 份）", created, CountArchives()));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英雄功勋档案补齐异常", ex);
            }
            return created;
        }

        /// <summary>当前英雄功勋档案份数（供诊断/日志）</summary>
        public static int CountArchives()
        {
            try
            {
                int n = 0;
                foreach (VeteranRecord v in MeritDataManager.Veterans)
                    if (v != null && v.IsHeroMeritArchive) n++;
                return n;
            }
            catch { return 0; }
        }

        /// <summary>名单：玩家本人 + 玩家家族全部英雄 + 家族同伴（去重；含已阵亡者，由界面自行筛选）</summary>
        public static List<Hero> CollectHeroes()
        {
            var list = new List<Hero>();
            try
            {
                void AddIf(Hero h)
                {
                    if (h == null || string.IsNullOrEmpty(h.StringId)) return;
                    if (list.Contains(h)) return;
                    list.Add(h);
                }

                AddIf(Hero.MainHero);
                Clan pc = Clan.PlayerClan;
                if (pc != null)
                {
                    var heroes = pc.Heroes;
                    if (heroes != null) foreach (Hero h in heroes) AddIf(h);
                    var companions = pc.Companions;
                    if (companions != null) foreach (Hero h in companions) AddIf(h);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("英雄功勋名单收集异常", ex);
            }
            return list;
        }

        /// <summary>
        /// 兵种 id：⚠️ 绝不能用 `hero.CharacterObject.StringId`（那是"英雄自己的 id"，查不到兵种模板），
        /// 唯一正解是 `OriginalCharacter.StringId`（与英灵殿同一口径，见 AGENTS「兵种 id 正解」）。
        /// 取不到就留空，绝不编。
        /// </summary>
        private static string ResolveTroopId(Hero h)
        {
            try
            {
                CharacterObject co = h != null ? h.CharacterObject : null;
                if (co == null) return "";
                CharacterObject origin = co.OriginalCharacter;
                if (origin != null && !string.IsNullOrEmpty(origin.StringId)) return origin.StringId;
                return co.StringId ?? "";
            }
            catch { return ""; }
        }

        private static string ResolveHeroName(Hero h)
        {
            try
            {
                string n = h != null && h.Name != null ? h.Name.ToString() : null;
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch { }
            return "无名英雄";
        }

        /// <summary>
        /// 英雄档案的"位置"：跟 `SyncPromotedSquires` 同一口径（玩家主力 / 自己带队的家族部队 / 驻留定居点）。
        /// 单独开一个入口是为了让档案建立时就能写对位置，而不是等下一次每日同步。
        /// </summary>
        public static string ResolveLocation(Hero h)
        {
            try
            {
                if (h == null) return "";
                MobileParty p = h.PartyBelongedTo;
                if (p != null)
                {
                    if (p == MobileParty.MainParty) return MeritDataManager.PlayerPartyLocation;
                    if (MeritDataManager.IsPlayerClanLedParty(p) && p.LeaderHero != null)
                        return MeritDataManager.GetClanPartyLocationId(p.LeaderHero);
                }
                if (h.CurrentSettlement != null) return h.CurrentSettlement.StringId;
            }
            catch { }
            return "";
        }
    }
}
