using System.Text.Json;
using WinOptimizer.Infrastructure.Features.Extensions;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Extensions;

public sealed class ScreenTimeTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 23, 59, 58, TimeSpan.Zero);

    [Fact]
    public void SeparatesDaysAndAppsAndSkipsIdleSleepAndDisabledIntervals()
    {
        var history = new ScreenTimeHistory();
        history.Record(Start, "Editor");
        history.Record(Start.AddSeconds(5), "Browser");
        history.Record(Start.AddSeconds(10), null);
        history.Record(Start.AddSeconds(15), "Editor");
        history.Record(Start.AddHours(1), "Editor");
        history.Pause();
        history.Record(Start.AddHours(1).AddSeconds(5), "Editor");
        var report = history.Report(new(2026, 1, 6), new Dictionary<string, string>());
        Assert.Equal(new long[] { 0, 0, 0, 0, 0, 2, 8 }, report.Week);
        Assert.Equal(new ScreenTimeApp("Browser", 5, null), report.Apps[0]);
        Assert.Equal(new ScreenTimeApp("Editor", 3, null), report.Apps[1]);
    }

    [Fact]
    public void ReloadMergesLegacyCaseVariantsAndContinuesTheSameTotal()
    {
        var history = JsonSerializer.Deserialize<ScreenTimeHistory>(
            """{"Days":{"2026-01-05":{"Editor":10,"editor":5}}}""")!;
        history.Record(Start.AddSeconds(-5), "EDITOR");
        history.Record(Start, null);
        var app = Assert.Single(history.Days[new(2026, 1, 5)]);
        Assert.Equal(20, app.Value);
    }

    [Fact]
    public void SavesOnlyDailyTotalsAndLimitAndExpiresOldDaysAfterRestart()
    {
        var history = new ScreenTimeHistory();
        history.Record(Start, "Player");
        history.Record(Start.AddSeconds(5), "Editor", 120);
        var saved = JsonSerializer.Serialize(history);
        var restored = JsonSerializer.Deserialize<ScreenTimeHistory>(saved)!;
        restored.Record(Start.AddSeconds(10), null);
        Assert.Equal(120, restored.LimitMinutes);
        Assert.Equal(3, restored.Days[new(2026, 1, 6)]["Player"]);
        Assert.Single(restored.Days[new(2026, 1, 6)]);
        restored.Record(Start.AddDays(7), null);
        Assert.Equal(new DateOnly(2026, 1, 6), Assert.Single(restored.Days).Key);
    }
}
