using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Hp;

/// <summary>Enables HP's fixed 80% Battery Health Manager mode only when explicitly advertised.</summary>
internal sealed class HpBatteryFirmware(IBatteryWmi wmi) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Hp, name => name == "HP" || name.Contains("HEWLETT"), new(
        "HP Battery Health Manager", new("https://support.hp.com/us-en/drivers"),
        new("https://support.hp.com/us-en/document/c06465959"), BatterySupportSetupKind.Firmware),
        DirectMatch: name => name.Equals("HP", StringComparison.OrdinalIgnoreCase) || name.Contains("Hewlett", StringComparison.OrdinalIgnoreCase));

    internal const string Scope = @"root\HP\InstrumentedBIOS";
    private const string Name = "Battery Health Manager";
    private static readonly string[] LimitedModes = ["Maximize my battery health", "Maximize Battery Health", "Maximize Battery Health Management"];
    private static readonly string[] FullModes = ["Maximize my battery duration", "Minimize Battery Health Management"];
    public BatteryManufacturer Manufacturer => BatteryManufacturer.Hp;
    private IReadOnlyDictionary<string, object?>? Setting() => wmi.Query(Scope,
        "SELECT * FROM HP_BIOSEnumeration WHERE Name='Battery Health Manager'").SingleOrDefault();

    public FirmwareChargeState Read()
    {
        var setting = Setting();
        if (setting == null) return new("HP Battery Health Manager", [], null, BatteryControlIssue.FirmwareUnsupported);
        if (!setting.TryGetValue("IsReadOnly", out var readOnly) || readOnly == null || Convert.ToBoolean(readOnly))
            return new("HP Battery Health Manager", [], null, BatteryControlIssue.FirmwareLocked);
        var values = setting.GetValueOrDefault("PossibleValues") as string[] ?? [];
        var limits = new List<int>();
        if (FindMode(values, LimitedModes) != null) limits.Add(80);
        if (FindMode(values, FullModes) != null) limits.Add(100);
        var current = setting.GetValueOrDefault("CurrentValue") as string;
        return new("HP Battery Health Manager", limits, LimitedModes.Contains(current, StringComparer.OrdinalIgnoreCase) ? 80 :
            FullModes.Contains(current, StringComparer.OrdinalIgnoreCase) ? 100 : null);
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        var modes = percentage switch { 80 => LimitedModes, 100 => FullModes, _ => throw new ArgumentOutOfRangeException(nameof(percentage)) };
        var values = Setting()?.GetValueOrDefault("PossibleValues") as string[] ?? [];
        var advertised = FindMode(values, modes)
            ?? throw new UtilityOperationException("The requested HP charging mode is unavailable.");
        wmi.Invoke(Scope, "HP_BIOSSettingInterface", "SetBIOSSetting", new Dictionary<string, object>
            { ["Name"] = Name, ["Value"] = advertised, ["Password"] = "<utf-16/>" }, "Return");
    }

    private static string? FindMode(string[] advertised, string[] knownModes) =>
        Array.Find(advertised, value => knownModes.Contains(value, StringComparer.OrdinalIgnoreCase));
}
