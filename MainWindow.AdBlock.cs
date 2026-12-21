using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace BakasableNav;

/// <summary>
/// Bloqueur de pubs : le moteur nous montre chaque demande d'une page (image, script, cadre…),
/// et on refuse celles qui partent vers un serveur de pubs ou de pistage des listes EasyList.
/// La page elle-même n'est jamais bloquée : seulement ce qu'elle charge.
/// </summary>
public partial class MainWindow
{
    // Image transparente de 1 × 1 pixel : une pub bloquée laisse un trou propre, pas une icône d'image cassée.
    private static readonly byte[] EmptyGif =
        Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    // Page vide : un cadre de pub bloqué reste blanc au lieu d'afficher une erreur.
    private static readonly byte[] EmptyHtml = "<!DOCTYPE html><title></title>"u8.ToArray();

    // YouTube sert ses pubs depuis ses propres serveurs : les listes ne suffisent pas.
    // Un script (Pages/youtube.js) est ajouté au début de chaque page et retire les pubs de YouTube.
    private static readonly string YouTubeScript =
        System.Text.Encoding.UTF8.GetString(LoadInternalPage("BakasableNav.Pages.youtube.js"));
    private const string YouTubeSite = "youtube.com";
    private const string YouTubeMessage = "bakasable:yt-ads:";

    private readonly FilterListStore _filters = new(Path.Combine(AppSettings.DataDir, "Filtres"));
    private DateTime _adBlockPopupClosedAt;
    private bool _updatingAdBlockUi;

    private void InitAdBlock()
    {
        // Les listes se chargent et se mettent à jour en arrière-plan : la fenêtre n'attend pas.
        _filters.Changed += () => Dispatcher.InvokeAsync(UpdateAdBlockUi);
        AdBlockPopup.Closed += (_, _) => _adBlockPopupClosedAt = DateTime.UtcNow;
        _ = _filters.StartAsync();
        UpdateAdBlockUi();
    }

    private void OnWebResourceRequested(BrowserTab tab, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;

        if (uri.Host == NewTabHost)
        {
            ServeInternalPage(e);
            return;
        }

        if (_env == null || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;

        var pageHost = tab.PageHost == NewTabHost ? null : tab.PageHost;
        var context = e.ResourceContext;

        // La page que tu ouvres (cadre principal) passe toujours, même si elle vient d'une pub.
        if (context == CoreWebView2WebResourceContext.Document &&
            string.Equals(uri.Host, pageHost, StringComparison.OrdinalIgnoreCase)) return;

        // Site mis en pause par toi : on ne touche à rien.
        if (pageHost != null && _settings.AdBlockPausedSites.Contains(SiteHelper.SiteOf(pageHost))) return;

        var kind = KindOf(context);
        if (!_filters.Current.ShouldBlock(uri.Host, pageHost, kind)) return;

        e.Response = kind switch
        {
            AdResourceKind.Image => Respond(EmptyGif, "image/gif"),
            AdResourceKind.SubDocument => Respond(EmptyHtml, "text/html; charset=utf-8"),
            _ => _env.CreateWebResourceResponse(null, 403, "Blocked", "Cache-Control: no-store"),
        };

        tab.BlockedCount++;
        if (tab == _active) UpdateAdBlockUi();
    }

    private CoreWebView2WebResourceResponse Respond(byte[] body, string contentType) =>
        _env!.CreateWebResourceResponse(new MemoryStream(body, writable: false), 200, "OK",
            $"Content-Type: {contentType}\r\nCache-Control: no-store");

    private static AdResourceKind KindOf(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => AdResourceKind.SubDocument,
        CoreWebView2WebResourceContext.Script => AdResourceKind.Script,
        CoreWebView2WebResourceContext.Image => AdResourceKind.Image,
        CoreWebView2WebResourceContext.Stylesheet => AdResourceKind.Stylesheet,
        CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.TextTrack => AdResourceKind.Media,
        CoreWebView2WebResourceContext.Font => AdResourceKind.Font,
        CoreWebView2WebResourceContext.XmlHttpRequest or
        CoreWebView2WebResourceContext.Fetch or
        CoreWebView2WebResourceContext.EventSource => AdResourceKind.XmlHttpRequest,
        CoreWebView2WebResourceContext.Ping or
        CoreWebView2WebResourceContext.CspViolationReport => AdResourceKind.Ping,
        _ => AdResourceKind.Other,
    };

    // Installe le script YouTube dans l'onglet, ou le retire si tu as mis YouTube en pause.
    private async Task SyncYouTubeScriptAsync(BrowserTab tab, CoreWebView2 core)
    {
        if (YouTubeScript.Length == 0) return;
        bool Paused() => _settings.AdBlockPausedSites.Contains(YouTubeSite);
        try
        {
            if (!Paused() && tab.YouTubeScriptId == null)
            {
                tab.YouTubeScriptId = string.Empty; // ajout en cours : pas de second ajout
                var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeScript);
                tab.YouTubeScriptId = id;
                if (!Paused()) return;
            }
            if (Paused() && !string.IsNullOrEmpty(tab.YouTubeScriptId))
            {
                core.RemoveScriptToExecuteOnDocumentCreated(tab.YouTubeScriptId);
                tab.YouTubeScriptId = null;
            }
        }
        catch (Exception)
        {
            tab.YouTubeScriptId = null; // onglet fermé entre-temps
        }
    }

    // Le script YouTube nous dit combien de pubs il a retirées : on les ajoute au compteur du bouclier.
    private void OnWebMessageReceived(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Seuls la page Nouvel onglet et notre script sur YouTube parlent au navigateur : tout le reste est ignoré.
        bool newTab = IsNewTabUrl(e.Source);
        var host = HostOf(e.Source);
        if (!newTab && (host == null || SiteHelper.SiteOf(host) != YouTubeSite)) return;

        string? text;
        try { text = e.TryGetWebMessageAsString(); }
        catch (Exception) { return; }
        if (newTab)
        {
            if (text != null && tab.View.CoreWebView2 is { } core) OnNewTabMessage(core, text);
            return;
        }
        if (text == null || !text.StartsWith(YouTubeMessage, StringComparison.Ordinal)) return;
        if (!int.TryParse(text.AsSpan(YouTubeMessage.Length), out int count) || count is <= 0 or > 1000) return;

        tab.BlockedCount += count;
        if (tab == _active) UpdateAdBlockUi();
    }

    // Nouvelle page dans l'onglet : on repart de zéro pour le compteur.
    private void OnAdBlockNavigation(BrowserTab tab, Uri uri, bool redirected)
    {
        tab.PageHost = uri.Host;
        if (!redirected) tab.BlockedCount = 0;
        if (tab == _active) UpdateAdBlockUi();
    }

    private void UpdateAdBlockUi()
    {
        var host = HostOf(_active?.View.CoreWebView2?.Source ?? string.Empty);
        var site = host != null ? SiteHelper.SiteOf(host) : null;
        bool paused = site != null && _settings.AdBlockPausedSites.Contains(site);
        int count = _active?.BlockedCount ?? 0;

        Paint(AdBlockGlyph, paused ? "SecondaryLabelBrush" : "LabelBrush");
        AdBlockBadge.Visibility = count > 0 && !paused ? Visibility.Visible : Visibility.Collapsed;
        AdBlockBadgeText.Text = count > 99 ? "99+" : count.ToString();
        AdBlockButton.ToolTip = paused
            ? $"Bloqueur de pubs en pause sur {site}"
            : count switch
            {
                0 => "Bloqueur de pubs",
                1 => "1 pub ou pisteur bloqué sur cette page",
                _ => $"{count} pubs et pisteurs bloqués sur cette page",
            };

        AdBlockCount.Text = count.ToString();
        AdBlockCountLabel.Text = paused
            ? "le blocage est en pause sur ce site"
            : count == 1 ? "pub ou pisteur bloqué sur cette page" : "pubs et pisteurs bloqués sur cette page";
        AdBlockSiteSwitch.IsEnabled = site != null;
        _updatingAdBlockUi = true; // c'est nous qui bougeons l'interrupteur : pas un choix de l'utilisateur
        AdBlockSiteSwitch.IsChecked = !paused;
        _updatingAdBlockUi = false;
        AdBlockSiteSwitch.Content = site != null ? $"Bloquer sur {site}" : "Bloquer les pubs";
        AdBlockStatus.Text = $"{_filters.ListNames} · {_filters.StatusText}";
    }

    private void AdBlock_Click(object sender, RoutedEventArgs e)
    {
        // Le clic qui vient de fermer le panneau ne doit pas le rouvrir aussitôt.
        if (DateTime.UtcNow - _adBlockPopupClosedAt < TimeSpan.FromMilliseconds(300)) return;
        UpdateAdBlockUi();
        AdBlockPopup.IsOpen = true;
    }

    // Interrupteur basculé à la souris, au clavier (Espace) ou par un lecteur d'écran.
    private async void AdBlockSiteSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingAdBlockUi) return;
        var tab = _active;
        var core = tab?.View.CoreWebView2;
        var host = HostOf(core?.Source ?? string.Empty);
        if (tab == null || core == null || host == null) return;

        var site = SiteHelper.SiteOf(host);
        if (AdBlockSiteSwitch.IsChecked == true) _settings.AdBlockPausedSites.Remove(site);
        else _settings.AdBlockPausedSites.Add(site);
        _settings.Save();

        // YouTube : on ajoute ou retire aussi le script anti-pubs, dans tous les onglets.
        if (site == YouTubeSite)
            foreach (var t in _tabs.ToList())
                if (t.View.CoreWebView2 is { } c) await SyncYouTubeScriptAsync(t, c);

        // On recharge la page pour que le changement se voie tout de suite.
        tab.BlockedCount = 0;
        core.Reload();
        UpdateAdBlockUi();
    }
}
