using System.Xml.Linq;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Dell;

/// <summary>Filters Dell's complete client catalog and resolves matching per-model manifests from its index.</summary>
internal sealed class DellDriverSource(OfficialDriverHttp http, string? temporaryDirectory = null)
    : OfficialDriverSource(http, DriverSources.Dell, temporaryDirectory)
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.dell.com" or "downloads.dell.com" or "dl.dell.com");

    protected override Uri SupportPage { get; } = new("https://www.dell.com/support/home/");
    private static readonly Uri Distribution = new("https://downloads.dell.com/");
    private static readonly Uri Catalog = new(Distribution, "catalog/CatalogPC.cab");
    private static readonly Uri Index = new(Distribution, "catalog/CatalogIndexPC.cab");

    public override bool Supports(DriverInventory inventory) =>
        Client(inventory.System) && Contains(inventory.System.Manufacturer, "Dell") && inventory.System.Model.Length > 0;

    protected override async Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        var system = inventory.System;
        if (!Supports(inventory))
        { query.Unsupported("No supported Dell Windows client identity was detected."); return; }
        var indexCatalogFound = false;
        try
        {
            var index = await query.XmlAsync(Index, ct).ConfigureAwait(false);
            if (index.Root?.Name.LocalName != "ManifestIndex") throw new DriverScanException("Dell's client catalog index format changed.");
            foreach (var group in Descendants(index, "GroupManifest").Where(group => Descendants(group, "Model").Any(model => Matches(model, system))))
            {
                var latest = Attr(group, "latest");
                var entry = Elements(group, "ManifestInformation").FirstOrDefault(element => Attr(element, "id") == latest);
                if (entry is null || Attr(entry, "path").Length == 0) continue;
                var uri = Link(Distribution, Attr(entry, "path"));
                var manifest = await query.XmlAsync(uri, ct, PublishedHashes(entry)).ConfigureAwait(false);
                ReadManifest(query, manifest, inventory, uri, modelScoped: true);
                indexCatalogFound = true;
            }
        }
        catch (Exception ex) when (IsSourceError(ex)) { query.Failure(ex.Message); }

        if (!indexCatalogFound || query.Updates.Count == 0)
        {
            var manifest = await query.XmlAsync(Catalog, ct).ConfigureAwait(false);
            ReadManifest(query, manifest, inventory, Catalog, modelScoped: false);
        }
        if (query.Updates.Count == 0) query.Unsupported($"{system.Model}: no matching drivers were found in Dell's client catalogs.");
    }

    private static bool Matches(XElement model, DriverSystemContext system) =>
        (system.Sku.Length >= 4 && system.Sku.Equals(Attr(model, "systemID"), StringComparison.OrdinalIgnoreCase)) ||
        ModelKey(Field(model, "Display")) == ModelKey(system.Model);

    private void ReadManifest(Query query, XDocument document, DriverInventory inventory, Uri descriptor, bool modelScoped)
    {
        if (document.Root?.Name.LocalName != "Manifest") throw new DriverScanException("Dell's client driver manifest format changed.");
        var system = inventory.System;
        var ids = inventory.Devices.Where(device => device.Present).SelectMany(DriverCatalogMatching.Identifiers)
            .Select(id => id.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Descendants(document, "SoftwareComponent"))
        {
            var kind = Elements(entry, "ComponentType").Select(type => Attr(type, "value")).FirstOrDefault();
            if (kind is not ("DRVR" or "BIOS" or "FRMW")) continue;
            var models = Descendants(entry, "Model").ToArray();
            if (!(modelScoped && models.Length == 0) && !models.Any(model => Matches(model, system))) continue;
            var relevantOs = Descendants(entry, "OperatingSystem").Where(os =>
                Attr(os, "osArch").Equals(system.Architecture, StringComparison.OrdinalIgnoreCase) &&
                Contains(Field(os, "Display"), Windows11(system) ? "Windows 11" : "Windows 10")).ToArray();
            if (relevantOs.Length == 0 && (kind == "DRVR" || Descendants(entry, "OperatingSystem").Any())) continue;
            var hardware = Descendants(entry, "PCIInfo").Select(PciId).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (hardware.Length > 0 && !hardware.Any(ids.Contains)) continue;
            var title = Elements(entry, "Name").Select(name => Field(name, "Display")).FirstOrDefault() ?? "";
            var url = OptionalLink(Distribution, Attr(entry, "path"));
            if (url is null) { query.Partial($"{title}: Dell did not publish a payload path."); continue; }
            var landing = Elements(entry, "ImportantInfo").Select(info => Attr(info, "URL")).FirstOrDefault() ?? "";
            if (landing.StartsWith("http://www.dell.com/", StringComparison.OrdinalIgnoreCase)) landing = "https://" + landing[7..];
            var category = Elements(entry, "Category").Select(item => Field(item, "Display")).FirstOrDefault() ?? "";
            var criticality = Elements(entry, "Criticality").Select(item => Field(item, "Display")).FirstOrDefault() ?? "";
            var sourceId = Attr(entry, "releaseID");
            if (sourceId.Length == 0) sourceId = Attr(entry, "identifier");
            query.Add(sourceId, title, Group(title, @"\b(Intel|AMD|NVIDIA|Realtek|Dell|Qualcomm|Broadcom)\b"),
                Attr(entry, "vendorVersion"), Attr(entry, "releaseDate"), category, ClientTarget(system, system.Manufacturer, system.Model)
                    with { Os = string.Join(", ", relevantOs.Select(os => Field(os, "Display")).Distinct()) },
                OptionalLink(SupportPage, landing) ?? SupportPage, kind == "DRVR" ? [new(url, PublishedHashes(entry))] : [], Size(Attr(entry, "size")),
                criticality.Length > 0 ? "OEM · " + criticality : "OEM", descriptor, hardware,
                revision: Attr(entry, "dellVersion") + "|" + Attr(entry, "dateTime"),
                oemRecommended: criticality.Equals("Recommended", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static DriverHash[] PublishedHashes(XElement entry) => Elements(entry, "Cryptography")
        .SelectMany(node => Elements(node, "Hash")).Select(node => new DriverHash(Attr(node, "algorithm"), node.Value.Trim()))
        .Concat(Hashes(("MD5", Attr(entry, "hashMD5")))).Distinct().ToArray();

    private static string PciId(XElement item)
    {
        var vendor = Attr(item, "vendorID");
        var device = Attr(item, "deviceID");
        if (!Rx(@"^[0-9a-f]{4}$").IsMatch(vendor) || !Rx(@"^[0-9a-f]{4}$").IsMatch(device)) return "";
        var subsystem = Attr(item, "subDeviceID") + Attr(item, "subVendorID");
        return $"PCI\\VEN_{vendor}&DEV_{device}" + (Rx(@"^[0-9a-f]{8}$").IsMatch(subsystem) ? $"&SUBSYS_{subsystem}" : "");
    }
}
