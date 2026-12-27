namespace WinOptimizer.Core.Features.Common.Models;

/// <summary>Describes a published release identified by a date-based version tag.</summary>
public sealed record VersionInfo
{
    public string Version { get; init; } = string.Empty;
    public DateTime ReleaseDate { get; init; }
    public bool IsUpdateAvailable { get; init; }

    /// <summary>Parses a stable version tag in vYY.MM.DD format.</summary>
    public static VersionInfo FromTag(string tag)
    {
        if (string.IsNullOrEmpty(tag) || !tag.StartsWith("v"))
            return new VersionInfo();

        var version = tag.AsSpan(1);
        Span<Range> parts = stackalloc Range[4]; // Detect extra components.
        if (version.Split(parts, '.') != 3 ||
            !int.TryParse(version[parts[0]], out int year) ||
            !int.TryParse(version[parts[1]], out int month) ||
            !int.TryParse(version[parts[2]], out int day))
            return new VersionInfo();

        try
        {
            var releaseDate = new DateTime(2000 + year, month, day);
            return new VersionInfo { Version = tag, ReleaseDate = releaseDate };
        }
        catch (ArgumentOutOfRangeException)
        {
            return new VersionInfo();
        }
    }

    public bool IsNewerThan(VersionInfo other) => other is null || ReleaseDate > other.ReleaseDate;

    public override string ToString() => Version;
}
