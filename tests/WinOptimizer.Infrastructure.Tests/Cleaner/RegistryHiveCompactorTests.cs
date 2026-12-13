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
    private readonly Mock<IRegistryDefragBoot> _boot = new(MockBehavior.Strict);
    private readonly RegistryHiveCompactor _compactor;
    private string SystemDirectory => Path.Combine(_root, "system");

    public RegistryHiveCompactorTests()
    {
        Directory.CreateDirectory(Path.Combine(SystemDirectory, "config"));
        var user = new Mock<IInteractiveUserService>();
        user.Setup(x => x.GetInteractiveUserFolderPath(It.IsAny<Environment.SpecialFolder>())).Returns(_root);
        var accounts = new TestCleanerRegistrySessions(user.Object, Mock.Of<ICleanerRegistryReader>(), Mock.Of<ICleanerRegistryEditor>());
        _compactor = new(accounts, new TestCleanerBackupVault(_root), _native.Object, _boot.Object, SystemDirectory);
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
        _boot.Setup(x => x.GetStatusNotice()).Returns("Original hives restored");

        var report = _compactor.Scan(new CleanerOptions(), default);

        var keys = scanned.Select(hive => hive.Item1).Concat(["HKEY_CURRENT_USER", classes]).ToArray();
        report.CheckedItems.Should().Be(keys.Length);
        report.Findings.Select(finding => finding.Detail).Should().Equal(keys);
        foreach (var key in keys) _native.Verify(x => x.Save(key, It.IsAny<string>()), Times.Once);
        _native.VerifyNoOtherCalls();
        report.Findings.Where(finding => finding.CanClean).Select(finding => finding.Detail)
            .Should().Equal(@"HKEY_LOCAL_MACHINE\SOFTWARE", "HKEY_CURRENT_USER");
        report.Findings.Single(finding => finding.Detail == noSavings).Bytes.Should().Be(0);
        report.Findings.Single(finding => finding.Detail == classes).Bytes.Should().Be(12288);
        report.Findings.Single(finding => finding.Detail == denied).UnavailableReason.Should().Be("access denied");
        report.Notices.Should().Equal("Original hives restored", $"{denied}: access denied");
        Directory.GetFiles(_root, "analysis-*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Theory]
    [InlineData(@"HKEY_LOCAL_MACHINE\SAM", "SAM")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SECURITY", "SECURITY")]
    [InlineData(@"HKEY_USERS\.DEFAULT", "DEFAULT")]
    [InlineData(@"HKEY_CURRENT_USER\Software\Classes", "UsrClass.dat")]
    [InlineData(@"HKEY_USERS\S-1-5-21-1-2-3-1001_Classes", "UsrClass.dat")]
    public async Task AnalysisOnlyHiveDoesNotCreateABootJob(string key, string file)
    {
        var target = new CleanerHiveTarget(key) { SourcePath = Path.Combine(SystemDirectory, "config", file) };
        await Assert.ThrowsAsync<IOException>(async () => await _compactor.ScheduleAsync([target], default));
        _native.VerifyNoOtherCalls();
        _boot.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReviewedSystemHivesCanStillBeScheduled()
    {
        var software = Path.Combine(SystemDirectory, "config", "SOFTWARE");
        var system = Path.Combine(SystemDirectory, "config", "SYSTEM");
        _boot.Setup(x => x.ScheduleAsync(It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { software, system })),
            default)).Returns(Task.CompletedTask).Verifiable();

        await _compactor.ScheduleAsync(
            [new(@"HKEY_LOCAL_MACHINE\SOFTWARE") { SourcePath = software }, new(@"HKEY_LOCAL_MACHINE\SYSTEM") { SourcePath = system }], default);

        _boot.Verify();
        _native.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        var full = Path.GetFullPath(_root);
        if (!full.StartsWith(Path.Combine(Path.GetTempPath(), "win-optimizer-hive-tests") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid test directory.");
        Directory.Delete(full, recursive: true);
    }
}
