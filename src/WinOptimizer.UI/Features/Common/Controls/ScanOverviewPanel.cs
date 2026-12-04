using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WinOptimizer.UI.Features.Common.Controls;

/// <summary>Places scan actions before their status and stacks the cards at compact widths.</summary>
public sealed partial class ScanOverviewPanel : Panel
{
    private const double Spacing = 12;

    protected override Size MeasureOverride(Size availableSize)
    {
        var statusWidth = StatusWidth(availableSize.Width);
        var width = 0d;
        var height = 0d;
        var visible = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var childWidth = statusWidth == 0 ? availableSize.Width :
                visible == 0 ? availableSize.Width - statusWidth - Spacing : statusWidth;
            child.Measure(new Size(childWidth, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height = statusWidth == 0
                ? height + child.DesiredSize.Height + (visible == 0 ? 0 : Spacing)
                : Math.Max(height, child.DesiredSize.Height);
            visible++;
        }
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var statusWidth = StatusWidth(finalSize.Width);
        var x = 0d;
        var y = 0d;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var width = statusWidth == 0 ? finalSize.Width :
                x == 0 ? finalSize.Width - statusWidth - Spacing : statusWidth;
            var height = statusWidth == 0 ? child.DesiredSize.Height : finalSize.Height;
            child.Arrange(new Rect(x, y, width, height));
            if (statusWidth == 0) y += height + Spacing;
            else x += width + Spacing;
        }
        return finalSize;
    }

    private double StatusWidth(double width) =>
        double.IsFinite(width) && width >= 720 && Children.Count == 2 &&
        Children[0].Visibility == Visibility.Visible && Children[1].Visibility == Visibility.Visible
            ? Math.Clamp(width * 0.29, 216, 310)
            : 0;
}
