using Windows.Foundation;

namespace WinOptimizer.Core.Features.SoftwareApps.Interfaces;

/// <summary>Resolves AppX package identities and artwork.</summary>
public interface IAppxIconSource
{
    /// <summary>
    /// Maps package names to full names without regard to case. Reads the current user,
    /// all users and provisioned packages in order until all requested names are found.
    /// The returned snapshot can include other packages from the same scopes.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> GetInstalledPackageMapAsync(IReadOnlySet<string> requested,
        CancellationToken ct = default);

    /// <summary>
    /// Returns a stream containing the package's primary app logo PNG at the requested size,
    /// or null if the package is not found, has no app list entry, or logo extraction fails.
    /// Caller takes ownership and disposes.
    /// </summary>
    Task<Stream?> GetLogoStreamAsync(
        string packageFullName,
        Size size,
        CancellationToken ct = default);
}
