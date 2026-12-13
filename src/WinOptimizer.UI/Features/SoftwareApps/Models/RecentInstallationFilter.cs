namespace WinOptimizer.UI.Features.SoftwareApps.Models;

/// <summary>Matches known installation dates in a rolling window.</summary>
internal sealed class RecentInstallationFilter(TimeProvider clock)
{
    internal const int Days = 20;

    internal bool Includes(DateTimeOffset? installationDate)
    {
        if (installationDate is not { } installed) return false;
        var now = clock.GetUtcNow();
        return installed <= now && installed >= now.AddDays(-Days);
    }
}
