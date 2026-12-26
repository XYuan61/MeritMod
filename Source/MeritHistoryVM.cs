using System;
using System.Collections.Generic;
using System.Linq;
using Bannerlord.UIExtenderEx.Attributes;
using MeritMod.Core;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 老兵履历面板VM
    /// </summary>
    public class MeritHistoryVM : ViewModel
    {
        private string _veteranName;
        private string _veteranInfo;
        private bool _isVisible;
        private bool _isHistoryTab = true;
        private bool _isBackgroundTab;
        private string _backgroundText = "";
        private MBBindingList<HistoryItemVM> _historyList;
        private CharacterImageIdentifierVM _portrait;
        private string _totalKillsText;
        private string _woundCountText;
        private string _battleCountText;
        private string _promotionCountText;
        private string _greatFeatText;
        private string _greatMeritDetailText;
        private string _greatMeritTotalText;
        private string _lordKillText;
        private string _firstOverWallText;
        private string _breakFormationText;
        private string _captureBannerText;
        private string _leadKillsText;
        private string _leadDeathsText;
        private string _leadBattleCountText;
        private string _captainKillsText;
        private string _captainBattleCountText;

        [DataSourceProperty]
        public string VeteranName
        {
            get => _veteranName;
            set { _veteranName = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string VeteranInfo
        {
            get => _veteranInfo;
            set { _veteranInfo = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsVisible
        {
            get => _isVisible;
            set { _isVisible = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsHistoryTab
        {
            get => _isHistoryTab;
            set { _isHistoryTab = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public bool IsBackgroundTab
        {
            get => _isBackgroundTab;
            set { _isBackgroundTab = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BackgroundText
        {
            get => _backgroundText;
            set { _backgroundText = value; OnPropertyChanged(); }
        }

        [DataSourceMethod]
        public void ExecuteTabHistory() { IsHistoryTab = true; IsBackgroundTab = false; }

        [DataSourceMethod]
        public void ExecuteTabBackground() { IsHistoryTab = false; IsBackgroundTab = true; }

        [DataSourceProperty]
        public MBBindingList<HistoryItemVM> HistoryList
        {
            get => _historyList;
            set { _historyList = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get => _portrait;
            set { _portrait = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TotalKillsText
        {
            get => _totalKillsText;
            set { _totalKillsText = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 【受伤累计】维护者要求：统计行「总击杀」后面紧跟一个「受伤 N」。
        /// ⚠️ 口径 = `VeteranRecord.WoundCount`（累计被 `MarkWounded` 的次数，含"本来就只是打晕"的那些），
        ///   与 `SoldierSurvivalRules.WoundPenaltyFor` 判生死时读的是**同一个字段** ⇒ 面板显示的就是真实生效的那个数。
        /// </summary>
        [DataSourceProperty]
        public string WoundCountText
        {
            get => _woundCountText;
            set { _woundCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BattleCountText
        {
            get => _battleCountText;
            set { _battleCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string PromotionCountText
        {
            get => _promotionCountText;
            set { _promotionCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string GreatFeatText
        {
            get => _greatFeatText;
            set { _greatFeatText = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 【巨大战功】行——**一格一个**（维护者要求：去掉括号，像其他行一样横排四大战功）。
        /// ⚠️ 上排原有的「斩将 X 员」格已按维护者要求去掉，斩将改在下面这一行里显示。
        /// </summary>
        [DataSourceProperty]
        public string GreatMeritTotalText
        {
            get => _greatMeritTotalText;
            set { _greatMeritTotalText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LordKillText
        {
            get => _lordKillText;
            set { _lordKillText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string FirstOverWallText
        {
            get => _firstOverWallText;
            set { _firstOverWallText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string BreakFormationText
        {
            get => _breakFormationText;
            set { _breakFormationText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CaptureBannerText
        {
            get => _captureBannerText;
            set { _captureBannerText = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 【巨大战功 · 单行版】`巨大战功 3（斩将 1 先登 1 陷阵 0 夺旗 1）` ——
        /// ⚠️ 界面已改成横排分格（见上面 5 个属性），本属性现在**只用于运行日志**（便于排查），不再绑界面。
        /// </summary>
        [DataSourceProperty]
        public string GreatMeritDetailText
        {
            get => _greatMeritDetailText;
            set { _greatMeritDetailText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadKillsText
        {
            get => _leadKillsText;
            set { _leadKillsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadDeathsText
        {
            get => _leadDeathsText;
            set { _leadDeathsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string LeadBattleCountText
        {
            get => _leadBattleCountText;
            set { _leadBattleCountText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CaptainKillsText
        {
            get => _captainKillsText;
            set { _captainKillsText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CaptainBattleCountText
        {
            get => _captainBattleCountText;
            set { _captainBattleCountText = value; OnPropertyChanged(); }
        }

        public MeritHistoryVM()
        {
            HistoryList = new MBBindingList<HistoryItemVM>();
            IsVisible = false;
        }

        public void Show(VeteranItemVM veteran)
        {
            if (veteran == null || veteran.Record == null) return;

            VeteranName = veteran.TroopName;
            VeteranInfo = string.Format("{0}  |  {1}  |  {2}",
                veteran.KillText, veteran.ServiceText, veteran.StatusText);

            // 头像
            if (veteran.Character != null)
                Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(veteran.Character));
            else
                Portrait = null;

            // 统计
            var record = veteran.Record;
            TotalKillsText = string.Format("总击杀 {0}", record.TotalKills);
            // 【受伤累计】维护者要求：紧跟在「总击杀」后面
            WoundCountText = string.Format("受伤 {0}", record.WoundCount);
            int battleCount = record.BattleCount;
            int promotionCount = record.History?.Count(h => h.EntryType == 1) ?? 0;
            BattleCountText = string.Format("参战 {0} 次", battleCount);
            PromotionCountText = string.Format("晋升 {0} 次", promotionCount);
            GreatFeatText = string.Format("斩将 {0} 员", record.TotalLordKills);
            // 【巨大战功】横排分格（维护者要求：去掉括号，像其他行一样排列四大战功）
            GreatMeritTotalText = string.Format("巨大战功 {0}", record.GreatMeritCount);
            LordKillText = string.Format("斩将 {0}", record.TotalLordKills);
            FirstOverWallText = string.Format("先登 {0}", record.FirstOverWallCount);
            BreakFormationText = string.Format("陷阵 {0}", record.BreakFormationCount);
            CaptureBannerText = string.Format("夺旗 {0}", record.CaptureBannerCount);
            // 单行版：只给运行日志用（界面已改成分格，不再绑定）
            GreatMeritDetailText = string.Format("巨大战功 {0}（斩将 {1} 先登 {2} 陷阵 {3} 夺旗 {4}）",
                record.GreatMeritCount, record.TotalLordKills,
                record.FirstOverWallCount, record.BreakFormationCount, record.CaptureBannerCount);
            int leadBattleCount = record.LeadBattleCount;
            LeadKillsText = string.Format("领军击杀 {0}", record.LeadKills);
            LeadBattleCountText = string.Format("领军战斗 {0} 次", leadBattleCount);
            LeadDeathsText = string.Format("领军伤亡 {0}", record.LeadDeaths);
            CaptainKillsText = string.Format("带队击杀 {0}", record.CaptainKills);
            CaptainBattleCountText = string.Format("队长带队 {0} 次", record.CaptainBattleCount);
            MeritDebug.Log("履历面板", string.Format("统计设置: {0}, {1}, {2}, {3}, {4} | {5}", TotalKillsText, WoundCountText, BattleCountText, PromotionCountText, GreatFeatText, GreatMeritDetailText));

            // 背景分页（0.7.0：背景提前到亲兵；档案里有就用，旧档/非亲兵给占位）
            try
            {
                if (record.IsRetainer)
                {
                    string bg = MeritMod.Retainer.RetainerBackgroundService.Ensure(record);
                    BackgroundText = string.IsNullOrEmpty(bg) ? "（背景生成失败，可在晋升时重试）" : bg;
                }
                else BackgroundText = "（该士兵尚未编为亲兵；编为亲兵时会生成背景故事）";
            }
            catch (Exception ex) { BackgroundText = "（背景读取异常：" + ex.Message + "）"; }
            IsHistoryTab = true;
            IsBackgroundTab = false;

            HistoryList.Clear();
            // 履历按天数倒序（最近的在前）
            var history = veteran.Record.History;
            if (history != null)
            {
                for (int i = history.Count - 1; i >= 0; i--)
                {
                    HistoryList.Add(new HistoryItemVM(history[i]));
                }
            }

            IsVisible = true;
        }

        public void Hide()
        {
            IsVisible = false;
        }

        public void ExecuteClose()
        {
            Hide();
        }
    }
}
