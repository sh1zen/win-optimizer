using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using WinOptimizer.Infrastructure.Features.Extensions;

namespace WinOptimizer.UI.Features.Extensions.Notch;

public sealed partial class NotchWindow
{
    private readonly IDesktopCalendar _calendar;
    private DateTime _selectedDay = DateTime.Today;
    private DateTime _agendaWeek;
    private DateTimeOffset _agendaRefresh;
    private CancellationTokenSource? _agendaRequest;
    private IReadOnlyList<DesktopAppointment>? _appointments;
    private bool _agendaActive;

    private CultureInfo CalendarCulture => _localization.CurrentLanguage is { Length: > 0 } language
        ? CultureInfo.GetCultureInfo(language) : CultureInfo.CurrentUICulture;

    private void RefreshAgendaLabels()
    {
        AgendaMode.Content = Text("Notch_Agenda");
        MonthMode.Content = Text("Notch_Month");
        ReminderMode.Content = Text("Notch_Reminders");
        LabelAction(CalendarReset, "Notch_Today");
        LabelAction(OpenCalendar, "Notch_OpenCalendar");
        CalendarOpenError.Text = Text("Notch_CalendarUnavailable");
        UpdateAgenda(force: true);
    }

    private void ArrangeCalendarMode()
    {
        bool month = _overviewLayout || MonthMode.IsChecked == true;
        CalendarToolbar.Visibility = VisibilityFor(!_overviewLayout);
        MonthBody.Visibility = VisibilityFor(month);
        AgendaBody.Visibility = PreviousWeek.Visibility = NextWeek.Visibility = VisibilityFor(!month);
        CalendarReset.Visibility = VisibilityFor(!month);
        CalendarOpenError.Visibility = Visibility.Collapsed;
    }

    private void OnCalendarMode(object sender, RoutedEventArgs args) => SelectCalendarMode((ToggleButton)sender);

    private void SelectCalendarMode(ToggleButton mode)
    {
        AgendaMode.IsChecked = mode == AgendaMode;
        MonthMode.IsChecked = mode == MonthMode;
        ReminderMode.IsChecked = mode == ReminderMode;
        ArrangeCalendarMode();
        if (MonthMode.IsChecked == true) CalendarPanel.SetDisplayDate(new DateTimeOffset(_selectedDay));
        if (_expanded && _heightTarget != ViewHeight()) StartFrameTransition();
        UpdateAgenda(force: true);
    }

    private void OnCalendarDateSelected(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (args.AddedDates.Count == 0) return;
        _selectedDay = args.AddedDates[0].Date;
        sender.SelectedDates.Clear();
        if (_overviewLayout) SelectView(NotchView.Calendar);
        SelectCalendarMode(AgendaMode);
    }

    private void OnCalendarWeek(object sender, RoutedEventArgs args)
    {
        _selectedDay = _selectedDay.AddDays(ReferenceEquals(sender, PreviousWeek) ? -7 : 7);
        UpdateAgenda(force: true);
    }

    private async void OnOpenCalendar(object sender, RoutedEventArgs args)
    {
        var date = sender is Button { Tag: DateTimeOffset eventTime } ? eventTime : new DateTimeOffset(_selectedDay);
        var opened = await _calendar.OpenAsync(date);
        if (!_closed && _expanded && _view == NotchView.Calendar)
            CalendarOpenError.Visibility = VisibilityFor(!opened && (_appointments is not null || MonthMode.IsChecked == true));
    }

    private void StopAgenda()
    {
        _agendaRequest?.Cancel();
        _agendaRequest = null;
        _agendaActive = false;
        CalendarOpenError.Visibility = Visibility.Collapsed;
        _appointments = null;
        AgendaEntries.Children.Clear();
        WeekStrip.Children.Clear();
    }

    private async void UpdateAgenda(bool force = false)
    {
        if (_closed || _xamlRoot is null || !_expanded || _view != NotchView.Calendar || MonthMode.IsChecked == true)
        {
            if (_agendaActive) StopAgenda();
            return;
        }
        var now = DateTimeOffset.Now;
        var culture = CalendarCulture;
        var week = _selectedDay.AddDays(-((int)_selectedDay.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7);
        if (!force && _agendaActive && (_agendaRequest is not null || now < _agendaRefresh)) return;
        _agendaRequest?.Cancel();
        if (!_agendaActive || _agendaWeek != week)
        {
            _appointments = null;
            AgendaEntries.Children.Clear();
            _agendaWeek = week;
        }
        _agendaActive = true;
        if (force || WeekStrip.Children.Count == 0)
        {
            AgendaScroll.ChangeView(null, 0, null, true);
            RenderWeek();
        }
        using var request = new CancellationTokenSource();
        _agendaRequest = request;
        try
        {
            // The last day of the strip can start a seven-day view. Providers filter on
            // appointment dates, so include later appointments only when reading alerts.
            var end = week.AddDays(13);
            bool reminders = ReminderMode.IsChecked == true;
            var entries = await _calendar.ReadAsync(new DateTimeOffset(week),
                new DateTimeOffset(reminders ? end.AddDays(90) : end), request.Token);
            if (request.IsCancellationRequested) return;
            _appointments = reminders
                ? entries?.Where(item => item.Reminder is { } alert && alert.LocalDateTime >= week && alert.LocalDateTime < end).ToArray()
                : entries;
            RenderWeek();
            RenderAgenda(DateTimeOffset.Now);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_agendaRequest, request))
            {
                _agendaRequest = null;
                _agendaRefresh = DateTimeOffset.Now.AddMinutes(1);
            }
        }
    }

    private void RenderWeek()
    {
        var culture = CalendarCulture;
        var muted = (Brush)Root.Resources["NotchMuted"];
        var ink = (Brush)Root.Resources["NotchInk"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var dark = (Brush)Root.Resources["NotchSolidBackdrop"];
        var selectedFill = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 255, 255, 255));
        WeekStrip.Children.Clear();
        AutomationProperties.SetName(PreviousWeek, _selectedDay.AddDays(-7).ToString("D", culture));
        AutomationProperties.SetName(NextWeek, _selectedDay.AddDays(7).ToString("D", culture));
        for (int i = 0; i < 7; i++)
        {
            var day = _agendaWeek.AddDays(i);
            bool selected = day == _selectedDay;
            var content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new TextBlock { Text = day.ToString("ddd", culture), FontSize = 11,
                Foreground = selected ? ink : muted, TextAlignment = TextAlignment.Center });
            content.Children.Add(new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Center,
                Background = selected ? ink : clear,
                Child = new TextBlock { Text = day.ToString("%d", culture), FontSize = 12,
                    FontWeight = day == DateTime.Today || selected ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = selected ? dark : ink, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center }
            });
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Height = 4, Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center };
            var count = _appointments?.Where(item => ReminderMode.IsChecked == true
                ? item.Reminder?.Date == day : item.Start.Date <= day && (item.End > new DateTimeOffset(day) || item.Start.Date == day))
                .Take(3).Count() ?? 0;
            for (int dot = 0; dot < count; dot++)
                dots.Children.Add(new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = ink });
            content.Children.Add(dots);
            var button = new Button { Content = content, Tag = day, Padding = new Thickness(0, 3, 0, 3),
                Background = selected ? selectedFill : clear, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
            AutomationProperties.SetName(button, day.ToString("D", culture));
            button.Click += OnAgendaDay;
            Grid.SetColumn(button, i);
            WeekStrip.Children.Add(button);
        }
    }

    private void OnAgendaDay(object sender, RoutedEventArgs args)
    {
        _selectedDay = (DateTime)((Button)sender).Tag;
        CalendarOpenError.Visibility = Visibility.Collapsed;
        AgendaScroll.ChangeView(null, 0, null, true);
        RenderWeek();
        if (_appointments is null) UpdateAgenda(force: true);
        else RenderAgenda(DateTimeOffset.Now);
    }

    private void RenderAgenda(DateTimeOffset now)
    {
        var culture = CalendarCulture;
        var muted = (Brush)Root.Resources["NotchMuted"];
        AgendaEntries.Children.Clear();
        bool reminders = ReminderMode.IsChecked == true;
        var from = _selectedDay == now.Date ? now : new DateTimeOffset(_selectedDay);
        var until = new DateTimeOffset(_selectedDay.AddDays(7));
        var items = (_appointments ?? []).Where(item => reminders
            ? item.Reminder >= from && item.Reminder < until
            : item.Start < until && (item.End > from || item.Start >= from))
            .OrderBy(item => reminders ? item.Reminder : item.Start);
        DateTime? last = null;
        foreach (var item in items)
        {
            var time = reminders ? item.Reminder!.Value : item.Start;
            var day = time.Date < _selectedDay ? _selectedDay : time.Date;
            bool featured = last is null && day == _selectedDay;
            if (last != day && !featured)
            {
                var heading = day.ToString("ddd d MMM", culture);
                if (day == now.Date.AddDays(1)) heading = $"{Text("Notch_Tomorrow")} · {heading}";
                AgendaEntries.Children.Add(new TextBlock { Text = heading, Foreground = muted, FontSize = 12 });
            }
            last = day;
            var title = string.IsNullOrWhiteSpace(item.Title) ? Text("Notch_Calendar") : item.Title;
            var clock = item.AllDay && !reminders ? Text("Notch_AllDay") : time.ToString("HH:mm", culture);
            var content = new Grid { ColumnSpacing = 10, ColumnDefinitions =
                { new ColumnDefinition { Width = featured ? GridLength.Auto : new GridLength(82) },
                  new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = title, FontSize = featured ? 17 : 13,
                FontWeight = featured ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            if (featured)
            {
                if (!item.AllDay && !reminders) clock += " – " + item.End.ToString("HH:mm", culture);
                if (time > now && time.Date == now.Date && (!item.AllDay || reminders))
                {
                    var minutes = (int)Math.Ceiling((time - now).TotalMinutes);
                    clock += "  ·  +" + _localization.GetString("Notch_UptimeHours", minutes / 60, minutes % 60);
                }
                text.Children.Add(new TextBlock { Text = clock, FontSize = 12, Foreground = muted });
            }
            else content.Children.Add(new TextBlock { Text = clock, FontSize = 12, Foreground = muted,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var marker = new Border { Width = 3, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(featured ? Windows.UI.Color.FromArgb(255, 72, 152, 255) :
                    Windows.UI.Color.FromArgb(255, 55, 207, 165)) };
            Grid.SetColumn(marker, 1);
            Grid.SetColumn(text, 2);
            content.Children.Add(marker);
            content.Children.Add(text);
            var button = new Button { Content = content, Tag = item.Start, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Padding = new Thickness(0, 2, 0, 2), MinHeight = 24, BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(button, $"{title}, {clock}");
            button.Click += OnOpenCalendar;
            AgendaEntries.Children.Add(button);
        }
        if (last is null)
            AgendaEntries.Children.Add(new TextBlock { Text = Text(_appointments is null ? "Notch_CalendarUnavailable" : "Notch_CalendarEmpty"),
                TextWrapping = TextWrapping.Wrap, Foreground = muted, FontSize = 13, Margin = new Thickness(4, 6, 4, 0) });
    }
}
