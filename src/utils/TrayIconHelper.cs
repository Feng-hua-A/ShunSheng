using System.IO;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Windows 系统托盘后台驻留管理器：
    /// 支持单击/双击恢复主窗口、中英双语右键快捷菜单（悬浮窗/穿透/暂停/彻底退出）、首次收起气泡提醒，退出时彻底销毁绝不留死图标。
    /// </summary>
    public sealed class TrayIconHelper : IDisposable
    {
        private readonly WinForms.NotifyIcon notifyIcon;
        private readonly WinForms.ContextMenuStrip menu;
        private readonly WinForms.ToolStripMenuItem showItem;
        private readonly WinForms.ToolStripMenuItem overlayItem;
        private readonly WinForms.ToolStripMenuItem lockItem;
        private readonly WinForms.ToolStripMenuItem pauseItem;
        private readonly WinForms.ToolStripMenuItem exitItem;
        private bool hasShownMinimizeTip = false;
        private bool disposed = false;

        public event Action? ShowRequested;
        public event Action? ToggleOverlayRequested;
        public event Action? ToggleClickThroughRequested;
        public event Action? TogglePauseRequested;
        public event Action? ExitRequested;

        public TrayIconHelper()
        {
            menu = new WinForms.ContextMenuStrip();
            showItem = new WinForms.ToolStripMenuItem();
            overlayItem = new WinForms.ToolStripMenuItem();
            lockItem = new WinForms.ToolStripMenuItem();
            pauseItem = new WinForms.ToolStripMenuItem();
            exitItem = new WinForms.ToolStripMenuItem();

            showItem.Font = new Drawing.Font(showItem.Font, Drawing.FontStyle.Bold);
            showItem.Click += (s, e) => ShowRequested?.Invoke();
            overlayItem.Click += (s, e) => ToggleOverlayRequested?.Invoke();
            lockItem.Click += (s, e) => ToggleClickThroughRequested?.Invoke();
            pauseItem.Click += (s, e) => TogglePauseRequested?.Invoke();
            exitItem.Click += (s, e) => ExitRequested?.Invoke();

            menu.Items.Add(showItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(overlayItem);
            menu.Items.Add(lockItem);
            menu.Items.Add(pauseItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            notifyIcon = new WinForms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "瞬声同译 · ShunSheng",
                ContextMenuStrip = menu,
                Visible = true
            };

            notifyIcon.DoubleClick += (s, e) => ShowRequested?.Invoke();
            notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                    ShowRequested?.Invoke();
            };

            RefreshMenuLabels(overlayOpen: true, clickThrough: false, paused: false);
        }

        private static Drawing.Icon LoadAppIcon()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    var extracted = Drawing.Icon.ExtractAssociatedIcon(exePath);
                    if (extracted != null) return extracted;
                }
            }
            catch { }

            try
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, "src", "ShunSheng.ico");
                if (File.Exists(icoPath))
                    return new Drawing.Icon(icoPath);
            }
            catch { }

            return Drawing.SystemIcons.Application;
        }

        public void RefreshMenuLabels(bool overlayOpen, bool clickThrough, bool paused)
        {
            if (disposed) return;

            string statusSuffix = paused
                ? I18n.T("（已暂停）", " (Paused)")
                : I18n.T("（运行中）", " (Running)");
            string tip = I18n.T("瞬声同译", "ShunSheng") + statusSuffix;
            // NotifyIcon.Text 最长限制 63 字符
            notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;

            showItem.Text = I18n.T("显示主窗口", "Show Main Window");
            overlayItem.Text = overlayOpen
                ? I18n.T("隐藏悬浮字幕", "Hide Subtitle Overlay")
                : I18n.T("显示悬浮字幕", "Show Subtitle Overlay");
            lockItem.Text = clickThrough
                ? I18n.T("解锁鼠标穿透", "Unlock Click-Through")
                : I18n.T("锁定鼠标穿透", "Lock Click-Through");
            pauseItem.Text = paused
                ? I18n.T("继续听写翻译", "Resume Translation")
                : I18n.T("暂停听写翻译", "Pause Translation");
            exitItem.Text = I18n.T("彻底退出程序", "Exit ShunSheng");
        }

        public void ShowMinimizedBalloonOnce()
        {
            if (disposed || hasShownMinimizeTip) return;
            hasShownMinimizeTip = true;
            try
            {
                notifyIcon.ShowBalloonTip(
                    2200,
                    I18n.T("瞬声同译已在后台运行", "ShunSheng is running in background"),
                    I18n.T(
                        "悬浮字幕继续工作；单击右下角托盘图标可随时唤回主窗口（可在「引擎设置」改为直接退出）",
                        "Subtitles stay active. Click the tray icon anytime to reopen, or change close behavior in Engine settings."),
                    WinForms.ToolTipIcon.Info);
            }
            catch { }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                notifyIcon.Visible = false;
                notifyIcon.Dispose();
            }
            catch { }
            try { menu.Dispose(); } catch { }
        }
    }
}
