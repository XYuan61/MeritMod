using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// ⛔ **已停用（，维护者改口径）**：本服务原来是「每天把三级院贵族头人的志愿兵池整池换成贵族基础兵」。
    ///    新口径 = 池子刷新时按原生填「**他兵种树的一级兵**」，之后交给头人增益驱动原生逐级升级
    ///    （见 `MeritVolunteerModel.GetBasicVolunteer` / `MaxVolunteerTier` + `MeritTroopTreeService`）
    ///    ⇒ 整池改写反而会打断原生节奏，所以 `MeritCampaignBehavior` 里的每日调用**已停掉**。
    ///    文件保留不删（静默归档）；要回滚只需把那一行恢复。
    ///
    /// 【荣军院贵族头人的兵源补全】—— 配合 `MeritVolunteerModel` 的模块 E-2。
    ///
    /// <para>**为什么必须补这一层**：模块 E-2 只改 `VolunteerModel.GetBasicVolunteer`，
    /// 而它**只在权贵池填充空槽时被调用**（`RecruitmentCampaignBehavior.UpdateVolunteersOfNotablesInSettlement`）。
    /// 池子里**已经躺着**的平民兵不会被替换 —— 它们只会沿**平民线**的 `UpgradeTargets` 向上爬，
    /// **永远变不成贵族兵**。⇒ 6 个槽若早被平民兵占满（开了很久的档几乎必然如此），
    /// 「贵族头人产贵族兵」就要等这些兵被**一个个招走**才逐格生效，慢到等于没有。</para>
    ///
    /// <para>**本服务做的事**：每天把**三级及以上荣军院**里**贵族头人**的志愿兵池
    /// 整体换成「该头人自己文化的贵族兵」，让这条兵源**立刻可用**。</para>
    ///
    /// <para>**边界**：只碰我们自己的头人（`IsHallHeadman` + `SquireInfo.IsNobleHeadman`），
    /// 原生权贵、平民头人一概不动（平民头人按模块 C 走生产路线）。
    /// 换进去的兵与模块 E-2 会新填的兵**完全同款**（同一个 `Culture.EliteBasicTroop`），
    /// 所以之后原生的每日升级会继续沿贵族线往上爬，不会打架。</para>
    /// </summary>
    internal static class MeritHallNobleVolunteerService
    {
        /// <summary>每日兜底（由 `MeritCampaignBehavior.OnDailyTick` 调）</summary>
        public static void DailyTick()
        {
            try
            {
                List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null) continue;
                    if (rec.Level < 3) continue;   // 模块 E-2 只在三级及以上生效，低于三级不碰

                    Settlement s = FindSettlement(rec.SettlementId);
                    if (s == null || s.Notables == null) continue;

                    for (int k = 0; k < s.Notables.Count; k++)
                    {
                        Hero h = s.Notables[k];
                        if (h == null) continue;
                        if (!MeritHallStationService.IsHallHeadman(h)) continue;   // 只认我们驻留的头人

                        SquireInfo info = SquireManager.GetSquireByHero(h);
                        if (info == null || !info.IsNobleHeadman) continue;        // 贵族头人才有这条增益

                        CharacterObject elite = h.Culture != null ? h.Culture.EliteBasicTroop : null;
                        if (elite == null) continue;   // 该文化没有贵族兵 ⇒ 维持原样，不崩

                        int filled = FillPool(h, elite);
                        if (filled > 0)
                        {
                            MeritDebug.Log("荣军院", string.Format(
                                "[荣军院] {0} 贵族头人 {1} 志愿兵池补入贵族兵 {2} ×{3}（模块E-2 立即生效）",
                                rec.SettlementId ?? "?", h.StringId, elite.StringId, filled));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallNobleVolunteerService.DailyTick异常", ex);
            }
        }

        /// <summary>把池子里「不是目标贵族兵」的槽位换成它；返回换了几格</summary>
        private static int FillPool(Hero notable, CharacterObject elite)
        {
            int n = 0;
            try
            {
                CharacterObject[] pool = notable.VolunteerTypes;
                if (pool == null) return 0;
                for (int i = 0; i < pool.Length; i++)   // ⚠️ 定长 `CharacterObject[6]`，但必须判 Length（老档/mod 可能更短）
                {
                    if (pool[i] == elite) continue;
                    pool[i] = elite;
                    n++;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallNobleVolunteerService.FillPool异常", ex);
            }
            return n;
        }

        private static Settlement FindSettlement(string settlementId)
        {
            if (string.IsNullOrEmpty(settlementId)) return null;
            try
            {
                foreach (Settlement s in Settlement.All)
                {
                    if (s != null && s.StringId == settlementId) return s;
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallNobleVolunteerService.FindSettlement异常", ex);
            }
            return null;
        }
    }
}
