using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;
using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;
using WinOptimizer.Infrastructure.Features.Hardware.Acer;
using WinOptimizer.Infrastructure.Features.Hardware.Amd;
using WinOptimizer.Infrastructure.Features.Hardware.AsRock;
using WinOptimizer.Infrastructure.Features.Hardware.Asus;
using WinOptimizer.Infrastructure.Features.Hardware.Dell;
using WinOptimizer.Infrastructure.Features.Hardware.Gigabyte;
using WinOptimizer.Infrastructure.Features.Hardware.Hp;
using WinOptimizer.Infrastructure.Features.Hardware.Intel;
using WinOptimizer.Infrastructure.Features.Hardware.Lenovo;
using WinOptimizer.Infrastructure.Features.Hardware.Microsoft;
using WinOptimizer.Infrastructure.Features.Hardware.Msi;
using WinOptimizer.Infrastructure.Features.Hardware.Nvidia;
using WinOptimizer.Infrastructure.Features.Hardware.Realtek;

namespace WinOptimizer.Infrastructure.Tests.Drivers;

public sealed class DriverCatalogProviderTests : IDisposable
{
    private readonly DriverScanWorkspace _workspace = new(Path.GetTempPath());
    private const string Hardware = "PCI\\VEN_10DE&DEV_2684&SUBSYS_51001462";
    private static readonly DriverSystemContext Windows = new() { Major = 10, Build = 26200, ProductType = 1, Architecture = "X64" };
    private static DriverInventory Inventory(DriverSystemContext system) =>
        new([new("gpu", "NVIDIA GeForce RTX 4090", "Display", "oem.inf", true, "31.0", [Hardware])], [], true, []) { System = system };

    [Theory]
    [InlineData(DriverSources.Amd, "https://drivers.amd.com/catalog.json", true)]
    [InlineData(DriverSources.Amd, "http://drivers.amd.com/catalog.json", false)]
    [InlineData(DriverSources.Amd, "https://drivers.amd.com:8443/catalog.json", false)]
    [InlineData(DriverSources.Amd, "https://user@drivers.amd.com/catalog.json", false)]
    [InlineData(DriverSources.Amd, "https://download.nvidia.com/catalog.json", false)]
    [InlineData(DriverSources.MicrosoftCatalog, "https://cdn.download.windowsupdate.com/package.cab", true)]
    [InlineData(DriverSources.MicrosoftCatalog, "https://cdn.download.windowsupdate.com.example.test/package.cab", false)]
    public void DistributionPolicyRetainsEachPublishersHttpsBoundary(DriverSources source, string url, bool approved) =>
        Assert.Equal(approved, DriverDistributionPolicy.Approved(source, new Uri(url)));

    [Theory]
    [InlineData("Acer", "Nitro AN515-58", "", "", "", DriverSources.Acer)]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS Notebook", "", "", "", DriverSources.Asus)]
    [InlineData("System manufacturer", "System Product Name", "ASUSTeK COMPUTER INC.", "ROG STRIX B650-A", "", DriverSources.Asus)]
    [InlineData("Micro-Star International Co., Ltd.", "PRO B650M-A WIFI", "", "", "", DriverSources.Msi)]
    [InlineData("", "", "GIGABYTE Technology", "B650 AORUS ELITE AX", "", DriverSources.Gigabyte)]
    [InlineData("", "", "ASRock", "B650 Pro RS", "", DriverSources.AsRock)]
    [InlineData("Dell Inc.", "Latitude 5440", "", "", "", DriverSources.Dell)]
    [InlineData("HP", "EliteBook 840", "", "8A43", "", DriverSources.Hp)]
    [InlineData("Hewlett-Packard", "EliteBook", "", "not-an-id", "", (DriverSources)0)]
    [InlineData("LENOVO", "21CB", "", "", "LENOVO_MT_21CB", DriverSources.Lenovo)]
    [InlineData("Other", "Test PC", "Other", "Test Board", "", (DriverSources)0)]
    public void SourceSupportUsesTheOemIdentityAndPresentSupportedHardware(string make, string model,
        string boardMake, string board, string sku, DriverSources oem)
    {
        using var http = Transport(_ => throw new InvalidOperationException("Hardware detection must be local."));
        OfficialDriverSource[] sources = [new MicrosoftDriverCatalogSource(http), new NvidiaDriverSource(http), new AmdDriverSource(http),
            new IntelDriverSource(http), new RealtekDriverSource(http), new AsusDriverSource(http), new MsiDriverSource(http),
            new GigabyteDriverSource(http), new AsRockDriverSource(http), new DellDriverSource(http), new HpDriverSource(http),
            new LenovoDriverSource(http), new AcerDriverSource(http)];
        var pc = Inventory(Windows with { Manufacturer = make, Model = model, BoardManufacturer = boardMake, BoardProduct = board, Sku = sku });
        var amd = new DriverDevice("amd", "Radeon Graphics", "Display", "", false, "", [@"PCI\VEN_1002&DEV_164E"]);
        var intel = new DriverDevice("intel", "Intel Wi-Fi 6 AX200", "Net", "", true, "", [@"PCI\VEN_8086&DEV_2723"]);
        var realtek = new DriverDevice("realtek", "Realtek PCIe GbE", "Net", "", true, "", [@"PCI\VEN_10EC&DEV_8168"]);
        pc = pc with { Devices = [.. pc.Devices, amd, intel, realtek] };
        DriverSources Detected(DriverInventory inventory) => sources.Where(source => source.Supports(inventory))
            .Aggregate((DriverSources)0, (mask, source) => mask | source.Source);

        var expected = oem | DriverSources.MicrosoftCatalog | DriverSources.Nvidia | DriverSources.Intel | DriverSources.Realtek;
        Assert.Equal(expected, Detected(pc));
        Assert.Equal(expected | DriverSources.Amd, Detected(pc with { Devices = [.. pc.Devices, amd with { Present = true }] }));
        Assert.Equal(oem, Detected(pc with { Devices = [] }));
    }

    [Theory]
    [InlineData("Nitro AN515-58")]
    [InlineData("AN515-58")]
    public async Task AcerUsesOfficialDriverRowsForTheDetectedModelAndWindowsVersion(string model)
    {
        const string prefix = "https://global-download.acer.com/GDFiles";
        const string product = "BC=ACER&amp;LC=en&amp;OS=ALL&amp;SC=PA_6&amp;Step3=NITRO+AN515-58";
        static string Row(string path, string query, string title, string category = "Audio") => $"""
            <tr><td>{category}</td><td>{title}</td><td>Realtek</td><td>2024/12/03</td><td>6.0.9658.1</td>
                <td>211.42 MB</td><td><a href="{path}?{query}">Download</a></td></tr>
            """;
        using var http = Transport(request =>
        {
            Assert.Equal("www.acer.com", request.RequestUri!.Host);
            Assert.Equal($"/us-en/support/product-support/{model.Replace(' ', '_')}/downloads", request.RequestUri.AbsolutePath);
            return Response("<table>" +
                Row(prefix + "/Driver/Audio/Audio_Realtek_6.0.9658.1_W11x64_A.zip", product + "&amp;acerid=638688151640163141", "Audio Driver(ALC287)") +
                Row(prefix + "/Driver/Audio/Audio_Realtek_W10x64_A.zip", product, "Windows 10") +
                Row(prefix + "/Driver/Audio/Audio_Realtek_W11x64_A.zip", "Step3=NITRO+AN515-58G", "Similar model") +
                Row(prefix + "/BIOS/BIOS_W11x64_A.zip", product, "BIOS", "BIOS") +
                Row("https://unrelated.example/GDFiles/Driver/Audio/Driver_W11x64_A.zip", product, "Unapproved host") + "</table>");
        });
        var provider = new AcerDriverSource(http);
        var context = new DriverDiscoveryContext(Inventory(Windows with { Manufacturer = "Acer", Model = model }), new());

        var result = await provider.SearchAsync(context, null, default);

        Assert.Equal(DriverSourceState.Success, result.State);
        Assert.Equal(2, result.Updates.Count);
        var bios = Assert.Single(result.Updates, item => item.Catalog!.Family == "BIOS");
        Assert.Empty(bios.Catalog!.Payloads);
        Assert.Equal(model, bios.Catalog.Target.Model);
        var update = Assert.Single(result.Updates, item => item.Catalog!.Family == "Audio");
        Assert.Equal("Acer:638688151640163141", update.Id);
        Assert.Equal("Audio Driver(ALC287)", update.Title);
        Assert.Equal("2024-12-03", update.Date);
        Assert.Equal(model, update.Catalog!.Target.Model);
        Assert.Equal(DriverVerification.Metadata, update.Catalog.Verification);
        Assert.Equal("global-download.acer.com", Assert.Single(update.Catalog.Payloads).Url.Host);
    }

    [Fact]
    public async Task NvidiaSelectsDetectedSeriesAndProductAndRequestsOnlyStudio()
    {
        var requests = new List<Uri>();
        using var http = Transport(request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            if (uri.Host == "gfwsl.geforce.com")
                return Response("""
                    {"Success":"1","IDS":[{"downloadInfo":{"ID":"42","Name":"NVIDIA%20Studio%20Driver","Version":"561.3",
                    "Release":"560","IsCRD":"1","IsWHQL":"1","ReleaseDateTime":"Sep 12, 2025",
                    "DownloadURLFileSize":"1100 MB","DetailsURL":"https://www.nvidia.com/en-us/drivers/details/42/",
                    "DownloadURL":"https://us.download.nvidia.com/Windows/561.3/driver.exe"}}]}
                    """);
            return Response(uri.Query switch
            {
                "?TypeID=1" => Matrix(("GeForce", "1"), ("NVIDIA RTX PRO / RTX / Quadro", "3")),
                "?TypeID=4" => Matrix(("Windows 10 64-bit", "57"), ("Windows 11", "135")),
                "?TypeID=2&ParentID=1" => Matrix(("GeForce RTX 40 Series (Notebooks)", "129"), ("GeForce RTX 40 Series", "127")),
                "?TypeID=3&ParentID=127" => Matrix(("NVIDIA GeForce RTX 4090", "1000"), ("NVIDIA GeForce RTX 4090 D", "1001")),
                _ => throw new InvalidOperationException(uri.AbsoluteUri)
            });
        });
        var result = await new NvidiaDriverSource(http).SearchAsync(new(Inventory(Windows), new() { NvidiaChannels = NvidiaChannels.Studio }), null, default);
        var record = Assert.Single(result.Updates).Catalog!;
        Assert.Equal(DriverSourceState.Success, result.State);
        Assert.Equal("Studio · R560", record.Branch);
        Assert.Equal("561.3", record.PackageVersion);
        Assert.True(record.ClaimsWhql);
        Assert.True(record.LicenseRequired);
        Assert.Equal("www.nvidia.com", record.LicensePage?.Host);
        Assert.Equal(1100L << 20, result.Updates[0].SizeBytes);
        Assert.Equal(DriverCertification.Unverified, result.Updates[0].Certification);
        var lookup = Assert.Single(requests, uri => uri.Host == "gfwsl.geforce.com").Query;
        Assert.Contains("psid=127&pfid=1000&osID=135", lookup);
        Assert.Contains("upCRD=1", lookup);
    }

    [Fact]
    public void AmdPreservesPackageBranchesAndReportsComponentVersionsSeparately()
    {
        var result = AmdDriverSource.ParseReleases(new("https://www.amd.com/en/support/download/drivers.html"), """
            <button class="accordion-button collapsed">Windows 11 - 64-Bit Edition</button>
            <article class="driver-download-details"><h4>AMD Software: Adrenalin Edition</h4>
              <strong>Revision Number</strong><p>Adrenalin 26.11.2 WHQL</p><strong>Release Date</strong><p>2026-11-18</p>
              <a href="https://drivers.amd.com/drivers/adrenalin-26.11.2-win11-a.exe">Download</a>
            </article>
            <article class="driver-download-details"><h4>AMD Software: Adrenalin Edition</h4>
              <strong>Revision Number</strong><p>Adrenalin 26.11.2 WHQL</p>
              <a href="https://drivers.amd.com/drivers/adrenalin-26.11.2-win11-b.exe">Download</a>
            </article>
            <button class="accordion-button collapsed">Ubuntu</button>
            <article class="driver-download-details"><h4>Linux</h4></article>
            """, true);
        Assert.Equal(["Adrenalin A", "Adrenalin B"], result.Select(row => row.Branch));
        Assert.Equal(result[0].Revision, result[1].Revision);
        var chipset = AmdDriverSource.ParseChipsetComponents("""
            <table><tr><td>AMD PCI Device Driver</td><td>1.0.0.91</td><td>1.0.0.91</td></tr>
            <tr><td>AMD GPIO Driver</td><td>2.2.0.138</td><td>2.2.0.138</td></tr></table>
            """);
        Assert.Equal(["AMD PCI Device Driver · 1.0.0.91 · 1.0.0.91", "AMD GPIO Driver · 2.2.0.138 · 2.2.0.138"], chipset);
    }

    [Fact]
    public async Task IntelUsesScopedDownloadAndKeepsItsOwnPublishedDigest()
    {
        var digest = new string('a', 128);
        using var http = IntelTransport("/19351/", $"""
                <p>Version: 24.80.0</p>
                <ul id="button-list-items-0"><li>Windows 11*</li><li>Windows 10, 64-bit*</li></ul>
                <div id="sha-key-panel-0"><p><span>SHA512: </span>{digest}</p></div>
                <p><span class="cmp-button-list__meta-type">EXE</span>72.3 MB</p>
                <a id="button-download-0" href="https://downloadmirror.intel.com/929786/WiFi-24.80.0-Driver64-Win10-Win11.exe">Download</a>
                <button>I accept the terms in the license agreement</button>
                <p>This download is valid for the product(s) listed below.</p><ul><li>Intel® Wi-Fi 6E AX210</li></ul>
                """);
        var inventory = new DriverInventory([new("wireless", "Intel Wi-Fi 6E AX210", "Net", "", true, "", ["PCI\\VEN_8086&DEV_2725"])],
            [], true, []) { System = Windows };
        var result = await new IntelDriverSource(http).SearchAsync(new(inventory, new()), null, default);
        var catalog = Assert.Single(result.Updates).Catalog!;
        Assert.Equal("24.80.0", catalog.PackageVersion);
        Assert.True(catalog.LicenseRequired);
        Assert.Equal(new DriverHash("SHA512", digest), Assert.Single(Assert.Single(catalog.Payloads).Hashes));
    }

    [Theory]
    [InlineData(DriverSources.Msi, "Micro-Star International", "MAG B650 TOMAHAWK WIFI", "https://download.msi.com/driver/test.zip")]
    [InlineData(DriverSources.Gigabyte, "Gigabyte Technology", "B650 AORUS ELITE AX", "https://download.gigabyte.com/driver/test.zip")]
    [InlineData(DriverSources.AsRock, "ASRock", "B650 Pro RS", "https://download.asrock.com/Drivers/AMD/test.zip")]
    public async Task BoardAdaptersResolveOfficialListingsForDetectedModels(DriverSources source, string oem, string model, string payload)
    {
        using var http = Transport(request =>
        {
            var uri = request.RequestUri!;
            if (source == DriverSources.Msi)
            {
                Assert.Contains("product=MAG-B650-TOMAHAWK-WIFI", uri.Query);
                return Response("""
                    {"result":{"downloads":{"LAN":[{"download_id":44,"download_title":"Realtek LAN",
                    "download_url":"FILE_URL","download_version":"1.2.0","download_size":"2 MB"}]}}}
                    """.Replace("FILE_URL", payload, StringComparison.Ordinal));
            }
            if (source == DriverSources.Gigabyte)
            {
                if (uri.AbsolutePath.EndsWith("GetProducts", StringComparison.Ordinal))
                    return Response("""{"data":[{"productName":"B650 AORUS ELITE AX (rev. 1.0)","productId":42}]}""");
                Assert.EndsWith("/Support/42", uri.AbsolutePath);
                return Response("""
                    {"data":[{"key":"download","child":[{"key":"driver","data":[{"filePath":"FILE_URL",
                    "fileName":"Realtek LAN","fileVersion":"1.2.0","info":[{"infoParentId":35,"infoName":"Windows 11 64bit"},
                    {"infoParentId":32,"infoName":"LAN"}]}]}]}]}
                    """.Replace("FILE_URL", payload, StringComparison.Ordinal));
            }
            if (uri.AbsolutePath.EndsWith("index.asp", StringComparison.Ordinal))
                return Response("""<script>var allmodels = [['B650 Pro RS','AM5','AMD B650','ATX']];</script>""");
            Assert.Contains("/AMD/B650%20Pro%20RS/Download.html", uri.AbsoluteUri);
            return Response($"""
                <tr class="osW1164"><td>Realtek LAN driver ver:1.2.0</td><td>Windows 11</td><td>2 MB</td><td>2026/10/05</td>
                <td><a href="{payload}" onclick="ClickRate('LAN','1.2.0');">Download</a></td></tr>
                """);
        });
        OfficialDriverSource adapter = source switch
        {
            DriverSources.Msi => new MsiDriverSource(http),
            DriverSources.Gigabyte => new GigabyteDriverSource(http),
            _ => new AsRockDriverSource(http)
        };
        var snapshot = Inventory(Windows with { BoardManufacturer = oem, BoardProduct = model, BoardVersion = "1.0" });
        var result = await adapter.SearchAsync(new(snapshot, new()), null, default);
        var catalog = Assert.Single(result.Updates).Catalog!;
        Assert.Equal(DriverSourceState.Success, result.State);
        Assert.Equal(model, catalog.Target.Model);
        Assert.Equal(payload, Assert.Single(catalog.Payloads).Url.AbsoluteUri);
    }

    private OfficialDriverHttp IntelTransport(string expectedPath, string html)
    {
        var processes = new Mock<IProcessExecutor>(MockBehavior.Strict);
        processes.Setup(p => p.ExecuteAsync(Path.Combine(Environment.SystemDirectory, "curl.exe"),
            It.Is<string>(args => args.StartsWith("--disable --proto =https") &&
                args.Contains("--url https://www.intel.com/content/www/us/en/download" + expectedPath) &&
                !args.Contains("--location")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = html + "\n200" });
        return new(new HttpClient(new FakeHttp((_, _) => throw new InvalidOperationException())),
            processes.Object, Path.Combine(_workspace.Root, "cache"));
    }

    [Fact]
    public async Task KillerChecksWirelessVariantAndEthernetModelAgainstTheSuite()
    {
        using var http = IntelTransport("/19779/", """
            <p>Version 50.26.1103.2762</p>
            <a id="button-download-0" href="https://downloadmirror.intel.com/1/suite.exe">Download</a>
            <p>This download is valid for the product(s) listed below.</p>
            <ul><li>Killer AX1650 (i/s)</li></ul><p>Ethernet E2600</p>
            """);
        var inventory = new DriverInventory([
            new("wifi", "Killer Wi-Fi AX1650i", "Net", "", true, "", [@"PCI\VEN_8086&DEV_43F0"]),
            new("other", "Killer Wi-Fi AX1650x", "Net", "", true, "", [@"PCI\VEN_8086&DEV_9999"]),
            new("lan", "Killer E2600", "Net", "", true, "", [@"PCI\VEN_10EC&DEV_2600"])], [], true, []) { System = Windows };
        var result = await new IntelDriverSource(http).SearchAsync(new(inventory, new()), null, default);
        Assert.Equal([@"PCI\VEN_8086&DEV_43F0", @"PCI\VEN_10EC&DEV_2600"],
            Assert.Single(result.Updates).Catalog!.ListedHardwareIds);
    }

    [Fact]
    public async Task IntelChipsetReadsTheButtonAndItsOwnDigest()
    {
        var digest = new string('b', 64);
        using var http = IntelTransport("/19347/", $"""
            <meta name="DownloadVersion" content="10.1.20658.8883"/>
            <button data-modal-id="1" data-href="https://downloadmirror.intel.com/1/SetupChipset.exe">Download</button>
            <ul><li>SHA256: {digest}</li></ul>
            """);
        var inventory = new DriverInventory([
            new("chipset", "Intel SMBus", "System", "", true, "", [@"PCI\VEN_8086&DEV_43A3"])], [], true, []) { System = Windows };
        var result = await new IntelDriverSource(http).SearchAsync(new(inventory, new()), null, default);
        var catalog = Assert.Single(result.Updates).Catalog!;
        Assert.Equal("10.1.20658.8883", catalog.PackageVersion);
        Assert.Equal(new DriverHash("SHA256", digest), Assert.Single(Assert.Single(catalog.Payloads).Hashes));
    }

    [Fact]
    public async Task MicrosoftSearchRetriesAfterThrottleAndCachesOnlyTheUsablePage()
    {
        var clock = new TestClock();
        var start = clock.Now;
        var calls = 0;
        using var http = Transport(_ => Response(++calls == 1
            ? "<div id=\"ctl00_catalogBody_searchThrottled\">Too many search requests.</div>"
            : "No results found"), clock);
        var url = new Uri("https://www.catalog.update.microsoft.com/Search.aspx?q=ACPI%5CTEST");
        for (var n = 0; n < 2; n++)
            Assert.Equal("No results found", (await http.ReadAsync(DriverSources.MicrosoftCatalog, url, default)).Text);
        Assert.Equal(2, calls);
        Assert.Equal(TimeSpan.FromMinutes(2), clock.Now - start);
    }

    [Fact]
    public async Task MicrosoftSearchesAllDistinctDeviceModelsAndChecksUefiWithoutDownloading()
    {
        const string guid = "11111111-2222-3333-4444-555555555555";
        const string firmware = @"UEFI\RES_{" + guid + "}";
        var terms = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var http = Transport(request =>
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath == "/ScopedViewInline.aspx")
                return Response($"""
                    <div id="archDiv"><span>Architecture:</span>AMD64</div>
                    <div id="driverhwIDs"><div>{firmware}</div></div>
                    """);
            Assert.Equal("/Search.aspx", url.AbsolutePath);
            var term = Uri.UnescapeDataString(url.Query[3..]);
            terms.Add(term);
            return Response(term != guid ? "no results found" : $"""
                <tr id="{guid}_R0"><td></td><td>System Firmware</td><td>Windows 11</td>
                <td>Drivers (Firmware)</td><td>7/14/2026</td><td>5.43.1.17</td><td>Package</td></tr>
                """);
        }, new TestClock());
        var devices = Enumerable.Range(0, 15).Select(n => new DriverDevice($"device{n}", "Device", "System",
            "", true, "", [$@"ACPI\DEV{n}"])).ToList();
        devices.Add(new("firmware", "Firmware", "Firmware", "", true, "", [firmware, firmware + "&REV_123"]));
        devices.Add(new("audio", "Audio", "SoftwareComponent", "", true, "",
            [@"SWC\VEN_1234", @"swc\ven_1234", @"INTELAUDIO\DSP_CTLR_DEV_1234", @"BTHLE\Dev_123456789ABC"]));
        devices.Add(new("other", "Screen", "Monitor", "", false, "", [@"MONITOR\ABC0001"]));
        devices.Add(new("network", "Network", "Net", "", true, "", [@"PCI\VEN_1234&DEV_5678&SUBSYS_12345678"])
        {
            CompatibleIds = [@"PCI\VEN_1234&DEV_5678", @"PCI\CC_0200", @"PCI\VEN_1234&DEV_5678\INSTANCE"]
        });
        devices.Add(new("usb", "Unknown", "", "", true, "", [])
        {
            CompatibleIds = [@"USB\VID_ABCD&PID_1234&MI_01", @"USB\Class_03", @"USB\VID_ABCD&PID_1234\SERIAL"]
        });
        var inventory = new DriverInventory(devices, [], true, []) { System = Windows };
        var source = new MicrosoftDriverCatalogSource(http);
        Assert.False(source.Supports(inventory with { Devices = devices.Where(device => !device.Present).ToArray() }));
        var result = await source.SearchAsync(new(inventory, new()), null, default);
        Assert.Equal(21, terms.Count);
        Assert.Contains(@"PCI\VEN_1234&DEV_5678&SUBSYS_12345678", terms);
        Assert.Contains(@"PCI\VEN_1234&DEV_5678", terms);
        Assert.Contains(@"USB\VID_ABCD&PID_1234&MI_01", terms);
        Assert.Contains(@"ACPI\DEV14", terms);
        Assert.DoesNotContain(@"MONITOR\ABC0001", terms);
        Assert.Contains(@"SWC\VEN_1234", terms);
        Assert.Contains(@"INTELAUDIO\DSP_CTLR_DEV_1234", terms);
        var update = Assert.Single(result.Updates);
        Assert.Equal(firmware, update.HardwareId);
        Assert.Empty(update.Catalog!.Payloads);
        Assert.Equal("5.43.1.17", update.Catalog.PackageVersion);
    }

    [Fact]
    public async Task MicrosoftCatalogChecksDeclaredSubsystemAndResolvesOfficialDialogFiles()
    {
        const string id = "6c078f26-1eb9-48ce-bb43-6979bb672469";
        using var http = Transport(request => request.RequestUri!.AbsolutePath switch
        {
            "/Search.aspx" => Response($"""
                 <tr id="{id}_R0"><td></td><td>NVIDIA Display Driver Update (32.0.16.1088)</td>
                 <td>Windows 11 Client, version 25H2 and later, Servicing Drivers</td>
                 <td>Drivers (Video)</td><td>7/21/2026</td><td>32.0.16.1088</td>
                 <td><span id="{id}_originalSize">123456</span></td><td>Download</td></tr>
                 """),
            "/ScopedViewInline.aspx" => Response("""
                <div id="archDiv"><span>Architecture:</span>AMD64</div>
                <div id="driverhwIDs"><div>pci\ven_10de&amp;dev_2684&amp;subsys_51001462</div></div>
                """),
            "/DownloadDialog.aspx" when request.Method == HttpMethod.Post => Response($"""
                downloadInformation[0].updateID ='{id}';
                downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/drivers/a.cab';
                downloadInformation[0].files[0].sha256 = 'tQvAkOV2phPJoSYzUCFthi5XCuuoeS9EZd+Zi59AOis=';
                downloadInformation[0].files[1].url = 'https://catalog.s.download.windowsupdate.com/drivers/b.cab';
                """),
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        });
        var source = new MicrosoftDriverCatalogSource(http);
        var result = await source.SearchAsync(new(Inventory(Windows), new()), null, default);
        var update = Assert.Single(result.Updates);
        Assert.Equal(DriverSourceState.Success, result.State);
        Assert.Equal(26200, update.Catalog!.Target.MinBuild);
        Assert.Equal(Hardware, Assert.Single(update.Catalog.ListedHardwareIds), ignoreCase: true);
        Assert.Equal(2, update.Catalog.Payloads.Length);
        Assert.Equal("SHA256", Assert.Single(update.Catalog.Payloads[0].Hashes).Algorithm);
        Assert.Empty(update.Version);
    }

    [Fact]
    public async Task MicrosoftCatalogOverlapsThreeSearchesAndResolvesRepeatedListingsInHardwareOrder()
    {
        const string listing = "6c078f26-1eb9-48ce-bb43-6979bb672469";
        string[] ids = [Hardware, @"PCI\VEN_8086&DEV_2723", @"USB\VID_1234&PID_5678", @"PCI\VEN_1002&DEV_164E"];
        var inventory = Inventory(Windows) with
        {
            Devices = ids.Select(id => new DriverDevice(id, id, "Display", "", true, "", [id])).ToArray()
        };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var searches = 0;
        var details = 0;
        var dialogs = 0;
        using var http = new OfficialDriverHttp(new HttpClient(new FakeHttp(async (request, ct) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/Search.aspx":
                    if (Interlocked.Increment(ref searches) == 3) started.SetResult();
                    await release.Task.WaitAsync(ct);
                    return Response($"""
                        <tr id="{listing}_R0"><td></td><td>Display driver</td><td>Windows 11</td>
                        <td>Drivers (Video)</td><td>7/21/2026</td><td>32.0.16.1088</td><td>Download</td></tr>
                        """);
                case "/ScopedViewInline.aspx":
                    details++;
                    return Response($"""
                        <div id="archDiv"><span>Architecture:</span>AMD64</div>
                        <div id="driverhwIDs"><div>{WebUtility.HtmlEncode(Hardware)}</div></div>
                        """);
                case "/DownloadDialog.aspx":
                    dialogs++;
                    return Response($"""
                        downloadInformation[0].updateID ='{listing}';
                        downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/drivers/a.cab';
                        """);
                default: throw new InvalidOperationException(request.RequestUri.AbsolutePath);
            }
        })), Mock.Of<IProcessExecutor>(), Path.Combine(_workspace.Root, "cache"));

        using var cancellation = new CancellationTokenSource();
        var scan = new MicrosoftDriverCatalogSource(http).SearchAsync(new(inventory, new()), null, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(3, Volatile.Read(ref searches));
            Assert.False(scan.IsCompleted);
            release.SetResult();

            var result = await scan;
            Assert.Equal(DriverSourceState.Success, result.State);
            Assert.Equal(Hardware, Assert.Single(result.Updates).Catalog!.Family);
            Assert.Equal(4, searches);
            Assert.Equal(1, details);
            Assert.Equal(1, dialogs);
        }
        finally
        {
            if (!scan.IsCompleted)
            {
                await cancellation.CancelAsync();
                try { await scan; }
                catch (OperationCanceledException) { }
            }
        }
    }

    [Theory]
    [InlineData(19045, 19045)]
    [InlineData(22000, 22000)]
    public async Task MicrosoftCatalogUsesTheLocalWindowsAudienceAndKeepsSearchingAfterUnresolvedListings(int build, int floor)
    {
        string[] ids = ["00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002",
            "00000000-0000-0000-0000-000000000003", "00000000-0000-0000-0000-000000000004"];
        const string details = """
            <div id="archDiv"><span>Architecture:</span>AMD64</div>
            <div id="driverhwIDs"><div>pci\ven_10de&amp;dev_2684&amp;subsys_51001462</div></div>
            """;
        using var http = Transport(request =>
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath == "/Search.aspx")
                return Response(string.Concat(ids.Select((id, index) => $"""
                    <tr id="{id}_R0"><td></td><td>Driver {index}</td>
                    <td>Windows 10, version 22H2 and later, Windows 11, version 21H2 and later</td>
                    <td>Drivers (Video)</td><td>7/{25 - index}/2026</td><td>1.2.3.4</td><td>Package</td></tr>
                    """)));
            if (url.AbsolutePath == "/ScopedViewInline.aspx")
                return Response(url.Query.EndsWith(ids[0], StringComparison.Ordinal) ? "Details unavailable" : details);
            var form = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            var requested = ids.Single(id => form.Contains(id, StringComparison.Ordinal));
            if (requested == ids[1]) return Response("Download unresolved");
            return Response($"""
                downloadInformation[0].updateID ='{requested}';
                downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/drivers/a.cab';
                """);
        });

        var result = await new MicrosoftDriverCatalogSource(http).SearchAsync(new(Inventory(Windows with { Build = build }), new()), null, default);

        Assert.Equal(DriverSourceState.Partial, result.State);
        Assert.Equal(ids[2..], result.Updates.Select(update => Assert.Single(update.Catalog!.References).Id));
        Assert.All(result.Updates, update => Assert.Equal(floor, update.Catalog!.Target.MinBuild));
        Assert.Contains(result.Notices, note => note.Contains("details layout", StringComparison.Ordinal));
        Assert.Contains(result.Notices, note => note.Contains("resolve this update identity", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MicrosoftCatalogOverlapsListingLookupsAndKeepsOfferOrder()
    {
        string[] ids = ["00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002",
            "00000000-0000-0000-0000-000000000003"];
        var secondDialog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detailLookups = 0;
        using var http = new OfficialDriverHttp(new HttpClient(new FakeHttp(async (request, ct) =>
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath == "/Search.aspx")
                return Response(string.Concat(ids.Select((id, index) => $"""
                    <tr id="{id}_R0"><td></td><td>Driver {index}</td><td>Windows 11</td>
                    <td>Drivers (Video)</td><td>7/{25 - index}/2026</td><td>1.2.3.4</td><td>Package</td></tr>
                    """)));
            if (url.AbsolutePath == "/ScopedViewInline.aspx")
            {
                Interlocked.Increment(ref detailLookups);
                if (url.Query.EndsWith(ids[0], StringComparison.Ordinal))
                    await secondDialog.Task.WaitAsync(ct);
                return Response($"""
                    <div id="archDiv"><span>Architecture:</span>AMD64</div>
                    <div id="driverhwIDs"><div>{WebUtility.HtmlEncode(Hardware)}</div></div>
                    """);
            }
            Assert.Equal("/DownloadDialog.aspx", url.AbsolutePath);
            var form = await request.Content!.ReadAsStringAsync(ct);
            var requested = ids.Single(id => form.Contains(id, StringComparison.Ordinal));
            if (requested == ids[1]) secondDialog.SetResult();
            return Response($"""
                downloadInformation[0].updateID ='{requested}';
                downloadInformation[0].files[0].url = 'https://catalog.s.download.windowsupdate.com/drivers/a.cab';
                """);
        })), Mock.Of<IProcessExecutor>(), Path.Combine(_workspace.Root, "cache"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var result = await new MicrosoftDriverCatalogSource(http).SearchAsync(new(Inventory(Windows), new()), null, cancellation.Token);

        Assert.Equal(ids[..2], result.Updates.Select(update => Assert.Single(update.Catalog!.References).Id));
        Assert.Equal(2, detailLookups);
    }

    [Fact]
    public async Task LenovoResolvesPayloadFromExactMachineTypeAndDescriptorChecksum()
    {
        const string descriptor = """
            <Package id="n3ali04w" version="30.100.2148.1"><Title><Desc id="EN">Intel Serial IO Driver</Desc></Title>
              <Vendor>Lenovo</Vendor><ReleaseDate>2022-05-30</ReleaseDate>
              <Dependencies><_PnPID>ACPI\INTC1055</_PnPID></Dependencies>
              <Files><Installer><File><Name>n3ali04w.exe</Name><CRC>7B523EA91EF8B959EEE41ABD621E04BF1306BE8B26B5AEF05639F9382BAF0C9C</CRC><Size>1418000</Size></File></Installer></Files>
            </Package>
            """;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(descriptor)));
        using var http = Transport(request => request.RequestUri!.AbsolutePath switch
        {
            "/cdrt/td/catalogv2.xml" => Response("<ModelList><Model name='ThinkPad Test'><Types><Type>21CB</Type></Types></Model></ModelList>"),
            "/catalog/21cb_win11.xml" => Response($"""
                <packages count="1"><package><location>https://download.lenovo.com/pccbbs/mobiles/n3ali04w_2_.xml</location>
                <category>Motherboard Devices</category><checksum type="sha256">{hash}</checksum></package></packages>
                """),
            "/pccbbs/mobiles/n3ali04w_2_.xml" => Response(descriptor),
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        });
        var inventory = Inventory(Windows with { Manufacturer = "LENOVO", Sku = "LENOVO_MT_21CB_BU_Think", Model = "ThinkPad Test" });
        var result = await new LenovoDriverSource(http).SearchAsync(new(inventory, new()), null, default);
        var package = Assert.Single(result.Updates).Catalog!;
        Assert.Equal("ThinkPad Test", package.Target.Model);
        Assert.Equal("https://download.lenovo.com/pccbbs/mobiles/n3ali04w.exe", Assert.Single(package.Payloads).Url.AbsoluteUri);
        Assert.Equal("ACPI\\INTC1055", Assert.Single(package.ListedHardwareIds));
    }

    [Fact]
    public async Task MalformedRefreshKeepsLastUsableCatalogAndReportsStaleCoverage()
    {
        var clock = new TestClock();
        var calls = 0;
        using var http = Transport(_ => ++calls == 1 ? Response("""
            <tr><td><a href="/Download/ToDownload?mode=first&amp;type=direct&amp;downloadid=4103">Fast Download</a></td>
              <td>Win11 Auto Installation Program (NetAdapterCx)</td><td>11.031.50</td><td>2026/10/05</td><td>3 MB</td></tr>
            """) : Response("<html><title>Request Rejected</title></html>"), clock);
        var inventory = new DriverInventory([new("realtek", "Realtek Ethernet", "Net", "", true, "", ["PCI\\VEN_10EC&DEV_8125"])], [], true, [])
        { System = Windows };
        var source = new RealtekDriverSource(http);
        var context = new DriverDiscoveryContext(inventory, new());
        var first = await source.SearchAsync(context, null, default);
        Assert.Equal(DriverSourceState.Partial, first.State);
        var firstRecord = Assert.Single(first.Updates);
        clock.Now += TimeSpan.FromHours(13);
        var offline = await source.SearchAsync(context, null, default);
        Assert.Equal(DriverSourceState.Stale, offline.State);
        Assert.Equal(firstRecord.Id, Assert.Single(offline.Updates).Id);
        Assert.Contains(offline.Notices, reason => reason.Contains("CAPTCHA", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MetadataDeadlineStopsUnresponsiveAcerAndKeepsCallerCancellationDistinct()
    {
        var clock = new TestClock();
        using var caller = new CancellationTokenSource();
        var expire = true;
        using var http = new OfficialDriverHttp(new HttpClient(new FakeHttp((_, token) =>
        {
            if (expire) clock.Expire();
            else caller.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The HTTP request is still running.");
        })), Mock.Of<IProcessExecutor>(), Path.Combine(_workspace.Root, "cache"), clock);
        var inventory = Inventory(Windows with { Manufacturer = "Acer", Model = "Nitro AN515-58" });
        var source = new AcerDriverSource(http);
        var result = await source.SearchAsync(new(inventory, new()), null, caller.Token);
        Assert.Equal(DriverSourceState.Unavailable, result.State);
        Assert.Contains(result.Notices, note => note.Contains("25 seconds", StringComparison.Ordinal));
        Assert.False(caller.IsCancellationRequested);
        expire = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.SearchAsync(new(inventory, new()), null, caller.Token));
    }

    [Fact]
    public async Task MetadataCacheSendsValidatorsAndDistinguishesNetworkFailure()
    {
        var clock = new TestClock();
        var calls = 0;
        using var http = Transport(request =>
        {
            if (++calls == 1)
            {
                var response = Response("cached response");
                response.Headers.ETag = new EntityTagHeaderValue("\"fixture\"");
                return response;
            }
            Assert.Equal("\"fixture\"", Assert.Single(request.Headers.IfNoneMatch).Tag);
            return new(HttpStatusCode.ServiceUnavailable);
        }, clock);
        var url = new Uri("https://www.asus.com/support/");
        Assert.Null((await http.ReadAsync(DriverSources.Asus, url, default)).StaleReason);
        clock.Now += TimeSpan.FromHours(13);
        var result = await http.ReadAsync(DriverSources.Asus, url, default);
        Assert.Equal("cached response", result.Text);
        Assert.NotNull(result.StaleReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Http200ChallengesAreNeverReusedOnRescan(bool legacyCache)
    {
        var clock = new TestClock();
        var calls = 0;
        const string challenge = "<html><title>Just a moment…</title></html>";
        var url = new Uri("https://www.asus.com/support/");
        if (legacyCache)
        {
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"http\n{DriverSources.Asus}\n{url}\n")));
            var cache = Directory.CreateDirectory(Path.Combine(_workspace.Root, "cache"));
            await File.WriteAllTextAsync(Path.Combine(cache.FullName, key + ".json"), JsonSerializer.Serialize(new
            { Retrieved = clock.Now, Tag = "\"challenge\"", Modified = (DateTimeOffset?)null, Body = Encoding.UTF8.GetBytes(challenge) }));
        }
        using var http = Transport(request =>
        {
            Assert.Empty(request.Headers.IfNoneMatch);
            return Response(++calls == 1 ? challenge : "recovered source");
        }, clock);

        var failure = await Assert.ThrowsAsync<DriverScanException>(() => http.ReadAsync(DriverSources.Asus, url, default));
        Assert.Contains("CAPTCHA", failure.Message);
        Assert.Equal("recovered source", (await http.ReadAsync(DriverSources.Asus, url, default)).Text);
        Assert.Equal("recovered source", (await http.ReadAsync(DriverSources.Asus, url, default)).Text);
        Assert.Equal(2, calls);
    }

    private static string Matrix(params (string Name, string Id)[] values) =>
        "<LookupValueSearch><LookupValues>" + string.Concat(values.Select(value =>
            $"<LookupValue><Name>{value.Name}</Name><Value>{value.Id}</Value></LookupValue>")) + "</LookupValues></LookupValueSearch>";

    private static HttpResponseMessage Response(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };

    private OfficialDriverHttp Transport(Func<HttpRequestMessage, HttpResponseMessage> handler, TimeProvider? clock = null) =>
        new(new HttpClient(new FakeHttp((request, _) => Task.FromResult(handler(request)))), Mock.Of<IProcessExecutor>(), Path.Combine(_workspace.Root, "cache"), clock);

    public void Dispose() => _workspace.Dispose();

    private sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        public Action Expire { get; private set; } = () => throw new InvalidOperationException("Missing deadline.");
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromSeconds(25))
            {
                Now += dueTime;
                return base.CreateTimer(callback, state, TimeSpan.Zero, period);
            }
            Expire = () => callback(state);
            return Mock.Of<ITimer>();
        }
    }
}
