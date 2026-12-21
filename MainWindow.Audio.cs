using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace BakasableNav;

/// <summary>Le son des onglets : petit haut-parleur et bouton « couper le son ».</summary>
public partial class MainWindow
{
    /// <summary>Appelé une fois par onglet : recopie dans l'onglet ce que WebView2 dit du son.</summary>
    private static void HookAudio(BrowserTab tab, CoreWebView2 core)
    {
        tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
        tab.IsMuted = core.IsMuted;
        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;
    }

    /// <summary>Clic sur le haut-parleur d'un onglet : coupe ou remet le son.</summary>
    private void TabSpeaker_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // le clic ne doit pas aussi activer l'onglet
        if ((sender as FrameworkElement)?.DataContext is not BrowserTab tab) return;
        try
        {
            var core = tab.View.CoreWebView2;
            if (core != null) core.IsMuted = !core.IsMuted;
        }
        catch { /* page en cours de fermeture : on ignore */ }
    }
}
