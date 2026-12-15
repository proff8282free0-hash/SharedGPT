using System.Windows;

namespace SharedChat;

public partial class App : Application
{
#if !SHARED_GPT_SMOKE
    // Install before WPF loads the main window. Neither callback marks the
    // exception as handled. The same failure can reach both callbacks.
    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LocalReports.Crash(e.ExceptionObject as Exception, false);
        DispatcherUnhandledException += (_, e) => LocalReports.Crash(e.Exception, true);
        TaskScheduler.UnobservedTaskException += (_, _) => LocalReports.Event("app.unobserved");
    }
#endif

    protected override void OnStartup(StartupEventArgs e)
    {
#if !SHARED_GPT_SMOKE
        if (e.Args.FirstOrDefault() == "--apply-update")
        {
            // A helper must never schedule the chat window. WPF rejects a null StartupUri.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (e.Args.Length != 3)
            {
                Shutdown(2);
                return;
            }
            LocalReports.Event("update.start");
            int result = Updates.ApplyAfterExit(e.Args);
            LocalReports.Event(result == 0 ? "update.completed" : "update.failed");
            Shutdown(result);
            return;
        }
        LocalReports.Event("app.start");
        Exit += (_, _) => LocalReports.Event("app.exit");
        Updates.StartupFlags(e.Args);
        StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
#endif
        base.OnStartup(e);
    }
}
