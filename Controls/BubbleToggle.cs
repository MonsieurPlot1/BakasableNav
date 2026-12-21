using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace BakasableNav;

/// <summary>
/// Bouton qui ouvre une bulle, et la referme si on reclique dessus.
/// La bulle se ferme dès que la souris s'enfonce ailleurs : sans précaution, le même clic la rouvrirait en se relâchant.
/// </summary>
public sealed class BubbleToggle
{
    private readonly Popup _popup;
    private DateTime _closedByPress;

    public BubbleToggle(Popup popup, FrameworkElement button)
    {
        _popup = popup;
        // On surveille IsOpen, et pas l'événement Closed : lui n'arrive qu'après le fondu (150 ms),
        // donc après un clic normal.
        DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup)).AddValueChanged(popup, (_, _) =>
        {
            if (!popup.IsOpen && Mouse.LeftButton == MouseButtonState.Pressed &&
                new Rect(button.RenderSize).Contains(Mouse.GetPosition(button)))
                _closedByPress = DateTime.UtcNow;
        });
    }

    /// <summary>À appeler au clic : vrai s'il faut ouvrir, faux si ce clic vient de fermer la bulle.</summary>
    public bool ShouldOpen()
    {
        var closedByThisClick = DateTime.UtcNow - _closedByPress < TimeSpan.FromSeconds(1);
        _closedByPress = default;
        if (!closedByThisClick && !_popup.IsOpen) return true;
        _popup.IsOpen = false; // au clavier, la bulle est encore ouverte : le bouton la referme
        return false;
    }
}
