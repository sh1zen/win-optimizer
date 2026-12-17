using System.Security.Cryptography;
using WinOptimizer.Core.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Finds structurally valid files in contiguous free clusters without directory records.</summary>
internal static class SignatureRecovery
{
    private const int ScanBufferSize = 1024 * 1024;
    private const long MaximumFileSize = 8L * 1024 * 1024 * 1024;

    public static void Append(RecoveryFileSystem fileSystem, List<RecoveryEntry> entries, IProgress<int> progress,
        CancellationToken ct)
    {
        var (dataOffset, firstCluster, clusterCount) = fileSystem.ClusterLayout;
        if (clusterCount <= 0) throw new InvalidDataException("The selected volume has no readable data cluster map.");
        var clusterSize = fileSystem.ClusterSize;
        var metadata = GetKnownRanges(entries, ct);
        var block = new byte[Math.Max(ScanBufferSize, clusterSize)];
        var input = new SignatureInput(fileSystem.Volume, ct);
        var previousPercent = 15;
        foreach (var (first, end) in FreeRanges(fileSystem, firstCluster, clusterCount, ct))
        {
            for (var cluster = first; cluster < end;)
            {
                ct.ThrowIfCancellationRequested();
                var blockStart = cluster;
                var blockCount = (int)Math.Min(end - cluster, block.Length / clusterSize);
                var blockOffset = dataOffset + (cluster - firstCluster) * clusterSize;
                fileSystem.Volume.Read(blockOffset, block, 0, blockCount * clusterSize);
                while (cluster < blockStart + blockCount)
                {
                    ct.ThrowIfCancellationRequested();
                    var candidate = cluster++;
                    var index = (int)(candidate - blockStart) * clusterSize;
                    var format = SignatureFormats.Identify(block.AsSpan(index, 16));
                    if (format == SignatureFormat.Unknown) continue;

                    var offset = blockOffset + index;
                    var length = Math.Min((end - candidate) * clusterSize, MaximumFileSize);
                    var buffered = (int)Math.Min(length, blockCount * clusterSize - index);
                    input.Reset(offset, length, block.AsMemory(index, buffered));
                    if (SignatureFormats.Measure(format, input) is not { } file) continue;

                    var clusters = (file.Length + clusterSize - 1) / clusterSize;
                    if (!metadata.Contains((offset, file.Length)))
                    {
                        if (fileSystem.CountFreeClusters(candidate, clusters, fresh: true, ct) != clusters) continue;
                        var signature = input.Hash(file.Length);
                        if (fileSystem.CountFreeClusters(candidate, clusters, fresh: true, ct) != clusters) continue;

                        var item = new DiskRecoveryItem(entries.Count, $"Recovered-{candidate:X12}.{file.Extension}",
                            null, file.Length, null, IsEstimated: true) { FoundBySignature = true };
                        entries.Add(new RecoveryEntry(item, [], [], [new RecoveryRun(offset, file.Length, candidate)],
                            file.Length, ContentSignature: signature));
                    }
                    // A validated file may contain an embedded image or archive.
                    cluster = candidate + clusters;
                }
                var percent = 15 + (int)(84d * (cluster - firstCluster) / clusterCount);
                if (percent > previousPercent) progress.Report(previousPercent = percent);
            }
        }
    }

    private static HashSet<(long Offset, long Length)> GetKnownRanges(List<RecoveryEntry> entries, CancellationToken ct)
    {
        var known = new HashSet<(long, long)>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!entry.Item.CanRestore || entry.Item.IsEstimated || entry.Initialized != entry.Item.Size ||
                entry.Runs.Length == 0) continue;
            var start = entry.Runs[0].Offset;
            var position = start;
            foreach (var run in entry.Runs)
            {
                if (run.Offset != position || run.Cluster < 0) break;
                if (run.Length >= entry.Initialized - (position - start))
                {
                    known.Add((start, entry.Item.Size));
                    break;
                }
                position += run.Length;
            }
        }
        return known;
    }

    private static IEnumerable<(long First, long End)> FreeRanges(RecoveryFileSystem fileSystem,
        long firstCluster, long clusterCount, CancellationToken ct)
    {
        var map = new bool[32 * 1024];
        long start = -1;
        var end = firstCluster + clusterCount;
        for (var cluster = firstCluster; cluster < end;)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(map.Length, end - cluster);
            Array.Clear(map, 0, count);
            var free = fileSystem.CountFreeClusters(cluster, count, cluster == firstCluster, ct, map.AsSpan(0, count));
            if (free == count)
            {
                if (start < 0) start = cluster;
            }
            else if (free == 0)
            {
                if (start >= 0) yield return (start, cluster);
                start = -1;
            }
            else
            {
                var index = 0;
                while (index < count)
                {
                    if (start < 0)
                    {
                        index = Array.IndexOf(map, true, index, count - index);
                        if (index < 0) break;
                        start = cluster + index;
                    }
                    index = Array.IndexOf(map, false, index, count - index);
                    if (index < 0) break;
                    yield return (start, cluster + index);
                    start = -1;
                }
            }
            cluster += count;
        }
        if (start >= 0) yield return (start, end);
    }
}

/// <summary>Reads within one free extent with bounded memory. A returned span stays valid until the next read.</summary>
internal sealed class SignatureInput(IRecoveryVolume volume, CancellationToken ct)
{
    private const int BufferSize = 1024 * 1024;
    private Window _active = new();
    private Window _previous = new();
    private ReadOnlyMemory<byte> _discovery;
    private long _offset;

    public long Length { get; private set; }

    public void Reset(long offset, long length, ReadOnlyMemory<byte> discovery = default)
    {
        _offset = offset;
        Length = length;
        _discovery = discovery;
        _active.Count = _previous.Count = 0;
    }

    public ReadOnlySpan<byte> Read(long position, int count)
    {
        if (count <= 0 || count > BufferSize || position < 0 || position > Length - count) return [];
        return ReadWindow(position, count)[..count];
    }

    public long Find(long position, ReadOnlySpan<byte> signature)
    {
        while (position <= Length - signature.Length)
        {
            var window = ReadWindow(position, signature.Length);
            var found = window.IndexOf(signature);
            if (found >= 0) return position + found;
            position += window.Length - signature.Length + 1;
        }
        return -1;
    }

    public long FindAny(long position, byte first, byte second, byte third)
    {
        while (position < Length)
        {
            var window = ReadWindow(position, 1);
            var found = window.IndexOfAny(first, second, third);
            if (found >= 0) return position + found;
            position += window.Length;
        }
        return -1;
    }

    public byte[] Hash(long length)
    {
        ct.ThrowIfCancellationRequested();
        if (length <= _discovery.Length) return SHA256.HashData(_discovery.Span[..(int)length]);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long position = 0; position < length;)
        {
            ct.ThrowIfCancellationRequested();
            var window = ReadWindow(position, 1);
            var count = (int)Math.Min(window.Length, length - position);
            hash.AppendData(window[..count]);
            position += count;
        }
        return hash.GetHashAndReset();
    }

    // Keep the discovery block and two read-ahead windows. ZIP validation often
    // alternates between the central directory and the local headers.
    private ReadOnlySpan<byte> ReadWindow(long position, int minimum)
    {
        if (position <= _discovery.Length - minimum) return _discovery.Span[(int)position..];
        if (_active.Covers(position, minimum)) return _active.At(position);
        (_active, _previous) = (_previous, _active);
        if (_active.Covers(position, minimum)) return _active.At(position);
        ct.ThrowIfCancellationRequested();
        _active.Position = position;
        _active.Count = (int)Math.Min(BufferSize, Length - position);
        volume.Read(_offset + position, _active.Bytes, 0, _active.Count);
        return _active.At(position);
    }

    private sealed class Window
    {
        private byte[]? _bytes;
        public byte[] Bytes => _bytes ??= new byte[BufferSize];
        public long Position;
        public int Count;

        public bool Covers(long position, int length) => position >= Position && position - Position <= Count - length;
        public ReadOnlySpan<byte> At(long position) => Bytes.AsSpan((int)(position - Position), Count - (int)(position - Position));
    }
}
