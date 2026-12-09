using System.Security;
using System.Text.Json;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Common.Services;

namespace WinOptimizer.Infrastructure.Features.Utilities;

/// <summary>Stores a bounded, per-account chart and replaces it only after writing the new snapshot.</summary>
internal sealed class ConnectionHistoryCache(Func<string> resolvePath, IFileSystemService files, ILogService log)
    : IConnectionHistoryCache
{
    private const int MaxFileBytes = 64 * 1024;
    private const decimal MaxDailyBytes = decimal.MaxValue / (ConnectionUsageHistory.DaysInWindow * 2 + 1);

    public ConnectionHistoryCache(IInteractiveUserService user, IFileSystemService files, ILogService log)
        : this(() => AppDataPaths.ConnectionHistoryCache(user), files, log) { }

    public Task<ConnectionUsageHistory?> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            try
            {
                var snapshot = await ReadSnapshotAsync(resolvePath(), cancellationToken).ConfigureAwait(false);
                return snapshot is null ? null : new ConnectionUsageHistory(snapshot.CapturedAt, snapshot.Days, "");
            }
            catch (Exception error) when (IsCacheError(error))
            {
                log.LogWarning($"Could not read the Stats history cache ({error.GetType().Name}).");
                return null;
            }
        }, cancellationToken);

    public Task SaveAsync(ConnectionUsageHistory history, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var snapshot = new Snapshot(history.CapturedAt, history.Days.ToArray());
            try
            {
                if (!IsValid(snapshot)) throw new InvalidDataException("Stats history does not contain a valid 30-day chart.");
                var path = resolvePath();
                var lockPath = path + ".lock";
                AppDataStorage.ValidatePath(path);
                AppDataStorage.ValidatePath(lockPath);
                using var writeLock = await files.OpenExclusiveFileAsync(lockPath).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var previous = await ReadSnapshotAsync(path, cancellationToken).ConfigureAwait(false);
                    if (previous?.CapturedAt >= snapshot.CapturedAt) return;
                }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    log.LogWarning("Replacing an invalid Stats history cache.");
                }
                await WriteSnapshotAsync(path, snapshot, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (IsCacheError(error))
            {
                log.LogWarning($"Could not save the Stats history cache ({error.GetType().Name}).");
            }
        }, cancellationToken);

    private static async Task<Snapshot?> ReadSnapshotAsync(string path, CancellationToken cancellationToken)
    {
        AppDataStorage.ValidatePath(path);
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, useAsync: true);
            if (stream.Length > MaxFileBytes) throw new InvalidDataException("Stats history cache is too large.");
            var snapshot = await JsonSerializer.DeserializeAsync<Snapshot>(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (snapshot is null || !IsValid(snapshot)) throw new InvalidDataException("Stats history cache is invalid.");
            return snapshot;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task WriteSnapshotAsync(string path, Snapshot snapshot, CancellationToken cancellationToken)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true);
        try
        {
            await using (stream.ConfigureAwait(false))
                await JsonSerializer.SerializeAsync(stream, snapshot, cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    private static bool IsValid(Snapshot snapshot)
    {
        if (snapshot.CapturedAt == default || snapshot.Days is not { Length: ConnectionUsageHistory.DaysInWindow } days)
            return false;
        var hasMeasurements = false;
        for (var index = 0; index < days.Length; index++)
        {
            var day = days[index];
            if (day is null || day.ReportingProfiles < 0 || day.TotalProfiles < day.ReportingProfiles ||
                (index > 0 && (day.Date.DayNumber != days[index - 1].Date.DayNumber + 1 ||
                    day.TotalProfiles != days[index - 1].TotalProfiles)))
                return false;
            if (day.ReportingProfiles == 0)
            {
                if (day.BytesSent is not null || day.BytesReceived is not null) return false;
            }
            else
            {
                if (day.BytesSent is not (>= 0 and <= MaxDailyBytes) || day.BytesReceived is not (>= 0 and <= MaxDailyBytes))
                    return false;
                hasMeasurements = true;
            }
        }
        return hasMeasurements;
    }

    private static bool IsCacheError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException or ArgumentException or JsonException;

    private sealed record Snapshot(DateTimeOffset CapturedAt, ConnectionDailyUsage[] Days);
}
