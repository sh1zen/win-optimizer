using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Moq;
using Windows.Graphics;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Common.Controls;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Resources;
using WinOptimizer.UI.Features.Common.Services;
using WinOptimizer.UI.Features.Management;
using WinOptimizer.UI.Features.Management.ViewModels;
using WinOptimizer.UI.Helpers;
using WinOptimizer.UI.Tests.Helpers;
using WinOptimizer.UI.Tests.ViewModels;
using Xunit;
using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace WinOptimizer.WindowsStatusTests;

/// <summary>Runs production servicing presentation with isolated operating-system boundaries.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Pass a preview directory.");
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(WinOptimizer.UI.App).Module.ModuleHandle);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        WinUIApplication.Start(initialization =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new StatusTestApplication(Path.GetFullPath(args[0]), new RenderFixture());
        });
    }
}

/// <summary>Provides the current fake-servicing view model to both pages in the real Frame journal.</summary>
public sealed class RenderFixture
{
    public WindowsStatusViewModel? ViewModel { get; set; }

    public IHost CreateHost() => new HostBuilder().ConfigureServices(services => services.AddTransient(
        _ => ViewModel ?? throw new InvalidOperationException("Attach the servicing fixture before navigation."))).Build();
}

public sealed partial class StatusTestApplication(string outputDirectory, RenderFixture fixture) : WinOptimizer.UI.App(fixture.CreateHost())
{
    private Window? _window;
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Directory.CreateDirectory(outputDirectory);
        InitializeShellResources();
        UnhandledException += (_, error) => Finish(error.Exception.ToString());
        var shell = new Grid(); _window = new Window { Content = shell };
        var deadline = _window.DispatcherQueue.CreateTimer(); deadline.Interval = TimeSpan.FromSeconds(60);
        deadline.Tick += (_, _) => Finish("Windows status presentation timed out."); deadline.Start();
        shell.Loaded += async (_, _) =>
        {
            try { await ContractsAsync(); await CheckPageContainersAsync(shell); await CheckScrollInsetsAsync(shell); await RenderAsync(shell); Finish(); }
            catch (Exception ex) { Finish(ex.ToString()); }
        };
        _window.Activate();
    }

    /// <summary>Verifies that common containers fill the available width even with short content.</summary>
    private async Task CheckPageContainersAsync(Grid shell)
    {
        foreach (var stack in new[] { false, true })
        {
            Panel container = stack
                ? new StackPanel { Style = (Style)Resources["PageStackStyle"] }
                : new Grid { Style = (Style)Resources["PageGridStyle"] };
            container.Children.Add(new TextBlock { Text = "Short heading" });
            var viewport = new Grid { Margin = (Thickness)Resources["PageHorizontalMargin"] };
            viewport.Children.Add(stack
                ? new ScrollViewer { Content = container, Style = (Style)Resources["PageScrollViewerStyle"] }
                : container);
            shell.Children.Clear(); shell.Children.Add(viewport);
            foreach (var width in new[] { 480, 1100, 1920 })
            {
                _window!.AppWindow.ResizeClient(new SizeInt32(width, 1000)); await Task.Delay(80); shell.UpdateLayout();
                AssertFillsViewport(container, viewport, stack ? 16 : 0);
            }
        }
        shell.Children.Clear();
        Console.WriteLine("PASS: shared grid/stack containers fill short content at three widths.");
    }

    /// <summary>Checks real template bounds for classic, modern and list scrolling hosts.</summary>
    private async Task CheckScrollInsetsAsync(Grid shell)
    {
        var padding = (Thickness)Resources["ScrollContentPadding"];
        foreach (var host in new Control[]
        {
            new ScrollViewer { Padding = padding, VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new Border { Height = 1600 } },
            new ScrollView { Padding = padding, VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Visible,
                Content = new Border { Height = 1600 } },
            new ListView { Padding = padding, ItemsSource = Enumerable.Range(0, 80).Select(i => $"Row {i}").ToArray() }
        })
        {
            host.Width = 420; host.Height = 240;
            shell.Children.Clear(); shell.Children.Add(host);
            await Task.Delay(100); shell.UpdateLayout();
            FrameworkElement content = host switch
            {
                ScrollViewer viewer => (FrameworkElement)viewer.Content,
                ScrollView view => (FrameworkElement)view.Content,
                ListView list => (FrameworkElement)list.ContainerFromIndex(0),
                _ => throw new InvalidOperationException("Unexpected scroll host.")
            };
            var bar = Descendants(host).OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
            var right = content.TransformToVisual(host).TransformPoint(default).X + content.ActualWidth;
            var barLeft = bar.TransformToVisual(host).TransformPoint(default).X;
            Assert.True(right <= barLeft - 3, $"{host.GetType().Name}: content right={right}, scrollbar left={barLeft}.");
        }
        var wideContent = new Border { Width = 1600, Height = 1600 };
        var bidirectional = new ScrollViewer
        {
            Width = 420, Height = 240, Content = wideContent,
            Padding = (Thickness)Resources["BidirectionalScrollContentPadding"],
            HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible
        };
        shell.Children.Clear(); shell.Children.Add(bidirectional);
        await Task.Delay(100); shell.UpdateLayout();
        var presenter = Descendants(bidirectional).OfType<ScrollContentPresenter>().Single();
        var horizontalBar = Descendants(bidirectional).OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
        var bottom = presenter.TransformToVisual(bidirectional).TransformPoint(default).Y + presenter.ActualHeight;
        var barTop = horizontalBar.TransformToVisual(bidirectional).TransformPoint(default).Y;
        Assert.True(bottom <= barTop - 3, $"Content bottom={bottom}, horizontal scrollbar top={barTop}.");
        shell.Children.Clear();
        Console.WriteLine("PASS: classic, modern and list content leave gaps before vertical and horizontal scrollbars.");
    }

    /// <summary>Enumerates template elements for layout assertions.</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    /// <summary>Runs the same cases as the main UI test project inside the native WinUI runtime.</summary>
    private static async Task ContractsAsync()
    {
        var passed = 0;
        foreach (var method in typeof(WindowsStatusViewModelTests).GetMethods().Where(method => method.IsDefined(typeof(FactAttribute))))
        {
            var data = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(attribute => attribute.GetData(method)).ToArray();
            foreach (var row in data.Length == 0 ? new[] { Array.Empty<object>() } : data)
            {
                using var tests = new WindowsStatusViewModelTests();
                try { if (method.Invoke(tests, row) is Task task) await task; passed++; }
                catch (TargetInvocationException ex) { throw new InvalidOperationException(method.Name, ex.InnerException); }
            }
        }
        Console.WriteLine($"PASS: {passed} production Windows status view-model cases.");
    }

    /// <summary>Checks health, guided repair, and separate component-store maintenance with real controls.</summary>
    private async Task RenderAsync(Grid shell)
    {
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var language in new[] { "en", "it" })
        {
            using var json = Assembly.GetExecutingAssembly().GetManifestResourceStream(language + ".json")!;
            var strings = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
            var localization = new Mock<ILocalizationService>();
            localization.Setup(source => source.GetString(It.IsAny<string>())).Returns((string key) => strings[key]);
            var service = new Mock<IWindowsServicingService>(MockBehavior.Strict);
            service.Setup(source => source.HasPendingRepairAsync()).ReturnsAsync(true);
            var releaseDism = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDiagnosis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reportRetryPercent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAnalysisProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAnalysis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var interruptDiagnosis = false;
            var interruptRepair = false;
            var interruptAnalysis = true;
            var needsRestart = false;
            var imageHealth = WindowsImageHealth.Healthy;
            var fileIntegrity = WindowsFileIntegrity.Healthy;
            var affectedIdentities = Enumerable.Range(1, 18)
                .Select(index => $"Example-Package-{index:D2}~0123456789abcdef~amd64~~10.0.26100.1").ToArray();
            var repairRequests = new List<WindowsServicingRequest>();
            IProgress<WindowsServicingProgress>? localRepairProgress = null;
            service.Setup(source => source.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
                .Returns(async (WindowsServicingRequest request, IProgress<WindowsServicingProgress>? progress, CancellationToken token) =>
                {
                    var steps = Array.Empty<WindowsServicingStepResult>();
                    var state = WindowsServicingState.Completed;
                    var health = imageHealth;
                    var pending = false;
                    switch (request.Action)
                    {
                        case WindowsServicingAction.Diagnosis:
                            progress?.Report(new(WindowsServicingStep.ScanHealth, 0, 2)
                            {
                                OverallPercent = 35, EstimatedRemaining = TimeSpan.FromSeconds(110), EstimateIsForCurrentStep = true
                            });
                            if (interruptDiagnosis) await Task.Delay(Timeout.InfiniteTimeSpan, token);
                            await releaseDism.Task;
                            progress?.Report(new(WindowsServicingStep.VerifyFiles, 1, 2)
                            {
                                OverallPercent = 68, EstimatedRemaining = TimeSpan.FromSeconds(70)
                            });
                            await releaseDiagnosis.Task;
                            state = needsRestart ? WindowsServicingState.RestartRequired
                                : imageHealth == WindowsImageHealth.Repairable || fileIntegrity == WindowsFileIntegrity.Corrupt
                                    ? WindowsServicingState.NeedsAttention : WindowsServicingState.Completed;
                            steps =
                            [
                                new(WindowsServicingStep.ScanHealth, true, 0, imageHealth, false, "DISM")
                                {
                                    StoreFindings = imageHealth == WindowsImageHealth.Repairable && !needsRestart
                                        ? new(affectedIdentities.Length, affectedIdentities.Length, null) { AffectedComponentIdentities = affectedIdentities }
                                        : null
                                },
                                new(WindowsServicingStep.VerifyFiles, true, 0, WindowsImageHealth.Unknown, false, "SFC") { FileIntegrity = fileIntegrity }
                            ];
                            break;
                        case WindowsServicingAction.Repair:
                            repairRequests.Add(request);
                            if (interruptRepair)
                            {
                                progress?.Report(new(WindowsServicingStep.RepairFiles, 1, 3) { StepPercent = 34 });
                                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { state = WindowsServicingState.Cancelled; }
                            }
                            else if (!request.AllowWindowsUpdate)
                            {
                                localRepairProgress = progress;
                                progress?.Report(new(WindowsServicingStep.RestoreHealth, 0, 1) { StepPercent = 72 });
                                state = WindowsServicingState.Failed;
                                steps = [new(WindowsServicingStep.RestoreHealth, false, unchecked((int)0x800f081f), WindowsImageHealth.Unknown, false, "Source missing")];
                            }
                            else
                            {
                                progress?.Report(new(WindowsServicingStep.RestoreHealth, 0, 1));
                                await reportRetryPercent.Task;
                                progress?.Report(new(WindowsServicingStep.RestoreHealth, 0, 1) { StepPercent = 42 });
                                localRepairProgress?.Report(new(WindowsServicingStep.RestoreHealth, 0, 1) { StepPercent = 95 });
                                await finishRetry.Task;
                                health = WindowsImageHealth.Healthy;
                                steps = request.SkipSfc
                                    ? [new(WindowsServicingStep.RestoreHealth, true, 0, health, false, "DISM")]
                                    : [new(WindowsServicingStep.VerifyFiles, true, 0, WindowsImageHealth.Unknown, false, "SFC")
                                        { FileIntegrity = WindowsFileIntegrity.Healthy }];
                            }
                            pending = state != WindowsServicingState.Completed;
                            break;
                        case WindowsServicingAction.AnalyzeStore:
                            health = WindowsImageHealth.Unknown;
                            if (interruptAnalysis)
                            {
                                progress?.Report(new(WindowsServicingStep.AnalyzeStore, 0, 1));
                                await releaseAnalysisProgress.Task;
                                progress?.Report(new(WindowsServicingStep.AnalyzeStore, 0, 1) { OverallPercent = 42.5 });
                                await releaseAnalysis.Task;
                                token.ThrowIfCancellationRequested();
                            }
                            steps = [new(WindowsServicingStep.AnalyzeStore, true, 0, health, false, "DISM")
                                {
                                    StoreAnalysis = new(5m * (1L << 30), true)
                                    {
                                        ReclaimablePackages = 2,
                                        ReclaimablePackageIdentities = ["Example-A~0123456789abcdef~amd64~~10.0.1.0", "Example-B~0123456789abcdef~amd64~~10.0.2.0"]
                                    }
                                }];
                            break;
                        case WindowsServicingAction.Cleanup:
                            steps = [new(WindowsServicingStep.Cleanup, true, 0, WindowsImageHealth.Unknown, false, "DISM")];
                            break;
                        default:
                            throw new InvalidOperationException($"Unexpected servicing action {request.Action}.");
                    }
                    return new(request, DateTimeOffset.Now, state, health, steps) { RepairVerificationPending = pending };
                });

            var sources = new List<CancellationTokenSource>();
            CancellationTokenSource? activeTask = null;
            var tasks = new Mock<ITaskProgressService>();
            tasks.Setup(source => source.StartTask(It.IsAny<string>(), true, false, true))
                .Returns(() => { activeTask = new(); sources.Add(activeTask); return activeTask; });
            tasks.SetupGet(source => source.IsTaskRunning).Returns(() => activeTask != null);
            tasks.SetupGet(source => source.CurrentTaskCancellationSource).Returns(() => activeTask);
            tasks.Setup(source => source.CancelCurrentTask()).Callback(() => activeTask?.Cancel());
            tasks.Setup(source => source.CompleteTask()).Callback(() => activeTask = null);
            var dialogs = new Mock<IDialogService>();
            dialogs.Setup(source => source.ShowConfirmationAsync(It.IsAny<ConfirmationRequest>())).ReturnsAsync(new ConfirmationResponse { Confirmed = true });
            var repairDialog = new DialogService(localization.Object, Mock.Of<ILogService>(), tasks.Object) { XamlRoot = shell.XamlRoot };
            dialogs.Setup(source => source.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value => value.Message == strings["WindowsStatus_ConfirmRepair"])))
                .Returns((ConfirmationRequest request) => repairDialog.ShowConfirmationAsync(request));
            var notices = new ScanCancellationNotifications();
            using var vm = new WindowsStatusViewModel(service.Object, dialogs.Object, localization.Object, Mock.Of<IApplicationModeService>(),
                new ExtensionTestDispatcher(), tasks.Object, notices);
            fixture.ViewModel = vm;
            var frame = new Frame
            {
                ContentTransitions = new TransitionCollection
                {
                    new NavigationThemeTransition { DefaultNavigationTransitionInfo = new SuppressNavigationTransitionInfo() }
                }
            };
            var body = new Grid { Margin = (Thickness)Resources["PageHorizontalMargin"] };
            Grid.SetColumn(body, 1);
            body.Children.Add(frame);
            var toast = new InfoBar { VerticalAlignment = VerticalAlignment.Bottom };
            body.Children.Add(toast);
            using var presentation = new ScanCancellationPresentation(notices, frame, toast, () => { });
            Assert.True(frame.Navigate(typeof(WindowsStatusPage)));
            shell.Children.Clear();
            shell.Children.Add(body);
            await Task.Delay(100);
            shell.UpdateLayout();

            var page = Assert.IsType<WindowsStatusPage>(frame.Content);
            Assert.Equal(strings["WindowsStatus_Title"], Assert.Single(Descendants(page).OfType<PageHeader>()).Title);
            var recovery = Assert.IsType<InfoBar>(page.FindName("RepairVerificationInfo"));
            Assert.True(recovery.IsOpen);
            Assert.Equal(strings["WindowsStatus_RepairVerificationPending"], recovery.Message);
            service.Verify(source => source.HasPendingRepairAsync(), Times.Once);
            service.VerifyNoOtherCalls();
            var primary = PrimaryButton(page, strings);
            var overviewProgress = Assert.IsType<WindowsStatusProgressView>(page.FindName("OperationProgress"));
            Assert.Equal(Visibility.Collapsed, overviewProgress.Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<NavigationCard>(page.FindName("ReviewReport")).Visibility);
            var running = InvokeServicingAsync(primary, vm, WindowsServicingAction.Diagnosis);
            WindowsStatusResultsPage report;
            try
            {
                for (var attempt = 0; attempt < 100 && vm.OperationProgress == null; attempt++) await Task.Delay(10);
                Assert.Equal(strings["WindowsStatus_StepScanHealth"], vm.ProgressTitle);
                report = Assert.IsType<WindowsStatusResultsPage>(frame.Content);
                await WaitForLoadedAsync(report);
                var diagnosisProgress = Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>());
                Assert.Equal(Visibility.Visible, diagnosisProgress.Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(report.FindName("ReportCard")).Visibility);
                var cancel = Assert.IsType<Button>(diagnosisProgress.FindName("CancelOperationButton"));
                var bar = Assert.IsType<ProgressBar>(diagnosisProgress.FindName("OperationProgressBar"));
                var caption = Assert.IsType<TextBlock>(diagnosisProgress.FindName("OperationProgressCaption"));
                Assert.True(cancel.IsEnabled);
                Assert.False(bar.IsIndeterminate);
                Assert.Equal(35, bar.Value);
                Assert.Contains(0.35.ToString("P0"), caption.Text);
                Assert.Contains(string.Format(strings["WindowsStatus_PhaseTimeRemaining"], "1:50"), caption.Text);
                foreach (var width in new[] { 480, 1100 })
                {
                    _window!.AppWindow.ResizeClient(new SizeInt32(width, 1000));
                    await Task.Delay(100);
                    shell.UpdateLayout();
                    AssertControlInside(cancel, diagnosisProgress);
                    Assert.Equal(width == 480 ? 1 : 0, Grid.GetRow(cancel));
                    var rightEdge = cancel.TransformToVisual(bar).TransformPoint(default).X + cancel.ActualWidth;
                    Assert.InRange(Math.Abs(rightEdge - bar.ActualWidth), 0, 1);
                }
                releaseDism.TrySetResult();
                for (var attempt = 0; attempt < 100 && vm.OperationProgress?.Step != WindowsServicingStep.VerifyFiles; attempt++) await Task.Delay(10);
                Assert.Equal(strings["WindowsStatus_StepVerifyFiles"], vm.ProgressTitle);
                Assert.Equal(68, bar.Value);
                Assert.Contains(0.68.ToString("P0"), caption.Text);
                Assert.Contains(string.Format(strings["WindowsStatus_TimeRemaining"], "1:10"), caption.Text);
            }
            finally { releaseDism.TrySetResult(); releaseDiagnosis.TrySetResult(); }
            await running;
            Assert.Same(report, frame.Content);
            Assert.Equal(strings["WindowsStatus_HealthVerified"], Assert.IsType<TextBlock>(report.FindName("ReportMessage")).Text);
            Assert.Equal(Visibility.Visible, Assert.IsType<Border>(report.FindName("ReportCard")).Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>()).Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<Button>(report.FindName("ReportRepairButton")).Visibility);
            Assert.False(vm.RepairVerificationPending);

            frame.GoBack();
            page = Assert.IsType<WindowsStatusPage>(frame.Content);
            await WaitForLoadedAsync(page);
            primary = PrimaryButton(page, strings);
            var hero = Assert.IsType<Border>(page.FindName("ScanHero"));
            var artwork = Assert.Single(Assert.IsType<Grid>(hero.Child).Children.OfType<ScanBannerArtwork>());
            var image = Assert.IsType<Image>(artwork.Content);
            for (var attempt = 0; attempt < 100 && image.Source is null; attempt++) await Task.Delay(10);
            var bitmap = Assert.IsType<WriteableBitmap>(image.Source);
            var card = Assert.IsType<Border>(page.FindName("CleanupCard"));
            var refresh = Assert.IsType<Button>(page.FindName("RefreshComponentStoreButton"));
            var cleanup = Assert.IsType<Button>(page.FindName("CleanupWindowsButton"));
            var summary = Assert.IsType<TextBlock>(page.FindName("ComponentStoreScanSummary"));
            var guidance = Assert.IsType<Button>(page.FindName("GuidanceButton"));
            Assert.Equal(strings["WindowsStatus_ComponentStore"], Assert.IsType<TextBlock>(page.FindName("ComponentStoreTitle")).Text);
            Assert.Equal(FluentIcons.Common.Icon.ArrowClockwise, Assert.IsType<FluentIcons.WinUI.FluentIcon>(refresh.Content).Icon);
            Assert.Equal(strings["Button_Refresh"], AutomationProperties.GetName(refresh));
            Assert.Equal(strings["Button_Refresh"], ToolTipService.GetToolTip(refresh));
            Assert.Equal(strings["Button_Delete"], Assert.IsType<TextBlock>(cleanup.Content).Text);
            Assert.Equal(Visibility.Collapsed, summary.Visibility);
            var colors = Resources.MergedDictionaries.OfType<AppColorResources>().Single();
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            foreach (var width in new[] { 480, 1100, 1500, 1920 })
            foreach (var sidebarWidth in new[] { 48, 80 })
            {
                shell.RequestedTheme = theme;
                shell.Background = new SolidColorBrush(theme == ElementTheme.Light ? Colors.White : Colors.Black);
                shell.ColumnDefinitions[0].Width = new GridLength(sidebarWidth);
                _window!.AppWindow.ResizeClient(new SizeInt32(width, 1000));
                await Task.Delay(100);
                shell.UpdateLayout();
                AssertFillsViewport(hero, body, 16);
                var artworkRight = image.TransformToVisual(hero).TransformPoint(new(image.ActualWidth, 0)).X;
                Assert.InRange(Math.Abs(hero.ActualWidth - hero.Padding.Right - hero.BorderThickness.Right - artworkRight), 0, 1);
                AssertFillsViewport(card, body, 16);
                AssertControlInside(primary, hero);
                Assert.True(card.TransformToVisual(hero).TransformPoint(default).Y >= hero.ActualHeight);
                Assert.InRange(primary.ActualHeight, 36, 60);
                AssertControlInside(refresh, card);
                Assert.Equal(36, refresh.ActualWidth);
                Assert.Equal(36, refresh.ActualHeight);
                var refreshPosition = refresh.TransformToVisual(card).TransformPoint(default);
                var expectedLeft = card.ActualWidth - card.BorderThickness.Right - card.Padding.Right - refresh.ActualWidth;
                Assert.InRange(Math.Abs(refreshPosition.X - expectedLeft), 0, 1);
                Assert.InRange(Math.Abs(refreshPosition.Y - card.BorderThickness.Top - card.Padding.Top), 0, 1);
                AssertControlInside(cleanup, card);
                if (width == 1100 && sidebarWidth == 48)
                    CheckBannerAccent(hero, artwork, bitmap, colors);
                if (width == 480 && sidebarWidth == 80)
                    await CheckGuidanceAsync(guidance, strings, theme);
            }

            var previousReport = vm.Report;
            Task<OperationResult>? closing = null;
            var shutdownRequested = false;
            Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(refresh).GetPattern(PatternInterface.Invoke)).Invoke();
            try
            {
                var analysisView = Assert.IsType<WindowsStatusProgressView>(page.FindName("OperationProgress"));
                var analysisBar = Assert.IsType<ProgressBar>(analysisView.FindName("OperationProgressBar"));
                var analysisCaption = Assert.IsType<TextBlock>(analysisView.FindName("OperationProgressCaption"));
                await WaitForLoadedAsync(analysisView);
                for (var attempt = 0; attempt < 100 && (vm.OperationProgress is null || !analysisBar.IsIndeterminate); attempt++) await Task.Delay(10);
                Assert.Equal(Visibility.Visible, analysisView.Visibility);
                Assert.True(analysisBar.IsIndeterminate);
                Assert.Empty(analysisCaption.Text);
                var progressBrush = Assert.IsType<SolidColorBrush>(analysisBar.Foreground);
                foreach (var color in new[] { AppColor.Purple, AppColor.Teal })
                {
                    colors.Apply(color);
                    var (light, dark) = AppColorResources.ColorsFor(color);
                    Assert.Same(progressBrush, analysisBar.Foreground);
                    Assert.Equal(analysisView.ActualTheme == ElementTheme.Light ? light : dark, progressBrush.Color);
                    Assert.Contains(Descendants(analysisView).OfType<Border>(), border =>
                        border.Width == 44 && border.Background is SolidColorBrush brush && brush.Color == light);
                }
                colors.Apply(AppColor.Blue);
                releaseAnalysisProgress.SetResult();
                for (var attempt = 0; attempt < 100 && analysisBar.IsIndeterminate; attempt++) await Task.Delay(10);
                Assert.False(analysisBar.IsIndeterminate);
                Assert.Equal(42.5, analysisBar.Value);
                Assert.Equal(0.42.ToString("P0"), analysisCaption.Text);
                var cancelAnalysis = Assert.IsType<Button>(analysisView.FindName("CancelOperationButton"));
                Assert.True(cancelAnalysis.IsEnabled);
                cancelAnalysis.Command.Execute(null);
                Assert.Equal(strings["Progress_Cancelling"], analysisCaption.Text);
                Assert.True(vm.IsOperationRunning);
                var close = new ApplicationCloseService(Mock.Of<ILogService>(), tasks.Object, dialogs.Object)
                {
                    BeforeShutdown = vm.WaitForWriteAsync,
                    ShutdownAction = () => shutdownRequested = true
                };
                closing = close.CheckOperationsAndCloseAsync();
                Assert.False(closing.IsCompleted);
                Assert.False(shutdownRequested);
            }
            finally
            {
                releaseAnalysisProgress.TrySetResult();
                releaseAnalysis.TrySetResult();
            }
            await Assert.IsAssignableFrom<Task>(vm.RunCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((await closing!.WaitAsync(TimeSpan.FromSeconds(5))).Success);
            Assert.True(shutdownRequested);
            Assert.False(vm.IsOperationRunning);
            Assert.False(vm.HasStoreScan);
            Assert.Same(previousReport, vm.Report);
            Assert.Same(page, frame.Content);
            for (var attempt = 0; attempt < 100 && !toast.IsOpen; attempt++) await Task.Delay(10);
            Assert.True(toast.IsOpen);
            Assert.Equal(strings["WindowsStatus_StateCancelled"], toast.Message);
            toast.IsOpen = false;
            interruptAnalysis = false;
            await InvokeServicingAsync(refresh, vm, WindowsServicingAction.AnalyzeStore);
            Assert.Same(page, frame.Content);
            Assert.Same(previousReport, vm.Report);
            Assert.Equal(Visibility.Visible, summary.Visibility);
            var packageCount = string.Format(strings["WindowsStatus_ReclaimablePackages"], 2);
            Assert.Contains(packageCount, summary.Text);
            Assert.Contains("Example-A~0123456789abcdef~amd64~~10.0.1.0", summary.Text);
            Assert.Contains("Example-B~0123456789abcdef~amd64~~10.0.2.0", summary.Text);
            Assert.Contains(strings["WindowsStatus_ReclaimableSpaceUnavailable"], summary.Text);
            shell.UpdateLayout();
            Assert.True(summary.TransformToVisual(card).TransformPoint(default).Y >= card.ActualHeight);
            await InvokeServicingAsync(Assert.IsType<Button>(page.FindName("CleanupWindowsButton")), vm, WindowsServicingAction.Cleanup);
            Assert.IsType<WindowsStatusResultsPage>(frame.Content);
            Assert.False(vm.HasStoreScan);
            dialogs.Verify(source => source.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value =>
                value.Message == strings["WindowsStatus_ConfirmCleanup"])), Times.Once);

            frame.GoBack();
            page = Assert.IsType<WindowsStatusPage>(frame.Content);
            await Task.Delay(50);
            imageHealth = WindowsImageHealth.Repairable;
            fileIntegrity = WindowsFileIntegrity.Corrupt;
            await InvokeServicingAsync(PrimaryButton(page, strings), vm, WindowsServicingAction.Diagnosis);
            report = Assert.IsType<WindowsStatusResultsPage>(frame.Content);
            await Task.Delay(50);
            Assert.Equal(string.Format(strings["WindowsStatus_AffectedComponentCount"], affectedIdentities.Length),
                Assert.IsType<TextBlock>(report.FindName("ProblemCount")).Text);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(report.FindName("ProblemCategory")).Visibility);
            var affectedList = Assert.IsType<ListView>(report.FindName("AffectedComponentsList"));
            Assert.Equal(Visibility.Visible, affectedList.Visibility);
            Assert.Equal(affectedIdentities, affectedList.Items.Cast<string>());
            foreach (var width in new[] { 480, 1100 })
            {
                _window!.AppWindow.ResizeClient(new SizeInt32(width, 1000));
                await Task.Delay(100);
                shell.UpdateLayout();
                var scroll = Assert.Single(Descendants(affectedList).OfType<ScrollViewer>());
                Assert.True(scroll.ScrollableHeight > 0);
                affectedList.ScrollIntoView(affectedIdentities[0], ScrollIntoViewAlignment.Leading);
                await Task.Delay(100);
                Assert.Contains(Descendants(affectedList).OfType<TextBlock>(), row => row.Text == affectedIdentities[0]);
                affectedList.ScrollIntoView(affectedIdentities[^1], ScrollIntoViewAlignment.Leading);
                for (var attempt = 0; attempt < 50 && scroll.VerticalOffset == 0; attempt++) await Task.Delay(10);
                Assert.True(scroll.VerticalOffset > 0);
                Assert.Contains(Descendants(affectedList).OfType<TextBlock>(), row => row.Text == affectedIdentities[^1]);
            }
            var repair = Assert.IsType<Button>(report.FindName("ReportRepairButton"));
            var reportCard = Assert.IsType<Border>(report.FindName("ReportCard"));
            Assert.Equal(Visibility.Visible, reportCard.Visibility);
            Assert.Equal(Visibility.Visible, repair.Visibility);
            Assert.True(repair.IsEnabled);

            interruptRepair = true;
            var diagnosis = vm.Report;
            Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(repair).GetPattern(PatternInterface.Invoke)).Invoke();
            await ConfirmRepairAsync(shell.XamlRoot, strings["WindowsStatus_IncludeSfc"], includeSfc: true);
            for (var attempt = 0; attempt < 100 && !vm.IsOperationRunning; attempt++) await Task.Delay(10);
            Assert.True(vm.IsOperationRunning);
            var repairProgress = Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>());
            var cancelRepair = Assert.IsType<Button>(repairProgress.FindName("CancelOperationButton"));
            await Task.Delay(50);
            shell.UpdateLayout();
            Assert.Equal(Visibility.Visible, repairProgress.Visibility);
            Assert.Equal(strings["WindowsStatus_StepRepairFiles"], vm.ProgressTitle);
            var localBar = Assert.IsType<ProgressBar>(repairProgress.FindName("OperationProgressBar"));
            Assert.False(localBar.IsIndeterminate);
            Assert.Equal(34, localBar.Value);
            Assert.Equal($"{string.Format(strings["WindowsStatus_RepairStepCount"], 2, 3)} · {0.34:P0}", vm.ProgressCaption);
            Assert.Equal(Visibility.Collapsed, reportCard.Visibility);
            Assert.Same(diagnosis, vm.Report);
            Assert.Same(vm.CancelOperationCommand, cancelRepair.Command);
            cancelRepair.Command.Execute(null);
            Assert.Equal(strings["Progress_Cancelling"], vm.ProgressCaption);
            Assert.Equal(Visibility.Collapsed, reportCard.Visibility);
            Assert.False(toast.IsOpen);
            await Assert.IsAssignableFrom<Task>(vm.RunCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
            for (var attempt = 0; attempt < 100 && !toast.IsOpen; attempt++) await Task.Delay(10);
            Assert.True(toast.IsOpen);
            Assert.Equal(strings["WindowsStatus_StateCancelled"], toast.Message);
            Assert.Same(diagnosis, vm.Report);
            Assert.False(frame.CanGoForward);
            page = Assert.IsType<WindowsStatusPage>(frame.Content);
            await Task.Delay(50);
            toast.IsOpen = false;
            Assert.False(vm.RunCommand.CanExecute("Repair"));
            Assert.True(Assert.IsType<InfoBar>(page.FindName("RepairVerificationInfo")).IsOpen);

            interruptRepair = false;
            await Task.Delay(50);
            await InvokeServicingAsync(PrimaryButton(page, strings), vm, WindowsServicingAction.Diagnosis);
            report = Assert.IsType<WindowsStatusResultsPage>(frame.Content);
            await Task.Delay(50);
            repair = Assert.IsType<Button>(report.FindName("ReportRepairButton"));
            var repairing = InvokeServicingAsync(repair, vm, WindowsServicingAction.Repair);
            await ConfirmRepairAsync(shell.XamlRoot, strings["WindowsStatus_IncludeSfc"], includeSfc: false);
            var retryProgress = Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>());
            var retryBar = Assert.IsType<ProgressBar>(retryProgress.FindName("OperationProgressBar"));
            var retryCaption = Assert.IsType<TextBlock>(retryProgress.FindName("OperationProgressCaption"));
            try
            {
                for (var attempt = 0; attempt < 100 && (repairRequests.Count < 3 || vm.OperationProgress is null); attempt++)
                    await Task.Delay(10);
                var firstStep = string.Format(strings["WindowsStatus_RepairStepCount"], 1, 1);
                Assert.Equal(strings["WindowsStatus_WindowsUpdateRepair"], vm.OperationLabel);
                Assert.Equal(strings["WindowsStatus_StepRestoreHealth"], vm.ProgressTitle);
                Assert.NotNull(vm.OperationProgress);
                Assert.Null(vm.OperationProgress.StepPercent);
                Assert.Equal(firstStep, vm.ProgressCaption);
                // The dispatcher can publish the model before WinUI updates the report bindings.
                for (var attempt = 0; attempt < 100 && (!retryBar.IsIndeterminate || retryCaption.Text != firstStep); attempt++)
                    await Task.Delay(10);
                Assert.True(vm.IsProgressIndeterminate);
                Assert.True(retryBar.IsIndeterminate,
                    $"Loaded={retryBar.IsLoaded}, report={report.IsLoaded}, visibility={retryProgress.Visibility}, " +
                    $"value={retryBar.Value}, caption={retryCaption.Text}, expected={firstStep}");
                Assert.Equal(firstStep, retryCaption.Text);

                reportRetryPercent.SetResult();
                for (var attempt = 0; attempt < 100 && retryBar.IsIndeterminate; attempt++) await Task.Delay(10);
                Assert.False(retryBar.IsIndeterminate);
                Assert.Equal(42, retryBar.Value);
                Assert.Equal($"{firstStep} · {0.42:P0}", retryCaption.Text);
            }
            finally
            {
                reportRetryPercent.TrySetResult();
                finishRetry.TrySetResult();
            }
            await repairing;
            Assert.Same(report, frame.Content);
            Assert.Equal(Visibility.Visible, Assert.IsType<Border>(report.FindName("ReportCard")).Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>()).Visibility);
            Assert.Equal(new[] { false, false, true }, repairRequests.Select(request => request.AllowWindowsUpdate));
            Assert.Equal(new[] { false, true, true }, repairRequests.Select(request => request.SkipSfc));
            Assert.Equal(Visibility.Collapsed, repair.Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<ListView>(report.FindName("AffectedComponentsList")).Visibility);
            Assert.Equal(strings["WindowsStatus_StoreRepairCompleted"], Assert.IsType<TextBlock>(report.FindName("ReportMessage")).Text);
            dialogs.Verify(source => source.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value =>
                value.Message == strings["WindowsStatus_WindowsUpdateAllowed"] && value.ConfirmButtonText == strings["Button_Download"])), Times.Once);

            frame.GoBack();
            page = Assert.IsType<WindowsStatusPage>(frame.Content);
            await Task.Delay(50);
            needsRestart = true;
            await InvokeServicingAsync(PrimaryButton(page, strings), vm, WindowsServicingAction.Diagnosis);
            report = Assert.IsType<WindowsStatusResultsPage>(frame.Content);
            await Task.Delay(50);
            Assert.Equal(strings["WindowsStatus_RestartRequiredTitle"], Assert.IsType<TextBlock>(report.FindName("ReportHeading")).Text);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<Button>(report.FindName("ReportRepairButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<ListView>(report.FindName("AffectedComponentsList")).Visibility);
            Assert.Equal(strings["WindowsStatus_ProblemCategory"], Assert.IsType<TextBlock>(report.FindName("ProblemCategory")).Text);

            var restartReport = vm.Report;
            frame.GoBack();
            page = Assert.IsType<WindowsStatusPage>(frame.Content);
            await Task.Delay(50);
            interruptDiagnosis = true;
            var diagnose = PrimaryButton(page, strings);
            Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(diagnose).GetPattern(PatternInterface.Invoke)).Invoke();
            for (var attempt = 0; attempt < 100 && !vm.IsDiagnosing; attempt++) await Task.Delay(10);
            report = Assert.IsType<WindowsStatusResultsPage>(frame.Content);
            await WaitForLoadedAsync(report);
            Assert.Same(restartReport, vm.Report);
            Assert.Equal(strings["WindowsStatus_DiagnosisShort"], vm.ReportActionLabel);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(report.FindName("ReportCard")).Visibility);
            var activeDiagnosis = Assert.Single(Descendants(report).OfType<WindowsStatusProgressView>());
            var cancelDiagnosis = Assert.IsType<Button>(activeDiagnosis.FindName("CancelOperationButton"));
            cancelDiagnosis.Command.Execute(null);
            await Assert.IsAssignableFrom<Task>(vm.RunCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(5));
            for (var attempt = 0; attempt < 100 && !toast.IsOpen; attempt++) await Task.Delay(10);
            Assert.True(toast.IsOpen);
            Assert.Equal(strings["WindowsStatus_StateCancelled"], toast.Message);
            Assert.IsType<WindowsStatusPage>(frame.Content);
            Assert.Same(restartReport, vm.Report);
            Assert.False(frame.CanGoForward);
            shell.Children.Clear();
            fixture.ViewModel = null;
            foreach (var source in sources) source.Dispose();
        }
        Console.WriteLine("PASS: diagnosis, SFC switch, Windows Update consent, safe repair cancellation, component-store maintenance, and responsive English/Italian layouts.");
    }

    private static async Task ConfirmRepairAsync(XamlRoot root, string switchLabel, bool includeSfc)
    {
        Border? dialog = null;
        for (var attempt = 0; attempt < 100 && dialog is null; attempt++)
        {
            dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                .SelectMany(popup => popup.Child is { } child ? Descendants(child).Prepend(child) : []).OfType<Border>()
                .SingleOrDefault(border => border.Name == "BackgroundElement" &&
                    Descendants(border).OfType<ToggleSwitch>().Any(toggle => AutomationProperties.GetName(toggle) == switchLabel));
            if (dialog is null) await Task.Delay(20);
        }

        Assert.NotNull(dialog);
        var sfc = Assert.Single(Descendants(dialog).OfType<ToggleSwitch>());
        Assert.True(sfc.IsOn);
        if (!includeSfc)
        {
            Assert.IsAssignableFrom<IToggleProvider>(new ToggleSwitchAutomationPeer(sfc).GetPattern(PatternInterface.Toggle)).Toggle();
            Assert.False(sfc.IsOn);
        }
        var confirm = Assert.Single(Descendants(dialog).OfType<Button>(), button => button.Name == "PrimaryButton");
        Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(confirm).GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static async Task WaitForLoadedAsync(FrameworkElement element)
    {
        if (element.IsLoaded) return;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();
        element.Loaded += OnLoaded;
        try { await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { element.Loaded -= OnLoaded; }
    }

    private static Button PrimaryButton(WindowsStatusPage page, Dictionary<string, string> strings)
    {
        var button = Assert.IsType<Button>(page.FindName("PrimaryActionButton"));
        Assert.Equal("Diagnosis", button.CommandParameter);
        var label = Assert.IsType<string>(button.Content);
        Assert.Equal(strings["WindowsStatus_DiagnosisShort"], label);
        Assert.Equal(label, AutomationProperties.GetName(button));
        return button;
    }

    /// <summary>Waits for the invoked button to produce a fresh servicing report.</summary>
    private static async Task InvokeServicingAsync(Button button, WindowsStatusViewModel vm, WindowsServicingAction action)
    {
        WindowsServicingReport? CurrentReport() => action == WindowsServicingAction.AnalyzeStore ? vm.StoreScanReport : vm.Report;
        var previous = CurrentReport();
        var invocation = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        invocation.Invoke();
        for (var attempt = 0; attempt < 100 && (vm.IsBusy || ReferenceEquals(previous, CurrentReport())); attempt++) await Task.Delay(20);
        Assert.False(vm.IsBusy);
        Assert.NotSame(previous, CurrentReport());
        Assert.Equal(action, CurrentReport()?.Request.Action);
    }

    /// <summary>Invokes the Info button and checks the open flyout at a narrow window width.</summary>
    private static async Task CheckGuidanceAsync(Button button, Dictionary<string, string> strings, ElementTheme theme)
    {
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        Assert.False(flyout.IsOpen);
        Assert.Equal(strings["WindowsStatus_Maintenance"], AutomationProperties.GetName(button));
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void WhenOpened(object? sender, object args) => opened.TrySetResult();
        void WhenClosed(object? sender, object args) => closed.TrySetResult();
        flyout.Opened += WhenOpened;
        flyout.Closed += WhenClosed;
        try
        {
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var content = Assert.IsType<ScrollViewer>(flyout.Content);
            Assert.Equal(theme, content.ActualTheme);
            Assert.InRange(content.ActualWidth, 1, button.XamlRoot.Size.Width);
            var texts = Descendants(content).OfType<TextBlock>().ToArray();
            Assert.Contains(texts, text => text.Text == strings["WindowsStatus_Maintenance"]);
            Assert.Contains(texts, text => text.Text == strings["WindowsStatus_Hint"]);
            Assert.Contains(texts, text => text.Text == strings["WindowsStatus_Logs"] && text.IsTextSelectionEnabled);
            var link = Assert.Single(Descendants(content).OfType<HyperlinkButton>());
            Assert.Equal(strings["WindowsStatus_Docs"], Assert.IsType<TextBlock>(link.Content).Text);
            Assert.Equal(new Uri("https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/repair-a-windows-image"), link.NavigateUri);
            flyout.Hide();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(flyout.IsOpen);
        }
        finally
        {
            flyout.Opened -= WhenOpened;
            flyout.Closed -= WhenClosed;
        }
    }


    /// <summary>Checks that the action fits inside the surface that presents it.</summary>
    private static void AssertControlInside(FrameworkElement control, FrameworkElement surface)
    {
        var origin = control.TransformToVisual(surface).TransformPoint(default);
        Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0);
        Assert.InRange(origin.X, 0, surface.ActualWidth - control.ActualWidth + 1);
        Assert.InRange(origin.Y, 0, surface.ActualHeight - control.ActualHeight + 1);
    }

    /// <summary>Checks live recoloring of the banner surface and packaged artwork.</summary>
    private static void CheckBannerAccent(Border hero, ScanBannerArtwork artwork, WriteableBitmap bitmap, AppColorResources colors)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            var palette = Assert.IsType<ResourceDictionary>(colors.ThemeDictionaries["HighContrast"]);
            Assert.Same(palette["ScanIllustratedHeroBrush"], hero.Background);
            Assert.Same(palette["ScanIllustratedHeroStroke"], hero.BorderBrush);
            Assert.Same(palette["ScanArtworkAccentBrush"], artwork.AccentBrush);
            return;
        }

        var gradient = Assert.IsType<LinearGradientBrush>(hero.Background);
        var stroke = Assert.IsType<SolidColorBrush>(hero.BorderBrush);
        try
        {
            colors.Apply(AppColor.Purple);
            var purpleStops = gradient.GradientStops.Select(stop => stop.Color).ToArray();
            var purpleStroke = stroke.Color;
            Assert.True(purpleStops[^1].B > purpleStops[^1].G);
            var purple = bitmap.PixelBuffer.ToArray();
            var highlight = Enumerable.Range(0, purple.Length / 4).Select(pixel => pixel * 4)
                .First(offset => purple[offset + 3] == 255 && purple[offset] - purple[offset + 1] > 32);

            colors.Apply(AppColor.Green);
            Assert.Same(gradient, hero.Background);
            Assert.Same(stroke, hero.BorderBrush);
            for (var index = 0; index < purpleStops.Length; index++)
                Assert.NotEqual(purpleStops[index], gradient.GradientStops[index].Color);
            var green = gradient.GradientStops[^1].Color;
            Assert.True(green.G > green.R && green.G > green.B);
            Assert.NotEqual(purpleStroke, stroke.Color);
            var (lightAccent, darkAccent) = AppColorResources.ColorsFor(AppColor.Green);
            Assert.Equal(artwork.ActualTheme == ElementTheme.Light ? lightAccent : darkAccent, artwork.AccentBrush!.Color);
            var greenPixels = bitmap.PixelBuffer.ToArray();
            Assert.True(greenPixels[highlight + 1] > greenPixels[highlight] && greenPixels[highlight + 1] > greenPixels[highlight + 2]);
            Assert.True(Enumerable.Range(0, purple.Length / 4).All(pixel => purple[pixel * 4 + 3] == greenPixels[pixel * 4 + 3]));
        }
        finally { colors.Apply(AppColor.Blue); }
    }

    private static void AssertFillsViewport(FrameworkElement element, FrameworkElement viewport, double trailingInset = 0)
    {
        var left = element.TransformToVisual(viewport).TransformPoint(default).X;
        var expectedWidth = viewport.ActualWidth - trailingInset;
        Assert.True(Math.Abs(element.ActualWidth - expectedWidth) <= 1,
            $"{element.GetType().Name} width: {element.ActualWidth}, expected {expectedWidth}.");
        Assert.True(Math.Abs(left) <= 1,
            $"{element.GetType().Name} does not start at the viewport edge: left={left}.");
    }

    private void Finish(string? error = null)
    {
        File.WriteAllText(Path.Combine(outputDirectory, "result.log"), error ?? "All Windows status checks passed.");
        if (error != null) Console.Error.WriteLine(error);
        Environment.Exit(error == null ? 0 : 1);
    }
}
