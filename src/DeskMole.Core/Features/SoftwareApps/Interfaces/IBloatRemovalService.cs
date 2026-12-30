using DeskMole.Core.Features.Common.Models;
using DeskMole.Core.Features.SoftwareApps.Models;

namespace DeskMole.Core.Features.SoftwareApps.Interfaces;

public interface IBloatRemovalService
{
    Task<IReadOnlyList<UninstallNativeOutcome>> ExecuteBloatRemovalAsync(IReadOnlyList<ItemDefinition> apps,
        bool saveRemovalScript, IProgress<TaskProgressDetail>? progress = null, CancellationToken ct = default);
}
