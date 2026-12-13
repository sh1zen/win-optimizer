using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Extensions;
using WinOptimizer.UI.Features.Common.Utilities;
using WinOptimizer.UI.Features.Extensions.ViewModels;
using Windows.Foundation;

namespace WinOptimizer.UI.Features.Extensions.Notch;

/// <summary>Displays the selected dashboard rows and formats the latest available measurements.</summary>
public sealed partial class NotchDashboard : UserControl
{
    private const string Unavailable = "—";
    private const double ReadingRowSpace = 90;
    private const NotchModule PrimaryModules = NotchModule.Cpu | NotchModule.Memory | NotchModule.Traffic;
    private readonly NotchMetricReading _cpu = new(RingColor(91, 163, 254));
    private readonly NotchMetricReading _memory = new(RingColor(174, 145, 255));
    private readonly NotchMetricReading _disk = new(RingColor(255, 190, 94));
    private readonly NotchMetricReading _traffic = new();
    private NotchModule _modules;
    private NotchReadingRow[] _rows = [];
    private NotchReadingRow? _uptime;
    private MonitorMetricSection? _gpu;
    private NotchReadingSnapshot _snapshot = new();
    private ConnectionDailyUsage? _today;
    private DesktopDiskCapacity? _capacity;
    private bool _active;

    public NotchDashboard() => InitializeComponent();

    internal bool CanScroll => ReadingsScroll.ScrollableHeight > 0;
    internal bool HasPrimaryMetrics => (_modules & PrimaryModules) != 0;

    /// <summary>Uses the measured cards, reserving space for the selected rows before the first layout.</summary>
    internal double PreferredHeight => ReadingLayout.ActualHeight > 0
        // Leave one DIP for rounding when the native window is sized in physical pixels.
        ? Math.Ceiling(ReadingLayout.ActualHeight) + 1
        : (HasPrimaryMetrics ? 132 : 0) + Math.Ceiling(_rows.Length / (double)(int)Resources["ReadingColumns"]) * ReadingRowSpace;

    internal event EventHandler? ReadingHeightChanged;

    private void OnReadingsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Height > 0 && args.NewSize.Height != args.PreviousSize.Height)
            ReadingHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ApplyModules(NotchModule modules, ILocalizationService localization)
    {
        modules &= NotchExtension.DashboardModules;
        if (modules != _modules)
        {
            _modules = modules;
            List<NotchMetricReading> primary = [];
            if (modules.HasFlag(NotchModule.Cpu)) primary.Add(_cpu);
            if (modules.HasFlag(NotchModule.Memory)) primary.Add(_memory);
            if (HasPrimaryMetrics) primary.Add(_disk);
            if (modules.HasFlag(NotchModule.Traffic)) primary.Add(_traffic);
            PrimaryReadings.ItemsSource = primary;
            PrimaryReadings.Visibility = primary.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            _gpu = modules.HasFlag(NotchModule.Gpu) ? _gpu ?? new(SystemMonitorMetricKind.GpuUsage, localization) : null;
            _rows = Enum.GetValues<NotchModule>()
                .Where(module => module is NotchModule.Gpu or NotchModule.Uptime && modules.HasFlag(module))
                .Select(module => new NotchReadingRow(module) { Graph = module == NotchModule.Gpu ? _gpu : null }).ToArray();
            _uptime = _rows.FirstOrDefault(row => row.Module == NotchModule.Uptime);
            Readings.ItemsSource = _rows;
            Readings.Visibility = _rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _cpu.Title = "CPU";
        _memory.Title = "RAM";
        _disk.Title = localization.GetString("Notch_Disk");
        _traffic.Title = localization.GetString("SettingGroup_Network");
        foreach (var row in _rows)
            row.Title = NotchModuleOption.GetTitle(localization, row.Module);
        if (_active) RefreshPresentation(localization);
    }

    /// <summary>Updates the presentation only when the System view becomes visible.</summary>
    internal void SetActive(bool active, ILocalizationService localization)
    {
        if (_active == active) return;
        _active = active;
        if (_active) RefreshPresentation(localization);
    }

    private void RefreshPresentation(ILocalizationService localization)
    {
        _gpu?.RefreshLabels();
        Render(localization);
        RenderDisk(localization);
    }

    /// <summary>Retains history independently of view changes and updates the charts when visible.</summary>
    internal void PublishSystem(NotchReadingSnapshot snapshot, ILocalizationService localization)
    {
        _snapshot = snapshot;
        _gpu?.Publish(snapshot.System?.HardwareMetrics.Where(metric => metric.Kind == SystemMonitorMetricKind.GpuUsage) ?? [], _active);
        if (_active) Render(localization);
    }

    /// <summary>Updates today's Windows usage independently of live counter samples.</summary>
    internal void PublishToday(ConnectionDailyUsage? usage, ILocalizationService localization)
    {
        _today = usage;
        if (_active) RenderToday(localization);
    }

    internal void PublishDisk(DesktopDiskCapacity? capacity, ILocalizationService localization)
    {
        _capacity = capacity;
        if (_active) RenderDisk(localization);
    }

    internal void RefreshUptime(ILocalizationService localization)
    {
        if (_uptime is not null) _uptime.Value = FormatUptime(localization);
    }

    private void Render(ILocalizationService localization)
    {
        var system = _snapshot.System;
        _cpu.UpdatePercent(system?.CpuUsagePercent);
        _memory.UpdatePercent(_snapshot.MemoryPercent);
        _memory.Detail = _snapshot.Memory is { } memory ? Capacity(memory.Total) : Unavailable;
        _traffic.Value = SystemMonitorReadingsViewModel.Rate(system?.DownloadBytesPerSecond);
        _traffic.Upload = SystemMonitorReadingsViewModel.Rate(system?.UploadBytesPerSecond);
        _traffic.DownloadLabel = $"{localization.GetString("SysMonitor_Download")} {_traffic.Value}";
        _traffic.UploadLabel = $"{localization.GetString("SysMonitor_Upload")} {_traffic.Upload}";
        foreach (var row in _rows)
        {
            row.Value = row.Module switch
            {
                NotchModule.Gpu => Percent(_snapshot.GpuPercent),
                NotchModule.Uptime => FormatUptime(localization),
                _ => throw new InvalidOperationException("The Notch dashboard cannot display this module.")
            };
        }
        RenderToday(localization);
    }

    private static string Percent(double? value) => value is double percent ? $"{percent:0}%" : Unavailable;

    private static string Capacity(decimal bytes) => ByteSizeFormatter.FormatBytes(bytes, CultureInfo.CurrentCulture);

    private void RenderDisk(ILocalizationService localization)
    {
        if (_capacity is { TotalBytes: > 0, FreeBytes: >= 0 } disk && disk.FreeBytes <= disk.TotalBytes)
        {
            _disk.UpdatePercent(100d * (disk.TotalBytes - disk.FreeBytes) / disk.TotalBytes);
            _disk.Detail = localization.GetString("Notch_DiskFree", Capacity(disk.FreeBytes));
        }
        else
        {
            _disk.UpdatePercent(null);
            _disk.Detail = Unavailable;
        }
    }

    private void RenderToday(ILocalizationService localization)
    {
        var total = _today is { BytesSent: decimal sent, BytesReceived: decimal received } usage &&
            usage.Date == DateOnly.FromDateTime(DateTime.Today)
            ? ByteSizeFormatter.FormatBytes(sent + received, CultureInfo.CurrentCulture) : Unavailable;
        _traffic.Detail = localization.GetString("Notch_TrafficToday", total);
    }

    private static SolidColorBrush RingColor(byte red, byte green, byte blue) =>
        new(Windows.UI.Color.FromArgb(255, red, green, blue));

    private static string FormatUptime(ILocalizationService localization)
    {
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return uptime.Days > 0 ? localization.GetString("Notch_UptimeDays", uptime.Days, uptime.Hours, uptime.Minutes)
            : localization.GetString("Notch_UptimeHours", uptime.Hours, uptime.Minutes);
    }
}

/// <summary>Retains the identity of a dashboard row while its reading and translated label change.</summary>
public sealed partial class NotchReadingRow(NotchModule module) : ObservableObject
{
    internal NotchModule Module { get; } = module;
    public IMonitorChartData? Graph { get; internal init; }
    [ObservableProperty] public partial string Title { get; internal set; } = "";
    [ObservableProperty] public partial string Value { get; internal set; } = "";
}

/// <summary>Holds the measurement and drawing for one item in the primary metric strip.</summary>
public sealed partial class NotchMetricReading(Brush? ringBrush = null) : ObservableObject
{
    public double Diameter => 76;
    public double StrokeWidth => 7;
    public Brush? RingBrush { get; } = ringBrush;
    private double? _percent;
    [ObservableProperty] public partial Geometry? Arc { get; private set; }
    [ObservableProperty] public partial string Title { get; internal set; } = "";
    [ObservableProperty] public partial string Value { get; internal set; } = "—";
    [ObservableProperty] public partial string Upload { get; internal set; } = "—";
    [ObservableProperty] public partial string DownloadLabel { get; internal set; } = "";
    [ObservableProperty] public partial string UploadLabel { get; internal set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DetailVisibility))]
    public partial string Detail { get; internal set; } = "";
    public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    internal void UpdatePercent(double? value)
    {
        var percent = value is double reading && double.IsFinite(reading) ? (double?)Math.Clamp(reading, 0, 100) : null;
        if (_percent == percent) return;
        _percent = percent;
        Value = percent is double measured ? $"{measured:0}%" : "—";
        Arc = percent is > 0 ? DrawArc(percent.Value) : null;
    }

    private Geometry DrawArc(double percent)
    {
        var center = Diameter / 2;
        var radius = center - StrokeWidth / 2;
        if (percent == 100)
            return new EllipseGeometry { Center = new Point(center, center), RadiusX = radius, RadiusY = radius };
        var angle = percent * Math.Tau / 100;
        var figure = new PathFigure { StartPoint = new Point(center, center - radius), IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle)),
            Size = new Size(radius, radius), IsLargeArc = percent > 50, SweepDirection = SweepDirection.Clockwise
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}

public sealed partial class NotchMetricTemplateSelector : DataTemplateSelector
{
    public DataTemplate RingTemplate { get; set; } = null!;
    public DataTemplate NetworkTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        item is NotchMetricReading { RingBrush: not null } ? RingTemplate : NetworkTemplate;
}

/// <summary>Selects a plot card for readings with a sensor history.</summary>
public sealed partial class NotchReadingTemplateSelector : DataTemplateSelector
{
    public DataTemplate TextTemplate { get; set; } = null!;
    public DataTemplate GraphTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        item is NotchReadingRow { Graph: not null } ? GraphTemplate : TextTemplate;
}
