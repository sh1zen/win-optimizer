using System.Text;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Msi;

internal sealed class MsiBatteryFirmware(IBatteryWmi wmi) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Msi, name => name == "MSI" || name.Contains("MICRO-STAR"), new(
        "MSI Center / MSI Center M / Dragon Center", new("https://www.msi.com/support/download"),
        new("https://us.msi.com/support/technical_details/NB_Laptop_Battery"), BatterySupportSetupKind.OemUtility));

    private const string Scope = @"root\wmi";
    private const string ClassName = "MSI_ACPI";
    private const string Provider = "MSI Battery Master";
    private const byte ChargeRegister = 0xd7;
    private const byte LimitFlag = 0x80;
    private const int PackageSize = 32;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Msi;

    public FirmwareChargeState Read()
    {
        var board = GetBoard();
        if (board == null) return new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);

        var instances = wmi.Query(Scope, "SELECT * FROM MSI_ACPI");
        if (instances.Count == 0) return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
        var instance = GetInstance(instances);
        if (!SupportsFirmware(board, instance)) return new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);

        var (_, limit) = ReadChargeSetting(board, instance);
        return new(Provider, [60, 80, 100], limit);
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage is not (60 or 80 or 100)) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var board = GetBoard() ?? throw new UtilityOperationException("This MSI board has no supported charging interface.");
        var instance = GetInstance(wmi.Query(Scope, "SELECT * FROM MSI_ACPI"));
        if (!SupportsFirmware(board, instance))
            throw new UtilityOperationException("This MSI firmware version has no supported charging interface.");

        var (current, limit) = ReadChargeSetting(board, instance);
        if (limit == percentage) return;
        var encoded = (byte)(LimitFlag | percentage);
        if (board == "MS-1T91")
        {
            // Set_AP also carries non-battery settings. Preserve the bytes from the current reply.
            current[0] = 0;
            current[5] = encoded;
            Invoke("Set_AP", instance, current);
        }
        else
        {
            var request = new byte[PackageSize];
            request[0] = ChargeRegister;
            request[1] = encoded;
            Invoke("Set_Data", instance, request);
        }
    }

    private string? GetBoard()
    {
        var boards = wmi.Query(@"root\cimv2", "SELECT Product FROM Win32_BaseBoard");
        if (boards.Count != 1) return null;
        var product = (boards[0].GetValueOrDefault("Product") as string)?.Trim().ToUpperInvariant();
        return product is "MS-1T91" or "MS-17S1" ? product : null;
    }

    private static string GetInstance(IReadOnlyList<IReadOnlyDictionary<string, object?>> instances)
    {
        if (instances.Count == 1 && instances[0].GetValueOrDefault("InstanceName") is string { Length: > 0 } name)
            return name;
        throw new UtilityOperationException("A unique MSI battery firmware endpoint could not be selected.");
    }

    private bool SupportsFirmware(string board, string instance)
    {
        if (board == "MS-1T91") return true;

        var data = ReadPackage("Get_EC", instance, null);
        const string supportedVersion = "17S1IMS1.114";
        // The EC puts its version at byte 2. Later bytes can contain build information.
        var version = Encoding.ASCII.GetString(data, 2, supportedVersion.Length);
        return version.Equals(supportedVersion, StringComparison.OrdinalIgnoreCase);
    }

    private (byte[] Package, int Limit) ReadChargeSetting(string board, string instance)
    {
        var request = new byte[PackageSize];
        var claw = board == "MS-1T91";
        if (!claw) request[0] = ChargeRegister;
        var package = ReadPackage(claw ? "Get_AP" : "Get_Data", instance, request);
        var encoded = package[claw ? 5 : 1];
        var limit = encoded & ~LimitFlag;
        if (package[0] != 1 || (encoded & LimitFlag) == 0 || limit is < 10 or > 100 ||
            (claw && ((package[3] & 0xf0) != 0xc0 || package[4] != 0x80)))
            throw new UtilityOperationException("MSI returned an unrecognized battery limit. Check MSI Center and the system firmware.");
        return (package, limit);
    }

    private byte[] ReadPackage(string method, string instance, byte[]? request)
    {
        var result = Invoke(method, instance, request);
        if (result.GetValueOrDefault("Data") is not IReadOnlyDictionary<string, object?> data ||
            data.GetValueOrDefault("Bytes") is not byte[] { Length: PackageSize } bytes)
            throw new UtilityOperationException("MSI returned an invalid battery firmware response. Check the system firmware.");
        return bytes;
    }

    private IReadOnlyDictionary<string, object?> Invoke(string method, string instance, byte[]? request) =>
        wmi.Invoke(Scope, ClassName, method, request == null ? new Dictionary<string, object>() :
            new Dictionary<string, object> { ["Data"] = new BatteryWmiBytePackage("Package_32", "Bytes", request) }, null, instance);
}
