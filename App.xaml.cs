using System.Windows;

namespace BakasableNav;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Appearance.Initialize(); // clair ou sombre selon Windows, avant d'ouvrir la fenêtre
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Appearance.Shutdown();
        base.OnExit(e);
    }
}
