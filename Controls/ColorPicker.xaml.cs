using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BakasableNav;

/// <summary>
/// Pastilles de couleurs toutes prêtes + mélangeur pour faire sa propre couleur.
/// Prévient à chaque changement (le navigateur se repeint en direct pendant qu'on choisit).
/// </summary>
public partial class ColorPicker : UserControl
{
    private readonly List<(RadioButton Button, Color Color)> _presets = new();
    private readonly RadioButton _customSwatch;
    private double _hue, _saturation, _value;
    private bool _updating = true; // c'est nous qui bougeons les commandes : pas un choix de l'utilisateur

    /// <summary>Couleur choisie, et true si elle vient du mélangeur.</summary>
    public event Action<Color, bool>? ColorPicked;

    /// <summary>Nombre de pastilles par ligne.</summary>
    public int Columns
    {
        get => Swatches.Columns;
        set => Swatches.Columns = value;
    }

    public ColorPicker()
    {
        InitializeComponent();
        var style = (Style)Resources["Swatch"];

        foreach (var preset in Accent.Presets)
        {
            var button = new RadioButton { Style = style, Background = Frozen(new SolidColorBrush(preset.Color)), ToolTip = preset.Name };
            AutomationProperties.SetName(button, preset.Name);
            var color = preset.Color;
            button.Checked += (_, _) => { if (!_updating) PickPreset(color); };
            _presets.Add((button, color));
            Swatches.Children.Add(button);
        }

        // Pastille arc-en-ciel : ouvre le mélangeur.
        _customSwatch = new RadioButton { Style = style, Background = Rainbow(), ToolTip = "Ma couleur (mélangeur)" };
        AutomationProperties.SetName(_customSwatch, "Ma couleur, avec le mélangeur");
        _customSwatch.Checked += (_, _) => { if (!_updating) OpenMixer(); };
        Swatches.Children.Add(_customSwatch);

        SvArea.SizeChanged += (_, _) => PlaceSvThumb();
        SvArea.GotKeyboardFocus += (_, _) => SvFocus.Visibility = Visibility.Visible;
        SvArea.LostKeyboardFocus += (_, _) => SvFocus.Visibility = Visibility.Hidden;
        _updating = false;
    }

    /// <summary>Montre la couleur actuelle (pastille cochée, ou mélangeur ouvert si c'est une couleur perso).</summary>
    public void Show(Color current, Color? custom)
    {
        _updating = true;
        try
        {
            CustomColor = custom;
            var match = _presets.FirstOrDefault(p => p.Color == current);
            if (match.Button != null)
            {
                match.Button.IsChecked = true;
                Mixer.Visibility = Visibility.Collapsed;
                SetMixerColor(custom ?? current);
            }
            else
            {
                _customSwatch.IsChecked = true;
                Mixer.Visibility = Visibility.Visible;
                SetMixerColor(current);
            }
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Dernière couleur faite au mélangeur (gardée quand on repasse sur une pastille).</summary>
    public Color? CustomColor { get; private set; }

    private void PickPreset(Color color)
    {
        Mixer.Visibility = Visibility.Collapsed;
        ColorPicked?.Invoke(color, false);
    }

    private void OpenMixer()
    {
        Mixer.Visibility = Visibility.Visible;
        SetMixerColor(CustomColor ?? Accent.Current);
        EmitCustom();
    }

    // ---------------------------------------------------------------- Mélangeur

    private void SetMixerColor(Color color)
    {
        Accent.ToHsv(color, out _hue, out _saturation, out _value);
        RefreshMixer(updateHex: true);
    }

    private void RefreshMixer(bool updateHex)
    {
        bool was = _updating;
        _updating = true;
        SvHue.Background = Frozen(new SolidColorBrush(Accent.FromHsv(_hue, 1, 1)));
        HueSlider.Value = _hue;
        var color = Accent.FromHsv(_hue, _saturation, _value);
        PreviewDot.Background = Frozen(new SolidColorBrush(color));
        if (updateHex) HexBox.Text = Accent.ToHex(color);
        PlaceSvThumb();
        _updating = was;
    }

    private void PlaceSvThumb()
    {
        double w = SvArea.ActualWidth, h = SvArea.ActualHeight;
        Canvas.SetLeft(SvThumb, _saturation * w - SvThumb.Width / 2);
        Canvas.SetTop(SvThumb, (1 - _value) * h - SvThumb.Height / 2);
        SvThumb.Fill = Frozen(new SolidColorBrush(Accent.FromHsv(_hue, _saturation, _value)));
    }

    private void EmitCustom()
    {
        var color = Accent.FromHsv(_hue, _saturation, _value);
        CustomColor = color;
        ColorPicked?.Invoke(color, true);
    }

    private void SvArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        SvArea.Focus();
        SvArea.CaptureMouse();
        PickInSquare(e.GetPosition(SvArea));
        e.Handled = true;
    }

    private void SvArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (SvArea.IsMouseCaptured) PickInSquare(e.GetPosition(SvArea));
    }

    private void SvArea_MouseUp(object sender, MouseButtonEventArgs e) => SvArea.ReleaseMouseCapture();

    private void PickInSquare(Point p)
    {
        if (SvArea.ActualWidth <= 0 || SvArea.ActualHeight <= 0) return;
        _saturation = Math.Clamp(p.X / SvArea.ActualWidth, 0, 1);
        _value = Math.Clamp(1 - p.Y / SvArea.ActualHeight, 0, 1);
        RefreshMixer(updateHex: true);
        EmitCustom();
    }

    // Au clavier : gauche/droite = plus ou moins vif, haut/bas = plus clair ou plus sombre.
    private void SvArea_KeyDown(object sender, KeyEventArgs e)
    {
        const double step = 0.02;
        switch (e.Key)
        {
            case Key.Left: _saturation = Math.Max(0, _saturation - step); break;
            case Key.Right: _saturation = Math.Min(1, _saturation + step); break;
            case Key.Up: _value = Math.Min(1, _value + step); break;
            case Key.Down: _value = Math.Max(0, _value - step); break;
            default: return;
        }
        e.Handled = true;
        RefreshMixer(updateHex: true);
        EmitCustom();
    }

    private void HueSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        _hue = e.NewValue;
        RefreshMixer(updateHex: true);
        EmitCustom();
    }

    private void HexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyHex();
        e.Handled = true;
    }

    private void HexBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyHex();

    private void ApplyHex()
    {
        if (Accent.FromHex(HexBox.Text) is not { } color)
        {
            // Code pas compris : on remet celui de la couleur actuelle.
            HexBox.Text = Accent.ToHex(Accent.FromHsv(_hue, _saturation, _value));
            return;
        }
        if (color == Accent.FromHsv(_hue, _saturation, _value)) return;
        SetMixerColor(color);
        EmitCustom();
    }

    // ---------------------------------------------------------------- Petits outils

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Brush Rainbow()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        string[] stops = { "#FF375F", "#FF9F0A", "#FFD60A", "#30D158", "#0A84FF", "#BF5AF2" };
        for (int i = 0; i < stops.Length; i++)
            brush.GradientStops.Add(new GradientStop(Accent.FromHex(stops[i])!.Value, i / (double)(stops.Length - 1)));
        return Frozen(brush);
    }
}
