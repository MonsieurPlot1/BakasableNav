using System.IO;
using System.Net.Http;

namespace BakasableNav;

/// <summary>
/// Gère les listes de filtres (EasyList, EasyPrivacy, Liste FR) : copie gardée
/// sur le disque, téléchargement si elle a plus de 4 jours, puis lecture.
/// </summary>
public sealed class FilterListStore
{
    private sealed record ListInfo(string FileName, string Url);

    private static readonly ListInfo[] Lists =
    {
        new("easylist.txt", "https://easylist.to/easylist/easylist.txt"),
        new("easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt"),
        new("liste_fr.txt", "https://easylist-downloads.adblockplus.org/liste_fr.txt"),
    };

    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(4);

    private readonly string _folder;
    private volatile AdFilter _current = AdFilter.Empty;
    private volatile string _statusText = "Listes pas encore chargées";
    private long _lastUpdatedTicks; // 0 = inconnu

    public FilterListStore(string folder) => _folder = folder;

    /// <summary>Le filtre à utiliser. Remplacé d'un coup quand de nouvelles listes sont lues.</summary>
    public AdFilter Current => _current;

    /// <summary>Petit texte français pour l'interface.</summary>
    public string StatusText => _statusText;

    public string ListNames => "EasyList, EasyPrivacy et Liste FR";

    /// <summary>Date de la liste la plus ancienne (UTC), ou null si rien n'est gardé.</summary>
    public DateTime? LastUpdatedUtc
    {
        get { long t = Interlocked.Read(ref _lastUpdatedTicks); return t == 0 ? null : new DateTime(t, DateTimeKind.Utc); }
    }

    /// <summary>Peut être appelé depuis n'importe quel thread.</summary>
    public event Action? Changed;

    /// <summary>Charge le disque, télécharge si besoin, relit. Ne lance jamais d'erreur.</summary>
    public Task StartAsync() => Task.Run(async () =>
    {
        try
        {
            Directory.CreateDirectory(_folder);

            bool loaded = false;
            if (Lists.Any(l => File.Exists(PathOf(l))))
            {
                loaded = Reload();
            }

            if (Lists.Any(l => IsMissingOrOld(l)))
            {
                _statusText = "Téléchargement des listes…";
                RaiseChanged();

                int ok = await DownloadAllAsync().ConfigureAwait(false);
                if (ok > 0) loaded = Reload() || loaded;

                if (!loaded)
                {
                    _statusText = "Listes indisponibles : pas de connexion";
                    RaiseChanged();
                }
                else if (ok == Lists.Length)
                {
                    _statusText = "Listes à jour";
                    RaiseChanged();
                }
                else
                {
                    _statusText = AgeText();
                    RaiseChanged();
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("FilterListStore : " + ex.Message);
                if (_current.RuleCount == 0) _statusText = "Listes indisponibles : pas de connexion";
                RaiseChanged();
            }
            catch { }
        }
    });

    private string PathOf(ListInfo l) => Path.Combine(_folder, l.FileName);

    private bool IsMissingOrOld(ListInfo l)
    {
        try
        {
            var path = PathOf(l);
            return !File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > MaxAge;
        }
        catch { return true; }
    }

    // Lit tous les fichiers gardés et remplace Current. Renvoie true s'il y a des règles.
    private bool Reload()
    {
        try
        {
            var filter = AdFilter.Parse(ReadAllLines());
            _current = filter;
            UpdateAge();
            _statusText = AgeText();
            RaiseChanged();
            return filter.RuleCount > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Lecture des listes : " + ex.Message);
            return false;
        }
    }

    private IEnumerable<string> ReadAllLines()
    {
        foreach (var l in Lists)
        {
            var path = PathOf(l);
            if (!File.Exists(path)) continue;
            foreach (var line in File.ReadLines(path)) yield return line;
        }
    }

    private void UpdateAge()
    {
        DateTime? oldest = null;
        foreach (var l in Lists)
        {
            var path = PathOf(l);
            if (!File.Exists(path)) continue;
            var t = File.GetLastWriteTimeUtc(path);
            if (oldest is null || t < oldest) oldest = t;
        }
        Interlocked.Exchange(ref _lastUpdatedTicks, oldest?.Ticks ?? 0);
    }

    private string AgeText()
    {
        var last = LastUpdatedUtc;
        if (last is null) return "Listes indisponibles : pas de connexion";
        int days = (int)(DateTime.UtcNow - last.Value).TotalDays;
        if (days < 1) return "Listes à jour";
        return days == 1 ? "Listes mises à jour il y a 1 jour" : $"Listes mises à jour il y a {days} jours";
    }

    // Télécharge les trois listes. Renvoie le nombre de réussites.
    private async Task<int> DownloadAllAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BakasableNav");
        var results = await Task.WhenAll(Lists.Select(l => DownloadOneAsync(http, l))).ConfigureAwait(false);
        return results.Count(r => r);
    }

    private async Task<bool> DownloadOneAsync(HttpClient http, ListInfo l)
    {
        var temp = PathOf(l) + ".tmp";
        try
        {
            var bytes = await http.GetByteArrayAsync(l.Url).ConfigureAwait(false);
            // Réponse bizarre (page de connexion d'un wifi d'hôtel…) : on garde l'ancienne copie.
            if (bytes.Length < 1000 || !System.Text.Encoding.UTF8.GetString(bytes, 0, 200).Contains("[Adblock")) return false;
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, PathOf(l), overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Téléchargement " + l.FileName + " : " + ex.Message);
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { }
    }
}
