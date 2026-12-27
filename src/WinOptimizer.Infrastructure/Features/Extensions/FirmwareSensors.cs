using System.Management;
using System.Runtime.InteropServices;
using WinOptimizer.Core.Features.Extensions;

namespace WinOptimizer.Infrastructure.Features.Extensions;

/// <summary>Decodes native firmware readings without changing fan modes or temperature limits.</summary>
internal static class FirmwareSensors
{
    // Acer Predator V4 GetGamingSysInfo: command 0 advertises sensor IDs, command 1 reads one ID.
    internal static void ReadAcer(Func<uint, ulong?> query, List<SystemMonitorSensor> temperatures,
        List<SystemMonitorSensor> fans, List<string> notices, CancellationToken token,
        bool needCpu = true, bool needFans = true)
    {
        token.ThrowIfCancellationRequested();
        if (query(0) is not ulong capabilities || (capabilities & 255) != 0)
        {
            notices.Add("Acer: sensor capabilities unavailable.");
            return;
        }

        var mask = (capabilities >> 24) & 0xffff;
        if (needCpu) Read(1, "CPU · Acer", temperatures, 150);
        if (needFans)
        {
            Read(2, "CPU Fan · Acer", fans, 65534);
            Read(6, "GPU Fan · Acer", fans, 65534);
        }

        void Read(int id, string name, List<SystemMonitorSensor> target, int maximum)
        {
            if ((mask & (1UL << (id - 1))) == 0) return;
            token.ThrowIfCancellationRequested();
            try
            {
                if (query((uint)(id << 8 | 1)) is ulong response && (response & 255) == 0)
                {
                    var value = (int)((response >> 8) & 0xffff);
                    if (value <= maximum)
                    {
                        target.Add(new(name, value));
                        return;
                    }
                }
                notices.Add($"{name}: invalid firmware reading.");
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            { notices.Add($"{name}: {ex.Message}"); }
        }
    }

    /// <summary>HP BIOS numeric sensors report a base unit and a signed decimal exponent.</summary>
    internal static void AddHp(string name, uint type, uint units, int scale, uint reading,
        List<SystemMonitorSensor> temperatures, List<SystemMonitorSensor> fans)
    {
        if (string.IsNullOrWhiteSpace(name) || scale is < -9 or > 9 || reading == uint.MaxValue) return;
        var value = reading * Math.Pow(10, scale);
        if (type == 2 && units == 2 && value is >= 0 and <= 150)
        {
            if (name.Contains("Processor", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) name = "CPU · " + name;
            temperatures.Add(new($"{name} · HP", value));
        }
        else if (type is 5 or 12 && units == 19 && value is >= 0 and <= 100000)
            fans.Add(new($"{name} · HP", value));
    }
}
