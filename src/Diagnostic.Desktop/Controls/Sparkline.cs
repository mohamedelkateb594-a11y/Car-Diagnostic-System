using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace Diagnostic.Desktop.Controls;

/// <summary>
/// Minimal dependency-free line chart. LiveCharts 2 stays postponed until its WPF package is tested on Windows.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IEnumerable<double>),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (Sparkline)d;
        if (e.OldValue is INotifyCollectionChanged oldNotifier)
        {
            oldNotifier.CollectionChanged -= control.OnCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged newNotifier)
        {
            newNotifier.CollectionChanged += control.OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var snapshot = Values?.ToArray();
        if (snapshot is null || snapshot.Length < 2 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        double[] points = snapshot;
        var min = points.Min();
        var max = points.Max();
        var range = max - min;
        if (range < 1e-9)
        {
            range = 1;
        }

        const double padding = 4;
        var width = ActualWidth - (2 * padding);
        var height = ActualHeight - (2 * padding);
        var last = points.Length - 1;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (var i = 0; i < points.Length; i++)
            {
                var point = new Point(
                    padding + (width * i / last),
                    padding + (height * (1 - ((points[i] - min) / range))));
                if (i == 0)
                {
                    context.BeginFigure(point, false, false);
                }
                else
                {
                    context.LineTo(point, true, true);
                }
            }
        }

        geometry.Freeze();
        drawingContext.DrawGeometry(null, new Pen(Stroke ?? Brushes.Gray, 1.5), geometry);
    }
}
