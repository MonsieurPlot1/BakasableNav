using System.Windows;

namespace BakasableNav;

/// <summary>
/// Bouton « Mettre à jour » de la barre d'outils (le travail lui-même est dans Core/Updater.cs).
/// </summary>
public partial class MainWindow
{
    private readonly Updater _updater = new();

    private void InitUpdater()
    {
        _updater.Changed += () => Dispatcher.InvokeAsync(UpdateUpdateButton);
        UpdateUpdateButton();
        _ = _updater.RunAsync();
    }

    private void UpdateUpdateButton()
    {
        if (_updater.ReadyVersion is { } ready)
        {
            UpdateButton.Content = "Mettre à jour";
            UpdateButton.ToolTip = $"La version {ready} est prête. Bakasable Nav redémarre et rouvre tes onglets.";
            UpdateButton.Visibility = Visibility.Visible;
        }
        else if (_updater.ManualVersion is { } manual)
        {
            UpdateButton.Content = "Nouvelle version";
            UpdateButton.ToolTip = $"La version {manual} est sortie : ouvre la page pour la télécharger.";
            UpdateButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updater.ReadyVersion != null)
        {
            // Les onglets ouverts (pages web seulement) seront rouverts par la nouvelle version.
            var urls = _tabs
                .Select(t => t.Url)
                .Where(u => HostOf(u) != null)
                .ToList();
            Updater.RequestRestart(urls);
            Close();
        }
        else if (_env != null)
        {
            try { await CreateTabAsync(_updater.ReleasesPageUrl, activate: true); }
            catch (Exception ex) { DebugLog.Write("Page des versions : " + ex.Message); }
        }
    }
}
