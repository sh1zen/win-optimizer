using FluentIcons.Common;
using FluentIcons.WinUI;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Moq;
using Windows.Graphics;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Common.Helpers;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Management;
using WinOptimizer.UI.Features.Management.ViewModels;
using WinOptimizer.UI.Tests.Helpers;
using WinOptimizer.UI.Tests.ViewModels;
using Xunit;
using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace WinOptimizer.AutorunsTests;

/// <summary>Runs real startup UI with fake operating-system boundaries and synthetic registrations.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Pass a preview directory.");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        WinUIApplication.Start(initialization =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new AutorunsTestApplication(Path.GetFullPath(args[0]));
        });
    }
}

public sealed partial class AutorunsTestApplication(string outputDirectory) : WinUIApplication
{
    private Window? _window;
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Directory.CreateDirectory(outputDirectory); InitializeComponent();
        UnhandledException += (_, error) => Finish(error.Exception.ToString());
        var shell = new Grid { Padding = new Thickness(24, 0, 24, 0) }; _window = new Window { Content = shell };
        var deadline = _window.DispatcherQueue.CreateTimer(); deadline.Interval = TimeSpan.FromSeconds(60);
        deadline.Tick += (_, _) => Finish("Autoruns presentation timed out."); deadline.Start();
        shell.Loaded += async (_, _) =>
        {
            try { await ContractsAsync(); await RenderAsync(shell); Finish(); }
            catch (Exception ex) { Finish(ex.ToString()); }
        };
        _window.Activate();
    }

    /// <summary>Runs the production view-model cases in the real WinUI runtime.</summary>
    private static async Task ContractsAsync()
    {
        var passed = 0;
        foreach (var method in typeof(AutorunsViewModelTests).GetMethods().Where(method => method.IsDefined(typeof(FactAttribute))))
        {
            var data = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(attribute => attribute.GetData(method)).ToArray();
            foreach (var row in data.Length == 0 ? new[] { Array.Empty<object>() } : data)
            {
                using var tests = new AutorunsViewModelTests();
                try { if (method.Invoke(tests, row) is Task task) await task; passed++; }
                catch (TargetInvocationException ex) { throw new InvalidOperationException(method.Name, ex.InnerException); }
            }
        }
        Console.WriteLine($"PASS: {passed} production autorun view-model cases.");
    }

    /// <summary>Checks real translated controls, normal/advanced views, filters and adaptive selection details.</summary>
    private async Task RenderAsync(Grid shell)
    {
        foreach (var language in new[] { "en", "it" })
        {
            using var json = Assembly.GetExecutingAssembly().GetManifestResourceStream(language + ".json")!;
            var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
            var localization = new Mock<ILocalizationService>();
            localization.Setup(source => source.GetString(It.IsAny<string>())).Returns((string key) => strings[key]);
            var service = new Mock<IAutorunService>(MockBehavior.Strict);
            var entries = StartupEntries.ToArray();
            service.Setup(source => source.ReadAsync(It.IsAny<AutorunView>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((AutorunView view, bool _, CancellationToken _) => new AutorunInventory(view, new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
                    view == AutorunView.Startup ? entries : entries.Concat(AdvancedEntries).ToArray(), [], "Synthetic accounts and loading points only"));
            service.Setup(source => source.SetEnabledAsync(It.IsAny<string>(), It.IsAny<bool>(), CancellationToken.None))
                .Callback((string id, bool enabled, CancellationToken _) => entries = entries.Select(entry => entry.Id == id ? entry with { Enabled = enabled } : entry).ToArray())
                .Returns(Task.CompletedTask);
            service.Setup(source => source.DeleteAsync(It.IsAny<string>(), CancellationToken.None))
                .Callback((string id, CancellationToken _) => entries = entries.Where(entry => entry.Id != id).ToArray())
                .Returns(Task.CompletedTask);
            service.Setup(source => source.OpenStartupSettingsAsync()).Returns(Task.CompletedTask);
            var confirmed = false;
            var dialogs = new Mock<IDialogService>();
            dialogs.Setup(source => source.ShowConfirmationAsync(It.IsAny<ConfirmationRequest>()))
                .ReturnsAsync(() => new ConfirmationResponse { Confirmed = confirmed });
            using var vm = new AutorunsViewModel(service.Object, dialogs.Object, localization.Object,
                Mock.Of<IApplicationModeService>(), new ExtensionTestDispatcher(), Mock.Of<ITaskProgressService>());
            var icons = new Mock<IProgramIconSource>();
            var desktopIcon = new WriteableBitmap(1, 1);
            var packageIcon = new WriteableBitmap(1, 1);
            icons.Setup(source => source.LoadAsync(entries[0].ImagePath)).ReturnsAsync(desktopIcon);
            icons.Setup(source => source.LoadPackageAsync(entries[2].PackageFullName!)).ReturnsAsync(packageIcon);
            var page = new AutorunsPage(vm, icons.Object); var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            page.Loaded += (_, _) => loaded.TrySetResult();
            shell.Children.Clear(); shell.Children.Add(page); await loaded.Task; await vm.LoadAsync();
            service.Verify(source => source.ReadAsync(AutorunView.Startup, false, CancellationToken.None), Times.Once);
            var actionsButton = Assert.IsType<Button>(page.FindName("ActionsButton"));
            var actionsMenu = Assert.IsType<MenuFlyout>(actionsButton.Flyout);
            Assert.Collection(actionsMenu.Items, item =>
            {
                var settings = Assert.IsType<MenuFlyoutItem>(item);
                Assert.Equal(vm.WindowsSettingsLabel, settings.Text);
                Assert.Same(vm.OpenWindowsSettingsCommand, settings.Command);
            }, item =>
            {
                var clear = Assert.IsType<MenuFlyoutItem>(item);
                Assert.Equal(vm.ClearFiltersLabel, clear.Text);
                Assert.Same(vm.ClearFiltersCommand, clear.Command);
            });
            var checkMenuOpening = true;
            foreach (var advanced in new[] { false, true })
            {
                ((ToggleSwitch)page.FindName("AdvancedToggle")).IsOn = advanced;
                if (advanced)
                {
                    Assert.True(vm.Advanced); Assert.Empty(vm.Rows); Assert.False(vm.RefreshCommand.CanExecute(null));
                    ((CheckBox)page.FindName("LicenseConsent")).IsChecked = true;
                    await vm.RefreshCommand.ExecutionTask!;
                }
                vm.SelectedRow = vm.Rows.First();
                Assert.Equal(!advanced, vm.CanDisable);
                var startupToggle = (ToggleSwitch)page.FindName("StartupToggle");
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                foreach (var width in new[] { 760, 1100, 1500 })
                {
                    shell.RequestedTheme = theme; shell.Background = new SolidColorBrush(theme == ElementTheme.Light ? Colors.White : Colors.Black);
                    _window!.AppWindow.ResizeClient(new SizeInt32(width, 1050)); await Task.Delay(120); shell.UpdateLayout();
                    if (checkMenuOpening)
                    {
                        var menuOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        actionsMenu.Opened += (_, _) => menuOpened.TrySetResult();
                        actionsMenu.ShowAt(actionsButton);
                        await menuOpened.Task.WaitAsync(TimeSpan.FromSeconds(3));
                        Assert.True(PopupHandler.GetIsOpen(actionsButton));
                        actionsMenu.Hide();
                        checkMenuOpening = false;
                    }
                    var list = (ListView)page.FindName("EntriesList"); var details = (Border)page.FindName("DetailsPanel");
                    var grouped = (CollectionViewSource)page.FindName("GroupedEntries");
                    Assert.Equal(vm.Groups.Count, grouped.View.CollectionGroups.Count);
                    Assert.Equal(vm.Rows.Count, list.Items.Count);
                    Assert.Same(vm.SelectedRow, list.SelectedItem);
                    Assert.Equal(advanced ? 3 : 2, vm.Groups.Count);
                    Assert.True(list.ActualHeight >= 140, "The inventory must retain usable scrolling height.");
                    var selected = Assert.IsType<AutorunRow>(vm.SelectedRow);
                    Assert.True(selected.IsSelected);
                    Assert.Equal(selected.Entry.Enabled == true, startupToggle.IsOn);
                    Assert.Equal(!advanced, startupToggle.IsEnabled);
                    Assert.Equal(selected.Entry.Command, ((TextBlock)page.FindName("SelectedCommand")).Text);
                    var search = (TextBox)page.FindName("SearchBox");
                    var actions = (Button)page.FindName("ActionsButton");
                    var category = (ComboBox)page.FindName("CategoryFilter");
                    var state = (ComboBox)page.FindName("StateFilter");
                    var advancedToggle = (ToggleSwitch)page.FindName("AdvancedToggle");
                    var microsoft = (CheckBox)page.FindName("MicrosoftFilter");
                    foreach (var control in new FrameworkElement[] { list, details, (Button)page.FindName("ScanButton"), search, actions, category, state, advancedToggle }
                        .Concat(advanced ? new FrameworkElement[] { microsoft } : []))
                    {
                        var point = control.TransformToVisual(shell).TransformPoint(default);
                        Assert.True(control.ActualWidth > 0 && point.X >= 0 && point.X + control.ActualWidth <= shell.ActualWidth + 1, "A control exceeds the client width.");
                    }
                    var searchPosition = search.TransformToVisual(shell).TransformPoint(default);
                    var categoryPosition = category.TransformToVisual(shell).TransformPoint(default);
                    var statePosition = state.TransformToVisual(shell).TransformPoint(default);
                    var advancedPosition = advancedToggle.TransformToVisual(shell).TransformPoint(default);
                    Assert.True(search.ActualWidth >= 120, $"Search width was {search.ActualWidth} at client width {width}.");
                    Assert.True(categoryPosition.X + category.ActualWidth <= statePosition.X + 1);
                    Assert.InRange(Math.Abs(categoryPosition.Y - statePosition.Y), 0, 1);
                    if (width < 1050)
                    {
                        Assert.True(searchPosition.Y + search.ActualHeight <= categoryPosition.Y);
                        Assert.True(statePosition.Y + state.ActualHeight <= advancedPosition.Y);
                    }
                    else
                    {
                        Assert.True(searchPosition.X + search.ActualWidth <= categoryPosition.X);
                        Assert.True(statePosition.X + state.ActualWidth <= advancedPosition.X);
                        Assert.InRange(Math.Abs(searchPosition.Y - categoryPosition.Y), 0, 4);
                    }
                    if (advanced)
                        Assert.True(statePosition.Y + state.ActualHeight <= microsoft.TransformToVisual(shell).TransformPoint(default).Y);
                    Assert.Equal(width < 1050 ? 1 : 0, Grid.GetRow(details));
                    if (width >= 1050)
                    {
                        Assert.True(list.ActualHeight > 520, "A tall window should show more rows.");
                        AssertWideWorkspaceFillsPage(page);
                    }
                }
                var detailsIcon = Assert.IsType<Image>(page.FindName("DetailsAppIcon"));
                var deleteButton = Assert.IsType<Button>(page.FindName("DeleteEntryButton"));
                var windowsSettings = Assert.IsType<Button>(page.FindName("SelectedWindowsStartupSettings"));
                var readOnlyHint = Assert.IsType<TextBlock>(page.FindName("SelectedReadOnlyHint"));
                var launchInfo = Assert.IsType<StackPanel>(page.FindName("LaunchInfo"));
                var command = Assert.IsType<TextBlock>(page.FindName("SelectedCommand"));
                var executable = Assert.IsType<TextBlock>(page.FindName("SelectedExecutable"));
                var metadata = Assert.IsType<ItemsControl>(page.FindName("RegistrationFields"));
                var note = Assert.IsType<TextBlock>(page.FindName("SelectedRegistrationNote"));
                foreach (var (index, expected) in new (int, ImageSource?)[] { (0, desktopIcon), (1, null), (2, packageIcon), (3, null), (4, null) })
                {
                    var row = vm.Rows.Single(item => item.Entry.Id == entries[index].Id);
                    vm.SelectedRow = row;
                    var inventory = Assert.IsType<ListView>(page.FindName("EntriesList"));
                    inventory.ScrollIntoView(row);
                    await Task.Delay(120);
                    shell.UpdateLayout();
                    var container = Assert.IsType<ListViewItem>(inventory.ContainerFromItem(row));
                    var content = Assert.IsAssignableFrom<FrameworkElement>(container.ContentTemplateRoot);
                    Assert.Same(expected, Assert.IsType<Image>(content.FindName("EntryAppIcon")).Source);
                    Assert.Same(expected, detailsIcon.Source);
                    Assert.Equal(expected is null ? Visibility.Visible : Visibility.Collapsed,
                        Assert.IsType<Border>(content.FindName("EntryFallbackIcon")).Visibility);
                    Assert.Equal(expected is null ? Visibility.Visible : Visibility.Collapsed,
                        Assert.IsType<Border>(page.FindName("DetailsFallbackIcon")).Visibility);

                    Assert.Equal(Visibility.Visible, launchInfo.Visibility);
                    Assert.Equal(row.Entry.Command, command.Text);
                    Assert.True(command.IsTextSelectionEnabled);
                    Assert.Equal(index is 0 or 1 or 3 ? Visibility.Visible : Visibility.Collapsed, executable.Visibility);
                    Assert.Equal(row.Entry.ImagePath, executable.Text);
                    Assert.True(executable.IsTextSelectionEnabled);
                    Assert.True(metadata.ActualHeight > 0);
                    Assert.Collection(metadata.Items.Cast<AutorunDetailField>(),
                        field => Assert.Equal(row.Entry.Category, field.Value),
                        field => Assert.Equal(row.Entry.Profile, field.Value),
                        field => Assert.Equal(row.Entry.Location, field.Value),
                        field => Assert.Equal(row.Entry.Publisher, field.Value));
                    Assert.Equal(row.Entry.Details, note.Text);
                    Assert.Equal(Visibility.Visible, note.Visibility);

                    var enabled = row.Entry.Enabled == true;
                    var enabledIcon = Assert.IsType<FluentIcon>(content.FindName("EnabledStateIcon"));
                    var neutralIcon = Assert.IsType<Border>(content.FindName("NeutralStateIcon"));
                    Assert.Equal(row.State, Assert.IsType<TextBlock>(content.FindName("EntryStateLabel")).Text);
                    Assert.Equal(enabled ? Visibility.Visible : Visibility.Collapsed, enabledIcon.Visibility);
                    Assert.Equal(Icon.CheckmarkCircle, enabledIcon.Icon);
                    Assert.Equal(IconVariant.Color, enabledIcon.IconVariant);
                    Assert.Equal(enabled ? Visibility.Collapsed : Visibility.Visible, neutralIcon.Visibility);
                    Assert.Equal(new Thickness(1), neutralIcon.BorderThickness);
                    if (!enabled)
                        Assert.Equal(row.Entry.Enabled == false ? "−" : "?", Assert.IsType<TextBlock>(neutralIcon.Child).Text);

                    var windowsManaged = !advanced && (index is 2 or 4);
                    Assert.Equal(windowsManaged ? Visibility.Visible : Visibility.Collapsed, windowsSettings.Visibility);
                    Assert.Equal(advanced ? Visibility.Visible : Visibility.Collapsed, readOnlyHint.Visibility);
                    Assert.Equal(!advanced && !windowsManaged ? Visibility.Visible : Visibility.Collapsed, startupToggle.Visibility);
                    Assert.Equal(!advanced && !windowsManaged ? Visibility.Visible : Visibility.Collapsed, deleteButton.Visibility);
                    if (windowsManaged && index == 4)
                    {
                        Assert.Equal(strings["Autoruns_Disabled"], ((TextBlock)page.FindName("SelectedState")).Text);
                        Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(windowsSettings).GetPattern(PatternInterface.Invoke)).Invoke();
                        await vm.OpenWindowsSettingsCommand.ExecutionTask!;
                        service.Verify(source => source.OpenStartupSettingsAsync(), Times.Once);
                        service.Verify(source => source.SetEnabledAsync(row.Entry.Id, It.IsAny<bool>(), CancellationToken.None), Times.Never);
                    }
                }
                if (advanced)
                {
                    var signedEntry = AdvancedEntries[1];
                    vm.SelectedRow = vm.Rows.Single(row => row.Entry.Id == signedEntry.Id);
                    Assert.Contains(metadata.Items.Cast<AutorunDetailField>(), field =>
                        field.Label == strings["Autoruns_Signer"] && field.Value == signedEntry.Signer);
                }
                var categoryChoices = (ComboBox)page.FindName("CategoryFilter");
                var stateChoices = (ComboBox)page.FindName("StateFilter");
                Assert.Equal(strings["Autoruns_All"], categoryChoices.Items[0]);
                categoryChoices.SelectedIndex = 1;
                Assert.Equal(categoryChoices.Items[1], vm.SelectedCategory);
                stateChoices.SelectedIndex = 1;
                Assert.Equal(1, vm.StateFilter);
                categoryChoices.SelectedIndex = 0;
                Assert.Null(vm.SelectedCategory);
                Assert.Equal(1, stateChoices.SelectedIndex);
                vm.ClearFiltersCommand.Execute(null);
                _window!.AppWindow.ResizeClient(new SizeInt32(1100, 700)); await Task.Delay(120); shell.UpdateLayout();
                AssertWideWorkspaceFillsPage(page);
                Assert.True(((ListView)page.FindName("EntriesList")).ActualHeight >= 140);
                _window!.AppWindow.ResizeClient(new SizeInt32(760, 600)); await Task.Delay(120); shell.UpdateLayout();
                Assert.True(((ListView)page.FindName("EntriesList")).ActualHeight >= 140);
                var scroller = (ScrollViewer)page.FindName("PageScroll"); Assert.True(scroller.ScrollableHeight > 0);
                if (!advanced)
                {
                    var entry = entries[0];
                    vm.SelectedRow = vm.Rows.Single(row => row.Entry.Id == entry.Id);
                    startupToggle.IsOn = false;
                    await vm.DisableCommand.ExecutionTask!;
                    Assert.True(startupToggle.IsOn);
                    service.Verify(source => source.SetEnabledAsync(entry.Id, false, CancellationToken.None), Times.Never);
                    confirmed = true;
                    startupToggle.IsOn = false;
                    await vm.DisableCommand.ExecutionTask!;
                    service.Verify(source => source.SetEnabledAsync(entry.Id, false, CancellationToken.None), Times.Once);
                    Assert.Equal(entry.Id, vm.SelectedRow?.Entry.Id);
                    Assert.False(startupToggle.IsOn);
                    Assert.Equal(strings["Autoruns_Disabled"], ((TextBlock)page.FindName("SelectedState")).Text);
                    Assert.True(startupToggle.IsEnabled);
                    Assert.Equal(Visibility.Visible, startupToggle.Visibility);
                    startupToggle.IsOn = true;
                    await vm.EnableCommand.ExecutionTask!;
                    service.Verify(source => source.SetEnabledAsync(entry.Id, true, CancellationToken.None), Times.Once);
                    Assert.True(startupToggle.IsOn);
                    Assert.Equal(strings["Autoruns_Enabled"], ((TextBlock)page.FindName("SelectedState")).Text);
                }
            }
            vm.SearchText = "not a registration"; Assert.Empty(vm.Rows); vm.ClearFiltersCommand.Execute(null); Assert.NotEmpty(vm.Rows);
            service.Verify(source => source.ReadAsync(AutorunView.Advanced, true, CancellationToken.None), Times.Once);
            ((ToggleSwitch)page.FindName("AdvancedToggle")).IsOn = false; await vm.RefreshCommand.ExecutionTask!;
            Assert.Equal(StartupEntries.Length, vm.Rows.Count); Assert.Null(vm.SelectedRow);
            ((ToggleSwitch)page.FindName("AdvancedToggle")).IsOn = true; await vm.RefreshCommand.ExecutionTask!;
            Assert.Equal(StartupEntries.Length + AdvancedEntries.Length, vm.Rows.Count);
            service.Verify(source => source.ReadAsync(AutorunView.Advanced, true, CancellationToken.None), Times.Exactly(2));

            vm.Advanced = false;
            await vm.RefreshCommand.ExecutionTask!;
            var task = StartupEntries[3];
            vm.SelectedRow = vm.Rows.Single(row => row.Entry.Id == task.Id);
            var deleteEntry = Assert.IsType<Button>(page.FindName("DeleteEntryButton"));
            Assert.Equal(Visibility.Visible, deleteEntry.Visibility);
            Assert.True(deleteEntry.IsEnabled);
            var invokeDelete = Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(deleteEntry).GetPattern(PatternInterface.Invoke));
            confirmed = false;
            invokeDelete.Invoke();
            await vm.DeleteCommand.ExecutionTask!;
            service.Verify(source => source.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Equal(task.Id, vm.SelectedRow?.Entry.Id);

            confirmed = true;
            invokeDelete.Invoke();
            await vm.DeleteCommand.ExecutionTask!;
            dialogs.Verify(source => source.ShowConfirmationAsync(It.Is<ConfirmationRequest>(request =>
                request.Message == strings["Autoruns_DeleteConfirm"] && request.Items != null &&
                request.Items.Contains(task.Name) && request.Items.Contains(task.Location))), Times.Exactly(2));
            service.Verify(source => source.DeleteAsync(task.Id, CancellationToken.None), Times.Once);
            Assert.DoesNotContain(vm.Rows, row => row.Entry.Id == task.Id);
            Assert.Equal(StartupEntries.Length - 1, vm.Rows.Count);
            Assert.Null(vm.SelectedRow);
            Assert.Equal(strings["Autoruns_Deleted"], vm.Status);
            shell.Children.Clear();
        }
        Console.WriteLine("PASS: native normal/advanced pages, EN/IT, light/dark, three widths, search/filter toolbar, automatic mode/consent loading and details. No native scan, download or startup change.");
    }

    private static void AssertWideWorkspaceFillsPage(AutorunsPage page)
    {
        var root = Assert.IsType<Grid>(page.FindName("PageRoot"));
        var scroller = Assert.IsType<ScrollViewer>(page.FindName("PageScroll"));
        var expectedBottom = scroller.ActualHeight - root.Padding.Bottom;
        foreach (var name in new[] { "EntriesPanel", "DetailsPanel" })
        {
            var panel = Assert.IsType<Border>(page.FindName(name));
            var top = panel.TransformToVisual(scroller).TransformPoint(default).Y;
            Assert.InRange(Math.Abs(expectedBottom - top - panel.ActualHeight), 0, 1);
        }
        Assert.InRange(scroller.ScrollableHeight, 0, 1);
    }

    private static readonly AutorunEntry[] StartupEntries =
    [
        new("run:example", "Example sync", "Logon", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"C:\Program Files\Example\Sync.exe --background", @"C:\Program Files\Example\Sync.exe", "Example Software", "", "Current user", true, true, "Original registry type: REG_EXPAND_SZ") { CanDelete = true },
        new("file:example", "Example audio.lnk", "Startup folders", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup", @"C:\Program Files\Example Audio\Audio.exe", "Audio.exe", "Example Audio", "", "All users", false, true, "Startup file preserved for re-enabling.") { CanDelete = true },
        new("app:example", "Example packaged app", "Windows apps", "Example.Package_1234", "PackagedApp.exe", "PackagedApp.exe", "Example Software", "", "Current user", null, false, "Manage this packaged startup task in Windows.")
            { PackageFullName = "Example.Package_1.0.0.0_x64__example", ManagedInWindowsStartupSettings = true },
        new("task:example", "Example updater", "Scheduled tasks", @"\Example\Updater", "Updater.exe --scheduled", "Updater.exe", "Example Software", "", "Current user", true, true, "Boot/logon task. Changing its state affects all triggers.") { CanDelete = true },
        new("file:windows-managed", "Example Windows-managed app", "Startup folders", @"C:\Fixture\Startup", "WindowsManaged.exe", "", "Example Software", "", "Current user", false, false, "Windows controls this startup state.")
            { ManagedInWindowsStartupSettings = true }
    ];
    private static readonly AutorunEntry[] AdvancedEntries =
    [
        new("explorer:example", "Example context menu", "Explorer", @"HKLM\Software\Classes\*\shellex\ContextMenuHandlers", "Context.dll", "Context.dll", "Example Software", "(Verified) Example Software", "System", true, false, "Explorer extension"),
        new("service:example", "Example service", "Services", @"HKLM\SYSTEM\CurrentControlSet\Services\Example", "Service.exe", "Service.exe", "Example Software", "(Verified) Example Software", "System", true, false, "Automatic service"),
        new("driver:example", "Example driver", "Drivers", @"HKLM\SYSTEM\CurrentControlSet\Services\ExampleDriver", "Driver.sys", "Driver.sys", "Microsoft Corporation", "(Verified) Microsoft Windows", "System", true, false, "Kernel driver; inspect only")
    ];

    private void Finish(string? error = null)
    {
        File.WriteAllText(Path.Combine(outputDirectory, "result.log"), error ?? "All autorun checks passed.");
        if (error != null) Console.Error.WriteLine(error);
        Environment.Exit(error == null ? 0 : 1);
    }
}
