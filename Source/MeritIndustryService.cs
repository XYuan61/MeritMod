using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院**产业建造/拆除**的逻辑层（模块 B 深化）。
    ///
    /// 口径（维护者  拍板）：
    ///   · **玩家自选建造**：每级给 N 个槽位（1/2/3），从该级解锁的产业池里挑。
    ///   · **只花钱、不等待、不消耗物资**（沿用"物资消耗已取消"的口径，不再引入未验证的物品 id）。
    ///   · 建好**当晚就按产业产出**（走 `MeritHallManager.ProduceDaily` 的既有管线）。
    ///   · 拆除**全额退款一半**，槽位立刻释放。
    ///
    /// ⚠️ 产业数据一律走 `MeritIndustryData`（物品 id 全部来自实测清单），本类不碰物品 id。
    /// </summary>
    internal static class MeritIndustryService
    {
        /// <summary>拆除返还比例（一半）</summary>
        private const float RefundRatio = 0.5f;

        public static List<string> GetBuilt(Settlement s)
        {
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return new List<string>();
            if (rec.BuiltIndustries == null) rec.BuiltIndustries = new List<string>();
            return rec.BuiltIndustries;
        }

        public static int GetUsedSlots(Settlement s)
        {
            return GetBuilt(s).Count;
        }

        public static int GetFreeSlots(Settlement s)
        {
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return 0;
            int free = MeritIndustryData.GetSlotCount(rec.Level) - GetUsedSlots(s);
            return free > 0 ? free : 0;
        }

        /// <summary>能不能建这个产业（给面板/菜单做置灰与提示用）</summary>
        public static bool CanBuild(Settlement s, MeritIndustryData.Industry ind, out string reason)
        {
            reason = null;
            try
            {
                if (s == null || ind == null) { reason = "据点或产业无效"; return false; }
                MeritHallRecord rec = MeritHallManager.FindHall(s);
                if (rec == null) { reason = "这里不是荣军院"; return false; }

                if (ind.RequiredLevel > rec.Level)
                {
                    reason = string.Format("需要荣军院 {0} 级（当前 {1} 级）", ind.RequiredLevel, rec.Level);
                    return false;
                }
                if (GetBuilt(s).Contains(ind.Key)) { reason = "该产业已经建过了"; return false; }

                int free = MeritIndustryData.GetSlotCount(rec.Level) - GetUsedSlots(s);
                if (free <= 0)
                {
                    reason = string.Format("产业槽位已满（{0}/{1}），先拆掉一个或扩建荣军院",
                        GetUsedSlots(s), MeritIndustryData.GetSlotCount(rec.Level));
                    return false;
                }

                // 产物取不到就别让玩家花冤枉钱（跨版本物品缺失时）
                if (MeritIndustryData.ResolveItem(ind.ItemId) == null)
                {
                    reason = string.Format("这个产业在当前的游戏版本里没有产物（缺少物品 {0}）", ind.ItemId);
                    return false;
                }

                int gold = Hero.MainHero != null ? Hero.MainHero.Gold : 0;
                if (gold < ind.Cost)
                {
                    reason = string.Format("需要 {0} 第纳尔（当前 {1}）", ind.Cost, gold);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryService.CanBuild异常", ex);
                reason = "检查失败（详见日志）";
                return false;
            }
        }

        /// <summary>建造一个产业。成功返回 true 并扣钱。</summary>
        public static bool Build(Settlement s, string key, out string reason)
        {
            reason = null;
            try
            {
                MeritIndustryData.Industry ind = MeritIndustryData.Find(key);
                if (ind == null) { reason = "没有这个产业"; return false; }

                if (!CanBuild(s, ind, out reason)) return false;

                if (ind.Cost > 0)
                    GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, ind.Cost, true);

                GetBuilt(s).Add(ind.Key);

                MeritHallRecord rec = MeritHallManager.FindHall(s);
                MeritDebug.Log("荣军院", string.Format(
                    "[产业] {0} 建造「{1}」（{2}→{3}，花费 {4}）| 槽位 {5}/{6}",
                    s.StringId, ind.DisplayName, ind.ItemId, ind.BaseYield, ind.Cost,
                    GetUsedSlots(s), MeritIndustryData.GetSlotCount(rec != null ? rec.Level : 1)));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "荣军院建成了「{0}」，每晚产出 {1} ×{2}。", ind.DisplayName, ind.ItemId, ind.BaseYield)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryService.Build异常", ex);
                reason = "建造失败（详见日志）";
                return false;
            }
        }

        /// <summary>拆掉一个产业（返还一半造价，释放槽位）。</summary>
        public static bool Remove(Settlement s, string key, out string reason)
        {
            reason = null;
            try
            {
                MeritIndustryData.Industry ind = MeritIndustryData.Find(key);
                if (ind == null) { reason = "没有这个产业"; return false; }

                List<string> built = GetBuilt(s);
                if (!built.Contains(ind.Key)) { reason = "这个产业还没建"; return false; }

                built.Remove(ind.Key);

                int refund = (int)Math.Round(ind.Cost * RefundRatio);
                if (refund > 0)
                    GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, refund, true);

                MeritDebug.Log("荣军院", string.Format(
                    "[产业] {0} 拆除「{1}」，返还 {2} | 槽位 {3}",
                    s.StringId, ind.DisplayName, refund, GetUsedSlots(s)));

                InformationManager.DisplayMessage(new InformationMessage(string.Format(
                    "已拆除「{0}」，返还 {1} 第纳尔。", ind.DisplayName, refund)));
                return true;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryService.Remove异常", ex);
                reason = "拆除失败（详见日志）";
                return false;
            }
        }

        /// <summary>当前可建造的产业（面板/菜单用；含"没解锁的"由调用方自己筛）</summary>
        public static List<MeritIndustryData.Industry> GetBuildable(Settlement s)
        {
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return new List<MeritIndustryData.Industry>();
            return MeritIndustryData.GetBuildable(rec.Level, GetBuilt(s));
        }

        /// <summary>该等级已解锁但**尚未解锁**的产业也别丢，面板要把它们列出来让玩家看到成长目标</summary>
        public static List<MeritIndustryData.Industry> GetLocked(Settlement s)
        {
            var result = new List<MeritIndustryData.Industry>();
            MeritHallRecord rec = MeritHallManager.FindHall(s);
            if (rec == null) return result;
            for (int i = 0; i < MeritIndustryData.All.Count; i++)
            {
                MeritIndustryData.Industry ind = MeritIndustryData.All[i];
                if (ind.RequiredLevel > rec.Level) result.Add(ind);
            }
            return result;
        }
    }
}
