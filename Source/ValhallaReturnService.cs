using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 英灵「归殿」：把召唤在外的英灵侍从送回英灵殿，并解锁该英灵（可再次召唤）。
    ///
    /// 规则（维护者  拍板）：
    ///   · 一条英灵同时只能有一位在外；召唤过一次后，必须等他归殿才能再召唤。
    ///   · 归殿方式三种：玩家对话收回 / 英灵在外**阵亡** / 英灵被**遣散** —— 后两种等同"魂归英灵殿"。
    ///
    /// 判定「谁是英灵侍从」：
    ///   `SquireInfo.ValhallaSnapshotId` 非空（新档），或该侍从的档案来源是
    ///   `VeteranRecord.OriginValhallaSummon`（老档兜底，那时还没有 SnapshotId 字段）。
    /// </summary>
    public static class ValhallaReturnService
    {
        /// <summary>取该英雄的侍从档案；只有"英灵侍从"才返回非空</summary>
        public static SquireInfo GetValhallaInfo(Hero hero)
        {
            if (hero == null) return null;
            try
            {
                SquireInfo info = SquireManager.Squires.Find(
                    s => s != null && s.HeroStringId == hero.StringId);
                if (info == null) return null;
                return IsSummonOrigin(info) ? info : null;
            }
            catch { return null; }
        }

        /// <summary>该英雄是不是从英灵殿召唤而来的英灵（对话选项据此显示）</summary>
        public static bool IsValhallaSquire(Hero hero)
        {
            return GetValhallaInfo(hero) != null;
        }

        /// <summary>该侍从是否来自英灵殿（含老档兜底判据）</summary>
        private static bool IsSummonOrigin(SquireInfo info)
        {
            try
            {
                if (info == null) return false;
                if (!string.IsNullOrEmpty(info.ValhallaSnapshotId)) return true;

                // 老档兜底：这条侍从的档案来源就是"自英灵殿召唤"
                if (string.IsNullOrEmpty(info.SourceVeteranId)) return false;
                VeteranRecord rec = MeritDataManager.Veterans.Find(
                    v => v != null && v.InstanceId == info.SourceVeteranId);
                return rec != null && rec.OriginText == VeteranRecord.OriginValhallaSummon;
            }
            catch { return false; }
        }

        /// <summary>能否归殿（不能时给出侍从口吻的理由，供劝阻台词使用）</summary>
        public static bool CanReturn(Hero hero, out string reason)
        {
            reason = null;
            if (hero == null) { reason = "无效的角色"; return false; }
            if (hero == Hero.MainHero) { reason = "不能把自己送回英灵殿"; return false; }
            if (!hero.IsAlive) { reason = "他已经不在了"; return false; }
            if (GetValhallaInfo(hero) == null) { reason = "他并非从英灵殿归来的英灵"; return false; }
            return true;
        }

        /// <summary>
        /// 归殿：驻留中先自动召回 → 移出名册 → 解除支持者 → 干净移除英雄 → 解锁英灵 → 清理档案。
        /// ⚠️ 用 `KillCharacterAction.ApplyByRemove`（原生 `KillCharacterActionDetail.Lost` 语义），
        ///   不会留下尸体或死亡提示，正是"归于英灵殿"该有的效果。
        /// </summary>
        public static bool ReturnToValhalla(Hero hero, out string reason)
        {
            reason = null;
            if (!CanReturn(hero, out reason)) return false;

            SquireInfo info = GetValhallaInfo(hero);
            string snapshotId = info != null ? info.ValhallaSnapshotId : null;
            string heroStringId = hero.StringId;
            string heroName = hero.Name != null ? hero.Name.ToString() : "英灵";

            try
            {
                // ① 若正驻留荣军院 → 先走官方召回（清头人身份 / 离开定居点 / 回到队伍），
                //    否则直接让他消失会留下"停在村里的头人"脏状态
                try
                {
                    if (MeritHallStationService.IsStationed(hero))
                    {
                        string recallReason;
                        MeritHallStationService.Recall(hero, out recallReason);
                    }
                }
                catch (Exception ex) { MeritDebug.Log("英灵殿", "归殿前召回异常: " + ex.Message); }

                // ② 从玩家队伍名册移除
                try
                {
                    if (hero.PartyBelongedTo == MobileParty.MainParty)
                        MobileParty.MainParty.MemberRoster.RemoveTroop(hero.CharacterObject);
                }
                catch (Exception ex) { MeritDebug.Log("英灵殿", "归殿移出名册异常: " + ex.Message); }

                // ③ 解除权贵支持者关系（曾驻留成头人时会挂上）
                try { if (hero.SupporterOf == Clan.PlayerClan) hero.SupporterOf = null; } catch { }

                // ④ 干净移除英雄
                KillCharacterAction.ApplyByRemove(hero, false);

                // ⑤ 解锁英灵（两个方向都试：按快照 id、按召唤者英雄 id）
                if (!string.IsNullOrEmpty(snapshotId)) UnlockBySnapshotId(snapshotId);
                UnlockBySummonedHero(heroStringId);

                // ⑥ 清理侍从注册与档案
                try { if (info != null) SquireManager.Squires.Remove(info); } catch { }
                try
                {
                    if (info != null && !string.IsNullOrEmpty(info.SourceVeteranId))
                    {
                        VeteranRecord rec = MeritDataManager.Veterans.Find(
                            v => v != null && v.InstanceId == info.SourceVeteranId);
                        if (rec != null) MeritDataManager.Veterans.Remove(rec);
                    }
                }
                catch (Exception ex) { MeritDebug.Log("英灵殿", "归殿清理档案异常: " + ex.Message); }

                MeritDebug.Log("英灵殿", string.Format("归殿完成: {0}（英雄 {1}）", heroName, heroStringId));
                InformationManager.DisplayMessage(new InformationMessage(
                    string.Format("{0} 已归于英灵殿。", heroName)));
                return true;
            }
            catch (Exception ex)
            {
                reason = "归殿过程中发生异常（详见运行日志）";
                MeritModSubModule.LogError("ValhallaReturnService.ReturnToValhalla异常", ex);
                return false;
            }
        }

        /// <summary>按快照 id 解锁英灵</summary>
        public static void UnlockBySnapshotId(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)) return;
            try
            {
                ValhallaHero snap = ValhallaManager.Get(snapshotId);
                if (snap != null && !string.IsNullOrEmpty(snap.SummonedHeroStringId))
                {
                    snap.SummonedHeroStringId = null;
                    MeritDebug.Log("英灵殿", "英灵已解锁（归殿）: " + snap.DisplayName);
                }
            }
            catch { }
        }

        /// <summary>按"召唤在外的英雄 id"解锁英灵（归殿 / 阵亡 / 遣散都用它）</summary>
        public static void UnlockBySummonedHero(string heroStringId)
        {
            if (string.IsNullOrEmpty(heroStringId)) return;
            try
            {
                foreach (ValhallaHero h in ValhallaManager.Heroes)
                {
                    if (h == null) continue;
                    if (h.SummonedHeroStringId == heroStringId)
                    {
                        h.SummonedHeroStringId = null;
                        MeritDebug.Log("英灵殿", "英灵已解锁（召唤者离世或归殿）: " + h.DisplayName);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 老档自愈：升级上来的存档里，此前召唤在外的英灵没有登记（当时还没有本机制），
        /// 会被误判成"可召唤"。用 `SquireInfo.SourceTroopId == 快照.TroopId` 这条同源关系回填。
        /// 返回回填条数。
        /// </summary>
        public static int EnsureSummonRecords()
        {
            int fixedCount = 0;
            try
            {
                foreach (SquireInfo info in SquireManager.Squires.ToList())
                {
                    if (info == null || string.IsNullOrEmpty(info.HeroStringId)) continue;
                    if (!IsSummonOrigin(info)) continue;

                    Hero hero = MeritDataManager.FindBoundHero(info.HeroStringId);
                    if (hero == null || !hero.IsAlive) continue;   // 已经不在了的，下次召唤自然解锁

                    // 已经登记过（新档正常路径）
                    if (!string.IsNullOrEmpty(info.ValhallaSnapshotId))
                    {
                        ValhallaHero owned = ValhallaManager.Get(info.ValhallaSnapshotId);
                        if (owned != null && !string.IsNullOrEmpty(owned.SummonedHeroStringId)) continue;
                    }

                    // 按同源兵种 id 找回对应快照
                    ValhallaHero snap = ValhallaManager.Heroes.Find(h =>
                        h != null
                        && h.TroopId == info.SourceTroopId
                        && string.IsNullOrEmpty(h.SummonedHeroStringId));
                    if (snap == null) continue;

                    snap.SummonedHeroStringId = info.HeroStringId;
                    snap.SummonedDay = MeritDataManager.GetCurrentDay();
                    if (string.IsNullOrEmpty(info.ValhallaSnapshotId))
                        info.ValhallaSnapshotId = snap.SnapshotId;
                    fixedCount++;
                    MeritDebug.Log("英灵殿", string.Format(
                        "召唤记录回填：{0} 仍在外（英雄 {1}）", snap.DisplayName, info.HeroStringId));
                }

                if (fixedCount > 0)
                    MeritDebug.Log("英灵殿", string.Format("召唤记录自愈：回填 {0} 位仍在外面的英灵", fixedCount));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaReturnService.EnsureSummonRecords异常", ex);
            }
            return fixedCount;
        }
    }
}
