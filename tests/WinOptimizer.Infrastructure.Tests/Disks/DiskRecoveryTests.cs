using System.Buffers.Binary;
using System.IO.Compression;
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
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVChTY2AYBSAAAAEIAAGpU3sNAAAAAElFTkSuQmCC");
    private readonly DirectoryInfo _destination = Directory.CreateTempSubdirectory("win-optimizer-recovery-");
    private readonly ProgressRecorder _progress = new();

    [Theory]
    [InlineData(0, 2048)]
    [InlineData(3, 2042)]
    [InlineData(7, 3)]
    public void AllocationMapMatchesFreeClusterCountAndBitOrder(int start, int count)
    {
        var bitmap = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        var expected = Enumerable.Range(start, count)
            .Select(bit => (bitmap[bit / 8] & (1 << (bit % 8))) == 0).ToArray();
        var map = expected.Select(clear => !clear).ToArray();

        var free = RecoveryBinary.CountClearBits(bitmap, start, count, map);

        Assert.Equal(expected, map);
        Assert.Equal(expected.LongCount(clear => clear), free);
        Assert.Equal(RecoveryBinary.CountClearBits(bitmap, start, count), free);
    }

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
    public void NtfsScansDeletedRecordsInAFragmentedMasterFileTable()
    {
        var image = CreateNtfs();
        AddRecord(0, 1, 1, image.Bytes, DataExtentList((0, 0, 1, 0), (52, 1, 1, 0)),
            NonResident(30 * Record, [0x11, 52, MftStart, 0], 52));
        AddRecord(1, 1, 1, image.Bytes, 1L << 48, NonResident(0, [0x11, 8, 70, 0], 8, firstVcn: 52));
        image.Bytes.AsSpan((MftStart + 52) * Sector, 8 * Sector).CopyTo(image.Bytes.AsSpan(70 * Sector));

        var files = new NtfsRecovery(image, image.Boot).Scan(_progress, default);

        Assert.Equal(["résumé.txt", "picture.jpg", "orphan.txt"], files.Select(entry => entry.Item.Name));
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

    [Theory]
    [InlineData(9, 0, 26, true)]
    [InlineData(10, 0, 26, true)]
    [InlineData(11, 0, 26, false)]
    [InlineData(9, 1, 26, false)]
    [InlineData(9, 0, 29, false)]
    public void NtfsMatchesFragmentedDataToTheDeletedFileAndRechecksTheExtentOnRestore(
        ushort sequence, ushort flags, int baseIndex, bool complete)
    {
        var image = CreateNtfs();
        var first = NonResident(600, [0x11, 1, 100, 0], 1);
        var second = NonResident(0, [0x11, 1, 90, 0], 1, firstVcn: 1);
        AddRecord(26, 2, 0, image.Bytes, NameAttribute("split.bin", 24, 7),
            DataExtentList((0, 26, 1, 0), (1, 27, 9, 0)), first);
        AddRecord(27, sequence, flags, image.Bytes, (1L << 48) | (uint)baseIndex, second);
        image.Bytes.AsSpan(90 * Sector, 88).Fill(0x6E);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entry = Assert.Single(ntfs.Scan(_progress, default), entry => entry.Item.Name == "split.bin");

        Assert.Equal(complete ? 600 : 512, entry.Item.AvailableBytes);
        Assert.Equal(complete, entry.Item.CanRestore);
        if (!complete) return;

        using var output = new MemoryStream();
        ntfs.ReadFile(entry, output.Write, new byte[Sector], default);
        Assert.Equal(Enumerable.Repeat((byte)0x5D, 512).Concat(Enumerable.Repeat((byte)0x6E, 88)), output.ToArray());
        image.Bytes[MftStart * Sector + 27 * Record + 8] ^= 1;
        Assert.Throws<IOException>(() => ntfs.ReadFile(entry, output.Write, new byte[Sector], default));
    }

    [Fact]
    public void NtfsFindsResidentDataInAnExtensionRecordAndChecksTheBaseRecord()
    {
        var image = CreateNtfs();
        var contents = Enumerable.Repeat((byte)0x2E, 600).ToArray();
        var resident = Resident(0x80, contents);
        Write16(resident, 14, 3);
        AddRecord(26, 2, 0, image.Bytes, NameAttribute("external.txt", 24, 7), DataExtentList((0, 27, 9, 3)));
        AddRecord(27, 9, 0, image.Bytes, (1L << 48) | 26, resident);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entry = Assert.Single(ntfs.Scan(_progress, default), entry => entry.Item.Name == "external.txt");

        Assert.True(entry.Item.CanRestore);
        using var output = new MemoryStream();
        ntfs.ReadFile(entry, output.Write, new byte[Sector], default);
        Assert.Equal(contents, output.ToArray());
        image.Bytes[MftStart * Sector + 26 * Record + 8] ^= 1;
        Assert.Throws<IOException>(() => ntfs.ReadFile(entry, output.Write, new byte[Sector], default));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptiedRecycleBinSuppressesUnusableIndexesAndKeepsRealFilesAndUnmatchedPayloads(bool knownAccount)
    {
        const string source = @"X:\";
        const string sid = "S-1-5-21-1-2-3-1000";
        var image = CreateNtfs();
        AddRecord(24, 7, 3, image.Bytes, NameAttribute("$Recycle.Bin", 5, 1));
        AddRecord(25, 1, 3, image.Bytes, NameAttribute(sid, 24, 7));
        AddRecord(26, 2, 0, image.Bytes, NameAttribute("$IBROKEN.txt", 25, 1), Resident(0x80, new byte[32]));
        AddRecord(27, 1, 0, image.Bytes, NameAttribute("$IMISSING.txt", 25, 1),
            Resident(0x80, RecycleIndex(@"X:\Documents\missing.txt", 5)));
        AddRecord(28, 1, 0, image.Bytes, NameAttribute("$RBROKEN.txt", 25, 1), Resident(0x80, "hello"u8));
        AddRecord(29, 1, 0, image.Bytes, NameAttribute("$Ipersonal.txt", 5, 1), Resident(0x80, "hello"u8));
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);

        RecycleBinRecovery.LinkDeleted(knownAccount ? Path.Join("$Recycle.Bin", sid) : null, source, ntfs, entries, default);

        Assert.Equal(knownAccount ? ["missing.txt", "$RBROKEN.txt", "$Ipersonal.txt"] : ["$RBROKEN.txt", "$Ipersonal.txt"],
            entries.Select(entry => entry.Item.Name));
        Assert.Equal(Enumerable.Range(0, entries.Count), entries.Select(entry => entry.Item.Id));
        if (knownAccount)
        {
            Assert.Equal("Documents", entries[0].Item.Folder);
            Assert.Equal(DiskRecoveryQuality.Unavailable, entries[0].Item.Quality);
        }
        Assert.All(entries.TakeLast(2), entry => Assert.True(entry.Item.CanRestore));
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
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("gif")]
    [InlineData("pdf")]
    [InlineData("zip")]
    [InlineData("docx")]
    [InlineData("docm")]
    [InlineData("dotx")]
    [InlineData("dotm")]
    [InlineData("xlsx")]
    [InlineData("xlsm")]
    [InlineData("xlsb")]
    [InlineData("xltx")]
    [InlineData("xltm")]
    [InlineData("pptx")]
    [InlineData("pptm")]
    [InlineData("potx")]
    [InlineData("potm")]
    [InlineData("ppsx")]
    [InlineData("ppsm")]
    [InlineData("odt")]
    [InlineData("ott")]
    [InlineData("odm")]
    [InlineData("ods")]
    [InlineData("ots")]
    [InlineData("odp")]
    [InlineData("otp")]
    [InlineData("odg")]
    [InlineData("otg")]
    [InlineData("odf")]
    [InlineData("odb")]
    [InlineData("epub")]
    [InlineData("rtf")]
    [InlineData("wav")]
    public void DeepScanFindsAndRestoresFilesWithoutMetadata(string extension)
    {
        var image = CreateNtfs();
        var bytes = SignatureFile(extension);
        bytes.CopyTo(image.Bytes, 110 * Sector);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        Assert.DoesNotContain(entries, entry => entry.Item.FoundBySignature);

        SignatureRecovery.Append(ntfs, entries, _progress, default);

        var recovered = Assert.Single(entries, entry => entry.Item.FoundBySignature);
        Assert.Equal($"Recovered-00000000006E.{extension}", recovered.Item.Name);
        Assert.Null(recovered.Item.Folder);
        Assert.Null(recovered.Item.Modified);
        Assert.Equal(bytes.Length, recovered.Item.Size);
        Assert.Equal(DiskRecoveryQuality.Estimated, recovered.Item.Quality);
        var result = DiskFileRecovery.RestoreSelected(ntfs, [recovered], _destination.FullName,
            sameVolume: false, _progress, default);
        Assert.Empty(result.Failed);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Join(result.Folder, "_Unknown location", recovered.Item.Name)));
    }

    [Fact]
    public void DeepScanRejectsDamagedFramingAndReusedClustersAndKeepsTheOriginalNameWhenKnown()
    {
        var image = CreateNtfs();
        Png.CopyTo(image.Bytes, 70 * Sector);
        AddRecord(26, 2, 0, image.Bytes, NameAttribute("original.png", 24, 7),
            NonResident(Png.Length, [0x11, 1, 70, 0], 1));
        Png.CopyTo(image.Bytes, 72 * Sector);
        image.Bytes[72 * Sector + Png.Length - 1] ^= 0x80;
        Png.CopyTo(image.Bytes, 74 * Sector);
        image.Allocated.Add(74);
        SignatureFile("wav").CopyTo(image.Bytes, 76 * Sector);
        image.Allocated.Add(77);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);

        SignatureRecovery.Append(ntfs, entries, _progress, default);

        Assert.Equal("Documents", Assert.Single(entries, entry => entry.Item.Name == "original.png").Item.Folder);
        Assert.DoesNotContain(entries, entry => entry.Item.FoundBySignature);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeepScanRejectsChangesBeforePublishingOutput(bool reallocated)
    {
        var image = CreateNtfs();
        Png.CopyTo(image.Bytes, 110 * Sector);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        SignatureRecovery.Append(ntfs, entries, _progress, default);
        var recovered = Assert.Single(entries, entry => entry.Item.FoundBySignature);
        if (reallocated) image.Allocated.Add(110);
        else image.Bytes[110 * Sector + 23] ^= 1;

        var result = DiskFileRecovery.RestoreSelected(ntfs, [recovered], _destination.FullName,
            sameVolume: !reallocated, _progress, default);

        Assert.Contains(reallocated ? "reused" : "changed", Assert.Single(result.Failed).Reason);
        Assert.Empty(result.Recovered);
        Assert.Empty(Directory.GetFiles(_destination.FullName, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void DeepScanRecognizesFilesLargerThanTheReaderWindowAndCanCancel()
    {
        var image = CreateNtfs(2400);
        var bytes = SignatureFile("pdf", 1024 * 1024);
        bytes.CopyTo(image.Bytes, 110 * Sector);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        using var cancel = new CancellationTokenSource();
        image.AfterRead = _ => cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => SignatureRecovery.Append(ntfs, entries, _progress, cancel.Token));
        Assert.DoesNotContain(entries, entry => entry.Item.FoundBySignature);
        image.AfterRead = null;

        SignatureRecovery.Append(ntfs, entries, _progress, default);

        Assert.Equal(bytes.Length, Assert.Single(entries, entry => entry.Item.FoundBySignature).Item.Size);
    }

    [Fact]
    public void DeepScanUsesTheDiscoveryBufferForFilesThatFitInsideIt()
    {
        var image = CreateNtfs();
        const int fileCount = 16;
        for (var index = 0; index < fileCount; index++) Png.CopyTo(image.Bytes, (70 + index) * Sector);
        var ntfs = new NtfsRecovery(image, image.Boot);
        var entries = ntfs.Scan(_progress, default);
        var reads = 0;
        image.AfterRead = _ => reads++;

        SignatureRecovery.Append(ntfs, entries, _progress, default);

        Assert.Equal(fileCount, entries.Count(entry => entry.Item.FoundBySignature));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void DeepScanCatalogsFilesAboveThePreviousSizeLimitWithBoundedReads()
    {
        const long start = 80 * Sector;
        const long wavLength = 513L * 1024 * 1024;
        var header = SignatureFile("wav")[..44];
        Write32(header, 4, (uint)wavLength - 8);
        Write32(header, 40, (uint)wavLength - 44);
        var volume = new SparseSignatureVolume(start + wavLength, (start, header));
        var boot = CreateNtfs().Boot;
        Write64(boot, 40, volume.Length / Sector);
        var entries = new List<RecoveryEntry>();

        SignatureRecovery.Append(new NtfsRecovery(volume, boot), entries, _progress, default);

        var candidate = Assert.Single(entries);
        Assert.Equal(wavLength, candidate.Item.Size);
        Assert.Equal(".wav", candidate.Item.Extension);
        Assert.Equal(32, candidate.ContentSignature!.Length);
        Assert.InRange(volume.BytesRead, wavLength, wavLength + 2 * 1024 * 1024);
        Assert.InRange(volume.MaximumRead, 1, 1024 * 1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Zip64MeasuresLargeMembersBySeekingToTheDirectory(bool corruptLocator)
    {
        const long memberSize = 5L * 1024 * 1024 * 1024;
        var name = "data.bin"u8;
        var local = new byte[30 + 8 + 20];
        "PK\x03\x04"u8.CopyTo(local);
        Write16(local, 4, 45);
        Write32(local, 18, uint.MaxValue);
        Write32(local, 22, uint.MaxValue);
        Write16(local, 26, 8);
        Write16(local, 28, 20);
        name.CopyTo(local.AsSpan(30));
        Write16(local, 38, 1);
        Write16(local, 40, 16);
        Write64(local, 42, memberSize);
        Write64(local, 50, memberSize);

        var directoryOffset = local.Length + memberSize;
        const int directorySize = 46 + 8 + 20;
        var closing = new byte[directorySize + 56 + 20 + 22];
        "PK\x01\x02"u8.CopyTo(closing);
        Write16(closing, 6, 45);
        Write32(closing, 20, uint.MaxValue);
        Write32(closing, 24, uint.MaxValue);
        Write16(closing, 28, 8);
        Write16(closing, 30, 20);
        name.CopyTo(closing.AsSpan(46));
        Array.Copy(local, 38, closing, 54, 20);
        var zip64 = directorySize;
        "PK\x06\x06"u8.CopyTo(closing.AsSpan(zip64));
        Write64(closing, zip64 + 4, 44);
        Write16(closing, zip64 + 12, 45);
        Write16(closing, zip64 + 14, 45);
        Write64(closing, zip64 + 24, 1);
        Write64(closing, zip64 + 32, 1);
        Write64(closing, zip64 + 40, directorySize);
        Write64(closing, zip64 + 48, directoryOffset);
        var locator = zip64 + 56;
        "PK\x06\x07"u8.CopyTo(closing.AsSpan(locator));
        Write64(closing, locator + 8, directoryOffset + directorySize + (corruptLocator ? 1 : 0));
        Write32(closing, locator + 16, 1);
        var end = locator + 20;
        "PK\x05\x06"u8.CopyTo(closing.AsSpan(end));
        Write32(closing, end + 8, uint.MaxValue);
        Write32(closing, end + 12, uint.MaxValue);
        Write32(closing, end + 16, uint.MaxValue);
        var volume = new SparseSignatureVolume(directoryOffset + closing.Length, (0, local), (directoryOffset, closing));
        var input = new SignatureInput(volume, default);
        input.Reset(0, volume.Length);

        var result = SignatureFormats.Measure(SignatureFormat.Zip, input);

        if (corruptLocator) Assert.Null(result);
        else Assert.Equal((volume.Length, "zip"), result);
        Assert.InRange(volume.BytesRead, 1, 2 * 1024 * 1024);
    }

    [Fact]
    public void ZipWithAnInvalidOfficeManifestKeepsItsArchiveExtension()
    {
        var bytes = ZipPackage(zip =>
        {
            WritePart(zip, "[Content_Types].xml", "<!DOCTYPE Types><Types />");
            WritePart(zip, "word/document.xml", "<document />");
        });
        var volume = new SparseSignatureVolume(bytes.Length, (0, bytes));
        var input = new SignatureInput(volume, default);
        input.Reset(0, volume.Length);

        Assert.Equal(((long)bytes.Length, "zip"), SignatureFormats.Measure(SignatureFormat.Zip, input));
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

        Png.CopyTo(bytes, data + 8 * Sector);
        var deep = new List<RecoveryEntry> { deletedFolder };
        SignatureRecovery.Append(fat, deep, _progress, default);
        Assert.Equal(Png.Length, Assert.Single(deep, file => file.Item.FoundBySignature).Item.Size);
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

        Png.CopyTo(bytes, root + 6 * Sector);
        Png.CopyTo(bytes, root + 7 * Sector);
        bytes[root + Sector] |= 0x80;
        var deep = new List<RecoveryEntry>();
        SignatureRecovery.Append(exFat, deep, _progress, default);
        Assert.Equal(8, Assert.Single(deep).Runs[0].Cluster);
    }

    private static byte[] SignatureFile(string extension, int pdfPadding = 0)
    {
        switch (extension)
        {
            case "png": return Png;
            case "gif": return Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");
            case "rtf": return """{\rtf1\ansi Test \{literal\} {\*\bin4 {}}\} \u233?}"""u8.ToArray();
            case "jpg":
                using (var bitmap = new System.Drawing.Bitmap(8, 8))
                using (var image = new MemoryStream())
                {
                    bitmap.Save(image, System.Drawing.Imaging.ImageFormat.Jpeg);
                    return image.ToArray();
                }
            case "pdf":
                var header = "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
                var pages = "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n";
                var body = header + pages + (pdfPadding == 0 ? "" : "%" + new string(' ', pdfPadding) + "\n");
                return Encoding.ASCII.GetBytes(FormattableString.Invariant(
                    $"{body}xref\n0 3\n0000000000 65535 f \n0000000009 00000 n \n{header.Length:D10} 00000 n \ntrailer\n<< /Size 3 /Root 1 0 R >>\nstartxref\n{body.Length}\n%%EOF\n"));
            case "wav":
                var data = new byte[600];
                "RIFF"u8.CopyTo(data);
                Write32(data, 4, (uint)data.Length - 8);
                "WAVEfmt "u8.CopyTo(data.AsSpan(8));
                Write32(data, 16, 16);
                Write16(data, 20, 1);
                Write16(data, 22, 1);
                Write32(data, 24, 8000);
                Write32(data, 28, 8000);
                Write16(data, 32, 1);
                Write16(data, 34, 8);
                "data"u8.CopyTo(data.AsSpan(36));
                Write32(data, 40, (uint)data.Length - 44);
                return data;
            default: return DocumentPackage(extension);
        }
    }

    private static byte[] DocumentPackage(string extension) => ZipPackage(zip =>
    {
        var odfType = extension switch
        {
            "odt" => "text", "ott" => "text-template", "odm" => "text-master",
            "ods" => "spreadsheet", "ots" => "spreadsheet-template",
            "odp" => "presentation", "otp" => "presentation-template",
            "odg" => "graphics", "otg" => "graphics-template", "odf" => "formula", "odb" => "base",
            _ => null
        };
        if (odfType is not null || extension == "epub")
        {
            var mime = odfType is null ? "application/epub+zip" : "application/vnd.oasis.opendocument." + odfType;
            WritePart(zip, "mimetype", mime, CompressionLevel.NoCompression);
            WritePart(zip, odfType is null ? "META-INF/container.xml" : "META-INF/manifest.xml", "<manifest />");
            return;
        }
        if (extension == "zip")
        {
            WritePart(zip, "test.txt", "Test payload");
            return;
        }

        var (part, type) = extension switch
        {
            "docx" => ("word/document.xml", "openxmlformats-officedocument.wordprocessingml.document.main+xml"),
            "dotx" => ("word/document.xml", "openxmlformats-officedocument.wordprocessingml.template.main+xml"),
            "docm" => ("word/document.xml", "ms-word.document.macroEnabled.main+xml"),
            "dotm" => ("word/document.xml", "ms-word.template.macroEnabledTemplate.main+xml"),
            "xlsx" => ("xl/workbook.xml", "openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
            "xltx" => ("xl/workbook.xml", "openxmlformats-officedocument.spreadsheetml.template.main+xml"),
            "xlsm" => ("xl/workbook.xml", "ms-excel.sheet.macroEnabled.main+xml"),
            "xltm" => ("xl/workbook.xml", "ms-excel.template.macroEnabled.main+xml"),
            "xlsb" => ("xl/workbook.bin", "ms-excel.sheet.binary.macroEnabled.main"),
            "pptx" => ("ppt/presentation.xml", "openxmlformats-officedocument.presentationml.presentation.main+xml"),
            "potx" => ("ppt/presentation.xml", "openxmlformats-officedocument.presentationml.template.main+xml"),
            "ppsx" => ("ppt/presentation.xml", "openxmlformats-officedocument.presentationml.slideshow.main+xml"),
            "pptm" => ("ppt/presentation.xml", "ms-powerpoint.presentation.macroEnabled.main+xml"),
            "potm" => ("ppt/presentation.xml", "ms-powerpoint.template.macroEnabled.main+xml"),
            "ppsm" => ("ppt/presentation.xml", "ms-powerpoint.slideshow.macroEnabled.main+xml"),
            _ => throw new ArgumentOutOfRangeException(nameof(extension))
        };
        WritePart(zip, "[Content_Types].xml",
            $"""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/{part}" ContentType="application/vnd.{type}" /></Types>""");
        WritePart(zip, part, "<document />");
    });

    private static byte[] ZipPackage(Action<ZipArchive> write)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true)) write(zip);
        return buffer.ToArray();
    }

    private static void WritePart(ZipArchive zip, string name, string text, CompressionLevel compression = CompressionLevel.Optimal)
    {
        using var part = zip.CreateEntry(name, compression).Open();
        part.Write(Encoding.UTF8.GetBytes(text));
    }

    private static TestVolume CreateNtfs(int sectors = 128)
    {
        var image = new TestVolume(sectors);
        var bytes = image.Bytes;
        "NTFS    "u8.CopyTo(bytes.AsSpan(3));
        Write16(bytes, 11, Sector);
        bytes[13] = 1;
        Write64(bytes, 40, sectors - 1);
        Write64(bytes, 48, MftStart);
        bytes[64] = unchecked((byte)-10);

        AddRecord(0, 1, 1, bytes, NonResident(30 * Record, [0x11, 60, MftStart, 0], 60));
        image.Allocated.UnionWith(Enumerable.Range(0, MftStart + 60).Select(cluster => (long)cluster));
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
        => AddRecord(index, sequence, flags, image, 0, attributes);

    private static void AddRecord(int index, ushort sequence, ushort flags, byte[] image,
        long baseReference, params byte[][] attributes)
    {
        var record = new byte[Record];
        "FILE"u8.CopyTo(record);
        Write16(record, 4, 48);
        Write16(record, 6, 3);
        Write16(record, 16, sequence);
        Write16(record, 20, 56);
        Write16(record, 22, flags);
        Write64(record, 32, baseReference);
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

    private static byte[] DataExtentList(params (long Vcn, int Index, ushort Sequence, ushort Instance)[] extents)
    {
        var data = new byte[32 * extents.Length];
        for (var index = 0; index < extents.Length; index++)
        {
            var (vcn, record, sequence, instance) = extents[index];
            var offset = index * 32;
            Write32(data, offset, 0x80);
            Write16(data, offset + 4, 32);
            Write64(data, offset + 8, vcn);
            Write64(data, offset + 16, ((long)sequence << 48) | (uint)record);
            Write16(data, offset + 24, instance);
        }
        return Resident(0x20, data);
    }

    private static byte[] NonResident(long length, byte[] runs, int clusters, long firstVcn = 0)
    {
        var attribute = new byte[(64 + runs.Length + 7) & ~7];
        Write32(attribute, 0, 0x80);
        Write32(attribute, 4, (uint)attribute.Length);
        attribute[8] = 1;
        Write64(attribute, 16, firstVcn);
        Write64(attribute, 24, firstVcn + clusters - 1);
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

        public long CountNtfsFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
            Span<bool> freeMap = default)
        {
            for (var index = 0; index < freeMap.Length; index++) freeMap[index] = !Allocated.Contains(cluster + index);
            return count - Allocated.Count(used => used >= cluster && used < cluster + count);
        }
    }

    private sealed class ProgressRecorder : IProgress<int>
    {
        public List<int> Values { get; } = [];
        public void Report(int value) => Values.Add(value);
    }

    private sealed class SparseSignatureVolume(long length, params (long Offset, byte[] Data)[] fragments) : IRecoveryVolume
    {
        public long Length { get; } = length;
        public long BytesRead { get; private set; }
        public int MaximumRead { get; private set; }

        public void Read(long offset, byte[] destination, int start, int count)
        {
            Assert.InRange(offset, 0, Length - count);
            BytesRead += count;
            MaximumRead = Math.Max(MaximumRead, count);
            var buffer = destination.AsSpan(start, count);
            buffer.Clear();
            foreach (var (position, bytes) in fragments)
            {
                var first = Math.Max(offset, position);
                var end = Math.Min(offset + count, position + bytes.Length);
                if (end > first)
                    bytes.AsSpan((int)(first - position), (int)(end - first)).CopyTo(buffer[(int)(first - offset)..]);
            }
        }

        public long CountNtfsFreeClusters(long cluster, long count, bool fresh, CancellationToken ct,
            Span<bool> freeMap = default)
        {
            ct.ThrowIfCancellationRequested();
            freeMap.Fill(true);
            return count;
        }
    }
}
