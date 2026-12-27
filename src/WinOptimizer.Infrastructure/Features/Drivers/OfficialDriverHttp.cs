using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Drivers.Models;
using WinOptimizer.Infrastructure.Features.Hardware;

namespace WinOptimizer.Infrastructure.Features.Drivers;

/// <summary>Confines metadata and payload traffic to a source's distribution boundary.</summary>
internal sealed class OfficialDriverHttp(HttpClient client, IProcessExecutor processes, string? cacheDirectory = null, TimeProvider? time = null) : IDisposable
{
    private readonly string _cache = cacheDirectory ?? AppDataPaths.DriverCatalogCache;
    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _maintenance = new(1);
    private DateTimeOffset _lastPrune;
    private static readonly TimeSpan Freshness = TimeSpan.FromHours(12);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(14);
    private readonly Queue<DateTimeOffset> _searchSlots = new();
    private DateTimeOffset _resumeSearches;
    private DateTimeOffset _stopSearches;
    private static readonly Regex Challenge = new(
        @"<title[^>]*>\s*(Access Denied|Just a moment|Request Rejected|Attention Required)|cf-chl-|_Incapsula_Resource|verify you are human",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(2));
    private sealed record CacheEntry(DateTimeOffset Retrieved, string? Tag, DateTimeOffset? Modified, byte[] Body);
    private sealed record CatalogEntry(DateTimeOffset Saved, DriverUpdateSearchResult Result);
    internal sealed record Metadata(byte[] Body, DateTimeOffset Retrieved, string? StaleReason = null)
    {
        public string Text => Encoding.UTF8.GetString(Body);
    }

    internal async Task<HttpResponseMessage> SendAsync(DriverSources source, Uri url, CancellationToken ct,
        string? form = null, string? tag = null, DateTimeOffset? modified = null)
    {
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            if (!DriverDistributionPolicy.Approved(source, url)) throw new DriverScanException($"Unapproved {source} distribution destination: {url.Host}.");
            using var request = new HttpRequestMessage(form is null ? HttpMethod.Get : HttpMethod.Post, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
            request.Headers.AcceptLanguage.ParseAdd("en-US");
            request.Headers.Referrer = DriverDistributionPolicy.Referrer(source, url);
            if (tag is not null && EntityTagHeaderValue.TryParse(tag, out var etag)) request.Headers.IfNoneMatch.Add(etag);
            request.Headers.IfModifiedSince = modified;
            if (form is not null) request.Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                if (response.Headers.Location is not { } location)
                    throw new DriverScanException($"{source} returned a redirect without a destination.");
                if (form is not null && location.IsAbsoluteUri && !location.Host.Equals(url.Host, StringComparison.OrdinalIgnoreCase))
                    throw new DriverScanException($"{source} redirected a catalog form to a different host.");
                if ((int)response.StatusCode is 301 or 302 or 303) form = null;
                url = new Uri(url, location);
            }
        }
        throw new DriverScanException($"{source} exceeded the redirect limit.");
    }

    /// <summary>Revalidates cached request bodies and keeps bounded offline metadata.</summary>
    internal async Task<Metadata> ReadAsync(DriverSources source, Uri url, CancellationToken ct, string? form = null)
    {
        if (!DriverDistributionPolicy.Approved(source, url)) throw new DriverScanException($"Unapproved metadata URL for {source}.");
        var now = _clock.GetUtcNow();
        await PruneAsync(now, ct).ConfigureAwait(false);
        var path = CachePath($"http\n{source}\n{url}\n{form}");
        CacheEntry? entry = null;
        if (File.Exists(path) && new FileInfo(path).Length <= 48L * 1024 * 1024)
        {
            await using var input = File.OpenRead(path);
            try { entry = await JsonSerializer.DeserializeAsync<CacheEntry>(input, cancellationToken: ct).ConfigureAwait(false); }
            catch (JsonException) { /* Refresh an unreadable cache entry from its source. */ }
        }
        var catalogSearch = source == DriverSources.MicrosoftCatalog && url.AbsolutePath == "/Search.aspx";
        if (entry is not null && (IsChallenge(entry.Body) || catalogSearch && IsSearchThrottle(entry.Body))) entry = null;
        if (entry is not null && now - entry.Retrieved < Freshness) return new(entry.Body, entry.Retrieved);
        CacheEntry refreshed;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (catalogSearch) await WaitForSearchSlotAsync(ct).ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25), _clock);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                refreshed = await FetchMetadataAsync(source, url, form, entry, deadline.Token).ConfigureAwait(false);
                if (catalogSearch && IsSearchThrottle(refreshed.Body))
                    throw new HttpRequestException("Microsoft Update Catalog requested a pause.", null, HttpStatusCode.TooManyRequests);
                if (IsChallenge(refreshed.Body))
                    throw new HttpRequestException($"{url.Host} blocked automated access or requires a CAPTCHA.");
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
            {
                if (catalogSearch && ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
                {
                    lock (_searchSlots)
                    {
                        _resumeSearches = _clock.GetUtcNow().AddMinutes(2);
                        if (attempt > 0) _stopSearches = _resumeSearches;
                    }
                    if (attempt == 0) continue;
                }
                var reason = ex is OperationCanceledException ? $"{url.Host} did not respond within 25 seconds." : ex.Message;
                if (entry is not null && now - entry.Retrieved <= Retention) return new(entry.Body, entry.Retrieved, reason);
                throw new DriverScanException($"{source}: {reason}", ex);
            }
        }
        await WriteAtomicAsync(path, (stream, token) => JsonSerializer.SerializeAsync(stream, refreshed, cancellationToken: token), ct)
            .ConfigureAwait(false);
        return new(refreshed.Body, refreshed.Retrieved);
    }

    private async Task<CacheEntry> FetchMetadataAsync(DriverSources source, Uri url, string? form, CacheEntry? entry,
        CancellationToken ct)
    {
        if (source == DriverSources.Intel && form is null && url.Host == "www.intel.com")
        {
            var html = await ReadIntelPageAsync(url, ct).ConfigureAwait(false);
            return new(_clock.GetUtcNow(), null, null, html);
        }
        using var response = await SendAsync(source, url, ct, form, entry?.Tag, entry?.Modified).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified && entry is not null)
            return entry with { Retrieved = _clock.GetUtcNow() };
        response.EnsureSuccessStatusCode();
        const int metadataLimit = 32 * 1024 * 1024;
        var contentLength = response.Content.Headers.ContentLength;
        using var buffer = new MemoryStream(contentLength is > 0 and <= metadataLimit ? (int)contentLength.Value : 0);
        await CopyAsync(response, buffer, metadataLimit, ct).ConfigureAwait(false);
        var body = buffer.TryGetBuffer(out var bytes) && bytes.Array is { } storage && storage.Length == bytes.Count
            ? storage : buffer.ToArray();
        return new(_clock.GetUtcNow(), response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, body);
    }

    // Microsoft can return a throttling message with HTTP 200 instead of a result page.
    private static bool IsSearchThrottle(byte[] body) => body.AsSpan().IndexOf("catalogBody_searchThrottled"u8) >= 0;

    private Task WaitForSearchSlotAsync(CancellationToken ct)
    {
        lock (_searchSlots)
        {
            var now = _clock.GetUtcNow();
            if (now < _stopSearches) throw new HttpRequestException("Microsoft Update Catalog is limiting searches. Retry later.");
            var start = now > _resumeSearches ? now : _resumeSearches;
            if (_searchSlots.Count == 3)
            {
                var next = _searchSlots.Dequeue().AddSeconds(3);
                if (next > start) start = next;
            }
            _searchSlots.Enqueue(start);
            return Task.Delay(start - now, _clock, ct);
        }
    }

    // Intel's public product pages work with the Windows curl client. Never follow
    // redirects, load a user curl configuration or pass package URLs to this client.
    private async Task<byte[]> ReadIntelPageAsync(Uri url, CancellationToken ct)
    {
        if (!DriverDistributionPolicy.Approved(DriverSources.Intel, url) ||
            !Regex.IsMatch(url.PathAndQuery, @"^/content/www/us/en/download/[0-9]+/[a-z0-9-]+\.html$"))
            throw new DriverScanException("Unexpected Intel download center page.");
        var executable = Path.Combine(Environment.SystemDirectory, "curl.exe");
        var args = "--disable --proto =https --silent --show-error --compressed --max-filesize 8388608 " +
            "--write-out \"\\n%{http_code}\" --url " + url.AbsoluteUri;
        try
        {
            var result = await processes.ExecuteAsync(executable, args, ct).ConfigureAwait(false);
            var body = result.StandardOutput;
            var end = body.LastIndexOf('\n');
            if (!result.Succeeded || end < 0 || !int.TryParse(body.AsSpan(end + 1), out var status) || status != 200)
                throw new HttpRequestException($"Intel download center: {(result.Succeeded && end >= 0 ? body[(end + 1)..] : result.StandardError)}");
            return Encoding.UTF8.GetBytes(body[..end]);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new HttpRequestException("Windows could not start curl.exe for Intel metadata.", ex);
        }
    }

    // CAB metadata is binary; HTML challenges can replace any of the text or CAB endpoints.
    private static bool IsChallenge(byte[] body) => !body.AsSpan().StartsWith("MSCF"u8) &&
        Challenge.IsMatch(Encoding.UTF8.GetString(body));

    private string CachePath(string identity)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return DriverScanWorkspace.ValidateChild(_cache, Path.Combine(_cache, key + ".json"));
    }

    /// <summary>Keeps the most recent usable normalized snapshot for this source and machine target.</summary>
    internal async Task<DriverUpdateSearchResult?> UseCatalogAsync(DriverSources source, DriverDiscoveryContext context,
        DriverUpdateSearchResult? fresh, CancellationToken ct)
    {
        var present = context.Inventory.Devices.Where(device => device.Present)
            .Select(device => new { device.Name, device.ClassName, device.HardwareIds, device.CompatibleIds })
            .OrderBy(device => device.Name, StringComparer.Ordinal).ThenBy(device => device.HardwareIds.FirstOrDefault(), StringComparer.Ordinal);
        var (schema, channels) = DriverDistributionPolicy.CatalogIdentity(source, context.Options);
        var target = JsonSerializer.Serialize(new { context.Inventory.System, Devices = present, Channels = channels });
        var now = _clock.GetUtcNow();
        await PruneAsync(now, ct).ConfigureAwait(false);
        var path = CachePath($"catalog-v{schema}\n{source}\n{target}");
        if (fresh is not null)
        {
            await WriteAtomicAsync(path, (stream, token) => JsonSerializer.SerializeAsync(stream, new CatalogEntry(now, fresh), cancellationToken: token), ct)
                .ConfigureAwait(false);
            return null;
        }
        if (!File.Exists(path) || new FileInfo(path).Length > 16L * 1024 * 1024) return null;
        await using var input = File.OpenRead(path);
        var cached = await JsonSerializer.DeserializeAsync<CatalogEntry>(input, cancellationToken: ct).ConfigureAwait(false);
        return cached is not null && now - cached.Saved <= Retention ? cached.Result : null;
    }

    private async Task PruneAsync(DateTimeOffset now, CancellationToken ct)
    {
        await _maintenance.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (now - _lastPrune < TimeSpan.FromHours(1)) return;
            DriverScanWorkspace.ValidateChild(Path.GetDirectoryName(_cache)!, _cache);
            Directory.CreateDirectory(_cache);
            long held = 0;
            foreach (var candidate in new DirectoryInfo(_cache).EnumerateFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc))
            {
                ct.ThrowIfCancellationRequested();
                held += candidate.Length;
                if ((candidate.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    (now - candidate.LastWriteTimeUtc > Retention || held > 256L * 1024 * 1024))
                    candidate.Delete();
            }
            _lastPrune = now;
        }
        finally { _maintenance.Release(); }
    }

    internal static async Task CopyAsync(HttpResponseMessage response, Stream output, long limit, CancellationToken ct,
        Action<long>? copied = null)
    {
        if (response.Content.Headers.ContentLength > limit) throw new DriverScanException("The driver response exceeds its size limit.");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[128 * 1024];
        long size = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            size += count;
            if (size > limit) throw new DriverScanException("The driver response exceeds its size limit.");
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            copied?.Invoke(size);
        }
        if (response.Content.Headers.ContentLength is long expected && size != expected)
            throw new IOException("The driver response ended before its published content length.");
    }

    internal static async Task WriteAtomicAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        var partial = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await write(output, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(partial, path, overwrite: true);
        }
        finally { File.Delete(partial); }
    }

    public void Dispose() { client.Dispose(); _maintenance.Dispose(); }
}
