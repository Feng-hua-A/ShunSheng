using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace LiveCaptionsTranslator
{
    public partial class App : Application
    {
        App()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

            Translator.Setting?.Save();

            Task.Run(() => Translator.SyncLoop());
            Task.Run(() => Translator.TranslateLoop());
            Task.Run(() => Translator.DisplayLoop());
        }

        private static void WriteCrashLog(string source, Exception? ex)
        {
            try
            {
                string logPath = Path.Combine(AppContext.BaseDirectory, "crash.log");
                File.AppendAllText(logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\r\n\r\n");
            }
            catch { }
        }

        private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            WriteCrashLog("UI", e.Exception);
            e.Handled = true;
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            WriteCrashLog("Task", e.Exception);
            e.SetObserved();
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            WriteCrashLog("Domain", e.ExceptionObject as Exception);
        }

        private static void OnProcessExit(object? sender, EventArgs e)
        {
            Translator.Shutdown();
        }
    }
}
