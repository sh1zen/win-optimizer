using System.Text.Json;
using Moq;
using WinOptimizer.Core.Features.Drivers.Interfaces;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using Xunit;

namespace WinOptimizer.Core.Tests.Drivers;

public sealed class DriverCatalogTests
{
    [Theory]
    [InlineData("LENOVO", "ThinkPad", true)]
    [InlineData("Lenovo", "LENOVO_MT_21AA", true)]
    [InlineData("Board Vendor", "BOARD-A", true)]
    [InlineData("Lenovo", "BOARD-A", false)]
    [InlineData("Board Vendor", "ThinkPad", false)]
    [InlineData("Board Vendor", "LENOVO_MT_21AA", false)]
    [InlineData("Board Vendor", "MT_21AA", false)]
    [InlineData("", "BOARD-A", true)]
    [InlineData("Board Vendor", "", true)]
    public void ManufacturerAndModelMustBelongToTheSameIdentity(string make, string model, bool expected)
    {
        var system = new DriverSystemContext
        {
            Manufacturer = "Lenovo", Model = "ThinkPad", Sku = "LENOVO_MT_21AA",
            BoardManufacturer = "Board Vendor", BoardProduct = "Board-A"
        };
        Assert.Equal(expected, DriverCatalogMatching.Targets(new(Oem: make, Model: model), system));
    }

    [Theory]
    [InlineData("Windows 11", 19045, false)]
    [InlineData("Windows 11", 22000, true)]
    [InlineData("Windows 10", 19045, true)]
    [InlineData("Windows 10", 26100, false)]
    [InlineData("Windows 10/11", 26100, true)]
    public void TextualWindowsReleaseAndBuildRangeMustBothMatch(string os, int build, bool expected)
    {
        var system = new DriverSystemContext { Major = 10, Build = build, ProductType = 1 };
        Assert.Equal(expected, DriverCatalogMatching.Targets(new(Os: os), system));
        Assert.False(DriverCatalogMatching.Targets(new(Os: os, MinBuild: build + 1), system));
    }

    private const string BaseId = "PCI\\VEN_10DE&DEV_2684";
    private const string Subsystem = BaseId + "&SUBSYS_51001462";
    private static readonly DriverDevice Device = new("device", "GPU", "Display", "gpu.inf", true, "31.0.0.0", [Subsystem, BaseId])
    {
        Date = "2025-03-01", CompatibleIds = ["PCI\\CC_0300"], MatchingDeviceId = BaseId, DriverProvider = "NVIDIA"
    };
    private static readonly DriverInventory Inventory = new([Device], [], true, [])
    {
        System = new() { Architecture = "X64", Major = 10, Build = 26100, Manufacturer = "Test OEM", Model = "Test PC" }
    };

    private static DriverComponent Inf(string id, string version = "32.0.0.0", string className = "Display", string date = "2026-01-01") =>
        new("display.inf", className, "NVIDIA", version, date, [new(id, DriverIdentifierKind.Hardware, 0)],
            ["Models.NTamd64.10.0...26100"], "inf", "cat", "Windows", true, DriverCertification.Whql);

    private static DriverUpdate Candidate(string id, DriverSources source = DriverSources.Nvidia, string branch = "Studio",
        string revision = "1", string[]? hashes = null, params DriverComponent[] components) =>
        new(id, "Official package", "NVIDIA", "Display", "", "2026-01-01", "", DriverCertification.Unverified)
        {
            Catalog = new([new(source, id, revision, DateTimeOffset.UnixEpoch, null, null, [])], [])
            {
                Branch = branch, Family = "Graphics", PackageVersion = "621.24", ListedHardwareIds = [Subsystem], Components = components,
                Verification = components.Length == 0 ? DriverVerification.Metadata : DriverVerification.Verified, ContentSha256 = hashes ?? []
            }
        };

    [Fact]
    public void CatalogUsesLenovoMachineTypeWithoutMatchingOtherVariants()
    {
        var target = new DriverTarget("X64", 22000, null, "LENOVO", "MT_21AA");
        var system = Inventory.System with { Manufacturer = "Lenovo", Model = "21AA0012UK" };
        Assert.True(DriverCatalogMatching.Targets(target, system));
        Assert.True(DriverCatalogMatching.Targets(target, system with { Model = "ThinkPad", Sku = "LENOVO_MT_21AA_BU_Think" }));
        Assert.False(DriverCatalogMatching.Targets(target, system with { Sku = "LENOVO_MT_21AB_BU_Think" }));
        Assert.False(DriverCatalogMatching.Targets(target, system with { Manufacturer = "Other" }));
    }

    [Fact]
    public void SourceClaimsAndPackageVersionDoNotEstablishCompatibilityOrWhql()
    {
        var update = Candidate("listed");
        update = update with { Catalog = update.Catalog! with { ClaimsWhql = true, PayloadSignatureValid = true } };
        var match = DriverCatalogMatching.Evaluate(update, Inventory);
        Assert.Equal(DriverApplicability.Unknown, match.Applicability);
        Assert.Equal(DriverCertification.Unverified, match.Update.Certification);
        Assert.Equal("621.24", match.Update.Catalog!.PackageVersion);
        Assert.Empty(match.Update.Version);
        Assert.Same(Device, Assert.Single(match.Devices));
        Assert.Empty(match.Comparisons);
    }

    [Fact]
    public void CachedNvidiaOfferRetainsItsLicensePage()
    {
        var catalog = JsonSerializer.Deserialize<DriverCatalogRecord>("""
            { "References": [], "Payloads": [], "ScanLicensePage": "https://www.nvidia.com/license" }
            """);
        Assert.Equal(new Uri("https://www.nvidia.com/license"), catalog?.LicensePage);
    }

    [Fact]
    public void ComponentEvidenceUsesActualInfVersionAndPreservesBundleAndIdentifierOrder()
    {
        var update = Candidate("bundle", components:
            [Inf(Subsystem), Inf("SWC\\GENERIC", "12.0", "SoftwareComponent") with { Inf = "addon.inf" }]);
        var result = DriverCatalogMatching.Evaluate(update, Inventory);
        Assert.Equal(DriverApplicability.PackageMatch, result.Applicability);
        Assert.Equal(DriverCertification.Whql, result.Update.Certification);
        Assert.Equal("32.0.0.0", result.Update.Version);
        Assert.Equal("621.24", result.Update.Catalog!.PackageVersion);
        Assert.Equal(2, result.Update.Catalog.Components.Length);
        var comparison = Assert.Single(result.Comparisons);
        Assert.Equal(DriverVersionRelation.Newer, comparison.VersionRelation);
        Assert.Equal(0, comparison.DeviceIdentifier.Order);
        Assert.True(comparison.MoreSpecificIdentifier);
    }

    [Theory]
    [InlineData("40.0.0.0", "31.0.0.0", false)]
    [InlineData("20.0.0.0", "32.0.0.0", true)]
    public void UsesDriverVerFromTheInstallSectionForTheMatchedDevice(string global, string effective, bool upgrade)
    {
        var component = Inf(Subsystem, global, date: "2025-03-01") with
        {
            InstallSections =
            [
                new("Other.NTamd64", "99.0.0.0", "2026-01-01", [new(BaseId, DriverIdentifierKind.Hardware, 0)]),
                new("Device.NTamd64", effective, "2025-03-01", [new(Subsystem, DriverIdentifierKind.Hardware, 0)])
            ]
        };
        var update = Candidate("per-device", components: [component]);

        var comparisons = DriverCatalogMatching.Evaluate(update, Inventory).Comparisons;
        var matched = Assert.Single(comparisons, item => item.DeviceIdentifier.Value == Subsystem);
        Assert.Equal(effective, matched.Version);
        Assert.Equal(1, matched.InfIdentifier.Order + 1);
        var (updates, _) = DriverCatalogMatching.ClassifyCandidates([update], Inventory, new(), default);
        if (upgrade) Assert.Equal(effective, Assert.Single(updates).Update.Version);
        else Assert.Empty(updates);
    }

    [Fact]
    public void SubsystemAndOemAndBuildAreIndependentRestrictions()
    {
        var wrongSubsystem = Candidate("variant", components: [Inf(BaseId + "&SUBSYS_EEEE1462")]);
        Assert.Equal(DriverApplicability.Incompatible, DriverCatalogMatching.Evaluate(wrongSubsystem, Inventory).Applicability);
        var candidate = Candidate("oem", components: [Inf(Subsystem)]);
        var constrained = candidate with { Catalog = candidate.Catalog! with { Target = new("X64", 26200, null, "Test OEM", "Test PC") } };
        Assert.Equal(DriverApplicability.Incompatible, DriverCatalogMatching.Evaluate(constrained, Inventory).Applicability);
        constrained = constrained with { Catalog = constrained.Catalog! with { Target = new("X64", 26100, 26100, "Other OEM") } };
        Assert.Equal(DriverApplicability.Incompatible, DriverCatalogMatching.Evaluate(constrained, Inventory).Applicability);
    }

    [Theory]
    [InlineData("Extension", "32.0", DriverVersionRelation.NotComparable)]
    [InlineData("SoftwareComponent", "32.0", DriverVersionRelation.NotComparable)]
    [InlineData("Display", "Marketing Release X", DriverVersionRelation.Unknown)]
    [InlineData("Display", "31.0", DriverVersionRelation.Older)]
    public void VersionComparisonRetainsUnknownRelatedAndOlderCandidates(string className, string version, DriverVersionRelation relation)
    {
        var update = Candidate("candidate", components: [Inf(Subsystem, version, className, "2024-01-01")]);
        Assert.Equal(relation, Assert.Single(DriverCatalogMatching.Evaluate(update, Inventory).Comparisons).VersionRelation);
    }

    [Fact]
    public void ExactFilesAndSourceRevisionsAreDeduplicatedAndSharedInfBundlesAreKept()
    {
        var first = Candidate("first", hashes: ["A", "B"], components: [Inf(Subsystem)]);
        var listing = Candidate("first", hashes: ["A", "B"], components: [Inf(Subsystem)]);
        var sameFiles = Candidate("mirror", DriverSources.MicrosoftCatalog, hashes: ["A", "B"], components: [Inf(Subsystem)]);
        var sharedInf = Candidate("different", hashes: ["A", "C"], components: [Inf(Subsystem)]);
        var alternate = Candidate("channel", branch: "Game Ready", hashes: ["A", "B"], components: [Inf(Subsystem)]);
        var revised = Candidate("first", revision: "2", hashes: ["D"], components: [Inf(Subsystem)]);
        var candidates = DriverCatalogMatching.Deduplicate([first, listing, sameFiles, sharedInf, alternate, revised]);
        Assert.Equal(4, candidates.Count);
        Assert.Equal([DriverSources.Nvidia, DriverSources.MicrosoftCatalog], candidates[0].Catalog!.References.Select(reference => reference.Source));
        Assert.Contains(candidates, item => item.Id == "different");
        Assert.Contains(candidates, item => item.Id == "channel");
        Assert.Contains(candidates, item => item.Catalog!.References.Any(reference => reference.Revision == "2"));
    }

    [Fact]
    public void NewestVerifiedUpgradeIsSelectedPerChannelAndDeviceMatch()
    {
        var studio = Candidate("studio", components: [Inf(Subsystem, "32.1", date: "2026-03-01")]);
        var older = Candidate("studio-old", components: [Inf(Subsystem, "34.0", date: "2026-01-01")]);
        var gaming = Candidate("grd", branch: "Game Ready", components: [Inf(Subsystem, "32.0", date: "2026-02-01")]);
        var (results, excluded) = DriverCatalogMatching.ClassifyCandidates([studio, older, gaming], Inventory, new(), default);
        Assert.Equal(["studio", "grd"], results.Select(result => result.Update.Id));
        Assert.Equal(1, excluded);
        Assert.True(Assert.Single(results[0].Comparisons).NewestFound);
        Assert.True(Assert.Single(results[1].Comparisons).NewestFound);
    }

    [Fact]
    public void GenericUpgradeCannotDisplaceAnInstalledSubsystemMatch()
    {
        var inventory = Inventory with { Devices = [Device with { MatchingDeviceId = Subsystem }] };
        var generic = Candidate("generic", components: [Inf(BaseId)]);

        var (results, _) = DriverCatalogMatching.ClassifyCandidates([generic], inventory, new() { OnlyWhqlUpdates = false }, default);

        Assert.Empty(results);
    }

    [Fact]
    public void EquivalentOffersFromTheMicrosoftFeedsPreferTheNativeOffer()
    {
        var catalog = Candidate("catalog", DriverSources.MicrosoftCatalog, branch: "", components: [Inf(Subsystem)]);
        var native = Candidate("native", DriverSources.WindowsUpdate, branch: "Windows Update", components: [Inf(Subsystem)]);

        var (results, _) = DriverCatalogMatching.ClassifyCandidates([catalog, native], Inventory, new(), default);

        Assert.Equal(native.Id, Assert.Single(results).Update.Id);
    }

    [Fact]
    public async Task ScanRetainsApplicableListingsAsPendingWithoutRequiringLicenseConsent()
    {
        var inventory = new Mock<IDriverInventorySource>();
        inventory.Setup(item => item.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Inventory);
        var source = new Mock<IDriverUpdateSource>();
        source.SetupGet(item => item.Source).Returns(DriverSources.Nvidia);
        source.Setup(item => item.Supports(Inventory)).Returns(true);
        var listing = Candidate("large") with { SizeBytes = 1100L << 20 };
        listing = listing with { Catalog = listing.Catalog! with
        {
            Payloads = [new(new("https://download.nvidia.com/driver.exe"), [])],
            ClaimsWhql = true,
            LicenseRequired = true,
            Verification = DriverVerification.LicenseRequired
        } };
        var otherDevice = Candidate("different-device");
        otherDevice = otherDevice with { Catalog = otherDevice.Catalog! with { ListedHardwareIds = [@"PCI\OTHER"] } };
        var otherPlatform = Candidate("different-platform");
        otherPlatform = otherPlatform with { Catalog = otherPlatform.Catalog! with { Target = new("ARM64") } };
        source.Setup(item => item.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([listing, otherDevice, otherPlatform], []));

        var report = await new DriverScanService(inventory.Object, [source.Object]).ScanAsync(new(), null, default);

        var pending = Assert.Single(report.PendingUpdates);
        Assert.Equal(listing, pending.Update);
        Assert.Same(Device, Assert.Single(pending.Devices));
        Assert.Equal(DriverApplicability.Unknown, pending.Applicability);
        Assert.Empty(pending.Comparisons);
        Assert.Empty(report.Updates);
        Assert.Equal(2, report.ExcludedUpdates);
        Assert.Equal(DriverSourceState.Success, Assert.Single(report.Sources).State);
        Assert.Empty(report.Notices);
    }

    [Fact]
    public void PendingListingsRequirePresentHardwareExceptForModelSpecificBiosNotices()
    {
        var pc = Inventory with { Devices = [Device, Device with { InstanceId = "old", Present = false, HardwareIds = [@"PCI\OLD"] }] };
        var listing = Candidate("bios", DriverSources.Acer);
        var bios = listing with { Title = "System BIOS", Catalog = listing.Catalog! with
        {
            Target = new(Oem: "Test OEM", Model: "Test PC"), ListedHardwareIds = [], Family = "BIOS"
        } };
        var variant = bios with { Title = "Wireless", Catalog = bios.Catalog! with { Family = "Network" } };
        var unrelated = bios with { Catalog = bios.Catalog! with { Target = new(Oem: "Test OEM", Model: "Other") } };
        var old = Candidate("old", DriverSources.WindowsUpdate);
        old = old with { Catalog = old.Catalog! with { ListedHardwareIds = [@"PCI\OLD"] } };
        var native = Candidate("present", DriverSources.WindowsUpdate);
        var (rows, offers) = DriverCatalogMatching.PendingCandidates(
            [bios, variant, unrelated, bios with { HardwareId = @"PCI\OLD" }, old, native with { ClassName = "Net" }, native], pc, default);
        Assert.Equal(2, offers);
        Assert.Equal([bios, native], rows.Select(row => row.Update));
    }

    [Fact]
    public void PendingListingsGroupByNameVersionAndSizeAfterSelectingNewestDeviceRelease()
    {
        DriverUpdate Listing(string id, string version, long size)
        {
            var update = Candidate(id, DriverSources.MicrosoftCatalog, branch: "");
            var url = new Uri($"https://catalog.s.download.windowsupdate.com/drivers/{id}.cab");
            return update with
            {
                Title = $"Intel net Driver Update ({version})", SizeBytes = size,
                Catalog = update.Catalog! with
                {
                    PackageVersion = version, Payloads = [new(url, [])],
                    References = [update.Catalog.References[0] with { Payloads = [url] }]
                }
            };
        }

        var first = Listing("one", "24.80.0.2", 35000000);
        var alias = Listing("two", "24.80.0.2", 35000000) with { Date = "2026-09-15", Title = "INTEL NET DRIVER UPDATE (24.80.0.2)" };
        var otherSize = Listing("larger", "24.80.0.2", 35000001);
        var older = Listing("old", "24.9.0.7", 28000000) with { Date = "2026-12-31" };
        var otherName = Listing("other", "24.80.0.2", 35000000) with { Title = "Intel Bluetooth" };
        var (rows, offers) = DriverCatalogMatching.PendingCandidates([older, first, alias, otherSize, otherName], Inventory, default);
        Assert.Equal(5, offers);
        Assert.Equal(["one", "larger", "other"], rows.Select(row => row.Update.Id));
        Assert.Equal(["one", "two"], rows[0].Update.Catalog!.References.Select(reference => reference.Id));
        Assert.Same(first.Catalog!.Payloads, rows[0].Update.Catalog!.Payloads);
    }

    [Fact]
    public void UefiListingsCompareAgainstTheFirmwareDeviceAndKeepNewerOffers()
    {
        const string id = @"UEFI\RES_{11111111-2222-3333-4444-555555555555}";
        var device = Device with { ClassName = "Firmware", Version = "5.43.1.17", HardwareIds = [id] };
        var inventory = Inventory with { Devices = [device], System = Inventory.System with { BiosVersion = "V1.17" } };
        var entry = Candidate("firmware", DriverSources.MicrosoftCatalog);
        foreach (var release in new[] { "5.43.1.16", "5.43.1.17", "5.43.1.18" })
        {
            var update = entry with { Catalog = entry.Catalog! with { ListedHardwareIds = [id], PackageVersion = release } };
            var (rows, _) = DriverCatalogMatching.PendingCandidates([update], inventory, default);
            Assert.Equal(release == "5.43.1.18" ? 1 : 0, rows.Length);
        }
    }

    [Fact]
    public void MicrosoftLegacyTitlesUseTheExplicitReleaseWhenTheVersionColumnIsUnavailable()
    {
        DriverUpdate Listing(string id, string name, string version)
        {
            var update = Candidate(id, DriverSources.MicrosoftCatalog, branch: "");
            return update with { Title = name, SizeBytes = 5000, Catalog = update.Catalog! with { PackageVersion = version } };
        }
        var current = Listing("current", "Vendor Bluetooth Driver Update (24.10.0.2)", "24.10.0.2");
        var alias = Listing("legacy", "Vendor - Bluetooth - 24.10.0.2", "n/a");
        var older = Listing("old", "Vendor - Bluetooth - 24.9.0.9", "24.9.0.9");
        var different = Listing("net", "Vendor - net - 24.9.0.9", "n/a");
        var (rows, offers) = DriverCatalogMatching.PendingCandidates([current, alias, older, different], Inventory, default);
        Assert.Equal(4, offers);
        Assert.Equal(["current", "net"], rows.Select(row => row.Update.Id));
        Assert.Equal(2, rows[0].Update.Catalog!.References.Length);
        Assert.Equal("24.9.0.9", rows[1].Update.Catalog!.PackageVersion);
        Assert.Empty(rows[1].Update.Version);
    }

    [Fact]
    public void PendingLicensedDriversKeepHighestApplicableVersionPerChannel()
    {
        static DriverUpdate Release(string version, string channel)
        {
            var update = Candidate(version, branch: channel);
            return update with
            {
                Title = "NVIDIA Studio Driver", SizeBytes = 1L << 30,
                Catalog = update.Catalog! with { PackageVersion = version, LicenseRequired = true,
                    Verification = DriverVerification.LicenseRequired }
            };
        }

        var incompatible = Release("622.01", "Studio");
        incompatible = incompatible with { Catalog = incompatible.Catalog! with { Target = new("Arm64") } };
        var (rows, offers) = DriverCatalogMatching.PendingCandidates(
            [Release("621.40", "Studio · R620"), Release("621.47", "Studio · R621"), Release("621.14", "Studio · R621"),
                Release("620.10", "Game Ready"), incompatible], Inventory, default);
        Assert.Equal(4, offers);
        Assert.Equal(["621.47", "620.10"], rows.Select(row => row.Update.Id));
        Assert.True(rows[0].Update.Catalog!.LicenseRequired);
        Assert.Equal("621.47", Assert.Single(rows[0].Update.Catalog!.References).Id);
    }

    [Fact]
    public async Task ScanGroupsMicrosoftListingsForTheSameFilesAndMatchingDevices()
    {
        const string otherId = @"PCI\VEN_10DE&DEV_9999";
        var otherDevice = Device with { InstanceId = "other", HardwareIds = [otherId] };
        var snapshot = Inventory with { Devices = [Device, otherDevice] };
        DriverPayload[] files =
        [
            new(new("https://catalog.s.download.windowsupdate.com/drivers/primary.cab"), [new("SHA256", new string('A', 64))]),
            new(new("https://catalog.s.download.windowsupdate.com/drivers/companion.cab"), [new("SHA256", new string('B', 64))])
        ];
        var unavailable = Listing("later-windows", 26200, Subsystem, files);
        var first = Listing("windows-22h2", 22621, Subsystem, files);
        var alias = Listing("windows-24h2", 26100, Subsystem, [files[1], files[0]]);
        var otherFiles = Listing("different-files", 26100, Subsystem,
            [files[0] with { Hashes = [new("SHA256", new string('C', 64))] }, files[1]]);
        var otherTarget = Listing("different-device", 26100, otherId, files);
        var inventory = new Mock<IDriverInventorySource>();
        inventory.Setup(item => item.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
        var source = new Mock<IDriverUpdateSource>();
        source.SetupGet(item => item.Source).Returns(DriverSources.MicrosoftCatalog);
        source.Setup(item => item.Supports(snapshot)).Returns(true);
        source.Setup(item => item.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([unavailable, first, alias, otherFiles, otherTarget], []));

        var report = await new DriverScanService(inventory.Object, [source.Object]).ScanAsync(new(), null, default);

        Assert.Equal([first.Id, otherFiles.Id, otherTarget.Id], report.PendingUpdates.Select(match => match.Update.Id));
        var pending = report.PendingUpdates[0];
        var catalog = pending.Update.Catalog!;
        Assert.Equal([first.Id, alias.Id], catalog.References.Select(reference => reference.Id));
        Assert.Same(first.Catalog!.Target, catalog.Target);
        Assert.Same(files, catalog.Payloads);
        Assert.Same(Device, Assert.Single(pending.Devices));
        Assert.Equal(DriverApplicability.Unknown, pending.Applicability);
        Assert.Equal(DriverVerification.Metadata, catalog.Verification);
        Assert.Empty(catalog.ContentSha256);
        Assert.Empty(report.Updates);
        Assert.Equal(1, report.ExcludedUpdates);
        Assert.Equal(5, Assert.Single(report.Sources).Records);

        static DriverUpdate Listing(string id, int minimumBuild, string hardwareId, DriverPayload[] payloads)
        {
            var update = Candidate(id, DriverSources.MicrosoftCatalog, branch: "");
            var catalog = update.Catalog!;
            return update with { HardwareId = hardwareId, Catalog = catalog with
            {
                Target = new("X64", MinBuild: minimumBuild), ListedHardwareIds = [hardwareId], Payloads = payloads,
                References = [catalog.References[0] with { Payloads = payloads.Select(payload => payload.Url).ToArray() }]
            } };
        }
    }

    [Fact]
    public async Task SourcesShareSnapshotAndFailureDoesNotHideVerifiedUpgrades()
    {
        var inventory = new Mock<IDriverInventorySource>();
        inventory.Setup(source => source.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Inventory);
        var offline = new Mock<IDriverUpdateSource>();
        offline.SetupGet(source => source.Source).Returns(DriverSources.Intel);
        offline.Setup(source => source.SearchAsync(It.IsAny<DriverDiscoveryContext>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DriverScanException("Intel unavailable"));
        var available = new Mock<IDriverUpdateSource>();
        available.SetupGet(source => source.Source).Returns(DriverSources.Nvidia);
        var options = new DriverScanOptions { Sources = DriverSources.Intel | DriverSources.Nvidia };
        available.Setup(source => source.SearchAsync(It.Is<DriverDiscoveryContext>(context =>
                ReferenceEquals(context.Inventory, Inventory) && ReferenceEquals(context.Options, options)), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DriverUpdateSearchResult([Candidate("metadata"), Candidate("verified", components: [Inf(Subsystem)])], []));
        var report = await new DriverScanService(inventory.Object, [offline.Object, available.Object]).ScanAsync(options, null, default);
        Assert.True(report.UpdatesChecked);
        Assert.Contains(report.Sources, item => item.Source == DriverSources.Intel && item.State == DriverSourceState.Unavailable);
        Assert.Equal("verified", Assert.Single(report.Updates).Update.Id);
        Assert.Equal("metadata", Assert.Single(report.PendingUpdates).Update.Id);
        Assert.Equal(0, report.ExcludedUpdates);
    }
}
