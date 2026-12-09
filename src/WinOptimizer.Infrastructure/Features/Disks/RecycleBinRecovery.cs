using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Core.Features.Disks;
using WinOptimizer.Infrastructure.Features.Cleaner;
using static WinOptimizer.Infrastructure.Features.Disks.RecoveryBinary;

namespace WinOptimizer.Infrastructure.Features.Disks;

internal sealed record RecycleFile(string Path, RecycleFileIdentity Identity);
internal readonly record struct RecycleFileIdentity(uint Volume, ulong Index, long Created, long Modified, long Size);

/// <summary>Pairs the selected account's Recycle Bin index files with their surviving payloads.</summary>
internal static class RecycleBinRecovery
{
    private const int MaxIndexLength = 28 + 32_768 * 2;
    private static readonly EnumerationOptions SafeEntries = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true
    };

    public static void Append(string directory, string source, List<RecoveryEntry> entries, CancellationToken ct)
    {
        if (DiskPaths.CheckTree(directory, source, allowMissing: true) is not { } attributes ||
            (attributes & FileAttributes.Directory) == 0) return;

        foreach (var index in new DirectoryInfo(directory).EnumerateFiles("$I*", SafeEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (index.Name.Length <= 2 || !index.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) continue;
            using var stream = Open(index.FullName, out _);
            if (stream is null || stream.Length is < 24 or > MaxIndexLength) continue;
            var data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            if (ReadIndex(data, source) is not { } description) continue;
            var payload = Path.Join(directory, "$R" + index.Name[2..]);
            var target = Path.GetRelativePath(source, description.OriginalPath);
            var payloadAttributes = GetAttributes(payload);
            if (payloadAttributes is null || (payloadAttributes & FileAttributes.ReparsePoint) != 0)
                AddFile(entries, target, description.Size, null);
            else if ((payloadAttributes & FileAttributes.Directory) != 0)
                AppendDirectory(payload, target, entries, ct);
            else
                AddFile(entries, target, description.Size, Describe(payload));
        }
    }

    public static void LinkDeleted(string? relativeDirectory, string source, RecoveryFileSystem fileSystem,
        List<RecoveryEntry> entries, CancellationToken ct)
    {
        var remove = new HashSet<int>();
        var candidates = new List<RecoveryEntry>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Item.Folder is not { } folder ||
                !string.Equals(Path.GetDirectoryName(folder), "$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Item.Name.Length > 2 && entry.Item.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase))
                remove.Add(entry.Item.Id);
            if (string.Equals(folder, relativeDirectory, StringComparison.OrdinalIgnoreCase))
                candidates.Add(entry);
        }
        if (remove.Count == 0) return;

        var byName = candidates.ToLookup(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[MaxIndexLength];
        foreach (var group in byName)
        {
            ct.ThrowIfCancellationRequested();
            if (group.Count() != 1 || !remove.Contains(group.First().Item.Id)) continue;
            var index = group.First();
            if (!index.Item.CanRestore || index.Item.IsEstimated || index.Item.Size is < 24 or > MaxIndexLength) continue;
            using var indexBytes = new MemoryStream((int)index.Item.Size);
            try { fileSystem.ReadFile(index, indexBytes.Write, buffer, ct); }
            catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception) { continue; }
            if (ReadIndex(indexBytes.GetBuffer().AsSpan(0, (int)indexBytes.Length), source) is not { } description) continue;
            var path = Path.GetRelativePath(source, description.OriginalPath);
            var name = Path.GetFileName(path);
            var folder = Path.GetDirectoryName(path);
            var payloads = byName["$R" + group.Key[2..]].Where(entry => entry.Item.Size == description.Size).ToArray();
            if (payloads.Length == 1)
            {
                var payload = payloads[0];
                entries[payload.Item.Id] = payload with { Item = payload.Item with { Name = name, Folder = folder } };
            }
            else
            {
                entries[index.Item.Id] = new RecoveryEntry(
                    new DiskRecoveryItem(index.Item.Id, name, folder, description.Size, null, false) { AvailableBytes = null },
                    [], [], [], 0);
                remove.Remove(index.Item.Id);
            }
        }
        entries.RemoveAll(entry => remove.Contains(entry.Item.Id));
        for (var index = 0; index < entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = entries[index];
            if (entry.Item.Id != index) entries[index] = entry with { Item = entry.Item with { Id = index } };
        }
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static (string OriginalPath, long Size)? ReadIndex(ReadOnlySpan<byte> data, string source)
    {
        if (data.Length < 24 || I64(data, 8) < 0) return null;
        ReadOnlySpan<byte> path;
        switch (I64(data, 0))
        {
            case 1 when data.Length == 544:
                path = data[24..];
                break;
            case 2 when data.Length >= 28:
                var chars = U32(data, 24);
                if (chars == 0 || chars > (data.Length - 28) / 2) return null;
                path = data.Slice(28, (int)chars * 2);
                break;
            default:
                return null;
        }
        try
        {
            var original = DiskPaths.LocalPath(Encoding.Unicode.GetString(path).TrimEnd('\0'));
            if (!string.Equals(Path.GetPathRoot(original), source, StringComparison.OrdinalIgnoreCase)) return null;
            return (original, I64(data, 8));
        }
        catch (ArgumentException) { return null; }
    }

    private static void AppendDirectory(string directory, string original, List<RecoveryEntry> entries, CancellationToken ct)
    {
        var pending = new Queue<(string Path, string Original)>();
        pending.Enqueue((directory, original));
        while (pending.TryDequeue(out var pair))
        {
            ct.ThrowIfCancellationRequested();
            if (GetAttributes(pair.Path) is not { } attributes ||
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) continue;
            foreach (var child in new DirectoryInfo(pair.Path).EnumerateFileSystemInfos("*", SafeEntries))
            {
                ct.ThrowIfCancellationRequested();
                if (!RecoveryFileSystem.IsValidName(child.Name)) continue;
                var target = Path.Join(pair.Original, child.Name);
                if (child is DirectoryInfo) pending.Enqueue((child.FullName, target));
                else if (Describe(child.FullName) is { } file) AddFile(entries, target, file.Identity.Size, file);
            }
        }
    }

    private static void AddFile(List<RecoveryEntry> entries, string path, long size, RecycleFile? file)
    {
        var item = new DiskRecoveryItem(entries.Count, Path.GetFileName(path), Path.GetDirectoryName(path), size,
            file is null ? null : DateTime.FromFileTimeUtc(file.Identity.Modified), false)
        {
            AvailableBytes = file is null || file.Identity.Size > size ? null : file.Identity.Size
        };
        entries.Add(new RecoveryEntry(item, [], [], [], 0, Recycle: file));
    }

    private static RecycleFile? Describe(string path)
    {
        using var stream = Open(path, out var identity);
        return stream is null ? null : new RecycleFile(path, identity);
    }

    public static void Read(RecycleFile file, Action<byte[], int, int> write, byte[] buffer, CancellationToken ct)
    {
        using var input = Open(file.Path, out var identity);
        if (input is null || identity != file.Identity) throw new IOException("The file in the Recycle Bin changed. Scan the volume again.");
        long remaining = identity.Size;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, buffer.Length);
            input.ReadExactly(buffer, 0, count);
            write(buffer, 0, count);
            remaining -= count;
        }
    }

    private static FileStream? Open(string path, out RecycleFileIdentity identity)
    {
        identity = default;
        const uint read = 0x80000000;
        const uint shareRead = 1;
        const uint openReparsePoint = 0x00200000;
        SafeFileHandle? handle = CreateFile(@"\\?\" + path, read, shareRead, IntPtr.Zero, 3, openReparsePoint, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 2 or 3 or 5 or 32) return null;
                throw new Win32Exception(error, "Windows could not read a Recycle Bin file.");
            }
            if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            CleanerFileDeletion.ValidateHandlePath(handle, path);
            identity = new(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow, info.Created, info.Modified,
                ((long)info.SizeHigh << 32) | info.SizeLow);
            var stream = new FileStream(handle, FileAccess.Read);
            handle = null;
            return stream;
        }
        finally { handle?.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public long Created, Accessed, Modified;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
