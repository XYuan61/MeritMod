using System;
using System.Collections.Generic;
using MCM.Abstractions.Attributes;
using MCM.Abstractions.Attributes.v2;
using MCM.Abstractions.Base.Global;
using MCM.Common;
using MeritMod.Core;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// MeritMod 全局设置
    /// 参考SmithMod的MCM设置格式
    /// </summary>
    public sealed class MeritModSettings : AttributeGlobalSettings<MeritModSettings>
    {
        public override string Id => "MeritMod_GlobalSettings";
        public override string DisplayName => "W-MeritMod 功勋晋升";
        public override string FolderName => "MeritMod";
        public override string FormatType => "json";

        public MeritModSettings()
        {
            ExportNameLibrary = () =>
            {
                string result = NameLibrary.ManualExport();
                InformationManager.DisplayMessage(new InformationMessage(result));
            };

            // 【打开名字库文件夹】（维护者：「没找到文件夹内的修改位置」）
            //   一个按钮同时打开姓名库（custom.txt）与战功横幅库（banners.txt）所在的 names 目录。
            //   ⚠️ 路径含空格（Mount and Blade II Bannerlord）⇒ explorer 的参数**必须带引号**。
            //   ⚠️ 这里只负责"打开"，不创建/不修改文件（横幅库由 MeritBannerLibrary 在加载期生成）。
            OpenNamesFolder = () =>
            {
                string dir = MeritPaths.NamesDir;
                try
                {
                    if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "\"" + dir + "\"",
                        UseShellExecute = true
                    });
                    InformationManager.DisplayMessage(new InformationMessage("已打开名字库文件夹：" + dir));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "打开文件夹失败：" + ex.Message + "　路径：" + dir));
                    MeritModSubModule.LogError("打开名字库文件夹失败", ex);
                }
            };

            RunValhallaSelfTest = () =>
            {
                string result = MeritMod.Core.ValhallaSnapshotService.RunSelfTest();
                InformationManager.DisplayMessage(new InformationMessage(result));
            };

            RestoreValhallaFromSave = () =>
            {
                try
                {
                    int added = MeritMod.Core.ValhallaManager.RestoreFromInnerBackup();
                    InformationManager.DisplayMessage(new InformationMessage(added > 0
                        ? string.Format("已从当前存档的内嵌备份补入 {0} 位英灵（名录共 {1} 位）",
                            added, MeritMod.Core.ValhallaManager.Heroes.Count)
                        : "当前存档的内嵌备份里没有可补入的英灵（详见运行日志）"));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("恢复英灵名录失败：" + ex.Message));
                }
            };

            RunValhallaCoverageAudit = () =>
            {
                try
                {
                    string result = MeritMod.Core.ValhallaSnapshotService.RunCoverageAudit();
                    InformationManager.DisplayMessage(new InformationMessage(result));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("英灵体检失败：" + ex.Message));
                }
            };

            // 荣军院残留名字自愈：只清「有 CustomName 却查不到荣军院记录」的自家村庄
            PurgeOrphanHallNames = () =>
            {
                try
                {
                    int n = MeritHallManager.PurgeOrphanCustomNames();
                    InformationManager.DisplayMessage(new InformationMessage(n > 0
                        ? string.Format("已清理 {0} 座村庄的残留荣军院名字（详见运行日志）", n)
                        : "没有发现残留的荣军院名字，无需清理"));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("清理残留名字失败：" + ex.Message));
                }
            };

            // 测试按钮（ 维护者要求）：处死当前国王 ⇒ 原生**自己会发起选王**
            //   实证：`KillCharacterAction.cs:82` —— victim.Clan.Kingdom.AddDecision(new KingSelectionKingdomDecision(...))
            //   用法：验收「附庸家族不参与选王候选」时，点一下就能稳定触发一次选王。
            KillCurrentKingForTest = () =>
            {
                try
                {
                    var kingdom = TaleWorlds.CampaignSystem.Clan.PlayerClan != null
                        ? TaleWorlds.CampaignSystem.Clan.PlayerClan.Kingdom : null;
                    if (kingdom == null)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("你不在任何王国里 ⇒ 没有国王可杀"));
                        return;
                    }
                    TaleWorlds.CampaignSystem.Hero king = kingdom.Leader;
                    if (king == null)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("这个王国现在没有国王（可能正在选王）"));
                        return;
                    }
                    if (king == TaleWorlds.CampaignSystem.Hero.MainHero)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("你自己就是这个王国的国王 ⇒ 本按钮不杀玩家自己"));
                        return;
                    }

                    string kingName = king.Name != null ? king.Name.ToString() : king.StringId;
                    string kingdomName = kingdom.Name != null ? kingdom.Name.ToString() : kingdom.StringId;
                    MeritMod.MeritModSubModule.LogInfo(string.Format(
                        "[测试] 处死国王：{0}（王国 {1}）⇒ 原生应自动发起选王（看候选里有没有附庸家族）", kingName, kingdomName));
                    TaleWorlds.CampaignSystem.Actions.KillCharacterAction.ApplyByOldAge(king, true);
                    InformationManager.DisplayMessage(new InformationMessage(string.Format(
                        "已处死国王 {0}（{1}）⇒ 稍等片刻会弹出选王通知，看候选里有没有你的附庸家族", kingName, kingdomName)));
                }
                catch (Exception ex)
                {
                    MeritMod.MeritModSubModule.LogError("测试：处死国王异常", ex);
                }
            };
            // 战斗职位（P2）测试按钮：给主队在役老兵随机任命 / 清空，用于验收头顶标记与加成
            GrantCombatRolesToAllVeterans = () =>
            {
                try
                {
                    int changed = MeritCombatRoleService.GrantRandomToAll();
                    InformationManager.DisplayMessage(new InformationMessage(changed > 0
                        ? string.Format("已给 {0} 名老兵随机授衔（在役共 {1} 名有衔）—— 进战斗按住 Alt 看头顶标记",
                            changed, MeritCombatRoleService.CountTitledActive())
                        : "没有可授衔的老兵（需在玩家主队里、在役且未晋升）"));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("授衔测试失败：" + ex.Message));
                }
            };

            ClearAllCombatRoles = () =>
            {
                try
                {
                    int changed = MeritCombatRoleService.ClearAll();
                    InformationManager.DisplayMessage(new InformationMessage(changed > 0
                        ? string.Format("已清除 {0} 条战斗职位", changed)
                        : "当前没有任何战斗职位需要清除"));
                }
                catch (Exception ex)
                {
                    InformationManager.DisplayMessage(new InformationMessage("清除战斗职位失败：" + ex.Message));
                }
            };

            // 【开发者测试 · 生育】取第一对"已婚的侍从夫妻"调原生 DeliverOffSpring（不是玩家夫妻）。
            // ⚠️ 只做"原生按钮"：不复制原生逻辑；生育修复本身常开，这里只用于手工触发一次原生分娩。
            _testChildbirthButton = () =>
            {
                try
                {
                    if (TaleWorlds.CampaignSystem.Campaign.Current == null)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("测试分娩：只在战役里可用"));
                        return;
                    }

                    TaleWorlds.CampaignSystem.Hero squireHero = null;
                    TaleWorlds.CampaignSystem.Hero spouseHero = null;
                    if (MeritMod.Core.SquireManager.Squires != null)
                    {
                        for (int i = 0; i < MeritMod.Core.SquireManager.Squires.Count; i++)
                        {
                            MeritMod.Core.SquireInfo info = MeritMod.Core.SquireManager.Squires[i];
                            TaleWorlds.CampaignSystem.Hero h = info != null ? info.GetHero() : null;
                            if (h == null || !h.IsAlive || h.IsChild) continue;

                            TaleWorlds.CampaignSystem.Hero sp = h.Spouse;
                            if (sp == null || !sp.IsAlive || sp.IsChild) continue;
                            if (h.IsFemale == sp.IsFemale) continue;

                            squireHero = h;
                            spouseHero = sp;
                            break;
                        }
                    }

                    if (squireHero == null || spouseHero == null)
                    {
                        InformationManager.DisplayMessage(new InformationMessage("测试分娩：没有已婚的侍从夫妻"));
                        return;
                    }

                    TaleWorlds.CampaignSystem.Hero mother = squireHero.IsFemale ? squireHero : spouseHero;
                    TaleWorlds.CampaignSystem.Hero father = squireHero.IsFemale ? spouseHero : squireHero;
                    TaleWorlds.CampaignSystem.HeroCreator.DeliverOffSpring(
                        mother, father, TaleWorlds.Core.MBRandom.RandomFloat <= 0.5f);

                    string squireName = squireHero.Name != null ? squireHero.Name.ToString() : squireHero.StringId;
                    string spouseName = spouseHero.Name != null ? spouseHero.Name.ToString() : spouseHero.StringId;
                    MeritModSubModule.LogInfo(string.Format(
                        "测试分娩（侍从夫妻）：侍从={0}｜配偶={1}｜母={2}｜父={3}｜调用原生 DeliverOffSpring",
                        squireName, spouseName, mother.StringId, father.StringId));
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("测试分娩异常", ex);
                    InformationManager.DisplayMessage(new InformationMessage("测试分娩异常：" + ex.Message));
                }
            };
        }

        // ── 晋升设置 ──

        // 旧「每1战功给X点自由熟练度 / 每X战功给1属性点 / 每X战功给1专精点」三个 MCM 设置
        // 已随亲兵系统（0.7.0）停用，并按维护者要求删除。
        // 亲兵晋升改为按 8 项技能自动折算属性/专精点；旧 JSON 键由 MCM 忽略并在下次保存时清掉。

        // ── 制式亲兵团（0.7.0）──
        [SettingPropertyInteger(
            "亲兵上限比例（%）",
            5,
            60,
            RequireRestart = false,
            HintText = "亲兵数量上限 = 玩家部队成员容量上限 × 该百分比，默认 30（范围 5~60）")]
        [SettingPropertyGroup("基础功能/制式亲兵团")]
        public int RetainerCapPercent { get; set; } = 30;

        [SettingPropertyFloatingInteger(
            "亲兵熟练度成长倍率",
            0.2f,
            5.0f,
            "0.00",
            RequireRestart = false,
            HintText = "亲兵实战/坐镇/行路获得的技能经验统一乘此倍率；默认 1.00（1 = 原速，2 = 双倍）")]
        [SettingPropertyGroup("基础功能/制式亲兵团")]
        public float RetainerGrowthMultiplier { get; set; } = 1f;

        [SettingPropertyFloatingInteger(
            "亲兵编入费用倍率",
            0f,
            1f,
            "0.00",
            RequireRestart = false,
            HintText = "亲兵编入买断费用 = 原兵种全身装备默认价值合计 × 此倍率；默认 0.80（0~1，0=免费，1=原价）")]
        [SettingPropertyGroup("基础功能/制式亲兵团")]
        public float RetainerEnlistCostMultiplier { get; set; } = 0.80f;

        // ⭐  维护者要求（需求3）：**侍从等阶门槛做成滑块**。
        //    ⚠️ 这三项是"个人爵位档"的唯一阈值（威名爵位 1/2/3 档），
        //       同时 3 级那个还是**分封骑士领的门槛**（VassalClanService.RequiredMerit）。
        //    ⚠️ 改大 ⇒ 已攒够战功的侍从会**立刻降级**（战功数字不变、等级实时重算）。
        [SettingPropertyInteger(
            "侍从1级所需战功",
            100,
            50000,
            RequireRestart = false,
            HintText = "侍从达到1级（见习侍从）所需的累计战功，默认1000；低于下限时按100算")]
        [SettingPropertyGroup("基础功能/晋升设置/侍从等级")]
        public int SquireRank1Merit { get; set; } = 1000;

        [SettingPropertyInteger(
            "侍从2级所需战功",
            100,
            50000,
            RequireRestart = false,
            HintText = "侍从达到2级（熟练侍从）所需的累计战功，默认3000；不高于1级门槛时按1级+1算")]
        [SettingPropertyGroup("基础功能/晋升设置/侍从等级")]
        public int SquireRank2Merit { get; set; } = 3000;

        [SettingPropertyInteger(
            "侍从3级所需战功",
            100,
            50000,
            RequireRestart = false,
            HintText = "侍从达到3级（见习骑士）所需的累计战功，默认10000；同时是分封骑士领的门槛，不高于2级门槛时按2级+1算")]
        [SettingPropertyGroup("基础功能/晋升设置/侍从等级")]
        public int SquireRank3Merit { get; set; } = 10000;

        // ⭐ （计划书 T1）：侍从等阶 3 档 → **5 档**（维护者定案曲线 1000/3000/10000/20000/30000）
        //    ⚠️ 3 级门槛（10000）同时是**分封骑士领的门槛**（`VassalClanService.RequiredMerit` 直接取它）⇒ 前 3 档刻意不动。
        [SettingPropertyInteger(
            "侍从4级所需战功",
            100,
            100000,
            RequireRestart = false,
            HintText = "侍从达到4级（熟练骑士）所需的累计战功，默认20000；不高于3级门槛时按3级+1算")]
        [SettingPropertyGroup("基础功能/晋升设置/侍从等级")]
        public int SquireRank4Merit { get; set; } = 20000;

        [SettingPropertyInteger(
            "侍从5级所需战功",
            100,
            100000,
            RequireRestart = false,
            HintText = "侍从达到5级（传奇骑士）所需的累计战功，默认30000；不高于4级门槛时按4级+1算。5级为满级，不再升阶")]
        [SettingPropertyGroup("基础功能/晋升设置/侍从等级")]
        public int SquireRank5Merit { get; set; } = 30000;

        // ⭐  新增：骑士领分封（附庸家族）的**验收调试开关**
        //    ⚠️ 正式门槛很高（见习骑士 = 10000 个人战功 + 关系 50 + 8000 金币 + 玩家得有领地），
        //    开发期几乎不可能自然满足 ⇒ 给一个开关把前置检查放宽，方便验收；默认关闭。
        //    ⚠️⚠️  订正：**领地归属不在放宽范围内**（维护者反馈后 `GetAvailableVillages` 已改成强制要求）
        //      ⇒ 本 HintText 原来写着"不检查…领地归属"是**过时且误导**的（攻略 / 玩家都会照着它理解，本轮子代理核对时抓出来）。
        [SettingPropertyBool(
            "分封调试：忽略条件（调试用）",
            RequireRestart = false,
            HintText = "开启后：骑士领分封不检查战功/关系/金币（⚠️ 领地归属照旧要求：只能选你自己家族的城镇/城堡下属的村庄；且该村不能已有骑士领、也不能是荣军院），用于快速验收。默认关闭，正式游玩请勿开启")]
        [SettingPropertyGroup("村庄扩展/骑士领/测试")]
        public bool VassalEnfeoffDebug { get; set; } = false;

        // ⭐  新增：附庸家族 —— 骑士领 1 级实质与收入（MVP 第二步）
        [SettingPropertyBool(
            "附庸家族功能总开关",
            RequireRestart = false,
            HintText = "关闭后骑士领不再每日结算收入（酒馆与村庄税收分成都不入账），已有的家族与骑士领记录照旧保留。默认开启")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public bool VassalSystemEnabled { get; set; } = true;

        // ⭐  维护者要求：给「AI 诞生附属家族」一个**独立开关**。
        //   ⚠️ 在此之前它**没有自己的闸**：只被包在 `MeritCampaignBehavior.OnDailyTick` 的
        //     `if (VassalSystemOn)` 块里 ⇒ 想「骑士领照常结算收入、世界里不再长新家族」**做不到**。
        //   ⚠️ 默认**开启** = 与旧行为逐字一致（老 JSON 里没有这个键 ⇒ MCM 会取代码默认值 true）。
        //   ⚠️ 关闭**只停「新建」**：已生成的 AI 家族、成员、名额盘点全部保留，绝不删除、不改名。
        //   ⚠️ 属性名 = MCM 的 JSON 键 ⇒ 定了就别改（改名会让老玩家的开关静默退回默认值）。
        [SettingPropertyBool(
            "AI 领主生成附属家族",
            RequireRestart = false,
            HintText = "开启后，家族等级 5/6 的 AI 领主会按各自名额、每天最多 1 家地自然长出侍从附属家族。关闭后不再生成新的，已经生成的家族与成员保留。默认开启")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public bool AiVassalSpawnEnabled { get; set; } = true;

        // ⭐ 维护者定：侍从受封建家族时，是否像原版同伴分封一样生成 2 名同族 NPC。
        //   ⚠️ 默认开启；只影响玩家侍从走 `VassalClanService.CreateVassalClan` 建的家族，
        //      AI 领主的侍从附属家族（`MeritAiVassalService` 自己生成 4 口之家）不受此开关影响。
        //   ⚠️ 属性名 = MCM 的 JSON 键 ⇒ 定了就别改。
        [SettingPropertyBool(
            "侍从建家族生成家人 NPC",
            RequireRestart = false,
            HintText = "开启后：侍从受封建家族时像原版同伴分封一样生成 2 名同族 NPC（随机领主模板/年龄/技能，入新家族并住进封地，与玩家及彼此关系 +5~10）；关闭后只建家族不生成。默认开启")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public bool VassalClanFamilySpawnEnabled { get; set; } = true;

        // ⭐  维护者要求：信鸽功能总开关。
        //   ⚠️ 关闭后：百科人物页的「派遣信鸽」按钮**隐藏**、不再派新信。
        //      **已经派出的信鸽照常回信** —— 邮资已付，不能吞（维护者定的是这一种）。
        //   ⚠️ 属性名 = MCM 的 JSON 键 ⇒ 定了就别改（改名会让老玩家的开关静默退回默认值）。
        [SettingPropertyBool(
            "信鸽功能总开关",
            RequireRestart = false,
            HintText = "关闭后百科人物页不再显示「派遣信鸽」按钮、也不能派新信。已经派出的信鸽照常回信（邮资已付）。默认开启")]
        [SettingPropertyGroup("百科/信鸽")]
        public bool PigeonSystemEnabled { get; set; } = true;

        // ⭐  维护者要求：**立即送达**开关。
        //   ⚠️ 默认**关**（= 保持「路上走 1~2 天」的原始设计）。打开后：付款 ⇒ 当场弹确认 ⇒ 直接开会话，不等天数。
        //   ⚠️ 与总开关独立：总开关关掉时整个功能都不派信，这个开关也就无所谓了。
        [SettingPropertyBool(
            "信鸽立即送达（不等天数）",
            RequireRestart = false,
            HintText = "关闭（默认）：信鸽路上走 1~2 天，到点才回信。开启：付款后立刻弹出确认，确认即开对话，不再等待。")]
        [SettingPropertyGroup("百科/信鸽")]
        public bool PigeonInstantDeliveryEnabled { get; set; } = false;

        [SettingPropertyButton(
            "测试：杀死当前国王（触发选王）",
            RequireRestart = false,
            HintText = "把玩家所在王国的国王直接处死（走原生 ApplyByOldAge），用于验收「附庸家族不占选王候选」。结果同时打在屏幕与运行日志上；你自己是国王时不会执行")]
        [SettingPropertyGroup("村庄扩展/骑士领/测试")]
        public Action KillCurrentKingForTest { get; set; }

        [SettingPropertyFloatingInteger(
            "骑士领酒馆收入系数", 0f, 2f, "0.00",
            RequireRestart = false,
            HintText = "骑士领小酒馆日收入 = 该村户数 × 此系数（0.50 = 荣军院酒馆的一半）。默认0.50；设为0则没有酒馆收入")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public float VassalTavernIncomeRatio { get; set; } = 0.5f;

        [SettingPropertyInteger(
            "村庄税收估算基数（第纳尔/户）", 0, 10, "0",
            RequireRestart = false,
            HintText = "用于估算该村一天的税收总量：户数 × 此基数。附庸再按下一项的比例分走一部分。默认2；设为0则没有税收分成")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public int VassalTaxBasePerHearth { get; set; } = 2;

        [SettingPropertyFloatingInteger(
            "村庄税收分成比例", 0f, 1f, "0.00",
            RequireRestart = false,
            HintText = "附庸从估算出的村庄税收里分走的比例，默认0.20（即20%）。设为0则没有税收分成")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public float VassalTaxShareRatio { get; set; } = 0.2f;

        // ⭐  维护者要求：解除两处战功门槛（带队 1000 / 受封 10000）
        [SettingPropertyBool(
            "解除战功限制",
            RequireRestart = false,
            HintText = "开启后：侍从战功不足 1000 也能带队；战功不足 10000 也能受封建骑士领。默认关闭")]
        [SettingPropertyGroup("村庄扩展/骑士领")]
        public bool VassalIgnoreMeritLimits { get; set; } = false;

        // ⭐⭐ （计划书 T2 · 维护者授权「全删 4 个」）：**家族等级 4 个战功滑块已删除**。
        //    原因：家族等级改成「**跟随始祖军衔 − 2**」（范围 1~3，见 `VassalFamilyRankService`）⇒
        //    家族战功不再参与等级判定；侍从军衔那边已有 5 个滑块，家族这边再留一套门槛只会两处打架。
        //    ⚠️ 删项 = 动维护者配置资产，本次经维护者明确授权；旧 JSON 里的 4 个键**会被 MCM 静默忽略**，
        //       下次保存时自动清掉（不报错、不影响其它设置）。
        //    ⚠️ 旧五档名（村贵族家/骑士家/男爵家/伯爵家/公爵家）随之退役 ⇒ 现为 村贵族 / 男爵 / 子爵。
        //    净项数：53 →（T1 +2）55 →（T2 −4）**51 项 / 22 组**（组「附庸家族」从 9 项降到 5 项）。

        // ── 战斗统计设置 ──
        // ⭐⭐ （0.6.0 · 真实记账 · 维护者明确授权「直接删掉两个键」）：
        //    「真实击杀分配（`UseRealisticDistribution`）」与「经典抢功模式（`UseClassicDistribution`）」**已删除**。
        //    为什么：击杀归属改成**逐人真实记账**（`BattleLedger` + 绑定到具体档案的击杀者）⇒
        //      · 真实模式原来那套"同兵种随机撒"降级成**余量兜底**（坐镇/未绑定时的估算），不再是"一种可选的分配哲学"；
        //      · 经典模式（少数最强者吃全部）**整体退场** ⇒ `_废弃功能\05_两套击杀分配_已作废.cs`。
        //    ⚠️ 旧 JSON 里的这两键会变成**孤儿键**（MCM 只按现存属性名读 ⇒ 静默忽略，无害、不清理、不迁移）。
        //    ⚠️ 净项数：53 → **51 项 / 22 组**（Bool 17→15；组「基础功能/战斗统计/击杀分配」整个消失，23→22 组）。
        //    另见：`内部资料\功能树梳理与真实记账_构思.md` §6.2。

        // ── 战功权重（ 战功重构）──
        // ⚠️⚠️ 改这里的数值会**立刻重算全部历史档案**：`MeritScore` 是实时计算属性、不落盘
        //   ⇒ 老兵分栏线（≥1000）、侍从等阶（1000/3000/10000）、晋升自由点数都会跟着变。
        // ⚠️ MCM 的 JSON 里**已有的键值会覆盖新默认值**：新装的玩家吃到下面这些默认值，
        //   把旧版 JSON 留下来的玩家仍用他旧档里的值（想重置就删 Configs\MeritMod\MeritMod_GlobalSettings.json）。

        [SettingPropertyInteger(
            "服役战功权重（每天）",
            0,
            100,
            RequireRestart = false,
            HintText = "每服役 1 天给多少战功。默认 5（骑砍一年 84 天，按 365 天口径折算 ≈×4.35）。改它会让所有历史档案的战功立刻重算")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightServiceDay { get; set; } = 5;

        [SettingPropertyInteger(
            "参战战功权重（每场）",
            0,
            100,
            RequireRestart = false,
            HintText = "每参加 1 场战斗给多少战功（有没有击杀都算）。默认 5")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightBattle { get; set; } = 5;

        [SettingPropertyInteger(
            "斩将战功（每次）",
            0,
            100,
            RequireRestart = false,
            HintText = "阵斩敌方英雄（领主/族长等）每次给多少战功。默认 10")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightLordKill { get; set; } = 10;

        [SettingPropertyInteger(
            "先登战功（每次）",
            0,
            100,
            RequireRestart = false,
            HintText = "攻城战里我方第一个攻进城内的普通兵记一次先登。默认 15，一场最多 1 人")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightFirstOverWall { get; set; } = 15;

        [SettingPropertyInteger(
            "陷阵战功（每次）",
            0,
            100,
            RequireRestart = false,
            HintText = "一名士兵单场个人击杀达到下面那个阈值即记一次陷阵。默认 15，一场战斗可多人获得")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightBreakFormation { get; set; } = 15;

        [SettingPropertyInteger(
            "夺旗战功（每次）",
            0,
            100,
            RequireRestart = false,
            HintText = "阵斩敌方掌旗官（扛军旗的兵）每次给多少战功。默认 10，英雄不扛旗")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritWeightCaptureBanner { get; set; } = 10;

        [SettingPropertyInteger(
            "陷阵击杀阈值（单场）",
            1,
            100,
            RequireRestart = false,
            HintText = "一名士兵在一场战斗里个人击杀达到这个数就记一次陷阵。默认 10（调低更容易拿到）")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public int MeritBreakFormationKillThreshold { get; set; } = 10;

        [SettingPropertyFloatingInteger(
            "全局战功倍率",
            0.5f,
            3.0f,
            "0.00",
            RequireRestart = false,
            HintText = "最后再乘一遍的总倍率，用来整体调整战功获取速度（默认 1.00）。改它会让所有档案的战功立刻重算")]
        [SettingPropertyGroup("基础功能/战斗统计/战功权重")]
        public float MeritGlobalMultiplier { get; set; } = 1f;

        // ── 作弊功能──

        private bool _enableHideout = false;

        [SettingPropertyBool(
            "启用藏兵洞（作弊）",
            RequireRestart = false,
            HintText = "开启后在地图上按 Alt+P 打开藏兵洞：一个不分位置、容量无限的兵员仓库，可任意存取士兵，且接入侍从士兵功勋档案。默认关闭")]
        [SettingPropertyGroup("基础功能/开发者选项/作弊")]
        public bool EnableHideout
        {
            get => _enableHideout;
            set
            {
                if (_enableHideout == value) return;
                _enableHideout = value;
                OnPropertyChanged(nameof(EnableHideout));
            }
        }

        // ── 界面显示──

        /// <summary>
        /// 战功横幅通知总开关（ 晚·九 维护者要求加）。
        /// 关闭后：斩将 / 夺旗 / 先登 / 陷阵 / 救回 / 战场喊话 **一律不再弹横幅**（它们共用同一条原生队列 `Fire`）。
        /// ⚠️ **只是不弹**：战功记账、履历、面板数字照常（与"超上限跳过"同一语义）。
        /// </summary>
        [SettingPropertyBool(
            "战功横幅通知",
            RequireRestart = false,
            HintText = "关闭后战斗中不再弹出战功横幅（斩将/夺旗/先登/陷阵/救回/战场喊话全部静默）。战功与履历照常记账，只是不弹窗。默认开启。")]
        [SettingPropertyGroup("基础功能/界面显示")]
        public bool BattleBannerEnabled { get; set; } = true;

        // ═══════ 功能总开关的**统一读取口**（设置对象取不到时一律按「开启」处理）═══════

        /// <summary>战功横幅通知开关（关闭 = 不弹横幅，记账照常）。取不到设置时按**开启**处理。</summary>
        public static bool BattleBannerOn
        {
            get { MeritModSettings s = Instance; return s == null || s.BattleBannerEnabled; }
        }


        /// <summary>荣军院功能总开关。关闭 ⇒ 荣军院每日产出/驻军维护/练兵/巡逻队/护民队/村民移速/菜单入口全部停用。</summary>
        public static bool HallSystemOn
        {
            get { MeritModSettings s = Instance; return s == null || s.MeritHallSystemEnabled; }
        }

        /// <summary>侍从带队功能总开关。关闭 ⇒ 侍从不再独立带队（不跟随、不接管AI、不募兵不劫掠、不发军饷）。</summary>
        public static bool SquireSystemOn
        {
            get { MeritModSettings s = Instance; return s == null || s.SquirePartySystemEnabled; }
        }

        /// <summary>
        /// 侍从部队入军团档位：0 = 不加入 / 1 = 玩家可以拉 / 2 = 全部领主可以拉。
        /// ⚠️ 取不到设置对象时按 **1（玩家可以拉）** 处理 —— 跟随默认值：私兵只允许玩家自己的军团拉，AI 仍拉不进去。
        /// ⚠️ 这是唯一读取口（业务代码别直接摸 `Instance.SquireArmyJoinMode`），与项目其它总开关同款。
        /// </summary>
        public static int SquireArmyJoinModeIndex
        {
            get
            {
                MeritModSettings s = Instance;
                if (s == null || s.SquireArmyJoinMode == null) return 1;
                int i = s.SquireArmyJoinMode.SelectedIndex;
                return (i >= 0 && i <= 2) ? i : 1;
            }
        }

        /// <summary>
        /// 信鸽功能总开关（唯一读取口 —— 业务代码别直接摸 `Instance`）。
        /// 关闭 ⇒ 百科人物页按钮隐藏、不再派信；**已派出的照常回信**（邮资已付，不吞）。
        /// ⚠️ 取不到设置对象时按**开启**处理，与其它总开关一致。
        /// </summary>
        public static bool PigeonSystemOn
        {
            get { MeritModSettings s = Instance; return s == null || s.PigeonSystemEnabled; }
        }

        /// <summary>
        /// 信鸽**立即送达**开关（唯一读取口）。默认**关**（保持「路上走 1~2 天」）。
        /// 打开 ⇒ 付款后当场弹确认，不再等天数。
        /// ⚠️ 取不到设置对象时按**关**处理 —— 与它的代码默认值一致（默认走延时）。
        /// </summary>
        public static bool PigeonInstantOn
        {
            get { MeritModSettings s = Instance; return s != null && s.PigeonInstantDeliveryEnabled; }
        }

        /// <summary>附庸家族功能总开关。关闭 ⇒ 骑士领不再每日结算收入（家族与骑士领记录照旧保留）。</summary>
        public static bool VassalSystemOn
        {
            get { MeritModSettings s = Instance; return s == null || s.VassalSystemEnabled; }
        }

        /// <summary>
        /// AI 领主**诞生**侍从附属家族的开关（ 新增，唯一读取口 —— 业务代码别直接摸 `Instance`）。
        /// ⚠️ 与 `VassalSystemOn` **互相独立**：总开关关掉时整块（含 AI 生成）都不跑；
        ///   本开关关掉只停「新建家族」，骑士领日结算照跑。
        /// ⚠️ 取不到设置对象时按**开启**处理 —— 与其它总开关一致（默认值就是"照旧生成"，
        ///   取不到设置时不该把世界上的家族生成悄悄掐掉）。
        /// </summary>
        public static bool AiVassalSpawnOn
        {
            get { MeritModSettings s = Instance; return s == null || s.AiVassalSpawnEnabled; }
        }

        /// <summary>侍从建家族时是否像原版同伴一样生成 2 名同族 NPC（默认开启；唯一读取口）。</summary>
        public static bool VassalClanFamilySpawnOn
        {
            get { MeritModSettings s = Instance; return s == null || s.VassalClanFamilySpawnEnabled; }
        }

        /// <summary>解除战功限制（带队 1000 / 受封 10000 两处门槛）—— 取不到设置时按**关闭**处理（保守）</summary>
        public static bool VassalIgnoreMeritLimitsOn
        {
            get { MeritModSettings s = Instance; return s != null && s.VassalIgnoreMeritLimits; }
        }

        // ⭐⭐  维护者要求（需求3）：**侍从等级 / 家族等级所需的战功全部做成滑块**。
        //    ⚠️ 唯一读取口在这里（业务代码别直接摸 Instance，否则钳制会被绕过）。
        //    ⚠️ **单调钳制**：1级 < 2级 < 3级、2级 < 3级 < 4级 < 5级 —— 玩家把低档调得比高档还高时，
        //       按"上一级 + 1"兜底。不钳制的话 `GetRankByMerit`（从高到低判）会出现
        //       "战功够 2 级、却因为 1 级门槛更高而显示 1 级"的倒挂账。
        //    ⚠️ 设置对象取不到时用与 MCM 默认值相同的常量（绝不给 0，否则全员立刻满级）。
        private static int ClampRankThreshold(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        /// <summary>侍从1级（见习侍从）门槛，默认 1000</summary>
        public static int SquireRank1MeritOn
        {
            get
            {
                MeritModSettings s = Instance;
                return ClampRankThreshold(s == null ? 1000 : s.SquireRank1Merit, 100, 50000);
            }
        }

        /// <summary>侍从2级（熟练侍从）门槛，默认 3000；自动 ≥ 1级门槛 + 1</summary>
        public static int SquireRank2MeritOn
        {
            get
            {
                MeritModSettings s = Instance;
                int v = ClampRankThreshold(s == null ? 3000 : s.SquireRank2Merit, 100, 50000);
                int prev = SquireRank1MeritOn;
                return v > prev ? v : prev + 1;
            }
        }

        /// <summary>侍从3级（见习骑士）门槛，默认 10000；自动 ≥ 2级门槛 + 1。
        /// ⚠️ 它同时是**分封骑士领的门槛**（`VassalClanService.RequiredMerit` 直接取这个值）。</summary>
        public static int SquireRank3MeritOn
        {
            get
            {
                MeritModSettings s = Instance;
                int v = ClampRankThreshold(s == null ? 10000 : s.SquireRank3Merit, 100, 50000);
                int prev = SquireRank2MeritOn;
                return v > prev ? v : prev + 1;
            }
        }

        /// <summary>侍从4级（熟练骑士）门槛，默认 20000；自动 ≥ 3级门槛 + 1。
        /// ⚠️ 上界给 100000（不是 50000）：维护者随时可能在 MCM 里把 5 级往上调，别把余量写死。</summary>
        public static int SquireRank4MeritOn
        {
            get
            {
                MeritModSettings s = Instance;
                int v = ClampRankThreshold(s == null ? 20000 : s.SquireRank4Merit, 100, 100000);
                int prev = SquireRank3MeritOn;
                return v > prev ? v : prev + 1;
            }
        }

        /// <summary>侍从5级（传奇骑士）门槛，默认 30000；自动 ≥ 4级门槛 + 1。5 级为**满级**。</summary>
        public static int SquireRank5MeritOn
        {
            get
            {
                MeritModSettings s = Instance;
                int v = ClampRankThreshold(s == null ? 30000 : s.SquireRank5Merit, 100, 100000);
                int prev = SquireRank4MeritOn;
                return v > prev ? v : prev + 1;
            }
        }

        // ⚠️ **（T2）删除**：`VassalFamilyRank2~5MeritOn` 四个家族战功读取口已随 MCM 项一起移除。
        //    家族等级现由「始祖军衔 − 2」派生（`VassalFamilyRankService.GetRankForVassal`），不再有战功门槛。

        // ⚠️ 下面三个是**骑士领收入的读取口**（唯一出口，别在业务代码里直接摸 Instance）：
        //    设置对象取不到时一律用与 MCM 默认值相同的常量，绝不给 0（否则会"莫名没有收入"）。

        /// <summary>骑士领酒馆收入系数（户数 × 此值），默认 0.5</summary>
        public static float VassalEstateTavernRatio
        {
            get { MeritModSettings s = Instance; return s == null ? 0.5f : s.VassalTavernIncomeRatio; }
        }

        /// <summary>村庄税收估算基数（第纳尔/户），默认 2</summary>
        public static int VassalEstateTaxBasePerHearth
        {
            get { MeritModSettings s = Instance; return s == null ? 2 : s.VassalTaxBasePerHearth; }
        }

        /// <summary>村庄税收分成比例，默认 0.2</summary>
        public static float VassalEstateTaxShareRatio
        {
            get { MeritModSettings s = Instance; return s == null ? 0.2f : s.VassalTaxShareRatio; }
        }

        // ── 侍从带队功能 ──

        [SettingPropertyBool(
            "侍从带队功能总开关",
            RequireRestart = false,
            HintText = "关闭后侍从不再跟随与接管AI、不募兵不劫掠、不发军饷。默认开启")]

        [SettingPropertyGroup("侍从带队功能")]
        public bool SquirePartySystemEnabled { get; set; } = true;

        [SettingPropertyBool(
            "向侍从发放日薪",
            RequireRestart = false,
            HintText = "玩家部队中的侍从每日按等级领军饷，默认开启")]
        [SettingPropertyGroup("侍从带队功能")]
        public bool SquireWageEnabled { get; set; } = true;

        [SettingPropertyDropdown(
            "侍从部队加入军团",
            RequireRestart = false,
            HintText = "不加入：侍从是私兵，任何军团（玩家或 AI 领主）都拉不进去；玩家可以拉：只有你当军团长的军团能拉；全部领主可以拉：AI 领主的军团也能拉。默认玩家可以拉")]
        [SettingPropertyGroup("侍从带队功能")]
        public Dropdown<string> SquireArmyJoinMode { get; set; } = new Dropdown<string>(
            new List<string> { "不加入", "玩家可以拉", "全部领主可以拉" }, 1);

        [SettingPropertyFloatingInteger(
            "独立行动速度倍率",
            1.0f, 3.0f, "0.00",
            RequireRestart = false,
            HintText = "侍从执行巡逻/驻守/烧村/待命等独立任务时的速度=玩家速度×此倍率，默认1.20")]
        [SettingPropertyGroup("侍从带队功能/部队移速")]
        public float SquireIndependentSpeedMult { get; set; } = 1.2f;

        // ───────────────── 荣军院 · 巡逻队（模块 H-3）─────────────────

        [SettingPropertyBool(
            "荣军院功能总开关",
            RequireRestart = false,
            HintText = "关闭后荣军院的每日产出、驻军维护、练兵、护民队与菜单入口（含英灵殿）全部停用。默认开启")]

        [SettingPropertyGroup("村庄扩展/荣军院")]
        public bool MeritHallSystemEnabled { get; set; } = true;

        [SettingPropertyBool(
            "村庄内巡逻队表演",
            RequireRestart = false,
            HintText = "关闭后进入荣军院村庄时不再生成「贵族头人带 4 人整队行进」的场景小队；不影响巡逻队这支部队本身、也不影响队形/整齐度设置。默认开启")]
        [SettingPropertyGroup("村庄扩展/荣军院/巡逻队")]
        public bool PatrolSceneShowEnabled { get; set; } = true;

        [SettingPropertyInteger(
            "巡逻队队形", 0, 1, "0",
            RequireRestart = false,
            HintText = "0 = 2×2 尾随（队长排头，4 人两排两列跟在后头）；1 = 两前两后（2 人护在队长前侧、2 人在后侧）")]
        [SettingPropertyGroup("村庄扩展/荣军院/巡逻队")]
        public int PatrolFormation { get; set; } = 0;

        [SettingPropertyFloatingInteger(
            "巡逻队整齐度", 0f, 1f, "0.00",
            RequireRestart = false,
            HintText = "0 = 完全一致（队形严丝合缝、步调统一）；1 = 默认差距（位置随机微抖 ±0.3m、各人速度差约 5%，看起来更自然）")]
        [SettingPropertyGroup("村庄扩展/荣军院/巡逻队")]
        public float PatrolTidiness { get; set; } = 1f;

        [SettingPropertyFloatingInteger(
            "遇敌逃离速度倍率",
            1.0f, 4.0f, "0.00",
            RequireRestart = false,
            HintText = "烧村时遭遇压倒性敌军、或独立行动中逃跑时的速度=玩家速度×此倍率，默认1.20")]
        [SettingPropertyGroup("侍从带队功能/部队移速")]
        public float SquireFleeSpeedMult { get; set; } = 1.2f;

        [SettingPropertyFloatingInteger(
            "劫掠回撤兵力比例",
            0.3f, 0.8f, "0.00",
            RequireRestart = false,
            HintText = "烧村中可参战兵员/总兵力低于此值时提前回撤汇报，默认0.50")]
        [SettingPropertyGroup("侍从带队功能/劫掠AI")]
        public float SquireRaidRetreatRatio { get; set; } = 0.5f;

        [SettingPropertyFloatingInteger(
            "自动募兵上限比例",
            0.1f, 1.0f, "0.00",
            RequireRestart = false,
            HintText = "自动募兵招到部队上限×此比例即停，默认0.80")]
        [SettingPropertyGroup("侍从带队功能/自动募兵")]
        public float SquireRecruitTargetRatio { get; set; } = 0.8f;

        // ── 侍从战团设置 ──

        [SettingPropertyInteger(
            "战团容量系数",
            1, 10, "0 倍",
            RequireRestart = false,
            HintText = "战团下属侍从上限 = 队长侍从等级 × 此系数，默认2（5级队长最多带10名下属）")]
        [SettingPropertyGroup("侍从带队功能/侍从战团")]
        public int WarbandCapacityMultiplier { get; set; } = 2;

        [SettingPropertyBool(
            "作弊：按5级队长计算战团容量",
            RequireRestart = false,
            HintText = "开启后所有已任命队长的战团均默认按5级侍从容量（5 × 战团容量系数）计算，默认关闭")]
        [SettingPropertyGroup("侍从带队功能/侍从战团")]
        public bool WarbandCheatMaxRank { get; set; } = false;

        internal static int WarbandCapacityMultiplierVal => Instance != null ? Math.Max(1, Math.Min(10, Instance.WarbandCapacityMultiplier)) : 2;
        internal static bool WarbandCheatMaxRankOn => Instance != null && Instance.WarbandCheatMaxRank;

        // ── 名字库设置 ──

        [SettingPropertyButton(
            "重新导出原生名字库",
            RequireRestart = false,
            HintText = "导出各文化原生名字并合并到custom.txt，玩家自填名字保留")]
        [SettingPropertyGroup("基础功能/名字库/测试")]
        public Action ExportNameLibrary { get; set; }

        [SettingPropertyButton(
            "打开名字库文件夹（姓名库 + 横幅库）",
            RequireRestart = false,
            HintText = "直接打开 Configs\\MeritMod\\names 目录：custom.txt 是姓名库，banners.txt 是战功横幅文案库。两个文件改完都要重启游戏才生效；改坏了直接删掉，游戏会重新生成默认内容")]
        [SettingPropertyGroup("基础功能/名字库/测试")]
        public Action OpenNamesFolder { get; set; }

        // ── 英灵殿（阶段 1 自检）──

        [SettingPropertyButton(
            "英灵殿自检（快照往返）",
            RequireRestart = false,
            HintText = "取一名已晋升侍从做快照捕获+JSON往返+逐字段比对，结果打在运行日志与屏幕消息上；不改动任何英雄，可反复点")]
        [SettingPropertyGroup("基础功能/英灵殿/测试")]
        public Action RunValhallaSelfTest { get; set; }

        [SettingPropertyButton(
            "从当前存档恢复英灵名录",
            RequireRestart = false,
            HintText = "英灵名录是跨存档共用的全局档案（Configs\\MeritMod\\valhalla\\英灵名录.json）；万一该文件被误删或损坏，点这里用当前存档里的内嵌备份把名录补回来")]
        [SettingPropertyGroup("基础功能/英灵殿/测试")]
        public Action RestoreValhallaFromSave { get; set; }

        [SettingPropertyButton(
            "英灵快照体检（字段覆盖审计）",
            RequireRestart = false,
            HintText = "检查英雄快照覆盖了哪些存档字段、还漏了哪些；结果同时显示在屏幕与运行日志中。游戏版本升级后点一下即可发现新字段的缺口")]
        [SettingPropertyGroup("基础功能/英灵殿/测试")]
        public Action RunValhallaCoverageAudit { get; set; }

        // ── 荣军院产出交给村民售卖 ──

        /// <summary>
        /// 每日荣军院产出**交给村民去卖**的百分比；其余进荣军院贮藏处。
        ///
        /// 【这条路怎么走通（ 维护者拍板改回村庄市场，反编译已核实）】
        ///   按比例把产出直接写进 `Settlement.ItemRoster`（村庄库房）⇒ 原生村民队来拉
        ///   （`VillagerCampaignBehavior`：每游戏小时 15% 掷骰发车，条件 = 库房总件数 ≥ `village.GetWarehouseCapacity()`）
        ///   ⇒ 进城镇按**城里市价**出售 ⇒ 回村时全额进 `村庄.TradeTaxAccumulated`
        ///   ⇒ 由**原生**的村名收入行计入家族收入（约 5 天摊完）。
        ///
        /// ⚠️ 上一轮放弃这条路的真因是**旧实现按容量 90% 封顶**，永远够不到"容量本身"的发车线
        ///   （不是"村民搬得慢"）；现在不设封顶。
        /// ⚠️ 属性名 `MeritHallMarketSharePercent` **保持不变**（改名会丢玩家已存的值）。
        /// </summary>
        [SettingPropertyInteger(
            "荣军院产出交给村民售卖的比例",
            0,
            100,
            RequireRestart = false,
            HintText = "每日荣军院产出按此比例投进村庄库房，由村民队拉到城里自行出售，卖得的钱按原生村庄税收计入家族收入（面板里显示为村名那一行）；其余进贮藏处。0 = 全部进贮藏处（默认）")]
        [SettingPropertyGroup("村庄扩展/荣军院")]
        public int MeritHallMarketSharePercent { get; set; } = 0;

        /// <summary>招募侍女时分配给「下三路」九项技能的总熟练度（ 新增，默认 600）。</summary>
        [SettingPropertyInteger(
            "侍女熟练度总池",
            100,
            2000,
            RequireRestart = false,
            HintText = "荣军院酒馆「招募侍女」时，分配给下三路九项技能（魅力/统御/交易/侦察/战术/流氓/管理/医疗/工程）的总熟练度：九项洗牌后每三项一档、按强 50%/中 30%/弱 20% 随机分配，单项上限 300（默认 600）")]
        [SettingPropertyGroup("村庄扩展/荣军院")]
        public int MeritHallMaidProficiencyPool { get; set; } = 600;

        [SettingPropertyButton(
            "清理残留的荣军院名字（自愈）",
            RequireRestart = false,
            HintText = "只清理「有自己的名字、但查不到荣军院记录」的自家村庄：这类村通常是记录损坏/丢了之后留下的残留，靠菜单进不去、没有别的界面路径能救。只动村庄、只动自己家族的，其余一律不动；结果打在运行日志与屏幕消息上")]
        [SettingPropertyGroup("村庄扩展/荣军院/测试")]
        public Action PurgeOrphanHallNames { get; set; }

        // ===== 开发者选项 =====
        // 说明：本组只控制「日志/诊断输出」，不影响任何游戏功能。
        // 错误日志（LogError）与生命周期/存读档摘要（LogInfo）**永远输出**，不受本组任何开关影响 —— 保证出问题时有据可查。

        private bool _debugLogMaster = false;

        // ══════════════ 战斗职位（ 新增； 由「战功头衔」更名为「战斗职位」）══════════════
        // ⚠️ 口径（ 维护者定）：**战斗职位** = 9 种、有战场效果、占「2 × 家族等级」名额；
        //    **头衔** = 纯称谓（`VeteranRecord.CustomName`），无战场效果、不占名额 —— 两者**完全分开、分别管理**。
        // ⚠️ 9 个种类的**名字与数值都是占位**（等维护者定）：显示名在 `MeritCombatRoleData.All`，
        //    效果数值在 `MeritCombatRoleAuraBehavior.MergeKind`，这里只放"系统级"开关。

        [SettingPropertyBool(
            "战斗职位系统总开关",
            RequireRestart = false,
            HintText = "开启后：战斗里按住 Alt 能看到老兵头顶的金色标记，有战斗职位的老兵会给同一编队的友军加成。关闭等于本功能完全无痕。默认开启")]
        [SettingPropertyGroup("战斗职位功能")]
        public bool MeritCombatRoleSystemEnabled { get; set; } = true;


        [SettingPropertyBool(
            "显示老兵标识",
            RequireRestart = false,
            HintText = "老兵的绿色点点（按住 Alt 可见）。只影响显示，加成与任命照旧。默认开启")]
        [SettingPropertyGroup("战斗职位功能")]
        public bool MeritVeteranMarkerEnabled { get; set; } = true;


        // ⭐  维护者定案：本项由「只开关国家名称」改成**整个大地图区域划分视图的总开关**。
        //   总闸落在视图层第一句（`SettlementPatrolRangeMapView.OnMapScreenUpdate` /
        //   `MeritMapKingdomLabelMapView.UpdateLabels`）：关闭 = 边界线 / 王国填色 / 国家名称
        //   **一律不画**（连 Voronoi 网格都不再建），与相机距离无关。
        //   ⚠️ **属性名沿用 `MapKingdomLabelsEnabled`** —— MCM 按 C# 属性名存值，改属性名会动到维护者
        //     现网配置；只改显示名与提示，那份 JSON 里的 `MapKingdomLabelsEnabled: true` 照旧生效。
        [SettingPropertyBool(
            "大地图显示区域划分",
            RequireRestart = false,
            HintText = "关掉它，大地图上的王国边界线 / 王国填色 / 国家名称全都不再显示（拉远拉近都不出）。"
                + "开着时按相机距离分三段：拉近不显示、中景只有边界线、拉远才出填色与国家名。默认开启")]
        [SettingPropertyGroup("基础功能/大地图区域划分")]
        public bool MapKingdomLabelsEnabled { get; set; } = true;

        // ⛔  维护者定案：**删掉「远景王国填色透明度」与「远景王国填色高度」两个 MCM 滑块**。
        //   理由（维护者原话）：「这个调整后要重启，所以没便捷性」—— 填色网格只在建图时写一次顶点，
        //   滑块改了必须重启游戏才生效 ⇒ 留着只是误导。
        //   ⇒ 两个值改为**代码常量**（见 `SettlementPatrolRangeMapView.FillAlpha / FillHeight`）：
        //     高度固定 **5**（维护者定），透明度固定 **1.0（不透明纯色块）**。
        //   ⚠️ 旧配置 JSON 里那两个键会变成孤儿键 —— MCM 忽略多余键，**不需要迁移、也不会报错**。


        [SettingPropertyBool(
            "显示职位标识",
            RequireRestart = false,
            HintText = "有战斗职位者的金色点点（按住 Alt 可见；老兵与侍从都算）。只影响显示，加成与任命照旧。默认开启")]
        [SettingPropertyGroup("战斗职位功能")]
        public bool MeritCombatRoleMarkerEnabled { get; set; } = true;


        [SettingPropertyBool(
            "战斗职位加成",
            RequireRestart = false,
            HintText = "开启后，有战斗职位的老兵会给同一编队的友军加成。默认开启；标记不受本开关影响")]
        [SettingPropertyGroup("战斗职位功能")]
        public bool MeritCombatRoleAuraEnabled { get; set; } = true;


        [SettingPropertyInteger(
            "加成强度倍率",
            0,
            200,
            RequireRestart = false,
            HintText = "所有战斗职位效果的统一倍率（100% = 占位数值原样）。想整体调弱调强调这一个就行。默认100")]
        [SettingPropertyGroup("战斗职位功能")]
        public int MeritCombatRolePowerScale { get; set; } = 100;

        [SettingPropertyButton(
            "测试：给全体老兵随机分配战斗职位",
            RequireRestart = false,
            HintText = "把玩家主队里所有在役老兵随机分配一个战斗职位（仅用于验收头顶标记与加成）。结果同时打在屏幕与运行日志上")]
        [SettingPropertyGroup("战斗职位功能/测试")]
        public Action GrantCombatRolesToAllVeterans { get; set; }

        [SettingPropertyButton(
            "测试：清除所有战斗职位",
            RequireRestart = false,
            HintText = "清空全部档案的战斗职位（含驻留在荣军院/城镇的老兵）。用于把验收环境恢复干净")]
        [SettingPropertyGroup("战斗职位功能/测试")]
        public Action ClearAllCombatRoles { get; set; }

        [SettingPropertyBool(
            "调试日志总开关",
            RequireRestart = false,
            HintText = "开启后才会输出各功能模块的详细调试日志（TaleWorlds Debug.Print 运行日志）；关闭时只保留错误日志与生命周期摘要。默认关闭")]
        [SettingPropertyGroup("基础功能/开发者选项/测试")]
        public bool DebugLogMaster
        {
            get => _debugLogMaster;
            set
            {
                if (_debugLogMaster == value) return;
                _debugLogMaster = value;
                // 让日志门面下次判定重新取值，改开关即时生效
                MeritDebug.InvalidateCache();
                OnPropertyChanged(nameof(DebugLogMaster));
            }
        }

        // ══════════════ 开发者测试 · 生育 ══════════════
        // 「原生按钮」：测试目标是把原生生育路径完整跑一遍（含可能崩的那条），不是提供一个安全替身。
        private Action _testChildbirthButton;

        [SettingPropertyButton(
            "立即分娩（原生）",
            Content = "生一次",
            Order = 1,
            RequireRestart = false,
            HintText = "对第一对已婚侍从夫妻直接调原生 HeroCreator.DeliverOffSpring；仅用于测试，可能崩游戏")]
        [SettingPropertyGroup("基础功能/开发者选项/测试")]
        public Action TestChildbirthButton
        {
            get { return _testChildbirthButton; }
            set { }
        }
    }
}
