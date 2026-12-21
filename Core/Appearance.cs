using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace BakasableNav;

/// <summary>
/// Thème clair ou sombre : suit le réglage de Windows (« Choisir votre mode d'application »),
/// comme Apple le demande (pas de réglage propre à l'appli). Change en direct quand on bascule Windows.
/// </summary>
internal static class Appearance
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly Uri LightColors = new("pack://application:,,,/Themes/Light.xaml");
    private static readonly Uri DarkColors = new("pack://application:,,,/Themes/Dark.xaml");

    public static bool IsLight { get; private set; }

    /// <summary>Fond des pages, identique à la page Nouvel onglet : évite un éclair de couleur au chargement.</summary>
    public static System.Drawing.Color ContentColor => IsLight
        ? System.Drawing.Color.FromArgb(255, 245, 245, 247)
        : System.Drawing.Color.FromArgb(255, 28, 28, 30);

    /// <summary>Prévient quand Windows passe du mode clair au mode sombre (ou l'inverse).</summary>
    public static event Action? Changed;

    public static void Initialize()
    {
        Apply(ReadSystemIsLight(), force: true);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void Shutdown() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(ReadSystemIsLight(), force: false));

    private static bool ReadSystemIsLight()
    {
#if DEBUG
        // Version de test seulement : BAKASABLE_THEME=dark ou light force un thème sans toucher au réglage de Windows.
        switch (Environment.GetEnvironmentVariable("BAKASABLE_THEME"))
        {
            case "dark": return false;
            case "light": return true;
        }
#endif
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception)
        {
            return true; // Windows est en mode clair par défaut
        }
    }

    private static void Apply(bool light, bool force)
    {
        if (!force && light == IsLight) return;
        IsLight = light;

        // On remplace le dictionnaire de couleurs ; tout ce qui utilise DynamicResource se repeint tout seul.
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var colors = new ResourceDictionary { Source = light ? LightColors : DarkColors };
        int index = dictionaries.ToList().FindIndex(d =>
            d.Source?.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) == true ||
            d.Source?.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase) == true);
        if (index >= 0) dictionaries[index] = colors;
        else dictionaries.Insert(0, colors);

        Accent.Apply(); // la couleur choisie, version claire ou sombre (voir Accent.cs)
        Changed?.Invoke();
    }
}

/// <summary>
/// Effet « verre » de Windows 11 (Mica) derrière la barre d'outils et les onglets :
/// l'équivalent Windows du « Liquid Glass » d'Apple. Windows le calcule une seule fois
/// à partir du fond d'écran : presque aucun coût, même pendant un jeu.
/// Si « Effets de transparence » est désactivé dans Windows, il affiche tout seul une couleur unie.
/// </summary>
internal static class WindowBackdrop
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_MAINWINDOW = 2; // Mica
    private const int GWL_STYLE = -16;
    private const long WS_SYSMENU = 0x00080000;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>Windows 11 : c'est le système qui dessine les coins arrondis et le fin contour de la fenêtre.</summary>
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Mica réglable officiellement à partir de Windows 11 22H2.</summary>
    private static bool MicaSupported => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>Active Mica sur la fenêtre. Renvoie false si Windows ne le permet pas : on garde alors un fond uni.</summary>
    public static bool TryEnableMica(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;

        if (IsWindows11) SetAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND);
        SetDarkMode(window, dark);
        if (!MicaSupported || SystemParameters.HighContrast) return false;
        if (!SetAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_MAINWINDOW)) return false;

        // Le cadre de Windows s'étend sous toute la fenêtre : c'est lui qui porte l'effet Mica.
        if (WindowChrome.GetWindowChrome(window) is { } chrome)
        {
            var glass = (WindowChrome)chrome.Clone();
            glass.GlassFrameThickness = new Thickness(-1);
            WindowChrome.SetWindowChrome(window, glass);
        }
        HideNativeCaptionButtons(window);
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
        return true;
    }

    /// <summary>Mica et contour de la fenêtre en version sombre ou claire.</summary>
    public static void SetDarkMode(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) SetAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0);
    }

    /// <summary>
    /// Avec le cadre étendu, Windows dessinerait ses propres boutons réduire, agrandir et fermer
    /// par-dessus les nôtres : on retire le « menu système » qui les fait apparaître.
    /// </summary>
    public static void HideNativeCaptionButtons(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        if ((style & WS_SYSMENU) != 0) SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style & ~WS_SYSMENU));
    }

    private static bool SetAttribute(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) == 0;
}
