using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Wpf;

namespace BakasableNav;

/// <summary>Un onglet : sa page web (WebView2) et ce qu'on sait de lui.</summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    private string _title = "Nouvel onglet";
    private bool _isActive;
    private bool _isAsleep;

    public BrowserTab(WebView2 view) => View = view;

    public WebView2 View { get; }

    public string Title { get => _title; set => Set(ref _title, value); }

    /// <summary>Onglet affiché en ce moment.</summary>
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    /// <summary>Onglet endormi par le mode jeu (ne consomme presque plus rien).</summary>
    public bool IsAsleep { get => _isAsleep; set => Set(ref _isAsleep, value); }

    /// <summary>Onglet caché qui joue du son : pas endormi (la musique continue), mais mis au régime.</summary>
    public bool IsLightened { get; set; }

    /// <summary>Depuis quand l'onglet est caché (pour savoir quand l'endormir).</summary>
    public DateTime HiddenSince { get; set; }

    // --- HTTPS forcé ---
    /// <summary>Adresse HTTP bloquée, en attente du démarrage de sa version HTTPS.</summary>
    public string? PendingUpgradeFrom { get; set; }

    /// <summary>Navigation HTTPS en cours d'essai, et l'adresse HTTP d'où elle vient.</summary>
    public ulong? UpgradeNavigationId { get; set; }
    public string? UpgradeFromUrl { get; set; }

    /// <summary>Adresse HTTP bloquée parce que le site ne sait pas faire de HTTPS.</summary>
    public string? HttpsFailedUrl { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T storage, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
