using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BakasableNav;

/// <summary>Petits outils fichiers pour les téléchargements.</summary>
public static class FileHelper
{
    /// <summary>Extension du fichier pendant qu'il se télécharge.</summary>
    public const string TempExtension = ".bksdl";

    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        IntPtr inBuffer, int inSize, IntPtr outBuffer, int outSize, out int bytesReturned, IntPtr overlapped);

    /// <summary>
    /// Fichier « creux » : Windows n'a pas à remplir de zéros les trous entre les morceaux
    /// écrits en parallèle (sinon, gros ralentissement au début des gros fichiers).
    /// Sans effet (et sans erreur) sur les clés USB en FAT32/exFAT.
    /// </summary>
    public static void TryMakeSparse(SafeFileHandle handle)
    {
        try { DeviceIoControl(handle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); }
        catch (Exception) { /* pas grave : juste un peu plus lent */ }
    }

    /// <summary>Chemin libre : « jeu.zip » devient « jeu (1).zip » s'il existe déjà.</summary>
    public static string UniquePath(string path, ICollection<string> reserved)
    {
        bool Taken(string p) => File.Exists(p) || File.Exists(p + TempExtension) || reserved.Contains(p);
        if (!Taken(path)) return path;

        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!Taken(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Marque « vient d'Internet » (comme Chrome et Edge) : Windows et l'antivirus
    /// vérifient le fichier quand tu l'ouvres. On n'y écrit pas l'adresse d'origine (vie privée).
    /// </summary>
    public static void MarkFromInternet(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=about:internet\r\n"); }
        catch (Exception) { /* disque sans cette fonction (FAT32…) : rien à faire */ }
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { /* fichier encore ouvert : il restera, sans danger */ }
    }

    public static string FormatBytes(double bytes)
    {
        string[] units = { "o", "Ko", "Mo", "Go", "To" };
        int unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1) { bytes /= 1024; unit++; }
        return unit == 0 ? $"{bytes:0} {units[unit]}" : $"{bytes:0.#} {units[unit]}";
    }

    public static string FormatDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "";
        var t = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} min {t.Seconds:00} s";
        return $"{t.Seconds} s";
    }
}
