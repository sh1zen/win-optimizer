using System.Globalization;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Dynabook;

/// <summary>Enables the documented 80% Eco Charge Mode through the Dynabook BIOS WMI interface.</summary>
internal sealed class DynabookBatteryFirmware(IBatteryWmi wmi) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Dynabook, name => name.Contains("DYNABOOK") || name.Contains("TOSHIBA"), new(
        "Dynabook Settings / Toshiba eco Utility", new("https://support.dynabook.com/"),
        new("https://support.dynabook.com/support/viewContentDetail?contentId=4009346"), BatterySupportSetupKind.OemUtility));

    private const string Scope = @"root\wmi";
    private const string Provider = "Dynabook Eco Charge Mode";
    private const string SettingName = "ecoChargeMode";
    private const string Enable = "Enable";
    private const string Disable = "Disable";
    private const string BiosClass = "BiosSetting";
    private const string BiosInstance = @"ACPI\PNP0C14\0_0";
    private const int EcoLimit = 80;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Dynabook;

    public FirmwareChargeState Read()
    {
        var (issue, enabled) = Discover();
        return new(Provider, issue == BatteryControlIssue.None ? [EcoLimit] : [], enabled ? EcoLimit : null, issue);
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage != EcoLimit) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var (issue, enabled) = Discover();
        if (issue != BatteryControlIssue.None)
            throw new UtilityOperationException("Dynabook Eco Charge Mode is no longer writable. Check the battery setting and supervisor permissions in BIOS.");
        if (enabled) return;

        var result = wmi.InvokeWithStringArgument(Scope, BiosClass, "SetBiosSetting", $"{SettingName},{Enable};", BiosInstance);
        var outputs = result.Where(value => !value.Key.Equals("ReturnValue", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (result.TryGetValue("ReturnValue", out var returnValue)) CheckStatus(returnValue);
        if (outputs is [var status]) CheckStatus(status.Value);
        if (outputs.Length > 1 || (outputs.Length == 0 && !result.ContainsKey("ReturnValue")))
            throw new UtilityOperationException("Dynabook BIOS returned an invalid charge-limit result. Reopen Battery charge limit to check the current setting.");
    }

    private (BatteryControlIssue Issue, bool Enabled) Discover()
    {
        var settings = wmi.Query(Scope, "SELECT * FROM QueryBiosSettings");
        if (settings.Count == 0) return (BatteryControlIssue.InterfaceUnavailable, false);

        var setting = FindSetting(settings, "CurrentSetting");
        if (setting == null) return (BatteryControlIssue.FirmwareUnsupported, false);
        var possible = FindSetting(wmi.Query(Scope, "SELECT * FROM QueryBiosSettingsParameter"), "ItemInformation");
        if (possible is not ([_, Disable, Enable] or [_, Enable, Disable]))
            return (BatteryControlIssue.FirmwareUnsupported, false);
        if (setting is not [_, "RW" or "RO", Enable or Disable or "Enabled" or "Disabled"])
            throw new UtilityOperationException("Dynabook BIOS returned an unrecognized Eco Charge Mode value.");

        var enabled = setting[2] is Enable or "Enabled";
        if (setting[1] == "RO") return (BatteryControlIssue.FirmwareLocked, enabled);

        var endpoints = wmi.Query(Scope, "SELECT * FROM BiosSetting");
        var matches = endpoints.Count(item => item.GetValueOrDefault("InstanceName") is string name &&
            name.Equals(BiosInstance, StringComparison.OrdinalIgnoreCase));
        return matches switch
        {
            1 => (BatteryControlIssue.None, enabled),
            0 => (BatteryControlIssue.InterfaceUnavailable, enabled),
            _ => throw new UtilityOperationException("A unique Dynabook BIOS setting endpoint could not be selected.")
        };
    }

    private static string[]? FindSetting(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string propertyName)
    {
        var matches = rows.Select(row => row.GetValueOrDefault(propertyName) as string)
            .Where(value => value != null && value.StartsWith(SettingName + ",", StringComparison.Ordinal))
            .Select(value => value!.TrimEnd('\0', ';').Split(',', StringSplitOptions.TrimEntries)).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new UtilityOperationException("Dynabook BIOS returned more than one Eco Charge Mode setting.")
        };
    }

    private static void CheckStatus(object? status)
    {
        uint? code = status switch
        {
            uint value => value,
            int value => unchecked((uint)value),
            string value when uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            string value when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => unchecked((uint)number),
            _ => null
        };
        if (code == null)
            throw new UtilityOperationException("Dynabook BIOS returned no usable charge-limit status.");
        if (code != 0)
            throw new UtilityOperationException($"Dynabook BIOS rejected Eco Charge Mode ({code:X8}). Check the BIOS settings and supervisor permissions.");
    }
}
