using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Msi;

internal sealed class MsiDriverSource(OfficialDriverHttp http) : BoardDriverSource(http, DriverSources.Msi, "MSI", "Micro-Star")
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.msi.com" or "download.msi.com");

    protected override Uri SupportPage { get; } = new("https://www.msi.com/support");

    protected override async Task CollectModelAsync(Query query, DriverSystemContext system, string model, DriverTarget target, CancellationToken ct)
    {
        var product = Rx(@"\s*\(MS-[A-Z0-9]+\)\s*$").Replace(model, "");
        if (Rx(@"^MS-[A-Z0-9]+$").IsMatch(product))
        { query.Unsupported($"{model}: the board exposes an internal MSI ID without a public model name."); return; }
        var slug = Rx(@"[^a-z0-9]+").Replace(product, "-").Trim('-');
        var page = new Uri(SupportPage, "/Motherboard/" + Arg(slug) + "/support");
        query.Manual = page;
        var endpoint = new Uri(SupportPage, $"/api/v1/product/support/panel?product={Arg(slug)}&type=driver&os={Arg(Windows11(system) ? "Win11 64" : "Win10 64")}");
        using var data = await query.JsonAsync(endpoint, ct).ConfigureAwait(false);
        var groups = data.RootElement.GetProperty("result").GetProperty("downloads");
        if (groups.ValueKind == JsonValueKind.Array && groups.GetArrayLength() == 0)
        { query.Unsupported($"{model}: MSI returned no driver panel for this model and Windows version."); return; }
        foreach (var category in groups.EnumerateObject())
        {
            if (!DriverCategory(category.Name) || category.Value.ValueKind != JsonValueKind.Array) continue;
            if (category.Value.GetArrayLength() > 6) query.Partial($"{category.Name}: MSI listings are limited to the first six releases.");
            foreach (var row in category.Value.EnumerateArray().Take(6))
            {
                var id = Text(row, "download_id");
                var title = Text(row, "download_title");
                var payload = OptionalLink(page, Text(row, "download_url"));
                if (id.Length == 0 || payload is null) continue;
                var version = Text(row, "download_version");
                var sha256 = Group(Text(row, "download_sha256"), @"\b([0-9a-f]{64})\b");
                query.Add(id, title, Silicon(title), version, Text(row, "download_release"), category.Name, target, page,
                    [new(payload, Hashes(("SHA256", sha256)))], Size(Text(row, "download_size")),
                    Contains(version, "beta") ? "Beta" : "OEM", endpoint);
            }
        }
        if (query.Updates.Count == 0) query.Unsupported($"{model}: MSI published no downloadable packages in this driver panel.");
    }
}
