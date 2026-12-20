using System.Windows;

namespace BakasableNav;

/// <summary>Petite fenêtre de confirmation, assortie au navigateur (remplace la boîte « Oui / Non » de Windows).</summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => CancelButton.Focus(); // Entrée par réflexe = Annuler, jamais l'action risquée
    }

    /// <summary>Pose la question ; renvoie true si on a cliqué sur le bouton d'action.</summary>
    public static bool Ask(Window owner, string title, string message, string confirmText)
    {
        var dialog = new ConfirmDialog { Owner = owner };
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
