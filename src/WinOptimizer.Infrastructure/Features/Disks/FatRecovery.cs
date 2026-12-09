using System.Security.Cryptography;
using System.Text;
using WinOptimizer.Core.Features.Disks;
using static WinOptimizer.Infrastructure.Features.Disks.RecoveryBinary;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Finds deleted directory entries on FAT12, FAT16, FAT32 and exFAT.</summary>
internal sealed class FatRecovery : RecoveryFileSystem
{
    private readonly bool _exFat;
    private readonly int _fatBits;
    private readonly long _fatOffset;
    private readonly long _fatLength;
    private readonly long _dataOffset;
    private readonly long _clusterCount;
    private readonly long _rootCluster;
    private readonly int _rootLength;
    private readonly long _rootOffset;
    private readonly byte _activeFat;
    private readonly Encoding _shortNames;
    private readonly byte[] _fatEntry = new byte[4];
    private readonly byte[] _allocation = new byte[64 * 1024];
    private List<RecoveryRun>? _bitmap;
    internal override RecoveryClusterLayout ClusterLayout => new(_dataOffset, 2, _clusterCount);

    public FatRecovery(IRecoveryVolume volume, byte[] boot, Encoding shortNames)
        : base(volume, GetClusterSize(boot))
    {
        _shortNames = shortNames;
        _exFat = boot.AsSpan(3, 8).SequenceEqual("EXFAT   "u8);
        if (U16(boot, 510) != 0xAA55) throw new InvalidDataException("The selected volume has an invalid FAT boot sector.");
        if (_exFat)
        {
            long sector = 1 << boot[108];
            _fatBits = 32;
            _activeFat = (byte)(U16(boot, 106) & 1);
            _fatLength = U32(boot, 84) * sector;
            _fatOffset = U32(boot, 80) * sector + _activeFat * _fatLength;
            _dataOffset = U32(boot, 88) * sector;
            _clusterCount = U32(boot, 92);
            _rootCluster = U32(boot, 96);
            if (boot[110] is < 1 or > 2 || _activeFat >= boot[110])
                throw new InvalidDataException("The selected exFAT volume has an invalid allocation table.");
        }
        else
        {
            long sector = U16(boot, 11);
            long fatSectors = U16(boot, 22) is var fat16 && fat16 != 0 ? fat16 : U32(boot, 36);
            long total = U16(boot, 19) is var smallTotal && smallTotal != 0 ? smallTotal : U32(boot, 32);
            _rootLength = U16(boot, 17) * 32;
            _fatLength = fatSectors * sector;
            _fatOffset = U16(boot, 14) * sector;
            _rootOffset = _fatOffset + boot[16] * _fatLength;
            _dataOffset = _rootOffset + (_rootLength + sector - 1) / sector * sector;
            _clusterCount = (total * sector - _dataOffset) / ClusterSize;
            _fatBits = _clusterCount < 4085 ? 12 : _clusterCount < 65525 ? 16 : 32;
            if (_fatBits == 32)
            {
                var flags = U16(boot, 40);
                var active = (flags & 0x80) != 0 ? flags & 0xF : 0;
                if (active >= boot[16] || _rootLength != 0)
                    throw new InvalidDataException("The selected FAT32 volume has an invalid allocation table.");
                _fatOffset += active * _fatLength;
                _rootCluster = U32(boot, 44);
            }
            else if (_rootLength == 0) throw new InvalidDataException("The selected FAT volume has no root directory.");
        }
        if (_clusterCount <= 0 || _fatOffset <= 0 || _fatLength <= 0 || _dataOffset < _fatOffset + _fatLength ||
            _dataOffset > Volume.Length || _clusterCount > (Volume.Length - _dataOffset) / ClusterSize ||
            (_clusterCount + 2) * _fatBits / 8 > _fatLength ||
            (_rootLength == 0 && !ValidCluster(_rootCluster)))
            throw new InvalidDataException("The selected FAT volume has invalid cluster geometry.");
    }

    private static int GetClusterSize(byte[] boot)
    {
        if (boot.AsSpan(3, 8).SequenceEqual("EXFAT   "u8))
        {
            if (boot[108] is >= 9 and <= 12 && boot[109] <= 25 - boot[108])
                return 1 << (boot[108] + boot[109]);
        }
        else if (U16(boot, 11) is 512 or 1024 or 2048 or 4096 &&
                 System.Numerics.BitOperations.IsPow2(boot[13]) && boot[13] <= 128)
        {
            return U16(boot, 11) * boot[13];
        }
        throw new InvalidDataException("The selected FAT volume has an invalid cluster size.");
    }

    public override List<RecoveryEntry> Scan(IProgress<int> progress, CancellationToken ct)
    {
        var files = new List<RecoveryEntry>();
        var pending = new Queue<DirectoryEntry>();
        var deleted = new Queue<DirectoryEntry>();
        var visited = new HashSet<long>();
        pending.Enqueue(new DirectoryEntry("", _rootCluster, 0, false));
        if (_exFat) ReadBitmap(ct);

        var processed = 0;
        var previousPercent = -1;
        while (pending.TryDequeue(out var directory) || deleted.TryDequeue(out directory))
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add(directory.Cluster)) continue;
            if (_exFat) ScanExFat(directory, pending, deleted, files, ct);
            else ScanFat(directory, pending, deleted, files, ct);
            processed++;
            var percent = (int)(95d * processed / (processed + (long)pending.Count + deleted.Count));
            if (percent > previousPercent) progress.Report(previousPercent = percent);
        }
        progress.Report(100);
        return files;
    }

    private void ScanExFat(DirectoryEntry directory, Queue<DirectoryEntry> pending, Queue<DirectoryEntry> deleted, List<RecoveryEntry> files,
        CancellationToken ct)
    {
        var set = new List<DirectorySlot>(19);
        foreach (var slot in Slots(directory, ct))
        {
            var type = slot.Bytes[0];
            if ((type & 0x7F) == 5)
            {
                set.Clear();
                if (slot.Bytes[1] is >= 2 and <= 18) set.Add(slot);
                continue;
            }
            if (set.Count == 0) continue;
            set.Add(slot);
            if (set.Count != set[0].Bytes[1] + 1) continue;
            ReadExFatSet(set, directory, pending, deleted, files, ct);
            set.Clear();
        }
    }

    private void ReadExFatSet(List<DirectorySlot> set, DirectoryEntry directory, Queue<DirectoryEntry> pending, Queue<DirectoryEntry> deleted,
        List<RecoveryEntry> files, CancellationToken ct)
    {
        var primary = set[0].Bytes;
        var stream = set[1].Bytes;
        var live = (byte)(primary[0] & 0x80);
        var nameLength = stream[3];
        var nameSlots = (nameLength + 14) / 15;
        if (stream[0] != (live | 0x40) || nameLength == 0 || set.Count < nameSlots + 2 ||
            (stream[1] & 1) == 0 || (stream[1] & 0xFC) != 0 ||
            !VerifyExFatChecksum(set))
            return;
        var name = new StringBuilder(nameLength);
        for (var index = 0; index < nameSlots; index++)
        {
            var chunk = set[index + 2].Bytes;
            if (chunk[0] != (live | 0x41)) return;
            name.Append(Encoding.Unicode.GetString(chunk, 2, Math.Min(15, nameLength - name.Length) * 2));
        }
        var fileName = name.ToString();
        var cluster = U32(stream, 20);
        var length = I64(stream, 24);
        var initialized = I64(stream, 8);
        var contiguous = (stream[1] & 2) != 0;
        if (!IsValidName(fileName) || length < 0) return;
        var removed = live == 0 || directory.Deleted;
        var validLength = initialized >= 0 && length >= initialized && length <= _clusterCount * ClusterSize;
        var validCluster = ValidCluster(cluster);
        if ((U16(primary, 4) & 16) != 0)
        {
            if (validLength && validCluster && length > 0)
                (removed ? deleted : pending).Enqueue(new DirectoryEntry(Path.Join(directory.Path, fileName), cluster, length, contiguous, removed));
            return;
        }
        if (!removed) return;

        RecoveryRun[] runs = [];
        var estimated = false;
        if (validLength && initialized != 0 && validCluster)
        {
            if (contiguous)
                runs = [new RecoveryRun(ClusterOffset(cluster), Math.Min(initialized, (_clusterCount + 2 - cluster) * ClusterSize), cluster)];
            else
            {
                runs = MapChain(cluster, length, ct, out var complete).ToArray();
                estimated = !complete;
            }
        }
        AddFile(files, fileName, directory.Path, length, ReadDate(U32(primary, 12), primary[23]), estimated, set, runs,
            validLength ? initialized : null, ct);
    }

    private static bool VerifyExFatChecksum(List<DirectorySlot> set)
    {
        ushort checksum = 0;
        for (var slot = 0; slot < set.Count; slot++)
        {
            var bytes = set[slot].Bytes;
            for (var i = 0; i < bytes.Length; i++)
            {
                if (slot == 0 && i is 2 or 3) continue;
                // Deletion clears InUse in each slot without changing the saved checksum.
                var value = i == 0 ? bytes[i] | 0x80 : bytes[i];
                checksum = (ushort)(((checksum >> 1) | (checksum << 15)) + value);
            }
        }
        return checksum == U16(set[0].Bytes, 2);
    }

    private void ScanFat(DirectoryEntry directory, Queue<DirectoryEntry> pending, Queue<DirectoryEntry> removedDirectories, List<RecoveryEntry> files,
        CancellationToken ct)
    {
        var names = new List<DirectorySlot>(20);
        foreach (var slot in Slots(directory, ct))
        {
            var entry = slot.Bytes;
            if (entry[11] == 0x0F)
            {
                if (names.Count == 20) names.Clear();
                names.Add(slot);
                continue;
            }
            if ((entry[11] & 8) == 0 && entry[0] != (byte)'.')
                ReadFatEntry(slot, names, directory, pending, removedDirectories, files, ct);
            names.Clear();
        }
    }

    private void ReadFatEntry(DirectorySlot slot, List<DirectorySlot> names, DirectoryEntry directory,
        Queue<DirectoryEntry> pending, Queue<DirectoryEntry> removedDirectories, List<RecoveryEntry> files, CancellationToken ct)
    {
        var entry = slot.Bytes;
        var deleted = entry[0] == 0xE5;
        var removed = deleted || directory.Deleted;
        var longName = ReadFatName(names, entry, deleted);
        var name = longName ?? DecodeShortName(entry, deleted);
        if (!IsValidName(name)) return;
        var cluster = U16(entry, 26) | (_fatBits == 32 ? (U16(entry, 20) & 0xFFF) << 16 : 0);
        if ((entry[11] & 16) != 0)
        {
            if (ValidCluster(cluster))
                (removed ? removedDirectories : pending).Enqueue(new DirectoryEntry(Path.Join(directory.Path, name), cluster,
                    removed ? ClusterSize : 0, false, removed));
            return;
        }
        if (!removed) return;
        long length = U32(entry, 28);
        RecoveryRun[] runs = length == 0 || !ValidCluster(cluster) ? [] :
            [new RecoveryRun(ClusterOffset(cluster), Math.Min(length, (_clusterCount + 2 - cluster) * ClusterSize), cluster)];
        if (longName is null) names.Clear();
        names.Add(slot);
        AddFile(files, name, directory.Path, length, ReadDate(U32(entry, 22)), length > ClusterSize, names, runs, length, ct);
    }

    private static string? ReadFatName(List<DirectorySlot> slots, byte[] entry, bool deleted)
    {
        if (slots.Count == 0) return null;
        var checksum = slots[^1].Bytes[13];
        if (deleted ? !Enumerable.Range(1, 255).Any(first => FatNameChecksum(entry, (byte)first) == checksum)
                    : FatNameChecksum(entry, entry[0]) != checksum)
            return null;
        var name = new StringBuilder(slots.Count * 13);
        var ended = false;
        for (var index = slots.Count - 1; index >= 0; index--)
        {
            var part = slots[index].Bytes;
            var order = slots.Count - index;
            var expected = deleted ? 0xE5 : order | (index == 0 ? 0x40 : 0);
            if (part[0] != expected || part[12] != 0 || part[13] != checksum || U16(part, 26) != 0) return null;
            foreach (var (start, length) in FatNameFields)
            {
                for (var offset = start; offset < start + length; offset += 2)
                {
                    var value = U16(part, offset);
                    if (value == 0) { if (ended) return null; ended = true; }
                    else if (ended) { if (value != 0xFFFF) return null; }
                    else name.Append((char)value);
                }
            }
        }
        return name.Length is > 0 and <= 255 ? name.ToString() : null;
    }

    private static readonly (int Start, int Length)[] FatNameFields = [(1, 10), (14, 12), (28, 4)];

    private static byte FatNameChecksum(byte[] entry, byte first)
    {
        var sum = first;
        for (var i = 1; i < 11; i++) sum = (byte)(((sum >> 1) | (sum << 7)) + entry[i]);
        return sum;
    }

    private string DecodeShortName(byte[] entry, bool deleted)
    {
        Span<byte> dosName = stackalloc byte[8];
        entry.AsSpan(0, 8).CopyTo(dosName);
        if (deleted) dosName[0] = (byte)'_';
        else if (dosName[0] == 5) dosName[0] = 0xE5;
        var prefix = _shortNames.GetString(dosName).TrimEnd(' ');
        var extension = _shortNames.GetString(entry, 8, 3).TrimEnd(' ');
        if (prefix.Length == 0) return "";
        if ((entry[12] & 8) != 0) prefix = prefix.ToLowerInvariant();
        if ((entry[12] & 16) != 0) extension = extension.ToLowerInvariant();
        return extension.Length == 0 ? prefix : $"{prefix}.{extension}";
    }

    private void AddFile(List<RecoveryEntry> files, string name, string folder, long length, DateTime? modified,
        bool estimated, List<DirectorySlot> slots, RecoveryRun[] runs, long? initialized, CancellationToken ct)
    {
        var ranges = slots.Select(slot => new RecoveryRange(slot.Offset, 32)).ToArray();
        var signature = SHA256.HashData(slots.SelectMany(slot => slot.Bytes).ToArray());
        var item = new DiskRecoveryItem(files.Count, name, folder, length, modified, estimated)
            { AvailableBytes = initialized is null ? null : length };
        files.Add(Assess(new RecoveryEntry(item, ranges, signature, runs, initialized.GetValueOrDefault()), ct));
    }

    private static DateTime? ReadDate(uint dos, byte zone = 0)
    {
        var year = 1980 + (int)(dos >> 25);
        var month = (int)((dos >> 21) & 15);
        var day = (int)((dos >> 16) & 31);
        var hour = (int)((dos >> 11) & 31);
        var minute = (int)((dos >> 5) & 63);
        var second = (int)(dos & 31) * 2;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || second > 59) return null;
        var date = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        if ((zone & 0x80) == 0) return date;
        return DateTime.SpecifyKind(date.AddMinutes(((sbyte)(zone << 1) >> 1) * -15), DateTimeKind.Utc);
    }

    private IEnumerable<DirectorySlot> Slots(DirectoryEntry directory, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        IEnumerable<RecoveryRun> runs = directory.Cluster == 0
            ? [new RecoveryRun(_rootOffset, _rootLength, -1)] : DirectoryRuns(directory);
        foreach (var run in runs)
        {
            if (directory.Deleted && CountFreeClusters(run.Cluster, 1, fresh: false, ct) != 1) yield break;
            for (long offset = 0; offset < run.Length;)
            {
                ct.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, run.Length - offset);
                Volume.Read(run.Offset + offset, buffer, 0, count);
                for (var start = 0; start + 32 <= count; start += 32)
                {
                    if (buffer[start] == 0) yield break;
                    yield return new DirectorySlot(run.Offset + offset + start, buffer.AsSpan(start, 32).ToArray());
                }
                offset += count;
            }
        }
    }

    private IEnumerable<RecoveryRun> DirectoryRuns(DirectoryEntry directory)
    {
        var cluster = directory.Cluster;
        var remaining = directory.Length == 0 ? _clusterCount * ClusterSize : directory.Length;
        var visited = new HashSet<long>();
        while (remaining > 0 && ValidCluster(cluster) && visited.Add(cluster))
        {
            var count = Math.Min(ClusterSize, remaining);
            yield return new RecoveryRun(ClusterOffset(cluster), count, cluster);
            remaining -= count;
            if (remaining > 0) cluster = directory.Contiguous ? cluster + 1 : FatEntry(cluster);
        }
    }

    private List<RecoveryRun> MapChain(long cluster, long length, CancellationToken ct, out bool complete)
    {
        var runs = new List<RecoveryRun>();
        var clusters = ToClusters(length);
        var visited = new HashSet<long>();
        complete = false;
        while (clusters > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (!ValidCluster(cluster) || !visited.Add(cluster)) break;
            if (runs.Count != 0 && runs[^1].Cluster + runs[^1].Length / ClusterSize == cluster)
                runs[^1] = runs[^1] with { Length = runs[^1].Length + ClusterSize };
            else runs.Add(new RecoveryRun(ClusterOffset(cluster), ClusterSize, cluster));
            var next = FatEntry(cluster);
            if (--clusters == 0) complete = next >= 0xFFFFFFF8;
            cluster = next;
        }
        return runs;
    }

    public void ReadBitmap(CancellationToken ct)
    {
        if (!_exFat) return;
        foreach (var slot in Slots(new DirectoryEntry("", _rootCluster, 0, false), ct))
        {
            if (slot.Bytes[0] != 0x81 || (slot.Bytes[1] & 1) != _activeFat) continue;
            var size = I64(slot.Bytes, 24);
            if (size != (_clusterCount + 7) / 8) break;
            var bitmap = MapChain(U32(slot.Bytes, 20), size, ct, out var complete);
            if (complete) { _bitmap = bitmap; return; }
            break;
        }
        throw new InvalidDataException("The exFAT allocation bitmap cannot be read.");
    }

    internal override long CountFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
        Span<bool> freeMap = default)
    {
        if (count == 0) return 0;
        long free = 0;
        if (!_exFat)
        {
            while (count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var block = Math.Min(count, (_allocation.Length - 4L) * 8 / _fatBits);
                var firstByte = cluster * _fatBits / 8;
                var endByte = (cluster + block - 1) * _fatBits / 8 + (_fatBits == 32 ? 4 : 2);
                if (endByte > _fatLength) return free;
                Volume.Read(_fatOffset + firstByte, _allocation, 0, (int)(endByte - firstByte));
                for (var index = 0; index < block; index++)
                {
                    var current = cluster + index;
                    var clear = DecodeFatEntry(_allocation, current, (int)(current * _fatBits / 8 - firstByte)) == 0;
                    if (!freeMap.IsEmpty) freeMap[index] = clear;
                    if (clear) free++;
                }
                if (!freeMap.IsEmpty) freeMap = freeMap[(int)block..];
                count -= block;
                cluster += block;
            }
            return free;
        }

        var bit = cluster - 2;
        var skip = bit / 8;
        foreach (var run in _bitmap ?? throw new InvalidOperationException("The allocation bitmap has not been opened."))
        {
            if (skip >= run.Length) { skip -= run.Length; continue; }
            var firstBit = (int)(bit % 8);
            while (count > 0 && skip < run.Length)
            {
                ct.ThrowIfCancellationRequested();
                var available = Math.Min(count, Math.Min(run.Length - skip, _allocation.Length) * 8 - firstBit);
                var bytes = (int)((firstBit + available + 7) / 8);
                Volume.Read(run.Offset + skip, _allocation, 0, bytes);
                var statuses = freeMap.IsEmpty ? default : freeMap[..(int)available];
                free += CountClearBits(_allocation, firstBit, available, statuses);
                freeMap = freeMap[statuses.Length..];
                count -= available;
                skip += bytes;
                firstBit = 0;
            }
            if (count == 0) return free;
            skip = bit = 0;
        }
        return free;
    }

    private long FatEntry(long cluster)
    {
        var relative = cluster * _fatBits / 8;
        var size = _fatBits == 32 ? 4 : 2;
        if (relative > _fatLength - size) return -1;
        Volume.Read(_fatOffset + relative, _fatEntry, 0, size);
        return DecodeFatEntry(_fatEntry, cluster, 0);
    }

    private long DecodeFatEntry(byte[] bytes, long cluster, int offset) => _fatBits switch
        {
            12 => (U16(bytes, offset) >> ((int)(cluster & 1) * 4)) & 0xFFF,
            16 => U16(bytes, offset),
            _ => U32(bytes, offset) & (_exFat ? uint.MaxValue : 0x0FFFFFFF)
        };

    private bool ValidCluster(long cluster) => cluster >= 2 && cluster - 2 < _clusterCount;
    private long ClusterOffset(long cluster) => _dataOffset + (cluster - 2) * ClusterSize;
    private long ToClusters(long bytes) => (bytes + ClusterSize - 1) / ClusterSize;

    private sealed record DirectoryEntry(string Path, long Cluster, long Length, bool Contiguous, bool Deleted = false);
    private sealed record DirectorySlot(long Offset, byte[] Bytes);
}
