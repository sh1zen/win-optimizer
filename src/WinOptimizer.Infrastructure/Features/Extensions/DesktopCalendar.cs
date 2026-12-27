using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;
using Windows.ApplicationModel.Appointments;
using Windows.System;
using WinOptimizer.Core.Features.Common.Interfaces;

namespace WinOptimizer.Infrastructure.Features.Extensions;

public sealed record DesktopAppointment(string Title, DateTimeOffset Start, DateTimeOffset End, bool AllDay,
    DateTimeOffset? Reminder);

public interface IDesktopCalendar
{
    Task<IReadOnlyList<DesktopAppointment>?> ReadAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token);
    Task<bool> OpenAsync(DateTimeOffset date);
}

/// <summary>Reads the Windows appointment store or the default calendar of a running classic Outlook instance.</summary>
public sealed class DesktopCalendar(ILogService log) : IDesktopCalendar
{
    public async Task<IReadOnlyList<DesktopAppointment>?> ReadAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IReadOnlyList<DesktopAppointment>? windows = null;
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly).AsTask(token);
            if (store is not null)
            {
                var options = new FindAppointmentsOptions { IncludeHidden = false, MaxCount = 1000 };
                foreach (var key in new[] { AppointmentProperties.Subject, AppointmentProperties.StartTime,
                    AppointmentProperties.Duration, AppointmentProperties.AllDay, AppointmentProperties.Reminder,
                    AppointmentProperties.IsCanceledMeeting })
                    options.FetchProperties.Add(key);
                var appointments = new List<DesktopAppointment>();
                // Resume at the last start time on a full page. Ignore overlaps from the previous page.
                for (var cursor = start; cursor < end;)
                {
                    token.ThrowIfCancellationRequested();
                    var items = await store.FindAppointmentsAsync(cursor, end - cursor, options).AsTask(token);
                    var next = items.Count == options.MaxCount ? items.Max(item => item.StartTime) : end;
                    if (next <= cursor) throw new InvalidDataException("Calendar page cannot advance.");
                    foreach (var item in items)
                    {
                        if (item.IsCanceledMeeting || (cursor != start && item.StartTime < cursor) || item.StartTime >= next) continue;
                        appointments.Add(new DesktopAppointment(item.Subject, item.StartTime.ToLocalTime(),
                            (item.StartTime + item.Duration).ToLocalTime(), item.AllDay,
                            item.Reminder is { } lead ? (item.StartTime - lead).ToLocalTime() : null));
                    }
                    cursor = next;
                }
                windows = appointments;
                if (windows.Count > 0) return windows;
            }
        }
        catch (Exception ex) when (Unavailable(ex))
        { log.LogDebug($"Windows calendar unavailable ({ex.HResult:X8})."); }

        try { return await Task.Run(() => ReadOutlook(start, end, token), token) ?? windows; }
        catch (Exception ex) when (Unavailable(ex) || ex is RuntimeBinderException or InvalidCastException)
        {
            log.LogDebug($"Outlook calendar unavailable ({ex.HResult:X8}).");
            return windows;
        }
    }

    public async Task<bool> OpenAsync(DateTimeOffset date)
    {
        try
        {
            await AppointmentManager.ShowTimeFrameAsync(date, TimeSpan.FromDays(1));
            return true;
        }
        catch (Exception ex) when (Unavailable(ex))
        { log.LogDebug($"Windows calendar view unavailable ({ex.HResult:X8})."); }
        try { return await Launcher.LaunchUriAsync(new Uri("outlookcal:")); }
        catch (Exception ex) when (Unavailable(ex))
        {
            log.LogDebug($"Calendar launch unavailable ({ex.HResult:X8}).");
            return false;
        }
    }

    private static bool Unavailable(Exception ex) => ex is COMException or InvalidDataException or InvalidOperationException or
        UnauthorizedAccessException or NotSupportedException or ArgumentException or IOException or
        System.Security.SecurityException or TypeLoadException or NotImplementedException ||
        ex.HResult == unchecked((int)0x80004005); // E_FAIL from a missing calendar handler.

    // GetActiveObject never starts Outlook or prompts the user to select a mail profile.
    private static List<DesktopAppointment>? ReadOutlook(DateTimeOffset start, DateTimeOffset end, CancellationToken token)
    {
        var type = Type.GetTypeFromProgID("Outlook.Application");
        if (type is null) return null;
        var id = type.GUID;
        if (GetActiveObject(ref id, 0, out var app) < 0 || app is null) return null;
        object? session = null, folder = null, items = null, matches = null, item = null;
        try
        {
            session = ((dynamic)app).Session;
            folder = ((dynamic)session).GetDefaultFolder(9); // olFolderCalendar
            items = ((dynamic)folder).Items;
            ((dynamic)items).Sort("[Start]");
            ((dynamic)items).IncludeRecurrences = true;
            var culture = CultureInfo.CurrentCulture;
            var from = start.LocalDateTime.ToString("g", culture);
            var to = end.LocalDateTime.ToString("g", culture);
            matches = ((dynamic)items).Restrict($"[Start] < '{to}' AND [End] > '{from}'");
            var result = new List<DesktopAppointment>();
            item = ((dynamic)matches).GetFirst();
            while (item is not null)
            {
                token.ThrowIfCancellationRequested();
                dynamic entry = item;
                DateTimeOffset begins = (DateTime)entry.Start;
                DateTimeOffset ends = (DateTime)entry.End;
                if (begins >= end) break;
                if (ends > start && ((int)entry.MeetingStatus & 4) == 0)
                {
                    DateTimeOffset? reminder = (bool)entry.ReminderSet
                        ? begins.AddMinutes(-(int)entry.ReminderMinutesBeforeStart) : null;
                    result.Add(new DesktopAppointment((string?)entry.Subject ?? "", begins, ends, (bool)entry.AllDayEvent, reminder));
                }
                Release(item);
                item = null;
                item = ((dynamic)matches).GetNext();
            }
            return result;
        }
        finally
        {
            Release(item);
            Release(matches);
            Release(items);
            Release(folder);
            Release(session);
            Release(app);
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int GetActiveObject(ref Guid id, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
}
