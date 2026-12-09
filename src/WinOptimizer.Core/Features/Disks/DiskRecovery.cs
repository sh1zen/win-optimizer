namespace WinOptimizer.Core.Features.Disks;

public sealed record DiskRecoveryVolume(string Root, string Label, string FileSystem, long TotalBytes, long FreeBytes)
{
    public bool CanScan => FileSystem is "NTFS" or "FAT" or "FAT32" or "exFAT";
}

public sealed record DiskRecoveryItem(int Id, string Name, string? Folder, long Size, DateTime? Modified,
    bool IsEstimated)
{
    public string Extension => Path.GetExtension(Name);
    public bool FoundBySignature { get; init; }
    public long? AvailableBytes { get; init; } = Size;
    public bool CanRestore => AvailableBytes == Size;
    public DiskRecoveryQuality Quality => CanRestore
        ? IsEstimated ? DiskRecoveryQuality.Estimated : DiskRecoveryQuality.Complete
        : AvailableBytes > 0 ? DiskRecoveryQuality.Partial : DiskRecoveryQuality.Unavailable;
    public int HealthPercent => CanRestore ? 100 : Quality == DiskRecoveryQuality.Partial
        ? (int)Math.Clamp(100d * AvailableBytes.GetValueOrDefault() / Size, 1, 99) : 0;
}

public enum DiskRecoveryQuality { Complete, Estimated, Partial, Unavailable }

public abstract class DiskRecoveryScan(string source, IReadOnlyList<DiskRecoveryItem> files)
{
    public string Source { get; } = source;
    public IReadOnlyList<DiskRecoveryItem> Files { get; } = files;
    public string? DesktopFolder { get; init; }
}

public sealed record DiskRecoveryFailure(DiskRecoveryItem Item, string Reason);
public sealed record DiskRecoveryResult(string? Folder, IReadOnlyList<int> Recovered,
    IReadOnlyList<DiskRecoveryFailure> Failed, bool Cancelled);
