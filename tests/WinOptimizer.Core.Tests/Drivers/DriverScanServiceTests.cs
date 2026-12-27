using Moq;
using WinOptimizer.Core.Features.Drivers.Interfaces;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using Xunit;

namespace WinOptimizer.Core.Tests.Drivers;

public sealed class DriverScanServiceTests
{
    private readonly Mock<IDriverInventorySource> _inventory = new();
    private readonly Mock<IDriverUpdateSource> _updates = new();
    private readonly DriverScanService _scanner;
    public DriverScanServiceTests()
    {
        _updates.SetupGet(source => source.Source).Returns(DriverSources.WindowsUpdate);
        _updates.Setup(source => source.Supports(It.IsAny<DriverInventory>())).Returns(true);
        _scanner = new(_inventory.Object, [_updates.Object]);
        Inventory([], []);
        Updates();
    }
    private static DriverDevice Device(string inf, bool present = true, string version = "1.0") =>
        new(inf + present, "Device", "Net", inf, present, version, ["PCI\\TEST", "pci\\test"]);
    private static DriverPackage Package(string inf, bool inbox = false, bool boot = false) => new(inf, "driver.inf", "OEM", "Net", "1.0", inbox, boot);
    private static DriverUpdate Update(string id = "offer", DriverCertification certification = DriverCertification.Whql,
        string version = "2.0", string date = "2026-01-01", string className = "Net") =>
        new(id, "Official driver", "OEM", className, "pci\\test", date, version, certification)
        {
            Catalog = new([new(DriverSources.WindowsUpdate, id, "1", DateTimeOffset.UnixEpoch, null, null, [])], [])
            {
                Verification = DriverVerification.Verified,
                Components = [new("driver.inf", className, "OEM", version, date,
                    [new("PCI\\TEST", DriverIdentifierKind.Hardware, 0)], ["Models.NTamd64"], "inf", "cat", "Windows", true, certification)]
            }
        };
    private void Inventory(DriverDevice[] devices, DriverPackage[] packages, bool complete = true) =>
        _inventory.Setup(x => x.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new DriverInventory(devices, packages, complete, complete ? [] : ["binding unavailable"]));
    private void Updates(params DriverUpdate[] updates) =>
        _updates.Setup(x => x.SearchAsync(It.IsAny<DriverDiscoveryContext>(), It.IsAny<IProgress<DriverScanProgress>?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new DriverUpdateSearchResult(updates, []));
    private Task<DriverScanReport> Scan(DriverScanOptions? options = null, CancellationToken ct = default) => _scanner.ScanAsync(options ?? new(), null, ct);

    [Fact]
    public async Task DetectAndScanUseTheSameLocalSupportChecksAndHonorManualSelection()
    {
        var pc = new DriverInventory([], [], true, []) { System = new() { Manufacturer = "Acer", Model = "Nitro AN515-58", BiosVersion = "V1.22" } };
        _inventory.Setup(source => source.ReadForSourceDetectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(pc);
        _inventory.Setup(source => source.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(pc);
        var acer = new Mock<IDriverUpdateSource>();
        acer.SetupGet(source => source.Source).Returns(DriverSources.Acer);
        acer.Setup(source => source.Supports(pc)).Returns(true);
        acer.Setup(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([], []));
        var asus = new Mock<IDriverUpdateSource>();
        asus.SetupGet(source => source.Source).Returns(DriverSources.Asus);
        asus.Setup(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([], []) { State = DriverSourceState.Unsupported });
        var scanner = new DriverScanService(_inventory.Object, [_updates.Object, acer.Object, asus.Object]);

        Assert.Equal(DriverSources.WindowsUpdate | DriverSources.Acer, await scanner.DetectSourcesAsync(default));
        _inventory.Verify(source => source.ReadAsync(It.IsAny<CancellationToken>()), Times.Never);
        acer.Verify(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()), Times.Never);
        var automatic = await scanner.ScanAsync(new(), null, default);
        Assert.Contains("BIOS · V1.22", automatic.Notices);
        Assert.Equal([DriverSources.WindowsUpdate, DriverSources.Acer], automatic.Sources.Select(outcome => outcome.Source));
        asus.Verify(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()), Times.Never);

        var manual = await scanner.ScanAsync(new() { Sources = DriverSources.Asus | (DriverSources)int.MinValue }, null, default);
        Assert.Equal(DriverSources.Asus, manual.Options.Sources);
        Assert.Equal(DriverSources.Asus, Assert.Single(manual.Sources).Source);

        var withoutAcer = await scanner.ScanAsync(new() { Sources = DriverSources.All & ~DriverSources.Acer }, null, default);
        Assert.Equal([DriverSources.WindowsUpdate, DriverSources.Asus], withoutAcer.Sources.Select(outcome => outcome.Source));
        acer.Verify(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()), Times.Once);

        var withoutWindows = await scanner.ScanAsync(new() { Sources = DriverSources.All & ~DriverSources.WindowsUpdate }, null, default);
        Assert.Equal([DriverSources.Acer, DriverSources.Asus], withoutWindows.Sources.Select(outcome => outcome.Source));
    }

    [Fact]
    public async Task CachedSourcePreservesCandidatesAndReportsStaleCoverage()
    {
        Inventory([Device("oem1.inf")], []);
        _updates.SetupGet(source => source.Source).Returns(DriverSources.MicrosoftCatalog);
        var offer = Update();
        var catalog = offer.Catalog!;
        offer = offer with { Catalog = catalog with
        {
            References = [catalog.References[0] with { Source = DriverSources.MicrosoftCatalog }],
            Verification = DriverVerification.Metadata, Components = []
        } };
        _updates.Setup(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([offer], ["offline"]) { State = DriverSourceState.Stale });

        var report = await Scan();

        Assert.True(report.UpdatesChecked);
        Assert.Equal(DriverSourceState.Stale, Assert.Single(report.Sources).State);
        Assert.Equal(offer.Id, Assert.Single(report.PendingUpdates).Update.Id);
    }

    [Fact]
    public async Task DisabledSourcesLeaveInventoryAvailableWithoutQueryingProviders()
    {
        Inventory([Device("oem1.inf")], []);
        var report = await Scan(new() { Sources = 0, UseAutomaticSources = false });
        Assert.Single(report.Inventory.Devices);
        Assert.Empty(report.Sources);
        Assert.False(report.UpdatesChecked);
        _updates.Verify(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ScanReportsMilestonesInWorkflowOrder()
    {
        DriverDevice[] devices = [Device("oem1.inf")];
        Inventory(devices, []);
        var updates = new List<DriverScanProgress>();
        var progress = new Mock<IProgress<DriverScanProgress>>();
        progress.Setup(reporter => reporter.Report(It.IsAny<DriverScanProgress>()))
            .Callback<DriverScanProgress>(updates.Add);
        _updates.Setup(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), progress.Object, It.IsAny<CancellationToken>()))
            .Callback(() => Assert.Same(devices, updates[^1].DetectedDevices))
            .ReturnsAsync(new DriverUpdateSearchResult([], []));

        await _scanner.ScanAsync(new(), progress.Object, CancellationToken.None);

        Assert.Equal([DriverScanPhase.DetectDevices, DriverScanPhase.CheckSources, DriverScanPhase.PrepareResults],
            updates.Select(value => value.Phase));
    }

    [Fact]
    public async Task Unreferenced_ExcludesAllDeviceBindingsIncludingDisconnected_AndProtectedPackages()
    {
        var disconnected = Device("oem2.inf", false);
        var unused = Package("oem3.inf");
        Inventory([Device("OEM1.INF"), disconnected], [Package("oem1.inf"), Package("oem2.inf"), unused, Package("inbox.inf", inbox: true), Package("boot.inf", boot: true)]);
        var result = await Scan();
        Assert.Same(unused, Assert.Single(result.UnreferencedPackages));
        Assert.Same(disconnected, Assert.Single(result.DisconnectedDevices));
    }
    [Fact]
    public async Task IncompleteBindings_SuppressUnusedClaims_AndPreserveEvidenceAndNotice()
    {
        Inventory([Device("", false)], [Package("oem1.inf")], false);
        var result = await Scan();
        Assert.Empty(result.UnreferencedPackages);
        Assert.Single(result.DisconnectedDevices);
        Assert.Contains("binding unavailable", result.Notices);
    }
    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 0)]
    public async Task SavedPolicy_RequiresPositiveWhqlEvidenceOnlyWhenEnabled(bool onlyWhql, int count, int excluded)
    {
        Inventory([Device("oem1.inf"), Device("oem2.inf") with { HardwareIds = [@"PCI\OTHER"] }], []);
        var unverified = Update("unverified", DriverCertification.Unverified) with { HardwareId = @"PCI\OTHER" };
        var catalog = unverified.Catalog!;
        Updates(Update(), unverified with { Catalog = catalog with { Components =
            [catalog.Components[0] with { Identifiers = [new(@"PCI\OTHER", DriverIdentifierKind.Hardware, 0)] }] } });
        var options = new DriverScanOptions { OnlyWhqlUpdates = onlyWhql };
        var result = await Scan(options);
        Assert.Equal(count, result.Updates.Count);
        Assert.Equal(excluded, result.ExcludedUpdates);
        Assert.Same(options, result.Options);
        Assert.True(result.UpdatesChecked);
    }
    [Fact]
    public async Task Matching_IsCaseInsensitive_DeduplicatesOffersAndHardwareIds_AndPreservesDeviceIdentity()
    {
        var device = Device("oem1.inf");
        Inventory([device, Device("absent.inf", false)], []);
        Updates(Update(), Update("OFFER"));
        var result = await Scan();
        var match = Assert.Single(result.Updates);
        Assert.Same(device, Assert.Single(match.Devices));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Scan_ProjectsOnlyProvenUpgradesForPresentDevices(bool onlyWhql)
    {
        var older = Device("oem1.inf");
        Inventory([older, Device("oem2.inf", version: "2.0"), Device("absent.inf", false)], []);
        var metadata = Update("metadata");
        var unsigned = Update("unsigned", version: "3.0");
        var unsignedCatalog = unsigned.Catalog!;
        Updates(Update("older", version: "0.9"), Update("same", version: "1.0"),
            Update("newer"), Update("unknown", version: ""),
            metadata with { Catalog = metadata.Catalog! with { Verification = DriverVerification.Metadata, Components = [] } },
            unsigned with { Catalog = unsignedCatalog with { Components = [unsignedCatalog.Components[0] with { SignatureValid = false }] } });

        var result = await Scan(new() { OnlyWhqlUpdates = onlyWhql });
        var match = Assert.Single(result.Updates);
        Assert.Equal("newer", match.Update.Id);
        Assert.Same(older, Assert.Single(match.Devices));
        Assert.Equal(DriverVersionRelation.Newer, Assert.Single(match.Comparisons).VersionRelation);
        Assert.Equal(6, Assert.Single(result.Sources).Records);
    }
    [Fact]
    public async Task ExtensionOffer_IsNotComparedWithTheTargetDevicesNetworkDriverVersion()
    {
        var device = Device("oem1.inf", version: "30.0");
        Inventory([device], []);
        Updates(Update(version: "1.0", className: "Extension"));
        Assert.Empty((await Scan()).Updates);
    }

    [Fact]
    public async Task SoftwareComponentOffer_IsComparedWithItsOwnInstalledDriver()
    {
        var software = Device("oem1.inf") with { ClassName = "SoftwareComponent" };
        Inventory([Device("oem2.inf"), software], []);
        Updates(Update(className: "SoftwareComponent"));
        var match = Assert.Single((await Scan()).Updates);
        Assert.Same(software, Assert.Single(match.Devices));
        Assert.Equal(DriverVersionRelation.Newer, Assert.Single(match.Comparisons).VersionRelation);
    }
    [Theory]
    [InlineData("2026-01-02", "0.9", DriverVersionRelation.Newer)]
    [InlineData("2025-12-31", "2.0", DriverVersionRelation.Older)]
    [InlineData("2025-12-31", "0.9", DriverVersionRelation.Older)]
    [InlineData("2026-01-01", "1.0.0.0", DriverVersionRelation.Current)]
    [InlineData("2026-01-01", "1.0.0.1", DriverVersionRelation.Newer)]
    [InlineData("unknown", "2.0", DriverVersionRelation.Newer)]
    public void DriverComparison_UsesDateThenVersionAndNormalizesTrailingZeros(string date, string version, DriverVersionRelation relation)
    {
        var device = Device("oem1.inf") with { Date = "2026-01-01" };
        Assert.Equal(relation, DriverCatalogMatching.Compare(device, "Net", version, date));
    }
    [Fact]
    public async Task OfflineUpdateFailure_PreservesLocalInventory_AndDoesNotClaimSuccessfulEmptySearch()
    {
        Inventory([Device("absent.inf", false)], [Package("unused.inf")]);
        _updates.Setup(x => x.SearchAsync(It.IsAny<DriverDiscoveryContext>(), It.IsAny<IProgress<DriverScanProgress>?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new DriverScanException("offline"));
        var result = await Scan();
        Assert.False(result.UpdatesChecked);
        Assert.Single(result.UnreferencedPackages);
        Assert.Single(result.DisconnectedDevices);
        Assert.Contains("offline", result.Notices);
    }
    [Fact]
    public async Task Cancellation_IsNotConvertedToAnEmptySuccessfulReport()
    {
        using var cancellation = new CancellationTokenSource();
        _updates.Setup(x => x.SearchAsync(It.IsAny<DriverDiscoveryContext>(), It.IsAny<IProgress<DriverScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cancellation.Cancel(); return Task.FromResult(new DriverUpdateSearchResult([], [])); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scan(ct: cancellation.Token));
    }
}
