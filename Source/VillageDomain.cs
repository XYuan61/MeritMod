using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace MeritMod.Core
{
    /// <summary>
    /// 【村庄扩展 V1 · 主权状态】（两层模型的**第一层：主权单选**）
    ///   · `Foreign` = 他国 / 无主（原生世界，什么都不做）
    ///   · `Direct`  = **我直辖**（来自「村庄归附」，原生 owner 可能还是别人）
    ///   · `Vassal`  = **封给附庸**（骑士领；村上是附庸家族）
    /// 第二层是"建筑"（荣军院），它只能建在 `Direct` 的村上 —— 见 `MeritHallManager.CanConvert`。
    /// </summary>
    public enum VillageSovereignty
    {
        Foreign = 0,
        Direct = 1,
        Vassal = 2,
    }

    /// <summary>
    /// 【村庄扩展 V1 · 村庄主权层】= **"让原生认账"的唯一判据出口**（ 晚 维护者定案）。
    ///
    /// 【为什么要这一层】
    /// 原生的归属链有三跳，我们的登记表一笔都没进：
    ///   · `Settlement.MapFaction => SettlementComponent?.MapFaction`（`Settlement.cs:293`）
    ///   · `Village.MapFaction => Bound.MapFaction`（`Village.cs:124`）⇒ **村庄阵营 = 它所属城镇的阵营**
    ///   · `Settlement.OwnerClan => Village.Bound.OwnerClan`（`Settlement.cs:490-508`）
    /// ⇒ 宣战之后走进自己"归附"的村，原生看到"村阵营(敌国) 与 我 在交战" ⇒ 贸易/招募/等待全被禁
    ///   （`DefaultSettlementAccessModel.cs:434/500/549` 三处都只认 `MapFaction.IsAtWarWith`）。
    ///
    /// 【本层的做法（只改"读"，不改"写"）】
    ///   · 判据真源**只有一个**：`_effective`（村 → 该村"我方持有家族"），由 `VillageAllegianceManager.Records`
    ///     与骑士领记录在**记录变化 / 读档完成时**重建一次；
    ///   · `VillageSovereigntyPatch` 在这两个 getter 上各挂一个 Postfix，命中就返回持有家族：
    ///       `Village.get_MapFaction` / `Settlement.get_OwnerClan`
    ///   · ⛔ 绝不写 `Settlement.OwnerClan` / `Village.Bound` 字段；⛔ 绝不调 `ChangeOwnerOfSettlementAction`
    ///     （对村庄无效 **且** 照样派发 `OnSettlementOwnerChanged`，原生有 168 处监听）。
    ///
    /// 【⭐ 只打一个 getter 是错的（ 子代理实证）】
    ///   · 只打 `OwnerClan`：`MapFaction` 那条链（走 `Town._ownerClan`）**完全不变** ⇒ 进村照样敌对；
    ///     更糟的是村民队阵营会变成我方（`MobileParty.cs:1100` 读 `HomeSettlement.OwnerClan.MapFaction`），
    ///     而 `Village.GetDefenderParties`（`Village.cs:191`）要求 `party.MapFaction == Settlement.MapFaction`
    ///     ⇒ **村民队不再帮这个村防守**（看起来好了、实际拆了别处）。
    ///   · 两个一起打：`MapFaction` 拿到我方阵营，村民队阵营与村庄阵营**一起变** ⇒ 防守链保持自洽。
    ///
    /// 【⭐ `_armed` 门（必须的，不是保险）】
    /// 读档时原生会 `Town.PreAfterLoad → Clan.OnFortificationAdded → _villagesCache.Add / _settlementsCache.Add`。
    /// 如果那一刻补丁已经生效（我们的记录通常比它早读进来），这座村会被加进**玩家家族**的缓存，
    /// 而原家族的缓存里那份**不会移除** ⇒ 同一个村双份登记（子代理点名为"唯一真正生效也最危险的通道"）。
    /// ⇒ 载入全程 `_armed = false`（补丁直接放行原生），`OnGameLoaded` 末再 `Arm()`。
    /// </summary>
    internal static class VillageDomainManager
    {
        /// <summary>日志标签（搜 `[村庄主权]`）</summary>
        public const string LogTag = "村庄主权";

        /// <summary>热点快表：村 → 该村"我方持有家族"。空表 = 一个都没有（常见的档），此时补丁零成本放行。</summary>
        private static Dictionary<Settlement, Clan> _effective = new Dictionary<Settlement, Clan>();

        /// <summary>是否需要重建（记录增删 / 读档 / 新游戏）</summary>
        private static bool _dirty = true;

        /// <summary>补丁是否生效（⭐ 读档全程为 false，`Arm()` 之后才为 true）</summary>
        private static bool _armed;

        /// <summary>当前生效的村数（日志/面板用）</summary>
        public static int EffectiveCount { get { return _effective != null ? _effective.Count : 0; } }

        // ══════════════════════ 生命周期 ══════════════════════

        /// <summary>记录变了（归附 / 解除 / 分封 / 读档 / 清档）⇒ 下一次查询时重建。</summary>
        public static void Dirty()
        {
            _dirty = true;
        }

        /// <summary>载入结束后调用：重建一次并**正式生效**。</summary>
        public static void Arm()
        {
            try
            {
                _dirty = true;
                RebuildIfNeeded();
                _armed = true;
                MeritDebug.Log(LogTag, string.Format(
                    "[村庄主权] 判据层已生效：{0} 座村按我方阵营判定（两处 getter：Village.MapFaction / Settlement.OwnerClan）",
                    EffectiveCount));
            }
            catch (Exception ex)
            {
                _armed = false;
                MeritModSubModule.LogError("村庄主权：Arm 异常（补丁保持不生效）", ex);
            }
        }

        /// <summary>新游戏 / 退出战役：清空并停止生效（补丁随后只放行原生）。</summary>
        public static void Reset()
        {
            _effective = new Dictionary<Settlement, Clan>();
            _dirty = false;
            _armed = false;
        }

        public static void RebuildIfNeeded()
        {
            if (_dirty) Rebuild();
        }

        // ══════════════════════ 热点查询（补丁用，O(1)）══════════════════════

        /// <summary>
        /// ⭐ **补丁唯一入口**：这座村"我方持有的家族"；返回 null ⇒ 不覆盖原生结果。
        /// ⚠️ 本方法会被每帧多次调用（`OwnerClan` / `MapFaction` 是超热 getter）⇒
        ///   ① 先判 `_armed`（载入期直接放行）；② 空表直接返回；③ 只做一次字典查找。
        /// ⚠️ 内部**绝不调用**被补丁的 getter（否则无限递归）。
        /// </summary>
        public static Clan GetEffectiveClan(Settlement s)
        {
            if (!_armed || s == null) return null;
            try
            {
                if (_dirty) Rebuild();
                Dictionary<Settlement, Clan> table = _effective;
                if (table == null || table.Count == 0) return null;
                Clan holder;
                return table.TryGetValue(s, out holder) ? holder : null;
            }
            catch (Exception ex)
            {
                // 超热路径：只报一次，然后永久放行（绝不把异常抛回原生）
                if (!_loggedHotError)
                {
                    _loggedHotError = true;
                    MeritModSubModule.LogError("村庄主权：热点判据异常（已降级为放行原生）", ex);
                }
                return null;
            }
        }

        private static bool _loggedHotError;

        /// <summary>村庄对象版本（`Village.get_MapFaction` 补丁用，省一次 `Settlement` 取用）</summary>
        public static Clan GetEffectiveClan(Village v)
        {
            if (v == null) return null;
            return GetEffectiveClan(v.Settlement);
        }

        // ══════════════════════ 状态查询（面板 / 判据 / 日志）══════════════════════

        /// <summary>
        /// 这座村的**主权状态**（两层模型第一层）。
        /// ⚠️ 与热点表不同：这里会真的去查三张表，**别放进每帧路径**。
        /// </summary>
        public static VillageSovereignty GetState(Settlement s)
        {
            if (s == null || !s.IsVillage) return VillageSovereignty.Foreign;
            try
            {
                if (VillageAllegianceManager.IsAllegiance(s))
                {
                    if (VassalClanManager.FindEstateByVillage(s.StringId) != null) return VillageSovereignty.Vassal;
                    return VillageSovereignty.Direct;
                }
                // 原生就归玩家家族（我方城镇下属的村）⇒ 也是"我直辖"，只是**不需要补丁**
                Clan pc = Clan.PlayerClan;
                if (pc != null && s.OwnerClan == pc) return VillageSovereignty.Direct;
                // 原生村里装了骑士领（老路径：玩家自己的城下属村被封出去）
                if (VassalClanManager.FindEstateByVillage(s.StringId) != null) return VillageSovereignty.Vassal;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄主权：GetState 异常（" + SafeName(s) + "）", ex);
            }
            return VillageSovereignty.Foreign;
        }

        public static string StateName(VillageSovereignty state)
        {
            switch (state)
            {
                case VillageSovereignty.Direct: return "我直辖";
                case VillageSovereignty.Vassal: return "附庸领";
                default: return "他国/无主";
            }
        }

        // ══════════════════════ 重建 ══════════════════════

        /// <summary>
        /// 重建热点表：**只收"归附我"的村**（骑士领叠加时持有人换成附庸家族）。
        /// ⚠️ 原生就归玩家的村**不进表** —— 原生本来就算对，补丁不必碰（少动一次少一分风险）。
        /// </summary>
        public static void Rebuild()
        {
            _dirty = false;
            var map = new Dictionary<Settlement, Clan>();
            try
            {
                Clan player = Clan.PlayerClan;
                List<VillageAllegianceRecord> records = VillageAllegianceManager.Records;
                if (player == null || records == null || records.Count == 0)
                {
                    _effective = map;
                    return;
                }

                int skipped = 0;
                for (int i = 0; i < records.Count; i++)
                {
                    VillageAllegianceRecord rec = records[i];
                    if (rec == null || string.IsNullOrEmpty(rec.VillageId)) { skipped++; continue; }
                    Settlement s = VillageAllegianceManager.ResolveVillage(rec.VillageId);
                    if (s == null || !s.IsVillage) { skipped++; continue; }

                    // 主权 = 我直辖；但如果这村同时是某个附庸的骑士领 ⇒ 持有家族是附庸
                    Clan holder = player;
                    try
                    {
                        KnightEstateRecord estate = VassalClanManager.FindEstateByVillage(rec.VillageId);
                        if (estate != null)
                        {
                            Clan vassal = FindClanById(estate.VassalClanId);
                            if (vassal != null) holder = vassal;
                        }
                    }
                    catch { }
                    map[s] = holder;
                }

                _effective = map;
                MeritDebug.Log(LogTag, string.Format(
                    "[村庄主权] 判据表重建：{0} 座村按我方判定（坏条/村已不在 {1} 条）", map.Count, skipped));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("村庄主权：判据表重建异常（本次不覆盖原生）", ex);
                _effective = map;
            }
        }

        private static Clan FindClanById(string clanId)
        {
            if (string.IsNullOrEmpty(clanId)) return null;
            try
            {
                TaleWorlds.Library.MBReadOnlyList<Clan> all = Clan.All;
                if (all == null) return null;
                for (int i = 0; i < all.Count; i++)
                {
                    Clan c = all[i];
                    if (c != null && string.Equals(c.StringId, clanId, StringComparison.Ordinal)) return c;
                }
            }
            catch { }
            return null;
        }

        private static string SafeName(Settlement s)
        {
            try { if (s != null && s.Name != null) return s.Name.ToString(); } catch { }
            return "（无名）";
        }
    }
}
