using System.IO;

namespace BakasableNav;

/// <summary>
/// Sites dont il faudra effacer les données. La liste est aussi notée dans un petit fichier, effacé une fois
/// le ménage fini : si le PC s'éteint ou plante avec le navigateur ouvert, le ménage est fait au lancement suivant.
/// </summary>
public sealed class VisitedOrigins
{
    private static readonly string FilePath = Path.Combine(AppSettings.DataDir, "a-nettoyer.txt");
    private readonly HashSet<string> _origins = new(StringComparer.OrdinalIgnoreCase);

    public VisitedOrigins()
    {
        try
        {
            if (File.Exists(FilePath)) _origins.UnionWith(File.ReadLines(FilePath).Where(l => l.Length > 0));
        }
        catch (Exception ex)
        {
            DebugLog.Write("Liste à nettoyer illisible : " + ex.Message);
        }
        LeftFromLastSession = _origins.Count > 0;
    }

    /// <summary>La session précédente n'a pas pu faire son ménage.</summary>
    public bool LeftFromLastSession { get; }

    public void Add(string origin)
    {
        if (!_origins.Add(origin)) return;
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.AppendAllText(FilePath, origin + Environment.NewLine);
        }
        catch (Exception)
        {
            // Pas grave : la liste en mémoire suffit pour une fermeture normale.
        }
    }

    public List<string> ToList() => _origins.ToList();

    /// <summary>Ménage fini : plus rien à retenir.</summary>
    public void Clear()
    {
        _origins.Clear();
        try { File.Delete(FilePath); }
        catch (Exception) { /* il sera effacé la prochaine fois */ }
    }
}
