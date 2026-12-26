using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 士兵变更追踪器
    /// 缓存部队面板期间的士兵增减操作，在点击"完成"后统一写入
    /// 同时捕获招募来源（定居点名），避免对账时丢失来源信息
    /// </summary>
    public static class SoldierChangeTracker
    {
        /// <summary>待处理的招募记录（兵种ID, 数量, 来源文本, 入队天数）</summary>
        private static readonly List<PendingRecruitment> PendingRecruitments = new List<PendingRecruitment>();

        /// <summary>是否正在部队面板中（招募/转移操作期间）</summary>
        public static bool IsInPartyScreen { get; private set; }

        /// <summary>当前面板中的定居点（用于招募来源）</summary>
        public static string CurrentSettlementName { get; private set; }

        /// <summary>招募弹窗中缓存的定居点名称（RefreshScreen时设置，关闭时清除）</summary>
        public static string RecruitmentSettlementName { get; private set; }

        /// <summary>当前对账是否为酒馆雇佣兵招募（决定来源文本格式）</summary>
        public static bool IsMercenaryRecruitment { get; private set; }

        /// <summary>最近一场战斗的敌方名称（用于解救俘虏来源）</summary>
        public static string LastBattleEnemyName { get; private set; }

        /// <summary>最近一场战斗的游戏天数（用于判断是否为战后解救）</summary>
        public static int LastBattleDay { get; private set; } = -1;

        /// <summary>设置战斗敌方名称缓存</summary>
        public static void SetBattleEnemy(string enemyName, int battleDay)
        {
            LastBattleEnemyName = enemyName;
            LastBattleDay = battleDay;
        }

        /// <summary>清除战斗敌方名称缓存</summary>
        public static void ClearBattleEnemy()
        {
            LastBattleEnemyName = null;
            LastBattleDay = -1;
        }

        /// <summary>设置招募定居点缓存</summary>
        public static void SetRecruitmentSettlement(string name)
        {
            RecruitmentSettlementName = name;
        }

        /// <summary>清除招募定居点缓存</summary>
        public static void ClearRecruitmentSettlement()
        {
            RecruitmentSettlementName = null;
        }

        /// <summary>标记当前为酒馆雇佣兵招募</summary>
        public static void SetMercenaryRecruitment()
        {
            IsMercenaryRecruitment = true;
        }

        /// <summary>清除雇佣兵招募标记</summary>
        public static void ClearMercenaryRecruitment()
        {
            IsMercenaryRecruitment = false;
        }

        /// <summary>获取招募来源文本（优先用缓存，兜底用"招募"）</summary>
        public static string GetRecruitmentOrigin()
        {
            return RecruitmentSettlementName != null
                ? string.Format("在{0}招募", RecruitmentSettlementName)
                : "招募";
        }

        // ─── 面板生命周期 ───

        /// <summary>部队面板打开时调用</summary>
        public static void OnPartyScreenOpened()
        {
            IsInPartyScreen = true;
            PendingRecruitments.Clear();
            UpdateCurrentSettlement();
            MeritDebug.Log("追踪器", string.Format("面板打开, 当前定居点={0}", CurrentSettlementName ?? "null"));
        }

        public static void OnPartyScreenClosed(bool fromCancel)
        {
            IsInPartyScreen = false;
            MeritDebug.Log("追踪器", string.Format("面板关闭, fromCancel={0}, 待处理招募={1}条",
                fromCancel, PendingRecruitments.Count));

            // 无论完成还是取消，都不在此应用缓存：
            // 面板内的俘虏征召/招募已由精确转移( DonePrisonerRecruits + 净差 )统一建档，
            // 再ApplyPendingRecruitments会重复建一份。面板外招募(酒馆等)走各自即时通道，不经过这里。
            PendingRecruitments.Clear();
        }

        private static void UpdateCurrentSettlement()
        {
            try
            {
                var settlement = MobileParty.MainParty?.CurrentSettlement;
                CurrentSettlementName = settlement != null
                    ? (settlement.Name?.ToString() ?? settlement.StringId)
                    : null;
            }
            catch
            {
                CurrentSettlementName = null;
            }
        }

        // ─── 招募记录 ───

        /// <summary>
        /// 记录一次招募（从定居点志愿者/名流）
        /// </summary>
        public static void RecordVolunteerRecruitment(CharacterObject troop, int count, Settlement settlement, Hero recruiter)
        {
            if (troop == null || !MeritDataManager.IsTrackableTroop(troop) || count <= 0) return;
            // 只记录玩家招募
            if (recruiter != Hero.MainHero) return;

            string origin = settlement != null
                ? string.Format("在{0}招募", settlement.Name?.ToString() ?? settlement.StringId)
                : (CurrentSettlementName != null ? string.Format("在{0}招募", CurrentSettlementName) : "招募");

            AddPendingRecruitment(troop.StringId, count, origin);
        }

        /// <summary>
        /// 记录一次酒馆雇佣兵招募
        /// </summary>
        public static void RecordMercenaryRecruitment(CharacterObject troop, int count, Settlement settlement)
        {
            if (troop == null || !MeritDataManager.IsTrackableTroop(troop) || count <= 0) return;

            string origin = settlement != null
                ? string.Format("在{0}酒馆招募", settlement.Name?.ToString() ?? settlement.StringId)
                : (CurrentSettlementName != null ? string.Format("在{0}酒馆招募", CurrentSettlementName) : "酒馆招募");

            AddPendingRecruitment(troop.StringId, count, origin);
        }

        /// <summary>
        /// 记录一次俘虏征召
        /// </summary>
        public static void RecordPrisonerRecruitment(CharacterObject troop, int count)
        {
            if (troop == null || !MeritDataManager.IsTrackableTroop(troop) || count <= 0) return;

            string origin = "从俘虏中招募";
            AddPendingRecruitment(troop.StringId, count, origin);
        }

        private static void AddPendingRecruitment(string troopId, int count, string origin)
        {
            int day = MeritDataManager.GetCurrentDay();
            PendingRecruitments.Add(new PendingRecruitment(troopId, count, origin, day));
            MeritModSubModule.LogInfo(string.Format("  缓存招募：{0} x{1}，来源：{2}", troopId, count, origin));
        }

        /// <summary>
        /// 应用所有待处理的招募记录到数据层
        /// 在对账之后调用，确保来源文本正确
        /// </summary>
        public static void ApplyPendingRecruitments()
        {
            if (PendingRecruitments.Count == 0) return;

            MeritModSubModule.LogInfo(string.Format("应用缓存招募：{0}条", PendingRecruitments.Count));

            foreach (var rec in PendingRecruitments)
            {
                // 对账已经创建了批次（可能来源不对），这里用正确来源修正
                MeritDataManager.ApplyRecruitmentWithOrigin(
                    rec.TroopId, rec.Count, rec.Origin, rec.EnlistDay);
            }

            PendingRecruitments.Clear();
        }

        /// <summary>清空所有缓存</summary>
        public static void Clear()
        {
            PendingRecruitments.Clear();
            IsInPartyScreen = false;
            CurrentSettlementName = null;
            RecruitmentSettlementName = null;
            IsMercenaryRecruitment = false;
        }

        private class PendingRecruitment
        {
            public string TroopId { get; }
            public int Count { get; }
            public string Origin { get; }
            public int EnlistDay { get; }

            public PendingRecruitment(string troopId, int count, string origin, int enlistDay)
            {
                TroopId = troopId;
                Count = count;
                Origin = origin;
                EnlistDay = enlistDay;
            }
        }
    }
}
