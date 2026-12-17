using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Moq;
using Windows.Graphics;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.SystemInformation.Interfaces;
using WinOptimizer.Core.Features.SystemInformation.Models;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Management;
using WinOptimizer.UI.Features.Management.ViewModels;
using WinOptimizer.UI.Tests.Helpers;
using WinOptimizer.UI.Tests.ViewModels;
using Xunit;
using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace WinOptimizer.ProcessMonitorTests;

/// <summary>Runs live read-only sampling and synthetic inspection, file and network cases.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var cycles = 6;
        if (args.Length is < 1 or > 2 || args.Length == 2 && (!int.TryParse(args[1], out cycles) || cycles is < 1 or > 100))
            throw new ArgumentException("Pass an output directory and optionally 1 to 100 cycles.");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        WinUIApplication.Start(initialization =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new ProcessMonitorTestApplication(Path.GetFullPath(args[0]), cycles);
        });
    }
}

public sealed partial class ProcessMonitorTestApplication(string outputDirectory, int cycles) : WinUIApplication
{
    private Window? _window;
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Directory.CreateDirectory(outputDirectory); InitializeComponent();
        UnhandledException += (_, error) => Finish(error.Exception.ToString());
        var shell = new Grid { Padding = new Thickness(24, 0, 24, 0) }; _window = new Window { Content = shell };
        var deadline = _window.DispatcherQueue.CreateTimer(); deadline.Interval = TimeSpan.FromSeconds(90 + Math.Max(0, cycles - 6) * 4);
        deadline.Tick += (_, _) => Finish("Process monitor presentation timed out."); deadline.Start();
        shell.Loaded += async (_, _) =>
        {
            try { await ContractsAsync(); await TaskManagerAsync(shell); await RenderAsync(shell); Finish(); }
            catch (Exception ex) { Finish(ex.ToString()); }
        };
        _window.Activate();
    }

    private static async Task ContractsAsync()
    {
        var passed = 0;
        foreach (var method in typeof(ProcessMonitorViewModelTests).GetMethods().Where(method => method.IsDefined(typeof(FactAttribute))))
        {
            var data = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(attribute => attribute.GetData(method)).ToArray();
            foreach (var row in data.Length == 0 ? new[] { Array.Empty<object>() } : data)
            {
                var tests = new ProcessMonitorViewModelTests();
                try { if (method.Invoke(tests, row) is Task task) await task; passed++; }
                catch (TargetInvocationException ex) { throw new InvalidOperationException(method.Name, ex.InnerException); }
            }
        }
        Console.WriteLine($"PASS: {passed} production process-monitor view-model cases.");
    }

    private async Task TaskManagerAsync(Grid shell)
    {
        const string path = @"C:\Example\Report.txt";
        const string folder = @"C:\Example\Données";
        const int extendedStyle = -20;
        const int acceptFiles = 0x10;
        var identity = new ProcessIdentity(42, 1000);
        var scanCount = 0;
        var samples = 0;
        bool failNextRead = true;
        var ended = false;
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("it.json")!;
        var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(resource)!;
        var localization = new Mock<ILocalizationService>();
        localization.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => strings[key]);
        localization.Setup(service => service.GetString(It.IsAny<string>(), It.IsAny<object[]>()))
            .Returns((string key, object[] arguments) => string.Format(strings[key], arguments));
        var picker = new Mock<IFilePickerService>(MockBehavior.Strict);
        picker.Setup(service => service.PickFile(It.IsAny<string[]>(), It.IsAny<string>())).Returns(path);
        var files = new Mock<IFileUsageService>(MockBehavior.Strict);
        files.Setup(service => service.FindAsync(path, It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            scanCount++;
            return new FileUsageSnapshot(DateTimeOffset.Now,
                ended ? [] : [new(42, "Example editor", identity, 2, [path])], 1234, 1, 0);
        });
        string[] matches = [folder + @"\Archive\Report.txt", folder + @"\Notes.txt"];
        files.Setup(service => service.FindAsync(folder, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileUsageSnapshot(DateTimeOffset.Now,
                [new(43, "Example viewer", null, 3, matches)], 1234, 1, 0));
        files.Setup(service => service.EndTaskAsync(identity, It.IsAny<CancellationToken>()))
            .Callback(() => ended = true).Returns(Task.CompletedTask);
        var dialogs = new Mock<IDialogService>(MockBehavior.Strict);
        dialogs.SetupSequence(service => service.ShowConfirmationAsync(It.Is<ConfirmationRequest>(request =>
            request.Message.Contains("Example editor") && request.Message.Contains("42"))))
            .ReturnsAsync(new ConfirmationResponse { Confirmed = false })
            .ReturnsAsync(new ConfirmationResponse { Confirmed = true });
        var monitor = new Mock<ISystemMonitorService>(MockBehavior.Strict);
        monitor.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            if (failNextRead)
            {
                failNextRead = false;
                throw new InvalidOperationException("Temporary sensor failure");
            }
            return new SystemMonitorSnapshot(DateTimeOffset.Now, 37 + ++samples, 4096, 1024, 1024, 2048, [], [], [])
            {
                HardwareMetrics = [new(SystemMonitorMetricKind.StorageThroughput, "Example SSD", 4096),
                    new(SystemMonitorMetricKind.GpuUsage, "Example GPU", 23)]
            };
        });
        monitor.Setup(service => service.StopAsync()).Returns(Task.CompletedTask);
        var processes = new Mock<IProcessMonitorService>();
        processes.Setup(service => service.SampleAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessSnapshot(DateTimeOffset.UnixEpoch, Enumerable.Range(1, 100)
                .Select(index => Metric(new(index, index), 0, $"Process {index}", 1, 64, "")).ToArray()));
        using var vm = new ProcessMonitorViewModel(processes.Object, localization.Object, Mock.Of<IApplicationModeService>(),
            new ExtensionTestDispatcher(), Mock.Of<ITaskProgressService>(), Mock.Of<IProgramIconSource>());
        var inventory = new Mock<ISystemInformationService>();
        inventory.Setup(service => service.ReadSectionsAsync(It.IsAny<IReadOnlyCollection<SystemInformationCategory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new(SystemInformationCategory.Processors, [new("Example CPU",
                [new("SystemInfo_Field_Cores", new SystemInformationNumber(8, SystemInformationUnit.Count))])], null)]);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        WinOptimizer.Infrastructure.Extensions.DI.InfrastructureServicesExtensions.AddInfrastructureServices(services);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var dispatcher = new WinOptimizer.UI.Features.Common.Services.DispatcherService();
        dispatcher.Initialize(_window!.DispatcherQueue);
        var artwork = new WinOptimizer.UI.Features.Customize.Services.ProgramIconSource(
            new WinOptimizer.Infrastructure.Features.SoftwareApps.Services.DesktopAppIconSource(Mock.Of<IInteractiveUserService>()), dispatcher, Mock.Of<ILogService>());
        using var liveVm = new ProcessMonitorViewModel((IProcessMonitorService)provider.GetService(typeof(IProcessMonitorService))!, localization.Object,
            Mock.Of<IApplicationModeService>(), dispatcher, Mock.Of<ITaskProgressService>(), artwork);
        _window.AppWindow.ResizeClient(new SizeInt32(1650, 900));
        var visits = new List<WeakReference<ProcessMonitorView>>();
        var livePage = new TaskManagerPage(localization.Object, picker.Object, files.Object, dialogs.Object,
            (ISystemInformationService)provider.GetService(typeof(ISystemInformationService))!, WinOptimizer.Infrastructure.Features.Extensions.WindowsSystemMonitorService.CreatePerformanceMonitor,
            performance =>
            {
                var view = new ProcessMonitorView(liveVm, performance);
                visits.Add(new(view));
                return view;
            });
        var dashboard = WinOptimizer.Infrastructure.Features.Extensions.WindowsSystemMonitorService.CreateDashboardMonitor();
        await dashboard.ReadAsync(default);
        var stop = dashboard.StopAsync();
        shell.Children.Add(livePage);
        var liveTabs = (Pivot)livePage.FindName("Sections");
        using var host = System.Diagnostics.Process.GetCurrentProcess();
        for (var pass = 0; pass < cycles; pass++)
        {
            liveTabs.SelectedIndex = 0;
            await Task.Delay(1350);
            Assert.NotEmpty(liveVm.Rows);
            liveTabs.SelectedIndex = 1;
            await Task.Delay(700);
            // Moq records each label lookup. Exclude the test's call history from retained memory.
            localization.Invocations.Clear();
            GC.Collect();
            await Task.Delay(300);
            Assert.Null(((PivotItem)liveTabs.Items[0]).Content);
            host.Refresh();
            var retained = visits.Count(visit => visit.TryGetTarget(out _));
            Console.WriteLine($"Cycle {pass + 1}: views={retained} private={host.PrivateMemorySize64} managed={GC.GetTotalMemory(false)} handles={host.HandleCount} cpu={host.TotalProcessorTime.TotalSeconds}");
        }
        await stop;
        shell.Children.Clear();
        var page = new TaskManagerPage(localization.Object, picker.Object, files.Object, dialogs.Object,
            inventory.Object, () => monitor.Object, performance => new ProcessMonitorView(vm, performance));
        _window!.AppWindow.ResizeClient(new SizeInt32(950, 780));
        var loaded = new TaskCompletionSource();
        page.Loaded += (_, _) => loaded.TrySetResult();
        shell.Children.Add(page);
        await loaded.Task;
        var sections = (Pivot)page.FindName("Sections");
        var overview = Assert.IsType<PivotItem>(sections.SelectedItem);
        var combined = Assert.IsType<ProcessMonitorView>(overview.Content);
        var charts = Assert.IsType<ItemsControl>(combined.FindName("PerformanceStrip"));
        Assert.Equal("Temporary sensor failure", combined.Performance.SamplingError);
        await WaitUntilAsync(() => charts.ActualHeight > 0 && combined.Performance.Metrics[0].Readings[0].History.Count >= 2);
        Assert.Empty(combined.Performance.SamplingError);
        Assert.Equal(5, charts.Items.Count);
        Assert.Equal(75, combined.Performance.Metrics[1].Readings[0].History.Last());
        Assert.Equal(4096, combined.Performance.Metrics[2].Readings[0].History.Last());
        Assert.Equal(2048, combined.Performance.Metrics[3].Readings[1].History.Last());
        Assert.Equal(23, combined.Performance.Metrics[4].Readings[0].History.Last());
        Assert.Equal("Example CPU", Assert.Single(combined.Performance.Devices).Name);
        Assert.True(((ListView)combined.FindName("ProcessesList")).ActualHeight > 0);
        processes.Verify(service => service.SampleAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        Assert.Equal(100, vm.Rows.Count);
        object? outgoingContent = null;
        sections.PivotItemUnloading += (_, args) =>
        {
            if (args.Item == overview) outgoingContent = overview.Content;
        };
        sections.SelectedIndex = 1;
        await WaitUntilAsync(() => ((Button)page.FindName("ChooseFile")).ActualWidth > 0 && overview.Content is null);
        Assert.Same(combined, outgoingContent);
        Assert.Null(overview.Content);
        monitor.Verify(service => service.StopAsync(), Times.Once);
        Invoke((Button)page.FindName("ChooseFile"));

        var results = (ListView)page.FindName("FileResults");
        await WaitUntilAsync(() => results.ContainerFromIndex(0) is ListViewItem);
        Assert.Equal(string.Format(strings["TaskManager_Checked"], 1234L, 1, 0),
            ((TextBlock)page.FindName("ScanCoverage")).Text);
        var row = Assert.IsType<FileUsageRow>(Assert.Single(results.Items));
        Assert.Equal(path, row.Path);
        Assert.Equal("Report.txt", ((TextBlock)page.FindName("TargetName")).Text);
        var container = (ListViewItem)results.ContainerFromIndex(0);
        var root = (FrameworkElement)container.ContentTemplateRoot;
        Assert.Equal(Visibility.Collapsed, ((DropDownButton)root.FindName("MatchingPaths")).Visibility);
        var endTask = (Button)root.FindName("EndTask");
        Assert.Contains("Example editor", AutomationProperties.GetName(endTask));
        Invoke(endTask);
        await WaitUntilAsync(() => dialogs.Invocations.Count == 1);
        Assert.False(ended);
        Invoke(endTask);
        await WaitUntilAsync(() => scanCount == 2);
        Assert.True(ended);
        Assert.Empty(results.Items);

        _window.AppWindow.ResizeClient(new SizeInt32(520, 600));
        await WaitUntilAsync(() => shell.ActualWidth <= 520);
        var dropArea = Assert.IsType<Border>(page.FindName("DropArea"));
        var target = Assert.IsType<TextBlock>(page.FindName("TargetPath"));
        var window = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        Assert.Equal(acceptFiles, GetWindowLong(window, extendedStyle) & acceptFiles);
        SendShellDrop(window, DropPoint(-4, 16), folder, screenCoordinates: true);
        await Task.Yield();
        files.Verify(service => service.FindAsync(folder, It.IsAny<CancellationToken>()), Times.Never);
        SendShellDrop(window, DropPoint(dropArea.ActualWidth / 2, dropArea.ActualHeight / 2), folder, screenCoordinates: true);
        await WaitUntilAsync(() => target.Text == folder);
        files.Verify(service => service.FindAsync(folder, It.IsAny<CancellationToken>()), Times.Once);
        await WaitUntilAsync(() => results.ContainerFromIndex(0) is ListViewItem);
        Assert.Equal("Données", ((TextBlock)page.FindName("TargetName")).Text);
        var folderRoot = (FrameworkElement)((ListViewItem)results.ContainerFromIndex(0)).ContentTemplateRoot;
        var paths = (DropDownButton)folderRoot.FindName("MatchingPaths");
        Assert.Equal(Visibility.Visible, paths.Visibility);
        Assert.Equal(@"Archive\Report.txt (+1)", Assert.IsType<TextBlock>(paths.Content).Text);
        var folderAction = (Button)folderRoot.FindName("EndTask");
        Assert.False(folderAction.IsEnabled);
        Assert.True(paths.ActualWidth > 0 && paths.ActualWidth < folderRoot.ActualWidth);
        var flyout = Assert.IsType<Flyout>(paths.Flyout);
        flyout.ShowAt(paths);
        var pathList = Assert.IsType<ScrollViewer>(flyout.Content);
        await WaitUntilAsync(() => pathList.IsLoaded);
        Assert.Equal(string.Join(Environment.NewLine, matches), Assert.IsType<TextBlock>(pathList.Content).Text);
        flyout.Hide();

        sections.SelectedIndex = 0;
        Assert.Equal(0, GetWindowLong(window, extendedStyle) & acceptFiles);
        sections.SelectedIndex = 1;
        await WaitUntilAsync(() => (GetWindowLong(window, extendedStyle) & acceptFiles) != 0 && dropArea.IsLoaded);
        shell.UpdateLayout();
        SendShellDrop(window, DropPoint(dropArea.ActualWidth / 2, dropArea.ActualHeight / 2), path, screenCoordinates: false);
        await WaitUntilAsync(() => target.Text == path && scanCount == 3);
        shell.Children.Clear();
        Console.WriteLine("PASS: Task Manager counters, file picker, native file and folder drops, confirmed process action and refresh.");

        PointInt32 DropPoint(double x, double y) => dropArea.XamlRoot.CoordinateConverter.ConvertLocalToScreen(
            dropArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(x, y)));

        static void Invoke(Button button) =>
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    }

    private static void SendShellDrop(nint window, PointInt32 point, string path, bool screenCoordinates)
    {
        const uint dropFiles = 0x0233;
        const int headerSize = 20;
        if (!screenCoordinates) Assert.True(ScreenToClient(window, ref point));
        var fileNames = Encoding.Unicode.GetBytes(path + "\0\0");
        var drop = GlobalAlloc(0, (nuint)(headerSize + fileNames.Length));
        Assert.NotEqual(nint.Zero, drop);
        Marshal.WriteInt32(drop, 0, headerSize);
        Marshal.WriteInt32(drop, 4, point.X);
        Marshal.WriteInt32(drop, 8, point.Y);
        Marshal.WriteInt32(drop, 12, screenCoordinates ? 1 : 0);
        Marshal.WriteInt32(drop, 16, 1);
        Marshal.Copy(fileNames, 0, drop + headerSize, fileNames.Length);
        SendMessage(window, dropFiles, drop, 0);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref PointInt32 point);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    private static async Task WaitUntilAsync(Func<bool> ready)
    {
        for (var attempt = 0; attempt < 100 && !ready(); attempt++) await Task.Delay(30);
        Assert.True(ready());
    }

    private async Task RenderAsync(Grid shell)
    {
        var id = new ProcessIdentity(100, 1000);
        var renderer = new ProcessIdentity(110, 1100);
        var system = new ProcessIdentity(4, 0);
        const string browserPath = @"C:\Program Files\Example\Browser.exe";
        var shortWindowsWithoutScrolling = new List<string>();
        foreach (var language in new[] { "en", "it" })
        {
            using var json = Assembly.GetExecutingAssembly().GetManifestResourceStream(language + ".json")!;
            var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
            var localization = new Mock<ILocalizationService>();
            localization.Setup(source => source.GetString(It.IsAny<string>())).Returns((string key) => strings[key]);
            var service = new Mock<IProcessMonitorService>(MockBehavior.Strict); var running = false;
            var browserIcon = new WriteableBitmap(16, 16);
            var icons = new Mock<IProgramIconSource>();
            icons.Setup(source => source.LoadAsync(browserPath)).ReturnsAsync(browserIcon);
            var metrics = new[]
            {
                Metric(id, 0, "Example browser", 12.4, 512, browserPath), Metric(renderer, 100, "Example renderer", 3.2, 180, ""),
                Metric(new(120, 1200), 100, "Example networking", 1.1, 64), Metric(new(200, 2000), 0, "Example editor", 0.5, 240),
                Metric(system, 0, "System (restricted)", null, 24, "")
            };
            var ports = new ProcessPort[] { new("TCP4", "192.0.2.10", 55000, "198.51.100.20", 443, "Established"), new("TCP6", "2001:db8::1", 55001, "2001:db8::2", 443, "Established"), new("UDP4", "0.0.0.0", 5353, "", null, "Bound") };
            service.Setup(source => source.SampleAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new ProcessSnapshot(DateTimeOffset.Now, metrics));
            service.Setup(source => source.InspectAsync(It.IsAny<ProcessIdentity>(), It.IsAny<CancellationToken>())).ReturnsAsync((ProcessIdentity identity, CancellationToken _) =>
                new ProcessInspection(identity, DateTimeOffset.Now, "\"C:\\Program Files\\Example\\Browser.exe\" --profile=Example", "EXAMPLE\\User", "Example browser", "Example Software", ports, []));
            service.Setup(source => source.ReadPortsAsync(It.IsAny<ProcessIdentity>(), It.IsAny<CancellationToken>())).ReturnsAsync((ProcessIdentity identity, CancellationToken _) => new ProcessPortSnapshot(identity, DateTimeOffset.Now, ports, []));
            service.Setup(source => source.ReadOpenFilesAsync(It.IsAny<ProcessIdentity>(), It.IsAny<CancellationToken>())).ReturnsAsync((ProcessIdentity identity, CancellationToken _) =>
                new ProcessFileSnapshot(identity, DateTimeOffset.Now, [new("A0", "File", "C:\\Example profile\\Documents\\Example document.txt"), new("B4", "File", "C:\\Example profile\\Browser\\Cache\\cache-data.bin"), new("C8", "File", "C:\\Program Files\\Example\\Resources\\settings.json")], "Synthetic file references"));
            ProcessNetworkSnapshot Network(ProcessNetworkState state) => new(id, DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now, state,
                [new("TCP", "198.51.100.20", 1_048_576, 8_388_608, 1500, DateTimeOffset.Now), new("TCP6", "2001:db8::2", 65_536, 262_144, 90, DateTimeOffset.Now), new("UDP", "203.0.113.50", 4096, 8192, 20, DateTimeOffset.Now)], 0, 0, false, "");
            service.Setup(source => source.StartNetworkAsync(id, It.IsAny<CancellationToken>())).Callback(() => running = true).Returns(Task.CompletedTask);
            service.Setup(source => source.ReadNetworkAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => running ? Network(ProcessNetworkState.Running) : null);
            service.Setup(source => source.StopNetworkAsync()).ReturnsAsync(() => { var prior = running; running = false; return prior ? Network(ProcessNetworkState.Stopped) : null; });
            using var vm = new ProcessMonitorViewModel(service.Object, localization.Object, Mock.Of<IApplicationModeService>(),
                new ExtensionTestDispatcher(), Mock.Of<ITaskProgressService>(), icons.Object);
            var loaded = new TaskCompletionSource<ProcessMonitorView>();
            var inventory = new Mock<ISystemInformationService>();
            inventory.Setup(source => source.ReadSectionsAsync(It.IsAny<IReadOnlyCollection<SystemInformationCategory>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            var monitor = new Mock<ISystemMonitorService>();
            monitor.Setup(source => source.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
                new SystemMonitorSnapshot(DateTimeOffset.UnixEpoch, null, null, null, null, null, [], [], []));
            var taskManager = new TaskManagerPage(localization.Object, Mock.Of<IFilePickerService>(),
                Mock.Of<IFileUsageService>(), Mock.Of<IDialogService>(), inventory.Object, () => monitor.Object, performance =>
                {
                    var view = new ProcessMonitorView(vm, performance);
                    view.Loaded += (_, _) => loaded.TrySetResult(view);
                    return view;
                });
            var sections = Assert.IsType<Pivot>(taskManager.FindName("Sections"));
            var processTab = Assert.IsType<PivotItem>(taskManager.FindName("OverviewSection"));
            shell.Children.Clear();
            shell.Children.Add(taskManager);
            var page = await loaded.Task;
            Assert.Same(page, processTab.Content);
            var search = Assert.IsType<TextBox>(page.FindName("SearchBox"));
            var sort = Assert.IsType<ComboBox>(page.FindName("SortSelector"));
            var sampleCount = service.Invocations.Count(call => call.Method.Name == nameof(IProcessMonitorService.SampleAsync));
            Assert.Equal(metrics.Length, vm.Rows.Count);
            search.Text = "renderer";
            Assert.Equal(new[] { id, renderer }, vm.Rows.Select(row => row.Identity));
            sort.SelectedIndex = 4;
            Assert.Equal(renderer, Assert.Single(vm.Rows).Identity);
            search.Text = "";
            Assert.Equal(metrics.Select(metric => metric.Reading.Identity).OrderBy(identity => identity.Pid),
                vm.Rows.Select(row => row.Identity));
            sort.SelectedIndex = 0;
            service.Verify(source => source.SampleAsync(It.IsAny<CancellationToken>()), Times.Exactly(sampleCount));
            var refresh = Assert.IsType<Button>(page.FindName("RefreshDetailsButton"));
            var systemOverview = Assert.IsType<ScrollViewer>(page.FindName("SystemOverview"));
            Assert.Equal(Visibility.Visible, systemOverview.Visibility);
            Assert.Equal(Visibility.Collapsed, refresh.Visibility);
            await vm.SelectAsync(vm.Rows.First(row => row.Identity == id));
            Assert.Equal(Visibility.Collapsed, systemOverview.Visibility);
            Assert.Same(vm.RefreshDetailsCommand, refresh.Command);
            Assert.Equal(FluentIcons.Common.Icon.ArrowClockwise, Assert.IsType<FluentIcons.WinUI.FluentIcon>(refresh.Content).Icon);
            var refreshLabel = strings["ProcessMonitor_RefreshDetails"];
            Assert.Equal(refreshLabel, AutomationProperties.GetName(refresh));
            Assert.Equal(refreshLabel, ToolTipService.GetToolTip(refresh));
            Assert.True(refresh.IsEnabled);
            await vm.RefreshDetailsCommand.ExecuteAsync(null);
            service.Verify(source => source.InspectAsync(id, It.IsAny<CancellationToken>()), Times.Exactly(2));
            // Exercise the production header bindings and selector together, without resampling.
            foreach (var (name, mode) in new[] { ("Name", 3), ("Pid", 4), ("Cpu", 1), ("Memory", 2),
                         ("ReadBytes", 5), ("WrittenBytes", 6), ("NetworkBytes", 7) })
            {
                var header = (Button)page.FindName(name + "ColumnHeader");
                Assert.NotNull(header.Command); header.Command.Execute(header.CommandParameter);
                Assert.Equal(mode, vm.SortMode); Assert.Equal(mode, sort.SelectedIndex);
                var descending = vm.SortDescending; header.Command.Execute(header.CommandParameter);
                Assert.Equal(!descending, vm.SortDescending); Assert.Equal(id, vm.SelectedRow!.Identity);
            }
            vm.SortMode = 0;
            service.Verify(source => source.ReadOpenFilesAsync(It.IsAny<ProcessIdentity>(), It.IsAny<CancellationToken>()), Times.Never);
            var tabs = (Pivot)page.FindName("DetailsTabs");
            tabs.SelectedIndex = 2;
            await Task.Delay(650);
            service.Verify(source => source.ReadOpenFilesAsync(id, It.IsAny<CancellationToken>()), Times.Once);
            var fileReads = 1;
            Assert.False(running); await vm.StartNetworkCommand.ExecuteAsync(null);
            Assert.Equal(3, vm.Files.Count); Assert.Equal(3, vm.Hosts.Count);
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            foreach (var width in new[] { 760, 1100, 1500 })
            foreach (var tab in new[] { 0, 1, 2, 3 })
            {
                shell.RequestedTheme = theme; shell.Background = new SolidColorBrush(theme == ElementTheme.Light ? Colors.White : Colors.Black);
                _window!.AppWindow.ResizeClient(new SizeInt32(width, 1100)); tabs.SelectedIndex = tab;
                // Pivot uses compositor transitions; wait for the selected item's content before rendering.
                await Task.Delay(650); shell.UpdateLayout();
                if (tab == 2)
                    service.Verify(source => source.ReadOpenFilesAsync(id, It.IsAny<CancellationToken>()), Times.Exactly(++fileReads));
                var inspector = (Border)page.FindName("Inspector"); var list = (ListView)page.FindName("ProcessesList");
                var tableViewport = Assert.IsType<ScrollViewer>(page.FindName("ProcessList"));
                Assert.Equal(tableViewport.ActualWidth < 659, tableViewport.ScrollableWidth > 1);
                Assert.True(list.ActualHeight >= 160); Assert.Equal(page.ActualWidth < 1000 ? 1 : 0, Grid.GetRow(inspector));
                var chartStrip = Assert.IsType<ItemsControl>(page.FindName("PerformanceStrip"));
                var metricPanel = Assert.IsAssignableFrom<Panel>(chartStrip.ItemsPanelRoot);
                Assert.Equal(5, metricPanel.Children.Count);
                Assert.Equal("—", page.Performance.Metrics[4].Readout);
                var cardRows = metricPanel.Children.Cast<FrameworkElement>()
                    .Select(card => card.TransformToVisual(metricPanel).TransformPoint(default).Y).Distinct().Count();
                Assert.Equal(page.ActualWidth >= 1000, cardRows == 1);
                var sortPosition = sort.TransformToVisual(search).TransformPoint(default);
                Assert.True(sortPosition.X >= search.ActualWidth);
                Assert.InRange(sortPosition.Y, -1, 1);
                Assert.Equal(Visibility.Visible, refresh.Visibility);
                var refreshPosition = refresh.TransformToVisual(inspector).TransformPoint(default);
                var heading = (StackPanel)page.FindName("InspectorHeading");
                var headingPosition = heading.TransformToVisual(inspector).TransformPoint(default);
                var rightInset = inspector.ActualWidth - refreshPosition.X - refresh.ActualWidth;
                var expectedInset = inspector.Padding.Right + inspector.BorderThickness.Right;
                Assert.InRange(rightInset, expectedInset - 1, expectedInset + 1);
                Assert.True(refreshPosition.X >= headingPosition.X + heading.ActualWidth);
                Assert.True(refreshPosition.Y + refresh.ActualHeight <= tabs.TransformToVisual(inspector).TransformPoint(default).Y);
                var headers = (Grid)page.FindName("ProcessHeaders");
                var container = (ListViewItem)list.ContainerFromIndex(0);
                var rowGrid = FindRowGrid(container);
                Assert.NotNull(rowGrid);
                var row = Assert.IsType<ProcessDisplayRow>(container.Content);
                Assert.Equal(ProcessDisplayRow.Bytes(100_000), Assert.IsType<TextBlock>(rowGrid.FindName("ReadBytesCell")).Text);
                Assert.Equal(ProcessDisplayRow.Bytes(200_000), Assert.IsType<TextBlock>(rowGrid.FindName("WrittenBytesCell")).Text);
                Assert.Equal(row.Identity == id ? ProcessDisplayRow.Bytes(9_777_152) : "—",
                    Assert.IsType<TextBlock>(rowGrid.FindName("NetworkBytesCell")).Text);
                Assert.Equal(headers.ColumnDefinitions.Select(column => column.Width), rowGrid.ColumnDefinitions.Select(column => column.Width));
                var headerEdge = 0d;
                foreach (var header in headers.Children.OfType<Button>())
                {
                    Assert.Equal(Grid.GetColumn(header) == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                        header.HorizontalContentAlignment);
                    var left = header.TransformToVisual(headers).TransformPoint(default).X;
                    Assert.InRange(Math.Abs(headerEdge - left), 0, 1);
                    headerEdge = left + header.ActualWidth;
                }
                Assert.InRange(Math.Abs(headers.ActualWidth - headerEdge), 0, 1);
                Assert.InRange(Math.Abs(headers.ActualWidth - rowGrid.ActualWidth), 0, 1);
                Assert.InRange(rowGrid.ActualHeight, 40, 48);
                var cpuCell = rowGrid.Children.OfType<StackPanel>().Single();
                Assert.Equal(2, Grid.GetColumn(cpuCell)); Assert.Single(cpuCell.Children.OfType<ProgressBar>());
                if (width == 760 && tab == 0)
                {
                    var parentLeft = CheckIcon(id, browserIcon);
                    if (theme == ElementTheme.Light)
                    {
                        CheckIcon(renderer, null);
                        var worker = metrics[1];
                        metrics[1] = worker with { Reading = worker.Reading with { ImagePath = browserPath } };
                        await vm.SampleAsync(default);
                        shell.UpdateLayout();
                    }
                    var childLeft = CheckIcon(renderer, browserIcon);
                    Assert.InRange(childLeft - parentLeft, 11, 13);
                    Assert.InRange(CheckIcon(system, null) - parentLeft, -1, 1);
                }
                foreach (var control in new FrameworkElement[] { inspector, tableViewport, (TextBox)page.FindName("SearchBox") })
                {
                    var point = control.TransformToVisual(shell).TransformPoint(default);
                    Assert.True(control.ActualWidth > 0 && point.X >= 0 && point.X + control.ActualWidth <= shell.ActualWidth + 1, "A control exceeds the client width.");
                }
                if (tab != 0)
                {
                    var detailsList = (ListView)page.FindName(tab == 1 ? "PortsList" : tab == 2 ? "OpenFilesList" : "HostTrafficList");
                    Assert.True(detailsList.ActualHeight >= 90, $"Tab {tab} leaves no usable scrolling space.");
                }
                if (width == 1100 && tab == 0)
                {
                    var cpuHeader = (Button)page.FindName("CpuColumnHeader");
                    cpuHeader.Command.Execute(cpuHeader.CommandParameter); await Task.Delay(80); shell.UpdateLayout();
                    Assert.EndsWith("↓", (string)cpuHeader.Content);
                    vm.SortMode = 0; await Task.Delay(80);
                }

                double CheckIcon(ProcessIdentity identity, ImageSource? expected)
                {
                    var process = vm.Rows.Single(row => row.Identity == identity);
                    var item = Assert.IsType<ListViewItem>(list.ContainerFromItem(process));
                    var grid = Assert.IsType<Grid>(item.ContentTemplateRoot);
                    var icon = Assert.IsType<Image>(grid.FindName("ProcessAppIcon"));
                    var fallback = Assert.IsAssignableFrom<FrameworkElement>(grid.FindName("ProcessFallbackIcon"));
                    var name = Assert.IsType<TextBlock>(grid.FindName("ProcessName"));
                    Assert.Same(expected, icon.Source);
                    Assert.Equal(expected is null ? Visibility.Visible : Visibility.Collapsed, fallback.Visibility);
                    var slot = Assert.IsType<Grid>(VisualTreeHelper.GetParent(icon));
                    var iconLeft = slot.TransformToVisual(list).TransformPoint(default).X;
                    Assert.InRange(slot.ActualWidth, 15, 17);
                    Assert.True((expected is null ? fallback : icon).ActualWidth > 0);
                    Assert.True(name.TransformToVisual(list).TransformPoint(default).X >= iconLeft + slot.ActualWidth);
                    return iconLeft;
                }
            }
            _window!.AppWindow.ResizeClient(new SizeInt32(760, 600)); tabs.SelectedIndex = 3; await Task.Delay(650); shell.UpdateLayout();
            var scroller = (ScrollViewer)page.FindName("PageScroll");
            if (scroller.ScrollableHeight <= 0) shortWindowsWithoutScrolling.Add(language);
            icons.Verify(source => source.LoadAsync(browserPath), Times.Once);
            icons.Verify(source => source.LoadAsync(""), Times.Never);
            sections.SelectedItem = taskManager.FindName("FileUsageSection");
            await WaitUntilAsync(() => !running);
            Assert.Null(processTab.Content);
            shell.Children.Clear();
        }
        Console.WriteLine("PASS: automatic search and sorting, toolbar layout, and inspector refresh in EN/IT, light/dark, three widths, and four tabs.");
        Assert.Empty(shortWindowsWithoutScrolling);
        Console.WriteLine("PASS: real process tree, four inspector tabs, EN/IT, light/dark, three widths, short windows and navigation cleanup. Synthetic data; no live process scan, download or ETW session.");
    }

    /// <summary>Finds the actual data-template root after ListView virtualization creates its container.</summary>
    private static Grid? FindRowGrid(DependencyObject root)
    {
        if (root is Grid { Name: "ProcessRowGrid" } row) return row;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindRowGrid(VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        return null;
    }

    private static ProcessMetric Metric(ProcessIdentity id, int parent, string name, double? cpu, int memoryMiB, string? imagePath = null) =>
        new(new(id, parent, name, imagePath ?? "C:\\Program Files\\Example\\" + name + ".exe", 1000, memoryMiB * 1024L * 1024, memoryMiB * 2048L * 1024, 100_000, 200_000, 12, 200, ""), cpu, 65_536, 131_072);

    private void Finish(string? error = null)
    {
        File.WriteAllText(Path.Combine(outputDirectory, "result.log"), error ?? "All process monitor checks passed.");
        if (error != null) Console.Error.WriteLine(error);
        Environment.Exit(error == null ? 0 : 1);
    }
}
