using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Owns the scan snapshot and restores only the selected entries from that snapshot.</summary>
internal static class DiskFileRecovery
{
    public static IReadOnlyList<DiskRecoveryVolume> GetVolumes() => DriveInfo.GetDrives()
        .Where(drive => DiskPaths.IsLocal(drive) && drive.IsReady)
        .Select(drive => new DiskRecoveryVolume(drive.Name, drive.VolumeLabel, NormalizeFormat(drive.DriveFormat),
            drive.TotalSize, drive.TotalFreeSpace))
        .ToArray();

    public static DiskRecoveryScan Scan(string source, IInteractiveUserService user, ILogService log,
        IProgress<int> progress, CancellationToken ct, bool deepScan)
    {
        var format = NormalizeFormat(DiskPaths.Drive(source).DriveFormat);
        var volumeId = DiskPaths.VolumeId(source);
        using var volume = new RecoveryVolume(source);
        var boot = ReadBoot(volume);
        var fileSystem = OpenFileSystem(volume, format, boot);
        var entries = fileSystem.Scan(new MetadataProgress(progress, deepScan ? 14 : 99), ct);
        using var identity = WindowsIdentity.GetCurrent();
        var sid = user.IsOtsElevation ? user.InteractiveUserSid : identity.User?.Value;
        var recycleFolder = sid is null ? null : Path.Join("$Recycle.Bin", new SecurityIdentifier(sid).Value);
        RecycleBinRecovery.LinkDeleted(recycleFolder, source, fileSystem, entries, ct);
        if (recycleFolder is not null)
        {
            try { RecycleBinRecovery.Append(Path.Join(source, recycleFolder), source, entries, ct); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                log.LogWarning($"Could not finish reading the Recycle Bin on {source} {error.Message}");
            }
        }
        string? desktop = null;
        try
        {
            var path = user.GetInteractiveUserFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.Equals(Path.GetPathRoot(path), source, StringComparison.OrdinalIgnoreCase))
                desktop = Path.GetRelativePath(source, path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.LogWarning($"Could not resolve the Desktop path. {error.Message}");
        }
        if (deepScan)
        {
            progress.Report(15);
            SignatureRecovery.Append(fileSystem, entries, progress, ct);
        }
        ct.ThrowIfCancellationRequested();
        progress.Report(100);
        return new Catalog(source, volumeId, BootSignature(boot), entries) { DesktopFolder = desktop == "." ? "" : desktop };
    }

    public static DiskRecoveryResult Restore(DiskRecoveryScan scan, IReadOnlyCollection<int> selection,
        string destination, IProgress<int> progress, CancellationToken ct)
    {
        if (scan is not Catalog catalog) throw new ArgumentException("Scan the source again before recovering files.");
        var root = Path.GetPathRoot(DiskPaths.LocalPath(destination, allowRoot: true))!;
        DiskPaths.Drive(root);
        var destinationId = DiskPaths.VolumeId(root);
        var source = DiskPaths.Drive(catalog.Source);
        if (!SameVolume(DiskPaths.VolumeId(source.Name), catalog.VolumeId))
            throw new IOException("The source drive has changed. Scan it again before recovering files.");
        var entries = catalog.Select(selection);
        using var volume = new RecoveryVolume(source.Name);
        var boot = ReadBoot(volume);
        if (!BootSignature(boot).AsSpan().SequenceEqual(catalog.BootSignature))
            throw new IOException("The source volume has changed. Scan it again before recovering files.");
        var fileSystem = OpenFileSystem(volume, NormalizeFormat(source.DriveFormat), boot);
        if (fileSystem is FatRecovery fat) fat.ReadBitmap(ct);

        return RestoreSelected(fileSystem, entries, destination, SameVolume(destinationId, catalog.VolumeId),
            progress, ct);
    }

    internal static DiskRecoveryResult RestoreSelected(RecoveryFileSystem filesystem, IReadOnlyList<RecoveryEntry> entries,
        string destination, bool sameVolume, IProgress<int> progress, CancellationToken ct, long? stagingBudget = null)
    {
        if (entries.Count == 0) throw new ArgumentException("Select at least one file to recover.");
        var path = DiskPaths.LocalPath(destination, allowRoot: true);
        var buffer = new byte[1024 * 1024];
        var recovered = new List<int>();
        var failures = new List<DiskRecoveryFailure>();
        var output = new RecoveryDestination(path);
        string? folder = null;
        var lastPercent = -1;
        try
        {
            using (output)
            {
                var staged = new Dictionary<int, List<byte[]>>();
                if (sameVolume)
                {
                    var budget = stagingBudget ?? GetStagingBudget();
                    foreach (var entry in entries)
                    {
                        if (!entry.Item.CanRestore) continue;
                        if (entry.Item.Size > budget)
                            throw new IOException("There is not enough available memory to recover the selection to this volume. Select fewer files or choose a different volume.");
                        budget -= entry.Item.Size;
                    }

                    for (var index = 0; index < entries.Count; index++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var entry = entries[index];
                        try
                        {
                            var blocks = new List<byte[]>();
                            filesystem.ReadFile(entry, (bytes, start, count) => blocks.Add(bytes.AsSpan(start, count).ToArray()), buffer, ct);
                            staged.Add(entry.Item.Id, blocks);
                        }
                        catch (Exception error) when (IsFileFailure(error))
                        {
                            failures.Add(new DiskRecoveryFailure(entry.Item, error.Message));
                        }
                        Report((index + 1) * 50d / entries.Count);
                    }
                }

                for (var index = 0; index < entries.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = entries[index];
                    List<byte[]>? blocks = null;
                    if (sameVolume && !staged.Remove(entry.Item.Id, out blocks)) continue;
                    try
                    {
                        output.Write(entry.Item, stream =>
                        {
                            if (blocks is null) filesystem.ReadFile(entry, stream.Write, buffer, ct);
                            else
                            {
                                foreach (var block in blocks)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    stream.Write(block);
                                }
                            }
                            ct.ThrowIfCancellationRequested();
                        });
                        recovered.Add(entry.Item.Id);
                        folder = output.Folder;
                    }
                    catch (Exception error) when (IsFileFailure(error))
                    {
                        failures.Add(new DiskRecoveryFailure(entry.Item, error.Message));
                    }
                    Report((sameVolume ? 50d : 0d) + (index + 1) * (sameVolume ? 50d : 100d) / entries.Count);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new DiskRecoveryResult(folder, recovered, failures, Cancelled: true);
        }

        Report(100);
        return new DiskRecoveryResult(folder, recovered, failures, Cancelled: false);

        void Report(double percent)
        {
            var value = (int)percent;
            if (value != lastPercent) progress.Report(lastPercent = value);
        }
    }

    private static bool IsFileFailure(Exception error) =>
        error is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException or ArgumentException;

    private static bool SameVolume(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private sealed class MetadataProgress(IProgress<int> progress, int limit) : IProgress<int>
    {
        private int _previous = -1;

        public void Report(int value)
        {
            var percent = value * limit / 100;
            if (percent > _previous) progress.Report(_previous = percent);
        }
    }

    private static string NormalizeFormat(string format) => format.Equals("exFAT", StringComparison.OrdinalIgnoreCase)
        ? "exFAT" : format.ToUpperInvariant();

    private static byte[] ReadBoot(IRecoveryVolume volume)
    {
        var boot = new byte[512];
        volume.Read(0, boot, 0, boot.Length);
        return boot;
    }

    private static byte[] BootSignature(byte[] boot)
    {
        var signature = (byte[])boot.Clone();
        if (signature.AsSpan(3, 8).SequenceEqual("EXFAT   "u8))
        {
            signature[106] &= 1; // Keep ActiveFat. Ignore the mutable status bits.
            signature[107] = signature[112] = 0;
        }
        return SHA256.HashData(signature);
    }

    private static RecoveryFileSystem OpenFileSystem(IRecoveryVolume volume, string format, byte[] boot) =>
        format switch
        {
            "NTFS" => new NtfsRecovery(volume, boot),
            "FAT" or "FAT32" or "exFAT" => new FatRecovery(volume, boot,
                CodePagesEncodingProvider.Instance.GetEncoding((int)GetOEMCP()) ?? Encoding.Latin1),
            _ => throw new NotSupportedException($"Scanning deleted files on {format} is unavailable. Select an NTFS, FAT or exFAT volume.")
        };

    private static long GetStagingBudget()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref memory))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not check the memory available to stage the selected files.");
        return Math.Min((long)Math.Min(memory.AvailablePhysical, memory.AvailablePageFile), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) / 4;
    }

    private sealed class Catalog(string source, string volumeId, byte[] bootSignature, List<RecoveryEntry> files)
        : DiskRecoveryScan(source, Array.AsReadOnly(files.Select(file => file.Item).ToArray()))
    {
        public string VolumeId { get; } = volumeId;
        public byte[] BootSignature { get; } = bootSignature;

        public RecoveryEntry[] Select(IReadOnlyCollection<int> selection)
        {
            var selected = selection.Distinct().ToArray();
            if (selected.Any(id => (uint)id >= (uint)files.Count))
                throw new ArgumentException("The selected files do not belong to this scan.");
            return selected.Select(id => files[id]).ToArray();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
