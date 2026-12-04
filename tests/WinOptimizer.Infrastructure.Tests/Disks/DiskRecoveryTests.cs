using System.Buffers.Binary;
using System.Text;
using WinOptimizer.Core.Features.Disks;
using WinOptimizer.Infrastructure.Features.Disks;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Disks;

public sealed class DiskRecoveryTests : IDisposable
{
    private const int Sector = 512;
    private const int Record = 1024;
    private const int MftStart = 4;
    private readonly DirectoryInfo _destination = Directory.CreateTempSubdirectory("win-optimizer-recovery-");
    private readonly ProgressRecorder _progress = new();

    [Fact]
    public void NtfsScanListsOnlyDeletedFilesAndResolvesOriginalFolders()
    {
        var image = CreateNtfs();
        var files = new NtfsRecovery(image, image.Boot).Scan(_progress, default);

        Assert.Equal(["résumé.txt", "picture.jpg", "orphan.txt"], files.Select(entry => entry.Item.Name));
        Assert.Equal(["Documents", "Documents", null], files.Select(entry => entry.Item.Folder));
        Assert.Equal([600L, 1028L, 0L], files.Select(entry => entry.Item.Size));
        Assert.Empty(_destination.EnumerateFileSystemInfos());
        Assert.Equal(100, _progress.Values[^1]);
    }

    [Fact]
    public void NtfsKeepsDesktopFilesWithReusedClustersOrNoDataStream()
    {
        var image = CreateNtfs();
        AddRecord(24, 7, 3, image.Bytes, NameAttribute("Desktop", 5, 1));
        AddRecord(27, 1, 0, image.Bytes, NameAttribute("missing.txt", 24, 7, size: 800));
        image.Allocated.Add(100);

        var ntfs = new NtfsRecovery(image, image.Boot);
        var files = ntfs.Scan(_progress, default);
        var desktop = files.Where(entry => entry.Item.Folder == "Desktop").ToArray();

        Assert.Equal(["résumé.txt", "picture.jpg", "missing.txt"], desktop.Select(entry => entry.Item.Name));
        Assert.Equal([100, 50, 0], desktop.Select(entry => entry.Item.HealthPercent));
        Assert.Equal([DiskRecoveryQuality.Complete, DiskRecoveryQuality.Partial, DiskRecoveryQuality.Unavailable],
            desktop.Select(entry => entry.Item.Quality));
        Assert.Equal(516, desktop[1].Item.AvailableBytes);
        Assert.Equal(800, desktop[2].Item.Size);
        var result = DiskFileRecovery.RestoreSelected(ntfs, desktop, _destination.FullName, sameVolume: true, _progress, default, 600);
        Assert.Equal([0], result.Recovered);
        Assert.Equal(["picture.jpg", "missing.txt"], result.Failed.Select(failure => failure.Item.Name));
    }

    [Fact]
    public void RecycleBinListsOriginalDesktopNamesAndCopiesOnlyTheMatchingPayload()
    {
        var bin = _destination.CreateSubdirectory("Bin");
        var source = Path.GetPathRoot(bin.FullName)!;
        var desktop = Path.Join(source, "Users", "Example", "Desktop");
        File.WriteAllBytes(Path.Join(bin.FullName, "$IABC123.txt"), RecycleIndex(Path.Join(desktop, "draft.txt"), 5));
        File.WriteAllBytes(Path.Join(bin.FullName, "$IABC124.txt"), RecycleIndex(Path.Join(desktop, "missing.txt"), 9));
        var payload = Path.Join(bin.FullName, "$RABC123.txt");
        File.WriteAllText(payload, "hello");
        var entries = new List<RecoveryEntry>();

        RecycleBinRecovery.Append(bin.FullName, source, entries, default);

        Assert.All(entries, entry => Assert.Equal(@"Users\Example\Desktop", entry.Item.Folder));
        var available = Assert.Single(entries, entry => entry.Item.Name == "draft.txt");
        Assert.Equal(100, available.Item.HealthPercent);
        var missing = Assert.Single(entries, entry => entry.Item.Name == "missing.txt");
        Assert.Equal(DiskRecoveryQuality.Unavailable, missing.Item.Quality);
        var image = CreateNtfs();
        var ntfs = new NtfsRecovery(image, image.Boot);
        var output = _destination.CreateSubdirectory("Output");
        var result = DiskFileRecovery.RestoreSelected(ntfs, [available], output.FullName, sameVolume: true, _progress, default, 5);
        Assert.Empty(result.Failed);
        Assert.Equal("hello", File.ReadAllText(Path.Join(result.Folder, available.Item.Folder, "draft.txt")));

        File.WriteAllText(payload, "other");
        File.SetLastWriteTimeUtc(payload, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var changed = DiskFileRecovery.RestoreSelected(ntfs, [available], output.FullName, sameVolume: false, _progress, default);
        Assert.Contains("changed", Assert.Single(changed.Failed).Reason);
        Assert.Single(output.EnumerateDirectories());
    }

    [Fact]
    public void EmptiedRecycleBinCanRelinkSurvivingNtfsRecordsToTheDesktop()
    {
        const string source = @"X:\";
        const string sid = "S-1-5-21-1-2-3-1000";
        const string original = @"X:\Users\Example\Desktop\draft.txt";
        var image = CreateNtfs();
        AddRecord(24, 7, 3, image.Bytes, NameAttribute("$Recycle.Bin", 5, 1));
        AddRecord(25, 1, 3, image.Bytes, NameAttribute(sid, 24, 7));
        AddRecord(26, 2, 0, image.Bytes, NameAttribute("$IABC123.txt", 25, 1), Resident(0x80, RecycleIndex(original, 5)));
        AddRecord(27, 1, 0, image.Bytes, NameAttribute("$RABC123.txt", 25, 1), Resident(0x80, "hello"u8));
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);

        RecycleBinRecovery.LinkDeleted(Path.Join("$Recycle.Bin", sid), source, ntfs, entries, default);

        var desktop = Assert.Single(entries, entry => entry.Item.Folder == @"Users\Example\Desktop");
        Assert.Equal("draft.txt", desktop.Item.Name);
        Assert.Equal(0, desktop.Item.Id);
        Assert.Equal(100, desktop.Item.HealthPercent);
        Assert.DoesNotContain(entries, entry => entry.Item.Name.StartsWith("$I"));
        var result = DiskFileRecovery.RestoreSelected(ntfs, [desktop], _destination.FullName, sameVolume: false, _progress, default);
        Assert.Empty(result.Failed);
        Assert.Equal("hello", File.ReadAllText(Path.Join(result.Folder, desktop.Item.Folder, desktop.Item.Name)));
    }

    [Fact]
    public void SameVolumeReadsEverySelectedFileBeforeItCreatesAnyOutput()
    {
        var image = CreateNtfs();
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        image.AfterRead = _ => Assert.Empty(_destination.EnumerateFileSystemInfos());

        var result = DiskFileRecovery.RestoreSelected(ntfs, [entries[0], entries[1]], _destination.FullName,
            sameVolume: true, _progress, default, stagingBudget: 10_000);

        Assert.Equal([0, 1], result.Recovered);
        Assert.Empty(result.Failed);
        var folder = Assert.IsType<string>(result.Folder);
        Assert.Equal(Enumerable.Repeat((byte)0x4C, 600), File.ReadAllBytes(Path.Join(folder, "Documents", "résumé.txt")));
        var expected = Enumerable.Repeat((byte)0x5D, 1024).Concat(Enumerable.Repeat((byte)0x6E, 4));
        Assert.Equal(expected, File.ReadAllBytes(Path.Join(folder, "Documents", "picture.jpg")));
        Assert.Equal(2, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void ReusedClustersAndRecordsProduceFailuresAndKeepCompletedFiles()
    {
        var image = CreateNtfs();
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        image.AfterRead = offset =>
        {
            if (offset == 90 * Sector) image.Allocated.Add(90);
        };
        image.Bytes[MftStart * Sector + 29 * Record + 8] = 1;

        var result = DiskFileRecovery.RestoreSelected(ntfs, entries, _destination.FullName, sameVolume: false, _progress, default);

        Assert.Equal([0], result.Recovered);
        Assert.Equal([1, 2], result.Failed.Select(failure => failure.Item.Id));
        Assert.Contains("reused", result.Failed[0].Reason);
        Assert.Contains("record changed", result.Failed[1].Reason);
        var onlyFile = Assert.Single(Directory.GetFiles(result.Folder!, "*", SearchOption.AllDirectories));
        Assert.EndsWith(@"Documents\résumé.txt", onlyFile, StringComparison.Ordinal);
    }

    [Fact]
    public void MemoryBudgetAndCancellationLeaveNoUnverifiedOutput()
    {
        var image = CreateNtfs();
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);

        Assert.Throws<IOException>(() => DiskFileRecovery.RestoreSelected(ntfs, entries, _destination.FullName,
            sameVolume: true, _progress, default, stagingBudget: 10));
        using var cancel = new CancellationTokenSource();
        image.AfterRead = offset => { if (offset == 100 * Sector) cancel.Cancel(); };
        var result = DiskFileRecovery.RestoreSelected(ntfs, [entries[1]], _destination.FullName, sameVolume: false,
            _progress, cancel.Token);

        Assert.True(result.Cancelled);
        Assert.Empty(result.Recovered);
        Assert.Null(result.Folder);
        Assert.Empty(_destination.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData(12, 128, 1)]
    [InlineData(16, 5000, 32)]
    [InlineData(32, 66526, 520)]
    public void FatListsDeletedEntriesInSubfoldersAndChecksTheirAllocation(int fatBits, int sectors, int fatLength)
    {
        var image = new TestVolume(sectors);
        var bytes = image.Bytes;
        Write16(bytes, 11, Sector);
        bytes[13] = 1;
        Write16(bytes, 14, 1);
        bytes[16] = 1;
        Write16(bytes, 510, 0xAA55);
        var root = (1 + fatLength) * Sector;
        var data = root;
        if (fatBits == 32)
        {
            Write32(bytes, 32, (uint)sectors);
            Write32(bytes, 36, (uint)fatLength);
            Write32(bytes, 44, 2);
            Write32(bytes, Sector + 8, 0x0FFFFFFF);
            Write32(bytes, Sector + 16, 0x0FFFFFFF);
        }
        else
        {
            Write16(bytes, 17, 16);
            Write16(bytes, 19, (ushort)sectors);
            Write16(bytes, 22, (ushort)fatLength);
            data += Sector;
            Write16(bytes, Sector + (fatBits == 12 ? 6 : 8), 0xFFFF);
        }
        "PHOTOS     "u8.CopyTo(bytes.AsSpan(root));
        bytes[root + 11] = 16;
        Write16(bytes, root + 26, 4);
        var directory = data + 2 * Sector;
        "HOLIDAY JPG"u8.CopyTo(bytes.AsSpan(directory));
        bytes[directory] = 0xE5;
        Write16(bytes, directory + 26, 6);
        Write32(bytes, directory + 28, 520);
        bytes.AsSpan(data + 4 * Sector, 520).Fill(42);

        var fat = new FatRecovery(image, image.Boot, Encoding.Latin1);
        var entry = Assert.Single(fat.Scan(_progress, default));
        Assert.Equal("_OLIDAY.JPG", entry.Item.Name);
        Assert.Equal("PHOTOS", entry.Item.Folder);
        Assert.True(entry.Item.IsEstimated);
        Assert.Equal(DiskRecoveryQuality.Estimated, entry.Item.Quality);
        Assert.Equal(100, entry.Item.HealthPercent);
        var result = DiskFileRecovery.RestoreSelected(fat, [entry], _destination.FullName, sameVolume: true,
            _progress, default, 1024);

        Assert.Empty(result.Failed);
        Assert.Equal(Enumerable.Repeat((byte)42, 520),
            File.ReadAllBytes(Path.Join(result.Folder, "PHOTOS", "_OLIDAY.JPG")));

        bytes[root] = 0xE5;
        if (fatBits == 32) Write32(bytes, Sector + 16, 0);
        else Write16(bytes, Sector + (fatBits == 12 ? 6 : 8), 0);
        var deletedFolder = Assert.Single(fat.Scan(_progress, default));
        Assert.Equal("_HOTOS", deletedFolder.Item.Folder);
        Assert.Equal(100, deletedFolder.Item.HealthPercent);
    }

    [Fact]
    public void ExFatRecoversWithTheAllocationBitmapAndReportsReusedClusters()
    {
        var image = new TestVolume(128);
        var bytes = image.Bytes;
        "EXFAT   "u8.CopyTo(bytes.AsSpan(3));
        Write32(bytes, 80, 2);
        Write32(bytes, 84, 1);
        Write32(bytes, 88, 8);
        Write32(bytes, 92, 100);
        Write32(bytes, 96, 2);
        bytes[108] = 9;
        bytes[110] = 1;
        Write16(bytes, 510, 0xAA55);
        Write32(bytes, Sector * 2 + 8, uint.MaxValue);
        Write32(bytes, Sector * 2 + 12, uint.MaxValue);
        var root = 8 * Sector;
        bytes[root] = 0x81;
        Write32(bytes, root + 20, 3);
        Write64(bytes, root + 24, 13);
        bytes[root + Sector] = 3;
        var primary = root + 32;
        bytes[primary] = 0x05;
        bytes[primary + 1] = 2;
        Write32(bytes, primary + 12, (44u << 25) | (3u << 21) | (5u << 16) | (10u << 11));
        bytes[primary + 23] = 0x80;
        var stream = primary + 32;
        bytes[stream] = 0x40;
        bytes[stream + 1] = 3;
        bytes[stream + 3] = 8;
        Write64(bytes, stream + 8, 5);
        Write32(bytes, stream + 20, 5);
        Write64(bytes, stream + 24, 6);
        bytes[stream + 32] = 0x41;
        Encoding.Unicode.GetBytes("test.txt").CopyTo(bytes, stream + 34);
        ushort checksum = 0;
        for (var index = 0; index < 96; index++)
        {
            if (index is 2 or 3) continue;
            checksum = (ushort)(((checksum >> 1) | (checksum << 15)) +
                (index % 32 == 0 ? bytes[primary + index] | 0x80 : bytes[primary + index]));
        }
        Write16(bytes, primary + 2, checksum);
        "abcdeX"u8.CopyTo(bytes.AsSpan(11 * Sector));
        var exFat = new FatRecovery(image, image.Boot, Encoding.Latin1);
        var entry = Assert.Single(exFat.Scan(_progress, default));

        var result = DiskFileRecovery.RestoreSelected(exFat, [entry], _destination.FullName, sameVolume: false, _progress, default);
        var restored = Path.Join(result.Folder, "test.txt");
        Assert.Equal("abcde\0", File.ReadAllText(restored));
        Assert.Equal(new DateTime(2024, 3, 5, 10, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(restored));
        bytes[root + Sector] |= 8;
        Assert.Equal(DiskRecoveryQuality.Partial, Assert.Single(exFat.Scan(_progress, default)).Item.Quality);
        var reused = DiskFileRecovery.RestoreSelected(exFat, [entry], _destination.FullName, sameVolume: false, _progress, default);
        Assert.Contains("reused", Assert.Single(reused.Failed).Reason);
        Assert.Single(_destination.EnumerateDirectories());
    }

    private static TestVolume CreateNtfs()
    {
        var image = new TestVolume(128);
        var bytes = image.Bytes;
        "NTFS    "u8.CopyTo(bytes.AsSpan(3));
        Write16(bytes, 11, Sector);
        bytes[13] = 1;
        Write64(bytes, 48, MftStart);
        bytes[64] = unchecked((byte)-10);

        AddRecord(0, 1, 1, bytes, NonResident(30 * Record, [0x11, 60, MftStart, 0], 60));
        AddRecord(24, 7, 3, bytes, NameAttribute("Documents", 5, 1));
        AddRecord(25, 2, 0, bytes, NameAttribute("résumé.txt", 24, 7), Resident(0x80, Enumerable.Repeat((byte)0x4C, 600).ToArray()));
        AddRecord(26, 2, 0, bytes, NameAttribute("picture.jpg", 24, 7), NonResident(1028, [0x11, 2, 100, 0x11, 1, 0xF6, 0], 3));
        AddRecord(27, 1, 1, bytes, NameAttribute("live.txt", 24, 7), Resident(0x80, "live"u8));
        AddRecord(28, 1, 0, bytes, NameAttribute("torn.txt", 24, 7), Resident(0x80, "torn"u8));
        bytes[MftStart * Sector + 28 * Record + 510] = 0;
        AddRecord(29, 1, 0, bytes, NameAttribute("orphan.txt", 24, 3), Resident(0x80, []));
        bytes.AsSpan(100 * Sector, 1024).Fill(0x5D);
        bytes.AsSpan(90 * Sector, 4).Fill(0x6E);
        return image;
    }

    private static void AddRecord(int index, ushort sequence, ushort flags, byte[] image, params byte[][] attributes)
    {
        var record = new byte[Record];
        "FILE"u8.CopyTo(record);
        Write16(record, 4, 48);
        Write16(record, 6, 3);
        Write16(record, 16, sequence);
        Write16(record, 20, 56);
        Write16(record, 22, flags);
        var offset = 56;
        foreach (var attribute in attributes)
        {
            attribute.CopyTo(record, offset);
            offset += attribute.Length;
        }
        Write32(record, offset, uint.MaxValue);
        Write32(record, 24, (uint)(offset + 8));
        Write32(record, 28, Record);
        Write16(record, 48, 0x34AB);
        for (var sector = 1; sector <= 2; sector++)
        {
            var end = (sector * Sector) - 2;
            record.AsSpan(end, 2).CopyTo(record.AsSpan(48 + sector * 2));
            Write16(record, end, 0x34AB);
        }
        record.CopyTo(image, MftStart * Sector + index * Record);
    }

    private static byte[] NameAttribute(string name, int parent, long sequence, long size = 0)
    {
        var value = new byte[66 + name.Length * 2];
        Write64(value, 0, sequence << 48 | (uint)parent);
        Write64(value, 48, size);
        value[64] = (byte)name.Length;
        value[65] = 1;
        Encoding.Unicode.GetBytes(name).CopyTo(value, 66);
        return Resident(0x30, value);
    }

    private static byte[] RecycleIndex(string original, long size)
    {
        var path = Encoding.Unicode.GetBytes(original + '\0');
        var data = new byte[28 + path.Length];
        Write64(data, 0, 2);
        Write64(data, 8, size);
        Write32(data, 24, (uint)(path.Length / 2));
        path.CopyTo(data, 28);
        return data;
    }

    private static byte[] Resident(uint type, ReadOnlySpan<byte> contents)
    {
        var attribute = new byte[(24 + contents.Length + 7) & ~7];
        Write32(attribute, 0, type);
        Write32(attribute, 4, (uint)attribute.Length);
        Write32(attribute, 16, (uint)contents.Length);
        Write16(attribute, 20, 24);
        contents.CopyTo(attribute.AsSpan(24));
        return attribute;
    }

    private static byte[] NonResident(long length, byte[] runs, int clusters)
    {
        var attribute = new byte[(64 + runs.Length + 7) & ~7];
        Write32(attribute, 0, 0x80);
        Write32(attribute, 4, (uint)attribute.Length);
        attribute[8] = 1;
        Write64(attribute, 24, clusters - 1);
        Write16(attribute, 32, 64);
        Write64(attribute, 40, clusters * Sector);
        Write64(attribute, 48, length);
        Write64(attribute, 56, length);
        runs.CopyTo(attribute, 64);
        return attribute;
    }

    private static void Write16(byte[] data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
    private static void Write32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    private static void Write64(byte[] data, int offset, long value) => BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset), value);

    public void Dispose() => _destination.Delete(recursive: true);

    private sealed class TestVolume(int sectors) : IRecoveryVolume
    {
        public byte[] Bytes { get; } = new byte[sectors * Sector];
        public byte[] Boot => Bytes[..Sector];
        public long Length => Bytes.Length;
        public HashSet<long> Allocated { get; } = [];
        public Action<long>? AfterRead { get; set; }

        public void Read(long offset, byte[] destination, int start, int count)
        {
            Bytes.AsSpan(checked((int)offset), count).CopyTo(destination.AsSpan(start));
            AfterRead?.Invoke(offset);
        }

        public long CountNtfsFreeClusters(long cluster, long count, bool fresh, CancellationToken ct) =>
            count - Allocated.Count(used => used >= cluster && used < cluster + count);
    }

    private sealed class ProgressRecorder : IProgress<int>
    {
        public List<int> Values { get; } = [];
        public void Report(int value) => Values.Add(value);
    }
}
