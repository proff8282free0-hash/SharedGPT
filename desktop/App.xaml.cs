using System.Windows;

namespace SharedChat;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
#if !SHARED_GPT_SMOKE
        if (e.Args.FirstOrDefault() == "--apply-update")
        {
            StartupUri = null;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Updates.ApplyAfterExit(e.Args));
            return;
        }
        Updates.StartupFlags(e.Args);
#endif
        base.OnStartup(e);
    }
}
