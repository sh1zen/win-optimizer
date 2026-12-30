using DeskMole.Core.Features.Common.Models;
using DeskMole.Core.Features.SoftwareApps.Models;

namespace DeskMole.Core.Features.SoftwareApps.Interfaces;

public interface IExternalAppsService
{
    string DomainName { get; }
    /// <summary>Discovers external apps and captures evidence for the corresponding status check.</summary>
    Task<ExternalAppInventory> ReadInventoryAsync();
    void InvalidateStatusCache();
    event EventHandler? WinGetReady;

    Task<OperationResult<bool>> UninstallAppAsync(ItemDefinition item, IProgress<TaskProgressDetail>? progress = null);
}
