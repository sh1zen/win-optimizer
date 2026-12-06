using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Asus;

internal sealed class AsusDriverSource(OfficialDriverHttp http) : BoardDriverSource(http, DriverSources.Asus, "ASUS")
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.asus.com" or "rog.asus.com" or "dlcdnets.asus.com" or "dlcdn.asus.com");

    protected override Uri SupportPage { get; } = new("https://www.asus.com/support/");

    protected override async Task CollectModelAsync(Query query, DriverSystemContext system, string model, DriverTarget target, CancellationToken ct)
    {
        var page = new Uri(SupportPage, "/supportonly/" + Arg(model) + "/helpdesk_download/");
        query.Manual = page;
        var html = await query.HtmlAsync(page, ct).ConfigureAwait(false);
        var published = Group(html, """(https://www\.asus\.com/support/webapi/ProductV2/GetPDDrivers\?[^"\s]+)""");
        if (published.Length == 0) { query.Unsupported($"{model}: ASUS's support page did not publish a driver service."); return; }
        var expected = Windows11(system) ? "52" : "45";
        var endpoint = Link(page, Rx(@"([?&]osid=)\d+").Replace(published, match => match.Groups[1].Value + expected));
        using var response = await query.JsonAsync(endpoint, ct).ConfigureAwait(false);
        var groups = response.RootElement.GetProperty("Result").GetProperty("Obj");
        if (groups.ValueKind != JsonValueKind.Array) throw new DriverScanException("ASUS returned an unrecognized driver listing.");
        foreach (var group in groups.EnumerateArray())
        {
            var family = Text(group, "Name");
            if (!DriverCategory(family)) continue;
            var files = group.GetProperty("Files");
            if (files.GetArrayLength() > 5) query.Partial($"{family}: ASUS listings are limited to the first five releases.");
            foreach (var file in files.EnumerateArray().Take(5))
            {
                var title = Text(file, "Title");
                var raw = Text(file.GetProperty("DownloadUrl"), "Global");
                var payload = OptionalLink(new Uri("https://dlcdnets.asus.com/"), raw);
                if (payload is null) { query.Partial($"{title}: ASUS did not publish a distribution URL."); continue; }
                query.Add(Text(file, "Id"), title, Silicon(title), Text(file, "Version"), Text(file, "ReleaseDate"), family,
                    target, page, [new(payload, Hashes(("SHA256", Text(file, "sha256"))))], Size(Text(file, "FileSize")),
                    Contains(title, "beta") ? "Beta" : "OEM", endpoint, whql: Contains(title, "WHQL"));
            }
        }
        if (query.Updates.Count == 0) query.Unsupported($"{model}: ASUS published no driver packages for this Windows platform.");
    }
}
