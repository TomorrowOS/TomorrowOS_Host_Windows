using System.Windows;

namespace TomorrowOS.Setup;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Any(arg => arg.Equals("/apply-signage", StringComparison.OrdinalIgnoreCase)))
        {
            var applied = InstallService.ApplySavedSignage();
            Shutdown(applied.Ok ? 0 : 1);
            return;
        }

        if (InstallService.HasSilentSwitch(e.Args))
        {
            var result = InstallService.Install(InstallService.FromArgs(e.Args));
            if (!result.Ok)
            {
                System.Windows.MessageBox.Show(result.Message, "TomorrowOS Setup", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }

            Shutdown(result.Ok ? 0 : 1);
            return;
        }

        var window = new MainWindow();
        window.Show();
    }
}
