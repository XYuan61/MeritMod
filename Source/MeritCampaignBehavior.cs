using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace MeritMod.Core
{
    /// <summary>
    /// 荣誉MOD核心CampaignBehavior
    /// 负责事件注册、存档同步
    /// </summary>
    public class MeritCampaignBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents()
        {
            // 每日结算：服役天数+1
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);

            // 玩家战斗结束
            CampaignEvents.OnPlayerBattleEndEvent.AddNonSerializedListener(this, OnPlayerBattleEnd);
            // ⭐ （坐镇受伤根因）：战斗**开始**瞬间拍我方伤员快照。
            //   派发点 = `MapEvent.Initialize` 末尾，早于一切战伤与坐镇模拟
            //   ⇒ 这是"战前"唯一可靠的时点（放 `BeginBattle` 里在坐镇路径上会晚到 8 秒）。
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, OnMapEventStarted);
            // 任意战斗结束（玩家未参战的、由同伴/侍从带队的家族部队独立作战在此结算）
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnAnyMapEventEnded);
            // 部队被销毁（被歼/解散/队长战死）：封存家族带队部队的残留老兵档案
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, OnMobilePartyDestroyed);
            // ⭐ 存档前快照（只读）：回答"存的那一刻我们自建的驻军部队还在不在"——
            //   与读档瞬间快照对照，就能二分"存档没写进去"还是"读档没读回来"。
            CampaignEvents.OnBeforeSaveEvent.AddNonSerializedListener(this, OnBeforeSaveProbe);

            // ── 部队变更事件（主数据捕获） ──
            // 招募士兵（从定居点/名流处）—— 已注释：村庄招募触发OnUnitRecruited而非OnTroopRecruited，
            // 现由RecruitmentVMPatch缓存定居点 + DoneLogic/ClosePartyPresentation对账统一处理
            // 士兵招募（用于捕获同伴/侍从带队部队的独立招募；玩家本人招募走既有补丁链路）
            CampaignEvents.OnTroopRecruitedEvent.AddNonSerializedListener(this, OnTroopRecruited);
            // 士兵升级
            CampaignEvents.PlayerUpgradedTroopsEvent.AddNonSerializedListener(this, OnPlayerUpgradedTroops);
            // 士兵存入驻军
            CampaignEvents.OnTroopGivenToSettlementEvent.AddNonSerializedListener(this, OnTroopGivenToSettlement);
            // 俘虏征召
            CampaignEvents.OnMainPartyPrisonerRecruitedEvent.AddNonSerializedListener(this, OnMainPartyPrisonerRecruited);

            // 定居点易主（清理驻军数据）
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(this, OnSettlementOwnerChanged);

            // 士兵逃跑
            CampaignEvents.OnTroopsDesertedEvent.AddNonSerializedListener(this, OnTroopsDeserted);
            // 暗巷驻守留兵（原生在部队界面完成时把兵从主力移除并抛此事件，按任务消耗遣散）
            CampaignEvents.AlleyOccupiedByPlayer.AddNonSerializedListener(this, OnAlleyOccupiedByPlayer);
            // 部队人数变化兜底：捕获定居点事件/任务交兵等一切未走专门事件的静默扣兵
            CampaignEvents.OnPartySizeChangedEvent.AddNonSerializedListener(this, OnPartySizeChangedSafe);

            // 新游戏/读档
            CampaignEvents.OnNewGameCreatedEvent.AddNonSerializedListener(this, OnNewGame);
            CampaignEvents.OnGameLoadedEvent.AddNonSerializedListener(this, OnGameLoaded);

            // ⭐  维护者要求：**玩家一转阵营，附庸立刻跟着转**。
            //   否则有"敌对真空期"：玩家进了新王国、附庸还挂旧王国 ⇒ 若新旧王国交战，
            //   附庸当场变成敌人，而要等**次日**每日巡检才纠正（那一整天的仗就白打了）。
            //  ⚠️ 事件在 `ChangeKingdomAction.ApplyInternal` 的**末尾**派发（`ChangeKingdomAction.cs:161`）
            //     ⇒ 此刻玩家家族的 `Kingdom` 已经改完；我们改的是**别的** clan，不会重入；
            //     附庸那次事件回来时 `clan != PlayerClan` 直接返回 ⇒ 不递归、不刷屏。
            CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(this, OnClanChangedKingdom);
            CampaignEvents.KingdomCreatedEvent.AddNonSerializedListener(this, OnKingdomCreated);
        }

        /// <summary>
        /// ⭐ 玩家家族换王国 ⇒ **立刻**把附庸一起带过去（维护者 ）。
        /// ⚠️ 第一句就是 `clan != Clan.PlayerClan ⇒ return` —— 我们纠偏附庸时会**再次**触发本事件，
        ///   但那时 clan 是附庸家族，会在这里被挡掉（这是防递归的关键）。
        /// </summary>
        private void OnClanChangedKingdom(Clan clan, Kingdom oldKingdom, Kingdom newKingdom,
            TaleWorlds.CampaignSystem.Actions.ChangeKingdomAction.ChangeKingdomActionDetail detail, bool showNotification)
        {
            try
            {
                if (clan == null || clan != Clan.PlayerClan) return;

                string from = oldKingdom != null && oldKingdom.Name != null ? oldKingdom.Name.ToString() : "独立";
                string to = newKingdom != null && newKingdom.Name != null ? newKingdom.Name.ToString() : "独立";
                VassalDiplomacyGuard.SyncNowForPlayerKingdomChange(string.Format("{0} ⇒ {1}（{2}）", from, to, detail));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritCampaignBehavior.OnClanChangedKingdom异常", ex); }
        }

        /// <summary>
        /// ⭐ 玩家**建国**当场同步附庸（双保险：建国走 `ApplyByCreateKingdom`，本身也会派发上一条事件）。
        /// </summary>
        private void OnKingdomCreated(Kingdom kingdom)
        {
            try
            {
                if (kingdom == null || kingdom.RulingClan == null) return;
                if (kingdom.RulingClan != Clan.PlayerClan) return;
                VassalDiplomacyGuard.SyncNowForPlayerKingdomChange("玩家建国：" +
                    (kingdom.Name != null ? kingdom.Name.ToString() : "?"));
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritCampaignBehavior.OnKingdomCreated异常", ex); }
        }

        public override void SyncData(IDataStore dataStore)
        {
            // 铁律：本mod任何序列化/IO异常都必须就地吞掉，绝不能向上冒泡到游戏存读档流程，
            // 否则可能导致玩家无法保存/读档。内嵌主数据与外部备份相互隔离、互不连累。
            try
            {
                if (dataStore.IsSaving)
                {
                    // 主通道：写进游戏存档本身，随存档槽天然隔离，读旧档自动回滚
                    try { SaveToGameStore(dataStore); }
                    catch (Exception ex) { MeritModSubModule.LogError("内嵌存档写入异常（不影响游戏保存）", ex); }
                    // 备份通道：外部扁平文件双写，仅备份/救档；失败与主通道隔离
                    try { BackupToExternalFile(); }
                    catch (Exception ex) { MeritModSubModule.LogError("外部备份异常（不影响游戏保存）", ex); }
                }
                else if (dataStore.IsLoading)
                {
                    MeritDataManager.ClearAll();
                    WarbandManager.ClearForNewGame();
                MeritMod.Retainer.RetainerPoolService.ClearAll();      // 制式亲兵团：装备池/禁用（静态）
                MeritMod.Retainer.RetainerGroupService.ClearAll();     // 制式亲兵团：小组（静态）
                MeritMod.Retainer.RetainerSchemeService.ClearAll();    // 制式亲兵团：方案库（静态）
                    // 优先读内嵌；任何异常或无数据都安全回退外部文件迁移
                    bool loaded = false;
                    try { loaded = LoadFromGameStore(dataStore); }
                    catch (Exception ex)
                    {
                        loaded = false;
                        MeritModSubModule.LogError("内嵌存档读取异常，回退外部文件", ex);
                    }
                    if (!loaded)
                    {
                        // ⚠️⚠️  修「荣军院名称文本覆盖普通村庄」的核心补丁：
                        //   `LoadFromGameStore` 有 5 处提前 `return false`（旧档 Ver=0 / 内嵌载荷解码失败 /
                        //   长度不符 / SHA1 不匹配 / 反序列化异常），**全部早于** halls 的读取；
                        //   而这条路去的 `LoadFromExternalFile` **一行都不碰 `MeritHallManager`**
                        //   ⇒ 走回退时 `Halls` 会保留**上一场战役的静态残留**，
                        //   于是普通村庄被 `IsMeritHall` 判成荣军院（菜单文案覆盖），
                        //   再被 `SaveToStrings` 写进新存档 ⇒ 污染永久化，最后由 `SyncDisplayNames`
                        //   把荣军院的名字真正写到那座普通村庄上。
                        //   ⇒ 只要走了回退分支，就必须**先把荣军院的静态状态清干净**（它不由外部存档承载）。
                        MeritDebug.Log("荣军院", "[读档回退] 外部存档不承载荣军院数据 ⇒ 先清空静态状态（防跨档残留覆盖普通村庄）");
                        try { MeritHallManager.Clear(); } catch (Exception cex)
                        { MeritModSubModule.LogError("回退路径清空荣军院状态异常", cex); }
                        try { MeritHallManager.LoadMoveFromStrings(null); } catch { }

                        try { LoadFromExternalFile(); }
                        catch (Exception ex) { MeritModSubModule.LogError("外部存档迁移异常（已隔离）", ex); }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("MeritCampaignBehavior.SyncData兜底异常", ex);
            }
        }

        // ─── 存档：主数据写入游戏存档（随槽走），外部文件仅备份 + 旧档迁移 ───

        /// <summary>内嵌存档版本号：0=该存档没有我们的数据（旧档/全新档，调用方回退外部文件）；
        /// 2=旧格式（按类型各一个 List&lt;string&gt;，单条记录可能撞破原生 32KB 上限）；
        /// 3=整条流分片（Merit_PayloadChunks，根治单条长度悬崖）。</summary>
        private const int GameStoreVersion = 3;

        /// <summary>内嵌载荷（Ver≥3）：三类大件整条序列化后分片存放；标量仍各自独立 SyncData</summary>
        private class EmbeddedPayload
        {
            public List<TroopBatch> Batches { get; set; }
            public List<VeteranRecord> Veterans { get; set; }
            public List<string> Squires { get; set; }
        }

        /// <summary>存档数据容器（仅用于外部备份/旧档迁移）</summary>
        private class SaveData
        {
            public List<TroopBatch> Batches { get; set; }
            public List<VeteranRecord> Veterans { get; set; }
            public int LastSettlementDay { get; set; }
            public int TotalBattles { get; set; }
            public int TotalRecruited { get; set; }
            public int TotalKilled { get; set; }
            public int TotalDismissed { get; set; }
            public bool FreezeIsFrozen { get; set; }
            public int FreezeReason { get; set; }
            public int FreezeDay { get; set; }
            public int FreezeTotal { get; set; }
            public Dictionary<string, int> FreezeFingerprint { get; set; }
        }

        private static string CampaignId()
        {
            string campaignId = "default";
            try
            {
                if (Campaign.Current != null && !string.IsNullOrEmpty(Campaign.Current.UniqueGameId))
                    campaignId = Campaign.Current.UniqueGameId;
            }
            catch { }
            return campaignId;
        }

        /// 外部备份/迁移用扁平文件：文档 saves/&lt;战役id&gt;.json（不区分槽，仅备份，不参与主读取）</summary>
        private static string ExternalBackupPath()
        {
            string campaignId = CampaignId();
            MeritPaths.EnsureSavesDir();
            string path = Path.Combine(MeritPaths.SavesDir, campaignId + ".json");
            // 兼容更老的 Modules/MeritMod/saves 目录
            MeritPaths.MigrateLegacyFile(Path.Combine("saves", campaignId + ".json"), path);
            return path;
        }

        /// 写入游戏存档：标量直接存；老兵/批次/侍从三类大件装进一个载荷、整条序列化成字节流后
        /// 按 28KB 分片，组成 List&lt;string&gt; 再 SyncData。
        /// 反编译 TaleWorlds.SaveSystem 钉死：容器整体大小走 WriteInt 不受限，但**单个容器元素**
        /// 的长度用 WriteShort((short)data.GetDataSize()) 写入，上限 32767 字节。旧做法"一个老兵
        /// 一个元素"会让履历无上限增长的单个记录直接对着该上限，撞破即溢出坏档；
        /// 改成分片后单个记录无论多长都只是流里的字节，单元素恒为 28000 字符，悬崖消失。</summary>
        private void SaveToGameStore(IDataStore ds)
        {
            int ver = GameStoreVersion;
            ds.SyncData("Merit_Ver", ref ver);

            int iv;
            iv = MeritDataManager.LastSettlementDay; ds.SyncData("Merit_LastSettlementDay", ref iv);
            iv = MeritDataManager.TotalBattles;      ds.SyncData("Merit_TotalBattles", ref iv);
            iv = MeritDataManager.TotalRecruited;    ds.SyncData("Merit_TotalRecruited", ref iv);
            iv = MeritDataManager.TotalKilled;       ds.SyncData("Merit_TotalKilled", ref iv);
            iv = MeritDataManager.TotalDismissed;    ds.SyncData("Merit_TotalDismissed", ref iv);

            bool fzFrozen; int fzReason, fzDay, fzTotal; Dictionary<string, int> fzFp;
            TroopFreezeGuard.SaveState(out fzFrozen, out fzReason, out fzDay, out fzFp, out fzTotal);
            ds.SyncData("Merit_FreezeIsFrozen", ref fzFrozen);
            ds.SyncData("Merit_FreezeReason", ref fzReason);
            ds.SyncData("Merit_FreezeDay", ref fzDay);
            ds.SyncData("Merit_FreezeTotal", ref fzTotal);
            ds.SyncData("Merit_FreezeFingerprint", ref fzFp);

            foreach (VeteranRecord v in MeritDataManager.Veterans) v.CacheServiceDays();

            // Ver≥3 主通道：三类大件整条序列化 + 分片，单个记录不再单独成为存档元素
            var payload = new EmbeddedPayload
            {
                Batches = MeritDataManager.Batches,
                Veterans = MeritDataManager.Veterans,
                Squires = SquireManager.SaveToStrings()
            };
            byte[] payloadBytes = MeritSaveCodec.ToBytes(
                JsonConvert.SerializeObject(payload, Formatting.None));
            List<string> chunks = MeritSaveCodec.SplitToChunks(payloadBytes);
            ds.SyncData("Merit_PayloadChunks", ref chunks);

            // 完整性校验：长度 + SHA1（读档时不匹配即回退外部备份）
            string hash = MeritSaveCodec.ComputeSha1(payloadBytes);
            ds.SyncData("Merit_PayloadHash", ref hash);
            int rawLen = payloadBytes.Length;
            ds.SyncData("Merit_PayloadLength", ref rawLen);

            // 荣军院记录：刻意用【独立键】而不塞进上面的 payload —— 改动最小、不触碰既有格式校验逻辑；
            // 旧档没有这个键时 SyncData 会回填 null，读侧按空列表处理，天然向后兼容（无需升 Merit_Ver）。
            List<string> halls = MeritHallManager.SaveToStrings();
            ds.SyncData(MeritHallManager.SaveKey, ref halls);

            // 荣军院「待搬迁源」（批2 两段式搬迁）：同样走独立键，单元素、远小于 32KB 元素硬限；
            // 旧档读不到这个键 = 没有进行中的搬迁，天然向后兼容。
            List<string> hallMove = MeritHallManager.SaveMoveToStrings();
            ds.SyncData(MeritHallManager.SaveKeyMove, ref hallMove);

            // 附庸家族 / 骑士领（ 新功能）：同样走【独立键】+ 逐条 JSON（每条一个字符串），
            // ⚠️ 逐条而非整表塞一个 JSON —— 原生存档器对**单个字符串**有 32767 字节上限（内部经验记录 §一）。
            // 旧档没有这两个键 ⇒ SyncData 回填 null ⇒ 读侧按空列表处理，天然向后兼容（不动 Merit_Ver）。
            List<string> vassals = VassalClanManager.SaveVassalsToStrings();
            ds.SyncData(VassalClanManager.SaveKeyVassals, ref vassals);

            List<string> knightEstates = VassalClanManager.SaveEstatesToStrings();
            ds.SyncData(VassalClanManager.SaveKeyEstates, ref knightEstates);

            // 信鸽（在途的约见）：独立键 + 逐条 JSON；旧档没有这个键 ⇒ SyncData 回填 null ⇒ 空列表（不动 Merit_Ver）
            List<string> pigeons = MeritPigeonService.SaveToStrings();
            ds.SyncData(MeritPigeonService.SaveKey, ref pigeons);

            // 村庄归附：同样走**独立键 + 逐条 JSON**（原生单个字符串上限 32767 字节）。
            // 旧档没有这个键 ⇒ SyncData 回填 null ⇒ 读侧按空列表处理，天然向后兼容（不动 Merit_Ver）。
            List<string> allegiances = VillageAllegianceManager.SaveToStrings();
            ds.SyncData(VillageAllegianceManager.SaveKey, ref allegiances);

            // 英灵殿名录：内嵌这份是**纯备份**（全局档案才是唯一真源），同样走独立键
            List<string> valhallas = ValhallaManager.SaveToStrings();
            ds.SyncData(ValhallaManager.SaveKey, ref valhallas);
            // 【跟档】"谁被召唤出去了"必须跟档走 —— 名录是跨档通用一份，状态跟着跑会让别的档
            // 出现"英灵已在外面"却找不到对应英雄、永远收不回来
            List<string> valhallaSummon = ValhallaManager.SaveSummonStateToStrings();
            ds.SyncData(ValhallaManager.SaveKeySummon, ref valhallaSummon);
            // 全局档案同步全量（跨存档通用一份；召唤状态会被剔掉，那玩意儿跟档）
            ValhallaManager.SaveArchive();

            // 侍从战团（独立键；旧档缺键安全回填为空）
            List<string> warbands = WarbandManager.SaveToStrings();
            ds.SyncData(WarbandManager.SaveKey, ref warbands);

            // 制式亲兵团：装备池 / 小组 / 方案（独立键；旧档无键 → 空，安全回填）
            List<string> retainerPools = MeritMod.Retainer.RetainerPoolService.SaveToStrings();
            ds.SyncData(MeritMod.Retainer.RetainerPoolService.SaveKey, ref retainerPools);
            List<string> retainerSquads = MeritMod.Retainer.RetainerGroupService.SaveToStrings();
            ds.SyncData(MeritMod.Retainer.RetainerGroupService.SaveKey, ref retainerSquads);
            List<string> retainerSchemes = MeritMod.Retainer.RetainerSchemeService.SaveToStrings();
            ds.SyncData(MeritMod.Retainer.RetainerSchemeService.SaveKey, ref retainerSchemes);
        }

        /// <summary>从游戏存档读取。true=读到内嵌数据；false=该存档无内嵌数据（旧档/新档），
        /// 或新格式载荷校验不通过，两种情况都由调用方回退外部备份文件。</summary>
        private bool LoadFromGameStore(IDataStore ds)
        {
            int ver = 0;
            ds.SyncData("Merit_Ver", ref ver);
            if (ver == 0) return false;

            int iv = 0;
            ds.SyncData("Merit_LastSettlementDay", ref iv); MeritDataManager.LastSettlementDay = iv;
            ds.SyncData("Merit_TotalBattles", ref iv);      MeritDataManager.TotalBattles = iv;
            ds.SyncData("Merit_TotalRecruited", ref iv);    MeritDataManager.TotalRecruited = iv;
            ds.SyncData("Merit_TotalKilled", ref iv);       MeritDataManager.TotalKilled = iv;
            ds.SyncData("Merit_TotalDismissed", ref iv);    MeritDataManager.TotalDismissed = iv;

            bool fzFrozen = false; int fzReason = 0, fzDay = 0, fzTotal = 0;
            Dictionary<string, int> fzFp = new Dictionary<string, int>();
            ds.SyncData("Merit_FreezeIsFrozen", ref fzFrozen);
            ds.SyncData("Merit_FreezeReason", ref fzReason);
            ds.SyncData("Merit_FreezeDay", ref fzDay);
            ds.SyncData("Merit_FreezeTotal", ref fzTotal);
            ds.SyncData("Merit_FreezeFingerprint", ref fzFp);
            TroopFreezeGuard.LoadState(fzFrozen, fzReason, fzDay, fzFp, fzTotal);

            if (ver >= 3)
            {
                // 新格式：整条流分片。任一步不通过都返回 false，由调用方回退外部备份（数据不丢）
                List<string> chunks = null; ds.SyncData("Merit_PayloadChunks", ref chunks);
                string hash = null;         ds.SyncData("Merit_PayloadHash", ref hash);
                int rawLen = 0;             ds.SyncData("Merit_PayloadLength", ref rawLen);

                byte[] payloadBytes = MeritSaveCodec.JoinFromChunks(chunks);
                if (payloadBytes == null || payloadBytes.Length == 0)
                {
                    MeritModSubModule.LogError("内嵌载荷分片解码失败，回退外部存档",
                        new InvalidDataException(string.Format("片数={0}", chunks == null ? 0 : chunks.Count)));
                    return false;
                }
                if (rawLen > 0 && payloadBytes.Length != rawLen)
                {
                    MeritModSubModule.LogError("内嵌载荷长度不符，回退外部存档",
                        new InvalidDataException(string.Format("期望{0} 实际{1}", rawLen, payloadBytes.Length)));
                    return false;
                }
                string actualHash = MeritSaveCodec.ComputeSha1(payloadBytes);
                if (!string.IsNullOrEmpty(hash) && actualHash != hash)
                {
                    MeritModSubModule.LogError("内嵌载荷校验失败(SHA1不匹配)，回退外部存档",
                        new InvalidDataException(string.Format("期望{0} 实际{1}", hash, actualHash)));
                    return false;
                }

                EmbeddedPayload payload = null;
                try { payload = JsonConvert.DeserializeObject<EmbeddedPayload>(MeritSaveCodec.ToText(payloadBytes)); }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("内嵌载荷反序列化异常，回退外部存档", ex);
                    return false;
                }

                MeritDataManager.Batches = (payload != null && payload.Batches != null)
                    ? payload.Batches : new List<TroopBatch>();
                MeritDataManager.Veterans = (payload != null && payload.Veterans != null)
                    ? payload.Veterans : new List<VeteranRecord>();
                SquireManager.LoadFromStrings(payload != null ? payload.Squires : null);
                MeritDebug.Log("存档载荷", string.Format("整条流分片读取：{0}片 / {1}字节 / SHA1校验通过",
                    chunks.Count, payloadBytes.Length));
            }
            else
            {
                // 旧格式（Ver=2）：按类型各一个 List&lt;string&gt;，逐条反序列化、坏条跳过不连累全档
                List<string> veterans = null; ds.SyncData("Merit_Veterans", ref veterans);
                MeritDataManager.Veterans = (veterans ?? new List<string>()).Select(s =>
                {
                    try { return JsonConvert.DeserializeObject<VeteranRecord>(s); }
                    catch { return null; }
                }).Where(x => x != null).ToList();

                List<string> batches = null; ds.SyncData("Merit_Batches", ref batches);
                MeritDataManager.Batches = (batches ?? new List<string>()).Select(s =>
                {
                    try { return JsonConvert.DeserializeObject<TroopBatch>(s); }
                    catch { return null; }
                }).Where(x => x != null).ToList();

                List<string> squires = null; ds.SyncData("Merit_Squires", ref squires);
                SquireManager.LoadFromStrings(squires);
                MeritDebug.Log("存档载荷", string.Format("旧格式(Ver={0})读取：批次{1}个 老兵{2}人",
                    ver, MeritDataManager.Batches.Count, MeritDataManager.Veterans.Count));
            }

            // 荣军院记录（独立键；旧档无此键 → null → 空列表）
            List<string> halls = null;
            ds.SyncData(MeritHallManager.SaveKey, ref halls);
            MeritHallManager.LoadFromStrings(halls);

            // 附庸家族 / 骑士领（独立键；旧档无此键 → null → 空列表，天然向后兼容）
            List<string> vassals = null;
            ds.SyncData(VassalClanManager.SaveKeyVassals, ref vassals);
            VassalClanManager.LoadVassalsFromStrings(vassals);

            List<string> knightEstates = null;
            ds.SyncData(VassalClanManager.SaveKeyEstates, ref knightEstates);
            VassalClanManager.LoadEstatesFromStrings(knightEstates);

            // 信鸽（独立键；旧档无此键 → null → 空列表，天然向后兼容；判定统一在 OnGameLoaded 做）
            List<string> pigeons = null;
            ds.SyncData(MeritPigeonService.SaveKey, ref pigeons);
            MeritPigeonService.LoadFromStrings(pigeons);

            // 村庄归附（独立键；旧档无此键 → null → 空列表，天然向后兼容）
            List<string> allegiances = null;
            ds.SyncData(VillageAllegianceManager.SaveKey, ref allegiances);
            VillageAllegianceManager.LoadFromStrings(allegiances);

            // ⭐ ：**读档体检挪走了** —— 原来在这里直接 ValidateAndHeal()，而 SyncData 是
            //   在**读档过程当中**回调的（一边反序列化一边调）⇒ 那一刻 Clan.All 是否装完**没有保证**：
            //   没装完就会把活着的家族误判成「不存在」⇒ 记录作废 ⇒ 名额空出 ⇒ 当天又长一批新家族
            //   ⇒ 表现成「每次读档名字都不一样」。
            //   ⇒ 现在统一在 OnGameLoaded（对象图已完整）里做：VassalClanManager.AuditAfterLoad()。
            //   ⚠️ 这里**只加载数据、不判定**，别再把判定加回来。

            // 荣军院「待搬迁源」（独立键；旧档无此键 → null → 没有进行中的搬迁）
            List<string> hallMove = null;
            ds.SyncData(MeritHallManager.SaveKeyMove, ref hallMove);
            MeritHallManager.LoadMoveFromStrings(hallMove);

            // 英灵殿名录（独立键；旧档无此键 → null）
            List<string> valhallas = null;
            ds.SyncData(ValhallaManager.SaveKey, ref valhallas);
            // 跟档的召唤状态小表（独立键；旧档无此键 → null → 本档没有英灵在外面）
            List<string> valhallaSummon = null;
            ds.SyncData(ValhallaManager.SaveKeySummon, ref valhallaSummon);
            // 【全局唯一真源】名录只从全局档案读；内嵌那份仅作"首次迁移源 + 手工恢复备份"，**绝不并集**
            ValhallaManager.LoadAll(valhallas, valhallaSummon);

            // 侍从战团（独立键；旧档无此键 → null → 空列表，天然向后兼容）
            List<string> warbands = null;
            ds.SyncData(WarbandManager.SaveKey, ref warbands);
            WarbandManager.LoadFromStrings(warbands);

            // 制式亲兵团：装备池 / 小组 / 方案（独立键；旧档无键 → null → 空列表）
            List<string> retainerPools = null;
            ds.SyncData(MeritMod.Retainer.RetainerPoolService.SaveKey, ref retainerPools);
            MeritMod.Retainer.RetainerPoolService.LoadFromStrings(retainerPools);
            List<string> retainerSquads = null;
            ds.SyncData(MeritMod.Retainer.RetainerGroupService.SaveKey, ref retainerSquads);
            MeritMod.Retainer.RetainerGroupService.LoadFromStrings(retainerSquads);
            List<string> retainerSchemes = null;
            ds.SyncData(MeritMod.Retainer.RetainerSchemeService.SaveKey, ref retainerSchemes);
            MeritMod.Retainer.RetainerSchemeService.LoadFromStrings(retainerSchemes);

            MeritHallManager.SyncDisplayNames();
            if (MeritHallManager.Halls.Count > 0)
                MeritDebug.Log("荣军院", string.Format("读档恢复荣军院 {0} 座", MeritHallManager.Halls.Count));

            MeritDataManager.EnsureDefaults();
            MeritModSubModule.LogInfo(string.Format(
                "内嵌存档加载：批次{0}个，老兵{1}人，上次结算天数={2}",
                MeritDataManager.Batches.Count, MeritDataManager.Veterans.Count, MeritDataManager.LastSettlementDay));
            MeritDebug.DumpState("读档后");
            return true;
        }

        /// 外部文件双写备份（保存时执行，仅备份，不参与主读取）</summary>
        private void BackupToExternalFile()
        {
            try
            {
                var data = new SaveData
                {
                    Batches = MeritDataManager.Batches,
                    Veterans = MeritDataManager.Veterans,
                    LastSettlementDay = MeritDataManager.LastSettlementDay,
                    TotalBattles = MeritDataManager.TotalBattles,
                    TotalRecruited = MeritDataManager.TotalRecruited,
                    TotalKilled = MeritDataManager.TotalKilled,
                    TotalDismissed = MeritDataManager.TotalDismissed
                };
                bool fzFrozen; int fzReason, fzDay, fzTotal; Dictionary<string, int> fzFp;
                TroopFreezeGuard.SaveState(out fzFrozen, out fzReason, out fzDay, out fzFp, out fzTotal);
                data.FreezeIsFrozen = fzFrozen; data.FreezeReason = fzReason;
                data.FreezeDay = fzDay; data.FreezeFingerprint = fzFp; data.FreezeTotal = fzTotal;
                File.WriteAllText(ExternalBackupPath(), JsonConvert.SerializeObject(data, Formatting.None));
                SquireManager.SaveBackup();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("外部备份异常", ex);
            }
        }

        /// 旧档迁移回退：游戏存档内无内嵌数据时，从外部扁平文件读取（只读，旧档不丢）</summary>
        private void LoadFromExternalFile()
        {
            try
            {
                string path = ExternalBackupPath();
                if (!File.Exists(path))
                {
                    MeritModSubModule.LogInfo("无内嵌数据且无外部存档，使用空数据");
                    SquireManager.LoadBackup();
                    MeritPaths.TryRemoveLegacyEmptyDirs();
                    return;
                }
                var data = JsonConvert.DeserializeObject<SaveData>(File.ReadAllText(path));
                if (data != null)
                {
                    MeritDataManager.Batches = data.Batches ?? new List<TroopBatch>();
                    MeritDataManager.Veterans = data.Veterans ?? new List<VeteranRecord>();
                    MeritDataManager.LastSettlementDay = data.LastSettlementDay;
                    MeritDataManager.TotalBattles = data.TotalBattles;
                    MeritDataManager.TotalRecruited = data.TotalRecruited;
                    MeritDataManager.TotalKilled = data.TotalKilled;
                    MeritDataManager.TotalDismissed = data.TotalDismissed;
                    MeritDataManager.EnsureDefaults();
                    TroopFreezeGuard.LoadState(data.FreezeIsFrozen, data.FreezeReason, data.FreezeDay,
                        data.FreezeFingerprint, data.FreezeTotal);
                }
                MeritModSubModule.LogInfo(string.Format(
                    "外部存档迁移加载：批次{0}个，老兵{1}人，上次结算天数={2}",
                    MeritDataManager.Batches.Count, MeritDataManager.Veterans.Count, MeritDataManager.LastSettlementDay));
                MeritDebug.DumpState("读档后");
                SquireManager.LoadBackup();
                // 旧档迁移路径（存档内无内嵌数据）：名录同样只认全局档案。
                // ⚠️ 内嵌路径若已经读过就不再重复读，免得把刚回填的召唤状态冲掉
                if (ValhallaManager.IsEmpty) ValhallaManager.LoadAll(null, null);
                MeritPaths.TryRemoveLegacyEmptyDirs();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("外部存档加载异常", ex);
                MeritDataManager.ClearAll();
            }
        }

        // ─── 事件回调 ───

        private void OnDailyTick()
        {
            try
            {
                // 先把底层挂起的减员落账（任务消耗等），再做每日对账
                RosterChangeTracker.FlushPendingLoss();
                MeritDataManager.OnDailyTick();
                // 每日对账，修正任何遗漏的数据不一致
 // 全量对账从每日降为每 3 天一次（Deep 实测单次 127 ms；读档路径 OnGameLoaded 仍每次跑）
                if (MeritDataManager.GetCurrentDay() % 3 == 0)
                    MeritDataManager.ReconcileOnLoad();
                // 兜底：补激活旧版本遗留的NotSpawned侍从
                SquireManager.EnsureSquiresActive();
                // 每日统一状态一致性自愈（封臣滞留主队/重复英雄/档案生死纠偏）
                MeritStateSelfHealService.RunFullCheck("每日巡检");
                // ⭐ （计划书 T5 绝对忠诚）：把侍从与主家族的关系**每日纠回满值**。
                //    ⚠️ 只放每日 tick：原生事件仍会改关系，但每帧纠没意义（规范 §八 第 3 条）。
                SquireLoyaltyService.DailyTick();
                // 【侍从巡检补员】每个侍从队每天补一次（min(10, 缺口)，按偏好比例，扣侍从金库）
                try { SquireDailyRecruitService.DailyTick(); }
                catch (Exception sdex) { MeritModSubModule.LogError("侍从巡检补员异常", sdex); }
                // 【信鸽】到点的弹确认（不受任何功能开关控制：钱已经付过了，必须给玩家一个交代）
                try { MeritPigeonService.DailyTick(); }
                catch (Exception pgex) { MeritModSubModule.LogError("信鸽每日到点异常", pgex); }
                // ⭐【荣军院功能总开关】关闭时整块跳过（产出/驻军维护/练兵/志愿兵池/状态快照都不跑）
                if (MeritModSettings.HallSystemOn)
                {
                    HallDailyTick();
                }
                else
                {
                    MeritDebug.Log("荣军院", "[荣军院] 功能总开关已关闭，跳过全部每日流程");
                }
                // ⭐【附庸家族功能总开关】关闭时跳过骑士领日结算（家族与骑士领记录照旧保留）
                // ⚠️ 骑士领收入**只能在这里给钱**：别处（家族财务模型/面板刷新）会被 UI 反复调用 ⇒ 重复给
                if (MeritModSettings.VassalSystemOn)
                {
                    VassalEstateDailyService.DailyTick();
                    // ⭐ 【村庄归附】每日分成（户数 × 系数 × 抽成）。
                    //   ⚠️ 与骑士领同一个「凭空口径」，同一纪律：**只能在这里给钱**（别处会被 UI 反复调用 ⇒ 重复给钱）。
                    VillageAllegianceManager.DailyTick();
                try { VillageGarrisonService.DailyTick(); }          // 村庄扩展 V4：普通玩家村的 50 人驻军（ 晚·九）
                catch (Exception vgex) { MeritModSubModule.LogError("村庄驻军每日维护异常", vgex); }
                    // ⭐ （计划书 T6）：AI 领主的侍从附属家族**随天数渐现**（一天最多 1 家、全世界有上限）。
                    //    ⚠️ 与玩家侧完全隔离：登记时 `SuzerainClanId = AI 家族` ⇒ 玩家结算全部走 `PlayerVassals` 过滤。
                    MeritAiVassalService.DailyTick();
                }
                else
                {
                    MeritDebug.Log(VassalClanManager.LogTag, "[附庸] 功能总开关已关闭，跳过骑士领日结算");
                }
                // ⭐ （维护者要）【AI 附属家族现况探针】：这批 AI 家族按规范是「**AI 侧零逻辑**」，
                //   生成之后不成长、不结算、决策全交原生 ⇒ 在我们眼里是**全黑的**（有没有部队、
                //   在打谁、有没有被俘、家族还在不在，一条日志都没有）。
                //   ⚠️ 故意放在 `VassalSystemOn` 开关**外面**：开关只停「新建 + 骑士领日结算」，
                //      已生成的家族仍在世界上跑；关掉开关后它们从所有视野里消失不是"干净"，是"瞎"。
                //   ⚠️ 它自身受 `MeritDebug.MasterEnabled` 门控，且**只在状态变化时**打印（不刷屏）。
                MeritAiVassalProbe.DailyTick();

            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnDailyTick异常", ex);
            }
        }

        /// <summary>
        /// 荣军院功能的**每日流程**（原本内联在 `OnDailyTick`，抽出来是为了让 MCM「荣军院功能总开关」
        /// 能整块跳过 —— 总开关关掉时这些系统一个都不该跑）。
        /// </summary>
        private void HallDailyTick()
        {
            try
            {
                // 兜底：驻留头人的支持者必须是玩家家族（原生每日 tick 会因关系/误点解除而清空）
                MeritHallStationService.EnsureStationedSupporters();
                // 兜底：档案说「还在村里」、人却已被外部路径带回队伍的 ⇒ 就地补做召回收尾
                MeritHallStationService.SweepExternalRecalled();
                // 模块B：荣军院田地的每日产出（进 Settlement.Stash，即荣军院自己的库房）
                MeritHallManager.ProduceDaily();
                // 🎲 赌客岗位：每院每天掷一次赌桌盈亏（结果**按天缓存**，家族财务那边只读缓存）
                MeritTavernRoleService.RollGamblerDaily(MeritDataManager.GetCurrentDay());
                // 当日增益汇总（头人 + 四个岗位），一行永久日志；全零时自己不打
                MeritTavernRoleService.LogDailyBenefits();
                // 模块H：荣军院驻军**不吃粮**（与全 mod 口径一致）—— 每天只把口粮百分比顶满，防原生判饿
                MeritHallGarrisonService.KeepGarrisonFedDaily();
                // 模块H：荣军院驻军的每日军饷（原生不给村庄驻军结算工资，本 mod 从家族金库扣；不够只告警）
                MeritHallGarrisonService.PayWagesDaily();
                // 贵族头人给驻军 / 护民队带练兵（每人每天 500 经验，满了自动升级，档案跟着走）
                MeritHallTroopTraining.DailyTick();
                // ⭐ ：荣军院驻军**本地补员**（每 100 户每天 1 人；不碰头人池）
                GarrisonLocalRecruitService.RecruitDailyForHalls();
                // ⭐ ：**护民队本地补员**（与驻军分开调控；每座院自己一个开关，默认关）
                GarrisonLocalRecruitService.RecruitDailyForEscorts();
                // ⭐ **普通村护民队的自然生长**（维护者定案：护民队与驻军一样「放入 + 自然生长」）
                GarrisonLocalRecruitService.RecruitDailyForPlainEscorts();
                // ⚠️  停用：`MeritHallNobleVolunteerService.DailyTick()`（原「整池换成贵族基础兵」）。
                //    维护者改口径：池子刷新时按原生填「**他兵种树的一级兵**」，之后由头人增益驱动原生逐级升级
                //    ⇒ 不再需要整池改写（那反而会打断原生节奏）。文件保留不删（静默归档），要回滚把本行恢复即可。
                //    口径证据（每日每院一行）：驻留头人 / 贵族数 / 练兵倍率 / 各头人的入口兵。
                MeritTroopTreeService.LogDailySourceSummary();
                // 运行日志：荣军院状态快照（数量/等级/田地/驻留/库房/升级等待）
                MeritHallManager.DumpHallStatus();
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("HallDailyTick异常", ex);
            }
        }

        /// <summary>
        /// ⭐ 战斗**开始**（`MapEvent.Initialize` 末尾派发）—— 拍我方战前伤员快照。
        /// ⚠️ 只处理玩家参战的地图事件：`_preWounded` 说的始终是**玩家主部队** roster 的伤员数，
        ///   全世界 AI 互殴时不该覆盖它。
        /// </summary>
        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
        {
            try
            {
                if (mapEvent == null || !mapEvent.IsPlayerMapEvent) return;
                MeritDataManager.CapturePreBattleWounded("MapEventStarted");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnMapEventStarted异常", ex);
            }
        }

        private void OnPlayerBattleEnd(MapEvent mapEvent)
        {
            try
            {
                MeritDebug.Log("战斗事件", string.Format(
                    "OnPlayerBattleEnd触发, attacker={0}, defender={1}, playerSide={2}",
                    mapEvent != null && mapEvent.AttackerSide != null ? mapEvent.AttackerSide.LeaderParty?.Name?.ToString() ?? "null" : "null",
                    mapEvent != null && mapEvent.DefenderSide != null ? mapEvent.DefenderSide.LeaderParty?.Name?.ToString() ?? "null" : "null",
                    mapEvent != null ? mapEvent.PlayerSide.ToString() : "null"));
                MeritDataManager.ProcessBattleEnd(mapEvent);
                WarbandManager.RecordMapEventBattle(mapEvent);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnPlayerBattleEnd异常", ex);
            }
        }

        /// <summary>
        /// 任意MapEvent结束：玩家未参战的战斗里，家族带队部队（同伴/侍从）独立结算。
        /// 玩家参与的战斗由OnPlayerBattleEnd统一处理（其内部已追加同场家族部队），此处跳过避免重复。
        /// </summary>
        private void OnAnyMapEventEnded(MapEvent mapEvent)
        {
            try
            {
                if (mapEvent == null) return;
                if (mapEvent.IsPlayerMapEvent)
                {
                    // 兜底：玩家主动撤退等场景 PlayerEncounter.ApplyResults 可能延迟/绕过 OnPlayerBattleEnd，
                    // 导致roster已扣减但档案未结算。MapEvent真正移除时再保一次，ProcessBattleEnd内部去重不会双算。
                    MeritDebug.Log("战斗事件", "MapEventEnded玩家战斗兜底结算");
                    MeritDataManager.ProcessBattleEnd(mapEvent);
                    WarbandManager.RecordMapEventBattle(mapEvent);
                    // ⚠️⚠️  修（实测：一场死 5 人，却关掉 10 条档案）：
                    //   战斗中被移除的兵会进 `RosterChangeTracker` 的挂起队列，而它们**已经**由上面的
                    //   `ProcessBattleEnd` → `ProcessDeaths` 按**阵亡**记过账。
                    //   旧代码在**结算之前**就 `FlushPendingLoss()`（按"任务消耗"遣散）⇒ 同一批减员被**算两次**。
                    //   ⇒ 玩家参战的事件：结算完直接**丢弃**队列；非玩家事件仍走冲刷（家属部队/城外事件）。
                    RosterChangeTracker.DiscardPendingLoss();
                    return;
                }
                // 非玩家参战的地图事件：冲刷战斗外事件挂起的减员（战斗结算不覆盖它们）
                RosterChangeTracker.FlushPendingLoss();
                MeritDataManager.ProcessAllClanPartyBattles(mapEvent, false);
                WarbandManager.RecordMapEventBattle(mapEvent);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnAnyMapEventEnded异常", ex);
            }
        }

        /// <summary>部队被销毁：若为玩家家族带队部队，把其位置下残留存活档案就地封存为阵亡（作纪念）</summary>
        /// <summary>存档前快照（纯只读探针）。</summary>
        private void OnBeforeSaveProbe()
        {
            try { VillageGarrisonService.SnapshotPartiesBeforeSave(); }
            catch (Exception ex) { MeritModSubModule.LogError("村庄驻军：存档前快照异常", ex); }
        }

        private void OnMobilePartyDestroyed(MobileParty mobileParty, PartyBase destroyerParty)
        {
            try
            {
                MeritDataManager.SealDestroyedClanParty(mobileParty);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnMobilePartyDestroyed异常", ex);
            }
        }

        // ── 部队变更事件处理 ──

        /// <summary>
        /// 招募士兵（从定居点/名流处）
        /// 只处理玩家招募，使用追踪器缓存来源，面板关闭时统一写入
        /// </summary>
        private void OnTroopRecruited(Hero recruiterHero, Settlement recruitmentSettlement,
            Hero recruitmentSource, CharacterObject troop, int amount)
        {
            try
            {
                if (troop == null || amount <= 0) return;
                if (!MeritDataManager.IsTrackableTroop(troop)) return;

                // 玩家本人招募不依赖本事件（村庄/酒馆/雇佣兵由各自补丁与对账统一处理）
                if (recruiterHero == null || recruiterHero == Hero.MainHero) return;

                // 仅处理玩家家族带队成员（原生同伴/侍从）独立部队的招募，其他领主不跟踪
                if (!MeritDataManager.IsClanLeaderHero(recruiterHero)) return;

                string loc = MeritDataManager.GetClanPartyLocationId(recruiterHero);
                // 【专属募兵队】这笔招募其实进了该侍从名下那支**无队长募兵队** ⇒ 位置要按那支队算
                // （募兵队无队长、位置落 other_party，天生不在家族带队部队的对账口径里）。
                // 否则会记成 clanparty:squire_xxx，与侍从队的实际名册对不上，对账时被误判成遣散。
                MobileParty recvParty = SquireRecruitPartyService.ActiveRecruitDestParty;
                if (recvParty != null) loc = MeritDataManager.GetPartyLocationId(recvParty.Party);
                string leaderName = recruiterHero.Name?.ToString() ?? recruiterHero.StringId;
                string setName = recruitmentSettlement != null
                    ? (recruitmentSettlement.Name?.ToString() ?? recruitmentSettlement.StringId)
                    : null;
                string origin = setName != null
                    ? string.Format("由{0}在{1}招募", leaderName, setName)
                    : string.Format("由{0}沿途招募", leaderName);

                int day = MeritDataManager.GetCurrentDay();
                MeritDataManager.AddTroops(troop.StringId, amount, loc, origin, day, recruitmentSettlement != null ? recruitmentSettlement.StringId : null);
                MeritDebug.Log("带队招募", string.Format("{0} x{1} → {2} 来源「{3}」",
                    troop.StringId, amount, loc, origin));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnTroopRecruited异常", ex);
            }
        }

        /// <summary>
        /// 士兵升级（保留服役天数和来源）
        /// </summary>
        private void OnPlayerUpgradedTroops(CharacterObject fromTroop, CharacterObject toTroop, int number)
        {
            try
            {
                if (fromTroop == null || toTroop == null || number <= 0) return;
                // 部队面板打开期间的升级延迟到点完成时由精确转移统一处理（避免与净差重复/冲突）
                if (PartyScreenSession.IsOpen)
                {
                    MeritDebug.Log("升级事件", string.Format(
                        "面板内升级延迟到关闭统一处理: {0} -> {1} x{2}", fromTroop.StringId, toTroop.StringId, number));
                    return;
                }

                MeritDebug.Log("升级事件", string.Format(
                    "OnPlayerUpgradedTroops触发: {0}({1}) -> {2}({3}) x{4}",
                    fromTroop.Name, fromTroop.StringId, toTroop.Name, toTroop.StringId, number));

                // 批次数据升级 + 老兵晋升记录（OnTroopsUpgraded内部处理，老兵优先）
                MeritDataManager.OnTroopsUpgraded(fromTroop, toTroop, number,
                    MeritDataManager.PlayerPartyLocation);

                MeritModSubModule.LogInfo(string.Format(
                    "事件-升级：{0} -> {1} x{2}", fromTroop.Name, toTroop.Name, number));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnPlayerUpgradedTroops异常", ex);
            }
        }

        /// <summary>
        /// 士兵存入驻军
        /// </summary>
        private void OnTroopGivenToSettlement(Hero giverHero, Settlement recipientSettlement,
            TroopRoster roster)
        {
            try
            {
                // 只处理玩家存入的士兵
                if (giverHero != Hero.MainHero) return;
                if (recipientSettlement == null || roster == null) return;

                string garrisonLoc = recipientSettlement.StringId;

                for (int i = 0; i < roster.Count; i++)
                {
                    var el = roster.GetElementCopyAtIndex(i);
                    if (el.Character != null && MeritDataManager.IsTrackableTroop(el.Character) && el.Number > 0)
                    {
                        // 从玩家部队转移批次到驻军
                        MeritDataManager.TransferBatchesBetweenLocationsPublic(
                            el.Character.StringId, el.Number,
                            MeritDataManager.PlayerPartyLocation, garrisonLoc);
                    }
                }

                MeritModSubModule.LogInfo(string.Format(
                    "事件-存入驻军：{0}，{1}种兵", recipientSettlement.Name, roster.Count));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnTroopGivenToSettlement异常", ex);
            }
        }

        /// <summary>
        /// 俘虏征召
        /// </summary>
        private void OnMainPartyPrisonerRecruited(FlattenedTroopRoster roster)
        {
            try
            {
                if (roster == null) return;

                int day = MeritDataManager.GetCurrentDay();

                // FlattenedTroopRoster每个元素代表单个士兵，按兵种分组计数
                var counts = new Dictionary<string, int>();
                foreach (var el in roster)
                {
                    if (el.Troop != null && MeritDataManager.IsTrackableTroop(el.Troop))
                    {
                        string id = el.Troop.StringId;
                        if (!counts.ContainsKey(id)) counts[id] = 0;
                        counts[id]++;
                    }
                }

                foreach (var kv in counts)
                {
                    SoldierChangeTracker.RecordPrisonerRecruitment(
                        MBObjectManager.Instance.GetObject<CharacterObject>(kv.Key), kv.Value);
                }

                MeritModSubModule.LogInfo(string.Format(
                    "事件-俘虏征召：{0}种兵，共{1}人（已缓存）", counts.Count,
                    counts.Values.Sum()));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnMainPartyPrisonerRecruited异常", ex);
            }
        }

        private void OnSettlementOwnerChanged(Settlement settlement, bool openToClaim,
            Hero newOwner, Hero oldOwner, Hero capturerHero,
            ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail)
        {
            try
            {
                // 附庸领地失守：先清记录（否则敌城还能被「收回领地」免费抢回）
                PruneVassalDomains(settlement, newOwner);

                // 只有当旧维护者是玩家时才清理（玩家失去驻军）
                if (oldOwner == Hero.MainHero ||
                    (oldOwner?.Clan != null && oldOwner.Clan == Clan.PlayerClan))
                {
                    MeritDebug.Log("定居点易主", string.Format(
                        "{0} 从 {1} 易主到 {2}",
                        settlement != null ? settlement.Name.ToString() : "null",
                        oldOwner != null ? oldOwner.Name.ToString() : "null",
                        newOwner != null ? newOwner.Name.ToString() : "null"));
                    MeritDataManager.OnSettlementLost(settlement);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnSettlementOwnerChanged异常", ex);
            }
        }

        /// <summary>领地为城/堡且新归属不是该附庸家族 ⇒ 清 DomainSettlementIds（失败不静默）。</summary>
        private static void PruneVassalDomains(Settlement settlement, Hero newOwner)
        {
            try
            {
                if (settlement == null || !settlement.IsFortification) return;
                string newClanId = newOwner != null && newOwner.Clan != null ? newOwner.Clan.StringId : null;
                List<VassalClanRecord> all = VassalClanManager.Vassals;
                if (all == null) return;
                for (int i = 0; i < all.Count; i++)
                {
                    VassalClanRecord rec = all[i];
                    if (rec == null || !rec.IsActive || rec.DomainSettlementIds == null) continue;
                    if (!rec.DomainSettlementIds.Contains(settlement.StringId)) continue;
                    if (newClanId == rec.ClanId) continue;

                    // 城/堡丢了：先清他家的总督（若原生还没清）
                    VassalGovernorService.ClearIfGovernorFrom(rec, settlement);
                    rec.DomainSettlementIds.Remove(settlement.StringId);
                    MeritDebug.LogPermanent(VassalClanManager.LogTag, string.Format(
                        "★领地失守★ {0} 失去「{1}」（新归属 {2}）⇒ 记录已清；不能再从敌人手里“收回”",
                        rec.ClanNameSnapshot ?? rec.ClanId,
                        settlement.Name != null ? settlement.Name.ToString() : settlement.StringId,
                        newClanId ?? "（无主）"));
                }
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritCampaignBehavior.PruneVassalDomains异常", ex); }
        }

        private void OnTroopsDeserted(MobileParty party, TroopRoster desertedTroops)
        {
            try
            {
                if (desertedTroops == null) return;

                int total = 0;
                for (int i = 0; i < desertedTroops.Count; i++)
                {
                    var element = desertedTroops.GetElementCopyAtIndex(i);
                    if (element.Character != null && MeritDataManager.IsTrackableTroop(element.Character) && element.Number > 0)
                    {
                        string locId = party == MobileParty.MainParty
                            ? MeritDataManager.PlayerPartyLocation
                            : party?.CurrentSettlement?.StringId;
                        if (locId != null)
                        {
                            MeritDataManager.RemoveTroopsFromBatches(
                                element.Character.StringId, element.Number, locId);
                            total += element.Number;
                        }
                    }
                }
                if (total > 0)
                    MeritDebug.Log("士兵逃亡", string.Format("{0}人逃亡 @ {1}", total,
                        party == MobileParty.MainParty ? "player_party" : party?.CurrentSettlement?.StringId ?? "null"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnTroopsDeserted异常", ex);
            }
        }

        /// <summary>
        /// 暗巷占领后玩家留兵驻守：这些兵被原生从主力永久移除，按"任务消耗"遣散档案。
        /// 反编译依据：SandBox 暗巷 OnPartyScreenDoneClicked 先 MainParty.MemberRoster.RemoveTroop，
        /// 再抛 CampaignEvents.AlleyOccupiedByPlayer(alley, leftMemberRoster)。
        /// </summary>
        private void OnAlleyOccupiedByPlayer(Alley alley, TroopRoster leftRoster)
        {
            try
            {
                if (leftRoster == null) return;
                int day = MeritDataManager.GetCurrentDay();
                int total = 0;
                for (int i = 0; i < leftRoster.Count; i++)
                {
                    var el = leftRoster.GetElementCopyAtIndex(i);
                    if (el.Character != null && !el.Character.IsHero
                        && MeritDataManager.IsTrackableTroop(el.Character) && el.Number > 0)
                    {
                        int r = MeritDataManager.RemoveTroopsFromBatches(
                            el.Character.StringId, el.Number,
                            MeritDataManager.PlayerPartyLocation,
                            includeVeterans: true, currentDay: day, dismissReason: "任务消耗");
                        total += r;
                    }
                }
                MeritDebug.Log("暗巷驻守", string.Format(
                    "{0} 留兵驻守，按任务消耗遣散档案 {1} 人",
                    alley != null ? alley.Name.ToString() : "暗巷", total));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnAlleyOccupiedByPlayer异常", ex);
            }
        }

        /// <summary>
        /// 部队人数变化兜底：只看护玩家主力。当实际人数 < 档案跟踪数，且不在
        /// 冻结窗口/部队面板/战斗结算/Mission 中时，把差值按"任务消耗"遣散，
        /// 兜住定居点事件、任务交兵等没有专门事件的静默扣兵路径。
        /// </summary>
        private void OnPartySizeChangedSafe(PartyBase party)
        {
            try
            {
                if (party == null || party != PartyBase.MainParty) return;
                // 这些场景的人数变化由专门逻辑处理，兜底不介入，避免误扣/重复扣
                if (TroopFreezeGuard.IsFrozen) return;
                if (PartyScreenSession.IsOpen) return;
                if (MeritDataManager.CurrentBattle != null) return;
                // 底层 RosterChangeTracker 已挂起减员、正在等待紧邻增员配对升级时，
                // 差值兜底不得在同一调用栈抢先遣散（否则升级会被误判任务消耗）；未配对减员由冲刷点落账
                if (RosterChangeTracker.HasPendingLoss) return;
                // mod 自己的内部名册转换（亲兵编入/解编、晋升腾位、高层加兵）期间，档案身份与名册由业务同一步落账；
                // 中途看一眼差值会把「名册先动、档案后动」误判成任务消耗。
                if (RosterChangeTracker.IsInHighLevelChange) return;
                try { if (TaleWorlds.MountAndBlade.Mission.Current != null) return; }
                catch { /* 非Mission上下文，忽略，继续检测 */ }

                var roster = party.MemberRoster;
                if (roster == null) return;

                // 实际在册数量（TroopRosterElement.Number 已含伤员，受伤不会造成差值，安全）
                var actual = new Dictionary<string, int>();
                for (int i = 0; i < roster.Count; i++)
                {
                    var el = roster.GetElementCopyAtIndex(i);
                    if (el.Character == null || el.Character.IsHero) continue;
                    if (!MeritDataManager.IsTrackableTroop(el.Character)) continue;
                    string id = el.Character.StringId;
                    actual.TryGetValue(id, out int n);
                    actual[id] = n + el.Number;
                }

                // 玩家主力位置下被跟踪的兵种集合
                // ⚠️ 必须排除「TroopId 指向英雄」的档案：上面的实际人数统计会跳过英雄
                //    （el.Character.IsHero → continue），若把英雄当兵种来跟踪，必然"跟踪1/实际0"，
                //    反手把这条档案按"任务消耗"遣散掉。已晋升侍从与召唤英灵的档案 TroopId
                //    就是英雄自己的 StringId，必踩此坑。
                var trackedIds = new HashSet<string>();
                foreach (var v in MeritDataManager.Veterans)
                {
                    string effectiveTroopId = MeritDataManager.GetEffectiveTroopId(v);
                    // 亲兵不归人数兜底管：界面/逃兵保护、战斗结算、正常解编与晋升各有出口，被外部扣掉时由
                    // RetainerService.ReconcileMainPartyRetainerCount 补回；这里绝不能把亲兵档案按「任务消耗」遣散
                    // （放回原兵种的中间态曾出现 tracked=1/actual=0，兜底把正要回原兵种的档案标成了遣散）。
                    if (MeritMod.Retainer.RetainerConstants.IsRetainerTroopId(effectiveTroopId)) continue;
                    if (v.IsAlive && !v.IsPromoted && v.LocationId == MeritDataManager.PlayerPartyLocation
                        && !IsHeroTroopId(effectiveTroopId))
                        trackedIds.Add(effectiveTroopId);
                }
                foreach (var b in MeritDataManager.Batches)
                    if (b.Count > 0 && b.LocationId == MeritDataManager.PlayerPartyLocation
                        && !IsHeroTroopId(b.TroopId))
                        trackedIds.Add(b.TroopId);

                int day = MeritDataManager.GetCurrentDay();
                foreach (string id in trackedIds)
                {
                    int tracked = MeritDataManager.GetAliveTroopCount(id, MeritDataManager.PlayerPartyLocation);
                    actual.TryGetValue(id, out int act);
                    int diff = tracked - act;
                    if (diff <= 0) continue;
                    int removed = MeritDataManager.RemoveTroopsFromBatches(
                        id, diff, MeritDataManager.PlayerPartyLocation,
                        includeVeterans: true, currentDay: day, dismissReason: "任务消耗");
                    MeritDebug.Log("事件扣兵兜底", string.Format(
                        "{0}: 跟踪{1} 实际{2}，按任务消耗遣散{3}人", id, tracked, act, removed));
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnPartySizeChangedSafe异常", ex);
            }
        }

        /// <summary>
        /// 判断某个 TroopId 是否指向英雄（而非普通兵种）。
        /// 用途：人数兜底统计会跳过英雄，把英雄当兵种跟踪必然产生假差值。
        /// </summary>
        private static bool IsHeroTroopId(string troopId)
        {
            if (string.IsNullOrEmpty(troopId)) return false;
            try
            {
                var obj = Game.Current?.ObjectManager?.GetObject<CharacterObject>(troopId);
                if (obj != null) return obj.IsHero;
            }
            catch { }
            try
            {
                var c = CharacterObject.All?.FirstOrDefault(x => x != null && x.StringId == troopId);
                return c != null && c.IsHero;
            }
            catch { }
            return false;
        }

        private void OnNewGame(CampaignGameStarter starter)
        {
            try
            {
                MeritModelChainProbe.ReportModelChains("新战役启动");
                MeritDataManager.ClearAll();
                try { MeritCombatRoleService.ClearRolesNotRetainer(); } catch { }   // 新档也清一次（防止静态残留）
                RosterChangeTracker.ClearSession();
                MeritTavernRoleService.ClearSession();  // 酒馆赌客：换档清掉当天的随机结果缓存
                // SquireManager.Squires 是静态列表，新开战役必须显式清空，
                // 否则上一战役的侍从会残留并在首次保存时被写进新档（跨战役串档）
                SquireManager.Clear();
            ValhallaManager.Clear();     // 同理：英灵名录也是静态列表，新战役必须显式清空，否则会跨战役串档
            // ⚠️ Clear 只清内存、**不动全局档案** —— 英灵是跨存档通用一份，新战役照样继承；
            //    跟档的召唤状态从零开始（新战役不该有任何"英灵已在外面"）
            ValhallaManager.LoadAll(null, null);
            ValhallaSnapshotService.ClearRebuildCache();   // 按配方重建的锻造武器属于上一个战役，必须一起清
            SquirePartyDisbandService.Clear();             // 「解散部队」的待收尾登记也不该跨战役残留

                // ── 其余「静态存档态」的统一清理──
                // 【为什么必须补】「开新档」是在**同一个游戏进程**里做的（主菜单 → 新战役），
                // **静态字段不会自动清**。上面四处只覆盖了士兵档案/侍从/英灵，漏掉的静态列表
                // 会把旧档数据带进新档 —— 实测就是「旧档存档后开新档，新档凭空多出酒馆收入」：
                // `MeritHallManager.Halls`（静态）留着旧档荣军院，而
                // `MeritClanFinanceModel.CalculateClanIncome` 正是照它算酒馆收入的。
                // ⚠️ 这几个类的 `Clear()` 内部都各自 try-catch + 打日志，单个失败不影响其余。
                MeritHallManager.Clear();                        // 荣军院（本次问题根因）
                WarbandManager.ClearForNewGame();
                MeritMod.Retainer.RetainerPoolService.ClearAll();      // 制式亲兵团：装备池/禁用（静态）
                MeritMod.Retainer.RetainerGroupService.ClearAll();     // 制式亲兵团：小组（静态）
                MeritMod.Retainer.RetainerSchemeService.ClearAll();    // 制式亲兵团：方案库（静态）                // 侍从战团（静态列表，键含旧档英雄 id）
                VassalClanManager.Clear();                       // 附庸家族 / 骑士领（静态列表，键含旧档家族/村 id）
                MeritPigeonService.Clear();                      // 信鸽（在途记录，键含旧档英雄 id）
                VillageAllegianceManager.Clear();                // 村庄归附（静态列表，键含旧档村 id）
                VillageAllegianceManager.ClearPendingCaptures();   // 接管"待完成"登记（内存态，跨档必须清）
                VillageDomainManager.Rebuild();                  // 村庄主权判据表（新档必然为空；Arm 保持原状）
                MeritHallLoyaltyService.Clear();                 // 忠诚度修正缓存（键是镇 id，同样会串档）
                SquirePromotionService.ClearPendingThanks();     // 晋升感谢对话队列（静态，键是 Hero）
                MeritClanFinanceModel.ClearLogCache();           // 财务模型日志去重表（静态，键是村 id）
                MeritHideoutManager.Clear();                     // 藏兵洞名册
                SquireRecruitPartyService.Clear();               // 募兵任务表（含 _jobsLoaded 复位）
                MeritHallEscortDispatchBehavior.Clear();         // 护民队外派登记
                MeritHallVillageOutputCopyBehavior.Clear();      // 村庄产出汇总（键含旧档村 id）
                SquirePartyBrain.ClearRuntimeState();            // 侍从AI：以 MobileParty 为 key 的避敌滞回 + 各冷却/节流字典
                MeritAiVassalProbe.ClearRuntimeState();          // AI附属现况探针：每族的"上次签名"（不清则新档第一天不出快照）
                MeritAiVassalProbe.LogReady();                   // 新档也留一条就绪行（此时必然是 0 家，那是正确读数）
                MeritTroopTreeService.Invalidate();              // 兵种树索引（CharacterObject 每次开档都会重建）
                VillageDomainManager.Arm();                      // 村庄主权判据层（新战役也要生效，否则要等读一次档）
                VillageNameplateRefresh.RefreshAll("新游戏");     // ⭐ 号牌同轮对齐（VM 未建则记为待刷）

                // 【世界领主】 需求 1：开局给全世界领主建档（新档领主此时已全部生成）
                try { HeroMeritArchiveService.EnsureWorldLords(); }
                catch (Exception wex) { MeritModSubModule.LogError("开局世界领主建档异常", wex); }

                MeritModSubModule.LogInfo("新游戏，荣誉MOD数据已初始化");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnNewGame异常", ex);
            }
        }

        private void OnGameLoaded(CampaignGameStarter starter)
        {
            try
            {
                MeritModelChainProbe.ReportModelChains("读档");
                // 初始化名字库（导出文化名字JSON + 加载custom.txt）
                NameLibrary.Initialize();

                // 读档清理底层兵变会话，杜绝跨档残留
                RosterChangeTracker.ClearSession();
                MeritTavernRoleService.ClearSession();  // 酒馆赌客：换档清掉当天的随机结果缓存
                // 兵种树索引：CharacterObject 由对象管理器持有、每次读档都会重建 ⇒ 缓存必须作废
                MeritTroopTreeService.Invalidate();
                // 首次加载时扫描玩家部队
                MeritDataManager.ScanPlayerPartyOnFirstLoad();
                // C2：先把旧 merit_retainer 在役亲兵无损迁到四兵种新模板（幂等；对象图已就绪、名册可改），再做全量对账
                try { MeritMod.Retainer.RetainerService.MigrateLegacyRetainersIfNeeded(); }
                catch (Exception rmx) { MeritModSubModule.LogError("读档亲兵旧模板迁移异常", rmx); }

                // 读档后全量对账，修正任何数据不一致
                MeritDataManager.ReconcileOnLoad();
                //  新机制：战斗职位只归亲兵团 ⇒ 读档时收回旧档里侍从/普通士兵/阵亡者的职位
                try { MeritCombatRoleService.ClearRolesNotRetainer(); }
                catch (Exception rce) { MeritModSubModule.LogError("读档清理非亲兵职位异常", rce); }
                // ⭐ ：附庸家族读档体检（**必须在这里**做，不能在 SyncData 里 —— 那时 Clan.All 可能没装完）。
                //   = 老的「家族/村庄不存在 ⇒ 记录作废」+ 新的「逐家人数体检」（领袖是否活着 / 成员几个 / 是否已灭 / 王国是谁）。
                //   为什么查人：原生 KillCharacterAction:137 ⇒ DestroyClanAction.ApplyByClanLeaderDeath
                //   会在领袖死亡时销毁整族（**完全不看有没有王国**），只查「家族在不在」区分不出这一支。
                // ⭐ ：读档**当场**给 AI 附属家族补 Occupation + 重建 clan.Heroes 缓存。
                //   必须在 AuditAfterLoad 之前：原生重建缓存只在 `Hero.PreAfterLoad` 里按 `Occupation == Lord`
                //   过滤一次，读档结束就不会再补 ⇒ 不在这里做，孩子要等下一次读档才能回百科。
                MeritAiVassalService.HealAfterLoad();
                VassalClanManager.AuditAfterLoad();
                MeritStateSelfHealService.RunFullCheck("读档完成");
                WarbandManager.AuditAfterLoad();
                WarbandManager.RefreshNameplateSnapshots();
                // 信鸽：读档体检（目标已经不存在的在途记录 ⇒ 退钱作废；必须在对象图完整后做）
                MeritPigeonService.AuditAfterLoad();
                // 带队总督：读档后补一次（只认始祖本人、只限自己封地）
                VassalGovernorService.ReassertAll();
                VillageAllegianceManager.AuditAfterLoad();
                // ⭐  晚：**村庄主权判据层**在这里才正式生效（V1）。
                //   ⚠️ 必须在读档末尾（`Clan.All` / 记录 / 骑士领都装完）才 Arm：
                //     载入期间原生会 `Town.PreAfterLoad → Clan.OnFortificationAdded → _villagesCache.Add`，
                //     那一刻若判据层已生效，村会被塞进玩家家族缓存而原家族那份不会移除 ⇒ 同一村双份登记。
                //   ⇒ 载入全程 `_armed=false`（补丁放行原生），这里 Arm 后进村/村民队/归属才按我方判定。
                VillageDomainManager.Arm();
                // ⭐  晚·十二：判据层生效之后，**全量重算一次大地图号牌**。
                //   ⚠️ 读档时号牌视图常常还没创建 ⇒ 内部会记「待刷」，等 `SettlementNameplatesVM.Initialize`
                //      的 Postfix 补刷；已经在图上的话当场刷（forceUpdate ⇒ 读档重挂的村庄旗也跟着更新）。
                //   ⛔ 不调 `ChangeOwnerOfSettlementAction` 伪造事件（168 处监听，且对村无效）。
                VillageNameplateRefresh.RefreshAll("读档完成");
                // 村庄扩展 V4：读档后立刻补齐普通玩家村的驻军**部队**（不等过一天）
                // ⚠️ ：这里**必须**走 `DailyTickOnLoad`（只建/撤/裁，不增长不练兵）——
                //   驻军成长改成"每天按头人数量涨"以后，读档再走 `DailyTick` 就是**反复读档刷兵**。
                // ⭐ 关键顺序：先拍「读档瞬间」的部队快照，**再**做每日维护 —— 维护会新建驻军，
                //   顺序反了新旧数字就混在一起，永远说不清"老部队到底在不在"。
                try { VillageGarrisonService.SnapshotPartiesBeforeMaintain(); } catch (Exception vsp) { MeritModSubModule.LogError("村庄驻军读档瞬间快照异常", vsp); }
                try { VillageGarrisonService.DailyTickOnLoad(); } catch (Exception vgex) { MeritModSubModule.LogError("村庄驻军读档维护异常", vgex); }
                // ⭐ ：读档后把「老家是村的自定义部队」全量归类一次（**纯只读诊断**）——
                //   回答维护者报的「读档会新建驻军、以前士兵被丢掉」：孤儿队（兵在、但没人认）会在这一行现形。
                try { VillageGarrisonService.DiagnoseOnLoad(); } catch (Exception vdg) { MeritModSubModule.LogError("村庄驻军读档诊断异常", vdg); }
                // ⭐ ：AI 附属家族探针的**就绪行**（永久级，双写 rgl）。
                //   `DailyTick` 只在战役日推进时才跑，一局全是战斗时它会完全静默
                //   ⇒ 没有这条就分不清「还没过一天」和「探针没编进去 / 被门控吃掉」。
                //   位置必须在 `AuditAfterLoad()` 之后：那时 `Clan.All` 才装完整。
                MeritAiVassalProbe.LogReady();
                // ⭐ ：档案来源体检 —— 现有多少条「途中收编」（维护者报的升级老 bug 的痕迹，用清单直接判案）
                MeritDataManager.AuditFallbackOrigins();
                // 旧档自愈：清掉第一版模块H 在村庄上建的 GarrisonPartyComponent 部队。
                // ⚠️ 那种部队 IsGarrison=true 但村庄没有 Town ⇒ 原生会裸访问 CurrentSettlement.Town
                //    （DefaultMobilePartyFoodConsumptionModel / DefaultCombatXpModel 等），迟早 0xC0000005。
                MeritHallGarrisonService.PurgeLegacyVillageGarrisons();
                // 模块B 深化：读档**立刻**播报产业状态与可选商品清单（只打日志、不发物资），
                // 省得为了看一眼数值还要在游戏里等过一天。
                MeritHallManager.DumpIndustryOnLoad();
                // 旧档自愈：把旧版本遗留、停在NotSpawned的侍从补激活为Active
                SquireManager.EnsureSquiresActive();
                // 旧档自愈：修复0.3.4前同伴被同时挂进家族组+同伴组的双挂
                SquireManager.FixDoubleAttachedCompanions();
                // 旧档自愈：为缺老兵档案的侍从补建真实持久化晋升档案（面板不再只靠临时合成展示）
                SquireManager.EnsureSquireVeteranRecords();
                // 旧档兼容：侍从已达成等阶静默初始化为当前阶（不补历史履历），须在补建档案之后
                MeritDataManager.InitializeAchievedRanksSilently();

                // 【世界领主】 需求 1：读档后给全世界领主补档（幂等；每日巡检也会补）
                try { HeroMeritArchiveService.EnsureWorldLords(); }
                catch (Exception wex) { MeritModSubModule.LogError("读档世界领主建档异常", wex); }

                // 【熟练度镜像】（ 新增，勿回退）：`CharacterObject.DefaultCharacterSkills`
                //   既与**兵种模板共用实例**、又不是可存档字段（读档会被指回模板）⇒
                //   必须**每次读档**把我们英雄的真实熟练度重新镜像一遍，界面里显示的数字才会对。
                try { HeroSkillMirror.SyncAllOurHeroes(); }
                catch (Exception mex) { MeritModSubModule.LogError("读档熟练度镜像异常", mex); }

                // 【英灵名录自检】有坏档案就当场告诉玩家（这类条目召唤出来数值全空）
                try
                {
                    if (ValhallaManager.CorruptNames != null && ValhallaManager.CorruptNames.Count > 0)
                    {
                        InformationManager.DisplayMessage(new InformationMessage(string.Format(
                            "英灵殿有 {0} 份档案数据异常（属性与熟练度全为 0），请用「遣散英灵」删除后重新采集",
                            ValhallaManager.CorruptNames.Count)));
                    }
                }
                catch { }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("OnGameLoaded异常", ex);
            }
        }
    }
}