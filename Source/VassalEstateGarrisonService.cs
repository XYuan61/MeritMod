using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 【骑士领驻军】—— 附庸家族在骑士领里的固定驻军（，闭环第三批）。
    ///
    /// 【做法与荣军院驻军**同源**（照 `MeritHallGarrisonService` 的第二版实现）】
    ///   · ⚠️⚠️ **绝不用原生 `GarrisonPartyComponent`**：原生到处假设"驻军必在城镇里"，
    ///     会裸访问 `CurrentSettlement.Town` ⇒ **原生访问违例 0xC0000005**（荣军院那边用三次崩溃换来的教训）。
    ///     一律用 `CustomPartyComponent`（`IsCustomParty == true`）= 一支**停在村里的普通部队**。
    ///   · **参战**：`CustomPartyComponent` 仍在 `Settlement.Parties` 里、`MapFaction` 与村庄一致
    ///     ⇒ 村庄被劫掠时**原生会把它算作防御方**（玩法天然成立，零代码）。
    ///   · **存档**：`CustomPartyComponent` 是原生可存档类型（`SaveableCampaignTypeDefiner` 已登记）
    ///     ⇒ 部队本身随档走，我们**不需要为它存任何东西**。
    ///   · **军饷**：原生只给 `clan.Fiefs`（= Town）结算工资，村庄驻军不进那份账
    ///     ⇒ 由 `PayWagesDaily()` 按**原生口径**（`Models.PartyWageModel.GetTotalWage`）算、
    ///     从**附庸家族金库**（= 始祖 `Hero.Gold`）扣；不够**只告警、绝不减员**。
    ///   · **粮草**：⚠️ **本轮豁免**（骑士领是本地人守本村；荣军院那套是"外来伤残侍从要吃饭"，
    ///     且要从贮藏处扣粮 —— 骑士领没有对应库房，硬做会动到村民库房）⇒ 只扣军饷。
    /// </summary>
    internal static class VassalEstateGarrisonService
    {
        /// <summary>日志标签（搜 `[骑士领驻军]`）</summary>
        public const string LogTag = "骑士领驻军";

        /// <summary>驻军部队显示名（`CustomPartyComponent.Name => _name`）</summary>
        private const string GarrisonDisplayName = "骑士领驻军";

        /// <summary>今天已经因为"军饷不够"告警过的骑士领（避免刷屏，每天一场）</summary>
        private static readonly HashSet<string> _wageWarnedToday = new HashSet<string>();

        // ══════════════════════ 上限 ══════════════════════

        /// <summary>骑士领驻军人数上限（策划 §3.1：1/2/3 级 = 50 / 100 / 150；**唯一出口**）</summary>
        public static int GetPartySizeLimit(KnightEstateRecord estate)
        {
            if (estate == null) return KnightEstateRecord.GetGarrisonLimitForLevel(1);
            return estate.GarrisonLimit > 0
                ? estate.GarrisonLimit
                : KnightEstateRecord.GetGarrisonLimitForLevel(estate.Level);
        }

        // ══════════════════════ 查询 ══════════════════════

        /// <summary>
        /// 这支部队是不是**某个骑士领的驻军**。
        /// ⚠️ 不能用 StringId 判（`CustomPartyComponent` 的 StringId 是原生写死的 `quest_party_template_N`）
        ///   ⇒ 用「自建队 + `HomeSettlement` 是骑士领村」（与荣军院 `IsHallGarrison` 同款锚点）。
        /// </summary>
        public static bool IsEstateGarrison(MobileParty mp, Settlement village)
        {
            if (mp == null || village == null) return false;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return false;
                if (VassalClanManager.FindEstateByVillage(village.StringId) == null) return false;
                // ⛔ 原生任务队伍也挂在任务村上（牧场任务事故）⇒ 任务队 + 非本类命名都不认
                if (mp.IsCurrentlyUsedByAQuest) return false;
                if (!HasEstateGarrisonMark(mp)) return false;
                Settlement home = mp.HomeSettlement;
                return home != null && home.StringId == village.StringId;
            }
            catch { return false; }
        }

        /// <summary>这支部队是不是**任意**骑士领的驻军（不需要传村庄；供档案位置解析 / 上限模型用）</summary>
        public static bool IsEstateGarrison(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return false;
                if (mp.IsCurrentlyUsedByAQuest) return false;   // 原生任务队伍不是我们的（牧场任务事故）
                if (!HasEstateGarrisonMark(mp)) return false;   // 只认我们自己命名的「骑士领驻军」
                Settlement home = mp.HomeSettlement;
                return home != null && VassalClanManager.FindEstateByVillage(home.StringId) != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// 是不是**我们建的**骑士领驻军（正标记 = 建队时写死的显示名 `骑士领驻军`）。
        /// ⚠️ 原生任务队伍同样是 `CustomPartyComponent` + `HomeSettlement` 挂任务村
        ///   （牧场任务牧民队被误撤、任务失败）⇒ 必须带只有我们会写的名字。
        /// </summary>
        private static bool HasEstateGarrisonMark(MobileParty mp)
        {
            try
            {
                // 读组件自己的名字（`mp.Name` 优先返回 `Party.CustomName`，那可能被别人改过）
                CustomPartyComponent cc = mp.PartyComponent as CustomPartyComponent;
                TextObject n = cc != null ? cc.Name : null;
                if (n == null) return false;
                return string.Equals(n.ToString(), GarrisonDisplayName, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>取该骑士领村当前的驻军部队（没有返回 null）</summary>
        public static MobileParty GetGarrison(Settlement village)
        {
            if (village == null) return null;
            try
            {
                foreach (MobileParty mp in MobileParty.All)
                {
                    if (IsEstateGarrison(mp, village)) return mp;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// **供 `MeritPartySizeLimitModel` 用**：是骑士领驻军 ⇒ 返回它的上限（&gt;0）；否则返回 0（表示"不归我管"）。
        /// ⚠️ 这个"返回 0 = 不是我"的约定与荣军院 `GetGarrisonPartySizeLimit` 完全一致，别改成返回负数。
        /// </summary>
        public static int GetGarrisonPartySizeLimit(MobileParty mp)
        {
            if (mp == null) return 0;
            try
            {
                if (!mp.IsActive || !mp.IsCustomParty) return 0;
                Settlement home = mp.HomeSettlement;
                if (home == null) return 0;
                KnightEstateRecord estate = VassalClanManager.FindEstateByVillage(home.StringId);
                if (estate == null) return 0;
                return GetPartySizeLimit(estate);
            }
            catch { return 0; }
        }

        /// <summary>该骑士领村的驻军人数</summary>
        public static int CountGarrison(Settlement village)
        {
            try
            {
                MobileParty mp = GetGarrison(village);
                return mp != null && mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
            }
            catch { return 0; }
        }

        // ══════════════════════ 撤编 / 随迁（ 深夜新增，维护者拍板）══════════════════════

        /// <summary>
        /// 把该村的驻军**整队撤编**（该村没有驻军 ⇒ 返回 0，**不算失败**）。
        ///
        /// ⚠️⚠️ **必须在"骑士领记录被移除之前"调用** —— `IsEstateGarrison` 是靠
        ///   `FindEstateByVillage(mp.HomeSettlement)` 认亲的（`HomeSettlement` 只读、改不了），
        ///   Estate 一旦被移除，那支部队就**再也认不出来** ⇒ 变成停在旧村的"**失联孤儿部队**"：
        ///   不扣军饷、任何面板都不显示它、却还占着村子吃粮。⇒ 这就是"收回封地"原先漏掉的那一步。
        /// </summary>
        public static int DismissGarrison(Settlement village, out string detail)
        {
            MobileParty mp = GetGarrison(village);
            if (mp == null) { detail = "该村没有驻军。"; return 0; }
            return DismissGarrison(mp, out detail);
        }

        /// <summary>
        /// 撤编**指定**的驻军部队（直接收引用 —— 供"搬迁"在骑士领记录已经移除之后仍然能收尾）。
        /// ⚠️ 与荣军院 `MeritHallGarrisonService` 同款：销毁后**必须回读 `IsActive` 校验**，
        ///   否则会静默留下一支"半死"的部队（这也是那边用三次崩溃换来的纪律）。
        /// </summary>
        public static int DismissGarrison(MobileParty mp, out string detail)
        {
            detail = "";
            if (mp == null) { detail = "驻军部队为空。"; return 0; }
            int men = 0;
            try
            {
                try { if (mp.MemberRoster != null) men = mp.MemberRoster.TotalManCount; } catch { }
                string id = mp.StringId;
                DestroyPartyAction.Apply(null, mp);

                if (mp.IsActive)
                {
                    MeritModSubModule.LogError(
                        string.Format("{0} 撤编后仍处于活跃状态 ⇒ DestroyPartyAction 未生效", id),
                        new InvalidOperationException("vassal estate garrison still active after DestroyPartyAction"));
                    detail = "撤编未生效（详见运行日志）";
                    return men;
                }

                detail = string.Format("驻军 {0} 人已撤编", men);
                MeritDebug.Log(LogTag, string.Format("驻军撤编：{0}（{1} 人）", id, men));
                return men;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateGarrisonService.DismissGarrison异常", ex);
                detail = "撤编异常（详见运行日志）";
                return men;
            }
        }

        /// <summary>
        /// **把旧驻军的兵整队搬到新村驻军**（骑士领"移动"用，维护者拍板"跟着搬、兵一个不丢"）。
        ///
        /// ⚠️ 顺序**不能反**：先把兵写进新队 ⇒ 再销毁旧队。反过来的话，兵会跟着旧队一起消失。
        /// ⚠️ 上限按**新驻军**算（等级相同 ⇒ 上限相同；超出部分随旧队撤编，并在日志里写明人数）。
        /// ⚠️ 调用前提：新村驻军已建好（`TryGrantEstate` 里会 `EnsureGarrison`）；万一没建起来，
        ///   这里**自己补建一次**，仍失败则把旧队撤编并把这件事**当错误报出来**（绝不静默丢兵）。
        /// </summary>
        public static int TransferTroops(Settlement newVillage, MobileParty oldParty, out string detail)
        {
            detail = "";
            if (oldParty == null) { detail = "旧驻军部队为空（本来就没有驻军）"; return 0; }
            try
            {
                MobileParty target = GetGarrison(newVillage);
                if (target == null)
                {
                    KnightEstateRecord estate = VassalClanManager.FindEstateByVillage(newVillage.StringId);
                    VassalClanRecord vassal = estate != null ? VassalClanManager.FindByClanId(estate.VassalClanId) : null;
                    if (estate != null && vassal != null) target = EnsureGarrison(vassal, estate, newVillage);
                }
                if (target == null || target == oldParty)
                {
                    string ignore;
                    DismissGarrison(oldParty, out ignore);
                    MeritModSubModule.LogError("骑士领搬迁：新村驻军未能建立 ⇒ 旧驻军只能撤编",
                        new InvalidOperationException("target garrison is null or same as old"));
                    detail = "新村驻军未能建立，旧驻军已撤编";
                    return 0;
                }

                // 先把旧队名册**读出来**（下面要一边写新队一边冲旧队，不能边读边写同一个集合）
                var troops = new List<KeyValuePair<CharacterObject, int>>();
                try
                {
                    foreach (TroopRosterElement e in oldParty.MemberRoster.GetTroopRoster())
                    {
                        if (e.Character == null || e.Number <= 0) continue;
                        troops.Add(new KeyValuePair<CharacterObject, int>(e.Character, e.Number));
                    }
                }
                catch (Exception rex) { MeritModSubModule.LogError("骑士领搬迁：读取旧驻军名册异常", rex); }

                int limit = GetGarrisonPartySizeLimit(target);
                int moved = 0, dropped = 0;
                foreach (KeyValuePair<CharacterObject, int> kv in troops)
                {
                    int room = limit - moved;
                    if (room <= 0) { dropped += kv.Value; continue; }
                    int take = kv.Value < room ? kv.Value : room;      // ⚠️ 手写 min（`Math.Clamp` 在本框架不存在）
                    try
                    {
                        target.MemberRoster.AddToCounts(kv.Key, take);
                        moved += take;
                    }
                    catch (Exception aex)
                    {
                        MeritModSubModule.LogError("骑士领搬迁：写入新驻军名册异常", aex);
                        dropped += take;
                    }
                    dropped += kv.Value - take;
                }

                string dismissDetail;
                DismissGarrison(oldParty, out dismissDetail);

                detail = string.Format("驻军 {0} 人已随迁（新村上限 {1}{2}）", moved, limit,
                    dropped > 0 ? string.Format("，{0} 人超编撤编", dropped) : "");
                MeritDebug.Log(LogTag, string.Format("骑士领搬迁：旧驻军 ⇒ {0} 村｜{1}（{2}）",
                    newVillage.Name != null ? newVillage.Name.ToString() : newVillage.StringId, detail, dismissDetail));
                return moved;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateGarrisonService.TransferTroops异常", ex);
                detail = "驻军随迁异常（详见运行日志）";
                return 0;
            }
        }

        // ══════════════════════ 建军 ══════════════════════

        /// <summary>
        /// 确保该骑士领有驻军（已有直接返回）。**只在需要时调用**（本轮：分封完成后由玩家点「查看骑士领」或每日巡检创建）。
        /// ⚠️ `ownerClan` 传**附庸家族**、`owner` 传**始祖** —— 这样部队的归属与"私兵"语义一致。
        /// </summary>
        public static MobileParty EnsureGarrison(VassalClanRecord vassal, KnightEstateRecord estate, Settlement village)
        {
            try
            {
                if (vassal == null || estate == null || village == null || village.Village == null) return null;

                MobileParty exist = GetGarrison(village);
                if (exist != null) return exist;

                Clan ownerClan = VassalClanManager.ResolveClan(vassal.ClanId);
                Hero owner = VassalClanManager.ResolveHero(vassal.FounderHeroId);

                // 原生 `CalculateMobilePartyMemberSizeLimit` 等路径会读 OwnerClan ⇒ 无主村庄先挡住
                if (ownerClan == null || ownerClan.Leader == null)
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "骑士领「{0}」无法建驻军：附庸家族或族长不存在（ClanId={1}）", estate.DisplayName, vassal.ClanId));
                    return null;
                }

                // ⚠️ CustomPartyComponent（IsCustomParty），不是 GarrisonPartyComponent —— 见类注释
                MobileParty party = CustomPartyComponent.CreateCustomPartyWithTroopRoster(
                    village.GatePosition,
                    0f,
                    village,
                    new TextObject(GarrisonDisplayName),
                    ownerClan,
                    TroopRoster.CreateDummyTroopRoster(),
                    TroopRoster.CreateDummyTroopRoster(),
                    owner);

                if (party == null)
                {
                    MeritModSubModule.LogError("VassalEstateGarrisonService.EnsureGarrison：CreateCustomParty 返回 null",
                        new InvalidOperationException("CustomPartyComponent.CreateCustomPartyWithTroopRoster returned null"));
                    return null;
                }

                // 逐项独立 try：任何一项失败都不该让部队半死不活
                try { party.Ai.DisableAi(); } catch (Exception e) { MeritDebug.Log(LogTag, "禁用AI失败：" + e.Message); }
                try { party.Aggressiveness = 0f; } catch { }
                try { party.DesiredAiNavigationType = MobileParty.NavigationType.None; } catch { }
                try { EnterSettlementAction.ApplyForParty(party, village); } catch (Exception e) { MeritDebug.Log(LogTag, "驻军进村失败：" + e.Message); }

                MeritDebug.Log(LogTag, string.Format(
                    "骑士领「{0}」（{1} 村）已建立驻军（{2}，custom party，人数上限 {3}）",
                    estate.DisplayName, village.Name, party.StringId, GetPartySizeLimit(estate)));
                return party;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateGarrisonService.EnsureGarrison异常", ex);
                return null;
            }
        }

        // ══════════════════════ 每日军饷 ══════════════════════

        /// <summary>
        /// 骑士领驻军的每日军饷：按**原生口径**算（`Campaign.Current.Models.PartyWageModel`，
        /// ⚠️ 走 `Models` 而不是 `DefaultPartyWageModel` —— 本项目 override 了 `PartyWageModel`），
        /// 从**附庸家族金库**（始祖 `Hero.Gold`）扣；不够**只告警、不减员**（与荣军院同口径）。
        /// </summary>
        public static void PayWagesDaily()
        {
            try
            {
                _wageWarnedToday.Clear();

                List<KnightEstateRecord> list = VassalClanManager.Estates;
                if (list == null || list.Count == 0) return;

                int paidCount = 0;
                int totalWage = 0;

                foreach (KnightEstateRecord estate in new List<KnightEstateRecord>(list))
                {
                    if (estate == null) continue;
                    VassalClanRecord vassal = VassalClanManager.FindByClanId(estate.VassalClanId);
                    if (vassal == null || !vassal.IsActive) continue;

                    Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                    if (village == null) continue;

                    MobileParty party = GetGarrison(village);
                    if (party == null || party.MemberRoster == null) continue;
                    if (party.MemberRoster.TotalManCount <= 0) continue;   // 空驻军不扣钱

                    int wage = CalcDailyWage(party);
                    if (wage <= 0) continue;

                    Hero payer = VassalClanManager.ResolveHero(vassal.FounderHeroId);
                    if (payer == null)
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "骑士领「{0}」驻军军饷跳过：找不到始祖（{1}）", estate.DisplayName, vassal.FounderHeroId));
                        continue;
                    }

                    string clanName = Display(vassal);
                    if (payer.Gold >= wage)
                    {
                        payer.Gold -= wage;
                        paidCount++;
                        totalWage += wage;
                        MeritDebug.Log(LogTag, string.Format(
                            "[骑士领驻军] {0}「{1}」驻军 {2} 人，军饷 {3} 已从家族金库扣除（余额 {4}）",
                            clanName, estate.DisplayName, party.MemberRoster.TotalManCount, wage, payer.Gold));
                    }
                    else if (_wageWarnedToday.Add(estate.VillageId))
                    {
                        MeritDebug.Log(LogTag, string.Format(
                            "[骑士领驻军] ⚠️ {0}「{1}」家族金库不足发军饷（需 {2}／现有 {3}）⇒ 本次欠着，驻军不会因此减员",
                            clanName, estate.DisplayName, wage, payer.Gold));
                    }
                }

                if (paidCount > 0)
                    MeritDebug.Log(LogTag, string.Format("[骑士领驻军] 今日共为 {0} 座骑士领发饷 {1} 第纳尔", paidCount, totalWage));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateGarrisonService.PayWagesDaily异常", ex);
            }
        }

        /// <summary>按原生口径算这支部队一天的军饷（`PartyWageModel.GetTotalWage`）</summary>
        private static int CalcDailyWage(MobileParty party)
        {
            try
            {
                if (party == null || party.MemberRoster == null) return 0;
                var model = Campaign.Current != null ? Campaign.Current.Models.PartyWageModel : null;
                if (model == null) return 0;
                var wage = model.GetTotalWage(party, party.MemberRoster);
                int n = wage.RoundedResultNumber;
                return n > 0 ? n : 0;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("VassalEstateGarrisonService.CalcDailyWage异常", ex);
                return 0;
            }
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
    }
}
