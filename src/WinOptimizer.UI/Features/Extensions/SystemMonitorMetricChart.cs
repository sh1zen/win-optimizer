using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using WinOptimizer.UI.Features.Common.Controls;
using WinOptimizer.UI.Features.Extensions.ViewModels;
using PlotPath = Microsoft.UI.Xaml.Shapes.Path;

namespace WinOptimizer.UI.Features.Extensions;

/// <summary>Draws a hardware category on one physical-unit axis, with compact legends and full sensor tooltips.</summary>
public sealed partial class SystemMonitorMetricChart : UserControl
{
    public static readonly DependencyProperty SectionProperty = DependencyProperty.Register(nameof(Section),
        typeof(IMonitorChartData), typeof(SystemMonitorMetricChart), new PropertyMetadata(null, OnSectionChanged));
    public IMonitorChartData? Section
    {
        get => (IMonitorChartData?)GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }

    public static readonly DependencyProperty PlotOnlyProperty = DependencyProperty.Register(nameof(PlotOnly),
        typeof(bool), typeof(SystemMonitorMetricChart), new PropertyMetadata(false, OnPlotOnlyChanged));
    public bool PlotOnly
    {
        get => (bool)GetValue(PlotOnlyProperty);
        set => SetValue(PlotOnlyProperty, value);
    }

    private readonly Canvas _plot = new() { Height = 64 };
    private readonly UniformWrapPanel _legend = new() { ItemWidth = 92, ItemHeight = 22, ColumnSpacing = 6, MaxColumns = 2, StretchItems = true };
    private readonly ScrollViewer _legendScroll = new() { MaxHeight = 66,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly List<LegendEntry> _legendEntries = [];
    private readonly List<Point> _trace = new(MonitorMetricSeries.HistoryLength);
    private readonly TextBlock _maximum = new() { FontSize = 8, HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.75 };
    private readonly TextBlock _minimum = new() { FontSize = 8, HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.75 };
    private IMonitorChartData? _subscribed;
    private bool _loaded;
    private static readonly double[][] SeriesPatterns =
        [[], [4, 2], [1, 2], [4, 2, 1, 2], [6, 3], [3, 2, 1, 2, 1, 2]];

    public SystemMonitorMetricChart()
    {
        var composition = new StackPanel { Spacing = 3 };
        composition.Children.Add(_maximum);
        composition.Children.Add(_plot);
        composition.Children.Add(_minimum);
        _legendScroll.Content = _legend;
        composition.Children.Add(_legendScroll);
        Content = composition;
        _plot.SizeChanged += (_, _) => Draw();
        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) => { _loaded = true; Subscribe(); };
        Unloaded += (_, _) => { _loaded = false; Subscribe(); };
    }

    private static void OnSectionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((SystemMonitorMetricChart)sender).Subscribe();

    /// <summary>Fits a plot without visible labels into the compact Notch reading card.</summary>
    private static void OnPlotOnlyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var chart = (SystemMonitorMetricChart)sender;
        chart._maximum.Visibility = chart._minimum.Visibility = chart._legendScroll.Visibility =
            chart.PlotOnly ? Visibility.Collapsed : Visibility.Visible;
        chart._plot.Height = chart.PlotOnly ? 44 : 64;
        chart.Refresh();
    }

    /// <summary>Subscribes only while attached to the visual tree so retained histories do not retain old controls.</summary>
    private void Subscribe()
    {
        if (_subscribed is not null) _subscribed.ReadingsUpdated -= OnReadingsUpdated;
        _subscribed = _loaded ? Section : null;
        if (_subscribed is not null) _subscribed.ReadingsUpdated += OnReadingsUpdated;
        Refresh();
    }

    private void OnReadingsUpdated(object? sender, EventArgs args) => Refresh();

    /// <summary>Keeps current values and trace patterns paired while preserving full device identity for assistive tools.</summary>
    private void Refresh()
    {
        var section = Section;
        if (PlotOnly)
        {
            Visibility = section is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(this, section?.Label ?? "");
            AutomationProperties.SetHelpText(this, section is { IsEmpty: false }
                ? string.Join("\n", section.Readings.Select(series => $"{series.Name}: {series.Value}"))
                : section?.UnavailableLabel ?? "");
            ToolTipService.SetToolTip(_plot, null);
            Draw();
            return;
        }
        AutomationProperties.SetHelpText(this, "");
        Visibility = section is { IsEmpty: false } ? Visibility.Visible : Visibility.Collapsed;
        _maximum.Text = section?.MaximumLabel ?? "";
        _minimum.Text = section?.MinimumLabel ?? "";
        var count = section?.Readings.Count ?? 0;
        while (_legendEntries.Count > count)
        {
            _legend.Children.RemoveAt(_legendEntries.Count - 1);
            _legendEntries.RemoveAt(_legendEntries.Count - 1);
        }
        if (section is not null)
        {
            AutomationProperties.SetName(this, section.Label);
            ToolTipService.SetToolTip(_plot, section.HistoryLabel);
            for (var index = 0; index < count; index++)
            {
                if (index == _legendEntries.Count)
                {
                    var entry = new LegendEntry();
                    _legendEntries.Add(entry);
                    _legend.Children.Add(entry.Root);
                }
                var series = section.Readings[index];
                _legendEntries[index].Update(series, Foreground, SeriesPattern(series.ColorIndex));
            }
        }
        Draw();
    }

    /// <summary>Draws real samples with gaps and marks the latest point even at first sampling.</summary>
    private void Draw()
    {
        if (Section is not { } section || (!PlotOnly && section.IsEmpty) || _plot.ActualWidth <= 0)
        {
            _plot.Children.Clear();
            return;
        }
        var shapeIndex = 0;
        for (var index = 0; index <= 2; index++)
        {
            var y = 1 + index * (_plot.Height - 2) / 2;
            var line = TakeShape<Line>(ref shapeIndex);
            line.X2 = _plot.ActualWidth;
            line.Y1 = line.Y2 = y;
            line.Stroke = Foreground;
            line.Opacity = 0.12;
            line.StrokeThickness = 0.5;
        }
        foreach (var series in section.Readings)
        {
            var pattern = SeriesPattern(series.ColorIndex);
            Point? latest = null;
            var index = MonitorMetricSeries.HistoryLength - series.History.Count;
            foreach (var sample in series.History)
            {
                var x = index++ * (_plot.ActualWidth - 4) / (MonitorMetricSeries.HistoryLength - 1) + 2;
                if (sample is not double value || !double.IsFinite(value))
                {
                    DrawTrace(pattern, ref shapeIndex);
                    latest = null;
                    continue;
                }
                var point = new Point(x, 2 + (_plot.Height - 4) * (1 - (value - section.Minimum) / (section.Maximum - section.Minimum)));
                _trace.Add(point);
                latest = point;
            }
            DrawTrace(pattern, ref shapeIndex);
            if (latest is not { } last) continue;
            var dot = TakeShape<Ellipse>(ref shapeIndex);
            dot.Width = dot.Height = 4;
            dot.Fill = Foreground;
            Canvas.SetLeft(dot, last.X - 2);
            Canvas.SetTop(dot, last.Y - 2);
        }
        while (_plot.Children.Count > shapeIndex) _plot.Children.RemoveAt(_plot.Children.Count - 1);
    }

    /// <summary>Draws one contiguous run at a fixed spacing, with smooth Notch curves through the real samples.</summary>
    private void DrawTrace(double[] pattern, ref int shapeIndex)
    {
        if (_trace.Count == 0) return;
        Shape shape;
        if (PlotOnly)
        {
            var figure = new PathFigure { StartPoint = _trace[0] };
            for (var index = 0; index < _trace.Count - 1; index++)
            {
                var start = _trace[index];
                var end = _trace[index + 1];
                var change = end.Y - start.Y;
                var startSlope = index == 0 ? change : SmoothSlope(start.Y - _trace[index - 1].Y, change);
                var endSlope = index + 2 == _trace.Count ? change : SmoothSlope(change, _trace[index + 2].Y - end.Y);
                var min = Math.Min(start.Y, end.Y);
                var max = Math.Max(start.Y, end.Y);
                var third = (end.X - start.X) / 3;
                figure.Segments.Add(new BezierSegment
                {
                    Point1 = new(start.X + third, Math.Clamp(start.Y + startSlope / 3, min, max)),
                    Point2 = new(end.X - third, Math.Clamp(end.Y - endSlope / 3, min, max)),
                    Point3 = end
                });
            }
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var path = TakeShape<PlotPath>(ref shapeIndex);
            path.Data = geometry;
            shape = path;
        }
        else
        {
            var line = TakeShape<Polyline>(ref shapeIndex);
            line.Points.Clear();
            foreach (var point in _trace) line.Points.Add(point);
            shape = line;
        }
        shape.Stroke = Foreground;
        ApplyDashPattern(shape, pattern);
        shape.StrokeThickness = 1.25;
        shape.StrokeLineJoin = PenLineJoin.Round;
        _trace.Clear();
    }

    /// <summary>Keeps monotone runs smooth and flattens the tangent at peaks and troughs.</summary>
    private static double SmoothSlope(double before, double after) =>
        before * after > 0 ? 2 * before * after / (before + after) : 0;

    /// <summary>Reuses shapes in drawing order and replaces a slot when the sensor's gap pattern changes.</summary>
    private T TakeShape<T>(ref int index) where T : Shape, new()
    {
        var children = _plot.Children;
        var slot = index++;
        if (slot < children.Count && children[slot] is T existing) return existing;
        var shape = new T();
        if (slot < children.Count) children[slot] = shape;
        else children.Add(shape);
        return shape;
    }

    private static double[] SeriesPattern(int index) => SeriesPatterns[index % SeriesPatterns.Length];

    private static void ApplyDashPattern(Shape shape, double[] pattern)
    {
        if (shape.StrokeDashArray is { } current && current.SequenceEqual(pattern)) return;
        if (pattern.Length == 0)
        {
            shape.ClearValue(Shape.StrokeDashArrayProperty);
            return;
        }

        var dashes = new DoubleCollection();
        foreach (var length in pattern) dashes.Add(length);
        shape.StrokeDashArray = dashes;
    }

    /// <summary>Owns the reusable row controls for a chart legend slot.</summary>
    private sealed class LegendEntry
    {
        public Grid Root { get; } = new() { ColumnSpacing = 4 };
        private readonly Line _sample = new() { X2 = 18, StrokeThickness = 1.25, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _label = new() { FontSize = 8, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
        private readonly TextBlock _value = new() { FontSize = 9, VerticalAlignment = VerticalAlignment.Center };

        public LegendEntry()
        {
            Root.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(_label, 1);
            Grid.SetColumn(_value, 2);
            Root.Children.Add(_sample);
            Root.Children.Add(_label);
            Root.Children.Add(_value);
        }

        public void Update(MonitorMetricSeries series, Brush brush, double[] pattern)
        {
            _sample.Stroke = brush;
            ApplyDashPattern(_sample, pattern);
            _label.Text = series.ShortName;
            _value.Text = series.Value;
            ToolTipService.SetToolTip(Root, $"{series.Name}\n{series.Value}");
            AutomationProperties.SetName(Root, series.Name);
            AutomationProperties.SetHelpText(Root, series.Value);
        }
    }
}
