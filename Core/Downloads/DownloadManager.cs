using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace BakasableNav;

/// <summary>
/// Reçoit tous les téléchargements du navigateur et choisit le bon moteur :
/// gros fichier (4 Mo et plus) sur un serveur qui accepte le découpage → notre moteur multi-connexions ;
/// sinon → le moteur du navigateur (qui garde sa vérification SmartScreen).
/// </summary>
public sealed class DownloadManager
{
    private const long MinFastBytes = 4L * 1024 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);

    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastTick = DateTime.UtcNow;

    public DownloadManager(AppSettings settings)
    {
        _settings = settings;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,                         // on suit les redirections nous-mêmes (cookies du bon site)
            UseCookies = false,                                // cookies fournis par le navigateur
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 32,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _timer.Tick += (_, _) => Tick();
    }

    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>Un téléchargement vient de commencer (pour ouvrir le panneau).</summary>
    public event Action? DownloadAdded;

    /// <summary>Quelque chose a bougé (pour mettre à jour le bouton de la barre d'outils).</summary>
    public event Action? Changed;

    public bool HasActive => Items.Any(i => i.State == DownloadState.Downloading);

    /// <summary>Avancement global des téléchargements en cours (0 à 1), ou null s'il n'y en a pas.</summary>
    public double? OverallProgress
    {
        get
        {
            var active = Items.Where(i => i.State == DownloadState.Downloading && i.TotalBytes is > 0).ToList();
            if (active.Count == 0) return null;
            return active.Sum(i => (double)i.ReceivedBytes) / active.Sum(i => (double)i.TotalBytes!.Value);
        }
    }

    // =====================================================================
    // Arrivée d'un téléchargement
    // =====================================================================

    public async void OnDownloadStarting(CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            e.Handled = true; // pas la petite fenêtre d'Edge : on affiche notre panneau
            var operation = e.DownloadOperation;

            var fast = await TryProbeAsync(core, operation.Uri);
            if (fast != null)
            {
                e.Cancel = true; // on prend le relais
                StartFast(fast.Value.Info, fast.Value.Total, e.ResultFilePath);
            }
            else
            {
                TrackNative(operation);
            }
            DownloadAdded?.Invoke();
        }
        catch (Exception ex)
        {
            DebugLog.Write("Téléchargement : erreur de prise en charge, moteur du navigateur utilisé : " + ex.Message);
            try { TrackNative(e.DownloadOperation); } catch (Exception) { }
        }
        finally
        {
            deferral.Complete();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Demande au serveur le tout premier octet du fichier pour savoir s'il accepte le découpage
    /// et quelle est la taille totale. On suit les redirections en envoyant à chaque site ses propres cookies.
    /// </summary>
    private async Task<(RequestInfo Info, long Total)?> TryProbeAsync(CoreWebView2 core, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var current)) return null;
        var userAgent = core.Settings.UserAgent;
        var referer = RefererFor(core.Source, current);

        using var timeout = new CancellationTokenSource(ProbeTimeout);
        for (int hop = 0; hop < 10; hop++)
        {
            if (current.Scheme != Uri.UriSchemeHttps && current.Scheme != Uri.UriSchemeHttp) return null;

            var cookie = await CookieHeaderAsync(core, current);
            var info = new RequestInfo(current, userAgent, referer, cookie, null);

            using var request = SegmentedDownload.CreateRequest(info);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (response.StatusCode != HttpStatusCode.PartialContent) return null;
            if (response.Content.Headers.ContentRange is not { From: 0, Length: long total } || total < MinFastBytes) return null;
            if (response.Content.Headers.ContentType?.MediaType == "text/html") return null; // page de connexion, pas un fichier

            // Pour vérifier que le fichier ne change pas sur le serveur pendant le téléchargement.
            RangeConditionHeaderValue? ifRange = null;
            if (response.Headers.ETag is { IsWeak: false } etag) ifRange = new RangeConditionHeaderValue(etag);
            else if (response.Content.Headers.LastModified is { } modified) ifRange = new RangeConditionHeaderValue(modified);

            DebugLog.Write($"Téléchargement rapide : {current} ({total} octets)");
            return (info with { IfRange = ifRange }, total);
        }
        return null;
    }

    private static async Task<string> CookieHeaderAsync(CoreWebView2 core, Uri url)
    {
        var cookies = await core.CookieManager.GetCookiesAsync(url.AbsoluteUri);
        return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
    }

    /// <summary>Comme un navigateur : l'adresse complète pour le même site, juste le nom du site sinon.</summary>
    private static string? RefererFor(string pageUrl, Uri target)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps && page.Scheme != Uri.UriSchemeHttp)
            return null;
        if (page.Scheme == Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttps) return null;
        return page.GetLeftPart(UriPartial.Authority) == target.GetLeftPart(UriPartial.Authority)
            ? page.AbsoluteUri
            : page.GetLeftPart(UriPartial.Authority) + "/";
    }

    // =====================================================================
    // Les deux moteurs
    // =====================================================================

    private void StartFast(RequestInfo info, long total, string suggestedPath)
    {
        var finalPath = FileHelper.UniquePath(suggestedPath, _reservedPaths);
        _reservedPaths.Add(finalPath);
        var tempPath = finalPath + FileHelper.TempExtension;

        var item = new DownloadItem
        {
            FileName = Path.GetFileName(finalPath),
            FilePath = finalPath,
            Url = info.Url.AbsoluteUri,
            TotalBytes = total,
            TempPath = tempPath,
            Engine = new SegmentedDownload(_http, info, total, tempPath, _settings.DownloadConnections),
        };
        Items.Insert(0, item);
        RunFast(item);
    }

    private async void RunFast(DownloadItem item)
    {
        var cts = new CancellationTokenSource();
        item.Cts = cts;
        item.CancelRequested = false;
        item.State = DownloadState.Downloading;
        item.Error = null;
        item.Refresh();
        EnsureTimer();

        try
        {
            await item.Engine!.RunAsync(cts.Token);
            item.ReceivedBytes = item.Engine.Received;

            // Fini : on donne son vrai nom au fichier et on le marque « vient d'Internet ».
            var finalPath = item.FilePath;
            if (File.Exists(finalPath)) finalPath = FileHelper.UniquePath(finalPath, Array.Empty<string>());
            File.Move(item.TempPath!, finalPath);
            FileHelper.MarkFromInternet(finalPath);
            item.FilePath = finalPath;
            item.FileName = Path.GetFileName(finalPath);
            item.State = DownloadState.Completed;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (item.CancelRequested) FinishCanceled(item);
            else item.State = DownloadState.Paused;
        }
        catch (Exception ex)
        {
            item.State = DownloadState.Failed;
            item.Error = ex is FatalDownloadException
                ? ex.Message
                : "connexion perdue. Clique sur Réessayer pour reprendre là où ça s'est arrêté.";
            DebugLog.Write("Téléchargement échoué : " + ex);
        }
        finally
        {
            item.BytesPerSecond = 0;
            item.Connections = 0;
            if (!item.IsActive) _reservedPaths.Remove(item.FilePath);
            item.Refresh();
            Changed?.Invoke();
        }
    }

    private void TrackNative(CoreWebView2DownloadOperation operation)
    {
        var item = new DownloadItem
        {
            FileName = Path.GetFileName(operation.ResultFilePath),
            FilePath = operation.ResultFilePath,
            Url = operation.Uri,
            TotalBytes = (long?)operation.TotalBytesToReceive,
            Native = operation,
            Connections = 1,
        };

        operation.BytesReceivedChanged += (_, _) => item.ReceivedBytes = operation.BytesReceived;
        operation.StateChanged += (_, _) =>
        {
            item.ReceivedBytes = operation.BytesReceived;
            switch (operation.State)
            {
                case CoreWebView2DownloadState.Completed:
                    item.State = DownloadState.Completed;
                    break;
                case CoreWebView2DownloadState.Interrupted when operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused:
                    item.State = DownloadState.Paused;
                    break;
                case CoreWebView2DownloadState.Interrupted when operation.InterruptReason is CoreWebView2DownloadInterruptReason.UserCanceled or CoreWebView2DownloadInterruptReason.UserShutdown:
                    item.State = DownloadState.Canceled;
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    item.State = DownloadState.Failed;
                    item.Error = NativeError(operation.InterruptReason);
                    break;
                default:
                    item.State = DownloadState.Downloading;
                    break;
            }
            if (!item.IsActive) item.BytesPerSecond = 0;
            item.Refresh();
            Changed?.Invoke();
        };

        Items.Insert(0, item);
        EnsureTimer();
    }

    private static string NativeError(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.FileMalicious or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed
            => "fichier bloqué car jugé dangereux.",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "pas assez de place sur le disque.",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "accès au dossier refusé.",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden
            => "le site refuse l'accès.",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkTimeout
            or CoreWebView2DownloadInterruptReason.NetworkDisconnected => "connexion perdue.",
        _ => "le téléchargement a été interrompu.",
    };

    // =====================================================================
    // Actions du panneau
    // =====================================================================

    public void Pause(DownloadItem item)
    {
        if (!item.CanPause) return;
        if (item.Native != null) item.Native.Pause();
        else item.Cts?.Cancel();
    }

    public void Resume(DownloadItem item)
    {
        if (!item.CanResume) return;
        if (item.Native != null) item.Native.Resume();
        else RunFast(item);
    }

    public void Retry(DownloadItem item)
    {
        if (item.CanRetry) RunFast(item);
    }

    public void Cancel(DownloadItem item)
    {
        if (!item.CanCancel) return;
        if (item.Native != null)
        {
            item.Native.Cancel();
            return;
        }
        if (item.State == DownloadState.Downloading)
        {
            item.CancelRequested = true;
            item.Cts?.Cancel(); // RunFast terminera l'annulation
        }
        else
        {
            FinishCanceled(item);
            item.Refresh();
            Changed?.Invoke();
        }
    }

    private void FinishCanceled(DownloadItem item)
    {
        item.State = DownloadState.Canceled;
        if (item.TempPath != null) FileHelper.TryDelete(item.TempPath);
        _reservedPaths.Remove(item.FilePath);
    }

    /// <summary>Fermeture du navigateur : on arrête tout et on supprime les fichiers inachevés.</summary>
    public void CancelAll()
    {
        foreach (var item in Items.Where(i => i.IsActive).ToList())
        {
            if (item.Native != null) { try { item.Native.Cancel(); } catch (Exception) { } }
            else
            {
                item.CancelRequested = true;
                item.Cts?.Cancel();
                if (item.TempPath != null) FileHelper.TryDelete(item.TempPath);
            }
        }
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.IsActive).ToList()) Items.Remove(item);
        Changed?.Invoke();
    }

    // =====================================================================
    // Vitesse et avancement (deux fois par seconde, seulement s'il y a des téléchargements en cours)
    // =====================================================================

    private void EnsureTimer()
    {
        if (_timer.IsEnabled) return;
        _lastTick = DateTime.UtcNow;
        foreach (var item in Items) item.LastSampleBytes = item.Engine?.Received ?? item.ReceivedBytes;
        _timer.Start();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        double seconds = Math.Max(0.1, (now - _lastTick).TotalSeconds);
        _lastTick = now;

        foreach (var item in Items.Where(i => i.State == DownloadState.Downloading))
        {
            if (item.Engine != null)
            {
                item.ReceivedBytes = item.Engine.Received;
                item.Connections = item.Engine.ActiveConnections;
            }
            double instant = Math.Max(0, item.ReceivedBytes - item.LastSampleBytes) / seconds;
            item.LastSampleBytes = item.ReceivedBytes;
            // Vitesse lissée, pour qu'elle ne saute pas dans tous les sens.
            item.BytesPerSecond = item.BytesPerSecond <= 0 ? instant : item.BytesPerSecond * 0.7 + instant * 0.3;
            item.Refresh();
        }

        if (!HasActive) _timer.Stop();
        Changed?.Invoke();
    }
}
