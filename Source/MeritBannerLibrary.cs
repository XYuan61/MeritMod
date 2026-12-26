using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MeritMod.Core
{
    /// <summary>
    /// 【战功横幅文案库】（维护者：「稍微扩充一下文字，让这些横幅加入些战场氛围，
    /// 并且在名字库文件旁边放一个横幅库文件，用来自定义这些文字」「要中世纪风格，别搞成古风」）
    ///
    /// ── 它解决什么 ──
    ///   横幅文案原本硬编码在 <see cref="MeritBattleNotification"/> 的 4 处 `string.Format` 里 ⇒
    ///   想改一句话就得重新编译、重新部署五个 dll。本类把文案搬进**玩家可编辑的文本文件**，
    ///   与名字库（`NameLibrary` + `custom.txt`）同一套路：文件缺失自动生成模板，玩家改文件即可。
    ///
    /// ── 文件位置（与名字库并排）──
    ///   `文档\Mount and Blade II Bannerlord\Configs\MeritMod\names\banners.txt`
    ///   即 <see cref="MeritPaths.NamesDir"/> 下，紧挨 `custom.txt`。
    ///
    /// ── 格式 ──
    ///   · `#` 开头 = 注释，空行忽略；
    ///   · `[分类]` 单独一行，声明后续文案属于哪一类（斩将 / 夺旗 / 陷阵 / 先登）；
    ///   · 分类下**每行一条文案**；同分类多条 = 每场**随机抽一条**
    ///     （这还能降低"同文案去重"吞横幅的概率 —— 原生 `AddGameNotification` 按文本去重）；
    ///   · 占位符：`{name}` = 士兵（职位/「名字」（兵种名），或英雄的「名字」）、
    ///     `{lord}` = 敌将名、`{kills}` = 杀敌数。模板没写某个占位符就只是不替换，不报错。
    ///
    /// ── 风格（维护者定）──
    ///   **中世纪战场**：甲胄、长枪、战马、军旗、云梯、垛口、箭雨。
    ///   ⛔ 不是中式古风 —— 不写「吾 / 尔等 / 厮杀 / 斩于马下」这类语感。
    ///   ⚠️ 四个分类名（斩将/夺旗/陷阵/先登）是项目既定术语，与结算/履历同一口径，**不许改名**；
    ///      真要改名必须同步 `MeritBattleNotification` 的 tag 与结算侧日志口径。
    ///
    /// ── 纪律 ──
    ///   · 全部异常兜住：横幅只是氛围，绝不能因为它把战斗搞崩（同 `MeritBattleNotification.Fire`）；
    ///   · 分类缺失 / 文件读不到 / 文案改坏 ⇒ 用**内置默认文案**，玩家改坏文件不会让横幅消失；
    ///   · 文案去重仍由 `MeritBattleNotification` 负责，本类只负责"选一条 + 填占位符"。
    /// </summary>
    internal static class MeritBannerLibrary
    {
        /// <summary>文件名（放在 <see cref="MeritPaths.NamesDir"/> 下，与 custom.txt 并排）</summary>
        private const string FileName = "banners.txt";

        /// <summary>
        /// **模板版本**（ 立）：内置文案/分类结构一变就 +1。
        /// 老玩家文件里没有版本标记 ⇒ 视作 **0** ⇒ 启动时**自动备份 + 重生成**新版，
        /// 这样"文件已存在就不管"不会让老玩家永远停在旧文案上（实测代价见下）。
        ///
        /// v1 → v2 的原因：v1 的文案里**写死了武器名**（「一矛」「重剑」「长枪」），
        /// 与实际装备无关 —— 弓兵也会弹「一矛贯穿胸甲」，属于"文案说假话"。
        /// v2 改成 `{weapon}` 占位符 + 近战/远程 × 步/骑 细分。
        /// v2 → v3：新增**战场喊话**分类（指令 10 + 职位 9 + 表彰 2）⇒ 老文件必须升级才看得到。
        /// </summary>
        private const int TemplateVersion = 3;

        /// <summary>版本标记行前缀（写在文件头，`ReadTemplateVersion` 靠它认版本）</summary>
        private const string VersionTag = "# 模板版本: ";

        /// <summary>分类名 —— ⛔ 与 `MeritBattleNotification` 的 tag 必须一字不差</summary>
        internal const string TagKillLord = "斩将";
        internal const string TagBanner = "夺旗";
        internal const string TagBreakFormation = "陷阵";
        internal const string TagFirstOverWall = "先登";

        // ── 武器细分（ 维护者：「既然如此其他战功也得加上，比如说 XXX 的剑已经尝到了 10 人的鲜血」）──
        // 细分标签 = `主标签·近战` / `主标签·远程`；玩家**只写 `[斩将]` 也能用** ——
        // `Build` 会先在细分池里找，找不到自动退回主标签池（见 Build 内的退化逻辑）。
        internal const string SepMelee = "·近战";
        internal const string SepRanged = "·远程";
        /// <summary>
        /// 骑乘细分后缀（ 维护者：「弓骑兵怎么会是阵后放箭呢？」）。
        /// ⇒ 现状 = **近战/远程 × 步/骑** 两维四态：`陷阵·远程`（步弓）/ `陷阵·远程·骑`（骑射）…
        /// ⚠️ 判据 = `Agent.HasMount`（= `MountAgent != null`），**击杀那一刻**的状态。
        /// ⚠️ 退化链：`陷阵·远程·骑` → `陷阵·远程` → `陷阵`（见 `Build` 的循环退化）。
        /// </summary>
        internal const string SepRiding = "·骑";

        // ══════════ 战场喊话（ 维护者：「加入一个喊话播报，队长和带职位的士兵可以进行战场喊话，
        //            使用横幅鼓舞士兵；队长在自由指挥指令时按指令喊话，职位老兵按职位喊话」）══════════
        // 指令喊话（队长，按 OrderType）
        internal const string ShoutPrefix = "喊话";
        internal const string ShoutCharge = "喊话·冲锋";
        internal const string ShoutStandGround = "喊话·坚守";
        internal const string ShoutFollow = "喊话·跟随";
        internal const string ShoutRetreat = "喊话·撤退";
        internal const string ShoutAdvance = "喊话·前进";
        internal const string ShoutFallBack = "喊话·后退";
        internal const string ShoutHoldFire = "喊话·停射";
        internal const string ShoutFireAtWill = "喊话·自由射击";
        internal const string ShoutMount = "喊话·上马";
        internal const string ShoutDismount = "喊话·下马";
        /// <summary>通用喊话兜底（指令没对应池时用）</summary>
        internal const string ShoutGeneric = "喊话·通用";

        // 职位喊话（前缀 + 职位内部 id，⛔ 别用中文名当键：中文名以后改了会连带断掉）
        internal const string ShoutRolePrefix = "喊话·职位·";

        // 战功表彰（斩将 / 夺旗之后补的一句）
        // ⚠️ ：原 `ShoutPraiseKills`（`喊话·表彰·击杀`）**已删除** ——
        //   维护者「夸奖对话好像也不该这么频繁，修改为接在巨大战功之后，队长多一句夸奖就好」
        //   ⇒ "编队每满 N 人夸一次"那一整类不再触发，常量与默认池一并移除。
        internal const string ShoutPraiseExploit = "喊话·表彰·大功";
        internal static string TagKillLordMelee { get { return TagKillLord + SepMelee; } }
        internal static string TagKillLordRanged { get { return TagKillLord + SepRanged; } }
        internal static string TagBannerMelee { get { return TagBanner + SepMelee; } }
        internal static string TagBannerRanged { get { return TagBanner + SepRanged; } }
        internal static string TagBreakFormationMelee { get { return TagBreakFormation + SepMelee; } }
        internal static string TagBreakFormationRanged { get { return TagBreakFormation + SepRanged; } }

        /// <summary>
        /// 命硬救回（ 维护者：「这个战场横幅加一条救回播报。触发我们的救活的话」）
        /// ⚠️ 与四大战功不同：这是**被动事件**（本来会死、被 `SoldierSurvivalRules` 救下），
        ///    所以 `MeritBattleNotification` 给它**独立的每场上限**，不挤占战功名额。
        /// </summary>
        internal const string TagSavedFromDeath = "救回";

        private static readonly Random _rng = new Random();

        /// <summary>分类 → 文案池（分类名按 Ordinal 比较，避免文化敏感的怪异匹配）</summary>
        private static readonly Dictionary<string, List<string>> _pools =
            new Dictionary<string, List<string>>(StringComparer.Ordinal);

        private static bool _loaded;

        private static string LibraryPath
        {
            get { return Path.Combine(MeritPaths.NamesDir, FileName); }
        }

        /// <summary>
        /// 内置默认文案（**中世纪战场**语感，维护者  定）。
        /// ⚠️ 这份同时是"文件缺失时自动生成的模板内容"，改它 = 改新玩家看到的初版文案。
        /// ⚠️ 占位符：{name} 士兵/英雄前缀、{lord} 敌将名、{kills} 杀敌数。
        /// </summary>
        private static readonly Dictionary<string, string[]> Defaults = BuildDefaults();

        private static Dictionary<string, string[]> BuildDefaults()
        {
            var d = new Dictionary<string, string[]>(StringComparer.Ordinal);

            // ── 通用兜底池（玩家只写 [斩将] 等主标签时用这些）──
            d[TagKillLord] = new[]
            {
                "{name}的{weapon}破开了{lord}的防线，一击毙命！",
                "{name}用{weapon}了结了{lord}的性命！",
            };

            // ── 斩将 · 近战 ──
            d[TagKillLordMelee] = new[]
            {
                "{name}的{weapon}劈开{lord}的护甲，敌将当场毙命！",
                "{name}的{weapon}贯穿{lord}的胸口，敌将从马鞍上翻了下去！",
                "{name}与{lord}短兵相接，{weapon}先一步咬住了他的喉咙！",
                "{name}的{weapon}撞碎{lord}的护肩，敌将应声倒地！",
                "{name}冲开亲卫，{weapon}从{lord}的甲缝里捅了进去！",
            };

            // ── 斩将 · 远程 ──
            d[TagKillLordRanged] = new[]
            {
                "{name}的{weapon}射穿了{lord}的护甲，敌将应声坠马！",
                "{name}的{weapon}钉进{lord}的咽喉，敌将再没抬起头！",
                "{name}的{weapon}在{lord}胸口开了个洞，敌将栽了下去！",
            };

            d[TagBanner] = new[]
            {
                "{name}撂倒了敌方的掌旗官，战旗就此倒地！",
                "{name}夺下敌方军旗，敌阵顿时失了号令！",
            };

            d[TagBannerMelee] = new[]
            {
                "{name}的{weapon}砍断了敌军的战旗，旗杆应声而折！",
                "{name}撞开护卫，{weapon}把掌旗官连人带旗放倒！",
                "{name}的{weapon}劈断旗杆，敌旗轰然倒地！",
            };

            d[TagBannerRanged] = new[]
            {
                "{name}的{weapon}射倒了掌旗官，敌旗轰然坠地！",
                "{name}的{weapon}钉死了旗手，敌军军旗应声倒下！",
            };

            d[TagBreakFormation] = new[]
            {
                "{name}的{weapon}已经尝到了{kills}人的鲜血！",
                "{name}放倒了{kills}名敌军，{weapon}还没停！",
            };

            d[TagBreakFormationMelee] = new[]
            {
                "{name}的{weapon}已经尝到了{kills}人的鲜血！",
                "{name}孤身突入敌阵，{weapon}连斩{kills}人！",
                "{name}一路砍翻{kills}人，{weapon}都卷了刃！",
                "{name}的{weapon}从头杀到尾，{kills}人倒在它下面！",
            };

            d[TagBreakFormationRanged] = new[]
            {
                "{name}的{weapon}连发不绝，{kills}人倒在他的箭下！",
                "{name}的{weapon}一箭一个，{kills}名敌军没能近他的身！",
                "{name}站在阵后放箭，{kills}人死于{weapon}之下！",
            };

            // ══════════ 骑乘细分（ 维护者：「弓骑兵怎么会是阵后放箭呢？」）══════════
            // ⚠️ 判据 = `Agent.HasMount`（击杀那一刻）。骑射 ≠ 步弓，文案必须分开。
            d[TagKillLordMelee + SepRiding] = new[]
            {
                "{name}策马冲阵，{weapon}劈开{lord}的护甲！",
                "{name}在马上与{lord}错身而过，{weapon}要了他的命！",
                "{name}纵马踏破亲卫，{weapon}把{lord}挑落马下！",
            };

            d[TagKillLordRanged + SepRiding] = new[]
            {
                "{name}策马绕着{lord}放箭，敌将应声坠马！",
                "{name}在奔马上射出致命一箭，{lord}栽了下去！",
            };

            d[TagBannerMelee + SepRiding] = new[]
            {
                "{name}纵马撞进敌阵，{weapon}劈断旗杆！",
                "{name}策马掠过，{weapon}把敌军战旗挑翻！",
            };

            d[TagBannerRanged + SepRiding] = new[]
            {
                "{name}策马绕射，一箭钉死旗手，敌旗坠地！",
                "{name}在奔马上射倒掌旗官，敌阵号令顿失！",
            };

            d[TagBreakFormationMelee + SepRiding] = new[]
            {
                "{name}纵马冲阵，{weapon}连斩{kills}人！",
                "{name}策马在敌阵里杀了个对穿，{kills}人倒在他马下！",
                "{name}的{weapon}在马背上已经尝到了{kills}人的鲜血！",
            };

            d[TagBreakFormationRanged + SepRiding] = new[]
            {
                "{name}策马绕着敌阵放箭，{kills}人应声倒毙！",
                "{name}的{weapon}在奔马上连发，{kills}人被射穿！",
                "{name}驱马掠过敌阵，{weapon}一路点名，{kills}人倒下！",
                "{name}骑射如飞，{kills}名敌军没能躲开{weapon}！",
            };

            d[TagFirstOverWall] = new[]
            {
                "{name}第一个攀上城头，{weapon}还滴着血！",
                "{name}把云梯架上城墙，{weapon}开路跃上垛口！",
                "{name}顶着箭雨登上城头，{weapon}劈开第一道防线！",
                "{name}踩着云梯跃上垛口，城头第一次被我军占据！",
            };

            // 【救回】被动事件：本来会死、被 SoldierSurvivalRules 的命硬救下。
            // ⚠️  维护者纠正：**不能说"重新站起来/又冲回去"** ——
            //   被救下的结果是 `AgentState.Unconscious`（打晕），士兵是**重伤离场、被抬下战场**，
            //   压根不会返场再战。文案只能写"活下来了/还有气/被抬下去"，⛔ 不许写返场动作。
            // ⚠️ 这一类**刻意不用 {weapon}**：救回是"他挨打没死"，不是"他用武器做了什么"。
            d[TagSavedFromDeath] = new[]
            {
                "{name}挨了这一下，甲胄都裂开了——人还活着，只是被抬下了战场！",
                "{name}被砍翻当场，旁人都当他死了，抬下去时却还有气！",
                "{name}倒在血泊里，胸口还在起伏：这一命硬是保住了！",
                "{name}本该当场丧命，结果只是重伤离场——他活下来了！",
                "{name}的伤势重得抬不起头，可他还喘着气：命硬，没死成！",
            };

            // ══════════ 战场喊话══════════
            // 语感：短促、命令式、中世纪战场。⚠️ 这是"人喊出来"的话，用「」包住。
            d[ShoutGeneric] = new[]
            {
                "{name}吼道：「都给我稳住！」",
            };

            d[ShoutCharge] = new[]
            {
                "{name}高举武器：「跟我上！把他们踩碎！」",
                "{name}吼道：「压上去，别给他们喘息！」",
            };

            d[ShoutStandGround] = new[]
            {
                "{name}把盾牌顿在地上：「守在这里，谁也不许退！」",
                "{name}喝道：「稳住阵脚！一步也别退！」",
            };

            d[ShoutFollow] = new[]
            {
                "{name}回头喝道：「跟着我，别掉队！」",
                "{name}喊道：「跟上，落单就是死！」",
            };

            d[ShoutRetreat] = new[]
            {
                "{name}怒吼：「退！退回阵线后面！」",
                "{name}挥手：「后撤！别恋战！」",
            };

            d[ShoutAdvance] = new[]
            {
                "{name}喝道：「向前压，别停！」",
                "{name}喊道：「推上去！一寸一寸地推！」",
            };

            d[ShoutFallBack] = new[]
            {
                "{name}喝道：「后撤！稳住阵脚！」",
                "{name}挥手：「退十步，拉开距离！」",
            };

            d[ShoutHoldFire] = new[]
            {
                "{name}抬手：「停弓！别浪费箭！」",
                "{name}喝道：「住手！听我号令再放！」",
            };

            d[ShoutFireAtWill] = new[]
            {
                "{name}喝道：「放箭！自由射击！」",
                "{name}喊道：「弓手准备——放！」",
            };

            d[ShoutMount] = new[]
            {
                "{name}翻身上马：「上马！准备冲刺！」",
                "{name}喊道：「都上马，跟我撞过去！」",
            };

            d[ShoutDismount] = new[]
            {
                "{name}翻身下马：「下马！步战迎敌！」",
                "{name}喝道：「都下来，列阵！」",
            };

            // ── 职位喊话（键 = 前缀 + 职位内部 id；⛔ 中文名改名不影响这里）──
            d[ShoutRolePrefix + "command"] = new[]
            {
                "{name}吼道：「跟我撞进去，把他们的阵型撕开！」",
                "{name}喊道：「我在最前，你们跟紧！」",
            };
            d[ShoutRolePrefix + "vanguard"] = new[]
            {
                "{name}磨着刃口：「刀都给我磨利了，别砍两下就卷！」",
                "{name}掂了掂武器：「看好了，这才叫一击！」",
            };
            d[ShoutRolePrefix + "bulwark"] = new[]
            {
                "{name}敲着胸甲：「甲都扣紧，一刀砍不进去！」",
                "{name}拍着护甲：「站我后面，我挡得住。」",
            };
            d[ShoutRolePrefix + "marksman"] = new[]
            {
                "{name}检查弓弦：「弦都上好，别在战场上断！」",
                "{name}搭上箭：「看我的箭，一支一个。」",
            };
            d[ShoutRolePrefix + "inspire"] = new[]
            {
                "{name}按住同伴的肩：「撑住，我在这儿！」",
            };
            d[ShoutRolePrefix + "raider"] = new[]
            {
                "{name}摸着马鬃：「马喂饱了，等会儿跑起来！」",
            };
            d[ShoutRolePrefix + "berserk"] = new[]
            {
                "{name}咧嘴一笑：「血越多，我越精神！」",
            };
            d[ShoutRolePrefix + "champion"] = new[]
            {
                "{name}举起武器：「今天谁也别想活着回去！」",
            };
            d[ShoutRolePrefix + "chosen"] = new[]
            {
                "{name}低语：「这一战，是献给你的。」",
            };

            // ── 战功表彰（斩将 / 夺旗之后，队长或队里老兵补的那一句）──
            // ⚠️  维护者：「夸奖会话缺少对象的名字，听起来就像是自言自语一样，这能对吗。
            //   其实夸奖对话好像也不该这么频繁，修改为接在巨大战功之后，队长多一句夸奖就好。」
            //   ⇒ ① **删掉原来"按人头夸"的 `ShoutPraiseKills` 整池**（那三句只有说话人、没有对象，而且触发太密）；
            //     ② 每句都带 `{target}`（立功者），口气是维护者选的「命令式带士气」。
            //   ⚠️ 老 `banners.txt` 里若还留着 `[喊话·表彰·击杀]` 段，只是**不再被触发**（不报错、不删玩家文件）。
            d[ShoutPraiseExploit] = new[]
            {
                "{name}喝道：「都学着点，{target}是怎么打的！」",
                "{name}举刀指向{target}：「好样的！这才叫打仗！」",
                "{name}吼道：「{target}办了件大事，你们也给我上！」",
                "{name}拍着{target}的肩：「干得漂亮，接着来！」",
            };

            return d;
        }

        /// <summary>
        /// 生成一条横幅正文。**绝不抛异常**：任何失败都退回内置默认文案。
        /// </summary>
        /// <param name="tag">分类（斩将/夺旗/陷阵/先登），与 <see cref="MeritBattleNotification"/> 的 tag 一致</param>
        /// <param name="name">人话前缀（`职位/「名字」（兵种名）` 或 `「名字」`）</param>
        /// <param name="lord">敌将名（只有斩将用；其它分类传 null）</param>
        /// <param name="kills">杀敌数（陷阵用）</param>
        /// <param name="weapon">
        /// 武器短语（ 维护者：「其他战功也得加上，比如 XXX 的剑已经尝到了 10 人的鲜血」）。
        /// ⚠️ 由 `MeritBattleNotification.ResolveWeaponName` 保证**非空**（最差退回通名"武器"），
        ///    因为文案里 `{weapon}` 若被抹掉会把句子语法弄坏（"XX的破开了YY的防线"）。
        /// </param>
        /// <param name="isRiding">击杀那一刻是否骑乘（`Agent.HasMount`）⇒ 决定是否走 `·骑` 细分池</param>
        /// <param name="target">
        /// **被夸的人**（ 新增，只有「战功表彰」用）。
        /// 起因：维护者 「夸奖会话缺少对象的名字，听起来就像是自言自语一样」——
        /// 改前 `{name}` 只有**说话人**，队长对着空气喊"干得漂亮"，听着像自言自语。
        /// ⇒ 文案里用 `{target}` 指代立功者。默认 null ⇒ 现有调用点一处都不用改。
        /// </param>
        internal static string Build(string tag, string name, string lord, int kills, string weapon, bool isRiding,
            string target = null)
        {
            try
            {
                EnsureLoaded();

                // 退化链：`陷阵·远程·骑` → `陷阵·远程` → `陷阵`
                //   这样老玩家的 banners.txt 只有 [斩将][夺旗][陷阵][先登] 也照常工作；
                //   只写了 [陷阵·远程] 而没写骑乘版的，骑马时也会落到那一池。
                string probe = isRiding ? (tag + SepRiding) : tag;
                string template = null;
                while (!string.IsNullOrEmpty(probe))
                {
                    template = PickTemplate(probe);
                    if (!string.IsNullOrEmpty(template)) break;
                    int last = probe.LastIndexOf(SepMelee, StringComparison.Ordinal);
                    int last2 = probe.LastIndexOf(SepRanged, StringComparison.Ordinal);
                    int last3 = probe.LastIndexOf(SepRiding, StringComparison.Ordinal);
                    int cut = last > last2 ? last : last2;
                    if (last3 > cut) cut = last3;
                    if (cut <= 0) break;
                    probe = probe.Substring(0, cut);
                }
                if (string.IsNullOrEmpty(template)) return string.Empty;

                string body = template;
                if (!string.IsNullOrEmpty(name)) body = body.Replace("{name}", name);
                if (!string.IsNullOrEmpty(lord)) body = body.Replace("{lord}", lord);
                if (kills > 0) body = body.Replace("{kills}", kills.ToString());
                if (!string.IsNullOrEmpty(weapon)) body = body.Replace("{weapon}", weapon);
                if (!string.IsNullOrEmpty(target)) body = body.Replace("{target}", target);

                // 占位符没被替换（模板里写了 {lord} 但这次没有敌将名）⇒ 别把花括号露给玩家
                body = StripLeftoverPlaceholders(body);

                return body;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅文案库异常（已退回硬编码文案）", ex);
                return FallbackLiteral(tag, name, lord, kills);
            }
        }

        /// <summary>从分类池里随机抽一条模板；池空则退回内置默认的同分类第一条。</summary>
        private static string PickTemplate(string tag)
        {
            List<string> pool;
            if (_pools.TryGetValue(tag, out pool) && pool != null && pool.Count > 0)
                return pool[_rng.Next(pool.Count)];

            string[] builtin;
            if (Defaults.TryGetValue(tag, out builtin) && builtin != null && builtin.Length > 0)
                return builtin[_rng.Next(builtin.Length)];

            return null;
        }

        /// <summary>
        /// 把没被替换掉的 `{xxx}` 占位符整段抹掉（连同上、下文多余的空格）。
        /// ⚠️ 例如模板写了 `{name}冲阵，{lord}落马` 但这次是夺旗（无 lord）⇒ 不能把 `{lord}` 露出来。
        /// </summary>
        private static string StripLeftoverPlaceholders(string body)
        {
            if (string.IsNullOrEmpty(body) || body.IndexOf('{') < 0) return body;

            string cleaned = body;
            int guard = 0;
            while (guard++ < 8)
            {
                int start = cleaned.IndexOf('{');
                if (start < 0) break;
                int end = cleaned.IndexOf('}', start + 1);
                if (end < 0) break;
                // 只抹掉"看起来像占位符"的短片段（避免误删正常文本里的花括号）
                if (end - start > 24) break;
                cleaned = cleaned.Remove(start, end - start + 1);
            }
            return cleaned.Replace("  ", " ").Trim();
        }

        /// <summary>代码级兜底（本类自己炸掉时用，保证横幅不会因为文案库而消失）</summary>
        private static string FallbackLiteral(string tag, string name, string lord, int kills)
        {
            try
            {
                string n = string.IsNullOrEmpty(name) ? "一名士兵" : name;
                if (tag == TagKillLord) return string.Format("{0}阵斩敌将{1}！", n, lord);
                if (tag == TagBanner) return string.Format("{0}阵斩敌方掌旗官，夺旗！", n);
                if (tag == TagBreakFormation) return string.Format("{0}单场杀敌{1}人，陷阵破敌！", n, kills);
                if (tag == TagFirstOverWall) return string.Format("{0}率先登上城头，先登！", n);
            }
            catch { }
            return string.Empty;
        }

        /// <summary>
        /// 【加载期调用】确保 `names\banners.txt` 存在；不存在就按内置默认生成模板。
        ///
        /// ⚠️  修（维护者实测反馈「没找到文件夹内的修改位置」）：
        ///   原先只靠"第一次触发战功"懒生成 ⇒ 玩家刚进游戏时文件根本不存在（实测 19:30 进游戏、19:31:29 首次斩将才生成）。
        ///   本方法由 `MeritModSubModule.OnSubModuleLoad` 在数据迁移之后调一次，**不依赖战斗**；
        ///   文件已存在时什么都不做（玩家改过的内容绝不会被覆盖）。
        /// </summary>
        internal static void EnsureFileExists()
        {
            try
            {
                string path = LibraryPath;

                // ① 文件不存在 ⇒ 直接生成
                if (!File.Exists(path))
                {
                    WriteTemplate(path);
                    return;
                }

                // ② 文件存在但版本落后（老玩家文件没有版本标记 ⇒ 视作 0）⇒ **先备份再重生成**
                int ver = ReadTemplateVersion(path);
                if (ver >= TemplateVersion) return;

                string backup = path + ".旧版-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try
                {
                    File.Copy(path, backup, true);
                }
                catch (Exception exB)
                {
                    // 备份失败不阻塞升级：宁可丢自定义，也不能让玩家一直看假文案
                    MeritModSubModule.LogError("横幅库升级：备份旧文件失败（仍会重生成新版）", exB);
                }

                WriteTemplate(path);
                MeritDebug.LogPermanent("战功横幅文案库", string.Format(
                    "检测到旧版模板（v{0} < v{1}）⇒ 已备份旧文件到 {2}，并重新生成新版模板（含 {weapon} + 近战/远程/步骑）",
                    ver, TemplateVersion, backup));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅文案库初始化失败（战斗时仍会用内置默认）", ex);
            }
        }

        /// <summary>
        /// 读文件头里的模板版本。**只读前 12 行**（版本标记写在头部）。
        /// 没有标记 ⇒ 返回 **0**（=  之前生成的老文件）。
        /// </summary>
        private static int ReadTemplateVersion(string path)
        {
            try
            {
                using (StreamReader sr = new StreamReader(path, Encoding.UTF8, true))
                {
                    for (int i = 0; i < 12; i++)
                    {
                        string line = sr.ReadLine();
                        if (line == null) break;
                        string t = line.Trim();
                        if (t.StartsWith(VersionTag, StringComparison.Ordinal))
                        {
                            int v;
                            if (int.TryParse(t.Substring(VersionTag.Length).Trim(), out v)) return v;
                        }
                    }
                }
            }
            catch { }
            return 0;
        }

        /// <summary>首次使用时加载一次；读失败只记一次日志，之后一直用内置默认。</summary>
        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;

            try
            {
                string path = LibraryPath;
                if (!File.Exists(path))
                {
                    WriteTemplate(path);
                    return;
                }

                ParseFile(path);
                int total = 0;
                foreach (KeyValuePair<string, List<string>> kv in _pools)
                {
                    if (kv.Value != null) total += kv.Value.Count;
                }
                // 永久级（双写 rgl）：出问题时能直接从玩家 rgl 日志看出"库读到了几条"
                MeritDebug.LogPermanent("战功横幅文案库", string.Format(
                    "加载：{0} 类 / {1} 条（{2}）", _pools.Count, total, path));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("战功横幅文案库读取失败，改用内置默认文案", ex);
            }
        }

        /// <summary>解析 banners.txt：`[分类]` 声明分组，其后每行一条文案。</summary>
        private static void ParseFile(string path)
        {
            _pools.Clear();

            string[] lines = File.ReadAllLines(path);
            string current = null;

            foreach (string rawLine in lines)
            {
                string line = rawLine == null ? string.Empty : rawLine.Trim();

                // 空行与注释：**不清空 current**（允许分类之间夹注释/空行）
                if (line.Length == 0) continue;
                if (line[0] == '#') continue;

                // 分类声明：[斩将]
                if (line[0] == '[')
                {
                    int close = line.IndexOf(']');
                    if (close > 1)
                    {
                        current = line.Substring(1, close - 1).Trim();
                        if (current.Length > 0 && !_pools.ContainsKey(current))
                            _pools[current] = new List<string>();
                        else
                            current = null;
                    }
                    else
                    {
                        current = null;
                    }
                    continue;
                }

                if (current == null) continue;   // 分类声明之前的散行忽略

                // 文案行：把半角/全角冒号之类的"列表符"剥掉（照顾玩家从 txt 粘进来）
                string text = line.TrimStart('-', '·', '*', ' ');
                if (text.Length == 0) continue;

                List<string> pool;
                if (_pools.TryGetValue(current, out pool) && pool != null)
                    pool.Add(text);
            }
        }

        /// <summary>首次运行且文件不存在时，把内置默认文案写成可编辑的模板文件。</summary>
        private static void WriteTemplate(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));

                var lines = new List<string>
                {
                    VersionTag + TemplateVersion,
                    "#",
                    "# MeritMod 战功横幅文案库（玩家可自由修改，改完重启游戏生效）",
                    "#",
                    "# 格式：",
                    "#   [分类] 单独一行，下面是这个分类的文案，每行一条。",
                    "#   同一分类写多条 = 每场随机抽一条（还能避开原生按文本去重）。",
                    "#   行首 # 是注释，空行忽略。",
                    "#",
                    "# 占位符：",
                    "#   {name}  = 士兵：职位/「名字」（兵种名）；侍从/英雄只有「名字」",
                    "#   {lord}  = 敌将名（只有斩将用得上）",
                    "#   {kills} = 杀敌数（只有陷阵用得上）",
                    "#",
                    "# 分类名是项目既定术语（与结算、履历同一口径），请不要改名。",
                    "# 风格：中世纪战场（甲胄、长枪、军旗、云梯、箭雨），不要写成中式古风。",
                    "",
                };

                foreach (KeyValuePair<string, string[]> kv in Defaults)
                {
                    lines.Add("[" + kv.Key + "]");
                    foreach (string t in kv.Value) lines.Add(t);
                    lines.Add("");
                }

                lines.Add("# 想加自己的写法就照上面的格式往下加，例如：");
                lines.Add("# [陷阵]");
                lines.Add("# {name}顶着盾墙一路捅穿敌阵，{kills}人倒在长枪之下！");

                File.WriteAllLines(path, lines, new UTF8Encoding(true));
                // ⚠️ 永久级（双写 rgl）：玩家/作者查"文件到底在哪"就是靠这一行
                MeritDebug.LogPermanent("战功横幅文案库", string.Format(
                    "已生成 banners.txt 模板：{0}（玩家可编辑，改完重启游戏生效）", path));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("生成战功横幅文案库模板失败（改用内置默认）", ex);
            }
        }

        /// <summary>强制重读文件（供后续 MCM「重新载入」按钮使用；当前无调用点）。</summary>
        internal static void Reload()
        {
            _loaded = false;
            _pools.Clear();
        }
    }
}
