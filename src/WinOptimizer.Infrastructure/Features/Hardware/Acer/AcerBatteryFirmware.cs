using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Acer;

/// <summary>Uses Acer's advertised battery health mode through its existing firmware WMI endpoint.</summary>
internal sealed class AcerBatteryFirmware(IBatteryWmi wmi) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Acer, name => name.Contains("ACER"), new(
        "AcerSense / Acer Care Center / PredatorSense", new("https://www.acer.com/us-en/support/drivers-and-manuals"),
        new("https://community.acer.com/en/kb/articles/19027-battery-charge-limit-function-on-acer-notebooks"), BatterySupportSetupKind.DriverAndUtility));

    internal const string Scope = @"root\wmi";
    private const string ClassName = "BatteryControl";
    private const string Provider = "Acer Battery Health Mode";

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Acer;

    /// <summary>Offers the fixed 80%/100% modes only after reading the health-mode capability bit.</summary>
    public FirmwareChargeState Read()
    {
        var instance = FindInstance();
        if (instance == null) return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
        var output = wmi.Invoke(Scope, ClassName, "GetBatteryHealthControlStatus", new Dictionary<string, object>
        {
            ["uBatteryNo"] = (byte)1, ["uFunctionQuery"] = (byte)1, ["uReserved"] = new byte[2]
        }, null, instance);
        if (output.GetValueOrDefault("uFunctionList") is not byte functions)
            throw new UtilityOperationException("Acer returned no battery health-mode capabilities. Check the OEM firmware and driver.");
        if ((functions & 1) == 0) return new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);
        if (output.GetValueOrDefault("uFunctionStatus") is not byte[] { Length: 5 } status)
            throw new UtilityOperationException("Acer returned an invalid battery health-mode status. Check the OEM firmware and driver.");
        return new(Provider, [80, 100], status[0] != 0 ? 80 : 100);
    }

    /// <summary>Changes health mode alone; the service confirms the resulting setting through a fresh read.</summary>
    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        var enabled = percentage switch
        {
            80 => (byte)1,
            100 => (byte)0,
            _ => throw new ArgumentOutOfRangeException(nameof(percentage))
        };
        var instance = FindInstance() ?? throw new UtilityOperationException("The Acer battery control endpoint is unavailable.");
        wmi.Invoke(Scope, ClassName, "SetBatteryHealthControl", new Dictionary<string, object>
        {
            ["uBatteryNo"] = (byte)1, ["uFunctionMask"] = (byte)1,
            ["uFunctionStatus"] = enabled, ["uReservedIn"] = new byte[5]
        }, "uReturn", instance);
    }

    /// <summary>Prefers the active APGe endpoint used by Predator firmware and rejects ambiguous controls.</summary>
    private string? FindInstance()
    {
        var active = wmi.Query(Scope, "SELECT * FROM " + ClassName + " WHERE Active=TRUE")
            .Where(item => item.GetValueOrDefault("Active") is true).ToArray();
        var preferred = active.Where(item => item.GetValueOrDefault("InstanceName") is string name &&
            name.Contains("APGe", StringComparison.OrdinalIgnoreCase)).ToArray();
        var candidates = preferred.Length > 0 ? preferred : active;
        if (candidates.Length > 1)
            throw new UtilityOperationException("Multiple Acer battery control endpoints are active; a unique endpoint could not be selected.");
        if (candidates.Length == 0) return null;
        return candidates[0].GetValueOrDefault("InstanceName") is string { Length: > 0 } instance ? instance :
            throw new UtilityOperationException("The Acer battery control endpoint has no instance name.");
    }
}
