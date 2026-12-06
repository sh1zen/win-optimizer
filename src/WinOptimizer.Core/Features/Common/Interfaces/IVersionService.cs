using System;
using System.Threading;
using System.Threading.Tasks;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Common.Interfaces;

public interface IVersionService
{
    /// <summary>
    /// Gets the current application version
    /// </summary>
    VersionInfo GetCurrentVersion();

    /// <summary>
    /// Checks if an update is available
    /// </summary>
    /// <returns>The release metadata, including whether an update is available.</returns>
    /// <remarks>Lookup failures propagate so callers can distinguish an unavailable check from an up-to-date installation.</remarks>
    Task<VersionInfo> CheckForUpdateAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads and verifies the latest published installer for the relaunch action.
    /// </summary>
    /// <param name="cancellationToken">Cancels installer acquisition.</param>
    /// <param name="progress">Receives whole transfer percentages when the response gives a positive content length.</param>
    Task DownloadAndInstallUpdateAsync(CancellationToken cancellationToken = default, IProgress<int>? progress = null);

    /// <summary>
    /// Launches the downloaded installer and schedules the app to relaunch after installation.
    /// The caller should exit the application immediately after calling this.
    /// </summary>
    void LaunchInstallerAndRestart();
}
