using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Core.Features.Drivers.Services;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Microsoft;

/// <summary>Searches distinct Windows hardware IDs and resolves the Catalog's own download dialog.</summary>
internal sealed class MicrosoftDriverCatalogSource(OfficialDriverHttp http)
    : OfficialDriverSource(http, DriverSources.MicrosoftCatalog)
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.catalog.update.microsoft.com" or "catalog.update.microsoft.com" or
            "download.windowsupdate.com" or "download.microsoft.com" || host.EndsWith(".download.windowsupdate.com", StringComparison.Ordinal) ||
            host.EndsWith(".dl.delivery.mp.microsoft.com", StringComparison.Ordinal),
        Referrer: _ => new("https://www.catalog.update.microsoft.com/"),
        CacheSchema: 3);

    protected override Uri SupportPage { get; } = new("https://www.catalog.update.microsoft.com/");
    private static readonly Regex Row = Rx("""<tr\s+id=["']([0-9a-f-]{36})_R\d+["'][^>]*>(.*?)</tr>""");
    private static readonly Regex Cell = Rx(@"<td\b[^>]*>(.*?)</td>");
    private static readonly Regex Audience = Rx(@"\bWindows\s+(10|11)\b(.*?)(?=\bWindows\s+(?:10|11)\b|$)");
    // Send model IDs, never PnP instance paths, Bluetooth addresses or printer GUIDs.
    private static readonly Regex SearchableId = Rx(
        @"\A(?:(?:PCI\\VEN_|USB\\(?:VID_|ROOT_HUB)|HDAUDIO\\FUNC_|INTELAUDIO\\|ACPI\\|ACPI_HAL\\|HID\\(?:VID_|VEN_)|SWC\\|MONITOR\\|SCSI\\(?:DISK|NVME)|ROOT\\|STORAGE\\|BTH\\MS_|MMDEVAPI\\|PRINTENUM\\Local|ms_|1284_)[A-Z0-9_&.~-]+|acpiapic)\z");

    private static string? SearchTerm(string id)
    {
        if (id.Length > 200) return null;
        const string prefix = @"UEFI\RES_";
        if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return SearchableId.IsMatch(id) ? id : null;
        var resource = id.AsSpan(prefix.Length);
        var revision = resource.IndexOf('&');
        if (revision >= 0) resource = resource[..revision];
        return Guid.TryParseExact(resource, "B", out var guid) ? guid.ToString("D") : null;
    }

    // Include vendor/product pairs reported by Windows, never generic class or instance IDs.
    private static readonly Regex CompatibleModel = Rx(
        @"\A(?:PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?)\z");

    private static IEnumerable<string> DeviceTerms(DriverDevice device) =>
        device.HardwareIds.Select(SearchTerm).OfType<string>()
            .OrderBy(id => Contains(id, "&REV_") ? 1 : 0)
            .Concat(device.CompatibleIds.Where(id => CompatibleModel.IsMatch(id)));

    public override bool Supports(DriverInventory inventory) => Client(inventory.System) &&
        inventory.Devices.Any(device => device.Present && DeviceTerms(device).Any());

    protected override async Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        if (!Client(inventory.System)) { query.Unsupported("The adapter targets Windows 10 and 11 clients."); return; }
        // Give every device a first lookup before cycling through alternate identifiers.
        var present = inventory.Devices.Where(device => device.Present).ToArray();
        var hardware = present
            .SelectMany(device => DeviceTerms(device).Select((term, rank) => (device, term, rank)))
            .OrderBy(item => item.rank).ThenBy(item => DevicePriority(item.device.ClassName)).Select(item => item.term)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (hardware.Length == 0) { query.Unsupported("No supported PnP hardware identifiers were detected."); return; }
        var completed = 0;
        var failures = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var checkedRecords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var system = inventory.System;
        var presentIds = present.SelectMany(DriverCatalogMatching.Identifiers)
            .Select(identifier => identifier.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var batch in hardware.Chunk(3))
            {
                var pages = await Task.WhenAll(batch.Select(FetchSearchPageAsync)).ConfigureAwait(false);
                for (var index = 0; index < batch.Length; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (url, metadata, error) = pages[index];
                    var id = batch[index];
                    if (metadata is null)
                    {
                        var reason = error ?? "Microsoft Update Catalog did not return a response.";
                        if (!failures.TryGetValue(reason, out var ids)) failures[reason] = ids = [];
                        ids.Add(id);
                        continue;
                    }
                    query.RecordFetch(url, metadata);
                    await CollectListingsAsync(id, metadata.Text).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            query.Notices.Add($"Microsoft Update Catalog: {completed}/{hardware.Length} hardware searches completed.");
            foreach (var (error, ids) in failures)
                query.Failure(ids.Count == 1 ? $"{ids[0]}: {error}" : $"{ids.Count} hardware searches: {error}");
            foreach (var version in query.Updates.Where(update => update.Catalog?.Family == "Firmware")
                         .Select(update => update.Catalog!.PackageVersion).Distinct())
                query.Notices.Add($"UEFI firmware · {version}");
        }

        async Task<(Uri Url, OfficialDriverHttp.Metadata? Metadata, string? Error)> FetchSearchPageAsync(string id)
        {
            ct.ThrowIfCancellationRequested();
            var url = new Uri(SupportPage, "Search.aspx?q=" + Arg(id));
            try { return (url, await query.FetchAsync(url, ct).ConfigureAwait(false), null); }
            catch (Exception ex) when (IsSourceError(ex)) { return (url, null, ex.Message); }
        }

        async Task CollectListingsAsync(string id, string html)
        {
            try
            {
                var rows = ParseRows(html);
                completed++;
                var candidates = rows.Select(row => (Row: row, Audiences: Audience.Matches(row.Os).Cast<Match>()
                        .Where(audience => audience.Groups[1].Value == (Windows11(system) ? "11" : "10")).ToArray()))
                    .Where(entry => entry.Audiences.Length > 0)
                    .Select(entry => (entry.Row, Target: new DriverTarget(MinBuild: MinimumBuild(entry.Audiences), Os: entry.Row.Os)))
                    .Where(entry => DriverCatalogMatching.Targets(entry.Target, system))
                    .OrderByDescending(entry => DateOnly.TryParse(entry.Row.Date, CultureInfo.InvariantCulture, out var date) ? date : default).ToArray();
                if (Contains(html, "data-commandName=\"next\"") || candidates.Length > 2)
                    query.Partial($"{id}: checked the first page for up to two matching releases.");
                var found = 0;
                for (var index = 0; index < candidates.Length && found < 2;)
                {
                    // Start only as many lookups as there are open result slots. Commit in listing order.
                    List<Task<Query>> lookups = [];
                    while (index < candidates.Length && lookups.Count < 2 - found)
                    {
                        var (row, target) = candidates[index++];
                        if (checkedRecords.Add(row.Id)) lookups.Add(ResolveListingAsync(id, row, target));
                    }
                    foreach (var result in await Task.WhenAll(lookups).ConfigureAwait(false))
                    {
                        query.Merge(result);
                        found += result.Updates.Count;
                    }
                }
            }
            catch (Exception ex) when (IsSourceError(ex)) { query.Failure($"{id}: {ex.Message}"); }
        }

        async Task<Query> ResolveListingAsync(string hardwareId, Listing row, DriverTarget windowsTarget)
        {
            var result = query.Fork();
            var landing = new Uri(SupportPage, "ScopedViewInline.aspx?updateid=" + row.Id);
            var descriptor = new Uri(SupportPage, "DownloadDialog.aspx");
            try
            {
                var details = await result.HtmlAsync(landing, ct).ConfigureAwait(false);
                var manufacturer = Plain(Group(details, """id="ScopedViewHandler_manufacturer"[^>]*>(.*?)</span>"""));
                var architecture = Plain(Group(details, """id="archDiv"[^>]*>.*?</span>(.*?)</div>"""));
                var declaredIds = Group(details, """id="driverhwIDs"[^>]*>(.*?)</div>\s*</div>""");
                if (architecture.Length == 0 || declaredIds.Length == 0)
                    throw new DriverScanException("Microsoft Catalog driver details layout was not recognized.");
                var ids = Rx(@"<div[^>]*>([^<]+)").Matches(declaredIds).Select(match => Plain(match.Groups[1].Value))
                    .Where(value => value.Contains('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (ids.Length == 0) throw new DriverScanException("Microsoft Catalog did not report driver hardware IDs.");
                var arch = architecture.ToUpperInvariant() switch
                { "AMD64" or "X64" => "X64", "ARM64" => "Arm64", "X86" => "X86", _ => "" };
                if (arch.Length == 0) throw new DriverScanException($"Microsoft Catalog reported an unknown architecture: {architecture}.");
                var target = windowsTarget with { Architecture = arch };
                if (!DriverCatalogMatching.Targets(target, system) || !ids.Any(presentIds.Contains)) return result;
                if (ids.Any(id => id.StartsWith(@"UEFI\RES_", StringComparison.OrdinalIgnoreCase) && presentIds.Contains(id)))
                {
                    result.Add(row.Id, row.Title, manufacturer, row.Version, row.Date, "Firmware", target, landing,
                        [], row.Size, ids: ids, revision: row.Version + "|" + row.Date);
                    return result;
                }
                var form = "updateIDs=" + Arg(JsonSerializer.Serialize(new[] { new { size = 0, updateID = row.Id, uidInfo = row.Id } }));
                var payloads = ParsePayloads(await result.HtmlAsync(descriptor, ct, form).ConfigureAwait(false), row.Id);
                if (payloads.Any(payload => !DriverDistributionPolicy.Approved(Source, payload.Url)))
                    throw new DriverScanException("Microsoft Catalog returned an unapproved distribution URL.");
                result.Add(row.Id, row.Title, manufacturer, row.Version, row.Date, hardwareId, target, landing, payloads,
                    row.Size, descriptor: descriptor, ids: ids, revision: row.Version + "|" + row.Date);
            }
            catch (Exception ex) when (IsSourceError(ex)) { result.Failure($"{row.Title}: {ex.Message}"); }
            return result;
        }
    }

    internal sealed record Listing(string Id, string Title, string Os, string Date, string Version, long? Size);

    internal static Listing[] ParseRows(string html)
    {
        var rows = Row.Matches(html);
        if (rows.Count == 0 && !Rx(@"catalogBody_noResultText|no results (were )?found|did not match any updates").IsMatch(html))
            throw new DriverScanException("Microsoft Catalog search results were blocked or the page layout changed.");
        var listings = rows.Select(row => (Id: row.Groups[1].Value, Cells: Cell.Matches(row.Groups[2].Value).Select(cell => Plain(cell.Groups[1].Value)).ToArray(),
                Bytes: Group(row.Value, """_originalSize["']\s*>\s*(\d+)""")))
            .ToArray();
        if (listings.Any(row => row.Cells.Length < 7)) throw new DriverScanException("Microsoft Catalog search rows have an unrecognized format.");
        return listings.Where(row => row.Cells[3].StartsWith("Drivers", StringComparison.OrdinalIgnoreCase))
            .Select(row => new Listing(row.Id, row.Cells[1], row.Cells[2], row.Cells[4], row.Cells[5], Size(row.Bytes)))
            .ToArray();
    }

    internal static DriverPayload[] ParsePayloads(string response, string id)
    {
        var offer = Rx("""downloadInformation\[(\d+)\]\.updateID\s*=\s*['"]([0-9a-f-]{36})['"]""").Matches(response)
            .FirstOrDefault(match => match.Groups[2].Value.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (offer is null) throw new DriverScanException("Microsoft Catalog did not resolve this update identity.");
        var prefix = @"downloadInformation\[" + offer.Groups[1].Value + @"\]\.files\[(\d+)\]\.";
        var files = Rx(prefix + """(url|digest|sha256)\s*=\s*'([^']*)'""").Matches(response)
            .GroupBy(match => match.Groups[1].Value).Select(group => group.ToDictionary(match => match.Groups[2].Value, match => match.Groups[3].Value))
            .Select(fields => new DriverPayload(new Uri(fields["url"], UriKind.Absolute),
                Hashes(("SHA256", fields.GetValueOrDefault("sha256", "")), ("SHA1", fields.GetValueOrDefault("digest", ""))))).ToArray();
        if (files.Length == 0) throw new DriverScanException("Microsoft Catalog returned no files for this update.");
        return files;
    }

    private static int DevicePriority(string className) => className.ToUpperInvariant() switch
    {
        "FIRMWARE" => 0, "DISPLAY" => 1, "NET" => 2, "BLUETOOTH" => 3, "MEDIA" => 4,
        "SCSIADAPTER" or "DISKDRIVE" => 5, "SOFTWARECOMPONENT" or "AUDIOPROCESSINGOBJECT" => 6, _ => 7
    };
    private static int? MinimumBuild(Match[] audiences)
    {
        // An unrestricted audience for this Windows generation makes its restricted alternatives optional.
        var matches = audiences.Select(audience => (audience.Groups[1].Value,
            Group(audience.Groups[2].Value, @"version\s+(\d\dH[12])\s+and\s+later").ToUpperInvariant()) switch
        {
            ("10", "21H2") => 19044, ("10", "22H2") => 19045,
            ("11", "21H2") => 22000, ("11", "22H2") => 22621, ("11", "23H2") => 22631,
            ("11", "24H2") => 26100, ("11", "25H2") => 26200, ("11", "26H1") => 28000, _ => (int?)null
        }).ToArray();
        return matches.All(build => build is not null) ? matches.Min() : null;
    }
}
