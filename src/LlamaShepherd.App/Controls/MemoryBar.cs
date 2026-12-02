using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace LlamaShepherd.App.Controls;

/// <summary>
/// Stacked bar of the memory of a device: what is used already, then the parts of the estimate. When they do not fit,
/// the scale grows and the part beyond the end of the memory is marked.
/// </summary>
public sealed class MemoryBar : Control
{
    private const double Gap = 2;

    public static readonly StyledProperty<double> TotalProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Total));
    public static readonly StyledProperty<double> UsedProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Used));
    public static readonly StyledProperty<double> ModelProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Model));
    public static readonly StyledProperty<double> ContextProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Context));
    public static readonly StyledProperty<double> ComputeProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Compute));
    public static readonly StyledProperty<double> ExtraProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Extra));
    public static readonly StyledProperty<double> BudgetProperty = AvaloniaProperty.Register<MemoryBar, double>(nameof(Budget));

    public static readonly StyledProperty<IBrush?> UsedBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(UsedBrush));
    public static readonly StyledProperty<IBrush?> ModelBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(ModelBrush));
    public static readonly StyledProperty<IBrush?> ContextBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(ContextBrush));
    public static readonly StyledProperty<IBrush?> ComputeBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(ComputeBrush));
    public static readonly StyledProperty<IBrush?> ExtraBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(ExtraBrush));
    public static readonly StyledProperty<IBrush?> TrackBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(TrackBrush));
    public static readonly StyledProperty<IBrush?> LimitBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(LimitBrush));
    public static readonly StyledProperty<IBrush?> OverBrushProperty = AvaloniaProperty.Register<MemoryBar, IBrush?>(nameof(OverBrush));

    static MemoryBar() => AffectsRender<MemoryBar>(TotalProperty, UsedProperty, ModelProperty, ContextProperty,
        ComputeProperty, ExtraProperty, BudgetProperty, UsedBrushProperty, ModelBrushProperty, ContextBrushProperty,
        ComputeBrushProperty, ExtraBrushProperty, TrackBrushProperty, LimitBrushProperty, OverBrushProperty);

    public double Total { get => GetValue(TotalProperty); set => SetValue(TotalProperty, value); }

    public double Used { get => GetValue(UsedProperty); set => SetValue(UsedProperty, value); }

    public double Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }

    public double Context { get => GetValue(ContextProperty); set => SetValue(ContextProperty, value); }

    public double Compute { get => GetValue(ComputeProperty); set => SetValue(ComputeProperty, value); }

    public double Extra { get => GetValue(ExtraProperty); set => SetValue(ExtraProperty, value); }

    /// <summary>Where the reserve begins, from the left; 0 draws no mark.</summary>
    public double Budget { get => GetValue(BudgetProperty); set => SetValue(BudgetProperty, value); }

    public IBrush? UsedBrush { get => GetValue(UsedBrushProperty); set => SetValue(UsedBrushProperty, value); }

    public IBrush? ModelBrush { get => GetValue(ModelBrushProperty); set => SetValue(ModelBrushProperty, value); }

    public IBrush? ContextBrush { get => GetValue(ContextBrushProperty); set => SetValue(ContextBrushProperty, value); }

    public IBrush? ComputeBrush { get => GetValue(ComputeBrushProperty); set => SetValue(ComputeBrushProperty, value); }

    public IBrush? ExtraBrush { get => GetValue(ExtraBrushProperty); set => SetValue(ExtraBrushProperty, value); }

    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    public IBrush? LimitBrush { get => GetValue(LimitBrushProperty); set => SetValue(LimitBrushProperty, value); }

    public IBrush? OverBrush { get => GetValue(OverBrushProperty); set => SetValue(OverBrushProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        (double Value, IBrush? Brush)[] segments =
        [
            (Used, UsedBrush), (Model, ModelBrush), (Context, ContextBrush), (Compute, ComputeBrush), (Extra, ExtraBrush),
        ];
        var sum = segments.Sum(s => Math.Max(0, s.Value));
        var scale = Math.Max(Total, sum);
        if (scale <= 0 || size.Width <= 0)
            return;

        using (context.PushClip(new RoundedRect(new Rect(size), 4)))
        {
            context.FillRectangle(TrackBrush ?? Brushes.Transparent, new Rect(size));
            double x = 0;
            foreach (var (value, brush) in segments)
            {
                var width = Math.Max(0, value) / scale * size.Width;
                if (brush is not null && width > 0.5)
                    context.FillRectangle(brush, new Rect(x, 0, Math.Max(1, width - Gap), size.Height));
                x += width;
            }
            if (sum > Total && Total > 0)
            {
                var end = Total / scale * size.Width;
                context.FillRectangle(OverBrush ?? Brushes.Red, new Rect(end, size.Height - 4, size.Width - end, 4));
                context.FillRectangle(OverBrush ?? Brushes.Red, new Rect(end - 1, 0, 2, size.Height));
            }
        }
        if (Budget > 0 && Budget < scale && sum <= Total)
        {
            var mark = Budget / scale * size.Width;
            context.FillRectangle(LimitBrush ?? Brushes.Gray, new Rect(mark, 0, 1.5, size.Height));
        }
    }
}
