using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace BakasableNav;

/// <summary>
/// Mises à jour automatiques, depuis la page des versions du projet sur GitHub.
///
/// 1. Peu après le lancement (puis toutes les 6 heures), on demande à GitHub la dernière version.
/// 2. Si elle est plus récente, son .exe est téléchargé en fond dans %LOCALAPPDATA%\BakasableNav\MiseAJour,
///    et on vérifie son empreinte SHA-256 (donnée par GitHub) : un fichier abîmé ou modifié est jeté.
/// 3. Un bouton « Mettre à jour » apparaît. Un clic ferme le navigateur, met le nouveau .exe à la place
///    de l'ancien et relance, avec les mêmes onglets. Si on ne clique pas, ça se fait au lancement suivant.
///
/// Windows ne laisse pas écraser un programme en marche, mais il laisse le renommer : l'ancien .exe
/// devient « .old », le nouveau prend sa place, et le .old est effacé au lancement d'après.
/// </summary>
public sealed class Updater
{
    private const string Repo = "MonsieurPlot1/BakasableNav";
    private const string AssetName = "BakasableNav.exe";
    private const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    private static readonly string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private static readonly string AllowedDownloadPrefix = "https://github.com/" + Repo + "/releases/download/";

    private static readonly string Folder = Path.Combine(AppSettings.DataDir, "MiseAJour");
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static string[]? _restartArgs;

    /// <summary>Version qui tourne (celle écrite dans BakasableNav.csproj).</summary>
    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>
    /// Les mises à jour ne marchent que pour la version à partager (un seul .exe).
    /// Pendant le développement (dotnet run), le .exe est accompagné de BakasableNav.dll : on ne touche à rien.
    /// </summary>
    public static bool IsEnabled { get; } =
        Environment.ProcessPath is { } exe &&
        !File.Exists(Path.Combine(Path.GetDirectoryName(exe) ?? string.Empty, "BakasableNav.dll"));

    /// <summary>Version téléchargée et vérifiée, prête à être installée (null : rien en attente).</summary>
    public Version? ReadyVersion { get; private set; }

    /// <summary>
    /// Nouvelle version sortie, mais impossible de l'installer toute seule (dossier protégé, comme Program Files) :
    /// on propose d'ouvrir la page de téléchargement.
    /// </summary>
    public Version? ManualVersion { get; private set; }

    public string ReleasesPageUrl => ReleasesPage;

    /// <summary>Peut être appelé depuis n'importe quel thread.</summary>
    public event Action? Changed;

    // =====================================================================
    // Vérification et téléchargement (en fond)
    // =====================================================================

    /// <summary>Vérifie maintenant puis toutes les 6 heures. Ne lance jamais d'erreur.</summary>
    public Task RunAsync() => Task.Run(async () =>
    {
        if (!IsEnabled) return;

        // Une version déjà téléchargée lors d'une session précédente ? Le bouton apparaît tout de suite.
        var pending = FindPending();
        if (pending != null)
        {
            ReadyVersion = pending.Value.Version;
            Changed?.Invoke();
            return;
        }

        await Task.Delay(FirstCheckDelay);
        while (ReadyVersion == null)
        {
            try { await CheckOnceAsync(); }
            catch (Exception ex) { DebugLog.Write("MAJ : vérification impossible : " + ex.Message); }
            if (ReadyVersion != null) break;
            await Task.Delay(CheckInterval);
        }
    });

    private async Task CheckOnceAsync()
    {
        using var http = CreateClient(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        request.Headers.Add("Accept", "application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode) return;

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var latest = ParseVersion(root.GetProperty("tag_name").GetString());
        if (latest == null || latest <= Current) return;

        // Le fichier BakasableNav.exe de cette version, avec son empreinte SHA-256.
        JsonElement? asset = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
            {
                asset = a;
                break;
            }
        }
        var url = asset?.GetProperty("browser_download_url").GetString();
        var digest = asset is { } d && d.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
        var sha256 = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? digest["sha256:".Length..].ToLowerInvariant()
            : null;

        // Pas de fichier, pas d'empreinte, adresse inattendue, ou dossier du .exe protégé :
        // on ne fait que prévenir, avec un lien vers la page de téléchargement.
        if (url == null || sha256 == null || sha256.Length != 64 ||
            !url.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal) || !CanReplaceExe())
        {
            ManualVersion = latest;
            Changed?.Invoke();
            return;
        }

        if (await DownloadAsync(url, sha256, latest))
        {
            ReadyVersion = latest;
            Changed?.Invoke();
        }
    }

    private static async Task<bool> DownloadAsync(string url, string sha256, Version version)
    {
        Directory.CreateDirectory(Folder);
        var exe = PendingExePath(version);
        var part = exe + ".part";

        using (var http = CreateClient(TimeSpan.FromMinutes(15)))
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            if (!response.IsSuccessStatusCode) return false;
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
            // Connexion bloquée : on abandonne et on réessaiera plus tard, au lieu d'attendre pour toujours.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            await source.CopyToAsync(target, limit.Token);
        }

        if (HashOf(part) != sha256)
        {
            DebugLog.Write("MAJ : empreinte différente, fichier jeté");
            File.Delete(part);
            return false;
        }

        await File.WriteAllTextAsync(PendingHashPath(version), sha256);
        File.Move(part, exe, overwrite: true);
        DebugLog.Write($"MAJ : version {version} prête");
        return true;
    }

    // =====================================================================
    // Installation : au redémarrage demandé, ou au lancement suivant
    // =====================================================================

    /// <summary>Le bouton « Mettre à jour » : à la fermeture, on installera puis relancera avec ces onglets.</summary>
    public static void RequestRestart(IEnumerable<string> tabUrls) => _restartArgs = tabUrls.ToArray();

    /// <summary>La fermeture a été annulée (téléchargements en cours, par exemple).</summary>
    public static void CancelRestart() => _restartArgs = null;

    /// <summary>Tout à la fin du programme : si on a cliqué sur « Mettre à jour », on installe et on relance.</summary>
    public static void RestartIfRequested()
    {
        if (_restartArgs == null || Environment.ProcessPath is not { } exe) return;
        TryInstallPending();
        Launch(exe, _restartArgs); // même en cas d'échec : le navigateur revient, dans son ancienne version
    }

    /// <summary>
    /// Au lancement : une version attend ? On l'installe, on la lance à notre place et on rend true
    /// (le programme actuel doit alors s'arrêter tout de suite).
    /// </summary>
    public static bool InstallPendingAtStartup(string[] args)
    {
        if (!IsEnabled || Environment.ProcessPath is not { } exe) return false;
        if (!TryInstallPending()) return false;
        Launch(exe, args);
        return true;
    }

    /// <summary>Juste après une mise à jour : on efface l'ancien .exe (« .old »), dès qu'il est libéré.</summary>
    public static void CleanupOldExe()
    {
        if (!IsEnabled || Environment.ProcessPath is not { } exe) return;
        var dir = Path.GetDirectoryName(exe);
        if (dir == null) return;
        var pattern = Path.GetFileName(exe) + ".old*";
        if (!Directory.EnumerateFiles(dir, pattern).Any()) return;

        _ = Task.Run(async () =>
        {
            // L'ancienne version est peut-être encore en train de se fermer : on réessaie quelques fois.
            for (int i = 0; i < 10; i++)
            {
                bool left = false;
                foreach (var old in Directory.EnumerateFiles(dir, pattern))
                {
                    try { File.Delete(old); }
                    catch (Exception) { left = true; }
                }
                if (!left) return;
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        });
    }

    private static bool TryInstallPending()
    {
        var pending = FindPending();
        if (pending == null || Environment.ProcessPath is not { } exe) return false;
        var (version, newExe) = pending.Value;

        try
        {
            // Dernière vérification : le fichier n'a pas bougé depuis le téléchargement.
            var expected = File.ReadAllText(PendingHashPath(version)).Trim();
            if (HashOf(newExe) != expected)
            {
                DeletePending();
                return false;
            }

            // Copie complète d'abord, à côté : si le PC s'éteint au milieu, l'ancien .exe est toujours là.
            var fresh = exe + ".old-neuf"; // (ce nom est aussi effacé par CleanupOldExe s'il en reste un)
            File.Copy(newExe, fresh, overwrite: true);
            if (HashOf(fresh) != expected) throw new IOException("copie incomplète");

            // L'ancien .exe s'écarte (renommer un programme en marche est permis), le nouveau prend sa place.
            // Deux renommages : presque instantané.
            var old = FreeOldName(exe);
            File.Move(exe, old);
            try
            {
                File.Move(fresh, exe);
            }
            catch (Exception)
            {
                File.Move(old, exe); // on remet tout comme avant
                throw;
            }

            DeletePending();
            DebugLog.Write($"MAJ : version {version} installée");
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("MAJ : installation impossible : " + ex.Message);
            return false;
        }
    }

    // La version la plus récente téléchargée, si elle est plus récente que celle qui tourne.
    // Les restes plus anciens (ou abîmés) sont effacés.
    private static (Version Version, string Exe)? FindPending()
    {
        if (!Directory.Exists(Folder)) return null;
        (Version Version, string Exe)? best = null;
        foreach (var file in Directory.EnumerateFiles(Folder, "BakasableNav-*.exe"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["BakasableNav-".Length..];
            var version = ParseVersion(name);
            if (version == null || version <= Current || !File.Exists(PendingHashPath(version))) continue;
            if (best == null || version > best.Value.Version) best = (version, file);
        }
        if (best == null) DeletePending();
        return best;
    }

    private static void DeletePending()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.EnumerateFiles(Folder)) File.Delete(file);
        }
        catch (Exception)
        {
            // Un fichier encore ouvert : ce sera pour la prochaine fois.
        }
    }

    // Le dossier du .exe accepte-t-il qu'on y écrive ? (Non dans Program Files, par exemple.)
    private static bool CanReplaceExe()
    {
        var dir = Path.GetDirectoryName(Environment.ProcessPath);
        if (dir == null) return false;
        var probe = Path.Combine(dir, ".bakasable-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string FreeOldName(string exe)
    {
        var old = exe + ".old";
        for (int i = 2; File.Exists(old); i++)
        {
            try { File.Delete(old); }
            catch (Exception) { old = exe + ".old" + i; } // encore en marche (deux fenêtres ouvertes) : autre nom
        }
        return old;
    }

    private static void Launch(string exe, IEnumerable<string> args)
    {
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            int length = 0;
            foreach (var arg in args)
            {
                // Windows refuse de lancer un programme avec plus de 32 000 caractères d'adresses.
                if ((length += arg.Length + 3) > 30_000) break;
                start.ArgumentList.Add(arg);
            }
            Process.Start(start);
        }
        catch (Exception ex)
        {
            DebugLog.Write("MAJ : relance impossible : " + ex.Message);
        }
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"BakasableNav/{Current}");
        return http;
    }

    private static string HashOf(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string PendingExePath(Version v) => Path.Combine(Folder, $"BakasableNav-{v}.exe");
    private static string PendingHashPath(Version v) => Path.Combine(Folder, $"BakasableNav-{v}.sha256");

    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim().TrimStart('v', 'V');
        return Version.TryParse(text, out var v) ? Normalize(v) : null;
    }

    // 0.3 / 0.3.0 / 0.3.0.0 : même version.
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
