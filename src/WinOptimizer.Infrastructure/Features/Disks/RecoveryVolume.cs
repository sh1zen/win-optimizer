using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinOptimizer.Infrastructure.Features.Disks;

internal interface IRecoveryVolume
{
    long Length { get; }
    void Read(long offset, byte[] destination, int start, int count);
    long CountNtfsFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
        Span<bool> freeMap = default);
}

/// <summary>Reads a mounted volume without opening it for writing or changing its mount state.</summary>
internal sealed class RecoveryVolume : IRecoveryVolume, IDisposable
{
    private const int BufferSize = 1024 * 1024;
    private const int GetLengthInfo = 0x7405C;
    private const int GetVolumeBitmap = 0x9006F;
    private readonly SafeFileHandle _handle;
    private readonly IntPtr _buffer;
    private readonly int _sectorSize;
    private readonly byte[] _bitmap = new byte[64 * 1024];
    private readonly byte[] _bitmapInput = new byte[8];
    private long _bitmapStart;
    private long _bitmapCount;

    public long Length { get; }

    public RecoveryVolume(string root)
    {
        _handle = CreateFile(@"\\.\" + root[..2], 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (_handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            _handle.Dispose();
            throw new Win32Exception(error, $"Could not read {root}. Check that it is mounted and run WinOptimizer as administrator.");
        }

        try
        {
            if (!GetDiskFreeSpace(root, out _, out var sector, out _, out _) ||
                !DeviceIoControl(_handle, GetLengthInfo, null, 0, _bitmap, 8, out var lengthBytes, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not read disk geometry for {root}.");
            if (sector is < 512 or > 65536 || !System.Numerics.BitOperations.IsPow2(sector) || lengthBytes != 8)
                throw new IOException("Windows returned invalid volume geometry.");
            _sectorSize = (int)sector;
            Length = BinaryPrimitives.ReadInt64LittleEndian(_bitmap);
            if (Length < _sectorSize || Length % _sectorSize != 0)
                throw new IOException("Windows returned an invalid volume length.");
            // VirtualAlloc provides a sector-aligned address, including on 4Kn media.
            _buffer = VirtualAlloc(IntPtr.Zero, (nuint)BufferSize, 0x3000, 0x04);
            if (_buffer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    public void Read(long offset, byte[] destination, int start, int count)
    {
        if (offset < 0 || count < 0 || offset > Length - count)
            throw new InvalidDataException("A recovery record points outside the volume.");

        while (count > 0)
        {
            var skip = (int)(offset % _sectorSize);
            var copy = Math.Min(count, BufferSize - skip);
            var aligned = (skip + copy + _sectorSize - 1) & -_sectorSize;
            if (!SetFilePointerEx(_handle, offset - skip, out _, 0) ||
                !ReadFile(_handle, _buffer, aligned, out var read, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not read the selected volume.");
            if (read != aligned) throw new EndOfStreamException("The selected volume returned fewer bytes than requested.");
            Marshal.Copy(_buffer + skip, destination, start, copy);
            count -= copy;
            offset += copy;
            start += copy;
        }
    }

    public long CountNtfsFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
        Span<bool> freeMap = default)
    {
        if (fresh) _bitmapCount = 0;
        var free = 0L;
        while (count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var skip = cluster - _bitmapStart;
            if (skip < 0 || skip >= _bitmapCount)
            {
                BinaryPrimitives.WriteInt64LittleEndian(_bitmapInput, cluster);
                var ok = DeviceIoControl(_handle, GetVolumeBitmap, _bitmapInput, 8, _bitmap, _bitmap.Length,
                    out var returned, IntPtr.Zero);
                if (!ok && Marshal.GetLastWin32Error() != 234) // ERROR_MORE_DATA includes a valid partial bitmap.
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not check the volume's cluster allocation.");
                if (returned < 16) throw new IOException("Windows returned an incomplete volume bitmap.");
                _bitmapStart = BinaryPrimitives.ReadInt64LittleEndian(_bitmap);
                _bitmapCount = Math.Min(BinaryPrimitives.ReadInt64LittleEndian(_bitmap.AsSpan(8)), (returned - 16L) * 8);
                skip = cluster - _bitmapStart;
                if (skip < 0 || skip >= _bitmapCount) throw new IOException("Windows returned an invalid volume bitmap.");
            }
            var covered = Math.Min(count, _bitmapCount - skip);
            var statuses = freeMap.IsEmpty ? default : freeMap[..(int)covered];
            free += RecoveryBinary.CountClearBits(_bitmap.AsSpan(16), skip, covered, statuses);
            freeMap = freeMap[statuses.Length..];
            count -= covered;
            cluster += covered;
        }
        return free;
    }

    public void Dispose()
    {
        _handle.Dispose();
        VirtualFree(_buffer, 0, 0x8000);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector,
        out uint freeClusters, out uint totalClusters);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, int code, byte[]? input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(SafeFileHandle handle, long distance, out long position, uint moveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, int count, out int read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint allocation, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFree(IntPtr address, nuint size, uint freeType);
}
