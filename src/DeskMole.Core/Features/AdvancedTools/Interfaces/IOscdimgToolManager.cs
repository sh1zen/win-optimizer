using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.AdvancedTools.Interfaces;

public interface IOscdimgToolManager
{
    string GetOscdimgPath();

    Task<bool> IsOscdimgAvailableAsync();

    Task<bool> EnsureOscdimgAvailableAsync(
        IProgress<TaskProgressDetail>? progress = null,
        CancellationToken cancellationToken = default);
}
