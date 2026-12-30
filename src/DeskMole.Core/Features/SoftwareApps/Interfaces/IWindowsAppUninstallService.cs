using DeskMole.Core.Features.Common.Models;
using DeskMole.Core.Features.SoftwareApps.Models;

namespace DeskMole.Core.Features.SoftwareApps.Interfaces;

public interface IWindowsAppUninstallService
{
    /// <summary>Reports each selected application's native success, failure or scheduled removal.</summary>
    Task<OperationResult<IReadOnlyList<UninstallNativeOutcome>>> UninstallAppsWithOutcomesAsync(List<ItemDefinition> apps, bool saveRemovalScripts = true);
}
