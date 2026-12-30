using DeskMole.Core.Features.Common.Models;

namespace DeskMole.Core.Features.Common.Interfaces;

/// <summary>Runs daily automatic update checks after the application becomes ready.</summary>
public interface IBackgroundUpdateCheckService
{
    /// <summary>Reports each successful application version lookup while the loop runs.</summary>
    Task RunAsync(Action<VersionInfo> reportVersion, CancellationToken cancellationToken);
}
