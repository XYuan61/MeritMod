using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族财务模型接管：把**荣军院酒馆收入**接进家族的「日收入」里，
    /// 这样它会自动出现在大地图的金额汇总明细中（维护者要求「显示为 XXXX的酒馆收入」）。
    ///
    /// 【为什么必须走这个模型，而不是像驻军军饷那样自己加钱】
    ///   原生 `DefaultClanFinanceModel.CalculateClanIncome` 返回的是 `ExplainedNumber`，
    ///   金额由原生按 `CalculateClanGoldChange = 收入 − 支出` 统一结算入账，
    ///   并且 `includeDescriptions = true` 时会把每一行显示在家族财务明细里。
    ///   自己写 `clan.Gold += n` 只会让钱包变多，**明细里一个字都不会出现**。
    ///
    /// 【原生的同款先例（反编译实证）】
    ///   `DefaultClanFinanceModel.cs:137`：
    ///     `if (clan == Clan.PlayerClan) { AddPlayerClanIncomeFromOwnedAlleys(ref goldChange); }`
    ///   —— 玩家家族专有收入就是这么挂的，我们的酒馆收入完全同构。
    ///
    /// ⚠️ **绝不在本方法里产生副作用**：它会被 UI 反复调用（打开财务面板/刷新提示都会调），
    ///   在这里给钱必然重复给。本类只往 `ExplainedNumber` 里 `Add` 金额与说明文字。
    /// ⚠️ 只对 `Clan.PlayerClan` 生效，其它家族的财务完全不受影响。
    /// ⚠️ 每座荣军院**各占一行**（带村名），便于玩家看出哪座村子贡献了多少。
    ///
    /// ⚠️⚠️ **荣军院产出的卖货钱不经过本类**：产出的那一部分直接投进村庄库房、
    ///   由原生村民队拉去城里卖，回村后进 `村庄.TradeTaxAccumulated`，由**原生**的村名收入行体现
    ///   （详见 `MeritHallManager.DistributeOutputs` 的方法头注释）。⇒ 家族面板里
    ///   **不会**再有「XX的荣军院市场收入」这一行，本类现在只负责酒馆收入。
    /// </summary>
    public class MeritClanFinanceModel : DefaultClanFinanceModel
    {
        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_PartyGoldLowerThreshold;
        public override int PartyGoldLowerThreshold
        {
            get
            {
                if (_fw_PartyGoldLowerThreshold) return base.PartyGoldLowerThreshold;
                ClanFinanceModel p = null;
                try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
                if (p == null) return base.PartyGoldLowerThreshold;
                bool prev = _fw_PartyGoldLowerThreshold;
                _fw_PartyGoldLowerThreshold = true;
                try { return p.PartyGoldLowerThreshold; }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("上家 ClanFinanceModel.PartyGoldLowerThreshold 异常（回落原生）", ex);
                    return base.PartyGoldLowerThreshold;
                }
                finally { _fw_PartyGoldLowerThreshold = prev; }
            }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateClanExpenses;
        public override ExplainedNumber CalculateClanExpenses(Clan clan, bool includeDescriptions = false, bool applyWithdrawals = false, bool includeDetails = false)
        {
            if (_fw_CalculateClanExpenses) return base.CalculateClanExpenses(clan, includeDescriptions, applyWithdrawals, includeDetails);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateClanExpenses(clan, includeDescriptions, applyWithdrawals, includeDetails);
            bool prev = _fw_CalculateClanExpenses;
            _fw_CalculateClanExpenses = true;
            try { return p.CalculateClanExpenses(clan, includeDescriptions, applyWithdrawals, includeDetails); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateClanExpenses 异常（回落原生）", ex);
                return base.CalculateClanExpenses(clan, includeDescriptions, applyWithdrawals, includeDetails);
            }
            finally { _fw_CalculateClanExpenses = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateTownIncomeFromTariffs;
        public override ExplainedNumber CalculateTownIncomeFromTariffs(Clan clan, Town town, bool applyWithdrawals = false)
        {
            if (_fw_CalculateTownIncomeFromTariffs) return base.CalculateTownIncomeFromTariffs(clan, town, applyWithdrawals);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateTownIncomeFromTariffs(clan, town, applyWithdrawals);
            bool prev = _fw_CalculateTownIncomeFromTariffs;
            _fw_CalculateTownIncomeFromTariffs = true;
            try { return p.CalculateTownIncomeFromTariffs(clan, town, applyWithdrawals); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateTownIncomeFromTariffs 异常（回落原生）", ex);
                return base.CalculateTownIncomeFromTariffs(clan, town, applyWithdrawals);
            }
            finally { _fw_CalculateTownIncomeFromTariffs = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateTownIncomeFromProjects;
        public override int CalculateTownIncomeFromProjects(Town town)
        {
            if (_fw_CalculateTownIncomeFromProjects) return base.CalculateTownIncomeFromProjects(town);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateTownIncomeFromProjects(town);
            bool prev = _fw_CalculateTownIncomeFromProjects;
            _fw_CalculateTownIncomeFromProjects = true;
            try { return p.CalculateTownIncomeFromProjects(town); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateTownIncomeFromProjects 异常（回落原生）", ex);
                return base.CalculateTownIncomeFromProjects(town);
            }
            finally { _fw_CalculateTownIncomeFromProjects = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateVillageIncome;
        public override int CalculateVillageIncome(Clan clan, Village village, bool applyWithdrawals = false)
        {
            if (_fw_CalculateVillageIncome) return base.CalculateVillageIncome(clan, village, applyWithdrawals);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateVillageIncome(clan, village, applyWithdrawals);
            bool prev = _fw_CalculateVillageIncome;
            _fw_CalculateVillageIncome = true;
            try { return p.CalculateVillageIncome(clan, village, applyWithdrawals); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateVillageIncome 异常（回落原生）", ex);
                return base.CalculateVillageIncome(clan, village, applyWithdrawals);
            }
            finally { _fw_CalculateVillageIncome = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateOwnerIncomeFromCaravan;
        public override int CalculateOwnerIncomeFromCaravan(MobileParty caravan)
        {
            if (_fw_CalculateOwnerIncomeFromCaravan) return base.CalculateOwnerIncomeFromCaravan(caravan);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateOwnerIncomeFromCaravan(caravan);
            bool prev = _fw_CalculateOwnerIncomeFromCaravan;
            _fw_CalculateOwnerIncomeFromCaravan = true;
            try { return p.CalculateOwnerIncomeFromCaravan(caravan); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateOwnerIncomeFromCaravan 异常（回落原生）", ex);
                return base.CalculateOwnerIncomeFromCaravan(caravan);
            }
            finally { _fw_CalculateOwnerIncomeFromCaravan = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateOwnerIncomeFromWorkshop;
        public override int CalculateOwnerIncomeFromWorkshop(Workshop workshop)
        {
            if (_fw_CalculateOwnerIncomeFromWorkshop) return base.CalculateOwnerIncomeFromWorkshop(workshop);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateOwnerIncomeFromWorkshop(workshop);
            bool prev = _fw_CalculateOwnerIncomeFromWorkshop;
            _fw_CalculateOwnerIncomeFromWorkshop = true;
            try { return p.CalculateOwnerIncomeFromWorkshop(workshop); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateOwnerIncomeFromWorkshop 异常（回落原生）", ex);
                return base.CalculateOwnerIncomeFromWorkshop(workshop);
            }
            finally { _fw_CalculateOwnerIncomeFromWorkshop = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_RevenueSmoothenFraction;
        public override float RevenueSmoothenFraction()
        {
            if (_fw_RevenueSmoothenFraction) return base.RevenueSmoothenFraction();
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.RevenueSmoothenFraction();
            bool prev = _fw_RevenueSmoothenFraction;
            _fw_RevenueSmoothenFraction = true;
            try { return p.RevenueSmoothenFraction(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.RevenueSmoothenFraction 异常（回落原生）", ex);
                return base.RevenueSmoothenFraction();
            }
            finally { _fw_RevenueSmoothenFraction = prev; }
        }

        // P0 批次：未重写会截断上家 → 纯转发 BaseModel（独立重入守卫，上家异常回落原生 base）
        [ThreadStatic] private static bool _fw_CalculateNotableDailyGoldChange;
        public override int CalculateNotableDailyGoldChange(Hero hero, bool applyWithdrawals)
        {
            if (_fw_CalculateNotableDailyGoldChange) return base.CalculateNotableDailyGoldChange(hero, applyWithdrawals);
            ClanFinanceModel p = null;
            try { p = BaseModel; if (p is MeritClanFinanceModel) p = null; } catch { }
            if (p == null) return base.CalculateNotableDailyGoldChange(hero, applyWithdrawals);
            bool prev = _fw_CalculateNotableDailyGoldChange;
            _fw_CalculateNotableDailyGoldChange = true;
            try { return p.CalculateNotableDailyGoldChange(hero, applyWithdrawals); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateNotableDailyGoldChange 异常（回落原生）", ex);
                return base.CalculateNotableDailyGoldChange(hero, applyWithdrawals);
            }
            finally { _fw_CalculateNotableDailyGoldChange = prev; }
        }

        /// <summary>
        /// **酒馆收入日志去重表**。
        /// ⚠️ 为什么必须去重：本模型被 UI **每帧**调用（家族面板 / Alt 地图明细都会刷新），
        ///   原来每调一次就打一行 ⇒ 实测 3.5 分钟刷出 `[荣军院]` 956 行 + `[酒馆]` 902 行
        ///   （≈300 行/分钟），把真正的排查线索整个埋掉。现行**只在数值变化时打一行**。
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, int> _lastTavernLogged =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>**归附村分成日志去重表**（同上， 加）</summary>
        private static readonly System.Collections.Generic.Dictionary<string, int> _lastAllegianceLogged =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>**附庸纳贡日志去重表**（同上， 加）</summary>
        private static readonly System.Collections.Generic.Dictionary<string, int> _lastTributeLogged =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>新战役清空去重表（静态字段不随战役重置）</summary>
        public static void ClearLogCache()
        {
            try { _lastTavernLogged.Clear(); } catch { }
            try { _lastTributeLogged.Clear(); } catch { }
            try { _lastAllegianceLogged.Clear(); } catch { }
        }

        /// <summary>值变了才返回 true（并记下新值）</summary>
        private static bool ShouldLog(System.Collections.Generic.Dictionary<string, int> table, string id, int value)
        {
            try
            {
                int old;
                if (table.TryGetValue(id, out old) && old == value) return false;
                table[id] = value;
            }
            catch { }
            return true;
        }

        // ═══ ⭐ 接链：先问上家（别的家族财务 mod），再往上加我们自己那几项。
        //     `AddModel<T>` 已把上一个模型注入 `BaseModel`；⛔ 直接 `base.` 会把别人的模型静默停用。
        [ThreadStatic] private static int _chainDepth;

        private ClanFinanceModel Prev()
        {
            try
            {
                if (_chainDepth > 0) return null;
                ClanFinanceModel b = BaseModel;
                if (b == null || b is MeritClanFinanceModel) return null;
                return b;
            }
            catch { return null; }
        }

        private ExplainedNumber FwdCalculateClanIncome(Clan clan, bool includeDescriptions, bool applyWithdrawals, bool includeDetails)
        {
            ClanFinanceModel p = Prev();
            if (p == null) return base.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails);
            _chainDepth++;
            try { return p.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateClanIncome异常（回落原生）", ex);
                try { return base.CalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails); }
                catch (Exception ex2)
                {
                    MeritModSubModule.LogError("回落原生 ClanFinanceModel.CalculateClanIncome仍异常（按 0 兜底）", ex2);
                    return new ExplainedNumber(0f, includeDescriptions);
                }
            }
            finally { _chainDepth--; }
        }

        private ExplainedNumber FwdCalculateClanGoldChange(Clan clan, bool includeDescriptions, bool applyWithdrawals, bool includeDetails)
        {
            ClanFinanceModel p = Prev();
            if (p == null) return base.CalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails);
            _chainDepth++;
            try { return p.CalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("上家 ClanFinanceModel.CalculateClanGoldChange异常（回落原生）", ex);
                try { return base.CalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails); }
                catch (Exception ex2)
                {
                    MeritModSubModule.LogError("回落原生 ClanFinanceModel.CalculateClanGoldChange仍异常（按 0 兜底）", ex2);
                    return new ExplainedNumber(0f, includeDescriptions);
                }
            }
            finally { _chainDepth--; }
        }

        public override ExplainedNumber CalculateClanIncome(Clan clan, bool includeDescriptions = false,
            bool applyWithdrawals = false, bool includeDetails = false)
        {
            ExplainedNumber result = FwdCalculateClanIncome(clan, includeDescriptions, applyWithdrawals, includeDetails);
            AddTavernIncome(clan, result);
            AddTavernRoleIncome(clan, result);
            AddVassalTribute(clan, result);
            AddVillageAllegianceIncome(clan, result);
            return result;
        }

        /// <summary>
        /// ⚠️ **必须同时重写这个方法** —— 反编译实证（`DefaultClanFinanceModel.cs:108`）：
        ///   `CalculateClanGoldChange` 内部直接调用**私有的** `CalculateClanIncomeInternal`，
        ///   **完全绕过** `CalculateClanIncome` 这个虚方法。
        ///   而**每日结算**与 **Alt 大地图明细**（`MapInfoVM.cs:204`，它传的就是
        ///   `includeDescriptions: true`）走的都是 `CalculateClanGoldChange`
        ///   ⇒ 只重写 Income 的话，酒馆收入既不入账、也不显示。
        ///
        /// ⚠️ 两个方法都要加、且**不会重复计**：它们各自被不同路径调用
        ///   （家族面板只调 Income，结算与 Alt 明细只调 GoldChange），互不叠加。
        /// </summary>
        public override ExplainedNumber CalculateClanGoldChange(Clan clan, bool includeDescriptions = false,
            bool applyWithdrawals = false, bool includeDetails = false)
        {
            ExplainedNumber result = FwdCalculateClanGoldChange(clan, includeDescriptions, applyWithdrawals, includeDetails);
            AddTavernIncome(clan, result);
            AddTavernRoleIncome(clan, result);
            AddVassalTribute(clan, result);
            AddVillageAllegianceIncome(clan, result);
            return result;
        }

        /// <summary>
        /// **酒馆岗位收入**接进家族财务（佣兵津贴 + 赌桌盈亏），维护者定案。
        ///
        /// ⚠️ **本方法被 UI 每帧调用** ⇒ 两条数字都必须是"当天确定值"：
        ///   · 佣兵：`等级 × 每级 10` 是确定值 ✓
        ///   · 赌客：`GetGamblerDailyResult` **只读缓存**、当天没掷过就是 0（掷骰在每日 tick，
        ///     见 `MeritTavernRoleService.RollGamblerDaily`）。⛔ 绝不在本方法里掷骰子 ——
        ///     否则家族面板每刷新一次，金额就变一次。
        ///
        /// ⚠️ 与 `AddTavernIncome` 不重复：那一条算的是「户数 × 倍率」（含老板 +15% 与每人 +10%），
        ///   本方法只加**岗位专属**的两笔（佣兵/赌客），老板的加成已经在酒馆收入里乘过了。
        /// </summary>
        private void AddTavernRoleIncome(Clan clan, ExplainedNumber result)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;
                System.Collections.Generic.List<MeritHallRecord> halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                int mercTotal = 0;
                int gamblerTotal = 0;
                int day = 0;
                try { day = MeritDataManager.GetCurrentDay(); } catch { }

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;
                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    mercTotal += MeritTavernRoleService.GetMercenaryDailyGold(s);
                    gamblerTotal += MeritTavernRoleService.GetGamblerDailyResult(rec.SettlementId, day);
                }

                if (mercTotal != 0)
                    result.Add(mercTotal, new TextObject(MeritTavernRoleService.MercenaryIncomeText));
                if (gamblerTotal != 0)
                    result.Add(gamblerTotal, new TextObject(MeritTavernRoleService.GamblerIncomeText));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel.AddTavernRoleIncome异常", ex);
            }
        }

        /// <summary>
        /// **归附村分成**接进家族财务。
        ///
        /// ⚠️ 为什么加进财务模型而不是自己发钱：原生**每日**会调
        ///   `ClanFinanceModel.CalculateClanGoldChange(clan, applyWithdrawals: true)` 并
        ///   `GiveGoldAction.ApplyBetweenCharacters(null, clan.Leader, num, true)`
        ///   （`ClanVariablesCampaignBehavior.cs:413-414`）⇒ **这里加一项 = 原生替我们发钱**，
        ///   而且家族面板 / Alt 大地图明细里能看到「XX（归附村）分成」这一行。
        /// ⇒ ⛔ **别在 `VillageAllegianceManager.DailyTick` 里再 `GiveGoldAction`**，会双发。
        ///
        /// ⚠️ 本模型被 UI **每帧**调用 ⇒ 日志只在数值变化时打（照 `AddTavernIncome` 的去重写法）。
        /// </summary>
        private void AddVillageAllegianceIncome(Clan clan, ExplainedNumber result)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;

                var recs = VillageAllegianceManager.Records;
                if (recs == null || recs.Count == 0) return;

                for (int i = 0; i < recs.Count; i++)
                {
                    VillageAllegianceRecord rec = recs[i];
                    if (rec == null || string.IsNullOrEmpty(rec.VillageId)) continue;

                    Settlement s = VillageAllegianceManager.ResolveVillage(rec.VillageId);
                    if (s == null || !s.IsVillage) continue;

                    int hearths;
                    int income = VillageAllegianceManager.GetDailyIncome(s, rec, out hearths);
                    if (income <= 0) continue;

                    string name = s.Name != null ? s.Name.ToString() : s.StringId;
                    result.Add(income, new TextObject(string.Format("{0}（归附村）分成", name)));

                    if (ShouldLog(_lastAllegianceLogged, s.StringId, income))
                    {
                        MeritDebug.Log(VillageAllegianceManager.LogTag, string.Format(
                            "[归附村] 财务明细：{0} 日分成 {1}（户数 {2} × {3} × 抽成 {4:P0}）| 计入后家族收支合计={5}",
                            s.StringId, income, hearths, VillageAllegianceManager.TaxBasePerHearth,
                            rec.TaxShareRatio, result.ResultNumber));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel 归附村分成计算异常", ex);
            }
        }

        /// <summary>把各荣军院酒馆收入逐村加进财务结果（纯计算，绝不产生副作用）</summary>
        private void AddTavernIncome(Clan clan, ExplainedNumber result)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;

                var halls = MeritHallManager.Halls;
                if (halls == null || halls.Count == 0) return;

                for (int i = 0; i < halls.Count; i++)
                {
                    MeritHallRecord rec = halls[i];
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    int hearths, workers;
                    int income = MeritTavernIncomeService.GetDailyIncomeFor(s, out hearths, out workers);
                    if (income <= 0) continue;

                    string name = s.Name != null ? s.Name.ToString() : s.StringId;
                    result.Add(income, new TextObject(string.Format("{0}的荣军院酒馆收入", name)));

                    // ⚠️ 同上：只在数值变化时打日志
                    if (ShouldLog(_lastTavernLogged, s.StringId, income))
                    {
                        // ⚠️ 倍率必须写出来：只写「户数 × 1 + 工作人员 ×10%」时，
                        //    老板那 15% 与每位 10% 都藏在结果里 ⇒ 读起来像"只是按户数给钱"。
                        float keeperMult = 1f;
                        string keeperNote = "";
                        try
                        {
                            keeperMult = MeritTavernRoleService.GetTavernkeeperMultiplier(s);
                            if (keeperMult > 1.0001f) keeperNote = "｜老板 +" + MeritTavernRoleService.TavernkeeperIncomeBonusPct + "%";
                        }
                        catch { }
                        float wenchMult = 1f;
                        string wenchNote = "";
                        try
                        {
                            wenchMult = MeritTavernRoleService.GetWenchMultiplier(s);
                            if (wenchMult > 1.0001f) wenchNote = "｜侍女 +" + MeritTavernRoleService.WenchIncomeBonusPct + "%";
                        }
                        catch { }
                        float totalMult = keeperMult * wenchMult;   // 人头增益已取消：只有职位增益
                        MeritDebug.Log("酒馆", string.Format(
                            "[酒馆] {0} 日收入 {1} = 户数 {2} × 倍率 {3:F2}（{4}{5}）| 计入后本家族收支合计={6}",
                            s.StringId, income, hearths, totalMult, keeperNote, wenchNote, result.ResultNumber));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel 酒馆收入计算异常", ex);
            }
        }

        /// <summary>
        /// 把**附庸家族的骑士领纳贡**加进财务结果
        /// （ 维护者要求：「纳贡能不能显示在大地图的收入悬浮窗里面」）。
        ///
        /// ⭐ **为什么这里加一行就够了**：大地图那个金币悬浮窗是
        ///   `CampaignUIHelper.GetDenarTooltip()`（反编译 `CampaignUIHelper.cs:912`），它内部就是
        ///   `Campaign.Current.Models.ClanFinanceModel.CalculateClanGoldChange(Clan.PlayerClan, includeDescriptions: true)`
        ///   —— **而这个模型已被本类接管**（酒馆收入就是这么进去的）
        ///   ⇒ 这里 `Add` 一项，**悬浮窗与家族财务明细都会自动多一行**，不用碰任何 UI。
        ///
        /// ⚠️ **口径必须与实际纳贡一致**（否则"显示的"和"到账的"对不上）：
        ///   实际纳贡在 `VassalEstateDailyService.SettleTribute` 里算，用的是
        ///   `VassalEstateIncomeService.GetDailyTotal(村) × TributeRatio`（**实时纯函数**）⇒ 这里用同一套。
        ///
        /// ⚠️ **不会重复计**：骑士领的收入是进**附庸家族金库**（始祖 `Hero.Gold`）的，从来不进玩家收入；
        ///   只有被抽上来的这一份才归玩家 ⇒ 这是**新增的一项**，不是把已有的再算一遍。
        ///
        /// ⚠️ 显示的是**理论值**：实际结算时若附庸金库 &lt; `TributeMinGold`(500) 会**暂停纳贡**并累计拖欠，
        ///   悬浮窗不反映那个临时状态（与原生其它收入项一样，都是"预期"语义）。
        /// ⚠️ 纯计算、**绝无副作用** —— 本方法会被 UI 反复调用（家族面板 / Alt 明细都刷它），在这里给钱必然重复给。
        /// </summary>
        private void AddVassalTribute(Clan clan, ExplainedNumber result)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;

                var vassals = VassalClanManager.PlayerVassals;   // ⚠️  T6：家族财务只算玩家自己的附庸
                if (vassals == null || vassals.Count == 0) return;

                for (int i = 0; i < vassals.Count; i++)
                {
                    VassalClanRecord rec = vassals[i];
                    if (rec == null || !rec.IsActive) continue;
                    if (rec.TributeRatio <= 0f) continue;          // 维护者设成"不用纳贡" ⇒ 这一行不该出现

                    KnightEstateRecord estate = VassalClanManager.FindEstateByClan(rec.ClanId);
                    if (estate == null) continue;
                    Settlement village = VassalClanManager.ResolveVillage(estate.VillageId);
                    if (village == null) continue;

                    int tavern, tax, hearths;
                    string note;
                    int dayIncome = VassalEstateIncomeService.GetDailyTotal(village, out tavern, out tax, out hearths, out note);
                    if (dayIncome <= 0) continue;

                    int tribute = (int)(dayIncome * rec.TributeRatio);
                    if (tribute <= 0) continue;

                    string name = !string.IsNullOrEmpty(rec.ClanNameSnapshot) ? rec.ClanNameSnapshot : "附庸家族";
                    result.Add(tribute, new TextObject(string.Format("{0}的骑士领纳贡", name)));

                    if (ShouldLog(_lastTributeLogged, rec.ClanId, tribute))
                    {
                        MeritDebug.Log("纳贡", string.Format(
                            "[纳贡] {0} 预期日纳贡 {1}（骑士领日收入 {2} × {3}%）| 计入后本家族收支合计={4}",
                            name, tribute, dayIncome, (int)Math.Round(rec.TributeRatio * 100f), result.ResultNumber));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritClanFinanceModel 附庸纳贡计算异常", ex);
            }
        }
    }
}
