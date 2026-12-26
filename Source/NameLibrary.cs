using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using MeritMod.Core;

namespace MeritMod
{
    /// <summary>
    /// 名字库管理：custom.txt作为唯一名字库
    /// - 首次加载（无custom.txt）：自动导出所有文化原生名字，创建custom.txt
    /// - 后续加载：直接加载custom.txt，玩家修改完全保留
    /// - MCM手动导出：全量导出原生名字，与custom.txt合并去重
    /// 命名只从custom.txt读取，不再使用JSON和运行时fallback
    /// </summary>
    public static class NameLibrary
    {
        private static readonly Random _rng = new Random();

        // ── 主库：MOD 自带的默认名字库（Modules\MeritMod\ModuleData\名字库.txt）──
        // 优先级最高：只要主库里有这个文化，就**只用主库的名字**，custom.txt 不参与该文化。
        private static Dictionary<string, List<string>> _maleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, List<string>> _femaleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // ── 补充库：玩家自定义（文档目录 custom.txt）──
        // 只在主库**没有**该文化时生效（如 looters / sea_raiders 等小文化），避免旧的自定义名污染主库文化。
        private static Dictionary<string, List<string>> _customMaleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, List<string>> _customFemaleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // ── 文化姓氏库（Modules\MeritMod\ModuleData\姓氏库.txt）──
        // 与「名」组合成「名·姓」→ 组合空间放大数十倍；文件缺失时退回纯名（不影响可用性）。
        private static Dictionary<string, List<string>> _surnames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private static bool _initialized = false;

        /// <summary>名字库目录：文档/Configs/MeritMod/names/（旧版在Modules/MeritMod/ModuleData/names，自动迁移）</summary>
        private static string NamesDir
        {
            get
            {
                return MeritPaths.NamesDir;
            }
        }

        private static string CustomFilePath => Path.Combine(NamesDir, "custom.txt");

        /// <summary>
        /// 初始化名字库
        /// - custom.txt不存在：首次导出所有文化名字，创建custom.txt
        /// - custom.txt已存在：直接加载
        /// </summary>
        public static void Initialize()
        {
            if (_initialized) return;

            try
            {
                MeritPaths.EnsureNamesDir();

                // 旧版本custom.txt写在 Modules/MeritMod/ModuleData/names，首次访问时复制并删旧
                MeritPaths.MigrateLegacyFile(
                    Path.Combine("ModuleData", "names", "custom.txt"), CustomFilePath);

                // 导出文化ID表（每次覆盖，供玩家参考）
                ExportCultureIdTable();

                // ① MOD 自带的默认名字库（原生文化默认名，随包发布、只读）
                LoadModuleDefaultNames();

                // ①b MOD 自带的姓氏库（与「名」组合成「名·姓」）
                LoadSurnames();

                // ② 玩家自定义（文档目录 custom.txt）—— 与默认库合并去重，不互相覆盖
                if (File.Exists(CustomFilePath))
                {
                    LoadCustomNames();
                }
                else if (!HasAnyNamePool())
                {
                    // 既没有 MOD 默认库、也没有 custom.txt → 退回旧行为：从原生导出
                    MeritModSubModule.LogInfo("既无MOD默认名字库也无custom.txt，首次导出原生名字");
                    ExportAllCulturesToCustomFile();
                    LoadCustomNames();
                }
                else
                {
                    MeritModSubModule.LogInfo("无custom.txt（玩家未自定义），仅用MOD默认名字库");
                }

                _initialized = true;
                int moduleNames = SumNames(_maleNames) + SumNames(_femaleNames);
                int customNames = SumNames(_customMaleNames) + SumNames(_customFemaleNames);
                int moduleCultures = _maleNames.Keys.Union(_femaleNames.Keys).Distinct().Count();
                int customCultures = _customMaleNames.Keys.Union(_customFemaleNames.Keys).Distinct().Count();
                MeritModSubModule.LogInfo(string.Format(
                    "名字库初始化完成：custom.txt {0}个名字/{1}个文化分组（当前统一优先），MOD默认库 {2}个名字/{3}个文化分组（兜底）",
                    customNames, customCultures, moduleNames, moduleCultures));

                // 内存里若还缺某些游戏文化，用原生名字补进内存（不写文件）
                EnsureCompleteExport();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("NameLibrary初始化异常", ex);
            }
        }

        /// <summary>
        /// 读取 MOD 自带的默认名字库（XML：NameGroups / NameGroup[@Culture] / male|female / Name）。
        /// 解析出的名字**合并**进内存字典 —— 与 custom.txt 是并集，不互相覆盖。
        /// </summary>
        private static void LoadModuleDefaultNames()
        {
            string path = MeritPaths.DefaultNamesFilePath;
            if (!File.Exists(path))
            {
                MeritModSubModule.LogInfo("MOD默认名字库不存在（将只依赖 custom.txt）：" + path);
                return;
            }

            try
            {
                XDocument doc = XDocument.Load(path);
                int groups = 0, addedMale = 0, addedFemale = 0;

                foreach (XElement group in doc.Descendants("NameGroup"))
                {
                    string culture = (string)group.Attribute("Culture");
                    if (string.IsNullOrEmpty(culture)) continue;
                    string key = culture.Trim().ToLowerInvariant();

                    addedMale += MergeXmlNames(_maleNames, key, group.Element("male"));
                    addedFemale += MergeXmlNames(_femaleNames, key, group.Element("female"));
                    groups++;
                }

                MeritModSubModule.LogInfo(string.Format(
                    "MOD默认名字库加载：{0}个文化分组，男名+{1}，女名+{2}", groups, addedMale, addedFemale));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("加载MOD默认名字库异常（已忽略，继续用custom.txt）", ex);
            }
        }

        /// <summary>
        /// 读取 MOD 自带的姓氏库（XML：SurnameGroups / SurnameGroup[@Culture] / Surname）。
        /// 姓氏**不分性别**（每文化一份）。
        /// </summary>
        private static void LoadSurnames()
        {
            string path = MeritPaths.DefaultSurnamesFilePath;
            if (!File.Exists(path))
            {
                MeritModSubModule.LogInfo("MOD姓氏库不存在（将只用纯名）：" + path);
                return;
            }

            try
            {
                XDocument doc = XDocument.Load(path);
                int groups = 0, total = 0;

                foreach (XElement group in doc.Descendants("SurnameGroup"))
                {
                    string culture = (string)group.Attribute("Culture");
                    if (string.IsNullOrEmpty(culture)) continue;
                    string key = culture.Trim().ToLowerInvariant();

                    List<string> list;
                    if (!_surnames.TryGetValue(key, out list) || list == null)
                    {
                        list = new List<string>();
                        _surnames[key] = list;
                    }

                    HashSet<string> seen = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
                    foreach (XElement node in group.Elements("Surname"))
                    {
                        string v = (node.Value ?? "").Trim();
                        if (string.IsNullOrEmpty(v)) continue;
                        if (seen.Add(v)) { list.Add(v); total++; }
                    }
                    groups++;
                }

                MeritModSubModule.LogInfo(string.Format("MOD姓氏库加载：{0}个文化分组，共{1}个姓", groups, total));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("加载MOD姓氏库异常（已忽略，将只用纯名）", ex);
            }
        }

        /// <summary>按文化取一个姓：目标文化 → Outlaw 兜底 → null（null 时只用纯名）</summary>
        private static string PickSurname(string cultureId)
        {
            if (_surnames == null || _surnames.Count == 0) return null;

            List<string> list;
            if (!string.IsNullOrEmpty(cultureId)
                && _surnames.TryGetValue(cultureId.ToLowerInvariant(), out list)
                && list != null && list.Count > 0)
            {
                return list[_rng.Next(list.Count)];
            }

            if (_surnames.TryGetValue(FallbackCultureId, out list) && list != null && list.Count > 0)
            {
                return list[_rng.Next(list.Count)];
            }

            return null;
        }

        /// <summary>
        /// 组合成显示名：名 + "·" + 姓。
        /// ⚠️ 若名字里已含 "·"（本身就是全名，如名字库.txt 的"阿莱克修斯·科穆宁"）则**不再追加姓**。
        /// </summary>
        private static string CombineName(string name, string surname)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (string.IsNullOrEmpty(surname)) return name;
            if (name.IndexOf('·') >= 0) return name;   // 已是全名
            return name + "·" + surname;
        }

        /// <summary>把 XML 里的 &lt;Name&gt; 合并进字典（去重），返回新增条数</summary>
        private static int MergeXmlNames(Dictionary<string, List<string>> dict, string key, XElement node)
        {
            if (node == null) return 0;

            List<string> list;
            if (!dict.TryGetValue(key, out list) || list == null)
            {
                list = new List<string>();
                dict[key] = list;
            }

            HashSet<string> seen = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (XElement n in node.Elements("Name"))
            {
                string v = (n.Value ?? "").Trim();
                if (string.IsNullOrEmpty(v)) continue;
                if (seen.Add(v))
                {
                    list.Add(v);
                    added++;
                }
            }
            return added;
        }

        /// <summary>
        /// 惰性初始化：建档（AddTroops）可能发生在 campaign 事件之前，
        /// 那时名字库还是空的，会导致那一批士兵全部没名字 —— 所以在每个取值入口都兜一次。
        /// </summary>
        private static void EnsureInitialized()
        {
            if (!_initialized) Initialize();
        }

        /// <summary>统计字典里的名字总数</summary>
        private static int SumNames(Dictionary<string, List<string>> dict)
        {
            if (dict == null) return 0;
            int n = 0;
            foreach (KeyValuePair<string, List<string>> kv in dict)
            {
                if (kv.Value != null) n += kv.Value.Count;
            }
            return n;
        }

        /// <summary>内存里是否已经有任何可用名字池（主库或补充库任一即可）</summary>
        private static bool HasAnyNamePool()
        {
            return _maleNames.Values.Any(v => v != null && v.Count > 0)
                || _femaleNames.Values.Any(v => v != null && v.Count > 0)
                || _customMaleNames.Values.Any(v => v != null && v.Count > 0)
                || _customFemaleNames.Values.Any(v => v != null && v.Count > 0);
        }

        /// <summary>
        /// 手动导出（MCM按钮调用）
        /// 全量导出原生名字，与custom.txt合并去重，写回文件
        /// </summary>
        public static string ManualExport()
        {
            if (Campaign.Current == null)
                return "请进入存档后再导出名字库（主菜单无法获取文化数据）";
            try
            {
                // 新架构：MOD 默认名字库 + 玩家自定义都已在内存里，直接把这份【完整库】导出即可
                // （不再默认从原生重新导出 —— 原生文化默认名由 MOD 的 ModuleData\名字库.txt 提供）
                if (HasAnyNamePool())
                {
                    var exportCultures = Campaign.Current?.ObjectManager?.GetObjectTypeList<CultureObject>();
                    // 导出【两库合并后的完整库】，玩家拿到的是一份可编辑的全量副本
                    Dictionary<string, List<string>> mergedMale = BuildMergedDict(_maleNames, _customMaleNames);
                    Dictionary<string, List<string>> mergedFemale = BuildMergedDict(_femaleNames, _customFemaleNames);
                    WriteCustomFile(CustomFilePath, mergedMale, mergedFemale, exportCultures);
                    string desc = string.Format("已导出当前名字库（主库 + 补充库）：{0}个文化分组",
                        mergedMale.Keys.Union(mergedFemale.Keys).Distinct().Count());
                    MeritModSubModule.LogInfo("手动导出：" + desc);
                    return desc;
                }

                int newNamesCount = 0;
                int cultureCount = 0;

                // 读取当前custom.txt中的已有名字
                var existingMale = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                var existingFemale = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(CustomFilePath))
                {
                    ParseCustomFile(CustomFilePath, existingMale, existingFemale);
                }

                // 遍历所有文化，合并原生名字
                var allCultures = Campaign.Current?.ObjectManager?.GetObjectTypeList<CultureObject>();
                if (allCultures != null)
                {
                    foreach (var culture in allCultures)
                    {
                        if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;
                        string cid = culture.StringId.ToLowerInvariant();

                        // 原生男性名字
                        var nativeMale = culture.MaleNameList != null
                            ? culture.MaleNameList.Select(n => n?.ToString()).Where(n => !string.IsNullOrEmpty(n)).ToList()
                            : new List<string>();

                        // 原生女性名字
                        var nativeFemale = culture.FemaleNameList != null
                            ? culture.FemaleNameList.Select(n => n?.ToString()).Where(n => !string.IsNullOrEmpty(n)).ToList()
                            : new List<string>();

                        // 合并去重（玩家已有的优先，原生名字只追加不存在的）
                        var mergedMale = new List<string>();
                        if (existingMale.ContainsKey(cid))
                            mergedMale.AddRange(existingMale[cid]);
                        foreach (var name in nativeMale)
                        {
                            if (!mergedMale.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                            {
                                mergedMale.Add(name);
                                newNamesCount++;
                            }
                        }

                        var mergedFemale = new List<string>();
                        if (existingFemale.ContainsKey(cid))
                            mergedFemale.AddRange(existingFemale[cid]);
                        foreach (var name in nativeFemale)
                        {
                            if (!mergedFemale.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                            {
                                mergedFemale.Add(name);
                                newNamesCount++;
                            }
                        }

                        existingMale[cid] = mergedMale;
                        existingFemale[cid] = mergedFemale;
                        cultureCount++;
                    }
                }

                // 写回custom.txt
                WriteCustomFile(CustomFilePath, existingMale, existingFemale, allCultures);

                // 重新加载到内存
                _maleNames.Clear();
                _femaleNames.Clear();
                LoadCustomNames();

                return string.Format("导出完成：{0}个文化，新增{1}个名字", cultureCount, newNamesCount);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("手动导出异常", ex);
                return "导出失败：" + ex.Message;
            }
        }

        /// <summary>
        /// 首次导出：创建包含所有文化的custom.txt
        /// </summary>
        private static void ExportAllCulturesToCustomFile()
        {
            try
            {
                var maleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                var femaleNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

                var allCultures = Campaign.Current?.ObjectManager?.GetObjectTypeList<CultureObject>();
                if (allCultures == null)
                {
                    // Campaign还没准备好，创建空模板
                    CreateEmptyCustomTemplate();
                    return;
                }

                foreach (var culture in allCultures)
                {
                    if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;
                    string cid = culture.StringId.ToLowerInvariant();

                    var male = culture.MaleNameList != null
                        ? culture.MaleNameList.Select(n => n?.ToString()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        : new List<string>();

                    var female = culture.FemaleNameList != null
                        ? culture.FemaleNameList.Select(n => n?.ToString()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        : new List<string>();

                    maleNames[cid] = male;
                    femaleNames[cid] = female;
                }

                WriteCustomFile(CustomFilePath, maleNames, femaleNames, allCultures);
                MeritModSubModule.LogInfo(string.Format("首次导出完成：{0}个文化", maleNames.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("首次导出异常", ex);
                CreateEmptyCustomTemplate();
            }
        }

        /// <summary>
        /// 写custom.txt文件
        /// </summary>
        private static void WriteCustomFile(string path,
            Dictionary<string, List<string>> maleNames,
            Dictionary<string, List<string>> femaleNames,
            IEnumerable<CultureObject> cultures)
        {
            var lines = new List<string>();

            // 文件头注释
            lines.Add("# MeritMod 自定义名字库");
            lines.Add("# 格式说明：");
            lines.Add("#   每组三行：文化ID 中文显示名、男性名字、女性名字");
            lines.Add("#   名字之间用逗号（中英文均可）分隔");
            lines.Add("#   组之间用空行分隔");
            lines.Add("#   可自由添加、删除、修改名字");
            lines.Add("#   MCM界面可手动重新导出原生名字（合并去重，玩家添加的保留）");
            lines.Add("#");
            lines.Add("# 文化ID参考：见同目录下「目前文化id表.txt」");
            lines.Add("");

            // 按文化顺序写入
            if (cultures != null)
            {
                foreach (var culture in cultures)
                {
                    if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;
                    string cid = culture.StringId.ToLowerInvariant();
                    string displayName = culture.Name?.ToString() ?? cid;

                    lines.Add(string.Format("{0} {1}", cid, displayName));
                    lines.Add("男性: " + (maleNames.ContainsKey(cid) ? string.Join(", ", maleNames[cid]) : ""));
                    lines.Add("女性: " + (femaleNames.ContainsKey(cid) ? string.Join(", ", femaleNames[cid]) : ""));
                    lines.Add("");
                }
            }

            // custom空分组（通用名字池）
            lines.Add("custom 自定义");
            lines.Add("男性: " + (maleNames.ContainsKey("custom") ? string.Join(", ", maleNames["custom"]) : ""));
            lines.Add("女性: " + (femaleNames.ContainsKey("custom") ? string.Join(", ", femaleNames["custom"]) : ""));
            lines.Add("");

            File.WriteAllLines(path, lines, System.Text.Encoding.UTF8);
        }

        /// <summary>
        /// 创建空的custom.txt模板（Campaign未准备好时用）
        /// </summary>
        private static void CreateEmptyCustomTemplate()
        {
            try
            {
                var lines = new List<string>
                {
                    "# MeritMod 自定义名字库",
                    "# 格式：文化ID 中文名 / 男性: 名字列表 / 女性: 名字列表",
                    "# 组之间用空行分隔，名字用逗号分隔",
                    "# MCM界面可手动导出原生名字",
                    "",
                    "custom 自定义",
                    "男性: ",
                    "女性: ",
                    ""
                };
                File.WriteAllLines(CustomFilePath, lines, System.Text.Encoding.UTF8);
                MeritModSubModule.LogInfo("已创建空custom.txt模板（Campaign未就绪）");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("创建空模板异常", ex);
            }
        }

        /// <summary>
        /// 解析custom.txt到指定字典
        /// </summary>
        private static void ParseCustomFile(string path,
            Dictionary<string, List<string>> maleDict,
            Dictionary<string, List<string>> femaleDict)
        {
            if (!File.Exists(path)) return;

            string[] lines = File.ReadAllLines(path);
            string currentCulture = null;

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#"))
                {
                    if (!string.IsNullOrEmpty(currentCulture))
                        currentCulture = null;
                    continue;
                }

                // 男性名字行
                if (line.StartsWith("男性:") || line.StartsWith("男性："))
                {
                    if (!string.IsNullOrEmpty(currentCulture))
                    {
                        string names = line.Substring(line.IndexOfAny(new[] { ':', '：' }) + 1).Trim();
                        var nameList = ParseNameList(names);
                        if (nameList.Count > 0)
                            maleDict[currentCulture] = nameList;
                        else if (!maleDict.ContainsKey(currentCulture))
                            maleDict[currentCulture] = new List<string>();
                    }
                    continue;
                }

                // 女性名字行
                if (line.StartsWith("女性:") || line.StartsWith("女性："))
                {
                    if (!string.IsNullOrEmpty(currentCulture))
                    {
                        string names = line.Substring(line.IndexOfAny(new[] { ':', '：' }) + 1).Trim();
                        var nameList = ParseNameList(names);
                        if (nameList.Count > 0)
                            femaleDict[currentCulture] = nameList;
                        else if (!femaleDict.ContainsKey(currentCulture))
                            femaleDict[currentCulture] = new List<string>();
                    }
                    continue;
                }

                // 文化ID行（不含冒号的非空行）
                if (!line.Contains(":") && !line.Contains("："))
                {
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        currentCulture = parts[0].ToLowerInvariant();
                    }
                }
            }
        }

        /// <summary>
        /// 加载custom.txt到内存
        /// </summary>
        private static void LoadCustomNames()
        {
            if (!File.Exists(CustomFilePath)) return;

            try
            {
                // 解析进【补充库】（不合并进主库）—— 主库优先，只有主库没有该文化时才会用到它
                ParseCustomFile(CustomFilePath, _customMaleNames, _customFemaleNames);

                int moduleCultures = _maleNames.Keys.Union(_femaleNames.Keys).Distinct().Count();
                int customCultures = _customMaleNames.Keys.Union(_customFemaleNames.Keys).Distinct().Count();
                MeritModSubModule.LogInfo(string.Format(
                    "custom.txt加载：{0}个文化分组（补充库，主库{1}个分组优先）", customCultures, moduleCultures));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("加载custom.txt异常", ex);
            }
        }

        /// <summary>
        /// 按 cultureId 取名字池。
        /// 【当前口径】**custom.txt 统一优先**；MOD 默认库只在 custom 没有该文化时兜底。
        /// （两个库都可以随时反转优先级，只改这一个方法即可。）
        /// </summary>
        private static List<string> LookupPool(string key, bool isFemale)
        {
            if (string.IsNullOrEmpty(key)) return null;

            // 第一顺位：玩家自定义（custom.txt）
            Dictionary<string, List<string>> first = isFemale ? _customFemaleNames : _customMaleNames;
            // 兜底：MOD 自带默认库
            Dictionary<string, List<string>> second = isFemale ? _femaleNames : _maleNames;

            List<string> pool;
            if (first != null && first.TryGetValue(key, out pool) && pool != null && pool.Count > 0)
                return pool;

            if (second != null && second.TryGetValue(key, out pool) && pool != null && pool.Count > 0)
                return pool;

            return null;
        }

        /// <summary>收集两库里所有有名字的文化 id（custom 在前，用于最后的随机兜底）</summary>
        private static List<string> CollectAvailableCultures(bool isFemale)
        {
            List<string> keys = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 顺序与 LookupPool 保持一致：custom 优先，MOD 默认库兜底
            Dictionary<string, List<string>> first = isFemale ? _customFemaleNames : _customMaleNames;
            Dictionary<string, List<string>> second = isFemale ? _femaleNames : _maleNames;

            if (first != null)
            {
                foreach (KeyValuePair<string, List<string>> kv in first)
                {
                    if (kv.Value != null && kv.Value.Count > 0 && seen.Add(kv.Key)) keys.Add(kv.Key);
                }
            }
            if (second != null)
            {
                foreach (KeyValuePair<string, List<string>> kv in second)
                {
                    if (kv.Value != null && kv.Value.Count > 0 && seen.Add(kv.Key)) keys.Add(kv.Key);
                }
            }
            return keys;
        }

        /// <summary>合并两个库（主库在前，补充库追加去重），用于「手动导出」给玩家一份完整副本</summary>
        private static Dictionary<string, List<string>> BuildMergedDict(
            Dictionary<string, List<string>> primary, Dictionary<string, List<string>> secondary)
        {
            Dictionary<string, List<string>> merged =
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            MergeNameDict(merged, primary);
            MergeNameDict(merged, secondary);
            return merged;
        }

        /// <summary>把源字典**合并**进目标字典（并集去重），返回新增条数（不覆盖已有条目）</summary>
        private static int MergeNameDict(Dictionary<string, List<string>> target,
            Dictionary<string, List<string>> src)
        {
            if (target == null || src == null) return 0;

            int added = 0;
            foreach (KeyValuePair<string, List<string>> kv in src)
            {
                if (kv.Value == null) continue;

                List<string> list;
                if (!target.TryGetValue(kv.Key, out list) || list == null)
                {
                    list = new List<string>();
                    target[kv.Key] = list;
                }

                HashSet<string> seen = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
                foreach (string n in kv.Value)
                {
                    if (string.IsNullOrEmpty(n)) continue;
                    if (seen.Add(n)) { list.Add(n); added++; }
                }
            }
            return added;
        }

        /// <summary>解析逗号分隔的名字列表</summary>
        private static List<string> ParseNameList(string input)
        {
            if (string.IsNullOrEmpty(input)) return new List<string>();
            return input.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim())
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList();
        }

        /// <summary>
        /// 导出文化ID表（每次覆盖）
        /// </summary>
        private static void ExportCultureIdTable()
        {
            if (Campaign.Current == null) return;

            try
            {
                var allCultures = Campaign.Current.ObjectManager.GetObjectTypeList<CultureObject>();
                if (allCultures == null) return;

                MeritPaths.EnsureNamesDir();

                string filePath = Path.Combine(NamesDir, "目前文化id表.txt");

                var lines = new List<string>();
                lines.Add("========== 目前文化ID表 ==========");
                lines.Add("本文件每次进入游戏自动覆盖更新");
                lines.Add("用于 custom.txt 中指定文化分组（文化ID区分大小写）");
                lines.Add("");
                lines.Add(string.Format("{0,-20} {1}", "文化ID", "中文名"));
                lines.Add(new string('-', 40));

                int count = 0;
                foreach (var culture in allCultures)
                {
                    if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;
                    string cid = culture.StringId;
                    string cname = culture.Name?.ToString() ?? cid;
                    lines.Add(string.Format("{0,-20} {1}", cid, cname));
                    count++;
                }

                lines.Add(string.Format("{0,-20} {1}", "custom", "自定义（通用名字池）"));

                lines.Add("");
                lines.Add("========== custom.txt 格式参考 ==========");
                lines.Add("");
                lines.Add("battania 巴旦尼亚");
                lines.Add("男性: 名字1, 名字2, 名字3");
                lines.Add("女性: 名字1, 名字2, 名字3");
                lines.Add("");
                lines.Add("custom 自定义");
                lines.Add("男性: 通用名字1, 通用名字2");
                lines.Add("女性: 通用名字1, 通用名字2");
                lines.Add("");
                lines.Add("注意：组之间用空行分隔，名字用英文逗号分隔");

                File.WriteAllLines(filePath, lines, System.Text.Encoding.UTF8);
                MeritModSubModule.LogInfo(string.Format("文化ID表已导出：{0}个文化 + custom", count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("导出文化ID表异常", ex);
            }
        }

        /// <summary>
        /// 获取随机名字（只从custom.txt读取）
        /// </summary>
        /// <summary>
        /// 为某个兵种取一批士兵名字（同一批内不重名，跨批允许重名）。
        /// 文化取数：兵种文化 → 不可用则随机挑一个可用文化 → 名字库空则返回空列表（调用方退回兵种名显示）。
        /// </summary>
        public static List<string> PickNamesForTroop(string troopId, int count)
        {
            CharacterObject troop = null;
            try
            {
                if (!string.IsNullOrEmpty(troopId))
                {
                    troop = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("NameLibrary.PickNamesForTroop 取兵种异常", ex);
            }

            string cultureId = troop?.Culture?.StringId;
            bool isFemale = DetermineGender(troop);
            return PickNames(cultureId, isFemale, count);
        }

        /// <summary>
        /// 取 count 个名字，同一批内去重。
        /// 文化不可用（null / 空 / 名字库无此分组）时**自动随机挑一个可用文化**，不再返回"战士"这类占位串。
        /// </summary>
        public static List<string> PickNames(string cultureId, bool isFemale, int count)
        {
            List<string> result = new List<string>();
            if (count <= 0) return result;

            // ⚠️ 建档可能早于 campaign 事件（实测早 3.3 秒）→ 惰性初始化，保证取值前一定加载过
            EnsureInitialized();

            string usedCultureId;
            List<string> pool = ResolvePool(cultureId, isFemale, out usedCultureId);
            if (pool == null || pool.Count == 0)
            {
                MeritDebug.Log("命名", "名字库无可用名字池，本批退回兵种名显示");
                return result;
            }

            if (!string.IsNullOrEmpty(cultureId) &&
                !string.Equals(cultureId, usedCultureId, StringComparison.OrdinalIgnoreCase))
            {
                MeritDebug.Log("命名", string.Format("文化「{0}」无名字池，改用「{1}」随机取名", cultureId, usedCultureId));
            }

            // 批内去重（按「名」去重）+ 每人独立配姓 ⇒ 组合空间 = 名数 × 姓数
            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int guard = count * 20;
            while (result.Count < count && guard-- > 0)
            {
                string n = pool[_rng.Next(pool.Count)];
                if (taken.Add(n))
                {
                    result.Add(CombineName(n, PickSurname(usedCultureId)));
                }
                if (taken.Count >= pool.Count) break;   // 名字池已用尽
            }
            // 名字不够分（人比名字多）→ 允许重名补齐（此时靠姓氏区分）
            while (result.Count < count)
            {
                result.Add(CombineName(pool[_rng.Next(pool.Count)], PickSurname(usedCultureId)));
            }
            return result;
        }

        /// <summary>
        /// 兜底文化 ID：名字库里查不到目标文化时用这个池。
        /// Outlaw = 「名字库之外的文化」的默认名字（维护者设定）。
        /// </summary>
        private const string FallbackCultureId = "outlaw";

        /// <summary>
        /// 解析名字池。优先级：
        /// ① 指定文化（**主库优先**，主库没有才用 custom 补充库；含 DLC 的 nord 等）
        /// ② 兜底文化 Outlaw（同样主库优先）
        /// ③ 仍无 → 从两库里随机挑一个可用文化
        /// </summary>
        private static List<string> ResolvePool(string cultureId, bool isFemale, out string usedCultureId)
        {
            usedCultureId = null;

            // ① 指定文化
            if (!string.IsNullOrEmpty(cultureId))
            {
                string key = cultureId.ToLowerInvariant();
                List<string> pool = LookupPool(key, isFemale);
                if (pool != null)
                {
                    usedCultureId = key;
                    return pool;
                }
            }

            // ② 兜底文化（Outlaw）
            List<string> outlaw = LookupPool(FallbackCultureId, isFemale);
            if (outlaw != null)
            {
                usedCultureId = FallbackCultureId;
                return outlaw;
            }

            // ③ 最后兜底：从两库里随机挑一个可用文化
            List<string> keys = CollectAvailableCultures(isFemale);
            if (keys.Count == 0) return null;

            string pick = keys[_rng.Next(keys.Count)];
            usedCultureId = pick;
            return LookupPool(pick, isFemale);
        }

        /// <summary>
        /// 按兵种取一个名字：文化取不到自动随机挑一个可用文化；名字库为空时返回 null。
        /// 【统一入口】凡是"给某个兵种取名"都走这里，不要各写各的。
        /// </summary>
        public static string PickNameForTroop(CharacterObject troop)
        {
            string cultureId = null;
            try
            {
                cultureId = troop?.Culture?.StringId;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("NameLibrary.PickNameForTroop 取文化异常", ex);
            }
            return GetRandomName(cultureId, DetermineGender(troop));
        }

        public static string GetRandomName(CultureObject culture, bool isFemale)
        {
            return GetRandomName(culture?.StringId, isFemale);
        }

        /// <summary>
        /// 获取随机名字（按 cultureId，只从 custom.txt 读取）。
        /// 文化不可用（null / 空 / 本库无此分组）时**自动随机挑一个可用文化**；
        /// 名字库整体为空时返回 **null**（不再返回"战士"这种占位串）。
        /// </summary>
        public static string GetRandomName(string cultureId, bool isFemale, CultureObject culture = null)
        {
            // 同 PickNames：取值前兜一次初始化
            EnsureInitialized();

            string usedCultureId;
            List<string> pool = ResolvePool(cultureId, isFemale, out usedCultureId);
            if (pool == null || pool.Count == 0)
            {
                MeritDebug.Log("命名", "名字库无可用名字池，无法取名");
                return null;
            }

            if (!string.IsNullOrEmpty(cultureId) &&
                !string.Equals(cultureId, usedCultureId, StringComparison.OrdinalIgnoreCase))
            {
                MeritDebug.Log("命名", string.Format("文化「{0}」无名字池，改用「{1}」随机取名", cultureId, usedCultureId));
            }

            return CombineName(pool[_rng.Next(pool.Count)], PickSurname(usedCultureId));
        }

        /// <summary>
        /// 判断兵种性别：单性别直接判断，双性别随机
        /// </summary>
        public static bool DetermineGender(CharacterObject troop)
        {
            if (troop == null) return false;

            try
            {
                bool isFemale = troop.IsFemale;

                if (troop.Age >= 0 && troop.Age < 18)
                {
                    return _rng.Next(2) == 0;
                }

                return isFemale;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 内存补全：内存里若缺少某些游戏文化的名字，从原生 `culture.MaleNameList/FemaleNameList` 补**进内存**。
        /// ⚠️ 只补内存、**不写文件** —— custom.txt 只保留玩家自定义（原生文化默认名由 MOD 的 `名字库.txt` 负责）。
        /// </summary>
        public static void EnsureCompleteExport()
        {
            try
            {
                if (Campaign.Current == null) return;
                var allCultures = Campaign.Current.ObjectManager?.GetObjectTypeList<CultureObject>();
                if (allCultures == null) return;

                int filled = 0, addedMale = 0, addedFemale = 0;
                foreach (var culture in allCultures)
                {
                    if (culture == null || string.IsNullOrEmpty(culture.StringId)) continue;
                    string cid = culture.StringId.ToLowerInvariant();

                    bool maleEmpty = LookupPool(cid, false) == null;    // 两库都没有才算缺
                    bool femaleEmpty = LookupPool(cid, true) == null;
                    if (!maleEmpty && !femaleEmpty) continue;

                    if (maleEmpty)
                    {
                        if (!_maleNames.ContainsKey(cid)) _maleNames[cid] = new List<string>();
                        addedMale += MergeNativeNames(_maleNames[cid], culture.MaleNameList);
                    }
                    if (femaleEmpty)
                    {
                        if (!_femaleNames.ContainsKey(cid)) _femaleNames[cid] = new List<string>();
                        addedFemale += MergeNativeNames(_femaleNames[cid], culture.FemaleNameList);
                    }
                    filled++;
                }

                if (filled > 0)
                {
                    MeritModSubModule.LogInfo(string.Format(
                        "名字库内存补全：{0}个文化缺名，从原生补入 男{1}/女{2}", filled, addedMale, addedFemale));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("EnsureCompleteExport异常", ex);
            }
        }

        /// <summary>把原生名字列表合并进指定列表（去重），返回新增条数</summary>
        private static int MergeNativeNames(List<string> list, System.Collections.IEnumerable nativeNames)
        {
            if (list == null || nativeNames == null) return 0;

            HashSet<string> seen = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (object o in nativeNames)
            {
                string v = o != null ? o.ToString() : null;
                if (string.IsNullOrWhiteSpace(v)) continue;
                v = v.Trim();
                if (seen.Add(v))
                {
                    list.Add(v);
                    added++;
                }
            }
            return added;
        }

        /// <summary>重新加载名字库（MCM按钮调用）</summary>
        public static void Reload()
        {
            _maleNames.Clear();
            _femaleNames.Clear();
            _customMaleNames.Clear();
            _customFemaleNames.Clear();
            _surnames.Clear();
            _initialized = false;
            Initialize();
        }
    }
}
