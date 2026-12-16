using System.Windows;
using System.Windows.Controls;
using WinIsland.Core;

namespace WinIsland.App.Controls;

/// <summary>
/// One side of the top bar: a row of items that adapts to the room it is given. Every item says how important it is
/// (<see cref="PriorityProperty"/>, lower is more important); when the row is too narrow the least important items
/// are left out until the rest fits, and they come back when there is room again. Which items fit is decided by
/// <see cref="TopBarGeometry.Fit"/>, so the rule is the tested one. Items keep their order on screen, and an item
/// that is collapsed (or empty) takes no room.
/// </summary>
public sealed class TopBarZone : Panel
{
    public static readonly DependencyProperty PriorityProperty = DependencyProperty.RegisterAttached(
        "Priority", typeof(int), typeof(TopBarZone),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetPriority(DependencyObject element) => (int)element.GetValue(PriorityProperty);
    public static void SetPriority(DependencyObject element, int value) => element.SetValue(PriorityProperty, value);

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(TopBarZone),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The gap between two shown items, in DIPs.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static readonly DependencyProperty ContentAlignmentProperty = DependencyProperty.Register(
        nameof(ContentAlignment), typeof(HorizontalAlignment), typeof(TopBarZone),
        new FrameworkPropertyMetadata(HorizontalAlignment.Left, FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Left packs the items against the left edge, Right against the right edge.</summary>
    public HorizontalAlignment ContentAlignment
    {
        get => (HorizontalAlignment)GetValue(ContentAlignmentProperty);
        set => SetValue(ContentAlignmentProperty, value);
    }

    private double[] _widths = Array.Empty<double>();
    private bool[] _shown = Array.Empty<bool>();

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        var widths = new double[count];
        var priorities = new int[count];
        double height = 0;

        for (int i = 0; i < count; i++)
        {
            UIElement child = InternalChildren[i];
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            widths[i] = child.DesiredSize.Width;
            priorities[i] = GetPriority(child);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        _widths = widths;
        _shown = TopBarGeometry.Fit(availableSize.Width, Spacing, widths, priorities);

        double width = TopBarGeometry.RowWidth(Spacing, widths, _shown);
        return new Size(width, double.IsInfinity(availableSize.Height) ? height : Math.Min(height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double rowWidth = TopBarGeometry.RowWidth(Spacing, _widths, _shown);
        double x = ContentAlignment == HorizontalAlignment.Right ? Math.Max(0, finalSize.Width - rowWidth) : 0;
        bool first = true;

        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            if (i >= _shown.Length || !_shown[i])
            {
                child.Arrange(new Rect(-10000, 0, 0, 0));   // left out: no size, and far out of view
                continue;
            }

            if (!first) x += Spacing;
            first = false;

            double height = Math.Min(child.DesiredSize.Height, finalSize.Height);
            child.Arrange(new Rect(x, (finalSize.Height - height) / 2, _widths[i], height));
            x += _widths[i];
        }
        return finalSize;
    }
}
