using System.Text.Json;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.AsRock;

internal sealed class AsRockDriverSource(OfficialDriverHttp http) : BoardDriverSource(http, DriverSources.AsRock, "ASRock")
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.asrock.com" or "pg.asrock.com" or "download.asrock.com" or "download.asrock.com.cn");

    protected override Uri SupportPage { get; } = new("https://www.asrock.com/support/");

    protected override async Task CollectModelAsync(Query query, DriverSystemContext system, string model, DriverTarget target, CancellationToken ct)
    {
        var hosts = Contains(model, "PG") ? new[] { "pg.asrock.com", "www.asrock.com" } : ["www.asrock.com", "pg.asrock.com"];
        foreach (var host in hosts)
        {
            try
            {
                var index = new Uri($"https://{host}/mb/index.asp");
                var directory = await query.HtmlAsync(index, ct).ConfigureAwait(false);
                var data = Group(directory, @"\ballmodels\s*=\s*(\[\[.*?\]\])\s*;");
                if (data.Length == 0) throw new DriverScanException($"{host} did not return a recognizable product directory.");
                var row = Rx(@"\['([^']+)','[^']*','([^']+)'").Matches(data)
                    .FirstOrDefault(entry => ModelKey(entry.Groups[1].Value) == ModelKey(model));
                if (row is null) continue;
                var vendor = Group(row.Groups[2].Value, @"^(AMD|Intel)\b");
                if (vendor.Length == 0) continue;
                var page = new Uri(index, $"/mb/{vendor}/{Arg(row.Groups[1].Value.Replace("/", ""))}/Download.html");
                query.Manual = page;
                var body = await query.HtmlAsync(page, ct).ConfigureAwait(false);
                var os = Windows11(system) ? "osW1164" : "osW1064";
                var rows = Rx(@"<tr\b[^>]*>(.*?)</tr>").Matches(body);
                if (!rows.Any(item => Contains(item.Value, "download.asrock.com")))
                    throw new DriverScanException("ASRock's driver table was not recognized.");
                foreach (var item in rows.Where(item => Contains(item.Value, os)))
                {
                    var html = item.Groups[1].Value;
                    var cells = Rx(@"<td\b[^>]*>(.*?)</td>").Matches(html).Select(cell => Plain(cell.Groups[1].Value)).ToArray();
                    var url = OptionalLink(page, Group(html, """href=["'](https://download\.asrock\.com/[^"']+)"""));
                    if (url is null || cells.Length < 4 || !DriverCategory(cells[0])) continue;
                    var family = Group(html, @"ClickRate\('([^']+)'");
                    query.Add(url.AbsolutePath, cells[0].Split("SHA256", StringSplitOptions.None)[0].Trim(), Silicon(cells[0]),
                        Group(cells[0], @"\bver:\s*(\S+)"), cells[3], family, target, page,
                        [new(url, Hashes(("SHA256", Group(html, @"\b([0-9a-f]{64})\b"))))], Size(cells[2]), "OEM", index);
                }
                if (query.Updates.Count == 0) query.Unsupported($"{model}: ASRock listed no driver packages for this Windows version.");
                return;
            }
            catch (Exception ex) when (IsSourceError(ex)) { query.Failure(ex.Message); }
        }
        query.Unsupported($"{model}: no accessible ASRock product directory identified the detected model.");
    }
}
