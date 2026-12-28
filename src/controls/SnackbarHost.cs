using System.Windows;

namespace LiveCaptionsTranslator
{
    public enum SnackbarType
    {
        Warning,
        Error,
        Success,
        Info
    }

    public static class SnackbarHost
    {
        public static void Show(string title = "", string message = "", SnackbarType type = SnackbarType.Info,
                                int width = 500, int timeout = 2, bool closeButton = false)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Application.Current.MainWindow is MainWindow mw)
                {
                    string text = string.IsNullOrWhiteSpace(message)
                        ? title
                        : (string.IsNullOrWhiteSpace(title) ? message : $"{title}：{message}");
                    mw.ShowToast(text, type, Math.Max(2, timeout));
                }
            }));
        }
    }
}
