using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院 · 侍从驻留服务（模块2 第一步）
    ///
    /// 【定位】驻留者 = 荣军院的**私人头人 / 直控的村庄领导者**：
    ///   · 真·原生头人身份（`Occupation.Headman`），走原生名流体系（会出现在村庄场景/人物列表/招募栏位）
    ///   · 但**禁止发布任务**（见 MeritHallIssueBlocker）
    ///   · 用 `squire_` 前缀天然区分「侍从头人」与「普通头人」
    ///   · **不计入原生头人数量**（原生统计读 `CharacterObject.Occupation`，侍从那个仍是 Lord）⇒ 天然是"额外头人"
    ///
    /// 【唯一允许驻留的前提】侍从**本人进了玩家队伍**（`PartyBelongedTo == MainParty`）。
    ///   ⚠️ `SquirePartyMode` 的 0~7 与 9 **全部**是"侍从带着自己的队伍"的状态（`Follow` 也只是他的队在跟着玩家跑），
    ///      这些状态一律**不允许**驻留 ⇒ 因此驻留全程**不涉及销毁部队**（他本来就没有自己的部队）。
    ///
    /// 【驻留动作顺序（不能错）】见 Station()：
    ///   ① 从玩家队伍移出 → ② 进入荣军院 → ③ 设头人身份 → ④ Power 拉满（规避每天 2% 被抹除）
    ///
    /// 【依据（反编译 v1.4.8）】
    ///   · `Hero.SetNewOccupation`（Hero.cs:1278-1283）—— 唯一职业写入口，会发 HeroOccupationChangedEvent
    ///   · `Hero.AddPower`（Hero.cs:1296，public）
    ///   · `EnterSettlementAction.ApplyForCharacterOnly(Hero, Settlement)`（EnterSettlementAction.cs:96-100）
    ///     —— 内部就是 `hero.StayingInSettlement = settlement`（setter 自带 Add/RemoveHeroWithoutParty）
    ///   · `Hero.PartyBelongedTo`（判断"人在玩家队伍里"；原生同款用法见 DefaultHeroAgentLocationModel.cs:16）
    ///   · `MobileParty.MemberRoster.RemoveTroop(CharacterObject)`（原生同款见 DisableHeroAction.cs:19）
    ///   · 抹除分支：`NotablesCampaignBehavior.CheckAndMakeNotableDisappear`（:295-307），
    ///     触发条件是 `Power < NotableDisappearPowerLimit`（=100，DefaultNotablePowerModel.cs:41），
    ///     概率 `(100-Power)/100 × 0.02` ⇒ **Power 拉高即永不触发**
    /// </summary>
    public static class MeritHallStationService
    {
        /// <summary>驻留时给头人加到的 Power 下限。原生抹除阈值是 100（NotableDisappearPowerLimit），
        /// 留足余量避免被其它逻辑扣下去。</summary>
        private const float HeadmanPowerFloor = 150f;

        // ───────────────────────── 查询 ─────────────────────────

        /// <summary>该侍从档案是否处于驻留状态（给遍历 SquireManager.Squires 的地方用）</summary>
        public static bool IsStationed(SquireInfo info)
        {
            try
            {
                return info != null
                    && info.PartyModeRaw == (int)SquirePartyMode.Stationed
                    && !string.IsNullOrEmpty(info.StationedHallId);
            }
            catch { return false; }
        }

        /// <summary>该侍从是否处于驻留状态</summary>
        public static bool IsStationed(Hero hero)
        {
            try
            {
                SquireInfo info = SquireManager.GetSquireByHero(hero);
                return info != null
                    && info.PartyModeRaw == (int)SquirePartyMode.Stationed
                    && !string.IsNullOrEmpty(info.StationedHallId);
            }
            catch { return false; }
        }

        /// <summary>该英雄是否「荣军院侍从头人」（= 驻留中的侍从）。
        /// 这就是"区分侍从头人与普通头人"的唯一判定：<c>IsHeadman &amp;&amp; IsSquire</c>。</summary>
        public static bool IsHallHeadman(Hero hero)
        {
            try { return hero != null && hero.IsHeadman && SquireManager.IsSquire(hero); }
            catch { return false; }
        }

        // ───────────────── 驻留身份：头人栏位 vs 只当岗位（ 维护者定案，彻底解耦）─────────────────
        // 【背景】解耦之前：驻留 = 头人，"侍女"这个职位不是头人 ⇒ 凡"数头人"的地方都要
        //   调 `MeritHallMaidService.IsActiveMaid` 逐个把她挑出去（`GetStationedHeadmen` /
        //   `CountStationed` / 头人管理 UI / 酒馆面板各特判一次）。维护者  选定**彻底解耦**：
        //     · **头人**   = 驻留 ∧ 占**头人栏位**（进 Notables、吃平民+10% 产业 / 贵族军事增益、进头人管理 UI）；
        //     · **岗位人员** = 驻留 ∧ 只占**酒馆岗位**（站酒馆、出收入），**不占头人栏位**；
        //     · 两者**可独立**（只当头人 / 只当岗位 / 两者兼）。
        // 【收口】判据只在下面两处：`HasHeadmanSlot`（占不占栏位）与
        //   `MeritHallManager.GetStationedStaff`（全部驻留者）。**其余地方一律调它们，不再特判侍女。**

        /// <summary>
        /// 该驻留者**占不占头人栏位**（= 他算不算这份"头人"统计里的一位）。
        /// ⚠️ **唯一判据**，禁止在别处另写一份。
        /// </summary>
        public static bool HasHeadmanSlot(SquireInfo info)
        {
            return info != null && !info.IsStaffOnly;
        }

        /// <summary>该档案是不是「驻留头人」（驻留 ∧ 占头人栏位）。</summary>
        public static bool IsHeadmanStationed(SquireInfo info)
        {
            return IsStationed(info) && HasHeadmanSlot(info);
        }

        /// <summary>
        /// 把某位侍从的驻留身份**显式落库**：`asStaffOnly = true` ⇒ 只当岗位（不占头人栏位）。
        /// ⚠️ 唯一写入口 —— 驻留/落位/求职路径都走这里，避免各处直接写 `IsStaffOnly` 造成口径分叉。
        /// </summary>
        public static void SetHeadmanDuty(SquireInfo info, bool asStaffOnly)
        {
            if (info == null) return;
            info.IsStaffOnly = asStaffOnly;
        }

        /// <summary>某荣军院（或全部，hall 传 null）当前**占头人栏位的驻留者**数。
        /// 这就是每日日报里的 `驻留=N/栏位` 的那个 N。</summary>
        public static int CountStationedHeadmen(Settlement hall = null)
        {
            int n = 0;
            try
            {
                if (SquireManager.Squires == null) return 0;
                for (int i = 0; i < SquireManager.Squires.Count; i++)
                {
                    SquireInfo info = SquireManager.Squires[i];
                    if (info == null || string.IsNullOrEmpty(info.StationedHallId)) continue;
                    if (hall != null && info.StationedHallId != hall.StringId) continue;
                    if (!HasHeadmanSlot(info)) continue;   // 只当岗位的人不占栏位
                    n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>某荣军院（或全部，hall 传 null）当前**驻留总人数**（头人 + 只当岗位的人）。
        /// ⚠️ 与 `CountStationedHeadmen` 的分工：本方法是"院里住了几个人"（酒馆工作人员数的来源），
        ///   那个是"占了几个头人栏位"。混用会重现解耦前"侍女到底算不算"的老问题。</summary>
        public static int CountStationedAll(Settlement hall = null)
        {
            int n = 0;
            try
            {
                if (SquireManager.Squires == null) return 0;
                for (int i = 0; i < SquireManager.Squires.Count; i++)
                {
                    SquireInfo info = SquireManager.Squires[i];
                    if (info == null || string.IsNullOrEmpty(info.StationedHallId)) continue;
                    if (hall != null && info.StationedHallId != hall.StringId) continue;
                    n++;
                }
            }
            catch { }
            return n;
        }

        /// <summary>
        /// ⚠️ **兼容别名**：旧的"驻留人数"口径（解耦前 = 排除侍女的头人数）。
        /// 新代码请按语义显式选 `CountStationedHeadmen`（占栏位）或 `CountStationedAll`（住几个人）。
        /// </summary>
        public static int CountStationed(Settlement hall = null)
        {
            return CountStationedHeadmen(hall);
        }

        /// <summary>能否驻留。reason 为不能的原因（可直接给玩家看）</summary>
        public static bool CanStation(Hero hero, Settlement hall, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!SquireManager.IsSquire(hero)) { reason = "只有侍从可以驻留荣军院"; return false; }
            if (!hero.IsAlive) { reason = "该侍从已不在人世"; return false; }
            if (hero.IsPrisoner) { reason = "该侍从正处于被俘状态"; return false; }
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }
            if (IsStationed(hero)) { reason = "该侍从已经在荣军院驻留中"; return false; }

            // ⚠️ 唯一允许：本人就在玩家队伍里（没有自己的部队）
            if (hero.PartyBelongedTo != MobileParty.MainParty)
            {
                reason = "该侍从正带着自己的部队。请先解除带队（让他回到你的队伍）再驻留。";
                return false;
            }

            // ⭐ **栏位校验（唯一出口）**：驻留即占头人栏位 ⇒ 满了不能再派。
            // ⚠️ 此前的坑：`GetSquireSlots`(5/10/15) 只在面板 / 村庄菜单 / 日志里**显示**，
            //    派驻路径一路放行 ⇒ 1 级院能被塞进任意多个平民头人（贵族栏位另有
            //    `CanBeNobleHeadman` 把关，所以只有"平民头人数"失守）。
            // ⚠️ 存量超编不动：只挡新增，不赶人（与驻军上限、护民队超编同一纪律）。
            MeritHallRecord hallRec = MeritHallManager.FindHall(hall);
            if (hallRec == null) { reason = "找不到这座荣军院的记录"; return false; }
            int hallSlots = MeritHallManager.GetSquireSlots(hallRec.Level);
            int hallStationed = MeritHallManager.GetStationedHeadmen(hall).Count;
            if (hallStationed >= hallSlots)
            {
                reason = string.Format("头人栏位已满（{0}/{1}），先扩建荣军院才能再安排人", hallStationed, hallSlots);
                return false;
            }
            return true;
        }

        // ───────────────────────── 驻留 / 召回 ─────────────────────────

        /// <summary>
        /// 自愈：确保驻留头人的支持者始终是玩家家族。
        /// 原生每日 tick（`NotablesCampaignBehavior.UpdateNotableSupport`）按「与原支持家族领袖的关系」
        /// 随机清空支持者（概率 `(50-r)/500`），清空后同一天还会遍历其他家族尝试投靠。
        /// 我们晋升时已把侍从与玩家关系设为 100 ⇒ 原生公式恒为假，正常永不触发；
        /// 本方法只兜「玩家误点解除约定对话」等意外路径。返回被修正的人数。
        /// </summary>
        public static int EnsureStationedSupporters()
        {
            int fixedCount = 0;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires)
                {
                    if (info == null || !IsStationed(info)) continue;
                    // ⭐  解耦后：只有**占头人栏位**的人才是权贵，才要保支持者；
                    //   只当酒馆岗位的人（如侍女）不进 Notables ⇒ 没有 SupporterOf 这回事。
                    if (!HasHeadmanSlot(info)) continue;
                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;
                    try
                    {
                        if (hero.SupporterOf != Clan.PlayerClan)
                        {
                            hero.SupporterOf = Clan.PlayerClan;
                            fixedCount++;
                            MeritDebug.Log("荣军院", string.Format(
                                "支持者自愈：{0} 的支持者被重置为玩家家族", hero.StringId));
                        }
                    }
                    catch { /* 单个失败不影响其余 */ }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureStationedSupporters异常", ex);
            }
            return fixedCount;
        }

        /// <summary>
        /// 驻留：把侍从变成荣军院的私人头人。
        /// ⚠️ 步骤顺序不能改（先把人从玩家队伍移出，再进定居点，最后改身份）。
        /// </summary>
        public static bool Station(Hero hero, Settlement hall, out string reason)
        {
            if (!CanStation(hero, hall, out reason)) return false;

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            try
            {
                // ① 从玩家队伍移出（他本来就没有自己的部队，所以无需 DestroyPartyAction）
                MobileParty.MainParty.MemberRoster.RemoveTroop(hero.CharacterObject);

                // ② ⚠️⚠️ 必须**先改身份、再进定居点**！顺序反了头人就进不了 Settlement.Notables（招募栏位也不会出现）。
                //    原因：`Settlement.AddHeroWithoutParty` 内部会调 `CollectNotablesToCache()`，
                //    它按 `item.IsNotable` 过滤（Settlement.cs:933-943）。若先驻留，那一刻 Occupation 还是 Lord ⇒ 不进 Notables；
                //    而 `SetNewOccupation` 自己**不会**触发 Notables 重建（只有 Add/RemoveHeroWithoutParty 会）。
                hero.SetNewOccupation(Occupation.Headman);

                // ③ 进入荣军院（= hero.StayingInSettlement = hall；setter 自动 AddHeroWithoutParty
                //    → CollectNotablesToCache，此刻 IsNotable 已为 true ⇒ 正确进入 Notables / 招募栏位）
                EnterSettlementAction.ApplyForCharacterOnly(hero, hall);

                // ④ 加固：Power 拉高 ⇒ 永不进入「名流消失」分支（每天 2% 抹除）
                //    HomeSettlement 由原生 Hero.UpdateHomeSettlement 依 IsNotable + CurrentSettlement 自动设置，
                //    这里不动它（避免额外风险）。
                try
                {
                    if (hero.Power < HeadmanPowerFloor) hero.AddPower(HeadmanPowerFloor - hero.Power);
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("MeritHallStationService 加固Power异常", ex);
                }

                // ④-2 支持者固定为玩家家族：头人属权贵（`IsNotable` 含 Headman），若留 null，
                //      反会被原生每日 tick 遍历 NonBanditFactions 分配给别的家族。
                //      设成玩家家族后，原生流失公式 `(50-r)/500` 在关系 100 时恒为假 ⇒ 永远不变。
                try
                {
                    hero.SupporterOf = Clan.PlayerClan;
                    MeritDebug.Log("荣军院", string.Format("设置支持者=玩家家族（与玩家关系={0}）",
                        (int)hero.GetRelation(Clan.PlayerClan.Leader)));
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("MeritHallStationService 设置支持者异常", ex);
                }

                // ⑤ 落库状态
                info.StationedHallId = hall.StringId;
                info.PartyModeRaw = (int)SquirePartyMode.Stationed;

                MeritDebug.Log("荣军院", string.Format("{0} 已驻留荣军院 {1}，成为私人头人（Power={2:F0}）",
                    hero.StringId, hall.StringId, hero.Power));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已驻留荣军院，成为这里的头人。", hero.Name)));
                return true;
            }
            catch (Exception ex)
            {
                reason = "驻留过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.Station异常", ex);
                return false;
            }
        }

        // ───────────────────── 头人身份（**唯一出口** ·  收口）─────────────────────

        /// <summary>
        /// 本院现在还能不能再封一位**贵族**头人（= 三级院 + 贵族栏位未满）。
        /// ⚠️ **唯一出口** —— 侍从对话的选项条件、村庄菜单、头人管理面板**一律调它**，禁止各写一份。
        /// </summary>
        public static bool CanBeNobleHeadman(Settlement hall, out string reason)
        {
            reason = null;
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }
            MeritHallRecord rec = MeritHallManager.FindHall(hall);
            if (rec == null) { reason = "找不到这座荣军院的记录"; return false; }
            int slots = MeritHallManager.GetNobleSlots(rec.Level);
            if (slots <= 0) { reason = "贵族栏位要三级荣军院才有，先扩建吧"; return false; }
            int nobles = MeritHallManager.CountNobleHeadmen(hall);
            if (nobles >= slots) { reason = string.Format("贵族栏位已满（{0}/{1}）", nobles, slots); return false; }
            return true;
        }

        /// <summary>
        /// 切换某位驻留头人的身份（平民 ⇄ 贵族）—— **身份的唯一出口**（ 收口）。
        ///
        /// 【为什么要收口】改之前"设/换身份"写在**两处**：驻留那一刻在侍从对话行为里直接
        ///   `info.IsNobleHeadman = _pendingNobleStation`（**无任何校验**），切换那一刻在村庄菜单的私有方法里
        ///   （自带贵族栏位校验）⇒ 同一件事两套口径；而且新增入口只要"忘了设"，新头人就会**静默按平民**
        ///   （不报错、不提示 —— 典型的"接口不一导致状态不一致"）。现在一律走这里：
        ///   **栏位校验 / 日志 / 屏幕提示全在本方法内**。
        /// </summary>
        /// <param name="hall">他驻留的那座荣军院（**由调用方传入**：村庄菜单与对话都知道当前村，
        /// 免得再写一处"按 id 反查院"的旁路）</param>
        public static bool SetHeadmanIdentity(Hero hero, Settlement hall, bool asNoble, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!IsStationed(hero)) { reason = "该侍从并未驻留荣军院（头人身份只在当值这一刻才有意义）"; return false; }
            if (hall == null || !MeritHallManager.IsMeritHall(hall)) { reason = "这里不是荣军院"; return false; }

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            // ⚠️ **只当岗位**的驻留者（侍女等）没有头人身份可切 —— 他是"岗位人员"，不是头人。
            //    （解耦前这里靠 `IsActiveMaid` 特判侍女；现在改成读通用的栏位判据。）
            if (!HasHeadmanSlot(info))
            {
                reason = "他是本院的岗位人员（只占酒馆岗位，不占头人栏位），没有头人身份可切。";
                return false;
            }

            // 已经是目标身份 ⇒ 幂等成功（不重复写、不重复刷屏）
            if (info.IsNobleHeadman == asNoble) return true;

            if (asNoble && !CanBeNobleHeadman(hall, out reason)) return false;

            try
            {
                info.IsNobleHeadman = asNoble;
                // ⭐ 同时落"占头人栏位"这一位（唯一写入口）：能走到这里的人都过了上面的栏位判据，
                //   必然不该是"只当岗位"。旧档的驻留者读出来本来就是 false ⇒ 这一写是幂等的。
                SetHeadmanDuty(info, false);
                MeritDebug.Log("荣军院", string.Format("头人身份：{0} → {1}（{2}）",
                    hero.StringId, asNoble ? "贵族" : "平民", hall.StringId));
                InformationManager.DisplayMessage(new InformationMessage(asNoble
                    ? "这位头人现在是贵族身份了" : "这位头人改回平民身份了"));
                return true;
            }
            catch (Exception ex)
            {
                reason = "切换头人身份时发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.SetHeadmanIdentity异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 驻留（**带身份**版本）——  起**所有入口都用它**。
        /// ⚠️ 与三参版 `Station` 的唯一区别：把「驻留 + 设身份」做成**一次事务**，
        ///   且**贵族栏位不可行时直接拒绝、不驻留**（避免产生"人进来了、身份却没落上"的中间态）。
        /// </summary>
        public static bool Station(Hero hero, Settlement hall, bool asNoble, out string reason)
        {
            // ① 先判身份可行性 —— 在动任何状态之前
            if (asNoble && !CanBeNobleHeadman(hall, out reason)) return false;

            // ② 驻留（走既有三参版，步骤顺序一行不改）
            if (!Station(hero, hall, out reason)) return false;

            // ③ 设身份（此时已确认可行；失败只可能是异常 ⇒ 如实回报，但**不回退驻留** —— 人已经进村了）
            string idReason;
            if (!SetHeadmanIdentity(hero, hall, asNoble, out idReason))
            {
                reason = idReason;
                MeritDebug.Log("荣军院", string.Format(
                    "⚠️ {0} 已驻留，但身份设置未成功：{1}", hero.StringId, idReason));
            }
            return true;
        }

        /// <summary>召回：把驻留的侍从恢复成普通侍从（回到玩家队伍）。
        /// 反向执行：清头人身份 → 离开定居点 → 加回玩家队伍 → 落库 Follow。
        /// ⚠️ 侍女也**允许被召回**（维护者 ：「玩家也可以把她带在身边，带走的话就取消一切限制，
        ///   作为普通侍女侍从」）⇒ 带走之后她不再当值：酒馆 +10% 与酒馆侍女位自动失效（判据都是
        ///   `MeritHallMaidService.IsMaidPostActive`），她也恢复成能带队/能跟随/能改派的普通侍从。
        ///   唯一保留的一条：**那座院全局只出过这一位**（`MaidHeroStringId` 不因召回而清空 ⇒ 不会再招第二个）。
        /// ⚠️ `force` 仍保留给**搬迁/撤销**这类内部流程（语义上等同普通召回，留参数是为了以后有特殊策略时不改签名）。</summary>
        public static bool Recall(Hero hero, out string reason, bool force = false)
        {
            reason = null;
            if (hero == null) { reason = "无效的侍从"; return false; }
            if (!IsStationed(hero)) { reason = "该侍从并未驻留荣军院"; return false; }

            SquireInfo info = SquireManager.GetSquireByHero(hero);
            if (info == null) { reason = "找不到该侍从的档案"; return false; }

            // 侍女：带走 = 她不再当值（不留日志噪声，但留一行便于排查"她为什么没有 +10%"）
            try
            {
                if (MeritHallMaidService.IsHallMaid(hero))
                    MeritDebug.Log("侍从AI", string.Format(
                        "侍女 {0} 已被召回 ⇒ 不再当值（本院酒馆 +10% 与侍女位随之失效；本院不会再出第二位）",
                        hero.StringId));
            }
            catch { }

            try
            {
                // ① 先恢复职业（否则读档时的 clan 缓存重建路径会按 Headman 走）
                hero.SetNewOccupation(Occupation.Lord);

                // ①-2 解除支持者关系：不再是权贵，就不该留在玩家家族的支持者缓存里
                //      （否则 Clan.PlayerClan.SupporterNotables 会残留幽灵条目）
                try { hero.SupporterOf = null; } catch { }

                // ② 离开荣军院
                if (hero.StayingInSettlement != null)
                    LeaveSettlementAction.ApplyForCharacterOnly(hero);

                // ③ 加回玩家队伍。
                // ⚠️ 必须用**官方 Action**：`MemberRoster.AddToCounts(heroCharacter, 1)` 对英雄
                //    只加名册计数、**不会建立 PartyBelongedTo 绑定**，会留下"游离英雄"——
                //    表现为 SquireInfo 说 Follow、但 PartyBelongedTo/StayingInSettlement 都是 null，
                //    家族界面状态异常、英雄点不动、不可用（ 实测踩过）。
                if (hero.CharacterObject != null && MobileParty.MainParty != null
                    && MobileParty.MainParty.MemberRoster.GetTroopCount(hero.CharacterObject) > 0)
                {
                    MobileParty.MainParty.MemberRoster.RemoveTroop(hero.CharacterObject);
                }
                TaleWorlds.CampaignSystem.Actions.AddHeroToPartyAction.Apply(
                    hero, MobileParty.MainParty, false);

                // 兜底：官方 Action 未生效时（满员等外部拦截）显式补一次
                if (hero.PartyBelongedTo != MobileParty.MainParty && MobileParty.MainParty != null)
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

                MeritStateSelfHealService.EnsureHeroUniqueInParties(hero, MobileParty.MainParty, "荣军院召回");
                ClearStationFlags(info);

                MeritDebug.Log("荣军院", string.Format("{0} 已从荣军院召回", hero.StringId));
                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "{0} 已被召回，回到你的队伍。", hero.Name)));
                return true;
            }
            catch (Exception ex)
            {
                reason = "召回过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("MeritHallStationService.Recall异常", ex);
                return false;
            }
        }
        /// <summary>召回收尾（**内部共用**）：清掉"驻留"标记并落库 Follow。
        /// ⚠️ `Recall`（正门）与 `FinishExternalRecall`（外部路径补做）共用这一处 ⇒ 口径唯一。
        /// ⚠️ ：身份位 `IsStaffOnly` **必须一并清掉** —— 他回到玩家队伍后就是普通侍从；
        ///   下次再从「选派」进院时由 `Station` 重新落位（占栏位的头人）。
        ///   忘了清会留下"他还是只当岗位的人"的脏身份，下次驻留不进栏位（典型静默错）。</summary>
        private static void ClearStationFlags(SquireInfo info)
        {
            if (info == null) return;
            info.StationedHallId = null;
            info.PartyModeRaw = (int)SquirePartyMode.Follow;
            info.IsStaffOnly = false;
        }

        /// <summary>
        /// 【外部路径召回】的收尾（ 维护者报的 bug）：
        /// 英雄被**我们之外的入口**带回队伍时（原生 `AddHeroToPartyAction.Apply` —— 例如大地图上下文菜单
        /// 的「接受英雄入队」），原生**不会**碰我们的 `SquireInfo` ⇒ 档案里 `StationedHallId` 还挂着、
        /// `PartyModeRaw` 还是 `Stationed`，系统一直以为他还在村里当值（维护者原话："英雄状态没有刷新"）。
        /// 这里补做"人已经进队之后"该做的那几件：恢复职业 → 解支持者 → 清驻留标记 / 落库 Follow。
        /// ⚠️ 不重复做"加进队伍"（调用方保证人已经在队伍里了）。
        /// </summary>
        /// <param name="source">触发方说明（写进日志，便于分辨是哪条路径送进来的）</param>
        /// <returns>真的补做了收尾 ⇒ true（调用方据此打日志）</returns>
        public static bool FinishExternalRecall(Hero hero, SquireInfo info, string source)
        {
            if (hero == null || info == null) return false;
            if (!IsStationed(info)) return false;

            try
            {
                // ① 他可能还挂着 Headman 职业：原生那条路只在"他还在名流里"时才 LeaveSettlement，职业从没复位
                bool wasHeadman = hero.IsHeadman;
                if (wasHeadman) hero.SetNewOccupation(Occupation.Lord);

                // ② 不再是权贵 ⇒ 不该留在玩家家族的支持者缓存里（否则残留幽灵条目）
                try { if (hero.SupporterOf != null) hero.SupporterOf = null; } catch { }

                // ③ 清驻留标记 + 落库 Follow（与正门 Recall 共用同一处写入）
                ClearStationFlags(info);

                MeritDebug.Log("荣军院", string.Format(
                    "{0} 经外部路径（{1}）回到队伍 ⇒ 已补做召回收尾（清驻留标记、落库 Follow；职业{2}）",
                    hero.StringId, source ?? "未知", wasHeadman ? "已由头人复位为领主" : "本来就是对的"));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallStationService.FinishExternalRecall异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 【每日兜底对账】（ 维护者要求）：遍历所有侍从档案，凡是"**档案说驻留、人却已经不在
        /// 定居点、而且已经在某支部队里**"的 ⇒ 判定为被外部路径带走了，就地补一次召回收尾。
        /// 为什么要有它：补丁只覆盖走 `AddHeroToPartyAction` 的路径；万一还有别的写法（兵役结算 / 囚禁
        /// 释放之类），这道扫描能兜住，而且**命中必留正面日志**（铁律：长期结论要落进代码并留下痕迹）。
        /// </summary>
        /// <returns>本次补做收尾的人数</returns>
        public static int SweepExternalRecalled()
        {
            int fixedCount = 0;
            try
            {
                var all = SquireManager.Squires;
                if (all == null) return 0;

                for (int i = 0; i < all.Count; i++)
                {
                    SquireInfo info = all[i];
                    if (info == null || !IsStationed(info)) continue;
                    if (string.IsNullOrEmpty(info.HeroStringId)) continue;

                    Hero hero = null;
                    try { hero = Hero.Find(info.HeroStringId); } catch { }
                    if (hero == null) continue;

                    // 判据（保守）：不在任何定居点驻留 + 已经在某支部队里 ⇒ 明确是"被带走了"
                    if (hero.StayingInSettlement != null) continue;
                    if (hero.PartyBelongedTo == null) continue;

                    if (FinishExternalRecall(hero, info, "每日兜底对账"))
                    {
                        fixedCount++;
                        MeritModSubModule.LogInfo(string.Format(
                            "[驻留] 每日兜底：{0} 的档案挂着驻留、人已在部队（{1}）⇒ 已补做召回收尾",
                            hero.StringId, hero.PartyBelongedTo.StringId));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritHallStationService.SweepExternalRecalled异常", ex);
            }
            return fixedCount;
        }
    }
}
