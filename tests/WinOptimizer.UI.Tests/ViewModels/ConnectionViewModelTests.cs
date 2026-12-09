using System.Globalization;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.UI.Features.Utilities.ViewModels;
using WinOptimizer.UI.Tests.Helpers;
using Xunit;

namespace WinOptimizer.UI.Tests.ViewModels;

public sealed class ConnectionViewModelTests
{
    private readonly Mock<IConnectionTrafficService> _traffic = new();
    private readonly Mock<IConnectionHistoryCache> _cache = new();
    private readonly Mock<ILocalizationService> _localization = new();
    private readonly Mock<IApplicationModeService> _mode = new();

    public ConnectionViewModelTests()
    {
        _localization.Setup(value => value.GetString(It.IsAny<string>())).Returns((string key) => key);
        _localization.Setup(value => value.GetString("Connection_CapturedAt")).Returns("Updated {0}");
        _localization.SetupGet(value => value.CurrentLanguage).Returns("en");
    }

    private ConnectionViewModel Create() => new(_traffic.Object, _cache.Object,
        _localization.Object, _mode.Object, new ExtensionTestDispatcher(), Mock.Of<ITaskProgressService>());

    [Fact]
    public void SectionTitleFollowsInternetLocalization()
    {
        _localization.Setup(value => value.GetString("Nav_Internet")).Returns("Internet");
        using var vm = Create();
        Assert.Equal("Internet", vm.SectionTitle);
        var notifications = new List<string?>();
        vm.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        _localization.Setup(value => value.GetString("Nav_Internet")).Returns("インターネット");
        _localization.Raise(value => value.LanguageChanged += null, EventArgs.Empty);
        Assert.Equal("インターネット", vm.SectionTitle);
        Assert.Contains(string.Empty, notifications);
        _traffic.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReopeningStatsShowsTheLastChartWhileStartingAnotherWindowsRead()
    {
        var capturedAt = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(capturedAt.DateTime);
        var first = new ConnectionUsageHistory(capturedAt, Enumerable.Range(0, 30).Select(index =>
            new ConnectionDailyUsage(today.AddDays(index - 29), 1024, 2048, 1, 1)).ToArray(), "");
        var pendingRefresh = new TaskCompletionSource<ConnectionUsageHistory>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstVisit = new CancellationTokenSource();
        using var secondVisit = new CancellationTokenSource();
        _traffic.Setup(traffic => traffic.ReadHistoryAsync(firstVisit.Token)).ReturnsAsync(first);
        _traffic.Setup(traffic => traffic.ReadHistoryAsync(secondVisit.Token)).Returns(pendingRefresh.Task);
        using var vm = Create();
        await vm.LoadAsync(firstVisit.Token);
        firstVisit.Cancel();
        var refresh = vm.LoadAsync(secondVisit.Token);

        Assert.False(refresh.IsCompleted);
        Assert.True(vm.IsHistoryLoading);
        Assert.Same(first.Days, vm.HistoryDays);
        Assert.Equal(30, vm.HistoryDays.Count); Assert.Equal("90.00 KiB", vm.HistoryTotal);
        Assert.Equal(3072m, vm.HistoryMaximumBytes); Assert.Equal("3.00 KiB", vm.HistoryScale);
        Assert.Equal("Connection_SentBytes: 30.00 KiB · Connection_ReceivedBytes: 60.00 KiB", vm.HistorySummary);
        _traffic.Verify(traffic => traffic.ReadHistoryAsync(firstVisit.Token), Times.Once);
        _traffic.Verify(traffic => traffic.ReadHistoryAsync(secondVisit.Token), Times.Once);
        _cache.Verify(cache => cache.ReadAsync(It.IsAny<CancellationToken>()), Times.Once);

        pendingRefresh.SetResult(first with { CapturedAt = capturedAt.AddSeconds(1) });
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.IsHistoryLoading);
    }

    [Fact]
    public async Task OpeningStatsSharesThePreloadAndShowsTheSavedChartUntilWindowsReturns()
    {
        var capturedAt = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(capturedAt.DateTime);
        var cached = new ConnectionUsageHistory(capturedAt, [new(today, 32, 64, 1, 1)], "");
        var fresh = new ConnectionUsageHistory(cached.CapturedAt.AddMinutes(1), [new(today, 64, 128, 1, 1)], "");
        var pendingCache = new TaskCompletionSource<ConnectionUsageHistory?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingWindows = new TaskCompletionSource<ConnectionUsageHistory>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _cache.Setup(cache => cache.ReadAsync(It.IsAny<CancellationToken>())).Returns(pendingCache.Task);
        _traffic.Setup(traffic => traffic.ReadHistoryAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            refreshStarted.SetResult();
            return pendingWindows.Task;
        });
        using var vm = Create();
        var preloading = vm.PreloadHistoryAsync();
        var load = vm.LoadAsync();
        Assert.False(load.IsCompleted);
        _cache.Verify(cache => cache.ReadAsync(It.IsAny<CancellationToken>()), Times.Once);
        _traffic.VerifyNoOtherCalls();

        pendingCache.SetResult(cached);
        await preloading.WaitAsync(TimeSpan.FromSeconds(5));
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(load.IsCompleted);
        Assert.True(vm.HasHistorySnapshot);
        Assert.True(vm.IsHistoryLoading);
        Assert.Equal(cached.Days, vm.HistoryDays);
        Assert.Equal(Timestamp(cached.CapturedAt), vm.HistoryCapturedAt);
        _cache.Verify(cache => cache.SaveAsync(It.IsAny<ConnectionUsageHistory>(), It.IsAny<CancellationToken>()), Times.Never);

        pendingWindows.SetResult(fresh);
        await load.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(fresh.Days, vm.HistoryDays);
        Assert.Equal(Timestamp(fresh.CapturedAt), vm.HistoryCapturedAt);
        Assert.False(vm.IsHistoryLoading);
        _cache.Verify(cache => cache.SaveAsync(fresh, It.IsAny<CancellationToken>()), Times.Once);

        static string Timestamp(DateTimeOffset at) => "Updated " + at.ToLocalTime().ToString("G", CultureInfo.GetCultureInfo("en"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRefreshKeepsTheCachedChartAndItsTimestamp(bool throws)
    {
        var cached = new ConnectionUsageHistory(DateTimeOffset.UnixEpoch, [new(new(1970, 1, 1), 32, 64, 1, 1)], "");
        _cache.Setup(cache => cache.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(cached);
        var read = _traffic.Setup(traffic => traffic.ReadHistoryAsync(It.IsAny<CancellationToken>()));
        if (throws) read.ThrowsAsync(new UtilityOperationException("History denied"));
        else read.ReturnsAsync(new ConnectionUsageHistory(cached.CapturedAt.AddHours(1), [new(new(1970, 1, 1), null, null, 0, 1)], "History denied"));
        using var vm = Create();

        await vm.LoadAsync();

        Assert.Equal(cached.Days, vm.HistoryDays);
        Assert.Contains(cached.CapturedAt.ToLocalTime().ToString("G", CultureInfo.GetCultureInfo("en")), vm.HistoryCapturedAt);
        Assert.Equal("History denied", vm.HistoryDiagnostic);
        _cache.Verify(cache => cache.SaveAsync(It.IsAny<ConnectionUsageHistory>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LeavingCancelsRefreshAndAQuickReturnWaitsToStartItsOwnRead()
    {
        using var firstVisit = new CancellationTokenSource();
        using var nextVisit = new CancellationTokenSource();
        var pending = new TaskCompletionSource<ConnectionUsageHistory>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new ConnectionUsageHistory(DateTimeOffset.UnixEpoch, [new(new(1970, 1, 1), 32, 64, 1, 1)], "");
        var next = old with { CapturedAt = old.CapturedAt.AddMinutes(1) };
        _traffic.Setup(traffic => traffic.ReadHistoryAsync(firstVisit.Token)).Returns(pending.Task);
        _traffic.Setup(traffic => traffic.ReadHistoryAsync(nextVisit.Token)).ReturnsAsync(next);
        using var vm = Create();
        var leaving = vm.LoadAsync(firstVisit.Token);
        firstVisit.Cancel();
        var returning = vm.LoadAsync(nextVisit.Token);
        _traffic.Verify(traffic => traffic.ReadHistoryAsync(nextVisit.Token), Times.Never);
        pending.SetResult(old);

        await Task.WhenAll(leaving, returning).WaitAsync(TimeSpan.FromSeconds(5));

        _traffic.Verify(traffic => traffic.ReadHistoryAsync(firstVisit.Token), Times.Once);
        _traffic.Verify(traffic => traffic.ReadHistoryAsync(nextVisit.Token), Times.Once);
        _cache.Verify(cache => cache.SaveAsync(old, It.IsAny<CancellationToken>()), Times.Never);
        _cache.Verify(cache => cache.SaveAsync(next, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task LoadingHistoryDoesNotBlockLiveSamplesAndSharesThePendingRead()
    {
        var history = new TaskCompletionSource<ConnectionUsageHistory>();
        var at = DateTimeOffset.UtcNow;
        _traffic.Setup(value => value.ReadHistoryAsync(It.IsAny<CancellationToken>())).Returns(history.Task);
        _traffic.Setup(value => value.SampleAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ConnectionLiveTraffic(at, []));
        using var vm = Create();

        var load = vm.LoadAsync();
        Assert.Same(load, vm.LoadAsync());
        Assert.True(vm.IsHistoryLoading);
        await vm.SampleTrafficAsync(CancellationToken.None);
        Assert.Equal(at, vm.LiveCapturedAt);
        Assert.Empty(vm.HistoryDays);

        history.SetResult(new(at, [new(new(2026, 10, 20), 100, 200, 1, 1)], ""));
        await load.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.IsHistoryLoading);
        Assert.Equal("300 B", vm.HistoryTotal);
        _traffic.Verify(value => value.ReadHistoryAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HistoryReadErrorsAreVisibleAndCanBeRetriedOnEntry()
    {
        _traffic.SetupSequence(value => value.ReadHistoryAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UtilityOperationException("History denied"))
            .ReturnsAsync(new ConnectionUsageHistory(DateTimeOffset.UtcNow, [], ""));
        using var vm = Create();
        await vm.LoadAsync();
        Assert.Equal("History denied", vm.HistoryDiagnostic);
        Assert.False(vm.IsHistoryLoading);
        await vm.LoadAsync();
        Assert.False(vm.HasHistoryDiagnostic);
        _traffic.Verify(value => value.ReadHistoryAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task LiveRatesUseMeasuredIntervalsAndMissingDataRemainsUnavailable()
    {
        _localization.Setup(value => value.GetString("Connection_Coverage")).Returns("{0}/{1}");
        var at = DateTimeOffset.UtcNow;
        _traffic.Setup(value => value.SampleAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ConnectionLiveTraffic(at,
            [new(at.AddSeconds(-2), at, new(200, 400, 1, 2), 1, 2)]));
        using var vm = Create(); await vm.SampleTrafficAsync(CancellationToken.None);
        Assert.Equal(200m, vm.LiveMaximumRate); Assert.Equal("200 B/s", vm.LiveScale);
        Assert.Equal("200 B/s", vm.LiveStats[0].Value); Assert.Equal("100 B/s", vm.LiveStats[1].Value);
        Assert.Equal("400 B", vm.LiveStats[2].Value); Assert.Equal("200 B", vm.LiveStats[3].Value);
        Assert.Equal("1/2", vm.LiveCoverage); Assert.False(vm.IsBusy);
        _traffic.Setup(value => value.SampleAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ConnectionLiveTraffic(at,
            [new(at, at, null, 0, 1)]));
        await vm.SampleTrafficAsync(CancellationToken.None);
        Assert.Equal("Connection_Waiting", vm.LiveStats[0].Value);
        Assert.Equal("Utilities_Unknown", vm.LiveStats[2].Value);
    }

    [Fact]
    public async Task HistoryFailureKeepsMissingDaysDistinctFromZeroTraffic()
    {
        _traffic.Setup(value => value.ReadHistoryAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ConnectionUsageHistory(
            DateTimeOffset.UtcNow, [new(new(2026, 10, 20), null, null, 0, 2)], "History denied"));
        using var vm = Create(); await vm.LoadAsync();
        Assert.Equal("Utilities_Unknown", vm.HistoryTotal); Assert.True(vm.HasHistoryDiagnostic);
        Assert.Equal("History denied", vm.HistoryDiagnostic); Assert.Null(vm.HistoryDays[0].BytesSent);
        Assert.Equal(0m, vm.HistoryMaximumBytes); Assert.Equal("0 B", vm.HistoryScale);
    }

    [Fact]
    public async Task SamplingErrorsAreVisibleAndCancellationDoesNotPublishStaleReadings()
    {
        _traffic.Setup(value => value.SampleAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new UtilityOperationException("Counters denied"));
        using var vm = Create(); await vm.SampleTrafficAsync(CancellationToken.None);
        Assert.Equal("Counters denied", vm.LiveDiagnostic); Assert.True(vm.HasLiveDiagnostic);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.SampleTrafficAsync(cancellation.Token));
        Assert.Equal("Counters denied", vm.LiveDiagnostic);
        _traffic.Setup(value => value.SampleAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ConnectionLiveTraffic(DateTimeOffset.UtcNow, []));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.SampleTrafficAsync(cancellation.Token));
        Assert.Empty(vm.LiveIntervals); Assert.True(vm.HasLiveDiagnostic);
    }
}
