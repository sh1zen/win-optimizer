using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Samsung;

internal static class SamsungBatterySupport
{
    internal static BatteryManufacturerRule Support { get; } = new(null, name => name.Contains("SAMSUNG"), new(
        "Samsung Settings / Book Settings", new("https://www.samsung.com/us/support/downloads/"),
        new("https://www.samsung.com/us/support/troubleshoot/TSG10001493/"), BatterySupportSetupKind.OemUtility));
}
