using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using WinOptimizer.Core.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Disks;

internal readonly record struct RecoveryRange(long Offset, int Length);
internal readonly record struct RecoveryRun(long Offset, long Length, long Cluster);

internal sealed record RecoveryEntry(DiskRecoveryItem Item, RecoveryRange[] Record, byte[] Signature,
    RecoveryRun[] Runs, long Initialized, int ResidentOffset = -1, RecycleFile? Recycle = null);

internal abstract class RecoveryFileSystem(IRecoveryVolume volume, int clusterSize)
{
    protected IRecoveryVolume Volume { get; } = volume;
    protected int ClusterSize { get; } = clusterSize;
    public abstract List<RecoveryEntry> Scan(IProgress<int> progress, CancellationToken ct);
    protected abstract long CountFreeClusters(long cluster, long count, bool fresh, CancellationToken ct);

    protected RecoveryEntry Assess(RecoveryEntry entry, CancellationToken ct)
    {
        if (entry.Item.AvailableBytes is null || entry.ResidentOffset >= 0) return entry;
        var available = entry.Item.Size - entry.Initialized;
        var remaining = entry.Initialized;
        foreach (var run in entry.Runs)
        {
            ct.ThrowIfCancellationRequested();
            var length = Math.Min(remaining, run.Length);
            if (run.Cluster < 0) available += length;
            else
            {
                var whole = length / ClusterSize;
                available += CountFreeClusters(run.Cluster, whole, fresh: false, ct) * ClusterSize;
                var tail = length % ClusterSize;
                if (tail != 0 && CountFreeClusters(run.Cluster + whole, 1, fresh: false, ct) == 1) available += tail;
            }
            remaining -= length;
            if (remaining == 0) break;
        }
        return entry with { Item = entry.Item with { AvailableBytes = available } };
    }

    public void ReadFile(RecoveryEntry entry, Action<byte[], int, int> write, byte[] buffer, CancellationToken ct)
    {
        if (!entry.Item.CanRestore) throw new IOException("The scan did not find a complete copy of this file.");
        if (entry.Recycle is { } recycle)
        {
            RecycleBinRecovery.Read(recycle, write, buffer, ct);
            return;
        }
        var record = VerifyRecord(entry);
        if (entry.ResidentOffset >= 0)
        {
            if (!NtfsRecovery.FixRecord(record))
                throw new InvalidDataException("The NTFS record no longer passes its sector checks.");
            write(record, entry.ResidentOffset, checked((int)entry.Item.Size));
            return;
        }

        long remaining = entry.Initialized;
        foreach (var run in entry.Runs)
        {
            for (long offset = 0; offset < run.Length && remaining > 0;)
            {
                ct.ThrowIfCancellationRequested();
                var count = (int)Math.Min(Math.Min(run.Length - offset, remaining), buffer.Length);
                if (run.Cluster < 0)
                    Array.Clear(buffer, 0, count);
                else
                {
                    var first = run.Cluster + offset / ClusterSize;
                    var clusters = ((offset % ClusterSize) + count + ClusterSize - 1) / ClusterSize;
                    if (CountFreeClusters(first, clusters, fresh: true, ct) != clusters)
                        throw new IOException("Windows has reused part of this file.");
                    Volume.Read(run.Offset + offset, buffer, 0, count);
                    if (CountFreeClusters(first, clusters, fresh: true, ct) != clusters)
                        throw new IOException("Windows reused part of this file while it was being read.");
                }
                write(buffer, 0, count);
                offset += count;
                remaining -= count;
            }
        }

        if (remaining != 0) throw new InvalidDataException("The file's cluster map is incomplete.");
        for (var zeros = entry.Item.Size - entry.Initialized; zeros > 0;)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(zeros, buffer.Length);
            Array.Clear(buffer, 0, count);
            write(buffer, 0, count);
            zeros -= count;
        }
        VerifyRecord(entry);
    }

    private byte[] VerifyRecord(RecoveryEntry entry)
    {
        var record = new byte[entry.Record.Sum(range => range.Length)];
        var start = 0;
        foreach (var range in entry.Record)
        {
            Volume.Read(range.Offset, record, start, range.Length);
            start += range.Length;
        }
        if (!SHA256.HashData(record).AsSpan().SequenceEqual(entry.Signature))
            throw new IOException("The deleted file's record changed. Scan the volume again.");
        return record;
    }

    internal static bool IsValidName(string name)
    {
        try { DiskPaths.ValidateName(name); return true; }
        catch (ArgumentException) { return false; }
    }
}

internal static class RecoveryBinary
{
    public static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    public static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    public static long I64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt64LittleEndian(data[offset..]);

    public static long CountClearBits(ReadOnlySpan<byte> bytes, long start, long count)
    {
        var free = 0L;
        while (count > 0)
        {
            if (start % 8 == 0 && count >= 64)
            {
                free += 64 - BitOperations.PopCount(BinaryPrimitives.ReadUInt64LittleEndian(bytes[(int)(start / 8)..]));
                start += 64;
                count -= 64;
                continue;
            }
            var shift = (int)(start % 8);
            var bits = (int)Math.Min(8 - shift, count);
            var mask = ((1 << bits) - 1) << shift;
            free += bits - BitOperations.PopCount((uint)(bytes[(int)(start / 8)] & mask));
            start += bits;
            count -= bits;
        }
        return free;
    }
}
