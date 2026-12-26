using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 【英雄身份转换服务】—— 全项目**唯一**的身份转换出口（同 `MeritCombatRoleService` 的"唯一出口"纪律）。
    ///
    /// 【身份 = StringId 前缀】（`SquireManager.GetIdentityPrefix`， 维护者拍板走"改前缀"这条路）：
    ///   · `squire_`    = 我们的**侍从**（近卫私兵；走带队 AI / 荣军院 / 军饷体系）
    ///   · `knight_`    = 我们的**领主**（PlayerClan + `Occupation.Lord`，不接管）
    ///   · `companion_` = 我们的**同伴**（原生同伴形态：`CompanionOf` + `Occupation.Wanderer` + 裸 `_clan` 为空）
    ///   · 其它前缀（`wanderer_*` 之类）= **原生**流浪者/同伴 —— 转换时"收编"进来
    ///
    /// 【为什么敢动 StringId】（ 反编译核实，全是 public API、无需反射）
    ///   · `MBObjectBase.StringId` = `[SaveableProperty(1)] public string StringId { get; set; }` ⇒ 可写；
    ///   · 对象管理器 `_registeredObjects` **按 StringId 索引** ⇒ 顺序铁律
    ///     **先注销（用旧 id）→ 再改 StringId → 再注册（新 id）**；
    ///     用到的三个 API 都是 public：`MBObjectManager.UnregisterObject(MBObjectBase)` (`:488`)、
    ///     `RegisterObject<T>(T)` (`:446`)、`GetObject<T>(string)` (`:573`)；
    ///   · 存档按 `MBGUID Id` 引用对象 ⇒ 改 StringId **不影响存档引用**，
    ///     但**我们自己按 StringId 存的档案必须同步**（见 `SyncReferences` + `AuditResidual`）。
    ///
    /// 【官方先例】同伴 → 领主的原生做法（`CompanionRolesCampaignBehavior.cs:258-279`）：
    ///   `RemoveCompanionAction.ApplyByByTurningToLord(clan, hero)` + `hero.SetNewOccupation(Occupation.Lord)`
    ///   —— `ByTurningToLord` 这个 detail 会**跳过"把人从队伍剔除 + 变逃亡者"那一段**
    ///   （`RemoveCompanionAction.cs:19` 的 `detail != ByTurningToLord`），正是"身份换了、人还留着"的干净通道。
    ///   ⚠️ **绝不能用 `ApplyByFire`**：它会把英雄 `MakeHeroFugitiveAction` + `ResetEquipments`（等于把人赶走）。
    ///
    /// 【失败即回滚】改 id 与注册表同步是"要么全成、要么全退"：任一步自证不过 ⇒ 改回旧 id 并重新注册，
    ///   返回 false + LogError（**绝不带着半坏的对象管理器继续跑**）。
    /// </summary>
    public static class HeroIdentitySwapService
    {
        /// <summary>日志标签（搜 `[身份转换]` 可看全过程）</summary>
        public const string LogTag = "身份转换";

        // ══════════════════════ 一、身份判定（唯一出口） ══════════════════════

        /// <summary>是不是我们的侍从（`squire_`；转调 `SquireManager.IsSquire`，不另写判据）</summary>
        public static bool IsOurSquire(Hero h)
        {
            return SquireManager.IsSquire(h);
        }

        /// <summary>是不是我们的领主（`knight_`）</summary>
        public static bool IsOurLord(Hero h)
        {
            return h != null && !string.IsNullOrEmpty(h.StringId)
                   && h.StringId.StartsWith(SquireManager.KnightIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>是不是我们的同伴（`companion_` 前缀，即我们建出来的原生同伴形态）</summary>
        public static bool IsOurCompanion(Hero h)
        {
            return h != null && !string.IsNullOrEmpty(h.StringId)
                   && h.StringId.StartsWith(SquireManager.CompanionIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>是不是我们体系里的英雄（三种身份之一）</summary>
        public static bool IsOurs(Hero h)
        {
            return IsOurSquire(h) || IsOurLord(h) || IsOurCompanion(h);
        }

        /// <summary>原生的同伴（有 `CompanionOf`，但不是我们建的人）</summary>
        public static bool IsNativeCompanion(Hero h)
        {
            return h != null && h.CompanionOf != null && !IsOurs(h);
        }

        /// <summary>
        /// 原生的流浪者（酒馆里等着被雇佣的那种）。
        /// ⚠️ 必须先排除"我们的人"：我们的 `companion_` 身份 `Occupation` 也是 `Wanderer`。
        /// </summary>
        public static bool IsNativeWanderer(Hero h)
        {
            return h != null && h.IsWanderer && h.CompanionOf == null && !IsOurs(h);
        }

        /// <summary>给人看的身份描述（日志 / 屏幕提示共用同一句）</summary>
        public static string DescribeIdentity(Hero h)
        {
            if (h == null) return "（空）";
            if (IsOurSquire(h)) return "侍从";
            if (IsOurLord(h)) return "领主";
            if (IsOurCompanion(h)) return "同伴";
            if (IsNativeCompanion(h)) return "原生同伴";
            if (IsNativeWanderer(h)) return "原生流浪者";
            return "其它英雄";
        }

        // ══════════════════════ 二、可转换性 ══════════════════════

        /// <summary>能否转换（不含"目标身份是否与当前相同"的检查，那条在 `TrySwap` 里判并给不同提示）</summary>
        public static bool CanSwap(Hero h, out string reason)
        {
            reason = "";
            if (h == null) { reason = "没有对话对象"; return false; }
            if (h == Hero.MainHero) { reason = "不能转换玩家自己"; return false; }
            if (!h.IsAlive) { reason = "对方已阵亡"; return false; }

            // ⭐⭐  维护者：**已经受封建领、自立门户的领主不能再转职**
            //   （附庸领袖 = 自己那个家族的始祖；把他转走 ⇒ 骑士领 / 纳贡 / 家族战功 全部悬空）
            //   ⚠️ 判据必须放在**最前面**：他此时已经**不在玩家家族**，
            //      下面的 `IsOurs` / `CompanionOf` / `Clan == PlayerClan` 三条**都拦不住他**。
            VassalClanRecord vassalRec = null;
            try { vassalRec = VassalClanManager.FindByFounder(h.StringId); } catch { }
            if (vassalRec != null && vassalRec.IsActive)
            {
                reason = "他已经受封建领、自立门户，不能再改身份";
                return false;
            }

            // ⭐⭐  深夜（维护者实测报的洞）：**附庸家族的任何成员**（不只是始祖）也不能转职。
            //   上面那条只查 `FindByFounder`（= **家族始祖**），而**随迁进附庸家族的配偶 / 族人不是始祖**
            //   ⇒ 原来的判据**拦不住他们**；再叠加下面的 `IsOurs`（`knight_` 属于我方三身份之一 ⇒ 放行）
            //   ⇒ 玩家跟他对话（他没被我们接管，走的是原生领主菜单）就能把他**转走**：
            //     日志实证 = `身份转换 开始：库尔哈恩（领主）⇒ 侍从｜Clan=player_faction_vassal_0825173a`
            //     ⇒ `完成：…｜Clan=player_faction`（**脱离附庸家族、回玩家家族当侍从**）。
            //   ⇒ 判据改成**按家族维度**认人：只要他现在的家族是有效附庸家族，就不许改身份。
            //   ⚠️ 玩家自己家族的人不受影响（`FindByClanId(PlayerClan)` 返回 null ⇒ 直接放行）。
            try
            {
                VassalClanRecord byClan = (h.Clan != null) ? VassalClanManager.FindByClanId(h.Clan.StringId) : null;
                if (byClan != null && byClan.IsActive)
                {
                    reason = "他是你附庸家族的人，不能再改身份";
                    return false;
                }
            }
            catch { }

            if (IsOurs(h)) return true;                        // 我们体系内三种身份：可互转
            if (h.CompanionOf == Clan.PlayerClan) return true;  // 原生同伴（已经在你家族里）：可收编
            // ⚠️  维护者实测反馈：「有一个酒馆流浪者也有对话（不需要）」
            //    ⇒ **酒馆里还没入队的流浪者不再提供入口**，只对"已经是你的人"开放转换
            //      （判据 = 已在玩家家族；`Hero.Clan` 的 getter 是 `CompanionOf ?? _clan`，所以上面那条同伴情形也覆盖在内）。
            if (h.Clan == Clan.PlayerClan) return true;
            reason = "对方还不是你的人（酒馆里没入队的流浪者不再提供转换入口）";
            return false;
        }

        // ══════════════════════ 三、主入口 ══════════════════════

        /// <summary>
        /// 把英雄转成目标身份。返回是否成功；`detail` 是人话结果（屏幕提示与日志共用）。
        /// ⚠️ 顺序：**先取档案快照 → 原生身份动作 → 改 id → 账本 → 引用同步 → 残留体检**。
        ///   账本必须用"改 id **之前**取出的那一份"（`GetSquireByStringId` 之后 `HeroStringId` 还是旧 id）。
        /// </summary>
        public static bool TrySwap(Hero hero, SquireManager.PromoteIdentity target, out string detail)
        {
            return TrySwapCore(hero, target, out detail, false);
        }

        /// <summary>婚配专用受控入口：只允许有效玩家附庸家族中的非始祖配偶转为 knight_。普通 CanSwap 防线不变，后续仍走统一转换事务。</summary>
        internal static bool TrySwapMarriageSpouseToLord(Hero hero, out string detail)
        {
            detail = "";
            if (hero == null) { detail = "没有对话对象"; return false; }
            if (hero == Hero.MainHero) { detail = "不能转换玩家自己"; return false; }
            if (!hero.IsAlive) { detail = "对方已阵亡"; return false; }

            VassalClanRecord founderRecord = null;
            try { founderRecord = VassalClanManager.FindByFounder(hero.StringId); } catch { }
            if (founderRecord != null && founderRecord.IsActive)
            {
                detail = "附庸家族始祖不能通过婚配身份入口转职";
                return false;
            }

            VassalClanRecord memberRecord = null;
            try { memberRecord = hero.Clan != null ? VassalClanManager.FindByClanId(hero.Clan.StringId) : null; } catch { }
            if (memberRecord == null || !memberRecord.IsActive
                || !VassalClanManager.IsPlayerSuzerain(memberRecord) || IsOurs(hero))
            {
                detail = "婚配专用入口只接受有效附庸家族中的非我方配偶";
                return false;
            }

            return TrySwapCore(hero, SquireManager.PromoteIdentity.Lord, out detail, true);
        }

        private static bool TrySwapCore(Hero hero, SquireManager.PromoteIdentity target, out string detail, bool allowVassalMemberLord)
        {
            detail = "";
            // 原生身份快照（异常时回滚用；为什么需要它 —— 见 catch 里的说明）
            Clan snapCompanionOf = null;
            Clan snapClan = null;
            bool snapTaken = false;
            try
            {
                bool isAllowedMarriageVassalMember = allowVassalMemberLord
                    && target == SquireManager.PromoteIdentity.Lord
                    && hero != null
                    && hero.Clan != null
                    && !IsOurs(hero);
                if (!isAllowedMarriageVassalMember && !CanSwap(hero, out detail)) return false;

                string targetName = SquireManager.GetIdentityName(target);
                string targetPrefix = SquireManager.GetIdentityPrefix(target);
                string oldId = hero.StringId;
                string currentDesc = DescribeIdentity(hero);

                // 目标身份与当前相同 ⇒ 给一条明确的提示（不当作错误，但也不做事）
                if (!string.IsNullOrEmpty(oldId) && oldId.StartsWith(targetPrefix, StringComparison.Ordinal))
                {
                    detail = "他现在已经是" + targetName + "了";
                    MeritDebug.Log(LogTag, "[身份转换] 跳过（已是目标身份）：" + detail
                        + "｜" + SafeName(hero) + "｜id=" + oldId);
                    return false;
                }

                MeritDebug.Log(LogTag, string.Format(
                    "[身份转换] 开始：{0}（{1}）⇒ {2}｜旧id={3}｜Occupation={4}｜Clan={5}｜CompanionOf={6}",
                    SafeName(hero), currentDesc, targetName, oldId,
                    hero.Occupation,
                    hero.Clan != null ? hero.Clan.StringId : "null",
                    hero.CompanionOf != null ? hero.CompanionOf.StringId : "null"));

                // ① 改 id **之前**先取侍从档案快照（改完 id 就按旧 id 查不到了）
                SquireInfo existingInfo = null;
                try { existingInfo = SquireManager.GetSquireByStringId(oldId); } catch { existingInfo = null; }
                if (existingInfo == null)
                {
                    try { existingInfo = SquireManager.GetSquireByHero(hero); } catch { existingInfo = null; }
                }

                // ② 原生身份动作（摘旧 / 落新）
                //    ⚠️ 先拍"原生身份快照"，供异常时回滚 ——  实测过"半改状态"的代价：
                //      转领主失败那次，`CompanionOf` 已被原生置空、而 id 还没改 ⇒ 他卡在
                //      "我们前缀的同伴、却没有同伴身份" 的中间态，两套系统都不认。
                snapCompanionOf = hero.CompanionOf;
                snapClan = hero.Clan;
                snapTaken = true;
                NativeStep(hero, target);

                // ③ 改 id 前缀（核心；失败自动回滚）
                string newId;
                if (!TryChangeIdPrefix(hero, targetPrefix, out newId, out detail)) return false;

                // ④ 账本：侍从身份要登记，领主/同伴要注销
                LedgerStep(hero, target, oldId, newId, existingInfo);

                // ⑤ 全项目按 StringId 存的引用同步
                SyncReferences(oldId, newId);

                // ⑥ 残留体检：还有旧 id 残留就明确报出来（这是"漏同步"的唯一可观测信号）
                string residual = AuditResidual(oldId);
                if (!string.IsNullOrEmpty(residual))
                {
                    MeritModSubModule.LogError("[身份转换] 旧 id 仍有残留引用（需要补同步）: " + residual,
                        new InvalidOperationException("残留引用: " + residual));
                }

                detail = string.Format("{0} 已转为{1}（id：{2}）", SafeName(hero), targetName, newId);
                MeritDebug.Log(LogTag, "[身份转换] 完成：" + detail
                    + "｜Occupation=" + hero.Occupation
                    + "｜Clan=" + (hero.Clan != null ? hero.Clan.StringId : "null")
                    + "｜CompanionOf=" + (hero.CompanionOf != null ? hero.CompanionOf.StringId : "null"));

                // ⭐  深夜（维护者报"模型部件透明/缺部件"）：转换成功后做一次**外观 + 装备体检**。
                //   ⚠️ 为什么要挂在这里：身份转换会**注销 / 重注册 `CharacterObject`**（`TryChangeIdPrefix`，
                //      本文件第 360-383 行），是本项目里唯一"直接碰 `CharacterObject` 注册表"的一步，
                //      而模型/装备的渲染正是按 `CharacterObject` 取数据的 ⇒ 这一步之后的数据最值得留痕。
                MeritHeroProbe.Log("转换后", hero);

                // ⭐⭐ 第五十九轮：身份 / 家族 / id 都变了 ⇒ **必须刷新视觉**（否则地图上已建好的模型不重建，
                //   表现就是"改了不生效，直到离开视野再回来"）。唯一出口 ⇒ `MeritEquipmentGuard.RefreshHeroVisual`。
                MeritEquipmentGuard.RefreshHeroVisual(hero);
                return true;
            }
            catch (Exception ex)
            {
                // 【失败回滚】把原生身份字段还原回转换前的样子，**绝不留半改状态**。
                // ⚠️ 为什么必须有这一步： 实测（转领主 NRE 那次），`RemoveCompanionAction` 内部
                //    已经先把 `CompanionOf` 置了 null、异常才抛出 ⇒ 人卡在"我们前缀的同伴、但没有同伴身份"，
                //    既不是同伴也不是侍从/领主（后续 id/账本/引用同步全没执行）。
                if (snapTaken && hero != null)
                {
                    try
                    {
                        if (hero.CompanionOf != snapCompanionOf) hero.CompanionOf = snapCompanionOf;
                        if (hero.Clan != snapClan) hero.Clan = snapClan;
                        MeritDebug.Log(LogTag, "[身份转换] 失败回滚：原生身份字段已还原（CompanionOf / Clan）");
                    }
                    catch (Exception rex)
                    {
                        MeritDebug.Log(LogTag, "[身份转换] 回滚时又出异常（请把日志发给助手）: " + rex.Message);
                    }
                }
                MeritModSubModule.LogError("身份转换异常（英雄=" + SafeName(hero) + "）", ex);
                detail = "转换失败（已写日志）";
                return false;
            }
        }

        /// <summary>
        /// 专供自愈服务使用的历史封臣前缀迁移（squire_ -> knight_）：
        /// 仅在已确认为玩家附庸家族成员且保留其原家族归属的前提下，安全改写 StringId 前缀并同步 6 项引用。
        /// 不受 CanSwap 阻止附庸转职的对话保护限制，也不改 hero.Clan。
        /// </summary>
        internal static bool TryMigrateVassalPrefixToKnight(Hero hero, out string detail)
        {
            detail = "";
            try
            {
                if (hero == null || !hero.IsAlive) { detail = "英雄为空或已阵亡"; return false; }
                string oldId = hero.StringId;
                if (string.IsNullOrEmpty(oldId) || !oldId.StartsWith(SquireManager.SquireIdPrefix, StringComparison.Ordinal))
                {
                    detail = "无需迁移（非 squire_ 前缀）";
                    return false;
                }

                string newId;
                if (!TryChangeIdPrefix(hero, SquireManager.KnightIdPrefix, out newId, out detail))
                    return false;

                var undoActions = new System.Collections.Generic.List<System.Action>();
                SyncReferences(oldId, newId, undoActions);
                string residual = AuditResidual(oldId);
                if (!string.IsNullOrEmpty(residual))
                {
                    // 有旧 id 残留 ⇒ 只撤销本次实际改动的引用（绝不误动原本就指向 newId 的无关记录）并回滚 StringId
                    MeritModSubModule.LogError("[身份转换] 封臣前缀迁移后旧 id 仍有残留引用，正在回滚: " + residual,
                        new InvalidOperationException("残留引用: " + residual));
                    bool refRollbackOk = true;
                    for (int ui = undoActions.Count - 1; ui >= 0; ui--)
                    {
                        try { undoActions[ui](); }
                        catch (Exception rex)
                        {
                            refRollbackOk = false;
                            MeritModSubModule.LogError("[身份转换] 精准撤销引用异常", rex);
                        }
                    }
                    string rbDetail;
                    bool idRollbackOk = TryChangeIdPrefixRaw(hero, oldId, out rbDetail);
                    MBObjectManager om = MBObjectManager.Instance;
                    CharacterObject co = hero.CharacterObject;
                    // Hero 由 CampaignObjectManager 管理（不在 MBObjectManager 的类型表里）⇒ 只把 MBObjectManager
                    // 的 Hero 键当「若原本收录其中则必须干净」的可选判据；主判据是 StringId + CampaignObjectManager。
                    CampaignObjectManager com = Campaign.Current != null ? Campaign.Current.CampaignObjectManager : null;
                    bool regVerified = om != null
                        && hero.StringId == oldId
                        && om.GetObject<Hero>(newId) != hero
                        && (com == null || com.Find<Hero>(oldId) == hero)
                        && (com == null || com.Find<Hero>(newId) != hero)
                        && (co == null || (co.StringId == oldId && om.GetObject<CharacterObject>(oldId) == co && om.GetObject<CharacterObject>(newId) != co));
                    if (refRollbackOk && idRollbackOk && regVerified)
                    {
                        detail = "迁移后仍有旧引用残留（已回滚）: " + residual;
                    }
                    else
                    {
                        detail = string.Format("迁移后旧引用残留且回滚不完整（refOk={0}, idOk={1}, regOk={2}, {3}）",
                            refRollbackOk, idRollbackOk, regVerified, rbDetail ?? "");
                        MeritModSubModule.LogError("[身份转换] " + detail, new InvalidOperationException(detail));
                    }
                    return false;
                }
                MeritEquipmentGuard.RefreshHeroVisual(hero);
                detail = string.Format("{0} 前缀已迁移为 {1}", SafeName(hero), newId);
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("TryMigrateVassalPrefixToKnight异常（英雄=" + SafeName(hero) + "）", ex);
                detail = "迁移异常（已写日志）";
                return false;
            }
        }

        // ══════════════════════ 四、原生身份动作 ══════════════════════

        /// <summary>
        /// 摘掉旧的原生身份标记、落上新的。
        /// · 目标 = 同伴 ⇒ 原生同伴形态：`Occupation.Wanderer` + 裸 `_clan` 置空 + `CompanionOf = PlayerClan`
        ///   （⚠️ `AddCompanionAction` 内部若发现 `CompanionOf != null` 会先 `ApplyByFire` ⇒ 必须先确认它为空）
        /// · 目标 = 侍从 / 领主 ⇒ 摘掉原生同伴身份（`ByTurningToLord`，人留在原地）+ `Clan = PlayerClan` + `Occupation.Lord`
        ///   （侍从与领主的原生形态**本来就一样**，区别只在 id 前缀与是否进我们的账本 —— 见 `MeritSquireGameModels`）
        /// </summary>
        private static void NativeStep(Hero hero, SquireManager.PromoteIdentity target)
        {
            if (target == SquireManager.PromoteIdentity.Companion)
            {
                hero.SetNewOccupation(Occupation.Wanderer);
                // 裸 `_clan` 置空（归属改由 CompanionOf 提供；setter 会 OnLordRemoved 摘掉家族/领主缓存，CompanionOf 不受影响）
                if (hero.Clan != null) hero.Clan = null;
                if (hero.CompanionOf == null) AddCompanionAction.Apply(Clan.PlayerClan, hero);
                MeritDebug.Log(LogTag, "[身份转换] 原生动作：Occupation=Wanderer、Clan=null、CompanionOf=PlayerClan");
            }
            else
            {
                if (hero.CompanionOf != null)
                {
                    // ⚠️⚠️  实测修正（维护者报「变成领主都失败了」，日志给了确凿堆栈）：
                    //   **不能用 `RemoveCompanionAction.ApplyByByTurningToLord`** ——
                    //   它在派发 `CompanionRemoved` 事件时会走到原生那条「同伴离队通知」
                    //   （`SandBox.CampaignBehaviors.DefaultNotificationsCampaignBehavior.OnCompanionRemoved`），
                    //   而那句通知里**写死了 `Clan.PlayerClan.Kingdom.Name`** ⇒
                    //   **玩家家族不属于任何王国时必 NRE**（实测堆栈原文：
                    //   `at SandBox.CampaignBehaviors.DefaultNotificationsCampaignBehavior.OnCompanionRemoved`）。
                    //   而且**语义也不对**：官方那条路的语义是"同伴变成独立领主、离开玩家队伍"，
                    //   我们要的是"身份换了、人还留着"。
                    //   ⇒ 改为**直接置 `CompanionOf = null`**（public setter；其内部会调 `Clan.OnCompanionRemoved`
                    //     完成 `_companionsCache.Remove` + `OnHeroRemoved` 的家族缓存清理 —— 这才是我们真正需要的那部分），
                    //     并手动补上 Action 里原本会做的两件清理（总督位 / 场景角色）。
                    try { hero.CompanionOf = null; }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] 置空 CompanionOf 异常: " + ex.Message); }

                    try { if (hero.GovernorOf != null) ChangeGovernorAction.RemoveGovernorOf(hero); }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] 清总督位异常（可忽略）: " + ex.Message); }

                    try
                    {
                        var loc = TaleWorlds.CampaignSystem.Settlements.Locations.LocationComplex.Current;
                        if (loc != null) loc.RemoveCharacterIfExists(hero);
                    }
                    catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] 移出场景角色异常（可忽略）: " + ex.Message); }

                    MeritDebug.Log(LogTag,
                        "[身份转换] 原生动作：已摘除同伴身份（直接置 CompanionOf=null，绕开原生 ByTurningToLord 通知 —— 它在该家族无王国时必 NRE；人留在原地）");
                }
                hero.SetNewOccupation(Occupation.Lord);
                if (hero.Clan != Clan.PlayerClan) hero.Clan = Clan.PlayerClan;
                MeritDebug.Log(LogTag, "[身份转换] 原生动作：Occupation=Lord、Clan=PlayerClan");
            }
        }

        // ══════════════════════ 五、改 id（原子 + 自证 + 回滚） ══════════════════════

        /// <summary>新 id = 目标前缀 + 旧 id 去掉我们前缀后的尾段（保留尾段便于对照；原生 id 原样当尾段）</summary>
        public static string BuildNewId(string newPrefix, string oldId)
        {
            string tail = StripOurPrefix(oldId);
            if (string.IsNullOrEmpty(tail)) tail = Guid.NewGuid().ToString("N").Substring(0, 12);
            return newPrefix + tail;
        }

        /// <summary>把旧 id 去掉我们的前缀（`squire_`/`knight_`/`companion_`）；原生 id 原样返回</summary>
        public static string StripOurPrefix(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string[] prefixes = { SquireManager.SquireIdPrefix, SquireManager.KnightIdPrefix,
                                  SquireManager.CompanionIdPrefix };
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (id.StartsWith(prefixes[i], StringComparison.Ordinal))
                    return id.Substring(prefixes[i].Length);
            }
            return id;
        }

        /// <summary>
        /// 改前缀（**唯一实现**）：注销 → 改 → 注册 → 回读自证；不过就回滚。
        /// ⚠️ 注销必须发生在**改 StringId 之前**（注册表按 StringId 索引，先改就找不到旧键了）。
        /// </summary>
        private static bool TryChangeIdPrefix(Hero hero, string newPrefix, out string newId, out string detail)
        {
            newId = BuildNewId(newPrefix, hero != null ? hero.StringId : "");
            if (hero != null && newId == hero.StringId) { detail = "id 无需变化"; newId = null; return false; }
            if (!TryChangeIdPrefixRaw(hero, newId, out detail))
            {
                newId = null;
                return false;
            }
            return true;
        }

        private static bool TryChangeIdPrefixRaw(Hero hero, string newId, out string detail)
        {
            detail = "";
            if (hero == null || string.IsNullOrEmpty(newId)) { detail = "参数无效"; return false; }

            MBObjectManager om = MBObjectManager.Instance;
            if (om == null) { detail = "对象管理器不可用"; return false; }

            string oldId = hero.StringId;
            if (newId == oldId) { detail = "id 无需变化"; return false; }
            CharacterObject co = hero.CharacterObject;

            // ⓪ 冲突预检：两张注册表的目标键任一已被其他对象占用，零写入直接退出
            try
            {
                Hero conflictHero = om.GetObject<Hero>(newId);
                if (conflictHero != null && conflictHero != hero)
                {
                    detail = "目标 Hero ID 已被其他英雄占用：" + newId;
                    MeritModSubModule.LogError("[身份转换] " + detail, new InvalidOperationException(detail));
                    return false;
                }
                if (co != null)
                {
                    CharacterObject conflictCo = om.GetObject<CharacterObject>(newId);
                    if (conflictCo != null && conflictCo != co)
                    {
                        detail = "目标 CharacterObject ID 已被其他角色占用：" + newId;
                        MeritModSubModule.LogError("[身份转换] " + detail, new InvalidOperationException(detail));
                        return false;
                    }
                }
            }
            catch (Exception cex)
            {
                detail = "目标 ID 冲突预检异常：" + cex.Message;
                MeritModSubModule.LogError("[身份转换] " + detail, cex);
                return false;
            }

            bool coRegistered = false;
            bool heroRegistered = false;
            string oldCoId = co != null ? co.StringId : null;

            // ① 注销（旧 id）—— 仅对"确实注册过"的对象调用，避免 FailedAssert 噪声
            try
            {
                if (co != null && !string.IsNullOrEmpty(oldCoId)
                    && om.GetObject<CharacterObject>(oldCoId) == co)
                {
                    om.UnregisterObject(co);
                    coRegistered = true;
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] CharacterObject 注销异常（继续）: " + ex.Message); }

            try
            {
                if (!string.IsNullOrEmpty(oldId) && om.GetObject<Hero>(oldId) == hero)
                {
                    om.UnregisterObject(hero);
                    heroRegistered = true;
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] Hero 注销异常（继续）: " + ex.Message); }

            // ② 改 StringId（Hero 与 CharacterObject **双写** —— 它们是两个对象，只是 id 值相同）
            hero.StringId = newId;
            if (co != null) co.StringId = newId;

            // ③ 重新注册（新 id）
            try { if (co != null) om.RegisterObject(co); }
            catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] CharacterObject 注册异常: " + ex.Message); }
            try { if (heroRegistered) om.RegisterObject(hero); }
            catch (Exception ex) { MeritDebug.Log(LogTag, "[身份转换] Hero 注册异常: " + ex.Message); }

            // ④ 回读自证：Hero 与 CharacterObject 的实际 StringId、对象引用与旧键清空必须全部通过。
            // ⚠️ Hero 由 CampaignObjectManager 管理，**不在 MBObjectManager 的类型表里**
            //   （Hero 构造走 CampaignObjectManager.AddHero，不调 RegisterObject<Hero>）⇒
            //   om.GetObject<Hero> 恒 null，拿它做自证会让每次转换都「自证失败 → 回滚」。
            //   自证主看 CampaignObjectManager.Find<Hero>（按 StringId 线性查）；MBObjectManager 只在
            //   英雄确实收录于其中时作为补充判据。
            bool okHeroNew = false, okHeroOld = false, okCoNew = true, okCoOld = true;
            try
            {
                CampaignObjectManager com = Campaign.Current != null ? Campaign.Current.CampaignObjectManager : null;
                Hero heroInCampaignNew = com != null ? com.Find<Hero>(newId) : null;
                Hero heroInCampaignOld = com != null ? com.Find<Hero>(oldId) : null;
                Hero heroInOmNew = null;
                try { heroInOmNew = om.GetObject<Hero>(newId); } catch { }
                okHeroNew = hero.StringId == newId && (heroInCampaignNew == hero || heroInOmNew == hero);
                okHeroOld = string.IsNullOrEmpty(oldId)
                    || (heroInCampaignOld != hero && om.GetObject<Hero>(oldId) != hero);
                if (co != null)
                {
                    okCoNew = co.StringId == newId && om.GetObject<CharacterObject>(newId) == co;
                    okCoOld = string.IsNullOrEmpty(oldCoId) || om.GetObject<CharacterObject>(oldCoId) != co;
                }
            }
            catch (Exception ex)
            {
                okHeroNew = false;
                MeritDebug.Log(LogTag, "[身份转换] 自证异常: " + ex.Message);
            }

            if (!okHeroNew || !okHeroOld || !okCoNew || !okCoOld)
            {
                MeritModSubModule.LogError(string.Format(
                    "[身份转换] 注册表回读自证失败（{0} ⇒ {1}），正在回滚｜Hero新={2}/旧空={3}｜CO新={4}/旧空={5}",
                    oldId, newId, okHeroNew, okHeroOld, okCoNew, okCoOld), new InvalidOperationException("id 改写在对象管理器上未生效"));

                // 回滚：按实际当前 StringId 注销，再恢复旧 StringId 并按原注册状态恢复（不吞异常、逐表核查新旧键）
                var rbIssues = new System.Collections.Generic.List<string>();
                try
                {
                    if (co != null && !string.IsNullOrEmpty(co.StringId) && om.GetObject<CharacterObject>(co.StringId) == co)
                        om.UnregisterObject(co);
                }
                catch (Exception uex) { rbIssues.Add("CharacterObject注销异常:" + uex.Message); }
                try
                {
                    if (!string.IsNullOrEmpty(hero.StringId) && om.GetObject<Hero>(hero.StringId) == hero)
                        om.UnregisterObject(hero);
                }
                catch (Exception uex) { rbIssues.Add("Hero注销异常:" + uex.Message); }

                hero.StringId = oldId;
                if (co != null) co.StringId = oldCoId;
                if (co != null && coRegistered)
                {
                    try { om.RegisterObject(co); }
                    catch (Exception rex) { rbIssues.Add("CharacterObject恢复注册异常:" + rex.Message); }
                }
                if (heroRegistered)
                {
                    try { om.RegisterObject(hero); }
                    catch (Exception rex) { rbIssues.Add("Hero恢复注册异常:" + rex.Message); }
                }

                try
                {
                    if (hero.StringId != oldId) rbIssues.Add("Hero.StringId未恢复");
                    if (heroRegistered && om.GetObject<Hero>(oldId) != hero) rbIssues.Add("Hero旧键缺失:" + oldId);
                    if (om.GetObject<Hero>(newId) == hero) rbIssues.Add("Hero新键残留:" + newId);
                    CampaignObjectManager comRb = Campaign.Current != null ? Campaign.Current.CampaignObjectManager : null;
                    if (comRb != null && comRb.Find<Hero>(newId) == hero) rbIssues.Add("CampaignObject新键残留:" + newId);
                    if (co != null)
                    {
                        if (co.StringId != oldCoId) rbIssues.Add("CharacterObject.StringId未恢复");
                        if (coRegistered && om.GetObject<CharacterObject>(oldCoId) != co) rbIssues.Add("CharacterObject旧键缺失:" + oldCoId);
                        if (om.GetObject<CharacterObject>(newId) == co) rbIssues.Add("CharacterObject新键残留:" + newId);
                    }
                }
                catch (Exception vex)
                {
                    rbIssues.Add("回滚校验异常:" + vex.Message);
                }

                if (rbIssues.Count == 0)
                {
                    detail = "改写英雄 id 失败（已回滚，未改身份）";
                }
                else
                {
                    detail = "改写英雄 id 失败且回滚不完整：" + string.Join("; ", rbIssues.ToArray());
                    MeritModSubModule.LogError("[身份转换] " + detail, new InvalidOperationException(detail));
                }
                return false;
            }

            MeritDebug.Log(LogTag, string.Format(
                "[身份转换] id 改写成功：{0} ⇒ {1}（注销 co={2}/hero={3}，回读自证通过）",
                oldId, newId, coRegistered, heroRegistered));
            return true;
        }

        // ══════════════════════ 六、账本（侍从登记 / 注销） ══════════════════════

        /// <summary>
        /// 转为侍从 ⇒ 确保有一条 `SquireInfo`（新收编的用"外来收编"口径建档）；
        /// 转为领主/同伴 ⇒ 注销侍从账本（脱离带队/荣军院/军饷体系）。
        /// ⚠️ 无老兵档案（原生收编）时 `SourceVeteranId` 留空、`SourceTroopId` 用他当前的兵种 id 兜底 —— 照
        ///   `SquireManager` 补登记那条路（`SquireManager.cs:393-406`）的写法，**绝不把英雄全名当称号**。
        /// </summary>
        private static void LedgerStep(Hero hero, SquireManager.PromoteIdentity target, string oldId, string newId, SquireInfo existingInfo)
        {
            try
            {
                if (target == SquireManager.PromoteIdentity.Squire)
                {
                    if (existingInfo != null)
                    {
                        string before = existingInfo.HeroStringId;
                        existingInfo.HeroStringId = newId;
                        MeritDebug.Log(LogTag, string.Format("[身份转换] 侍从档案沿用：HeroStringId {0} ⇒ {1}", before, newId));
                        return;
                    }

                    var info = new SquireInfo
                    {
                        HeroStringId = newId,
                        SourceVeteranId = "",   // 外来收编：没有我们的老兵档案
                        SourceTroopId = ResolveSourceTroopId(hero),
                        KillsAtPromotion = 0,
                        ServiceDaysAtPromotion = 0,
                        PromotionDay = (int)CampaignTime.Now.ToDays,
                        CustomPrefix = "",
                        CultureSuffix = ""
                    };
                    SquireManager.RegisterSquire(info);

                    // ⭐ 外来收编没有源老兵档案 ⇒ 除 SquireInfo 外补一条 VeteranRecord。
                    //    否则侍从档案面板只能给一条 "display_" 合成记录（改了不保存）、战斗职位无法任命、光环认不到人。
                    //    ⚠️ 必须用 newId 绑定；oldId 兜底查一次，避免 SyncReferences 前旧档被重复建。
                    VeteranRecord squireRec = HeroMeritArchiveService.EnsureSquireRecord(hero, oldId);
                    if (squireRec != null)
                    {
                        info.SourceVeteranId = squireRec.InstanceId;
                        MeritModSubModule.LogInfo(string.Format(
                            "[身份转换] 外来收编建档：SquireInfo + VeteranRecord｜Hero={0}｜档案={1}｜BoundHero={2}",
                            newId, squireRec.InstanceId, squireRec.BoundHeroStringId));
                        MeritDebug.Log(LogTag, "[身份转换] 侍从档案已建档（外来收编：已补 VeteranRecord）：" + newId);
                    }
                    else
                    {
                        MeritModSubModule.LogError("[身份转换] 外来收编建档失败：SquireInfo 已建，VeteranRecord 为空",
                            new InvalidOperationException("EnsureSquireRecord returned null: " + newId));
                    }
                }
                else
                {
                    if (existingInfo != null)
                    {
                        SquireManager.Squires.Remove(existingInfo);
                        MeritDebug.Log(LogTag, "[身份转换] 侍从档案已注销（脱离带队/荣军院/军饷体系）：" + newId);
                    }
                    else
                    {
                        MeritDebug.Log(LogTag, "[身份转换] 本来就没有侍从档案，无需注销：" + newId);
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("身份转换：账本处理异常（英雄=" + SafeName(hero) + "）", ex);
            }
        }

        /// <summary>来源兵种 id：优先 `OriginalCharacter`（内部经验记录铁律：绝不用英雄自己的 CharacterObject id）</summary>
        private static string ResolveSourceTroopId(Hero hero)
        {
            try
            {
                CharacterObject co = hero != null ? hero.CharacterObject : null;
                if (co == null) return "";
                CharacterObject orig = co.OriginalCharacter;
                if (orig != null && !string.IsNullOrEmpty(orig.StringId)) return orig.StringId;
                return !string.IsNullOrEmpty(co.StringId) ? co.StringId : "";
            }
            catch { return ""; }
        }

        // ══════════════════════ 七、引用同步 + 残留体检 ══════════════════════

        /// <summary>
        /// 把全项目**按英雄 StringId 存的引用**从旧 id 改到新 id。
        /// 清单（改 id 后必须全部覆盖，漏一处就会"人还在但系统找不到他"）：
        ///   ① `SquireInfo.HeroStringId`（侍从账本）
        ///   ② `SquireInfo.TargetHeroId`（斩首任务的目标可能是他）
        ///   ③ `VeteranRecord.BoundHeroStringId`（老兵档案绑定的英雄）
        ///   ④ `MeritHallRecord.MaidHeroStringId`（荣军院侍女登记）
        ///   ⑤ `ValhallaHero.SummonedHeroStringId`（召唤在外的英灵登记）
        ///   ⑥ `VassalClanRecord.FounderHeroId`（附庸家族始祖； 加 —— 骑士领日结算靠它找家族领袖给钱）
        /// </summary>
        private static void SyncReferences(string oldId, string newId, System.Collections.Generic.List<System.Action> undoActions = null)
        {
            if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) || oldId == newId) return;
            int changed = 0;

            try
            {
                SquireInfo info = SquireManager.GetSquireByStringId(oldId);
                if (info != null)
                {
                    string prev = info.HeroStringId;
                    info.HeroStringId = newId;
                    changed++;
                    if (undoActions != null) undoActions.Add(() => info.HeroStringId = prev);
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步①侍从账本异常: " + ex.Message); }

            try
            {
                foreach (SquireInfo s in SquireManager.Squires)
                {
                    if (s != null && s.TargetHeroId == oldId)
                    {
                        SquireInfo captured = s;
                        string prev = captured.TargetHeroId;
                        captured.TargetHeroId = newId;
                        changed++;
                        if (undoActions != null) undoActions.Add(() => captured.TargetHeroId = prev);
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步②斩首目标异常: " + ex.Message); }

            try
            {
                var vets = MeritDataManager.Veterans;
                if (vets != null)
                {
                    for (int i = 0; i < vets.Count; i++)
                    {
                        VeteranRecord v = vets[i];
                        if (v != null && v.BoundHeroStringId == oldId)
                        {
                            VeteranRecord captured = v;
                            string prev = captured.BoundHeroStringId;
                            captured.BoundHeroStringId = newId;
                            changed++;
                            if (undoActions != null) undoActions.Add(() => captured.BoundHeroStringId = prev);
                        }
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步③老兵档案异常: " + ex.Message); }

            try
            {
                foreach (MeritHallRecord hall in MeritHallManager.Halls)
                {
                    if (hall != null && hall.MaidHeroStringId == oldId)
                    {
                        MeritHallRecord captured = hall;
                        string prev = captured.MaidHeroStringId;
                        captured.MaidHeroStringId = newId;
                        changed++;
                        if (undoActions != null) undoActions.Add(() => captured.MaidHeroStringId = prev);
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步④侍女登记异常: " + ex.Message); }

            try
            {
                foreach (ValhallaHero vh in ValhallaManager.Heroes)
                {
                    if (vh != null && vh.SummonedHeroStringId == oldId)
                    {
                        ValhallaHero captured = vh;
                        string prev = captured.SummonedHeroStringId;
                        captured.SummonedHeroStringId = newId;
                        changed++;
                        if (undoActions != null) undoActions.Add(() => captured.SummonedHeroStringId = prev);
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步⑤英灵召唤登记异常: " + ex.Message); }

            // ⑥ 附庸家族始祖（ 加：骑士领靠它找家族领袖给钱；分封后他仍可被换身份 ⇒ 必须同步）
            try
            {
                if (VassalClanManager.Vassals != null)
                {
                    foreach (VassalClanRecord vc in VassalClanManager.Vassals)
                    {
                        if (vc != null && vc.FounderHeroId == oldId)
                        {
                            VassalClanRecord captured = vc;
                            string prev = captured.FounderHeroId;
                            captured.FounderHeroId = newId;
                            changed++;
                            if (undoActions != null) undoActions.Add(() => captured.FounderHeroId = prev);
                        }
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步⑥附庸始祖异常: " + ex.Message); }

            try
            {
                if (WarbandManager.Warbands != null)
                {
                    foreach (var wb in WarbandManager.Warbands)
                    {
                        if (wb == null) continue;
                        if (wb.LeaderHeroId == oldId)
                        {
                            var capturedWb = wb;
                            string prev = capturedWb.LeaderHeroId;
                            capturedWb.LeaderHeroId = newId;
                            changed++;
                            if (undoActions != null) undoActions.Add(() => capturedWb.LeaderHeroId = prev);
                        }
                        if (wb.MemberHeroIds != null)
                        {
                            for (int wi = 0; wi < wb.MemberHeroIds.Count; wi++)
                            {
                                if (wb.MemberHeroIds[wi] == oldId)
                                {
                                    var capturedWb = wb;
                                    int idx = wi;
                                    string prev = capturedWb.MemberHeroIds[idx];
                                    capturedWb.MemberHeroIds[idx] = newId;
                                    changed++;
                                    if (undoActions != null) undoActions.Add(() => capturedWb.MemberHeroIds[idx] = prev);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { MeritDebug.Log(LogTag, "同步⑦侍从战团异常: " + ex.Message); }

            MeritDebug.Log(LogTag, string.Format("[身份转换] 档案引用同步完成：{0} 处（{1} ⇒ {2}）", changed, oldId, newId));
        }

        /// <summary>残留体检：扫同一份清单，若旧 id 还有残留就返回描述（空 = 干净）</summary>
        public static string AuditResidual(string oldId)
        {
            if (string.IsNullOrEmpty(oldId)) return "";
            var sb = new System.Text.StringBuilder();

            try
            {
                SquireInfo info = SquireManager.GetSquireByStringId(oldId);
                if (info != null) sb.Append("侍从账本;");
            }
            catch { }

            try
            {
                foreach (SquireInfo s in SquireManager.Squires)
                    if (s != null && s.TargetHeroId == oldId) { sb.Append("斩首目标;"); break; }
            }
            catch { }

            try
            {
                var vets = MeritDataManager.Veterans;
                if (vets != null)
                {
                    for (int i = 0; i < vets.Count; i++)
                        if (vets[i] != null && vets[i].BoundHeroStringId == oldId) { sb.Append("老兵档案;"); break; }
                }
            }
            catch { }

            try
            {
                foreach (MeritHallRecord hall in MeritHallManager.Halls)
                    if (hall != null && hall.MaidHeroStringId == oldId) { sb.Append("侍女登记;"); break; }
            }
            catch { }

            try
            {
                foreach (ValhallaHero vh in ValhallaManager.Heroes)
                    if (vh != null && vh.SummonedHeroStringId == oldId) { sb.Append("英灵召唤登记;"); break; }
            }
            catch { }

            // ⑥ 附庸家族始祖（ 加：同一份清单必须一起扫，否则"漏同步"看不见）
            try
            {
                if (VassalClanManager.HasFounderReference(oldId)) sb.Append("附庸家族始祖;");
            }
            catch { }

            try
            {
                if (WarbandManager.HasHeroReference(oldId)) sb.Append("侍从战团;");
            }
            catch { }

            return sb.ToString();
        }

        /// <summary>日志里的英雄名（拿不到就退回 id，绝不抛异常）</summary>
        private static string SafeName(Hero hero)
        {
            try
            {
                if (hero == null) return "（空）";
                if (hero.Name != null) return hero.Name.ToString();
                return hero.StringId;
            }
            catch { return "（名字读取失败）"; }
        }
    }
}
