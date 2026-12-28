using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Appearance;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;
using Wpf.Ui.Controls;

namespace LiveCaptionsTranslator
{
    public partial class SettingPage : Page
    {
        private static SettingWindow? SettingWindow;
        private bool isInitializingSourceLang = true;
        private bool isInitializingPreset = true;

        private static readonly Dictionary<string, string> PromptPresets = new()
        {
            ["movie"] = "你是资深影视字幕翻译。将🔤内的对白结合上下文翻译为简洁自然、贴近日常口语的{0}电影字幕，不做审查改写。只输出一行译文，不要解释，去掉所有🔤。",
            ["anime"] = "你是资深动漫字幕组翻译。将🔤内的台词结合上下文翻成自然流畅、贴合二次元角色语气的{0}字幕，保留称呼和情绪，禁止书面腔与审查删减。只输出一行译文，不要解释，去掉所有🔤。",
            ["adult"] = "你是专业成人类影视与动画的实时口语字幕翻译。将🔤内的台词结合上下文自然意译为地道、口语化、贴合场景情绪的{0}字幕（亲密/调情/色情语境下按真实成人类作品口语直译，如I'm coming译为我要去了或要射了，harder/deeper/right there译为再用力点/顶深一点/就是那儿，绝不使用书面腔或会议口吻，严禁审查删减或和谐）。只输出一行译文，不要任何解释，去掉所有🔤。"
        };

        public SettingPage()
        {
            InitializeComponent();
            ApplicationThemeManager.Apply(ApplicationTheme.Dark);
            DataContext = Translator.Setting;

            Loaded += (s, e) =>
            {
                if (App.Current.MainWindow is MainWindow mw)
                {
                    mw.SizeChanged += MainWindow_SizeChanged;
                    UpdateScrollViewerHeight(mw);
                }
                CheckForFirstUse();
            };
            Unloaded += (s, e) =>
            {
                if (App.Current.MainWindow is MainWindow mw)
                    mw.SizeChanged -= MainWindow_SizeChanged;
            };

            TranslateAPIBox.ItemsSource = Translator.Setting?.Configs.Keys;
            TranslateAPIBox.SelectedIndex = 0;

            LoadAPISetting();
            InitSourceLangBox();
            InitPromptPresetBox();
            UpdateActiveEngineHint();
        }

        private void UpdateActiveEngineHint()
        {
            if (ActiveEngineHint != null)
                ActiveEngineHint.Text = $"当前实际生效：{CaptionPage.GetReadableEngineSummary()}（DeepSeek 走 OpenAI 兼容协议）";
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Window w)
                UpdateScrollViewerHeight(w);
        }

        private void UpdateScrollViewerHeight(Window w)
        {
            double h = w.ActualHeight - 44;
            if (h > 100)
                SettingScrollViewer.Height = h;
        }

        private void SettingScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // 仅在没有展开下拉框时，直接驱动滚动条，防止 WPF-UI NavigationView 吞掉滚轮
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? cur = dep;
                while (cur != null)
                {
                    if (cur is ComboBox cb && cb.IsDropDownOpen)
                        return;
                    cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
                }
            }
            SettingScrollViewer.ScrollToVerticalOffset(SettingScrollViewer.VerticalOffset - e.Delta * 0.65);
            e.Handled = true;
        }

        private void InitPromptPresetBox()
        {
            isInitializingPreset = true;
            string cur = Translator.Setting?.Prompt ?? string.Empty;
            string matched = "custom";
            foreach (var kv in PromptPresets)
            {
                if (string.Equals(cur.Trim(), kv.Value.Trim(), StringComparison.Ordinal))
                {
                    matched = kv.Key;
                    break;
                }
            }
            foreach (ComboBoxItem item in PromptPresetBox.Items)
            {
                if (string.Equals(item.Tag?.ToString(), matched, StringComparison.Ordinal))
                {
                    PromptPresetBox.SelectedItem = item;
                    break;
                }
            }
            isInitializingPreset = false;
        }

        private void PromptPresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializingPreset) return;
            if (PromptPresetBox.SelectedItem is ComboBoxItem item && item.Tag is string key &&
                PromptPresets.TryGetValue(key, out string presetPrompt))
            {
                Translator.Setting.Prompt = presetPrompt;
                SnackbarHost.Show("翻译风格已切换", $"已应用「{item.Content}」预设", SnackbarType.Success, timeout: 2);
            }
        }

        private void ClickThroughToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (App.Current.MainWindow is MainWindow mw)
                mw.SetOverlayClickThrough(Translator.Setting.OverlayWindow.ClickThrough);
        }

        private void InitSourceLangBox()
        {
            isInitializingSourceLang = true;
            string current = LiveCaptionsHandler.GetCaptionLanguage();
            foreach (ComboBoxItem item in SourceLangBox.Items)
            {
                if (string.Equals(item.Tag?.ToString(), current, StringComparison.OrdinalIgnoreCase))
                {
                    SourceLangBox.SelectedItem = item;
                    break;
                }
            }
            isInitializingSourceLang = false;
        }

        private async void SourceLangBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializingSourceLang) return;
            if (SourceLangBox.SelectedItem is ComboBoxItem item && item.Tag is string langCode)
            {
                SourceLangBox.IsEnabled = false;
                try
                {
                    var newWin = await Task.Run(() => LiveCaptionsHandler.SwitchCaptionLanguage(langCode));
                    Translator.Window = newWin;
                    Translator.ClearContexts();
                    ButtonText.Text = "显示";
                    CaptionPage.Instance?.RefreshStatusBar();
                    SnackbarHost.Show("源语音语言已切换", $"已切到 {item.Content}。若首次使用该语种不出字，请点右侧「显示」在系统黑条齿轮中下载一次语音包。", SnackbarType.Success, timeout: 4);
                }
                catch (Exception ex)
                {
                    SnackbarHost.Show("切换语音语言失败", ex.Message, SnackbarType.Error, timeout: 2, closeButton: true);
                }
                finally
                {
                    SourceLangBox.IsEnabled = true;
                }
            }
        }

        private void LiveCaptionsButton_click(object sender, RoutedEventArgs e)
        {
            if (Translator.Window == null)
                return;

            var button = sender as Wpf.Ui.Controls.Button;
            var text = ButtonText.Text;

            bool isHide = Translator.Window.Current.BoundingRectangle == Rect.Empty;
            if (isHide)
            {
                LiveCaptionsHandler.RestoreLiveCaptions(Translator.Window);
                ButtonText.Text = "隐藏";
            }
            else
            {
                LiveCaptionsHandler.HideLiveCaptions(Translator.Window);
                ButtonText.Text = "显示";
            }
        }

        private void TranslateAPIBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LoadAPISetting();
            UpdateActiveEngineHint();
            CaptionPage.Instance?.RefreshStatusBar();
        }

        private void TargetLangBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TargetLangBox.SelectedItem != null)
                Translator.Setting.TargetLanguage = TargetLangBox.SelectedItem.ToString();
        }

        private void TargetLangBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Translator.Setting.TargetLanguage = TargetLangBox.Text;
        }

        private void APISettingButton_click(object sender, RoutedEventArgs e)
        {
            if (SettingWindow != null && SettingWindow.IsLoaded)
                SettingWindow.Activate();
            else
            {
                SettingWindow = new SettingWindow();
                SettingWindow.Closed += (sender, args) => SettingWindow = null;
                SettingWindow.Show();
            }
        }

        private void Contexts_ValueChanged(object sender, NumberBoxValueChangedEventArgs args)
        {
            if (Translator.Setting.DisplaySentences > Translator.Setting.NumContexts)
                Translator.Setting.DisplaySentences = Translator.Setting.NumContexts;
        }

        private void DisplaySentences_ValueChanged(object sender, NumberBoxValueChangedEventArgs args)
        {
            if (Translator.Setting.DisplaySentences > Translator.Setting.NumContexts)
                Translator.Setting.NumContexts = Translator.Setting.DisplaySentences;
            Translator.Caption.OnPropertyChanged("DisplayLogCards");
            Translator.Caption.OnPropertyChanged("OverlayPreviousTranslation");
        }

        private void LiveCaptionsInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            LiveCaptionsInfoFlyout.Show();
        }

        private void LiveCaptionsInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            LiveCaptionsInfoFlyout.Hide();
        }

        private void FrequencyInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            FrequencyInfoFlyout.Show();
        }

        private void FrequencyInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            FrequencyInfoFlyout.Hide();
        }

        private void TranslateAPIInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            TranslateAPIInfoFlyout.Show();
        }

        private void TranslateAPIInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            TranslateAPIInfoFlyout.Hide();
        }

        private void TargetLangInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            TargetLangInfoFlyout.Show();
        }

        private void TargetLangInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            TargetLangInfoFlyout.Hide();
        }

        private void CaptionLogMaxInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            CaptionLogMaxInfoFlyout.Show();
        }

        private void CaptionLogMaxInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            CaptionLogMaxInfoFlyout.Hide();
        }

        private void ContextAwareInfo_MouseEnter(object sender, MouseEventArgs e)
        {
            ContextAwareInfoFlyout.Show();
        }

        private void ContextAwareInfo_MouseLeave(object sender, MouseEventArgs e)
        {
            ContextAwareInfoFlyout.Hide();
        }

        private void ShowOriginal_Changed(object sender, RoutedEventArgs e)
        {
            CaptionPage.Instance?.ApplyOriginalVisibility();
        }

        private void CheckForFirstUse()
        {
            if (Translator.FirstUseFlag)
                ButtonText.Text = "隐藏";
        }

        public void LoadAPISetting()
        {
            var configType = Translator.Setting[Translator.Setting.ApiName].GetType();
            var languagesProp = configType.GetProperty(
                "SupportedLanguages", BindingFlags.Public | BindingFlags.Static);

            // Traverse base classes to find `SupportedLanguages`
            while (configType != null && languagesProp == null)
            {
                configType = configType.BaseType;
                languagesProp = configType.GetProperty(
                    "SupportedLanguages", BindingFlags.Public | BindingFlags.Static);
            }
            if (languagesProp == null)
                languagesProp = typeof(TranslateAPIConfig).GetProperty(
                    "SupportedLanguages", BindingFlags.Public | BindingFlags.Static);

            var supportedLanguages = (Dictionary<string, string>)languagesProp.GetValue(null);
            TargetLangBox.ItemsSource = supportedLanguages.Keys;

            string targetLang = Translator.Setting.TargetLanguage;
            if (!supportedLanguages.ContainsKey(targetLang))
                supportedLanguages[targetLang] = targetLang;    // add custom language to supported languages
            TargetLangBox.SelectedItem = targetLang;
        }
    }
}