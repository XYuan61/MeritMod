using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【战斗职位】面板的**数据层**（ 维护者要求：「显示当前的总职位加成」）。
    /// **纯只读**：不改任何数据、不碰存档。
    ///
    /// ⚠️ 两条口径必须分清（面板里也会写出来，免得误读）：
    /// · **合计增益**（面板主体）= 按「这些持有职位者在**同一编队**里」算，**同一属性取最强**（与战斗中完全同一套叠加规则）；
    /// · 战斗中真实生效时是**按编队分别发**的 ⇒ 同一项在不同编队可能不一样；
    ///   面板底部会给出「本场实际覆盖人数」作对照。
    ///
    /// ⚠️ 数值算法**一律复用 `MeritCombatRoleAuraBehavior`**（`BuildSingleBuff` / `Accumulate` / `DescribeHolderEffect`），
    ///    绝不在这里另写一套 —— 否则面板显示会和实战不一致（这正是"两处各写一遍公式"的老坑）。
    /// </summary>
    public static class MeritCombatRoleOverviewService
    {
        /// <summary>全部持有职位档案（存活 + 阵亡都给，调用方自己筛）</summary>
        public static List<VeteranRecord> BuildRoster()
        {
            var list = new List<VeteranRecord>();
            try
            {
                List<VeteranRecord> all = MeritDataManager.Veterans;
                if (all == null) return list;
                for (int i = 0; i < all.Count; i++)
                {
                    VeteranRecord v = all[i];
                    if (v == null || string.IsNullOrEmpty(v.TitleKindId)) continue;
                    // ：战斗职位只归亲兵团；名单只列在役亲兵
                    if (!v.IsRetainer || v.IsPromoted) continue;
                    list.Add(v);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：读取名册异常", ex);
            }
            return list;
        }

        /// <summary>
        /// 取该档案的"形象"：侍从/英雄用**本人**，普通士兵用**兵种模板**；取不到返回 null（该行不进列表，不显示假数据）。
        /// </summary>
        public static CharacterObject ResolveCharacter(VeteranRecord rec)
        {
            try
            {
                if (rec == null) return null;

                // 已晋升（侍从/英雄档案）：用绑定英雄的 CharacterObject
                if (!string.IsNullOrEmpty(rec.BoundHeroStringId))
                {
                    Hero hero = MeritDataManager.FindBoundHero(rec.BoundHeroStringId);
                    if (hero != null && hero.CharacterObject != null) return hero.CharacterObject;
                }

                // 普通士兵：按兵种 id 取模板
                if (string.IsNullOrEmpty(rec.TroopId)) return null;
                if (MBObjectManager.Instance == null) return null;
                return MBObjectManager.Instance.GetObject<CharacterObject>(rec.TroopId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：取兵种形象异常", ex);
                return null;
            }
        }

        /// <summary>名额一行（上限 = 2 × 家族等级；已用 = 还活着的持有职位者）</summary>
        public static string BuildQuotaText()
        {
            try
            {
                int cap = MeritCombatRoleService.GetTitleCap();
                int tier = MeritCombatRoleService.GetClanTier();
                int used = MeritCombatRoleService.CountTitledActive();
                int left = cap - used;
                if (left < 0) left = 0;
                return string.Format("亲兵职位名额：{0}/{1}（家族等级 {2} × 2）／剩余 {3}", used, cap, tier, left);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：名额统计异常", ex);
                return "名额：统计失败（见运行日志）";
            }
        }

        /// <summary>选中者自己的职位信息（多行）</summary>
        public static string BuildHolderText(VeteranRecord rec)
        {
            var sb = new StringBuilder();
            try
            {
                if (rec == null) return "";
                MeritCombatRoleKind kind = MeritCombatRoleData.Find(rec.TitleKindId);

                sb.AppendLine(string.Format("职位：{0}", kind != null ? kind.Name : "（未知 id，老档？）"));
                sb.AppendLine();
                sb.AppendLine(string.Format("战功：{0}（档 {1} 倍）", rec.MeritScore, MeritCombatRoleAuraBehavior.TierFactor(rec)));
                sb.AppendLine();
                sb.AppendLine(string.Format("本人效果：{0}", MeritCombatRoleAuraBehavior.DescribeHolderEffect(rec)));
                sb.AppendLine();
                sb.AppendLine(kind != null && kind.SelfOnly
                    ? "作用范围：只加本人（六条全吃 + 上三路熟练度）"
                    : "作用范围：他所在的整个编队（无距离判定）");
                sb.AppendLine();
                sb.AppendLine(rec.IsPromoted
                    ? string.Format("身份：已晋升（{0}）", MeritCombatRoleService.DescribeVeteran(rec))
                    : (rec.IsRetainer ? "身份：在役亲兵" : "身份：普通士兵（无战斗职位）"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：生成职位信息异常", ex);
            }
            return sb.ToString();
        }

        /// <summary>
        /// ⭐ **总职位加成**（面板主体）：把每位持有职位者算成"自己那一条"，再**逐属性取最强**（与战斗中同一规则）。
        /// 每条都标出"是哪位在起作用"，这样一眼能看出该给谁升档。
        /// </summary>
        public static string BuildSummaryText()
        {
            var sb = new StringBuilder();
            try
            {
                MeritModSettings cfg = MeritModSettings.Instance;
                float scale = cfg != null ? cfg.MeritCombatRolePowerScale / 100f : 1f;

                List<VeteranRecord> roster = BuildRoster();
                if (roster.Count == 0)
                {
                    sb.AppendLine("当前没有任何持有职位者。");
                    return sb.ToString();
                }

                // 逐属性取最强（同时记下"谁最强"）—— 数值本身来自 MeritCombatRoleAuraBehavior.BuildSingleBuff
                float speed = 1f, melee = 0f, armor = 0f, acc = 1f, reload = 1f, health = 0f, mount = 1f;
                string speedWho = null, meleeWho = null, armorWho = null, accWho = null, reloadWho = null, healthWho = null, mountWho = null;
                var selfOnly = new List<string>();

                for (int i = 0; i < roster.Count; i++)
                {
                    VeteranRecord rec = roster[i];
                    MeritCombatRoleKind kind = MeritCombatRoleData.Find(rec.TitleKindId);
                    if (kind == null) continue;

                    int factor = MeritCombatRoleAuraBehavior.TierFactor(rec);
                    MeritCombatRoleBuff one = MeritCombatRoleAuraBehavior.BuildSingleBuff(kind, factor, scale, rec);
                    if (one == null) continue;

                    string who = string.Format("{0}「{1}」（档 {2}）", kind.Name, ShortName(rec), factor);

                    if (kind.SelfOnly)
                    {
                        selfOnly.Add(string.Format("{0}：六条全吃 + 上三路熟练度", who));
                        continue;   // 只加本人 ⇒ 不计入"编队合计"
                    }

                    if (one.SpeedMult > speed) { speed = one.SpeedMult; speedWho = who; }
                    if (one.MeleeDamageAdd > melee) { melee = one.MeleeDamageAdd; meleeWho = who; }
                    if (one.ArmorAdd > armor) { armor = one.ArmorAdd; armorWho = who; }
                    if (one.AccuracyMult < acc) { acc = one.AccuracyMult; accWho = who; }
                    if (one.ReloadMult > reload) { reload = one.ReloadMult; reloadWho = who; }
                    if (one.HealthAdd > health) { health = one.HealthAdd; healthWho = who; }
                    if (one.MountSpeedMult > mount) { mount = one.MountSpeedMult; mountWho = who; }
                }

                sb.AppendLine(string.Format("【总职位加成】同一属性取最强、编队内不叠加（基础数值 × MCM 强度 {0}%）",
                    cfg != null ? cfg.MeritCombatRolePowerScale : 100));
                sb.AppendLine();
                if (speedWho != null) sb.AppendLine(string.Format("· 移速 ×{0:F3}　← {1}", speed, speedWho));
                if (meleeWho != null) sb.AppendLine(string.Format("· 近战伤害 ×{0:F2}　← {1}", 1f + melee, meleeWho));
                if (armorWho != null) sb.AppendLine(string.Format("· 护甲 每部位 +{0:F0}（四部位共 +{1:F0}）　← {2}", armor, armor * 4f, armorWho));
                if (accWho != null) sb.AppendLine(string.Format("· 命中散布 ×{0:F3}（越小越准）　← {1}", acc, accWho));
                if (reloadWho != null) sb.AppendLine(string.Format("· 装填速度 ×{0:F2}　← {1}", reload, reloadWho));
                if (healthWho != null) sb.AppendLine(string.Format("· 血量上限 +{0:F0}　← {1}", health, healthWho));
                if (mountWho != null) sb.AppendLine(string.Format("· 骑乘速度 ×{0:F2}（马速与起步）　← {1}", mount, mountWho));
                if (speedWho == null && meleeWho == null && armorWho == null && accWho == null
                    && reloadWho == null && healthWho == null && mountWho == null)
                {
                    sb.AppendLine("（当前持有职位者全是「只加本人」的种类，编队合计为空）");
                }

                sb.AppendLine();
                if (selfOnly.Count > 0)
                {
                    sb.AppendLine("【只加本人】");
                    for (int i = 0; i < selfOnly.Count; i++) sb.AppendLine("· " + selfOnly[i]);
                }

                sb.AppendLine();
                sb.AppendLine("⚠️ 实战中这些加成是**按编队分别发**的（同编队才一起吃）⇒ 上面的合计是「若同一编队」的上限；");
                sb.AppendLine("   未被任何持有职位者覆盖的编队拿不到（落单的老兵只加自己）。");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：生成总增益异常", ex);
                sb.AppendLine("总增益生成失败，请看运行日志。");
            }
            return sb.ToString();
        }

        /// <summary>战斗中的实时一行（不在战斗里就返回空串）</summary>
        public static string BuildLiveText()
        {
            try
            {
                if (TaleWorlds.MountAndBlade.Mission.Current == null) return "";
                if (!MeritCombatRoleAuraState.HasAny) return "本场：光环已挂载，但暂时没人吃到（老兵可能还没进编队）";
                return string.Format("本场实际：光环覆盖我方 {0} 人（按编队分别生效）", MeritCombatRoleAuraState.Count);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战斗职位：读取本场状态异常", ex);
                return "";
            }
        }

        /// <summary>档案的短名字（称号/角色名 → 兵种中文名兜底），日志与面板共用</summary>
        private static string ShortName(VeteranRecord rec)
        {
            if (rec == null) return "?";
            if (!string.IsNullOrEmpty(rec.DisplayName)) return rec.DisplayName;
            return MeritCombatRoleService.DescribeTroop(rec.TroopId);
        }
    }
}
