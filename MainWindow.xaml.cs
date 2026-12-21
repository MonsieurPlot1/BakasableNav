using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BakasableNav;

public partial class MainWindow : Window
{
    // Page « Nouvel onglet » : rangée dans le programme, servie directement depuis la mémoire
    // (aucun fichier écrit sur le disque, et la version à partager tient en un seul .exe).
    private const string NewTabHost = "bakasable.example";
    private const string NewTabUrl = "https://" + NewTabHost + "/newtab.html";
    private static readonly byte[] NewTabPage = LoadInternalPage("BakasableNav.Pages.newtab.html");

    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly HashSet<string> _httpAllowedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _badCertificateHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly VisitedOrigins _visited = new();
    private readonly Dictionary<int, ProcessPriorityClass> _savedPriorities = new();
    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DownloadManager _downloads;
    private readonly List<BrowserTab> _parked = new(); // onglets fermés dont un téléchargement continue

    private CoreWebView2Environment? _env;
    private BubbleToggle _downloadsBubble = null!;
    private BrowserTab? _active;
    private bool _startupCleanupDone;
    private bool _closePending;     // on nous a demandé de fermer
    private bool _pageClosedItself; // … mais c'était seulement une page qui fermait son onglet
    private bool _closing;          // fermeture acceptée, nettoyage en cours
    private bool _closingDone;
    private bool _recovering;       // le moteur a planté, on le relance
    private DateTime _lastEngineCrash;
    private bool _sleeping;
    private bool _minimized;
    private bool _fullScreen;
    private bool _mica;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    public MainWindow()
    {
        // La couleur choisie, avant que la fenêtre se dessine (pas d'éclair de la couleur par défaut).
        Accent.Set(Accent.FromHex(_settings.AccentColor) ?? Accent.Default);
        InitializeComponent();
        // Petit écran ou zoom Windows élevé : la barre du haut ne doit pas dépasser.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        InitAccent();
        InitSearch();
        TabStrip.ItemsSource = _tabs;

        _downloads = new DownloadManager(_settings) { AnyCore = () => (_active ?? _tabs.FirstOrDefault())?.Core };
        DownloadList.ItemsSource = _downloads.Items;
        _downloads.DownloadAdded += () => DownloadsPopup.IsOpen = true;
        _downloads.Changed += UpdateDownloadsButton;
        _downloads.Changed += () => { if (_parked.Count > 0) Dispatcher.InvokeAsync(() => ReleaseParked()); };
        _downloadsBubble = new BubbleToggle(DownloadsPopup, DownloadsButton);
        UpdateDownloadsButton();
        InitAdBlock();

        _sleepTimer.Tick += async (_, _) => await SleepIdleTabsAsync();
        StateChanged += (_, _) => OnWindowStateChanged();
        Loaded += async (_, _) => await StartAsync();
        Appearance.Changed += OnAppearanceChanged;
        Closed += (_, _) => Appearance.Changed -= OnAppearanceChanged;
        UpdateGameModeButton();
        UpdateAddressMode();
    }

    // La fenêtre Windows existe : on peut lui demander l'effet verre et les coins arrondis.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _mica = WindowBackdrop.TryEnableMica(this, dark: !Appearance.IsLight);
        OnWindowStateChanged();
    }

    // Windows est passé du mode clair au mode sombre (ou l'inverse) : les couleurs suivent toutes seules,
    // il reste à prévenir Windows (Mica) et le moteur des pages.
    private void OnAppearanceChanged()
    {
        WindowBackdrop.SetDarkMode(this, dark: !Appearance.IsLight);
        foreach (var tab in _tabs)
        {
            tab.View.DefaultBackgroundColor = Appearance.ContentColor;
        }
        if ((_active ?? _tabs.FirstOrDefault())?.Core is { } core) ApplyColorScheme(core);
    }

    // Les sites et la page Nouvel onglet s'affichent en clair ou en sombre comme le navigateur.
    private static void ApplyColorScheme(CoreWebView2 core) =>
        core.Profile.PreferredColorScheme = Appearance.IsLight
            ? CoreWebView2PreferredColorScheme.Light
            : CoreWebView2PreferredColorScheme.Dark;

    // =====================================================================
    // Démarrage et onglets
    // =====================================================================

    private static string ProfileDir => Path.Combine(AppSettings.DataDir, "Profil");

    private async Task StartAsync()
    {
        try
        {
            _env = await CoreWebView2Environment.CreateAsync(null, ProfileDir);

            // Adresses passées au lancement (lien ouvert depuis une autre appli, ou onglets rouverts
            // après une mise à jour) : une par onglet, le premier au premier plan.
            var startUrls = Environment.GetCommandLineArgs().Skip(1)
                .Select(a => AddressHelper.ToUrl(a, _settings.SearchUrl))
                .OfType<string>()
                .ToList();

            if (startUrls.Count == 0)
            {
                var first = CreateTabAsync(NewTabUrl, activate: true);
                FocusAddressBar();
                await first;
            }
            for (int i = 0; i < startUrls.Count; i++)
            {
                await CreateTabAsync(startUrls[i], activate: i == 0);
            }
            _sleepTimer.Start();
            InitUpdater();
            _ = Dispatcher.InvokeAsync(ShowWelcomeIfNeeded, DispatcherPriority.Background);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "Le moteur WebView2 de Windows est introuvable.\n" +
                "Installe-le depuis https://go.microsoft.com/fwlink/p/?LinkId=2124703 puis relance Bakasable Nav.",
                "Bakasable Nav", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Bakasable Nav n'a pas pu démarrer :\n" + ex.Message,
                "Bakasable Nav", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    // Lit une page interne rangée dans le programme (voir EmbeddedResource dans BakasableNav.csproj).
    private static byte[] LoadInternalPage(string name)
    {
        using var page = typeof(MainWindow).Assembly.GetManifestResourceStream(name);
        if (page == null) return Array.Empty<byte>();
        using var copy = new MemoryStream();
        page.CopyTo(copy);
        return copy.ToArray();
    }

    // Le moteur demande une adresse de https://bakasable.example/ : on répond nous-mêmes, sans réseau.
    private void ServeInternalPage(CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_env == null || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
        e.Response = uri.AbsolutePath == "/newtab.html" && NewTabPage.Length > 0
            ? _env.CreateWebResourceResponse(new MemoryStream(NewTabPageWithAccent(), writable: false), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store")
            : _env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
    }

    // La page Nouvel onglet, dans la couleur choisie.
    private static byte[] NewTabPageWithAccent() =>
        System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(NewTabPage).Replace("/*BAKASABLE_ACCENT*/", AccentCss()));

    private static string AccentCss()
    {
        var a = Accent.Shown;
        return $":root{{--accent:{Accent.ToHex(Accent.Current)};--on-accent:{Accent.ToHex(Accent.OnShown)};" +
               $"--accent-text:{Accent.ToHex(a)};--ring:rgba({a.R},{a.G},{a.B},.45)}}";
    }

    /// <summary>
    /// Ouvre un onglet. Il s'affiche tout de suite ; la page arrive dès que son moteur est prêt.
    /// Renvoie null si l'onglet a été fermé entre-temps.
    /// </summary>
    private async Task<BrowserTab?> CreateTabAsync(string? url, bool activate, BrowserTab? opener = null)
    {
        var view = new WebView2
        {
            Visibility = Visibility.Hidden,
            DefaultBackgroundColor = Appearance.ContentColor,
        };
        var tab = new BrowserTab(view) { HiddenSince = DateTime.UtcNow, StartUrl = url, Url = url ?? string.Empty, Opener = opener };
        PageHost.Children.Add(view);
        _tabs.Add(tab);
        if (activate) ActivateTab(tab);

        try
        {
            await view.EnsureCoreWebView2Async(_env);
            if (!_tabs.Contains(tab) || tab.Core is not { } core) return null;
            ConfigureTab(tab, core);
            await SyncYouTubeScriptAsync(tab, core); // avant la première page (voir MainWindow.AdBlock.cs)

            // Au démarrage : on efface ce qui reste d'une session qui n'a pas pu faire son ménage
            // (PC éteint avec le navigateur ouvert, plantage).
            if (!_startupCleanupDone)
            {
                _startupCleanupDone = true;
                await CleanupAsync(core, deep: _visited.LeftFromLastSession);
            }

            if (!_tabs.Contains(tab)) return null;
            if (tab.StartUrl is { } start) OpenUrl(tab, start);
            tab.StartUrl = null;
            RefreshIfActive(tab);
            return tab;
        }
        catch (Exception)
        {
            if (!_tabs.Contains(tab)) return null; // fermé pendant sa création
            RemoveTab(tab);                        // pas d'onglet mort dans la barre
            throw;
        }
    }

    /// <summary>
    /// Ouvre une adresse dans un onglet, tout de suite ou dès que son moteur est prêt.
    /// Renvoie false si le moteur refuse l'adresse.
    /// </summary>
    private static bool OpenUrl(BrowserTab tab, string url)
    {
        if (tab.Core is not { } core)
        {
            tab.StartUrl = url;
            return true;
        }
        try
        {
            core.Navigate(url);
            return true;
        }
        catch (Exception)
        {
            tab.PendingUpgradeFrom = null;
            return false;
        }
    }

    private void ConfigureTab(BrowserTab tab, CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.IsPasswordAutosaveEnabled = false; // le futur coffre à mots de passe s'en chargera
        settings.IsGeneralAutofillEnabled = false;  // pas de mémorisation des formulaires
        settings.IsStatusBarEnabled = true;

        // Blocage des pisteurs : niveau le plus strict du moteur.
        core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Strict;
        ApplyColorScheme(core);

        // Le moteur nous montre chaque demande : on sert la page Nouvel onglet et on bloque les pubs
        // (voir MainWindow.AdBlock.cs).
        // « Document » : aussi pour les cadres d'un autre site posés dans la page (lecteurs vidéo, pubs).
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += (_, e) => OnWebResourceRequested(tab, e);
        core.WebMessageReceived += (_, e) => OnWebMessageReceived(tab, e);

        // Petit haut-parleur sur l'onglet qui fait du bruit (voir MainWindow.Audio.cs).
        HookAudio(tab, core);

        core.DocumentTitleChanged += (_, _) => { tab.Title = TitleFor(core); RefreshIfActive(tab); };
        core.SourceChanged += (_, _) => { tab.Url = core.Source; RefreshIfActive(tab); };
        core.HistoryChanged += (_, _) => RefreshIfActive(tab);
        core.NavigationStarting += (_, e) => OnNavigationStarting(tab, core, e);
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(tab, core, e);
        core.FrameNavigationStarting += (_, e) => RememberOrigin(e.Uri);
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(tab, e);
        core.WindowCloseRequested += (_, _) => OnPageClosedItself(tab);
        core.ProcessFailed += (_, e) => OnProcessFailed(e);
        core.ServerCertificateErrorDetected += (_, e) =>
        {
            if (Uri.TryCreate(e.RequestUri, UriKind.Absolute, out var bad)) _badCertificateHosts.Add(bad.Host);
        };
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (tab == _active) SetFullScreen(core.ContainsFullScreenElement);
        };
        core.DownloadStarting += (_, e) =>
        {
            _downloads.OnDownloadStarting(core, e);
            // Onglet ouvert juste pour un téléchargement : il est vide. On revient à la page d'où il vient,
            // ou à défaut on y met la page Nouvel onglet.
            if (core.Source is not ("" or "about:blank")) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (tab.Opener != null && _tabs.Contains(tab.Opener)) CloseTab(tab);
                else if (_tabs.Contains(tab)) OpenUrl(tab, NewTabUrl);
            });
        };
    }

    // Lien « ouvrir dans une nouvelle fenêtre » ou popup de connexion : on ouvre un onglet.
    private async void OnNewWindowRequested(BrowserTab from, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Fenêtre ouverte par la page sans aucun clic : c'est presque toujours une pub. Le moteur ne les bloque pas
        // tout seul. (Bloqueur en pause sur ce site : on laisse passer.)
        if (!e.IsUserInitiated && !IsAdBlockPaused(from.PageHost))
        {
            e.Handled = true;
            from.BlockedCount++;
            if (from == _active) UpdateAdBlockUi();
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            if (await CreateTabAsync(null, activate: true, opener: from) is { } tab) e.NewWindow = tab.Core;
            e.Handled = true;
        }
        catch (Exception ex)
        {
            // Si l'onglet n'a pas pu être créé, le moteur ouvrira sa propre fenêtre.
            DebugLog.Write("Nouvelle fenêtre : " + ex.Message);
        }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception) { /* l'onglet de départ a été fermé entre-temps */ }
        }
    }

    // Une page ferme son propre onglet (fin d'une connexion « Se connecter avec… »). Attention : juste avant de nous
    // prévenir, le composant WebView2 demande tout seul la fermeture de TOUTE la fenêtre. OnClosing attend donc
    // un instant avant d'obéir, et ce drapeau lui dit que seul l'onglet devait partir.
    private void OnPageClosedItself(BrowserTab tab)
    {
        if (_tabs.Count > 1 || !_tabs.Contains(tab)) _pageClosedItself = true;
        CloseTab(tab);
    }

    // Le moteur entier s'est arrêté (plus de mémoire, pilote graphique, Gestionnaire des tâches…) :
    // plus aucun onglet ne marche. On relance un moteur et on rouvre les mêmes pages.
    private void OnProcessFailed(CoreWebView2ProcessFailedEventArgs e)
    {
        DebugLog.Write($"Moteur : {e.ProcessFailedKind}");
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited || _recovering || _closing) return;
        _recovering = true;
        Dispatcher.InvokeAsync(RestartEngineAsync); // pas pendant l'événement : ses objets sont encore utilisés
    }

    private async Task RestartEngineAsync()
    {
        try
        {
            // Deux plantages coup sur coup : une des pages en est sûrement la cause, on ne les rouvre pas.
            bool again = DateTime.UtcNow - _lastEngineCrash < TimeSpan.FromSeconds(30);
            _lastEngineCrash = DateTime.UtcNow;
            int active = _active != null ? _tabs.IndexOf(_active) : 0;
            var urls = _tabs.Select(t => t.StartUrl ?? t.Url).Select(u => u.Length > 0 ? u : NewTabUrl).ToList();
            if (again || urls.Count == 0) urls = [NewTabUrl];
            active = Math.Clamp(active, 0, urls.Count - 1);

            _env = null;
            _active = null;
            foreach (var tab in _tabs.ToList()) RemoveTab(tab, activateNext: false);
            ReleaseParked(all: true);
            SetFullScreen(false);
            _savedPriorities.Clear();
            _downloads.OnEngineLost();

            _env = await CoreWebView2Environment.CreateAsync(null, ProfileDir);
            for (int i = 0; i < urls.Count; i++) await CreateTabAsync(urls[i], activate: i == active);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Le moteur des pages s'est arrêté et n'a pas pu redémarrer :\n" + ex.Message,
                "Bakasable Nav", MessageBoxButton.OK, MessageBoxImage.Error);
            if (_tabs.Count == 0) Close();
        }
        finally
        {
            _recovering = false;
        }
    }

    private void ActivateTab(BrowserTab tab)
    {
        bool changed = _active != tab;
        if (_active != null && changed)
        {
            LeaveFullScreen(_active);
            _active.IsActive = false;
            _active.View.Visibility = Visibility.Hidden;
            _active.HiddenSince = DateTime.UtcNow;
        }

        _active = tab;
        tab.IsActive = true;
        if (!_minimized)
        {
            tab.View.Visibility = Visibility.Visible;
            WakeUp(tab);
        }
        if (!changed)
        {
            UpdateToolbar();
            return;
        }

        // La barre d'adresse montre la nouvelle page, même si on était en train d'y taper autre chose.
        SetFullScreen(tab.Core?.ContainsFullScreenElement ?? false);
        CloseSuggestions();
        bool typing = AddressBox.IsKeyboardFocusWithin;
        UpdateToolbar(resetAddress: true);
        if (typing) FocusPage();
    }

    // On quitte un onglet en plein écran : sa page en sort aussi, sinon on y reviendrait sans aucune barre.
    private static void LeaveFullScreen(BrowserTab tab)
    {
        if (tab.Core is not { } core) return;
        try
        {
            if (core.ContainsFullScreenElement)
                _ = core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
        }
        catch (Exception)
        {
            // Onglet en cours de fermeture : rien à faire.
        }
    }

    private void CloseTab(BrowserTab tab)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;

        // Dernier onglet : on ferme le navigateur (le nettoyage a besoin d'un moteur encore vivant).
        if (_tabs.Count == 1)
        {
            Close();
            return;
        }

        RemoveTab(tab);
    }

    // Retire l'onglet de la barre et arrête sa page.
    private void RemoveTab(BrowserTab tab, bool activateNext = true)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;
        _tabs.RemoveAt(index);
        if (!_closing && !_recovering && tab.Core is { } core && _downloads.NeedsPage(core)) Park(tab);
        else StopPage(tab);

        if (_active != tab) return;
        _active = null;
        if (!activateNext || _tabs.Count == 0) return;
        ActivateTab(tab.Opener != null && _tabs.Contains(tab.Opener)
            ? tab.Opener
            : _tabs[Math.Min(index, _tabs.Count - 1)]);
    }

    private void StopPage(BrowserTab tab)
    {
        PageHost.Children.Remove(tab.View);
        try { tab.View.Dispose(); }
        catch (Exception ex) { DebugLog.Write("Fermeture d'onglet : " + ex.Message); }
    }

    // L'onglet disparaît de la barre, mais sa page reste, vide, muette et cachée, tant qu'elle télécharge.
    private void Park(BrowserTab tab)
    {
        LeaveFullScreen(tab);
        tab.View.Visibility = Visibility.Hidden;
        _parked.Add(tab);
        try { if (tab.Core is { } core) core.IsMuted = true; }
        catch (Exception ex) { DebugLog.Write("Onglet gardé : " + ex.Message); }
        ReleaseParked();
    }

    // À chaque nouvelle des téléchargements : les pages gardées qui ont fini sont arrêtées pour de bon.
    private void ReleaseParked(bool all = false)
    {
        foreach (var tab in _parked.ToList())
        {
            if (all || tab.Core is not { } core || !_downloads.NeedsPage(core))
            {
                _parked.Remove(tab);
                StopPage(tab);
            }
            else if (!tab.IsEmptied && !_downloads.IsStarting(core))
            {
                tab.IsEmptied = true; // une page vide ne consomme presque rien, et n'arrête pas le téléchargement
                OpenUrl(tab, "about:blank");
            }
        }
    }

    private void CycleTab(int direction)
    {
        if (_tabs.Count < 2 || _active == null) return;
        int index = (_tabs.IndexOf(_active) + direction + _tabs.Count) % _tabs.Count;
        ActivateTab(_tabs[index]);
    }

    private async Task NewTabFromUserAsync()
    {
        if (_env == null) return;
        try
        {
            var creation = CreateTabAsync(NewTabUrl, activate: true);
            FocusAddressBar(); // tout de suite : on peut taper sans attendre le moteur
            await creation;
        }
        catch (Exception ex)
        {
            DebugLog.Write("Nouvel onglet impossible : " + ex.Message);
        }
    }

    /// <summary>Le navigateur a été relancé alors qu'il est déjà ouvert : il revient devant, avec les liens demandés.</summary>
    public async Task OpenFromOtherLaunchAsync(string[] args)
    {
        if (_closing) return;
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();

        for (int i = 0; _env == null && i < 100; i++) await Task.Delay(100); // le moteur démarre encore
        if (_env == null) return;
        bool first = true;
        foreach (var url in args.Select(a => AddressHelper.ToUrl(a, _settings.SearchUrl)).OfType<string>())
        {
            await CreateTabAsync(url, activate: first);
            first = false;
        }
    }

    // =====================================================================
    // Sécurité : HTTPS forcé
    // =====================================================================

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        DebugLog.Write($"START id={e.NavigationId} redirect={e.IsRedirected} pending={tab.PendingUpgradeFrom} upgradeId={tab.UpgradeNavigationId} uri={e.Uri}");

        // C'est le démarrage de la version HTTPS qu'on vient de lancer : on relie les deux.
        if (tab.PendingUpgradeFrom != null)
        {
            tab.UpgradeNavigationId = e.NavigationId;
            tab.UpgradeFromUrl = tab.PendingUpgradeFrom;
            tab.PendingUpgradeFrom = null;
        }

        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;

        if (uri.Scheme == Uri.UriSchemeHttp && !_httpAllowedHosts.Contains(uri.Host) && !SiteHelper.IsLocalHost(uri.Host))
        {
            e.Cancel = true;

            // On vient d'essayer HTTPS et le site renvoie vers HTTP, ou port spécial : pas de HTTPS possible.
            if ((e.IsRedirected && tab.UpgradeNavigationId == e.NavigationId) || !uri.IsDefaultPort)
            {
                ShowHttpsFailure(tab, uri.AbsoluteUri);
                return;
            }

            var https = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri;
            tab.PendingUpgradeFrom = uri.AbsoluteUri;
            Dispatcher.InvokeAsync(() => OpenUrl(tab, https));
            return;
        }

        RememberOrigin(e.Uri);
        OnAdBlockNavigation(tab, uri, e.IsRedirected);

        // On quitte le site bloqué : on retire la barre. (Le moteur réessaie tout seul
        // le même site toutes les quelques secondes : dans ce cas la barre reste.)
        if (!e.IsRedirected && tab.HttpsFailedUrl != null &&
            !(Uri.TryCreate(tab.HttpsFailedUrl, UriKind.Absolute, out var failed) &&
              string.Equals(failed.Host, uri.Host, StringComparison.OrdinalIgnoreCase)))
        {
            tab.HttpsFailedUrl = null;
            RefreshIfActive(tab);
        }
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        DebugLog.Write($"DONE  id={e.NavigationId} ok={e.IsSuccess} status={e.WebErrorStatus} upgradeId={tab.UpgradeNavigationId} from={tab.UpgradeFromUrl}");
        if (tab.UpgradeNavigationId == e.NavigationId)
        {
            if (!e.IsSuccess && IsHttpsFailure(e.WebErrorStatus) && tab.UpgradeFromUrl != null)
                ShowHttpsFailure(tab, tab.UpgradeFromUrl);
            tab.UpgradeNavigationId = null;
            tab.UpgradeFromUrl = null;
        }
        // Le lien était un téléchargement : la page n'a pas changé, le bloqueur de pubs doit garder son site.
        if (Uri.TryCreate(core.Source, UriKind.Absolute, out var shown)) tab.PageHost = shown.Host;
        RefreshIfActive(tab);
    }

    private void ShowHttpsFailure(BrowserTab tab, string httpUrl)
    {
        DebugLog.Write($"HTTPS impossible -> barre affichée pour {httpUrl}");
        tab.HttpsFailedUrl = httpUrl;
        RefreshIfActive(tab);
    }

    private static bool IsHttpsFailure(CoreWebView2WebErrorStatus status) => status is
        // (Pas ConnectionAborted : c'est ce que répond un lien qui devient un téléchargement.)
        CoreWebView2WebErrorStatus.CannotConnect or
        CoreWebView2WebErrorStatus.ConnectionReset or
        CoreWebView2WebErrorStatus.Disconnected or
        CoreWebView2WebErrorStatus.ServerUnreachable or
        CoreWebView2WebErrorStatus.Timeout or
        CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse or
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or
        CoreWebView2WebErrorStatus.CertificateExpired or
        CoreWebView2WebErrorStatus.CertificateIsInvalid or
        CoreWebView2WebErrorStatus.CertificateRevoked or
        CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or
        CoreWebView2WebErrorStatus.Unknown;

    // =====================================================================
    // Sécurité : cookies et traces (option A)
    // =====================================================================

    private void RememberOrigin(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) &&
            u.Host != NewTabHost)
        {
            _visited.Add(u.GetLeftPart(UriPartial.Authority));
        }
    }

    /// <summary>
    /// Efface tout sauf les sites gardés (★).
    /// deep = false : cookies seulement (au démarrage).
    /// deep = true : cookies + données des sites visités + cache, historique, formulaires (à la fermeture).
    /// </summary>
    private async Task CleanupAsync(CoreWebView2 core, bool deep)
    {
        // Aucun site gardé : on vide tout d'un coup, c'est le plus sûr.
        if (deep && _settings.KeptSites.Count == 0)
        {
            await core.Profile.ClearBrowsingDataAsync();
            _visited.Clear();
            return;
        }

        var cookieManager = core.CookieManager;
        var cookies = await cookieManager.GetCookiesAsync(string.Empty);
        foreach (var cookie in cookies)
        {
            if (!SiteHelper.IsKept(cookie.Domain, _settings.KeptSites))
                cookieManager.DeleteCookie(cookie);
        }

        if (!deep) return;

        async Task ClearSiteAsync(string origin)
        {
            var args = JsonSerializer.Serialize(new { origin, storageTypes = "all" });
            try { await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", args); }
            catch (Exception ex) { DebugLog.Write($"Nettoyage de {origin} : {ex.Message}"); }
        }

        // Tous en même temps : avec beaucoup de sites visités, l'un après l'autre serait trop long.
        var work = _visited.ToList()
            .Where(o => Uri.TryCreate(o, UriKind.Absolute, out var u) && !SiteHelper.IsKept(u.Host, _settings.KeptSites))
            .Select(ClearSiteAsync)
            .ToList();
        work.Add(core.Profile.ClearBrowsingDataAsync(
            CoreWebView2BrowsingDataKinds.DiskCache |
            CoreWebView2BrowsingDataKinds.BrowsingHistory |
            CoreWebView2BrowsingDataKinds.DownloadHistory |
            CoreWebView2BrowsingDataKinds.GeneralAutofill |
            CoreWebView2BrowsingDataKinds.PasswordAutosave));
        await Task.WhenAll(work);
        _visited.Clear();
    }

    /// <summary>
    /// Ménage de la fermeture. Les pages sont arrêtées d'abord : encore ouvertes, elles réécriraient
    /// des cookies et des données juste après leur effacement. Un moteur vide fait ensuite le travail.
    /// </summary>
    private async Task CleanupAtCloseAsync()
    {
        if (_env == null) return;
        var cleaner = new WebView2 { Visibility = Visibility.Hidden };
        PageHost.Children.Add(cleaner);
        await cleaner.EnsureCoreWebView2Async(_env);
        foreach (var tab in _tabs.ToList()) RemoveTab(tab, activateNext: false);
        ReleaseParked(all: true);
        await Task.Delay(300); // le temps que les pages finissent de s'arrêter
        await CleanupAsync(cleaner.CoreWebView2, deep: true);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingDone) return;

        // La fermeture se fait juste après, une fois cet événement fini : le temps de savoir si c'était seulement
        // une page qui fermait son onglet (voir OnPageClosedItself), puis de faire le ménage.
        e.Cancel = true;
        if (_closePending) return;
        _closePending = true;
        _pageClosedItself = false;
        Dispatcher.InvokeAsync(CloseBrowserAsync);
    }

    private async Task CloseBrowserAsync()
    {
        if (_pageClosedItself)
        {
            _closePending = false;
            return;
        }

        if (_downloads.HasUnfinished && !ConfirmDialog.Ask(this,
                "Des téléchargements ne sont pas finis",
                "Si tu fermes Bakasable Nav maintenant, ils seront annulés.",
                confirmText: "Fermer"))
        {
            _closePending = false;
            Updater.CancelRestart(); // on reste ouvert : pas de mise à jour maintenant
            return;
        }

        _closing = true;
        try
        {
            SingleInstance.StopListening();
            _sleepTimer.Stop();
            _downloads.CancelAll();
            Hide(); // la fenêtre disparaît tout de suite, le ménage continue (6 s maximum)
            var cleanup = CleanupAtCloseAsync();
            if (await Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(6))) == cleanup) await cleanup;
        }
        catch (Exception ex)
        {
            // Le nettoyage ne doit jamais empêcher de fermer. Il sera repris au prochain lancement.
            DebugLog.Write("Nettoyage incomplet : " + ex.Message);
        }

        _settings.Save();
        _closingDone = true;
        Close();
    }

    // =====================================================================
    // Mode jeu : onglets endormis, priorité basse
    // =====================================================================

    private async Task SleepIdleTabsAsync()
    {
        if (_sleeping) return;
        _sleeping = true;
        try
        {
            var delay = _settings.GameMode ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(5);
            foreach (var tab in _tabs.ToList())
            {
                var core = tab.Core;
                bool hidden = tab != _active || _minimized;
                if (core == null || tab.IsAsleep || !hidden) continue;
                if (DateTime.UtcNow - tab.HiddenSince < delay) continue;
                if (tab.IsPlayingAudio)
                {
                    // On ne coupe jamais ta musique. En mode jeu, l'onglet est seulement mis au régime :
                    // le moteur vide ses caches et range sa mémoire plus souvent, mais le son continue.
                    if (_settings.GameMode && !tab.IsLightened)
                    {
                        try
                        {
                            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                            tab.IsLightened = true;
                            DebugLog.Write("Onglet allégé (il joue du son)");
                        }
                        catch (Exception)
                        {
                            // Onglet fermé entre-temps : rien à faire.
                        }
                    }
                    continue;
                }

                try
                {
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    if (!await core.TrySuspendAsync()) continue;
                    // On a pu cliquer sur l'onglet pendant qu'il s'endormait : on le réveille aussitôt.
                    if (tab == _active && !_minimized) WakeUp(tab);
                    else tab.IsAsleep = true;
                }
                catch (Exception)
                {
                    // Onglet fermé entre-temps ou pas endormable pour l'instant : on réessaiera.
                }
            }
        }
        finally
        {
            _sleeping = false;
        }
    }

    private static void WakeUp(BrowserTab tab)
    {
        if (tab.Core is not { } core) return;
        try
        {
            if (core.IsSuspended) core.Resume();
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch (Exception)
        {
            // Rien de grave : la page se réveille aussi toute seule en redevenant visible.
        }
        tab.IsAsleep = false;
        tab.IsLightened = false;
    }

    private void LowerBrowserPriority()
    {
        if (_env == null) return;
        IReadOnlyList<CoreWebView2ProcessInfo> processes;
        try { processes = _env.GetProcessInfos(); }
        catch (Exception) { return; } // moteur arrêté : rien à ralentir
        foreach (var info in processes)
        {
            try
            {
                using var process = Process.GetProcessById(info.ProcessId);
                _savedPriorities.TryAdd(info.ProcessId, process.PriorityClass);
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception)
            {
                // Processus déjà terminé : on passe.
            }
        }
    }

    private void RestoreBrowserPriority()
    {
        foreach (var (pid, priority) in _savedPriorities)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.PriorityClass = priority;
            }
            catch (Exception)
            {
                // Processus déjà terminé : on passe.
            }
        }
        _savedPriorities.Clear();
    }

    private void UpdateGameModeButton()
    {
        Paint(GameModeButton, _settings.GameMode ? "AccentTextBrush" : "SecondaryLabelBrush");
        GameModeButton.ToolTip = _settings.GameMode
            ? "Mode jeu activé : les onglets cachés s'endorment après 10 s (celui qui joue du son est seulement allégé). Quand tu réduis la fenêtre, le navigateur passe en priorité basse et rend sa mémoire à Windows."
            : "Mode jeu désactivé : les onglets cachés s'endorment après 5 min.";
    }

    // =====================================================================
    // Fenêtre : réduire, agrandir, plein écran
    // =====================================================================

    private void OnWindowStateChanged()
    {
        bool maximized = WindowState == WindowState.Maximized;
        // Une fenêtre sans cadre agrandie déborde un peu de l'écran : on compense.
        WindowFrame.Margin = maximized && !_fullScreen ? new Thickness(7) : new Thickness(0);
        // Windows 11 dessine lui-même un fin contour arrondi ; sous Windows 10, on trace le nôtre.
        bool ownBorder = !WindowBackdrop.IsWindows11 && !maximized && !_fullScreen;
        WindowFrame.BorderThickness = ownBorder ? new Thickness(1) : new Thickness(0);
        MaxRestoreButton.Content = maximized ? "\uE923" : "\uE922";
        MaxRestoreButton.ToolTip = maximized ? "Restaurer" : "Agrandir";

        if (WindowState == WindowState.Minimized && !_minimized)
        {
            _minimized = true;
            if (_active != null)
            {
                _active.View.Visibility = Visibility.Hidden;
                _active.HiddenSince = DateTime.UtcNow;
            }
            if (_settings.GameMode)
            {
                LowerBrowserPriority();
                // Une fois la fenêtre bien réduite, on rend à Windows la mémoire du programme lui-même.
                Dispatcher.InvokeAsync(MemoryHelper.FreeOwnMemory, DispatcherPriority.ApplicationIdle);
            }
        }
        else if (WindowState != WindowState.Minimized && _minimized)
        {
            _minimized = false;
            RestoreBrowserPriority();
            if (_active != null)
            {
                _active.View.Visibility = Visibility.Visible;
                WakeUp(_active);
            }
        }
    }

    // Vidéo en plein écran (YouTube, Twitch…) : on cache nos barres et on occupe tout l'écran.
    private void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        _fullScreen = on;

        var bars = on ? Visibility.Collapsed : Visibility.Visible;
        ToolbarRow.Visibility = bars;
        TabBarRow.Visibility = bars;

        if (on)
        {
            InfoBar.Visibility = Visibility.Collapsed;
            _stateBeforeFullScreen = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            // Changer de style remet les boutons de fenêtre de Windows : on les recache (effet verre).
            if (_mica) WindowBackdrop.HideNativeCaptionButtons(this);
            WindowState = WindowState.Normal;
            if (_stateBeforeFullScreen == WindowState.Maximized) WindowState = WindowState.Maximized;
            UpdateToolbar();
        }
        OnWindowStateChanged();
    }

    // =====================================================================
    // Barre d'outils
    // =====================================================================

    private void RefreshIfActive(BrowserTab tab)
    {
        if (tab == _active) UpdateToolbar();
    }

    private void UpdateToolbar(bool resetAddress = false)
    {
        var core = _active?.Core;
        var source = core?.Source ?? string.Empty;
        bool newTab = IsNewTabUrl(source);

        BackButton.IsEnabled = core?.CanGoBack ?? false;
        ForwardButton.IsEnabled = core?.CanGoForward ?? false;
        ReloadButton.IsEnabled = core != null;

        bool empty = newTab || source.Length == 0 || source == "about:blank";
        if (resetAddress || !AddressBox.IsKeyboardFocusWithin)
            AddressBox.Text = empty ? string.Empty : source;

        // Au repos, la barre d'adresse montre juste le nom du site, centré (comme Safari).
        var host = newTab ? null : HostOf(source);
        if (empty)
        {
            LockGlyph.Text = "\uE721"; // loupe
            Paint(LockGlyph, "SecondaryLabelBrush");
            Paint(AddressDisplayText, "SecondaryLabelBrush");
            AddressDisplayText.Text = "Rechercher ou saisir une adresse";
            AddressFrame.ToolTip = null;
        }
        else
        {
            // HTTPS demandé mais refusé par le site : pas de cadenas, puisque rien n'est sécurisé.
            // Pareil si tu es passé outre l'avertissement d'un certificat périmé ou faux.
            bool badCertificate = host != null && _badCertificateHosts.Contains(host);
            bool secure = source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                          _active?.HttpsFailedUrl == null && !badCertificate;
            LockGlyph.Text = secure ? "\uE72E" : "\uE7BA"; // cadenas ou attention
            Paint(LockGlyph, secure ? "SecondaryLabelBrush" : "WarningBrush");
            Paint(AddressDisplayText, "LabelBrush");
            AddressDisplayText.Text = host != null ? DisplayHost(host) : source;
            AddressFrame.ToolTip = secure
                ? "Connexion sécurisée (HTTPS)"
                : badCertificate
                    ? "Connexion non sécurisée : le certificat de ce site n'est pas valable"
                    : "Connexion non sécurisée : les données ne sont pas chiffrées";
        }

        bool kept = host != null && SiteHelper.IsKept(host, _settings.KeptSites);
        KeepButton.IsEnabled = host != null;
        KeepButton.Content = kept ? "\uE735" : "\uE734"; // étoile pleine / vide
        Paint(KeepButton, kept ? "AccentTextBrush" : "LabelBrush");
        KeepButton.ToolTip = host == null
            ? "Garder un site : tu y restes connecté"
            : kept
                ? $"{SiteHelper.SiteOf(host)} est gardé : tu y restes connecté. Clique pour ne plus le garder."
                : $"Garder {SiteHelper.SiteOf(host)} : tu y resteras connecté (ses cookies ne seront pas effacés à la fermeture).";

        InfoBar.Visibility = _active?.HttpsFailedUrl != null && !_fullScreen ? Visibility.Visible : Visibility.Collapsed;
        Title = _active == null ? "Bakasable Nav" : $"{_active.Title} – Bakasable Nav";
        UpdateAdBlockUi();
    }

    private void FocusAddressBar()
    {
        Keyboard.Focus(AddressBox);
        AddressBox.SelectAll();
    }

    private void FocusPage() => _active?.View.Focus();

    // Couleur liée au thème : elle change toute seule quand Windows passe en clair ou en sombre.
    private static void Paint(FrameworkElement element, string brushKey) =>
        element.SetResourceReference(TextElement.ForegroundProperty, brushKey);

    // « www.exemple.com » s'affiche « exemple.com ».
    private static string DisplayHost(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    // Barre d'adresse : le nom du site centré au repos, le champ de saisie quand on tape dedans.
    private void UpdateAddressMode()
    {
        bool editing = AddressBox.IsKeyboardFocusWithin;
        AddressBox.Opacity = editing ? 1 : 0;
        AddressDisplay.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditGlyph.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        AddressPlaceholder.Visibility = editing && AddressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddressRing.Visibility = editing ? Visibility.Visible : Visibility.Hidden;
        AddressFrame.SetResourceReference(Border.BackgroundProperty, editing ? "FieldFocusedBrush" : "GlassFillBrush");
    }

    private static bool IsNewTabUrl(string url) =>
        url.StartsWith("https://" + NewTabHost + "/", StringComparison.OrdinalIgnoreCase);

    private static string? HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) &&
        u.Host != NewTabHost
            ? u.Host
            : null;

    private static string TitleFor(CoreWebView2 core) =>
        !string.IsNullOrWhiteSpace(core.DocumentTitle) ? core.DocumentTitle : HostOf(core.Source) ?? "Nouvel onglet";

    // =====================================================================
    // Téléchargements
    // =====================================================================

    private void UpdateDownloadsButton()
    {
        var progress = _downloads.OverallProgress;
        int running = _downloads.Items.Count(i => i.State == DownloadState.Downloading);

        Paint(DownloadsButton, running > 0 ? "AccentTextBrush" : "LabelBrush");
        DownloadsProgressTrack.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        DownloadsProgressFill.Width = DownloadsProgressTrack.Width * Math.Clamp(progress ?? 0, 0, 1);
        DownloadsButton.ToolTip = running switch
        {
            0 => "Téléchargements",
            1 => "Téléchargements : 1 en cours",
            _ => $"Téléchargements : {running} en cours",
        };
        DownloadsEmpty.Visibility = _downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Ferme les bulles ⬇, 🛡 et ⚙. Répond vrai s'il y en avait une d'ouverte.</summary>
    private bool CloseBubbles()
    {
        if (!DownloadsPopup.IsOpen && !AdBlockPopup.IsOpen && !SettingsPopup.IsOpen) return false;
        DownloadsPopup.IsOpen = AdBlockPopup.IsOpen = SettingsPopup.IsOpen = false;
        return true;
    }

    private void Downloads_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadsBubble.ShouldOpen()) DownloadsPopup.IsOpen = true;
    }

    private static DownloadItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;

    private void DownloadPause_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } item) _downloads.Pause(item); }

    private void DownloadResume_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } item) _downloads.Resume(item); }

    private void DownloadRetry_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } item) _downloads.Retry(item); }

    private void DownloadCancel_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } item) _downloads.Cancel(item); }

    private void DownloadOpen_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        // Windows vérifie le fichier à l'ouverture (il porte la marque « vient d'Internet »).
        try { Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "Impossible d'ouvrir le fichier :\n" + ex.Message, "Bakasable Nav"); }
    }

    private void DownloadShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        try { Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""); }
        catch (Exception) { /* explorateur indisponible : rien à faire */ }
    }

    private void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _active?.Core?.Profile.DefaultDownloadFolderPath;
        if (string.IsNullOrEmpty(folder)) return;
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception) { /* dossier introuvable : rien à faire */ }
    }

    private void ClearDownloads_Click(object sender, RoutedEventArgs e)
    {
        _downloads.ClearFinished();
        UpdateDownloadsButton();
    }

    // =====================================================================
    // Clics et clavier
    // =====================================================================

    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BrowserTab tab) return;
        if (e.ChangedButton == MouseButton.Left) ActivateTab(tab);
        else if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); // clic molette = fermer
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab) CloseTab(tab);
        e.Handled = true;
    }

    private async void NewTab_Click(object sender, RoutedEventArgs e) => await NewTabFromUserAsync();

    private void Back_Click(object sender, RoutedEventArgs e) => _active?.Core?.GoBack();

    private void Forward_Click(object sender, RoutedEventArgs e) => _active?.Core?.GoForward();

    private void Reload_Click(object sender, RoutedEventArgs e) => _active?.Core?.Reload();

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        var host = HostOf(_active?.Core?.Source ?? string.Empty);
        if (host == null) return;
        var site = SiteHelper.SiteOf(host);
        if (!_settings.KeptSites.Remove(site)) _settings.KeptSites.Add(site);
        _settings.Save();
        UpdateToolbar();
    }

    private void GameMode_Click(object sender, RoutedEventArgs e)
    {
        _settings.GameMode = !_settings.GameMode;
        _settings.Save();
        UpdateGameModeButton();
    }

    private void InfoHttp_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.HttpsFailedUrl is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        _httpAllowedHosts.Add(uri.Host); // autorisé jusqu'à la fermeture du navigateur seulement
        _active.HttpsFailedUrl = null;
        OpenUrl(_active, url);
        UpdateToolbar();
    }

    private void InfoClose_Click(object sender, RoutedEventArgs e)
    {
        if (_active != null) _active.HttpsFailedUrl = null;
        UpdateToolbar();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaxRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitAddress(); // raccourci, calcul, adresse ou recherche (voir MainWindow.Search.cs)
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FocusPage();
            UpdateToolbar();
            e.Handled = true;
        }
    }

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBox.SelectAll();
        UpdateAddressMode();
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CloseSuggestions();
        UpdateAddressMode();
        // Clic ailleurs dans le navigateur : on remet l'adresse de la page si on a tapé sans valider.
        // (Si on passe juste à une autre fenêtre, on garde ce qui a été tapé.)
        if (e.NewFocus != null) UpdateToolbar();
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateAddressMode();
        UpdateSuggestions();
    }

    // Premier clic dans la barre d'adresse : tout sélectionner (au lieu de placer le curseur).
    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (AddressBox.IsKeyboardFocusWithin) return;
        e.Handled = true;
        AddressBox.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        // (Pas avec Alt : Ctrl+Alt, c'est AltGr, qui sert à écrire € ou @.)
        bool ctrl = mods.HasFlag(ModifierKeys.Control) && !mods.HasFlag(ModifierKeys.Alt);

        if (ctrl && key == Key.T) { _ = NewTabFromUserAsync(); e.Handled = true; }
        else if (ctrl && key == Key.W) { if (_active != null) CloseTab(_active); e.Handled = true; }
        else if ((ctrl && key == Key.L) || key == Key.F6) { FocusAddressBar(); e.Handled = true; }
        else if (ctrl && key == Key.Tab) { CycleTab(mods.HasFlag(ModifierKeys.Shift) ? -1 : 1); e.Handled = true; }
        else if (key == Key.F5 || (ctrl && key == Key.R)) { _active?.Core?.Reload(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && key == Key.Left) { _active?.Core?.GoBack(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && key == Key.Right) { _active?.Core?.GoForward(); e.Handled = true; }
        else if (key == Key.Escape && CloseBubbles()) e.Handled = true;

        base.OnPreviewKeyDown(e);
    }
}
