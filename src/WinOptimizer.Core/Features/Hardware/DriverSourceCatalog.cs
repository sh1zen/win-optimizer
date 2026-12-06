using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Hardware.Nvidia;

namespace WinOptimizer.Core.Features.Hardware.Drivers;

/// <summary>Defines common metadata and scan preferences for registered driver sources.</summary>
public static class DriverSourceCatalog
{
    private static readonly Dictionary<DriverSources, SourceDefinition> Definitions = new()
    {
        [DriverSources.WindowsUpdate] = new("Windows Update"),
        [DriverSources.MicrosoftCatalog] = new("Microsoft Update Catalog"),
        [DriverSources.Nvidia] = new("NVIDIA", IsComponentVendor: true, AutomaticBytes: DriverPackageLimits.MaximumBytes),
        [DriverSources.Amd] = new("AMD", IsComponentVendor: true),
        [DriverSources.Intel] = new("Intel", IsComponentVendor: true),
        [DriverSources.Realtek] = new("Realtek", IsComponentVendor: true),
        [DriverSources.Asus] = new("ASUS"),
        [DriverSources.Msi] = new("MSI"),
        [DriverSources.Gigabyte] = new("Gigabyte"),
        [DriverSources.AsRock] = new("ASRock"),
        [DriverSources.Dell] = new("Dell"),
        [DriverSources.Hp] = new("HP"),
        [DriverSources.Lenovo] = new("Lenovo"),
        [DriverSources.Acer] = new("Acer")
    };

    private const long DefaultAutomaticBytes = 256L * 1024 * 1024;

    public static IReadOnlyList<DriverSources> Sources { get; } = Array.AsReadOnly(Definitions.Keys.ToArray());

    public static IReadOnlyList<DriverChannelDefinition> Channels { get; } = NvidiaDriverChannels.All;

    public static string GetName(DriverSources source) => Definitions.GetValueOrDefault(source)?.Name ?? source.ToString();
    public static bool IsComponentVendor(DriverSources source) => Definitions.GetValueOrDefault(source)?.IsComponentVendor == true;
    internal static long GetAutomaticBytes(DriverSources source) => Definitions.GetValueOrDefault(source)?.AutomaticBytes ?? DefaultAutomaticBytes;

    public static string GetNvidiaChannelName(NvidiaChannels channel) => NvidiaDriverChannels.GetName(channel);

    private sealed record SourceDefinition(string Name, bool IsComponentVendor = false, long AutomaticBytes = DefaultAutomaticBytes);
}

/// <summary>Binds a channel toggle to the persisted scan policy.</summary>
public sealed record DriverChannelDefinition(DriverSources Source, string Name, Func<DriverScanOptions, bool> IsEnabled,
    Func<DriverScanOptions, bool, DriverScanOptions> SetEnabled);
