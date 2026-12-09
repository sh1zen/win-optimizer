using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.UI.Features.Common.Interfaces;
using static WinOptimizer.UI.Features.Common.Utilities.ByteSizeFormatter;

namespace WinOptimizer.UI.Features.Utilities.ViewModels;

/// <summary>A localized metric displayed alongside the live traffic graph.</summary>
public sealed record ConnectionTrafficStat(string Label, string Value);

/// <summary>Presents Windows daily data usage and live connection traffic.</summary>
public partial class ConnectionViewModel : UtilityViewModel
{
    private readonly IConnectionTrafficService _traffic;
    private readonly IConnectionHistoryCache _cache;
    private readonly ILocalizationService _localization;
    private Task _cacheLoad = Task.CompletedTask;
    private Task _historyLoad = Task.CompletedTask;
    private CancellationToken _historyVisit;
    private ConnectionUsageHistory? _history;
    private HistoryTotals _historyTotals;
    private ConnectionLiveTraffic? _live;
    private LiveSummary _liveSummary;
    protected override string TitleKey => "Utilities_Connection";
    [ObservableProperty] public partial bool IsHistoryLoading { get; private set; }
    public string HistoryTitle => Text("Connection_HistoryTitle");
    public string HistoryHint => Text("Connection_HistoryHint");
    public string LiveTitle => Text("Connection_LiveTitle");
    public string LiveHint => Text("Connection_LiveHint");
    public string SentLabel => Text("Connection_SentBytes");
    public string ReceivedLabel => Text("Connection_ReceivedBytes");
    public string NowLabel => Text("Connection_Now");
    public string FifteenMinutesAgoLabel => Text("Connection_FifteenMinutesAgo");
    public string LiveDiagnostic { get; private set; } = "";
    public bool HasLiveDiagnostic => LiveDiagnostic.Length > 0;
    public string HistoryDiagnostic { get; private set; } = "";
    public bool HasHistoryDiagnostic => HistoryDiagnostic.Length > 0;
    public bool HasHistorySnapshot => _history?.HasMeasurements == true;
    public string HistoryCapturedAt
    {
        get
        {
            if (_history is not { HasMeasurements: true } history) return "";
            var culture = Culture;
            return string.Format(culture, Text("Connection_CapturedAt"), history.CapturedAt.ToLocalTime().ToString("G", culture));
        }
    }
    public IReadOnlyList<ConnectionDailyUsage> HistoryDays => _history?.Days ?? [];
    public IReadOnlyList<ConnectionTrafficInterval> LiveIntervals => _live?.Intervals ?? [];
    public DateTimeOffset? LiveCapturedAt => _live?.CapturedAt;
    public decimal LiveMaximumRate => _liveSummary.MaximumRate;
    public string LiveScale => FormatRate(LiveMaximumRate);
    /// <summary>The largest daily total sets the shared scale for stacked upload/download segments.</summary>
    public decimal HistoryMaximumBytes => _historyTotals.MaximumBytes;
    public string HistoryScale => FormatBytes(HistoryMaximumBytes, Culture);
    public string HistoryStart => HistoryDays.FirstOrDefault()?.Date.ToString("d MMM", Culture) ?? "";
    public string HistoryEnd => HistoryDays.LastOrDefault()?.Date.ToString("d MMM", Culture) ?? "";
    public string HistoryTotal => FormatOptionalBytes(_historyTotals.Total);
    public string HistorySummary => $"{SentLabel}: {FormatOptionalBytes(_historyTotals.Sent)} · {ReceivedLabel}: {FormatOptionalBytes(_historyTotals.Received)}";
    public string LiveCoverage => _live?.Intervals.LastOrDefault() is { } latest
        ? string.Format(Culture, Text("Connection_Coverage"), latest.MeasuredAdapters, latest.TotalAdapters) : Text("Connection_Waiting");
    public IReadOnlyList<ConnectionTrafficStat> LiveStats
    {
        get
        {
            var latest = LiveIntervals.LastOrDefault();
            return
            [
                new(Text("Connection_DownloadRate"), FormatRate(latest?.DownloadBytesPerSecond)),
                new(Text("Connection_UploadRate"), FormatRate(latest?.UploadBytesPerSecond)),
                new(Text("Connection_ReceivedWindow"), FormatOptionalBytes(_liveSummary.Received)),
                new(Text("Connection_SentWindow"), FormatOptionalBytes(_liveSummary.Sent))
            ];
        }
    }
    private CultureInfo Culture => CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(_localization.CurrentLanguage)
        ? CultureInfo.CurrentCulture.Name : _localization.CurrentLanguage);

    public ConnectionViewModel(IConnectionTrafficService traffic, IConnectionHistoryCache cache, ILocalizationService localization, IApplicationModeService mode,
        IDispatcherService dispatcher, ITaskProgressService tasks) : base(localization, mode, dispatcher, tasks, "Nav_Internet")
    { _traffic = traffic; _cache = cache; _localization = localization; }

    /// <summary>Loads the saved chart without starting a Windows usage query.</summary>
    public Task PreloadHistoryAsync()
    {
        if (HasHistorySnapshot) return Task.CompletedTask;
        if (!_cacheLoad.IsCompleted) return _cacheLoad;
        return _cacheLoad = ReadCachedHistoryAsync();
    }

    private async Task ReadCachedHistoryAsync()
    {
        if (await _cache.ReadAsync(CancellationToken.None) is { } cached) ShowHistory(cached);
    }

    /// <summary>Shows the last snapshot and refreshes it once per visible visit.</summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!_historyLoad.IsCompleted && _historyVisit == cancellationToken) return _historyLoad;
        _historyVisit = cancellationToken;
        return _historyLoad = LoadHistoryAsync(_historyLoad, cancellationToken);
    }

    private async Task LoadHistoryAsync(Task previous, CancellationToken cancellationToken)
    {
        await previous;
        if (cancellationToken.IsCancellationRequested) return;
        try
        {
            await PreloadHistoryAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            IsHistoryLoading = true;
            var fresh = await _traffic.ReadHistoryAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            HistoryDiagnostic = fresh.Diagnostic;
            var hasMeasurements = fresh.HasMeasurements;
            if (hasMeasurements || !HasHistorySnapshot) ShowHistory(fresh);
            if (hasMeasurements) await _cache.SaveAsync(fresh, CancellationToken.None);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is UtilityOperationException or IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            if (!cancellationToken.IsCancellationRequested) HistoryDiagnostic = ex.Message;
        }
        finally
        {
            OnPropertyChanged(nameof(HistoryDiagnostic));
            OnPropertyChanged(nameof(HasHistoryDiagnostic));
            IsHistoryLoading = false;
        }
    }

    private void ShowHistory(ConnectionUsageHistory history)
    {
        decimal sent = 0, received = 0, total = 0, maximum = 0;
        var hasBytes = false;
        foreach (var day in history.Days)
        {
            var dailyTotal = (day.BytesSent ?? 0) + (day.BytesReceived ?? 0);
            hasBytes |= day.BytesSent.HasValue;
            sent += day.BytesSent ?? 0;
            received += day.BytesReceived ?? 0;
            total += dailyTotal;
            maximum = Math.Max(maximum, dailyTotal);
        }
        _historyTotals = new(maximum, hasBytes ? sent : null, hasBytes ? received : null, hasBytes ? total : null);
        _history = history;
        OnPropertyChanged(nameof(HistoryDays));
        OnPropertyChanged(nameof(HistoryTotal));
        OnPropertyChanged(nameof(HistorySummary));
        OnPropertyChanged(nameof(HistoryMaximumBytes));
        OnPropertyChanged(nameof(HistoryScale));
        OnPropertyChanged(nameof(HistoryStart));
        OnPropertyChanged(nameof(HistoryEnd));
        OnPropertyChanged(nameof(HistoryCapturedAt));
        OnPropertyChanged(nameof(HasHistorySnapshot));
    }

    /// <summary>Publishes lightweight samples for the live traffic chart.</summary>
    public async Task SampleTrafficAsync(CancellationToken cancellationToken)
    {
        try
        {
            var live = await _traffic.SampleAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _live = live;
            _liveSummary = SummarizeLive(live.Intervals);
            LiveDiagnostic = "";
        }
        catch (Exception ex) when (ex is UtilityOperationException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { cancellationToken.ThrowIfCancellationRequested(); LiveDiagnostic = ex.Message; _live = null; _liveSummary = default; }
        foreach (var property in new[] { nameof(LiveIntervals), nameof(LiveStats), nameof(LiveCoverage),
            nameof(LiveMaximumRate), nameof(LiveScale), nameof(LiveDiagnostic), nameof(HasLiveDiagnostic), nameof(LiveCapturedAt) })
            OnPropertyChanged(property);
    }

    /// <summary>Calculates the shared chart scale and measured byte totals once per sample.</summary>
    private static LiveSummary SummarizeLive(IReadOnlyList<ConnectionTrafficInterval> intervals)
    {
        decimal maximum = 0, sent = 0, received = 0;
        var measured = false;
        foreach (var interval in intervals)
        {
            if (interval.Totals is not { } totals) continue;
            measured = true;
            sent += totals.BytesSent;
            received += totals.BytesReceived;
            maximum = Math.Max(maximum, Math.Max(interval.UploadBytesPerSecond ?? 0, interval.DownloadBytesPerSecond ?? 0));
        }
        return new(maximum, measured ? sent : null, measured ? received : null);
    }

    private readonly record struct LiveSummary(decimal MaximumRate, decimal? Sent, decimal? Received);
    private readonly record struct HistoryTotals(decimal MaximumBytes, decimal? Sent, decimal? Received, decimal? Total);

    public string DayDetails(ConnectionDailyUsage day) => day.Date.ToString("D", Culture) + "\n" +
        $"{SentLabel}: {FormatOptionalBytes(day.BytesSent)}\n{ReceivedLabel}: {FormatOptionalBytes(day.BytesReceived)}\n" +
        string.Format(Culture, Text("Connection_ProfileCoverage"), day.ReportingProfiles, day.TotalProfiles);

    private string FormatOptionalBytes(decimal? value) => value.HasValue ? FormatBytes(value.Value, Culture) : Text("Utilities_Unknown");
    private string FormatRate(decimal? value) => value.HasValue ? FormatBytes(value.Value, Culture) + "/s" : Text("Connection_Waiting");
}
