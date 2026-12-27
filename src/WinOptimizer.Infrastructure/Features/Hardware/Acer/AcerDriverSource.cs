using System.Net;
using System.Text.RegularExpressions;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Drivers;

namespace WinOptimizer.Infrastructure.Features.Hardware.Acer;

/// <summary>Reads Acer's public download table for the detected Windows PC model.</summary>
internal sealed class AcerDriverSource(OfficialDriverHttp http) : OfficialDriverSource(http, DriverSources.Acer)
{
    internal static DriverDistributionRule DistributionRule { get; } = new(
        host => host is "www.acer.com" or "global-download.acer.com", CacheSchema: 2);

    protected override Uri SupportPage { get; } = new("https://www.acer.com/us-en/support/drivers-and-manuals");
    private static readonly Regex Manufacturer = Rx(@"^\s*Acer\b");
    private static readonly Regex ModelFormat = Rx(@"^[a-z0-9][a-z0-9 ._-]{1,78}[a-z0-9]$");
    private static readonly Regex Rows = Rx(@"<tr\b[^>]*>(.*?)</tr>");
    private static readonly Regex Cells = Rx(@"<td\b[^>]*>(.*?)</td>");
    private static readonly Regex DownloadLink = Rx("""\bhref\s*=\s*["']([^"']+)["']""");
    private static readonly Regex ProductParameter = Rx(@"(?:^\?|&)Step3=([^&]+)");
    private static readonly Regex WindowsPackage = Rx(@"_W(10|11)x64(?:_|[.])");

    public override bool Supports(DriverInventory inventory)
    {
        var system = inventory.System;
        var model = system.Model.Trim();
        return X64Client(system) && Manufacturer.IsMatch(system.Manufacturer) && ModelFormat.IsMatch(model) &&
            model.Any(char.IsAsciiDigit) && !Contains(model, "to be filled") && !Contains(model, "default string");
    }

    protected override async Task CollectAsync(Query query, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        if (!Supports(inventory))
        {
            query.Unsupported("No supported Acer x64 Windows client identity was detected.");
            return;
        }

        var system = inventory.System;
        var model = system.Model.Trim();
        var slug = Rx(@"\s+").Replace(model, "_");
        var page = new Uri(SupportPage, "/us-en/support/product-support/" + Arg(slug) + "/downloads");
        query.Manual = page;
        string html;
        try { html = await query.HtmlAsync(page, ct).ConfigureAwait(false); }
        catch (DriverScanException ex) when (ex.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
        {
            query.Manual = SupportPage;
            query.Unsupported($"{model}: Acer's support site did not find the detected model.");
            return;
        }

        var expectedOs = Windows11(system) ? "11" : "10";
        var target = ClientTarget(system, system.Manufacturer, system.Model);
        var modelConfirmed = false;
        foreach (Match row in Rows.Matches(html))
        {
            ct.ThrowIfCancellationRequested();
            var cells = Cells.Matches(row.Groups[1].Value);
            if (cells.Count != 7) continue;
            var rawLink = WebUtility.HtmlDecode(DownloadLink.Match(cells[6].Groups[1].Value).Groups[1].Value);
            if (!Uri.TryCreate(rawLink, UriKind.Absolute, out var payload) ||
                payload.Host != "global-download.acer.com" || !DriverDistributionPolicy.Approved(Source, payload)) continue;
            var firmware = payload.AbsolutePath.StartsWith("/GDFiles/BIOS/", StringComparison.OrdinalIgnoreCase) ||
                payload.AbsolutePath.StartsWith("/GDFiles/Firmware/", StringComparison.OrdinalIgnoreCase);
            if (!firmware && !payload.AbsolutePath.StartsWith("/GDFiles/Driver/", StringComparison.OrdinalIgnoreCase)) continue;
            var product = WebUtility.UrlDecode(ProductParameter.Match(payload.Query).Groups[1].Value);
            if (!MatchesModel(model, product)) continue;
            modelConfirmed = true;
            if (!firmware && WindowsPackage.Match(payload.AbsolutePath).Groups[1].Value != expectedOs) continue;

            var category = Plain(cells[0].Groups[1].Value);
            var title = Plain(cells[1].Groups[1].Value);
            if (category.Length == 0 || title.Length == 0 || Contains(category, "Utility") || Contains(title, "GeForce Experience")) continue;
            if (firmware) title = $"{category} · {Plain(cells[2].Groups[1].Value)} · {title}";
            var publishedId = Group(payload.Query, @"(?:^\?|&)acerid=(\d+)(?:&|$)");
            query.Add(publishedId.Length > 0 ? publishedId : payload.AbsolutePath, title, Plain(cells[2].Groups[1].Value),
                Plain(cells[4].Groups[1].Value), Plain(cells[3].Groups[1].Value), category, target, page,
                firmware ? [] : [new(payload, [])], Size(Plain(cells[5].Groups[1].Value)), "OEM", page);
        }

        if (!modelConfirmed)
            query.Unsupported($"{model}: Acer did not publish a driver table with a matching product identity.");
        else if (query.Updates.Count == 0)
            query.Unsupported($"{model}: Acer listed no drivers for the detected Windows version.");
    }

    private static bool MatchesModel(string model, string published)
    {
        if (ModelKey(model) == ModelKey(published)) return true;
        // Acer also publishes series names before a bare SMBIOS model code.
        return !model.Contains(' ') && !model.Contains('_') && published.EndsWith(" " + model, StringComparison.OrdinalIgnoreCase);
    }
}
