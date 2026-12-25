using Microsoft.Maui.Layouts;

namespace TravelPlanner.Maui.Controls;

/// <summary>
/// One column on phones, two on wide windows. Below <see cref="Breakpoint"/> the children stack in order; from it up,
/// each child goes to the column named by <c>controls:AdaptiveColumns.Column</c> (0 or 1), and a child with
/// <c>controls:AdaptiveColumns.Span="True"</c> starts below both columns and uses the full width.
/// <see cref="FirstColumnRatio"/> sets how much of the width the first column gets.
/// </summary>
public sealed class AdaptiveColumns : Layout
{
    public static readonly BindableProperty ColumnProperty = BindableProperty.CreateAttached(
        "Column", typeof(int), typeof(AdaptiveColumns), 0, propertyChanged: OnChildPlacementChanged);
    public static readonly BindableProperty SpanProperty = BindableProperty.CreateAttached(
        "Span", typeof(bool), typeof(AdaptiveColumns), false, propertyChanged: OnChildPlacementChanged);

    public static int GetColumn(BindableObject view) => (int)view.GetValue(ColumnProperty);
    public static void SetColumn(BindableObject view, int value) => view.SetValue(ColumnProperty, value);
    public static bool GetSpan(BindableObject view) => (bool)view.GetValue(SpanProperty);
    public static void SetSpan(BindableObject view, bool value) => view.SetValue(SpanProperty, value);

    public static readonly BindableProperty BreakpointProperty = BindableProperty.Create(
        nameof(Breakpoint), typeof(double), typeof(AdaptiveColumns), 860.0, propertyChanged: OnLayoutChanged);
    public static readonly BindableProperty FirstColumnRatioProperty = BindableProperty.Create(
        nameof(FirstColumnRatio), typeof(double), typeof(AdaptiveColumns), 0.5, propertyChanged: OnLayoutChanged);
    public static readonly BindableProperty ColumnSpacingProperty = BindableProperty.Create(
        nameof(ColumnSpacing), typeof(double), typeof(AdaptiveColumns), 24.0, propertyChanged: OnLayoutChanged);
    public static readonly BindableProperty RowSpacingProperty = BindableProperty.Create(
        nameof(RowSpacing), typeof(double), typeof(AdaptiveColumns), 18.0, propertyChanged: OnLayoutChanged);

    /// <summary>The narrowest width, in device-independent units, that shows two columns.</summary>
    public double Breakpoint { get => (double)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    /// <summary>The first column's share of the width when wide, between 0.2 and 0.8.</summary>
    public double FirstColumnRatio { get => (double)GetValue(FirstColumnRatioProperty); set => SetValue(FirstColumnRatioProperty, value); }
    public double ColumnSpacing { get => (double)GetValue(ColumnSpacingProperty); set => SetValue(ColumnSpacingProperty, value); }
    public double RowSpacing { get => (double)GetValue(RowSpacingProperty); set => SetValue(RowSpacingProperty, value); }

    /// <summary>True after the last layout pass used two columns.</summary>
    public bool IsWide { get; internal set; }

    protected override ILayoutManager CreateLayoutManager() => new AdaptiveColumnsManager(this);

    private static void OnLayoutChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((IView)bindable).InvalidateMeasure();

    private static void OnChildPlacementChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is Element { Parent: AdaptiveColumns layout }) ((IView)layout).InvalidateMeasure();
    }
}

internal sealed class AdaptiveColumnsManager(AdaptiveColumns layout) : LayoutManager(layout)
{
    public override Size Measure(double widthConstraint, double heightConstraint)
    {
        var padding = layout.Padding;
        var (width, height) = Place(Math.Max(0, widthConstraint - padding.HorizontalThickness), origin: null);
        var measuredWidth = double.IsInfinity(widthConstraint) ? width + padding.HorizontalThickness : widthConstraint;
        // The IView sizes, not WidthRequest/HeightRequest: an unset request is -1 there but NaN here, and passing -1
        // made ResolveConstraints return -1, which crashed Windows ("Non-negative number required. (Parameter 'width')").
        var view = (IView)layout;
        return new Size(
            Math.Max(0, ResolveConstraints(widthConstraint, view.Width, measuredWidth, view.MinimumWidth, view.MaximumWidth)),
            Math.Max(0, ResolveConstraints(heightConstraint, view.Height, height + padding.VerticalThickness, view.MinimumHeight, view.MaximumHeight)));
    }

    public override Size ArrangeChildren(Rect bounds)
    {
        var padding = layout.Padding;
        Place(Math.Max(0, bounds.Width - padding.HorizontalThickness), new Point(bounds.X + padding.Left, bounds.Y + padding.Top));
        return bounds.Size;
    }

    // Measures every visible child for its slot and, when origin is given, arranges it there.
    // Returns the widest child (for an unconstrained width) and the total height.
    private (double Width, double Height) Place(double width, Point? origin)
    {
        var children = layout.Children.Where(child => child.Visibility != Visibility.Collapsed).ToList();
        if (children.Count == 0) return (0, 0);
        var rowSpacing = Math.Max(0, layout.RowSpacing);
        var wide = !double.IsInfinity(width) && width >= layout.Breakpoint;
        layout.IsWide = wide;
        var widest = 0.0;

        if (!wide)
        {
            var y = 0.0;
            foreach (var child in children)
            {
                var size = child.Measure(width, double.PositiveInfinity);
                widest = Math.Max(widest, size.Width);
                var slotWidth = double.IsInfinity(width) ? size.Width : width;
                if (origin is { } at) child.Arrange(new Rect(at.X, at.Y + y, slotWidth, size.Height));
                y += size.Height + rowSpacing;
            }
            return (widest, y - rowSpacing);
        }

        var spacing = Math.Max(0, layout.ColumnSpacing);
        var first = Math.Round((width - spacing) * Math.Clamp(layout.FirstColumnRatio, 0.2, 0.8));
        var second = width - spacing - first;
        double left = 0, right = 0;
        foreach (var child in children)
        {
            if (child is BindableObject bindable && AdaptiveColumns.GetSpan(bindable))
            {
                var top = Math.Max(left, right);
                var size = child.Measure(width, double.PositiveInfinity);
                if (origin is { } at) child.Arrange(new Rect(at.X, at.Y + top, width, size.Height));
                left = right = top + size.Height + rowSpacing;
                continue;
            }
            var inSecond = child is BindableObject placed && AdaptiveColumns.GetColumn(placed) == 1;
            var columnWidth = inSecond ? second : first;
            var measured = child.Measure(columnWidth, double.PositiveInfinity);
            if (origin is { } point)
            {
                var x = inSecond ? first + spacing : 0;
                child.Arrange(new Rect(point.X + x, point.Y + (inSecond ? right : left), columnWidth, measured.Height));
            }
            if (inSecond) right += measured.Height + rowSpacing;
            else left += measured.Height + rowSpacing;
        }
        return (width, Math.Max(left, right) - rowSpacing);
    }
}
