using System.IO;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Windows 系统托盘后台驻留管理器：
    /// 仅借用 NotifyIcon 托管右下角托盘图标，右键直接弹出全主题适配的现代 WPF 悬浮气泡菜单（告别老旧 WinForms 灰框菜单）。
    /// </summary>
    public sealed class TrayIconHelper : IDisposable
    {
        private readonly WinForms.NotifyIcon notifyIcon;
        private bool hasShownMinimizeTip = false;
        private bool disposed = false;

        public event Action? ShowRequested;
        public event Action? ContextMenuRequested;

        public TrayIconHelper()
        {
            notifyIcon = new WinForms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "瞬声同译 · ShunSheng",
                Visible = true
            };

            notifyIcon.DoubleClick += (s, e) => ShowRequested?.Invoke();
            notifyIcon.MouseUp += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                    ShowRequested?.Invoke();
                else if (e.Button == WinForms.MouseButtons.Right)
                    ContextMenuRequested?.Invoke();
            };

            RefreshTooltip(paused: false);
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

        public void RefreshTooltip(bool paused)
        {
            if (disposed) return;

            string statusSuffix = paused
                ? I18n.T("（已暂停）", " (Paused)")
                : I18n.T("（运行中）", " (Running)");
            string tip = I18n.T("瞬声同译", "ShunSheng") + statusSuffix;
            notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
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
        }
    }
}
