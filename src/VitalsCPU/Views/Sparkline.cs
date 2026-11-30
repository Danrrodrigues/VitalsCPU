using System.Windows;
using System.Windows.Media;

namespace VitalsCPU.Views;

/// <summary>
/// The last 60 samples as one hairline. Deliberately not a chart control: no axes, no grid,
/// no legend — at 13 px tall the only thing it can usefully say is "rising" or "flat".
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var values = Values;

        if (values is null || values.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var geometry = new StreamGeometry();

        using (var context = geometry.Open())
        {
            var step = ActualWidth / (values.Count - 1);
            context.BeginFigure(new Point(0, ToY(values[0])), false, false);

            for (var i = 1; i < values.Count; i++)
            {
                context.LineTo(new Point(i * step, ToY(values[i])), true, false);
            }
        }

        geometry.Freeze();

        var pen = new Pen(Stroke, 1);
        pen.Freeze();

        drawingContext.DrawGeometry(null, pen, geometry);
    }

    private double ToY(double value) =>
        ActualHeight - (Math.Clamp(value, 0, 100) / 100.0 * ActualHeight);
}
