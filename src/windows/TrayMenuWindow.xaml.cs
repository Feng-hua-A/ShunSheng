using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    public partial class TrayMenuWindow : Window
    {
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
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        public event Action? ShowMainRequested;
        public event Action? ToggleOverlayRequested;
        public event Action? ToggleClickThroughRequested;
        public event Action? TogglePauseRequested;
        public event Action? ExitRequested;

        public TrayMenuWindow()
        {
            InitializeComponent();
        }

        public void SyncState(bool overlayOpen, bool clickThrough, bool paused)
        {
            HeaderBrandText.Text = I18n.T("瞬声同译", "ShunSheng");
            HeaderStateBadge.Text = paused ? I18n.T("已暂停", "Paused") : I18n.T("运行中", "Active");
            StatusDot.Fill = (Brush)FindResource(paused ? "WarningBrush" : "SuccessBrush");

            ShowMainText.Text = I18n.T("打开主控制台", "Open Console");
            OverlayText.Text = I18n.T("悬浮字幕", "Subtitle Overlay");
            OverlayBadgeText.Text = overlayOpen ? I18n.T("已开", "ON") : I18n.T("已关", "OFF");
            OverlayPill.Background = (Brush)FindResource(overlayOpen ? "AccentSoftBrush" : "BgPillBrush");
            OverlayBadgeText.Foreground = (Brush)FindResource(overlayOpen ? "AccentBrush" : "TextMutedBrush");

            LockText.Text = I18n.T("鼠标穿透", "Click-Through");
            LockBadgeText.Text = clickThrough ? I18n.T("已锁", "LOCK") : I18n.T("未锁", "OFF");
            LockPill.Background = (Brush)FindResource(clickThrough ? "BgWarnBtnBrush" : "BgPillBrush");
            LockBadgeText.Foreground = (Brush)FindResource(clickThrough ? "TextWarnBrush" : "TextSecondaryBrush");

            PauseText.Text = paused
                ? I18n.T("继续听写翻译", "Resume Translation")
                : I18n.T("暂停听写翻译", "Pause Translation");
            ExitText.Text = I18n.T("彻底退出程序", "Exit ShunSheng");
        }

        public void ShowAtCursor(bool overlayOpen, bool clickThrough, bool paused)
        {
            SyncState(overlayOpen, clickThrough, paused);

            if (!IsVisible)
            {
                Opacity = 0;
                Show();
                UpdateLayout();
            }

            double menuW = ActualWidth > 20 ? ActualWidth : Width;
            double menuH = ActualHeight > 40 ? ActualHeight : 280;

            if (GetCursorPos(out POINT pt))
            {
                double dpiX = 1.0, dpiY = 1.0;
                try
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    if (dpi.DpiScaleX > 0) dpiX = dpi.DpiScaleX;
                    if (dpi.DpiScaleY > 0) dpiY = dpi.DpiScaleY;
                }
                catch { }

                double workL = SystemParameters.WorkArea.Left;
                double workT = SystemParameters.WorkArea.Top;
                double workR = SystemParameters.WorkArea.Right;
                double workB = SystemParameters.WorkArea.Bottom;

                IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
                {
                    workL = mi.rcWork.Left / dpiX;
                    workT = mi.rcWork.Top / dpiY;
                    workR = mi.rcWork.Right / dpiX;
                    workB = mi.rcWork.Bottom / dpiY;
                }

                double cx = pt.X / dpiX;
                double cy = pt.Y / dpiY;

                double targetX = cx - menuW / 2.0;
                if (targetX + menuW > workR) targetX = workR - menuW;
                if (targetX < workL) targetX = workL;

                double targetY = cy - menuH + 8;
                if (targetY < workT) targetY = Math.Min(cy, workB - menuH);
                if (targetY + menuH > workB) targetY = workB - menuH;

                Left = Math.Round(targetX);
                Top = Math.Round(targetY);
            }

            Opacity = 1;
            Activate();

            // Win32 前台聚焦，确保点击桌面任意空白处立刻触发 Deactivated 自动收起
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);

            PlayPopupEntrance();
        }

        private void PlayPopupEntrance()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(140);
            MenuCard.BeginAnimation(OpacityProperty, new DoubleAnimation { From = 0.0, To = 1.0, Duration = dur, EasingFunction = ease });
            MenuSlideTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation { From = 8.0, To = 0.0, Duration = dur, EasingFunction = ease });
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (IsVisible) Hide();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }

        private void ShowMain_Click(object sender, RoutedEventArgs e) { Hide(); ShowMainRequested?.Invoke(); }
        private void ToggleOverlay_Click(object sender, RoutedEventArgs e) { Hide(); ToggleOverlayRequested?.Invoke(); }
        private void ToggleLock_Click(object sender, RoutedEventArgs e) { Hide(); ToggleClickThroughRequested?.Invoke(); }
        private void TogglePause_Click(object sender, RoutedEventArgs e) { Hide(); TogglePauseRequested?.Invoke(); }
        private void Exit_Click(object sender, RoutedEventArgs e) { Hide(); ExitRequested?.Invoke(); }
    }
}
