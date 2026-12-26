using System;
using HarmonyLib;
using MeritMod.Core;                       // MeritDebug / MeritConvoyService / MeritTroopDeliveryService 都在这里
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// 荣军院自建队伍的**对外保护**（ 维护者报障后新增）：
    ///   ① 家徽必须显示**玩家家族旗**，不能显示王国旗；
    ///   ② 玩家**不能攻击自己的这些队**。
    ///
    /// 【触发（维护者原话）】「我发现我可以攻击我的运兵队，可能运粮队也可以攻击。
    ///   并且我发现队伍的家徽是王国的，不是我家族的。」
    ///
    /// ═══════════════════════ ① 家徽为什么是王国的 ═══════════════════════
    /// 原生 `MobileParty.Banner` 的取值链（反编译 v1.4 实证）：
    ///   1. `Party.CustomBanner != null` ⇒ 用它；
    ///   2. `PartyComponent.GetDefaultComponentBanner() != null` ⇒ 用它；
    ///   3. `MapFaction != null` ⇒ 用它（**就是这一步落到王国**）。
    /// ⚠️ 而 `CustomPartyComponent.GetDefaultComponentBanner()` **硬返回 `null`**，
    ///   我们又从没设过 `CustomBanner` ⇒ 必然掉到第 3 步；
    ///   玩家**加入王国**后 `MapFaction`（= `ActualClan.MapFaction`）就是**王国** ⇒ **显示王国旗**。
    ///   玩家不在王国时 `MapFaction` 是自家家族 ⇒ 那时看着"是对的"，所以问题只在入国后暴露。
    ///
    /// 【修法】建队后显式设一次 `Party.SetCustomBanner(...)`（**公开方法**；`CustomBanner` 本身是 private set）。
    ///   ⚠️ 传**拷贝**（`new Banner(源)`）而不是原对象本身：`CustomBanner` 是 `[SaveableProperty(215)]`
    ///   ⇒ 随档序列化；共享同一个 `Banner` 实例会让"改家族旗"之类的操作产生意外联动。
    ///
    /// ═══════════════════════ ② 为什么能攻击自己的队 ═══════════════════════
    /// 全项目**原本没有任何"禁止攻击自家队"的防线**（本次逐文件核对确认）。
    /// 玩家点攻击时原生走 `EncounterManager.StartPartyEncounter(玩家, 目标队)`，
    /// 两边 `MapFaction` 不同 ⇒ 直接 `StartBattleAction.Apply` 开打。
    ///
    /// 【修法】在 `EncounterManager.StartPartyEncounter` 加一道**极窄**的 Prefix。
    ///   ⚠️⚠️ **必须极窄**：`VassalDiplomacyGuard` 记着一次事故 —— 曾经在 `StartPartyEncounter`
    ///   上做宽判据，**把对话也一起拦死了**（`EncounterGameMenuBehavior` 里
    ///   `StartPartyEncounter` 是进入 `encounter` 菜单的**必经之路**，对话也走它）。
    ///   所以这里只拦一种情形：**一方是玩家主队、另一方是我方自建队**；其余一律放行
    ///   （对话、加入战团、守军出击…全不受影响）。
    ///
    /// 【为什么不拦自动遭遇】`EncounterManager.HandleEncounterForMobileParty` 那条链
    ///   要求 `ShortTermTargetParty` 且由该队**主动**发起 —— 我们的队从不把玩家当目标
    ///   ⇒ 那条路碰不到我们（原生源码已逐行核对）。手动点攻击才走本补丁管的那条路。
    ///   （顺带：本项目对**侍从队**已有一道 `SquireAutoEncounterBlockPatch`，拦的正是自动遭遇链。）
    /// </summary>
    internal static class MeritPartySelfProtection
    {
        private const string LogTag = "荣军院";

        /// <summary>这支队伍是不是**我们建的**、且需要保护（送兵队 / 押送车队）。</summary>
        public static bool IsProtectedParty(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                return MeritTroopDeliveryService.HasDeliveryMark(mp)
                    || MeritConvoyService.HasConvoyMark(mp);
            }
            catch { return false; }
        }

        /// <summary>玩家可见名（日志/提示用；取不到退 StringId）。</summary>
        public static string NameOf(MobileParty mp)
        {
            try
            {
                if (mp == null) return "?";
                if (mp.Name != null)
                {
                    string n = mp.Name.ToString();
                    if (!string.IsNullOrEmpty(n)) return n;
                }
                return mp.StringId ?? "?";
            }
            catch { return "?"; }
        }

        // ═════════════════════ ① 家徽：设成玩家家族旗 ═════════════════════

        /// <summary>
        /// 把某支自建队的家徽设成**玩家家族的旗**。幂等（已经是就早退）。
        /// ⚠️ 失败**不静默**（家徽错了玩家一眼看得见），但也**绝不抛**（不能让建队因为家徽而失败）。
        /// </summary>
        public static void ApplyClanBanner(MobileParty mp)
        {
            if (mp == null) return;
            try
            {
                Clan clan = Clan.PlayerClan;
                if (clan == null) return;
                Banner want = clan.Banner;
                if (want == null || mp.Party == null) return;

                // 已经是同一面旗 ⇒ 早退（`Banner` 没有值相等重载 ⇒ 按 **码 + 两个色号** 比）
                // ⚠️ 实测 API：`Banner.BannerCode` 是字符串；颜色**只有 Get*ColorId() 取色号**，
                //   **没有** `BannerCodeText` / `GetPrimaryColor()`（编译期已证，别再写那两个名字）。
                Banner now = mp.Party.CustomBanner;
                if (now != null
                    && string.Equals(now.BannerCode, want.BannerCode, StringComparison.Ordinal)
                    && now.GetPrimaryColorId() == want.GetPrimaryColorId()
                    && now.GetSecondaryColorId() == want.GetSecondaryColorId())
                {
                    return;
                }

                // ⚠️ 传**拷贝**（`new Banner(源)`）：`CustomBanner` 随档序列化，别让多支队伍共享同一实例
                mp.Party.SetCustomBanner(new Banner(want));

                MeritDebug.Log(LogTag, string.Format(
                    "[家徽] {0}（{1}）已设为玩家家族旗（不设的话会落到 MapFaction ⇒ 入国后显示王国旗）",
                    NameOf(mp), mp.StringId));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("设置自建队伍家徽异常（" + NameOf(mp) + "）", ex);
            }
        }

        /// <summary>[保护] 提示节流状态：同一支队伍 5 秒内只提示一次（玩家可能连点）。</summary>
        internal static class NoticeState
        {
            public static string LastPartyId;
            public static DateTime LastUtc = DateTime.MinValue;

            /// <summary>该不该再提示一次（同队 + 5 秒内 ⇒ 不提示）。</summary>
            public static bool ShouldNotice(string partyId)
            {
                DateTime now = DateTime.UtcNow;
                if (LastPartyId == partyId && (now - LastUtc).TotalSeconds < 5.0) return false;
                LastPartyId = partyId;
                LastUtc = now;
                return true;
            }
        }
    }

    /// <summary>
    /// 玩家攻击自己队伍时的拦截（说明见 <see cref="MeritPartySelfProtection"/>）。
    /// ⚠️ 判据**极窄**：只在"一方是玩家主队、另一方是我方自建队"时返回 false，其余全部放行。
    /// </summary>
    [HarmonyPatch(typeof(EncounterManager), "StartPartyEncounter")]
    internal static class MeritSelfPartyAttackBlockPatch
    {
        static bool Prefix(PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                PartyBase main = PartyBase.MainParty;
                if (main == null) return true;

                // 只看"玩家当主角"的那一侧；其余（AI 互打、加入战团、守军出击…）一律放行
                bool playerAttacking = attackerParty == main;
                bool playerDefending = defenderParty == main;
                if (!playerAttacking && !playerDefending) return true;

                PartyBase other = playerAttacking ? defenderParty : attackerParty;
                if (other == null || !other.IsMobile) return true;

                MobileParty otherParty = other.MobileParty;
                if (!MeritPartySelfProtection.IsProtectedParty(otherParty)) return true;

                // ── 到这里：玩家正在对自己建的队动手 ⇒ 拦住 ──
                string name = MeritPartySelfProtection.NameOf(otherParty);
                if (MeritPartySelfProtection.NoticeState.ShouldNotice(otherParty.StringId))
                {
                    MeritModSubModule.LogWarn(string.Format(
                        "[保护] 拦下「攻击自家队伍」：玩家 → {0}（{1}）｜这是本院自己的队，不能打",
                        name, otherParty.StringId));
                    InformationManager.DisplayMessage(new InformationMessage(
                        string.Format("「{0}」是本院自己的队伍，不能攻击。", name)));
                }
                return false;
            }
            catch (Exception ex)
            {
                // 失败**放行**：绝不因为保护补丁自己出错而卡住原生流程
                MeritModSubModule.LogError("自家队伍攻击拦截异常（已放行）", ex);
                return true;
            }
        }
    }
}
