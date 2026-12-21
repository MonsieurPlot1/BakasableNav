using System.Windows;

namespace BakasableNav;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Filet de sécurité : une erreur dans un bouton ou un onglet ne doit pas fermer tout le navigateur.
        DispatcherUnhandledException += (_, error) =>
        {
            DebugLog.Write("ERREUR RATTRAPÉE : " + error.Exception);
            error.Handled = MainWindow is { IsLoaded: true };
        };

        // Déjà ouvert ? On lui passe les liens et il revient devant. (Deux navigateurs en même temps
        // partageraient le même profil : l'un effacerait les cookies de l'autre.)
        if (!SingleInstance.TryStart(e.Args))
        {
            Shutdown();
            return;
        }

        // Une nouvelle version a été téléchargée la dernière fois : on l'installe et on la lance à notre place.
        if (Updater.InstallPendingAtStartup(e.Args))
        {
            Shutdown();
            return;
        }
        Updater.CleanupOldExe();

        Appearance.Initialize(); // clair ou sombre selon Windows, avant d'ouvrir la fenêtre
        var window = new MainWindow();
        window.Show();
        SingleInstance.Listen(args => Dispatcher.InvokeAsync(() => window.OpenFromOtherLaunchAsync(args)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Appearance.Shutdown();
        SingleInstance.Release();
        Updater.RestartIfRequested(); // bouton « Mettre à jour » : on installe et on relance
        base.OnExit(e);
    }
}
