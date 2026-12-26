using System;
using System.Collections.Generic;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 战斗职位的**唯一写入口**（授勋 / 撤销 / 批量测试都从这里走）。
    ///
    /// 【为什么单独一个服务】职位种类要写进 `VeteranRecord.TitleKindId`，涉及"校验 id 合法性 / 只对可授勋的档案动手 /
    ///   统一打日志"三件事；散在 MCM 按钮、面板 VM、对话里各写一份必然走样。
    ///   P2 只用到批量测试入口（让光环能验收）；P3 的「授勋流程」会复用 `Grant`。
    ///
    /// 【可授勋的对象】= `IsAlive && !IsPromoted`（晋升成侍从/英雄的档案不再带队上阵，见 `IsPromoted` 的全项目语义）
    ///   且 `LocationId == MeritDataManager.PlayerPartyLocation`（只给**在玩家主队里**的老兵任命，
    ///   驻留在荣军院/城镇的不会被算进来）。
    /// </summary>
    public static class MeritCombatRoleService
    {
        // ── ⭐ 职位名额（维护者  拍板）：**上限 = 2 × 家族等级**（等级 0~6 ⇒ 0~12 个）──
        //    · 名额数「**还活着的持有职位者**」（`CountTitledActive`）：**在役老兵 + 已晋升的侍从**都算
        //      （ 维护者第二批拍板：侍从**继承**晋升前的战斗职位、**照常生效**、**照旧吃这个名额**）；
        //      阵亡/失能的**不占名额**（`SyncPromotedSquires` 会跟着绑定英雄把档案标死）。
        //    · **只挡新增，已授的一个都不撤**（与荣军院护民队"超编不裁现役"同一个口径）。
        public const int TitleCapPerClanTier = 2;

        /// <summary>上一次任命被拒的原因（给 UI 一句话说清；没被拒就是 null）</summary>
        public static string LastGrantReject { get; private set; }

        /// <summary>家族等级（取不到按 0）</summary>
        public static int GetClanTier()
        {
            try
            {
                if (TaleWorlds.CampaignSystem.Clan.PlayerClan != null)
                    return TaleWorlds.CampaignSystem.Clan.PlayerClan.Tier;
                if (TaleWorlds.CampaignSystem.Hero.MainHero != null && TaleWorlds.CampaignSystem.Hero.MainHero.Clan != null)
                    return TaleWorlds.CampaignSystem.Hero.MainHero.Clan.Tier;
            }
            catch { }
            return 0;
        }

        /// <summary>当前职位名额上限（家族等级 × 2）</summary>
        public static int GetTitleCap()
        {
            return GetClanTier() * TitleCapPerClanTier;
        }

        /// <summary>给一名老兵任命（`kind` 为 null ⇒ 拒绝并返回 false，**绝不写一个未知 id**）</summary>
        public static bool Grant(VeteranRecord record, MeritCombatRoleKind kind)
        {
            try
            {
                if (record == null || kind == null) return false;
                if (!MeritCombatRoleData.IsValidId(kind.Id)) return false;

                // 【 新机制】战斗职位是亲兵团专属：只有未晋升的在役亲兵可以任职。
                if (!record.IsRetainer || record.IsPromoted)
                {
                    LastGrantReject = "战斗职位只属于亲兵团：只有未晋升的在役亲兵可以任职（侍从/普通士兵没有职位）";
                    return false;
                }
                if (!record.IsAlive)
                {
                    LastGrantReject = "已阵亡的亲兵不能再任命战斗职位";
                    return false;
                }

                // ⭐ 名额判定：只对"**还没战斗职位**"的档案卡（换战斗职位 / 重新授不额外占名额）
                if (string.IsNullOrEmpty(record.TitleKindId))
                {
                    int cap = GetTitleCap();
                    int used = CountTitledActive();
                    if (used >= cap)
                    {
                        LastGrantReject = string.Format(
                            "职位名额已满：家族等级 {0} ⇒ 上限 {1} 个，现在已有 {2} 个（含继承战斗职位的侍从；阵亡的不占名额）",
                            GetClanTier(), cap, used);
                        MeritModSubModule.LogInfo("[职位] 任命被拒（名额已满）：" + LastGrantReject);
                        return false;
                    }
                }

                LastGrantReject = null;
                record.TitleKindId = kind.Id;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：任命异常", ex);
                return false;
            }
        }

        /// <summary>撤销一名老兵的战斗职位（置空 ⇒ 标记回到"只显示名字"，光环不再生效）</summary>
        public static bool Revoke(VeteranRecord record)
        {
            try
            {
                if (record == null || string.IsNullOrEmpty(record.TitleKindId)) return false;
                record.TitleKindId = null;
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：撤销异常", ex);
                return false;
            }
        }


        /// <summary>
        /// 面板按钮的**共用前置判据**（战斗职位 / 战斗职位 两条线都用，口径唯一出口）。
        /// 返回 false 时 `reason` 已填好，调用方原样写日志 + 给玩家一句提示。
        /// </summary>
        /// <param name="allowPromoted">士兵面板传 false（已晋升为侍从的归「侍从档案」面板）；侍从面板传 true</param>
        public static bool CanEdit(VeteranRecord record, bool allowPromoted, out string reason)
        {
            reason = null;
            if (record == null)
            {
                reason = "没有选中档案";
                return false;
            }

            // ⚠️ 面板里"关联断裂"时会给出一条合成档案（InstanceId = display_xxx，不入数据层）
            //    ⇒ 在它身上改什么都不会保存（下次打开就没了）⇒ 直接挡住并说清怎么办。
            if (!string.IsNullOrEmpty(record.InstanceId)
                && record.InstanceId.StartsWith("display_", StringComparison.Ordinal))
            {
                reason = "这条是「读档自愈」的临时展示档案，改了不会保存 ⇒ 先存/读一次档让他重新关联";
                return false;
            }

            if (!record.IsAlive)
            {
                reason = "已阵亡的档案不再占名额，战斗职位与战斗职位都不能再改了";
                return false;
            }

            // 【 新机制】战斗职位是亲兵团专属；allowPromoted 参数保留只为兼容旧调用方，不再放行侍从。
            _ = allowPromoted;
            if (!record.IsRetainer || record.IsPromoted)
            {
                reason = "战斗职位只属于亲兵团：只有未晋升的在役亲兵可以任职";
                return false;
            }

            return true;
        }
        /// <summary>取该档案当前职位种类（未任命返回 null）</summary>
        public static MeritCombatRoleKind GetKind(VeteranRecord record)
        {
            if (record == null) return null;
            return MeritCombatRoleData.Find(record.TitleKindId);
        }

        /// <summary>
        /// 【测试入口·MCM 按钮】给玩家主队里**全部**在役老兵随机任命（用于验收头顶标记与光环）。
        /// 返回"实际改动了几条"。
        /// </summary>
        public static int GrantRandomToAll()
        {
            int changed = 0;
            int scanned = 0;
            Dictionary<string, int> byKind = new Dictionary<string, int>();
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null)
                {
                    MeritDebug.Log("职位", "[职位] 测试任命：档案列表为空，没东西可授");
                    return 0;
                }

                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null || !v.IsAlive || v.IsPromoted || !v.IsRetainer) continue;
                    if (v.LocationId != MeritDataManager.PlayerPartyLocation) continue;
                    scanned++;

                    MeritCombatRoleKind kind = MeritCombatRoleData.PickRandom();
                    if (kind == null) continue;
                    if (v.TitleKindId == kind.Id) continue;   // 已经就是这个衔 ⇒ 不算改动
                    // ⭐ 必须走唯一写入口 ⇒ 才会吃"名额 = 2 × 家族等级"的判定（满额就停手）
                    if (!Grant(v, kind)) break;
                    changed++;

                    int n;
                    byKind.TryGetValue(kind.Name, out n);
                    byKind[kind.Name] = n + 1;
                }

                MeritDebug.Log("职位", string.Format(
                    "[职位] 测试任命完成：主队在役亲兵 {0} 位 ⇒ 任命 {1} 位（{2}）；名额上限 {3}（家族等级 {4} × 2）{5}",
                    scanned, changed, DescribeKindCounts(byKind), GetTitleCap(), GetClanTier(),
                    string.IsNullOrEmpty(LastGrantReject) ? "" : "；已停手：" + LastGrantReject));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：批量任命异常", ex);
            }
            return changed;
        }

        /// <summary>把「种类 → 数量」拼成一行人话：`冲锋者×3、武器工匠×2`（空时返回"无"）</summary>
        private static string DescribeKindCounts(Dictionary<string, int> counts)
        {
            if (counts == null || counts.Count == 0) return "无";
            List<string> parts = new List<string>();
            for (int i = 0; i < MeritCombatRoleData.All.Count; i++)
            {
                string name = MeritCombatRoleData.All[i].Name;
                int n;
                if (counts.TryGetValue(name, out n) && n > 0)
                    parts.Add(string.Format("{0}×{1}", name, n));
            }
            return parts.Count > 0 ? string.Join("、", parts.ToArray()) : "无";
        }

        /// <summary>【测试入口·MCM 按钮】清掉全部战斗职位（含驻留部队的档案）</summary>
        public static int ClearAll()
        {
            int changed = 0;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return 0;

                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null || string.IsNullOrEmpty(v.TitleKindId)) continue;
                    v.TitleKindId = null;
                    changed++;
                }

                MeritDebug.Log("职位", string.Format("[职位] 已清除 {0} 位老兵的战斗职位（光环随之失效）", changed));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：清除异常", ex);
            }
            return changed;
        }

        /// <summary>
        /// **占职位名额的人数** = 已任命且**还活着**的**在役亲兵**（唯一能持有战斗职位的等级）。
        /// 阵亡/已晋升侍从/普通士兵都不占名额；名额上限仍是 2 × 家族等级。
        /// </summary>
        public static int CountTitledActive()
        {
            int n = 0;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null || !v.IsAlive || !v.IsRetainer || v.IsPromoted) continue;
                    if (string.IsNullOrEmpty(v.TitleKindId)) continue;
                    n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// 存档兼容清理（ 新机制）：清掉所有「非在役亲兵」身上的战斗职位
        /// （已晋升侍从 / 普通士兵 / 阵亡）。读档与开新档各跑一次；只改 TitleKindId，不写履历。
        /// </summary>
        public static int ClearRolesNotRetainer()
        {
            int changed = 0;
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return 0;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null || string.IsNullOrEmpty(v.TitleKindId)) continue;
                    if (v.IsRetainer && !v.IsPromoted && v.IsAlive) continue;
                    v.TitleKindId = null;
                    changed++;
                }
                if (changed > 0)
                {
                    MeritDebug.Log("职位", string.Format(
                        "[职位] 新机制清理：已收回 {0} 个非亲兵战斗职位（侍从收回 / 普通士兵无职位 / 阵亡清理）", changed));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("战斗职位：清理非亲兵职位异常", ex); }
            return changed;
        }

        // ───────────────────────── 日志用的「人话」描述（：维护者要求日志可读） ─────────────────────────
        // ⚠️ 规矩：日志一律给**人能直接读懂的东西**（中文兵种名 / 战斗职位 / 称号 / 角色名），
        //    不要把 `imp_heavy_infantry` 这种内部 id 直接甩出来 —— 出问题时维护者一眼看不出是谁。

        /// <summary>兵种 id → 中文兵种名（取不到就退回 id，并保持可检索）</summary>
        public static string DescribeTroop(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return "未知兵种";
            try
            {
                TaleWorlds.CampaignSystem.CharacterObject ch =
                    TaleWorlds.ObjectSystem.MBObjectManager.Instance != null
                        ? TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObject<TaleWorlds.CampaignSystem.CharacterObject>(troopId)
                        : null;
                if (ch != null && ch.Name != null)
                {
                    string name = ch.Name.ToString();
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }
            catch { }
            return troopId;
        }

        /// <summary>
        /// 档案 → 日志用的"人话"：`统帅「血蹄」（巴旦尼亚精锐弓手）` / 未任命时 `「血蹄」（…）` / 连名字都没有时只留兵种。
        /// </summary>
        public static string DescribeVeteran(VeteranRecord record)
        {
            if (record == null) return "（空档案）";
            string troop = DescribeTroop(record.TroopId);
            string who = !string.IsNullOrEmpty(record.CustomName)
                ? record.CustomName
                : (!string.IsNullOrEmpty(record.GivenName) ? record.GivenName : null);
            string title = MeritCombatRoleData.GetName(record.TitleKindId);

            string head;
            if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(who)) head = title + "「" + who + "」";
            else if (!string.IsNullOrEmpty(title)) head = title;
            else if (!string.IsNullOrEmpty(who)) head = "「" + who + "」";
            else return troop;

            return head + "（" + troop + "）";
        }

        /// <summary>把一次任命写成一句给玩家看的话（屏幕提示与日志共用同一句，避免两处口径不一）</summary>
        public static string DescribeGrant(VeteranRecord record, MeritCombatRoleKind kind, string customName)
        {
            string troop = record != null ? DescribeTroop(record.TroopId) : "未知兵种";
            string title = kind != null ? kind.Name : "？";
            string who = !string.IsNullOrEmpty(customName)
                ? customName
                : (record != null && !string.IsNullOrEmpty(record.GivenName) ? record.GivenName : null);
            if (string.IsNullOrEmpty(who)) return string.Format("{0}（{1}）", title, troop);
            return string.Format("{0}「{1}」（{2}）", title, who, troop);
        }
    }
}
