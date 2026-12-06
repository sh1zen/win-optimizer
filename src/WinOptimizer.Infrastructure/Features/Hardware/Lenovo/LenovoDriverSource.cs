using System.Xml.Linq;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Lenovo;

/// <summary>Resolves Lenovo System Update manifests by machine type and uses the files declared by each package descriptor.</summary>
internal sealed class LenovoDriverSource(OfficialDriverHttp http) : OfficialDriverSource(http, DriverSources.Lenovo)
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "pcsupport.lenovo.com" or "download.lenovo.com" or "support.lenovo.com");

    protected override Uri SupportPage { get; } = new("https://pcsupport.lenovo.com/");
    private static readonly Uri Directory = new("https://download.lenovo.com/cdrt/td/catalogv2.xml");
    private static readonly Uri Distribution = new("https://download.lenovo.com/");

    private static bool SupportedSystem(DriverSystemContext system) => X64Client(system) && Contains(system.Manufacturer, "Lenovo");

    private static string MachineType(DriverSystemContext system)
    {
        var type = Group(system.Sku, @"(?:^|_)MT_([0-9][A-Z0-9]{3})(?=_|$)");
        if (type.Length == 0) type = Group(system.Sku, @"^([0-9][A-Z0-9]{3})$");
        if (type.Length == 0) type = Group(system.Model, @"^([0-9][A-Z0-9]{3})(?:[A-Z0-9]{0,10})$");
        return type.ToLowerInvariant();
    }

    public override bool Supports(DriverInventory inventory) => SupportedSystem(inventory.System) && MachineType(inventory.System).Length > 0;

    protected override async Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        var system = inventory.System;
        if (!SupportedSystem(system))
        { query.Unsupported("No supported Lenovo x64 Windows client identity was detected."); return; }
        var type = MachineType(system);
        if (type.Length == 0) { query.Unsupported("Lenovo's four-character machine type is missing."); return; }
        query.Manual = new(SupportPage, "products/" + type + "/downloads/driver-list");
        var directory = await query.XmlAsync(Directory, ct).ConfigureAwait(false);
        if (directory.Root?.Name.LocalName != "ModelList") throw new DriverScanException("Lenovo's product directory format changed.");
        var model = Descendants(directory, "Model").FirstOrDefault(item => Descendants(item, "Type").Any(entry =>
            entry.Value.Equals(type, StringComparison.OrdinalIgnoreCase)));
        var os = Windows11(system) ? "win11" : "win10";
        var catalogUri = new Uri(Distribution, $"catalog/{type}_{os}.xml");
        XDocument catalog;
        try { catalog = await query.XmlAsync(catalogUri, ct).ConfigureAwait(false); }
        catch (DriverScanException ex) when (model is null && ex.InnerException is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
        { query.Unsupported($"{type}: Lenovo's commercial directory does not list the model and its System Update catalog could not be opened."); return; }
        if (catalog.Root?.Name.LocalName != "packages") throw new DriverScanException("Lenovo's System Update model catalog format changed.");

        var entries = Elements(catalog.Root, "package").Where(item =>
        {
            var category = Field(item, "category");
            return category.Length > 0 && !Rx(@"BIOS|Firmware|Utilities|Applications|Recovery|Diagnostics").IsMatch(category);
        }).ToArray();
        if (entries.Length > 45) query.Partial("Lenovo descriptor lookups are limited to 45 listings per scan.");
        foreach (var entry in entries.Take(45))
        {
            ct.ThrowIfCancellationRequested();
            var category = Field(entry, "category");
            var descriptor = OptionalLink(catalogUri, Field(entry, "location"));
            if (descriptor is null) { query.Partial("A Lenovo catalog entry lacks its package descriptor."); continue; }
            try
            {
                var checks = Elements(entry, "checksum").Select(hash => new DriverHash(Attr(hash, "type"), hash.Value.Trim())).ToArray();
                var detail = await query.XmlAsync(descriptor, ct, checks).ConfigureAwait(false);
                var package = detail.Root;
                if (package?.Name.LocalName != "Package") throw new DriverScanException("Unrecognized Lenovo System Update package descriptor.");
                var title = Descendants(package, "Desc").FirstOrDefault(item => Attr(item, "id") == "EN")?.Value ?? "";
                if (Rx(@"firmware|diagnostic|(?:\bBIOS\b)").IsMatch(title)) continue;
                var id = Attr(package, "id");
                var files = Elements(package, "Files").SelectMany(node => Elements(node, "Installer")).SelectMany(node => Elements(node, "File")).ToArray();
                var payloads = new List<DriverPayload>();
                foreach (var file in files)
                {
                    var name = Field(file, "Name");
                    if (name.Length == 0 || name.IndexOfAny(['/', '\\', ':', '?', '#']) >= 0 || name is "." or "..")
                        throw new DriverScanException("Lenovo returned an invalid descriptor payload name.");
                    var hash = Field(file, "CRC");
                    var algorithm = hash.Length switch { 64 => "SHA256", 40 => "SHA1", 32 => "MD5", _ => "CRC" };
                    payloads.Add(new(Link(descriptor, name), Hashes((algorithm, hash))));
                }
                if (payloads.Count == 0) query.Partial($"{title}: the descriptor does not identify an installer payload.");
                var ids = Descendants(package, "_PnPID").Concat(Descendants(package, "HardwareID")).Select(item => item.Value.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var prerequisites = Descendants(package, "Dependencies").Select(item => item.ToString(SaveOptions.DisableFormatting)).ToArray();
                long? size = files.Length > 0 && files.All(file => Size(Field(file, "Size")) is not null)
                    ? files.Sum(file => Size(Field(file, "Size"))!.Value) : null;
                query.Add(id, title, Field(package, "Vendor"), Attr(package, "version"), Field(package, "ReleaseDate"), category,
                    ClientTarget(system, system.Manufacturer, system.Model), query.Manual, payloads.ToArray(), size, "OEM", descriptor, ids,
                    prerequisites: prerequisites);
            }
            catch (Exception ex) when (IsSourceError(ex)) { query.Failure($"{descriptor}: {ex.Message}"); }
        }
        if (query.Updates.Count == 0) query.Unsupported($"{type}: Lenovo listed no resolved driver records for this Windows version.");
    }
}
