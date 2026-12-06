using WinOptimizer.Infrastructure.Features.Hardware.Intel;

namespace WinOptimizer.Infrastructure.Features.Hardware;

/// <summary>Recognizes known storage driver names before INF class inspection.</summary>
internal static class StorageDriverNames
{
    internal static bool Matches(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return IntelStorageDrivers.FileNameKeywords.Any(name.Contains);
    }
}
