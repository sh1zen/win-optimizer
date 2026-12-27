using System.ComponentModel;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using WinOptimizer.Core.Features.Extensions;

namespace WinOptimizer.Infrastructure.Features.Extensions;

/// <summary>Reads native counters and built-in hardware sensors, supplementing missing types from local WMI providers.</summary>
public sealed class WindowsSystemMonitorProbe(HardwareMonitorSensors? sensors, bool useExternalSensors = true) : ISystemMonitorProbe
{
    private readonly SensorQueries _queries = new(provider => new WmiSensorQuery(provider));
    private readonly Func<bool>? _includeSensors;
    private readonly bool _includeNetwork = true;
    private readonly bool _useFanFallback = true;

    internal WindowsSystemMonitorProbe(HardwareMonitorSensors sensors) : this(sensors, useExternalSensors: true)
    {
        _includeNetwork = false;
        _useFanFallback = false;
    }

    internal WindowsSystemMonitorProbe(HardwareMonitorSensors sensors, SensorQueries queries) : this(sensors) =>
        _queries = queries;

    internal WindowsSystemMonitorProbe(HardwareMonitorSensors sensors, Func<bool> includeSensors)
        : this(sensors, useExternalSensors: false) => _includeSensors = includeSensors;

    public SystemMonitorCounters Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> notices = [];
        ulong? idle = null, kernel = null, user = null, totalMemory = null, availableMemory = null;
        if (GetSystemTimes(out var idleCounter, out var kernelCounter, out var userCounter))
        { idle = idleCounter; kernel = kernelCounter; user = userCounter; }
        else notices.Add($"CPU: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory))
        { totalMemory = memory.TotalPhysical; availableMemory = memory.AvailablePhysical; }
        else notices.Add($"RAM: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

        var network = _includeNetwork ? ReadNetwork(cancellationToken, notices) : FrozenDictionary<string, (long, long)>.Empty;

        // Timestamp the fast counters before optional sensor queries, whose latency is unrelated to their rates.
        var timestamp = DateTimeOffset.Now;
        var elapsed = TimeSpan.FromSeconds((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
        var includeSensors = _includeSensors?.Invoke() != false;
        if (!includeSensors) sensors?.Dispose();
        var (temperatures, fans, metrics) = (includeSensors ? sensors?.Read(cancellationToken, notices) : null) ?? ([], [], []);
        if (sensors != null && _includeSensors == null && _includeNetwork)
            metrics = SupplementStorage(metrics, ReadDiskCounters, cancellationToken, notices);
        var needTemperatures = !temperatures.Any(IsCpu);
        var needFans = _useFanFallback && fans.Count == 0;
        if (useExternalSensors && (needTemperatures || needFans))
        {
            var (providerTemperatures, providerFans) = ReadSensors(
                (provider, cpu, rpm) => _queries.Read(provider, cancellationToken, notices, cpu, rpm), cancellationToken, notices,
                needTemperatures, needFans, temperatures);
            if (needTemperatures) temperatures = providerTemperatures;
            if (needFans) fans = providerFans;
        }
        if (useExternalSensors && temperatures.Count == 0) notices.Add("Temperatures: no supported sensor is reporting a value. Check hardware sensor setup in SysMonitor settings.");
        if (useExternalSensors && needFans && fans.Count == 0) notices.Add("Fans: no supported RPM sensor is reporting a value. Firmware may not expose fan speeds; check hardware sensor setup in SysMonitor settings.");
        return new(timestamp, elapsed, idle, kernel, user, totalMemory, availableMemory,
            network, temperatures, fans, notices) { HardwareMetrics = metrics };
    }

    internal readonly record struct DiskCounters(string Name, ulong? BytesPerSecond, ulong? IdlePercent);

    internal static IReadOnlyList<SystemMonitorMetric> SupplementStorage(IReadOnlyList<SystemMonitorMetric> metrics,
        Func<CancellationToken, IEnumerable<DiskCounters>> read, CancellationToken token, List<string> notices)
    {
        var throughput = !metrics.Any(metric => metric.Kind == SystemMonitorMetricKind.StorageThroughput);
        var activity = !metrics.Any(metric => metric.Kind == SystemMonitorMetricKind.StorageActivity);
        if (!throughput && !activity) return metrics;
        List<SystemMonitorMetric> result = [.. metrics];
        try
        {
            token.ThrowIfCancellationRequested();
            foreach (var disk in read(token))
            {
                if (string.IsNullOrWhiteSpace(disk.Name) || disk.Name.Equals("_Total", StringComparison.OrdinalIgnoreCase)) continue;
                if (throughput && disk.BytesPerSecond is ulong bytes && bytes < long.MaxValue)
                    result.Add(new(SystemMonitorMetricKind.StorageThroughput, $"I/O · {disk.Name}", bytes));
                if (activity && disk.IdlePercent is <= 100 and ulong idle)
                    result.Add(new(SystemMonitorMetricKind.StorageActivity, $"Activity · {disk.Name}", 100 - idle));
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        { notices.Add($"Disk counters: {ex.Message}"); }
        return result;
    }

    private static IEnumerable<DiskCounters> ReadDiskCounters(CancellationToken token)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT Name, DiskBytesPersec, PercentIdleTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk"),
            new System.Management.EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(2) });
        using var disks = searcher.Get();
        foreach (ManagementObject disk in disks)
        {
            using (disk)
            {
                token.ThrowIfCancellationRequested();
                if (disk["Name"] is string name)
                    yield return new(name, disk["DiskBytesPersec"] as ulong?, disk["PercentIdleTime"] as ulong?);
            }
        }
    }

    /// <summary>Reads active adapters for consumers that display transfer rates.</summary>
    private static IReadOnlyDictionary<string, (long Received, long Sent)> ReadNetwork(CancellationToken token, List<string> notices)
    {
        Dictionary<string, (long Received, long Sent)> network = [];
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                token.ThrowIfCancellationRequested();
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var statistics = adapter.GetIPStatistics();
                    network[adapter.Id] = (statistics.BytesReceived, statistics.BytesSent);
                }
                catch (NetworkInformationException ex) { notices.Add($"{adapter.Name}: {ex.Message}"); }
            }
        }
        catch (NetworkInformationException ex) { notices.Add($"Network: {ex.Message}"); }
        return network;
    }

    private static bool IsCpu(SystemMonitorSensor sensor) => sensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase);

    /// <summary>Uses an already-running hardware WMI provider; missing providers leave sensors unavailable.</summary>
    internal static (IReadOnlyList<SystemMonitorSensor> Temperatures, IReadOnlyList<SystemMonitorSensor> Fans) ReadSensors(
        Func<string, bool, bool, (IReadOnlyList<SystemMonitorSensor> Temperatures, IReadOnlyList<SystemMonitorSensor> Fans)> readProvider,
        CancellationToken cancellationToken, List<string> notices, bool needTemperatures = true, bool needFans = true,
        IReadOnlyList<SystemMonitorSensor>? existing = null)
    {
        IReadOnlyList<SystemMonitorSensor> temperatures = existing ?? [], fans = [];
        foreach (var provider in new[] { "LibreHardwareMonitor", "OpenHardwareMonitor", "Acer", "HP" })
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (providerTemperatures, providerFans) = readProvider(provider, needTemperatures, needFans && fans.Count == 0);
                if (needTemperatures)
                {
                    if (temperatures.Count == 0) temperatures = providerTemperatures;
                    else if (providerTemperatures.Any(IsCpu))
                        temperatures = [.. temperatures, .. providerTemperatures.Where(IsCpu)];
                    needTemperatures = !temperatures.Any(IsCpu);
                }
                if (needFans && fans.Count == 0) fans = providerFans;
                if (!needTemperatures && (!needFans || fans.Count > 0)) break;
            }
            catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
            { /* An optional provider is absent; try the other supported local provider. */ }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            { notices.Add($"{provider}: {ex.Message}"); }
        }
        return (temperatures, fans);
    }

    internal interface ISensorQuery : IDisposable
    {
        (IReadOnlyList<SystemMonitorSensor> Temperatures, IReadOnlyList<SystemMonitorSensor> Fans) Read(
            CancellationToken token, List<string> notices, bool needCpu, bool needFans);
    }

    /// <summary>Retains working WMI connections while reading fresh values and reconnecting if a connection goes stale.</summary>
    internal sealed class SensorQueries(Func<string, ISensorQuery> open) : IDisposable
    {
        private readonly Dictionary<string, ISensorQuery> _working = new();
        private readonly HashSet<string> _absentFirmware = [];

        public (IReadOnlyList<SystemMonitorSensor> Temperatures, IReadOnlyList<SystemMonitorSensor> Fans) Read(
            string provider, CancellationToken token, List<string> notices, bool needCpu = true, bool needFans = true)
        {
            lock (_working)
            {
                token.ThrowIfCancellationRequested();
                if (_absentFirmware.Contains(provider)) return ([], []);
                if (_working.TryGetValue(provider, out var existing))
                {
                    var firstNotice = notices.Count;
                    try { return existing.Read(token, notices, needCpu, needFans); }
                    catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
                    {
                        _working.Remove(provider);
                        existing.Dispose();
                        notices.RemoveRange(firstNotice, notices.Count - firstNotice);
                    }
                }

                token.ThrowIfCancellationRequested();
                var query = open(provider);
                try
                {
                    var result = query.Read(token, notices, needCpu, needFans);
                    _working.Add(provider, query);
                    return result;
                }
                catch (ManagementException ex) when (provider is "Acer" or "HP" &&
                    ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
                {
                    query.Dispose();
                    _absentFirmware.Add(provider);
                    return ([], []);
                }
                catch
                {
                    query.Dispose();
                    throw;
                }
            }
        }

        public void Dispose()
        {
            lock (_working)
            {
                foreach (var query in _working.Values) query.Dispose();
                _working.Clear();
                _absentFirmware.Clear();
            }
        }
    }

    /// <summary>Runs fresh bounded queries over one provider connection and releases each result set.</summary>
    private sealed class WmiSensorQuery(string provider) : ISensorQuery
    {
        private readonly ManagementObjectSearcher _searcher = new(new ManagementScope(provider switch
            {
                "Acer" => @"root\wmi",
                "HP" => @"root\HP\InstrumentedBIOS",
                _ => $@"root\{provider}"
            }),
            new ObjectQuery(provider switch
            {
                "Acer" => "SELECT * FROM AcerGamingFunction WHERE Active=TRUE",
                "HP" => "SELECT Name, SensorType, BaseUnits, UnitModifier, CurrentReading, OperationalStatus FROM HPBIOS_BIOSNumericSensor",
                _ => "SELECT Name, SensorType, Value FROM Sensor WHERE SensorType='Temperature' OR SensorType='Fan'"
            }),
            new System.Management.EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(2) });

        public (IReadOnlyList<SystemMonitorSensor> Temperatures, IReadOnlyList<SystemMonitorSensor> Fans) Read(
            CancellationToken cancellationToken, List<string> notices, bool needCpu, bool needFans)
        {
            using var entries = _searcher.Get();
            List<SystemMonitorSensor> temperatures = [], fans = [];
            foreach (ManagementObject entry in entries)
            {
                using (entry)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (provider == "Acer")
                    {
                        FirmwareSensors.ReadAcer(command =>
                        {
                            using var input = entry.GetMethodParameters("GetGamingSysInfo");
                            input["gmInput"] = command;
                            using var output = entry.InvokeMethod("GetGamingSysInfo", input,
                                new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                            return output?["gmOutput"] as ulong?;
                        }, temperatures, fans, notices, cancellationToken, needCpu, needFans);
                        break;
                    }
                    if (provider == "HP")
                    {
                        if (entry["Name"] is string label && entry["SensorType"] is uint type &&
                            entry["BaseUnits"] is uint units && entry["UnitModifier"] is int scale &&
                            entry["CurrentReading"] is uint reading && entry["OperationalStatus"] is 2u or 3u or 4u)
                            FirmwareSensors.AddHp(label, type, units, scale, reading, temperatures, fans);
                        continue;
                    }
                    if (entry["Value"] is not { } raw || entry["Name"] is not string name) continue;
                    if (!double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                    { notices.Add($"{provider}: {name}: invalid sensor value."); continue; }
                    if (entry["SensorType"] is "Temperature" && value is >= -50 and <= 200)
                        temperatures.Add(new(name, value));
                    else if (entry["SensorType"] is "Fan" && value is >= 0 and <= 100000)
                        fans.Add(new(name, value));
                }
            }
            return (temperatures, fans);
        }

        public void Dispose() => _searcher.Dispose();
    }

    /// <summary>Releases the built-in hardware session after the current sample finishes.</summary>
    public void Close()
    {
        _queries.Dispose();
        sensors?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
