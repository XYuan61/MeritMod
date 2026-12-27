using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using MeritMod;
using MeritMod.Core;
using MeritMod.Retainer;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从晋升服务——老兵→Hero的完整创建流程
    /// 严格按创建顺序避免HeroLevelledUp事件崩溃：
    /// CreateBasicHero → 设属性/技能/名字 → 设Clan → Initialize → 设Party
    /// </summary>
    public static class SquirePromotionService
    {
        private static readonly Random _rng = new Random();

        /// <summary>
        /// 执行晋升：将老兵晋升为侍从
        /// </summary>
        /// <param name="veteran">老兵档案</param>
        /// <param name="prefix">玩家命名前缀</param>
        /// <param name="skillAllocations">技能熟练度分配 Dictionary(SkillId, 点数)</param>
        /// <returns>创建的Hero，失败返回null</returns>
        public static Hero PromoteVeteran(VeteranRecord veteran, string prefix, string suffix,
            Dictionary<string, int> skillAllocations = null, string equipmentCode = null,
            SquireManager.PromoteIdentity identity = SquireManager.PromoteIdentity.Squire,
            Dictionary<string, int> randomBase = null,
            Hero sourceHero = null,
            bool? forceFemale = null,
            bool consumeTroop = true,
            string introOverride = null)
        {
            if (veteran == null || veteran.IsPromoted || !veteran.IsAlive)
            {
                MeritDebug.Log("晋升", "晋升失败：老兵无效或已晋升/阵亡");
                return null;
            }

            // 【P3 晋升衔接】普通晋升只允许亲兵 → 侍从/领主/同伴；
            // 特殊建人路径（荣军院侍女 / 英灵殿召唤）显式传 consumeTroop:false，保留既有行为。
            if (!veteran.IsRetainer && consumeTroop)
            {
                MeritDebug.Log("晋升", "晋升失败：非亲兵不可晋升（请先编为亲兵）");
                return null;
            }
            if (!veteran.IsRetainer)
                MeritDebug.Log("晋升", "非亲兵特殊建人（consumeTroop=false）：沿用既有建人逻辑，不继承亲兵装备/技能");

            // 【晋升门槛】士兵变 NPC（侍从/领主/同伴）一律需要 1000 战功（只是门槛，不影响侍从等级判定）；
            //  特殊建人路径（consumeTroop=false：荣军院侍女 / 英灵殿召唤）不在此限。
            if (consumeTroop
                && veteran.MeritScore < MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold)
            {
                MeritDebug.Log("晋升", string.Format("晋升失败：士兵变 NPC 需要 {0} 战功（当前 {1}；身份={2}）",
                    MeritMod.Retainer.RetainerBackgroundService.SquirePromotionMeritThreshold, veteran.MeritScore, identity));
                return null;
            }

            try
            {
                int currentDay = (int)CampaignTime.Now.ToDays;
                MeritDebug.Log("晋升", string.Format(
                    "开始晋升: {0} (击杀:{1}, 服役:{2}天, 来源:{3})",
                    veteran.TroopId, veteran.TotalKills, veteran.ServiceDays, veteran.OriginText));

                // Step 1: 获取**骨架模板**
                // 【英灵召唤 · 方案 A】（维护者  拍板）优先用**原件英雄**当模板：
                //   英雄是按兵种模板造出来的，`Hero.SetInitialValuesFromCharacter` + `CharacterObject.CreateFrom`
                //   会从模板抄一大批字段（性格 persona / 特质 / 三套装备 / 性别 / 血量 / 体型范围 / 技能底子…）。
                //   用**兵种模板**时，快照没覆盖到的项就变成"兵种默认值" —— 实测症状：所有召唤出的英灵性格
                //   都成了 `PersonaSoftspoken`、身上多出没配过的装备。
                //   而**入殿不消耗原件**（他会一直留在队伍里活着），原件身上带着全套真实特征 ⇒ 拿它当模板，
                //   快照漏掉的项也会自动与原人一致。
                //   ⚠️ 原件不在（阵亡 / 被遣散 / 找不到）时**自动退回**兵种模板 + 既有的文化兜底链。
                CharacterObject troopTemplate = null;
                bool templateFromSource = false;
                if (sourceHero != null && sourceHero.IsAlive && sourceHero.CharacterObject != null)
                {
                    troopTemplate = sourceHero.CharacterObject;
                    templateFromSource = true;
                    MeritDebug.Log("晋升", string.Format(
                        "模板源：原件英雄 {0}（快照未覆盖的项会自动与原人一致）", sourceHero.StringId));
                }
                if (troopTemplate == null)
                {
                    troopTemplate = FindCharacterObject(veteran.TroopId);
                }
                if (troopTemplate == null)
                {
                    MeritDebug.Log("晋升", string.Format("失败：找不到兵种模板 {0}", veteran.TroopId));
                    return null;
                }
                MeritDebug.Log("晋升", string.Format("找到骨架模板: {0}（来源：{1}）",
                    troopTemplate.StringId, templateFromSource ? "原件" : "兵种"));

                // Step 1b: 创建独立CharacterObject副本（关键！否则共享模板导致可堆叠）
                string heroStringId = SquireManager.GetIdentityPrefix(identity) + Guid.NewGuid().ToString("N").Substring(0, 12);
                CharacterObject independentChar = CharacterObject.CreateFrom(troopTemplate, null);
                if (independentChar == null)
                {
                    MeritDebug.Log("晋升", "失败：CreateFrom返回null");
                    return null;
                }
                // 设置副本的唯一StringId（Hero.StringId == CharacterObject.StringId）
                try { independentChar.StringId = heroStringId; } catch { }

                // 【强制性别】（ 荣军院侍女专用）：模板是**男性平民兵** ⇒ 必须在**建人之前**把副本改成女性。
                //   理由（反编译核实）：`Hero.SetCharacterObject` / `HeroInitializationArgs` 都从 CharacterObject 抄性别，
                //   而脸型/发型/胡须/纹身是在 `DefaultHeroCreationModel.GetStaticBodyProperties` 里**按 hero.IsFemale 取**的
                //   ⇒ 建完人再改，就只剩"性别标签对了、脸还是男人脸"。
                if (forceFemale.HasValue)
                {
                    ForceCharacterGender(independentChar, forceFemale.Value);
                }

                // ⚠️ 模板是**英雄的 CharacterObject** 时，`CreateFrom` 会把副本的 `_originCharacter` 指向
                //    **那个英雄**（`_originCharacter = character._originCharacter ?? character`，CharacterObject.cs:417）
                //    ⇒ 我们"取原始兵种 id"的判据（`OriginalCharacter.StringId`）会拿到**英雄 id**，
                //    那位英灵下次再入殿时就会把一个永远查不到的 id 写进快照（正是 2.0-n 那个坑）。
                //    这里主动把 origin 纠正成**真正的兵种**。
                if (templateFromSource)
                {
                    try
                    {
                        CharacterObject realOrigin = troopTemplate.OriginalCharacter;
                        if (realOrigin == null || realOrigin.IsHero)
                        {
                            realOrigin = FindCharacterObject(veteran.TroopId);
                        }
                        if (realOrigin != null && !realOrigin.IsHero)
                        {
                            var originField = typeof(CharacterObject).GetField("_originCharacter",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                            if (originField != null)
                            {
                                originField.SetValue(independentChar, realOrigin);
                                MeritDebug.Log("晋升", string.Format(
                                    "骨架 origin 已纠正为兵种：{0}", realOrigin.StringId));
                            }
                            else
                            {
                                MeritDebug.Log("晋升", "origin 纠正：找不到 _originCharacter 字段（跳过）");
                            }
                        }
                    }
                    catch (Exception oex)
                    {
                        MeritDebug.Log("晋升", "origin 纠正异常（不影响建人，但下次入殿可能取不到兵种 id）: " + oex.Message);
                    }
                }
                MeritDebug.Log("晋升", string.Format(
                    "创建独立CharacterObject: StringId={0}, IsOriginal={1}, HeroObject={2}, HashCode={3}",
                    independentChar.StringId, independentChar.IsOriginalCharacter,
                    independentChar.HeroObject != null ? "非空" : "null",
                    independentChar.GetHashCode()));

                // Step 2: 用独立副本创建Hero
                Hero hero = null;
                bool created = HeroCreator.CreateBasicHero(heroStringId, independentChar, out hero, true);
                if (!created || hero == null)
                {
                    MeritDebug.Log("晋升", "失败：CreateBasicHero返回false");
                    return null;
                }
                MeritDebug.Log("晋升", string.Format(
                    "Hero创建成功: Hero.StringId={0}, Char.StringId={1}, Name={2}, Hero.Hash={3}, CharObject.Hash={4}, CharObject==independentChar={5}",
                    hero.StringId, hero.CharacterObject?.StringId, hero.Name,
                    hero.GetHashCode(),
                    hero.CharacterObject?.GetHashCode(),
                    hero.CharacterObject == independentChar));

                // Step 4: 设置名字（前缀 + 后缀）
                // 性别用兵种模板判断，双性别兵种随机（适配其他mod修改的性别比例）
                bool isFemale = NameLibrary.DetermineGender(troopTemplate);
                // ⚠️ 日志口径：强制性别时以强制值为准 —— 否则这行会打出"性别:男"，与事实相反（排查时会被自己骗）
                if (forceFemale.HasValue) isFemale = forceFemale.Value;
                // 后缀取值优先级：传入的 suffix → 士兵档案里的角色名 → 按兵种随机（统一走 NameLibrary）
                string finalSuffix = !string.IsNullOrWhiteSpace(suffix)
                    ? suffix.Trim()
                    : (!string.IsNullOrEmpty(veteran.GivenName)
                        ? veteran.GivenName
                        : (NameLibrary.PickNameForTroop(independentChar) ?? ""));
                string fullPrefix = string.IsNullOrEmpty(prefix) ? (veteran.CustomName ?? "老兵") : prefix;
                SetHeroName(hero, fullPrefix, finalSuffix);
                MeritDebug.Log("晋升", string.Format("设置名字: {0} {1} (性别:{2})", fullPrefix, finalSuffix, isFemale ? "女" : "男"));

                // Step 4b: 设置年龄（20岁 + 服役天数，用游戏实际DaysInYear）
                SetHeroAge(hero, veteran.ServiceDays);

                // Step 4c: 设置与玩家关系100
                SetRelationWithPlayer(hero);

                // Step 5: 设置技能（兵种基础 + 玩家分配）
                // 注意：必须用原兵种模板troopTemplate读取熟练度，independentChar副本可能未正确复制技能值
                SetHeroSkills(hero, troopTemplate, veteran, skillAllocations, randomBase);

                // Step 6: 设置百科介绍
                SetEncyclopediaText(hero, veteran, fullPrefix, suffix, independentChar, currentDay, introOverride);

                if (identity == SquireManager.PromoteIdentity.Companion)
                {
                    // 同伴：职业Wanderer，且【不能】设 hero.Clan=PlayerClan。
                    // Hero.Clan的setter会无条件OnLordAdded把人塞进家族/领主缓存，再叠加后面
                    // AddCompanionAction(设CompanionOf→OnCompanionAdded进同伴缓存)，就会在家族、同伴两组各出现一次。
                    // 原生同伴_clan始终为null，归属只靠CompanionOf（Hero.Clan的getter=CompanionOf??_clan仍返回玩家家族）。
                    hero.SetNewOccupation(Occupation.Wanderer);
                    MeritDebug.Log("晋升", "同伴身份: Occupation=Wanderer, 不设Clan(归属由CompanionOf提供)");
                }
                else
                {
                    // Step 7: 领主/侍从设置Clan（必须在Initialize之前，避免HeroLevelledUp崩溃）
                    hero.Clan = Clan.PlayerClan;
                    MeritDebug.Log("晋升", "设置Clan=PlayerClan");
                    hero.SetNewOccupation(Occupation.Lord);
                    MeritDebug.Log("晋升", "设置Occupation=Lord");
                }

                // Step 8b: 显式设置文化（CreateBasicHero内部按模板推断可能不准）
                try
                {
                    if (troopTemplate.Culture != null)
                    {
                        hero.Culture = troopTemplate.Culture;
                        MeritDebug.Log("晋升", string.Format("设置Culture={0}", troopTemplate.Culture.StringId));
                    }
                }
                catch (Exception ex) { MeritDebug.Log("晋升", string.Format("设置Culture异常: {0}", ex.Message)); }

                // ⭐ 兜底日志（只报告、不改变行为）：这个兵种文化在「全部装备表」里有没有「贵族+儿童」模板？
                //   没有 ⇒ 这位将来生孩子时原版会筛空（严重会 NRE；实际崩溃已由 `MeritChildbirthGuard` 接住）。
                try { LogCultureChildRosterGap(hero, troopTemplate.Culture); } catch { }

                // Step 8c: 设置出生地（优先招募定居点，无则本文化定居点随机）
                try
                {
                    Settlement born = ResolveBornSettlement(veteran, troopTemplate.Culture);
                    hero.BornSettlement = born;
                    MeritDebug.Log("晋升", string.Format("设置BornSettlement={0}", born != null ? born.StringId : "null(本文化无定居点)"));
                }
                catch (Exception ex) { MeritDebug.Log("晋升", string.Format("设置BornSettlement异常: {0}", ex.Message)); }

                // Step 9: 初始化Hero（触发升级事件，此时Clan已设置）
                try
                {
                    hero.Initialize();
                    MeritDebug.Log("晋升", "Hero.Initialize()完成");
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", string.Format("Initialize异常（可忽略）: {0}", ex.Message));
                }

                // Step 9c: 应用玩家选择的装备（移到加入部队之后，确保PartyBelongedTo和MemberRoster稳定后再设置）
                // 之前在Initialize之后、加入部队之前设置，加入MemberRoster时可能触发事件刷新装备状态，导致刚建立时异常

                // Step 10: 激活 + 通过官方Action加入玩家部队
                // 原生所有"英雄纳入玩家队伍"路径（招募流浪者/劫狱救同伴）都是先 ChangeState(Active) 再 AddHeroToPartyAction。
                // Hero构造时 HeroState=NotSpawned，必须翻为 Active 才会被各系统承认（OnHeroActivated广播）；
                // AddHeroToPartyAction 内部 AddElementToMemberRoster（其roster回调会自动设PartyBelongedTo、清Staying）
                // 并广播 OnHeroJoinedParty，替代过去的反射设PartyBelongedTo+手写AddToCounts（那套不激活、不广播）。
                // 回滚标志：是否已提前消耗1个老兵（在try外声明，便于catch中回滚）
                bool veteranConsumed = false;
                CharacterObject consumedTroopChar = null;
                try
                {
                    var heroChar = hero.CharacterObject;
                    bool charIsIndependent = (heroChar != null && heroChar.HeroObject == hero);
                    MeritDebug.Log("晋升", string.Format(
                        "Hero CharacterObject: StringId={0}, HeroObject匹配={1}, IsOriginal={2}",
                        heroChar?.StringId ?? "null", charIsIndependent, heroChar?.IsOriginalCharacter));

                    // 10a. 激活（关键修复：让英雄从NotSpawned变为Active，被游戏各系统承认）
                    if (!hero.IsActive)
                    {
                        hero.ChangeState(Hero.CharacterStates.Active);
                        MeritDebug.Log("晋升", string.Format("HeroState -> Active（激活）, IsActive={0}", hero.IsActive));
                    }
                    else
                    {
                        MeritDebug.Log("晋升", "Hero已是Active，无需激活");
                    }

                    // 10b. 防御：若已在主力roster则先清零，避免官方Action重复+1
                    var mainRoster = MobileParty.MainParty.MemberRoster;
                    if (heroChar != null)
                    {
                        int existing = mainRoster.GetTroopCount(heroChar);
                        if (existing > 0)
                        {
                            mainRoster.RemoveTroop(heroChar, existing);
                            MeritDebug.Log("晋升", string.Format("入队前清除已存在记录 x{0}", existing));
                        }
                    }

                    // 10b-2. 【满员修复】先消耗1个老兵腾出位置，再让侍从入队。
                    // 原顺序先加英雄后减老兵，满员时 AddHero 会让 TotalManCount 瞬时超过部队上限，
                    // 超员瞬间监听 roster 变更的系统可能把刚加入的侍从移除，导致英雄建成却不在部队。
                    // ⚠️【招募类调用】`consumeTroop: false`（荣军院侍女）：她不是从队里某个兵升上来的，
                    //    绝不能按 `veteran.TroopId` 去名册扣人 —— 那会**凭空扣掉玩家队里一名同兵种士兵**，
                    //    还会被登记成"晋升腾位减员"，账目与人数一起错。
                    if (!consumeTroop)
                    {
                        MeritDebug.Log("晋升", "跳过入队前腾位：本次调用声明不消耗任何士兵（招募类，如荣军院侍女）");
                    }
                    else
                    {
                        // 【P3】亲兵在名册里是统一模板 merit_retainer，不再按原兵种 veteran.TroopId 扣人；
                        // 防呆：模板若异常为 Hero 或缺失则跳过腾位，绝不触碰原兵种名册。
                        consumedTroopChar = RetainerService.GetTemplate();
                        if (consumedTroopChar == null) consumedTroopChar = FindCharacterObject(RetainerConstants.TroopId);
                        if (consumedTroopChar == null || consumedTroopChar.IsHero)
                        {
                            MeritDebug.Log("晋升", string.Format(
                                "警告: 找不到亲兵模板 {0}，跳过腾位（不扣原兵种 {1}）",
                                RetainerConstants.TroopId, veteran.TroopId));
                            consumedTroopChar = null;
                        }
                        else if (mainRoster.GetTroopCount(consumedTroopChar) > 0)
                        {
                            // 亲兵模板 −1 是晋升的内部腾位，不是普通减员：压进 RosterChangeTracker 的高层窗口，
                            // 否则 −1 会被挂起为「任务消耗」，下次冲刷时错遣散另一名亲兵档案；
                            // 档案身份（PromotedDay / IsRetainer=false）在 Step 12 才冻结，其间 merit_retainer 不归人数兜底管。
                            RosterChangeTracker.EnterHighLevel();
                            try { mainRoster.AddToCounts(consumedTroopChar, -1, false); }
                            finally { RosterChangeTracker.ExitHighLevel(); }
                            veteranConsumed = true;
                            // 登记这笔面板内晋升腾位减员（亲兵模板），供面板关闭精确转移时冲抵基线，避免再标一次遣散
                            MeritDataManager.RecordPromotionConsume(consumedTroopChar.StringId, 1);
                            MeritDebug.Log("晋升", string.Format(
                                "入队前先消耗1个亲兵模板腾出位置: {0}（原兵种 {1}），消耗后总人数={2}",
                                consumedTroopChar.StringId, veteran.TroopId, mainRoster.TotalManCount));
                        }
                        else
                        {
                            MeritDebug.Log("晋升", string.Format(
                                "警告: 入队前主力未找到亲兵模板 {0}（数量0），仍继续入队（不扣原兵种 {1}）",
                                RetainerConstants.TroopId, veteran.TroopId));
                        }
                    }

                    // 10c. 官方入队（showNotification=false，不弹原生"同伴加入"提示，因为侍从走Lord路线）
                    AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, false);

                    // 10c-2. 入队结果校验兜底：满员或外部拦截时英雄可能未真正进入主力，此处补加，杜绝侍从凭空丢失
                    if (heroChar != null)
                    {
                        int inRosterCount = mainRoster.GetTroopCount(heroChar);
                        bool belongsToMain = hero.PartyBelongedTo == MobileParty.MainParty;
                        if (inRosterCount < 1 || !belongsToMain)
                        {
                            MeritDebug.Log("晋升", string.Format(
                                "入队校验失败(疑似满员/外部拦截): roster数={0}, 归属主力={1}, TotalManCount={2}, IsActive={3} → 兜底补加",
                                inRosterCount, belongsToMain, mainRoster.TotalManCount, hero.IsActive));
                            if (inRosterCount < 1)
                            {
                                mainRoster.AddToCounts(heroChar, 1, false);
                            }
                            if (hero.PartyBelongedTo != MobileParty.MainParty)
                            {
                                // 官方Action未成功绑定归属时重走一次（其内部会先从原部队减1，幂等）
                                AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, false);
                            }
                            MeritDebug.Log("晋升", string.Format(
                                "兜底补加后: roster数={0}, PartyBelongedTo={1}",
                                mainRoster.GetTroopCount(heroChar), hero.PartyBelongedTo?.Name?.ToString() ?? "null"));
                        }
                    }

                    MeritDebug.Log("晋升", string.Format(
                        "官方入队完成: IsActive={0}, PartyBelongedTo={1}, StayingInSettlement={2}",
                        hero.IsActive,
                        hero.PartyBelongedTo?.Name?.ToString() ?? "null",
                        hero.StayingInSettlement?.Name?.ToString() ?? "null"));

                    if (identity == SquireManager.PromoteIdentity.Companion)
                    {
                        // ⚠️⚠️ （维护者拍板方案 C）**必须守卫 `CompanionOf == null`**：
                        //   原生 `AddCompanionAction.ApplyInternal`（`AddCompanionAction.cs:5-13`）第一件事就是
                        //   `if (companion.CompanionOf != null) RemoveCompanionAction.ApplyByFire(...)`
                        //   ⇒ 而 `ApplyByFire` 会（`RemoveCompanionAction.cs:37-51`）：
                        //     ① `MakeHeroFugitiveAction.Apply` —— **人当场变"逃亡"**（日志里见过
                        //        `配偶安置：… 状态 Fugitive ⇒ Active`，就是这条留下的痕迹）；
                        //     ② `if (companion.IsWanderer) companion.ResetEquipments()`（`:47-50`）
                        //        —— `Hero.cs:2287-2292`：`_battleEquipment = Template.FirstBattleEquipment.Clone()`、
                        //        `_civilianEquipment = Template.FirstCivilianEquipment.Clone()`，
                        //        而 `Template => CharacterObject.OriginalCharacter`（`Hero.cs:299`）
                        //        ⇒ **把这名英雄身上那套好装备整个换成"兵种模板"的（常常缺件的）那套**。
                        //   ⚠️ 上面 Step 5 刚把 Occupation 设成 `Wanderer`（本文件 `:195`）⇒ 那一刻
                        //      `IsWanderer == true` ⇒ **重置必然执行**，躲不掉。
                        //   ⚠️ 另一半：`HeroIdentitySwapService.cs:275` **本来就有这个守卫**
                        //      ⇒ 同一概念两处判据、口径分裂（铁律 11）⇒ 这里补齐，两处对齐。
                        if (hero.CompanionOf == null)
                        {
                            AddCompanionAction.Apply(Clan.PlayerClan, hero);
                            MeritDebug.Log("晋升", "同伴身份: AddCompanionAction.Apply 完成");
                        }
                        else
                        {
                            // 已经在某个家族当同伴 ⇒ **不调 Action**（调了必先 ApplyByFire ⇒ 逃亡 + 重置装备）。
                            // ⚠️ 失败/让位路径绝不静默：换归属走直接赋值，并留一行永远可见的日志。
                            MeritDebug.Log("晋升", string.Format(
                                "同伴身份: 他已是「{0}」的同伴 ⇒ 跳过 AddCompanionAction（避免原生 ApplyByFire 的逃亡+装备重置），改为直接改归属",
                                hero.CompanionOf.StringId));
                            try { hero.CompanionOf = Clan.PlayerClan; }
                            catch (Exception cex) { MeritDebug.Log("晋升", "同伴身份: 直接改归属异常: " + cex.Message); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", string.Format("激活/入队异常: {0}", ex.Message));
                    // 回滚：若已提前消耗老兵但入队失败，把老兵加回，避免"兵没了、侍从也没建成"的净损失
                    if (veteranConsumed && consumedTroopChar != null)
                    {
                        try
                        {
                            RosterChangeTracker.EnterHighLevel();
                            try { MobileParty.MainParty.MemberRoster.AddToCounts(consumedTroopChar, 1, false); }
                            finally { RosterChangeTracker.ExitHighLevel(); }
                            MeritDataManager.RecordPromotionConsume(consumedTroopChar.StringId, -1);
                            MeritDebug.Log("晋升", "入队失败回滚: 已把提前消耗的1个亲兵模板加回部队");
                        }
                        catch (Exception exRollback)
                        {
                            MeritDebug.Log("晋升", string.Format("回滚老兵失败: {0}", exRollback.Message));
                        }
                    }
                }

                // Step 10c: 应用玩家选择的装备（在加入部队之后设置，确保所有状态稳定）
                if (veteran.IsRetainer)
                {
                    // 亲兵晋升：装备取亲兵当前 RetainerEquipment（不重复从池扣），旧装备选择面板不再打开。
                    ApplyInheritedRetainerEquipment(hero, veteran);
                }
                else if (!string.IsNullOrEmpty(equipmentCode))
                {
                    ApplyEquipmentCode(hero, equipmentCode);
                }

                // Step 10c-2: 亲兵折算点自动分配 + 按技能等级补选 Perk（旧晋升奖励设置已删除）。
                // HeroDeveloperPatch 对 squire_ 跳过 DevelopCharacterStats，故此处必须显式发放/补选。
                if (veteran.IsRetainer)
                {
                    ApplyRetainerConversionPoints(hero, veteran);
                    SelectPerksForRetainer(hero, veteran);
                }

                // 注：原 Step11「从原兵种移除1人」已前移到入队之前（10b-2 满员修复），此处不再重复移除

                // Step 12: 冻结老兵档案（履历中用中文兵种名）
                veteran.PromotedDay = currentDay;
                veteran.BoundHeroStringId = heroStringId;
                // ：侍从不再持有战斗职位（亲兵晋升时收回；旧档残留也一并清）
                veteran.TitleKindId = null;
                if (veteran.IsRetainer)
                {
                    veteran.IsRetainer = false;
                    veteran.RetainerGroupId = null;
                }
                string troopNameCn = veteran.TroopId;
                try
                {
                    var troopChar = Game.Current?.ObjectManager?.GetObject<CharacterObject>(veteran.TroopId);
                    if (troopChar != null) troopNameCn = troopChar.Name?.ToString() ?? veteran.TroopId;
                }
                catch { }
                // 履历：召唤英灵复用了本方法，但语义不是"晋升"，必须单独成条
                // （否则英灵档案的履历会写成"由母本 晋升为 侍从"，且被计入晋升次数）
                if (veteran.OriginText == VeteranRecord.OriginValhallaSummon)
                {
                    veteran.AddHistory(VeteranHistoryEntry.CreateValhallaSummon(currentDay));
                }
                else
                {
                    veteran.AddHistory(VeteranHistoryEntry.CreatePromotion(
                        currentDay, troopNameCn, SquireManager.GetIdentityName(identity)));
                }
                MeritDebug.Log("晋升", string.Format("老兵档案冻结: PromotedDay={0}, BoundHero={1}, 兵种={2}", currentDay, heroStringId, troopNameCn));

                // Step 13: 仅侍从注册我方体系；领主/同伴交还原生、不注册不接管
                if (identity == SquireManager.PromoteIdentity.Squire)
                {
                    var squireInfo = new SquireInfo
                    {
                        HeroStringId = heroStringId,
                        SourceVeteranId = veteran.InstanceId,
                        SourceTroopId = veteran.TroopId,
                        KillsAtPromotion = veteran.TotalKills,
                        ServiceDaysAtPromotion = veteran.ServiceDays,
                        PromotionDay = currentDay,
                        CustomPrefix = fullPrefix,
                        CultureSuffix = suffix,
                        EquipmentSetIndex = 0
                    };
                    squireInfo.JustPromoted = true;
                    SquireManager.RegisterSquire(squireInfo);
                }
                else
                {
                    MeritDebug.Log("晋升", string.Format("{0}身份不注册侍从体系，交还原生", SquireManager.GetIdentityName(identity)));
                }

                // 最终确认自由点数状态
                MeritDebug.Log("晋升", string.Format(
                    "最终自由点数: 属性点={0}, 专精点={1} (HeroDeveloper={2})",
                    hero.HeroDeveloper != null ? hero.HeroDeveloper.UnspentAttributePoints : -1,
                    hero.HeroDeveloper != null ? hero.HeroDeveloper.UnspentFocusPoints : -1,
                    hero.HeroDeveloper != null ? "ok" : "null"));

                MeritDebug.Log("晋升", string.Format("晋升完成: {0} {1} -> {2}", fullPrefix, suffix, SquireManager.GetIdentityName(identity)));

                // 【熟练度镜像】（ 新增，勿回退）：刚设好的熟练度只写在 `Hero._heroSkills` 上，
                //   而**界面常读**另一份 `CharacterObject.DefaultCharacterSkills`（与兵种模板共用实例）
                //   ⇒ 不镜像的话，新晋升的侍从在界面上显示的还是兵种模板那套数值（详见 `HeroSkillMirror`）。
                try
                {
                    string mirrorDetail;
                    HeroSkillMirror.Sync(hero, out mirrorDetail);
                    MeritDebug.Log("晋升", "晋升后 " + (mirrorDetail ?? "(无详情)"));
                }
                catch (Exception mex) { MeritModSubModule.LogError("晋升后熟练度镜像异常", mex); }

                // 触发游戏tick，完善角色信息
                // 刚建立的侍从可能存在MemberRoster缓存未刷新、HeroObject引用未同步等问题
                // 导致装备界面的_partyInitialEquipment没有记录侍从，Reset时装备消失
                try
                {
                    // 调试：检查MemberRoster中的character的IsHero状态
                    try
                    {
                        var roster = MobileParty.MainParty.MemberRoster;
                        for (int i = 0; i < roster.Count; i++)
                        {
                            var element = roster.GetElementCopyAtIndex(i);
                            var charInRoster = element.Character;
                            if (SquireManager.IsSquire(charInRoster))
                            {
                                MeritDebug.Log("晋升", string.Format(
                                    "MemberRoster检查: {0}, IsHero={1}, HeroObject={2}",
                                    charInRoster.StringId, charInRoster.IsHero,
                                    charInRoster.HeroObject != null ? "非空" : "null"));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("MemberRoster检查异常: {0}", ex.Message));
                    }

                    // 调用多个tick方法
                    var campaignType = typeof(Campaign);
                    var instanceFlags = BindingFlags.NonPublic | BindingFlags.Instance;

                    // 每个 tick 独立 try/catch：一个失败不拖累其它步骤，异常详情落日志（含内层异常）
                    SafeInvokeTick(campaignType.GetMethod("Tick", instanceFlags), Campaign.Current, null, "Campaign.Tick()");
                    SafeInvokeTick(campaignType.GetMethod("RealTick", instanceFlags), Campaign.Current, new object[] { 0.01f }, "Campaign.RealTick(0.01f)");
                    SafeInvokeTick(campaignType.GetMethod("TickMapTime", instanceFlags), Campaign.Current, new object[] { 0.01f }, "Campaign.TickMapTime(0.01f)");
                    SafeInvokeTick(campaignType.GetMethod("LateAITick", instanceFlags), Campaign.Current, null, "Campaign.LateAITick()");
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", string.Format("Tick异常: {0}", ex.Message));
                }

                return hero;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquirePromotionService.PromoteVeteran异常", ex);
                return null;
            }
        }

        /// <summary>通过StringId查找CharacterObject（公开，供装备面板调用）</summary>
        /// <summary>
        /// 把 `CharacterObject` 副本的性别设成指定值（**必须在建人之前**调用）。
        ///
        /// ⚠️ 为什么不能直接赋值：`CharacterObject.IsFemale` 是 `BasicCharacterObject.IsFemale` 的
        ///    **只读 override**（`CharacterObject.cs:274` 只有 getter）⇒ 编译期就写不进去。
        ///    而它在 `HeroObject == null` 时返回 `base.IsFemale`（基类自动属性）⇒ **反射写后备字段即可生效**，
        ///    且此时还没建人、HeroObject 必为 null，读回来能自证写进去了。
        /// ⚠️ 绝不要改**模板本身**（模板是全文化共用的对象）⇒ 只能改 `CreateFrom` 出来的副本。
        /// </summary>
        private static void ForceCharacterGender(CharacterObject c, bool isFemale)
        {
            if (c == null) return;
            try
            {
                FieldInfo f = typeof(BasicCharacterObject).GetField("<IsFemale>k__BackingField",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null)
                {
                    MeritDebug.Log("晋升", "强制性别：找不到 <IsFemale>k__BackingField（跳过，性别保持模板值）");
                    return;
                }
                // ⭐ 原生埋点：写 `BasicCharacterObject.IsFemale` 的后备字段（性别一动，原生会重算脸/体型）
                MeritModNativeCrashGuard.MarkNativeStep("SquirePromotionService 写 BasicCharacterObject.<IsFemale>k__BackingField");
                f.SetValue(c, isFemale);
                MeritDebug.Log("晋升", string.Format(
                    "强制性别：{0}（写后备字段后**回读** IsFemale={1}，副本={2}）",
                    isFemale ? "女" : "男", c.IsFemale, c.StringId));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", "强制性别异常: " + ex.Message);
            }
        }

        public static CharacterObject FindTroopTemplate(string stringId)
        {
            return FindCharacterObject(stringId);
        }

        /// <summary>通过StringId查找CharacterObject</summary>
        private static CharacterObject FindCharacterObject(string stringId)
        {
            try
            {
                var obj = Game.Current?.ObjectManager?.GetObject<CharacterObject>(stringId);
                if (obj != null) return obj;
            }
            catch { }
            try
            {
                return CharacterObject.All?.FirstOrDefault(c => c.StringId == stringId);
            }
            catch { }
            return null;
        }

        /// <summary>通过StringId查找SkillObject</summary>
        private static SkillObject FindSkillObject(string stringId)
        {
            try
            {
                return Game.Current?.ObjectManager?.GetObject<SkillObject>(stringId);
            }
            catch { }
            return null;
        }

        /// <summary>设置Hero名字（SetName(fullName, firstName)）</summary>
        private static void SetHeroName(Hero hero, string prefix, string suffix)
        {
            try
            {
                string fullName = prefix + " " + suffix;
                var fullNameObj = new TextObject(fullName, null);
                var firstNameObj = new TextObject(prefix, null);
                hero.SetName(fullNameObj, firstNameObj);
                MeritDebug.Log("晋升", string.Format("设置名字: full={0}, first={1}", fullName, prefix));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("SetName异常: {0}", ex.Message));
            }
        }

        /// <summary>设置Hero年龄：20岁 + 服役天数（用游戏实际DaysInYear计算）</summary>
        private static void SetHeroAge(Hero hero, int serviceDays)
        {
            try
            {
                int daysInYear = CampaignTime.DaysInYear;
                const int basePromotionAge = 20;  // 晋升基准年龄，再叠加服役天数；改设定只改此常量
                int ageInDays = basePromotionAge * daysInYear + serviceDays;
                CampaignTime birthDay = CampaignTime.Now - CampaignTime.Days(ageInDays);
                var field = typeof(Hero).GetField("_birthDay",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null)
                {
                    // ⭐ 原生埋点：`Hero._birthDay` 反射硬写（改年龄会牵动原生年龄缓存）
                    MeritModNativeCrashGuard.MarkNativeStep("SquirePromotionService 写 Hero._birthDay");
                    field.SetValue(hero, birthDay);
                    MeritDebug.Log("晋升", string.Format(
                        "设置年龄: {0}岁+{1}天 (DaysInYear={2}, 出生日={3})",
                        basePromotionAge, serviceDays, daysInYear, birthDay));
                }
                else
                {
                    MeritDebug.Log("晋升", "未找到_birthDay字段，跳过年龄设置");
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("设置年龄异常: {0}", ex.Message));
            }
        }

        /// <summary>设置与玩家的关系为100</summary>
        private static void SetRelationWithPlayer(Hero hero)
        {
            try
            {
                hero.SetPersonalRelation(Hero.MainHero, 100);
                Hero.MainHero.SetPersonalRelation(hero, 100);
                // 直接标记已认识，跳过原生流浪者初见/花钱雇佣对话分支（同伴直接加入家族）
                hero.SetHasMet();
                MeritDebug.Log("晋升", "设置与玩家关系=100, SetHasMet跳过初见");
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("设置关系异常: {0}", ex.Message));
            }
        }

        /// <summary>18个技能的StringId列表</summary>
        private static readonly string[] AllSkillIds = new string[]
        {
            "OneHanded", "TwoHanded", "Polearm", "Bow", "Crossbow", "Throwing",
            "Riding", "Athletics", "Crafting", "Scouting", "Tactics", "Roguery",
            "Charm", "Leadership", "Trade", "Steward", "Medicine", "Engineering"
        };

        /// <summary>
        /// ⭐ **全部 21 项技能**（18 项原生 + 战帆 3 项）。
        ///
        /// ⚠️ 战帆那 3 项（`Mariner` / `Boatswain` / `Shipmaster`）**在 `NavalDLC` 程序集里注册**
        /// （`NavalDLC.CharacterDevelopment.NavalSkills`，`Create(stringId)` ⇒ 注册 id 就是 "Mariner" 等）；
        /// **没装战帆时它们根本不存在** ⇒ 我们一律按**字符串 id** 走 `FindSkillObject`，
        /// 取不到就自动从候选里剔除 ⇒ **同一个列表同时解决"有 DLC"和"没 DLC"，代码零分支**（决策 ⑨ 同款手法）。
        ///
        /// ⚠️ 别改成直接引用 `NavalSkills.Mariner` —— 那会把 NavalDLC 变成**编译期依赖**。
        /// </summary>
        public static readonly string[] AllSkillIdsWithNaval = new string[]
        {
            "OneHanded", "TwoHanded", "Polearm", "Bow", "Crossbow", "Throwing",
            "Riding", "Athletics", "Crafting", "Scouting", "Tactics", "Roguery",
            "Charm", "Leadership", "Trade", "Steward", "Medicine", "Engineering",
            "Mariner", "Boatswain", "Shipmaster"
        };

        /// <summary>
        /// ⭐ 21 项用的**七档比例**（每档 3 项，合计 100%）。
        /// ⚠️ 维护者  定：AI 附属家族夫妻各 **3000** 点、覆盖**全部 21 项**，
        ///   期望效果「**三个 250 左右**，其他纯随机」⇒ 第一档必须占 **25%**（750 / 3 项 = 250）。
        ///   其余六档递减：17/15/13/11/10/9 ⇒ 每项约 170/150/130/110/100/90。
        /// ⚠️ 没装战帆时只剩 18 项（6 档），算法按 `ratioSum` 归一 ⇒ 第一档约 275/项，仍在同一个量级。
        /// </summary>
        public static readonly double[] SevenTierRatios = new double[] { 0.25, 0.17, 0.15, 0.13, 0.11, 0.10, 0.09 };

        /// <summary>
        /// 随机士兵底子目标技能：原生9个非活力/控制/耐力技能（社交3+智力6），不含海战。
        /// </summary>
        private static readonly string[] RandomBaseSkillIds = new string[]
        {
            "Charm", "Leadership", "Trade",
            "Scouting", "Tactics", "Roguery", "Steward", "Medicine", "Engineering"
        };

        /// <summary>
        /// 生成非三维技能的随机士兵熟练度底子（在玩家自由分配之前作为基础）。
        /// 总池 = 四舍五入(战功 MeritScore * 升级树层级Tier * 0.1)；Tier 沿 UpgradeTargets 反向递归(最底层新兵=1,不设上限)。
        /// 9个技能随机打乱后每3个一档分三档，档间按 50%/30%/20% 分总池形成主次偏科，档内随机；单点不超过300。
        /// 面板调用一次并随晋升下传，保证显示与实际一致。
        /// </summary>
        public static Dictionary<string, int> BuildRandomBaseProficiency(CharacterObject troopChar, VeteranRecord veteran)
        {
            var result = new Dictionary<string, int>();
            if (troopChar == null || veteran == null) return result;
            int tier = GetTroopTier(troopChar);
            int pool = (int)(veteran.MeritScore * tier * 0.1 + 0.5);
            if (pool <= 0) return result;
            // ⭐ 分配算法唯一出口（ 抽出）：侍从 cap 恒 300、跳过兵种模板已有值的技能
            return DistributeRandomBase(pool, troopChar, 300, true, "晋升");
        }

        /// <summary>
        /// ⭐⭐ **九项熟练度分配的唯一算法**（ 抽出，供侍从与 AI 附属家族共用）。
        ///
        /// 口径（沿用原 `BuildRandomBaseProficiency` 的算法，一字未改）：
        ///   · 目标 9 项 = `RandomBaseSkillIds`（社交3 + 狡诈3 + 管理3，**原版人物界面最下面三行**）；
        ///   · 随机打乱 → 每 3 项一档 → 三档按 **50% / 30% / 20%** 分池 → 档内随机；
        ///   · 单点上限 `cap`；本档技能全部到顶时，**溢出投给任意未满技能**（保证总量不丢）。
        /// </summary>
        /// <param name="pool">总池（侍从 = 战功×层级×0.1；AI 附属家族始祖 = 固定 2000）</param>
        /// <param name="cap">单点上限（侍从 300；AI 附属家族同样 300）</param>
        /// <param name="skipExisting">兵种模板本身已有值的技能是否跳过（侍从 true；AI 始祖 false = 要给足）</param>
        /// <param name="logTag">日志前缀（如 "晋升" / "AI附属"）</param>
        /// <param name="skillIds">
        /// 目标技能 id 列表；**null = 老口径** `RandomBaseSkillIds`（9 项）。
        /// ⭐  新增（AI 附属家族要覆盖全部 21 项时传 `AllSkillIdsWithNaval`）——
        /// 加可选参数而不是另写一份算法，**默认行为一字不变** ⇒ 侍从晋升完全不受影响。
        /// </param>
        /// <param name="groupRatios">
        /// 每档点数占比；**null = 老口径** 50% / 30% / 20%。档数 = ⌈技能数/3⌉，
        /// 比例表的长度不足时**最后一档沿用它自己那一份兜底**（余数仍由代码按 `pool-used` 补齐）。
        /// </param>
        public static Dictionary<string, int> DistributeRandomBase(int pool, CharacterObject troopChar,
            int cap, bool skipExisting, string logTag,
            string[] skillIds = null, double[] groupRatios = null)
        {
            var result = new Dictionary<string, int>();
            if (troopChar == null || pool <= 0) return result;
            if (cap <= 0) cap = 300;
            try
            {
                string[] skills = (skillIds != null && skillIds.Length > 0) ? skillIds : RandomBaseSkillIds;
                var available = new List<string>();
                var cur = new Dictionary<string, int>();
                foreach (string id in skills)
                {
                    var sk = FindSkillObject(id);
                    if (sk == null) continue;
                    int bv = 0;
                    try { bv = troopChar.GetSkillValue(sk); } catch { bv = 0; }
                    if (skipExisting && bv > 0) continue; // 兵种模板已有值则保留（skipExisting=true 时；AI 始祖传 false 要给足）
                    available.Add(id);
                    cur[id] = 0;
                }
                if (available.Count == 0) return result;

                // Fisher-Yates 随机打乱，决定哪些技能进高/中/低档（每个士兵强项随机）
                for (int i = available.Count - 1; i > 0; i--)
                {
                    int j = MBRandom.RandomInt(i + 1);
                    string tmp = available[i]; available[i] = available[j]; available[j] = tmp;
                }

                // 每3个技能一档：档1=50% 档2=30% 档3=20%；技能不足9个时按实际档位归一，保证总点不丢
                var groups = new List<List<string>>();
                for (int s = 0; s < available.Count; s += 3)
                    groups.Add(available.GetRange(s, Math.Min(3, available.Count - s)));
                double[] baseRatio = (groupRatios != null && groupRatios.Length > 0)
                    ? groupRatios
                    : new double[] { 0.5, 0.3, 0.2 };
                // ⚠️ 档数可能**多于**比例表长度（如 21 项=7 档）⇒ 越界时沿用最后一档的权重，绝不抛 IndexOutOfRange
                Func<int, double> ratioOf = g => baseRatio[Math.Min(g, baseRatio.Length - 1)];
                double ratioSum = 0;
                for (int g = 0; g < groups.Count; g++) ratioSum += ratioOf(g);
                int[] groupPoints = new int[groups.Count];
                int used = 0;
                for (int g = 0; g < groups.Count; g++)
                {
                    if (g < groups.Count - 1)
                    {
                        groupPoints[g] = (int)(pool * ratioOf(g) / ratioSum + 0.5);
                        used += groupPoints[g];
                    }
                    else groupPoints[g] = Math.Max(0, pool - used); // 最后一档兜底余数，保证总和精确=pool
                }

                // cap 由参数传入（侍从 300 / AI 始祖 300），不再写死
                for (int g = 0; g < groups.Count; g++)
                {
                    var cand = new List<string>(groups[g]);
                    for (int p = 0; p < groupPoints[g]; p++)
                    {
                        string pick;
                        if (cand.Count == 0)
                        {
                            // 本档技能全部到上限，溢出投给任意未满技能
                            pick = null;
                            for (int k = 0; k < available.Count; k++)
                            {
                                string id = available[k];
                                if (cur[id] < cap) { pick = id; break; }
                            }
                            if (pick == null) break;
                            cur[pick]++;
                            continue;
                        }
                        int idx = MBRandom.RandomInt(cand.Count);
                        pick = cand[idx];
                        cur[pick]++;
                        if (cur[pick] >= cap) cand.RemoveAt(idx);
                    }
                }

                foreach (var kv in cur)
                    if (kv.Value > 0) result[kv.Key] = kv.Value;

                int total = 0; foreach (var kv in result) total += kv.Value;
                MeritDebug.Log(logTag, string.Format(
                    "九项分配: 池{0}(cap {1}, 跳过模板值={2}) → 档位点数[{3}], 实分{4}, 分配到{5}个技能",
                    pool, cap, skipExisting,
                    string.Join("/", groupPoints), total, result.Count));
            }
            catch (Exception ex)
            {
                MeritDebug.Log(logTag, "DistributeRandomBase异常: " + ex.Message);
            }
            return result;
        }

        // ===== 升级树层级 Tier：沿 UpgradeTargets 反向递归，最底层新兵=1，不设上限（兼容mod加长兵种树）=====
        private static Dictionary<string, string[]> _upgradeParentMap;
        private static readonly Dictionary<string, int> _tierCache = new Dictionary<string, int>();

        private static int GetTroopTier(CharacterObject troop)
        {
            if (troop == null) return 1;
            EnsureUpgradeParentMap();
            return ComputeTroopTier(troop.StringId, new HashSet<string>());
        }

        private static void EnsureUpgradeParentMap()
        {
            if (_upgradeParentMap != null) return;
            var map = new Dictionary<string, List<string>>();
            try
            {
                var all = Campaign.Current?.ObjectManager?.GetObjectTypeList<CharacterObject>();
                if (all != null)
                {
                    foreach (var parent in all)
                    {
                        if (parent == null || parent.UpgradeTargets == null) continue;
                        foreach (var child in parent.UpgradeTargets)
                        {
                            if (child == null) continue;
                            if (!map.TryGetValue(child.StringId, out var list)) { list = new List<string>(); map[child.StringId] = list; }
                            list.Add(parent.StringId);
                        }
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log("晋升", "构建升级树反向表异常: " + ex.Message); }
            _upgradeParentMap = new Dictionary<string, string[]>();
            foreach (var kv in map) _upgradeParentMap[kv.Key] = kv.Value.ToArray();
        }

        private static int ComputeTroopTier(string id, HashSet<string> visiting)
        {
            if (_tierCache.TryGetValue(id, out var cached)) return cached;
            int tier = 1;
            if (_upgradeParentMap != null && _upgradeParentMap.TryGetValue(id, out var parents)
                && parents.Length > 0 && visiting.Add(id))
            {
                int best = 0;
                foreach (var par in parents)
                {
                    int pt = ComputeTroopTier(par, visiting);
                    if (pt > best) best = pt;
                }
                visiting.Remove(id);
                tier = 1 + best;
            }
            _tierCache[id] = tier;
            return tier;
        }

        /// <summary>
        /// 设置Hero技能：
        /// · 亲兵（P3）：8 项战斗技能取 RetainerProgression.GetLevel，其余技能保留兵种模板值；不叠加随机底子/自由分配。
        /// · 非亲兵特殊路径（荣军院侍女 / 英灵殿召唤）：保留旧逻辑（兵种模板 + randomBase + allocations）。
        /// </summary>
        private static void SetHeroSkills(Hero hero, CharacterObject troopChar,
            VeteranRecord veteran, Dictionary<string, int> allocations,
            Dictionary<string, int> randomBase = null)
        {
            if (veteran != null && veteran.IsRetainer)
            {
                SetRetainerHeroSkills(hero, troopChar, veteran);
                return;
            }

            try
            {
                // 收集每个技能的总等级（兵种基础 + 自由分配）
                var skillTotals = new Dictionary<string, int>();

                // 1. 兵种基础熟练度
                int totalBase = 0;
                foreach (string skillId in AllSkillIds)
                {
                    var skill = FindSkillObject(skillId);
                    if (skill == null)
                    {
                        MeritDebug.Log("晋升", string.Format("  技能{0}: 未找到SkillObject", skillId));
                        continue;
                    }
                    int baseValue = 0;
                    try { baseValue = troopChar.GetSkillValue(skill); }
                    catch (Exception ex) { MeritDebug.Log("晋升", string.Format("  技能{0}: GetSkillValue异常 {1}", skillId, ex.Message)); }
                    if (baseValue > 0)
                    {
                        skillTotals[skillId] = baseValue;
                        totalBase += baseValue;
                        MeritDebug.Log("晋升", string.Format("  基础 {0}: {1}", skillId, baseValue));
                    }
                }
                MeritDebug.Log("晋升", string.Format("兵种基础熟练度(模板={0}), 总基础值={1}", troopChar.StringId, totalBase));

                // 1.5 叠加非三维技能的随机士兵底子（面板已生成、只此一份，保证所见即所得）
                int randomBaseTotal = 0;
                if (randomBase != null)
                {
                    foreach (var kv in randomBase)
                    {
                        if (kv.Value <= 0) continue;
                        if (!skillTotals.ContainsKey(kv.Key)) skillTotals[kv.Key] = 0;
                        skillTotals[kv.Key] += kv.Value;
                        randomBaseTotal += kv.Value;
                        MeritDebug.Log("晋升", string.Format("  随机底子 {0}: +{1} (总{2})", kv.Key, kv.Value, skillTotals[kv.Key]));
                    }
                }
                MeritDebug.Log("晋升", string.Format("随机底子合计: {0}", randomBaseTotal));

                // 2. 叠加玩家自由熟练度分配
                int allocated = 0;
                if (allocations != null && allocations.Count > 0)
                {
                    foreach (var kv in allocations)
                    {
                        if (kv.Value <= 0) continue;
                        if (!skillTotals.ContainsKey(kv.Key))
                            skillTotals[kv.Key] = 0;
                        skillTotals[kv.Key] += kv.Value;
                        allocated += kv.Value;
                        MeritDebug.Log("晋升", string.Format("  自由分配 {0}: +{1} (总{2})", kv.Key, kv.Value, skillTotals[kv.Key]));
                    }
                }

                // 3. 用SetInitialSkillLevel设置（同时设置等级和XP，避免XP为负）
                var dev = hero.HeroDeveloper;
                if (dev != null)
                {
                    MeritDebug.Log("晋升", "使用HeroDeveloper.SetInitialSkillLevel设置技能（含XP同步）");
                    foreach (var kv in skillTotals)
                    {
                        var skill = FindSkillObject(kv.Key);
                        if (skill != null && kv.Value > 0)
                        {
                            try
                            {
                                dev.SetInitialSkillLevel(skill, kv.Value);
                                MeritDebug.Log("晋升", string.Format("  SetInitialSkillLevel {0}: {1}", kv.Key, kv.Value));
                            }
                            catch (Exception ex)
                            {
                                MeritDebug.Log("晋升", string.Format("  SetInitialSkillLevel {0}异常: {1}, 回退SetSkillValue", kv.Key, ex.Message));
                                hero.SetSkillValue(skill, kv.Value);
                            }
                        }
                    }
                }
                else
                {
                    MeritDebug.Log("晋升", "HeroDeveloper为null，回退SetSkillValue");
                    foreach (var kv in skillTotals)
                    {
                        var skill = FindSkillObject(kv.Key);
                        if (skill != null && kv.Value > 0)
                            hero.SetSkillValue(skill, kv.Value);
                    }
                }

                MeritDebug.Log("晋升", string.Format("特殊路径技能设置完成: 随机底子{0}, 已分配{1}", randomBaseTotal, allocated));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("SetHeroSkills异常: {0}", ex.Message));
            }
        }

        private static bool IsBattleSkillId(string skillId)
        {
            if (string.IsNullOrEmpty(skillId) || RetainerConstants.BattleSkillIds == null) return false;
            for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++)
                if (string.Equals(RetainerConstants.BattleSkillIds[i], skillId, StringComparison.Ordinal)) return true;
            return false;
        }

        private static int BattleSkillPriority(string skillId)
        {
            if (RetainerConstants.BattleSkillIds == null) return 999;
            for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++)
                if (string.Equals(RetainerConstants.BattleSkillIds[i], skillId, StringComparison.Ordinal)) return i;
            return 999;
        }

        /// <summary>
        /// P3：亲兵晋升的技能继承。8 项战斗技能取 RetainerProgression.GetLevel（0..300），
        /// 其余 10 项保留 troopTemplate 的值；全部走 HeroDeveloper.SetInitialSkillLevel（XP 同步）。
        /// </summary>
        private static void SetRetainerHeroSkills(Hero hero, CharacterObject troopTemplate, VeteranRecord veteran)
        {
            try
            {
                if (hero == null || veteran == null) return;
                if (troopTemplate == null)
                {
                    MeritDebug.Log("晋升", "亲兵技能继承跳过：兵种模板为空");
                    return;
                }
                RetainerProgression.EnsureState(veteran, troopTemplate);
                var skillTotals = new Dictionary<string, int>();
                int battleTotal = 0;
                foreach (string skillId in AllSkillIds)
                {
                    SkillObject skill = FindSkillObject(skillId);
                    if (skill == null) continue;
                    int value = 0;
                    if (IsBattleSkillId(skillId))
                    {
                        value = RetainerProgression.GetLevel(veteran, skillId);
                        battleTotal += value;
                        skillTotals[skillId] = value; // 含 0：明确覆盖为亲兵当前等级，不落回模板
                    }
                    else
                    {
                        try { value = troopTemplate.GetSkillValue(skill); } catch { value = 0; }
                        if (value > 0) skillTotals[skillId] = value;
                    }
                }
                HeroDeveloper dev = hero.HeroDeveloper;
                foreach (var kv in skillTotals)
                {
                    SkillObject skill = FindSkillObject(kv.Key);
                    if (skill == null) continue;
                    try
                    {
                        if (dev != null) dev.SetInitialSkillLevel(skill, kv.Value);
                        else hero.SetSkillValue(skill, kv.Value);
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("亲兵技能 {0}={1} SetInitialSkillLevel异常，回退SetSkillValue: {2}", kv.Key, kv.Value, ex.Message));
                        try { hero.SetSkillValue(skill, kv.Value); } catch { }
                    }
                }
                MeritDebug.Log("晋升", string.Format(
                    "亲兵技能继承: 8项战斗技能合计={0}（来自 RetainerProgression），其余技能取模板 {1}",
                    battleTotal, troopTemplate.StringId));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("SetRetainerHeroSkills异常: {0}", ex.Message));
            }
        }

        /// <summary>
        /// P3 折算点自动分配：total = 8 项亲兵战斗技能之和；
        /// 专精点 = min(20, total / 100)，按 8 项等级从高到低加到每项 ≤5（保留英雄已有专精基础）；
        /// 属性点 = min(6, total / 350)，按三系技能权重（活力=单手+双手+长杆，控制=弓+弩+投掷，耐力=骑术+跑动）整数分配不丢点。
        /// 直接发放到 Hero（checkUnspentPoints=false），不占用/不依赖原生未分配点数；日志写请求与实际发放。
        /// </summary>
        private static void ApplyRetainerConversionPoints(Hero hero, VeteranRecord veteran)
        {
            try
            {
                if (hero == null || veteran == null) return;
                HeroDeveloper dev = hero.HeroDeveloper;
                if (dev == null)
                {
                    MeritDebug.Log("晋升", "亲兵折算点跳过：HeroDeveloper为空");
                    return;
                }
                int total = 0;
                for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++)
                    total += RetainerProgression.GetLevel(veteran, RetainerConstants.BattleSkillIds[i]);
                int focusPoints = Math.Min(20, total / 100);
                int attrPoints = Math.Min(6, total / 350);
                int weightVigor = RetainerProgression.GetLevel(veteran, "OneHanded") + RetainerProgression.GetLevel(veteran, "TwoHanded") + RetainerProgression.GetLevel(veteran, "Polearm");
                int weightControl = RetainerProgression.GetLevel(veteran, "Bow") + RetainerProgression.GetLevel(veteran, "Crossbow") + RetainerProgression.GetLevel(veteran, "Throwing");
                int weightEndurance = RetainerProgression.GetLevel(veteran, "Riding") + RetainerProgression.GetLevel(veteran, "Athletics");
                int weightSum = weightVigor + weightControl + weightEndurance;
                int[] weights = { weightVigor, weightControl, weightEndurance };
                int[] alloc = new int[3];
                if (attrPoints > 0 && weightSum > 0)
                {
                    long[] remainders = new long[3];
                    int assigned = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        long scaled = (long)attrPoints * weights[i];
                        alloc[i] = (int)(scaled / weightSum);
                        remainders[i] = scaled % weightSum;
                        assigned += alloc[i];
                    }
                    int leftover = attrPoints - assigned;
                    bool[] given = new bool[3];
                    while (leftover > 0)
                    {
                        int best = -1;
                        for (int i = 0; i < 3; i++)
                        {
                            if (given[i]) continue;
                            if (best < 0 || remainders[i] > remainders[best] || (remainders[i] == remainders[best] && weights[i] > weights[best])) best = i;
                        }
                        if (best < 0) break;
                        given[best] = true;
                        alloc[best]++;
                        leftover--;
                    }
                }
                int maxAttr = 10;
                try { if (Campaign.Current != null && Campaign.Current.Models != null && Campaign.Current.Models.CharacterDevelopmentModel != null) maxAttr = Campaign.Current.Models.CharacterDevelopmentModel.MaxAttribute; } catch { }
                CharacterAttribute[] attrs = { DefaultCharacterAttributes.Vigor, DefaultCharacterAttributes.Control, DefaultCharacterAttributes.Endurance };
                string[] attrNames = { "活力", "控制", "耐力" };
                int actualAttr = 0;
                for (int i = 0; i < 3; i++)
                {
                    if (alloc[i] <= 0) continue;
                    CharacterAttribute attr = attrs[i];
                    if (attr == null) { MeritDebug.Log("晋升", "属性折算跳过：属性对象为空 " + attrNames[i]); continue; }
                    int cur = 0;
                    try { cur = hero.GetAttributeValue(attr); } catch { }
                    int give = Math.Min(alloc[i], Math.Max(0, maxAttr - cur));
                    if (give > 0)
                    {
                        dev.AddAttribute(attr, give, false);
                        actualAttr += give;
                        MeritDebug.Log("晋升", string.Format("属性折算: {0} +{1}（{2}→{3}，权重{4}，分配{5}）", attrNames[i], give, cur, cur + give, weights[i], alloc[i]));
                    }
                    else MeritDebug.Log("晋升", string.Format("属性折算: {0} 已达上限 {1}，未发 {2} 点", attrNames[i], maxAttr, alloc[i]));
                }
                var ordered = new List<KeyValuePair<string, int>>();
                for (int i = 0; i < RetainerConstants.BattleSkillIds.Length; i++)
                {
                    string id = RetainerConstants.BattleSkillIds[i];
                    ordered.Add(new KeyValuePair<string, int>(id, RetainerProgression.GetLevel(veteran, id)));
                }
                ordered.Sort(delegate (KeyValuePair<string, int> a, KeyValuePair<string, int> b)
                {
                    int c = b.Value.CompareTo(a.Value);
                    if (c != 0) return c;
                    return BattleSkillPriority(a.Key).CompareTo(BattleSkillPriority(b.Key));
                });
                int remainingFocus = focusPoints;
                int actualFocus = 0;
                for (int i = 0; i < ordered.Count && remainingFocus > 0; i++)
                {
                    string skillId = ordered[i].Key;
                    SkillObject skill = FindSkillObject(skillId);
                    if (skill == null) { MeritDebug.Log("晋升", "专精折算跳过：找不到技能 " + skillId); continue; }
                    int curFocus = 0;
                    try { curFocus = dev.GetFocus(skill); } catch { }
                    int give = Math.Min(remainingFocus, Math.Max(0, 5 - curFocus));
                    if (give <= 0) continue;
                    dev.AddFocus(skill, give, false);
                    remainingFocus -= give;
                    actualFocus += give;
                    MeritDebug.Log("晋升", string.Format("专精折算: {0} +{1}（{2}→{3}，技能等级{4}）", skillId, give, curFocus, curFocus + give, ordered[i].Value));
                }
                MeritDebug.Log("晋升", string.Format(
                    "亲兵折算点自动分配: 八项合计={0} ⇒ 属性点请求{1}/实际{2}（活力权重{3} 控制权重{4} 耐力权重{5}）；专精点请求{6}/实际{7}{8}",
                    total, attrPoints, actualAttr, weightVigor, weightControl, weightEndurance, focusPoints, actualFocus,
                    remainingFocus > 0 ? string.Format("（余 {0} 点未发：8项已满5或技能缺失）", remainingFocus) : ""));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("ApplyRetainerConversionPoints异常: {0}", ex.Message));
            }
        }

        private static int CountHeroPerks(Hero hero)
        {
            int n = 0;
            try
            {
                if (hero == null || PerkObject.All == null) return 0;
                foreach (PerkObject perk in PerkObject.All)
                    if (perk != null && hero.GetPerkValue(perk)) n++;
            }
            catch { }
            return n;
        }

        /// <summary>
        /// P3：按当前技能等级自动补选 Perk。反射直接调用原生私有 HeroDeveloper.SelectPerks，
        /// 绕过 HeroDeveloperPatch 对 squire_ 的 DevelopCharacterStats 前缀（不重复花未分配点）。
        /// 备选 Perk 由原版模型随机；不广播事件/不刷新界面。
        /// </summary>
        private static void SelectPerksForRetainer(Hero hero, VeteranRecord veteran)
        {
            try
            {
                if (hero == null || hero.HeroDeveloper == null)
                {
                    MeritDebug.Log("晋升", "Perk补选跳过：HeroDeveloper为空");
                    return;
                }
                int before = CountHeroPerks(hero);
                MethodInfo selectPerks = typeof(HeroDeveloper).GetMethod("SelectPerks", BindingFlags.Instance | BindingFlags.NonPublic);
                if (selectPerks == null)
                {
                    MeritModSubModule.LogError("亲兵Perk补选失败：无法反射 HeroDeveloper.SelectPerks", new MissingMethodException("HeroDeveloper.SelectPerks"));
                    return;
                }
                selectPerks.Invoke(hero.HeroDeveloper, null);
                int after = CountHeroPerks(hero);
                MeritDebug.Log("晋升", string.Format(
                    "Perk补选完成: 新增 {0} 个（{1}→{2}）｜备选Perk随机、无界面刷新事件",
                    after - before, before, after));
            }
            catch (TargetInvocationException tie)
            {
                MeritModSubModule.LogError("亲兵Perk补选异常（反射调用内部异常）", tie.InnerException ?? tie);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵Perk补选异常", ex);
            }
        }

        private static ItemObject FindItemObject(string itemId)
        {
            try
            {
                if (string.IsNullOrEmpty(itemId)) return null;
                return Game.Current?.ObjectManager?.GetObject<ItemObject>(itemId);
            }
            catch { return null; }
        }

        private static ItemModifier FindItemModifier(string modifierId)
        {
            try
            {
                if (string.IsNullOrEmpty(modifierId)) return null;
                return Game.Current?.ObjectManager?.GetObject<ItemModifier>(modifierId);
            }
            catch { return null; }
        }

        /// <summary>
        /// P3：把亲兵当前 RetainerEquipment 写入新 Hero 的战斗装备（不触碰民用/潜行，不从组池重复扣）。
        /// 空槽保持为空；物品/修饰解析失败的槽记日志跳过；完成后清空 record.RetainerEquipment（已转出）。
        /// </summary>
        private static void ApplyInheritedRetainerEquipment(Hero hero, VeteranRecord veteran)
        {
            try
            {
                if (hero == null || veteran == null) return;
                List<RetainerEquipSlot> slots = veteran.RetainerEquipment;
                if (slots == null || slots.Count == 0)
                {
                    MeritDebug.Log("晋升", "装备继承：亲兵 RetainerEquipment 为空，保留新英雄模板默认装备");
                    return;
                }
                var battleEq = new Equipment(Equipment.EquipmentType.Battle);
                int built = 0, missItem = 0, missModifier = 0;
                for (int i = 0; i < slots.Count; i++)
                {
                    RetainerEquipSlot s = slots[i];
                    if (s == null || s.Slot < 0 || s.Slot >= 12 || string.IsNullOrEmpty(s.ItemId)) continue;
                    ItemObject item = FindItemObject(s.ItemId);
                    if (item == null)
                    {
                        missItem++;
                        MeritDebug.Log("晋升", string.Format("装备继承跳过槽{0}：物品不存在 {1}", s.Slot, s.ItemId));
                        continue;
                    }
                    ItemModifier modifier = null;
                    string modId = RetainerPoolService.NormalizeModifierId(s.ModifierId);
                    if (!string.IsNullOrEmpty(modId))
                    {
                        modifier = FindItemModifier(modId);
                        if (modifier == null)
                        {
                            missModifier++;
                            MeritDebug.Log("晋升", string.Format("装备继承槽{0}：修饰不存在 {1}，仅继承物品本体 {2}", s.Slot, modId, s.ItemId));
                        }
                    }
                    try
                    {
                        battleEq[(EquipmentIndex)s.Slot] = new EquipmentElement(item, modifier);
                        built++;
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("装备继承槽{0}写入Equipment异常: {1}", s.Slot, ex.Message));
                    }
                }
                bool applied = false;
                if (built > 0)
                {
                    applied = ApplyBattleEquipmentToHero(hero, battleEq, "继承亲兵");
                    MeritDebug.Log("晋升", string.Format("装备继承: 组装{0}槽，应用={1}（物品缺失{2}，修饰缺失{3}）", built, applied ? "成功" : "失败", missItem, missModifier));
                }
                else
                {
                    MeritDebug.Log("晋升", string.Format("装备继承: 无可解析装备（物品缺失{0}，修饰缺失{1}），保留模板默认装备", missItem, missModifier));
                }
                // 已转出：无论成功与否都清空，避免晋升后的档案仍挂着亲兵装备可被再次退回池
                veteran.RetainerEquipment = new List<RetainerEquipSlot>();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("亲兵装备继承异常", ex);
                try { veteran.RetainerEquipment = new List<RetainerEquipSlot>(); } catch { }
            }
        }

        /// <summary>把一件 Battle Equipment 应用到 Hero（只动 BattleEquipment 与 FirstBattleEquipment 镜像，不覆盖民用/潜行）。</summary>
        private static bool ApplyBattleEquipmentToHero(Hero hero, Equipment sourceEq, string label)
        {
            try
            {
                if (hero == null || sourceEq == null) return false;
                Equipment battleClone = CloneEquipment(sourceEq);
                if (battleClone == null) return false;
                CopyEquipmentSlots(sourceEq, battleClone);
                SetEquipmentType(battleClone, Equipment.EquipmentType.Battle);
                bool applied = false;
                try
                {
                    MethodInfo setter = typeof(Hero).GetMethod("set__battleEquipment", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (setter != null)
                    {
                        setter.Invoke(hero, new object[] { battleClone });
                        applied = true;
                        MeritDebug.Log("晋升", label + "：反射替换 BattleEquipment 成功");
                    }
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", label + "：反射替换 BattleEquipment 异常: " + ex.Message);
                }
                if (!applied)
                {
                    try
                    {
                        Equipment current = hero.BattleEquipment;
                        if (current != null)
                        {
                            for (int i = 0; i < 12; i++)
                            {
                                try { current[i] = sourceEq[i]; } catch { }
                            }
                            applied = true;
                            MeritDebug.Log("晋升", label + "：回退为逐槽写入 BattleEquipment 成功");
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", label + "：逐槽写入 BattleEquipment 异常: " + ex.Message);
                    }
                }
                if (applied)
                {
                    try { LogEquipmentSlots(label + "-Battle", hero.BattleEquipment); } catch { }
                    try
                    {
                        CharacterObject charObj = hero.CharacterObject;
                        Equipment charBattleEq = SafeGetFirstEquipment(charObj, Equipment.EquipmentType.Battle, label);
                        if (charObj != null && charBattleEq != null && hero.BattleEquipment != null)
                        {
                            if (IsEquipmentSharedWithTemplate(charObj, charBattleEq, Equipment.EquipmentType.Battle))
                                MeritDebug.Log("晋升", "跳过同步 FirstBattleEquipment：与兵种模板共享同一对象");
                            else
                                charBattleEq.FillFrom(hero.BattleEquipment);
                        }
                    }
                    catch (Exception ex) { MeritDebug.Log("晋升", label + "：同步 FirstBattleEquipment 异常: " + ex.Message); }
                }
                return applied;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", label + "：ApplyBattleEquipmentToHero 异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 应用装备码到Hero的三套装备（Battle/Civilian/Stealth）
        /// 使用反射直接替换Equipment对象，绕过IsItemFitsToSlot验证
        /// 装备码来自百科界面的EquipmentCode（CharacterTableauWidget绑定）
        /// </summary>
        private static void ApplyEquipmentCode(Hero hero, string equipmentCode)
        {
            try
            {
                if (hero == null)
                {
                    MeritDebug.Log("晋升", "ApplyEquipmentCode: Hero为null");
                    return;
                }

                // 从equipmentCode创建Equipment（使用原生静态方法CreateFromEquipmentCode）
                Equipment newEquipment = null;
                try
                {
                    newEquipment = Equipment.CreateFromEquipmentCode(equipmentCode);
                    MeritDebug.Log("晋升", "装备解析: CreateFromEquipmentCode成功");
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", string.Format("装备解析: CreateFromEquipmentCode异常: {0}", ex.Message));
                }

                // 后备：反射调用（防止方法签名变化）
                if (newEquipment == null)
                {
                    try
                    {
                        var fromCodeMethod = typeof(Equipment).GetMethod("CreateFromEquipmentCode",
                            BindingFlags.Public | BindingFlags.Static);
                        if (fromCodeMethod != null)
                        {
                            newEquipment = fromCodeMethod.Invoke(null, new object[] { equipmentCode }) as Equipment;
                            MeritDebug.Log("晋升", "装备解析: 反射调用CreateFromEquipmentCode成功");
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("装备解析: 反射调用异常: {0}", ex.Message));
                    }
                }

                if (newEquipment == null)
                {
                    MeritDebug.Log("晋升", "ApplyEquipmentCode: 无法从code创建Equipment");
                    return;
                }

                // 输出源装备的槽位内容（验证用）
                MeritDebug.Log("晋升", string.Format("源装备code: {0}",
                    equipmentCode.Substring(0, System.Math.Min(60, equipmentCode.Length))));
                LogEquipmentSlots("源装备", newEquipment);

                // 方案A：反射直接替换Hero的三套Equipment对象（推荐，绕过槽位验证）
                bool directReplaceOk = ReplaceHeroEquipmentDirectly(hero, newEquipment);

                if (directReplaceOk)
                {
                    MeritDebug.Log("晋升", "装备已通过反射替换BattleEquipment");
                    // 验证替换结果
                    LogEquipmentSlots("替换后-Battle", hero.BattleEquipment);
                }
                else
                {
                    // 方案B：后备——槽位复制到BattleEquipment
                    MeritDebug.Log("晋升", "反射替换失败，回退到槽位复制");
                    try
                    {
                        var currentEq = hero.BattleEquipment;
                        if (currentEq != null)
                        {
                            int successCount = 0;
                            for (int i = 0; i < 12; i++)
                            {
                                try
                                {
                                    var item = newEquipment[i];
                                    if (item.Item != null)
                                    {
                                        currentEq[i] = item;
                                        successCount++;
                                    }
                                }
                                catch { }
                            }
                            MeritDebug.Log("晋升", string.Format("槽位复制完成: 成功{0}/12槽", successCount));
                            LogEquipmentSlots("槽位复制后-Battle", hero.BattleEquipment);
                        }
                        else
                        {
                            MeritDebug.Log("晋升", "槽位复制失败: BattleEquipment为null");
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("槽位复制异常: {0}", ex.Message));
                    }
                }

                // ★ 关键修复：同步CharacterObject的FirstBattleEquipment/FirstCivilianEquipment/FirstStealthEquipment
                // 装备界面的_partyInitialEquipment记录的是FirstXxxEquipment，Reset时也恢复FirstXxxEquipment
                // 我们只替换了Hero.BattleEquipment，但FirstBattleEquipment还是兵种模板的旧装备
                // 导致刚建立的侍从Reset时恢复旧装备（或空装备），装备消失
                // 经历游戏时间后原生逻辑自动同步两者，所以正常
                //
                // ⭐⭐  深夜（维护者实测"衣服位置透明、能看到背后"+ 排查到底）：
                //   ⚠️⚠️ 下面那句 `FillFrom` 是**就地写对象**，而 `CharacterObject` 的装备**可能是和兵种模板共享的**！
                //   反编译铁证：`BasicCharacterObject.cs:173-176`
                //     `public void InitializeEquipmentsOnLoad(BasicCharacterObject character) { _equipmentRoster = character._equipmentRoster; }`
                //   —— 以及 `:309`（`_equipmentRoster = originCharacter._equipmentRoster;`）都是**引用赋值**；
                //   而 `FirstBattleEquipment => AllEquipments.FirstOrDefaultQ(e => e.IsBattle)`（`:108`）
                //   就是**从那个共享 roster 里取出来的 Equipment 对象**。
                //   ⇒ 就地写它 = **把整个兵种的装备模板覆盖成"这个英雄身上那几件"** ❌
                //     表现 = 该兵种**所有人**的装备都缺件/看不见（与场景无关）、玩家自己不带那个兵种所以没事。
                //   ⇒ 现在：**先判"是不是共享对象"，共享就一律跳过**（交给原生自己同步，`:1090` 那条注释也说了原生会同步），
                //     只有确实不共享时才就地写。**跳过也打日志**（绝不静默让位）。
                try
                {
                    var charObj = hero.CharacterObject;
                    if (charObj != null)
                    {
                        int synced = 0, skipped = 0;

                        // 同步战斗装备（安全取值：FirstXxxEquipment getter 自身可能抛空引用）
                        Equipment charBattleEq = SafeGetFirstEquipment(charObj, Equipment.EquipmentType.Battle, "同步");
                        if (hero.BattleEquipment != null && charBattleEq != null)
                        {
                            if (IsEquipmentSharedWithTemplate(charObj, charBattleEq, Equipment.EquipmentType.Battle))
                            {
                                skipped++;
                                MeritDebug.Log("晋升", "⚠️ 跳过同步 BattleEquipment：它与兵种模板**共享同一对象** ⇒ 就地写会污染整个兵种（装备透明/缺件的根因）");
                            }
                            else
                            {
                                charBattleEq.FillFrom(hero.BattleEquipment);
                                synced++;
                            }
                        }
                        // 同步民用装备
                        Equipment charCivilianEq = SafeGetFirstEquipment(charObj, Equipment.EquipmentType.Civilian, "同步");
                        if (hero.CivilianEquipment != null && charCivilianEq != null)
                        {
                            if (IsEquipmentSharedWithTemplate(charObj, charCivilianEq, Equipment.EquipmentType.Civilian))
                            {
                                skipped++;
                                MeritDebug.Log("晋升", "⚠️ 跳过同步 CivilianEquipment：与兵种模板共享同一对象（同上）");
                            }
                            else
                            {
                                charCivilianEq.FillFrom(hero.CivilianEquipment);
                                synced++;
                            }
                        }
                        // 同步潜行装备
                        Equipment charStealthEq = SafeGetFirstEquipment(charObj, Equipment.EquipmentType.Stealth, "同步");
                        if (hero.StealthEquipment != null && charStealthEq != null)
                        {
                            if (IsEquipmentSharedWithTemplate(charObj, charStealthEq, Equipment.EquipmentType.Stealth))
                            {
                                skipped++;
                                MeritDebug.Log("晋升", "⚠️ 跳过同步 StealthEquipment：与兵种模板共享同一对象（同上）");
                            }
                            else
                            {
                                charStealthEq.FillFrom(hero.StealthEquipment);
                                synced++;
                            }
                        }

                        MeritDebug.Log("晋升", string.Format("已同步CharacterObject的FirstEquipment: {0}/3套（因共享模板而跳过 {1} 套）", synced, skipped));
                    }
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("晋升", string.Format("同步FirstEquipment异常: {0}", ex.Message));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("ApplyEquipmentCode异常: {0}", ex.Message));
            }
        }

        /// <summary>
        /// 通过反射直接替换Hero的三套Equipment对象
        /// 使用set__battleEquipment / set__civilianEquipment / set__stealthEquipment（internal setter）
        /// </summary>
        private static bool ReplaceHeroEquipmentDirectly(Hero hero, Equipment sourceEq)
        {
            try
            {
                var heroType = typeof(Hero);
                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

                // 查找装备的setter（自动属性的internal setter）
                var battleSetter = heroType.GetMethod("set__battleEquipment", flags);
                var civilianSetter = heroType.GetMethod("set__civilianEquipment", flags);

                if (battleSetter == null)
                {
                    MeritDebug.Log("晋升", "反射替换: 未找到BattleEquipment setter");
                    return false;
                }

                // 1. 设置战斗装备（玩家选择的）
                Equipment battleClone = CloneEquipment(sourceEq);
                CopyEquipmentSlots(sourceEq, battleClone);
                SetEquipmentType(battleClone, Equipment.EquipmentType.Battle);
                battleSetter.Invoke(hero, new object[] { battleClone });
                MeritDebug.Log("晋升", "反射替换: BattleEquipment已设置");

                // 2. 使用装备面板已识别的民用装备（面板加载时已保存，避免重复反射读取）
                //    如果兵种没有真民用装备（假民用被过滤），从玩家主英雄获取一套
                if (civilianSetter != null)
                {
                    try
                    {
                        Equipment civilianEq = null;
                        string source = "玩家主英雄";

                        if (civilianEq == null && Hero.MainHero != null)
                        {
                            civilianEq = Hero.MainHero.CivilianEquipment;
                            source = "玩家主英雄";
                        }

                        if (civilianEq != null)
                        {
                            var civilianClone = CloneEquipment(civilianEq);
                            SetEquipmentType(civilianClone, Equipment.EquipmentType.Civilian);
                            civilianSetter.Invoke(hero, new object[] { civilianClone });
                            MeritDebug.Log("晋升", string.Format("反射替换: CivilianEquipment已设置（{0}）", source));
                            LogEquipmentSlots("民用装备", civilianClone);
                        }
                        else
                        {
                            MeritDebug.Log("晋升", "反射替换: 无可用民用装备，CivilianEquipment保持默认");
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("晋升", string.Format("反射替换: 设置CivilianEquipment异常: {0}", ex.Message));
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("反射替换异常: {0}", ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 克隆Equipment对象（优先用Clone方法，后备用FillFrom）
        /// </summary>
        /// <summary>
        /// ⭐⭐  深夜新增：这套装备**是不是与兵种模板共享同一个对象**。
        ///
        /// 【为什么必须有这个判据】反编译铁证：
        /// · `BasicCharacterObject.cs:173-176`
        ///   `public void InitializeEquipmentsOnLoad(BasicCharacterObject character) { _equipmentRoster = character._equipmentRoster; }`
        /// · `BasicCharacterObject.cs:309`：`_equipmentRoster = originCharacter._equipmentRoster;`
        /// ⇒ `CharacterObject` 的 `_equipmentRoster` 是**从兵种模板引用赋值**来的；
        ///   而 `FirstBattleEquipment => AllEquipments.FirstOrDefaultQ(e => e.IsBattle)`（`:108`）
        ///   返回的就是**那个共享 roster 里的 Equipment 对象**。
        /// ⇒ **就地写它 = 改整个兵种的装备模板**（表现为该兵种所有人装备缺件 / 看不见，与场景无关）。
        ///
        /// 判据：拿**兵种模板**（`CharacterObject.OriginalCharacter`）的同类装备做**引用比较**。
        /// ⚠️ 模板取不到（null）时返回 false（= 允许写，保持原行为）；任何异常同样返回 false ——
        ///   宁可退回旧行为，也不凭空跳过（不过一旦跳过**一定会打日志**，不静默）。
        /// </summary>
        /// <summary>安全取 CharacterObject 的三套初次装备（getter 自身可能因模板/Culture/空表抛异常，绝不让它炸晋升）。</summary>
        private static Equipment SafeGetFirstEquipment(CharacterObject c, Equipment.EquipmentType type, string where)
        {
            if (c == null) return null;
            try
            {
                if (type == Equipment.EquipmentType.Battle) return c.FirstBattleEquipment;
                if (type == Equipment.EquipmentType.Civilian) return c.FirstCivilianEquipment;
                if (type == Equipment.EquipmentType.Stealth) return c.FirstStealthEquipment;
                return null;
            }
            catch (Exception ex)
            {
                string sid = "?"; bool isHero = false;
                try { sid = c.StringId ?? "?"; isHero = c.IsHero; } catch { }
                MeritDebug.Log("晋升", "[安全取值] 取 " + type + " 装备失败（" + where + "）：char=" + sid + " IsHero=" + isHero + " → 按 null 跳过（" + ex.GetType().Name + ": " + ex.Message + "）");
                return null;
            }
        }

        /// <summary>安全调用一次 Campaign 内部 tick（手动反射调 Campaign.Tick 曾触发 LeaveSettlementAction.ApplyForParty 空引用）。一次失败不影响后续步骤。</summary>
        private static void SafeInvokeTick(MethodInfo method, object target, object[] args, string label)
        {
            if (method == null) return;
            try
            {
                method.Invoke(target, args);
                MeritDebug.Log("晋升", "已调用" + label);
            }
            catch (Exception ex)
            {
                Exception inner = ex;
                if (ex is TargetInvocationException && ex.InnerException != null) inner = ex.InnerException;
                MeritDebug.Log("晋升", label + " 异常（已隔离继续）：" + inner.GetType().Name + ": " + inner.Message);
            }
        }

        private static bool IsEquipmentSharedWithTemplate(CharacterObject charObj, Equipment eq, Equipment.EquipmentType type)
        {
            try
            {
                if (charObj == null || eq == null) return false;
                CharacterObject tpl = charObj.OriginalCharacter;
                if (tpl == null) return false;

                Equipment tplEq = SafeGetFirstEquipment(tpl, type, "模板 OriginalCharacter");
                if (tplEq == null) return false;
                return ReferenceEquals(eq, tplEq);
            }
            catch { return false; }
        }

        private static Equipment CloneEquipment(Equipment source)
        {
            try
            {
                var cloneMethod = typeof(Equipment).GetMethod("Clone",
                    BindingFlags.Public | BindingFlags.Instance);
                if (cloneMethod != null)
                    return cloneMethod.Invoke(source, null) as Equipment;
            }
            catch { }

            // 后备：创建新Equipment并FillFrom
            try
            {
                var clone = new Equipment();
                var fillMethod = typeof(Equipment).GetMethod("FillFrom",
                    BindingFlags.Public | BindingFlags.Instance);
                if (fillMethod != null)
                    fillMethod.Invoke(clone, new object[] { source });
                return clone;
            }
            catch { }

            return source; // 最后手段：直接返回源（共享引用，不推荐）
        }

        /// <summary>
        /// 用反射设置Equipment的_equipmentType字段
        /// 根治原版ResetEquipment因类型不匹配（Invalid）而跳过恢复的bug
        /// </summary>
        private static void SetEquipmentType(Equipment eq, Equipment.EquipmentType type)
        {
            try
            {
                var eqTypeField = typeof(Equipment).GetField("_equipmentType",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (eqTypeField != null)
                {
                    eqTypeField.SetValue(eq, type);
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("SetEquipmentType异常: {0}", ex.Message));
            }
        }

        /// <summary>
        /// 从源装备逐个槽位复制item和itemModifier到目标装备（保险，防止Clone丢失品质前缀）
        /// 直接操作EquipmentElement，绕过IsItemFitsToSlot验证
        /// </summary>
        private static void CopyEquipmentSlots(Equipment source, Equipment target)
        {
            if (source == null || target == null) return;

            try
            {
                int copied = 0;
                for (int i = 0; i < 12; i++)
                {
                    try
                    {
                        var sourceElem = source[i];
                        if (sourceElem.Item == null)
                            continue;

                        // 直接设置槽位的EquipmentElement（包含item和itemModifier）
                        target[i] = sourceElem;
                        copied++;
                    }
                    catch
                    {
                        // 单个槽位失败不影响其他槽位
                    }
                }
                MeritDebug.Log("晋升", string.Format("槽位保险复制: 成功{0}/12", copied));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("槽位保险复制异常: {0}", ex.Message));
            }
        }

        /// <summary>
        /// 输出装备每个槽位的物品名（调试验证用）
        /// </summary>
        private static void LogEquipmentSlots(string label, Equipment eq)
        {
            try
            {
                if (eq == null)
                {
                    MeritDebug.Log("晋升", string.Format("[装备验证] {0}: null", label));
                    return;
                }

                string[] slotNames = { "头", "身", "腿", "臂", "肩", "武器0", "武器1", "武器2", "武器3", "坐骑", "马铠", "旗帜" };
                var parts = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 12; i++)
                {
                    try
                    {
                        var elem = eq[i];
                        string itemName = elem.Item?.Name?.ToString() ?? "空";
                        string slotName = i < slotNames.Length ? slotNames[i] : ("槽" + i);
                        parts.Add(string.Format("{0}={1}", slotName, itemName));
                    }
                    catch
                    {
                        parts.Add("槽" + i + "=异常");
                    }
                }
                MeritDebug.Log("晋升", string.Format("[装备验证] {0}: {1}", label, string.Join(", ", parts)));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("[装备验证] {0} 输出异常: {1}", label, ex.Message));
            }
        }

        /// <summary>获取兵种主技能ID（简单映射）</summary>
        private static string GetPrimarySkillForTroop(CharacterObject troop)
        {
            string id = troop.StringId ?? "";
            if (id.Contains("archer") || id.Contains("marksman") || id.Contains("ranged"))
                return "Bow";
            if (id.Contains("cavalry") || id.Contains("horse") || id.Contains("lancer") || id.Contains("noble"))
                return "Riding";
            if (id.Contains("infantry") || id.Contains("footman") || id.Contains("recruit"))
                return "Athletics";
            return "OneHanded";
        }

        /// <summary>设置百科介绍。
        /// ⚠️ `introOverride`（ 新增，荣军院侍女用）：非空时**取代军事履历那一段**，
        ///   只保留自动生成的背景段 + 传进来的那句介绍 —— 侍女没有"入伍/服役"这回事。</summary>
        private static void SetEncyclopediaText(Hero hero, VeteranRecord veteran,
            string prefix, string suffix, CharacterObject troopChar, int promotionDay,
            string introOverride = null)
        {
            try
            {
                string cultureName = troopChar.Culture?.Name?.ToString() ?? "未知";
                string origin = veteran.OriginText ?? "未知来源";
                int battleCount = veteran.History?.Count(h => h.EntryType == 0) ?? 0;
                int namingCount = veteran.History?.Count(h => h.EntryType == 2) ?? 0;
                string playerName = Hero.MainHero?.Name?.ToString() ?? "主公";
                string promotionDate = FormatGameDate(promotionDay);
                string enlistDate = FormatGameDate(veteran.EnlistDay);
                // 家乡优先用数据字段（OriginSettlementId），来源文本只作兜底——不再直接把来源文本当地名
                string settlementName = ResolveSettlementNameById(veteran.OriginSettlementId);
                if (string.IsNullOrEmpty(settlementName))
                {
                    settlementName = ExtractSettlementFromOrigin(origin);
                }
                string enlistPlace = string.IsNullOrEmpty(settlementName) ? "途中" : settlementName;
                string hometownText = !string.IsNullOrEmpty(settlementName)
                    ? string.Format("家乡{0}", settlementName)
                    : "无父无母，流浪成长";

                // 0.7.0：背景在亲兵阶段已生成并存档（RetainerBackgroundText / Traits）；这里优先沿用档案，缺才现生成（旧档）
                SquireBackgroundGenerator.BackgroundResult bg = null;
                string bgText = veteran.RetainerBackgroundText;
                if (string.IsNullOrEmpty(bgText))
                {
                    bg = SquireBackgroundGenerator.Generate(SquireBackgroundGenerator.CultureIdOf(troopChar));
                    bgText = SquireBackgroundGenerator.BuildBackgroundParagraph(bg);
                }

                string recordText = string.Format(
                    "{0}（{1}），{2}人氏，{3}。\n" +
                    "早年于{4}在{5}被{6}招募入队，\n" +
                    "服役{7}天，历经大小{8}场战役，\n" +
                    "阵前杀敌{9}人，{10}{11}" +
                    "于{12}被{13}拔擢为侍从，自此忠心耿耿，随主征战。",
                    prefix, suffix, cultureName, hometownText,
                    enlistDate, enlistPlace, playerName,
                    veteran.ServiceDays, battleCount,
                    veteran.TotalKills,
                    veteran.TotalLordKills > 0 ? string.Format("阵斩敌将{0}员，", veteran.TotalLordKills) : "",
                    namingCount > 0 ? string.Format("曾{0}次受主公赐名，最终获名\"{1}\"。\n", namingCount, prefix) : "",
                    promotionDate, playerName);

                // 背景段生成失败时（保底 L3）只写正文，且不留多余空行
                // ⚠️ introOverride 非空 ⇒ 用调用方给的介绍**取代**军事履历段（侍女走这条）
                string body = string.IsNullOrEmpty(introOverride) ? recordText : introOverride;
                string bio = string.IsNullOrEmpty(bgText) ? body : bgText + "\n" + body;

                hero.EncyclopediaText = new TextObject(bio, null);
                // 特质：有亲兵档案存下的背景倾向 → 直接沿用（与背景文本一致）；否则用刚生成的结果
                if (veteran.RetainerBackgroundTraits != null && veteran.RetainerBackgroundTraits.Length > 0)
                    MeritMod.Retainer.RetainerBackgroundService.ApplyStoredTraits(hero, veteran);
                else
                    SquireBackgroundGenerator.ApplyTraits(hero, bg);
                MeritDebug.Log("晋升", string.IsNullOrEmpty(introOverride)
                    ? "百科介绍已设置（含背景故事）"
                    : "百科介绍已设置（含背景故事；正文用调用方给的介绍，无入伍段）");
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("设置百科异常: {0}", ex.Message));
            }
        }

        /// <summary>游戏天数转日期文本</summary>
        private static string FormatGameDate(int day)
        {
            try
            {
                var campaignTime = CampaignTime.Days(day);
                return campaignTime.ToString();
            }
            catch
            {
                return string.Format("第{0}天", day);
            }
        }

        /// <summary>
        /// 按定居点 StringId 取显示名（优先走数据字段，避免解析来源文本）。
        /// 取不到返回 null。
        /// </summary>
        private static string ResolveSettlementNameById(string settlementId)
        {
            if (string.IsNullOrEmpty(settlementId)) return null;
            try
            {
                Settlement s = Game.Current?.ObjectManager?.GetObject<Settlement>(settlementId);
                if (s == null)
                {
                    s = Settlement.FindAll(x => x != null && x.StringId == settlementId).FirstOrDefault();
                }
                if (s == null) return null;
                return s.Name?.ToString();
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("解析定居点名异常: {0}", ex.Message));
                return null;
            }
        }

        /// <summary>
        /// 从来源文本兜底提取定居点名；解析不出返回 null（**不再编造"未知之地"**）。
        /// 兼容四种现行格式：
        ///   「在{定居点}招募」/「在{定居点}酒馆招募」/「于{日期}在{定居点}招募」/「由{人}在{定居点}招募」
        /// 「由{人}沿途招募」「俘虏」等无定居点来源返回 null / 特殊值。
        /// </summary>
        private static string ExtractSettlementFromOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin)) return null;
            try
            {
                if (origin.Contains("俘虏")) return "俘虏营";

                // 取最后一个"在"之后的内容，再截到"招募"之前
                int start = origin.LastIndexOf("在", StringComparison.Ordinal);
                if (start < 0) return null;

                string tail = origin.Substring(start + 1);
                int end = tail.IndexOf("招募", StringComparison.Ordinal);
                if (end < 0) return null;      // 形如「由某人沿途招募」，本就没有定居点
                tail = tail.Substring(0, end).Trim();

                // 「波罗斯酒馆」→「波罗斯」
                if (tail.EndsWith("酒馆", StringComparison.Ordinal))
                {
                    tail = tail.Substring(0, tail.Length - 2).Trim();
                }

                return string.IsNullOrEmpty(tail) ? null : tail;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 【兜底日志】晋升时检查兵种模板的文化在「全部装备表」里有没有「贵族+儿童」模板。
        /// 没有 ⇒ 这位将来生孩子时原版会筛出空集（v1.3 直接 NRE、v1.4 拿到 null 后在赋值处 NRE）。
        /// ⚠️ 只报告、不改变行为：不改文化、不拦晋升；真正的崩溃由 `MeritChildbirthGuard` 兜住。
        /// </summary>
        private static void LogCultureChildRosterGap(Hero hero, CultureObject culture)
        {
            try
            {
                if (culture == null)
                {
                    MeritDebug.LogPermanent("晋升", string.Format(
                        "[晋升] ★文化为空★ {0}：兵种模板没有文化 ⇒ 将来生育会走兜底（MeritChildbirthGuard）",
                        SafeHeroName(hero)));
                    return;
                }

                bool male = false, female = false;
                var all = TaleWorlds.CampaignSystem.Extensions.MBEquipmentRosterExtensions.All;
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        MBEquipmentRoster r = all[i];
                        if (r == null || !ReferenceEquals(r.EquipmentCulture, culture)) continue;
#if VERSION_1_3
                        EquipmentFlags need = EquipmentFlags.IsNobleTemplate | EquipmentFlags.IsChildEquipmentTemplate;
                        if (!r.HasEquipmentFlags(need)) continue;
                        if (r.HasEquipmentFlags(EquipmentFlags.IsFemaleTemplate)) female = true;
                        else male = true;
#else
                        EquipmentCategories need = EquipmentCategories.IsLordTemplate | EquipmentCategories.IsChildEquipmentTemplate;
                        EquipmentCategories have = r.EquipmentCategories;
                        if (have == need) male = true;
                        else if (have == (need | EquipmentCategories.IsFemaleTemplate)) female = true;
#endif
                        if (male && female) break;
                    }
                }

                if (!male || !female)
                {
                    MeritDebug.LogPermanent("晋升", string.Format(
                        "[晋升] ★文化缺儿童装备表★ {0}｜文化={1}｜贵族+儿童表：男={2}/女={3} ⇒ 这位以后生孩子原版会筛空（已被生育兜底接住）",
                        SafeHeroName(hero), culture.StringId, male ? "有" : "无", female ? "有" : "无"));
                }
            }
            catch (Exception ex) { MeritDebug.Log("晋升", "文化装备表检查异常: " + ex.Message); }
        }

        private static string SafeHeroName(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : "(无名)"; } catch { return "(取名失败)"; }
        }

        /// <summary>
        /// 确定侍从出生地（BornSettlement）：
        /// 1) 优先用士兵被招募时所在的定居点（OriginSettlementId，建档时记录）；
        /// 2) 缺失/解析失败时，在兵种文化的所有定居点中随机取一个；
        /// 3) 都没有（如自定义文化无定居点）返回null，交原生模型处理。
        /// </summary>
        private static Settlement ResolveBornSettlement(VeteranRecord veteran, CultureObject culture)
        {
            // 1. 招募定居点
            try
            {
                if (!string.IsNullOrEmpty(veteran.OriginSettlementId))
                {
                    Settlement recruited = null;
                    try { recruited = Game.Current?.ObjectManager?.GetObject<Settlement>(veteran.OriginSettlementId); }
                    catch { }
                    if (recruited == null)
                    {
                        recruited = Settlement.FindAll(s => s != null && s.StringId == veteran.OriginSettlementId).FirstOrDefault();
                    }
                    if (recruited != null)
                    {
                        MeritDebug.Log("晋升", string.Format("出生地取招募定居点: {0}", recruited.StringId));
                        return recruited;
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log("晋升", string.Format("解析招募定居点异常: {0}", ex.Message)); }

            // 2. 本文化所有定居点随机（不硬编码文化/数量，动态适配DLC与其他mod文化）
            try
            {
                if (culture != null)
                {
                    var candidates = Settlement.FindAll(s => s != null && s.Culture == culture).ToList();
                    if (candidates.Count > 0)
                    {
                        Settlement pick = candidates[_rng.Next(candidates.Count)];
                        MeritDebug.Log("晋升", string.Format("无招募地，本文化({0})随机出生地: {1}（候选{2}个）",
                            culture.StringId, pick.StringId, candidates.Count));
                        return pick;
                    }
                    MeritDebug.Log("晋升", string.Format("文化{0}无任何定居点，BornSettlement=null", culture.StringId));
                }
            }
            catch (Exception ex) { MeritDebug.Log("晋升", string.Format("本文化随机出生地异常: {0}", ex.Message)); }

            return null;
        }

        /// <summary>从玩家部队移除1个该兵种</summary>
        private static void RemoveOneTroopFromParty(string troopId)
        {
            try
            {
                var roster = MobileParty.MainParty?.MemberRoster;
                if (roster == null) return;

                var troopChar = FindCharacterObject(troopId);
                if (troopChar == null) return;

                roster.AddToCounts(troopChar, -1, false);
                MeritDebug.Log("晋升", string.Format("从部队移除1人: {0}", troopId));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("晋升", string.Format("移除士兵异常: {0}", ex.Message));
            }
        }
        /// <summary>
        /// 晋升后待开启感谢对话的侍从队列（先进先出；由每帧驱动检测开启）。
        ///
        /// ⚠️⚠️ **必须是队列，不能是单槽**：原来是一个 `Hero _pendingThanksHero`，
        ///   而玩家常常**连着点好几个晋升** ⇒ 后一个直接把前一个**覆盖掉**，
        ///   只有最后一个能被感谢，前面几个悄悄丢失（实测：一局连点 6 次，只有最后 1 个进队列）。
        /// </summary>
        private static readonly List<Hero> _pendingThanksHeroes = new List<Hero>();

        /// <summary>队列长度（日志用）</summary>
        public static int PendingThanksCount
        {
            get { try { return _pendingThanksHeroes.Count; } catch { return 0; } }
        }

        /// <summary>
        /// 入队（去重；已死/已不在玩家队的直接丢弃）。
        /// ⚠️ `quiet: true` 用于**每帧重试**路径 —— 那里会把同一个 hero 放回队列，
        ///   不静音的话日志会被每帧刷爆。
        /// </summary>
        public static void SetPendingThanksHero(Hero hero, bool quiet = false)
        {
            try
            {
                if (hero == null || !hero.IsAlive) return;
                if (_pendingThanksHeroes.Contains(hero)) return;
                _pendingThanksHeroes.Add(hero);
                if (!quiet)
                    MeritDebug.Log("晋升", string.Format("感谢对话入队: {0}（队列 {1}）",
                        NameOf(hero), _pendingThanksHeroes.Count));
            }
            catch (Exception ex) { MeritModSubModule.LogError("SetPendingThanksHero异常", ex); }
        }

        /// <summary>取队首（顺带跳过已死 / 已不在玩家队的）；空队列返回 null</summary>
        public static Hero ConsumePendingThanksHero()
        {
            try
            {
                while (_pendingThanksHeroes.Count > 0)
                {
                    Hero h = _pendingThanksHeroes[0];
                    _pendingThanksHeroes.RemoveAt(0);
                    if (h == null || !h.IsAlive) continue;
                    return h;
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("ConsumePendingThanksHero异常", ex); }
            return null;
        }

        /// <summary>新战役清空（静态队列不随战役重置）</summary>
        public static void ClearPendingThanks()
        {
            try { _pendingThanksHeroes.Clear(); }
            catch (Exception ex) { MeritModSubModule.LogError("ClearPendingThanks异常", ex); }
        }

        private static string NameOf(Hero h)
        {
            try { return h.Name != null ? h.Name.ToString() : h.StringId; }
            catch { return "?"; }
        }
    }

}
