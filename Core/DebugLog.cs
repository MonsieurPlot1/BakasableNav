using System.Diagnostics;
using System.IO;

namespace BakasableNav;

/// <summary>
/// Journal de débogage : seulement dans la version de développement (Debug),
/// jamais dans la version partagée. Fichier : %TEMP%\bakasablenav-debug.log
/// </summary>
public static class DebugLog
{
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "bakasablenav-debug.log");

    [Conditional("DEBUG")]
    public static void Write(string message)
    {
        try { File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}"); }
        catch (Exception) { /* le journal ne doit jamais faire planter le navigateur */ }
    }
}
