using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    public partial class CaptionPage : Page
    {
        public const int CARD_HEIGHT = 110;

        private static CaptionPage instance;
        public static CaptionPage Instance => instance;

        public CaptionPage()
        {
            InitializeComponent();
            DataContext = Translator.Caption;
            instance = this;

            Loaded += (s, e) =>
            {
                ApplyOriginalVisibility();
                RefreshStatusBar();
                UpdateEmptyGuide();
                if (App.Current.MainWindow is MainWindow mw)
                    mw.CaptionLogButton.Visibility = Visibility.Visible;
                Translator.Caption.PropertyChanged += TranslatedChanged;
            };
            Unloaded += (s, e) =>
            {
                if (App.Current.MainWindow is MainWindow mw)
                    mw.CaptionLogButton.Visibility = Visibility.Collapsed;
                Translator.Caption.PropertyChanged -= TranslatedChanged;
            };

            CollapseTranslatedCaption(Translator.Setting.MainWindow.CaptionLogEnabled);
            ApplyOriginalVisibility();
        }

        public static string GetReadableEngineSummary()
        {
            string api = Translator.Setting?.ApiName ?? "OpenAI";
            if (api == "OpenAI" && Translator.Setting["OpenAI"] is OpenAIConfig oc)
            {
                string provider = (oc.ApiUrl ?? "").Contains("deepseek", StringComparison.OrdinalIgnoreCase)
                    ? "DeepSeek"
                    : "OpenAI兼容";
                string model = string.IsNullOrWhiteSpace(oc.ModelName) ? "未填模型" : oc.ModelName;
                return $"{provider} ({model})";
            }
            return api;
        }

        public static string GetReadableSourceLang()
        {
            string code = LiveCaptionsHandler.GetCaptionLanguage();
            return code.ToLowerInvariant() switch
            {
                "en-us" or "en-gb" => "英语",
                "ja-jp" => "日语",
                "ko-kr" => "韩语",
                "zh-cn" or "zh-tw" => "中文",
                _ => code
            };
        }

        public void RefreshStatusBar()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool paused = Translator.LogOnlyFlag;
                string srcLang = GetReadableSourceLang();
                string engine = GetReadableEngineSummary();

                if (StatusDot != null)
                    StatusDot.Background = new SolidColorBrush(paused
                        ? System.Windows.Media.Color.FromRgb(251, 191, 36)
                        : System.Windows.Media.Color.FromRgb(52, 211, 153));

                if (StatusSummaryText != null)
                    StatusSummaryText.Text = $"{(paused ? "已暂停" : "监听中")} · 源语音：{srcLang} · 引擎：{engine}";

                if (EmptyGuideSub != null)
                    EmptyGuideSub.Text = $"当前识别「{srcLang}」→ 简体中文 · 引擎：{engine}（换语种请点左侧齿轮「设置」）";

                if (App.Current.MainWindow is MainWindow mw)
                {
                    if (QuickOverlayBtn != null)
                        QuickOverlayBtn.Content = mw.OverlayWindow != null ? "悬浮窗：已开" : "悬浮窗：已关";
                    if (QuickLockBtn != null)
                        QuickLockBtn.Content = Translator.Setting.OverlayWindow.ClickThrough ? "穿透：已锁" : "穿透：未锁";
                }

                if (QuickPauseBtn != null)
                    QuickPauseBtn.Content = paused ? "继续翻译" : "暂停";
            }), DispatcherPriority.Normal);
        }

        private void UpdateEmptyGuide()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool hasText = !string.IsNullOrWhiteSpace(Translator.Caption?.DisplayTranslatedCaption);
                if (EmptyGuidePanel != null)
                    EmptyGuidePanel.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            }), DispatcherPriority.Normal);
        }

        private void QuickOverlayBtn_Click(object sender, RoutedEventArgs e)
        {
            if (App.Current.MainWindow is MainWindow mw)
            {
                if (mw.OverlayWindow == null) mw.OpenOverlayWindow();
                else mw.CloseOverlayWindow();
                RefreshStatusBar();
            }
        }

        private void QuickLockBtn_Click(object sender, RoutedEventArgs e)
        {
            if (App.Current.MainWindow is MainWindow mw)
            {
                if (mw.OverlayWindow == null) mw.OpenOverlayWindow();
                mw.SetOverlayClickThrough(!Translator.Setting.OverlayWindow.ClickThrough);
                RefreshStatusBar();
            }
        }

        private void QuickPauseBtn_Click(object sender, RoutedEventArgs e)
        {
            if (App.Current.MainWindow is MainWindow mw)
            {
                mw.TogglePauseTranslation();
                RefreshStatusBar();
            }
        }

        public void ApplyOriginalVisibility()
        {
            if (OriginalCaptionCard != null)
            {
                OriginalCaptionCard.Visibility = Translator.Setting.MainWindow.ShowOriginalCaption
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private async void TextBlock_MouseLeftButtonDown(object sender, RoutedEventArgs e)
        {
            if (sender is TextBlock textBlock && !string.IsNullOrWhiteSpace(textBlock.Text))
            {
                try
                {
                    Clipboard.SetText(textBlock.Text);
                    SnackbarHost.Show("已复制", textBlock.Text, SnackbarType.Info, 100);
                }
                catch
                {
                    SnackbarHost.Show("复制失败", string.Empty, SnackbarType.Error, 100);
                }
                await Task.Delay(500);
            }
        }

        private void TranslatedChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Translator.Caption.DisplayTranslatedCaption))
            {
                UpdateEmptyGuide();
                if (Encoding.UTF8.GetByteCount(Translator.Caption.DisplayTranslatedCaption) >= TextUtil.LONG_THRESHOLD)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        this.TranslatedCaption.FontSize = 18;
                    }), DispatcherPriority.Background);
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        this.TranslatedCaption.FontSize = 22;
                    }), DispatcherPriority.Background);
                }
            }
        }

        public void CollapseTranslatedCaption(bool isCollapsed)
        {
            var converter = new GridLengthConverter();

            if (isCollapsed)
            {
                TranslatedCaption_Row.Height = (GridLength)converter.ConvertFromString("Auto");
                LogCards.Visibility = Visibility.Visible;
            }
            else
            {
                TranslatedCaption_Row.Height = (GridLength)converter.ConvertFromString("*");
                LogCards.Visibility = Visibility.Collapsed;
            }
        }

        public void AutoHeight()
        {
            // 保持用户当前窗口大小不变，切换页面不再乱跳高度
        }
    }
}
