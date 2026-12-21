using System.ComponentModel;
using Microsoft.Web.WebView2.Core;

namespace BakasableNav;

public enum DownloadState { Downloading, Paused, Completed, Failed, Canceled }

/// <summary>Un téléchargement affiché dans le panneau.</summary>
public sealed class DownloadItem : INotifyPropertyChanged
{
    public required string FileName { get; set; }
    public required string FilePath { get; set; }
    public required string Url { get; init; }
    public long? TotalBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public double BytesPerSecond { get; set; }
    public int Connections { get; set; }
    public DownloadState State { get; set; } = DownloadState.Downloading;
    public string? Error { get; set; }

    // Notre moteur rapide (gros fichiers)…
    internal SegmentedDownload? Engine { get; init; }
    internal string? TempPath { get; init; }
    internal CancellationTokenSource? Cts { get; set; }
    internal bool CancelRequested { get; set; }

    // Pour redemander le lien au site si l'ancien est refusé.
    internal string? SourceUrl { get; init; }
    internal bool LinkRefused { get; set; }
    internal bool Renewing { get; set; }

    // … ou le moteur du navigateur (petits fichiers, cas particuliers).
    internal CoreWebView2DownloadOperation? Native { get; init; }
    internal CoreWebView2? Owner { get; init; } // la page d'où il vient : fermée, elle l'arrêterait

    internal long LastSampleBytes { get; set; }

    public bool IsFast => Engine != null;
    public bool IsActive => State is DownloadState.Downloading or DownloadState.Paused;
    public bool CanPause => State == DownloadState.Downloading && (IsFast || Native?.CanResume == true);
    public bool CanResume => State == DownloadState.Paused;
    public bool CanCancel => IsActive;
    public bool CanRetry => IsFast && State is DownloadState.Failed;
    public bool IsCompleted => State == DownloadState.Completed;
    public double Percent => TotalBytes is > 0 ? Math.Min(100, ReceivedBytes * 100.0 / TotalBytes.Value) : 0;

    public string StatusText => State switch
    {
        DownloadState.Downloading => DownloadingText(),
        DownloadState.Paused => $"En pause · {SizeText()}",
        DownloadState.Completed => $"{FileHelper.FormatBytes(TotalBytes ?? ReceivedBytes)} · Terminé",
        DownloadState.Failed => "Échec : " + (Error ?? "erreur inconnue"),
        _ => "Annulé",
    };

    private string SizeText() => TotalBytes is > 0
        ? $"{FileHelper.FormatBytes(ReceivedBytes)} / {FileHelper.FormatBytes(TotalBytes.Value)}"
        : FileHelper.FormatBytes(ReceivedBytes);

    private string DownloadingText()
    {
        var parts = new List<string> { SizeText() };
        if (BytesPerSecond > 0)
        {
            parts.Add(FileHelper.FormatBytes(BytesPerSecond) + "/s");
            if (TotalBytes is > 0)
            {
                var eta = FileHelper.FormatDuration((TotalBytes.Value - ReceivedBytes) / BytesPerSecond);
                if (eta.Length > 0) parts.Add(eta + " restantes");
            }
        }
        if (IsFast && Connections > 0) parts.Add(Connections == 1 ? "1 connexion" : $"{Connections} connexions");
        return string.Join(" · ", parts);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Redessine toute la ligne du panneau.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
