using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.utils;
using LiveCaptionsTranslator.Utils;
using ColorEnum = LiveCaptionsTranslator.Utils.Color;
using MediaColor = System.Windows.Media.Color;

namespace LiveCaptionsTranslator
{
    public partial class OverlayWindow : Window
    {
        public const double FixedCanvasHeight = 320.0;

        private static readonly Dictionary<ColorEnum, SolidColorBrush> ColorMap = new()
        {
            { ColorEnum.White, new SolidColorBrush(MediaColor.FromRgb(255, 255, 255)) },
            { ColorEnum.Yellow, new SolidColorBrush(MediaColor.FromRgb(253, 224, 71)) },
            { ColorEnum.LimeGreen, new SolidColorBrush(MediaColor.FromRgb(74, 222, 128)) },
            { ColorEnum.Aqua, new SolidColorBrush(MediaColor.FromRgb(103, 232, 249)) },
            { ColorEnum.Blue, new SolidColorBrush(MediaColor.FromRgb(96, 165, 250)) },
            { ColorEnum.DeepPink, new SolidColorBrush(MediaColor.FromRgb(244, 114, 182)) },
            { ColorEnum.Red, new SolidColorBrush(MediaColor.FromRgb(248, 113, 113)) },
            { ColorEnum.Black, new SolidColorBrush(MediaColor.FromRgb(10, 14, 22)) },
        };

        private static readonly MediaColor[] SpeakerOverlayColors =
        {
            MediaColor.FromRgb(255, 255, 255), // A: 纯白
            MediaColor.FromRgb(253, 224, 71),  // B: 暖黄
            MediaColor.FromRgb(110, 231, 183), // C: 薄荷青
            MediaColor.FromRgb(249, 168, 212), // D: 柔粉
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const double CenterSnapEngagePx = 22.0;
        private const double CenterSnapReleasePx = 28.0;

        private CaptionVisible onlyMode = CaptionVisible.TranslationOnly;
        private readonly DispatcherTimer autoHideTimer = new();
        private readonly DispatcherTimer hoverPollTimer = new();
        private bool isAutoHidden = false;
        private bool isFadingOut = false;
        private bool hasReceivedRealCaption = false;
        private bool isPointerInsideOverlay = false;

        // 自定义拖动 + 居中磁吸状态
        private bool isDraggingWindow = false;
        private bool isSnappedToCenter = false;
        private POINT dragStartCursor;
        private double dragStartLeft;
        private double dragStartTop;

        // 精确按 TurnId 控制入画特效：每句话仅播一次，同句流式续写绝不重播、绝不闪烁！
        private long lastAnimatedSentenceId = -1;
        private string lastDisplayedPrevText = string.Empty;

        private static string ReadyHint => I18n.T(
            "瞬声同译已就绪 · 拖动可居中吸附 / 左右边可拉宽",
            "ShunSheng Ready · Drag to snap center / resize edges");
        private static string UnlockedHint => I18n.T(
            "已解锁 · 拖动可居中吸附 / 左右边可拉宽",
            "Unlocked · Drag to snap center / resize edges");

        private static bool IsPlaceholderHint(string? txt)
        {
            if (string.IsNullOrWhiteSpace(txt)) return false;
            return txt.Contains("拖动可居中吸附") || txt.Contains("Drag to snap center");
        }

        public static SolidColorBrush ResolveBrush(ColorEnum color) =>
            ColorMap.TryGetValue(color, out var b) ? b : Brushes.White;

        public CaptionVisible OnlyMode
        {
            get => onlyMode;
            set
            {
                onlyMode = value;
                Translator.Setting.OverlayWindow.OnlyMode = value;
                ApplyOnlyModeVisual();
            }
        }

        public OverlayWindow()
        {
            InitializeComponent();
            Height = FixedCanvasHeight;

            Loaded += (s, e) =>
            {
                Translator.Caption.PropertyChanged += Caption_PropertyChanged;
                ApplyClickThrough(Translator.Setting.OverlayWindow.ClickThrough);
                SyncTextFromCaption(allowEntranceAnim: false);
                hoverPollTimer.Start();
            };
            Unloaded += (s, e) =>
            {
                hoverPollTimer.Stop();
                Translator.Caption.PropertyChanged -= Caption_PropertyChanged;
            };

            hoverPollTimer.Interval = TimeSpan.FromMilliseconds(80);
            hoverPollTimer.Tick += HoverPollTimer_Tick;

            RefreshAllVisualStyles();
            SetHoverChromeVisible(false);

            autoHideTimer.Tick += AutoHideTimer_Tick;
            if (Translator.Caption != null && string.IsNullOrWhiteSpace(Translator.Caption.OverlayCurrentTranslation))
            {
                Translator.Caption.OverlayCurrentTranslation = ReadyHint;
            }
        }

        public void RefreshAllVisualStyles()
        {
            var ov = Translator.Setting.OverlayWindow;

            OriginalCaption.FontWeight = ov.FontBold == Utils.FontBold.Both ? FontWeights.Bold : FontWeights.Regular;
            TranslatedCaption.FontWeight = ov.FontBold >= Utils.FontBold.TranslationOnly ? FontWeights.Bold : FontWeights.Regular;
            PreviousCaptionText.FontWeight = ov.FontBold >= Utils.FontBold.TranslationOnly ? FontWeights.SemiBold : FontWeights.Regular;

            OriginalCaptionDecorator.StrokeThickness = ov.FontStroke;
            TranslatedCaptionDecorator.StrokeThickness = ov.FontStroke;
            PreviousCaptionDecorator.StrokeThickness = ov.FontStroke;

            double ls = Math.Clamp(ov.LineSpacing, 1.0, 2.2);
            double cs = Math.Clamp(ov.LetterSpacing, 0.0, 8.0);
            TranslatedCaptionDecorator.LineSpacing = ls;
            TranslatedCaptionDecorator.LetterSpacing = cs;
            PreviousCaptionDecorator.LineSpacing = ls;
            PreviousCaptionDecorator.LetterSpacing = cs;
            OriginalCaptionDecorator.LineSpacing = Math.Max(1.05, ls - 0.05);
            OriginalCaptionDecorator.LetterSpacing = Math.Max(0.0, cs * 0.7);

            var fg = ResolveBrush(ov.FontColor);
            OriginalCaption.Foreground = fg;
            ApplySpeakerColors();

            var bgColor = ResolveBrush(ov.BackgroundColor).Color;
            // 不透明度拉到 0（纯透明）时保留 alpha=2，肉眼不可见但能保证 WPF 捕获鼠标悬停和拖动
            byte effectiveAlpha = ov.Opacity <= 0 ? (byte)2 : (byte)Math.Clamp(ov.Opacity, 2, 255);
            BorderBackground.Background = new SolidColorBrush(MediaColor.FromArgb(
                effectiveAlpha, bgColor.R, bgColor.G, bgColor.B));

            OriginalCaption.FontSize = Math.Clamp(ov.FontSize, 10, 40);
            TranslatedCaption.FontSize = (int)(OriginalCaption.FontSize * 1.25);
            PreviousCaptionText.FontSize = Math.Max(11, (int)(TranslatedCaption.FontSize * 0.90));

            Title = I18n.T("瞬声同译 · 悬浮字幕", "ShunSheng · Overlay");
            var align = ov.CenterAlign ? TextAlignment.Center : TextAlignment.Left;
            TranslatedCaption.TextAlignment = align;
            PreviousCaptionText.TextAlignment = align;
            OriginalCaption.TextAlignment = align;
            if (AlignChipBtn != null)
                AlignChipBtn.Content = ov.CenterAlign ? I18n.T("居中", "Center") : I18n.T("左对齐", "Left");
            if (SnapCenterChipBtn != null) SnapCenterChipBtn.Content = I18n.T("吸附居中", "Snap");
            if (OpacityDecChipBtn != null) OpacityDecChipBtn.Content = I18n.T("淡底", "Dim-");
            if (OpacityIncChipBtn != null) OpacityIncChipBtn.Content = I18n.T("深底", "Dim+");
            if (AppearanceChipBtn != null) AppearanceChipBtn.Content = I18n.T("外观", "Style");
            if (LockChipBtn != null) LockChipBtn.Content = I18n.T("锁定穿透", "Lock");

            if (!hasReceivedRealCaption && Translator.Caption != null && IsPlaceholderHint(Translator.Caption.OverlayCurrentTranslation))
            {
                Translator.Caption.OverlayCurrentTranslation = ReadyHint;
            }

            onlyMode = ov.OnlyMode;
            ApplyOnlyModeVisual();

            PreviousCaptionDecorator.InvalidateMeasure();
            PreviousCaptionDecorator.InvalidateVisual();
            TranslatedCaptionDecorator.InvalidateMeasure();
            TranslatedCaptionDecorator.InvalidateVisual();
            OriginalCaptionDecorator.InvalidateMeasure();
            OriginalCaptionDecorator.InvalidateVisual();
        }

        /// <summary>
        /// 按指定宽度对称伸缩悬浮字幕栏（若已居中则保持严格居中屏幕中线）
        /// </summary>
        public void ApplyOverlayWidth(int newWidth)
        {
            double clamped = Math.Clamp(newWidth, MinWidth, MaxWidth);
            if (Math.Abs(Width - clamped) < 0.5) return;

            double oldCenter = Left + Width / 2.0;
            double monitorCenter = GetCurrentMonitorCenterX();
            bool nearCenter = Math.Abs(oldCenter - monitorCenter) <= CenterSnapEngagePx;

            Width = clamped;
            Left = nearCenter ? Math.Round(monitorCenter - clamped / 2.0) : Math.Round(oldCenter - clamped / 2.0);
        }

        public void SnapToHorizontalCenter()
        {
            double monitorCenter = GetCurrentMonitorCenterX();
            Left = Math.Round(monitorCenter - Width / 2.0);
            ShowCenterSnapFlash();
        }

        private double GetCurrentMonitorCenterX()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
                    {
                        double dpiX = VisualTreeHelper.GetDpi(this).DpiScaleX;
                        if (dpiX <= 0) dpiX = 1.0;
                        double workLeft = mi.rcWork.Left / dpiX;
                        double workRight = mi.rcWork.Right / dpiX;
                        return (workLeft + workRight) / 2.0;
                    }
                }
            }
            catch { }
            return SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width / 2.0;
        }

        private void ShowCenterSnapFlash()
        {
            if (CenterSnapIndicator == null) return;
            CenterSnapIndicator.Visibility = Visibility.Visible;
            CenterSnapIndicator.BeginAnimation(OpacityProperty, null);
            var anim = new DoubleAnimation
            {
                From = 1.0,
                To = 0.0,
                BeginTime = TimeSpan.FromMilliseconds(450),
                Duration = TimeSpan.FromMilliseconds(260)
            };
            anim.Completed += (s, e) =>
            {
                if (!isDraggingWindow) CenterSnapIndicator.Visibility = Visibility.Collapsed;
            };
            CenterSnapIndicator.BeginAnimation(OpacityProperty, anim);
        }

        private void ApplyOnlyModeVisual()
        {
            bool showTrans = onlyMode != CaptionVisible.SubtitleOnly;
            bool showOrig = onlyMode != CaptionVisible.TranslationOnly;

            CurrentCaptionHost.Visibility = showTrans ? Visibility.Visible : Visibility.Collapsed;
            PreviousCaptionHost.Visibility = showTrans && !string.IsNullOrWhiteSpace(PreviousCaptionText.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            OriginalCaptionCard.Visibility = showOrig ? Visibility.Visible : Visibility.Collapsed;

            if (OnlyModeChipBtn != null)
            {
                OnlyModeChipBtn.Content = onlyMode switch
                {
                    CaptionVisible.TranslationOnly => I18n.T("仅译文", "Trans"),
                    CaptionVisible.SubtitleOnly => I18n.T("仅原文", "Source"),
                    _ => I18n.T("双语", "Dual")
                };
            }
        }

        private void ApplySpeakerColors()
        {
            var fg = ResolveBrush(Translator.Setting.OverlayWindow.FontColor);
            var mw = Translator.Setting?.MainWindow;
            var cap = Translator.Caption;
            bool colorize = mw != null && mw.EnableSpeakerDiarization && mw.EnableSpeakerColoring &&
                            cap != null && cap.HasMultipleSpeakers;

            if (colorize && cap != null)
            {
                // 说话人 A 始终尊重用户在外观中选的主色，仅 B/C/D 使用区分色
                var curColor = cap.CurrentSpeakerIndex == 0
                    ? fg.Color
                    : SpeakerOverlayColors[Math.Clamp(cap.CurrentSpeakerIndex, 0, SpeakerOverlayColors.Length - 1)];
                var prevColor = cap.PreviousSpeakerIndex == 0
                    ? fg.Color
                    : SpeakerOverlayColors[Math.Clamp(cap.PreviousSpeakerIndex, 0, SpeakerOverlayColors.Length - 1)];

                var curBrush = new SolidColorBrush(curColor);
                byte prevAlpha = cap.PreviousSpeakerIndex == cap.CurrentSpeakerIndex ? (byte)185 : (byte)230;
                var prevBrush = new SolidColorBrush(MediaColor.FromArgb(prevAlpha, prevColor.R, prevColor.G, prevColor.B));

                NoticePrefixRun.Foreground = curBrush;
                CurrentTranslationRun.Foreground = curBrush;
                PreviousCaptionText.Foreground = prevBrush;
                return;
            }

            var color = fg.Color;
            NoticePrefixRun.Foreground = fg;
            CurrentTranslationRun.Foreground = fg;
            PreviousCaptionText.Foreground = new SolidColorBrush(MediaColor.FromArgb(175, color.R, color.G, color.B));
        }

        private void SyncTextFromCaption(bool allowEntranceAnim)
        {
            var cap = Translator.Caption;
            if (cap == null) return;

            ApplySpeakerColors();

            string notice = cap.OverlayNoticePrefix ?? string.Empty;
            string cur = cap.OverlayCurrentTranslation ?? string.Empty;
            string prev = cap.OverlayPreviousTranslation ?? string.Empty;
            string orig = cap.OverlayOriginalCaption ?? string.Empty;

            if (!string.Equals(NoticePrefixRun.Text, notice, StringComparison.Ordinal))
                NoticePrefixRun.Text = notice;
            if (!string.Equals(CurrentTranslationRun.Text, cur, StringComparison.Ordinal))
                CurrentTranslationRun.Text = cur;
            if (!string.Equals(OriginalCaption.Text, orig, StringComparison.Ordinal))
                OriginalCaption.Text = orig;

            bool prevChanged = !string.Equals(lastDisplayedPrevText, prev, StringComparison.Ordinal);
            if (prevChanged)
            {
                lastDisplayedPrevText = prev;
                PreviousCaptionText.Text = prev;
            }

            bool showTrans = onlyMode != CaptionVisible.SubtitleOnly;
            PreviousCaptionHost.Visibility = showTrans && !string.IsNullOrWhiteSpace(prev)
                ? Visibility.Visible
                : Visibility.Collapsed;

            string activeTxt = onlyMode == CaptionVisible.SubtitleOnly ? orig : cur;
            if (!string.IsNullOrWhiteSpace(activeTxt))
            {
                bool isPlaceholder = IsPlaceholderHint(activeTxt);
                if (!isPlaceholder) hasReceivedRealCaption = true;

                bool wasHidden = isAutoHidden || isFadingOut || BorderBackground.Visibility != Visibility.Visible;
                RevealOverlayContent(animateFadeIn: wasHidden);

                // 核心防闪烁：严格只在真正切换新句（CurrentSentenceId 变化）时播放一次优雅入画特效！
                long sid = cap.CurrentSentenceId;
                if (allowEntranceAnim && !isPlaceholder && sid > 0 && sid != lastAnimatedSentenceId)
                {
                    lastAnimatedSentenceId = sid;
                    PlayEntranceEffect(animatePreviousPush: prevChanged && !string.IsNullOrWhiteSpace(prev));
                }

                if (!isPlaceholder) ResetAutoHideTimer();
            }
        }

        private void PlayEntranceEffect(bool animatePreviousPush)
        {
            string fx = Translator.Setting?.OverlayWindow?.TransitionEffect ?? "SlideUp";
            if (string.Equals(fx, "None", StringComparison.OrdinalIgnoreCase))
            {
                CurrentCaptionHost.BeginAnimation(OpacityProperty, null);
                CurrentCaptionHost.Opacity = 1.0;
                CurrentSlideTx.BeginAnimation(TranslateTransform.YProperty, null);
                CurrentSlideTx.Y = 0;
                return;
            }

            if (string.Equals(fx, "Fade", StringComparison.OrdinalIgnoreCase))
            {
                var ease = new SineEase { EasingMode = EasingMode.EaseOut };
                CurrentSlideTx.BeginAnimation(TranslateTransform.YProperty, null);
                CurrentSlideTx.Y = 0;
                CurrentCaptionHost.BeginAnimation(OpacityProperty,
                    new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease });
                if (animatePreviousPush)
                {
                    PreviousCaptionHost.BeginAnimation(OpacityProperty,
                        new DoubleAnimation { From = 0.4, To = 1.0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease });
                }
                return;
            }

            // 默认：歌词上推（SlideUp）—— 上句丝滑向上推进，新句从底部轻盈浮入
            var pushEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);

            CurrentCaptionHost.BeginAnimation(OpacityProperty,
                new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = pushEase });
            CurrentSlideTx.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation { From = 14.0, To = 0.0, Duration = dur, EasingFunction = pushEase });

            if (animatePreviousPush)
            {
                PreviousSlideTx.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation { From = 14.0, To = 0.0, Duration = dur, EasingFunction = pushEase });
            }
        }

        private void Caption_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Translator.Caption.OverlayCurrentTranslation) ||
                e.PropertyName == nameof(Translator.Caption.OverlayPreviousTranslation) ||
                e.PropertyName == nameof(Translator.Caption.OverlayNoticePrefix) ||
                e.PropertyName == nameof(Translator.Caption.OverlayOriginalCaption) ||
                e.PropertyName == nameof(Translator.Caption.CurrentSentenceId) ||
                e.PropertyName == nameof(Translator.Caption.HasMultipleSpeakers) ||
                e.PropertyName == nameof(Translator.Caption.CurrentSpeakerIndex) ||
                e.PropertyName == nameof(Translator.Caption.PreviousSpeakerIndex))
            {
                bool allowAnim = e.PropertyName == nameof(Translator.Caption.OverlayCurrentTranslation) ||
                                 e.PropertyName == nameof(Translator.Caption.CurrentSentenceId);
                Dispatcher.BeginInvoke(new Action(() => SyncTextFromCaption(allowAnim)), DispatcherPriority.Normal);
            }
        }

        private void NotifyMainWindowSync()
        {
            (Application.Current?.MainWindow as MainWindow)?.SyncFromOverlayExternalChange();
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta > 0) FontIncrease_Click(sender, e);
            else if (e.Delta < 0) FontDecrease_Click(sender, e);
            e.Handled = true;
        }

        private void FontIncrease_Click(object sender, RoutedEventArgs e)
        {
            if (Translator.Setting.OverlayWindow.FontSize < 38)
            {
                Translator.Setting.OverlayWindow.FontSize += 1;
                RefreshAllVisualStyles();
                NotifyMainWindowSync();
            }
        }

        private void FontDecrease_Click(object sender, RoutedEventArgs e)
        {
            if (Translator.Setting.OverlayWindow.FontSize > 10)
            {
                Translator.Setting.OverlayWindow.FontSize -= 1;
                RefreshAllVisualStyles();
                NotifyMainWindowSync();
            }
        }

        private void BackgroundOpacityIncrease_Click(object sender, RoutedEventArgs e)
        {
            Translator.Setting.OverlayWindow.Opacity = Math.Min(250, Translator.Setting.OverlayWindow.Opacity + 25);
            RefreshAllVisualStyles();
            NotifyMainWindowSync();
        }

        private void BackgroundOpacityDecrease_Click(object sender, RoutedEventArgs e)
        {
            Translator.Setting.OverlayWindow.Opacity = Math.Max(0, Translator.Setting.OverlayWindow.Opacity - 25);
            RefreshAllVisualStyles();
            NotifyMainWindowSync();
        }

        private void AlignToggleButton_Click(object sender, RoutedEventArgs e)
        {
            Translator.Setting.OverlayWindow.CenterAlign = !Translator.Setting.OverlayWindow.CenterAlign;
            RefreshAllVisualStyles();
            NotifyMainWindowSync();
        }

        private void SnapCenter_Click(object sender, RoutedEventArgs e) => SnapToHorizontalCenter();

        private void OnlyModeButton_Click(object sender, RoutedEventArgs e)
        {
            OnlyMode = onlyMode switch
            {
                CaptionVisible.TranslationOnly => CaptionVisible.Both,
                CaptionVisible.Both => CaptionVisible.SubtitleOnly,
                _ => CaptionVisible.TranslationOnly
            };
            NotifyMainWindowSync();
        }

        private void OpenAppearance_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current?.MainWindow as MainWindow)?.SwitchToTab("appearance");
        }

        private void ClickThrough_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current?.MainWindow as MainWindow)?.SetOverlayClickThrough(true);
        }

        private void CloseOverlay_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current?.MainWindow as MainWindow)?.CloseOverlayWindow();
        }

        public void ApplyClickThrough(bool locked)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var extendedStyle = WindowsAPI.GetWindowLong(hwnd, WindowsAPI.GWL_EXSTYLE);
            if (locked)
            {
                WindowsAPI.SetWindowLong(hwnd, WindowsAPI.GWL_EXSTYLE, extendedStyle | WindowsAPI.WS_EX_TRANSPARENT);
                SetHoverChromeVisible(false);
            }
            else
            {
                WindowsAPI.SetWindowLong(hwnd, WindowsAPI.GWL_EXSTYLE, extendedStyle & ~WindowsAPI.WS_EX_TRANSPARENT);
                autoHideTimer.Stop();
                if (Translator.Caption != null && string.IsNullOrWhiteSpace(Translator.Caption.OverlayCurrentTranslation))
                {
                    hasReceivedRealCaption = false;
                    Translator.Caption.OverlayCurrentTranslation = UnlockedHint;
                }
                RevealOverlayContent(animateFadeIn: true);
            }
        }

        private void SetHoverChromeVisible(bool show)
        {
            var vis = show ? Visibility.Visible : Visibility.Collapsed;
            if (ControlPanel != null) ControlPanel.Visibility = vis;
            if (LeftResizeGrip != null) LeftResizeGrip.Visibility = vis;
            if (RightResizeGrip != null) RightResizeGrip.Visibility = vis;
        }

        private void ResetAutoHideTimer()
        {
            autoHideTimer.Stop();
            if (!hasReceivedRealCaption) return;
            int sec = Translator.Setting.OverlayWindow.AutoHideSeconds;
            if (sec > 0)
            {
                autoHideTimer.Interval = TimeSpan.FromSeconds(sec);
                autoHideTimer.Start();
            }
        }

        private void AutoHideTimer_Tick(object? sender, EventArgs e)
        {
            int sec = Translator.Setting.OverlayWindow.AutoHideSeconds;
            if (sec <= 0)
            {
                autoHideTimer.Stop();
                return;
            }

            if (isPointerInsideOverlay && !Translator.Setting.OverlayWindow.ClickThrough)
            {
                autoHideTimer.Interval = TimeSpan.FromSeconds(1);
                return;
            }

            autoHideTimer.Stop();
            isFadingOut = true;

            var fadeOut = new DoubleAnimation
            {
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(280),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fadeOut.Completed += (s2, e2) =>
            {
                if (!isFadingOut) return;
                isFadingOut = false;
                isAutoHidden = true;
                lastAnimatedSentenceId = -1;
                lastDisplayedPrevText = string.Empty;
                BorderBackground.Visibility = Visibility.Hidden;
                if (Translator.Caption != null)
                {
                    Translator.Caption.OverlayCurrentTranslation = string.Empty;
                    Translator.Caption.OverlayNoticePrefix = string.Empty;
                    Translator.Caption.OverlayOriginalCaption = string.Empty;
                    Translator.Caption.TranslatedCaption = string.Empty;
                    Translator.Caption.DisplayTranslatedCaption = string.Empty;
                    Translator.Caption.HasMultipleSpeakers = false;
                    Translator.ClearContexts();
                }
            };
            BorderBackground.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void RevealOverlayContent(bool animateFadeIn = false)
        {
            bool wasHiddenOrFading = isAutoHidden || isFadingOut || BorderBackground.Visibility != Visibility.Visible;
            isFadingOut = false;
            isAutoHidden = false;
            BorderBackground.Visibility = Visibility.Visible;

            if (wasHiddenOrFading || animateFadeIn)
            {
                var fadeIn = new DoubleAnimation
                {
                    From = wasHiddenOrFading ? 0.0 : BorderBackground.Opacity,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(200),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                BorderBackground.BeginAnimation(OpacityProperty, fadeIn);
            }
            else if (BorderBackground.Opacity < 0.99)
            {
                BorderBackground.BeginAnimation(OpacityProperty, null);
                BorderBackground.Opacity = 1.0;
            }
        }

        private void HoverPollTimer_Tick(object? sender, EventArgs e)
        {
            if (Translator.Setting.OverlayWindow.ClickThrough || !IsVisible)
            {
                if (ControlPanel.Visibility == Visibility.Visible)
                    SetHoverChromeVisible(false);
                isPointerInsideOverlay = false;
                return;
            }

            if (isDraggingWindow) return;

            if (!GetCursorPos(out POINT pt)) return;
            try
            {
                var localPt = OverlayContentHost.PointFromScreen(new Point(pt.X, pt.Y));
                bool inside = localPt.X >= 0 && localPt.X <= OverlayContentHost.ActualWidth &&
                              localPt.Y >= 0 && localPt.Y <= OverlayContentHost.ActualHeight;
                if (inside != isPointerInsideOverlay)
                {
                    isPointerInsideOverlay = inside;
                    if (inside)
                    {
                        autoHideTimer.Stop();
                        RevealOverlayContent();
                        SetHoverChromeVisible(true);
                    }
                    else
                    {
                        SetHoverChromeVisible(false);
                        ResetAutoHideTimer();
                    }
                }
            }
            catch { }
        }

        private void OverlayContentHost_MouseEnter(object sender, MouseEventArgs e)
        {
            if (Translator.Setting.OverlayWindow.ClickThrough) return;
            isPointerInsideOverlay = true;
            autoHideTimer.Stop();
            RevealOverlayContent();
            SetHoverChromeVisible(true);
        }

        // 自定义平滑拖动 + 屏幕水平中线磁吸对齐（带脱离滞回不抖动）
        private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (e.OriginalSource is DependencyObject src)
            {
                DependencyObject? cur = src;
                while (cur != null)
                {
                    if (cur is ButtonBase) return;
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }

            if (!GetCursorPos(out dragStartCursor)) return;
            isDraggingWindow = true;
            isSnappedToCenter = false;
            dragStartLeft = Left;
            dragStartTop = Top;
            BorderBackground.CaptureMouse();
            e.Handled = true;
        }

        private void Border_MouseMove(object sender, MouseEventArgs e)
        {
            if (!isDraggingWindow || e.LeftButton != MouseButtonState.Pressed) return;
            if (!GetCursorPos(out POINT cur)) return;

            double dpiX = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double dpiY = VisualTreeHelper.GetDpi(this).DpiScaleY;
            if (dpiX <= 0) dpiX = 1.0;
            if (dpiY <= 0) dpiY = 1.0;

            double rawLeft = dragStartLeft + (cur.X - dragStartCursor.X) / dpiX;
            double rawTop = dragStartTop + (cur.Y - dragStartCursor.Y) / dpiY;

            double monitorCenter = GetCurrentMonitorCenterX();
            double snappedLeft = Math.Round(monitorCenter - Width / 2.0);
            double distToCenter = Math.Abs(rawLeft - snappedLeft);

            if (!isSnappedToCenter && distToCenter <= CenterSnapEngagePx)
                isSnappedToCenter = true;
            else if (isSnappedToCenter && distToCenter > CenterSnapReleasePx)
                isSnappedToCenter = false;

            Left = isSnappedToCenter ? snappedLeft : rawLeft;
            Top = rawTop;

            if (CenterSnapIndicator != null)
            {
                CenterSnapIndicator.BeginAnimation(OpacityProperty, null);
                CenterSnapIndicator.Opacity = 1.0;
                CenterSnapIndicator.Visibility = isSnappedToCenter ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Border_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isDraggingWindow) return;
            isDraggingWindow = false;
            BorderBackground.ReleaseMouseCapture();
            if (CenterSnapIndicator != null)
                CenterSnapIndicator.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }

        private void LeftThumb_OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            double w = Width - e.HorizontalChange;
            if (w >= MinWidth && w <= MaxWidth)
            {
                Left += e.HorizontalChange;
                Width = w;
            }
        }

        private void RightThumb_OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            double w = Width + e.HorizontalChange;
            if (w >= MinWidth && w <= MaxWidth)
                Width = w;
        }

        private void WidthThumb_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            Translator.Setting.OverlayWindow.WindowWidth = (int)Math.Round(Width);
            NotifyMainWindowSync();
        }
    }
}
