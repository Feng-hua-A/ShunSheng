using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;
using LiveCaptionsTranslator.Utils;
using ColorEnum = LiveCaptionsTranslator.Utils.Color;
using MediaColor = System.Windows.Media.Color;

namespace LiveCaptionsTranslator
{
    public partial class MainWindow : Window
    {
        public OverlayWindow? OverlayWindow { get; set; } = null;

        private static readonly Dictionary<string, string> PromptPresets = new()
        {
            ["movie"] = "你是资深影视字幕翻译。将🔤内的对白结合上下文翻译为简洁自然、贴近日常口语的{0}电影字幕，不做审查改写。只输出一行译文，不要解释，去掉所有🔤。",
            ["anime"] = "你是资深动漫字幕组翻译。将🔤内的台词结合上下文翻成自然流畅、贴合二次元角色语气的{0}字幕，保留称呼和情绪，禁止书面腔与审查删减。只输出一行译文，不要解释，去掉所有🔤。",
            ["adult"] = "你是专业成人类影视与动画的实时口语字幕翻译。将🔤内的台词结合上下文自然意译为地道、口语化、贴合场景情绪的{0}字幕（亲密/调情/色情语境下按真实成人类作品口语直译，如I'm coming译为我要去了或要射了，harder/deeper/right there译为再用力点/顶深一点/就是那儿，绝不使用书面腔或会议口吻，严禁审查删减或和谐）。只输出一行译文，不要任何解释，去掉所有🔤。"
        };

        private static readonly Dictionary<string, string> PresetDescriptions = new()
        {
            ["movie"] = "自然简洁的日常影视口语字幕，适合美剧、电影、纪录片与访谈",
            ["anime"] = "贴合二次元角色语气与称呼习惯，适合动漫、日配游戏与轻小说改编",
            ["adult"] = "按真实成人类作品语境直译口语情绪，不书面腔、不审查删减",
            ["custom"] = "当前使用自定义提示词，可在顶部「引擎设置」页随时编辑"
        };

        private static readonly (ColorEnum EnumVal, string Hex, string Name)[] FontColorOptions =
        {
            (ColorEnum.White, "#FFFFFF", "纯白"),
            (ColorEnum.Yellow, "#FDE047", "暖黄"),
            (ColorEnum.Aqua, "#67E8F9", "浅青"),
            (ColorEnum.LimeGreen, "#4ADE80", "翠绿"),
            (ColorEnum.DeepPink, "#F472B6", "亮粉"),
            (ColorEnum.Blue, "#60A5FA", "天蓝")
        };

        private static readonly (ColorEnum EnumVal, string Hex, string Name)[] BgColorOptions =
        {
            (ColorEnum.Black, "#000000", "纯黑"),
            (ColorEnum.Blue, "#1E3A8A", "深蓝"),
            (ColorEnum.White, "#FFFFFF", "纯白")
        };

        private static readonly MediaColor[] SpeakerConsoleDarkColors =
        {
            MediaColor.FromRgb(248, 250, 252), // A: 亮白
            MediaColor.FromRgb(253, 224, 71),  // B: 暖黄
            MediaColor.FromRgb(110, 231, 183), // C: 薄荷绿
            MediaColor.FromRgb(249, 168, 212), // D: 柔粉
        };

        private static readonly MediaColor[] SpeakerConsoleLightColors =
        {
            MediaColor.FromRgb(15, 23, 42),    // A: 深炭
            MediaColor.FromRgb(180, 83, 9),    // B: 琥珀棕
            MediaColor.FromRgb(4, 120, 87),    // C: 翡翠绿
            MediaColor.FromRgb(190, 24, 93),   // D: 莓红
        };

        private readonly DispatcherTimer toastTimer = new();
        private bool isInitializing = true;
        private bool isApiKeyMasked = false;
        private bool isDownloadingModel = false;
        private bool isDownloadingGpuPack = false;
        private CancellationTokenSource? activeDownloadCts;
        private bool isGeneratingPreset = false;
        private bool? previewCanvasLightOverride = null; // null=跟随主题, true=亮底, false=暗底
        private string rawApiKeyCache = string.Empty;
        private SettingWindow? legacySettingWindow;
        private TrayIconHelper? trayIcon;
        private TrayMenuWindow? trayMenuWindow;
        private bool isForceExit = false;

        private int historyPage = 1;
        private int historyMaxPage = 1;
        private string historySearch = string.Empty;

        public MainWindow()
        {
            InitializeComponent();
            // 启动前即根据系统/用户配置应用主题与中英双语，杜绝首帧闪白或闪语种
            I18n.ApplyLanguage(Translator.Setting?.MainWindow?.UiLanguage ?? "Auto");
            ThemeManager.ApplyTheme(Translator.Setting?.MainWindow?.ThemeMode ?? "System");

            toastTimer.Tick += (s, e) =>
            {
                toastTimer.Stop();
                ToastBanner.Visibility = Visibility.Collapsed;
            };

            RestoreWindowBoundsSafe();

            Loaded += async (s, e) =>
            {
                ThemeManager.ApplyTheme(Translator.Setting.MainWindow.ThemeMode, this);
                SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

                BuildColorPalettes();
                SyncAllControlsFromSetting();
                Translator.Caption.PropertyChanged += Caption_PropertyChanged;
                Translator.TranslationLogged += OnTranslationLogged;
                Translator.AsrStateChanged += RefreshHeaderAndConsoleButtons;
                ApiUsageTracker.UsageChanged += OnApiUsageChanged;
                ApiUsageTracker.BudgetExceeded += OnApiBudgetExceeded;

                if (Translator.Setting.MainWindow.AutoOpenOverlay && OverlayWindow == null)
                    OpenOverlayWindow();

                InitTrayIcon();
                ApplyUiLanguageVisuals();
                RefreshGpuAccelerationPanel();
                RefreshApiUsageDisplay(ApiUsageTracker.GetSnapshot());
                RefreshLiveMonitor();
                StartOrStopPulseAnimation();

                // 布局完成后对齐导航滑动药丸
                Dispatcher.BeginInvoke(new Action(() => AnimateNavIndicator(GetActiveNavTab(), instant: true)), DispatcherPriority.Loaded);
                await LoadHistoryAsync();
            };

            Closed += (s, e) =>
            {
                SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
                Translator.Caption.PropertyChanged -= Caption_PropertyChanged;
                Translator.TranslationLogged -= OnTranslationLogged;
                Translator.AsrStateChanged -= RefreshHeaderAndConsoleButtons;
                ApiUsageTracker.UsageChanged -= OnApiUsageChanged;
                ApiUsageTracker.BudgetExceeded -= OnApiBudgetExceeded;
                trayIcon?.Dispose();
                trayIcon = null;
                try { trayMenuWindow?.Close(); } catch { }
                trayMenuWindow = null;
                OverlayWindow?.Close();
            };
        }

        private void InitTrayIcon()
        {
            if (trayIcon != null) return;
            try
            {
                trayMenuWindow = new TrayMenuWindow();
                trayMenuWindow.ShowMainRequested += RestoreFromTray;
                trayMenuWindow.ToggleOverlayRequested += () =>
                {
                    if (OverlayWindow == null) OpenOverlayWindow();
                    else CloseOverlayWindow();
                };
                trayMenuWindow.ToggleClickThroughRequested += () =>
                {
                    if (OverlayWindow == null) OpenOverlayWindow();
                    SetOverlayClickThrough(!Translator.Setting.OverlayWindow.ClickThrough);
                };
                trayMenuWindow.TogglePauseRequested += TogglePauseTranslation;
                trayMenuWindow.ExitRequested += ExitApplicationCompletely;

                trayIcon = new TrayIconHelper();
                trayIcon.ShowRequested += () => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                trayIcon.ContextMenuRequested += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    trayMenuWindow?.ShowAtCursor(
                        overlayOpen: OverlayWindow != null,
                        clickThrough: Translator.Setting.OverlayWindow.ClickThrough,
                        paused: Translator.LogOnlyFlag);
                }));
            }
            catch
            {
                trayIcon = null;
            }
        }

        public void HideToTray()
        {
            Hide();
            trayIcon?.ShowMinimizedBalloonOnce();
        }

        public void RestoreFromTray()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Focus();
        }

        public void ExitApplicationCompletely()
        {
            isForceExit = true;
            trayIcon?.Dispose();
            trayIcon = null;
            try { trayMenuWindow?.Close(); } catch { }
            trayMenuWindow = null;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!isForceExit && Translator.Setting?.MainWindow?.MinimizeToTrayOnClose == true && trayIcon != null)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnClosing(e);
        }

        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General &&
                string.Equals(Translator.Setting.MainWindow.ThemeMode, "System", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ThemeManager.ApplyTheme("System", this);
                    RefreshHeaderAndConsoleButtons();
                    RefreshPaletteSelection();
                    RefreshLiveMonitor();
                    ApplyPreviewCanvasTheme();
                }));
            }
        }

        private void RestoreWindowBoundsSafe()
        {
            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            var bound = WindowHandler.LoadState(this, Translator.Setting);

            if (bound.IsEmpty || bound.Width < 760 || bound.Height < 460 ||
                bound.Left < -100 || bound.Left > sw - 120 || bound.Top < -40 || bound.Top > sh - 120)
            {
                double w = 840;
                double h = 565;
                WindowHandler.RestoreState(this, new Rect((sw - w) / 2, Math.Max(40, (sh - h) / 2), w, h));
            }
            else
            {
                WindowHandler.RestoreState(this, bound);
            }

            Topmost = Translator.Setting.MainWindow.Topmost;
        }

        #region 高级交互微动效（Spotlight 微光卡片 + 弹簧滑块导航 + 切页淡入 + 脉冲灯）

        private void SpotlightCard_MouseMove(object sender, MouseEventArgs e)
        {
            if (sender is not Border card || card.ActualWidth <= 1 || card.ActualHeight <= 1) return;
            Point pos = e.GetPosition(card);
            double relX = Math.Clamp(pos.X / card.ActualWidth, 0, 1);
            double relY = Math.Clamp(pos.Y / card.ActualHeight, 0, 1);

            bool light = ThemeManager.IsCurrentLight;
            MediaColor baseColor = light ? MediaColor.FromRgb(255, 255, 255) : MediaColor.FromRgb(21, 27, 38);
            MediaColor glowColor = light
                ? MediaColor.FromRgb(239, 245, 255)   // 亮色下极柔和天青微光
                : MediaColor.FromRgb(30, 41, 61);     // 暗色下极柔和冰蓝微光

            var brush = new RadialGradientBrush
            {
                Center = new Point(relX, relY),
                GradientOrigin = new Point(relX, relY),
                RadiusX = 0.55,
                RadiusY = 0.85
            };
            brush.GradientStops.Add(new GradientStop(glowColor, 0.0));
            brush.GradientStops.Add(new GradientStop(baseColor, 1.0));
            card.Background = brush;
        }

        private void SpotlightCard_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is Border card)
            {
                // 恢复动态主题绑定，保证切主题时自动变色
                card.SetResourceReference(Border.BackgroundProperty, "BgCardBrush");
            }
        }

        private void AnimateNavIndicator(RadioButton targetTab, bool instant = false)
        {
            if (NavActiveIndicator == null || NavTrackGrid == null || targetTab == null || targetTab.ActualWidth <= 0)
                return;

            try
            {
                Point pt = targetTab.TransformToAncestor(NavTrackGrid).Transform(new Point(0, 0));
                double targetX = pt.X;
                double targetW = targetTab.ActualWidth;

                if (instant)
                {
                    NavIndicatorTx.BeginAnimation(TranslateTransform.XProperty, null);
                    NavActiveIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                    NavIndicatorTx.X = targetX;
                    NavActiveIndicator.Width = targetW;
                    return;
                }

                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(220);

                NavIndicatorTx.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation { To = targetX, Duration = dur, EasingFunction = ease });
                NavActiveIndicator.BeginAnimation(FrameworkElement.WidthProperty,
                    new DoubleAnimation { To = targetW, Duration = dur, EasingFunction = ease });
            }
            catch { }
        }

        private void AnimateViewEnter(UIElement view)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(185);
            view.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = ease });

            if (view.RenderTransform is TranslateTransform tx)
            {
                tx.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation { From = 10.0, To = 0.0, Duration = dur, EasingFunction = ease });
            }
        }

        private void StartOrStopPulseAnimation()
        {
            if (Resources["PulseRingStoryboard"] is Storyboard sb)
            {
                if (Translator.LogOnlyFlag)
                {
                    sb.Stop(this);
                    HeaderPulseRing.Opacity = 0;
                }
                else
                {
                    sb.Begin(this, true);
                }
            }
        }

        #endregion

        #region 顶部导航、主题切换与窗口控制

        private RadioButton GetActiveNavTab()
        {
            if (NavAppearance?.IsChecked == true) return NavAppearance;
            if (NavEngine?.IsChecked == true) return NavEngine;
            if (NavHistory?.IsChecked == true) return NavHistory;
            return NavConsole;
        }

        private void LangToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            string next = I18n.IsEnglish ? "zh" : "en";
            Translator.Setting.MainWindow.UiLanguage = next;
            I18n.ApplyLanguage(next);
            ApplyUiLanguageVisuals();
            ShowToast(I18n.T("已切换为简体中文界面", "Switched UI language to English"), SnackbarType.Info, 2);
        }

        private void ApplyUiLanguageVisuals()
        {
            Title = I18n.T("瞬声同译 · ShunSheng", "ShunSheng · Real-Time Subtitle Translator");
            I18n.LocalizeVisualTree(this);

            if (LangToggleBtn != null)
            {
                LangToggleBtn.Content = I18n.IsEnglish ? "中" : "EN";
                LangToggleBtn.ToolTip = I18n.T(
                    "切换界面语言为 English（默认自动跟随系统语言）",
                    "Switch UI language to Simplified Chinese (Auto-detected by OS)");
            }

            RefreshAudioAppList(keepCurrentSelection: true);
            RebuildPresetButtons(Translator.Setting.Prompt);
            BuildModelLibraryCards();
            RefreshGpuAccelerationPanel();
            RefreshApiUsageDisplay(ApiUsageTracker.GetSnapshot());
            RefreshHeaderAndConsoleButtons();
            RefreshHistoryRecordingBar();
            UpdatePreviewBox();
            OverlayWindow?.RefreshAllVisualStyles();

            Dispatcher.BeginInvoke(new Action(() => AnimateNavIndicator(GetActiveNavTab(), instant: true)), DispatcherPriority.Loaded);
        }

        private void ThemeToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            string cur = Translator.Setting.MainWindow.ThemeMode ?? "System";
            string next = cur.ToLowerInvariant() switch
            {
                "system" => "Dark",
                "dark" => "Light",
                _ => "System"
            };
            Translator.Setting.MainWindow.ThemeMode = next;
            ThemeManager.ApplyTheme(next, this);
            RefreshHeaderAndConsoleButtons();
            RefreshPaletteSelection();
            RefreshLiveMonitor();
            ApplyPreviewCanvasTheme();

            string hint = next switch
            {
                "Dark" => "已切换为「深色影院主题」",
                "Light" => "已切换为「浅色冷瓷主题」",
                _ => $"已切换为「跟随系统」（当前系统为{(ThemeManager.IsSystemLightTheme() ? "浅色" : "深色")}）"
            };
            ShowToast(hint, SnackbarType.Info, 2);
        }

        private void NavTab_Checked(object sender, RoutedEventArgs e)
        {
            if (ViewConsole == null) return;

            UIElement activeView = ViewConsole;
            RadioButton activeTab = NavConsole;

            if (NavAppearance.IsChecked == true) { activeView = ViewAppearance; activeTab = NavAppearance; }
            else if (NavEngine.IsChecked == true) { activeView = ViewEngine; activeTab = NavEngine; }
            else if (NavHistory.IsChecked == true) { activeView = ViewHistory; activeTab = NavHistory; }

            ViewConsole.Visibility = activeView == ViewConsole ? Visibility.Visible : Visibility.Collapsed;
            ViewAppearance.Visibility = activeView == ViewAppearance ? Visibility.Visible : Visibility.Collapsed;
            ViewEngine.Visibility = activeView == ViewEngine ? Visibility.Visible : Visibility.Collapsed;
            ViewHistory.Visibility = activeView == ViewHistory ? Visibility.Visible : Visibility.Collapsed;

            AnimateNavIndicator(activeTab, instant: !IsLoaded);
            if (IsLoaded) AnimateViewEnter(activeView);

            if (activeView == ViewAppearance) UpdatePreviewBox();
            else if (activeView == ViewHistory) _ = LoadHistoryAsync();
        }

        public void SwitchToTab(string tabName)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RestoreFromTray();
                switch (tabName)
                {
                    case "appearance": NavAppearance.IsChecked = true; break;
                    case "engine": NavEngine.IsChecked = true; break;
                    case "history": NavHistory.IsChecked = true; break;
                    default: NavConsole.IsChecked = true; break;
                }
                Activate();
            }));
        }

        private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            DependencyObject? cur = e.OriginalSource as DependencyObject;
            while (cur != null)
            {
                if (cur is ButtonBase)
                    return;
                cur = VisualTreeHelper.GetParent(cur);
            }
            DragMove();
        }

        private void TopmostBtn_Click(object sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            Translator.Setting.MainWindow.Topmost = Topmost;
            RefreshHeaderAndConsoleButtons();
        }

        private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

        private void MainWindow_LocationChanged(object sender, EventArgs e)
        {
            if (IsLoaded) WindowHandler.SaveState(this, Translator.Setting);
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (IsLoaded) WindowHandler.SaveState(this, Translator.Setting);
        }

        public void ShowToast(string message, SnackbarType type = SnackbarType.Info, int seconds = 3)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ToastText.Text = message;
                ToastDot.Fill = type switch
                {
                    SnackbarType.Success => (Brush)FindResource("SuccessBrush"),
                    SnackbarType.Warning => (Brush)FindResource("WarningBrush"),
                    SnackbarType.Error => (Brush)FindResource("DangerBrush"),
                    _ => (Brush)FindResource("AccentBrush")
                };
                ToastBanner.Visibility = Visibility.Visible;
                toastTimer.Stop();
                toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 8));
                toastTimer.Start();
            }));
        }

        #endregion

        #region 同步设置到全部控件

        private void SyncAllControlsFromSetting()
        {
            isInitializing = true;
            var s = Translator.Setting;
            var ov = s.OverlayWindow;

            bool useLocal = Translator.IsUsingLocalAsr;
            LangAutoBtn.Visibility = useLocal ? Visibility.Visible : Visibility.Collapsed;
            SystemBarToggleBtn.Visibility = useLocal ? Visibility.Collapsed : Visibility.Visible;
            AudioIsolationRow.Visibility = useLocal ? Visibility.Visible : Visibility.Collapsed;
            DenoiserToggle.IsChecked = s.MainWindow.EnableDenoiser;
            RefreshAudioAppList(keepCurrentSelection: true);
            BuildModelLibraryCards();

            if (useLocal)
            {
                string al = (s.MainWindow.AsrLanguage ?? "auto").ToLowerInvariant();
                LangAutoBtn.IsChecked = al == "auto";
                LangEnBtn.IsChecked = al.StartsWith("en");
                LangJaBtn.IsChecked = al.StartsWith("ja");
                LangKoBtn.IsChecked = al.StartsWith("ko");
                LangZhBtn.IsChecked = al.StartsWith("zh");
            }
            else
            {
                string srcLang = LiveCaptionsHandler.GetCaptionLanguage();
                LangAutoBtn.IsChecked = false;
                LangEnBtn.IsChecked = srcLang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
                LangJaBtn.IsChecked = srcLang.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
                LangKoBtn.IsChecked = srcLang.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
                LangZhBtn.IsChecked = srcLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            }

            SyncPresetButtonsFromPrompt(s.Prompt);

            ModeTransOnlyBtn.IsChecked = ov.OnlyMode == CaptionVisible.TranslationOnly;
            ModeBothBtn.IsChecked = ov.OnlyMode == CaptionVisible.Both;
            ModeOrigOnlyBtn.IsChecked = ov.OnlyMode == CaptionVisible.SubtitleOnly;
            ConsoleStableToggle.IsChecked = s.MainWindow.SimultaneousMode;
            ConsoleShowOrigToggle.IsChecked = s.MainWindow.ShowOriginalCaption;
            ConsoleSpeakerDiarToggle.IsChecked = s.MainWindow.EnableSpeakerDiarization;
            ConsoleSpeakerColorToggle.IsChecked = s.MainWindow.EnableSpeakerColoring;
            ConsoleSpeakerColorToggle.IsEnabled = s.MainWindow.EnableSpeakerDiarization;
            ResetSpeakersBtn.Visibility = s.MainWindow.EnableSpeakerDiarization ? Visibility.Visible : Visibility.Collapsed;

            FontSizeSlider.Value = Math.Clamp(ov.FontSize, 10, 38);
            StrokeSlider.Value = Math.Clamp(ov.FontStroke, 0, 6);
            LineSpacingSlider.Value = Math.Clamp(ov.LineSpacing, 1.0, 2.2);
            LetterSpacingSlider.Value = Math.Clamp(ov.LetterSpacing, 0.0, 6.0);
            WidthSlider.Value = Math.Clamp(ov.WindowWidth, 420, 1600);
            OpacitySlider.Value = Math.Clamp(ov.Opacity, 0, 250);
            AutoHideSlider.Value = Math.Clamp(ov.AutoHideSeconds, 0, 20);
            BoldNoneBtn.IsChecked = ov.FontBold == FontBold.None;
            BoldTransBtn.IsChecked = ov.FontBold == FontBold.TranslationOnly || ov.FontBold == FontBold.SubtitleOnly;
            BoldBothBtn.IsChecked = ov.FontBold == FontBold.Both;
            AlignCenterBtn.IsChecked = ov.CenterAlign;
            AlignLeftBtn.IsChecked = !ov.CenterAlign;
            Hist0Btn.IsChecked = s.DisplaySentences == 0;
            Hist1Btn.IsChecked = s.DisplaySentences == 1;
            Hist2Btn.IsChecked = s.DisplaySentences >= 2;
            string fx = (ov.TransitionEffect ?? "SlideUp").ToLowerInvariant();
            FxSlideBtn.IsChecked = fx == "slideup";
            FxFadeBtn.IsChecked = fx == "fade";
            FxNoneBtn.IsChecked = fx == "none";
            AutoOpenOverlayToggle.IsChecked = s.MainWindow.AutoOpenOverlay;
            CloseToTrayBtn.IsChecked = s.MainWindow.MinimizeToTrayOnClose;
            CloseExitBtn.IsChecked = !s.MainWindow.MinimizeToTrayOnClose;
            SyncGpuControlsFromSetting();

            EngineApiCombo.ItemsSource = s.Configs.Keys.ToList();
            EngineApiCombo.SelectedItem = s.ApiName;
            LoadSupportedTargetLanguages();
            SyncOpenAiFields();

            ContextAwareToggle.IsChecked = s.ContextAware;
            NumContextSlider.Value = Math.Clamp(s.NumContexts, 1, 8);
            NumContextValText.Text = $"{s.NumContexts} 句";
            LatencyShowToggle.IsChecked = s.MainWindow.LatencyShow;
            PromptEditorBox.Text = s.Prompt;
            GlossaryEditorBox.Text = s.MainWindow.Glossary;

            isInitializing = false;
            RefreshPaletteSelection();
            UpdatePreviewBox();
            RefreshHeaderAndConsoleButtons();
        }

        private void SyncPresetButtonsFromPrompt(string? prompt)
        {
            RebuildPresetButtons(prompt);
        }

        private void RebuildPresetButtons(string? activePrompt = null)
        {
            if (PresetButtonsWrap == null) return;
            bool prevInit = isInitializing;
            isInitializing = true;
            try
            {
                string trimmed = (activePrompt ?? Translator.Setting.Prompt ?? string.Empty).Trim();
                PresetButtonsWrap.Children.Clear();

                string matchedKey = "custom";
                string matchedDesc = PresetDescriptions["custom"];

                // 1) 内置三预设（保持“成人类”在内置预设最末位）
                var builtins = new (string Key, string Label)[]
                {
                    ("movie", I18n.T("常规影视", "Cinema")),
                    ("anime", I18n.T("二次元动漫", "Anime")),
                    ("adult", I18n.T("成人类", "Adult"))
                };
                foreach (var b in builtins)
                {
                    bool isMatch = string.Equals(trimmed, PromptPresets[b.Key].Trim(), StringComparison.Ordinal);
                    if (isMatch)
                    {
                        matchedKey = b.Key;
                        matchedDesc = PresetDescriptions[b.Key];
                    }
                    var rb = new RadioButton
                    {
                        Content = b.Label,
                        GroupName = "PromptPreset",
                        Tag = b.Key,
                        IsChecked = isMatch,
                        Margin = new Thickness(0, 0, 6, 6),
                        Style = (Style)FindResource("PillRadioStyle"),
                        ToolTip = PresetDescriptions[b.Key]
                    };
                    rb.Checked += Preset_Checked;
                    PresetButtonsWrap.Children.Add(rb);
                }

                // 2) 用户通过 AI 生成或手动保存的自建预设（支持右键直接删除）
                var customs = Translator.Setting.MainWindow.CustomPresets ?? new List<CustomPromptPreset>();
                foreach (var cp in customs)
                {
                    bool isMatch = string.Equals(trimmed, (cp.Prompt ?? string.Empty).Trim(), StringComparison.Ordinal);
                    if (isMatch)
                    {
                        matchedKey = "cp:" + cp.Id;
                        matchedDesc = string.IsNullOrWhiteSpace(cp.Description)
                            ? $"自建译风「{cp.Name}」"
                            : cp.Description;
                    }
                    var rb = new RadioButton
                    {
                        Content = cp.Name,
                        GroupName = "PromptPreset",
                        Tag = "cp:" + cp.Id,
                        IsChecked = isMatch,
                        Margin = new Thickness(0, 0, 6, 6),
                        Style = (Style)FindResource("PillRadioStyle"),
                        ToolTip = $"{cp.Description}\n（右键点击可删除此预设）"
                    };
                    rb.Checked += Preset_Checked;
                    var ctx = new ContextMenu();
                    var delItem = new MenuItem { Header = $"删除预设「{cp.Name}」" };
                    string delId = cp.Id;
                    delItem.Click += (s, e) => DeleteCustomPreset(delId);
                    ctx.Items.Add(delItem);
                    rb.ContextMenu = ctx;
                    PresetButtonsWrap.Children.Add(rb);
                }

                // 3) 末尾保留「编辑提示词」入口
                var customRb = new RadioButton
                {
                    Content = I18n.T("自定义", "Custom"),
                    GroupName = "PromptPreset",
                    Tag = "custom",
                    IsChecked = matchedKey == "custom",
                    Margin = new Thickness(0, 0, 6, 6),
                    Style = (Style)FindResource("PillRadioStyle"),
                    ToolTip = I18n.T("跳转到引擎设置页自由微调或管理提示词", "Open Engine tab to customize or manage prompts")
                };
                customRb.Checked += Preset_Checked;
                PresetButtonsWrap.Children.Add(customRb);

                PresetDescText.Text = matchedDesc;
                RebuildEngineCustomPresetChips(trimmed);
            }
            finally
            {
                isInitializing = prevInit;
            }
        }

        private void RebuildEngineCustomPresetChips(string trimmedCurrentPrompt)
        {
            if (EngineCustomPresetsWrap == null) return;
            EngineCustomPresetsWrap.Children.Clear();
            var customs = Translator.Setting.MainWindow.CustomPresets;
            if (customs == null || customs.Count == 0)
            {
                EngineCustomPresetsWrap.Visibility = Visibility.Collapsed;
                return;
            }

            EngineCustomPresetsWrap.Visibility = Visibility.Visible;
            foreach (var cp in customs)
            {
                bool active = string.Equals(trimmedCurrentPrompt, (cp.Prompt ?? string.Empty).Trim(), StringComparison.Ordinal);
                var pill = new Border
                {
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(8, 3, 5, 3),
                    CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(1),
                    Background = (Brush)FindResource(active ? "AccentSoftBrush" : "BgPillBrush"),
                    BorderBrush = (Brush)FindResource(active ? "AccentBrush" : "BorderSubtleBrush"),
                    ToolTip = cp.Description
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var nameBtn = new Button
                {
                    Content = cp.Name,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 0, 5, 0),
                    FontSize = 11.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = (Brush)FindResource(active ? "AccentBrush" : "TextPrimaryBrush"),
                    Cursor = Cursors.Hand,
                    FocusVisualStyle = null
                };
                string applyId = cp.Id;
                nameBtn.Click += (s, e) => ApplyCustomPresetById(applyId);

                var delBtn = new Button
                {
                    Content = "×",
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(3, 0, 2, 0),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Cursor = Cursors.Hand,
                    FocusVisualStyle = null,
                    ToolTip = "删除此自定义预设"
                };
                delBtn.Click += (s, e) => DeleteCustomPreset(applyId);

                sp.Children.Add(nameBtn);
                sp.Children.Add(delBtn);
                pill.Child = sp;
                EngineCustomPresetsWrap.Children.Add(pill);
            }
        }

        private void ApplyCustomPresetById(string id)
        {
            var cp = Translator.Setting.MainWindow.CustomPresets?.FirstOrDefault(x => x.Id == id);
            if (cp == null) return;
            string nextGlossary = cp.Glossary ?? string.Empty;
            Translator.Setting.Prompt = cp.Prompt;
            Translator.Setting.MainWindow.Glossary = nextGlossary;
            isInitializing = true;
            PromptEditorBox.Text = cp.Prompt;
            GlossaryEditorBox.Text = nextGlossary;
            isInitializing = false;
            RebuildPresetButtons(cp.Prompt);
            int gCnt = string.IsNullOrWhiteSpace(nextGlossary)
                ? 0
                : nextGlossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
            ShowToast(gCnt > 0
                ? $"已切换「{cp.Name}」（联动 {gCnt} 条防误识别固定词）"
                : $"已切换「{cp.Name}」（已同步切换专属词表）", SnackbarType.Success, 3);
        }

        private void DeleteCustomPreset(string id)
        {
            var list = Translator.Setting.MainWindow.CustomPresets;
            var target = list?.FirstOrDefault(x => x.Id == id);
            if (target == null) return;
            list!.Remove(target);
            Translator.Setting.MainWindow.NotifyCustomPresetsChanged();
            RebuildPresetButtons(Translator.Setting.Prompt);
            ShowToast($"已删除自建预设「{target.Name}」", SnackbarType.Info, 2);
        }

        private void SyncOpenAiFields()
        {
            bool isOpenAi = string.Equals(Translator.Setting.ApiName, "OpenAI", StringComparison.OrdinalIgnoreCase);
            OpenAiDirectPanel.Visibility = isOpenAi ? Visibility.Visible : Visibility.Collapsed;
            LegacyApiConfigBtn.Visibility = isOpenAi ? Visibility.Collapsed : Visibility.Visible;

            if (isOpenAi && Translator.Setting["OpenAI"] is OpenAIConfig oc)
            {
                ApiUrlBox.Text = oc.ApiUrl ?? string.Empty;
                ModelNameBox.Text = oc.ModelName ?? string.Empty;
                rawApiKeyCache = oc.ApiKey ?? string.Empty;
                ApiKeyBox.Text = isApiKeyMasked ? MaskKey(rawApiKeyCache) : rawApiKeyCache;
                ApiKeyBox.IsReadOnly = isApiKeyMasked;
            }
        }

        private static string MaskKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            if (key.Length <= 8) return new string('•', key.Length);
            return key[..5] + new string('•', Math.Min(18, key.Length - 9)) + key[^4..];
        }

        private void LoadSupportedTargetLanguages()
        {
            var configType = Translator.Setting[Translator.Setting.ApiName].GetType();
            var languagesProp = configType.GetProperty("SupportedLanguages", BindingFlags.Public | BindingFlags.Static);
            while (configType != null && languagesProp == null)
            {
                configType = configType.BaseType;
                languagesProp = configType?.GetProperty("SupportedLanguages", BindingFlags.Public | BindingFlags.Static);
            }
            languagesProp ??= typeof(TranslateAPIConfig).GetProperty("SupportedLanguages", BindingFlags.Public | BindingFlags.Static);

            var dict = (Dictionary<string, string>)languagesProp!.GetValue(null)!;
            string cur = Translator.Setting.TargetLanguage;
            var list = dict.Keys.ToList();
            if (!list.Contains(cur)) list.Insert(0, cur);
            EngineTargetLangCombo.ItemsSource = list;
            EngineTargetLangCombo.SelectedItem = cur;
        }

        #endregion

        #region 控制台交互逻辑

        public static string GetReadableEngineSummary()
        {
            string api = Translator.Setting?.ApiName ?? "OpenAI";
            if (api == "OpenAI" && Translator.Setting["OpenAI"] is OpenAIConfig oc)
            {
                string provider = (oc.ApiUrl ?? "").Contains("deepseek", StringComparison.OrdinalIgnoreCase)
                    ? "DeepSeek"
                    : "OpenAI兼容";
                string model = string.IsNullOrWhiteSpace(oc.ModelName) ? "未填模型" : oc.ModelName;
                return $"{provider} · {model}";
            }
            return api;
        }

        public static string GetReadableSourceLang()
        {
            if (Translator.IsUsingLocalAsr)
            {
                string al = (Translator.Setting?.MainWindow?.AsrLanguage ?? "auto").ToLowerInvariant();
                return al switch
                {
                    "en" => I18n.T("英语", "English"),
                    "ja" => I18n.T("日语", "Japanese"),
                    "ko" => I18n.T("韩语", "Korean"),
                    "zh" => I18n.T("中文", "Chinese"),
                    _ => I18n.T("自动识别(中英日韩)", "Auto (ZH/EN/JA/KO)")
                };
            }

            string code = LiveCaptionsHandler.GetCaptionLanguage();
            return code.ToLowerInvariant() switch
            {
                "en-us" or "en-gb" => I18n.T("英语", "English"),
                "ja-jp" => I18n.T("日语", "Japanese"),
                "ko-kr" => I18n.T("韩语", "Korean"),
                "zh-cn" or "zh-tw" => I18n.T("中文", "Chinese"),
                _ => code
            };
        }

        private static bool IsSameLangDisplay()
        {
            string src = (LiveCaptionsHandler.GetCaptionLanguage() ?? "").Trim().ToLowerInvariant();
            string dst = (Translator.Setting?.TargetLanguage ?? "").Trim().ToLowerInvariant();
            return (src.StartsWith("zh") && dst.StartsWith("zh")) ||
                   (src.StartsWith("en") && dst.StartsWith("en")) ||
                   (src.StartsWith("ja") && dst.StartsWith("ja")) ||
                   (src.StartsWith("ko") && dst.StartsWith("ko"));
        }

        public void RefreshHeaderAndConsoleButtons()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool paused = Translator.LogOnlyFlag;
                bool overlayOpen = OverlayWindow != null;
                bool locked = Translator.Setting.OverlayWindow.ClickThrough;
                string srcLang = GetReadableSourceLang();
                string engine = GetReadableEngineSummary();

                var dotBrush = (Brush)FindResource(paused ? "WarningBrush" : "SuccessBrush");
                HeaderStatusDot.Fill = dotBrush;
                HeaderPulseRing.Fill = dotBrush;
                StartOrStopPulseAnimation();

                string activeModelId = Translator.Setting.MainWindow.AsrEngine ?? "SenseVoice";
                string shortModel = activeModelId switch
                {
                    "ParaformerZh" => "Paraformer",
                    "FireRedAsr2Ctc" => "FireRed2",
                    "WhisperDistilEn" => "Whisper英语",
                    "WhisperTurbo" => "Whisper旗舰",
                    "LiveCaptions" => "微软字幕",
                    _ => "SenseVoice"
                };

                string computeTag = Translator.LocalAsr.ActiveComputeLabel;
                string gpuSuffix = computeTag != "CPU" ? $"·{computeTag}" : "";
                HeaderEngineBadge.Text = Translator.IsUsingLocalAsr
                    ? (Translator.LocalAsr.LastInferMs > 0
                        ? $"{shortModel}{gpuSuffix} {Translator.LocalAsr.LastInferMs}ms"
                        : $"{shortModel}{gpuSuffix}")
                    : "微软字幕";

                if (Translator.IsUsingLocalAsr)
                {
                    string inferPart = Translator.LocalAsr.LastInferMs > 0 ? $" · {Translator.LocalAsr.LastInferMs}ms" : "";
                    string audioLbl = Translator.LocalAsr.ActiveAudioLabel == "全部系统声音"
                        ? I18n.T("全部系统声音", "All System Audio")
                        : Translator.LocalAsr.ActiveAudioLabel;
                    string denoisePart = Translator.Setting.MainWindow.EnableDenoiser && Translator.LocalAsr.IsDenoiserReady
                        ? I18n.T(" · 降噪开", " · Denoise ON") : "";
                    string diarPart = Translator.Setting.MainWindow.EnableSpeakerDiarization && Translator.LocalAsr.IsSpeakerDiarizerReady
                        ? I18n.T(" · 多人分人", " · Multi-Speaker") : "";
                    LiveMonitorStatus.Text = paused
                        ? $"{I18n.T("已暂停", "Paused")} · {shortModel}"
                        : $"{shortModel}{inferPart} · {audioLbl}{denoisePart}{diarPart} · {srcLang} → {engine}";
                    AsrHintText.Text = Translator.LocalAsr.IsRunning
                        ? I18n.T(
                            $"模型：{AsrModelCatalog.GetById(activeModelId).DisplayName} · LocalAgreement 前缀锁定中",
                            $"Model: {AsrModelCatalog.GetById(activeModelId).Id} · LocalAgreement prefix lock active")
                        : $"{I18n.T("本地引擎提示：", "ASR Notice: ")}{Translator.LocalAsr.LastError}";
                    SystemBarToggleBtn.Visibility = Visibility.Collapsed;
                    AudioIsolationRow.Visibility = Visibility.Visible;
                    LangAutoBtn.Visibility = activeModelId == "WhisperDistilEn" ? Visibility.Collapsed : Visibility.Visible;
                }
                else
                {
                    LiveMonitorStatus.Text = paused
                        ? $"{I18n.T("已暂停", "Paused")} · {srcLang}"
                        : (IsSameLangDisplay()
                            ? I18n.T($"同语种直出（零延迟）· 源语音：{srcLang} · 不消耗翻译额度", $"Same-Language Passthrough (0ms) · {srcLang}")
                            : I18n.T($"微软听写 · 源语音：{srcLang} → {Translator.Setting.TargetLanguage} · {engine}", $"Windows LiveCaptions · {srcLang} → {Translator.Setting.TargetLanguage} · {engine}"));
                    AsrHintText.Text = I18n.T(
                        "使用 Windows 系统黑条识别；首次换语种点右上「系统黑条」下载语音包",
                        "Using Windows LiveCaptions fallback; open Sys Bar to install speech packs.");
                    SystemBarToggleBtn.Visibility = Visibility.Visible;
                    AudioIsolationRow.Visibility = Visibility.Collapsed;
                    LangAutoBtn.Visibility = Visibility.Collapsed;
                }

                string mode = (Translator.Setting.MainWindow.ThemeMode ?? "System").ToLowerInvariant();
                ThemeToggleBtn.Content = mode switch
                {
                    "dark" => I18n.T("深色", "Dark"),
                    "light" => I18n.T("浅色", "Light"),
                    _ => I18n.T("自动", "Auto")
                };
                ThemeToggleBtn.ToolTip = mode switch
                {
                    "dark" => I18n.T("当前：深色主题（点击切换为浅色）", "Theme: Dark (click for Light)"),
                    "light" => I18n.T("当前：浅色主题（点击切换为跟随系统）", "Theme: Light (click for System)"),
                    _ => I18n.T("当前：跟随系统主题（点击切换为深色）", "Theme: System (click for Dark)")
                };

                TopmostBtn.Content = Topmost ? I18n.T("已置顶", "Pinned") : I18n.T("置顶", "Pin");
                TopmostBtn.Style = (Style)FindResource(Topmost ? "ModernPrimaryBtnStyle" : "ModernBtnStyle");

                ConsoleOverlayBtn.Content = overlayOpen ? I18n.T("悬浮窗：已开", "Overlay: ON") : I18n.T("悬浮窗：已关", "Overlay: OFF");
                ConsoleOverlayBtn.Style = (Style)FindResource(overlayOpen ? "ModernPrimaryBtnStyle" : "ModernBtnStyle");

                ConsoleLockBtn.Content = locked ? I18n.T("穿透：已锁定", "Lock: ON") : I18n.T("穿透：未锁定", "Lock: OFF");
                ConsoleLockBtn.Style = (Style)FindResource(locked ? "ModernWarnBtnStyle" : "ModernBtnStyle");

                ConsolePauseBtn.Content = paused ? I18n.T("继续", "Resume") : I18n.T("暂停", "Pause");
                ConsolePauseBtn.Style = (Style)FindResource(paused ? "ModernWarnBtnStyle" : "ModernBtnStyle");

                bool toTray = Translator.Setting?.MainWindow?.MinimizeToTrayOnClose == true;
                if (CloseWinBtn != null)
                {
                    CloseWinBtn.ToolTip = toTray
                        ? I18n.T("最小化到后台托盘（可在「引擎设置」切换为直接退出）", "Minimize to system tray (switchable in Engine settings)")
                        : I18n.T("彻底退出程序", "Exit ShunSheng");
                }
                trayIcon?.RefreshTooltip(paused);
                if (trayMenuWindow?.IsVisible == true)
                    trayMenuWindow.SyncState(overlayOpen, locked, paused);

                bool showOrig = Translator.Setting.MainWindow.ShowOriginalCaption;
                ConsoleOriginalText.Visibility = showOrig && !string.IsNullOrWhiteSpace(ConsoleOriginalText.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
            }));
        }

        private void Caption_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Caption.DisplayTranslatedCaption) ||
                e.PropertyName == nameof(Caption.DisplayOriginalCaption) ||
                e.PropertyName == nameof(Caption.DisplayPreviousTranslation) ||
                e.PropertyName == nameof(Caption.HasMultipleSpeakers) ||
                e.PropertyName == nameof(Caption.CurrentSpeakerIndex) ||
                e.PropertyName == nameof(Caption.PreviousSpeakerIndex))
            {
                RefreshLiveMonitor();
            }
        }

        private void RefreshLiveMonitor()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var cap = Translator.Caption;
                string trans = cap?.DisplayTranslatedCaption ?? string.Empty;
                string prev = cap?.DisplayPreviousTranslation ?? string.Empty;
                string orig = cap?.DisplayOriginalCaption ?? string.Empty;
                bool showOrig = Translator.Setting.MainWindow.ShowOriginalCaption;
                bool hasText = !string.IsNullOrWhiteSpace(trans) || (showOrig && !string.IsNullOrWhiteSpace(orig));

                ConsoleEmptyGuide.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
                ConsoleLiveCaptionPanel.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

                bool showPrev = !string.IsNullOrWhiteSpace(prev) &&
                                !string.Equals(prev.Trim(), trans.Trim(), StringComparison.Ordinal);
                ConsolePreviousText.Text = showPrev ? prev : string.Empty;
                ConsolePreviousText.Visibility = showPrev ? Visibility.Visible : Visibility.Collapsed;

                ConsoleTranslatedText.Text = trans;
                ConsoleOriginalText.Text = orig;
                ConsoleOriginalText.Visibility = showOrig && !string.IsNullOrWhiteSpace(orig)
                    ? Visibility.Visible : Visibility.Collapsed;

                var mw = Translator.Setting?.MainWindow;
                bool useSpeakerColor = mw != null && mw.EnableSpeakerDiarization && mw.EnableSpeakerColoring &&
                                       cap != null && cap.HasMultipleSpeakers;
                if (useSpeakerColor && cap != null)
                {
                    var palette = ThemeManager.IsCurrentLight ? SpeakerConsoleLightColors : SpeakerConsoleDarkColors;
                    var curColor = palette[Math.Clamp(cap.CurrentSpeakerIndex, 0, palette.Length - 1)];
                    var prevColor = palette[Math.Clamp(cap.PreviousSpeakerIndex, 0, palette.Length - 1)];
                    byte prevAlpha = cap.PreviousSpeakerIndex == cap.CurrentSpeakerIndex ? (byte)180 : (byte)230;

                    ConsoleTranslatedText.Foreground = new SolidColorBrush(curColor);
                    ConsolePreviousText.Foreground = new SolidColorBrush(MediaColor.FromArgb(prevAlpha, prevColor.R, prevColor.G, prevColor.B));
                }
                else
                {
                    ConsoleTranslatedText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                    ConsolePreviousText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                }
            }));
        }

        private void CopyCaption_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
            {
                try
                {
                    Clipboard.SetText(tb.Text);
                    ShowToast("已复制当前字幕到剪贴板", SnackbarType.Info, 2);
                }
                catch { }
            }
        }

        private void GotoModelLibrary_Click(object sender, RoutedEventArgs e)
        {
            BuildModelLibraryCards();
            SwitchToTab("engine");
        }

        private void RefreshAudioAppList(bool keepCurrentSelection = false)
        {
            bool prevInit = isInitializing;
            isInitializing = true;
            try
            {
                var apps = ProcessLoopbackCapture.EnumerateAudioApps();
                string saved = Translator.Setting?.MainWindow?.AudioSourceProcess ?? "";
                if (!string.IsNullOrWhiteSpace(saved) &&
                    !apps.Any(a => a.ProcessName.Equals(saved, StringComparison.OrdinalIgnoreCase)))
                {
                    apps.Add(new AudioAppOption(saved, 0, $"{saved}（等待启动）"));
                }
                AudioAppCombo.ItemsSource = apps;
                var match = apps.FirstOrDefault(a => a.ProcessName.Equals(saved, StringComparison.OrdinalIgnoreCase)) ?? apps[0];
                AudioAppCombo.SelectedItem = match;
            }
            finally
            {
                isInitializing = prevInit;
            }
        }

        private void RefreshAudioApps_Click(object sender, RoutedEventArgs e)
        {
            RefreshAudioAppList(keepCurrentSelection: true);
            ShowToast("已刷新当前活跃音频应用列表", SnackbarType.Info, 2);
        }

        private void AudioAppCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;
            if (AudioAppCombo.SelectedItem is AudioAppOption opt)
            {
                Translator.Setting.MainWindow.AudioSourceProcess = opt.ProcessName;
                Translator.LocalAsr.SetAudioSource(opt.ProcessName);
                RefreshHeaderAndConsoleButtons();
                ShowToast(string.IsNullOrEmpty(opt.ProcessName)
                    ? "声源已切换为「全部系统声音」"
                    : $"声源已锁定「{opt.ProcessName}」，微信与后台杂音已隔离", SnackbarType.Success, 3);
            }
        }

        private void DenoiserToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            bool on = DenoiserToggle.IsChecked == true;
            Translator.Setting.MainWindow.EnableDenoiser = on;
            Translator.LocalAsr.EnableDenoiser = on;
            RefreshHeaderAndConsoleButtons();
            ShowToast(on
                ? "已开启 GTCRN 神经人声降噪（自动过滤 BGM 与环境底噪）"
                : "已关闭人声降噪", SnackbarType.Info, 2);
        }

        private void BuildModelLibraryCards()
        {
            if (ModelCardsPanel == null) return;
            ModelCardsPanel.Children.Clear();
            string activeId = Translator.Setting?.MainWindow?.AsrEngine ?? "SenseVoice";

            foreach (var info in AsrModelCatalog.AllModels)
            {
                bool isActive = string.Equals(activeId, info.Id, StringComparison.OrdinalIgnoreCase);
                bool downloaded = AsrModelCatalog.IsModelDownloaded(info.Id);

                var card = new Border
                {
                    Margin = new Thickness(0, 0, 0, 6),
                    Padding = new Thickness(12, 8, 12, 8),
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(1),
                    ToolTip = $"适用：{info.BestFor}\n优势：{info.Pros}\n局限：{info.Cons}"
                };
                ToolTipService.SetInitialShowDelay(card, 180);
                ToolTipService.SetShowDuration(card, 20000);
                card.SetResourceReference(Border.BackgroundProperty, isActive ? "BgCardHoverBrush" : "BgInputBrush");
                card.SetResourceReference(Border.BorderBrushProperty, isActive ? "AccentBrush" : "BorderSubtleBrush");

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var titleTb = new TextBlock { Text = info.DisplayName, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                titleRow.Children.Add(titleTb);

                var badge = new Border { Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(4) };
                badge.SetResourceReference(Border.BackgroundProperty, "BgBadgeBrush");
                var badgeTxt = new TextBlock { Text = $"{info.TagBadge} · {info.SizeDesc}", FontSize = 10.5, FontWeight = FontWeights.Medium };
                badgeTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextBadgeBrush");
                badge.Child = badgeTxt;
                titleRow.Children.Add(badge);

                Grid.SetColumn(titleRow, 0);
                grid.Children.Add(titleRow);

                var btn = new Button
                {
                    Height = 28,
                    Margin = new Thickness(12, 0, 0, 0),
                    Padding = new Thickness(12, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    IsEnabled = !isActive && !isDownloadingModel,
                    Content = isActive ? "当前使用" : (downloaded ? "切换使用" : "下载并启用"),
                    Style = (Style)FindResource(isActive ? "ModernPrimaryBtnStyle" : "ModernBtnStyle")
                };
                string targetModelId = info.Id;
                btn.Click += async (s, e) => await SwitchOrDownloadModelAsync(targetModelId);

                Grid.SetColumn(btn, 1);
                grid.Children.Add(btn);

                card.Child = grid;
                ModelCardsPanel.Children.Add(card);
            }
        }

        private CancellationToken ShowDownloadModal(string title, string initialStep)
        {
            try { activeDownloadCts?.Cancel(); activeDownloadCts?.Dispose(); } catch { }
            activeDownloadCts = new CancellationTokenSource();

            DownloadModalTitleText.Text = title;
            DownloadModalStepText.Text = initialStep;
            DownloadModalPercentText.Text = "0%";
            DownloadModalProgressBar.Value = 0;
            DownloadModalHintText.Text = I18n.T(
                "绿色文件仅存于软件目录，不修改系统驱动，支持断点续传",
                "Stored inside app folder only (no system driver changes), resumable");
            DownloadModalCancelBtn.Content = I18n.T("取消下载", "Cancel");
            DownloadModalCancelBtn.IsEnabled = true;
            DownloadModalOverlay.Visibility = Visibility.Visible;
            return activeDownloadCts.Token;
        }

        private void UpdateDownloadModal(string step, double pct)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                double clamped = Math.Clamp(pct, 0, 100);
                // 去掉子步骤里重复的百分比括号，统一由右上角大号进度和进度条展示
                string cleanStep = System.Text.RegularExpressions.Regex.Replace(step ?? string.Empty, @"\s*\(\d+(\.\d+)?%\)", "").Trim();
                DownloadModalStepText.Text = string.IsNullOrEmpty(cleanStep) ? step : cleanStep;
                DownloadModalPercentText.Text = $"{clamped:0}%";
                DownloadModalProgressBar.Value = clamped;
            }));
        }

        private void HideDownloadModal()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                DownloadModalOverlay.Visibility = Visibility.Collapsed;
            }));
            try { activeDownloadCts?.Dispose(); } catch { }
            activeDownloadCts = null;
        }

        private void DownloadModalCancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DownloadModalCancelBtn.IsEnabled = false;
            DownloadModalStepText.Text = I18n.T("正在取消下载（已下进度将保留用于续传）...", "Cancelling download (partial progress kept)...");
            try { activeDownloadCts?.Cancel(); } catch { }
        }

        private async Task SwitchOrDownloadModelAsync(string modelId)
        {
            if (isDownloadingModel || isDownloadingGpuPack) return;
            var info = AsrModelCatalog.GetById(modelId);

            if (!AsrModelCatalog.IsModelDownloaded(modelId))
            {
                isDownloadingModel = true;
                BuildModelLibraryCards();
                var ct = ShowDownloadModal(
                    I18n.T($"正在下载模型：{info.DisplayName}", $"Downloading Model: {info.DisplayName}"),
                    I18n.T("正在连接高速镜像源...", "Connecting to mirror..."));
                try
                {
                    await AsrModelCatalog.DownloadModelAsync(modelId, (desc, pct) =>
                    {
                        UpdateDownloadModal(desc, pct);
                    }, ct);
                }
                catch (OperationCanceledException)
                {
                    ShowToast(I18n.T("已取消下载，下次点击将自动断点续传", "Download cancelled (partial progress saved)"), SnackbarType.Info, 4);
                    isDownloadingModel = false;
                    HideDownloadModal();
                    BuildModelLibraryCards();
                    return;
                }
                catch (Exception ex)
                {
                    ShowToast($"下载失败：{ResilientDownloader.FormatFriendlyError(ex)}", SnackbarType.Error, 5);
                    isDownloadingModel = false;
                    HideDownloadModal();
                    BuildModelLibraryCards();
                    return;
                }
                finally
                {
                    isDownloadingModel = false;
                    HideDownloadModal();
                }
            }

            string msg = string.Empty;
            bool ok = await Task.Run(() => Translator.SwitchAsrEngine(modelId, out msg));
            SyncAllControlsFromSetting();
            ShowToast(msg, ok ? SnackbarType.Success : SnackbarType.Error, 3);
        }

        private void GlossaryEditorBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isInitializing) return;
            string curGlossary = GlossaryEditorBox.Text ?? string.Empty;
            Translator.Setting.MainWindow.Glossary = curGlossary;
            SyncGlossaryToActivePreset(curGlossary);
        }

        /// <summary>
        /// 将当前编辑框中的纠错词表同步写回当前生效的预设（自建预设或内置预设），确保切换不同影片类型时各自独立、永不串台。
        /// </summary>
        private void SyncGlossaryToActivePreset(string glossaryText)
        {
            string curPrompt = (Translator.Setting?.Prompt ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(curPrompt)) return;

            foreach (var kv in PromptPresets)
            {
                if (string.Equals(curPrompt, kv.Value.Trim(), StringComparison.Ordinal))
                {
                    Translator.Setting!.MainWindow.BuiltInPresetGlossaries[kv.Key] = glossaryText;
                    Translator.Setting.MainWindow.NotifyBuiltInGlossariesChanged();
                    return;
                }
            }

            var cp = Translator.Setting?.MainWindow.CustomPresets?.FirstOrDefault(
                x => string.Equals((x.Prompt ?? "").Trim(), curPrompt, StringComparison.Ordinal));
            if (cp != null)
            {
                cp.Glossary = glossaryText;
                Translator.Setting!.MainWindow.NotifyCustomPresetsChanged();
            }
        }

        private async void AiFillGlossaryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (isGeneratingPreset) return;
            isGeneratingPreset = true;
            object oldLabel = AiFillGlossaryBtn.Content;
            AiFillGlossaryBtn.IsEnabled = false;
            AiFillGlossaryBtn.Content = "生成中...";
            try
            {
                var (ok, err, glossary) = await TranslateAPI.GenerateGlossaryForCurrentPromptAsync(PromptEditorBox.Text);
                if (!ok)
                {
                    ShowToast(err, SnackbarType.Error, 4);
                    return;
                }
                if (string.IsNullOrWhiteSpace(glossary))
                {
                    ShowToast("未生成有效纠错词，可换更具体的游戏或影片名称后重试", SnackbarType.Warning, 3);
                    return;
                }
                Translator.Setting.MainWindow.Glossary = glossary;
                isInitializing = true;
                GlossaryEditorBox.Text = glossary;
                isInitializing = false;
                SyncGlossaryToActivePreset(glossary);
                int cnt = glossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
                ShowToast($"已为当前类型自动补全 {cnt} 条防误识别固定词", SnackbarType.Success, 3);
            }
            finally
            {
                AiFillGlossaryBtn.Content = oldLabel;
                AiFillGlossaryBtn.IsEnabled = true;
                isGeneratingPreset = false;
            }
        }

        private async void SourceLang_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && rb.Tag is string langCode)
            {
                if (Translator.IsUsingLocalAsr)
                {
                    Translator.SetLocalAsrLanguage(langCode);
                    RefreshHeaderAndConsoleButtons();
                    ShowToast($"本地 SenseVoice 听写语种已切换为「{rb.Content}」", SnackbarType.Success, 2);
                    return;
                }

                if (langCode == "auto") return;
                rb.IsEnabled = false;
                ShowToast($"正在切换微软源语音到「{rb.Content}」...", SnackbarType.Info, 2);
                try
                {
                    var newWin = await Task.Run(() => LiveCaptionsHandler.SwitchCaptionLanguage(langCode));
                    Translator.Window = newWin;
                    Translator.ClearContexts();
                    SystemBarToggleBtn.Content = "显示系统黑条";
                    RefreshHeaderAndConsoleButtons();
                    ShowToast($"已切换到「{rb.Content}」。若首次使用不出字，点右下角「显示系统黑条」下载语音包。", SnackbarType.Success, 4);
                }
                catch (Exception ex)
                {
                    ShowToast($"切换语音失败：{ex.Message}", SnackbarType.Error, 4);
                }
                finally
                {
                    rb.IsEnabled = true;
                }
            }
        }

        private void SystemBarToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            if (Translator.Window == null) return;
            bool isHidden = Translator.Window.Current.BoundingRectangle == Rect.Empty;
            if (isHidden)
            {
                LiveCaptionsHandler.RestoreLiveCaptions(Translator.Window);
                SystemBarToggleBtn.Content = "隐藏系统黑条";
            }
            else
            {
                LiveCaptionsHandler.HideLiveCaptions(Translator.Window);
                SystemBarToggleBtn.Content = "显示系统黑条";
            }
        }

        private void Preset_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && rb.Tag is string key)
            {
                if (PromptPresets.TryGetValue(key, out string? promptVal))
                {
                    PresetDescText.Text = PresetDescriptions[key];
                    Translator.Setting.Prompt = promptVal;
                    string boundGlossary = Translator.Setting.MainWindow.BuiltInPresetGlossaries.TryGetValue(key, out var g)
                        ? (g ?? string.Empty)
                        : string.Empty;
                    Translator.Setting.MainWindow.Glossary = boundGlossary;
                    isInitializing = true;
                    PromptEditorBox.Text = promptVal;
                    GlossaryEditorBox.Text = boundGlossary;
                    isInitializing = false;
                    RebuildEngineCustomPresetChips(promptVal.Trim());
                    int gCnt = string.IsNullOrWhiteSpace(boundGlossary)
                        ? 0
                        : boundGlossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
                    ShowToast(gCnt > 0
                        ? $"已应用「{rb.Content}」预设（联动 {gCnt} 条纠错词）"
                        : $"已应用「{rb.Content}」预设（已切换专属词表）", SnackbarType.Success, 2);
                }
                else if (key.StartsWith("cp:", StringComparison.Ordinal))
                {
                    ApplyCustomPresetById(key[3..]);
                }
                else if (key == "custom")
                {
                    PresetDescText.Text = PresetDescriptions["custom"];
                    SwitchToTab("engine");
                    ShowToast("可在下方直接编辑或让 AI 一键生成新译风预设", SnackbarType.Info, 2);
                }
            }
        }

        private void ToggleAiPresetPanelBtn_Click(object sender, RoutedEventArgs e)
        {
            bool willOpen = ConsoleAiPresetPanel.Visibility != Visibility.Visible;
            ConsoleAiPresetPanel.Visibility = willOpen ? Visibility.Visible : Visibility.Collapsed;
            ToggleAiPresetPanelBtn.Content = willOpen ? "收起" : "+ AI 生成风格";
            if (willOpen)
            {
                ConsoleAiIdeaBox.Focus();
            }
        }

        private void ConsoleAiIdeaBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = ExecuteAiGeneratePresetAsync(ConsoleAiIdeaBox, ConsoleAiGenBtn, collapseConsolePanel: true);
            }
        }

        private void ConsoleAiGenBtn_Click(object sender, RoutedEventArgs e)
        {
            _ = ExecuteAiGeneratePresetAsync(ConsoleAiIdeaBox, ConsoleAiGenBtn, collapseConsolePanel: true);
        }

        private void EngineAiIdeaBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = ExecuteAiGeneratePresetAsync(EngineAiIdeaBox, EngineAiGenBtn, collapseConsolePanel: false);
            }
        }

        private void EngineAiGenBtn_Click(object sender, RoutedEventArgs e)
        {
            _ = ExecuteAiGeneratePresetAsync(EngineAiIdeaBox, EngineAiGenBtn, collapseConsolePanel: false);
        }

        private void EngineSavePresetBtn_Click(object sender, RoutedEventArgs e)
        {
            string curPrompt = (PromptEditorBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(curPrompt))
            {
                ShowToast("提示词为空，无法保存为预设", SnackbarType.Warning, 2);
                return;
            }
            string rawName = (EngineAiIdeaBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(rawName))
                rawName = $"自定义{Translator.Setting.MainWindow.CustomPresets.Count + 1}";
            if (rawName.Length > 8) rawName = rawName[..8];

            var preset = new CustomPromptPreset
            {
                Name = rawName,
                Description = $"用户保存的自定义译风（{rawName}）",
                Prompt = curPrompt,
                Glossary = (GlossaryEditorBox.Text ?? string.Empty).Trim()
            };
            Translator.Setting.MainWindow.CustomPresets.Add(preset);
            Translator.Setting.MainWindow.NotifyCustomPresetsChanged();
            EngineAiIdeaBox.Text = string.Empty;
            RebuildPresetButtons(curPrompt);
            ShowToast($"已将当前提示词存为预设「{preset.Name}」", SnackbarType.Success, 3);
        }

        private async Task ExecuteAiGeneratePresetAsync(TextBox ideaBox, Button triggerBtn, bool collapseConsolePanel)
        {
            if (isGeneratingPreset) return;
            string idea = (ideaBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(idea))
            {
                ShowToast("请先输入片源类型或想要的译风（例如：电竞FPS黑话、日综吐槽、科技评测）", SnackbarType.Warning, 3);
                ideaBox.Focus();
                return;
            }

            isGeneratingPreset = true;
            object oldLabel = triggerBtn.Content;
            triggerBtn.IsEnabled = false;
            triggerBtn.Content = "AI 生成中...";
            try
            {
                var (ok, err, result) = await TranslateAPI.GenerateCustomPromptPresetAsync(idea);
                if (!ok || result == null)
                {
                    ShowToast(err, SnackbarType.Error, 4);
                    return;
                }

                // 若同名自建预设已存在则更新，否则新增（同时保存专属高频易误识别固定纠错词表）
                var list = Translator.Setting.MainWindow.CustomPresets;
                var existing = list.FirstOrDefault(x => string.Equals(x.Name, result.Name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.Description = result.Description;
                    existing.Prompt = result.Prompt;
                    if (!string.IsNullOrWhiteSpace(result.Glossary))
                        existing.Glossary = result.Glossary;
                }
                else
                {
                    list.Add(new CustomPromptPreset
                    {
                        Name = result.Name,
                        Description = result.Description,
                        Prompt = result.Prompt,
                        Glossary = result.Glossary
                    });
                }
                Translator.Setting.MainWindow.NotifyCustomPresetsChanged();

                // 立即应用新提示词与配套的防误识别固定词表
                Translator.Setting.Prompt = result.Prompt;
                isInitializing = true;
                PromptEditorBox.Text = result.Prompt;
                int glossaryCount = 0;
                if (!string.IsNullOrWhiteSpace(result.Glossary))
                {
                    Translator.Setting.MainWindow.Glossary = result.Glossary;
                    GlossaryEditorBox.Text = result.Glossary;
                    glossaryCount = result.Glossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
                }
                isInitializing = false;

                ideaBox.Text = string.Empty;
                if (collapseConsolePanel)
                {
                    ConsoleAiPresetPanel.Visibility = Visibility.Collapsed;
                    ToggleAiPresetPanelBtn.Content = "+ AI 生成风格";
                }

                RebuildPresetButtons(result.Prompt);
                ShowToast(glossaryCount > 0
                    ? $"AI 已生成「{result.Name}」并自动写入 {glossaryCount} 条防误识别固定词"
                    : $"AI 已生成并启用新译风「{result.Name}」", SnackbarType.Success, 4);
            }
            finally
            {
                triggerBtn.Content = oldLabel;
                triggerBtn.IsEnabled = true;
                isGeneratingPreset = false;
            }
        }

        private void OnlyMode_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int val))
            {
                var mode = (CaptionVisible)val;
                Translator.Setting.OverlayWindow.OnlyMode = mode;
                if (OverlayWindow != null)
                    OverlayWindow.OnlyMode = mode;
                UpdatePreviewBox();
            }
        }

        private void ConsoleStableToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            bool sim = ConsoleStableToggle.IsChecked == true;
            Translator.Setting.MainWindow.SimultaneousMode = sim;
            Translator.Setting.SentenceStableMode = !sim;
            Translator.LocalAsr.EnableLivePartial = sim;
            ShowToast(sim
                ? "已开启「同传快出」：开口 0.85 秒即边说边解边翻"
                : "已切换为「整句稳态」：等停顿或满 3.2 秒一次性出整句", SnackbarType.Info, 2);
        }

        private void ConsoleShowOrigToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            Translator.Setting.MainWindow.ShowOriginalCaption = ConsoleShowOrigToggle.IsChecked == true;
            RefreshLiveMonitor();
        }

        private void ConsoleSpeakerDiarToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            bool on = ConsoleSpeakerDiarToggle.IsChecked == true;
            Translator.Setting.MainWindow.EnableSpeakerDiarization = on;
            Translator.LocalAsr.EnableSpeakerDiarization = on;
            ConsoleSpeakerColorToggle.IsEnabled = on;
            ResetSpeakersBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

            if (!on)
            {
                Translator.Caption.HasMultipleSpeakers = false;
                Translator.Caption.CurrentSpeakerIndex = 0;
                Translator.Caption.PreviousSpeakerIndex = 0;
                Translator.Caption.RefreshPreviousDisplayLines();
            }

            OverlayWindow?.RefreshAllVisualStyles();
            RefreshLiveMonitor();
            RefreshHeaderAndConsoleButtons();
            ShowToast(on
                ? "已开启「多人区分」：将自动标记 A:/B: 说话人（可在右侧控制是否分色）"
                : "已关闭「多人区分」：恢复纯净单人字幕与你设定的字体颜色", SnackbarType.Info, 3);
        }

        private void ConsoleSpeakerColorToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            bool on = ConsoleSpeakerColorToggle.IsChecked == true;
            Translator.Setting.MainWindow.EnableSpeakerColoring = on;
            OverlayWindow?.RefreshAllVisualStyles();
            RefreshLiveMonitor();
            ShowToast(on
                ? "已开启「分人上色」：不同说话人自动区分颜色"
                : "已关闭「分人上色」：所有说话人统一使用你在外观里设定的颜色", SnackbarType.Info, 2);
        }

        private void ResetSpeakersBtn_Click(object sender, RoutedEventArgs e)
        {
            Translator.LocalAsr.ResetSpeakers();
            Translator.Caption.HasMultipleSpeakers = false;
            Translator.Caption.CurrentSpeakerIndex = 0;
            Translator.Caption.PreviousSpeakerIndex = 0;
            Translator.Caption.RefreshPreviousDisplayLines();
            OverlayWindow?.RefreshAllVisualStyles();
            RefreshLiveMonitor();
            ShowToast("已重置声纹库，将重新识别当前视频中的说话人", SnackbarType.Success, 2);
        }

        private void ConsoleOverlayBtn_Click(object sender, RoutedEventArgs e)
        {
            if (OverlayWindow == null) OpenOverlayWindow();
            else CloseOverlayWindow();
        }

        private void ConsoleLockBtn_Click(object sender, RoutedEventArgs e)
        {
            if (OverlayWindow == null) OpenOverlayWindow();
            SetOverlayClickThrough(!Translator.Setting.OverlayWindow.ClickThrough);
        }

        private void ConsolePauseBtn_Click(object sender, RoutedEventArgs e) => TogglePauseTranslation();

        public void TogglePauseTranslation()
        {
            Translator.LogOnlyFlag = !Translator.LogOnlyFlag;
            Translator.ClearContexts();
            RefreshHeaderAndConsoleButtons();
        }

        public void OpenOverlayWindow()
        {
            if (OverlayWindow != null) return;

            OverlayWindow = new OverlayWindow();
            OverlayWindow.SizeChanged += (s, e) => WindowHandler.SaveState(OverlayWindow, Translator.Setting);
            OverlayWindow.LocationChanged += (s, e) => WindowHandler.SaveState(OverlayWindow, Translator.Setting);
            OverlayWindow.Closed += (s, e) =>
            {
                OverlayWindow = null;
                RefreshHeaderAndConsoleButtons();
            };

            double sw = SystemParameters.PrimaryScreenWidth;
            double sh = SystemParameters.PrimaryScreenHeight;
            var bound = WindowHandler.LoadState(OverlayWindow, Translator.Setting);
            int savedW = Math.Clamp(Translator.Setting.OverlayWindow.WindowWidth, 420, 1800);
            double fixedH = OverlayWindow.FixedCanvasHeight;

            if (bound.IsEmpty || bound.Width < 360 ||
                bound.Left < -50 || bound.Left > sw - 120 || bound.Top < -150 || bound.Top > sh - 80)
            {
                WindowHandler.RestoreState(OverlayWindow, new Rect(Math.Round((sw - savedW) / 2.0), Math.Round(sh * 0.88 - fixedH), savedW, fixedH));
            }
            else
            {
                // 兼容旧版保存的小高度，确保底边仍在原来习惯的位置
                double restoredTop = bound.Height < fixedH - 20
                    ? bound.Top + bound.Height - fixedH
                    : bound.Top;
                WindowHandler.RestoreState(OverlayWindow, new Rect(bound.Left, restoredTop, bound.Width, fixedH));
                Translator.Setting.OverlayWindow.WindowWidth = (int)Math.Round(bound.Width);
            }

            OverlayWindow.Show();
            RefreshHeaderAndConsoleButtons();
        }

        public void CloseOverlayWindow()
        {
            if (OverlayWindow == null) return;
            OverlayWindow.Close();
            OverlayWindow = null;
            RefreshHeaderAndConsoleButtons();
        }

        public void SetOverlayClickThrough(bool locked)
        {
            Translator.Setting.OverlayWindow.ClickThrough = locked;
            OverlayWindow?.ApplyClickThrough(locked);
            RefreshHeaderAndConsoleButtons();
            ShowToast(locked
                ? "悬浮窗已锁定穿透（鼠标不再误触，随时在本窗口点「穿透：已锁定」解锁）"
                : "悬浮窗已解锁，可直接拖动位置或滚轮调字号", SnackbarType.Info, 3);
        }

        public void SyncFromOverlayExternalChange()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                isInitializing = true;
                var ov = Translator.Setting.OverlayWindow;
                FontSizeSlider.Value = Math.Clamp(ov.FontSize, 10, 38);
                WidthSlider.Value = Math.Clamp(ov.WindowWidth, 420, 1600);
                OpacitySlider.Value = Math.Clamp(ov.Opacity, 0, 250);
                AlignCenterBtn.IsChecked = ov.CenterAlign;
                AlignLeftBtn.IsChecked = !ov.CenterAlign;
                ModeTransOnlyBtn.IsChecked = ov.OnlyMode == CaptionVisible.TranslationOnly;
                ModeBothBtn.IsChecked = ov.OnlyMode == CaptionVisible.Both;
                ModeOrigOnlyBtn.IsChecked = ov.OnlyMode == CaptionVisible.SubtitleOnly;
                isInitializing = false;
                UpdatePreviewBox();
                RefreshHeaderAndConsoleButtons();
            }));
        }

        #endregion

        #region 外观预览与色板

        private void BuildColorPalettes()
        {
            FontColorPalette.Children.Clear();
            foreach (var opt in FontColorOptions)
                FontColorPalette.Children.Add(CreateColorSwatch(opt.EnumVal, opt.Hex, opt.Name, isFont: true));

            BgColorPalette.Children.Clear();
            foreach (var opt in BgColorOptions)
                BgColorPalette.Children.Add(CreateColorSwatch(opt.EnumVal, opt.Hex, opt.Name, isFont: false));
        }

        private Border CreateColorSwatch(ColorEnum enumVal, string hex, string tooltip, bool isFont)
        {
            var outer = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Padding = new Thickness(2),
                Cursor = Cursors.Hand,
                Tag = enumVal,
                ToolTip = tooltip,
                Child = new Ellipse
                {
                    Fill = new SolidColorBrush((MediaColor)ColorConverter.ConvertFromString(hex)),
                    Stroke = new SolidColorBrush(MediaColor.FromArgb(110, 128, 140, 160)),
                    StrokeThickness = 1
                }
            };

            outer.MouseLeftButtonDown += (s, e) =>
            {
                if (isFont) Translator.Setting.OverlayWindow.FontColor = enumVal;
                else Translator.Setting.OverlayWindow.BackgroundColor = enumVal;
                RefreshPaletteSelection();
                ApplyAppearanceToOverlayAndPreview();
            };

            return outer;
        }

        private void RefreshPaletteSelection()
        {
            if (FontColorPalette == null || BgColorPalette == null) return;
            var accent = (Brush)FindResource("AccentBrush");
            var curFont = Translator.Setting.OverlayWindow.FontColor;
            foreach (Border b in FontColorPalette.Children)
                b.BorderBrush = (ColorEnum)b.Tag == curFont ? accent : Brushes.Transparent;

            var curBg = Translator.Setting.OverlayWindow.BackgroundColor;
            foreach (Border b in BgColorPalette.Children)
                b.BorderBrush = (ColorEnum)b.Tag == curBg ? accent : Brushes.Transparent;
        }

        private void AppearanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (isInitializing || FontSizeValText == null) return;

            var ov = Translator.Setting.OverlayWindow;
            ov.FontSize = (int)Math.Round(FontSizeSlider.Value);
            ov.FontStroke = Math.Round(StrokeSlider.Value * 2) / 2.0;
            ov.LineSpacing = Math.Round(LineSpacingSlider.Value * 20) / 20.0;
            ov.LetterSpacing = Math.Round(LetterSpacingSlider.Value * 2) / 2.0;
            int newW = (int)(Math.Round(WidthSlider.Value / 10.0) * 10);
            ov.WindowWidth = newW;
            ov.Opacity = (int)Math.Round(OpacitySlider.Value);
            ov.AutoHideSeconds = (int)Math.Round(AutoHideSlider.Value);

            OverlayWindow?.ApplyOverlayWidth(newW);
            ApplyAppearanceToOverlayAndPreview();
        }

        private void Bold_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int val))
            {
                Translator.Setting.OverlayWindow.FontBold = (FontBold)val;
                ApplyAppearanceToOverlayAndPreview();
            }
        }

        private void Align_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            Translator.Setting.OverlayWindow.CenterAlign = AlignCenterBtn.IsChecked == true;
            ApplyAppearanceToOverlayAndPreview();
        }

        private void DisplaySent_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int val))
            {
                Translator.Setting.DisplaySentences = val;
                if (Translator.Setting.NumContexts < val)
                    Translator.Setting.NumContexts = Math.Max(1, val);
                Translator.Caption.RefreshPreviousDisplayLines();
                UpdatePreviewBox();
            }
        }

        private void TransitionEffect_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && rb.Tag is string fx)
            {
                Translator.Setting.OverlayWindow.TransitionEffect = fx;
                PlayPreviewEntranceDemo(fx);
            }
        }

        private void PlayPreviewEntranceDemo(string fx)
        {
            if (PreviewAnimHost == null || PreviewSlideTx == null) return;
            if (string.Equals(fx, "None", StringComparison.OrdinalIgnoreCase))
            {
                PreviewAnimHost.BeginAnimation(OpacityProperty, null);
                PreviewAnimHost.Opacity = 1.0;
                PreviewSlideTx.BeginAnimation(TranslateTransform.YProperty, null);
                PreviewSlideTx.Y = 0;
                return;
            }
            if (string.Equals(fx, "Fade", StringComparison.OrdinalIgnoreCase))
            {
                PreviewSlideTx.BeginAnimation(TranslateTransform.YProperty, null);
                PreviewSlideTx.Y = 0;
                PreviewAnimHost.BeginAnimation(OpacityProperty,
                    new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(240), EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } });
                return;
            }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(240);
            PreviewAnimHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = ease });
            PreviewSlideTx.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation { From = 14.0, To = 0.0, Duration = dur, EasingFunction = ease });
        }

        private void AutoOpenOverlayToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            Translator.Setting.MainWindow.AutoOpenOverlay = AutoOpenOverlayToggle.IsChecked == true;
        }

        private void ResetOverlayPosBtn_Click(object sender, RoutedEventArgs e)
        {
            if (OverlayWindow == null) OpenOverlayWindow();
            if (OverlayWindow != null)
            {
                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                int w = Math.Clamp(Translator.Setting.OverlayWindow.WindowWidth, 420, 1600);
                double h = OverlayWindow.FixedCanvasHeight;
                OverlayWindow.Width = w;
                OverlayWindow.Height = h;
                OverlayWindow.Left = Math.Round((sw - w) / 2.0);
                OverlayWindow.Top = Math.Round(sh * 0.88 - h);
                OverlayWindow.SnapToHorizontalCenter();
                SetOverlayClickThrough(false);
                WindowHandler.SaveState(OverlayWindow, Translator.Setting);
                ShowToast("悬浮窗已吸附居中至屏幕下方并解锁", SnackbarType.Success, 2);
            }
        }

        private void ApplyAppearanceToOverlayAndPreview()
        {
            UpdatePreviewBox();
            OverlayWindow?.RefreshAllVisualStyles();
        }

        private void PreviewCanvasToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            previewCanvasLightOverride = previewCanvasLightOverride switch
            {
                null => !ThemeManager.IsCurrentLight,
                true => false,
                false => null
            };
            ApplyPreviewCanvasTheme();
        }

        private void ApplyPreviewCanvasTheme()
        {
            if (PreviewCanvasBorder == null) return;
            bool useLightCanvas = previewCanvasLightOverride ?? ThemeManager.IsCurrentLight;

            if (useLightCanvas)
            {
                PreviewCanvasBorder.Background = new LinearGradientBrush(
                    MediaColor.FromRgb(241, 245, 252),
                    MediaColor.FromRgb(220, 230, 245),
                    new Point(0, 0), new Point(1, 1));
                PreviewHintText.Foreground = new SolidColorBrush(MediaColor.FromRgb(71, 85, 105));
            }
            else
            {
                PreviewCanvasBorder.Background = new LinearGradientBrush(
                    MediaColor.FromRgb(14, 28, 51),
                    MediaColor.FromRgb(12, 21, 38),
                    new Point(0, 0), new Point(1, 1));
                PreviewHintText.Foreground = new SolidColorBrush(MediaColor.FromRgb(148, 163, 184));
            }

            if (PreviewCanvasToggleBtn != null)
            {
                PreviewCanvasToggleBtn.Content = previewCanvasLightOverride switch
                {
                    true => I18n.T("画布：亮底", "Canvas: Light"),
                    false => I18n.T("画布：暗底", "Canvas: Dark"),
                    null => I18n.T("画布：随主题", "Canvas: Auto")
                };
            }
        }

        private void UpdatePreviewBox()
        {
            if (PreviewBgBorder == null) return;
            ApplyPreviewCanvasTheme();
            var ov = Translator.Setting.OverlayWindow;

            FontSizeValText.Text = $"{ov.FontSize} px";
            StrokeValText.Text = $"{ov.FontStroke:0.0} px";
            LineSpacingValText.Text = $"{ov.LineSpacing:0.00}x";
            LetterSpacingValText.Text = $"{ov.LetterSpacing:0.0} px";
            WidthValText.Text = $"{ov.WindowWidth} px";
            int pct = (int)Math.Round(ov.Opacity / 250.0 * 100);
            OpacityValText.Text = pct == 0 ? I18n.T("0%（纯透明）", "0% (Transparent)") : $"{pct}%";
            AutoHideValText.Text = ov.AutoHideSeconds <= 0
                ? I18n.T("常驻不隐藏", "Always On")
                : I18n.T($"{ov.AutoHideSeconds} 秒", $"{ov.AutoHideSeconds} s");

            PreviewTransStroke.LineSpacing = Math.Clamp(ov.LineSpacing, 1.0, 2.2);
            PreviewTransStroke.LetterSpacing = Math.Clamp(ov.LetterSpacing, 0.0, 6.0);
            PreviewOrigStroke.LineSpacing = Math.Max(1.05, ov.LineSpacing - 0.05);
            PreviewOrigStroke.LetterSpacing = Math.Max(0.0, ov.LetterSpacing * 0.7);

            var fg = OverlayWindow.ResolveBrush(ov.FontColor);
            var fgColor = fg.Color;
            PreviewCurrRun.Foreground = fg;
            PreviewCurrRun.Text = I18n.T("当前正在说的字幕清晰高亮显示", "Active live subtitle highlighted cleanly");
            PreviewPrevRun.Foreground = new SolidColorBrush(MediaColor.FromArgb(165, fgColor.R, fgColor.G, fgColor.B));
            PreviewPrevRun.Text = Translator.Setting.DisplaySentences switch
            {
                >= 2 => I18n.T("上上句历史台词实时向上滚动\n上一句台词略微变暗便于区分\n", "Earlier subtitle scrolls smoothly upward\nPrevious subtitle softly dimmed for contrast\n"),
                1 => I18n.T("上一句台词略微变暗便于区分\n", "Previous subtitle softly dimmed for contrast\n"),
                _ => string.Empty
            };
            PreviewOrigText.Foreground = fg;

            var bgColor = OverlayWindow.ResolveBrush(ov.BackgroundColor).Color;
            PreviewBgBorder.Background = new SolidColorBrush(MediaColor.FromArgb((byte)Math.Clamp(ov.Opacity, 0, 255), bgColor.R, bgColor.G, bgColor.B));

            PreviewTransText.FontSize = Math.Min(26, Math.Max(13, ov.FontSize * 1.15));
            PreviewOrigText.FontSize = Math.Min(18, Math.Max(11, ov.FontSize * 0.85));
            PreviewTransStroke.StrokeThickness = ov.FontStroke;
            PreviewOrigStroke.StrokeThickness = ov.FontStroke;

            PreviewTransText.FontWeight = ov.FontBold >= FontBold.TranslationOnly ? FontWeights.Bold : FontWeights.Regular;
            PreviewOrigText.FontWeight = ov.FontBold == FontBold.Both ? FontWeights.Bold : FontWeights.Regular;

            var align = ov.CenterAlign ? TextAlignment.Center : TextAlignment.Left;
            PreviewTransText.TextAlignment = align;
            PreviewOrigText.TextAlignment = align;

            var transVis = ov.OnlyMode == CaptionVisible.SubtitleOnly ? Visibility.Collapsed : Visibility.Visible;
            var origVis = ov.OnlyMode == CaptionVisible.TranslationOnly ? Visibility.Collapsed : Visibility.Visible;
            PreviewTransText.Visibility = transVis;
            PreviewTransStroke.Visibility = transVis;
            PreviewOrigText.Visibility = origVis;
            PreviewOrigStroke.Visibility = origVis;
        }

        #endregion

        #region 引擎设置与连通测速

        private void EngineApiCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;
            if (EngineApiCombo.SelectedItem is string api)
            {
                Translator.Setting.ApiName = api;
                LoadSupportedTargetLanguages();
                SyncOpenAiFields();
                RefreshHeaderAndConsoleButtons();
            }
        }

        private void EngineTargetLangCombo_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            string? val = EngineTargetLangCombo.SelectedItem?.ToString() ?? EngineTargetLangCombo.Text;
            if (!string.IsNullOrWhiteSpace(val))
            {
                Translator.Setting.TargetLanguage = val.Trim();
                RefreshHeaderAndConsoleButtons();
            }
        }

        private void OpenAiField_Changed(object sender, TextChangedEventArgs e)
        {
            if (isInitializing) return;
            if (Translator.Setting["OpenAI"] is OpenAIConfig oc)
            {
                oc.ApiUrl = ApiUrlBox.Text.Trim();
                oc.ModelName = ModelNameBox.Text.Trim();
                if (!isApiKeyMasked)
                {
                    rawApiKeyCache = ApiKeyBox.Text.Trim();
                    oc.ApiKey = rawApiKeyCache;
                }
                RefreshHeaderAndConsoleButtons();
            }
        }

        private void ToggleKeyMaskBtn_Click(object sender, RoutedEventArgs e)
        {
            isApiKeyMasked = !isApiKeyMasked;
            ToggleKeyMaskBtn.Content = isApiKeyMasked ? "显示密钥" : "隐藏密钥";
            isInitializing = true;
            ApiKeyBox.Text = isApiKeyMasked ? MaskKey(rawApiKeyCache) : rawApiKeyCache;
            ApiKeyBox.IsReadOnly = isApiKeyMasked;
            isInitializing = false;
        }

        private void LegacyApiConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            if (legacySettingWindow != null && legacySettingWindow.IsLoaded)
            {
                legacySettingWindow.Activate();
                return;
            }
            legacySettingWindow = new SettingWindow();
            legacySettingWindow.Closed += (s, args) => legacySettingWindow = null;
            legacySettingWindow.Show();
        }

        private async void TestApiBtn_Click(object sender, RoutedEventArgs e)
        {
            TestApiBtn.IsEnabled = false;
            ApiTestResultText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            ApiTestResultText.Text = "正在发送测试请求...";
            var sw = Stopwatch.StartNew();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                string result = await TranslateAPI.TranslateFunction("Hello, how are you doing today?", cts.Token);
                sw.Stop();
                if (result.Contains("[错误]") || result.Contains("[ERROR]"))
                {
                    ApiTestResultText.Foreground = (Brush)FindResource("DangerBrush");
                    ApiTestResultText.Text = $"失败 ({sw.ElapsedMilliseconds}ms)：{result}";
                }
                else
                {
                    ApiTestResultText.Foreground = (Brush)FindResource("SuccessBrush");
                    ApiTestResultText.Text = $"连通成功 ({sw.ElapsedMilliseconds}ms) · 译文：{result.Trim()}";
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                ApiTestResultText.Foreground = (Brush)FindResource("DangerBrush");
                ApiTestResultText.Text = $"异常：{ex.Message}";
            }
            finally
            {
                TestApiBtn.IsEnabled = true;
            }
        }

        private void EngineMisc_Changed(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            Translator.Setting.ContextAware = ContextAwareToggle.IsChecked == true;
            Translator.Setting.MainWindow.LatencyShow = LatencyShowToggle.IsChecked == true;
        }

        private void CloseAction_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && rb.Tag is string mode)
            {
                bool toTray = string.Equals(mode, "tray", StringComparison.OrdinalIgnoreCase);
                Translator.Setting.MainWindow.MinimizeToTrayOnClose = toTray;
                RefreshHeaderAndConsoleButtons();
                ShowToast(toTray
                    ? I18n.T("已设为「后台驻留」：点关闭按钮将收进托盘继续出字幕", "Close action set to Minimize to Tray")
                    : I18n.T("已设为「直接退出」：点关闭按钮将直接关闭程序", "Close action set to Exit Directly"),
                    SnackbarType.Info, 3);
            }
        }

        #region 显卡硬件加速（自动区分核显/独显）与 API 用量统计

        private sealed record GpuComboOption(string ValueName, string Label)
        {
            public override string ToString() => Label;
        }

        private void SyncGpuControlsFromSetting()
        {
            if (AccelAutoBtn == null) return;
            string m = (Translator.Setting.MainWindow.AcceleratorMode ?? "Auto").ToLowerInvariant();
            AccelAutoBtn.IsChecked = m == "auto";
            AccelCudaBtn.IsChecked = m == "cuda";
            AccelVulkanBtn.IsChecked = m == "vulkan";
            AccelCpuBtn.IsChecked = m == "cpu";
            RefreshGpuAccelerationPanel();
        }

        private void RefreshGpuAccelerationPanel()
        {
            if (GpuDeviceCombo == null || GpuDetectedSummaryText == null) return;
            bool prevInit = isInitializing;
            isInitializing = true;
            try
            {
                var gpus = GpuAccelerator.DetectGpus();
                string savedName = Translator.Setting.MainWindow.SelectedGpuName ?? "Auto";
                string accelMode = Translator.Setting.MainWindow.AcceleratorMode ?? "Auto";
                string modelId = Translator.Setting.MainWindow.AsrEngine ?? "SenseVoice";

                var options = new List<GpuComboOption>();
                var autoBest = gpus.FirstOrDefault();
                string autoDesc = autoBest != null
                    ? I18n.T($"自动优先独显 → {autoBest.Name} [{autoBest.KindTag}]", $"Auto Prefer dGPU → {autoBest.Name} [{autoBest.KindTag}]")
                    : I18n.T("自动（未检测到物理显卡，使用 CPU）", "Auto (No physical GPU, using CPU)");
                options.Add(new GpuComboOption("Auto", autoDesc));
                foreach (var g in gpus)
                    options.Add(new GpuComboOption(g.Name, g.DisplayText));

                GpuDeviceCombo.ItemsSource = options;
                var sel = options.FirstOrDefault(o => string.Equals(o.ValueName, savedName, StringComparison.OrdinalIgnoreCase)) ?? options[0];
                GpuDeviceCombo.SelectedItem = sel;

                var (_, targetGpu, reason) = GpuAccelerator.ResolveEffectiveBackend(accelMode, savedName, modelId);
                string activeLabel = Translator.LocalAsr.ActiveComputeLabel;
                GpuActiveBackendBadge.Text = I18n.T($"当前：{activeLabel}", $"Active: {activeLabel}");

                if (gpus.Count > 0)
                {
                    var topGpu = gpus[0];
                    string listText = string.Join("\n", gpus.Select((g, i) => $"{i + 1}. {g.DisplayText}"));
                    string fullTip = I18n.T(
                        $"已识别 {gpus.Count} 张物理显卡（已自动剔除虚拟显示器）：\n{listText}\n\n当前状态：{reason}\n加速插件仅解压到软件目录 runtimes/ 下，不修改系统驱动。",
                        $"Detected {gpus.Count} physical GPU(s) (virtual displays filtered):\n{listText}\n\nStatus: {reason}");
                    GpuDetectedSummaryText.Text = I18n.T(
                        $"{topGpu.Name} [{topGpu.KindTag}] · 共 {gpus.Count} 张物理卡",
                        $"{topGpu.Name} [{topGpu.KindTag}] · {gpus.Count} GPU(s)");
                    GpuDetectedSummaryText.ToolTip = fullTip;
                    if (GpuHelpBadge != null) GpuHelpBadge.ToolTip = fullTip;
                }
                else
                {
                    GpuDetectedSummaryText.Text = I18n.T("未检测到物理显卡 · CPU 模式", "No physical GPU · CPU mode");
                }

                bool hasNvidia = gpus.Any(g => g.Vendor == GpuVendor.Nvidia);
                bool cudaInstalled = GpuAccelerator.IsCudaRuntimeInstalled();
                bool vulkanInstalled = GpuAccelerator.IsVulkanRuntimeInstalled();

                InstallCudaPackBtn.Visibility = hasNvidia ? Visibility.Visible : Visibility.Collapsed;
                InstallCudaPackBtn.Content = cudaInstalled
                    ? (GpuAccelerator.IsCudaDllActiveInCurrentProcess
                        ? I18n.T("CUDA 已启用", "CUDA Active")
                        : I18n.T("CUDA 已就绪(重启生效)", "CUDA Ready (Restart)"))
                    : I18n.T($"CUDA {Math.Max(12, GpuAccelerator.DetectedNvidiaCudaMajor)} 加速插件", $"CUDA {Math.Max(12, GpuAccelerator.DetectedNvidiaCudaMajor)} Plugin");
                InstallCudaPackBtn.IsEnabled = !cudaInstalled && !isDownloadingGpuPack;

                InstallVulkanPackBtn.Content = vulkanInstalled
                    ? (VulkanWhisperRunner.IsGgmlModelDownloaded()
                        ? I18n.T("Vulkan 已就绪", "Vulkan Ready")
                        : I18n.T("补下 Vulkan 模型", "Get Vulkan Model"))
                    : I18n.T("全卡 Vulkan 插件", "Vulkan Plugin");
                InstallVulkanPackBtn.IsEnabled = !(vulkanInstalled && VulkanWhisperRunner.IsGgmlModelDownloaded()) && !isDownloadingGpuPack;
            }
            finally
            {
                isInitializing = prevInit;
            }
        }

        private void AccelMode_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing) return;
            if (sender is RadioButton rb && rb.Tag is string mode)
            {
                Translator.Setting.MainWindow.AcceleratorMode = mode;
                Translator.ReloadHardwareAcceleration();
                RefreshGpuAccelerationPanel();
                RefreshHeaderAndConsoleButtons();

                if (mode == "Cuda" && !GpuAccelerator.IsCudaRuntimeInstalled())
                    ShowToast(I18n.T("请点击右侧「安装 CUDA」下载 NVIDIA 加速包，装完重启软件即全模型跑满 GPU", "Click 'Install CUDA' on the right to download NVIDIA acceleration pack"), SnackbarType.Info, 4);
                else if (mode == "Cuda" && !GpuAccelerator.IsCudaDllActiveInCurrentProcess)
                    ShowToast(I18n.T("CUDA 加速包已就绪，重启软件后立即切换至 NVIDIA GPU 运行", "CUDA pack ready — restart app to activate NVIDIA GPU"), SnackbarType.Success, 4);
                else if (mode == "Vulkan" && !GpuAccelerator.IsVulkanRuntimeInstalled())
                    ShowToast(I18n.T("请点击右侧「安装全卡 Vulkan」（支持 AMD / Intel / NVIDIA）并切换 Whisper 旗舰模型", "Click 'Install Vulkan GPU' for AMD/Intel/NVIDIA acceleration"), SnackbarType.Info, 4);
                else
                    ShowToast(I18n.T($"硬件加速已切换为「{rb.Content}」({Translator.LocalAsr.ActiveComputeLabel})", $"Accelerator switched to {mode} ({Translator.LocalAsr.ActiveComputeLabel})"), SnackbarType.Success, 3);
            }
        }

        private void GpuDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;
            if (GpuDeviceCombo.SelectedItem is GpuComboOption opt)
            {
                Translator.Setting.MainWindow.SelectedGpuName = opt.ValueName;
                Translator.ReloadHardwareAcceleration();
                RefreshGpuAccelerationPanel();
                RefreshHeaderAndConsoleButtons();
                ShowToast(I18n.T($"目标显卡已设为：{opt.Label}", $"Target GPU set to: {opt.Label}"), SnackbarType.Info, 3);
            }
        }

        private async void InstallCudaPackBtn_Click(object sender, RoutedEventArgs e)
        {
            if (isDownloadingGpuPack || isDownloadingModel) return;
            isDownloadingGpuPack = true;
            InstallCudaPackBtn.IsEnabled = false;
            InstallVulkanPackBtn.IsEnabled = false;
            int cudaVer = Math.Max(12, GpuAccelerator.DetectedNvidiaCudaMajor);
            var ct = ShowDownloadModal(
                I18n.T($"正在下载：NVIDIA CUDA {cudaVer}.x 绿色加速插件", $"Downloading: NVIDIA CUDA {cudaVer}.x Plugin"),
                I18n.T("正在连接镜像源下载加速库（约 467 MB）...", "Connecting to download CUDA runtime (~467 MB)..."));
            try
            {
                await GpuAccelerator.DownloadAndInstallCudaRuntimeAsync((msg, pct) =>
                {
                    UpdateDownloadModal(msg, pct);
                }, ct);
                Translator.Setting.MainWindow.AcceleratorMode = "Cuda";
                SyncGpuControlsFromSetting();
                ShowToast(I18n.T("NVIDIA CUDA 加速插件已就绪！请重启软件以立即启用独显加速", "NVIDIA CUDA plugin ready! Restart ShunSheng to enable GPU"), SnackbarType.Success, 5);
            }
            catch (OperationCanceledException)
            {
                ShowToast(I18n.T("已取消 CUDA 插件下载，下次点击可续传", "CUDA download cancelled (resumable)"), SnackbarType.Info, 4);
            }
            catch (Exception ex)
            {
                string friendly = ResilientDownloader.FormatFriendlyError(ex);
                ShowToast(I18n.T($"CUDA 加速插件下载失败：{friendly}", $"CUDA plugin failed: {friendly}"), SnackbarType.Error, 5);
            }
            finally
            {
                isDownloadingGpuPack = false;
                HideDownloadModal();
                RefreshGpuAccelerationPanel();
            }
        }

        private async void InstallVulkanPackBtn_Click(object sender, RoutedEventArgs e)
        {
            if (isDownloadingGpuPack || isDownloadingModel) return;
            isDownloadingGpuPack = true;
            InstallCudaPackBtn.IsEnabled = false;
            InstallVulkanPackBtn.IsEnabled = false;
            var ct = ShowDownloadModal(
                I18n.T("正在下载：全品牌 Vulkan GPU 加速插件", "Downloading: Cross-Vendor Vulkan GPU Plugin"),
                I18n.T("正在连接下载 Vulkan 推理引擎与加速权重...", "Connecting to download Vulkan runtime & weights..."));
            try
            {
                if (!GpuAccelerator.IsVulkanRuntimeInstalled())
                {
                    await GpuAccelerator.DownloadAndInstallVulkanRuntimeAsync((msg, pct) =>
                    {
                        UpdateDownloadModal(msg, pct * 0.4);
                    }, ct);
                }
                if (!VulkanWhisperRunner.IsGgmlModelDownloaded())
                {
                    await AsrModelCatalog.DownloadVulkanGgmlTurboAsync((msg, pct) =>
                    {
                        UpdateDownloadModal(msg, 40 + pct * 0.6);
                    }, ct);
                }
                Translator.Setting.MainWindow.AcceleratorMode = "Vulkan";
                Translator.Setting.MainWindow.AsrEngine = "WhisperTurbo";
                Translator.ReloadHardwareAcceleration();
                SyncGpuControlsFromSetting();
                BuildModelLibraryCards();
                RefreshHeaderAndConsoleButtons();
                ShowToast(I18n.T("全品牌 Vulkan GPU 加速已就绪并切换至 Whisper 旗舰！", "Vulkan GPU acceleration is live with Whisper Large-v3-Turbo!"), SnackbarType.Success, 4);
            }
            catch (OperationCanceledException)
            {
                ShowToast(I18n.T("已取消 Vulkan 插件下载，下次点击可续传", "Vulkan download cancelled (resumable)"), SnackbarType.Info, 4);
            }
            catch (Exception ex)
            {
                string friendly = ResilientDownloader.FormatFriendlyError(ex);
                ShowToast(I18n.T($"Vulkan 加速插件下载失败：{friendly}", $"Vulkan plugin failed: {friendly}"), SnackbarType.Error, 5);
            }
            finally
            {
                isDownloadingGpuPack = false;
                HideDownloadModal();
                RefreshGpuAccelerationPanel();
            }
        }

        private void OnApiUsageChanged(UsageSnapshot snap)
        {
            Dispatcher.BeginInvoke(new Action(() => RefreshApiUsageDisplay(snap)));
        }

        private void OnApiBudgetExceeded(double todayCost, double budget)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowToast(I18n.T(
                    $"API 消耗提醒：今日等效金额已达 {ApiUsageTracker.FormatCny(todayCost)}（超过预警线 ¥{budget:0.##}）",
                    $"API Budget Alert: Today's equivalent cost reached {ApiUsageTracker.FormatCny(todayCost)} (limit ¥{budget:0.##})"),
                    SnackbarType.Warning, 6);
            }));
        }

        private void RefreshApiUsageDisplay(UsageSnapshot snap)
        {
            if (ConsoleUsageText == null || UsageTodayCostText == null) return;

            long todayTotal = snap.TodayPromptTokens + snap.TodayCompletionTokens;
            int cachePct = snap.TodayPromptTokens > 0
                ? (int)Math.Round(snap.TodayCacheHitTokens * 100.0 / snap.TodayPromptTokens)
                : 0;

            ConsoleUsageText.Text = I18n.T(
                $"API 今日 {ApiUsageTracker.FormatTokens(todayTotal)} · {ApiUsageTracker.FormatCny(snap.TodayCostCny)}",
                $"API Today {ApiUsageTracker.FormatTokens(todayTotal)} · {ApiUsageTracker.FormatCny(snap.TodayCostCny)}");

            bool overBudget = snap.DailyBudgetCny > 0 && snap.TodayCostCny >= snap.DailyBudgetCny;
            ConsoleUsageBadge.Background = (Brush)FindResource(overBudget ? "BgWarnBtnBrush" : "BgBadgeBrush");
            ConsoleUsageText.Foreground = (Brush)FindResource(overBudget ? "TextWarnBrush" : "TextBadgeBrush");
            ConsoleUsageBadge.ToolTip = I18n.T(
                $"模型：{snap.LastModelName}\n本次：{ApiUsageTracker.FormatTokens(snap.SessionTokens)} tokens ({ApiUsageTracker.FormatCny(snap.SessionCostCny)})\n今日：{ApiUsageTracker.FormatTokens(todayTotal)} tokens (缓存命中 {cachePct}%) ≈ {ApiUsageTracker.FormatCny(snap.TodayCostCny)} ({ApiUsageTracker.FormatUsdFromCny(snap.TodayCostCny)})\n累计：{ApiUsageTracker.FormatTokens(snap.TotalTokens)} tokens ≈ {ApiUsageTracker.FormatCny(snap.TotalCostCny)}\n点击前往「引擎设置」调整预警线",
                $"Model: {snap.LastModelName}\nSession: {ApiUsageTracker.FormatTokens(snap.SessionTokens)} ({ApiUsageTracker.FormatCny(snap.SessionCostCny)})\nToday: {ApiUsageTracker.FormatTokens(todayTotal)} (Cache {cachePct}%) ≈ {ApiUsageTracker.FormatCny(snap.TodayCostCny)} ({ApiUsageTracker.FormatUsdFromCny(snap.TodayCostCny)})\nAll-time: {ApiUsageTracker.FormatTokens(snap.TotalTokens)} ≈ {ApiUsageTracker.FormatCny(snap.TotalCostCny)}");

            UsageSessionCostText.Text = $"{ApiUsageTracker.FormatCny(snap.SessionCostCny)} ({ApiUsageTracker.FormatUsdFromCny(snap.SessionCostCny)})";
            UsageSessionDetailText.Text = I18n.T(
                $"{ApiUsageTracker.FormatTokens(snap.SessionTokens)} tokens · {snap.SessionRequests} 次",
                $"{ApiUsageTracker.FormatTokens(snap.SessionTokens)} tokens · {snap.SessionRequests} calls");

            UsageTodayCostText.Text = $"{ApiUsageTracker.FormatCny(snap.TodayCostCny)} ({ApiUsageTracker.FormatUsdFromCny(snap.TodayCostCny)})";
            UsageTodayCostText.Foreground = (Brush)FindResource(overBudget ? "TextWarnBrush" : "TextPrimaryBrush");
            UsageTodayDetailText.Text = I18n.T(
                $"{ApiUsageTracker.FormatTokens(todayTotal)} tokens · 缓存 {cachePct}%",
                $"{ApiUsageTracker.FormatTokens(todayTotal)} tokens · cache {cachePct}%");

            UsageTotalCostText.Text = $"{ApiUsageTracker.FormatCny(snap.TotalCostCny)} ({ApiUsageTracker.FormatUsdFromCny(snap.TotalCostCny)})";
            UsageTotalDetailText.Text = I18n.T(
                $"{ApiUsageTracker.FormatTokens(snap.TotalTokens)} tokens · {snap.TotalRequests} 次",
                $"{ApiUsageTracker.FormatTokens(snap.TotalTokens)} tokens · {snap.TotalRequests} calls");

            if (DailyBudgetBox != null && !DailyBudgetBox.IsKeyboardFocused)
                DailyBudgetBox.Text = snap.DailyBudgetCny.ToString("0.##");
        }

        private void ConsoleUsageBadge_Click(object sender, MouseButtonEventArgs e)
        {
            SwitchToTab("engine");
        }

        private void DailyBudgetBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (double.TryParse(DailyBudgetBox.Text.Trim(), out double val) && val >= 0)
            {
                ApiUsageTracker.SetDailyBudgetCny(val);
                ShowToast(val > 0
                    ? I18n.T($"已设置今日 API 消耗预警线为 ¥{val:0.##}", $"Daily API alert set to ¥{val:0.##}")
                    : I18n.T("已关闭每日 API 消耗预警", "Daily API budget alert disabled"),
                    SnackbarType.Info, 2);
            }
            else
            {
                DailyBudgetBox.Text = ApiUsageTracker.GetSnapshot().DailyBudgetCny.ToString("0.##");
            }
        }

        private void ResetTodayUsageBtn_Click(object sender, RoutedEventArgs e)
        {
            ApiUsageTracker.ResetToday();
            ShowToast(I18n.T("已重置今日 API 用量统计", "Today's API usage reset"), SnackbarType.Info, 2);
        }

        private void ResetAllUsageBtn_Click(object sender, RoutedEventArgs e)
        {
            ApiUsageTracker.ResetAll();
            ShowToast(I18n.T("已清空全部 API 消耗统计", "All API usage stats cleared"), SnackbarType.Info, 2);
        }

        #endregion

        private void NumContextSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (isInitializing || NumContextValText == null) return;
            int v = (int)Math.Round(NumContextSlider.Value);
            Translator.Setting.NumContexts = v;
            NumContextValText.Text = $"{v} 句";
            if (Translator.Setting.DisplaySentences > v)
                Translator.Setting.DisplaySentences = v;
        }

        private void PromptEditorBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isInitializing) return;
            Translator.Setting.Prompt = PromptEditorBox.Text;
            isInitializing = true;
            SyncPresetButtonsFromPrompt(PromptEditorBox.Text);
            isInitializing = false;
        }

        #endregion

        #region 历史记录视图

        private void OnTranslationLogged()
        {
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (NavHistory?.IsChecked == true)
                        await LoadHistoryAsync();
                }
                catch { }
            }));
        }

        private async Task LoadHistoryAsync()
        {
            try
            {
                var data = await SQLiteHistoryLogger.LoadHistoryAsync(historyPage, 30, historySearch);
                historyMaxPage = data.Item2 > 0 ? data.Item2 : 1;
                if (historyPage > historyMaxPage) historyPage = historyMaxPage;

                await Dispatcher.InvokeAsync(() =>
                {
                    HistoryGrid.ItemsSource = data.Item1;
                    HistoryPageText.Text = $"{historyPage} / {historyMaxPage}";
                });
            }
            catch { }
        }

        private async void HistorySearchBtn_Click(object sender, RoutedEventArgs e)
        {
            historySearch = HistorySearchInput.Text.Trim();
            historyPage = 1;
            await LoadHistoryAsync();
        }

        private void HistorySearchInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) HistorySearchBtn_Click(sender, e);
        }

        private async void HistoryRefreshBtn_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync();

        private async void HistoryPrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (historyPage > 1) { historyPage--; await LoadHistoryAsync(); }
        }

        private async void HistoryNextPage_Click(object sender, RoutedEventArgs e)
        {
            if (historyPage < historyMaxPage) { historyPage++; await LoadHistoryAsync(); }
        }

        private void RefreshHistoryRecordingBar()
        {
            if (HistoryRecToggleBtn == null || HistoryRecStatusText == null) return;
            bool rec = Translator.Setting?.MainWindow?.EnableHistoryRecording == true;
            HistoryRecToggleBtn.Content = rec
                ? I18n.T("暂停记录", "Pause Recording")
                : I18n.T("开始记录", "Start Recording");
            HistoryRecToggleBtn.Style = (Style)FindResource(rec ? "ModernWarnBtnStyle" : "ModernPrimaryBtnStyle");
            HistoryRecDot.Fill = (Brush)FindResource(rec ? "SuccessBrush" : "TextMutedBrush");
            HistoryRecStatusText.Text = rec
                ? I18n.T("正在记录", "Recording ON")
                : I18n.T("记录已暂停", "Recording Paused");
            if (HistoryExportTxtBtn != null)
                HistoryExportTxtBtn.Content = I18n.T("导出 TXT", "Export TXT");
        }

        private void HistoryRecToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            bool next = !Translator.Setting.MainWindow.EnableHistoryRecording;
            Translator.Setting.MainWindow.EnableHistoryRecording = next;
            RefreshHistoryRecordingBar();
            ShowToast(next
                ? I18n.T("已开始历史记录归档，可随时导出逐字稿", "History recording started")
                : I18n.T("已暂停历史记录，后续对话不再写入本地硬盘", "History recording paused"),
                next ? SnackbarType.Success : SnackbarType.Info, 2);
        }

        private async void HistoryExportTxtBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "TXT 文本 (*.txt)|*.txt|All Files (*.*)|*.*",
                DefaultExt = ".txt",
                FileName = $"ShunSheng_Transcript_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    var all = await SQLiteHistoryLogger.LoadHistoryAsync(1, 50000, historySearch);
                    var sb = new System.Text.StringBuilder();
                    foreach (var row in all.Item1.AsEnumerable().Reverse())
                    {
                        sb.AppendLine($"[{row.Timestamp}]");
                        if (!string.IsNullOrWhiteSpace(row.SourceText))
                            sb.AppendLine($"  Source: {row.SourceText}");
                        if (!string.IsNullOrWhiteSpace(row.TranslatedText) && row.TranslatedText != "N/A")
                            sb.AppendLine($"  Trans : {row.TranslatedText}");
                        sb.AppendLine();
                    }
                    await System.IO.File.WriteAllTextAsync(dlg.FileName, sb.ToString(), System.Text.Encoding.UTF8);
                    ShowToast(I18n.T($"已导出文本记录：{dlg.FileName}", $"Exported transcript: {dlg.FileName}"), SnackbarType.Success, 3);
                }
                catch (Exception ex)
                {
                    ShowToast(I18n.T($"导出失败：{ex.Message}", $"Export failed: {ex.Message}"), SnackbarType.Error, 3);
                }
            }
        }

        private async void HistoryExportBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "CSV 表格 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                DefaultExt = ".csv",
                FileName = $"subtitles_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.csv"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    await SQLiteHistoryLogger.ExportToCSV(dlg.FileName);
                    ShowToast($"已导出历史记录：{dlg.FileName}", SnackbarType.Success, 3);
                }
                catch (Exception ex)
                {
                    ShowToast($"导出失败：{ex.Message}", SnackbarType.Error, 3);
                }
            }
        }

        private void HistoryClearRequestBtn_Click(object sender, RoutedEventArgs e)
        {
            HistoryClearConfirmBar.Visibility = Visibility.Visible;
        }

        private void HistoryClearCancel_Click(object sender, RoutedEventArgs e)
        {
            HistoryClearConfirmBar.Visibility = Visibility.Collapsed;
        }

        private async void HistoryClearConfirm_Click(object sender, RoutedEventArgs e)
        {
            HistoryClearConfirmBar.Visibility = Visibility.Collapsed;
            historyPage = 1;
            await SQLiteHistoryLogger.ClearHistory();
            await LoadHistoryAsync();
            ShowToast("已清空全部历史翻译记录", SnackbarType.Success, 2);
        }

        #endregion
    }
}
