using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 「自动募兵 · 兵种与比例」设置的**存取层**（募兵扩展 · 阶段 1 收尾）。
    ///
    /// **存储位置 = `SquireInfo.RecruitPrefs`**（扁平 `List&lt;string&gt;`，元素 `"troopId|weight"`），
    /// 与 `PlayerTitle` 同层级、同生命周期 ——「按侍从一份」即「按他的部队一份」。
    /// `SquireInfo` 整体 JSON 化成一个字符串进现有分片流（`SquireManager.SaveToStrings` /
    /// `LoadFromStrings`），所以**本字段的存档进出是自动的，`MeritCampaignBehavior` 一行都不用动**。
    ///
    /// 本类仍是**唯一存取入口**：面板 VM 只认 `Get` / `Set` / `ClampWeight`，不需要知道存储细节。
    ///
    /// 约定：
    ///   · key   = 兵种 `CharacterObject.StringId`
    ///   · value = **正整数权重**（相对值，不要求合计 100；面板上显示成「权重 N」）
    ///   · 一个侍从一份，键 = `SquireInfo.HeroStringId`
    ///   · 解析**容错**：格式非法的行只跳过并打日志，绝不让整档读取失败
    /// </summary>
    internal static class SquireRecruitPrefStore
    {
        /// <summary>权重下限（权重恒为正整数，0 会让「按比例挑」除零）</summary>
        public const int MinWeight = 1;
        /// <summary>权重上限（只作防呆，不参与算法）</summary>
        public const int MaxWeight = 99;

        /// <summary>存档行内的分隔符（格式的一部分，改它等于换格式）</summary>
        private const char Sep = '|';

        /// <summary>已经报过一次「读档恢复」的侍从。同进程内每侍从只报一次，免得面板反复打开刷屏。</summary>
        private static readonly HashSet<string> _restoreLogged = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// 取该侍从的设置。**返回的是副本** —— 调用方可以随便改，改完必须自己调 `Set` 才生效。
        /// 顺序 = 存档里的顺序（面板加入顺序）。
        /// 读不到档案 / 档案里没这个字段时一律返回**空表**，不抛。
        /// </summary>
        public static List<KeyValuePair<string, int>> Get(string squireHeroId)
        {
            var result = new List<KeyValuePair<string, int>>();
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return result;

                SquireInfo info = FindInfo(squireHeroId);
                if (info == null)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 找不到侍从档案，兵种比例按空表处理：{0}", squireHeroId));
                    return result;
                }

                List<string> lines = info.RecruitPrefs;
                if (lines == null) return result;

                for (int i = 0; i < lines.Count; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;   // 空行静默跳过（不算格式错，老档/手改都可能出现）

                    string id;
                    int weight;
                    if (!TryParseLine(line, out id, out weight))
                    {
                        MeritDebug.Log("募兵", string.Format("[募兵] 偏好兵种行格式非法已跳过：{0}", line));
                        continue;
                    }

                    result.Add(new KeyValuePair<string, int>(id, weight));
                }

                // 只在「第一次真的读到内容」时报一行：内存里凭空出现非空设置只可能是读档带进来的，
                // 所以这一行就是「设置确实随档恢复」的证据（每侍从一次，面板反复打开不会刷屏）。
                if (result.Count > 0 && !_restoreLogged.Contains(squireHeroId))
                {
                    _restoreLogged.Add(squireHeroId);
                    MeritDebug.Log("募兵", string.Format("[募兵] 读档恢复兵种比例：{0}，{1} 种{2}",
                        NameOf(info, squireHeroId), result.Count, Describe(result)));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Get异常", ex);
            }
            return result;
        }

        /// <summary>
        /// 写入该侍从的设置（直接落到 `SquireInfo.RecruitPrefs`，随档保存）。
        /// 内部会**去重（同兵种保留第一次出现的权重）、裁掉空 id、把权重夹进 [MinWeight, MaxWeight]**，
        /// 所以调用方不必自己校验。
        /// </summary>
        public static void Set(string squireHeroId, List<KeyValuePair<string, int>> prefs)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return;

                var clean = new List<KeyValuePair<string, int>>();
                if (prefs != null)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < prefs.Count; i++)
                    {
                        string id = prefs[i].Key;
                        if (string.IsNullOrEmpty(id)) continue;
                        if (!seen.Add(id)) continue;
                        clean.Add(new KeyValuePair<string, int>(id, ClampWeight(prefs[i].Value)));
                    }
                }

                SquireInfo info = FindInfo(squireHeroId);
                if (info == null)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 找不到侍从档案，兵种比例未保存：{0}", squireHeroId));
                    return;
                }

                // ⚠️ 空表也**照存**（表示为空 = 「不限制兵种」，语义由下一步的招募逻辑决定），
                //    不做「空了就删键」的优化，免得面板重开时行为不一致。
                if (info.RecruitPrefs == null) info.RecruitPrefs = new List<string>();
                info.RecruitPrefs.Clear();
                for (int i = 0; i < clean.Count; i++)
                {
                    info.RecruitPrefs.Add(clean[i].Key + Sep + clean[i].Value.ToString());
                }

                MeritDebug.Log("募兵", string.Format("[募兵] 已保存兵种比例：{0}，{1} 种{2}",
                    NameOf(info, squireHeroId), clean.Count, Describe(clean)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Set异常", ex);
            }
        }

        /// <summary>清掉某个侍从的设置（本轮只有诊断用途）</summary>
        public static void Clear(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return;

                SquireInfo info = FindInfo(squireHeroId);
                if (info == null)
                {
                    MeritDebug.Log("募兵", string.Format("[募兵] 找不到侍从档案，兵种比例无需清空：{0}", squireHeroId));
                    return;
                }

                if (info.RecruitPrefs != null) info.RecruitPrefs.Clear();
                _restoreLogged.Remove(squireHeroId);   // 清空后再读回内容时，重新报一次「读档恢复」
                MeritDebug.Log("募兵", string.Format("[募兵] 已清空兵种比例：{0}", NameOf(info, squireHeroId)));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.Clear异常", ex);
            }
        }

        /// <summary>把权重夹进合法区间（权重恒为正整数）</summary>
        public static int ClampWeight(int w)
        {
            if (w < MinWeight) return MinWeight;
            if (w > MaxWeight) return MaxWeight;
            return w;
        }

        /* ================= 内部工具 ================= */

        /// <summary>按 HeroStringId 取侍从档案；拿不到返回 null（**不抛**，调用方一律按"空设置"处理）。
        /// 走 `SquireManager.GetSquireByStringId` 这个既有入口 —— 不另建状态源，也不依赖 Hero 是否存活。</summary>
        private static SquireInfo FindInfo(string squireHeroId)
        {
            try
            {
                if (string.IsNullOrEmpty(squireHeroId)) return null;
                return SquireManager.GetSquireByStringId(squireHeroId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("SquireRecruitPrefStore.FindInfo异常", ex);
                return null;
            }
        }

        /// <summary>解析一行 "troopId|weight"。**容错**：任一段不合法都返回 false，由调用方跳过并打日志。</summary>
        private static bool TryParseLine(string line, out string troopId, out int weight)
        {
            troopId = null;
            weight = MinWeight;

            int sep = line.IndexOf(Sep);
            if (sep <= 0 || sep >= line.Length - 1) return false;   // 没分隔符 / 兵种id为空 / 权重段为空

            string id = line.Substring(0, sep);
            if (string.IsNullOrEmpty(id)) return false;

            int w;
            if (!int.TryParse(line.Substring(sep + 1), out w)) return false;

            troopId = id;
            weight = ClampWeight(w);
            return true;
        }

        /// <summary>日志用的侍从名（拿不到 Hero 时退回 StringId，不编造）</summary>
        private static string NameOf(SquireInfo info, string fallback)
        {
            try
            {
                if (info != null)
                {
                    Hero h = info.GetHero();
                    if (h != null && h.Name != null) return h.Name.ToString();
                }
            }
            catch { }
            return string.IsNullOrEmpty(fallback) ? "?" : fallback;
        }

        /// <summary>日志用的设置摘要："（帝国步兵 权重2、弓箭手 权重1）"；空表返回空串</summary>
        private static string Describe(List<KeyValuePair<string, int>> prefs)
        {
            if (prefs == null || prefs.Count == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < prefs.Count; i++)
            {
                if (i > 0) sb.Append("、");
                sb.Append(ResolveTroopName(prefs[i].Key)).Append(" 权重").Append(prefs[i].Value);
            }
            return "（" + sb.ToString() + "）";
        }

        /// <summary>兵种 StringId → 显示名；查不到就用 id 兜底（不编造名字）</summary>
        private static string ResolveTroopName(string troopId)
        {
            try
            {
                CharacterObject t = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                if (t != null && t.Name != null) return t.Name.ToString();
            }
            catch { }
            return troopId;
        }
    }
}
