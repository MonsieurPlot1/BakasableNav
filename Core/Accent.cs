using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BakasableNav;

/// <summary>
/// Couleur du navigateur : choisie au premier lancement, modifiable à tout moment dans les réglages (⚙).
///
/// Une seule couleur de base sert à fabriquer tout le reste :
/// - les surfaces colorées (boutons, pastilles, interrupteurs, sélection) : exactement la couleur choisie ;
/// - le texte posé dessus : blanc ou presque noir, selon ce qui se lit le mieux ;
/// - les icônes colorées posées sur le fond (mode jeu, étoile…) : la même couleur, foncée en mode clair
///   ou éclaircie en mode sombre seulement si elle ne se verrait pas assez ;
/// - une teinte très légère sur la barre du haut et les onglets.
/// </summary>
internal static class Accent
{
    public sealed record Preset(string Name, Color Color);

    /// <summary>Couleurs proposées (inspirées des couleurs système d'Apple).</summary>
    public static readonly Preset[] Presets =
    {
        new("Bleu", FromHex("#0A84FF")!.Value),
        new("Violet", FromHex("#BF5AF2")!.Value),
        new("Rose", FromHex("#FF375F")!.Value),
        new("Rouge", FromHex("#FF453A")!.Value),
        new("Orange", FromHex("#FF9F0A")!.Value),
        new("Vert", FromHex("#30D158")!.Value),
        new("Turquoise", FromHex("#00C7BE")!.Value),
        new("Graphite", FromHex("#98989D")!.Value),
    };

    public static Color Default => Presets[0].Color;

    /// <summary>Couleur de base choisie.</summary>
    public static Color Current { get; private set; } = Default;

    /// <summary>Accent des icônes et traits posés sur le fond (adapté au mode clair ou sombre).</summary>
    public static Color Shown { get; private set; } = Default;

    /// <summary>Texte posé sur une surface de la couleur choisie.</summary>
    public static Color OnShown { get; private set; } = Colors.White;

    public static event Action? Changed;

    public static void Set(Color color)
    {
        Current = Color.FromRgb(color.R, color.G, color.B);
        Apply();
    }

    /// <summary>Repeint tout le navigateur (appelé aussi quand Windows passe du clair au sombre).</summary>
    public static void Apply()
    {
        if (Application.Current is not { } app) return;
        bool light = Appearance.IsLight;
        Shown = Adapt(Current, light);
        OnShown = TextOn(Current);

        var resources = app.Resources;
        resources["AccentBrush"] = Brush(Current);
        resources["OnAccentBrush"] = Brush(OnShown);
        resources["AccentTextBrush"] = Brush(Shown);
        resources["FocusRingBrush"] = Brush(WithAlpha(Shown, light ? (byte)0x99 : (byte)0xB3));
        resources["TintBrush"] = Brush(WithAlpha(Current, light ? (byte)0x1A : (byte)0x1F));
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- Lisibilité

    private static readonly Color LightBackground = Color.FromRgb(0xF3, 0xF3, 0xF3);
    private static readonly Color DarkBackground = Color.FromRgb(0x20, 0x20, 0x20);
    private static readonly Color DarkText = Color.FromRgb(0x1C, 0x1C, 0x1E);

    // On garde la teinte et on fonce (mode clair) ou on éclaircit (mode sombre)
    // jusqu'à ce que la couleur se détache assez du fond de la fenêtre.
    private static Color Adapt(Color color, bool light)
    {
        var background = light ? LightBackground : DarkBackground;
        double target = light ? 2.6 : 3.0;
        ToHsl(color, out double h, out double s, out double l);
        for (int i = 0; i < 60 && Contrast(FromHsl(h, s, l), background) < target; i++)
        {
            l = Math.Clamp(l + (light ? -0.01 : 0.01), 0, 1);
        }
        return FromHsl(h, s, l);
    }

    // Blanc si ça se lit bien (comme les boutons d'Apple), sinon presque noir.
    private static Color TextOn(Color accent) =>
        Contrast(accent, Colors.White) >= 3.5 || Contrast(accent, Colors.White) >= Contrast(accent, DarkText)
            ? Colors.White
            : DarkText;

    // Contraste selon les règles d'accessibilité du web (WCAG) : 1 (aucun) à 21 (noir sur blanc).
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            double x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    // ---------------------------------------------------------------- Conversions

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>« #3A7BFF » ou « 3A7BFF » ou « #38F » → couleur (null si ce n'en est pas une).</summary>
    public static Color? FromHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = text.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(ch => new string(ch, 2)));
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
            return null;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static SolidColorBrush Brush(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    // Teinte (0-360), saturation et valeur (0-1) : la façon dont le mélangeur décrit une couleur.
    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)(h / 60) switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb(ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    public static void ToHsv(Color color, out double h, out double s, out double v)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        s = max == 0 ? 0 : d / max;
        v = max;
    }

    private static void ToHsl(Color color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        l = (max + min) / 2;
        s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double v = l + c / 2;
        return FromHsv(h, v == 0 ? 0 : c / v, v);
    }

    private static byte ToByte(double x) => (byte)Math.Clamp(Math.Round(x * 255), 0, 255);

    // ---------------------------------------------------------------- Icône de la fenêtre

    /// <summary>Le « B » de Bakasable Nav dans la couleur choisie (barre des tâches, Alt+Tab).</summary>
    public static ImageSource RenderIcon(int size = 64)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double radius = size * 0.22;
            dc.DrawRoundedRectangle(Brush(Current), null, new Rect(0, 0, size, size), radius, radius);
            var text = new FormattedText("B", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                size * 0.62, Brush(OnShown), 1.0);
            dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2 + size * 0.01));
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
