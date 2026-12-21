using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace BakasableNav;

/// <summary>
/// Bulle des réglages (⚙) et couleur du navigateur : fenêtre de bienvenue au premier lancement, puis la bulle
/// pour la changer à tout moment. Le calcul des couleurs est dans Core/Accent.cs.
/// </summary>
public partial class MainWindow
{
    private DateTime _settingsPopupClosedAt;

    private void InitAccent()
    {
        Accent.Changed += OnAccentChanged;
        Closed += (_, _) => Accent.Changed -= OnAccentChanged;
        SettingsColorPicker.ColorPicked += OnColorPicked;
        SettingsPopup.Closed += (_, _) =>
        {
            _settingsPopupClosedAt = DateTime.UtcNow;
            _settings.Save();
        };
        SettingsVersionText.Text = $"Bakasable Nav {Updater.Current}";
        Icon = Accent.RenderIcon();
    }

    // Un clic sur une pastille, ou le mélangeur qui bouge : tout se repeint tout de suite.
    private void OnColorPicked(Color color, bool custom)
    {
        Accent.Set(color);
        _settings.AccentColor = Accent.ToHex(color);
        if (custom) _settings.CustomAccentColor = Accent.ToHex(color);
    }

    private void OnAccentChanged()
    {
        // Icône de la barre des tâches dans la nouvelle couleur.
        Icon = Accent.RenderIcon();

        // Pages « Nouvel onglet » déjà ouvertes : nouvelle couleur sans les recharger.
        var script = "(() => { const s = document.getElementById('accent'); if (s) s.textContent = " +
                     JsonSerializer.Serialize(AccentCss()) + "; })()";
        foreach (var tab in _tabs)
        {
            if (tab.View.CoreWebView2 is { IsSuspended: false } core && core.Source == NewTabUrl)
                _ = core.ExecuteScriptAsync(script);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        // Le clic qui vient de fermer la bulle ne doit pas la rouvrir aussitôt.
        if (DateTime.UtcNow - _settingsPopupClosedAt < TimeSpan.FromMilliseconds(300)) return;
        SettingsColorPicker.Show(Accent.Current, Accent.FromHex(_settings.CustomAccentColor));
        ResetShortcutForm();
        // Petit écran : la bulle défile au lieu de dépasser.
        SettingsScroll.MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 160);
        SettingsPopup.IsOpen = true;
    }

    // Premier lancement (ou première fois avec cette version) : on choisit sa couleur.
    private void ShowWelcomeIfNeeded()
    {
        if (_settings.AccentColor != null) return;

        var dialog = new WelcomeDialog { Owner = this };
        dialog.ColorPicked += OnColorPicked;
        dialog.ShowDialog();

        // Fenêtre fermée sans toucher aux pastilles : on garde la couleur proposée.
        _settings.AccentColor ??= Accent.ToHex(Accent.Current);
        _settings.Save();
        if (_active?.View.CoreWebView2?.Source == NewTabUrl) FocusAddressBar();
    }
}
