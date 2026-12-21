using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace BakasableNav;

/// <summary>Fenêtre de bienvenue du premier lancement : choix de la couleur du navigateur.</summary>
public partial class WelcomeDialog : Window
{
    /// <summary>Couleur choisie, et true si elle vient du mélangeur.</summary>
    public event Action<Color, bool>? ColorPicked;

    public WelcomeDialog()
    {
        InitializeComponent();
        Picker.Show(Accent.Current, null);
        Picker.ColorPicked += (color, custom) => ColorPicked?.Invoke(color, custom);
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); }; // on garde la couleur affichée
        Loaded += (_, _) => Picker.Focus();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
