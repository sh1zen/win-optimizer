using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    private const double NetworkRowSpace = 32;
    private const NotchModule DiskCompanionModules = NotchModule.Cpu | NotchModule.Memory | NotchModule.Traffic;
    private readonly NotchMetricReading _cpu = new(RingColor(91, 163, 254));
    private readonly NotchMetricReading _memory = new(RingColor(174, 145, 255));
    private readonly NotchMetricReading _disk = new(RingColor(255, 190, 94));
    private readonly NotchMetricReading _gpu = new(RingColor(100, 221, 172));
    private NotchModule _modules;
    private NotchReadingSnapshot _snapshot = new();
    private ConnectionDailyUsage? _today;
    private DesktopDiskCapacity? _capacity;
    private bool _active;

    public NotchDashboard() => InitializeComponent();

    internal bool CanScroll => ReadingsScroll.ScrollableHeight > 0;
    internal bool ShowsDiskCapacity => (_modules & DiskCompanionModules) != 0;

    /// <summary>Uses the measured cards, reserving space for the selected rows before the first layout.</summary>
    internal double PreferredHeight => ReadingLayout.ActualHeight > 0
        // Leave one DIP for rounding when the native window is sized in physical pixels.
        ? Math.Ceiling(ReadingLayout.ActualHeight) + 1
        : ReadingLayout.Padding.Top + (PrimaryReadings.Visibility == Visibility.Visible ? 132 : _modules.HasFlag(NotchModule.Uptime) ? 80 : 0) +
            (_modules.HasFlag(NotchModule.Traffic) ? NetworkRowSpace : 0);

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
            if (ShowsDiskCapacity) primary.Add(_disk);
            if (modules.HasFlag(NotchModule.Gpu)) primary.Add(_gpu);
            PrimaryReadings.ItemsSource = primary;
            PrimaryReadings.Visibility = primary.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool showUptime = modules.HasFlag(NotchModule.Uptime);
            UptimeReadout.Visibility = showUptime ? Visibility.Visible : Visibility.Collapsed;
            PrimaryStrip.Visibility = primary.Count > 0 || showUptime ? Visibility.Visible : Visibility.Collapsed;

            NetworkRow.Visibility = modules.HasFlag(NotchModule.Traffic) ? Visibility.Visible : Visibility.Collapsed;
        }
        _cpu.Title = "CPU";
        _memory.Title = "RAM";
        _disk.Title = localization.GetString("Notch_Disk");
        _gpu.Title = "GPU";
        NetworkTitle.Text = localization.GetString("SettingGroup_Network");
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
        RefreshUptime(localization);
        Render(localization);
        RenderDisk(localization);
    }

    /// <summary>Retains the latest sample so the meters can render it when the view opens.</summary>
    internal void PublishSystem(NotchReadingSnapshot snapshot, ILocalizationService localization)
    {
        _snapshot = snapshot;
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
        if (!_modules.HasFlag(NotchModule.Uptime)) return;
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        UptimeDays.Text = uptime.Days.ToString("00", CultureInfo.CurrentCulture);
        UptimeHours.Text = uptime.Hours.ToString("00", CultureInfo.CurrentCulture);
        UptimeMinutes.Text = uptime.Minutes.ToString("00", CultureInfo.CurrentCulture);
        var duration = uptime.Days > 0
            ? localization.GetString("Notch_UptimeDays", uptime.Days, uptime.Hours, uptime.Minutes)
            : localization.GetString("Notch_UptimeHours", uptime.Hours, uptime.Minutes);
        AutomationProperties.SetName(UptimeReadout, $"{localization.GetString("Notch_Uptime")}, {duration}");
    }

    private void Render(ILocalizationService localization)
    {
        var system = _snapshot.System;
        _cpu.UpdatePercent(system?.CpuUsagePercent);
        _memory.UpdatePercent(_snapshot.MemoryPercent);
        _memory.Detail = _snapshot.Memory is { } memory ? Capacity(memory.Total) : Unavailable;
        _gpu.UpdatePercent(_snapshot.GpuPercent);
        if (!_modules.HasFlag(NotchModule.Traffic)) return;
        DownloadRate.Text = SystemMonitorReadingsViewModel.Rate(system?.DownloadBytesPerSecond);
        UploadRate.Text = SystemMonitorReadingsViewModel.Rate(system?.UploadBytesPerSecond);
        AutomationProperties.SetName(DownloadRate, $"{localization.GetString("SysMonitor_Download")} {DownloadRate.Text}");
        AutomationProperties.SetName(UploadRate, $"{localization.GetString("SysMonitor_Upload")} {UploadRate.Text}");
        RenderToday(localization);
    }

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
        if (!_modules.HasFlag(NotchModule.Traffic)) return;
        var total = _today is { BytesSent: decimal sent, BytesReceived: decimal received } usage &&
            usage.Date == DateOnly.FromDateTime(DateTime.Today)
            ? ByteSizeFormatter.FormatBytes(sent + received, CultureInfo.CurrentCulture) : Unavailable;
        ToolTipService.SetToolTip(NetworkRow, localization.GetString("Notch_TrafficToday", total));
    }

    private static SolidColorBrush RingColor(byte red, byte green, byte blue) =>
        new(Windows.UI.Color.FromArgb(255, red, green, blue));
}

/// <summary>Holds the measurement and drawing for one item in the primary metric strip.</summary>
public sealed partial class NotchMetricReading(Brush ringBrush) : ObservableObject
{
    public double Diameter => 76;
    public double StrokeWidth => 7;
    public Brush RingBrush { get; } = ringBrush;
    private double? _percent;
    [ObservableProperty] public partial Geometry? Arc { get; private set; }
    [ObservableProperty] public partial string Title { get; internal set; } = "";
    [ObservableProperty] public partial string Value { get; internal set; } = "—";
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
