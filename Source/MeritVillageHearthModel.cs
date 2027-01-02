using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 村庄**户数增长**（`Village.Hearth` 的每日变化）模型接管：
    /// 在原生算出的 `CalculateHearthChange` 上，追加一行**荣军院乐师**的贡献。
    ///
    /// 【为什么走模型接管，不自己每天 `Hearth += 2`】
    ///   反编译实证（v1.4 `Village.cs:226`）：原生每日就是 `Hearth += HearthChange`，
    ///   而 `HearthChange` 来自 `Campaign.Current.Models.SettlementProsperityModel.CalculateHearthChange(this)`；
    ///   同一个值还被 `HearthChangeExplanation` 拿去给村庄界面显示明细。
    ///   ⇒ 走模型 = 数值真的进结算，而且**玩家在村庄界面上能看见这一行**；
    ///   自己 `+=` 只改数字、界面上看不出来，还可能被后来的原生结算覆盖。
    ///
    /// 【接链】照 `MeritSettlementLoyaltyModel` 的同一套：先问上家（别的繁荣度 mod），
    ///   上家存在就问它、否则 `base.`；`[ThreadStatic]` 重入守卫防上家反过来读我们自己。
    ///   ⛔ 直接 `base.` 会把别的 mod 的模型**静默停用**。
    ///
    /// ⚠️ **本方法会被 UI 反复调用**（`HearthChangeExplanation` / 村庄管理面板）⇒ 必须纯计算 + 读缓存，
    ///   绝不在里面产生副作用。修正值来自 `MeritTavernRoleService.GetMusicianHearthBonus`（只读岗位占用）。
    /// </summary>
    public class MeritVillageHearthModel : DefaultSettlementProsperityModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateProsperityChange;
        public override ExplainedNumber CalculateProsperityChange(Town fortification, bool includeDescriptions = false)
        {
            if (_fw_CalculateProsperityChange) return base.CalculateProsperityChange(fortification, includeDescriptions);
            SettlementProsperityModel p = null;
            try { p = BaseModel; if (p is MeritVillageHearthModel) p = null; } catch { }
            if (p == null) return base.CalculateProsperityChange(fortification, includeDescriptions);
            bool prev = _fw_CalculateProsperityChange;
            _fw_CalculateProsperityChange = true;
            try { return p.CalculateProsperityChange(fortification, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 SettlementProsperityModel.CalculateProsperityChange 异常（回落原生）", ex);
                return base.CalculateProsperityChange(fortification, includeDescriptions);
            }
            finally { _fw_CalculateProsperityChange = prev; }
        }

        [ThreadStatic] private static int _chainDepth;

        /// <summary>每村最后一次打「乐师加成」日志的游戏日（防每帧刷屏）</summary>
        private static readonly System.Collections.Generic.Dictionary<string, int> LoggedDay =
            new System.Collections.Generic.Dictionary<string, int>();

        private SettlementProsperityModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                SettlementProsperityModel b = BaseModel;
                if (b == null || b is MeritVillageHearthModel) return null;
                return b;
            }
            catch { return null; }
        }

        private ExplainedNumber FwdCalculateHearthChange(Village village, bool includeDescriptions)
        {
            SettlementProsperityModel p = Prev();
            if (p == null) return base.CalculateHearthChange(village, includeDescriptions);
            _chainDepth++;
            try { return p.CalculateHearthChange(village, includeDescriptions); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 SettlementProsperityModel.CalculateHearthChange异常（回落原生）", ex);
                return base.CalculateHearthChange(village, includeDescriptions);
            }
            finally { _chainDepth--; }
        }

        /// <summary>明细里那一行的名字（纯中文，禁止 Markdown 记号）</summary>
        private static readonly TextObject MusicianHearthText =
            new TextObject(MeritTavernRoleService.MusicianHearthText);

        public override ExplainedNumber CalculateHearthChange(Village village, bool includeDescriptions = false)
        {
            ExplainedNumber result = FwdCalculateHearthChange(village, includeDescriptions);

            // ⚠️ 整段兜底：本方法抛异常 = 村庄户数界面整个打不出来（比不加这一行严重得多）
            try
            {
                if (village != null)
                {
                    int bonus = MeritTavernRoleService.GetMusicianHearthBonus(village.Settlement);
                    if (bonus > 0)
                    {
                        result.Add(bonus, MusicianHearthText);
                        // ⚠️ 本方法**每帧**都会被 UI / 日结调用 ⇒ 日志必须按天去重，
                        //    否则一秒钟能刷几十行。每天第一次算到这个村时打一条，维护者能直接看到 +2 在不在。
                        try
                        {
                            int day = 0;
                            try { day = MeritDataManager.GetCurrentDay(); } catch { }
                            string sid = village.Settlement != null ? village.Settlement.StringId : null;
                            if (day > 0 && !string.IsNullOrEmpty(sid))
                            {
                                int prev;
                                if (!LoggedDay.TryGetValue(sid, out prev) || prev != day)
                                {
                                    LoggedDay[sid] = day;
                                    string vname = village.Name != null ? village.Name.ToString() : sid;
                                    MeritModSubModule.LogInfo(string.Format(
                                        "[乐师] {0} 户数 +{1}/天（当前 {2} 户）—— 已并入村庄繁荣度模型",
                                        vname, bonus, village.Hearth));
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritVillageHearthModel.CalculateHearthChange异常", ex);
            }

            return result;
        }
    }
}
