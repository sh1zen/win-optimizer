using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Moq;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Infrastructure.Features.Extensions;
using WinOptimizer.UI.Features.Extensions.Notch;

namespace WinOptimizer.PopupTests;

public sealed partial class PreviewApplication
{
    private async Task CheckNotchScreenTimeAsync()
    {
        var log = Mock.Of<ILogService>();
        var strings = ExtensionLocalization();
        var preferences = new Mock<IUserPreferencesService>();
        preferences.Setup(item => item.ReadSnapshotAsync()).ReturnsAsync(new UserPreferencesSnapshot(new Dictionary<string, object>
        {
            [NotchExtension.PreferenceKey] = true,
            [NotchExtension.ModulesPreferenceKey] = (int)NotchModule.ScreenTime
        }, log));
        var source = new Mock<IDesktopScreenTime>();
        int limit = 360;
        source.Setup(s => s.SampleAsync(It.IsAny<int?>())).ReturnsAsync((int? value) =>
        {
            limit = value ?? limit;
            return new ScreenTimeReport(new(2026, 1, 5), limit,
                [new("Editor", 7200, null), new("Browser", 3600, null)], [0, 0, 0, 0, 0, 900, 10800]);
        });
        NotchWindow? window = null;
        using var notch = new NotchExtension(preferences.Object, strings, log, Mock.Of<INotchStartupService>(),
            owner => window = new NotchWindow(owner, strings, log, Mock.Of<IDesktopMediaSession>(), screenTime: source.Object));
        await notch.LoadAsync();
        var root = (Grid)window!.Content;
        await LoadedAsync(root);
        var panel = (NotchScreenTime)root.FindName("ScreenTimePanel");
        T Find<T>(string name) where T : FrameworkElement => (T)panel.FindName(name);
        static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Invoke((Button)root.FindName("Grip"));
        var rows = Find<ItemsControl>("Rows");
        await WaitForNotchAsync(() => panel.Visibility == Visibility.Visible && rows.Items.Count == 2 && panel.ActualWidth > 0);
        Require(AutomationProperties.GetName((RadioButton)root.FindName("ScreenTimeTab")) == "Screen time" &&
            Find<TextBlock>("Total").Text == "3 h 0 min" && Find<TextBlock>("Remaining").Text == "3:00 left" &&
            Find<ProgressRing>("UsageRing").Value == 50 && rows.Items[0] is ScreenTimeRow { Name: "Editor", Percent: > 66 and < 67 },
            "Screen time did not show the current total, limit and app share.");
        Invoke(Find<Button>("EditLimit"));
        Find<NumberBox>("Minutes").Value = 240;
        Invoke(Find<Button>("SaveLimit"));
        await WaitForNotchAsync(() => limit == 240 && Find<TextBlock>("Remaining").Text == "1:00 left");
        var week = Find<ToggleButton>("WeekTab");
        ((IToggleProvider)new ToggleButtonAutomationPeer(week).GetPattern(PatternInterface.Toggle)).Toggle();
        await WaitForNotchAsync(() => rows.Items.Count == 7);
        Require(rows.Items[0] is ScreenTimeRow { Name: "Today", Time: "3:00", Percent: 75 } &&
            rows.Items[1] is ScreenTimeRow { Time: "0:15" }, "Week should start with today and include the previous six days.");
        panel.SetOverviewLayout(true);
        Require(Find<Grid>("Details").Visibility == Visibility.Collapsed &&
            Find<TextBlock>("Total").Text == "3 h 0 min", "Overview should keep the daily total in the compact summary.");
        panel.SetOverviewLayout(false);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(s => s.StopAsync()).Returns(saved.Task);
        window.ApplyModules(NotchModule.Clock);
        var stopped = ((INotchWindow)window).StopReadingsAsync();
        Require(!stopped.IsCompleted, "Window shutdown must await the pending screen time save.");
        saved.SetResult();
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
        source.Verify(s => s.StopAsync(), Times.Once);
        Console.WriteLine("PASS: Notch Screen time totals, app shares, limit edits, week and opt-out.");
    }
}
