using System.Globalization;
using System.Text;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Reads the CBS log segment written during the current servicing command.</summary>
internal sealed class WindowsServicingLog(Stream log, long start) : IDisposable
{
    private const int MaximumLogBytes = 8 * 1024 * 1024;
    private const string BeginSummary = "Checking System Update Readiness.";
    private const string TotalLabel = "Total Detected Corruption:";

    internal static WindowsServicingLog? Open(IFileSystemService files)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Logs", "CBS", "CBS.log");
        if (!files.FileExists(path)) return null;
        Stream? stream = null;
        try
        {
            stream = files.OpenReadShared(path);
            return new(stream, stream.Length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            return null;
        }
    }

    internal async Task<WindowsComponentStoreFindings?> ReadFindingsAsync(CancellationToken cancellationToken) =>
        await ReadAppendedTextAsync(cancellationToken).ConfigureAwait(false) is { } text ? ParseSummary(text) : null;

    internal async Task<IReadOnlyList<string>> ReadReclaimablePackagesAsync(int expectedCount, CancellationToken cancellationToken) =>
        await ReadAppendedTextAsync(cancellationToken).ConfigureAwait(false) is { } text ? ParseAnalysisPackages(text, expectedCount) : [];

    /// <summary>Accepts one complete DISM analysis whose CBS package identities account for the reported count.</summary>
    private static IReadOnlyList<string> ParseAnalysisPackages(string text, int expectedCount)
    {
        const string begin = "Analyze: processing started.";
        const string dismClient = "Client: DISM Package Manager Provider, Session: ";
        const string summary = "Analyze: Component store analysis complete ";
        const string countLabel = "Superseded Packages: ";
        const string end = "Analyze: processing complete.";
        const string packageSuffix = "] is a top-level package and is deeply superseded";
        string? session = null;
        var hasSummary = false;
        var completed = false;
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            var prefix = rawLine.IndexOf("CBS    ", StringComparison.Ordinal);
            if (prefix < 0) continue;
            var line = rawLine[(prefix + 7)..].Trim();
            if (line.StartsWith(begin, StringComparison.Ordinal))
            {
                var client = line[begin.Length..].TrimStart();
                if (session != null || !client.StartsWith(dismClient, StringComparison.Ordinal)) return [];
                var id = client[dismClient.Length..].Trim();
                if (id.IsEmpty) return [];
                session = id.ToString();
            }
            else if (line.StartsWith(end, StringComparison.Ordinal))
            {
                if (session == null || !hasSummary || completed ||
                    !line[end.Length..].TrimStart().SequenceEqual($"Session: {session} [HRESULT = 0x00000000 - S_OK]")) return [];
                completed = true;
            }
            else if (line.StartsWith(summary, StringComparison.Ordinal))
            {
                var countAt = line.IndexOf(countLabel, StringComparison.Ordinal);
                if (session == null || hasSummary || countAt < 0) return [];
                var count = line[(countAt + countLabel.Length)..];
                var separator = count.IndexOf(' ');
                if (separator <= 0 ||
                    !int.TryParse(count[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var reported) ||
                    reported != expectedCount) return [];
                hasSummary = true;
            }
            else if (session != null && !hasSummary && line.StartsWith("[", StringComparison.Ordinal) &&
                line.EndsWith(packageSuffix, StringComparison.Ordinal))
            {
                var identity = line[1..^packageSuffix.Length].ToString();
                if (!IsNativeIdentity(identity) || GetPackageName(identity) == null) return [];
                packages.Add(identity);
            }
        }

        return completed && packages.Count == expectedCount ? packages.Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    }

    internal async Task<WindowsFileIntegrity> ReadFileIntegrityAsync(bool exitedSuccessfully, CancellationToken cancellationToken)
    {
        if (await ReadAppendedTextAsync(cancellationToken).ConfigureAwait(false) is not { } text)
            return WindowsFileIntegrity.Unknown;

        var completed = false;
        var startSeen = false;
        var corrupt = false;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var tag = line.IndexOf("[SR] ", StringComparison.Ordinal);
            if (tag < 0) continue;
            var detail = line[(tag + 5)..].Trim();
            if (detail.SequenceEqual("Beginning Verify and Repair transaction"))
            {
                startSeen = true;
                completed = false;
            }
            else if (detail.StartsWith("Verifying ", StringComparison.Ordinal)) completed = false;
            else if (startSeen && detail.SequenceEqual("Verify complete")) completed = true;
            else if (startSeen && (detail.StartsWith("Cannot repair member file ", StringComparison.Ordinal) ||
                detail.StartsWith("Repairing corrupted file ", StringComparison.Ordinal) ||
                detail.StartsWith("Repaired file ", StringComparison.Ordinal))) corrupt = true;
        }

        if (!completed) return WindowsFileIntegrity.Unknown;
        if (corrupt) return WindowsFileIntegrity.Corrupt;
        return exitedSuccessfully ? WindowsFileIntegrity.Healthy : WindowsFileIntegrity.Unknown;
    }

    private async Task<string?> ReadAppendedTextAsync(CancellationToken cancellationToken)
    {
        try
        {
            var length = log.Length - start;
            if (length is <= 0 or > MaximumLogBytes) return null;
            log.Position = start;
            var data = new byte[(int)length];
            await log.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Accepts one detection summary and attributes identities when its entries match the reported total.</summary>
    private static WindowsComponentStoreFindings? ParseSummary(string text)
    {
        var inSummary = false;
        var detectsOnly = false;
        var detected = 0;
        var entries = 0;
        var hasUnidentifiedEntry = false;
        var components = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            var prefix = rawLine.IndexOf("CBS    ", StringComparison.Ordinal);
            var line = (prefix >= 0 ? rawLine[(prefix + 7)..] : rawLine).Trim();
            if (line.SequenceEqual(BeginSummary))
            {
                if (inSummary) return null;
                inSummary = true;
            }
            else if (inSummary && line.StartsWith("Operation:", StringComparison.Ordinal))
            {
                if (detectsOnly || !line["Operation:".Length..].Trim().SequenceEqual("Detect only")) return null;
                detectsOnly = true;
            }
            else if (inSummary && line.StartsWith(TotalLabel, StringComparison.Ordinal))
            {
                if (detected != 0 || !detectsOnly || !int.TryParse(line[TotalLabel.Length..].Trim(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out detected) || detected <= 0) return null;
            }
            else if (inSummary && !detectsOnly && line.StartsWith("(p)", StringComparison.Ordinal))
            {
                entries++;
                if (TryReadIdentity(line, out var identity, out var name)) components.TryAdd(identity, name);
                else hasUnidentifiedEntry = true;
            }
        }

        if (detected == 0) return null;
        var matchesTotal = entries == detected;
        var count = matchesTotal && !hasUnidentifiedEntry ? components.Count : (int?)null;
        return new(detected, count, count == 1 ? components.Values.Single() : null)
        {
            AffectedComponentIdentities = matchesTotal ? components.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray() : []
        };
    }

    /// <summary>Extracts Windows package or component identities from named corruption entries.</summary>
    private static bool TryReadIdentity(ReadOnlySpan<char> line, out string identity, out string name)
    {
        identity = name = "";
        var nameMarker = line.IndexOf("(n)", StringComparison.Ordinal);
        if (nameMarker < 0) return false;
        var value = line[(nameMarker + 3)..].TrimStart();
        var end = value.IndexOfAny(" \t\\/");
        if (end >= 0) value = value[..end];
        if (value.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) value = value[..^9];
        else if (value.EndsWith(".mum", StringComparison.OrdinalIgnoreCase) || value.EndsWith(".cat", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        var nativeId = value.ToString();
        if (!IsNativeIdentity(nativeId)) return false;
        if (GetPackageName(nativeId) is { } packageName) name = packageName;
        else
        {
            var component = nativeId.Split('_');
            if (component.Length == 6 && component[1].Length > 0 && IsHexToken(component[2]) && IsHexToken(component[5])) name = component[1];
        }
        if (name.Length == 0) return false;
        identity = nativeId;
        return true;
    }

    private static bool IsNativeIdentity(string value) => value.Length is > 0 and <= 260 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~');

    private static string? GetPackageName(string identity)
    {
        var parts = identity.Split('~');
        return parts.Length == 5 && parts[0].Length > 0 && IsHexToken(parts[1]) ? parts[0] : null;
    }

    private static bool IsHexToken(string value) => value.Length == 16 && value.All(char.IsAsciiHexDigit);

    public void Dispose() => log.Dispose();
}
