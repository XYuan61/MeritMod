using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// **护民队外派**：村民队伍出村时把护民队的健康兵拨过去护航，回村时收回。
    /// ⭐ 荣军院与**普通玩家村**都走这一套（维护者定案：村庄完全自洽）。
    ///
    /// 【沿革】原实现是「村民出村拨兵护航」；**中途曾停用**（当时定案"兵只供押送车队"）；
    ///   **现已恢复**（「重启护民功能」＋「普通村也要护民」）。
    ///   停用那段时间里 `Dispatch` 与它的对账自检一直保留着 ⇒ 恢复 = 接回调用点 + 放宽村子判定。
    ///
    /// 【三条职责】
    ///   ① `Dispatch` —— 出村时拨兵（护民外派本体）；
    ///   ② `Reclaim` —— 回村时收回；
    ///   ③ `OnDailySweep` / `OnPartyDestroyed` / `ForceReclaimVillage` —— 兜底回收、销账留档、搬迁/撤销前强制回收。
    ///
    /// 【为什么用「状态机轮询」而不是事件】
    ///   ⚠️ 反编译实证：`CampaignEvents` 里**没有**"离开定居点"事件（只有 `SettlementEntered` 系列），
    ///   所以"村民出村"这件事无法用事件捕获，必须靠每小时巡检队伍状态
    ///   （挂 `HourlyTickPartyEvent`，原生 `VillagerCampaignBehavior` 用的也是它）。
    ///
    /// 【历史登记表 `_lent`】每项 `"村庄id|兵种id|数量"`，扁平 `List&lt;string&gt;`（原生存档器容不下复杂对象图）。
    ///
    /// 【不丢档案 —— 三道保险】档案是**按位置分仓**的，而护民队的位置 id 与驻军同池
    ///   （= `settlement.StringId`，见 `MeritDataManager.GetPartyLocationId` 的荣军院分支）。
    ///   ⇒ 兵从护民队挪到村民队伍身上时，**档案位置完全不动**，因此：
    ///     ① 正常往返：只动 `MemberRoster` 实体，档案原地不动，一个都不会丢；
    ///     ② 途中战损：回收时按「登记数 vs 村民队伍里实际数」的差额调
    ///        `RemoveTroopsFromBatches(..., dismissReason:"护民队阵亡")` **销账留档**（是阵亡记录，不是凭空消失）；
    ///     ③ 队伍被摧毁：`MobilePartyDestroyed` 时把该村剩余登记全部销账。
    ///
    /// 【本类里的「护民队」字样】内部日志与注释仍写「护民队」——  的改名**只改玩家可见名**
    ///   （维护者定案）。类名 / 存档键 / 位置前缀一律未动，避免动到老档识别与档案分仓。
    /// </summary>
    internal sealed class MeritHallEscortDispatchBehavior : CampaignBehaviorBase
    {
        private const string SaveKey = "MeritEscortLent";

        /// <summary>
        /// 外派登记，每项一个元素：`"村庄id|兵种id|数量"`。
        /// ⚠️ 刻意用**扁平 List&lt;string&gt;** 而不是嵌套字典：项目铁律第 8 条 ——
        ///   原生存档器容不下复杂对象图，内嵌只放 `List&lt;string&gt;`（元素都远小于 32KB）。
        /// </summary>
        private static List<string> _lent = new List<string>();

        /// <summary>
        /// 【新开战役必须清】`_lent` 是**静态**外派登记，而「开新档」在**同一游戏进程**里做：
        /// 不清的话旧档「借给护民队的兵」会算进新档的账。由 `MeritCampaignBehavior.OnNewGame` 调用。
        /// （读档路径没这问题：`SyncData` 后会 `if (_lent == null) _lent = new List&lt;string&gt;();` 重建。）
        /// </summary>
        public static void Clear()
        {
            try { _lent = new List<string>(); }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHallEscortDispatchBehavior.Clear异常", ex); }
        }

        public override void RegisterEvents()
        {
            CampaignEvents.HourlyTickPartyEvent.AddNonSerializedListener(this, OnHourlyTickParty);
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, OnPartyDestroyed);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailySweep);
        }

        public override void SyncData(IDataStore dataStore)
        {
            try
            {
                dataStore.SyncData(SaveKey, ref _lent);
                if (_lent == null) _lent = new List<string>();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队外派登记存档异常", ex);
            }
        }

        // ───────────────────────── 登记表 ─────────────────────────

        private static string MakeKey(string villageId, string troopId)
        {
            return villageId + "|" + troopId;
        }

        private static void AddLent(string villageId, string troopId, int count)
        {
            if (count <= 0) return;
            string prefix = villageId + "|" + troopId + "|";
            for (int i = 0; i < _lent.Count; i++)
            {
                if (!_lent[i].StartsWith(prefix, StringComparison.Ordinal)) continue;
                int old = 0;
                try { int.TryParse(_lent[i].Substring(prefix.Length), out old); } catch { }
                _lent[i] = prefix + (old + count);
                return;
            }
            _lent.Add(prefix + count);
        }

        private static bool HasLent(string villageId)
        {
            string prefix = villageId + "|";
            for (int i = 0; i < _lent.Count; i++)
                if (_lent[i].StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// 某村当前**外派在村民队伍里**的护民队总人数（外派登记表求和）。
        ///
        /// ⚠️ 【为什么必须存在这个方法】护民队**基本常年都是外派的**：村民队伍一出村就把
        ///   **全部健康兵**拨走（`Dispatch` 只把伤员留在本队），所以
        ///   `escort.MemberRoster.TotalManCount`（= `MeritHallEscortService.CountEscort`）
        ///   通常只剩零头、甚至恒为 0 —— 想统计"这个荣军院到底有多少护民队兵力"，
        ///   **必须把外派登记一起算上**。
        ///
        /// ⚠️ 与留守部分**不会重复计**：拨出去的人已经从护民队 roster 里扣掉了
        ///   （`src.AddToCounts(c, -n)`），两部分天然互斥。
        ///
        /// ⚠️ 另一边：护民队部队**被拆/找不到**时 `GetEscort` 返回 null，但登记表还在 ⇒
        ///   本方法照样能报出人数（这也是它比 `CountEscort` 更可靠的地方）。
        /// </summary>
        public static int CountLent(string villageId)
        {
            if (string.IsNullOrEmpty(villageId)) return 0;
            try
            {
                int total = 0;
                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                for (int i = 0; i < lent.Count; i++) total += lent[i].Value;
                return total;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队外派人数统计异常", ex);
                return 0;
            }
        }

        /// <summary>取某村的全部登记（返回 "兵种id" → 数量）</summary>
        private static List<KeyValuePair<string, int>> GetLentOf(string villageId)
        {
            var list = new List<KeyValuePair<string, int>>();
            string prefix = villageId + "|";
            for (int i = 0; i < _lent.Count; i++)
            {
                if (!_lent[i].StartsWith(prefix, StringComparison.Ordinal)) continue;
                string rest = _lent[i].Substring(prefix.Length);
                int bar = rest.LastIndexOf('|');
                if (bar <= 0) continue;
                string troopId = rest.Substring(0, bar);
                int n = 0;
                try { int.TryParse(rest.Substring(bar + 1), out n); } catch { }
                if (n > 0) list.Add(new KeyValuePair<string, int>(troopId, n));
            }
            return list;
        }

        private static void ClearLent(string villageId)
        {
            string prefix = villageId + "|";
            _lent.RemoveAll(x => x != null && x.StartsWith(prefix, StringComparison.Ordinal));
        }

        /// <summary>
        /// 【逐项删登记】只删某一个兵种的登记。
        ///
        /// ⚠️⚠️ 为什么必须逐项删：原来 `Reclaim` / `ForceReclaimVillage` 处理完**无论如何**都调
        ///   `ClearLent(villageId)`（整村一次清）。于是只要中途有一位兵种处理失败
        ///   （`FindTroop` 取不到、或 roster 操作抛异常，两者都是 `continue` 静默跳过），
        ///   就会出现「**村民队伍已经扣掉、护民队没加上、登记还被清空**」⇒
        ///   两边都没有这些兵 = 维护者报的「士兵消失但村民队伍没有增长」。
        ///   逐项删之后：**只有真正处理成功（含按阵亡销账）的项才删**，失败的项**保留登记**下次再收。
        /// </summary>
        private static void RemoveLent(string villageId, string troopId)
        {
            if (string.IsNullOrEmpty(villageId) || string.IsNullOrEmpty(troopId)) return;
            string prefix = villageId + "|" + troopId + "|";
            try { _lent.RemoveAll(x => x != null && x.StartsWith(prefix, StringComparison.Ordinal)); }
            catch (Exception ex) { MeritModSubModule.LogError("护民队登记逐项删除异常", ex); }
        }

        private static CharacterObject FindTroop(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return null;
            try { return MBObjectManager.Instance.GetObject<CharacterObject>(troopId); }
            catch { return null; }
        }

        private static int CountInRoster(TroopRoster roster, CharacterObject c)
        {
            if (roster == null || c == null) return 0;
            try
            {
                int total = 0;
                for (int i = 0; i < roster.Count; i++)
                {
                    var el = roster.GetElementCopyAtIndex(i);
                    if (el.Character != null && el.Character.StringId == c.StringId) total += el.Number;
                }
                return total;
            }
            catch { return 0; }
        }

        // ───────────────────────── 状态机 ─────────────────────────

        private void OnHourlyTickParty(MobileParty mp)
        {
            try
            {
                // ⭐【荣军院功能总开关】关闭时护民队状态机整体停摆
                //   （⚠️ 每日巡检 OnDailySweep **照旧跑**：它只管把悬空登记收回/销账，关掉会让存档留脏账）
                if (!MeritModSettings.HallSystemOn) return;
                if (mp == null || !mp.IsActive || !mp.IsVillager) return;
                // 渔船队继承 VillagerPartyComponent（IsVillager == true），但它是出海捕鱼/游荡、不靠港
                // ⇒ 拨进去的兵收不回，必须当"不是村庄贸易队"处理。
                if (MeritDataManager.IsFishingParty(mp)) return;

                Settlement home = null;
                try { home = mp.HomeSettlement; } catch { }
                if (home == null) return;

                // 只认「有护民队的村子」的村民队伍 ⇒ 荣军院 或 普通玩家村；其余村子一律不碰。
                // ⭐ 普通村也有护民队了，判定从"必须荣军院"放宽到这两类。
                //   ⚠️ 骑士领村会被 ShouldHavePlainGarrison 排除 ⇒ 骑士领维持原状：不外派。
                if (MeritHallManager.FindHall(home) == null && !VillageGarrisonService.ShouldHavePlainGarrison(home)) return;

                string villageId = home.StringId;
                bool inHomeVillage;
                try { inHomeVillage = (mp.CurrentSettlement == home); } catch { inHomeVillage = false; }

                // ⭐ 维护者定案**恢复护民外派**：回村 ⇒ 收回；在外 ⇒ 拨兵护航。
                //   （曾停用过；现在与押送车队共存 —— 兵被拨走后押送车队就抽不到那些兵，
                //     这是设计取舍不是 bug ⇒ `内部资料\护民队重启与普通村自洽_方案.md` §6）
                if (inHomeVillage) Reclaim(mp, home, villageId);
                else Dispatch(mp, home, villageId);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队拨兵状态机异常", ex);
            }
        }

        /// <summary>
        /// 把护民队的**健康兵**拨给这支村民队伍护航（伤员留队养伤）。回村时由 `Reclaim` 收回。
        ///
        /// 【沿革】原实现是「村民出村拨兵护航」；中途停用过（当时定案"兵只供押送车队"）；
        ///   **现已恢复**（「重启护民功能」＋「普通村也要护民」）。
        ///
        /// ⚠️⚠️ **下面那段「对账自检」不能删**（ 的坑）：登记只记**村 id**、不含队伍实例，
        ///   而原生会销毁并重建村民队伍（`VillagerCampaignBehavior.CreateVillagerParty`）⇒ 旧登记会挂到新队头上：
        ///   **新队永远拿不到兵**（被 `HasLent` 挡住），回村时又按新队 roster 数出 0 ⇒ **把旧登记全额当阵亡销账**。
        ///   ⇒ 所以这里先验证"登记里的兵是否真在这支队伍里"，一个都找不到就逐条销账留档再重新拨。
        ///   ⛔ 别简化成"有登记就跳过" —— 那样账面会虚挂一批"活着"的兵。
        /// </summary>
        private void Dispatch(MobileParty villager, Settlement home, string villageId)
        {
            // 【 对账自检】`HasLent` 只认**村 id**、不含队伍实例，而原生会把村民队伍
            //   销毁后**重建一支全新的**（`VillagerCampaignBehavior.CreateVillagerParty`）⇒
            //   旧登记会挂到新队头上：**新队永远拿不到兵**（被下面那句 `HasLent` 挡住），
            //   而"回村"时 `Reclaim` 按新队 roster 数出 0 ⇒ 把旧登记**全额当阵亡销账**。
            //   ⇒ 这里先验证：登记里的兵**是否真在这支村民队伍里**；一件都找不到 ⇒ 认定是孤儿登记，清掉再正常拨兵。
            if (HasLent(villageId))
            {
                int stillThere = 0, resolvable = 0, unresolved = 0;
                try
                {
                    List<KeyValuePair<string, int>> lentCheck = GetLentOf(villageId);
                    for (int i = 0; i < lentCheck.Count; i++)
                    {
                        CharacterObject lc = FindTroop(lentCheck[i].Key);
                        if (lc == null) { unresolved++; continue; }
                        resolvable++;
                        stillThere += CountInRoster(villager.MemberRoster, lc);
                    }
                }
                catch (Exception cex) { MeritDebug.Log("荣军院", "[护民队] 对账自检异常: " + cex.Message); }

                if (resolvable <= 0)
                {
                    // 一个兵种都解析不出来 ⇒ **无从判断真假** ⇒ 保留登记直接返回（绝不拿"解析失败"当"人不在"）
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 对账自检：登记 {1} 项全部解析不出兵种 ⇒ 本次跳过、保留登记",
                        villageId, unresolved));
                    return;
                }

                if (stillThere <= 0)
                {
                    int orphan = CountLent(villageId);
                    // 至少一项能解析、且当前村民队伍里**一个都没有** ⇒ 旧队伍已覆灭（原生已重建新队）
                    // ⇒ 这些人随旧队阵亡 ⇒ **逐条销账留档**（原来只清登记不销账 ⇒ 账面上一直虚挂一批"活着"的兵）
                    int writeOff = 0, held = 0, day2 = MeritDataManager.GetCurrentDay();
                    List<KeyValuePair<string, int>> orphans = GetLentOf(villageId);
                    for (int i = 0; i < orphans.Count; i++)
                    {
                        string tid = orphans[i].Key;
                        int cnt = orphans[i].Value;
                        if (FindTroop(tid) == null) { held += cnt; continue; }   // 解析不出的保留（纪律：不误销）
                        try
                        {
                            MeritDataManager.RemoveTroopsFromBatches(
                                tid, cnt, MeritDataManager.GetEscortLocationId(villageId),
                                includeVeterans: true, currentDay: day2, dismissReason: "护民队随村民队伍覆灭");
                            writeOff += cnt;
                            RemoveLent(villageId, tid);
                        }
                        catch (Exception wex)
                        {
                            held += cnt;
                            MeritModSubModule.LogError(string.Format("护民队孤儿登记销账失败：{0} x{1}", tid, cnt), wex);
                        }
                    }
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 登记与当前村民队伍对不上（登记 {1} 人，队里一个都没有）⇒ 按随队覆灭销账 {2} 人、保留 {3} 人，随后按新队伍重新拨兵",
                        villageId, orphan, writeOff, held));
                }
                else
                {
                    return;   // 这一趟已经拨过了（防重复）
                }
            }

            MobileParty escort = MeritHallEscortService.GetEscort(home);
            if (escort == null || !escort.IsActive) return;

            TroopRoster src;
            try { src = escort.MemberRoster; } catch { src = null; }
            if (src == null || src.TotalManCount <= 0) return;

            // ⚠️ 先**快照**再改：绝不能边遍历 roster 边 AddToCounts（会改到正在遍历的集合）
            var snapshot = new List<KeyValuePair<CharacterObject, int>>();
            try
            {
                for (int i = 0; i < src.Count; i++)
                {
                    var el = src.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Number <= 0) continue;
                    // 只拨**健康**的兵；伤员留在护民队养着（它们本来也打不了仗）
                    int healthy = el.Number - el.WoundedNumber;
                    if (healthy <= 0) continue;
                    snapshot.Add(new KeyValuePair<CharacterObject, int>(el.Character, healthy));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队拨兵：读取护民队失败", ex);
                return;
            }

            if (snapshot.Count == 0) return;

            int moved = 0, rolledBack = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                CharacterObject c = snapshot[i].Key;
                int n = snapshot[i].Value;
                bool added = false, subtracted = false, lentWritten = false;
                try
                {
                    // ⚠️ 顺序固定「**先加进村民队伍、再从护民队扣**」：先扣后加的话，第二步失败就凭空少人
                    villager.MemberRoster.AddToCounts(c, n);
                    added = true;
                    src.AddToCounts(c, -n);
                    subtracted = true;
                    AddLent(villageId, c.StringId, n);
                    lentWritten = true;
                    moved += n;
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError(string.Format(
                        "护民队拨兵失败：{0} x{1}", c != null ? c.StringId : "?", n), ex);
                }

                // ⚠️⚠️ ：**登记没写成功就必须回滚**。
                //   否则这 n 个兵会留在村民队伍里，而 `Reclaim` 的入口是 `if (!HasLent(villageId)) return;`
                //   ⇒ **永远不会被回收**（维护者报的「进去就不回来」的一条直通路径），且没有任何提示。
                if (!lentWritten)
                {
                    if (subtracted)
                    {
                        try { src.AddToCounts(c, n); }                       // 护民队被扣了就还回去
                        catch (Exception rex) { MeritModSubModule.LogError("护民队拨兵回滚（还护民队）失败", rex); }
                    }
                    if (added)
                    {
                        try { villager.MemberRoster.AddToCounts(c, -n); }    // 村民队加了就扣回来
                        catch (Exception rex) { MeritModSubModule.LogError("护民队拨兵回滚（扣村民队）失败", rex); }
                    }
                    rolledBack += n;
                }
            }

            if (rolledBack > 0)
            {
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 拨兵登记未写成 ⇒ 已回滚 {1} 人（这些人仍在护民队里，下次出村会重新拨）",
                    villageId, rolledBack));
            }

            if (moved > 0)
            {
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 村民队伍外出，已拨 {1} 人护航（护民队剩余 {2}，登记 {3} 项）",
                    villageId, moved, SafeCount(src), GetLentOf(villageId).Count));
            }
        }

        /// <summary>村民队伍回村后，把兵收回护民队；不足的部分按阵亡销账留档</summary>
        private void Reclaim(MobileParty villager, Settlement home, string villageId)
        {
            if (!HasLent(villageId)) return;   // 这一趟没拨过

            MobileParty escort = MeritHallEscortService.GetEscort(home);
            if (escort == null || !escort.IsActive)
            {
                // 护民队暂时不在（被拆/未建）：**保留登记**，等它重建后再收。
                // 村民队伍里的兵此刻仍挂着档案（位置是本村），不会丢。
                return;
            }

            TroopRoster dst;
            try { dst = escort.MemberRoster; } catch { dst = null; }
            if (dst == null) return;

            List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
            int back = 0, lost = 0, keep = 0, day = MeritDataManager.GetCurrentDay();

            for (int i = 0; i < lent.Count; i++)
            {
                string troopId = lent[i].Key;
                int want = lent[i].Value;
                CharacterObject c = FindTroop(troopId);

                // ⚠️⚠️ ：兵种在本环境取不到 ⇒ **保留登记**（原来 `continue` 之后照样
                //   被 `ClearLent` 抹掉 ⇒ 这些兵永远收不回来、也没有任何提示）
                if (c == null)
                {
                    keep++;
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 回收：兵种 {1} 在本环境取不到 ⇒ 登记保留 {2} 人（下次再收）",
                        villageId, troopId, want));
                    continue;
                }

                int actual = CountInRoster(villager.MemberRoster, c);
                int give = Math.Min(want, actual);

                if (give > 0)
                {
                    try
                    {
                        // ⚠️ 顺序固定「**先加护民队、再扣村民队**」：反过来一旦第二步抛异常，
                        //    这些兵就两边都不在 = 维护者报的「士兵消失」
                        dst.AddToCounts(c, give);
                        villager.MemberRoster.AddToCounts(c, -give);
                        back += give;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队回收失败：{0} x{1}", troopId, give), ex);
                        keep++;          // ⚠️ 保留登记（原来 `continue` + 末尾整村清 = 白丢）
                        continue;
                    }
                }

                int missing = want - give;
                if (missing > 0)
                {
                    // 差额 = 这一趟折损掉了 ⇒ **销账留档**（记为阵亡），而不是放任档案挂着
                    lost += missing;
                    try
                    {
                        MeritDataManager.RemoveTroopsFromBatches(
                            troopId, missing, MeritDataManager.GetEscortLocationId(villageId),
                            includeVeterans: true, currentDay: day, dismissReason: "护民队阵亡");
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队阵亡销账失败：{0} x{1}", troopId, missing), ex);
                    }
                }

                // ✅ 这一项真正处理完了（含按阵亡销账）⇒ **只删这一项**，不再整村清
                RemoveLent(villageId, troopId);
            }

            MeritDebug.Log("荣军院", string.Format(
                "[护民队] {0} 村民队伍回村，已收回 {1} 人（阵亡销账 {2} 人，登记保留 {3} 项，护民队现有 {4}）",
                villageId, back, lost, keep, SafeCount(dst)));
        }

        /// <summary>
        /// 【**搬迁前强制回收**】把外派在村民队伍里的护民队兵**立刻**收回护民队。
        ///
        /// ⚠️⚠️ 为什么必须在 `MeritHallManager.MoveHall` / `Restore` **之前**调（ 实测踩坑）：
        ///   搬迁时那些兵通常正外派在村民队伍里护航 ⇒ `GetEscort(from)` 只看到"队里剩 0 人"，
        ///   编制搬了 0 人；随后 `Restore` 会 `RemoveEscort`（拆护民队），而每日巡检发现"这个村已不是荣军院"
        ///   就把整条外派登记**当悬空销账**（`dismissReason: "荣军院已撤销"`）——
        ///   **可那些人实际还在村民队伍里跟着跑** ⇒ 档案销了、人还在 = 数据不一致，玩家再也收不回来。
        ///   （实测日志：`搬迁完成…护民队 0 人` + `清理悬空外派登记 171 人`。）
        ///
        /// 本方法只把兵从村民队伍搬回护民队并清登记；**护民队不在时不销账、保留登记**（交给后续逻辑）。
        /// </summary>
        /// <returns>回收之后**仍然挂着登记**的人数（= `CountLent`）：0 = 全部清干净；大于 0 = 还有兵留在
        /// 村民队伍里没收回来（调用方应把非零值提示给玩家，而不是当作"回收成功"）。 改返回值。</returns>
        public static int ForceReclaimVillage(string villageId, string reason)
        {
            try
            {
                if (string.IsNullOrEmpty(villageId)) return 0;
                if (!HasLent(villageId))
                {
                    MeritDebug.Log("荣军院", string.Format("[护民队] {0} 没有外派登记，无需强制回收（{1}）",
                        villageId, reason ?? "-"));
                    return 0;
                }

                Settlement s = null;
                try { s = Settlement.Find(villageId); } catch { }
                if (s == null)
                {
                    MeritDebug.Log("荣军院", string.Format("[护民队] {0} 强制回收跳过：找不到该村庄", villageId));
                    return CountLent(villageId);   // 登记原样保留 ⇒ 把剩余项数报给调用方
                }

                MobileParty villager = null;
                try { villager = s.Village != null && s.Village.VillagerPartyComponent != null
                        ? s.Village.VillagerPartyComponent.MobileParty : null; } catch { }
                if (villager == null || !villager.IsActive || villager.MemberRoster == null)
                {
                    // 村民队伍不在（已被摧毁/解散）⇒ 不在此处销账，交给覆灭处理与每日巡检
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 强制回收跳过：村民队伍不在（{1}）", villageId, reason ?? "-"));
                    return CountLent(villageId);   // 登记保留 ⇒ 如实上报剩余项数
                }

                MobileParty escort = MeritHallEscortService.GetEscort(s);
                if (escort == null || !escort.IsActive || escort.MemberRoster == null)
                {
                    // ⚠️ 护民队不在就不动：**保留登记**（宁可留着，也不能把还在村民队里的兵销成阵亡）
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 强制回收跳过：护民队不在（保留登记，不销账）（{1}）", villageId, reason ?? "-"));
                    return CountLent(villageId);   // 登记保留 ⇒ 如实上报剩余项数
                }

                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                int back = 0, keep = 0;
                for (int i = 0; i < lent.Count; i++)
                {
                    string troopId = lent[i].Key;
                    int want = lent[i].Value;
                    CharacterObject c = FindTroop(troopId);

                    if (c == null)
                    {
                        // ：取不到兵种 ⇒ **保留登记**（原来 `continue` + 末尾整村 `ClearLent` = 白丢）
                        keep++;
                        MeritDebug.Log("荣军院", string.Format(
                            "[护民队] {0} 强制回收：兵种 {1} 取不到 ⇒ 登记保留 {2} 人", villageId, troopId, want));
                        continue;
                    }

                    int actual = CountInRoster(villager.MemberRoster, c);
                    int give = Math.Min(want, actual);
                    if (give <= 0)
                    {
                        // 登记着 N 人、村民队里 0 人 ⇒ **保留登记不销账**（可能只是行军途中位置口径差，
                        // 交给每日巡检按"村民队伍还在"再收一次；这里绝不擅自记阵亡）
                        keep++;
                        MeritDebug.Log("荣军院", string.Format(
                            "[护民队] {0} 强制回收：{1} 登记 {2} 人、村民队里只有 {3} 人 ⇒ 登记保留",
                            villageId, troopId, want, actual));
                        continue;
                    }

                    try
                    {
                        // ⚠️ 顺序同 Dispatch / Reclaim：**先加护民队、再扣村民队**
                        escort.MemberRoster.AddToCounts(c, give);
                        villager.MemberRoster.AddToCounts(c, -give);
                        back += give;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队强制回收失败：{0} x{1}", troopId, give), ex);
                        keep++;
                        continue;
                    }

                    RemoveLent(villageId, troopId);   // ✅ 只删这一项（原来是整村 `ClearLent`）
                }

                int left = CountLent(villageId);
                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 已强制回收外派人员 {1} 人（原因：{2}，护民队现有 {3}，登记保留 {4} 项、未清总数 {5} 人）",
                    villageId, back, reason ?? "-", SafeCount(escort.MemberRoster), keep, left));
                if (left > 0)
                {
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 强制回收未清空：仍有 {1} 人登记未收回（人还在外面，护民队重建后会自动收回，请勿手动销账）",
                        villageId, left));
                }
                return left;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队强制回收异常", ex);
                return CountLent(villageId);   // 异常也如实上报剩余项数
            }
        }

        /// <summary>村民队伍在途中被击溃/解散 ⇒ 该村剩余登记全部销账留档</summary>
        private void OnPartyDestroyed(MobileParty mp, PartyBase destroyer)
        {
            try
            {
                if (mp == null) return;

                // 【 新增】护民队**自己**被打掉/被拆也要留痕 —— 这是"护民队 0 人"最常见的解释，
                //   原来完全静默。⚠️ 这里**不动外派登记**：那些人此刻在村民队伍里，
                //   护民队没了也能靠每日巡检 / 重建后的护民队收回（销账只会把活着的人记成阵亡）。
                try
                {
                    if (MeritHallEscortService.HasEscortMark(mp))
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[护民队] 护民队部队被销毁：{0}（外派登记原样保留，等护民队重建后自动收回）", mp.StringId));
                        return;
                    }
                }
                catch (Exception mex) { MeritModSubModule.LogError("护民队销毁判定异常", mex); }

                if (!mp.IsVillager) return;

                Settlement home = null;
                try { home = mp.HomeSettlement; }
                catch (Exception hex) { MeritModSubModule.LogError("护民队覆灭处理：取 HomeSettlement 失败", hex); }
                if (home == null)
                {
                    MeritDebug.Log("荣军院", "[护民队] 村民队伍覆灭：取不到 HomeSettlement ⇒ 无法定位外派登记（保留，交给每日巡检）");
                    return;
                }

                string villageId = home.StringId;
                if (!HasLent(villageId)) return;

                int lost = 0, held = 0, day = MeritDataManager.GetCurrentDay();
                List<KeyValuePair<string, int>> lent = GetLentOf(villageId);
                for (int i = 0; i < lent.Count; i++)
                {
                    string tid = lent[i].Key;
                    int cnt = lent[i].Value;
                    try
                    {
                        MeritDataManager.RemoveTroopsFromBatches(
                            tid, cnt, MeritDataManager.GetEscortLocationId(villageId),
                            includeVeterans: true, currentDay: day, dismissReason: "护民队随村民队伍覆灭");
                        lost += cnt;
                        RemoveLent(villageId, tid);   // 逐项删（销账成功才删，失败保留待巡检重试）
                    }
                    catch (Exception ex)
                    {
                        held += cnt;
                        MeritModSubModule.LogError(string.Format("护民队覆灭销账失败（登记保留）：{0} x{1}", tid, cnt), ex);
                    }
                }

                MeritDebug.Log("荣军院", string.Format(
                    "[护民队] {0} 村民队伍在途中覆灭，外派 {1} 人已销账留档（保留 {2} 人待巡检重试）", villageId, lost, held));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队覆灭处理异常", ex);
            }
        }

        /// <summary>
        /// 每日巡检兜底：村庄已经不再是荣军院（被撤销/搬迁）时处理悬空登记 —— **村民队伍还在就先尝试收回**
        /// （收不回则保留登记、绝不销账），只有村民队伍确实不在了才按"随队覆灭"逐条销账留档。
        /// ⚠️ 没有这一步，玩家撤销荣军院后登记会永远留在存档里。
        /// </summary>
        private void OnDailySweep()
        {
            try
            {
                if (_lent.Count == 0) return;

                var villages = new List<string>();
                for (int i = 0; i < _lent.Count; i++)
                {
                    string item = _lent[i];
                    if (string.IsNullOrEmpty(item)) continue;
                    int bar = item.IndexOf('|');
                    if (bar <= 0) continue;
                    string vid = item.Substring(0, bar);
                    if (!villages.Contains(vid)) villages.Add(vid);
                }

                for (int i = 0; i < villages.Count; i++)
                {
                    string vid = villages[i];
                    Settlement s = null;
                    try { s = Settlement.Find(vid); }
                    catch (Exception ex) { MeritModSubModule.LogError(string.Format("护民队每日巡检：查找村庄失败 {0}", vid), ex); }
                    // ⚠️  改：**荣军院仍健在的村庄也要清理历史外派登记**。
                    //   旧逻辑对健在村直接 `continue`（当时拨兵还在跑，健在村的登记由 `Reclaim` 正常处理）；
                    //   村民队伍若不回村（被毁 / 走远），历史外派就会**永远挂账** ——
                    //   既不还兵，忠诚度里的 `CountEscortTotal` 还照旧把它算进去。
                    //   ⚠️ 这里只做"收回 / 销账"，**不新拨兵**（拨兵只在 `Dispatch` 里做）。
                    bool stillHall = (s != null && MeritHallManager.IsMeritHall(s));

                    // ① 村民队伍**还在**（人还活着、就在里头）⇒ 先尝试收回护民队。
                    //    护民队已被拆时 `ForceReclaimVillage` 会**保留登记**并返回非零 ⇒ 本次绝不销账。
                    MobileParty villager = null;
                    try
                    {
                        villager = s != null && s.Village != null && s.Village.VillagerPartyComponent != null
                            ? s.Village.VillagerPartyComponent.MobileParty : null;
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError(string.Format("护民队每日巡检：取村民队伍失败 {0}", vid), ex);
                    }

                    if (villager != null && villager.IsActive)
                    {
                        int left = ForceReclaimVillage(vid, stillHall ? "每日巡检·清理历史外派" : "每日巡检·村子已不是荣军院");
                        if (left > 0)
                        {
                            MeritDebug.Log("荣军院", string.Format(
                                "[护民队] {0} 每日巡检：村民队伍还在、仍有 {1} 人登记未收回 ⇒ 本次不销账（人还在，销账会造成档案与人分离）",
                                vid, left));
                        }
                        else
                        {
                            MeritDebug.Log("荣军院", string.Format(
                                "[护民队] {0} 每日巡检：村民队伍还在，已收回全部外派人员（村子已不是荣军院）", vid));
                        }
                        continue;
                    }

                    // ② 村民队伍**不在**了 ⇒ 这些兵确实随队覆灭（`OnPartyDestroyed` 漏掉的兜底）⇒ 逐条销账留档。
                    //    ⚠️ 与 Reclaim 同一条纪律：**只有真正销账成功的项才删登记**，失败项保留、下次巡检重试。
                    int lost = 0, stuck = 0, day = MeritDataManager.GetCurrentDay();
                    List<KeyValuePair<string, int>> lent = GetLentOf(vid);
                    for (int k = 0; k < lent.Count; k++)
                    {
                        string troopId = lent[k].Key;
                        int cnt = lent[k].Value;
                        try
                        {
                            MeritDataManager.RemoveTroopsFromBatches(
                                troopId, cnt, MeritDataManager.GetEscortLocationId(vid),
                                includeVeterans: true, currentDay: day, dismissReason: stillHall ? "护民队历史外派清理" : "荣军院已撤销");
                            lost += cnt;
                            RemoveLent(vid, troopId);   // 逐项删（原来是整村 `ClearLent`）
                            MeritDebug.Log("荣军院", string.Format(
                                "[护民队] {0} 每日巡检销账：{1} x{2}（村民队伍不在 ⇒ 按随队覆灭记账）", vid, troopId, cnt));
                        }
                        catch (Exception ex)
                        {
                            stuck += cnt;
                            MeritModSubModule.LogError(string.Format(
                                "护民队每日巡检销账失败（登记保留，下次巡检重试）：{0} x{1}", troopId, cnt), ex);
                        }
                    }
                    MeritDebug.Log("荣军院", string.Format(
                        "[护民队] {0} 已不是荣军院且村民队伍不在，已销账 {1} 人", vid, lost));
                    if (stuck > 0)
                    {
                        MeritDebug.Log("荣军院", string.Format(
                            "[护民队] {0} 每日巡检销账未完成：{1} 人登记保留（下次巡检重试）", vid, stuck));
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("护民队每日巡检异常", ex);
            }
        }

        private static int SafeCount(TroopRoster roster)
        {
            try { return roster != null ? roster.TotalManCount : 0; }
            catch { return 0; }
        }
    }
}
