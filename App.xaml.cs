using System.Windows;

namespace BakasableNav;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Une nouvelle version a été téléchargée la dernière fois : on l'installe et on la lance à notre place.
        if (Updater.InstallPendingAtStartup(e.Args))
        {
            Shutdown();
            return;
        }
        Updater.CleanupOldExe();

        Appearance.Initialize(); // clair ou sombre selon Windows, avant d'ouvrir la fenêtre
        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Appearance.Shutdown();
        Updater.RestartIfRequested(); // bouton « Mettre à jour » : on installe et on relance
        base.OnExit(e);
    }
}
