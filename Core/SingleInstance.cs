using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BakasableNav;

/// <summary>
/// Un seul navigateur à la fois. Le premier lancé garde un « verrou » ; un second lancement lui envoie
/// ses liens par un tuyau interne à Windows (réservé à ton compte), puis s'arrête.
/// </summary>
internal static class SingleInstance
{
    private const int MaxMessage = 256 * 1024;
    private static readonly string Name = BuildName();
    private static readonly CancellationTokenSource Stop = new();
    private static Mutex? _mutex;

    /// <summary>
    /// true : on est le seul, on peut démarrer. false : le navigateur déjà ouvert a pris les liens.
    /// S'il est en train de se fermer (il fait son ménage), on attend qu'il ait fini.
    /// </summary>
    public static bool TryStart(string[] args)
    {
        try
        {
            _mutex = new Mutex(false, @"Local\" + Name);
            for (int i = 0; i < 30; i++)
            {
                if (Take(TimeSpan.FromMilliseconds(i == 0 ? 0 : 300))) return true;
                if (Send(args)) return false;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("Verrou impossible : " + ex.Message);
        }
        return true; // rien ne répond : mieux vaut un navigateur ouvert que rien du tout
    }

    private static bool Take(TimeSpan wait)
    {
        try { return _mutex!.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; } // l'ancien a planté : la place est libre
    }

    private static bool Send(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(300);
            AllowSetForegroundWindow(-1); // Windows n'autorise que le programme qu'on vient de lancer à passer devant
            var message = JsonSerializer.SerializeToUtf8Bytes(args);
            pipe.Write(BitConverter.GetBytes(message.Length));
            pipe.Write(message);
            pipe.Flush();
            return pipe.ReadByte() == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Attend les liens des lancements suivants.</summary>
    public static void Listen(Action<string[]> received) => _ = Task.Run(async () =>
    {
        while (!Stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(Stop.Token);

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                var size = new byte[4];
                await pipe.ReadExactlyAsync(size, limit.Token);
                int length = BitConverter.ToInt32(size);
                if (length is < 2 or > MaxMessage) continue;
                var message = new byte[length];
                await pipe.ReadExactlyAsync(message, limit.Token);
                var args = JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(message)) ?? [];
                pipe.WriteByte(1);
                received(args.Where(a => a is not null).ToArray());
                pipe.WaitForPipeDrain();
            }
            catch (OperationCanceledException) when (Stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                DebugLog.Write("Second lancement : " + ex.Message);
                await Task.Delay(500);
            }
        }
    });

    /// <summary>Fermeture commencée : un nouveau lancement doit attendre et démarrer pour de vrai.</summary>
    public static void StopListening() => Stop.Cancel();

    /// <summary>Rend la place (à appeler depuis le même thread que TryStart).</summary>
    public static void Release()
    {
        Stop.Cancel();
        try { _mutex?.ReleaseMutex(); }
        catch (Exception) { /* on ne l'avait pas */ }
        _mutex?.Dispose();
        _mutex = null;
    }

    private static string BuildName()
    {
        var name = "BakasableNav";
#if DEBUG
        // Version de test : jamais mélangée avec le vrai navigateur ouvert à côté.
        name += "-test-" + Environment.GetEnvironmentVariable("BAKASABLE_INSTANCE");
#endif
        return name + "-" + Environment.UserName;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
