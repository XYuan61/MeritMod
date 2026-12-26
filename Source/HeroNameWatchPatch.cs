using System;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;

namespace MeritMod.Core
{
    /// <summary>
    /// 【原生改名监听】—— 玩家用**原生家族界面**给英雄改名时，把新名字回写进我们的档案。
    ///
    /// ⚠️ 为什么需要它（ 维护者定）：
    ///   游戏里对同一个英雄现在有**两条**改名路：
    ///     ① 我们的「赐名」按钮（`MeritTitleNameUI`）⇒ 写档案 + `Hero.SetName`；
    ///     ② **原生家族界面**的「Change Name」（`ClanLordItemVM.ExecuteRename`）⇒ 只调 `Hero.SetName`。
    ///   走第 ② 条时我们的档案（`VeteranRecord.CustomName` / `SquireInfo.CustomPrefix` / `IsNamed`）**完全不知道**，
    ///   于是出现"游戏里名字变了、但英灵殿称号 / 家族服役记录页还是旧的"这种半更新状态。
    ///   ⇒ 这里补上监听，两条路都走同一份真相。
    ///
    /// 【为什么挂 `ClanLordItemVM.OnNamingHeroOver` 而不是 `Hero.SetName`】
    ///   `Hero.SetName` 是更底层、覆盖更全，但它**在创建英雄时也会被调**（`HeroCreator.cs:314/318`）——
    ///   一次读档创建几千个英雄就几千次回调，每次都要在几千条档案里找绑定 ⇒ **读档卡顿**。
    ///   而 `OnNamingHeroOver(string)` 是**玩家点改名弹窗确认**时才走的那一步，频率极低、范围精确。
    ///   ⚠️ 反编译实测：v1.3 与 v1.4 的 `ClanLordItemVM` 里这个方法**签名完全一致**（private void, 一个 string）。
    ///
    /// 【三条安全纪律】
    ///   ① **prefix 记旧名、postfix 比结果**：原生有"名字不合法就 `Debug.FailedAssert` 且不调 SetName"的分支，
    ///      只看输入串会把**没成功的改名**当成成功同步（那就把全名错写成称谓了）⇒ 必须比 `Hero.Name` 前后是否真变；
    ///   ② **幂等**：档案已经等于新名字就跳过（我们自己的「赐名」先写档案再调 SetName，不会来回抖）；
    ///   ③ **全程 try-catch**：监听器**绝不允许**影响游戏，出错只留一行日志。
    ///
    /// ⚠️ 只同步"我们有档案的人"（`BoundHeroStringId` 命中）—— 世界领主、侍从、功勋英雄都有档案；
    ///    其余英雄（纯原生领主）原样放过。
    /// </summary>
    public static class HeroNameWatchPatch
    {
        public const string LogTag = "赐名监听";

        private static bool _applied = false;

        /// <summary>prefix 记下的旧显示名（玩家一次只可能开一个改名弹窗 ⇒ 单槽足够）</summary>
        private static string _nameBefore;

        public static void Apply(Harmony harmony)
        {
            if (_applied) return;
            _applied = true;

            try
            {
                if (harmony == null)
                {
                    MeritDebug.Log(LogTag, "★未挂载★ harmony 为 null");
                    return;
                }

                var target = AccessTools.Method(typeof(ClanLordItemVM), "OnNamingHeroOver", new Type[] { typeof(string) });
                if (target == null)
                {
                    MeritDebug.Log(LogTag, "★未挂载★ 找不到 ClanLordItemVM.OnNamingHeroOver(string)（版本差异？）");
                    return;
                }

                var prefix = new HarmonyMethod(typeof(HeroNameWatchPatch), nameof(BeforeRename));
                var postfix = new HarmonyMethod(typeof(HeroNameWatchPatch), nameof(AfterRename));
                harmony.Patch(target, prefix: prefix, postfix: postfix);

                MeritDebug.Log(LogTag, "已挂：ClanLordItemVM.OnNamingHeroOver —— 原生家族界面改名会回写我们的档案");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HeroNameWatchPatch.Apply异常", ex);
            }
        }

        /// <summary>记下改名前的显示名（postfix 用它判断"改名到底成没成"）</summary>
        private static void BeforeRename(ClanLordItemVM __instance)
        {
            _nameBefore = null;
            try
            {
                Hero h = __instance != null ? __instance.GetHero() : null;
                if (h != null && h.Name != null) _nameBefore = h.Name.ToString();
            }
            catch { }
        }

        /// <summary>真的变了才回写档案</summary>
        private static void AfterRename(ClanLordItemVM __instance, string suggestedName)
        {
            try
            {
                if (__instance == null) return;

                Hero hero = __instance.GetHero();
                if (hero == null || string.IsNullOrEmpty(hero.StringId)) return;

                string nameNow = hero.Name != null ? hero.Name.ToString() : null;
                if (string.IsNullOrEmpty(nameNow)) return;

                // ① 真的变了吗？没变 = 原生那次改名没成功（名字不合法 / FailedAssert 分支）⇒ 不同步
                if (string.Equals(_nameBefore, nameNow, StringComparison.Ordinal))
                {
                    MeritDebug.Log(LogTag, string.Format(
                        "[赐名·外部] 原生改名未生效（输入「{0}」），档案不动", suggestedName ?? ""));
                    return;
                }

                nameNow = nameNow.Trim();

                // ② 只同步"我们有档案的人"
                VeteranRecord rec = null;
                try
                {
                    rec = MeritDataManager.Veterans.FirstOrDefault(v =>
                        v != null && !string.IsNullOrEmpty(v.BoundHeroStringId) && v.BoundHeroStringId == hero.StringId);
                }
                catch { }

                if (rec == null) return;   // 不是我们管的人 ⇒ 原样放过

                // ③ 幂等：档案已是这个名字就不再写
                if (string.Equals(rec.CustomName, nameNow, StringComparison.Ordinal)) return;

                string oldName = rec.CustomName;

                // 口径与 `MeritTitleNameUI` 一致：`CustomName` 存全名（列表显示用），
                // `CustomPrefix` 存前名（它的名字就叫 Prefix，且注释写明"同时是 Hero 的 first name"）。
                string firstName = nameNow;
                int sp = nameNow.IndexOf(' ');
                if (sp > 0)
                {
                    string head = nameNow.Substring(0, sp).Trim();
                    if (!string.IsNullOrEmpty(head)) firstName = head;
                }

                rec.CustomName = nameNow;
                rec.IsNamed = true;
                try { SquireManager.SyncCustomPrefix(rec, firstName); } catch { }

                MeritDebug.Log(LogTag, string.Format(
                    "[赐名·外部] 原生家族界面改名 ⇒ 档案已同步：{0}（原「{1}」→ 现「{2}」）",
                    hero.StringId, string.IsNullOrEmpty(oldName) ? "无" : oldName, nameNow));
            }
            catch (Exception ex)
            {
                // 监听器绝不允许影响游戏
                try { MeritDebug.Log(LogTag, "监听异常（已忽略）: " + ex.Message); } catch { }
            }
        }
    }
}
