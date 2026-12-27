using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.Infrastructure.Features.Extensions;

public sealed record ScreenTimeApp(string Name, long Seconds, string? IconPath);
public sealed record ScreenTimeReport(DateOnly Today, int LimitMinutes, ScreenTimeApp[] Apps, long[] Week);

public interface IDesktopScreenTime
{
    Task<ScreenTimeReport> SampleAsync(int? limitMinutes = null);
    Task StopAsync();
}

/// <summary>Samples the foreground app only while the user has enabled Screen time.</summary>
public sealed class DesktopScreenTime(ILogService log) : IDesktopScreenTime
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "win-optimizer", "notch-screen-time.json");
    private ScreenTimeHistory? _history;
    private long _lastSave;
    private bool _dirty;
    private (int Id, string Name)? _lastApp;

    public async Task<ScreenTimeReport> SampleAsync(int? limitMinutes = null)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                _history ??= Load();
                var now = DateTimeOffset.Now;
                _dirty |= _history.Record(now, ForegroundApp(), limitMinutes);
                if (limitMinutes.HasValue || Environment.TickCount64 - _lastSave >= 60000 || _lastSave == 0) Save();
                return _history.Report(DateOnly.FromDateTime(now.Date), _icons);
            });
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                _history?.Pause();
                Save();
                _lastApp = null;
                _icons.Clear();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { log.LogError("Could not save Notch screen time.", ex); }
        finally { _gate.Release(); }
    }

    private ScreenTimeHistory Load()
    {
        if (!File.Exists(_file)) return new();
        using var stream = File.OpenRead(_file);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Screen time history is too large.");
        var history = JsonSerializer.Deserialize<ScreenTimeHistory>(stream);
        if (history is not { LimitMinutes: >= 1 and <= 1440 })
            throw new InvalidDataException("Invalid screen time history.");
        return history;
    }

    private void Save()
    {
        if (!_dirty || _history is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_history));
            File.Move(temp, _file, overwrite: true);
            _dirty = false;
            _lastSave = Environment.TickCount64;
        }
        finally { File.Delete(temp); }
    }

    private string? ForegroundApp()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        var window = GetForegroundWindow();
        if (window == 0 || !GetLastInputInfo(ref input) || unchecked((uint)Environment.TickCount - input.Tick) >= 60000 ||
            GetWindowThreadProcessId(window, out var id) == 0 || id <= 0 || id == Environment.ProcessId)
            return null;
        try
        {
            using var process = Process.GetProcessById(id);
            var name = process.ProcessName;
            if (_lastApp == (id, name)) return name;
            if (name is "LockApp" or "LogonUI" || string.IsNullOrWhiteSpace(name) || name.Length > 256) return null;
            _lastApp = (id, name);
            try
            {
                if (process.MainModule?.FileName is { } path && Path.IsPathFullyQualified(path) &&
                    !path.StartsWith(@"\\", StringComparison.Ordinal) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    _icons[name] = path;
            }
            catch (Win32Exception) { /* Protected apps may expose a name but deny access to the icon path. */ }
            return name;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception)
        { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int id);
}

/// <summary>Stores local daily totals only. Never persist window titles, executable paths or individual events.</summary>
internal sealed class ScreenTimeHistory : System.Text.Json.Serialization.IJsonOnDeserialized
{
    public int LimitMinutes { get; set; } = 360;
    public Dictionary<DateOnly, Dictionary<string, long>> Days { get; set; } = [];
    private DateTimeOffset? _previous;
    private string? _app;

    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (Days is null) throw new InvalidDataException("Missing screen time days.");
        foreach (var (date, entries) in Days)
        {
            if (entries is null) throw new InvalidDataException("Invalid screen time day.");
            var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, seconds) in entries)
            {
                var previous = totals.GetValueOrDefault(name);
                if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || seconds < 0 || seconds > 90000 - previous)
                    throw new InvalidDataException("Invalid screen time total.");
                totals[name] = previous + seconds;
            }
            Days[date] = totals;
        }
    }

    internal void Pause() => _previous = null;

    internal bool Record(DateTimeOffset now, string? app, int? limitMinutes = null)
    {
        var today = DateOnly.FromDateTime(now.Date);
        bool changed = false;
        foreach (var date in Days.Keys.Where(d => d < today.AddDays(-6) || d > today).ToArray())
            changed |= Days.Remove(date);
        if (limitMinutes is >= 1 and <= 1440 && limitMinutes != LimitMinutes)
        {
            LimitMinutes = limitMinutes.Value;
            changed = true;
        }
        if (_previous is { } start && _app is { } name && now > start && (now - start).TotalSeconds <= 15)
        {
            var seconds = now.ToUnixTimeSeconds() - start.ToUnixTimeSeconds();
            var current = Math.Min(seconds, (long)now.TimeOfDay.TotalSeconds);
            Add(today, name, current);
            Add(today.AddDays(-1), name, seconds - current);
            changed |= seconds > 0;
        }
        _previous = now;
        _app = app;
        return changed;
    }

    private void Add(DateOnly date, string name, long seconds)
    {
        if (seconds <= 0) return;
        if (!Days.TryGetValue(date, out var day)) Days[date] = day = new(StringComparer.OrdinalIgnoreCase);
        day[name] = day.GetValueOrDefault(name) + seconds;
    }

    internal ScreenTimeReport Report(DateOnly today, IReadOnlyDictionary<string, string> icons)
    {
        var apps = (Days.GetValueOrDefault(today) ?? []).OrderByDescending(pair => pair.Value)
            .Select(pair => new ScreenTimeApp(pair.Key, pair.Value, icons.GetValueOrDefault(pair.Key))).ToArray();
        var week = Enumerable.Range(-6, 7).Select(offset => Days.GetValueOrDefault(today.AddDays(offset))?.Values.Sum() ?? 0).ToArray();
        return new(today, LimitMinutes, apps, week);
    }
}
