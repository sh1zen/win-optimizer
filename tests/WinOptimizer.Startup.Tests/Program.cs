using WinOptimizer.UI.Tests.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using WinOptimizer.UI.Tests.WinOptimizer_UI_Tests_XamlTypeInfo;
using WinOptimizer.UI.Tests.Services;
using WinOptimizer.UI.Tests.Converters;
using WinOptimizer.UI.Tests.ViewModels;
using WinOptimizer.UI.Tests.Utilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using WinOptimizer.Core.Features.AdvancedTools.Experimental;
using WinOptimizer.Core.Features.Benchmark;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Events;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Customize.Interfaces;
using WinOptimizer.Core.Features.Disks;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Optimize.Interfaces;
using WinOptimizer.Core.Features.SystemInformation.Interfaces;
using WinOptimizer.Core.Features.SystemInformation.Models;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Extensions;
using WinOptimizer.UI.Features.AdvancedTools.ViewModels;
using WinOptimizer.UI.Features.Benchmark;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Customize.ViewModels;
using WinOptimizer.UI.Features.Dashboard;
using WinOptimizer.UI.Features.Disks;
using WinOptimizer.UI.Features.Extensions;
using WinOptimizer.UI.Features.Extensions.Notch;
using WinOptimizer.UI.Features.Extensions.Preview;
using WinOptimizer.UI.Features.Extensions.ViewModels;
using WinOptimizer.UI.Features.Management;
using WinOptimizer.UI.Features.Management.ViewModels;
using WinOptimizer.UI.Features.Optimize.Interfaces;
using WinOptimizer.UI.Features.Optimize.ViewModels;
using WinOptimizer.UI.Features.Settings.ViewModels;
using WinOptimizer.UI.Features.Utilities.ViewModels;
using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace WinOptimizer.StartupTests;

/// <summary>Runs production startup, rendering and section-navigation checks with fake OS boundaries.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Load the production module's Windows App SDK runtime before invoking WinUI.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(WinOptimizer.UI.App).Module.ModuleHandle);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        WinUIApplication.Start(initialization =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            var resultPath = Path.GetFullPath(args[0]);
            try { _ = new StartupTestApplication(resultPath, args.Contains("--all")); }
            catch (Exception error)
            {
                File.WriteAllText(resultPath, error.ToString());
                Console.WriteLine(error);
                Environment.Exit(1);
            }
        });
    }
}

public sealed partial class StartupTestApplication(string resultPath, bool all) : WinOptimizer.UI.App(CreateTestHost()), IXamlMetadataProvider
{
    // The test assembly registers the navigation fixtures and references the production provider.
    private readonly XamlMetaDataProvider _metadata = new();
    IXamlType IXamlMetadataProvider.GetXamlType(Type type) => _metadata.GetXamlType(type);
    IXamlType IXamlMetadataProvider.GetXamlType(string fullName) => _metadata.GetXamlType(fullName);
    XmlnsDefinition[] IXamlMetadataProvider.GetXmlnsDefinitions() => _metadata.GetXmlnsDefinitions();


    /// <summary>Supplies synthetic service boundaries to pages activated by the production XAML factory.</summary>
    private static IHost CreateTestHost() => new HostBuilder().ConfigureServices(services =>
    {
        services.AddTransient<SettingsViewModel>(_ => new SettingsViewModelTests().CreateViewModel());
        services.AddTransient(_ => new HostsEditorViewModelTests().Create());
        services.AddTransient(_ => new EnvironmentEditorViewModelTests().Create());
        var localization = new Mock<ILocalizationService>();
        localization.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => key);
        localization.Setup(service => service.GetString("Connection_CapturedAt")).Returns("Updated {0}");
        localization.Setup(service => service.GetString(It.Is<string>(key => key.StartsWith("Dashboard_", StringComparison.Ordinal) ||
            key.StartsWith("Benchmark_", StringComparison.Ordinal) || key.StartsWith("Disks_", StringComparison.Ordinal) ||
            key.StartsWith("Recovery_", StringComparison.Ordinal)), It.IsAny<object[]>()))
            .Returns((string key, object[] args) => $"{key} · {string.Join(" · ", args)}");
        localization.Setup(service => service.ReadTranslations(It.IsAny<IReadOnlySet<string>>()))
            .Returns(new Dictionary<string, IReadOnlyList<string>> { ["WindowsStatus_Title"] = ["Ripara", "Reparación", "修復"] });
        services.AddSingleton(localization.Object);
        services.AddSingleton(Mock.Of<ICompatibleSettingsRegistry>());
        services.AddSingleton<ProgramSearchService>();
        services.AddSingleton(_ => new Mock<IBenchmarkService>(MockBehavior.Strict));
        services.AddSingleton(provider => provider.GetRequiredService<Mock<IBenchmarkService>>().Object);
        services.AddTransient<BenchmarkViewModel>();
        services.AddSingleton(_ => new Mock<IDiskToolsService>(MockBehavior.Strict));
        services.AddSingleton(provider => provider.GetRequiredService<Mock<IDiskToolsService>>().Object);
        services.AddSingleton<DiskToolSessions>();
        services.AddSingleton(Mock.Of<ITaskProgressService>());
        services.AddSingleton(Mock.Of<IDialogService>());
        services.AddSingleton(Mock.Of<IFilePickerService>());
        services.AddSingleton(Mock.Of<ISystemMonitorWidgetHost>());
        services.AddSingleton<AdvancedToolsViewModel>();
        var extensionPreferences = new Mock<IUserPreferencesService>();
        extensionPreferences.Setup(service => service.GetPreferenceAsync(SystemMonitorOptions.PreferenceKey, It.IsAny<SystemMonitorOptions>()))
            .ReturnsAsync(new SystemMonitorOptions());
        extensionPreferences.Setup(service => service.ReadSnapshotAsync())
            .ReturnsAsync(new UserPreferencesSnapshot(new Dictionary<string, object>(), Mock.Of<ILogService>()));
        var monitorStartup = new Mock<ISystemMonitorStartupService>();
        monitorStartup.Setup(service => service.ApplyAsync(It.IsAny<SystemMonitorOptions>()))
            .ReturnsAsync(OperationResult.Succeeded());
        var dispatcher = new ExtensionTestDispatcher();
        services.AddSingleton<IDispatcherService>(dispatcher);
        var network = new Mock<IOptimizationToolsService>();
        network.Setup(service => service.ReadNetworkTuningsAsync()).ReturnsAsync([]);
        services.AddSingleton(network.Object);
        services.AddSingleton(Mock.Of<IInternetSpeedTest>());
        services.AddSingleton(Mock.Of<ISettingApplicationService>());
        var connection = new Mock<IConnectionService>();
        connection.Setup(service => service.ReadAsync()).ReturnsAsync(new ConnectionSnapshot(DateTimeOffset.UnixEpoch, [], [], ""));
        services.AddSingleton(connection.Object);
        var traffic = new Mock<IConnectionTrafficService>();
        traffic.Setup(service => service.ReadHistoryAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectionUsageHistory(DateTimeOffset.UnixEpoch, [], ""));
        traffic.Setup(service => service.SampleAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectionLiveTraffic(DateTimeOffset.UnixEpoch, []));
        services.AddSingleton(traffic.Object);
        services.AddSingleton(Mock.Of<IConnectionHistoryCache>());
        var savedWifi = new Mock<ISavedWifiService>();
        savedWifi.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new SavedWifiSnapshot([], ""));
        services.AddSingleton(savedWifi.Object);
        services.AddTransient<NetworkOptimizationViewModel>();
        services.AddTransient<FeatureOptimizationViewModel>();
        services.AddTransient<ContextMenuViewModel>();
        services.AddTransient<ManagementViewModel>();
        services.AddSingleton(Mock.Of<IFileUsageService>());
        var processMonitor = new Mock<IProcessMonitorService>();
        processMonitor.Setup(service => service.SampleAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessSnapshot(DateTimeOffset.UnixEpoch, []));
        services.AddSingleton(processMonitor.Object);
        services.AddSingleton<ProcessMonitorViewModel>();
        services.AddKeyedTransient<ISystemMonitorService>(typeof(TaskManagerPage), (_, _) =>
        {
            var monitor = new Mock<ISystemMonitorService>();
            monitor.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
                new SystemMonitorSnapshot(DateTimeOffset.UnixEpoch, null, null, null, null, null, [], [], []));
            return monitor.Object;
        });
        services.AddSingleton(Mock.Of<IWindowsVersionService>());
        services.AddSingleton(Mock.Of<IContextMenuService>());
        services.AddSingleton(Mock.Of<IProgramIconSource>());
        services.AddSingleton(Mock.Of<IConfigReviewService>());
        services.AddSingleton(Mock.Of<IEventBus>());
        foreach (var section in OptimizeViewModel.Sections)
            services.AddSingleton(Mock.Of<IOptimizationFeatureViewModel>(feature =>
                feature.ModuleId == section.ModuleId && feature.DisplayName == section.DisplayName));
        foreach (var section in CustomizeViewModel.Sections)
            services.AddSingleton(Mock.Of<ICustomizationFeatureViewModel>(feature =>
                feature.ModuleId == section.ModuleId && feature.DisplayName == section.DisplayName));
        services.AddSingleton<OptimizeViewModel>();
        services.AddSingleton<CustomizeViewModel>();
        services.AddSingleton<ConnectionViewModel>();
        services.AddTransient<SavedWifiViewModel>();
        var preview = new PreviewSettingsSnapshot(false, false);
        services.AddSingleton(new UtilitiesCatalogViewModel(localization.Object, dispatcher));
        services.AddSingleton(provider => new ExtensionsViewModel(extensionPreferences.Object, localization.Object,
            provider.GetRequiredService<ISystemMonitorWidgetHost>(), dispatcher, monitorStartup.Object));
        services.AddSingleton(provider => NotchExtension.CreateForShell(extensionPreferences.Object, localization.Object,
            provider.GetRequiredService<ILogService>(), Mock.Of<INotchStartupService>(), httpClient: null));
        services.AddSingleton(new PreviewSettingsViewModel(localization.Object, () => Task.FromResult(preview),
            (_, _) => Task.FromResult(preview), _ => Task.FromResult(preview), _ => Task.FromResult(preview)));
        services.AddSingleton<Mock<IExperimentalFeatures>>();
        services.AddSingleton(provider => provider.GetRequiredService<Mock<IExperimentalFeatures>>().Object);
        services.AddSingleton(Mock.Of<IApplicationModeService>(mode => mode.CurrentMode == WinOptimizerMode.Normal));
        services.AddSingleton(Mock.Of<ILogService>());
        var startup = new Mock<IStartupOrchestrator>(MockBehavior.Strict);
        startup.Setup(service => service.RunStartupSequenceAsync(It.IsAny<IProgress<string>>(), It.IsAny<IProgress<TaskProgressDetail>>()))
            .ReturnsAsync(new StartupResult());
        startup.Setup(service => service.RunDeferredInitializationAsync()).ReturnsAsync(new StartupResult());
        services.AddSingleton(startup);
        services.AddSingleton(startup.Object);

        var inventory = new Mock<ISystemInformationService>(MockBehavior.Strict);
        SystemInformationSection[] dashboardSections =
        [
                new(SystemInformationCategory.Machine, [new("Example PC",
                    [new("SystemInfo_Field_Manufacturer", new SystemInformationText("Example manufacturer")),
                     new("SystemInfo_Field_Model", new SystemInformationText("Model One")),
                     new("SystemInfo_Field_LogicalProcessors", new SystemInformationNumber(16, SystemInformationUnit.Count))])], null),
                new(SystemInformationCategory.Windows, [new("Example Windows", [])], null),
                new(SystemInformationCategory.Processors, [new("Example processor",
                    [new("SystemInfo_Field_Cores", new SystemInformationNumber(8, SystemInformationUnit.Count)),
                     new("SystemInfo_Field_MaximumClock", new SystemInformationNumber(2500, SystemInformationUnit.Megahertz))])], null),
                new(SystemInformationCategory.Graphics, [new("Example graphics adapter",
                    [new("SystemInfo_Field_DriverVersion", new SystemInformationText("31.0.1"))])], null),
                new(SystemInformationCategory.Volumes, [new(Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'),
                    [new("SystemInfo_Field_Capacity", new SystemInformationNumber(100, SystemInformationUnit.Bytes)),
                     new("SystemInfo_Field_FreeSpace", new SystemInformationNumber(25, SystemInformationUnit.Bytes)),
                     new("SystemInfo_Field_FileSystem", new SystemInformationText("NTFS")),
                     new("SystemInfo_Field_VolumeLabel", new SystemInformationText("Example volume"))])], null),
                new(SystemInformationCategory.Battery, [], null)
        ];
        inventory.Setup(service => service.ReadSectionsAsync(It.IsAny<IReadOnlyCollection<SystemInformationCategory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<SystemInformationCategory> requested, CancellationToken _) =>
                dashboardSections.Where(section => requested.Contains(section.Category)).ToArray());
        services.AddSingleton(inventory);
        services.AddSingleton(inventory.Object);
        var dashboardClock = new Mock<TimeProvider> { CallBase = true };
        dashboardClock.SetupGet(clock => clock.TimestampFrequency).Returns(TimeSpan.TicksPerSecond);
        dashboardClock.Setup(clock => clock.GetTimestamp()).Returns(0L);
        services.AddSingleton(dashboardClock);
        services.AddTransient(provider =>
        {
            var monitor = new Mock<ISystemMonitorService>(MockBehavior.Strict);
            monitor.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SystemMonitorSnapshot(DateTimeOffset.UtcNow, 27, 100, 50, null, null,
                    [new("CPU Package", 54), new("GPU Core", 67)], [], []));
            monitor.Setup(service => service.StopAsync()).Returns(Task.CompletedTask);
            return new DashboardViewModel(inventory.Object, monitor.Object,
                Mock.Of<IInteractiveUserService>(user => user.InteractiveUserName == "Example user"),
                provider.GetRequiredService<ILocalizationService>(), provider.GetRequiredService<ILogService>(),
                provider.GetRequiredService<IApplicationModeService>(), dashboardClock.Object);
        });
        services.AddSingleton<WindowsStatusViewModel>(provider =>
        {
            var servicing = new Mock<IWindowsServicingService>(MockBehavior.Strict);
            servicing.Setup(service => service.HasPendingRepairAsync()).ReturnsAsync(false);
            return new WindowsStatusViewModel(servicing.Object, Mock.Of<IDialogService>(),
                provider.GetRequiredService<ILocalizationService>(), provider.GetRequiredService<IApplicationModeService>(),
                new ExtensionTestDispatcher(), Mock.Of<ITaskProgressService>());
        });
    }).Build();
    private Window? _window;
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        InitializeShellResources();
        UnhandledException += (_, error) => Finish(error.Exception.ToString());
        var content = new Grid();
        _window = new Window { Content = content };
        var deadline = _window.DispatcherQueue.CreateTimer(); deadline.Interval = TimeSpan.FromSeconds(all ? 300 : 60);
        deadline.Tick += (_, _) => Finish("Startup tests timed out."); deadline.Start();
        content.Loaded += async (_, _) =>
        {
            try
            {
                if (all)
                {
                    var suite = typeof(NativeTestCases).Assembly.GetTypes()
                        .Where(type => !type.IsAbstract && type.GetMethods().Any(method => method.IsDefined(typeof(Xunit.FactAttribute), true)))
                        .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();
                    var total = await NativeTestCases.RunAsync(suite);
                    if (total == 0) throw new InvalidOperationException("No WinUI tests discovered.");
                    Finish($"PASS: {total} WinUI cases across {suite.Length} test classes.", true);
                    return;
                }
                var count = await NativeTestCases.RunAsync(typeof(PowerOptimizationsViewModelTests), typeof(TaskProgressViewModelTests), typeof(UpdateCheckViewModelTests), typeof(MainWindowViewModelTests), typeof(ApplicationInfoViewModelTests), typeof(SupportEntryPointTests), typeof(EnvironmentEditorViewModelTests), typeof(UninstallBackupsViewModelTests), typeof(ApplicationCloseServiceTests), typeof(CustomIconTests), typeof(SettingViewModelFactoryTests), typeof(TechnicalDetailsManagerTests), typeof(StartupOrchestratorTests), typeof(StartupPresentationTests), typeof(WindowSizeManagerTests), typeof(CleanerProgressReporterTests), typeof(CleanerViewModelTests), typeof(DriversViewModelTests), typeof(WimStep4IsoViewModelTests), typeof(WimWorkflowRegressionTests), typeof(WimStep1ViewModelTests), typeof(WimStep2XmlViewModelTests), typeof(WimStep3DriversViewModelTests), typeof(WimImageFormatViewModelTests), typeof(WimUtilViewModelTests), typeof(SectionNavigationTests), typeof(NavigationRouterTests), typeof(SavedWifiViewModelTests), typeof(SavedWifiPageTests), typeof(SettingsPageTests));
                count += await NativeTestCases.RunAsync(typeof(SidebarPreferencesViewModelTests), typeof(AppColorPreferencesViewModelTests),
                    typeof(SettingsViewModelTests), typeof(SettingApplicationViewModelTests), typeof(SettingItemViewModelTests),
                    typeof(HostsEditorViewModelTests), typeof(UtilityViewModelTests), typeof(ExtensionApplicationLifetimeTests),
                    typeof(SystemMonitorWidgetHostTests), typeof(ExperimentalFeaturesPageTests), typeof(SystemInformationViewModelTests),
                    typeof(EventsCleanupViewModelTests));
                Finish($"PASS: {count} startup, native first-frame and navigation cases. Fake OS boundaries only.", true);
            }
            catch (Exception ex) { Finish(ex.ToString()); }
        };
        _window.Activate();
    }
    private void Finish(string message, bool passed = false)
    {
        File.WriteAllText(resultPath, message); Console.WriteLine(message); Environment.Exit(passed ? 0 : 1);
    }
}
