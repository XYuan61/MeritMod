using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 炮灰批次列表项VM —— 头像 + 兵种名 + 人数 + 服役天数 + 入伍地
    /// </summary>
    public class BatchItemVM : ViewModel
    {
        private string _troopName;
        private string _countText;
        private string _serviceText;
        private string _originText;
        private string _enlistText;

        public TroopBatch Batch { get; }
        public CharacterObject Character { get; }

        private CharacterImageIdentifierVM _portrait;
        [DataSourceProperty]
        public CharacterImageIdentifierVM Portrait
        {
            get => _portrait;
            set { _portrait = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string TroopName
        {
            get => _troopName;
            set { _troopName = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string CountText
        {
            get => _countText;
            set { _countText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string ServiceText
        {
            get => _serviceText;
            set { _serviceText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string EnlistText
        {
            get => _enlistText;
            set { _enlistText = value; OnPropertyChanged(); }
        }

        [DataSourceProperty]
        public string OriginText
        {
            get => _originText;
            set { _originText = value; OnPropertyChanged(); }
        }

        public BatchItemVM(TroopBatch batch, CharacterObject character)
        {
            Batch = batch;
            Character = character;

            Portrait = new CharacterImageIdentifierVM(CharacterCode.CreateFrom(character));
            TroopName = character.Name?.ToString() ?? batch.TroopId;
            CountText = string.Format("人数 {0}", batch.Count);
            ServiceText = string.Format("服役 {0} 天", batch.ServiceDays);
            EnlistText = batch.EnlistDay > 0
                ? string.Format("入队 {0}", MeritDataManager.FormatDay(batch.EnlistDay))
                : "入队 开局";
            OriginText = batch.OriginText ?? "未知";
        }
    }
}
