using System.Collections.Immutable;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware;

internal sealed record FirmwareChargeState(string Provider, IReadOnlyList<int> Limits, int? ActiveLimit,
    BatteryControlIssue Issue = BatteryControlIssue.None)
{
    public int? ActiveResumeThreshold { get; init; }
    public IReadOnlyDictionary<int, BatteryResumeThresholds> ResumeThresholds { get; init; } =
        ImmutableDictionary<int, BatteryResumeThresholds>.Empty;
}

/// <summary>One manufacturer's charge-control protocol; construction performs no hardware calls.</summary>
internal interface IBatteryFirmwareProvider
{
    BatteryManufacturer Manufacturer { get; }
    FirmwareChargeState Read();
    void SetLimit(int percentage, int? resumeThreshold = null);
}
