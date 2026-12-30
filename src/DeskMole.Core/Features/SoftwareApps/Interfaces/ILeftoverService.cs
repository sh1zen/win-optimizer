using DeskMole.Core.Features.SoftwareApps.Models;

namespace DeskMole.Core.Features.SoftwareApps.Interfaces;

/// <summary>Discovers stale registrations and unreferenced installer caches, with fresh verification and recoverable cleanup.</summary>
public interface ILeftoverService
{
    Task<LeftoverScan> ScanAsync(CancellationToken ct = default);
    Task<LeftoverCleanupResult> RemoveAsync(IReadOnlyCollection<Guid> selected, CancellationToken ct = default);
}
