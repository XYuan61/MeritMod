using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.GauntletUI;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台 · 自备贴图】把我们的 `TextureProvider` 补登记进引擎的「名字 → 类型」表。
    ///
    /// ==================== 为什么必须补（不是可选项） ====================
    /// `TextureWidget.UpdateTextureWidget()` 靠**类型名**创建 provider：
    ///     `TextureProvider = TextureProviderFactory.CreateInstance(TextureProviderName);`
    /// 而那张表只在**模块加载期建一次**（`GauntletUISubModule` → `WidgetInfo.Refresh()`）。
    /// 本 mod 的 dll 是「一包多版本加载器」延后 `Assembly.LoadFrom` 载入的 ⇒ **晚于建表那一刻**，
    /// 表里没有我们的类型 ⇒ `CreateInstance` 返回 null ⇒ `TextureWidget.OnRender` 第一行就 return
    /// ⇒ **整个控件什么都不画**，而那句 `Debug.FailedAssert` 在发布版被编译掉 ⇒ **零日志**。
    /// （同一条坑的完整实证与症状指纹 ⇒ `WorkshopMod_C#\内部经验记录` §十七）
    ///
    /// ==================== 做法（外科式，副作用为零） ====================
    /// · 拿 `TextureProviderFactory` 里那张 `private static Dictionary&lt;string, Type&gt;`（按**类型**找字段，不依赖字段名）；
    /// · 只写我们自己的键，用**索引器**赋值（不用 `Add`）⇒ 重名也不抛；
    /// · **不调用** `RefreshProviderTypes()` / `WidgetInfo.Refresh()` —— 它们先 `Clear()` 再逐个 `Add()`，
    ///   别的 mod 有同名 provider 就会中途抛异常并把表留在半成品状态，会连累别人。
    ///
    /// 【时机】`OnSubModuleLoad`（幂等守卫之后），必须早于任何 prefab 被解析。
    /// </summary>
    internal static class MeritTextureProviderRegistry
    {
        private static bool _applied;

        /// <summary>幂等：多次调用只做一次（加载器会把 OnSubModuleLoad 展开多次）。</summary>
        internal static void Apply()
        {
            if (_applied) return;
            _applied = true;

            try
            {
                Dictionary<string, Type> table = GetProviderTable();
                if (table != null)
                {
                    Register(table, typeof(MeritHubArtPanelProvider));
                    Register(table, typeof(MeritHubArtCardHeroProvider));
                    Register(table, typeof(MeritHubArtCardMeritProvider));
                    Register(table, typeof(MeritHubArtCardArchiveProvider));
                    Register(table, typeof(MeritHubArtCardCommandProvider));
                    Register(table, typeof(MeritHubArtCardCombatProvider));
                    Register(table, typeof(MeritHubArtCardTerritoryProvider));
                    Register(table, typeof(MeritHubArtCardArmoryProvider));
                    Register(table, typeof(MeritPanelArtFullscreenProvider));
                    Register(table, typeof(MeritHubArtCloseProvider));
                    // 其它自建面板的底图（按尺寸：一张图被多个面板共用）
                    Register(table, typeof(MeritPanelArt1100x720Provider));
                    Register(table, typeof(MeritPanelArt1180x740Provider));
                    Register(table, typeof(MeritPanelArt700x680Provider));
                    Register(table, typeof(MeritPanelArt440x250Provider));
                    Register(table, typeof(MeritPanelArt680x580Provider));
                    Register(table, typeof(MeritPanelArt520x420Provider));
                    Register(table, typeof(MeritPanelArt600x600Provider));
                    Register(table, typeof(MeritPanelArt800x680Provider));
                    Register(table, typeof(MeritButtonArtWideProvider));
                    Register(table, typeof(MeritButtonArtSquareProvider));
                    return;
                }

                // 兜底：私有字段没找到（将来引擎改结构）⇒ 退回引擎自己的公开刷新入口。
                // ⚠️ 它有"重名即抛异常"的风险，所以只作兜底、不作首选。
                MeritModSubModule.LogError(
                    "[军务台贴图] 找不到 TextureProvider 私有登记表（字段结构可能变了）⇒ 退回 WidgetInfo.Refresh() 兜底", null);
                WidgetInfo.Refresh();
                Dictionary<string, Type> t2 = GetProviderTable();
                Register(t2, typeof(MeritHubArtPanelProvider));
                Register(t2, typeof(MeritHubArtCardHeroProvider));
                Register(t2, typeof(MeritHubArtCardMeritProvider));
                Register(t2, typeof(MeritHubArtCardArchiveProvider));
                Register(t2, typeof(MeritHubArtCardCommandProvider));
                Register(t2, typeof(MeritHubArtCardCombatProvider));
                Register(t2, typeof(MeritHubArtCardTerritoryProvider));
                Register(t2, typeof(MeritHubArtCardArmoryProvider));
                Register(t2, typeof(MeritPanelArtFullscreenProvider));
                Register(t2, typeof(MeritHubArtCloseProvider));
                Register(t2, typeof(MeritPanelArt1100x720Provider));
                Register(t2, typeof(MeritPanelArt1180x740Provider));
                Register(t2, typeof(MeritPanelArt700x680Provider));
                Register(t2, typeof(MeritPanelArt440x250Provider));
                Register(t2, typeof(MeritPanelArt680x580Provider));
                Register(t2, typeof(MeritPanelArt520x420Provider));
                Register(t2, typeof(MeritPanelArt600x600Provider));
                Register(t2, typeof(MeritPanelArt800x680Provider));
                    Register(t2, typeof(MeritButtonArtWideProvider));
                    Register(t2, typeof(MeritButtonArtSquareProvider));
                MeritModSubModule.LogInfo("[军务台贴图] 已用 WidgetInfo.Refresh() 重建登记表（兜底路径）");
            }
            catch (Exception ex)
            {
                // 绝不静默：登记失败 = 面板贴图不显示，必须留痕（界面本身仍能用原生画布兜底）
                MeritModSubModule.LogError("[军务台贴图] TextureProvider 登记失败（面板退回原生画布）", ex);
            }
        }

        /// <summary>拿到「名字 → 类型」的私有静态字典（按类型匹配，不依赖字段名，抗引擎改名）。</summary>
        private static Dictionary<string, Type> GetProviderTable()
        {
            try
            {
                FieldInfo[] fields = typeof(TextureProviderFactory).GetFields(
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                foreach (FieldInfo f in fields)
                {
                    if (f.FieldType == typeof(Dictionary<string, Type>))
                    {
                        return f.GetValue(null) as Dictionary<string, Type>;
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台贴图] 读取 TextureProvider 登记表字段异常", ex);
            }
            return null;
        }

        private static void Register(Dictionary<string, Type> table, Type providerType)
        {
            if (table == null)
            {
                MeritModSubModule.LogError("[军务台贴图] 登记表为 null，无法登记 " + providerType.Name, null);
                return;
            }
            try
            {
                string key = providerType.Name;      // 引擎就是按 type.Name 登记的
                table[key] = providerType;            // 索引器：重名也不抛
                Type check;
                bool ok = table.TryGetValue(key, out check) && check == providerType;
                MeritModSubModule.LogInfo("[军务台贴图] 登记 TextureProvider：名字["
                    + key + "] 写入成功=" + ok
                    + "（公开=" + providerType.IsPublic
                    + "，无参构造可创建=" + (providerType.GetConstructor(Type.EmptyTypes) != null) + "）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[军务台贴图] 登记 TextureProvider 失败：" + providerType.Name, ex);
            }
        }
    }
}
