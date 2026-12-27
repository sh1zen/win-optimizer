using FluentAssertions;
using Moq;
using WinOptimizer.Core.Features.Cleaner.Models;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Infrastructure.Features.Cleaner;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Cleaner;

public sealed class RegistryHiveCompactorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "win-optimizer-hive-tests", Guid.NewGuid().ToString("N"));
    private readonly Mock<IRegistryHiveOperations> _native = new();
    private readonly RegistryHiveCompactor _compactor;
    private string SystemDirectory => Path.Combine(_root, "system");

    public RegistryHiveCompactorTests()
    {
        Directory.CreateDirectory(Path.Combine(SystemDirectory, "config"));
        var user = new Mock<IInteractiveUserService>();
        user.Setup(x => x.GetInteractiveUserFolderPath(It.IsAny<Environment.SpecialFolder>())).Returns(_root);
        var accounts = new TestCleanerRegistrySessions(user.Object, Mock.Of<ICleanerRegistryReader>(), Mock.Of<ICleanerRegistryEditor>());
        _compactor = new(accounts, new TestCleanerBackupVault(_root), _native.Object, SystemDirectory);
    }

    [Fact]
    public void DefaultScanReportsSystemAndUserHives_EvenWithoutSavingsOrAccess()
    {
        var scanned = new[]
        {
            (@"HKEY_LOCAL_MACHINE\SOFTWARE", "SOFTWARE"),
            (@"HKEY_LOCAL_MACHINE\SYSTEM", "SYSTEM"),
            (@"HKEY_LOCAL_MACHINE\SAM", "SAM"),
            (@"HKEY_LOCAL_MACHINE\SECURITY", "SECURITY"),
            (@"HKEY_USERS\.DEFAULT", "DEFAULT")
        };
        foreach (var (_, file) in scanned)
            File.WriteAllBytes(Path.Combine(SystemDirectory, "config", file), new byte[16384]);
        File.WriteAllBytes(Path.Combine(_root, "NTUSER.DAT"), new byte[16384]);
        var classDirectory = Directory.CreateDirectory(Path.Combine(_root, @"Microsoft\Windows")).FullName;
        File.WriteAllBytes(Path.Combine(classDirectory, "UsrClass.dat"), new byte[16384]);
        const string noSavings = @"HKEY_LOCAL_MACHINE\SYSTEM";
        const string denied = @"HKEY_LOCAL_MACHINE\SECURITY";
        const string classes = @"HKEY_CURRENT_USER\Software\Classes";
        _native.Setup(x => x.Save(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>((key, path) => File.WriteAllBytes(path, new byte[key == noSavings ? 12288 : 4096]));
        _native.Setup(x => x.Save(denied, It.IsAny<string>()))
            .Throws(new System.Security.SecurityException("access denied"));

        var report = _compactor.Scan(new CleanerOptions(), default);

        var keys = scanned.Select(hive => hive.Item1).Concat(["HKEY_CURRENT_USER", classes]).ToArray();
        report.CheckedItems.Should().Be(keys.Length);
        report.Findings.Select(finding => finding.Detail).Should().Equal(keys);
        foreach (var key in keys) _native.Verify(x => x.Save(key, It.IsAny<string>()), Times.Once);
        _native.VerifyNoOtherCalls();
        report.Findings.Where(finding => finding.CanClean).Select(finding => finding.Detail)
            .Should().Equal(@"HKEY_LOCAL_MACHINE\SOFTWARE", @"HKEY_USERS\.DEFAULT", "HKEY_CURRENT_USER", classes);
        report.Findings.Single(finding => finding.Detail == noSavings).Bytes.Should().Be(0);
        report.Findings.Single(finding => finding.Detail == classes).Bytes.Should().Be(12288);
        report.Findings.Single(finding => finding.Detail == denied).UnavailableReason.Should().Be("access denied");
        report.Notices.Should().Equal($"{denied}: access denied");
        Directory.GetFiles(_root, "analysis-*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Theory]
    [InlineData(@"HKEY_LOCAL_MACHINE\SAM", "SAM")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SECURITY", "SECURITY")]
    [InlineData(@"HKEY_USERS\.DEFAULT", "DEFAULT")]
    [InlineData(@"HKEY_CURRENT_USER\Software\Classes", "UsrClass.dat")]
    [InlineData(@"HKEY_USERS\S-1-5-21-1-2-3-1001_Classes", "UsrClass.dat")]
    public void UnsupportedOrMismatchedTargetRejectsCompaction(string key, string file)
    {
        var restricted = file is "SAM" or "SECURITY";
        Assert.Equal(!restricted, RegistryHiveCompactor.CanSchedule(key));
        var target = new CleanerHiveTarget(key)
        {
            SourcePath = Path.Combine(SystemDirectory, restricted ? "config" : "different", file),
            RequiresRestart = true
        };
        Assert.Throws<IOException>(() => _compactor.Compact(target, default));
        _native.VerifyNoOtherCalls();
    }

    internal static void SaveFixture(string path)
    {
        byte[] bytes = new byte[8192];
        "regf"u8.CopyTo(bytes);
        BitConverter.GetBytes(4096).CopyTo(bytes, 40);
        File.WriteAllBytes(path, bytes);
    }

    [Theory]
    [InlineData("SOFTWARE")]
    [InlineData("SYSTEM")]
    [InlineData("DEFAULT")]
    public void ActiveHivesKeepBackupAndWaitForBootBeforeReportingSize(string file)
    {
        var path = Path.Combine(SystemDirectory, "config", file);
        var target = new CleanerHiveTarget(file == "DEFAULT" ? @"HKEY_USERS\.DEFAULT" : @"HKEY_LOCAL_MACHINE\" + file) { SourcePath = path, RequiresRestart = true };
        File.WriteAllBytes(path, new byte[16384]);
        _native.Setup(x => x.Save(target.KeyPath, It.IsAny<string>())).Callback<string, string>((_, dest) => SaveFixture(dest));
        _native.SetupGet(x => x.BootId).Returns("first");
        _native.Setup(x => x.ScheduleReplacement(target.KeyPath, It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string, string>((_, candidate, previous) =>
            {
                Assert.Equal(8192, new FileInfo(candidate).Length);
                Assert.False(File.Exists(previous));
            });
        var backup = _compactor.Compact(target, default);
        Assert.True(File.Exists(backup));
        Assert.Contains(target.KeyPath, File.ReadAllText(backup + ".source"));
        Assert.StartsWith(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(backup))),
            File.ReadAllText(backup + ".sha256"));
        Assert.Equal(16384, new FileInfo(path).Length);
        var vault = new TestCleanerBackupVault(_root);
        Assert.True(RegistryRestart.Read(vault, _native.Object, path, 16384)!.Pending);
        Assert.Throws<IOException>(() => _compactor.Compact(target, default));
        _native.Verify(x => x.ScheduleReplacement(target.KeyPath, backup + ".next", backup + ".previous"), Times.Once);
        _native.Verify(x => x.VerifyExports(backup, backup + ".next", default), Times.Once);
        _native.SetupGet(x => x.BootId).Returns("second");
        Assert.Contains("No size reduction", RegistryRestart.Read(vault, _native.Object, path, 16384)!.Message);
        File.Replace(backup + ".next", path, backup + ".previous");
        var status = RegistryRestart.Read(vault, _native.Object, path, new FileInfo(path).Length)!;
        Assert.False(status.Pending);
        Assert.Contains("smaller", status.Message);
        Assert.Contains("match the verified backup", RegistryRestart.CompareAfterBoot(status, _native.Object, path, default));
        _native.Verify(x => x.VerifyExports(backup, path, default), Times.Once);
        File.AppendAllText(backup, "changed");
        Assert.Throws<IOException>(() => RegistryRestart.CompareAfterBoot(status, _native.Object, path, default));
        Assert.Equal(16384, new FileInfo(backup + ".previous").Length);
    }

    [Fact]
    public void FailedBackupValidationStopsBeforeCompression()
    {
        var path = Path.Combine(SystemDirectory, "config", "SYSTEM");
        File.WriteAllBytes(path, new byte[16384]);
        var target = new CleanerHiveTarget(@"HKEY_LOCAL_MACHINE\SYSTEM") { SourcePath = path, RequiresRestart = true };
        _native.Setup(x => x.Save(target.KeyPath, It.IsAny<string>()))
            .Callback<string, string>((_, dest) => File.WriteAllBytes(dest, new byte[8192]));
        Assert.Throws<IOException>(() => _compactor.Compact(target, default));
        Assert.Throws<OperationCanceledException>(() => _compactor.Compact(target, new CancellationToken(true)));
        _native.Verify(x => x.ScheduleReplacement(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("dirty")]
    [InlineData("invalid")]
    [InlineData("unchanged")]
    [InlineData("cancelled")]
    [InlineData("in-use")]
    [InlineData("mismatch")]
    public void OfflineFailurePreservesOriginalAndCleansWorkingFiles(string scenario)
    {
        var path = Path.Combine(_root, "NTUSER.DAT");
        var backup = Path.Combine(_root, "original.hiv");
        SaveFixture(path);
        using (var file = File.OpenWrite(path))
        {
            file.SetLength(16384);
            if (scenario == "dirty") { file.Position = 4; file.WriteByte(1); }
        }
        var original = File.ReadAllBytes(path);
        using var cancel = new CancellationTokenSource();
        _native.Setup(n => n.ExportAndVerify(It.IsAny<string>(), It.IsAny<string>(), cancel.Token))
            .Callback<string, string, CancellationToken>((_, output, _) =>
            {
                if (scenario == "mismatch") throw new IOException("Value changed");
                if (scenario == "unchanged") File.WriteAllBytes(output, original);
                else if (scenario == "invalid") File.WriteAllBytes(output, new byte[8192]);
                else SaveFixture(output);
                if (scenario == "cancelled") cancel.Cancel();
            });
        using (var writer = scenario == "in-use" ? File.OpenWrite(path) : null)
        {
            void Apply() => RegistryHiveCompactor.CompactOffline(path, "profile", backup, _native.Object, cancel.Token);
            if (scenario == "cancelled") Assert.Throws<OperationCanceledException>(Apply);
            else Assert.ThrowsAny<IOException>(Apply);
        }
        if (scenario is "dirty" or "in-use") _native.VerifyNoOtherCalls();
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(File.Exists(backup));
        Assert.Empty(Directory.GetFiles(_root, "*.work"));
        Assert.Empty(Directory.GetFiles(_root, "*.compact"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnconfirmedOrChangedActiveHiveCannotBeScheduled(bool confirmed)
    {
        var path = Path.Combine(SystemDirectory, "config", "SOFTWARE");
        File.WriteAllBytes(path, new byte[16384]);
        var target = new CleanerHiveTarget(@"HKEY_LOCAL_MACHINE\SOFTWARE") { SourcePath = path, RequiresRestart = confirmed };
        _native.SetupGet(n => n.BootId).Returns("test");
        _native.Setup(x => x.Save(target.KeyPath, It.IsAny<string>())).Callback<string, string>((_, dest) => SaveFixture(dest));
        _native.Setup(x => x.VerifyExports(It.IsAny<string>(), It.IsAny<string>(), default)).Throws(new IOException("Changed"));
        var error = Assert.Throws<IOException>(() => _compactor.Compact(target, default));
        Assert.Contains(confirmed ? "Changed" : "active state changed", error.Message);
        _native.Verify(x => x.ScheduleReplacement(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Empty(Directory.GetFiles(_root, "restart-*.json"));
    }

    [Fact]
    public void RejectedWindowsRequestKeepsBackupWithoutPendingReceipt()
    {
        var path = Path.Combine(SystemDirectory, "config", "SYSTEM");
        File.WriteAllBytes(path, new byte[16384]);
        var target = new CleanerHiveTarget(@"HKEY_LOCAL_MACHINE\SYSTEM") { SourcePath = path, RequiresRestart = true };
        _native.SetupGet(n => n.BootId).Returns("test");
        _native.Setup(x => x.Save(target.KeyPath, It.IsAny<string>())).Callback<string, string>((_, dest) => SaveFixture(dest));
        _native.Setup(x => x.ScheduleReplacement(target.KeyPath, It.IsAny<string>(), It.IsAny<string>()))
            .Throws(new System.ComponentModel.Win32Exception(5));
        Assert.Throws<IOException>(() => _compactor.Compact(target, default));
        Assert.Empty(Directory.GetFiles(_root, "restart-*.json"));
        Assert.Single(Directory.GetFiles(_root, "*.hiv", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        var full = Path.GetFullPath(_root);
        if (!full.StartsWith(Path.Combine(Path.GetTempPath(), "win-optimizer-hive-tests") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid test directory.");
        Directory.Delete(full, recursive: true);
    }
}
