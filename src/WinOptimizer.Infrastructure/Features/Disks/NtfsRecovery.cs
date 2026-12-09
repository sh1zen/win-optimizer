using System.Security.Cryptography;
using System.Text;
using WinOptimizer.Core.Features.Disks;
using static WinOptimizer.Infrastructure.Features.Disks.RecoveryBinary;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Reads deleted NTFS file records and their surviving unnamed data streams.</summary>
internal sealed class NtfsRecovery : RecoveryFileSystem
{
    private const uint FileName = 0x30;
    private const uint AttributeList = 0x20;
    private const uint Data = 0x80;
    private const ulong RecordMask = 0x0000FFFFFFFFFFFF;
    private const int FirstUserRecord = 24;
    private readonly int _recordSize;
    private readonly long _mftOffset;
    internal override RecoveryClusterLayout ClusterLayout { get; }

    public NtfsRecovery(IRecoveryVolume volume, byte[] boot) : base(volume, GetClusterSize(boot))
    {
        var encoding = (sbyte)boot[64];
        _recordSize = encoding switch
        {
            > 0 => encoding * ClusterSize,
            >= -16 and < 0 => 1 << -encoding,
            _ => 0
        };
        var mftCluster = I64(boot, 48);
        if (_recordSize is < 512 or > 65536 || !System.Numerics.BitOperations.IsPow2(_recordSize) ||
            mftCluster <= 0 || mftCluster >= Volume.Length / ClusterSize)
            throw new InvalidDataException("The selected NTFS volume has invalid file table geometry.");
        _mftOffset = mftCluster * ClusterSize;
        var sectorsPerCluster = ClusterSize / U16(boot, 11);
        var clusters = Math.Min(I64(boot, 40) / sectorsPerCluster, Volume.Length / ClusterSize);
        ClusterLayout = new(0, 0, clusters);
    }

    private static int GetClusterSize(byte[] boot)
    {
        if (!boot.AsSpan(3, 8).SequenceEqual("NTFS    "u8))
            throw new InvalidDataException("The selected volume does not contain a readable NTFS boot sector.");
        var sectors = boot[13] < 128 ? boot[13] : boot[13] >= 244 ? 1 << (256 - boot[13]) : 0;
        var size = U16(boot, 11) * sectors;
        if (size is < 512 or > 2 * 1024 * 1024 || !System.Numerics.BitOperations.IsPow2(size))
            throw new InvalidDataException("The NTFS cluster size is invalid.");
        return size;
    }

    public override List<RecoveryEntry> Scan(IProgress<int> progress, CancellationToken ct)
    {
        var mft = new byte[_recordSize];
        Volume.Read(_mftOffset, mft, 0, mft.Length);
        if (!FixRecord(mft)) throw new InvalidDataException("The NTFS master file table cannot be read.");
        var data = FindAttribute(mft, Data);
        if (!TryReadRuns(data, out var runs, out var tableSize, out var initialized) || runs.Any(run => run.Cluster < 0) ||
            initialized < _recordSize || initialized > Volume.Length || tableSize < initialized)
            throw new InvalidDataException("The NTFS master file table has an invalid cluster map.");
        ExtendTable(mft, runs, initialized, ct);

        var directories = new Dictionary<long, DirectoryRecord>();
        var deleted = new List<(RecoveryEntry Entry, ulong Parent)>();
        var block = new byte[Math.Max(_recordSize, 256 * 1024)];
        var record = new byte[_recordSize];
        var size = initialized - initialized % _recordSize;
        var previousPercent = -1;
        for (long position = 0; position < size;)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(block.Length, size - position);
            ReadMapped(runs, position, block, count);
            for (var start = 0; start < count; start += _recordSize)
            {
                var index = (position + start) / _recordSize;
                var raw = block.AsSpan(start, _recordSize);
                if (!raw.StartsWith("FILE"u8)) continue;
                raw.CopyTo(record);
                if (!FixRecord(record) || I64(record, 32) != 0) continue;
                var flags = U16(record, 22);
                if ((flags & 2) != 0)
                {
                    if (ReadName(record) is { } folder)
                        directories[index] = new DirectoryRecord(U16(record, 16), (flags & 1) != 0, folder);
                    continue;
                }
                if (index < FirstUserRecord || (flags & 1) != 0 || ReadName(record) is not { } name) continue;
                deleted.Add((ReadDeleted(record, raw, runs, size, position + start, deleted.Count, name, ct), name.Parent));
            }
            position += count;
            var percent = (int)(95d * position / size);
            if (percent != previousPercent) progress.Report(previousPercent = percent);
        }

        var paths = new Dictionary<ulong, string?>();
        var result = new List<RecoveryEntry>(deleted.Count);
        var indexInCatalog = 0;
        foreach (var (entry, parent) in deleted)
        {
            ct.ThrowIfCancellationRequested();
            var assessed = Assess(entry, ct);
            result.Add(assessed with { Item = assessed.Item with { Folder = ResolveFolder(parent, directories, paths) } });
            var percent = 95 + (int)(4d * ++indexInCatalog / deleted.Count);
            if (percent > previousPercent) progress.Report(previousPercent = percent);
        }
        progress.Report(100);
        return result;
    }

    private RecoveryEntry ReadDeleted(byte[] record, ReadOnlySpan<byte> raw, List<RecoveryRun> table, long tableSize,
        long offset, int id, NameRecord name, CancellationToken ct)
    {
        var item = new DiskRecoveryItem(id, name.Name, null, name.Size, name.Modified, false);
        RecoveryEntry WithoutData() => new(item with { AvailableBytes = null }, [], [], [], 0);

        // Reparse, encrypted and compressed data need a different reader.
        if ((name.Flags & (0x400 | 0x800 | 0x4000)) != 0)
            return WithoutData();
        var attribute = FindAttribute(record, Data);
        if (!attribute.IsEmpty && (U16(attribute, 12) & 0x40FF) != 0) return WithoutData();
        RecoveryRange[]? ranges = null;
        byte[]? signature = null;
        var residentOffset = -1;
        long length = 0;
        long initialized = 0;
        List<RecoveryRun> runs = [];
        var found = !attribute.IsEmpty;
        long nextVcn = 0;
        if (found)
        {
            if (attribute[8] == 0)
            {
                if (!TryReadResidentData(attribute, record, out residentOffset, out length)) return WithoutData();
                initialized = length;
            }
            else
            {
                if (!TryReadRuns(attribute, out runs, out length, out initialized)) return WithoutData();
                nextVcn = I64(attribute, 24) + 1;
            }
        }

        if (!found || residentOffset < 0 && nextVcn * ClusterSize < initialized)
        {
            var list = ResidentValue(FindAttribute(record, AttributeList)).ToArray();
            if (list.Length != 0)
            {
                var extensionRaw = new byte[_recordSize];
                var extension = new byte[_recordSize];
                var evidence = new List<RecoveryRange>();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var part in DataExtents(list))
                {
                    if (part.Vcn < nextVcn) continue;
                    if (part.Vcn != nextVcn) break;
                    ct.ThrowIfCancellationRequested();
                    var index = (long)(part.Reference & RecordMask);
                    if (index < FirstUserRecord || index >= tableSize / _recordSize) break;
                    var recordOffset = index * _recordSize;
                    ReadMapped(table, recordOffset, extensionRaw, extensionRaw.Length);
                    extensionRaw.CopyTo(extension, 0);
                    if (!FixRecord(extension) || (U16(extension, 22) & 3) != 0 ||
                        !MatchesDeletedSequence(U16(extension, 16), (ushort)(part.Reference >> 48))) break;
                    var parent = (ulong)I64(extension, 32);
                    if ((long)(parent & RecordMask) != offset / _recordSize ||
                        !MatchesDeletedSequence(U16(record, 16), (ushort)(parent >> 48))) break;
                    var data = FindAttribute(extension, Data, part.Vcn, part.Vcn == 0 ? part.Instance : null);
                    if (data.IsEmpty || (U16(data, 12) & 0x40FF) != 0) break;
                    if (data[8] == 0)
                    {
                        if (!TryReadResidentData(data, extension, out residentOffset, out length)) break;
                        // Keep the resident record first so restore can apply fixups to it.
                        hash.AppendData(extensionRaw);
                        evidence.AddRange(MapRecord(table, recordOffset));
                        initialized = length;
                        found = true;
                        break;
                    }
                    if (!TryReadRuns(data, out var extra, out var size, out var valid)) break;
                    if (!found)
                    {
                        length = size;
                        initialized = valid;
                        found = true;
                    }
                    runs.AddRange(extra);
                    evidence.AddRange(MapRecord(table, recordOffset));
                    hash.AppendData(extensionRaw);
                    nextVcn = I64(data, 24) + 1;
                    if (nextVcn * ClusterSize >= initialized) break;
                }
                evidence.AddRange(MapRecord(table, offset));
                ranges = evidence.ToArray();
                hash.AppendData(raw);
                signature = hash.GetHashAndReset();
            }
        }
        if (!found) return WithoutData();
        item = item with { Size = length, AvailableBytes = length };
        return new RecoveryEntry(item, ranges ?? MapRecord(table, offset), signature ?? SHA256.HashData(raw),
            runs.ToArray(), initialized, residentOffset >= 0 ? new RecoveryResidentData(residentOffset, _recordSize) : null);
    }

    private static bool TryReadResidentData(ReadOnlySpan<byte> attribute, ReadOnlySpan<byte> record,
        out int offset, out long length)
    {
        offset = -1;
        length = 0;
        if (attribute.Length < 24) return false;
        var start = U16(attribute, 20);
        var size = U32(attribute, 16);
        if (start < 24 || start > attribute.Length || size > attribute.Length - start ||
            !record.Overlaps(attribute, out offset))
            return false;
        offset += start;
        length = size;
        return true;
    }

    private static IEnumerable<(long Vcn, ulong Reference, ushort Instance)> DataExtents(byte[] list)
    {
        for (var offset = 0; offset <= list.Length - 26;)
        {
            var length = U16(list, offset + 4);
            if (length < 26 || length > list.Length - offset) yield break;
            if (U32(list, offset) == Data && list[offset + 6] == 0)
                yield return (I64(list, offset + 8), (ulong)I64(list, offset + 16), U16(list, offset + 24));
            offset += length;
        }
    }

    private void ExtendTable(byte[] record, List<RecoveryRun> runs, long size, CancellationToken ct)
    {
        var mappedSize = runs.Sum(run => run.Length);
        if (mappedSize >= size) return;
        var attribute = FindAttribute(record, AttributeList);
        if (attribute.IsEmpty) throw new InvalidDataException("The NTFS master file table is incomplete.");
        byte[] list;
        if (attribute[8] == 0) list = ResidentValue(attribute).ToArray();
        else
        {
            if (!TryReadRuns(attribute, out var listRuns, out var length, out var initialized) ||
                length != initialized || length > 16 * 1024 * 1024)
                throw new InvalidDataException("The NTFS file table attribute list is invalid.");
            list = new byte[(int)length];
            ReadMapped(listRuns, 0, list, list.Length);
        }
        var extension = new byte[_recordSize];
        foreach (var part in DataExtents(list))
        {
            if (mappedSize >= size) break;
            ct.ThrowIfCancellationRequested();
            if (part.Vcn <= 0) continue;
            var index = (long)(part.Reference & RecordMask);
            if (index >= mappedSize / _recordSize || part.Vcn != mappedSize / ClusterSize) break;
            ReadMapped(runs, index * _recordSize, extension, extension.Length);
            if (!FixRecord(extension) || (U16(extension, 22) & 1) == 0 || U16(extension, 16) != part.Reference >> 48)
                break;
            var data = FindAttribute(extension, Data, part.Vcn);
            if (!TryReadRuns(data, out var extra, out _, out _) || extra.Any(run => run.Cluster < 0)) break;
            runs.AddRange(extra);
            mappedSize += extra.Sum(run => run.Length);
        }
        if (mappedSize < size) throw new InvalidDataException("The NTFS master file table is incomplete. Check the source volume.");
    }

    private bool TryReadRuns(ReadOnlySpan<byte> attribute, out List<RecoveryRun> runs, out long size, out long initialized)
    {
        runs = [];
        size = initialized = 0;
        if (attribute.Length < 64 || attribute[8] != 1) return false;
        var first = I64(attribute, 16);
        var last = I64(attribute, 24);
        var offset = (int)U16(attribute, 32);
        size = I64(attribute, 48);
        initialized = I64(attribute, 56);
        var clusterCount = Volume.Length / ClusterSize;
        if (first < 0 || last < first || last >= long.MaxValue / ClusterSize || offset < 64 ||
            first == 0 && (initialized < 0 || size < initialized))
            return false;
        long lcn = 0;
        var virtualCluster = first;
        while (offset < attribute.Length)
        {
            var header = attribute[offset++];
            if (header == 0) return virtualCluster - 1 == last;
            var lengthBytes = header & 0xF;
            var offsetBytes = header >> 4;
            if (lengthBytes is 0 or > 8 || offsetBytes > 8 || lengthBytes + offsetBytes > attribute.Length - offset)
                return false;
            var count = ReadInteger(attribute.Slice(offset, lengthBytes), signed: false);
            offset += lengthBytes;
            if (count <= 0 || last - virtualCluster < count - 1 || count > long.MaxValue / ClusterSize ||
                virtualCluster > long.MaxValue - count)
                return false;
            if (offsetBytes == 0) runs.Add(new RecoveryRun(-1, count * ClusterSize, -1));
            else
            {
                var delta = ReadInteger(attribute.Slice(offset, offsetBytes), signed: true);
                if (delta < -lcn || delta >= clusterCount - lcn) return false;
                lcn += delta;
                if (count > clusterCount - lcn) return false;
                runs.Add(new RecoveryRun(lcn * ClusterSize, count * ClusterSize, lcn));
            }
            offset += offsetBytes;
            virtualCluster += count;
        }
        return false;
    }

    private static long ReadInteger(ReadOnlySpan<byte> bytes, bool signed)
    {
        long value = signed && bytes[^1] >= 128 ? -1 : 0;
        for (var i = bytes.Length - 1; i >= 0; i--) value = (value << 8) | bytes[i];
        return value;
    }

    private static NameRecord? ReadName(ReadOnlySpan<byte> record)
    {
        NameRecord? best = null;
        var used = (int)U32(record, 24);
        for (var offset = (int)U16(record, 20); offset <= used - 16;)
        {
            var type = U32(record, offset);
            var length = (int)U32(record, offset + 4);
            if (length < 16 || length > used - offset || type == uint.MaxValue) break;
            var attribute = record.Slice(offset, length);
            if (type == FileName)
            {
                var value = ResidentValue(attribute);
                if (value.Length >= 66 && value[64] != 0 && value[64] * 2 <= value.Length - 66)
                {
                    var name = Encoding.Unicode.GetString(value.Slice(66, value[64] * 2));
                    var nameSpace = value[65];
                    if (nameSpace <= 3 && IsValidName(name) && (best is null || best.Namespace == 2 && nameSpace != 2))
                    {
                        var date = I64(value, 16);
                        best = new NameRecord(name, (ulong)I64(value, 0), U32(value, 56), nameSpace, Math.Max(0, I64(value, 48)),
                            date is > 0 and <= 2650467743999999999 ? DateTime.FromFileTimeUtc(date) : null);
                    }
                }
            }
            offset += length;
        }
        return best;
    }

    private static string? ResolveFolder(ulong parent, Dictionary<long, DirectoryRecord> directories,
        Dictionary<ulong, string?> cache)
    {
        if (cache.TryGetValue(parent, out var cached)) return cached;
        var pending = new List<(ulong Reference, string Name)>();
        string? path = null;
        while (pending.Count < 256)
        {
            var index = (long)(parent & RecordMask);
            if (index == 5) { path = ""; break; }
            if (cache.TryGetValue(parent, out path)) break;
            if (!directories.TryGetValue(index, out var directory)) break;
            var sequence = (ushort)(parent >> 48);
            if (directory.InUse ? directory.Sequence != sequence : !MatchesDeletedSequence(directory.Sequence, sequence)) break;
            pending.Add((parent, directory.Name.Name));
            parent = directory.Name.Parent;
        }
        for (var i = pending.Count - 1; i >= 0; i--)
        {
            var (reference, name) = pending[i];
            path = path is null ? null : Path.Join(path, name);
            cache[reference] = path;
        }
        return path;
    }

    private static bool MatchesDeletedSequence(ushort actual, ushort reference) =>
        actual == reference || actual == (reference == ushort.MaxValue ? 1 : reference + 1);

    internal static bool FixRecord(Span<byte> record)
    {
        if (record.Length < 512 || !record.StartsWith("FILE"u8)) return false;
        var offset = U16(record, 4);
        var count = U16(record, 6);
        if (offset < 8 || offset + count * 2 > 510 || count != record.Length / 512 + 1) return false;
        var sequence = record.Slice(offset, 2);
        for (var index = 1; index < count; index++)
        {
            var end = record.Slice(index * 512 - 2, 2);
            if (!end.SequenceEqual(sequence)) return false;
            record.Slice(offset + index * 2, 2).CopyTo(end);
        }
        var used = U32(record, 24);
        return used <= record.Length && U16(record, 20) >= offset + count * 2 && U16(record, 20) < used;
    }

    private static ReadOnlySpan<byte> FindAttribute(ReadOnlySpan<byte> record, uint type, long startCluster = 0,
        ushort? instance = null)
    {
        var used = (int)U32(record, 24);
        for (var offset = (int)U16(record, 20); offset <= used - 16;)
        {
            var current = U32(record, offset);
            var size = (int)U32(record, offset + 4);
            if (current == uint.MaxValue || size < 16 || size > used - offset) break;
            var attribute = record.Slice(offset, size);
            if (current == type && attribute[9] == 0 && (!instance.HasValue || U16(attribute, 14) == instance) &&
                (attribute[8] == 0 ? startCluster == 0 : size >= 64 && attribute[8] == 1 && I64(attribute, 16) == startCluster))
                return attribute;
            offset += size;
        }
        return [];
    }

    private static ReadOnlySpan<byte> ResidentValue(ReadOnlySpan<byte> attribute)
    {
        if (attribute.Length < 24 || attribute[8] != 0) return [];
        var length = U32(attribute, 16);
        var offset = U16(attribute, 20);
        return offset >= 24 && offset <= attribute.Length && length <= attribute.Length - offset
            ? attribute.Slice(offset, (int)length) : [];
    }

    private void ReadMapped(List<RecoveryRun> runs, long offset, byte[] destination, int count)
    {
        var copied = 0;
        foreach (var range in Map(runs, offset, count))
        {
            Volume.Read(range.Offset, destination, copied, range.Length);
            copied += range.Length;
        }
    }

    private RecoveryRange[] MapRecord(List<RecoveryRun> runs, long offset) => Map(runs, offset, _recordSize).ToArray();

    private static IEnumerable<RecoveryRange> Map(List<RecoveryRun> runs, long offset, int count)
    {
        foreach (var run in runs)
        {
            if (offset >= run.Length) { offset -= run.Length; continue; }
            if (run.Offset < 0) break;
            var length = (int)Math.Min(count, run.Length - offset);
            yield return new RecoveryRange(run.Offset + offset, length);
            count -= length;
            if (count == 0) yield break;
            offset = 0;
        }
        throw new InvalidDataException("The NTFS file table cluster map is incomplete.");
    }

    internal override long CountFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
        Span<bool> freeMap = default) => Volume.CountNtfsFreeClusters(cluster, count, fresh, ct, freeMap);

    private sealed record NameRecord(string Name, ulong Parent, uint Flags, byte Namespace, long Size, DateTime? Modified);
    private sealed record DirectoryRecord(ushort Sequence, bool InUse, NameRecord Name);
}
