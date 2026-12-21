using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BakasableNav;

/// <summary>
/// Range les onglets côte à côte. Quand il y en a beaucoup, ils rétrécissent tous ensemble (comme dans Chrome)
/// au lieu de sortir de l'écran. Arrivés à la largeur minimale, ils défilent : l'onglet affiché
/// est toujours visible, et la molette fait défiler les autres.
/// </summary>
public sealed class ShrinkTabPanel : Panel
{
    /// <summary>À mettre sur l'onglet affiché : la barre défile jusqu'à lui.</summary>
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected", typeof(bool), typeof(ShrinkTabPanel),
        new FrameworkPropertyMetadata(false, OnIsSelectedChanged));

    public static bool GetIsSelected(DependencyObject o) => (bool)o.GetValue(IsSelectedProperty);
    public static void SetIsSelected(DependencyObject o, bool value) => o.SetValue(IsSelectedProperty, value);

    public double MaxTabWidth { get; set; } = 220;
    public double MinTabWidth { get; set; } = 64;

    private double _offset;
    private bool _showSelected = true;
    private bool _selectedInView = true;

    public ShrinkTabPanel() => ClipToBounds = true;

    private static void OnIsSelectedChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && System.Windows.Media.VisualTreeHelper.GetParent(o) is ShrinkTabPanel panel) panel.ShowSelected();
    }

    private void ShowSelected()
    {
        _showSelected = true;
        InvalidateArrange();
    }

    protected override void OnVisualChildrenChanged(DependencyObject added, DependencyObject removed)
    {
        base.OnVisualChildrenChanged(added, removed);
        // Onglet fermé alors qu'on a fait défiler la barre loin de l'onglet affiché : on ne saute pas ailleurs.
        if (added != null || _selectedInView) ShowSelected();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        ShowSelected();
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (TabWidth(ActualWidth) * InternalChildren.Count <= ActualWidth + 0.5) return;
        _offset -= Math.Sign(e.Delta) * MinTabWidth;
        InvalidateArrange();
        e.Handled = true;
    }

    private double TabWidth(double available) => InternalChildren.Count == 0
        ? MaxTabWidth
        : Math.Clamp(available / InternalChildren.Count, MinTabWidth, MaxTabWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return new Size(0, 0);

        double width = double.IsInfinity(availableSize.Width) ? MaxTabWidth : TabWidth(availableSize.Width);
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width * count, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return finalSize;

        double width = TabWidth(finalSize.Width);
        int selected = -1;
        for (int i = 0; i < count && selected < 0; i++)
            if (GetIsSelected(InternalChildren[i])) selected = i;

        if (_showSelected && selected >= 0)
            _offset = Math.Min(selected * width, Math.Max(_offset, (selected + 1) * width - finalSize.Width));
        _showSelected = false;
        _offset = Math.Clamp(_offset, 0, Math.Max(0, width * count - finalSize.Width));
        _selectedInView = selected < 0 || (selected * width >= _offset - 1 &&
                                           (selected + 1) * width <= _offset + finalSize.Width + 1);

        double x = -_offset;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
