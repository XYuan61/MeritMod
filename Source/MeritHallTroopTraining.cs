using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院练兵（，维护者定案）：贵族头人给【荣军院驻军】和【荣军院护民队】带练兵。
    ///
    /// 【口径（维护者拍板）】
    ///   · 每名贵族头人每天提供 **500** 点士兵经验 ⇒ 该部队当日经验池 = 贵族头人数 × 500
    ///   · 经验池**平摊**到该部队的各兵种条目（不是每个条目都拿满额）
    ///   · 攒够升级代价的条目**自动升级**，**免费**（只扣经验，不扣钱）
    ///   · 升级目标分叉时**随机**选一个
    ///   · 只练**可追踪兵种**（`MeritDataManager.IsTrackableTroop`）——剧情兵/借用兵一概不碰
    ///
    /// 【原生 API（反编译实证，不是猜的）】
    ///   · `TroopRoster.AddToCountsAtIndex(index, 兵数, 伤兵数, **xpChange**)`（`TroopRoster.cs:212` 的调用形态）
    ///   · `CharacterObject.GetUpgradeXpCost(PartyBase, 目标索引)` → 真·**经验**代价
    ///     （`CharacterObject.cs:505`，内部走 `PartyTroopUpgradeModel.GetXpCostForUpgrade`；
    ///       ⚠️ 别和 `GetUpgradeGoldCost` 搞混，那是金价，我们不用 ⇒ 免费）
    ///   · `CharacterObject.UpgradeTargets[]`（`CharacterObject.cs:314`）
    ///
    /// 【档案不丢】每升一个兵都调 `MeritDataManager.OnTroopsUpgraded(旧兵种, 新兵种, 1, 位置)`，
    ///   档案按位置跟着走 —— 驻军位置 = 村庄 StringId，护民队位置 = `meritescort:村庄id`，
    ///   与档案系统现有口径完全一致。
    ///
    /// ⚠️ 索引安全：`AddToCountsAtIndex` 会改变 roster 结构（条目可能消失/新增），
    ///   所以每轮升级都**重新扫描**并重新取索引，绝不缓存索引跨轮使用。
    /// ⚠️ 升级次数设上限，防异常数据导致卡帧。
    /// </summary>
    internal static class MeritHallTroopTraining
    {
        /// <summary>每名贵族头人每天提供的士兵经验（维护者  定为 500）</summary>
        public const int XpPerNobleDaily = 500;

        /// <summary>单次 tick 升级人数上限（防异常数据卡帧）</summary>
        private const int MaxUpgradesPerPass = 300;

        public static void DailyTick()
        {
            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    int nobles = MeritHallManager.CountNobleHeadmen(s);
                    if (nobles <= 0) continue;   // 没有贵族头人就不练兵（无日志，避免每天刷屏）

                    int pool = nobles * XpPerNobleDaily;

                    int gUp = TrainParty(MeritHallGarrisonService.GetGarrison(s), s.StringId, pool, s);
                    int eUp = TrainParty(MeritHallEscortService.GetEscort(s),
                                         MeritDataManager.GetEscortLocationId(s.StringId), pool, s);

                    MeritDebug.Log("练兵", string.Format(
                        "[练兵] {0} 贵族头人{1}人 → 每队 {2} 经验：驻军升级 {3} 人、护民队升级 {4} 人",
                        s.StringId, nobles, pool, gUp, eUp));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallTroopTraining.DailyTick异常", ex);
            }
        }

        /// <summary>给一支部队分配经验并自动升级，返回本次升级人数</summary>
        /// <summary>
/// 给一支部队加练兵经验并自动升级（**唯一出口**）。
/// ⚠️  由 `private` 改为 `internal`：**骑士领驻军要用同一套**（`GarrisonLocalRecruitService`），
///   避免把"加经验 + 按 UpgradeTargets 升级 + 档案跟着走"这套逻辑再抄一份（同一概念两处实现 = 口径分裂）。
/// </summary>
internal static int TrainParty(MobileParty p, string loc, int pool, Settlement s)
        {
            if (p == null || !p.IsActive || string.IsNullOrEmpty(loc)) return 0;

            TroopRoster roster;
            try { roster = p.MemberRoster; } catch { return 0; }
            if (roster == null || roster.Count == 0) return 0;

            PartyBase party;
            try { party = p.Party; } catch { return 0; }
            if (party == null) return 0;

            // ── ① 平摊经验到各可追踪条目（先收集索引，不边遍历边改）──
            var idx = new List<int>();
            for (int i = 0; i < roster.Count; i++)
            {
                TroopRosterElement el;
                try { el = roster.GetElementCopyAtIndex(i); } catch { continue; }
                if (el.Character == null || el.Number <= 0) continue;
                if (!MeritDataManager.IsTrackableTroop(el.Character)) continue;
                idx.Add(i);
            }
            if (idx.Count == 0) return 0;

            int each = pool / idx.Count;
            if (each > 0)
            {
                for (int k = 0; k < idx.Count; k++)
                {
                    try { roster.AddToCountsAtIndex(idx[k], 0, 0, each); }
                    catch (Exception ex) { MeritModSubModule.LogError("练兵加经验失败", ex); }
                }
                MeritDebug.Log("练兵", string.Format(
                    "[练兵] {0} 当日经验 {1} 平摊到 {2} 个兵种条目（每条目 +{3}）", loc, pool, idx.Count, each));
            }

            // ── ② 自动升级：反复扫描直到没有可升的 ──
            // ⚠️ 每轮都重新扫描并重新取索引：升级会增删条目，缓存索引必然失效。
            int upgraded = 0;
            for (int pass = 0; pass < 20 && upgraded < MaxUpgradesPerPass; pass++)
            {
                bool changed = false;

                for (int i = 0; i < roster.Count; i++)
                {
                    TroopRosterElement el;
                    try { el = roster.GetElementCopyAtIndex(i); } catch { continue; }

                    CharacterObject old = el.Character;
                    if (old == null || el.Number <= 0) continue;
                    if (!MeritDataManager.IsTrackableTroop(old)) continue;
                    if (old.UpgradeTargets == null || old.UpgradeTargets.Length == 0) continue;

                    int tIdx = old.UpgradeTargets.Length > 1
                        ? MBRandom.RandomInt(old.UpgradeTargets.Length)
                        : 0;
                    CharacterObject next = old.UpgradeTargets[tIdx];
                    if (next == null) continue;

                    int cost;
                    try { cost = old.GetUpgradeXpCost(party, tIdx); }
                    catch { continue; }
                    // 拿不到正代价就不升 —— 否则可能变成"经验够 0"的无限升级
                    if (cost <= 0) continue;
                    if (el.Xp < cost) continue;

                    try
                    {
                        roster.AddToCountsAtIndex(i, -1, 0, -cost);   // 扣 1 人 + 扣掉对应经验
                        roster.AddToCounts(next, 1);                  // 新兵种从 0 经验起步
                        MeritDataManager.OnTroopsUpgraded(old, next, 1, loc);   // ★ 档案跟着走
                        upgraded++;
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("练兵自动升级失败", ex);
                    }

                    if (upgraded >= MaxUpgradesPerPass) break;
                }

                if (!changed) break;
            }

            return upgraded;
        }
    }
}
