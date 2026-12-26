using System;
using System.Collections.Generic;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace MeritMod.Core
{
    /// <summary>
    /// 藏兵洞（，**作弊功能**，MCM 默认关闭）：一个不分位置、容量无限的兵员仓库。
    ///
    /// 【为什么不建部队 —— 这是本方案的核心决策】
    ///   维护者要求：「位置不重要，我们只需要存取功能，其他一切全部拦截屏蔽」。
    ///   若照护民队那样建一支 `MobileParty`，就必须逐项拦掉：地图可见性 / AI 决策 / 被遭遇 /
    ///   卷入战斗 / 食物消耗与饿伤 / 军饷粮草 / 参战防御 …… 漏掉任何一项就是一个 bug。
    ///   而原生 `PartyScreenHelper.OpenScreenWithDummyRosterWithMainParty`（反编译实证）允许
    ///   **左侧是纯 roster**：
    ///     · `LeftOwnerParty  = null`                    → 地图上根本不存在这支部队
    ///     · `RightOwnerParty = MobileParty.MainParty.Party` → 右侧直接是玩家部队
    ///     · `LeftPartyMembersSizeLimit = 调用方给的值`   → 容量想多大给多大
    ///     · `PartyScreenMode = PartyScreenMode.TroopsManage` → 与护民队**同一个模式**
    ///   ⇒ 上面那一整张"要拦截"的清单自动全部归零，一行拦截代码都不需要写。
    ///
    /// 【档案接入（关键，不做会丢档案）】
    ///   左侧 owner 是 null，档案系统默认会把该容器位置判成 `other_party`
    ///   ⇒ 兵被拖进藏兵洞时会被当成"玩家净减"，从而**把档案标成遣散**。
    ///   所以打开期间置静态标志 `IsOpening`，`MeritDataManager.ResolveLeftContainerLoc`
    ///   特判返回 `merithideout:`，于是 `leftIsTracked = true`，档案走正常的
    ///   `TransferBatchesBetweenLocations` 转移 —— 与护民队那条**已经跑通**的路径完全同构。
    ///
    /// 【存档】扁平 `List&lt;string&gt;`（`"兵种id|数量"`），遵守项目铁律第 8 条
    ///   （原生存档器容不下复杂对象图，且单个元素有 32KB 上限）。
    ///   `TroopRoster` 本身**不直接 SyncData**，每次读档后按需重建。
    ///
    /// ⚠️ 冲突防护：`IsOpening` 只在真正打开界面期间为真，且 `Tick()` 每帧巡检，
    ///   一旦界面关闭立刻落盘并清零 ⇒ 不会污染护民队 / 驻军 / 侍从建队等其它界面的位置解析。
    /// </summary>
    internal static class MeritHideoutManager
    {
        public const string HideoutDisplayName = "藏兵洞";
        public const string HideoutLocPrefix = "merithideout:";
        public const int HideoutCapacity = 99999;

        private const string SavedKey = "MeritHideoutRoster";

        private static TroopRoster _roster;
        private static List<string> _saved = new List<string>();

        /// <summary>
        /// 【新开战役必须清】`_saved` 与 `_roster` 都是**静态**的，而「开新档」在**同一游戏进程**里做，
        /// 静态字段不会自动清 ⇒ 旧档的藏兵洞名册会被带进新档。由 `MeritCampaignBehavior.OnNewGame` 调用。
        /// </summary>
        public static void Clear()
        {
            try
            {
                _saved = new List<string>();
                _roster = null;
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHideoutManager.Clear异常", ex); }
        }

        /// <summary>藏兵洞界面是否正开着（仅供档案位置特判使用）</summary>
        public static bool IsOpening { get; private set; }

        /// <summary>藏兵洞的档案位置ID（单例，不分村庄/地点）</summary>
        public static string HideoutLocation { get { return HideoutLocPrefix + "main"; } }

        public static bool IsHideoutLocation(string loc)
        {
            return !string.IsNullOrEmpty(loc) && loc.StartsWith(HideoutLocPrefix, StringComparison.Ordinal);
        }

        // ───────────────────────── 存档 ─────────────────────────

        public static void SyncData(IDataStore store)
        {
            try
            {
                store.SyncData(SavedKey, ref _saved);
                if (_saved == null) _saved = new List<string>();
                _roster = null;   // 数据换了，下次访问按新数据重建
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("藏兵洞存档异常", ex);
            }
        }

        private static CharacterObject FindTroop(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try { return TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObject<CharacterObject>(troopId); }
            catch { return null; }
        }

        /// <summary>取藏兵洞 roster（首次访问时从存档扁平列表重建）</summary>
        public static TroopRoster GetRoster()
        {
            if (_roster != null) return _roster;

            _roster = TroopRoster.CreateDummyTroopRoster();
            try
            {
                for (int i = 0; i < _saved.Count; i++)
                {
                    string item = _saved[i];
                    if (string.IsNullOrEmpty(item)) continue;
                    int bar = item.LastIndexOf('|');
                    if (bar <= 0) continue;

                    string tid = item.Substring(0, bar);
                    int n = 0;
                    if (!int.TryParse(item.Substring(bar + 1), out n) || n <= 0) continue;

                    CharacterObject c = FindTroop(tid);
                    if (c != null) _roster.AddToCounts(c, n);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("藏兵洞重建roster异常", ex);
            }
            return _roster;
        }

        /// <summary>把当前 roster 写回存档用的扁平列表</summary>
        public static void CaptureRoster()
        {
            try
            {
                _saved.Clear();
                TroopRoster r = _roster;
                if (r == null) return;

                for (int i = 0; i < r.Count; i++)
                {
                    var el = r.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    _saved.Add(el.Character.StringId + "|" + el.Number);
                }

                MeritDebug.Log("藏兵洞", string.Format("[藏兵洞] 数据已落盘：{0} 种兵，共 {1} 人",
                    _saved.Count, r.TotalManCount));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("藏兵洞落盘异常", ex);
            }
        }

        // ───────────────────────── 界面 ─────────────────────────

        /// <summary>打开藏兵洞给兵界面（左侧 = 纯数据仓库，右侧 = 玩家部队）</summary>
        public static bool OpenScreen()
        {
            try
            {
                if (Campaign.Current == null) return false;
                if (MobileParty.MainParty == null || MobileParty.MainParty.Party == null) return false;
                if (IsOpening) return false;
                if (PartyScreenSession.IsOpen) return false;   // 不与其他部队界面叠加

                TroopRoster roster = GetRoster();
                IsOpening = true;

                // ⚠️ 位置特判的标志必须在**打开之前**置位（关界面回调/对账可能在同一帧发生）
                PartyScreenHelper.OpenScreenWithDummyRosterWithMainParty(
                    roster,
                    TroopRoster.CreateDummyTroopRoster(),
                    new TextObject(HideoutDisplayName),
                    HideoutCapacity,
                    null,   // doneButtonCondition：不限制
                    null,   // onPartyScreenClosed：改用 Tick() 每帧巡检（不依赖回调时序）
                    PartyScreenHelper.ClanManageTroopTransferableDelegate);   // 复用原生现成委托，零风险

                MeritDebug.Log("藏兵洞", string.Format("[藏兵洞] 界面已打开（容量 {0}，仓库现有 {1} 人）",
                    HideoutCapacity, roster.TotalManCount));
                return true;
            }
            catch (Exception ex)
            {
                IsOpening = false;
                MeritModSubModule.LogError("藏兵洞打开界面异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 每帧巡检（由 `MeritHideoutHotkeyBehavior` 调用）：
        /// 界面一旦关闭就落盘并清掉 `IsOpening`，避免污染其它界面的位置解析。
        /// </summary>
        public static void Tick()
        {
            if (!IsOpening) return;
            try
            {
                if (PartyScreenSession.IsOpen) return;   // 还开着，继续等

                CaptureRoster();
                IsOpening = false;
                MeritDebug.Log("藏兵洞", "[藏兵洞] 界面已关闭，数据已落盘");
            }
            catch (Exception ex)
            {
                IsOpening = false;
                MeritModSubModule.LogError("藏兵洞关闭处理异常", ex);
            }
        }
    }
}
