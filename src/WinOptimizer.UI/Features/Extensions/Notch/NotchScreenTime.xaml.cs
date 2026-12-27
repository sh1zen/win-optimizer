using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Infrastructure.Features.Extensions;

namespace WinOptimizer.UI.Features.Extensions.Notch;

internal sealed record ScreenTimeRow(string Name, string Time, double Percent, string Share,
    Visibility IconVisibility, string? IconPath);

public sealed partial class NotchScreenTime : UserControl, IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, Task<WriteableBitmap?>> _icons = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, CancellationToken, Task<WriteableBitmap?>> _readIcon = null!;
    private IDesktopScreenTime _source = null!;
    private ILocalizationService _strings = null!;
    private ILogService _log = null!;
    private ScreenTimeReport? _report;
    private Task _stop = Task.CompletedTask;
    private bool _visible;
    private bool _reading;
    private bool _overview;
    private int _generation;

    public NotchScreenTime()
    {
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(5);
        _timer.Tick += (_, _) => Read();
    }

    internal void Configure(IDesktopScreenTime source, ILocalizationService strings, ILogService log,
        Func<string, CancellationToken, Task<WriteableBitmap?>> readIcon)
    {
        _source = source;
        _strings = strings;
        _log = log;
        _readIcon = readIcon;
    }

    internal void SetActive(bool enabled, bool visible)
    {
        bool opened = visible && !_visible;
        _visible = visible;
        if (enabled != _timer.IsRunning)
        {
            _generation++;
            if (enabled)
            {
                _timer.Start();
                Read();
            }
            else
            {
                _timer.Stop();
                _stop = _source.StopAsync();
                _report = null;
                Rows.ItemsSource = null;
                Total.Text = CountLabel.Text = Remaining.Text = Limit.Text = "";
                UsageRing.Value = 0;
                _icons.Clear();
                Editor.Visibility = Visibility.Collapsed;
                Budget.Visibility = Visibility.Visible;
            }
        }
        if (opened) Render();
    }

    internal void SetOverviewLayout(bool overview)
    {
        _overview = overview;
        Details.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(Summary, overview ? 2 : 1);
        Summary.HorizontalAlignment = overview ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        Total.FontSize = overview ? 20 : 26;
        Summary.Spacing = overview ? 2 : 6;
        Budget.Margin = overview ? new Thickness(0) : new Thickness(0, 8, 0, 8);
        Render();
    }

    internal void ApplyLanguage()
    {
        Heading.Text = _strings.GetString("Notch_ScreenTime");
        AppsTab.Content = _strings.GetString("Notch_ScreenApps");
        WeekTab.Content = _strings.GetString("Notch_ScreenWeek");
        MinutesLabel.Text = _strings.GetString("Common_Unit_Minutes");
        AutomationProperties.SetName(Minutes, MinutesLabel.Text);
        Label(EditLimit, _strings.GetString("Notch_ScreenLimit"));
        Label(SaveLimit, _strings.GetString("Notch_Save"));
        Label(Refresh, _strings.GetString("Button_Refresh"));
        Render();
    }

    private static void Label(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    private async void Read(int? limit = null)
    {
        if (!_timer.IsRunning || _reading) return;
        var generation = _generation;
        _reading = true;
        Refresh.IsEnabled = SaveLimit.IsEnabled = false;
        try
        {
            var report = await _source.SampleAsync(limit);
            if (generation != _generation) return;
            _report = report;
            if (limit.HasValue)
            {
                Budget.Visibility = Visibility.Visible;
                Editor.Visibility = Visibility.Collapsed;
            }
            Render();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _log.LogError("Could not update Notch screen time.", ex);
            if (generation != _generation) return;
            CountLabel.Text = _strings.GetString("Notch_UpdateError");
            CountLabel.TextWrapping = TextWrapping.Wrap;
        }
        finally
        {
            _reading = false;
            if (!_lifetime.IsCancellationRequested) Refresh.IsEnabled = SaveLimit.IsEnabled = true;
        }
    }

    private void OnTab(object sender, RoutedEventArgs args)
    {
        AppsTab.IsChecked = ReferenceEquals(sender, AppsTab);
        WeekTab.IsChecked = ReferenceEquals(sender, WeekTab);
        Render();
    }

    private void OnRefresh(object sender, RoutedEventArgs args) => Read();
    private void OnEdit(object sender, RoutedEventArgs args)
    {
        if (_report is null) return;
        Minutes.Value = _report.LimitMinutes;
        Budget.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
    }

    private void OnSave(object sender, RoutedEventArgs args)
    {
        if (double.IsFinite(Minutes.Value)) Read((int)Math.Clamp(Math.Round(Minutes.Value), 1, 1440));
    }

    private static string TimeLabel(long seconds) =>
        seconds is > 0 and < 60 ? $"{seconds}s" : $"{seconds / 3600}:{seconds % 3600 / 60:00}";

    private void Render()
    {
        if (!_visible || _report is not { } report) return;
        var used = report.Week[^1];
        var limit = report.LimitMinutes * 60L;
        Total.Text = used is > 0 and < 60 ? TimeLabel(used) :
            _strings.GetString("Notch_UptimeHours", used / 3600, used % 3600 / 60);
        CountLabel.TextWrapping = TextWrapping.NoWrap;
        CountLabel.Text = $"{report.Apps.Length}  {_strings.GetString("Notch_ScreenApps")}";
        UsageRing.Value = Math.Min(100, used * 100d / limit);
        Remaining.Text = _strings.GetString("Notch_ScreenLeft", TimeLabel(Math.Max(0, limit - used)));
        ToolTipService.SetToolTip(Remaining, Remaining.Text);
        Limit.Text = $"{_strings.GetString("Notch_ScreenLimit")} · {TimeLabel(limit)}";
        ToolTipService.SetToolTip(Limit, Limit.Text);
        AutomationProperties.SetName(UsageRing, $"{Remaining.Text} / {Limit.Text}");
        if (_overview) return;

        bool week = WeekTab.IsChecked == true;
        var rows = week
            ? Enumerable.Range(0, 7).Select(i =>
            {
                var seconds = report.Week[6 - i];
                var label = i == 0 ? _strings.GetString("Notch_Today") :
                    report.Today.AddDays(-i).ToString("ddd d", CultureInfo.CurrentCulture);
                return new ScreenTimeRow(label, TimeLabel(seconds), Math.Min(100, 100d * seconds / limit),
                    $"{(double)seconds / limit:P0}", Visibility.Collapsed, null);
            }).ToArray()
            : report.Apps.Select(app => new ScreenTimeRow(app.Name, TimeLabel(app.Seconds),
                app.Seconds * 100d / Math.Max(1, used), $"{(double)app.Seconds / Math.Max(1, used):P0}",
                Visibility.Visible, app.IconPath)).ToArray();
        if (Rows.ItemsSource is not ScreenTimeRow[] previous || !previous.SequenceEqual(rows)) Rows.ItemsSource = rows;
        Empty.Text = rows.Length == 0 ? "—" : "";
    }

    private async void OnIconLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not Image { Tag: string path } image || _lifetime.IsCancellationRequested) return;
        if (!_icons.TryGetValue(path, out var task))
            _icons[path] = task = _readIcon(path, _lifetime.Token);
        if (await task is { } icon && image.IsLoaded && image.Tag as string == path && image.Parent is Grid grid)
        {
            image.Source = icon;
            grid.Children[0].Visibility = Visibility.Collapsed;
        }
    }

    internal Task StopAsync()
    {
        SetActive(false, false);
        return _stop;
    }

    public void Dispose()
    {
        _ = StopAsync();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
