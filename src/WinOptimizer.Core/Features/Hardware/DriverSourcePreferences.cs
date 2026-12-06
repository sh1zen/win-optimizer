namespace WinOptimizer.Core.Features.Drivers.Models;

[Flags]
public enum DriverSources
{
    WindowsUpdate = 1, MicrosoftCatalog = 2, Nvidia = 4, Amd = 8, Intel = 16, Realtek = 32,
    Asus = 64, Msi = 128, Gigabyte = 256, AsRock = 512, Dell = 1024, Hp = 2048, Lenovo = 4096,
    Acer = 8192,
    All = WindowsUpdate | MicrosoftCatalog | Nvidia | Amd | Intel | Realtek | Asus | Msi | Gigabyte | AsRock | Dell | Hp | Lenovo | Acer
}

[Flags]
public enum NvidiaChannels { GameReady = 1, Studio = 2, Both = 3 }

/// <summary>Persisted driver scan policy; only a positively verified WHQL package passes the default filter.</summary>
public sealed record DriverScanOptions
{
    private const DriverSources PreviousAllSources = (DriverSources)8191;

    public bool OnlyWhqlUpdates { get; init; } = true;
    public DriverSources Sources { get; init; } = DriverSources.All;
    public bool? UseAutomaticSources { get; init; }
    public NvidiaChannels NvidiaChannels { get; init; } = NvidiaChannels.Both;
    public int AutomaticVerificationLimit { get; init; } = 4;

    /// <summary>Old settings saved the default as a mask with every source enabled.</summary>
    public bool DetectSourcesAutomatically() => UseAutomaticSources ?? (Sources is DriverSources.All or PreviousAllSources);
}
