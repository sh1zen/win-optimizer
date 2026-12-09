using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Core.Features.Extensions;

namespace WinOptimizer.Infrastructure.Features.Extensions;

/// <summary>Measures a local folder tree without reading file contents or descending into links.</summary>
internal static class FolderPreviewReader
{
    private const FileAttributes Unavailable = FileAttributes.Offline | FileAttributes.ReparsePoint;
    private const uint ReadAttributes = 0x80;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileStandardInfo = 1;
    private const int FileStreamInfo = 7;
    private const int StreamAllocationOffset = 16;
    private const int StreamHeaderSize = StreamAllocationOffset + sizeof(long);
    private const int MaxStreamBufferSize = 1024 * 1024;
    private const int ErrorInvalidFunction = 1;
    private const int ErrorHandleEof = 38;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;

    internal static QuickPreview Read(QuickPreview preview, DirectoryInfo root, int listingLimit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // FILE_STREAM_INFO requires eight-byte alignment on both supported architectures.
        int bufferSize = 4096;
        nint streamBuffer = Marshal.AllocHGlobal(bufferSize);
        try { return Scan(preview, root, listingLimit, ref streamBuffer, ref bufferSize, ct); }
        finally { Marshal.FreeHGlobal(streamBuffer); }
    }

    private static QuickPreview Scan(QuickPreview preview, DirectoryInfo root, int listingLimit,
        ref nint streamBuffer, ref int bufferSize, CancellationToken ct)
    {
        long clusterBytes = GetDiskFreeSpace(root.FullName, out uint sectors, out uint sectorBytes, out _, out _)
            ? (long)sectors * sectorBytes : 0;
        var entries = new List<PreviewEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var created = root.CreationTime;
        var attributes = root.Attributes;
        int folders = 0, files = 0;
        long bytes = 0;
        long? allocatedBytes = 0;
        bool partial = false, listingTruncated = false;

        while (pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            bool isRoot = folder == root;
            try
            {
                // A directory may have changed while it was waiting to be scanned.
                if ((File.GetAttributes(folder.FullName) & Unavailable) != 0)
                {
                    partial = true;
                    continue;
                }

                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (isRoot && entries.Count >= listingLimit) listingTruncated = true;

                    var itemAttributes = item.Attributes;
                    bool available = (itemAttributes & Unavailable) == 0;
                    bool isFolder = item is DirectoryInfo;
                    long? size = null;
                    if (isFolder)
                    {
                        folders++;
                        if (available) pending.Push((DirectoryInfo)item);
                    }
                    else
                    {
                        files++;
                        if (available)
                        {
                            size = ((FileInfo)item).Length;
                            bytes += size.Value;
                            if (allocatedBytes.HasValue)
                                allocatedBytes += clusterBytes > 0
                                    ? ReadAllocation(item.FullName, clusterBytes, ref streamBuffer, ref bufferSize) : null;
                        }
                    }
                    if (!available) partial = true;
                    if (isRoot && !listingTruncated) entries.Add(new(item.Name, isFolder, size));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (isRoot && entries.Count == 0) return preview with { IsPartial = true, ContentError = ex.Message };
                partial = true;
            }
        }

        return preview with
        {
            Bytes = bytes,
            Entries = entries.OrderByDescending(item => item.IsFolder)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            FolderDetails = new(created, attributes, files, folders, allocatedBytes, listingTruncated),
            IsPartial = partial
        };
    }

    /// <summary>Queries all data streams with a metadata-only handle and one buffer reused across files.</summary>
    private static long? ReadAllocation(string path, long clusterBytes, ref nint buffer, ref int bufferSize)
    {
        using var file = CreateFile(@"\\?\" + path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete, 0,
            FileMode.Open, OpenReparsePoint, 0);
        if (file.IsInvalid) return null;

        while (!GetFileInformationByHandleEx(file, FileStreamInfo, buffer, (uint)bufferSize))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == ErrorHandleEof) return 0;
            // FAT reports ERROR_INVALID_PARAMETER for stream queries. Standard information gives its cluster allocation.
            if (error is ErrorInvalidFunction or ErrorNotSupported or ErrorInvalidParameter)
                return GetFileInformationByHandleEx(file, FileStandardInfo, buffer, (uint)bufferSize)
                    ? Marshal.ReadInt64(buffer) : null;
            if (error is not (ErrorInsufficientBuffer or ErrorMoreData) || bufferSize >= MaxStreamBufferSize) return null;
            buffer = Marshal.ReAllocHGlobal(buffer, bufferSize * 2);
            bufferSize *= 2;
        }

        long total = 0;
        int offset = 0;
        while (true)
        {
            long allocation = Marshal.ReadInt64(buffer, offset + StreamAllocationOffset);
            // NTFS reports the space used inside the file record for resident streams.
            if (allocation >= clusterBytes) total += allocation;
            int next = Marshal.ReadInt32(buffer, offset);
            if (next == 0) return total;
            if (next < StreamHeaderSize || next > bufferSize - offset - StreamHeaderSize) return null;
            offset += next;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        FileMode disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, nint buffer, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpace(string path, out uint sectorsPerCluster, out uint bytesPerSector,
        out uint freeClusters, out uint totalClusters);
}
