using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace BakasableNav;

/// <summary>
/// Rend à Windows la mémoire de Bakasable Nav lui-même (la fenêtre, les onglets, les boutons),
/// quand on n'en a plus besoin : par exemple quand on réduit la fenêtre pour lancer un jeu.
/// </summary>
internal static class MemoryHelper
{
    public static void FreeOwnMemory()
    {
        try
        {
            // 1. Le ramasse-miettes de .NET range la mémoire et rend les blocs vides à Windows.
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            // 2. Windows reprend le reste de la mémoire inactive du programme pour la donner au jeu.
            //    Rien n'est perdu : elle revient toute seule quand on rouvre la fenêtre.
            using var self = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, -1, -1);
        }
        catch (Exception)
        {
            // Pas grave : Windows le ferait de toute façon si le jeu manquait de mémoire.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
