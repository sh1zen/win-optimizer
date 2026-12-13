using CommunityToolkit.Mvvm.ComponentModel;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.UI.Features.Extensions.ViewModels;

namespace WinOptimizer.UI.Features.Dashboard;

/// <summary>Shows the hottest reported sensor and charts that maximum over the active visit.</summary>
public sealed class DashboardTemperature(ILocalizationService localization) : ObservableObject, IMonitorChartData
{
    private SystemMonitorSensor? _hottest;

    public IReadOnlyList<MonitorMetricSeries> Readings { get; private set; } = [new("°C", "°C", 0, 0)];
    public string Label => localization.GetString("SysMonitor_Temperatures");
    public string UnavailableLabel => localization.GetString("SysMonitor_Unavailable");
    public string HistoryLabel => localization.GetString("SysMonitor_History");
    public string MinimumLabel => Format(Minimum);
    public string MaximumLabel => Format(Maximum);
    public double Minimum { get; private set; }
    public double Maximum { get; private set; } = 100;
    public bool IsEmpty => !Readings[0].History.Any(sample => sample.HasValue);
    public string Readout => Readings[0].Value;
    public string SensorLabel => _hottest?.Name ?? UnavailableLabel;
    public event EventHandler? ReadingsUpdated;

    internal void Reset()
    {
        Readings = [new("°C", "°C", 0, 0)];
        _hottest = null;
        Minimum = 0;
        Maximum = 100;
        RefreshText();
    }

    internal void Publish(IReadOnlyList<SystemMonitorSensor> sensors)
    {
        _hottest = sensors.Where(sensor => double.IsFinite(sensor.Value)).MaxBy(sensor => sensor.Value);
        var series = Readings[0];
        series.Append(_hottest?.Value, _hottest is { } sensor ? Format(sensor.Value) : "—");
        Minimum = 0;
        Maximum = 100;
        foreach (var sample in series.History)
        {
            if (sample is not double value) continue;
            Minimum = Math.Min(Minimum, value);
            Maximum = Math.Max(Maximum, value);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Readout));
        OnPropertyChanged(nameof(SensorLabel));
        ReadingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    internal void RefreshText()
    {
        OnPropertyChanged(string.Empty);
        ReadingsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private static string Format(double value) => $"{value:0} °C";
}
