using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣军院**产业系统**（模块 B 深化）：每个产业固定产一样货，按荣军院等级解锁槽位。
    ///
    /// ⚠️ 物品 id 的来历：全部取自游戏里 `[产业诊断]` 打出来的**真实商品清单**
    ///   （`DumpTradeGoods` 枚举 `ObjectManager` 里所有 `IsTradeGood` 的 `ItemObject`， 实测 41 种）。
    ///   **绝不再凭记忆写 id** —— 上次升级物资就是因为猜 `hardwood`/`iron`/`tools` 的 id 而整个作废。
    ///   运行期用 `ObjectManager.GetObject<ItemObject>(id)` 解析，**查不到就跳过并记日志**（跨版本安全）。
    ///
    /// 头人增益（模块 C 口径）：
    ///   · **平民头人**：每人 **+10% 全部产业产量**（他们管生产）
    ///   · **贵族头人**：不加产量，走军事线（招募档位 / 贵族兵 / 驻军上限 / 巡逻队）
    /// </summary>
    internal static class MeritIndustryData
    {
        public sealed class Industry
        {
            public string Key;          // 存档里记的稳定键（不用物品 id，避免物品改名就丢档）
            public string ItemId;       // 真实物品 id（来自 [产业诊断] 清单）
            public string DisplayName;  // 面板/日志上显示的中文名
            public int RequiredLevel;
            public int Cost;
            public int BaseYield;
        }

        /// <summary>
        /// 产业总表（31 个）。槽位数 = 等级（1/2/3），所以每级只是"可选池"变大。
        /// ⚠️ 所有 `ItemId` 都来自实测清单；`trash` / `stolen_goods` 这种莫名其妙的**不要**收进来。
        /// </summary>
        public static readonly List<Industry> All = new List<Industry>
        {
            // ── 一级：地里种的、山上砍的（开局就能建） ──
            new Industry { Key = "farm",      ItemId = "grain",    DisplayName = "麦田",   RequiredLevel = 1, Cost = 0,     BaseYield = 8 },
            new Industry { Key = "lumber",    ItemId = "hardwood", DisplayName = "林场",   RequiredLevel = 1, Cost = 0,     BaseYield = 6 },
            new Industry { Key = "hunt",      ItemId = "meat",     DisplayName = "猎场",   RequiredLevel = 1, Cost = 0,     BaseYield = 5 },
            new Industry { Key = "vineyard",  ItemId = "grape",    DisplayName = "葡萄园", RequiredLevel = 1, Cost = 0,     BaseYield = 5 },
            new Industry { Key = "flax",      ItemId = "flax",     DisplayName = "亚麻田", RequiredLevel = 1, Cost = 0,     BaseYield = 5 },
            // ⚠️ 物品 id 是 `cotton`，但游戏里的名字是「生丝（Raw Silk）」——不是棉花，别按 id 望文生义
            new Industry { Key = "cotton",    ItemId = "cotton",   DisplayName = "桑园",   RequiredLevel = 1, Cost = 0,     BaseYield = 4 },
            new Industry { Key = "olives",    ItemId = "olives",   DisplayName = "橄榄园", RequiredLevel = 1, Cost = 0,     BaseYield = 5 },
            new Industry { Key = "fur",       ItemId = "fur",      DisplayName = "毛皮猎场", RequiredLevel = 1, Cost = 0,   BaseYield = 4 },
            new Industry { Key = "fish",      ItemId = "fish",     DisplayName = "渔场",   RequiredLevel = 1, Cost = 0,     BaseYield = 6 },
            new Industry { Key = "datefruit", ItemId = "date_fruit", DisplayName = "枣椰园", RequiredLevel = 1, Cost = 0,   BaseYield = 5 },

            // ── 二级：原料初加工 ──
            new Industry { Key = "tannery",   ItemId = "hides",    DisplayName = "制皮坊", RequiredLevel = 2, Cost = 8000,  BaseYield = 6 },
            new Industry { Key = "mine",      ItemId = "iron",     DisplayName = "铁矿场", RequiredLevel = 2, Cost = 8000,  BaseYield = 5 },
            new Industry { Key = "saltworks", ItemId = "salt",     DisplayName = "盐场",   RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },
            new Industry { Key = "claypit",   ItemId = "clay",     DisplayName = "黏土坑", RequiredLevel = 2, Cost = 8000,  BaseYield = 6 },
            new Industry { Key = "sheepfold", ItemId = "wool",     DisplayName = "牧羊场", RequiredLevel = 2, Cost = 8000,  BaseYield = 5 },
            new Industry { Key = "butter",    ItemId = "butter",   DisplayName = "牧牛场", RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },
            new Industry { Key = "cheese",    ItemId = "cheese",   DisplayName = "奶酪坊", RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },
            new Industry { Key = "beer",      ItemId = "beer",     DisplayName = "啤酒坊", RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },
            new Industry { Key = "leather",   ItemId = "leather",  DisplayName = "鞣革坊", RequiredLevel = 2, Cost = 8000,  BaseYield = 4 },
            new Industry { Key = "charcoal",  ItemId = "charcoal", DisplayName = "炭窑",   RequiredLevel = 2, Cost = 8000,  BaseYield = 5 },

            // ── 三级：精工与特产 ──
            new Industry { Key = "feltworks", ItemId = "felt",     DisplayName = "制毡坊", RequiredLevel = 3, Cost = 20000, BaseYield = 5 },
            new Industry { Key = "sawmill",   ItemId = "planks",   DisplayName = "木材厂", RequiredLevel = 3, Cost = 20000, BaseYield = 4 },
            new Industry { Key = "smithy",    ItemId = "tools",    DisplayName = "工具坊", RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
            new Industry { Key = "silvermine",ItemId = "silver",   DisplayName = "银矿",   RequiredLevel = 3, Cost = 20000, BaseYield = 2 },
            new Industry { Key = "winery",    ItemId = "wine",     DisplayName = "酒坊",   RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
            new Industry { Key = "weavery",   ItemId = "linen",    DisplayName = "纺织坊", RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
            new Industry { Key = "pottery",   ItemId = "pottery",  DisplayName = "陶窑",   RequiredLevel = 3, Cost = 20000, BaseYield = 4 },
            new Industry { Key = "spice",     ItemId = "spice",    DisplayName = "香料行", RequiredLevel = 3, Cost = 20000, BaseYield = 2 },
            new Industry { Key = "jewelry",   ItemId = "jewelry",  DisplayName = "首饰坊", RequiredLevel = 3, Cost = 20000, BaseYield = 2 },
            new Industry { Key = "oil",       ItemId = "oil",      DisplayName = "榨油坊", RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
            new Industry { Key = "velvet",    ItemId = "velvet",   DisplayName = "丝织坊", RequiredLevel = 3, Cost = 20000, BaseYield = 3 },
        };

        /// <summary>按 id 解析物品（跨版本安全：查不到返回 null，由调用方跳过并记日志）</summary>
        public static ItemObject ResolveItem(string itemId)
        {
            try
            {
                if (string.IsNullOrEmpty(itemId)) return null;
                return TaleWorlds.Core.Game.Current?.ObjectManager?.GetObject<ItemObject>(itemId);
            }
            catch { return null; }
        }

        /// <summary>
        /// 物品的**中文显示名**（面板/提示里用）。
        /// ⚠️ 别把 `StringId`（grain / hardwood 这种英文 id）直接显示给玩家 —— 界面上要中文。
        /// 名字走 `ItemObject.Name`，跟随游戏语言；取不到就退回 id。
        /// </summary>
        public static string GetItemDisplayName(string itemId)
        {
            ItemObject it = ResolveItem(itemId);
            if (it == null) return itemId;
            try { return it.Name != null ? it.Name.ToString() : itemId; }
            catch { return itemId; }
        }

        /// <summary>该等级能建几个产业（槽位数 = 等级，1/2/3）</summary>
        public static int GetSlotCount(int hallLevel)
        {
            if (hallLevel <= 1) return 1;
            if (hallLevel == 2) return 2;
            return 3;
        }

        public static Industry Find(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < All.Count; i++)
                if (All[i].Key == key) return All[i];
            return null;
        }

        /// <summary>该等级解锁、且当前**还没建**的产业（给面板"可建造"栏用）</summary>
        public static List<Industry> GetBuildable(int hallLevel, List<string> built)
        {
            var result = new List<Industry>();
            for (int i = 0; i < All.Count; i++)
            {
                Industry ind = All[i];
                if (ind.RequiredLevel > hallLevel) continue;
                if (built != null && built.Contains(ind.Key)) continue;
                result.Add(ind);
            }
            return result;
        }

        /// <summary>
        /// 算出某座荣军院今天该产多少、产什么。
        /// ⚠️ **平民头人每人 +10%**（模块 C 口径）；贵族头人不加产量。
        /// 产物按 id 解析，取不到就跳过并记日志（绝不让一个坏 id 拖垮整条产出线）。
        /// </summary>
        public static List<KeyValuePair<ItemObject, int>> CalcDailyOutput(Settlement s, List<string> built)
        {
            var output = new List<KeyValuePair<ItemObject, int>>();
            try
            {
                if (s == null || built == null || built.Count == 0) return output;

                int commoners = MeritHallManager.CountCommonerHeadmen(s);
                float mult = commoners > 0 ? 1f + 0.10f * commoners : 1f;

                for (int i = 0; i < built.Count; i++)
                {
                    Industry ind = Find(built[i]);
                    if (ind == null) continue;

                    ItemObject item = ResolveItem(ind.ItemId);
                    if (item == null)
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[产业] 产业 {0} 的物品 id「{1}」在本版本里解析不到，本次跳过", ind.Key, ind.ItemId));
                        continue;
                    }

                    int amount = (int)Math.Round(ind.BaseYield * mult);
                    if (amount <= 0) continue;
                    output.Add(new KeyValuePair<ItemObject, int>(item, amount));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryData.CalcDailyOutput异常", ex);
            }
            return output;
        }

        /// <summary>按等级把可选产业打一遍（读档时调用，让玩家/排查者一眼看到整张表）</summary>
        public static void DumpIndustryTable()
        {
            try
            {
                for (int lv = 1; lv <= 3; lv++)
                {
                    var names = new List<string>();
                    for (int i = 0; i < All.Count; i++)
                    {
                        Industry ind = All[i];
                        if (ind.RequiredLevel != lv) continue;
                        bool ok = ResolveItem(ind.ItemId) != null;
                        names.Add(string.Format("{0}→{1}{2}", ind.DisplayName, ind.ItemId, ok ? "" : "⚠解析失败"));
                    }
                    MeritDebug.Log("荣军院", string.Format("[产业表] {0} 级解锁 {1} 种：{2}",
                        lv, names.Count, string.Join("、", names.ToArray())));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryData.DumpIndustryTable异常", ex);
            }
        }

        /// <summary>
        /// 【诊断】把所有**可交易商品**的真实 id 与名字打进运行日志。
        /// 用途：将来要扩充产业表时，照这份真实清单挑产物，而不是猜 id。
        /// </summary>
        public static void DumpTradeGoods()
        {
            try
            {
                var names = new List<string>();
                // ⚠️ `ItemObject.All` 不存在（只有 `CharacterObject.All` 那类特例），得走 ObjectManager。
                var all = TaleWorlds.Core.Game.Current?.ObjectManager?.GetObjectTypeList<ItemObject>();
                if (all == null) return;
                foreach (ItemObject item in all)
                {
                    if (item == null || !item.IsTradeGood) continue;
                    string nm = null;
                    try { nm = item.Name != null ? item.Name.ToString() : null; } catch { }
                    names.Add(string.Format("{0}({1})", item.StringId, nm ?? "?"));
                }
                MeritDebug.Log("荣军院", string.Format("[产业诊断] 本版本共有 {0} 种可交易商品：{1}",
                    names.Count, string.Join("、", names.ToArray())));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritIndustryData.DumpTradeGoods异常", ex);
            }
        }
    }
}
