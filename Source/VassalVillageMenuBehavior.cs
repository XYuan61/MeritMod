using System;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领 · 村庄菜单】—— 在原生 `village` 菜单里加两项（，闭环补口）。
    ///
    ///   ① 「骑士领：XX家族（村贵族家）」= **只读标注**（点击弹一条屏幕消息：宗主 / 等级 / 驻军 / 纳贡 / 家族战功）；
    ///   ② 「管理骑士领驻军（k/上限）」= **驻军放兵的唯一入口**（打开原生部队管理界面）。
    ///
    /// ⚠️⚠️ **为什么②必不可少**：骑士领驻军是 `CustomPartyComponent`（普通部队），
    ///   而原生「管理驻军」界面只认城镇的 `Town.GarrisonParty` ⇒ **村庄驻军没有别的界面能往里放兵**
    ///   （不补这项，驻军会永远是 0 人 ⇒ 整条"驻军"链路验不了）。
    ///
    /// 注册方式照 `MeritHallAdjustMenuBehavior` / 英灵殿那套：`OnSessionLaunched` + `starter.AddGameMenuOption("village", …)`；
    /// ⚠️ 菜单项正文在 **condition** 里用 `args.Text` 动态设置（原生 `MenuCallbackArgs.Text` 就是干这个的）。
    /// </summary>
    internal sealed class VassalVillageMenuBehavior : CampaignBehaviorBase
    {
        /// <summary>日志标签（搜 `[骑士领]`）</summary>
        public const string LogTag = "骑士领";

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            try
            {
                if (!MeritModSettings.VassalSystemOn)
                {
                    MeritDebug.Log(LogTag, "[骑士领] 附庸家族功能总开关已关闭 ⇒ 村庄菜单项未注册");
                    return;
                }

                starter.AddGameMenuOption("village", "vassal_estate_info", "骑士领",
                    InfoCondition, InfoConsequence);
                starter.AddGameMenuOption("village", "vassal_estate_garrison", "管理骑士领驻军",
                    GarrisonCondition, GarrisonConsequence);

                MeritDebug.Log(LogTag, "[骑士领] 村庄菜单项已注册：骑士领标注 / 管理骑士领驻军");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalVillageMenuBehavior.OnSessionLaunched异常", ex);
            }
        }

        // ══════════════════════ 共用 ══════════════════════

        /// <summary>当前村庄对应的骑士领记录（不是骑士领 ⇒ null）—— 两项共用一个判据</summary>
        private static KnightEstateRecord CurrentEstate()
        {
            try
            {
                Settlement s = Settlement.CurrentSettlement;
                if (s == null) return null;
                return VassalClanManager.FindEstateByVillage(s.StringId);
            }
            catch { return null; }
        }

        private static string Display(VassalClanRecord v)
        {
            if (v == null) return "（空）";
            try
            {
                Clan clan = VassalClanManager.ResolveClan(v.ClanId);
                if (clan != null && clan.Name != null) return clan.Name.ToString();
            }
            catch { }
            return string.IsNullOrEmpty(v.ClanNameSnapshot) ? "（未命名家族）" : v.ClanNameSnapshot;
        }

        // ══════════════════════ ① 只读标注 ══════════════════════

        private bool InfoCondition(MenuCallbackArgs args)
        {
            try
            {
                KnightEstateRecord estate = CurrentEstate();
                if (estate == null) return false;
                VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                if (vassal == null || !vassal.IsActive) return false;

                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                args.Text = new TextObject(string.Format("骑士领：{0}（{1}）",
                    Display(vassal), VassalFamilyRankService.GetRankName(vassal.FamilyRank)));
                return true;
            }
            catch { return false; }
        }

        private void InfoConsequence(MenuCallbackArgs args)
        {
            try
            {
                KnightEstateRecord estate = CurrentEstate();
                if (estate == null) return;
                VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                if (vassal == null) return;

                Settlement s = Settlement.CurrentSettlement;
                int garrison = VassalEstateGarrisonService.CountGarrison(s);
                int cap = VassalEstateGarrisonService.GetPartySizeLimit(estate);
                int pct = (int)Math.Round(vassal.TributeRatio * 100f);

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "骑士领「{0}」：{1}（{2}）｜宗主：玩家家族｜驻军 {3}/{4}｜纳贡 {5}%｜家族战功 {6}",
                    estate.DisplayName, Display(vassal), VassalFamilyRankService.GetRankName(vassal.FamilyRank),
                    garrison, cap, pct, vassal.FamilyMerit)));

                MeritDebug.Log(LogTag, string.Format(
                    "[骑士领] 查看骑士领：{0}｜家族 {1}（{2}）｜驻军 {3}/{4}｜纳贡 {5}%｜战功 {6}",
                    estate.DisplayName, Display(vassal), VassalFamilyRankService.GetRankName(vassal.FamilyRank),
                    garrison, cap, pct, vassal.FamilyMerit));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalVillageMenuBehavior.InfoConsequence异常", ex);
            }
        }

        // ══════════════════════ ② 管理驻军（放兵入口）══════════════════════

        private bool GarrisonCondition(MenuCallbackArgs args)
        {
            try
            {
                KnightEstateRecord estate = CurrentEstate();
                if (estate == null) return false;
                VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                if (vassal == null || !vassal.IsActive) return false;

                Settlement s = Settlement.CurrentSettlement;
                args.optionLeaveType = GameMenuOption.LeaveType.Manage;
                args.Text = new TextObject(string.Format("管理骑士领驻军（{0}/{1}）",
                    VassalEstateGarrisonService.CountGarrison(s),
                    VassalEstateGarrisonService.GetPartySizeLimit(estate)));
                return true;
            }
            catch { return false; }
        }

        private void GarrisonConsequence(MenuCallbackArgs args)
        {
            try
            {
                KnightEstateRecord estate = CurrentEstate();
                if (estate == null) return;
                VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                Settlement s = Settlement.CurrentSettlement;

                MobileParty party = VassalEstateGarrisonService.EnsureGarrison(vassal, estate, s);
                if (party == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage("骑士领驻军建立失败，详见运行日志。"));
                    return;
                }

                MeritDebug.Log(LogTag, string.Format("[骑士领] 打开驻军管理界面：{0}（{1} 人 / 上限 {2}）",
                    party.StringId, party.MemberRoster != null ? party.MemberRoster.TotalManCount : 0,
                    VassalEstateGarrisonService.GetPartySizeLimit(estate)));

                PartyScreenHelper.OpenScreenAsManageTroops(party);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalVillageMenuBehavior.GarrisonConsequence异常", ex);
            }
        }
    }
}
