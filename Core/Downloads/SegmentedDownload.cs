using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;

namespace BakasableNav;

/// <summary>Infos à renvoyer au site à chaque requête (comme le ferait le navigateur).</summary>
public sealed record RequestInfo(Uri Url, string UserAgent, string? Referer, string Cookie, RangeConditionHeaderValue? IfRange);

/// <summary>Erreur sans espoir de réessai (disque plein, fichier changé sur le serveur…).</summary>
public class FatalDownloadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Le site refuse le lien (expiré, fichier remplacé) : il faut lui en redemander un.</summary>
public sealed class LinkRefusedException(string message) : FatalDownloadException(message);

/// <summary>
/// Le moteur des téléchargements rapides : le fichier est découpé en morceaux,
/// chacun téléchargé par sa propre connexion, et écrit directement à sa place dans le fichier.
/// Quand une connexion a fini son morceau, elle vient aider celle qui a le plus de retard.
/// </summary>
public sealed class SegmentedDownload
{
    private const int BufferSize = 256 * 1024;            // 256 Ko lus à la fois
    private const long MinSplitBytes = 4L * 1024 * 1024;  // on ne coupe pas en dessous de 4 Mo
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private const int MaxFailuresInARow = 6;

    private sealed class Segment
    {
        public long Position;  // prochain octet à recevoir
        public long End;       // dernier octet du morceau (inclus)
        public bool Active;    // une connexion travaille dessus
        public long Remaining => End - Position + 1;
    }

    private enum Outcome { Done, ServerBusy }

    private readonly HttpClient _http;
    private RequestInfo _info;
    private long _total;
    private readonly string _tempPath;
    private readonly int _maxConnections;
    private readonly object _lock = new();
    private readonly List<Segment> _segments = new();
    private long _received;
    private int _workers;
    private Exception? _failure;

    public SegmentedDownload(HttpClient http, RequestInfo info, long total, string tempPath, int maxConnections)
    {
        _http = http;
        _info = info;
        _total = total;
        _tempPath = tempPath;
        _maxConnections = Math.Max(1, maxConnections);
    }

    public long Received => Interlocked.Read(ref _received);
    public int ActiveConnections => Volatile.Read(ref _workers);

    public string? Referer => _info.Referer;

    /// <summary>Nouveau lien pour le même fichier. S'il a changé sur le serveur, on repart de zéro.</summary>
    public void Renew(RequestInfo info, long total)
    {
        bool same = total == _total && Equals(info.IfRange, _info.IfRange);
        _info = info;
        _total = total;
        if (same) return;
        lock (_lock) _segments.Clear();
        Interlocked.Exchange(ref _received, 0);
    }

    /// <summary>Lance (ou reprend après une pause) le téléchargement jusqu'au bout.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        _failure = null;
        EnsureTempFile();

        using var handle = File.OpenHandle(_tempPath, FileMode.Open, FileAccess.Write, FileShare.Read, FileOptions.Asynchronous);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Un seul tour suffit presque toujours. S'il reste un morceau (des connexions refusées par le serveur
        // juste au moment où les autres finissaient), on refait un tour avec une seule connexion.
        for (int connections = _maxConnections; ; connections = 1)
        {
            var workers = new List<Task>();
            for (int i = 0; i < connections; i++)
            {
                var segment = TakeWork();
                if (segment == null) break;
                lock (_lock) _workers++; // compté avant de démarrer : chacune sait qu'elle n'est pas seule
                workers.Add(WorkerAsync(segment, handle, linked));
            }

            await Task.WhenAll(workers).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (_failure != null) ExceptionDispatchInfo.Capture(_failure).Throw();
            lock (_lock)
            {
                if (_segments.All(s => s.Remaining <= 0)) return;
            }
        }
    }

    private void EnsureTempFile()
    {
        // Reprise : le fichier et les morceaux sont toujours là.
        if (_segments.Count > 0 && File.Exists(_tempPath)) return;

        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_tempPath))!);
        if (drive.IsReady && drive.AvailableFreeSpace < _total)
            throw new FatalDownloadException($"pas assez de place sur le disque (il faut {FileHelper.FormatBytes(_total)}).");

        lock (_lock)
        {
            _segments.Clear();
            int count = (int)Math.Clamp(_total / MinSplitBytes, 1, _maxConnections);
            long size = _total / count;
            for (int i = 0; i < count; i++)
            {
                long start = i * size;
                long end = i == count - 1 ? _total - 1 : start + size - 1;
                _segments.Add(new Segment { Position = start, End = end });
            }
        }
        Interlocked.Exchange(ref _received, 0);

        using var file = new FileStream(_tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
        FileHelper.TryMakeSparse(file.SafeFileHandle);
        file.SetLength(_total);
    }

    /// <summary>
    /// Donne du travail à une connexion : d'abord un morceau abandonné,
    /// sinon la moitié du morceau qui a le plus de retard.
    /// </summary>
    private Segment? TakeWork()
    {
        lock (_lock)
        {
            var orphan = _segments.FirstOrDefault(s => !s.Active && s.Remaining > 0);
            if (orphan != null)
            {
                orphan.Active = true;
                return orphan;
            }

            var slowest = _segments.Where(s => s.Active).MaxBy(s => s.Remaining);
            if (slowest == null || slowest.Remaining < MinSplitBytes) return null;

            long middle = slowest.Position + slowest.Remaining / 2;
            var fresh = new Segment { Position = middle, End = slowest.End, Active = true };
            slowest.End = middle - 1;
            _segments.Add(fresh);
            return fresh;
        }
    }

    private async Task WorkerAsync(Segment first, SafeFileHandle handle, CancellationTokenSource linked)
    {
        bool counted = true;
        Segment? segment = first;
        try
        {
            while (segment != null)
            {
                var outcome = await DownloadSegmentAsync(segment, handle, linked.Token).ConfigureAwait(false);
                lock (_lock)
                {
                    segment.Active = false;
                    segment = null;
                    // Le serveur limite les connexions : celle-ci s'arrête, les autres finiront le travail.
                    if (outcome == Outcome.ServerBusy && _workers > 1)
                    {
                        _workers--;
                        counted = false;
                        return;
                    }
                }
                segment = TakeWork();
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // Pause, annulation, ou une autre connexion a échoué.
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref _failure, ex, null);
            linked.Cancel();
        }
        finally
        {
            lock (_lock)
            {
                if (segment != null) segment.Active = false;
                if (counted) _workers--;
            }
        }
    }

    private async Task<Outcome> DownloadSegmentAsync(Segment segment, SafeFileHandle handle, CancellationToken ct)
    {
        int failures = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                long from, to;
                lock (_lock) { from = segment.Position; to = segment.End; }
                if (from > to) return Outcome.Done;

                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(StallTimeout);
                try
                {
                    using var request = CreateRequest(_info);
                    request.Headers.Range = new RangeHeaderValue(from, to);
                    if (_info.IfRange != null) request.Headers.IfRange = _info.IfRange;

                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);

                    if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        if (ActiveConnections > 1) return Outcome.ServerBusy;
                        throw new HttpRequestException("Serveur occupé.");
                    }
                    if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout)
                        throw new HttpRequestException($"Erreur du serveur ({(int)response.StatusCode}).");
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != from || (range.Length ?? _total) != _total)
                    {
                        // Beaucoup de sites n'acceptent qu'une ou deux connexions et refusent les autres :
                        // tant qu'une autre avance, celle-ci s'arrête sans tout casser.
                        if (ActiveConnections > 1) return Outcome.ServerBusy;
                        throw new LinkRefusedException(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent
                            ? "le fichier a changé sur le serveur. Clique sur Réessayer."
                            : $"le site refuse le téléchargement ({(int)response.StatusCode}). Clique sur Réessayer, ou relance-le depuis le site.");
                    }

                    await using var stream = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    while (true)
                    {
                        stall.CancelAfter(StallTimeout); // la connexion doit donner des données au moins toutes les 30 s
                        int read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), stall.Token).ConfigureAwait(false);
                        if (read == 0) break;

                        long writeAt;
                        int keep;
                        lock (_lock)
                        {
                            writeAt = segment.Position;
                            keep = (int)Math.Min(read, segment.Remaining); // le morceau a pu être coupé en deux entre-temps
                        }
                        if (keep <= 0) return Outcome.Done;

                        try
                        {
                            await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, keep), writeAt, ct).ConfigureAwait(false);
                        }
                        catch (IOException ex)
                        {
                            throw new FatalDownloadException("impossible d'écrire sur le disque : " + ex.Message, ex);
                        }

                        lock (_lock) segment.Position += keep;
                        Interlocked.Add(ref _received, keep);
                        failures = 0;
                        if (keep < read) return Outcome.Done;
                    }

                    lock (_lock)
                    {
                        if (segment.Remaining <= 0) return Outcome.Done;
                    }
                    throw new IOException("Connexion coupée avant la fin du morceau.");
                }
                catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
                {
                    // Coupure réseau ou connexion bloquée : on réessaie en reprenant là où on en était.
                    if (++failures > MaxFailuresInARow) throw;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, failures * 2)), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TimeoutException or OperationCanceledException ||
        (ex is IOException && ex is not FatalDownloadException);

    public static HttpRequestMessage CreateRequest(RequestInfo info)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, info.Url)
        {
            // HTTP/1.1 : de vraies connexions séparées (en HTTP/2, tout passerait dans un seul tuyau).
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        request.Headers.TryAddWithoutValidation("User-Agent", info.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (info.Referer != null) request.Headers.TryAddWithoutValidation("Referer", info.Referer);
        if (info.Cookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", info.Cookie);
        return request;
    }
}
