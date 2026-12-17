using CommunityToolkit.Mvvm.ComponentModel;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Core.Features.SystemInformation.Models;
using WinOptimizer.UI.Features.Extensions.ViewModels;
using WinOptimizer.UI.Features.SystemInformation.ViewModels;

namespace WinOptimizer.UI.Features.Management.ViewModels;

/// <summary>Owns the live charts and local hardware summary for one Task Manager visit.</summary>
public sealed partial class TaskManagerPerformance : ObservableObject
{
    private readonly ILocalizationService _localization;
    private readonly TaskManagerMetric _cpu;
    private readonly TaskManagerMetric _memory;
    private readonly TaskManagerMetric _storage;
    private readonly TaskManagerMetric _network;
    private readonly TaskManagerMetric _graphics;

    public IReadOnlyList<TaskManagerMetric> Metrics { get; }
    public string SystemLabel => _localization.GetString("Nav_SystemInformation");
    [ObservableProperty] public partial IReadOnlyList<TaskManagerDevice> Devices { get; private set; } = [];
    [ObservableProperty] public partial string InventoryStatus { get; private set; }

    public TaskManagerPerformance(ILocalizationService localization)
    {
        _localization = localization;
        InventoryStatus = localization.GetString("SystemInfo_Loading");
        _cpu = new("CPU", true, localization);
        _memory = new(localization.GetString("SysMonitor_Memory"), true, localization);
        _storage = new(localization.GetString("SystemInfo_Section_Storage"), false, localization);
        _network = new(localization.GetString("SystemInfo_Section_Network"), false, localization,
            localization.GetString("SysMonitor_Download"), localization.GetString("SysMonitor_Upload"));
        _graphics = new("GPU", true, localization);
        Metrics = [_cpu, _memory, _storage, _network, _graphics];
    }

    [ObservableProperty] public partial string SamplingError { get; private set; } = "";

    internal void ReportFailure(Exception error) => SamplingError = error.Message;

    internal void Publish(SystemMonitorSnapshot sample)
    {
        SamplingError = "";
        var cpu = sample.CpuUsagePercent;
        _cpu.Publish(cpu, Percent(cpu));

        if (sample.TotalMemoryBytes is > 0 and { } total && sample.AvailableMemoryBytes is { } available && available <= total)
        {
            var used = total - available;
            _memory.Publish(100.0 * used / total, $"{ProcessDisplayRow.Bytes(used)} / {ProcessDisplayRow.Bytes(total)}",
                $"{_localization.GetString("SysMonitor_Free")} {ProcessDisplayRow.Bytes(available)}");
        }
        else _memory.Publish(null, "—");

        var storage = Peak(sample, SystemMonitorMetricKind.StorageThroughput);
        _storage.Publish(storage?.Value, Rate(storage?.Value), storage?.Name);
        var download = sample.DownloadBytesPerSecond;
        var upload = sample.UploadBytesPerSecond;
        _network.Publish(download, Rate(download + upload), $"↓ {Rate(download)}  ↑ {Rate(upload)}", upload);
        var graphics = Peak(sample, SystemMonitorMetricKind.GpuUsage);
        _graphics.Publish(graphics?.Value, Percent(graphics?.Value), graphics?.Name);
    }

    internal void SetInventory(IReadOnlyList<SystemInformationSection> sections)
    {
        Devices = sections.SelectMany(section => section.Items.Select(item =>
        {
            var keys = section.Category switch
            {
                SystemInformationCategory.Processors => new[] { "Cores", "LogicalProcessors" },
                SystemInformationCategory.Memory => ["Capacity", "ConfiguredClock"],
                SystemInformationCategory.Graphics => ["DriverVersion"],
                _ => ["Capacity"]
            };
            var facts = item.Properties.Where(property => keys.Any(key => property.LabelKey == "SystemInfo_Field_" + key))
                .Where(property => property.Value is SystemInformationNumber { Value: not null } or SystemInformationText { Value: not null })
                .Select(property => $"{_localization.GetString(property.LabelKey)} {SystemInformationPropertyViewModel.FormatValue(property.Value, _localization)}");
            return new TaskManagerDevice(_localization.GetString("SystemInfo_Section_" + section.Category),
                item.Name ?? _localization.GetString("SystemInfo_Unknown"), string.Join(" · ", facts));
        })).ToArray();
        InventoryStatus = Devices.Count == 0 ? _localization.GetString("SystemInfo_Unknown") : "";
    }

    private static SystemMonitorMetric? Peak(SystemMonitorSnapshot sample, SystemMonitorMetricKind kind) =>
        sample.HardwareMetrics.Where(metric => metric.Kind == kind).MaxBy(metric => metric.Value);

    private static string Percent(double? value) => value is { } percent ? $"{percent:N1} %" : "—";
    internal static string Rate(double? value) => value is { } rate ? ProcessDisplayRow.Bytes((decimal)rate) + "/s" : "—";
}

public sealed record TaskManagerDevice(string Category, string Name, string Facts);

/// <summary>Pairs a card's current readout with its bounded chart history.</summary>
public sealed partial class TaskManagerMetric : ObservableObject, IMonitorChartData
{
    private readonly bool _percentage;
    private readonly ILocalizationService _localization;
    public string Label { get; }
    public IReadOnlyList<MonitorMetricSeries> Readings { get; }
    public bool IsEmpty => !Readings.Any(series => series.History.Any(value => value.HasValue));
    public double Minimum => 0;
    public double Maximum { get; private set; }
    public string UnavailableLabel => _localization.GetString("SystemInfo_Unknown");
    public string HistoryLabel => _localization.GetString("SysMonitor_History");
    public string MinimumLabel => "0";
    public string MaximumLabel => _percentage ? "100%" : TaskManagerPerformance.Rate(Maximum);
    [ObservableProperty] public partial string Readout { get; private set; } = "—";
    [ObservableProperty] public partial string Detail { get; private set; } = "";
    public event EventHandler? ReadingsUpdated;

    internal TaskManagerMetric(string label, bool percentage, ILocalizationService localization, string? first = null, string? second = null)
    {
        Label = label;
        _percentage = percentage;
        _localization = localization;
        Maximum = percentage ? 100 : 1024;
        Readings = second is null ? [new(label, label, 0, 0)] : [new(first!, first!, 0, 0), new(second, second, 1, 0)];
    }

    internal void Publish(double? value, string readout, string? detail = null, double? second = null)
    {
        var paired = Readings.Count == 2;
        Readings[0].Append(value, paired ? TaskManagerPerformance.Rate(value) : readout);
        if (paired) Readings[1].Append(second, TaskManagerPerformance.Rate(second));
        if (!_percentage)
            Maximum = Readings.SelectMany(series => series.History).Max() is { } peak ? Math.Max(1024, peak) : 1024;
        Readout = readout;
        Detail = detail ?? (value.HasValue ? "" : UnavailableLabel);
        ReadingsUpdated?.Invoke(this, EventArgs.Empty);
    }
}
