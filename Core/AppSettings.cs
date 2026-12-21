using System.IO;
using System.Text.Json;

namespace BakasableNav;

/// <summary>Réglages du navigateur, enregistrés dans %LOCALAPPDATA%\BakasableNav\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BakasableNav");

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
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception)
        {
            // Fichier abîmé : on repart des réglages par défaut.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception)
        {
            // Pas grave : les réglages seront juste perdus à la fermeture.
        }
    }
}
