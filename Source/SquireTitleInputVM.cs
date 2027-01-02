using System;
using TaleWorlds.Library;

namespace MeritMod.UI
{
    /// <summary>
    /// 侍从称呼自由输入面板VM（独立Gauntlet Movie，对话中点"更改你对我的称呼"弹出）
    /// </summary>
    public class SquireTitleInputVM : ViewModel
    {
        private string _inputText = "";
        private string _hintText = "";

        public Action<string> OnConfirm;
        public Action OnCancel;

        [DataSourceProperty]
        public string InputText
        {
            get => _inputText;
            set { if (_inputText != value) { _inputText = value; OnPropertyChanged(nameof(InputText)); } }
        }

        [DataSourceProperty]
        public string HintText
        {
            get => _hintText;
            set { if (_hintText != value) { _hintText = value; OnPropertyChanged(nameof(HintText)); } }
        }

        public void Open(string currentTitle)
        {
            InputText = currentTitle ?? "";
            HintText = "此称呼仅用于该侍从对你的称谓，最多12字";
        }

        public void ExecuteConfirm()
        {
            string t = string.IsNullOrWhiteSpace(InputText) ? null : InputText.Trim();
            if (string.IsNullOrEmpty(t))
            {
                HintText = "称呼不能为空，请重新输入";
                return;
            }
            OnConfirm?.Invoke(t);
        }

        public void ExecuteCancel()
        {
            OnCancel?.Invoke();
        }
    }
}