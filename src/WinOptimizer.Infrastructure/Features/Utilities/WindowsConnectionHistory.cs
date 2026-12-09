using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Utilities;

/// <summary>Reads local Windows-retained traffic without estimating past usage from lifetime counters.</summary>
internal sealed class WindowsConnectionHistory : IConnectionHistorySource
{
    private const int ConcurrentProfiles = 4;
    private readonly Func<IReadOnlyList<HistoryProfile>> _readProfiles;

    public WindowsConnectionHistory() : this(ReadWindowsProfiles) { }

    internal WindowsConnectionHistory(Func<IReadOnlyList<HistoryProfile>> readProfiles) => _readProfiles = readProfiles;

    internal delegate Task<HistorySamples> HistoryProfile(HistoryQuery query, CancellationToken cancellationToken);

    internal readonly record struct HistorySamples(int Count, Func<int, (ulong Sent, ulong Received)> Read);

    private struct ProfileDay
    {
        public ulong Sent;
        public ulong Received;
        public bool Reports;
    }

    private sealed record ProfileHistory(ProfileDay[] Days, string? Diagnostic);

    public Task<ConnectionUsageHistory> ReadAsync(DateTimeOffset at, IReadOnlyList<ConnectionDayRange> days,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var sent = new decimal[days.Count];
        var received = new decimal[days.Count];
        var reporting = new int[days.Count];
        IReadOnlyList<HistoryProfile> profiles;
        try { profiles = _readProfiles(); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ConnectionUsageHistory(at, days.Select(day => new ConnectionDailyUsage(day.Date, null, null, 0, 0)).ToArray(),
                "Windows usage history could not be read. " + ex.Message);
        }
        var queries = CreateQueries(days);
        var diagnostics = new string?[profiles.Count];
        var mergeGate = new object();
        await Parallel.ForEachAsync(Enumerable.Range(0, profiles.Count),
            new ParallelOptions { MaxDegreeOfParallelism = ConcurrentProfiles, CancellationToken = cancellationToken },
            async (profileIndex, token) =>
            {
                var history = await ReadProfileAsync(profiles[profileIndex], queries, days.Count, token).ConfigureAwait(false);
                diagnostics[profileIndex] = history.Diagnostic;
                lock (mergeGate)
                {
                    for (var index = 0; index < days.Count; index++)
                    {
                        sent[index] += history.Days[index].Sent;
                        received[index] += history.Days[index].Received;
                        if (history.Days[index].Reports) reporting[index]++;
                    }
                }
            }).ConfigureAwait(false);

        return new ConnectionUsageHistory(at, days.Select((day, index) => new ConnectionDailyUsage(day.Date,
            reporting[index] == 0 ? null : sent[index], reporting[index] == 0 ? null : received[index],
            reporting[index], profiles.Count)).ToArray(), profiles.Count == 0
                ? "Windows reported no connection profiles with usage history."
                : string.Join(Environment.NewLine, diagnostics.OfType<string>().Distinct()));
    }, cancellationToken);

    /// <summary>Reads one profile's calendar queries in order and retains partial coverage.</summary>
    private static async Task<ProfileHistory> ReadProfileAsync(HistoryProfile profile, IReadOnlyList<HistoryQuery> queries,
        int dayCount, CancellationToken cancellationToken)
    {
        var days = new ProfileDay[dayCount];
        var failedDays = 0;
        string? failure = null;
        foreach (var query in queries)
        {
            if (await ReadQueryAsync(query).ConfigureAwait(false)) continue;

            // Retry the original ranges if Windows does not return the full batch.
            var partialDayStart = query.PartialDayStart!.Value;
            await ReadQueryAsync(new(query.First, query.Count - 1, query.Start, partialDayStart)).ConfigureAwait(false);
            await ReadQueryAsync(new(query.First + query.Count - 1, 1, partialDayStart, query.End)).ConfigureAwait(false);
        }
        return new(days, failedDays > 0 ? $"Windows usage history: {failedDays} day(s) unavailable for a connection profile. {failure}" : null);

        async Task<bool> ReadQueryAsync(HistoryQuery query)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var usage = await profile(query, cancellationToken).ConfigureAwait(false);
                if (query.PartialDayStart.HasValue && usage.Count != query.Count) return false;
                for (var offset = 0; offset < query.Count; offset++)
                {
                    if (offset >= usage.Count) { failedDays++; continue; }
                    var index = query.First + offset;
                    (days[index].Sent, days[index].Received) = usage.Read(offset);
                    days[index].Reports = true;
                }
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                if (query.PartialDayStart.HasValue)
                {
                    Array.Clear(days, query.First, query.Count);
                    return false;
                }
                failedDays += query.Count;
                failure = ex.Message;
            }
            return true;
        }
    }

    /// <summary>Captures connection identities once and defers Windows usage reads to the corresponding profile.</summary>
    private static HistoryProfile[] ReadWindowsProfiles() => NetworkInformation.GetConnectionProfiles().Select(profile =>
        (HistoryProfile)(async (query, cancellationToken) =>
        {
            var usage = await profile.GetNetworkUsageAsync(query.Start, query.End,
                query.Count > 1 ? DataUsageGranularity.PerDay : DataUsageGranularity.Total,
                new NetworkUsageStates { Roaming = TriStates.DoNotCare, Shared = TriStates.DoNotCare })
                .AsTask(cancellationToken).ConfigureAwait(false);
            return new(usage.Count, index =>
            {
                var sample = usage[index];
                return (sample.BytesSent, sample.BytesReceived);
            });
        })).ToArray();

    /// <summary>Maintains exact local-day boundaries with a bounded number of native history queries.</summary>
    internal static IReadOnlyList<HistoryQuery> CreateQueries(IReadOnlyList<ConnectionDayRange> days)
    {
        var queries = new List<HistoryQuery>();
        var fullDay = TimeSpan.FromDays(1);
        for (var index = 0; index < days.Count;)
        {
            var first = index++;
            if (days[first].End <= days[first].Start) continue;
            DateTimeOffset? partialDayStart = null;
            if (days[first].End - days[first].Start == fullDay)
            {
                while (index < days.Count && days[index].End - days[index].Start == fullDay &&
                    days[index - 1].End == days[index].Start) index++;
                if (index == days.Count - 1 && days[index - 1].End == days[index].Start)
                {
                    var partialLength = days[index].End - days[index].Start;
                    if (partialLength > TimeSpan.Zero && partialLength < fullDay)
                        partialDayStart = days[index++].Start;
                }
            }
            queries.Add(new(first, index - first, days[first].Start, days[index - 1].End, partialDayStart));
        }
        return queries;
    }

    internal sealed record HistoryQuery(int First, int Count, DateTimeOffset Start, DateTimeOffset End,
        DateTimeOffset? PartialDayStart = null);
}
