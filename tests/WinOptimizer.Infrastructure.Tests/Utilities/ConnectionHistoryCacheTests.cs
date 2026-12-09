using System.Text.Json;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Common.Services;
using WinOptimizer.Infrastructure.Features.Utilities;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

public sealed class ConnectionHistoryCacheTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("WinOptimizer-Stats-");
    private readonly Mock<ILogService> _log = new();
    private string PathName => Path.Combine(_root.FullName, "StatsHistory.json");

    [Fact]
    public async Task ReopeningRetainsTheLastChartAndRejectsAnOlderConcurrentSnapshot()
    {
        var old = History();
        var newer = old with { CapturedAt = old.CapturedAt.AddHours(1), Diagnostic = "Diagnostic details" };
        Assert.Null(await Open().ReadAsync(default));
        _log.VerifyNoOtherCalls();

        await Task.WhenAll(Open().SaveAsync(old, default), Open().SaveAsync(newer, default));
        var cached = Assert.IsType<ConnectionUsageHistory>(await Open().ReadAsync(default));

        Assert.Equal(newer.CapturedAt, cached.CapturedAt);
        Assert.Equal(newer.Days.ToArray(), cached.Days);
        Assert.Equal("", cached.Diagnostic);
        Assert.DoesNotContain(newer.Diagnostic, await File.ReadAllTextAsync(PathName));
        Assert.Empty(_root.GetFiles("*.partial"));
        _log.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("oversized")]
    [InlineData("invalid-day")]
    public async Task InvalidStoredChartCanBeReplacedByAFreshSnapshot(string fault)
    {
        var fresh = History();
        var days = fresh.Days.ToArray();
        days[1] = days[1] with { BytesReceived = decimal.MaxValue };
        var document = fault switch
        {
            "invalid-json" => "{",
            "oversized" => new string(' ', 64 * 1024 + 1),
            _ => JsonSerializer.Serialize(new { fresh.CapturedAt, Days = days })
        };
        await File.WriteAllTextAsync(PathName, document);

        Assert.Null(await Open().ReadAsync(default));
        await Open().SaveAsync(fresh, default);
        var restored = Assert.IsType<ConnectionUsageHistory>(await Open().ReadAsync(default));

        Assert.Equal(fresh.CapturedAt, restored.CapturedAt);
        Assert.Equal(fresh.Days.ToArray(), restored.Days);
        _log.Verify(log => log.LogWarning(It.IsAny<string>()), Times.Exactly(2));
    }

    [Fact]
    public async Task UnavailableRefreshDoesNotReplaceTheSavedChart()
    {
        var snapshot = History();
        await Open().SaveAsync(snapshot, default);
        var unavailable = snapshot with
        {
            CapturedAt = snapshot.CapturedAt.AddHours(1),
            Days = snapshot.Days.Select(day => day with { BytesSent = null, BytesReceived = null, ReportingProfiles = 0 }).ToArray()
        };

        await Open().SaveAsync(unavailable, default);

        Assert.Equal(snapshot.CapturedAt, (await Open().ReadAsync(default))?.CapturedAt);
        _log.Verify(log => log.LogWarning(It.IsAny<string>()), Times.Once);
    }

    private ConnectionHistoryCache Open() => new(() => PathName, new FileSystemService(), _log.Object);

    private static ConnectionUsageHistory History()
    {
        var start = new DateOnly(2026, 11, 1);
        return new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
            Enumerable.Range(0, ConnectionUsageHistory.DaysInWindow).Select(index => index == 0
                ? new ConnectionDailyUsage(start, null, null, 0, 2)
                : new ConnectionDailyUsage(start.AddDays(index), index, index * 2, 1, 2)).ToArray(), "");
    }

    public void Dispose() => _root.Delete(recursive: true);
}
