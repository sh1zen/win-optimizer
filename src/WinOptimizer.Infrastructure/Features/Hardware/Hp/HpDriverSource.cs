using System.Xml.Linq;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Hp;

/// <summary>Uses the HPIA platform list and only the matching SoftPaq reference catalog.</summary>
internal sealed class HpDriverSource(OfficialDriverHttp http, string? temporaryDirectory = null)
    : OfficialDriverSource(http, DriverSources.Hp, temporaryDirectory)
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "support.hp.com" or "hpia.hpcloud.hp.com" or "ftp.hp.com" or "ftp.ext.hp.com");

    protected override Uri SupportPage { get; } = new("https://support.hp.com/us-en/drivers");
    private static readonly Uri Reference = new("https://hpia.hpcloud.hp.com/ref/");

    private static bool SupportedSystem(DriverSystemContext system) => X64Client(system) &&
        (Contains(system.Manufacturer, "Hewlett-Packard") || Rx(@"^HP\b").IsMatch(system.Manufacturer));

    private static bool HasPlatformId(DriverSystemContext system) => Rx(@"^[0-9a-f]{4}$").IsMatch(system.BoardProduct);

    public override bool Supports(DriverInventory inventory) => SupportedSystem(inventory.System) && HasPlatformId(inventory.System);

    protected override async Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        var system = inventory.System;
        if (!SupportedSystem(system))
        { query.Unsupported("No supported HP x64 Windows client identity was detected."); return; }
        var id = system.BoardProduct.ToLowerInvariant();
        if (!HasPlatformId(system)) { query.Unsupported("HP's SMBIOS platform ID is missing."); return; }
        query.Manual = new(SupportPage, "/us-en/search?q=" + Arg(system.Model));
        var platforms = await query.XmlAsync(new(Reference, "platformList.cab"), ct).ConfigureAwait(false);
        if (platforms.Root?.Name.LocalName != "ImagePal") throw new DriverScanException("HP's reference platform catalog format changed.");
        var platform = Descendants(platforms, "Platform").FirstOrDefault(item => Field(item, "SystemID").Equals(id, StringComparison.OrdinalIgnoreCase));
        if (platform is null) { query.Unsupported($"{system.Model}: the HPIA catalog does not list platform {id}."); return; }
        var os = Elements(platform, "OS").FirstOrDefault(item => Field(item, "OSArchitecture") == "64" &&
            int.TryParse(Field(item, "OSBuildId"), out var build) && build == system.Build);
        if (os is null) { query.Unsupported($"{system.Model}: HPIA does not list this Windows build."); return; }
        var release = Field(os, "OSReleaseIdFilename").ToLowerInvariant();
        if (!Rx(@"^[a-z0-9]{3,6}$").IsMatch(release)) throw new DriverScanException("The HPIA catalog did not publish a usable OS release key.");
        var descriptor = new Uri(Reference, $"{id}/{id}_64_{(Windows11(system) ? "11" : "10")}.0.{release}.cab");
        var catalog = await query.XmlAsync(descriptor, ct).ConfigureAwait(false);
        var softpaqs = Descendants(catalog, "UpdateInfo").Where(item => Attr(item, "ColId").Length > 0).ToArray();
        if (softpaqs.Length == 0) throw new DriverScanException("HP's SoftPaq reference did not return a recognized package list.");
        foreach (var package in softpaqs)
        {
            var category = Field(package, "Category");
            if (!category.StartsWith("Driver", StringComparison.OrdinalIgnoreCase) && !FirmwareLabel.IsMatch(category)) continue;
            var idValue = Field(package, "Id");
            var raw = Field(package, "Url");
            if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) raw = "https://" + raw[7..];
            else if (raw.Length > 0 && !raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
            var url = OptionalLink(Reference, raw);
            var title = Field(package, "Name");
            if (url is null) { query.Partial($"{title}: HP did not publish a payload URL."); continue; }
            query.Add(idValue, title, Field(package, "Vendor"), Field(package, "Version"), Field(package, "DateReleased"), category,
                ClientTarget(system, system.Manufacturer, system.Model) with { MinBuild = system.Build, MaxBuild = system.Build },
                query.Manual, [new(url, Hashes(("SHA256", Field(package, "SHA256")), ("MD5", Field(package, "MD5"))))],
                Size(Field(package, "Size")), "OEM", descriptor);
        }
        if (query.Updates.Count == 0) query.Unsupported($"{system.Model}: no driver SoftPaqs were listed for this build.");
    }
}
