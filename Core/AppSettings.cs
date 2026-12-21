using System.IO;
using System.Text.Json;

namespace BakasableNav;

/// <summary>Réglages du navigateur, enregistrés dans %LOCALAPPDATA%\BakasableNav\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DataDir { get; } =
#if DEBUG
        // Version de test seulement : BAKASABLE_DATA range tout ailleurs, sans toucher aux vrais réglages.
        Environment.GetEnvironmentVariable("BAKASABLE_DATA") is { Length: > 0 } test ? test :
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BakasableNav");

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    /// <summary>Sites gardés (★) : leurs cookies ne sont pas effacés à la fermeture.</summary>
    public HashSet<string> KeptSites { get; set; } = new();

    /// <summary>Mode jeu : onglets cachés endormis vite, priorité basse quand la fenêtre est réduite.</summary>
    public bool GameMode { get; set; } = true;

    /// <summary>Nombre de connexions en parallèle pour les gros téléchargements.</summary>
    public int DownloadConnections { get; set; } = 8;

    /// <summary>Sites où le bloqueur de pubs est en pause (le site ne marchait pas bien avec).</summary>
    public HashSet<string> AdBlockPausedSites { get; set; } = new();

    /// <summary>Couleur du navigateur (« #0A84FF »). Vide : pas encore choisie, on la demande au lancement.</summary>
    public string? AccentColor { get; set; }

    /// <summary>Dernière couleur faite avec le mélangeur, gardée même si on repasse sur une couleur toute prête.</summary>
    public string? CustomAccentColor { get; set; }

    /// <summary>Moteur de recherche ({0} = ce qui est tapé).</summary>
    public string SearchUrl { get; set; } = "https://duckduckgo.com/?q={0}";

    /// <summary>Tes raccourcis de recherche, ajoutés dans la bulle des réglages.</summary>
    public List<SearchShortcut> Shortcuts { get; set; } = new();

    public static AppSettings Load()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(FilePath)) return new AppSettings();
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                settings.Repair();
                return settings;
            }
            catch (JsonException)
            {
                // Fichier abîmé : on repart des réglages par défaut, en gardant l'ancien à côté.
                try { File.Copy(FilePath, FilePath + ".abime", overwrite: true); }
                catch (Exception) { /* tant pis pour la copie */ }
                return new AppSettings();
            }
            catch (Exception)
            {
                // Fichier occupé un instant (antivirus, sauvegarde…) : on réessaie avant d'abandonner.
                if (attempt >= 5) return new AppSettings();
                Thread.Sleep(100);
            }
        }
    }

    // Fichier modifié à la main : une valeur vide ou absurde ne doit pas empêcher le navigateur de marcher.
    private void Repair()
    {
        KeptSites = Clean(KeptSites);
        AdBlockPausedSites = Clean(AdBlockPausedSites);
        DownloadConnections = Math.Clamp(DownloadConnections, 1, 32);
        if (SearchUrl is null || !SearchUrl.Contains("{0}") || !Uri.TryCreate(SearchUrl.Replace("{0}", "a"), UriKind.Absolute, out _))
            SearchUrl = new AppSettings().SearchUrl;
        Shortcuts = (Shortcuts ?? [])
            .Where(s => s is { Key.Length: > 0, Url: not null } && Uri.TryCreate(s.Url.Replace("{0}", "a"), UriKind.Absolute, out _))
            .ToList();
        foreach (var shortcut in Shortcuts) shortcut.Name ??= shortcut.Key;
    }

    private static HashSet<string> Clean(HashSet<string>? sites) =>
        (sites ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void Save()
    {
        try
        {
            // On écrit à côté, puis on échange : une coupure de courant ne laisse jamais un fichier à moitié écrit.
            Directory.CreateDirectory(DataDir);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception)
        {
            // Pas grave : les réglages seront juste perdus à la fermeture.
        }
    }
}
