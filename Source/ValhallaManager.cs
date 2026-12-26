using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace MeritMod.Core
{
    /// <summary>
    /// 英灵殿数据管理：英灵名录的增删查 + 存储。
    ///
    /// 【存储三处】（ 改为「全局唯一真源」，语义照 SmithMod 的配方走）
    ///   ① **全局档案** `Configs\MeritMod\valhalla\英灵名录.json`（每行一条紧凑 JSON）—— **唯一真源**，跨存档通用一份
    ///   ② 存档内嵌 `Merit_Valhallas` —— **纯备份，不参与读取**；只用于首次迁移 + MCM 手工恢复
    ///   ③ 存档内嵌 `Merit_ValhallaSummon` —— **跟档的召唤状态**小表（每行 `snapshotId|heroStringId|day`）
    ///
    /// 【读取语义】
    ///   · 读档 = **只读全局档案**；仅当全局文件不存在时，才以内嵌备份**迁移一次**并落盘
    ///   · 保存 = 全局写全量（纯净版）+ 内嵌写备份 + 内嵌写召唤状态
    ///   · ⚠️ **绝不把内嵌并进名录** —— 并集正是「在 A 档删掉、一开 B 档又冒出来」的根因
    ///     （B 档自己的内嵌里还留着那条，一并就复活）
    ///   · ⚠️ **外部档案不存召唤状态**：英灵在档1 被召唤出去了，切到档2 必须仍可召唤
    ///     ⇒ 写外部时把 `SummonedHeroStringId` 清空；从外部补进来的也一律置空
    ///
    /// 【语义】录入英灵 = **复制快照**、**不消耗原侍从**；
    ///   取出英灵 = **新建英雄 + 新档案**，不夺舍、不替换任何现有 NPC（维护者  拍板）。
    /// </summary>
    public static class ValhallaManager
    {
        /// <summary>内嵌存档键名。照抄荣军院的接法：用**独立键**而不塞进既有 payload
        /// —— 改动最小、不触碰既有格式校验，旧档读不到该键会回填 null，天然向后兼容（无需升 Merit_Ver）。</summary>
        public const string SaveKey = "Merit_Valhallas";

        /// <summary>跟档的召唤状态键。
        /// ⚠️ 名录本身是**跨档通用一份**，但"谁被召唤出去了"**必须跟档**：档1 召唤出去的英灵，
        /// 在档2 里那个英雄压根不存在 —— 状态若跟着全局跑，档2 会显示"已在外面"且**永远收不回来**。</summary>
        public const string SaveKeySummon = "Merit_ValhallaSummon";

        /// <summary>英灵名录</summary>
        public static List<ValhallaHero> Heroes { get; private set; } = new List<ValhallaHero>();

        /// <summary>【自检结果】属性与熟练度**同时全 0** 的坏档案描述（ 新增，见 `RunStatsSelfCheck`）</summary>
        public static List<string> CorruptNames { get; private set; } = new List<string>();

        /// <summary>
        /// 本档内嵌的那份名录 —— **只作迁移源与手工恢复备份，永不参与名录读取**。
        /// 读档时留一份副本，供两件事用：① 全局档案缺失时的首次迁移；② MCM「从当前存档恢复英灵名录」。
        /// </summary>
        private static List<ValhallaHero> _innerBackup = new List<ValhallaHero>();

        /// <summary>⚠️ 读档/迁移期间挂起外部档案写入：避免"先清空再逐条补"的中间态被写进文件</summary>
        private static bool _suspendArchiveWrite;

        // ───────────────────────── 存档（内嵌）─────────────────────────

        /// <summary>单条快照的字节预算。原生存档器单字符串上限 32767（`WriteShort`），留约 2700 余量。</summary>
        private const int SnapshotByteBudget = 30000;

        private static int ByteLen(string s)
        {
            return string.IsNullOrEmpty(s) ? 0 : System.Text.Encoding.UTF8.GetByteCount(s);
        }

        /// <summary>
        /// 带预算的序列化：超限时**按影响从轻到重**逐级降级，保证第三方 mod 的超长装备 ID
        /// 也不可能把存档写坏。降级**只作用于写出去的 JSON**，内存里的快照 finally 全部还原。
        /// 顺序：丢便装 → 丢装备外观覆盖项 → 丢装备前缀 → 截断百科 → 保底丢战装。
        /// </summary>
        private static string SerializeWithBudget(ValhallaHero h, out string degradeNote)
        {
            degradeNote = null;
            string json = JsonConvert.SerializeObject(h, Formatting.None);
            if (ByteLen(json) <= SnapshotByteBudget) return json;

            var civilBackup = h.CivilianEquipment;
            var battleBackup = h.BattleEquipment;
            string encBackup = h.EncyclopediaText;
            var cosmeticBackup = new List<string>();
            var modBackup = new List<string>();
            try
            {
                // ① 丢便装（英灵该看的是战装）
                h.CivilianEquipment = new List<EquipSlotSnapshot>();
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装"; return json; }

                // ② 丢装备外观覆盖项（CosmeticItemId）
                cosmeticBackup.Clear();
                if (battleBackup != null)
                    foreach (EquipSlotSnapshot s in battleBackup)
                    {
                        if (s == null) { cosmeticBackup.Add(null); continue; }
                        cosmeticBackup.Add(s.CosmeticItemId);
                        s.CosmeticItemId = null;
                    }
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装与装备外观覆盖"; return json; }

                // ③ 丢装备前缀（ModifierId）—— 属性会退化，但名字与外观还在
                modBackup.Clear();
                if (battleBackup != null)
                    foreach (EquipSlotSnapshot s in battleBackup)
                    {
                        if (s == null) { modBackup.Add(null); continue; }
                        modBackup.Add(s.ModifierId);
                        s.ModifierId = null;
                    }
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "丢弃便装、外观覆盖与装备前缀"; return json; }

                // ④ 截断百科（唯一不可控字段）
                if (!string.IsNullOrEmpty(encBackup) && encBackup.Length > 300)
                    h.EncyclopediaText = encBackup.Substring(0, 300);
                json = JsonConvert.SerializeObject(h, Formatting.None);
                if (ByteLen(json) <= SnapshotByteBudget) { degradeNote = "另截断百科至 300 字"; return json; }

                // ⑤ 保底：连战装也丢，只留身份与功勋 —— 宁可少记录，绝不坏档
                h.BattleEquipment = new List<EquipSlotSnapshot>();
                json = JsonConvert.SerializeObject(h, Formatting.None);
                degradeNote = "已降到最低限度（只留身份与功勋）";
                return json;
            }
            finally
            {
                h.CivilianEquipment = civilBackup;
                h.BattleEquipment = battleBackup;
                h.EncyclopediaText = encBackup;
                if (battleBackup != null)
                {
                    for (int i = 0; i < battleBackup.Count; i++)
                    {
                        if (battleBackup[i] == null) continue;
                        if (i < cosmeticBackup.Count) battleBackup[i].CosmeticItemId = cosmeticBackup[i];
                        if (i < modBackup.Count) battleBackup[i].ModifierId = modBackup[i];
                    }
                }
            }
        }

        /// <summary>导出为字符串列表（**内嵌备份**用）。顺带体检单条长度 —— 原生存档器对单个字符串用
        /// `WriteShort((short)len)` 写入，**硬上限 32767**，超了就是保存即坏档（内部开发规范 铁律 9）。
        /// ⚠️ 写出去的是**纯净版**：临时清掉召唤状态 —— 那个另走 `SaveKeySummon` 跟档小表，也存在内嵌里。</summary>
        public static List<string> SaveToStrings()
        {
            try
            {
                var list = new List<string>(Heroes.Count);
                int maxBytes = 0, maxChars = 0;
                string maxName = "";
                foreach (ValhallaHero h in Heroes)
                {
                    if (h == null) { list.Add(null); continue; }

                    string note;
                    string json;
                    // 临时清空召唤状态再序列化（写完立刻还原，内存对象不受影响）
                    string oldSummon = h.SummonedHeroStringId;
                    int oldDay = h.SummonedDay;
                    try
                    {
                        h.SummonedHeroStringId = null;
                        h.SummonedDay = 0;
                        json = SerializeWithBudget(h, out note);
                    }
                    finally
                    {
                        h.SummonedHeroStringId = oldSummon;
                        h.SummonedDay = oldDay;
                    }
                    list.Add(json);
                    int chars = json.Length;
                    int bytes = System.Text.Encoding.UTF8.GetByteCount(json);
                    if (bytes > maxBytes)
                    {
                        maxBytes = bytes; maxChars = chars;
                        maxName = h != null ? h.DisplayName : "?";
                    }
                    if (!string.IsNullOrEmpty(note))
                    {
                        MeritModSubModule.LogError("英灵快照超限降级", new Exception(string.Format(
                            "{0} 的快照超出 {1} 字节预算，已降级：{2}（该英灵本次写入会丢失部分数据）",
                            h != null ? h.DisplayName : "?", SnapshotByteBudget, note)));
                    }
                }

                MeritDebug.Log("英灵", string.Format(
                    "英灵快照长度：共 {0} 位，最长 {1} 字节/{2} 字符（{3}）／单元素上限 32767",
                    list.Count, maxBytes, maxChars, maxName));

                if (maxBytes > SnapshotByteBudget)
                {
                    MeritModSubModule.LogError("英灵快照长度告警", new Exception(string.Format(
                        "降级后最长一条仍有 {0} 字节/{1} 字符（{2}），已达 32767 硬限边缘",
                        maxBytes, maxChars, maxName)));
                }
                return list;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveToStrings异常", ex);
                return new List<string>();
            }
        }

        /// <summary>
        /// 【读档主入口】名录**只认全局档案**（跨存档通用一份，语义照 SmithMod 的配方）。
        ///   ① 读 `英灵名录.json` → 名录
        ///   ② 该文件**不存在**时（首次升级 / 全新环境）：以 `innerBackup`（本次读到的内嵌那份）
        ///      **迁移一次**并落盘；之后永不读内嵌
        ///   ③ 用跟档的召唤状态小表回填 `SummonedHeroStringId`（上层代码完全无需感知）
        /// ⚠️ 内嵌那份**绝不并进名录**：并集正是「在 A 档删掉、一开 B 档又冒出来」的根因。
        /// </summary>
        /// <param name="innerBackup">本档内嵌的备份名录（可 null）</param>
        /// <param name="summonStateLines">本档跟档的召唤状态行（可 null）</param>
        public static void LoadAll(List<string> innerBackup, List<string> summonStateLines)
        {
            bool migrated = false;
            _suspendArchiveWrite = true;
            try
            {
                Heroes = new List<ValhallaHero>();
                _innerBackup = ParseLines(innerBackup, "内嵌备份");

                string path = MeritPaths.ValhallaArchivePath;
                if (File.Exists(path))
                {
                    Heroes = ParseLines(File.ReadAllLines(path), "全局档案");
                }
                else if (_innerBackup.Count > 0)
                {
                    // 首次：全局档案还不存在、本档内嵌有备份 ⇒ 以它建档（只迁这一次）
                    Heroes = new List<ValhallaHero>(_innerBackup);
                    migrated = true;
                    MeritModSubModule.LogInfo(string.Format(
                        "英灵殿全局档案不存在 → 以当前存档内嵌为准迁移 {0} 位并建档（此后名录只认全局）",
                        Heroes.Count));
                }
                else
                {
                    // ⚠️ 全局档案不存在、本档也没有备份（典型：维护者手动删了全局文件后开新档）——
                    //    **绝不能顺手写一个空档案出去**：那会让其他老档内嵌里的英灵再也读不回来
                    //    （文件一旦存在，读取就只认它）。保持"文件不存在"，留给下一个有备份的档去迁移。
                    MeritModSubModule.LogInfo(
                        "英灵殿全局档案不存在，且本档内嵌备份为空 → 名录为空；不建空档案，留给有备份的档迁移");
                }

                ApplySummonStates(summonStateLines);

                MeritModSubModule.LogInfo(string.Format(
                    "英灵殿载入（全局档案）：{0} 位英灵｜本档内嵌备份 {1} 位", Heroes.Count, _innerBackup.Count));

                // 【名录自检】：属性与熟练度**同时全 0** 的条目是坏数据
                // （实测出现过：这种条目被反复召唤会把正常英雄也带成 0）⇒ 在载入时就报出来，
                // 玩家用英灵殿的「遣散英灵」删掉后重新采集即可。
                RunStatsSelfCheck();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.LoadAll异常", ex);
            }
            finally
            {
                _suspendArchiveWrite = false;
                if (migrated) SaveArchive();   // 迁移结果立刻落盘
            }
        }

        /// <summary>
        /// 【名录自检】：揪出"属性与熟练度同时全 0"的坏条目。
        /// ⚠️ 为什么必须做：实测出现过这种坏条目（`英灵名录.json` 里一条 16 项非零、一条整片 0），
        ///   它被反复收录/召唤后会把**本来正常的英雄也带成 0**（循环污染）。
        ///   采集侧已加"体检门"不再收新的坏数据，这里负责把**已经在名录里的旧坏数据**报出来，
        ///   玩家用英灵殿的「遣散英灵」删掉后重新采集即可。
        /// </summary>
        private static void RunStatsSelfCheck()
        {
            try
            {
                CorruptNames = new List<string>();
                if (Heroes == null) return;
                foreach (ValhallaHero h in Heroes)
                {
                    if (h == null) continue;
                    int attr = CountNonZero(h.Attributes);
                    int skill = CountNonZero(h.Skills);
                    if (attr == 0 && skill == 0)
                        CorruptNames.Add(string.Format("{0}（第 {1} 天收录，等级 {2}）", h.DisplayName, h.SavedDay, h.Level));
                }
                if (CorruptNames.Count > 0)
                {
                    MeritModSubModule.LogError(string.Format(
                        "英灵名录自检：发现 {0} 份**属性与熟练度全为 0** 的坏档案 —— {1}。请用英灵殿「遣散英灵」删除后重新采集；直接召唤它们只会得到一个数值全空的人",
                        CorruptNames.Count, string.Join("；", CorruptNames)),
                        new InvalidOperationException("corrupt valhalla snapshots detected"));
                }
                else
                {
                    MeritModSubModule.LogInfo(string.Format("英灵名录自检：{0} 位英灵，属性/熟练度均正常", Heroes.Count));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.RunStatsSelfCheck异常", ex);
            }
        }

        /// <summary>统计字典里非 0 的项数</summary>
        private static int CountNonZero(Dictionary<string, int> d)
        {
            if (d == null) return 0;
            int n = 0;
            foreach (KeyValuePair<string, int> kv in d) if (kv.Value != 0) n++;
            return n;
        }

        /// <summary>解析每行一条紧凑 JSON 的名录（按 SnapshotId 去重 + 一律清空召唤状态）</summary>
        private static List<ValhallaHero> ParseLines(IEnumerable<string> lines, string what)
        {
            var list = new List<ValhallaHero>();
            if (lines == null) return list;
            var known = new HashSet<string>();
            foreach (string s in lines)
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                try
                {
                    ValhallaHero h = JsonConvert.DeserializeObject<ValhallaHero>(s.Trim());
                    if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;
                    if (!known.Add(h.SnapshotId)) continue;
                    h.SummonedHeroStringId = null;   // 召唤状态只从跟档小表来，绝不从名录带出来
                    h.SummonedDay = 0;
                    list.Add(h);
                }
                catch { /* 单条坏了就跳过，不影响其余 */ }
            }
            return list;
        }

        /// <summary>导出**跟档的召唤状态**（内嵌独立键）。每行 `snapshotId|heroStringId|day`。</summary>
        public static List<string> SaveSummonStateToStrings()
        {
            var list = new List<string>();
            try
            {
                foreach (ValhallaHero h in Heroes)
                {
                    if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;
                    if (string.IsNullOrEmpty(h.SummonedHeroStringId)) continue;
                    list.Add(h.SnapshotId + "|" + h.SummonedHeroStringId + "|" + h.SummonedDay);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveSummonStateToStrings异常", ex);
            }
            return list;
        }

        /// <summary>把跟档的召唤状态回填到刚读入的名录对象上（名录里已没有的那位，状态一并丢弃）</summary>
        private static void ApplySummonStates(List<string> lines)
        {
            if (lines == null || lines.Count == 0) return;
            var byId = new Dictionary<string, ValhallaHero>();
            foreach (ValhallaHero h in Heroes)
            {
                if (h != null && !string.IsNullOrEmpty(h.SnapshotId)) byId[h.SnapshotId] = h;
            }

            int n = 0;
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Trim().Split('|');
                if (parts.Length < 2 || string.IsNullOrEmpty(parts[0]) || string.IsNullOrEmpty(parts[1])) continue;

                ValhallaHero h;
                if (!byId.TryGetValue(parts[0], out h)) continue;   // 名录里已被删除 ⇒ 状态丢弃
                h.SummonedHeroStringId = parts[1];
                int day;
                if (parts.Length >= 3 && int.TryParse(parts[2], out day)) h.SummonedDay = day;
                n++;
            }
            if (n > 0)
            {
                MeritDebug.Log("英灵", string.Format("召唤状态回填：本档有 {0} 位英灵在外面", n));
            }
        }

        /// <summary>
        /// 从**当前存档的内嵌备份**把名录补回全局（MCM「从当前存档恢复英灵名录」按钮触发）。
        /// 语义是并集：内嵌里全局没有的补进来，同 id **以全局为准**（全局那份可能更新）。
        /// </summary>
        public static int RestoreFromInnerBackup()
        {
            int added = 0;
            try
            {
                if (_innerBackup == null || _innerBackup.Count == 0)
                {
                    MeritModSubModule.LogInfo("英灵殿恢复：本档内嵌备份为空，无可补入");
                    return 0;
                }

                var known = new HashSet<string>(Heroes.Where(h => h != null).Select(h => h.SnapshotId));
                foreach (ValhallaHero h in _innerBackup)
                {
                    if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;
                    if (!known.Add(h.SnapshotId)) continue;
                    Heroes.Add(h);
                    added++;
                }

                if (added > 0) SaveArchive();
                MeritDebug.Log("英灵", string.Format(
                    "从当前存档内嵌备份恢复：补入 {0} 位（名录共 {1} 位）", added, Heroes.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.RestoreFromInnerBackup异常", ex);
            }
            return added;
        }

        // ───────────────────────── 外部档案（跨存档收藏 / 备份）─────────────────────────

        /// <summary>
        /// 把当前名录**全量**写入外部档案（每行一条紧凑 JSON）。
        /// ⚠️ 写出去的是"纯净版"：临时清掉 `SummonedHeroStringId` / `SummonedDay` ——
        ///   召唤状态是**跟档**的，带到别的存档会让那位英灵在新档里召唤不出来。
        /// </summary>
        public static void SaveArchive()
        {
            if (_suspendArchiveWrite) return;
            try
            {
                MeritPaths.EnsureValhallaDir();
                var sb = new System.Text.StringBuilder();
                int n = 0;
                foreach (ValhallaHero h in Heroes)
                {
                    if (h == null || string.IsNullOrEmpty(h.SnapshotId)) continue;

                    string oldSummon = h.SummonedHeroStringId;
                    int oldDay = h.SummonedDay;
                    try
                    {
                        h.SummonedHeroStringId = null;
                        h.SummonedDay = 0;
                        sb.AppendLine(JsonConvert.SerializeObject(h, Formatting.None));
                        n++;
                    }
                    finally
                    {
                        h.SummonedHeroStringId = oldSummon;
                        h.SummonedDay = oldDay;
                    }
                }
                File.WriteAllText(MeritPaths.ValhallaArchivePath, sb.ToString());
                MeritDebug.Log("英灵", string.Format("外部英灵档案已写入：{0} 位 → {1}",
                    n, MeritPaths.ValhallaArchivePath));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("ValhallaManager.SaveArchive异常", ex);
            }
        }

        // ⚠️ 原 `MergeArchive()`（内嵌 ∪ 外部的**并集**）已于  **删除**。
        //    并集语义正是「在 A 档删掉的英灵，一开 B 档又冒出来」的根因 —— B 档自己的内嵌里还留着那条，
        //    一并就复活。现在读取**只认全局档案**（见 `LoadAll`）；首次迁移与手工恢复分别走
        //    `LoadAll` 的内嵌迁移分支与 `RestoreFromInnerBackup`。

        /// <summary>只清内存，**不动全局档案** —— 跨存档通用一份正是靠它活下来。
        /// ⚠️ 新战役必须连本档的内嵌备份一起清（否则"从当前存档恢复"会把上一个战役的名录捞进来）。</summary>
        public static void Clear()
        {
            _suspendArchiveWrite = true;
            Heroes = new List<ValhallaHero>();
            _innerBackup = new List<ValhallaHero>();
            _suspendArchiveWrite = false;
        }

        // ───────────────────────── 名录操作 ─────────────────────────

        /// <summary>录入一位英灵（同 SnapshotId 视为重复，返回 false）</summary>
        public static bool Add(ValhallaHero hero)
        {
            if (hero == null || string.IsNullOrEmpty(hero.SnapshotId)) return false;
            if (Heroes.Any(h => h.SnapshotId == hero.SnapshotId)) return false;

            // ⭐【第二道体检门】：`Capture` 已拦过一次，这里再兜一次 ——
            //   名录里任何一条"属性与熟练度同时全 0"的记录都会污染后续召唤（实测把它带成 0），
            //   所以无论从哪条路进来都不许入库。
            if (CountNonZero(hero.Attributes) == 0 && CountNonZero(hero.Skills) == 0)
            {
                MeritModSubModule.LogError(string.Format(
                    "英灵收录被拒：{0} 的属性与熟练度**全为 0**（等级 {1}，源英雄 {2}）—— 这类坏档案会把正常英雄也带成 0，绝不允许入库",
                    hero.DisplayName, hero.Level, hero.SourceHeroStringId),
                    new InvalidOperationException("refused to add a zero-stats valhalla snapshot"));
                return false;
            }

            Heroes.Add(hero);
            MeritDebug.Log("英灵", string.Format("录入英灵：{0}（名录共 {1} 位）", hero.DisplayName, Heroes.Count));
            SaveArchive();
            return true;
        }

        /// <summary>按快照 id 取英灵</summary>
        public static ValhallaHero Get(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)) return null;
            return Heroes.FirstOrDefault(h => h.SnapshotId == snapshotId);
        }

        /// <summary>移除英灵（返回是否找到并移除）</summary>
        public static bool Remove(string snapshotId)
        {
            if (string.IsNullOrEmpty(snapshotId)) return false;

            int n = Heroes.RemoveAll(h => h.SnapshotId == snapshotId);
            if (n > 0)
            {
                MeritDebug.Log("英灵", string.Format("移除英灵 {0}（名录余 {1} 位）", snapshotId, Heroes.Count));
                // ⚠️ 必须同步删掉外部档案里的那一份，否则下次读档它又回来了
                SaveArchive();
                return true;
            }
            return false;
        }

        /// <summary>名录是否为空</summary>
        public static bool IsEmpty
        {
            get { return Heroes == null || Heroes.Count == 0; }
        }
    }
}
