using Avalonia;
using Avalonia.Controls;

namespace DroidDeviceStudio.App.Controls;

/// <summary>An item whose share of a <see cref="ProportionalPanel"/> follows its weight.</summary>
public interface IProportional
{
    double Weight { get; }
}

/// <summary>
/// Lays its children out in one row, each as wide as its share of the total weight (read from the child's
/// <see cref="IProportional"/> data context): the parts of a segmented bar. Parts at zero draw nothing.
/// </summary>
public sealed class ProportionalPanel : Panel
{
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<ProportionalPanel, double>(nameof(Gap), 2);

    static ProportionalPanel() => AffectsMeasure<ProportionalPanel>(GapProperty);

    /// <summary>Space between two parts (the surface shows through).</summary>
    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    private static double WeightOf(Control child) => child.DataContext is IProportional p && p.Weight > 0 ? p.Weight : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = Children.Where(c => WeightOf(c) > 0).ToList();
        var total = visible.Sum(WeightOf);
        var width = Math.Max(0, finalSize.Width - (Gap * Math.Max(0, visible.Count - 1)));
        var x = 0.0;
        foreach (var child in Children)
        {
            var weight = WeightOf(child);
            if (weight <= 0 || total <= 0)
            {
                child.Arrange(default);
                continue;
            }

            // Every part stays visible (at least 2 px), even a tiny one.
            var w = Math.Max(2, width * weight / total);
            child.Arrange(new Rect(x, 0, Math.Min(w, Math.Max(0, finalSize.Width - x)), finalSize.Height));
            x += w + Gap;
        }

        return finalSize;
    }
}

/// <summary>
/// A color swatch for charts: <see cref="Slot"/> 1–7 are the categorical colors (fixed order), 8 is neutral,
/// 9 the empty track. The colors are theme tokens (ChartNBrush), chosen in styles via the :sN pseudo-class.
/// </summary>
public sealed class ChartSwatch : Border
{
    public static readonly StyledProperty<int> SlotProperty = AvaloniaProperty.Register<ChartSwatch, int>(nameof(Slot));

    public int Slot
    {
        get => GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlotProperty)
        {
            for (var i = 1; i <= 9; i++)
            {
                PseudoClasses.Set($":s{i}", i == Slot);
            }
        }
    }
}
