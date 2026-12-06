using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Gigabyte;

internal sealed class GigabyteDriverSource(OfficialDriverHttp http) : BoardDriverSource(http, DriverSources.Gigabyte, "Gigabyte")
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.gigabyte.com" or "download.gigabyte.com" or
            "download1.gigabyte.com" or "download2.gigabyte.com");

    protected override Uri SupportPage { get; } = new("https://www.gigabyte.com/Support");
    private const string Api = "https://www.gigabyte.com/iisApplicationNuxt/api/proxy/api/v1.0";

    protected override async Task CollectModelAsync(Query query, DriverSystemContext system, string model, DriverTarget target, CancellationToken ct)
    {
        var slug = Rx(@"[^a-z0-9]+").Replace(model, "-").Trim('-');
        query.Manual = new(SupportPage, "/Motherboard/" + Arg(slug) + "/support");
        using var directory = await query.JsonAsync(new(Api + "/Support/global/DownloadCenter/2/GetProducts"), ct).ConfigureAwait(false);
        var products = directory.RootElement.GetProperty("data").EnumerateArray()
            .Where(item => ModelKey(Rx(@"\s*\(rev\..*\)\s*$").Replace(Text(item, "productName"), "")) == ModelKey(model)).ToArray();
        if (products.Length > 1 && Rx(@"^\d+(?:\.\d+)+$").IsMatch(system.BoardVersion))
            products = products.Where(item => Rx(@"(?<!\d)" + System.Text.RegularExpressions.Regex.Escape(system.BoardVersion) + @"(?!\d)")
                .IsMatch(Text(item, "productName"))).ToArray();
        if (products.Length != 1)
        { query.Unsupported($"{model}: Gigabyte did not identify a unique board revision."); return; }
        var productId = Text(products[0], "productId");
        if (productId.Length == 0) throw new DriverScanException("Gigabyte's product identity is missing.");
        var endpoint = new Uri(Api + "/Consumer/global/GetProductTabDataAsync/Support/" + Arg(productId));
        using var data = await query.JsonAsync(endpoint, ct).ConfigureAwait(false);
        var tabs = data.RootElement.GetProperty("data").EnumerateArray().Where(item => Text(item, "key") == "download").ToArray();
        if (tabs.Length == 0) throw new DriverScanException("Gigabyte's download panel was not recognized.");
        foreach (var category in tabs.SelectMany(tab => tab.GetProperty("child").EnumerateArray()).Where(item => Text(item, "key") == "driver"))
        {
            foreach (var file in category.GetProperty("data").EnumerateArray())
            {
                var info = file.GetProperty("info").EnumerateArray().ToArray();
                var os = info.Where(item => Text(item, "infoParentId") == "35").Select(item => Text(item, "infoName")).ToArray();
                var osValue = Windows11(system) ? "11" : "10";
                if (os.Length == 0 || !os.Any(value => Contains(value, "Windows " + osValue) || Contains(value, "Win" + osValue))) continue;
                var family = info.Where(item => Text(item, "infoParentId") == "32").Select(item => Text(item, "infoName")).FirstOrDefault() ?? "";
                var url = OptionalLink(query.Manual, Text(file, "filePath"));
                if (url is null) continue;
                var title = Text(file, "fileName");
                query.Add($"{productId}/{url.AbsolutePath}", title, Silicon(title), Text(file, "fileVersion"), Text(file, "fileReleaseDate"),
                    family, target with { Os = string.Join(", ", os) }, query.Manual,
                    [new(url, Hashes(("MD5", Group(url.Query, @"[?&]md5=([0-9a-f]{32})"))))], Size(Text(file, "fileSize")), "OEM", endpoint);
            }
        }
        if (query.Updates.Count == 0) query.Unsupported($"{model}: Gigabyte listed no driver packages for this Windows version.");
    }
}
