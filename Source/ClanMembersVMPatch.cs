using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace MeritMod.Core
{
    /// <summary>
    /// 家族界面"侍从"分类Patch
    /// 通过UIExtenderEx Mixin（ClanMembersSquiresMixin）暴露Squires/SquiresText属性
    /// 本类只负责RefreshMembersList Postfix填充数据
    /// </summary>
    public static class ClanMembersVMPatch
    {
        /// <summary>
        /// 每个ClanMembersVM实例对应的侍从列表
        /// public以便ClanMembersSquiresMixin访问
        /// </summary>
        public static readonly ConditionalWeakTable<ClanMembersVM, MBBindingList<ClanLordItemVM>> SquiresLists
            = new ConditionalWeakTable<ClanMembersVM, MBBindingList<ClanLordItemVM>>();

        private static MethodInfo _onMemberSelectionMethod;
        private static MethodInfo _onRequestRecallMethod;
        private static MethodInfo _onTalkWithMemberMethod;
        private static FieldInfo _showHeroOnMapField;
        private static bool _patchApplied = false;

        public static void Apply(Harmony harmony)
        {
            if (_patchApplied)
            {
                MeritDebug.Log("家族界面", "Apply已调用过，跳过");
                return;
            }
            _patchApplied = true;

            try
            {
                MeritDebug.Log("家族界面", "=== 开始注册Patch（Mixin方案） ===");

                // Patch RefreshMembersList
                var refreshMethod = AccessTools.Method(typeof(ClanMembersVM), "RefreshMembersList");
                if (refreshMethod != null)
                {
                    harmony.Patch(refreshMethod,
                        postfix: new HarmonyMethod(typeof(ClanMembersVMPatch), nameof(RefreshMembersListPostfix)));
                    MeritDebug.Log("家族界面", "Patch RefreshMembersList 成功");
                }
                else { MeritDebug.Log("家族界面", "ERROR: 未找到RefreshMembersList"); }

                MeritDebug.Log("家族界面", "=== Patch注册完成 ===");
            }
            catch (Exception ex)
            {
                MeritDebug.Log("家族界面", "Apply异常: " + ex.Message + "\n" + ex.StackTrace);
            }
        }

        private static void RefreshMembersListPostfix(ClanMembersVM __instance)
        {
            try
            {
                MeritDebug.Log("家族界面", "RefreshMembersList Postfix 触发");

                // 从Family移除侍从（避免重复显示）
                if (__instance.Family != null)
                {
                    int removed = 0;
                    var toRemove = new List<ClanLordItemVM>();
                    foreach (var item in __instance.Family)
                    {
                        try
                        {
                            var hero = GetHeroFromClanLordItem(item);
                            if (hero != null && SquireManager.IsSquire(hero))
                            {
                                toRemove.Add(item);
                                removed++;
                            }
                        }
                        catch { }
                    }
                    foreach (var item in toRemove)
                        __instance.Family.Remove(item);
                    if (removed > 0)
                        MeritDebug.Log("家族界面", string.Format("从Family移除{0}个侍从", removed));
                }

                // 重建侍从列表
                var list = SquiresLists.GetOrCreateValue(__instance);
                // 【生命周期修复】原生 OnFinalize 只释放 Family/Companions，不含我们独立的侍从列表；
                // 重建前手动释放旧项，避免 CharacterImageIdentifierVM/HeroViewModel/事件反复开关堆积泄漏
                foreach (var oldItem in list)
                {
                    try { oldItem.OnFinalize(); } catch { }
                }
                list.Clear();

                var squires = SquireManager.GetAllSquireHeroes();
                MeritDebug.Log("家族界面", string.Format("获取到{0}个侍从", squires.Count));

                if (_onMemberSelectionMethod == null)
                {
                    _onMemberSelectionMethod = typeof(ClanMembersVM).GetMethod("OnMemberSelection",
                        BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                }

                Action<ClanLordItemVM> selectAction = null;
                if (_onMemberSelectionMethod != null)
                {
                    var instance = __instance;
                    selectAction = item => _onMemberSelectionMethod.Invoke(instance, new object[] { item });
                }

                // 召回和谈话action（原生创建ClanLordItemVM时传入，我们之前传null导致按钮失效）
                if (_onRequestRecallMethod == null)
                    _onRequestRecallMethod = typeof(ClanMembersVM).GetMethod("OnRequestRecall",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                if (_onTalkWithMemberMethod == null)
                    _onTalkWithMemberMethod = typeof(ClanMembersVM).GetMethod("OnTalkWithMember",
                        BindingFlags.NonPublic | BindingFlags.Instance);

                Action onRecall = null;
                Action onTalk = null;
                if (_onRequestRecallMethod != null)
                {
                    var instance = __instance;
                    onRecall = () => _onRequestRecallMethod.Invoke(instance, null);
                }
                if (_onTalkWithMemberMethod != null)
                {
                    var instance = __instance;
                    onTalk = () => _onTalkWithMemberMethod.Invoke(instance, null);
                }

                ITeleportationCampaignBehavior teleportBehavior = null;
                try { teleportBehavior = Campaign.Current.GetCampaignBehavior<TeleportationCampaignBehavior>(); }
                catch (Exception ex) { MeritDebug.Log("家族界面", "获取TeleportationBehavior失败: " + ex.Message); }
                // 【P1加固】取不到时兜底重取：原生 UpdateProperties 会裸调用它，为null会导致整个侍从项构造失败
                if (teleportBehavior == null)
                {
                    try { teleportBehavior = Campaign.Current.GetCampaignBehavior<TeleportationCampaignBehavior>(); }
                    catch { }
                }

                // 【P0修复】反射取原生定位回调并透传（自建列表漏传会导致"在地图显示"空引用崩溃）
                Action<Hero> showHeroOnMap = ResolveShowHeroOnMap(__instance);

                // 【P1加固】原生 OnCharacterSelect 裸调用 _onCharacterSelect(this)，反射缺失时给空实现防崩
                if (selectAction == null) selectAction = item => { };

                foreach (var hero in squires)
                {
                    try
                    {
                        // 第3参绝不传null：拿到原生回调就透传，否则安全空实现，任何版本都不崩
                        var item = new ClanLordItemVM(hero, teleportBehavior, showHeroOnMap ?? (h => { }), selectAction, onRecall, onTalk);
                        // 覆盖原生亲属身份语：侍从统一显示“玩家的XX（侍从等阶）”，不再显示亲戚称谓
                        try
                        {
                            int rank = SquireRank.GetRank(hero);
                            string rankName = rank >= 1 ? SquireRank.GetRankName(rank) : "侍从";
                            item.RelationToMainHeroText = "玩家的" + rankName;
                        }
                        catch { }
                        list.Add(item);
                        MeritDebug.Log("家族界面", string.Format("  添加侍从: {0}", hero.Name));
                    }
                    catch (Exception ex)
                    {
                        MeritDebug.Log("家族界面", string.Format("创建侍从项失败({0}): {1}", hero.Name, ex.Message));
                    }
                }

                MeritDebug.Log("家族界面", string.Format("Squires列表最终: {0}项", list.Count));

                // 修正FamilyText：原生计数包含侍从，减去侍从数量
                if (!string.IsNullOrEmpty(__instance.FamilyText))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(__instance.FamilyText, @"\d+");
                    if (match.Success)
                    {
                        __instance.FamilyText = __instance.FamilyText.Substring(0, match.Index)
                            + __instance.Family.Count
                            + __instance.FamilyText.Substring(match.Index + match.Length);
                        MeritDebug.Log("家族界面", string.Format("FamilyText修正: {0}", __instance.FamilyText));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("家族界面", "Postfix异常: " + ex.Message + "\n" + ex.StackTrace);
            }
        }

        /// <summary>
        /// 反射取原生 ClanMembersVM._showHeroOnMap（Action<Hero>）并透传给侍从项。
        /// 优先按字段名；多版本字段名若不同，兜底扫描类型为 Action<Hero> 的私有实例字段。
        /// </summary>
        private static Action<Hero> ResolveShowHeroOnMap(ClanMembersVM vm)
        {
            try
            {
                if (_showHeroOnMapField == null)
                {
                    _showHeroOnMapField = typeof(ClanMembersVM).GetField("_showHeroOnMap",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_showHeroOnMapField == null)
                    {
                        foreach (var fi in typeof(ClanMembersVM).GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (fi.FieldType == typeof(Action<Hero>)) { _showHeroOnMapField = fi; break; }
                        }
                    }
                }
                return _showHeroOnMapField != null ? _showHeroOnMapField.GetValue(vm) as Action<Hero> : null;
            }
            catch (Exception ex)
            {
                MeritDebug.Log("家族界面", "解析_showHeroOnMap失败: " + ex.Message);
                return null;
            }
        }

        private static Hero GetHeroFromClanLordItem(ClanLordItemVM item)
        {
            try
            {
                var prop = typeof(ClanLordItemVM).GetProperty("Hero",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null) return prop.GetValue(item) as Hero;
                var field = typeof(ClanLordItemVM).GetField("_hero",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null) return field.GetValue(item) as Hero;
            }
            catch { }
            return null;
        }
    }
}
