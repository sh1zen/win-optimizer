using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Lg;

/// <summary>Controls the charge threshold exposed by the LG Platform Manager driver.</summary>
internal sealed class LgBatteryFirmware(IBatteryWmi wmi) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Lg, name => name == "LG" || name.StartsWith("LG ELECTRONICS", StringComparison.Ordinal), new(
        "My gram / LG Smart Assistant / LG Control Center", new("https://www.lg.com/us/support/software-firmware-drivers"),
        new("https://www.lg.com/us/support/help-library/lg-laptop-battery-battery-is-charged-only-up-to-80--20154629826640"), BatterySupportSetupKind.OemUtility),
        DirectMatch: name => name.Equals("LG", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LG Electronics", StringComparison.OrdinalIgnoreCase));

    private const string Scope = @"root\wmi";
    private const string ClassName = "Method_ULong2";
    private const string HardwarePrefix = @"ACPI\LGEX0820\";
    private const string Provider = "LG Platform Manager";
    private const uint BatteryLimitOffset = 0x10C;
    private const uint NoFirmwareResponse = 0x80000000;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Lg;

    public FirmwareChargeState Read()
    {
        var instance = FindInstance();
        if (instance == null) return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
        var limit = ReadLimit(instance);
        return limit is { } percentage ? new(Provider, [80, 100], percentage) :
            new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage is not (80 or 100)) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var instance = FindInstance() ?? throw new UtilityOperationException("The LG Platform Manager endpoint is unavailable. Check the installed LG driver.");
        var current = ReadLimit(instance) ?? throw new UtilityOperationException("The LG firmware no longer reports a supported charge threshold.");
        if (current == percentage) return;

        var output = wmi.Invoke(Scope, ClassName, "SetULong", new Dictionary<string, object>
        {
            ["InOffset"] = BatteryLimitOffset, ["InData"] = (uint)percentage, ["Flags"] = 0u
        }, null, instance);
        var status = ReadStatus(output);
        if (status != 0)
            throw new UtilityOperationException($"LG Platform Manager rejected the charge limit (0x{status:X8}). Check the LG driver and firmware.");
    }

    private string? FindInstance()
    {
        var endpoints = wmi.Query(Scope, "SELECT * FROM " + ClassName + " WHERE Active=TRUE")
            .Where(item => item.GetValueOrDefault("Active") is true)
            .Select(item => item.GetValueOrDefault("InstanceName") as string)
            .Where(name => name?.StartsWith(HardwarePrefix, StringComparison.OrdinalIgnoreCase) is true).ToArray();
        return endpoints.Length switch
        {
            0 => null,
            1 => endpoints[0],
            _ => throw new UtilityOperationException("Multiple LG Platform Manager endpoints are active. A unique endpoint could not be selected.")
        };
    }

    private int? ReadLimit(string instance)
    {
        var output = wmi.Invoke(Scope, ClassName, "GetULong", new Dictionary<string, object>
        {
            ["InOffset"] = BatteryLimitOffset
        }, null, instance);
        var status = ReadStatus(output);
        if (status == NoFirmwareResponse) return null;
        if (status != 0)
            throw new UtilityOperationException($"LG Platform Manager could not read the charge limit (0x{status:X8}). Check the LG driver and firmware.");
        if (output.GetValueOrDefault("OutData") is not uint value)
            throw new UtilityOperationException("LG Platform Manager returned an invalid charge limit. Check the LG driver and firmware.");

        // The WMBB charge-limit command returns the percentage in the low byte.
        var percentage = (int)(value & 0xFF);
        return percentage is 80 or 100 ? percentage : null;
    }

    private static uint ReadStatus(IReadOnlyDictionary<string, object?> output) =>
        output.GetValueOrDefault("OutStatus") is uint status ? status :
            throw new UtilityOperationException("LG Platform Manager returned no usable charge-limit status. Check the LG driver and firmware.");
}
