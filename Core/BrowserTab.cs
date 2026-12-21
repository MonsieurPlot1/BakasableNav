using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BakasableNav;

/// <summary>Un onglet : sa page web (WebView2) et ce qu'on sait de lui.</summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    private string _title = "Nouvel onglet";
    private bool _isActive;
    private bool _isAsleep;
    private bool _isPlayingAudio;
    private bool _isMuted;

    public BrowserTab(WebView2 view) => View = view;

    public WebView2 View { get; }

    /// <summary>
    /// Le moteur de la page, ou null s'il n'est pas (ou plus) utilisable : onglet en train de s'ouvrir,
    /// déjà fermé, ou moteur planté. Lire View.CoreWebView2 directement lance une erreur dans ces cas-là.
    /// </summary>
    public CoreWebView2? Core
    {
        get
        {
            try { return View.CoreWebView2; }
            catch (Exception) { return null; }
        }
    }

    /// <summary>Adresse à ouvrir dès que le moteur de l'onglet est prêt.</summary>
    public string? StartUrl { get; set; }

    /// <summary>Dernière adresse affichée : sert à rouvrir l'onglet si le moteur plante.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Onglet qui a ouvert celui-ci : on y revient quand celui-ci se ferme (fenêtre de connexion…).</summary>
    public BrowserTab? Opener { get; set; }

    /// <summary>Onglet fermé, gardé le temps d'un téléchargement : sa page a déjà été remplacée par une page vide.</summary>
    public bool IsEmptied { get; set; }

    public string Title { get => _title; set => Set(ref _title, value); }

    /// <summary>Onglet affiché en ce moment.</summary>
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    /// <summary>Onglet endormi par le mode jeu (ne consomme presque plus rien).</summary>
    public bool IsAsleep
    {
        get => _isAsleep;
        set { if (Set(ref _isAsleep, value)) Raise(nameof(ShowSpeaker)); }
    }

    // --- Son de l'onglet ---
    /// <summary>La page de l'onglet joue du son en ce moment.</summary>
    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set { if (Set(ref _isPlayingAudio, value)) Raise(nameof(ShowSpeaker)); }
    }

    /// <summary>Le son de l'onglet est coupé.</summary>
    public bool IsMuted
    {
        get => _isMuted;
        set { if (Set(ref _isMuted, value)) Raise(nameof(ShowSpeaker)); }
    }

    /// <summary>Montrer le petit haut-parleur : l'onglet joue du son (ou est coupé), et n'est pas endormi.</summary>
    public bool ShowSpeaker => (IsPlayingAudio || IsMuted) && !IsAsleep;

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

    // --- Bloqueur de pubs ---
    /// <summary>Site de la page affichée : une demande vers un autre site est « tierce ».</summary>
    public string? PageHost { get; set; }

    /// <summary>Pubs et pisteurs bloqués sur la page actuelle.</summary>
    public int BlockedCount { get; set; }

    /// <summary>Numéro du script anti-pubs YouTube installé dans cet onglet (null : pas installé).</summary>
    public string? YouTubeScriptId { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T storage, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
