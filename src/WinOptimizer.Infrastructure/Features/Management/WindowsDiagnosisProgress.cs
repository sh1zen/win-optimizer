using WinOptimizer.Core.Features.Management;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Combines native phase percentages and estimates remaining time from measured progress.</summary>
internal sealed class WindowsDiagnosisProgress : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);
    private readonly Lock _sync = new();
    private readonly TimeProvider _clock;
    private readonly WindowsServicingStep[] _steps;
    private readonly TimeSpan[]? _reference;
    private readonly IProgress<WindowsServicingProgress>? _progress;
    private readonly ITimer? _timer;
    private int _index;
    private long _started;
    private long _firstSample;
    private long _lastAdvance;
    private double _firstPercent;
    private double _nativePercent;
    private WindowsServicingProgress? _published;
    private bool _running;

    public WindowsDiagnosisProgress(TimeProvider clock, WindowsServicingStep[] steps, TimeSpan[]? reference,
        IProgress<WindowsServicingProgress>? progress)
    {
        _clock = clock;
        _steps = steps;
        _reference = reference;
        _progress = progress;
        Durations = new TimeSpan[steps.Length];
        if (progress != null) _timer = clock.CreateTimer(_ => Refresh(), null, RefreshInterval, RefreshInterval);
    }

    public TimeSpan[] Durations { get; }

    public void StartStep(int index)
    {
        lock (_sync)
        {
            _index = index;
            _started = _lastAdvance = _clock.GetTimestamp();
            _firstPercent = _nativePercent = 0;
            _running = true;
            Publish(_started);
        }
    }

    public void OnNativeProgress(double percent)
    {
        lock (_sync)
        {
            if (!_running || !double.IsFinite(percent) || percent <= _nativePercent || percent > 100) return;
            _lastAdvance = _clock.GetTimestamp();
            if (_nativePercent == 0)
            {
                _firstSample = _lastAdvance;
                _firstPercent = percent;
            }
            _nativePercent = percent;
            Publish(_lastAdvance);
        }
    }

    public void FinishStep()
    {
        lock (_sync)
        {
            Durations[_index] = _clock.GetElapsedTime(_started);
            _running = false;
        }
    }

    public void Complete() => _progress?.Report(new(_steps[^1], _steps.Length, _steps.Length) { OverallPercent = 100 });

    private void Refresh()
    {
        lock (_sync)
        {
            if (_running) Publish(_clock.GetTimestamp());
        }
    }

    private void Publish(long now)
    {
        if (_progress == null) return;
        // A native 100% still has to return control before its phase is complete.
        var fraction = Math.Min(99, _nativePercent) / 100;
        var overall = _reference == null ? 100 * (_index + fraction) / _steps.Length
            : 100 * (_reference.Take(_index).Sum(time => time.TotalSeconds) + _reference[_index].TotalSeconds * fraction)
                / _reference.Sum(time => time.TotalSeconds);
        var current = EstimateCurrentStep(now);
        var currentStepOnly = current.HasValue && _reference == null && _index + 1 < _steps.Length;
        var remaining = current.HasValue && _reference != null
            ? current + TimeSpan.FromSeconds(_reference.Skip(_index + 1).Sum(time => time.TotalSeconds)) : current;
        var update = new WindowsServicingProgress(_steps[_index], _index, _steps.Length)
        {
            OverallPercent = overall,
            EstimatedRemaining = remaining.HasValue ? TimeSpan.FromSeconds(10 * Math.Ceiling(remaining.Value.TotalSeconds / 10)) : null,
            EstimateIsForCurrentStep = currentStepOnly
        };
        if (update == _published) return;
        _published = update;
        _progress.Report(update);
    }

    private TimeSpan? EstimateCurrentStep(long now)
    {
        var age = _clock.GetElapsedTime(_lastAdvance, now);
        if (age >= StaleAfter || _nativePercent >= 100) return null;

        var paceSample = _clock.GetElapsedTime(_firstSample, _lastAdvance);
        var advanced = _nativePercent - _firstPercent;
        if (advanced >= 5 && paceSample >= RefreshInterval)
        {
            // Hold the last measured estimate while progress is unchanged and expire it if the tool stalls.
            var remaining = TimeSpan.FromSeconds(paceSample.TotalSeconds * (100 - _nativePercent) / advanced);
            return age < remaining ? remaining : null;
        }

        var referenceRemaining = _reference?[_index] - _clock.GetElapsedTime(_started, now);
        return referenceRemaining > TimeSpan.Zero ? referenceRemaining : null;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_sync) _running = false;
    }
}
