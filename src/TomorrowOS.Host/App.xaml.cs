using System.IO;
using System.Windows;

namespace TomorrowOS.Host;

public partial class App : System.Windows.Application
{
    private static Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(true, @"Local\TomorrowOS.Host", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        AppPaths.ClearStopFlags();
        DispatcherUnhandledException += (_, args) =>
        {
            TryLog(args.Exception.ToString());
            args.Handled = true;
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstance?.ReleaseMutex();
            _singleInstance?.Dispose();
        }
        catch
        {
            // ignore
        }

        base.OnExit(e);
    }

    private static void TryLog(string message)
    {
        try
        {
            AppPaths.EnsureDirectories();
            File.AppendAllText(Path.Combine(AppPaths.LogDirectory, "host.log"), $"[{DateTime.Now:O}] {message}\n");
        }
        catch
        {
            // ignore
        }
    }
}
