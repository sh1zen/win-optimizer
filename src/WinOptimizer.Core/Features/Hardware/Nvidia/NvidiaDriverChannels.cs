using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Hardware.Drivers;

namespace WinOptimizer.Core.Features.Hardware.Nvidia;

internal static class NvidiaDriverChannels
{
    private static readonly DriverChannelDefinition GameReady = Define("Game Ready", NvidiaChannels.GameReady);
    private static readonly DriverChannelDefinition Studio = Define("Studio", NvidiaChannels.Studio);

    internal static IReadOnlyList<DriverChannelDefinition> All { get; } = Array.AsReadOnly([GameReady, Studio]);

    internal static string GetName(NvidiaChannels channel) => channel switch
    {
        NvidiaChannels.GameReady => GameReady.Name,
        NvidiaChannels.Studio => Studio.Name,
        _ => throw new ArgumentOutOfRangeException(nameof(channel))
    };

    private static DriverChannelDefinition Define(string name, NvidiaChannels channel) => new(DriverSources.Nvidia, name,
        options => options.NvidiaChannels.HasFlag(channel),
        (options, enabled) => options with { NvidiaChannels = enabled ? options.NvidiaChannels | channel : options.NvidiaChannels & ~channel });
}
