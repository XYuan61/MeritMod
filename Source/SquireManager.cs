using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从额外信息（不存储Hero对象本身，原生存档已管理Hero）
    /// </summary>
    /// <summary>侍从独立带队部队的行为模式（状态机）。Idle=空闲待命(默认), Follow=跟随玩家；后续扩展 Garrison驻守/Patrol巡逻；ReturnHome=任务回撤返航（避敌、不汇报）</summary>
    public enum SquirePartyMode
    {
        Idle = 0,      // 空闲：自行前往最近非敌对城镇/城堡周边巡逻
        Follow = 1,    // 跟随玩家（扇形编队、实时追踪）
        Garrison = 2,  // 驻守指定定居点（保持独立、停于城旁，遇攻城参战，不巡逻）
        Patrol = 3,    // 巡逻指定定居点（逻辑同Idle，锚点由玩家指定）
        Raid = 4,      // 烧村任务（带目标队列，逐个劫掠、避战，完成后自动回Follow）
        Harass = 5,    // 袭扰：在敌方定居点附近巡逻，主动攻击敌方部队，不烧村
        Assassinate = 6, // 斩首：追杀指定敌方领主，击溃并俘虏后带回玩家身边交付
        Returning = 7, // 击溃重建后返航：逢敌必避、点到点返回玩家身边，到身边先汇报损失再自动转Follow
        // ⚠️ Returning 是「击溃重建」专用（带损失汇报）；「任务回撤」请用 ReturnHome(9)

        // ── 荣军院驻留（模块2）──
        // ⚠️ 上面 0~7 与 9 **全部**是"侍从带着自己的队伍"的状态（Follow 也只是他的队在跟着玩家跑），
        //    一律**不允许**驻留；唯一允许驻留的前提是"侍从本人进了玩家队伍"（没有自己的部队）。
        // 驻留期间他是荣军院的"私人头人"（Occupation.Headman），不带队、不计入原生头人数量统计。
        // 落库时用本值表示"已驻留"，具体哪座荣军院见 SquireInfo.StationedHallId。
        Stationed = 8,

        /// <summary>任务回撤返航（劫掠中断/烧完、斩首收工）：复用 Returning 的逢敌必避寻路，
        /// 【不带】损失汇报流程；进入玩家参战半径后由 CheckReturnHomeArrivals 自动转 Follow。</summary>
        ReturnHome = 9,

        /// <summary>【专属募兵队专用】玩家在对话里下了「替我招募一批士兵」之后，侍从切进本模式：
        /// 允许**非跟随**状态下自主前往定居点募兵，并且本次**只招募兵队要的那棵树**。
        ///
        /// <para>**为什么必须新开一个模式**：募兵不是模式，而是挂在独立带队 AI 上的一个附加行为
        /// （`SquirePartyBrain.DirectIndependentParty` → `TryAutoRecruit`），
        /// 而 `DirectIndependentParty` 对 `Follow`/`Raid` 直接 `return null`、
        /// `TryAutoRecruit` 又对 `Follow`/`Raid`/`ReturnHome` 直接 `return false`
        /// —— 所以在现有的任何一个模式下，侍从**都不会**去募兵。
        /// 玩家发了募兵指令却看到侍从仍是「跟随玩家」，根因就在这里。</para>
        ///
        /// <para>**退出**：该侍从名下不再有「招募中」的募兵队任务时，由
        /// `SquireRecruitPartyService.RestoreFinishedModes` 按 `SquireInfo.RecruitPrevMode`
        /// 切回进入前的模式（任务目标本身没被动过，见 `ResetTaskRuntime` 只清运行时态）。</para>
        ///
        /// <para>⚠️ 只有「专属募兵队」这条任务会用到本值；MCM 的常规自动募兵一律沿用原行为。</para></summary>
        Recruit = 10
    }

    /// <summary>
    /// 荣军院酒馆里侍从担任的岗位（模块2 第三步）。
    /// · **手动指派**（玩家在面板上选）：老板 / 侍女 / 乐师 / 佣兵
    /// · **随机安排**（系统从驻留者里挑）：赌客 / 顾客
    /// 站位的实现是"场景站位点 tag"（见 MeritHallTavernService），本枚举只表达意图。
    /// </summary>
    public enum MeritHallTavernRole
    {
        None = 0,          // 未指派 → 由系统随机安排（先占赌客位，其余当顾客）
        Tavernkeeper = 1,  // 老板（spawnpoint_tavernkeeper）
        Wench = 2,         // 侍女（sp_tavern_wench）
        Musician = 3,      // 乐师（musician）
        Mercenary = 4,     // 佣兵（spawnpoint_mercenary）
        Gambler = 5,       // 赌客（gambler_npc）
        Customer = 6,      // 顾客（npc_common）
    }

    [Serializable]
    public class SquireInfo
    {
        /// <summary>称呼默认值</summary>
        public const string DefaultPlayerTitle = "老大";
        /// <summary>绑定的Hero.StringId（squire_前缀）</summary>
        public string HeroStringId { get; set; }

        /// <summary>来源老兵档案InstanceId</summary>
        public string SourceVeteranId { get; set; }

        /// <summary>晋升前兵种ID</summary>
        public string SourceTroopId { get; set; }

        /// <summary>晋升时的总击杀数</summary>
        public int KillsAtPromotion { get; set; }

        /// <summary>
        /// 【英灵】来源英灵快照的 SnapshotId（空 = 普通晋升的侍从，非空 = 英灵侍从）。
        /// 「回到英灵殿吧」这条对话据此判断是否对英灵显示。
        /// </summary>
        public string ValhallaSnapshotId { get; set; }

        /// <summary>
        /// 【荣军院头人】身份：true = 贵族头人（军事增益），false = 平民头人（+10% 生产）。
        /// ⚠️ 贵族栏位**只有三级荣军院才有**（一级/二级 0 个），规则见 MeritHallManager.GetNobleSlots。
        /// </summary>
        public bool IsNobleHeadman { get; set; }

        /// <summary>晋升时的服役天数</summary>
        public int ServiceDaysAtPromotion { get; set; }

        /// <summary>晋升日期（游戏天数）</summary>
        public int PromotionDay { get; set; }

        /// <summary>玩家命名前缀</summary>
        public string CustomPrefix { get; set; }

        /// <summary>文化随机后缀</summary>
        public string CultureSuffix { get; set; }

        /// <summary>选用的装备套索引</summary>
        public int EquipmentSetIndex { get; set; }

        /// <summary>该侍从对玩家的专属称呼（每侍从独立，可在对话中自定义，默认"老大"）</summary>
        public string PlayerTitle { get; set; }
        /// <summary>【旧档迁移用】旧版本的跟随布尔，仅在 EnsureDefaults 读取一次映射到 PartyModeRaw，新逻辑勿再使用</summary>
        public bool FollowingPlayer { get; set; }

        /// <summary>部队行为模式原始值（参与存档）：0=空闲待命,1=跟随玩家（默认0，保证旧档/新侍从默认不跟随）</summary>
        public int PartyModeRaw { get; set; }

        /// <summary>部队行为模式（运行时用，不单独序列化）</summary>
        [JsonIgnore]
        public SquirePartyMode PartyMode
        {
            get => (SquirePartyMode)PartyModeRaw;
            set => PartyModeRaw = (int)value;
        }

        /// <summary>是否处于跟随模式（语义替代旧 FollowingPlayer）</summary>
        [JsonIgnore]
        public bool IsFollowMode => PartyMode == SquirePartyMode.Follow;

        /// <summary>Patrol/Garrison 的指定定居点StringId；Raid 时记录下令的主城（用于汇报文本）</summary>
        public string TargetSettlementId { get; set; }

        /// <summary>【荣军院驻留】所驻留荣军院的 Settlement.StringId（null / 空 = 未驻留）。
        /// 驻留期间：本人从玩家队伍移出 → 进入该定居点（`Hero.StayingInSettlement`），
        /// 并成为该村的"私人头人"（`Occupation.Headman`）。详见 MeritHallStationService。</summary>
        public string StationedHallId { get; set; }

        /// <summary>【酒馆岗位】驻留期间在荣军院酒馆里担任的岗位（`(int)MeritHallTavernRole`）。
        /// 0 = 未指派（按"随机岗"处理：由系统安排成顾客/赌客）。
        /// 玩家手动指派的只有 老板/侍女/乐师/佣兵 四个；赌客与顾客由系统从驻留者里随机选。</summary>
        public int TavernRoleRaw { get; set; }

        /// <summary>
        /// 【驻留身份轴 · 岗位与头人的解耦位】驻留者**是不是"只当岗位"的人**（维护者  定案）。
        ///
        /// <para>**为什么需要它**：驻留（在院里）与占不占**头人栏位**本来是两回事，旧代码把两者绑死
        /// ——凡驻留者都算头人，侍女只能靠在 `MeritHallMaidService.IsActiveMaid` 里**逐个特判排除**。
        /// 现在改成显式的数据位，判据一处收口（`MeritHallStationService.HasHeadmanSlot`）：</para>
        /// · `false`（**默认**，新档 + 旧档全部）＝ 驻留且**占头人栏位** ⇒ 计入平民/贵族头人数、吃产业/军事增益；
        /// · `true` ＝ 驻留但**不占头人栏位** ⇒ 只当酒馆岗位（站酒馆、出收入），不进 `Settlement.Notables`、不占栏位。
        ///
        /// <para>⚠️ **取值与旧档的兼容**：旧档（0.5.4 及以前）没有这个字段 ⇒ JSON / 内嵌存档读出来是
        /// `false` ＝ 照旧当"占栏位的头人"，与旧版行为逐字一致，**不迁移、不掉数据**。
        /// 旧档里唯一的"只当岗位"的人是侍女，她已经由
        /// `MeritHallMaidService.HasTavernPost`（依赖 `TavernRoleRaw = Wench`）在运行时兜住。</para>
        ///
        /// <para>⚠️ 两个轴**互相独立**：本字段管"占不占栏位"，`TavernRoleRaw` 管"有没有酒馆岗位"。
        /// 因此"只当头人 / 只当岗位 / 两者兼"三种状态都能表达，谁都不必去改另一个轴。</para>
        /// </summary>
        public bool IsStaffOnly { get; set; }

        /// <summary>Raid 待劫掠村庄 Settlement StringId 队列（按序执行，烧完一个出队一个）</summary>
        public List<string> RaidQueueIds { get; set; } = new List<string>();

        /// <summary>本次劫掠任务中被驱赶放弃的村庄id（被赶一次就永久放弃，不再回头）</summary>
        public List<string> RaidAbortedTargets { get; set; } = new List<string>();

        /// <summary>自动募兵开关：非跟随状态下就近前往定居点招募，招满即走。
        /// ⚠️ **默认开启**（维护者定：建队后默认部队募兵开关是开着的）。
        ///   旧档里显式存过 false 的保持 false（尊重玩家关掉的开关），只有缺字段的新对象取默认 true。</summary>
        public bool AutoRecruit { get; set; } = true;

        /// <summary>【专属募兵队】进入 `SquirePartyMode.Recruit` 之前的原模式（`(int)SquirePartyMode`）。
        /// -1 = 当前不在募兵模式（或没有记录）。募兵队任务结束后由
        /// `SquireRecruitPartyService.RestoreFinishedModes` 用它把侍从切回原任务。
        /// ⚠️ 用 int 而不是枚举、且不给 [JsonIgnore]：与 `PartyModeRaw` 同风格随档保存；
        ///    旧档缺这个字段时 Newtonsoft 保留初始值 -1，不会被误判成「原模式 = Idle」。</summary>
        public int RecruitPrevMode { get; set; } = -1;

        /// <summary>自动募兵的偏好兵种与权重（元素格式 "troopId|weight"）。与 PlayerTitle 同层级、同生命周期：
        /// 按侍从一份 = 按他的部队一份，在对话的设置面板里改，随档保存。
        /// ⚠️ 扁平 List&lt;string&gt;：原生内嵌存档不能放复杂对象图（历史踩过崩溃），且单元素有 32KB 上限。</summary>
        public List<string> RecruitPrefs { get; set; } = new List<string>();

        /// <summary>【专属募兵任务】发起方=本侍从的「无队长募兵队」任务行（元素格式见
        /// `SquireRecruitPartyService` 的 `Job` 类文档：`squireHeroId|partyStringId|treeId|need|got|startDay|state`）。
        /// ⚠️ 为什么挂在这里：`CustomPartyComponent` **没有自定义槽位**（`StringId` 被原生写死成
        ///   `quest_party_template_N`），募兵队的任务态只能挂在发起方；而本字段与 `PlayerTitle` / `RecruitPrefs`
        ///   同层级、同生命周期（整体 JSON 化进现有分片存档流），所以读档进出**不需要改
        ///   `MeritCampaignBehavior` 任何一行**。
        /// ⚠️ 扁平 `List&lt;string&gt;`：原生内嵌存档不能放复杂对象图，且单元素有 32KB 上限（本行 ~80 字节）。</summary>
        public List<string> RecruitPartyLines { get; set; } = new List<string>();

        /// <summary>刚晋升待感谢（对话后清除）</summary>
        public bool JustPromoted { get; set; }

        /// <summary>
        /// 刚刚从英灵殿被召唤回来：下一次与该英灵对话时优先播"归来"台词，播完即清。
        /// 与 `JustPromoted` 完全同一套机制（见 `SquireDialogCampaignBehavior`）。
        /// </summary>
        public bool JustSummoned { get; set; }

        /// <summary>Raid完成后需要向玩家主动汇报（回到玩家身边时触发对话）</summary>
        public bool NeedRaidReport { get; set; }

        /// <summary>汇报时用的目标主城名</summary>
        public string RaidReportFortName { get; set; }

        /// <summary>这次劫掠是「没烧完」收的尾（兵力不足提前回撤 / 剩余村被强敌驱赶放弃）。
        /// 与 `NeedRaidReport` 同时成立时，对话改播「没烧完」那条汇报，⛔ 不能再报「已尽数焚毁」。
        /// 整体 JSON 化进现有分片存档流 ⇒ 老档缺该字段读出来就是 false（等于沿用旧口径，行为与改动前一致）。</summary>
        public bool RaidReportIncomplete { get; set; }

        /// <summary>独立部队被击溃（非玩家主动解散）后待重建：等英雄脱身/获释后在玩家参战半径内重建1人队</summary>
        public bool PendingRebuild { get; set; }

        /// <summary>击溃时队长是否被敌方俘虏（参与存档）：true=等OnHeroPrisonerReleased栈末重建；false=当场突围，OnCharacterBecameFugitive即重建</summary>
        public bool CapturedAwaitRelease { get; set; }

        /// <summary>击溃重建后需要向玩家汇报损失（重建即在参战半径内，下次检测即触发对话）</summary>
        public bool NeedLossReport { get; set; }

        /// <summary>斩首目标领主 Hero.StringId（Assassinate模式用）</summary>
        public string TargetHeroId { get; set; }
        /// <summary>斩首成功（目标已被侍从俘虏）待回玩家身边汇报并交付俘虏</summary>
        public bool NeedAssassinateReport { get; set; }
        /// <summary>斩首汇报文本里显示的目标领主名字</summary>
        public string AssassinateTargetName { get; set; }

        // —— 领地清剿强锁定（ 维护者定稿规则）——
        // 只打领地内的敌人；追出领地暂时返回；同一支部队来回超过 3 次 → 强锁定：
        // 突破领地限制、由 MeritMobilePartyAIModel 完全接管（不依赖原生评分），直到打败目标才停止；
        // 追不上（锁定满 0.5 游戏天仍未结束）自动解除。

        /// <summary>领地清剿：最近一次追击的目标部队 StringId（用于判断是否为「同一支部队」）</summary>
        public string ChaseLastTargetId { get; set; }

        /// <summary>领地清剿：同一目标被「清剿未接管」打断的累计次数，达到阈值转入强锁定</summary>
        public int ChaseBreakCount { get; set; }

        /// <summary>领地清剿强锁定：锁定的目标部队 StringId（非空=锁定中）</summary>
        public string ChaseLockTargetId { get; set; }

        /// <summary>领地清剿强锁定：锁定开始时的游戏天数（用于「追不上 0.5 天」自动解除）</summary>
        public double ChaseLockStartDay { get; set; }

        // ─── 巡逻/袭扰/战损撤退 运行时状态（不序列化，读档后按当前态势自动重建）───
        /// <summary>巡逻已访问点id（动态权重：优先去没去过的；全访问过一轮后清空重来）</summary>
        [JsonIgnore]
        public List<string> PatrolVisitedIds { get; set; } = new List<string>();
        /// <summary>正在前往上交俘虏（防止反复触发）</summary>
        [JsonIgnore]
        public bool SellingPrisoners { get; set; }
        /// <summary>战损>50%撤退龟缩中（所有模式通用）：中断任务撤往 RetreatSettlementId</summary>
        [JsonIgnore]
        public bool Retreating { get; set; }
        /// <summary>撤退龟缩目标定居点id（最近己方城镇/城堡）</summary>
        [JsonIgnore]
        public string RetreatSettlementId { get; set; }

        [JsonIgnore]
        public Hero TargetHero
        {
            get
            {
                if (string.IsNullOrEmpty(TargetHeroId)) return null;
                return Campaign.Current?.AliveHeroes?.FirstOrDefault(h => h != null && h.StringId == TargetHeroId);
            }
        }

        [JsonIgnore]
        public Settlement TargetSettlement
        {
            get
            {
                if (string.IsNullOrEmpty(TargetSettlementId)) return null;
                return TaleWorlds.CampaignSystem.Settlements.Settlement.All.FirstOrDefault(s => s != null && s.StringId == TargetSettlementId);
            }
        }

        /// <summary>是否已阵亡（运行时从Hero状态同步）</summary>
        [JsonIgnore]
        public bool IsDead => GetHero() == null || !GetHero().IsAlive;

        private Hero _cachedHero;

        public Hero GetHero()
        {
            if (_cachedHero != null && _cachedHero.IsAlive) return _cachedHero;
            _cachedHero = Campaign.Current?.AliveHeroes?.FirstOrDefault(h => h.StringId == HeroStringId);
            return _cachedHero;
        }

        public void EnsureDefaults()
        {
            if (string.IsNullOrEmpty(HeroStringId)) HeroStringId = "";
            if (string.IsNullOrEmpty(SourceVeteranId)) SourceVeteranId = "";
            if (string.IsNullOrEmpty(SourceTroopId)) SourceTroopId = "";
            if (string.IsNullOrEmpty(CustomPrefix)) CustomPrefix = "";
            if (string.IsNullOrEmpty(CultureSuffix)) CultureSuffix = "";
            if (string.IsNullOrEmpty(PlayerTitle)) PlayerTitle = DefaultPlayerTitle;
            // 旧档迁移：旧版 FollowingPlayer=true 且新模式仍为默认Idle时，转为Follow（只生效一次）
            if (FollowingPlayer)
            {
                if (PartyModeRaw == (int)SquirePartyMode.Idle) PartyModeRaw = (int)SquirePartyMode.Follow;
                FollowingPlayer = false;   // ⚠️ 不清掉的话，每次读档都会把玩家改成的 Idle 又掰回 Follow
            }
            if (TargetSettlementId == null) TargetSettlementId = "";
            if (RaidQueueIds == null) RaidQueueIds = new List<string>();
            // 老档（JSON 里没这个键，或键值为 null）反序列化后为 null ⇒ 不补这里，面板一打开就 NRE
            if (RecruitPrefs == null) RecruitPrefs = new List<string>();
            // 同上：老档没有「专属募兵任务」键 ⇒ 必须兜底，否则募兵队相关的每次读档都会 NRE
            if (RecruitPartyLines == null) RecruitPartyLines = new List<string>();
        }
    }

    /// <summary>
    /// 侍从管理器——平行于原生同伴的独立容器
    /// 存档：文档/Configs/MeritMod/saves/{UniqueGameId}_squires.json（旧版在Modules/MeritMod/saves，自动迁移）
    /// </summary>
    public static class SquireManager
    {
        public static List<SquireInfo> Squires { get; private set; } = new List<SquireInfo>();

        private static string SaveDir => MeritPaths.SavesDir;

        private static string GameId()
        {
            try
            {
                if (Campaign.Current != null && !string.IsNullOrEmpty(Campaign.Current.UniqueGameId))
                    return Campaign.Current.UniqueGameId;
            }
            catch { }
            return "default";
        }

        /// 外部备份/迁移用扁平文件：文档 saves/&lt;战役id&gt;_squires.json（仅备份，不参与主读取）</summary>
        private static string GetBackupPath()
        {
            string gameId = GameId();
            MeritPaths.EnsureSavesDir();
            string flat = Path.Combine(SaveDir, gameId + "_squires.json");
            MeritPaths.MigrateLegacyFile(Path.Combine("saves", gameId + "_squires.json"), flat);
            return flat;
        }

        /// 内嵌存档：把每个侍从序列化成一个字符串</summary>
        public static List<string> SaveToStrings()
        {
            try
            {
                return Squires.Select(s => JsonConvert.SerializeObject(s, Formatting.None)).ToList();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// 内嵌存档：从字符串列表恢复，并补扫 AliveHeroes 里漏登记的侍从</summary>
        public static void LoadFromStrings(List<string> strings)
        {
            Squires = new List<SquireInfo>();
            try
            {
                if (strings != null)
                {
                    foreach (string s in strings)
                    {
                        try
                        {
                            var info = JsonConvert.DeserializeObject<SquireInfo>(s);
                            if (info != null) { info.EnsureDefaults(); Squires.Add(info); }
                        }
                        catch { }
                    }
                }
                RecoverFromAliveHeroes();
                MeritDebug.Log("存档", string.Format("内嵌侍从加载：{0}人", Squires.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireManager.LoadFromStrings异常", ex);
                Squires = new List<SquireInfo>();
            }
        }

        /// 扫描 AliveHeroes，把 squire_/knight_/companion_ 前缀但漏登记的英雄补回侍从列表</summary>
        private static void RecoverFromAliveHeroes()
        {
            if (Campaign.Current == null) return;
            foreach (var hero in Campaign.Current.AliveHeroes)
            {
                if (IsSquire(hero) && !Squires.Any(s => s.HeroStringId == hero.StringId))
                {
                    // P2：尽量用老兵档案回填关联（BoundHeroStringId 指向该英雄的晋升档案），
                    // 能接上则补全源档案/晋升日/晋升时战功；接不上才留空（面板侧再合成展示）
                    VeteranRecord vet = null;
                    try
                    {
                        vet = MeritDataManager.Veterans?.FirstOrDefault(
                            v => !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == hero.StringId);
                    }
                    catch { vet = null; }

                    var info = new SquireInfo
                    {
                        HeroStringId = hero.StringId,
                        SourceVeteranId = vet?.InstanceId ?? "",
                        SourceTroopId = vet?.TroopId ?? (hero.CharacterObject?.StringId ?? ""),
                        PromotionDay = vet?.PromotedDay ?? 0,
                        KillsAtPromotion = vet?.TotalKills ?? 0,
                        ServiceDaysAtPromotion = vet != null ? vet.ServiceDays : 0,
                        // ⚠️ **绝不把英雄全名当称号**！那会让英灵快照取到「称号 = 全名」，
                        //    拼出来就是「方骑队长 阿托巴德 方骑队长 阿托巴德」这种双份。
                        //    这里留空，后续由晋升流程 / 玩家改名 / 英灵登记补齐。
                        CustomPrefix = "",
                        CultureSuffix = ""
                    };
                    Squires.Add(info);
                    MeritDebug.Log("存档", string.Format("从Hero恢复侍从: {0}{1}",
                        hero.StringId, vet != null ? "（已回填源老兵档案 " + vet.InstanceId + "）" : "（无匹配老兵档案）"));
                }
            }
            foreach (var s in Squires) s.EnsureDefaults();

            // ⚠️ 名字自愈：名字的**权威源是侍从记录**（SquireInfo），回填到对应档案。
            //    历史上两处各存一份，老档必然存在不一致（曾导致英灵名字拼成双份）。
            foreach (var s in Squires) SyncNamesToRecord(s);

            // ⚠️ 游离英雄自愈：侍从记录说"跟着玩家"，但英雄既不在任何部队、也不在任何定居点
            //    ⇒ 归队的 PartyBelongedTo 绑定没建立（历史版本的 Recall 用过手写 AddToCounts）。
            //    这种英雄在家族界面状态异常、点不动、不可用，这里一次性补上归属。
            HealOrphanSquires();

            // ⚠️ 召唤记录自愈：本机制上线前召唤在外的英灵没有登记，会被误判成"可再次召唤"
            //    ⇒ 按同源兵种 id（SquireInfo.SourceTroopId == 快照.TroopId）回填，跑一次即永久正确。
            ValhallaReturnService.EnsureSummonRecords();
        }

        /// <summary>
        /// 游离英雄自愈：把"名册里有、归属却没有"的侍从用官方 Action 补回玩家队伍。
        /// 判定三条件同时成立：非驻留模式 + PartyBelongedTo == null + StayingInSettlement == null。
        /// </summary>
        private static void HealOrphanSquires()
        {
            try
            {
                if (MobileParty.MainParty == null) return;

                int healed = 0;
                foreach (SquireInfo info in Squires)
                {
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                    if (info.PartyModeRaw == (int)SquirePartyMode.Stationed) continue;   // 驻留中不算游离

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;
                    if (hero.PartyBelongedTo != null || hero.StayingInSettlement != null) continue;

                    try
                    {
                        if (hero.CharacterObject != null
                            && MobileParty.MainParty.MemberRoster.GetTroopCount(hero.CharacterObject) > 0)
                        {
                            MobileParty.MainParty.MemberRoster.RemoveTroop(hero.CharacterObject);
                        }
                        TaleWorlds.CampaignSystem.Actions.AddHeroToPartyAction.Apply(
                            hero, MobileParty.MainParty, false);

                        if (hero.PartyBelongedTo != MobileParty.MainParty)
                        {
                            if (hero.CharacterObject != null
                                && MobileParty.MainParty.MemberRoster.GetTroopCount(hero.CharacterObject) <= 0)
                            {
                                MobileParty.MainParty.MemberRoster.AddToCounts(hero.CharacterObject, 1, false);
                            }
                            if (hero.PartyBelongedTo != MobileParty.MainParty)
                            {
                                TaleWorlds.CampaignSystem.Actions.AddHeroToPartyAction.Apply(
                                    hero, MobileParty.MainParty, false);
                            }
                        }

                        MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, MobileParty.MainParty, "游离侍从归队");
                        healed++;
                        MeritDebug.Log("侍从自愈", string.Format("{0} 游离状态已归队（归属={1}）",
                            hero.Name != null ? hero.Name.ToString() : hero.StringId,
                            hero.PartyBelongedTo != null ? hero.PartyBelongedTo.Name.ToString() : "null"));
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("游离侍从归队异常", ex);
                    }
                }

                if (healed > 0)
                    MeritModSubModule.LogInfo(string.Format("游离侍从自愈：{0} 人已归队", healed));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HealOrphanSquires异常", ex);
            }
        }

        /// <summary>把侍从记录的称号/角色名回填到对应档案（名称以侍从记录为权威源）</summary>
        private static void SyncNamesToRecord(SquireInfo info)
        {
            try
            {
                if (info == null || string.IsNullOrEmpty(info.HeroStringId)) return;
                if (MeritDataManager.Veterans == null) return;

                var rec = MeritDataManager.Veterans.Find(v =>
                    !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == info.HeroStringId);
                if (rec == null) return;

                // ⚠️ 老档名字自愈：历史版本曾把「英雄全名」当称号写进 CustomPrefix
                //    （那时 CultureSuffix 同时是空的）—— 从**最后一个空格**拆开，
                //    恢复成「称号 + 角色名」。只在 CultureSuffix 为空时拆，避免误伤本身带空格的称号。
                if (string.IsNullOrEmpty(info.CultureSuffix) && !string.IsNullOrEmpty(info.CustomPrefix))
                {
                    int sp = info.CustomPrefix.LastIndexOf(' ');
                    if (sp > 0)
                    {
                        string title = info.CustomPrefix.Substring(0, sp).Trim();
                        string role = info.CustomPrefix.Substring(sp + 1).Trim();
                        if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(role))
                        {
                            info.CustomPrefix = title;
                            info.CultureSuffix = role;
                            MeritDebug.Log("名字自愈", string.Format(
                                "拆开被污染的称号：「{0}」+「{1}」", title, role));
                        }
                    }
                }

                if (!string.IsNullOrEmpty(info.CustomPrefix)) rec.CustomName = info.CustomPrefix;
                if (!string.IsNullOrEmpty(info.CultureSuffix)) rec.GivenName = info.CultureSuffix;
            }
            catch { /* 自愈失败不影响主流程 */ }
        }

        /// <summary>注册一个新侍从（按 HeroStringId 去重，避免重复写入侍从名录）</summary>
        public static void RegisterSquire(SquireInfo info)
        {
            if (info == null || string.IsNullOrEmpty(info.HeroStringId)) return;
            info.EnsureDefaults();
            int existingIdx = Squires.FindIndex(s => s != null && s.HeroStringId == info.HeroStringId);
            if (existingIdx >= 0)
            {
                Squires[existingIdx] = info;
                MeritDebug.Log("侍从", string.Format("更新已有侍从注册(去重): {0} (来源:{1})", info.HeroStringId, info.SourceTroopId));
                return;
            }
            Squires.Add(info);
            MeritDebug.Log("侍从", string.Format("注册侍从: {0} (来源:{1})", info.HeroStringId, info.SourceTroopId));
        }

        /// <summary>通过Hero查找SquireInfo</summary>
        public static SquireInfo GetSquireByHero(Hero hero)
        {
            if (hero == null) return null;
            return Squires.FirstOrDefault(s => s.HeroStringId == hero.StringId);
        }

        /// <summary>通过HeroStringId查找</summary>
        public static SquireInfo GetSquireByStringId(string stringId)
        {
            if (string.IsNullOrEmpty(stringId)) return null;
            return Squires.FirstOrDefault(s => s.HeroStringId == stringId);
        }

        /* ============================================================
         * 侍从身份唯一判定入口（路线A：物理借Lord壳，逻辑身份只认这里）
         * 规范：全项目判断“是不是侍从”只允许调用 IsSquire / IsSquireId，
         *       禁止再手写 StartsWith("squire_")、禁止查 Veterans 或账本反推身份。
         * 判定只依赖 Hero/CharacterObject 的 StringId 前缀（随原生存档持久化），
         *       不依赖 Squires 账本，因此旧档侍从天然可被识别。
         * ============================================================ */
        public const string SquireIdPrefix = "squire_";
        /// <summary>晋升为领主(交还原生、不接管)的英雄id前缀</summary>
        public const string KnightIdPrefix = "knight_";
        /// <summary>晋升为同伴(原生Companion、占同伴上限)的英雄id前缀</summary>
        public const string CompanionIdPrefix = "companion_";

        /// <summary>晋升身份：侍从(我方私兵体系) / 领主(原生家族封臣) / 同伴(原生Companion)</summary>
        public enum PromoteIdentity { Squire = 0, Lord = 1, Companion = 2 }

        /// <summary>按身份取英雄StringId前缀（IsSquire只认squire_，另两种天然不进侍从体系）</summary>
        public static string GetIdentityPrefix(PromoteIdentity identity)
        {
            switch (identity)
            {
                case PromoteIdentity.Lord: return KnightIdPrefix;
                case PromoteIdentity.Companion: return CompanionIdPrefix;
                default: return SquireIdPrefix;
            }
        }

        /// <summary>身份中文名（履历/提示用）</summary>
        public static string GetIdentityName(PromoteIdentity identity)
        {
            switch (identity)
            {
                case PromoteIdentity.Lord: return "领主";
                case PromoteIdentity.Companion: return "同伴";
                default: return "侍从";
            }
        }

        /// <summary>身份判定核心：只认 StringId 前缀</summary>
        public static bool IsSquireId(string stringId)
        {
            return !string.IsNullOrEmpty(stringId) && stringId.StartsWith(SquireIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>是否为侍从（Hero 版本）</summary>
        public static bool IsSquire(Hero hero)
        {
            return hero != null && IsSquireId(hero.StringId);
        }

        /// <summary>是否为侍从（CharacterObject 版本；侍从的 Hero 与 CharacterObject 共用同一 squire_ id）</summary>
        public static bool IsSquire(CharacterObject character)
        {
            return character != null && IsSquireId(character.StringId);
        }


        /// <summary>
        /// 把【头衔（称呼）】同步进侍从记录 —— `SquireInfo.CustomPrefix` 是称呼的**权威源之一**
        /// （英灵快照、侍从面板都从它取）。未晋升的士兵没有侍从记录，直接跳过。
        /// ⚠️  口径改造：从 `MeritPanelVM` 搬到这里（称呼是数据层的事，UI 不该互相依赖）。
        /// </summary>
        public static void SyncCustomPrefix(VeteranRecord record, string newPrefix)
        {
            try
            {
                if (record == null || string.IsNullOrEmpty(record.BoundHeroStringId)) return;

                SquireInfo info = Squires.Find(s => s != null && s.HeroStringId == record.BoundHeroStringId);
                if (info == null) return;

                info.CustomPrefix = newPrefix ?? "";
                MeritDebug.Log("称呼", string.Format("称呼已同步到侍从记录：「{0}」", info.CustomPrefix));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireManager.SyncCustomPrefix异常", ex);
            }
        }
        /// <summary>
        /// 实时统计当前存活侍从数量（遍历 AliveHeroes 用 IsSquire 判定，不依赖账本是否加载完整）
        /// </summary>
        public static int CountAliveSquires()
        {
            if (Campaign.Current == null) return 0;
            int count = 0;
            foreach (Hero hero in Campaign.Current.AliveHeroes)
            {
                if (IsSquire(hero) && hero.IsAlive)
                {
                    // 荣军院驻留者：人正在荣军院当私人头人，不带队、也不该占带队名额
                    if (MeritHallStationService.IsStationed(hero)) continue;
                    count++;
                }
            }
            return count;
        }

        /// <summary>获取当前存活侍从数量（实时统计，等价于 CountAliveSquires）</summary>
        public static int GetAliveSquireCount()
        {
            return CountAliveSquires();
        }

        /// <summary>获取所有侍从Hero（存活+阵亡）</summary>
        public static List<Hero> GetAllSquireHeroes()
        {
            var result = new List<Hero>();
            foreach (var s in Squires)
            {
                var hero = s.GetHero();
                if (hero != null) result.Add(hero);
            }
            return result;
        }

        /// <summary>
        /// 旧档自愈：旧版本晋升的侍从从未ChangeState(Active)，HeroState停在NotSpawned，
        /// 导致部分原生系统不承认其存在（像在酒馆/未生成）。读档与每日tick时对存活侍从：
        /// 仅把仍处NotSpawned者补激活（不碰Prisoner/Dead/Fugitive等状态），并校正缺失的部队关联。
        /// 只作用于本mod侍从（IsSquire），绝不触碰原生英雄。
        /// </summary>
        public static void EnsureSquiresActive()
        {
            try
            {
                if (Campaign.Current == null) return;
                int activated = 0;
                foreach (Hero hero in Campaign.Current.AliveHeroes)
                {
                    if (!IsSquire(hero) || !hero.IsAlive) continue;

                    // 仅补NotSpawned -> Active（精准命中旧bug，避免误改囚犯/逃亡等状态）
                    // PartyBelongedTo由roster入队链路与存档序列化保持，其setter非public，无需也不应外部强设
                    if (hero.IsNotSpawned)
                    {
                        hero.ChangeState(Hero.CharacterStates.Active);
                        activated++;
                        MeritDebug.Log("侍从自愈", string.Format("{0} 补激活 NotSpawned->Active (现IsActive={1}, PartyBelongedTo={2})",
                            hero.StringId, hero.IsActive,
                            hero.PartyBelongedTo != null ? hero.PartyBelongedTo.Name?.ToString() ?? "?" : "null"));
                    }
                }
                if (activated > 0)
                    MeritDebug.Log("侍从自愈", string.Format("完成：补激活{0}人", activated));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureSquiresActive异常", ex);
            }
        }

        /// <summary>
        /// 旧档自愈：修复0.3.4之前"晋升同伴"被同时挂进家族(领主缓存)和同伴缓存的双挂问题。
        /// 正常原生同伴 _clan=null、只靠 CompanionOf 归属玩家家族；旧bug在创建时多设了 hero.Clan=PlayerClan，
        /// 其setter无条件 OnLordAdded 把人塞进家族/领主组。这里对"CompanionOf=玩家族 且 裸_clan也=玩家族"的同伴，
        /// 把 _clan 置回 null（setter 会 OnLordRemoved 摘除家族组，_companionOf 字段独立、不受影响，同伴身份保留）。
        /// </summary>
        public static void FixDoubleAttachedCompanions()
        {
            try
            {
                Clan clan = Clan.PlayerClan;
                if (clan == null || clan.Companions == null) return;
                // Hero公开Clan属性getter=CompanionOf??_clan，无法区分，反射读裸 _clan 字段
                var clanField = typeof(Hero).GetField("_clan",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (clanField == null) return;
                int fixedN = 0;
                foreach (Hero comp in clan.Companions.ToList())
                {
                    if (comp == null || comp.CompanionOf != clan) continue;
                    if (!(clanField.GetValue(comp) is Clan rawClan) || rawClan != clan) continue;
                    // setter 赋 null：_clan.OnLordRemoved 摘除家族/领主缓存；_companionOf 不动，getter 仍返回玩家家族
                    comp.Clan = null;
                    fixedN++;
                    MeritDebug.Log("同伴自愈", string.Format(
                        "{0} 从家族/领主缓存摘除（保留CompanionOf同伴身份）", comp.Name?.ToString() ?? comp.StringId));
                }
                if (fixedN > 0)
                    MeritModSubModule.LogInfo("旧档自愈：修复双挂同伴 " + fixedN + " 人（家族+同伴重复）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("FixDoubleAttachedCompanions异常", ex);
            }
        }

        /// <summary>
        /// 旧档/异常自愈：为"已有侍从注册(SquireInfo)但缺对应老兵档案"的侍从补建一条真实、持久化的
        /// 晋升档案（BoundHeroStringId 绑定英雄、PromotedDay 置位即 IsPromoted，不会被炮灰纪念裁剪），
        /// 并回填 SquireInfo.SourceVeteranId，使后续战功/履历有处可记。幂等：能关联到档案的不重复建。
        /// </summary>
        public static void EnsureSquireVeteranRecords()
        {
            try
            {
                int created = 0;
                int nowDay = MeritDataManager.GetCurrentDay();
                foreach (SquireInfo info in Squires.ToList())
                {
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;

                    bool has = false;
                    if (!string.IsNullOrEmpty(info.SourceVeteranId))
                        has = MeritDataManager.Veterans.Any(v => v.InstanceId == info.SourceVeteranId);
                    if (!has)
                        has = MeritDataManager.Veterans.Any(v => v.BoundHeroStringId == info.HeroStringId);
                    if (has) continue;

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    int promotedDay = info.PromotionDay > 0 ? info.PromotionDay : nowDay;
                    string troopId = !string.IsNullOrEmpty(info.SourceTroopId)
                        ? info.SourceTroopId
                        : (hero != null && hero.CharacterObject != null ? hero.CharacterObject.StringId : "");

                    var rec = new VeteranRecord
                    {
                        InstanceId = Guid.NewGuid().ToString("N"),
                        TroopId = troopId,
                        EnlistDay = promotedDay,
                        OriginText = "侍从档案缺失补建",
                        LocationId = "player_party",
                        TotalKills = info.KillsAtPromotion,
                        PromotedDay = promotedDay,
                        BoundHeroStringId = info.HeroStringId,
                        CustomName = info.CustomPrefix,
                        // ⚠️ 用侍从记录里的**真实角色名**（CultureSuffix），不要现随机取一个 ——
                        //    否则召唤出的英灵会得到一个与原件完全无关的新名字
                        GivenName = !string.IsNullOrEmpty(info.CultureSuffix)
                            ? info.CultureSuffix
                            : MeritDataManager.PickSoldierName(troopId),
                        History = new List<VeteranHistoryEntry>()
                    };
                    rec.ServiceDays = info.ServiceDaysAtPromotion;
                    rec.EnsureDefaults();
                    MeritDataManager.Veterans.Add(rec);
                    info.SourceVeteranId = rec.InstanceId;
                    created++;
                    MeritDebug.Log("侍从自愈", string.Format("{0} 缺失老兵档案，已补建真实晋升档案({1})",
                        info.HeroStringId, rec.InstanceId));
                }
                if (created > 0)
                    MeritModSubModule.LogInfo(string.Format("侍从档案自愈：补建缺失晋升档案 {0} 份", created));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureSquireVeteranRecords异常", ex);
            }
        }

        /// 外部备份写入（保存时双写）</summary>
        public static void SaveBackup()
        {
            try
            {
                Directory.CreateDirectory(SaveDir);
                string json = JsonConvert.SerializeObject(Squires, Formatting.Indented);
                File.WriteAllText(GetBackupPath(), json);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireManager.SaveBackup异常", ex);
            }
        }

        /// 旧档迁移回退：从外部扁平文件读取</summary>
        public static void LoadBackup()
        {
            Squires = new List<SquireInfo>();
            try
            {
                string path = GetBackupPath();
                if (File.Exists(path))
                {
                    Squires = JsonConvert.DeserializeObject<List<SquireInfo>>(File.ReadAllText(path))
                             ?? new List<SquireInfo>();
                    foreach (var s in Squires) s.EnsureDefaults();
                }
                RecoverFromAliveHeroes();
                MeritDebug.Log("存档", string.Format("外部侍从迁移加载：{0}人", Squires.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireManager.LoadBackup异常", ex);
                Squires = new List<SquireInfo>();
            }
        }

        /// <summary>清除所有数据（新游戏时调用）</summary>
        public static void Clear()
        {
            Squires = new List<SquireInfo>();
        }
    }

    /// <summary>
    /// 侍从等级（按绑定老兵档案的累计战功 MeritScore，实时计算、只增不减）。
    ///
    /// ⭐ （计划书 T1 · 维护者定案）：**3 档 → 5 档**，曲线 **1000 / 3000 / 10000 / 20000 / 30000**
    ///   （见习侍从 / 熟练侍从 / 见习骑士 / 熟练骑士 / 传奇骑士）。前 3 档刻意不动 ⇒
    ///   分封门槛（`VassalClanService.RequiredMerit` = `Rank3Merit` = 10000）**零改动**、旧档**零迁移**。
    ///   ⚠️ 等级只决定「威名爵位的前三档 + 分封门槛」（T3 换血后改为军衔序列），**不决定带兵人数**。
    ///
    /// ⚠️⚠️  维护者改口径（需求 2 + 需求 3），两件事一起变了：
    ///   ① **带兵上限不再由等阶决定**（维护者原话：「直接取消，由 perk 和管理等等来控制」）：
    ///      `GetLeaderCap` 从此**统一返回 -1 = 不覆盖原生上限** ⇒ 侍从独立队走原生
    ///      `PartySizeLimitModel`（20 + 0.25×管理技能 + perk + 家族/政策加成，见反编译
    ///      `DefaultPartySizeLimitModel.cs:126-137` 与 `DefaultSkillEffects.StewardPartySizeBonus`）。
    ///      旧的 25/50/100 三档（`Rank1Cap` 等）**已退役但常量保留**，只为对得上历史文档与旧日志。
    ///   ② **等阶阈值改读 MCM 滑块**（现为 5 个，默认 1000 / 3000 / 10000 / 20000 / 30000）：
    ///      唯一读取口 = `MeritModSettings.SquireRank1~5MeritOn`（那不是恒等拷贝：
    ///      **单调钳制**也在那里做，1级 &lt; 2级 &lt; … &lt; 5级）。
    /// 老兵晋升门槛为 1000，正常晋升的侍从出生即一级；旧档战功不足者为 0 级。
    /// </summary>
    public static class SquireRank
    {
        // ⚠️ ：下面三个阈值**不再直接使用常量**，走 MCM 读取口（带单调钳制）。
        //    保留 public 属性名是为了让 `VassalClanService.RequiredMerit` 等老调用点零改动。
        public static int Rank1Merit => MeritModSettings.SquireRank1MeritOn;
        public static int Rank2Merit => MeritModSettings.SquireRank2MeritOn;
        public static int Rank3Merit => MeritModSettings.SquireRank3MeritOn;
        // ⭐ （计划书 T1 · 维护者定案）：3 档 → **5 档**，曲线 1000 / 3000 / 10000 / 20000 / 30000。
        //    前 3 档刻意不动 ⇒ 分封门槛（`VassalClanService.RequiredMerit` = Rank3Merit = 10000）零改动、旧档零迁移。
        public static int Rank4Merit => MeritModSettings.SquireRank4MeritOn;
        public static int Rank5Merit => MeritModSettings.SquireRank5MeritOn;

        // ⚠️ **已退役（ 需求 2）**：带兵上限改由原生 Model 计算，不再由等阶覆盖。
        //    常量留着只为对得上历史文档/旧日志（`SquirePartyBrain` 的排查行还会打 `位阶=`）。
        public const int Rank1Cap = 25;
        public const int Rank2Cap = 50;
        public const int Rank3Cap = 100;
        /// <summary>已退役标记：true = 等阶不再决定带兵上限（日志/文档判据用）</summary>
        public const bool LeaderCapRetired = true;

        /// <summary>取侍从绑定老兵档案的当前累计战功</summary>
        public static int GetSquireMerit(Hero squire)
        {
            if (squire == null) return 0;
            VeteranRecord vet = MeritDataManager.Veterans.FirstOrDefault(v =>
                !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == squire.StringId);
            return vet?.MeritScore ?? 0;
        }

        /// <summary>按战功值定等级 1~5；不足1级门槛返回0（阈值 = MCM 滑块，单调钳制在读取口）</summary>
        public static int GetRankByMerit(int merit)
        {
            if (merit >= Rank5Merit) return 5;
            if (merit >= Rank4Merit) return 4;
            if (merit >= Rank3Merit) return 3;
            if (merit >= Rank2Merit) return 2;
            if (merit >= Rank1Merit) return 1;
            return 0;
        }

        /// <summary>侍从当前等级（读绑定档案战功）</summary>
        public static int GetRank(Hero squire)
        {
            int rank = GetRankByMerit(GetSquireMerit(squire));
            // ⭐  维护者要求：MCM「解除战功限制」开启时，战功不足 1000 也按**一级**算 ⇒ 可以带队
            //    ⚠️ 这里是**唯一出口**，全项目等阶判据都走它。
            if (rank < 1 && MeritModSettings.VassalIgnoreMeritLimitsOn) rank = 1;
            return rank;
        }

        /// <summary>
        /// 该等级独立部队单支部队带兵上限。
        /// ⚠️  维护者要求「直接取消」⇒ **一律返回 -1（不覆盖原生上限）**，
        ///    实际人数由原生 `PartySizeLimitModel` 按 perk / 管理技能 / 家族等级算。
        ///    `SquireRankLeaderCapRetired == true` 就是这条改动的判据。
        /// </summary>
        public static int GetLeaderCap(Hero squire)
        {
            return -1;
        }

        /// <summary>等级头衔名：1见习侍从 / 2熟练侍从 / 3见习骑士 / 4熟练骑士 / 5传奇骑士</summary>
        public static string GetRankName(int rank)
        {
            switch (rank)
            {
                case 5: return "传奇骑士";
                case 4: return "熟练骑士";
                case 3: return "见习骑士";
                case 2: return "熟练侍从";
                case 1: return "见习侍从";
                default: return "未授衔";
            }
        }

        public static string GetRankName(Hero squire) => GetRankName(GetRank(squire));

        /// <summary>升到下一级所需战功门槛；已是5级返回-1(满级)</summary>
        public static int GetNextRankMerit(int rank)
        {
            if (rank <= 0) return Rank1Merit;
            if (rank == 1) return Rank2Merit;
            if (rank == 2) return Rank3Merit;
            if (rank == 3) return Rank4Merit;
            if (rank == 4) return Rank5Merit;
            return -1;
        }

        /// <summary>完整头衔"1级 见习侍从"；按战功值（面板档案可能取不到Hero时用）</summary>
        public static string GetRankTitleByMerit(int merit)
        {
            int r = GetRankByMerit(merit);
            return r >= 1 ? string.Format("{0}级 {1}", r, GetRankName(r)) : "未授衔";
        }

        public static string GetRankTitle(Hero squire) => GetRankTitleByMerit(GetSquireMerit(squire));

        /// <summary>玩家可同时拥有的侍从独立部队支数上限 = 玩家家族等级×2</summary>
        public static int GetSquirePartyCapacity()
        {
            Clan pc = Clan.PlayerClan;
            return pc != null ? pc.Tier * 2 : 0;
        }

        /// <summary>当前在外独立带队的侍从部队支数</summary>
        public static int GetCurrentSquirePartyCount()
        {
            Clan pc = Clan.PlayerClan;
            if (pc == null || pc.WarPartyComponents == null) return 0;
            int n = 0;
            foreach (WarPartyComponent comp in pc.WarPartyComponents)
            {
                Hero l = comp?.MobileParty?.LeaderHero;
                if (l != null && SquireManager.IsSquire(l)) n++;
            }
            return n;
        }

        /// <summary>解析侍从对应的展示用老兵档案：精确源档案→绑定档案→合成临时档案（不入数据层）</summary>
        public static VeteranRecord ResolveDisplayRecord(SquireInfo info, Hero hero)
        {
            VeteranRecord rec = null;
            if (info != null && !string.IsNullOrEmpty(info.SourceVeteranId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.InstanceId == info.SourceVeteranId);
            if (rec == null && info != null && !string.IsNullOrEmpty(info.HeroStringId))
                rec = MeritDataManager.Veterans.FirstOrDefault(v => v.BoundHeroStringId == info.HeroStringId);
            if (rec != null) return rec;
            if (info == null) return null;

            // 关联断裂（如读档自愈补建、源老兵档案缺失）：合成临时展示档案
            int nowDay = MeritDataManager.GetCurrentDay();
            var display = new VeteranRecord
            {
                InstanceId = "display_" + info.HeroStringId,
                TroopId = string.IsNullOrEmpty(info.SourceTroopId)
                    ? (hero?.CharacterObject?.StringId ?? "")
                    : info.SourceTroopId,
                EnlistDay = 0,
                BoundHeroStringId = info.HeroStringId,
                // 置一个晋升日让 IsPromoted=true，列表/详情才会按侍从显示名字
                PromotedDay = info.PromotionDay > 0 ? info.PromotionDay : nowDay,
                CustomName = info.CustomPrefix,
                OriginText = "档案关联缺失（读档自愈展示）",
                LocationId = "",
                TotalKills = info.KillsAtPromotion,
                History = new List<VeteranHistoryEntry>()
            };
            display.ServiceDays = info.ServiceDaysAtPromotion;
            return display;
        }
    }
}
