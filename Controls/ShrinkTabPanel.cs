using System.Windows;
using System.Windows.Controls;

namespace BakasableNav;

/// <summary>
/// Range les onglets côte à côte. Quand il y en a beaucoup, ils rétrécissent
/// tous ensemble (comme dans Chrome) au lieu de sortir de l'écran.
/// </summary>
public sealed class ShrinkTabPanel : Panel
{
    public double MaxTabWidth { get; set; } = 220;
    public double MinTabWidth { get; set; } = 64;

    /// <summary>Place laissée libre à droite des onglets (pour le bouton « + »).</summary>
    public double ReservedWidth { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return new Size(0, 0);

        double width = double.IsInfinity(availableSize.Width)
            ? MaxTabWidth
            : Math.Clamp((availableSize.Width - ReservedWidth) / count, MinTabWidth, MaxTabWidth);

        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width * count, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return finalSize;

        double width = Math.Clamp(finalSize.Width / count, MinTabWidth, MaxTabWidth);
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
