using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PhotoMerge.App;

/// SwiftUI's HStack and VStack: children in a line with a gap between them, each
/// at its natural size — except those marked to grow (`.Grow()`, or a `Spacer()`),
/// which share whatever length is left. A stack with a growing child fills the
/// length it is offered; one without is as long as its children.
public class Flex : Panel
{
    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<Flex, Orientation>(nameof(Orientation), Orientation.Vertical);
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<Flex, double>(nameof(Spacing));
    public static readonly AttachedProperty<double> GrowProperty =
        AvaloniaProperty.RegisterAttached<Flex, Control, double>("Grow");

    static Flex()
    {
        AffectsMeasure<Flex>(OrientationProperty, SpacingProperty);
        GrowProperty.Changed.AddClassHandler<Control>((c, _) => (c.Parent as Flex)?.InvalidateMeasure());
    }

    public Orientation Orientation { get => GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public static double GetGrow(Control c) => c.GetValue(GrowProperty);
    public static void SetGrow(Control c, double v) => c.SetValue(GrowProperty, v);

    private bool H => Orientation == Orientation.Horizontal;
    private double Main(Size s) => H ? s.Width : s.Height;
    private double Cross(Size s) => H ? s.Height : s.Width;
    private Size Make(double main, double cross) => H ? new Size(main, cross) : new Size(cross, main);

    protected override Size MeasureOverride(Size available)
    {
        var kids = Children.Where(c => c.IsVisible).ToList();
        if (kids.Count == 0) return default;
        double availMain = Main(available), availCross = Cross(available);
        double used = Spacing * (kids.Count - 1), cross = 0, totalGrow = 0;
        foreach (var c in kids)
        {
            var g = GetGrow(c);
            if (g > 0) { totalGrow += g; continue; }
            c.Measure(Make(double.PositiveInfinity, availCross));
            used += Main(c.DesiredSize); cross = Math.Max(cross, Cross(c.DesiredSize));
        }
        if (totalGrow > 0)
        {
            var rest = double.IsInfinity(availMain) ? double.PositiveInfinity : Math.Max(0, availMain - used);
            double grown = 0;
            foreach (var c in kids)
            {
                var g = GetGrow(c);
                if (g <= 0) continue;
                c.Measure(Make(double.IsInfinity(rest) ? rest : rest * g / totalGrow, availCross));
                grown += Main(c.DesiredSize); cross = Math.Max(cross, Cross(c.DesiredSize));
            }
            used = double.IsInfinity(availMain) ? used + grown : Math.Max(used + grown, availMain);
        }
        return Make(used, cross);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = Children.Where(c => c.IsVisible).ToList();
        if (kids.Count == 0) return final;
        double fixedLen = Spacing * (kids.Count - 1), totalGrow = 0;
        foreach (var c in kids)
        {
            var g = GetGrow(c);
            if (g > 0) totalGrow += g; else fixedLen += Main(c.DesiredSize);
        }
        var rest = Math.Max(0, Main(final) - fixedLen);
        double pos = 0, cross = Cross(final);
        foreach (var c in kids)
        {
            var g = GetGrow(c);
            var len = g > 0 ? rest * g / totalGrow : Main(c.DesiredSize);
            c.Arrange(H ? new Rect(pos, 0, len, cross) : new Rect(0, pos, cross, len));
            pos += len + Spacing;
        }
        return final;
    }
}

/// A wrapping grid of equal cells: as many columns as fit, each at least `MinCell` wide.
public class WrapGrid : Panel
{
    public double MinCell { get; set; } = 84;
    public double MaxCell { get; set; } = 96;
    public double Gap { get; set; } = 8;
    public double RowGap { get; set; } = 10;

    private (int Cols, double Cell) Columns(double width)
    {
        if (double.IsInfinity(width) || width <= 0) return (Math.Max(1, Children.Count), MinCell);
        var cols = Math.Max(1, (int)((width + Gap) / (MinCell + Gap)));
        var cell = Math.Min(MaxCell, (width - Gap * (cols - 1)) / cols);
        return (cols, Math.Max(1, cell));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (cols, cell) = Columns(available.Width);
        double y = 0, rowH = 0; var i = 0;
        foreach (var c in Children)
        {
            c.Measure(new Size(cell, double.PositiveInfinity));
            rowH = Math.Max(rowH, c.DesiredSize.Height);
            if (++i % cols == 0) { y += rowH + RowGap; rowH = 0; }
        }
        if (i % cols != 0) y += rowH + RowGap;
        var w = double.IsInfinity(available.Width) ? cols * (cell + Gap) - Gap : available.Width;
        return new Size(w, Math.Max(0, y - RowGap));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (cols, cell) = Columns(final.Width);
        double y = 0;
        for (var start = 0; start < Children.Count; start += cols)
        {
            var row = Children.Skip(start).Take(cols).ToList();
            var h = row.Max(c => c.DesiredSize.Height);
            for (var j = 0; j < row.Count; j++) row[j].Arrange(new Rect(j * (cell + Gap), y, cell, h));
            y += h + RowGap;
        }
        return final;
    }
}
