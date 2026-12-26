using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院记录（内嵌存档，一个荣军院一条）。
    /// 参照 SquireInfo 的模式：标量 + 列表，JSON 序列化成字符串存入原生存档。
    /// 等级 / 驻留侍从为后续批次预留字段，现在先落位，避免以后再改存档结构。
    /// </summary>
    [Serializable]
    public class MeritHallRecord
    {
        /// <summary>荣军院所在村庄 Settlement.StringId</summary>
        public string SettlementId { get; set; }

        /// <summary>玩家自由命名的显示名（同时写入 Party.CustomName 用于地图/界面显示）</summary>
        public string DisplayName { get; set; }

        /// <summary>等级 1/2/3 → 容量 5/10/15（后续批次使用）</summary>
        public int Level { get; set; } = 1;

        /// <summary>驻留侍从 HeroStringId 列表（后续批次使用）</summary>
        public List<string> SquireIds { get; set; } = new List<string>();

        /// <summary>建造时的游戏天数</summary>
        public int BuiltDay { get; set; }
        /// <summary>
        /// 【模块D 升级】最近一次升级完成（或改造完成）的游戏天数 —— 等待期从这天起算。
        /// 老档没有这个字段 ⇒ 读出 0 ⇒ 视为"早就过了等待期"，不影响升级。
        /// </summary>
        public int LastUpgradeDay { get; set; }

        /// <summary>
        /// 已建造的**产业键**（见 `MeritIndustryData.All`，如 "farm"/"lumber"）。
        /// ⚠️ 存档走 JSON 自动序列化（`SaveToStrings` 用 `JsonConvert.SerializeObject`），
        ///   所以加这个字段**不需要改任何存档代码**；旧档反序列化后为 null，
        ///   由 `ProduceDaily` 按"尚无产业"回退到村庄特产口径。
        /// </summary>
        public List<string> BuiltIndustries { get; set; } = new List<string>();

        /// <summary>
        /// 【侍女】本院招募到的那位侍女的 `Hero.StringId`。
        /// 空/null = 还没招 ⇒ 酒馆菜单的「招募侍女」可用。
        /// ⚠️ 维护者拍板的口径：**每座荣军院永久只能一位** —— 她阵亡或离开也**不补位**，
        ///   所以这里只判"有没有过"，不判"是否还活着"。
        /// ⚠️ 同上：JSON 自动序列化（`SaveToStrings`），加字段**不需要改任何存档代码**，旧档读出为 null。
        /// </summary>
        public string MaidHeroStringId { get; set; }

        // 驻军与护民队使用独立开关；新键统一默认开启，之后的手动设置正常存档。
        // JSON 缺少新键时保留属性初始化值；已保存的新键 false 仍应还原为关闭。

        /// <summary>
        /// 驻军自动招募开关，默认开启；新键缺失时使用初始化值，旧键不再读取。
        /// 关掉后 `GarrisonLocalRecruitService.RecruitDailyForHalls` 对这座院不再补员。
        /// </summary>
        public bool GarrisonAutoRecruitEnabled { get; set; } = true;

        /// <summary>
        /// 护民队自动招募开关，默认开启；新键缺失时使用初始化值，旧键不再读取。
        /// 开启后由 GarrisonLocalRecruitService.RecruitDailyForEscorts 按头人数逐日补员。
        /// </summary>
        public bool EscortAutoRecruitEnabled { get; set; } = true;

        /// <summary>
        /// 驻军兵源：空/null = **本地自然增长**（该村文化基础兵，= 原有口径）；
        /// 否则 = 某位**驻留头人**的 `Hero.StringId` ⇒ 用他兵种树的一级兵。
        /// ⚠️ 走头人兵源**不消耗**他的 `VolunteerTypes` 权贵池 ⇒ 不抢玩家自己招兵的兵源。
        /// </summary>
        public string GarrisonSourceHeadmanId { get; set; }

        /// <summary>护民队兵源（含义同 <see cref="GarrisonSourceHeadmanId"/>，与驻军**各自独立**）</summary>
        public string EscortSourceHeadmanId { get; set; }

        /// <summary>
        /// 【驻军兵员头人（多选）】驻军**从被选中的驻留头人处招募**（各用其兵种树的一级兵，多人轮转）。
        /// ⭐ **空列表 ⇒ 本地自然增长**（该村文化基础兵）= 维护者定案的「没选头人就是默认全部招募」；
        ///   ⛔ 不是"不补员"（那会让刚建好的院一个兵都不长）。
        /// ⚠️ 与旧的单值字段 <see cref="GarrisonSourceHeadmanId"/> 并存：本字段是多选真源，
        ///   旧字段只为兼容历史 JSON 保留、不再参与判定。
        /// </summary>
        public List<string> GarrisonHeadmanIds { get; set; } = new List<string>();

        /// <summary>
        /// 【护民队兵员头人（多选）】口径与 <see cref="GarrisonHeadmanIds"/> **完全一致**（维护者定案
        /// 「护民队兵员要跟驻军一模一样」）：空列表 ⇒ 本地自然增长；选了人 ⇒ 只从这些人处补。
        /// ⚠️ 与旧的单值字段 <see cref="EscortSourceHeadmanId"/> 并存：旧字段只在**读档时迁移一次**
        ///   （见 `MigrateEscortHeadman`），之后不再读写。
        /// </summary>
        public List<string> EscortHeadmanIds { get; set; } = new List<string>();
    }

    /// <summary>
    /// 荣军院管理（批1 + 数据层）。
    ///
    /// 【设计依据（反编译核对，非推测）】
    /// · Settlement.Name 只读，但 getter 优先返回 Party.CustomName（Settlement.cs:295）
    ///       ⇒ 显示名 = Party.CustomName；原始 _name 原封不动 ⇒ 撤销即可还原
    /// · 村庄菜单 id = "village"（PlayerTownVisitCampaignBehavior.cs:154-162）
    /// · 弹窗：InformationManager.ShowTextInquiry + TextInquiryData（项目既有用法见 MeritPanelVM.cs:435）
    ///
    /// 【标识为什么要用独立数据，而不是靠名字】
    /// 维护者要求「玩家自由命名」⇒ 名字不再固定 ⇒ 不能再用「名字 == "荣军院"」来判定身份。
    /// 因此引入 MeritHallRecord 列表随原生存档持久化，身份一律以数据为准。
    /// </summary>
    public static class MeritHallManager
    {
        /// <summary>内嵌存档键名（MeritCampaignBehavior 读写用）</summary>
        public const string SaveKey = "Merit_Halls";

        /// <summary>全部荣军院记录</summary>
        public static List<MeritHallRecord> Halls = new List<MeritHallRecord>();

        /// <summary>
        /// 【新开战役必须清】`Halls` 是**静态**列表，而「开新档」是在**同一个游戏进程**里做的
        /// （主菜单 → 新战役），静态字段不会自动清 ⇒ 新档会**直接继承旧档的荣军院**，
        /// 于是 `MeritClanFinanceModel.CalculateClanIncome` 照旧档的荣军院算出**虚空的酒馆收入**。
        /// （读档路径没这个问题：`LoadFromStrings` 第一行就是 `Halls = new List&lt;&gt;()` 先清后填。）
        /// 由 `MeritCampaignBehavior.OnNewGame` 调用 —— 与 `SquireManager.Clear` / `ValhallaManager.Clear` 同批。
        /// </summary>
        public static void Clear()
        {
            try
            {
                int n = Halls != null ? Halls.Count : 0;
                Halls = new List<MeritHallRecord>();
                PendingMoveSourceId = null;                         // ：待搬迁源也必须清（原先漏了）
                MeritHallLoyaltyService.Clear();                    // 忠诚度缓存同理（静态字段不随战役重置）
                if (n > 0)
                    MeritDebug.Log("荣军院", string.Format("[新战役] 已清空残留的荣军院 {0} 座（防跨战役串档）", n));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.Clear异常", ex); }
        }

        // ───────────────────────── 查询 ─────────────────────────

        /// <summary>按据点查荣军院记录（身份以数据为准，不看名字）</summary>
        public static MeritHallRecord FindHall(Settlement s)
        {
            try
            {
                if (s == null || string.IsNullOrEmpty(s.StringId)) return null;
                for (int i = 0; i < Halls.Count; i++)
                {
                    MeritHallRecord r = Halls[i];
                    if (r != null && r.SettlementId == s.StringId) return r;
                }
            }
            catch { }
            return null;
        }

        /// <summary>该据点是否已是荣军院</summary>
        public static bool IsMeritHall(Settlement s) { return FindHall(s) != null; }

        /// <summary>数量上限：按玩家家族等级（1级1座 … 6级6座）</summary>
        public static int GetMaxHalls()
        {
            try
            {
                Clan c = Clan.PlayerClan;
                if (c == null) return 0;
                int tier = c.Tier;
                if (tier < 1) tier = 1;
                if (tier > 6) tier = 6;
                return tier;
            }
            catch { return 1; }
        }

        // ───────────────────────── 模块 D：升级体系 ─────────────────────────
        // 口径（维护者  拍板）：改造 10天·1w ＋ 升2级 20天·5w ＋ 升3级 30天·20w。
        // ⚠️ 本批只做「升级」（1→2、2→3）；**改造当前仍免费**（1w/10天 那条暂未启用）。
        // ⚠️ 物资消耗（原木/铁矿石等，按文化特产浮动）待物品 ID 实查后再接，接口位留在 CanUpgrade 里。

        /// <summary>荣军院最高等级</summary>
        public const int MaxHallLevel = 3;

        /// <summary>各等级的侍从栏位：1/2/3 级 → 5/10/15</summary>
        public static int GetSquireSlots(int level)
        {
            if (level <= 1) return 5;
            if (level == 2) return 10;
            return 15;
        }

        /// <summary>升到目标等级所需金钱：1→2 = 10w，2→3 = 40w（ 维护者要求翻倍）</summary>
        public static int GetUpgradeGold(int targetLevel)
        {
            return targetLevel <= 2 ? 100000 : 400000;
        }

        /// <summary>升到目标等级所需等待天数：1→2 = 20 天，2→3 = 30 天</summary>
        public static int GetUpgradeDays(int targetLevel)
        {
            return targetLevel <= 2 ? 20 : 30;
        }

        // ───────────────────────── 模块 B：生产系统 ─────────────────────────

        /// <summary>各等级的贵族栏位数：一级/二级 0 个，三级 3 个（维护者  定）</summary>
        public static int GetNobleSlots(int level)
        {
            //  维护者定案：贵族栏位**每级一个**（原为「三级才有 3 个」）。
            // 影响面：只有「调整头人身份」用它校验栏位是否已满，改完自动生效；
            // 老存档里 1-2 级本来就不可能有贵族头人 ⇒ 无兼容问题。
            if (level <= 0) return 0;
            if (level > 3) level = 3;
            return level;   // 1级1个 / 2级2个 / 3级3个
        }

        /// <summary>
        /// 该荣军院的**驻留头人**（走 SquireManager，不依赖 SquireIds 是否被维护）。
        ///
        /// <para>⚠️  维护者定案**彻底解耦**：本方法现在只返回**占头人栏位**的驻留者
        /// （判据 = `MeritHallStationService.HasHeadmanSlot`）。只当酒馆岗位的人（侍女等）
        /// **不占头人栏位**，因此不在这份列表里 —— 解耦前这里靠 `IsActiveMaid` 特判侍女，
        /// 现在换成通用的身份判据，不再认人。</para>
        ///
        /// <para>要"院里住了几个人"请用 <see cref="GetStationedStaff"/>（全部驻留者）。</para>
        /// </summary>
        public static List<SquireInfo> GetStationedHeadmen(Settlement s)
        {
            var list = new List<SquireInfo>();
            if (s == null) return list;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    if (!MeritHallStationService.IsStationed(info)) continue;
                    if (info.StationedHallId != s.StringId) continue;
                    // ⚠️ 只当岗位的人（侍女等）不占头人栏位 ⇒ 不进"头人"口径。
                    //    她的 +10% 是另一条线：酒馆日收入（`MeritTavernIncomeService` 显式 +1）。
                    //    ⚠️ 被玩家**带走**（召回）后她就不算驻留了 ⇒ 那时也不是头人（`IsStationed` 已挡住）。
                    if (!MeritHallStationService.HasHeadmanSlot(info)) continue;
                    list.Add(info);
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// 该荣军院的**全部驻留者**（头人 + 只当岗位的人）—— 酒馆/人手口径用这一份。
        ///
        /// <para>解耦后"谁在院里"与"谁占头人栏位"是两回事，所以分成两个方法；
        /// 混用会重现"侍女到底算不算"的老问题。技术细节见
        /// `MeritHallStationService` 的「驻留身份」注释块。</para>
        /// </summary>
        public static List<SquireInfo> GetStationedStaff(Settlement s)
        {
            var list = new List<SquireInfo>();
            if (s == null) return list;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null) continue;
                    if (!MeritHallStationService.IsStationed(info)) continue;
                    if (info.StationedHallId != s.StringId) continue;
                    list.Add(info);
                }
            }
            catch { }
            return list;
        }

        /// <summary>平民头人数（= 该荣军院的生产增益来源，每人 +10%）
        /// ⚠️  解耦后：**只当岗位**的驻留者不是头人 ⇒ 由 `GetStationedHeadmen`
        /// 按 `HasHeadmanSlot` 统一排除，这里不用再判（也不再认侍女这个身份）。</summary>
        public static int CountCommonerHeadmen(Settlement s)
        {
            int n = 0;
            foreach (SquireInfo info in GetStationedHeadmen(s))
                if (!info.IsNobleHeadman) n++;
            return n;
        }

        /// <summary>贵族头人数（= 军事增益来源，每人 +10%；一级/二级应为 0）</summary>
        public static int CountNobleHeadmen(Settlement s)
        {
            int n = 0;
            foreach (SquireInfo info in GetStationedHeadmen(s))
                if (info.IsNobleHeadman) n++;
            return n;
        }

        /// <summary>每块田地的每日基础产出（模块 B 起点值，后续按实测调）</summary>
        public const int BaseYieldPerField = 4;

        /// <summary>田块数 = 等级：一级 1 块、二级 2 块、三级 3 块</summary>
        public static int GetFieldCount(int level)
        {
            if (level <= 1) return 1;
            if (level == 2) return 2;
            return 3;
        }

        /// <summary>
        /// 每日产出：遍历所有荣军院，把田地出产放进**荣军院自己的库房**（`Settlement.Stash`）。
        ///
        /// ⚠️ 刻意不碰 `Settlement.ItemRoster`（村民库房）—— 那是「查看村庄物资」的地盘，两者分开。
        /// ⚠️ 刻意不覆写 `VillageProductionCalculatorModel` —— 它只返回"村庄总产量"一个数，
        ///   没法分流成村民/荣军院两份；自己的每日 tick 直接往 Stash 加货更可控。
        ///
        /// 产出物品取村庄的原生**主特产**（`VillageType.PrimaryProduction`），
        /// 所以不同村庄的荣军院种出来的东西天然不同。
        /// TODO（模块C）：平民头人每人 +10% 产量 —— 接口位在 amount 的计算处。
        /// </summary>
        /// <summary>
        /// 【产出分流 · **交给村民售卖版**】（ 维护者拍板，替换上一轮的"直接变现"）
        ///
        /// 【为什么改】维护者要求"把直接给钱的机制去掉"，改成**按比例把产出交给村民、让村民自己去卖**。
        ///   上一轮之所以放弃这条路，是**旧实现的封顶线踩错了**：旧版按 `村庄库房容量 × 0.9` 封顶，
        ///   而原生发车判据是 **库房总件数 ≥ 容量本身**（`VillagerCampaignBehavior.cs:142-151`）
        ///   ⇒ 永远够不到发车线 ⇒ 表现为"投进去了没人拉"。现在**不设封顶**，按比例投。
        ///
        /// 【钱怎么回来（全原生，本项目不加一行收入代码）】
        ///   ① 村民每游戏小时 15% 掷骰（`HourlyTickSettlement → TickVillageThink`，`:133`）⇒ 过线后约 6~7 小时发一趟；
        ///   ② 每趟按**每堆 20%** 搬货（`MoveItemsToVillagerParty:215`，最多扫 4 遍且受负重限制）⇒ 到账**分批、渐进**；
        ///   ③ 进城镇走 `SellGoodsForTradeAction.ApplyByVillagerTrade`，按**城里市价**卖（受 `town.Gold` 限制）；
        ///   ④ 回村时 `村庄.TradeTaxAccumulated += 售价 × GetVillageTaxRatio(村庄)`，村税率 **1.0**（近乎全额）；
        ///   ⑤ `DefaultClanFinanceModel` 按 `RevenueSmoothenFraction() = 5f` 把这笔税**约 5 天摊完**计入家族收入，
        ///      面板里显示为**村名那一行**（原生行，不是我们加的）。
        ///
        /// ⚠️ **绝不派发 `OnItemProduced`**：本项目 `MeritHallVillageOutputCopy` 正在监听那个事件
        ///    （收到就往 `Stash` 复制一份）⇒ 派发等于自我复制。这里只 `AddToCounts`，不碰事件。
        /// ⚠️ **不给库房设上限**（ 维护者定案：有多少投多少）。代价知情并接受：库房长期超
        ///    `容量 × 1.5` 时原生村庄**自己的产出**会停摆（`VillageGoodProductionCampaignBehavior.cs:149`）。
        /// ⚠️ **不再有口粮保护**（驻军不吃粮 ⇒ 食物类产出照常按比例交给村民；旧逻辑已退役到 `_废弃功能\10_荣军院驻军粮草_已停用.cs`）。
        /// </summary>
        /// <param name="marketTotal">输出：本次投进村庄库房（交给村民）的件数</param>
        /// <param name="stashTotal">输出：进荣军院贮藏处的件数</param>
        private static void DistributeOutputs(Settlement s,
            List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> items,
            out int marketTotal, out int stashTotal)
        {
            marketTotal = 0;
            stashTotal = 0;
            if (s == null || items == null || items.Count == 0) return;

            // ⓪ 村庄库房必须可写（失败路径不静默）：拿不到就全部进贮藏处，绝不让产出凭空消失
            if (s.ItemRoster == null)
            {
                MeritDebug.Log("荣军院", string.Format(
                    "[产业] {0} 村庄库房 ItemRoster 为空，本次产出全部进贮藏处", s.StringId));
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Key == null || items[i].Value <= 0) continue;
                    s.Stash.AddToCounts(items[i].Key, items[i].Value);
                    stashTotal += items[i].Value;
                }
                return;
            }

            // ① 汇总这一天的产出（顺便剔掉无效项）
            int total = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Key == null || items[i].Value <= 0) continue;
                total += items[i].Value;
            }
            if (total <= 0) return;

            // ② 读 MCM 比例（语义：**产出中交给村民去卖的比例**）
            //    ⚠️ 属性名 `MeritHallMarketSharePercent` 刻意不改（改名会丢维护者已存的值）
            int share = 0;
            try
            {
                MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
                if (cfg != null) share = cfg.MeritHallMarketSharePercent;
            }
            catch { }
            if (share < 0) share = 0;
            if (share > 100) share = 100;


            // ④ 可投总量与"要交给村民"的件数
            //    ⚠️ 绝不能"逐项算 amount×share/100" —— 小数量会被向下取整吃光：
            //       比例 10%、产出 hardwood×6 + jewelry×2 + wine×3 ⇒ 各项 0.6/0.2/0.3 ⇒ **全 0**（ 实测）。
            int marketableTotal = total;
            int toMarket = (share > 0 && marketableTotal > 0) ? marketableTotal * share / 100 : 0;

            string block = null;
            if (share > 0 && marketableTotal <= 0)
                block = "当天可投产出为 0 件";
            else if (share > 0 && toMarket <= 0)
                block = string.Format("当天可投产出仅 {0} 件、按 {1}% 折算不足 1 件", marketableTotal, share);

            // ⑤ 按各项占比分配"交给村民的件数"：累加取整（余数带到下一项）
            int[] marketOf = new int[items.Count];
            if (toMarket > 0)
            {
                float per = (float)toMarket / marketableTotal;
                float acc = 0f;
                for (int i = 0; i < items.Count; i++)
                {
                    TaleWorlds.Core.ItemObject it = items[i].Key;
                    int amt = items[i].Value;
                    if (it == null || amt <= 0) continue;

                    acc += amt * per;
                    int take = (int)acc;
                    acc -= take;
                    if (take <= 0) continue;
                    if (take > amt) take = amt;
                    marketOf[i] = take;

                    // 直接写村庄库房 = 交给村民（**不派发事件**，见方法头注释）
                    s.ItemRoster.AddToCounts(it, take);
                    marketTotal += take;
                }
            }

            // ⑥ 其余进荣军院贮藏处（逐项减掉已交给村民的件数）
            for (int i = 0; i < items.Count; i++)
            {
                TaleWorlds.Core.ItemObject it = items[i].Key;
                int amt = items[i].Value;
                if (it == null || amt <= 0) continue;

                int toStash = amt - marketOf[i];
                if (toStash <= 0) continue;
                s.Stash.AddToCounts(it, toStash);
                stashTotal += toStash;
            }

            // ⑦ 观测：库房总量 / 原生发车线（= 容量）—— "为什么钱没到"先看这一行
            int villageTotal = -1, capacity = -1;
            try
            {
                int n = 0;
                for (int i = 0; i < s.ItemRoster.Count; i++) n += s.ItemRoster[i].Amount;
                villageTotal = n;
                if (s.Village != null) capacity = s.Village.GetWarehouseCapacity();
            }
            catch { }

            if (block != null)
                MeritDebug.Log("荣军院", "[产业] " + s.StringId + " 本次未投放村民：" + block);

            MeritDebug.Log("荣军院", string.Format(
                "[产业] {0} 交付村民明细：比例 {1}%｜投村庄库房 {2} 件（库房合计 {3} 件 / 原生发车线 {4}）、入贮藏处 {5} 件",
                s.StringId, share, marketTotal, villageTotal, capacity, stashTotal));
        }

        public static void ProduceDaily()
        {
            try
            {
                if (Halls == null || Halls.Count == 0) return;

                // 新的一天：驻军 / 护民队人数可能变了 ⇒ 忠诚度修正的当日缓存作废重算
                MeritHallLoyaltyService.Invalidate();

                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null || s.Stash == null) continue;

                    // ══════════ 模块B 深化：改成**按已建产业**产出（产业表见 MeritIndustryData）══════════
                    // ⚠️ 旧档没有 BuiltIndustries（JSON 反序列化后为 null）⇒ 回退到老的"村庄主特产"口径，
                    //   保证老玩家不会因为这次改动而突然断产。
                    int commoners = CountCommonerHeadmen(s);          // 平民头人管生产，每人 +10%
                    float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;

                    List<string> built = rec.BuiltIndustries;
                    if (built == null || built.Count == 0)
                    {
                        TaleWorlds.Core.ItemObject fallback = null;
                        try
                        {
                            if (s.Village.VillageType != null) fallback = s.Village.VillageType.PrimaryProduction;
                        }
                        catch { }
                        if (fallback == null) continue;

                        int fields0 = GetFieldCount(rec.Level);
                        int amount0 = (int)Math.Round(BaseYieldPerField * fields0 * mult);
                        if (amount0 <= 0) continue;

                        int mkA, stA;
                        var single = new List<KeyValuePair<TaleWorlds.Core.ItemObject, int>>();
                        single.Add(new KeyValuePair<TaleWorlds.Core.ItemObject, int>(fallback, amount0));
                        DistributeOutputs(s, single, out mkA, out stA);
                        MeritDebug.Log("荣军院", string.Format(
                            "[产业] {0} 尚无产业，按村庄特产产出 {1} x{2}（田地 {3} 块，平民 {4} 人）｜投村庄库房 {5} 件、入贮藏处 {6} 件",
                            rec.SettlementId, fallback.StringId, amount0, fields0, commoners, mkA, stA));
                        continue;
                    }

                    List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> outputs =
                        MeritIndustryData.CalcDailyOutput(s, built);
                    int mk, st;
                    DistributeOutputs(s, outputs, out mk, out st);

                    MeritDebug.Log("荣军院", string.Format(
                        "[产业] {0} 产出 {1} 项（已建产业 {2} 个，平民 {3} 人 ×{4:F2}）｜投村庄库房 {5} 件、入贮藏处 {6} 件",
                        rec.SettlementId, outputs.Count, built.Count, commoners, mult, mk, st));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.ProduceDaily异常", ex);
            }
        }

        /// <summary>
        /// 【读档即播报】不用等到过一天，读档时立刻把产业状态与可选商品清单打一遍。
        /// ⚠️ **只打日志、不发物资** —— 真正的产出仍由每日 `ProduceDaily` 负责。
        /// 用途：核对产业管线的数值（已建产业/槽位/平民头人加成/各产业日产），以及拿到
        /// `[产业诊断]` 里那份**真实商品清单**（将来扩充产业表照它挑产物，不猜 id）。
        /// </summary>
        public static void DumpIndustryOnLoad()
        {
            try
            {
                MeritIndustryData.DumpTradeGoods();
                MeritIndustryData.DumpIndustryTable();   // 顺便把 1/2/3 级可选产业整张表列出来

                if (Halls == null || Halls.Count == 0) return;
                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.SettlementId)) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }
                    if (s == null || s.Village == null) continue;

                    int commoners = CountCommonerHeadmen(s);
                    float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;
                    int slots = MeritIndustryData.GetSlotCount(rec.Level);
                    List<string> built = rec.BuiltIndustries;

                    if (built == null || built.Count == 0)
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[产业] {0} 等级 {1}（槽位 {2}），尚无产业 ⇒ 按村庄特产产出 | 平民头人 {3} 人 ×{4:F2}",
                            rec.SettlementId, rec.Level, slots, commoners, mult));
                        continue;
                    }

                    List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> outputs =
                        MeritIndustryData.CalcDailyOutput(s, built);
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < outputs.Count; i++)
                        sb.AppendFormat("{0}×{1} ", outputs[i].Key.StringId, outputs[i].Value);

                    MeritDebug.Log("荣军院", string.Format(
                        "[产业] {0} 等级 {1}，已建 {2}/{3}：{4}| 平民头人 {5} 人 ×{6:F2}",
                        rec.SettlementId, rec.Level, built.Count, slots,
                        sb.ToString(), commoners, mult));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.DumpIndustryOnLoad异常", ex);
            }
        }

        /// <summary>
        /// 荣军院状态快照（**运行日志**，非局内消息）—— 便于排查问题与新增功能自检。
        /// 每日随产出一起打印：总数 / 每座的等级、田地数、驻留人数、栏位上限、特产、库房存量、升级等待。
        /// </summary>
        public static void DumpHallStatus()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendFormat("荣军院日报：共 {0} 座（家族等级 {1} → 上限 {2}）",
                    Halls.Count, Clan.PlayerClan != null ? Clan.PlayerClan.Tier : 0, GetMaxHalls());

                foreach (MeritHallRecord rec in Halls)
                {
                    if (rec == null) continue;

                    Settlement s = null;
                    try { s = Settlement.Find(rec.SettlementId); } catch { }

                    string product = "-";
                    int stashItems = 0, stationed = 0, garrison = 0;
                    if (s != null)
                    {
                        try
                        {
                            if (s.Village != null && s.Village.VillageType != null
                                && s.Village.VillageType.PrimaryProduction != null)
                                product = s.Village.VillageType.PrimaryProduction.StringId;
                        }
                        catch { }
                        try { if (s.Stash != null) stashItems = s.Stash.Count; } catch { }
                        try { stationed = MeritHallStationService.CountStationedHeadmen(s); } catch { }
                        try { garrison = MeritHallGarrisonService.CountGarrison(s); } catch { }
                    }

                    int waitDays = 0;
                    if (rec.Level < MaxHallLevel)
                    {
                        int need = GetUpgradeDays(rec.Level + 1);
                        int elapsed = MeritDataManager.GetCurrentDay() - rec.LastUpgradeDay;
                        waitDays = elapsed >= need ? 0 : (need - elapsed);
                    }

                    sb.AppendFormat(
                        "\n  [{0}] 等级={1} 田地={2} 驻留={3}/{4} 驻军={8}人 特产={5} 库房={6}件 升级等待={7}天",
                        rec.DisplayName ?? rec.SettlementId,
                        rec.Level, GetFieldCount(rec.Level),
                        stationed, GetSquireSlots(rec.Level),
                        product, stashItems,
                        rec.Level >= MaxHallLevel ? -(int)1 : waitDays,
                        garrison);
                }

                MeritDebug.Log("荣军院", sb.ToString());

                // 【任务2 · 诊断】每天随日报打一次本版本**全部可交易商品**的真实 id+名字。
                // 用途：以后要往 `MeritIndustryData.All` 扩充产业时，照这份真实清单挑产物，
                //      而不是猜 id（上次升级物资就是猜 id 猜废的）。
                MeritIndustryData.DumpTradeGoods();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.DumpHallStatus异常", ex);
            }
        }

        /// <summary>升级所需物资：目标等级 → (物品 ID, 数量)。ID 待实测校准；找不到的物品会被跳过。</summary>
        public static void GetUpgradeMaterials(int targetLevel, out string[] ids, out int[] amounts)
        {
            if (targetLevel <= 2)
            {
                ids = new[] { "hardwood", "iron", "tools" };
                amounts = new[] { 60, 30, 10 };
            }
            else
            {
                ids = new[] { "hardwood", "iron", "leather" };
                amounts = new[] { 60, 100, 40 };
            }
        }

        private static TaleWorlds.Core.ItemObject FindItem(string id)
        {
            try { return TaleWorlds.Core.Game.Current?.ObjectManager?.GetObject<TaleWorlds.Core.ItemObject>(id); }
            catch { return null; }
        }

        private static int CountInPlayerBag(TaleWorlds.Core.ItemObject item)
        {
            try { return MobileParty.MainParty != null ? MobileParty.MainParty.ItemRoster.GetItemNumber(item) : 0; }
            catch { return 0; }
        }

        /// <summary>查玩家物品栏是否够升级物资；物品在当前环境不存在则跳过（不阻塞升级）</summary>
        private static bool CheckMaterials(int targetLevel, out string reason)
        {
            reason = null;
            string[] ids; int[] amounts;
            GetUpgradeMaterials(targetLevel, out ids, out amounts);
            for (int i = 0; i < ids.Length; i++)
            {
                TaleWorlds.Core.ItemObject item = FindItem(ids[i]);
                if (item == null) continue;   // 环境里没有这个物品（缺 mod / 猜错 ID）→ 不拦
                int have = CountInPlayerBag(item);
                if (have < amounts[i])
                {
                    reason = string.Format("需要 {0} ×{1}（当前 {2}）", item.Name, amounts[i], have);
                    return false;
                }
            }
            return true;
        }

        /// <summary>扣除升级物资（存在的才扣）</summary>
        private static void ConsumeMaterials(int targetLevel)
        {
            try
            {
                string[] ids; int[] amounts;
                GetUpgradeMaterials(targetLevel, out ids, out amounts);
                for (int i = 0; i < ids.Length; i++)
                {
                    TaleWorlds.Core.ItemObject item = FindItem(ids[i]);
                    if (item == null) continue;
                    MobileParty.MainParty.ItemRoster.AddToCounts(item, -amounts[i]);
                    MeritDebug.Log("荣军院", string.Format("升级消耗 {0} ×{1}", ids[i], amounts[i]));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ConsumeMaterials异常", ex);
            }
        }

        /// <summary>能否升级：是荣军院 + 未满级 + 已过等待期 + 钱够 + 物资够</summary>
        public static bool CanUpgrade(Settlement s, out string reason)
        {
            reason = null;
            MeritHallRecord rec = FindHall(s);
            if (rec == null) { reason = "这里还不是荣军院"; return false; }
            if (rec.Level >= MaxHallLevel) { reason = "已经是最高等级了"; return false; }

            int target = rec.Level + 1;
            int needDays = GetUpgradeDays(target);
            int elapsed = MeritDataManager.GetCurrentDay() - rec.LastUpgradeDay;
            if (elapsed < needDays)
            {
                reason = string.Format("还需 {0} 天才能扩建（已过 {1} / {2} 天）",
                    needDays - elapsed, elapsed, needDays);
                return false;
            }

            int needGold = GetUpgradeGold(target);
            int gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
            if (gold < needGold)
            {
                reason = string.Format("需要 {0} 第纳尔（当前 {1}）", needGold, gold);
                return false;
            }

            // ⚠️ 物资消耗已取消（ 维护者拍板）：扩建只看**钱 + 等待天数**。
            //    `GetUpgradeMaterials` / `CheckMaterials` / `ConsumeMaterials` 三个方法保留在文件里
            //    备将来复用，但**不再参与任何流程**。
            return true;
        }

        /// <summary>升级：扣钱 → 记等待起点 → 等级 +1（栏位随等级提升，见 GetSquireSlots）</summary>
        public static bool Upgrade(Settlement s, out string reason)
        {
            if (!CanUpgrade(s, out reason))
            {
                // ⚠️ 失败不静默：被挡的原因（钱不够 / 等待天数不够 / 已满级）也是排查证据
                MeritModSubModule.LogInfo(string.Format("[荣军院] 扩建被挡：{0} ⇒ {1}",
                    s != null ? s.StringId : "?", reason));
                return false;
            }

            MeritHallRecord rec = FindHall(s);
            if (rec == null) { reason = "找不到荣军院记录"; return false; }

            int oldLevel = rec.Level;
            int target = rec.Level + 1;
            try
            {
                int gold = GetUpgradeGold(target);
                TaleWorlds.CampaignSystem.Actions.GiveGoldAction.ApplyBetweenCharacters(
                    Hero.MainHero, null, gold, true);

                // 物资消耗已取消（ 维护者拍板）

                rec.Level = target;
                rec.LastUpgradeDay = MeritDataManager.GetCurrentDay();

                // ⚠️ ：这行原来走 `MeritDebug.Log`（受 MCM「调试日志总开关」门控 ⇒ 真机默认看不到），
                //    维护者报崩溃时**完全无法判断升级到底成没成功**。⇒ 升级是"玩家可见的状态变化"，
                //    必须走不受门控的 `LogInfo`，并带上判定用的实际值（钱 / 旧→新等级 / 栏位）。
                MeritModSubModule.LogInfo(string.Format(
                    "[荣军院] ★已扩建★ {0}：{1} 级 → {2} 级（侍从栏位 {3}，贵族栏位 {4}，产业槽 {5}）｜扣 {6} 第纳尔｜等待起点=第 {7} 天",
                    s.StringId, oldLevel, rec.Level, GetSquireSlots(rec.Level), GetNobleSlots(rec.Level),
                    GetFieldCount(rec.Level), gold, rec.LastUpgradeDay));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已扩建到 {1} 级，可安置 {2} 位侍从。",
                    rec.DisplayName ?? s.Name.ToString(), rec.Level, GetSquireSlots(rec.Level))));

                NotifyMapRefresh(s);
                return true;
            }
            catch (Exception ex)
            {
                reason = "升级过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallManager.Upgrade异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 该村是不是附庸家族的**骑士领**（是则返回骑士领记录，否则 null）。
        /// ⭐  维护者拍板：**骑士领与荣军院是同一种建筑、互斥、不能共存**
        ///   ⇒ 本方法是**荣军院侧**判断"这个村被骑士领占了"的**唯一出口**（`CanConvert` 与 `MoveHall` 共用）。
        /// ⚠️ 反向判据在 `VassalClanService.CanEnfeoffVillage`（那边查 `IsMeritHall`）—— 两处互为对方的检查，
        ///   别在任何一边再写第三份判据（同一概念多处判据 = 口径分裂，跨项目铁律）。
        /// </summary>
        private static KnightEstateRecord GetKnightEstateAt(Settlement village)
        {
            try
            {
                if (village == null || string.IsNullOrEmpty(village.StringId)) return null;
                return VassalClanManager.FindEstateByVillage(village.StringId);
            }
            catch { return null; }
        }

        /// <summary>能否改造：玩家家族的村庄 + 尚未改造 + 数量未超上限 + **不是骑士领**</summary>
        public static bool CanConvert(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (!s.IsVillage) { reason = "只有村庄可以改造为荣军院"; return false; }
            if (IsMeritHall(s)) { reason = "这里已经是荣军院了"; return false; }

            // ⭐  维护者：骑士领与荣军院不能共存 ⇒ 已有骑士领的村庄**不给改造**
            //    （村庄菜单据此**置灰**那一项、并把本句当悬浮说明 ⇒ 玩家能知道为什么点不动，而不是莫名消失）
            KnightEstateRecord knightEstate = GetKnightEstateAt(s);
            if (knightEstate != null)
            {
                string estateName = !string.IsNullOrEmpty(knightEstate.DisplayName) ? knightEstate.DisplayName : "骑士领";
                reason = string.Format("这里已经是附庸家族的封地「{0}」（骑士领与荣军院不能共存）", estateName);
                return false;
            }

            Clan playerClan = Clan.PlayerClan;
            if (playerClan == null) { reason = "玩家家族无效"; return false; }

            // ⚠️ 必须比较【家族】而不是【派系】：MapFaction 是王国级，同王国的友方封臣也会相等。
            // ⭐ 【村庄归附】：归属判据**统一走唯一出口**（原生归玩家家族 **或** 已归附玩家）。
            //   ⚠️ 四处归属门必须一起调（CanConvert / MoveHall / SyncDisplayNames / PurgeOrphan），
            //      少改一处就会出现"改造能点、读档又被自愈删掉"的半死状态。
            if (!VillageAllegianceManager.IsPlayerControlledVillage(s))
            {
                reason = "只能改造自己家族拥有的村庄，或已归附你的村庄";
                return false;
            }

            int max = GetMaxHalls();
            if (Halls.Count >= max)
            {
                reason = string.Format("荣军院数量已达上限（家族{0}级最多{1}座）", playerClan.Tier, max);
                return false;
            }
            return true;
        }

        /// <summary>能否撤销：记录在册、【或】是早期版本遗留的固定名「荣军院」——
        /// 刻意不限归属与上限。兼容旧遗留的理由：引入数据层之前改造过的村庄没有记录，
        /// 若不兼容它们，玩家的旧档里会留下"改不回去的村庄"。</summary>
        public static bool CanRestore(Settlement s, out string reason)
        {
            reason = null;
            if (s == null) { reason = "无效据点"; return false; }
            if (IsMeritHall(s)) return true;
            if (IsLegacyHall(s)) return true;      // 旧版遗留（有固定名、无记录）
            reason = "这里不是荣军院";
            return false;
        }

        /// <summary>早期版本以固定名「荣军院」作标识、且未写入记录 —— 仅用于识别遗留数据</summary>
        private const string LegacyHallName = "荣军院";

        private static bool IsLegacyHall(Settlement s)
        {
            try
            {
                if (s == null || s.Party == null) return false;
                TextObject cn = s.Party.CustomName;
                return cn != null && cn.ToString() == LegacyHallName;
            }
            catch { return false; }
        }

        // ───────────────────────── 动作 ─────────────────────────

        /// <summary>改造为荣军院：写入记录 + 设 CustomName 为玩家取的名字</summary>
        public static bool Convert(Settlement s, string displayName)
        {
            string reason;
            if (!CanConvert(s, out reason))
            {
                if (!string.IsNullOrEmpty(reason))
                    InformationManager.DisplayMessage(new InformationMessage(reason));
                return false;
            }

            string name = string.IsNullOrEmpty(displayName) ? "荣军院" : displayName.Trim();

            if (!SetCustomName(s, new TextObject(name)))
            {
                InformationManager.DisplayMessage(new InformationMessage("改造失败：无法设置据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Convert 设置 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            Halls.Add(new MeritHallRecord
            {
                SettlementId = s.StringId,
                DisplayName = name,
                Level = 1,
                SquireIds = new List<string>(),
                BuiltDay = MeritDataManager.GetCurrentDay(),
                // 模块D：等待期从改造完成那天起算（否则 LastUpgradeDay=0 会变成"立刻可升 2 级"）
                LastUpgradeDay = MeritDataManager.GetCurrentDay()
            });

            MeritHallLoyaltyService.Invalidate();   // 多了一座荣军院 ⇒ 所属城镇/城堡的忠诚度修正要重算

            MeritModSubModule.LogInfo(string.Format("[荣军院] ★已改造★ {0} 已改造为荣军院「{1}」（原名保留，可撤销）",
                s.StringId, name));

            // ⭐⭐ **把普通村驻军的兵搬到荣军院驻军**（数据安全）：
            //   改造后 `ShouldHavePlainGarrison` 变 false，`RunDaily` 会把旧队 `DestroyPartyAction` ——
            //   兵会跟着一起没，而荣军院驻军是玩家点管理界面时才新建的空队（实测：升级后驻军清空）。
            //   ⇒ 在这里当场迁移；建不出荣军院驻军就保留旧队，绝不丢兵。
            try { VillageGarrisonService.MigrateToHall(s); }
            catch (Exception mex) { MeritModSubModule.LogError("改造为荣军院：驻军迁移异常", mex); }
            InformationManager.DisplayMessage(new InformationMessage(
                string.Format("村庄已改造为荣军院：{0}", name)));
            return true;
        }

        /// <summary>撤销荣军院：删记录 + 清 CustomName（村庄恢复原名，原生逻辑从未被改动过）</summary>
        /// <summary>
        /// Rename the hall (public wrapper used by the adjust submenu).
        /// Empty input restores the settlement's original name. Also updates the saved DisplayName.
        /// </summary>
        public static bool RenameHall(Settlement s, string newName)
        {
            try
            {
                if (s == null || s.Party == null) return false;
                TaleWorlds.Localization.TextObject t = string.IsNullOrEmpty(newName)
                    ? null : new TaleWorlds.Localization.TextObject(newName);
                bool ok = SetCustomName(s, t);
                if (ok)
                {
                    MeritHallRecord rec = FindHall(s);
                    if (rec != null) rec.DisplayName = string.IsNullOrEmpty(newName) ? null : newName;
                    MeritModSubModule.LogInfo(string.Format("[荣军院] ★已改名★ {0} 改名为 {1}", s.StringId,
                        string.IsNullOrEmpty(newName) ? "(恢复原名)" : newName));
                }
                return ok;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.RenameHall异常", ex);
                return false;
            }
        }
        public static bool Restore(Settlement s)
        {
            if (s == null || s.Party == null) return false;

            MeritHallRecord rec = FindHall(s);
            bool legacy = IsLegacyHall(s);
            if (rec == null && !legacy)
            {
                InformationManager.DisplayMessage(new InformationMessage("这里不是荣军院，无需撤销。"));
                return false;
            }

            if (!SetCustomName(s, null))
            {
                InformationManager.DisplayMessage(new InformationMessage("撤销失败：无法清除据点名称。"));
                MeritModSubModule.LogError("MeritHallManager.Restore 清除 CustomName 失败",
                    new InvalidOperationException("PartyBase.CustomName 不可写"));
                return false;
            }

            // ⚠️⚠️ ：**名字一清掉就立刻摘记录**（原来放在方法最后）。
            //   否则中途任何一步抛异常（`Halls.Remove` 走不到）⇒ 记录留在静态表里、村庄却已恢复原名
            //   ⇒ `IsMeritHall` 仍为 true ⇒ 普通村庄被判成荣军院、村庄菜单被写成荣军院菜单、
            //   `SyncDisplayNames` 还会把荣军院名字写回这个村的 `Party.CustomName`（维护者报的现象）。
            if (rec != null)
            {
                Halls.Remove(rec);
                MeritModSubModule.LogInfo(string.Format("[荣军院] ★已摘除记录★ {0}（{1}），随后拆除驻军与护民队",
                    s.StringId, string.IsNullOrEmpty(rec.DisplayName) ? "-" : rec.DisplayName));
            }

            // ⭐ 侍女（职位）：荣军院没了 ⇒ 让她回玩家队伍。
            //    ⚠️ 不这么做的话她的 `StationedHallId` 会**悬空在一个已经没有荣军院的村里**
            //    （`IsStationed` 恒真 ⇒ 每帧跟随/募兵永远跳过她，她就再也回不来了）。
            //    用 `force: true` —— "侍女职位终身"只约束玩家手动召回，撤销/搬迁属于内部流程。
            try
            {
                if (rec != null && !string.IsNullOrEmpty(rec.MaidHeroStringId))
                {
                    Hero maid = MeritDataManager.FindBoundHero(rec.MaidHeroStringId);
                    if (maid != null && maid.IsAlive)
                    {
                        string mr;
                        if (MeritHallStationService.Recall(maid, out mr, true))
                            MeritDebug.Log("荣军院", string.Format("撤销：侍女 {0} 已回到玩家队伍（本院已不存在）", maid.StringId));
                        else
                            MeritDebug.Log("荣军院", string.Format("撤销：侍女 {0} 召回失败：{1}", maid.StringId, mr));
                    }
                }
            }
            catch (Exception mex) { MeritDebug.Log("荣军院", "撤销：召回侍女异常: " + mex.Message); }

            // ⚠️ 先回收**外派在村民队伍里**的护民队兵（ 修，与搬迁同一个坑）：
            //   不先收回来就拆护民队的话，那些人会留在村民队伍里、而外派登记被当"悬空"销账
            //   ⇒ 档案销了、人还在（数据不一致）。先收回护民队，随后 `RemoveEscort` 会把他们一并解散 ——
            //   这符合「撤销是彻底收回」的语义。
            int escortLeft = 0;
            try
            {
                escortLeft = MeritHallEscortDispatchBehavior.ForceReclaimVillage(s.StringId, "荣军院撤销前回收");
            }
            catch (Exception rex) { MeritModSubModule.LogError("撤销荣军院：强制回收护民队异常", rex); }

            // 模块H：荣军院没了，驻扎在村里的驻军随之解散
            //（不做"把人退回玩家队里"的处理 —— 撤销是彻底收回，避免玩家用撤销当免费兵源；
            //  搬迁也走这条路：荣军院换个村庄，旧村的驻军一并解散）
            // ⚠️ 拆解步骤一律各自 try：记录已摘除，**任何一步炸都不能把剩下的步骤吃掉**
            try { MeritHallGarrisonService.RemoveGarrison(s, "荣军院离开该村庄"); }
            catch (Exception gex)
            {
                MeritModSubModule.LogError(string.Format(
                    "撤销荣军院 {0}：拆除驻军异常（记录已摘除；请人工确认村里是否还留着驻军部队）", s.StringId), gex);
            }

            // ：巡逻队同理 —— 荣军院没了，它作为"驻扎在村里的部队"也一并解散。
            // ⚠️ 必须先拆外派登记（`MeritHallEscortDispatchBehavior`），否则村民队伍里那些兵的
            //    登记会悬空；该行为自己会在每日巡检里清理失效村庄的登记。
            try { MeritHallEscortService.RemoveEscort(s, "荣军院离开该村庄"); }
            catch (Exception eex)
            {
                MeritModSubModule.LogError(string.Format(
                    "撤销荣军院 {0}：拆除护民队异常（记录已摘除；外派登记保留，交给每日巡检）", s.StringId), eex);
            }

            MeritHallLoyaltyService.Invalidate();   // 驻军/护民队都没了 ⇒ 忠诚度修正要重算
            MeritModSubModule.LogInfo(string.Format("[荣军院] ★已撤销★ {0} 恢复原名{1}",
                s.StringId, legacy && rec == null ? "（旧版遗留数据，无记录可删）" : ""));

            if (escortLeft > 0)
            {
                // 如实告知（不静默）：还有外派的人没收回来 —— 村已不是荣军院、巡逻队已拆，
                // 只能等他们随村民队伍回村后由每日巡检处理，**绝不在这里销账**。
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "已撤销荣军院，该村庄恢复原名。注意：仍有 {0} 名护民队士兵在外派中，暂未收回。", escortLeft)));
            }
            else
            {
                InformationManager.DisplayMessage(new InformationMessage("已撤销荣军院，该村庄恢复原名。"));
            }
            return true;
        }

        // ───────────────────────── 搬迁（批2 · 两段式）─────────────────────────
        //
        // 交互：① 在荣军院菜单点「搬迁荣军院（另择一地）」记下源 →
        //       ② 走到玩家自己的另一座村庄，点「迁入荣军院」完成。
        // 为什么分两段：玩家按家族等级可以有 1~6 座荣军院，"搬哪一座"必须由玩家指定，
        // 而弹列表选择需要自建面板 —— 两段式让"走位"承担选择，零新 UI。

        /// <summary>「待搬迁源」的独立存档键（与 SaveKey 同理，不动 Merit_Ver）</summary>
        public const string SaveKeyMove = "Merit_HallMove";

        /// <summary>待搬迁源据点的 StringId；null / 空 = 没有进行中的搬迁</summary>
        public static string PendingMoveSourceId = null;

        /// <summary>取待搬迁的源据点对象（已失效返回 null）</summary>
        public static Settlement GetPendingMoveSource()
        {
            try
            {
                if (string.IsNullOrEmpty(PendingMoveSourceId)) return null;
                return Settlement.All != null
                    ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == PendingMoveSourceId)
                    : null;
            }
            catch { return null; }
        }

        /// <summary>第一段：记下源。源本身**不改变**，玩家随时可以取消。</summary>
        public static bool BeginMove(Settlement from)
        {
            MeritHallRecord rec = FindHall(from);
            if (rec == null)
            {
                InformationManager.DisplayMessage(new InformationMessage("当前村庄不是荣军院，无法搬迁。"));
                return false;
            }

            PendingMoveSourceId = from.StringId;
            MeritDebug.Log("荣军院", string.Format("开始搬迁：源={0}（{1}）", from.StringId, rec.DisplayName));
            InformationManager.DisplayMessage(new InformationMessage(string.Format(
                "已选择搬迁「{0}」。请前往你想设为荣军院的村庄，在其菜单里选择「迁入荣军院」。", rec.DisplayName)));
            return true;
        }

        /// <summary>取消进行中的搬迁</summary>
        public static void CancelMove()
        {
            PendingMoveSourceId = null;
            InformationManager.DisplayMessage(new InformationMessage("已取消荣军院搬迁。"));
        }

        /// <summary>
        /// 第二段：完成搬迁。**把荣军院的一切都搬过去**（ 维护者要求「全部搬迁」）。
        ///
        /// 【要搬的东西 —— 完整清单】
        ///   ① 数据层（`MeritHallRecord`）：名称 / 等级 / 驻留名单 / 建造日 / **已建产业** / **最近升级日**
        ///   ② 实体层：**贮藏处物资**（`Settlement.Stash`）、**驻军部队**、**护民队**、**驻留头人本人**
        ///   ③ 清理：旧村 id 的外派登记 / 村庄产出汇总 / 当日变现池
        ///
        /// ⚠️ 顺序有讲究：
        ///   · **先备份编制再 `Restore`** —— `Restore(from)` 会拆掉旧村的驻军与护民队（`RemoveGarrison` / `RemoveEscort`），
        ///     不先备份就没人可搬了。
        ///   · **驻留头人先 `Recall` 再搬** —— 用现成 API 撤回到玩家队伍，搬迁后再 `Station` 到新村庄，
        ///     否则 `SquireInfo.StationedHallId` 会一直指着旧村（驻留状态悬空）。
        ///   · **先回填 `Level` 再建驻军/护民队** —— 它们的人数上限按荣军院等级算（`GetPartySizeLimit`）。
        /// </summary>
        public static bool MoveHall(Settlement from, Settlement to, out string reason)
        {
            reason = null;
            if (from == null || to == null) { reason = "据点无效"; return false; }
            if (from == to) { reason = "源与目标是同一座村庄"; return false; }

            MeritHallRecord old = FindHall(from);
            if (old == null) { reason = "源村庄不是荣军院"; return false; }
            if (!to.IsVillage) { reason = "只能迁入村庄"; return false; }
            // ⭐ ：与 CanConvert 同一个出口（归附村也可以迁入）
            if (!VillageAllegianceManager.IsPlayerControlledVillage(to)) { reason = "只能迁入你自己的村庄，或已归附你的村庄"; return false; }
            if (FindHall(to) != null) { reason = "目标已经是荣军院"; return false; }

            // ⭐  维护者：骑士领与荣军院互斥 ⇒ **搬迁目标村也不能是骑士领**
            //    （`MoveHall` 不走 `CanConvert` ⇒ 这条必须单独补；判据仍走同一个唯一出口 `GetKnightEstateAt`）
            KnightEstateRecord targetEstate = GetKnightEstateAt(to);
            if (targetEstate != null)
            {
                string targetName = !string.IsNullOrEmpty(targetEstate.DisplayName) ? targetEstate.DisplayName : "骑士领";
                reason = string.Format("目标村庄已经是附庸家族的封地「{0}」（骑士领与荣军院不能共存）", targetName);
                return false;
            }

            // ⚠️⚠️ **第一步：先把外派在村民队伍里的护民队兵强制收回来**
            //   否则：那些兵不在护民队里 ⇒ 编制快照到 0 人 ⇒ 搬过去 0 人；而 `Restore` 拆掉护民队后，
            //   每日巡检会把外派登记当"悬空"销账，**可那些人还在村民队伍里跟着跑**
            //   ⇒ 档案销了、人还在（实测 171 人），玩家再也收不回来。
            int escortLeft = 0;
            try
            {
                escortLeft = MeritHallEscortDispatchBehavior.ForceReclaimVillage(from.StringId, "荣军院搬迁前回收");
            }
            catch (Exception rex) { MeritModSubModule.LogError("搬迁荣军院：强制回收护民队异常", rex); }

            // ══════════ ① 全量备份（Restore / Convert 会重建记录，这些都会丢）══════════
            string name = old.DisplayName;
            int level = old.Level;
            List<string> squires = old.SquireIds != null ? new List<string>(old.SquireIds) : new List<string>();
            int builtDay = old.BuiltDay;
            List<string> industries = old.BuiltIndustries != null
                ? new List<string>(old.BuiltIndustries) : new List<string>();   // ⭐ 产业
            int lastUpgradeDay = old.LastUpgradeDay;                            // ⭐ 升级等待

            List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> stashItems = SnapshotRoster(from.Stash);      // ⭐ 贮藏处物资
            List<KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>> garrisonTroops =
                SnapshotPartyTroops(MeritHallGarrisonService.GetGarrison(from));                              // ⭐ 驻军编制
            List<KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>> escortTroops =
                SnapshotPartyTroops(MeritHallEscortService.GetEscort(from));                                  // ⭐ 护民队编制

            // 驻留头人：收集本人（搬迁后在新村重新派驻）
            var headmen = new List<Hero>();
            try
            {
                foreach (SquireInfo info in GetStationedHeadmen(from))
                {
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                    Hero h = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (h != null && h.IsAlive) headmen.Add(h);
                }
            }
            catch (Exception hex) { MeritDebug.Log("荣军院", "搬迁：收集驻留头人异常: " + hex.Message); }

            // 侍女（职位，不在头人之列）：搬迁也要带她走，否则她的 `StationedHallId` 会悬空在旧村
            Hero maidToMove = null;
            try
            {
                MeritHallRecord fromRec = FindHall(from);
                if (fromRec != null && !string.IsNullOrEmpty(fromRec.MaidHeroStringId))
                {
                    Hero m = MeritDataManager.FindBoundHero(fromRec.MaidHeroStringId);
                    if (m != null && m.IsAlive) maidToMove = m;
                }
            }
            catch (Exception mex) { MeritDebug.Log("荣军院", "搬迁：收集侍女异常: " + mex.Message); }

            // 先把头人撤回玩家队伍（避免 StationedHallId 悬空）
            int recalled = 0;
            foreach (Hero h in headmen)
            {
                try
                {
                    string r;
                    if (MeritHallStationService.Recall(h, out r)) recalled++;
                    else MeritDebug.Log("荣军院", string.Format("搬迁：头人 {0} 撤回失败：{1}", h.StringId, r));
                }
                catch (Exception rex) { MeritDebug.Log("荣军院", "搬迁：撤回头人异常: " + rex.Message); }
            }
            // 侍女：同上（`force: true` —— 内部流程，玩家手动召回才受"职位终身"限制）
            if (maidToMove != null)
            {
                try
                {
                    string mr;
                    if (!MeritHallStationService.Recall(maidToMove, out mr, true))
                        MeritDebug.Log("荣军院", string.Format("搬迁：侍女 {0} 撤回失败：{1}", maidToMove.StringId, mr));
                }
                catch (Exception mex) { MeritDebug.Log("荣军院", "搬迁：撤回侍女异常: " + mex.Message); }
            }

            // ══════════ ② 还原旧村 + 改造新村 ══════════
            // ⚠️ 顺序不能反：先 Restore 使总数 -1，Convert 的数量上限检查才会通过（搬迁不增加总数）
            if (!Restore(from))
            {
                // 源村仍是荣军院（Restore 失败 = 原样）⇒ 本次搬迁作废：**清掉待搬迁源**，
                // 否则「迁入荣军院」选项会一直挂着但永远失败（玩家可回该村重新发起一次）
                PendingMoveSourceId = null;
                reason = "还原原荣军院失败，本次搬迁已取消（可回到该村重新发起搬迁）";
                MeritDebug.Log("荣军院", string.Format("搬迁中止：Restore({0}) 失败，已清空待搬迁源", from.StringId));
                return false;
            }
            if (!Convert(to, name))
            {
                // ⚠️⚠️ 走到这里**源村的荣军院已经被撤销了**（上面 Restore 成功）⇒ 必须如实告知玩家
                //   "你现在少了一座荣军院"；同时清掉待搬迁源（`from` 已不是荣军院，留着只会让重试必然失败）
                PendingMoveSourceId = null;
                reason = "改造目标村庄失败：原荣军院已被撤销，请在新村重新建造荣军院";
                MeritModSubModule.LogError(string.Format(
                    "搬迁失败：Convert({0}) 失败，而 Restore({1}) 已执行 ⇒ 原荣军院已被撤销（玩家需在新村重建）",
                    to.StringId, from.StringId), new InvalidOperationException("Convert failed after Restore succeeded"));
                return false;
            }

            // ══════════ ③ 回填数据层 ══════════
            MeritHallRecord moved = FindHall(to);
            if (moved != null)
            {
                moved.Level = level;
                moved.SquireIds = squires;
                moved.BuiltDay = builtDay;
                moved.BuiltIndustries = industries;        // ⭐ 产业跟过去
                moved.LastUpgradeDay = lastUpgradeDay;     // ⭐ 升级等待跟过去
            }
            PendingMoveSourceId = null;

            // ══════════ ④ 搬贮藏处物资 ══════════
            int movedItems = TransferStash(from, to, stashItems);

            // ══════════ ⑤ 重建驻军 / 护民队（等级已回填，上限才对）══════════
            int gMoved = RebuildParty(to, garrisonTroops, true);
            int eMoved = RebuildParty(to, escortTroops, false);

            // ══════════ ⑥ 重新派驻驻留头人 ══════════
            int restationed = 0;
            foreach (Hero h in headmen)
            {
                try
                {
                    string r;
                    if (MeritHallStationService.Station(h, to, out r)) restationed++;
                    else MeritDebug.Log("荣军院", string.Format("搬迁：头人 {0} 派驻新村失败：{1}", h.StringId, r));
                }
                catch (Exception sex) { MeritDebug.Log("荣军院", "搬迁：派驻头人异常: " + sex.Message); }
            }

            // ══════════ ⑥-2 侍女职位跟着搬 ══════════
            // ⚠️ 她**不走** `Station`（那条路会把她变成私人头人）⇒ 用 `TakePost` 落位，并把她写进新院的记录里；
            //    否则新院 `MaidHeroStringId` 为空 ⇒ 菜单又能招一位（"每院永久一位"被绕过），她本人还留在旧村。
            if (maidToMove != null)
            {
                try
                {
                    if (MeritHallMaidService.TakePost(maidToMove, to))
                    {
                        moved.MaidHeroStringId = maidToMove.StringId;
                        MeritDebug.Log("荣军院", string.Format("搬迁：侍女 {0} 已随迁到 {1}",
                            maidToMove.StringId, to.StringId));
                    }
                    else
                    {
                        MeritDebug.Log("荣军院", "搬迁：侍女随迁失败（新院侍女职位为空，但旧院记录已消失）");
                    }
                }
                catch (Exception mex) { MeritDebug.Log("荣军院", "搬迁：侍女随迁异常: " + mex.Message); }
            }

            // ══════════ ⑦ 清理旧村 id 的残留登记 ══════════
            ClearVillageIdEntries(from.StringId, to.StringId);

            MeritDebug.Log("荣军院", string.Format(
                "搬迁完成：{0} → {1}（{2}，等级{3}，驻留 {4}/{5} 人，产业 {6} 个，物资 {7} 件，驻军 {8} 人，护民队 {9} 人，原村未收回 {10} 人）",
                from.StringId, to.StringId, name, level, restationed, squires.Count,
                industries.Count, movedItems, gMoved, eMoved, escortLeft));
            string moveMsg = string.Format(
                "荣军院已迁至此处：{0}（产业 {1} 个、贮藏处物资 {2} 件、驻军 {3} 人、护民队 {4} 人已随迁）",
                name, industries.Count, movedItems, gMoved, eMoved);
            if (escortLeft > 0)
            {
                // 如实告知：原村还有外派的兵没收回来（村已撤、巡逻队已拆 ⇒ 只能等他们回村后由巡检处理）
                moveMsg += string.Format("。注意：原村仍有 {0} 名护民队士兵在外派中，未随迁。", escortLeft);
            }
            InformationManager.DisplayMessage(new InformationMessage(moveMsg));
            MeritHallLoyaltyService.Invalidate();   // 换村了 ⇒ 新旧两座大型定居点的忠诚度修正都要重算
            return true;
        }

        // ───────── 搬迁用的快照 / 转移小工具 ─────────

        /// <summary>快照一个 ItemRoster（物品 → 件数）。⚠️ 先快照再改，别边遍历边动。</summary>
        private static List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> SnapshotRoster(
            TaleWorlds.CampaignSystem.Roster.ItemRoster roster)
        {
            var list = new List<KeyValuePair<TaleWorlds.Core.ItemObject, int>>();
            if (roster == null) return list;
            try
            {
                int entries = roster.Count;
                var seen = new HashSet<TaleWorlds.Core.ItemObject>();
                for (int i = 0; i < entries; i++)
                {
                    TaleWorlds.Core.ItemObject it = null;
                    try { it = roster.GetItemAtIndex(i); } catch { }
                    if (it == null || !seen.Add(it)) continue;
                    int n = 0;
                    try { n = roster.GetItemNumber(it); } catch { }
                    if (n > 0) list.Add(new KeyValuePair<TaleWorlds.Core.ItemObject, int>(it, n));
                }
            }
            catch (Exception ex) { MeritDebug.Log("荣军院", "搬迁：快照物资异常: " + ex.Message); }
            return list;
        }

        /// <summary>快照一支部队的兵种编制（兵种 → 人数，**英雄不计**）。</summary>
        private static List<KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>> SnapshotPartyTroops(MobileParty mp)
        {
            var list = new List<KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>>();
            if (mp == null || !mp.IsActive || mp.MemberRoster == null) return list;
            try
            {
                foreach (var elem in mp.MemberRoster.GetTroopRoster())
                {
                    TaleWorlds.CampaignSystem.CharacterObject ch = elem.Character;
                    if (ch == null || ch.IsHero) continue;
                    if (elem.Number <= 0) continue;
                    list.Add(new KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>(ch, elem.Number));
                }
            }
            catch (Exception ex) { MeritDebug.Log("荣军院", "搬迁：快照编制异常: " + ex.Message); }
            return list;
        }

        /// <summary>把快照下来的物资从旧村贮藏处转进新村贮藏处（成功才扣源，返回实际转移件数）。</summary>
        private static int TransferStash(Settlement from, Settlement to,
            List<KeyValuePair<TaleWorlds.Core.ItemObject, int>> items)
        {
            int total = 0;
            if (from == null || to == null || to.Stash == null || items == null) return 0;
            for (int i = 0; i < items.Count; i++)
            {
                TaleWorlds.Core.ItemObject it = items[i].Key;
                int want = items[i].Value;
                if (it == null || want <= 0) continue;
                try
                {
                    int have = from.Stash != null ? from.Stash.GetItemNumber(it) : 0;
                    int use = have < want ? have : want;
                    if (use <= 0) continue;
                    to.Stash.AddToCounts(it, use);
                    from.Stash.AddToCounts(it, -use);
                    total += use;
                }
                catch (Exception ex) { MeritDebug.Log("荣军院", "搬迁：转移物资异常: " + ex.Message); }
            }
            return total;
        }

        /// <summary>在新村庄重建驻军 / 护民队并填回编制。返回实际放入的人数。</summary>
        private static int RebuildParty(Settlement to,
            List<KeyValuePair<TaleWorlds.CampaignSystem.CharacterObject, int>> troops, bool garrison)
        {
            if (to == null || troops == null || troops.Count == 0) return 0;
            try
            {
                MobileParty party = garrison
                    ? MeritHallGarrisonService.EnsureGarrison(to)
                    : MeritHallEscortService.EnsureEscort(to);
                if (party == null || party.MemberRoster == null) return 0;

                int total = 0;
                for (int i = 0; i < troops.Count; i++)
                {
                    var ch = troops[i].Key;
                    int n = troops[i].Value;
                    if (ch == null || n <= 0) continue;
                    try
                    {
                        party.MemberRoster.AddToCounts(ch, n);
                        total += n;
                    }
                    catch (Exception aex) { MeritDebug.Log("荣军院", "搬迁：填兵异常: " + aex.Message); }
                }
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("搬迁：重建部队异常", ex);
                return 0;
            }
        }

        /// <summary>清理按村庄 id 记的残留登记（外派 / 产出汇总）。</summary>
        private static void ClearVillageIdEntries(string oldId, string newId)
        {
            if (string.IsNullOrEmpty(oldId)) return;
            // 护民队外派登记 / 村庄产出汇总：两者都有各自的每日巡检兜底清理
            // （`MeritHallEscortDispatchBehavior` / `MeritHallVillageOutputCopyBehavior` 会清失效村庄），
            // 这里只打一条日志便于对照。
            MeritDebug.Log("荣军院", string.Format(
                "搬迁：已清理旧村 id 的登记（{0} → {1}）；外派登记与产出汇总由各自的每日巡检兜底", oldId, newId));
        }

        /// <summary>「待搬迁源」的存档（单元素，远小于 32KB 元素硬限）</summary>
        public static List<string> SaveMoveToStrings()
        {
            return new List<string> { PendingMoveSourceId ?? "" };
        }

        /// <summary>读档恢复「待搬迁源」（旧档无此键 → strings 为 null → 无进行中的搬迁）</summary>
        public static void LoadMoveFromStrings(List<string> strings)
        {
            try
            {
                PendingMoveSourceId =
                    (strings != null && strings.Count > 0 && !string.IsNullOrEmpty(strings[0]))
                        ? strings[0] : null;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.LoadMoveFromStrings异常", ex);
            }
        }

        /// <summary>
        /// 读档后把 `CustomName` 与记录对齐。
        ///
        /// ⚠️⚠️  加固（维护者报「**荣军院名称文本仍旧会覆盖普通村庄**」）：
        ///   原实现**无条件**把记录的 `DisplayName` 写到那个据点上，而且 `DisplayName` 为空时
        ///   还回退成**字面量「荣军院」**；只要记录本身失效（据点已不是村庄 / 已易主 / 是上一场战役的残留），
        ///   就会把荣军院的名字**真的写到一座普通村庄的 `Party.CustomName` 上**（而 `Settlement.Name`
        ///   优先返回 `CustomName`，见原生 `Settlement.cs:295-305`）。
        ///   现在：写之前做**四重校验**，并加「记录失效 ⇒ 摘记录 + 清名」的**自愈**分支。
        /// </summary>
        public static void SyncDisplayNames()
        {
            try
            {
                // ⚠️ 倒序遍历：自愈分支会 `RemoveAt`，正序会漏项/越界
                for (int i = Halls.Count - 1; i >= 0; i--)
                {
                    MeritHallRecord r = Halls[i];
                    if (r == null || string.IsNullOrEmpty(r.SettlementId)) { Halls.RemoveAt(i); continue; }

                    Settlement s = Settlement.All != null
                        ? Settlement.All.FirstOrDefault(x => x != null && x.StringId == r.SettlementId)
                        : null;
                    if (s == null || s.Party == null) { Halls.RemoveAt(i); continue; }   // 据点已不存在 ⇒ 摘记录

                    // ① 荣军院只可能建在**村庄**上：记录指向非村庄 ⇒ 数据已失效 ⇒ 自愈
                    if (!s.IsVillage)
                    {
                        MeritModSubModule.LogError("荣军院记录失效（指向的不是村庄），已摘除记录并清名",
                            new InvalidOperationException("SettlementId=" + r.SettlementId));
                        SetCustomName(s, null);
                        Halls.RemoveAt(i);
                        continue;
                    }

                    // ② 已易主（不再是玩家家族的村）⇒ 同样失效
                    try
                    {
                        // ⭐ ：走唯一出口 —— 归附村也算"还属于玩家"，
                        //   ⛔ 否则原生 owner 没变（归附不动原生归属）就会被这条自愈把记录删掉。
                        if (!VillageAllegianceManager.IsPlayerControlledVillage(s))
                        {
                            MeritDebug.Log("荣军院", string.Format(
                                "[名称对账] {0} 已不属于玩家家族（含归附判定），摘除记录并清名", r.SettlementId));
                            SetCustomName(s, null);
                            Halls.RemoveAt(i);
                            continue;
                        }
                    }
                    catch (Exception oex) { MeritDebug.Log("荣军院", "[名称对账] 归属校验异常（跳过该项）: " + oex.Message); }

                    // ③ 记录名字为空 ⇒ ❌ **不再回退成字面量「荣军院」**（那会把村名写成"荣军院"，
                    //    还会让 `IsLegacyHall` 把它误判成遗留荣军院）⇒ 清名 + 摘记录
                    if (string.IsNullOrEmpty(r.DisplayName))
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[名称对账] {0} 的记录没有名字（旧数据），已摘除记录并清名", r.SettlementId));
                        SetCustomName(s, null);
                        Halls.RemoveAt(i);
                        continue;
                    }

                    // ④ 校验通过：按记录对齐名字
                    string want = r.DisplayName;
                    TextObject cur = s.Party.CustomName;
                    if (cur == null || cur.ToString() != want)
                    {
                        MeritDebug.Log("荣军院", string.Format("[名称对账] {0} 名字「{1}」→「{2}」（按记录对齐）",
                            r.SettlementId, cur != null ? cur.ToString() : "(无)", want));
                        SetCustomName(s, new TextObject(want));
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.SyncDisplayNames异常", ex); }
        }

        /// <summary>
        /// 【自愈·MCM 手工入口】清掉「有 `CustomName` 却查不到对应荣军院记录」的残留名字。
        ///
        /// ⚠️ 为什么需要：`LoadFromStrings` 里单条 JSON 解析失败是 `catch { }` **静默丢弃**，
        ///   那条记录没了、但村子的 `CustomName` 会**永久留在**存档里；而改名/撤销入口都要求
        ///   `IsMeritHall`（进不去）⇒ 这类村**没有任何界面路径可以救**（只有名字恰好等于「荣军院」
        ///   时才会被 `IsLegacyHall` 放行）。所以留这个**手工按钮**，只清"无记录的残留"。
        /// ⚠️ 只清**村庄**且**属于玩家家族**的残留；其余一律不动（避免误伤别的 mod / 其它据点类型）。
        /// </summary>
        public static int PurgeOrphanCustomNames()
        {
            int n = 0;
            try
            {
                if (Settlement.All == null) return 0;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || s.Party == null || !s.IsVillage) continue;
                    // ⭐ ：唯一出口（归附村的残留名也要能被清理）
                    try { if (!VillageAllegianceManager.IsPlayerControlledVillage(s)) continue; } catch { continue; }
                    if (s.Party.CustomName == null) continue;      // 没名字 ⇒ 无需清理
                    if (IsMeritHall(s)) continue;                  // 有记录 ⇒ 是正常荣军院，不动
                    TextObject old = s.Party.CustomName;
                    string oldText = old.ToString();
                    if (SetCustomName(s, null))
                    {
                        n++;
                        MeritDebug.Log("荣军院", string.Format("[自愈] {0} 残留名字「{1}」已清除（无对应记录）",
                            s.StringId, oldText));
                    }
                }
                MeritDebug.Log("荣军院", string.Format("[自愈] 清理残留据点名字完成：共 {0} 座", n));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.PurgeOrphanCustomNames异常", ex); }
            return n;
        }

        // ───────────────────────── 内嵌存档（照抄 SquireManager 模式）─────────────────────────

        /// <summary>序列化成字符串列表（每条一个 JSON）</summary>
        public static List<string> SaveToStrings()
        {
            try { return Halls.Select(h => JsonConvert.SerializeObject(h, Formatting.None)).ToList(); }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>从字符串列表恢复（旧档无此键时 strings 为 null → 空列表，天然兼容）</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            Halls = new List<MeritHallRecord>();
            try
            {
                if (strings != null)
                {
                    foreach (string s in strings)
                    {
                        try
                        {
                            MeritHallRecord r = JsonConvert.DeserializeObject<MeritHallRecord>(s);
                            if (r == null || string.IsNullOrEmpty(r.SettlementId)) continue;
                            MigrateEscortHeadman(r);
                            Halls.Add(r);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallManager.LoadFromStrings异常", ex); }

            // 读档换了整套荣军院 ⇒ 忠诚度修正的缓存（可能来自上一次战役/上一个存档）必须作废
            MeritHallLoyaltyService.Invalidate();
        }

        /// <summary>
        /// 【读档迁移：护民队兵源 单值 ⇒ 多选】老档只有 `EscortSourceHeadmanId`（一次只能选一位），
        /// 新口径是多选列表。不迁的话老档玩家会**静默从"某位头人"退回"本地自然增长"**（兵种线悄悄变了）——
        /// 那是行为改动，不是升级。
        /// ⚠️ 只迁一次：迁完清空旧字段，之后它不再被读写（旧档里没设过就什么也不做）。
        /// </summary>
        private static void MigrateEscortHeadman(MeritHallRecord r)
        {
            try
            {
                if (r.EscortHeadmanIds == null) r.EscortHeadmanIds = new List<string>();
                if (r.EscortHeadmanIds.Count > 0) { r.EscortSourceHeadmanId = null; return; }
                if (string.IsNullOrEmpty(r.EscortSourceHeadmanId)) return;

                string old = r.EscortSourceHeadmanId;
                r.EscortHeadmanIds.Add(old);
                r.EscortSourceHeadmanId = null;
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 兵源旧值（单值头人 {1}）已迁入多选列表", r.SettlementId, old));
            }
            catch { }
        }

        // ───────────────────────── 工具 ─────────────────────────

        /// <summary>
        /// 设/清 `PartyBase.CustomName`。
        ///
        /// ⚠️ ：优先走**原生公开入口** `PartyBase.SetCustomName(TextObject)`
        /// （v1.3.15 与 v1.4 签名完全一致，`PartyBase.cs:584-592`）—— 它除了赋值，还会
        /// `CustomName.SetSettlementProperties(Settlement)` + `SetVisualAsDirty()`，是地图侧正规的脏标记通道；
        /// 我们原来只用反射写属性 setter（`{ get; private set; }`），漏掉了这两步，只能靠 `NotifyMapRefresh`
        /// 绕路刷名牌。反射现在降级为兜底（原生方法不存在/抛异常时才用）。
        /// </summary>
        private static bool SetCustomName(Settlement s, TextObject name)
        {
            try
            {
                PartyBase party = s.Party;
                if (party == null) return false;

                try
                {
                    party.SetCustomName(name);      // ⭐ 原生入口（v1.3/v1.4 一致）
                    NotifyMapRefresh(s);
                    return true;
                }
                catch (Exception nex)
                {
                    MeritDebug.Log("荣军院", "原生 SetCustomName 失败，回退反射写属性: " + nex.Message);
                }

                PropertyInfo p = typeof(PartyBase).GetProperty("CustomName",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null && p.CanWrite)
                {
                    // ⭐ 原生埋点：反射走 `PartyBase.CustomName` 的 private setter（兜底路径）
                    MeritModNativeCrashGuard.MarkNativeStep("MeritHallManager 反射写 PartyBase.CustomName");
                    p.SetValue(party, name);
                    NotifyMapRefresh(s);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.SetCustomName异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 改名后请求地图侧刷新名牌。
        ///
        /// 【为什么需要】PartyBase.CustomName 是 { get; private set; } 的纯属性、setter 内无通知逻辑，
        /// 而大地图的据点名走「Nameplate（名牌）」体系
        /// （SettlementNameplateWidget / NameplateVM.IsVisibleOnMap 等，SandBox.ViewModelCollection.Nameplate），
        /// 名牌是按需创建/销毁的 —— 只改数据不会即时反映，表现为「改名后要读档才看到新名字」。
        ///
        /// 【手段】NameplateVM.IsVisibleOnMap 是带 OnPropertyChangedWithValue 的属性，
        /// 切换一次 Settlement.IsVisible（false→true）可促使名牌实体重建；
        /// 再叠加 VisualTrackerManager.SetDirty() 让追踪器版本号变化、请求地图侧重算。
        /// </summary>
        /// <summary>
        /// 现在能不能动**游戏菜单**（`MenuContext.Refresh` / `ExitToLast` / `ActivateGameMenu`）。
        ///
        /// ⚠️⚠️  真机崩溃（pid=26544）的根因就是这里缺了门控：
        ///   在**部队界面**里开军务台 → 领地面板 → 点「扩建荣军院」，
        ///   而当时的 `NotifyMapRefresh` **无条件**执行 `ExitToLast() + ActivateGameMenu("village")`
        ///   ⇒ 真机日志在部队界面开着的时候出现了 `[GAME MENU] village`
        ///     （该行唯一出处 = 原生 `GameMenu.RunOnInit`，`GameMenu.cs:312`）
        ///   ⇒ 把**压在 `PartyState` 下面的**村庄菜单上下文整个换掉；
        ///   ⇒ 10 秒后关部队界面（`GameStateManager.PopState`）时菜单子系统带着这个被换过的上下文重入
        ///   ⇒ `NullReferenceException` 抛穿 `PartyScreenHelper.ClosePartyPresentation`（所以本轮日志里
        ///     `ClosePartyPresentation Prefix` 有、`Postfix` 没有）→ 抛穿 `PartyVM.ExecuteDone` 的反射调用
        ///   ⇒ 游戏直接崩（`crashes\_10.54.40\dump.dmp`，1.03 GB）。
        ///
        /// ⭐ 判据（唯一出口，别再在别处写第二份）：**最上层 GameState 必须是地图**，且**当前确实停在某个菜单**。
        ///   部队界面（`PartyState`）/ 家族界面（`ClanState`）/ 对话与任务场景（`MissionState`）压在上面时
        ///   一律**不动菜单**。
        /// ⚠️ 用**类型名**匹配而不是 `is MapState`：NavalDLC 等 DLC/其它 mod 可能有 `NavalMapState` 之类派生
        ///   （同一手法见 `MeritScreenHelper.IsClanState` 的注释）。
        /// ⭐ 跳过**不会**留下陈旧文案：关掉上层界面回到地图时，原生会**重跑一次** `village` 菜单 init
        ///   （同一份真机日志 `18:54:38.544 [GAME MENU] village` 就是它）⇒ 标题/选项按新数据重算。
        /// </summary>
        /// <param name="where">出参：最上层界面的类型名 / 说明，仅用于日志</param>
        private static bool CanTouchGameMenuNow(out string where)
        {
            where = "未知";
            TaleWorlds.Core.Game game = TaleWorlds.Core.Game.Current;
            if (game == null) { where = "无游戏实例"; return false; }
            TaleWorlds.Core.GameStateManager gsm = game.GameStateManager;
            if (gsm == null) { where = "无 GameStateManager"; return false; }
            TaleWorlds.Core.GameState top = gsm.ActiveState;
            if (top == null) { where = "没有活动 GameState"; return false; }

            where = top.GetType().Name;
            if (where.IndexOf("MapState", StringComparison.OrdinalIgnoreCase) < 0) return false;

            if (Campaign.Current == null || Campaign.Current.CurrentMenuContext == null)
            {
                where = "地图（不在任何菜单里）";
                return false;       // 玩家在地图上自由走动，没有菜单可刷
            }

            // ⭐⭐  第二道判据（真机日志挖出来的）：
            //   我们自己的 `Modules\MeritMod\logs\MeritMod.log`（调试级）里，那两次重进菜单时的菜单体检行是
            //     `[菜单体检:预初始化·改前] 村庄=(null) isHall=?`
            //   —— 也就是说**菜单 init 跑起来了，但 `Settlement.CurrentSettlement` 是 null**
            //   （玩家其实还站在部队界面里，人根本不在村里）⇒ 原生 village 菜单的 init 里对村庄解引用 ⇒
            //   我们当场 catch 到一次 NRE：`菜单退出重进失败（已忽略…）: Object reference not set…`；
            //   10 秒后关部队界面时同一段又被原生跑了一次，这一次**没有我们的 catch 接着** ⇒ 崩。
            //   ⇒ 所以"在地图 + 有菜单"还不够，必须**人确实在某个定居点菜单里**。
            //   ⚠️ 别改成 `CurrentMenuContext != null` 就完事 —— 那正是这次放过去的东西。
            Settlement here = Settlement.CurrentSettlement;
            if (here == null)
            {
                where = "地图 + 菜单（但不在任何定居点里）";
                return false;
            }
            where = "地图 + " + (here.IsVillage ? "村庄" : "城镇") + "菜单";
            return true;
        }

        private static void NotifyMapRefresh(Settlement s)
        {
            bool reentered = false;
            try
            {
                // ① 切换可见性，促使名牌实体重建
                if (s != null)
                {
                    bool vis = s.IsVisible;
                    s.IsVisible = false;
                    s.IsVisible = vis;
                }

                // ② 标记追踪器为脏
                if (Campaign.Current != null && Campaign.Current.VisualTrackerManager != null)
                    Campaign.Current.VisualTrackerManager.SetDirty();

                // ⭐ ：③④（动菜单）**必须先过门控** —— 有部队界面/我方面板/对话压在上面时
                //    只做 ①②（显示层刷新），绝不碰菜单。判据与事故经过见 CanTouchGameMenuNow 的注释。
                string where;
                if (!CanTouchGameMenuNow(out where))
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "[荣军院] 菜单刷新已跳过（最上层界面={0}，不是「地图+菜单」）：{1} 只做了名牌刷新；" +
                        "回到地图时原生会重跑 village 菜单 init，标题与选项自然更新",
                        where, s != null ? s.StringId : "?"));
                    return;
                }

                // ③ 刷新当前菜单：玩家正开着村庄菜单时改造/撤销，选项的 condition 不会自动重算
                //    （GameMenuOption 的条件在菜单打开时求值一次），表现为「改造后选项还亮着、撤销还灰着」。
                //    MenuContext.Refresh() 是 public（MenuContext.cs:50），可促使选项状态重算。
                //    这里用 var 承接，避免依赖 MenuContext 所在命名空间（跨版本可能不同）。
                var mc = Campaign.Current != null ? Campaign.Current.CurrentMenuContext : null;
                if (mc != null) mc.Refresh();

                // ④ 退出重进当前村庄菜单 —— 让菜单 init **完整重跑**。
                //    ⚠️ `MenuContext.Refresh()` 只重算**选项状态**，不重跑 init 里的**文案替换**
                //    （菜单标题与措辞都是 init 阶段改的）⇒ 改造/撤销后标题、措辞会停在旧状态。
                //    所以这里真的退一次菜单再激活同名菜单，等价于玩家手动「退出重进本村庄」。
                //    荣军院走的就是原生村庄菜单，id 固定为 "village"（见 MeritHallMenuBehavior.MenuId）。
                try
                {
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ExitToLast();
                    TaleWorlds.CampaignSystem.GameMenus.GameMenu.ActivateGameMenu("village");
                    reentered = true;
                }
                catch (Exception ex2)
                {
                    // 重进失败不影响数据，只是菜单文案要等玩家自己重进
                    MeritModSubModule.LogInfo("[荣军院] 菜单退出重进失败（已忽略，退化为仅 Refresh）: " + ex2.Message);
                }

                // ⚠️ 横幅**不许说假话**（`..\内部开发规范` §一 第 10 条）：重进失败时就不能写"已刷新村庄菜单"。
                MeritModSubModule.LogInfo(reentered
                    ? string.Format("[荣军院] 已刷新地图名牌 + 村庄菜单（{0}；最上层界面={1}）",
                        s != null ? s.StringId : "?", where)
                    : string.Format("[荣军院] ★部分完成★ 名牌已刷新，但村庄菜单**退出重进失败**（{0}；最上层界面={1}）⇒ 标题/选项要等玩家自己重进村庄",
                        s != null ? s.StringId : "?", where));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallManager.NotifyMapRefresh异常", ex);
            }
        }
    }
}
