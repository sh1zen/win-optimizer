using WinOptimizer.Application.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.AdvancedTools.Interfaces;
using WinOptimizer.UI.Features.AdvancedTools.Services;
using WinOptimizer.UI.Features.AdvancedTools.ViewModels;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Models;
using WinOptimizer.UI.Features.Common.Services;
using WinOptimizer.UI.Features.Common.ViewModels;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Customize.ViewModels;
using WinOptimizer.UI.Features.Optimize;
using WinOptimizer.UI.Features.Optimize.Interfaces;
using WinOptimizer.UI.Features.Optimize.ViewModels;
using WinOptimizer.UI.Features.Settings.ViewModels;
using WinOptimizer.UI.Features.SoftwareApps.Services;
using WinOptimizer.UI.Features.SoftwareApps.ViewModels;
using WinOptimizer.UI.ViewModels;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.UI.Features.Extensions;
using WinOptimizer.UI.Features.Extensions.Notch;
using WinOptimizer.Core.Features.SystemInformation.Interfaces;
using WinOptimizer.Infrastructure.Features.Extensions;
using WinOptimizer.UI.Features.Dashboard;
using WinOptimizer.UI.Features.Benchmark;

namespace WinOptimizer.UI.Features.Common.Extensions.DI;

/// <summary>
/// Extension methods for registering UI-specific services.
/// </summary>
public static class UIServicesExtensions
{
    /// <summary>
    /// Registers UI-specific services for the win-optimizer WinUI 3 application.
    /// </summary>
    /// <param name="services">The service collection to configure</param>
    /// <returns>The service collection for method chaining</returns>
    public static IServiceCollection AddUIServices(this IServiceCollection services, bool desktopWidgetHost = false)
    {
        // Dispatcher Service (Singleton - UI thread dispatching)
        // Requires late initialization in MainWindow.xaml.cs after window creation
        services.AddSingleton<IDispatcherService, DispatcherService>();
        services.AddSingleton<ScanCancellationNotifications>();
        services.AddSingleton<IScanCancellationNotifications>(provider => provider.GetRequiredService<ScanCancellationNotifications>());

        // Main Window Provider (Singleton - Abstracts static App.MainWindow access)
        services.AddSingleton<IMainWindowProvider, MainWindowProvider>();

        // Resource Service (Singleton - Abstracts XAML Microsoft.UI.Xaml.Application.Current.Resources access)
        services.AddSingleton<IResourceService, ResourceService>();

        // Theme Service (Singleton - Application-wide theme management)
        services.AddSingleton<IThemeService, ThemeService>();

        // Dialog Service (Singleton - ContentDialog management with queuing)
        // Requires XamlRoot to be set by MainWindow after content is loaded
        services.AddSingleton<IDialogService, DialogService>();

        // File Picker Service (Singleton - Wraps Win32FileDialogHelper via IMainWindowProvider)
        services.AddSingleton<FilePickerService>();
        services.AddSingleton<IFilePickerService>(sp => sp.GetRequiredService<FilePickerService>());

        // Selected Apps Provider (Singleton - Bridges WIM feature to SoftwareApps feature)
        services.AddSingleton<ISelectedAppsProvider, SelectedAppsProvider>();

        // Application Close Service (Singleton - Confirms active operations and shuts down)
        services.AddSingleton<IApplicationCloseService, ApplicationCloseService>();

        // Startup Notification Service (Singleton - Shows backup notification after startup)
        services.AddSingleton<IStartupNotificationService, StartupNotificationService>();

        // Startup Orchestrator (Singleton - Orchestrates startup phases for testability)
        services.AddSingleton<IStartupOrchestrator, StartupOrchestrator>();

        // Windows Version Filter Service (Singleton - Filter state, persistence, review mode)

        // Presentation adapters for the application configuration workflows
        services.AddSingleton<IConfigurationFilePicker>(sp => sp.GetRequiredService<FilePickerService>());
        services.AddSingleton<IConfigurationAppSource, ConfigurationAppSource>();
        services.AddSingleton<IConfigAppSelectionService, ConfigAppSelectionService>();

        // Config Import Overlay Service
        services.AddSingleton<IConfigImportOverlayService, ConfigImportOverlayService>();

        // Nav Badge Service (Singleton - Computes nav badge state during review mode)
        services.AddSingleton<INavBadgeService, NavBadgeService>();

        // Regedit Launcher (Singleton - Opens regedit at registry paths)
        services.AddSingleton<IRegeditLauncher, WinOptimizer.UI.Features.Common.Utilities.RegeditLauncher>();

        // Setting Localization Service (Singleton - Localizes setting definitions)
        services.AddSingleton<ISettingLocalizationService, SettingLocalizationService>();

        // Setting Review Diff Applier (Singleton - Applies review diffs to ViewModels)
        services.AddSingleton<ISettingReviewDiffApplier, SettingReviewDiffApplier>();

        // Review Mode ViewModel Coordinator (Singleton - abstracts concrete ViewModel dependencies)
        services.AddSingleton<IReviewModeViewModelCoordinator, ReviewModeViewModelCoordinator>();

        // Setting ViewModel Dependencies (parameter object grouping pass-through deps for SettingItemViewModel)
        services.AddSingleton<SettingViewModelDependencies>();

        // Setting ViewModel Enricher (hardware detection, cross-group info, review diff)
        services.AddSingleton<ISettingViewModelEnricher, SettingViewModelEnricher>();

        // Setting ViewModel Factory (Singleton - Creates fully-configured setting ViewModels)
        services.AddSingleton<ISettingViewModelFactory, SettingViewModelFactory>();

        // Setting Preparation Pipeline (filters and localizes settings for a feature module)
        services.AddSingleton<ISettingPreparationPipeline, SettingPreparationPipeline>();

        // Settings Loading Service (Singleton - Orchestrates setting loading and refresh)
        services.AddSingleton<Features.Common.Interfaces.ISettingsLoadingService, SettingsLoadingService>();

        // MainWindow child ViewModels (Singleton - composed into MainWindowViewModel)
        services.AddSingleton<TaskProgressViewModel>();
        services.AddSingleton<UpdateCheckViewModel>();

        // MainWindow ViewModel (Singleton - one main window)
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Security.SecurityViewModel>();

        // Application information and help actions
        services.AddSingleton<ApplicationInfoViewModel>();

        // Settings ViewModels
        services.AddTransient<SettingsViewModel>();
        services.AddSingleton<ApplicationStartupViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.TimeMachine.TimeMachineViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.Settings.ViewModels.LogsAndHistoryViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Settings.ViewModels.UpdatePreferencesViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Settings.ViewModels.SidebarPreferencesViewModel>();
        services.AddSingleton(_ => Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries
            .OfType<WinOptimizer.UI.Features.Common.Resources.AppColorResources>().Single());
        services.AddSingleton<WinOptimizer.UI.Features.Settings.ViewModels.AppColorPreferencesViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.Restore.ViewModels.RestoreViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Cleaner.ViewModels.CleanerSettingsViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Cleaner.ViewModels.CleanerViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Drivers.ViewModels.DriverSettingsViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.Drivers.ViewModels.DriversViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.SystemInformation.ViewModels.SystemInformationViewModel>();
        services.AddSingleton<ProgramSearchService>();
        services.AddTransient<BenchmarkViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Disks.DiskToolSessions>();
        services.AddTransient(provider => new DashboardViewModel(
            provider.GetRequiredService<ISystemInformationService>(), WindowsSystemMonitorService.CreateDashboardMonitor(),
            provider.GetRequiredService<IInteractiveUserService>(), provider.GetRequiredService<ILocalizationService>(),
            provider.GetRequiredService<ILogService>(), provider.GetRequiredService<IApplicationModeService>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<Func<WinOptimizer.UI.Features.Extensions.ViewModels.SystemMonitorReadingsViewModel, WinOptimizer.UI.Features.Extensions.ISystemMonitorWindow>>(
            _ => readings => new WinOptimizer.UI.Features.Extensions.SystemMonitorWindow(readings));
        if (desktopWidgetHost)
        {
            services.AddSingleton<ISystemMonitorWidgetHost, SystemMonitorWidgetHost>();
            services.AddSingleton<NotchExtension>();
        }
        else
        {
            services.AddSingleton<ISystemMonitorWidgetHost, CompanionSystemMonitorHost>();
            services.AddSingleton(sp => NotchExtension.CreateForShell(sp.GetRequiredService<IUserPreferencesService>(),
                sp.GetRequiredService<ILocalizationService>(), sp.GetRequiredService<ILogService>(),
                sp.GetRequiredService<INotchStartupService>(), sp.GetService<HttpClient>()));
        }
        services.AddSingleton<WinOptimizer.UI.Features.Extensions.ViewModels.ExtensionsViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Extensions.Preview.PreviewSettingsViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Utilities.ViewModels.UtilitiesCatalogViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Management.ViewModels.ManagementViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Management.ViewModels.EventsCleanupViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Management.ViewModels.WindowsStatusViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Management.ViewModels.AutorunsViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Management.ViewModels.ProcessMonitorViewModel>();
        services.AddKeyedTransient<ISystemMonitorService>(typeof(WinOptimizer.UI.Features.Management.TaskManagerPage),
            (_, _) => WindowsSystemMonitorService.CreatePerformanceMonitor());
        services.AddSingleton<WinOptimizer.UI.Features.Utilities.ViewModels.EnvironmentEditorViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Utilities.ViewModels.HostsEditorViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Utilities.ViewModels.BatteryChargeViewModel>();
        services.AddSingleton<WinOptimizer.UI.Features.Utilities.ViewModels.ConnectionViewModel>();
        services.AddTransient<WinOptimizer.UI.Features.Utilities.ViewModels.SavedWifiViewModel>();

        // Optimize ViewModels (Singleton for state preservation during inner navigation)
        // Child VMs registered as IOptimizationFeatureViewModel so OptimizeViewModel
        // receives them via IEnumerable<IOptimizationFeatureViewModel> injection.
        services.AddSingleton<OptimizeViewModel>();
        services.AddSingleton<NetworkOptimizationViewModel>();
        services.AddSingleton<FeatureOptimizationViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, SoundOptimizationsViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, UpdateOptimizationsViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, NotificationOptimizationsViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, PrivacyOptimizationsViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, PowerOptimizationsViewModel>();
        services.AddSingleton<IOptimizationFeatureViewModel, GamingOptimizationsViewModel>();

        // Customize ViewModels (Singleton for state preservation during inner navigation)
        // Child VMs registered as ICustomizationFeatureViewModel so CustomizeViewModel
        // receives them via IEnumerable<ICustomizationFeatureViewModel> injection.
        services.AddSingleton<CustomizeViewModel>();
        services.AddSingleton<ContextMenuViewModel>();
        services.AddSingleton<IProgramIconSource, WinOptimizer.UI.Features.Customize.Services.ProgramIconSource>();
        services.AddSingleton<ICustomizationFeatureViewModel, ExplorerCustomizationsViewModel>();
        services.AddSingleton<ICustomizationFeatureViewModel, StartMenuCustomizationsViewModel>();
        services.AddSingleton<ICustomizationFeatureViewModel, TaskbarCustomizationsViewModel>();
        services.AddSingleton<ICustomizationFeatureViewModel, WindowsThemeCustomizationsViewModel>();

        // AdvancedTools ViewModels
        services.AddSingleton<AdvancedToolsViewModel>();
        services.AddSingleton<WimUtilViewModel>();
        services.AddTransient<AutounattendGeneratorViewModel>();

        // AdvancedTools Services
        services.AddSingleton<IAutounattendXmlGeneratorService, AutounattendXmlGeneratorService>();

        // SoftwareApps ViewModels (Singleton - shared between UI and ConfigurationService)
        // Concrete VMs for XAML binding; interface aliases for service-layer decoupling (F-9)
        services.AddSingleton<WindowsAppsViewModel>();
        services.AddSingleton<IWindowsAppsItemsProvider>(sp => sp.GetRequiredService<WindowsAppsViewModel>());
        services.AddSingleton<ExternalAppsViewModel>();
        services.AddSingleton<LeftoverAppsViewModel>();
        services.AddSingleton<WinOptimizer.Core.Features.SoftwareApps.Interfaces.IUninstallResidueReview>(sp =>
            new UninstallResidueReview(sp.GetRequiredService<WinOptimizer.Core.Features.SoftwareApps.Interfaces.IUninstallResidueService>(),
                sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IDispatcherService>(),
                sp.GetRequiredService<ITaskProgressService>(), sp.GetRequiredService<ILocalizationService>(),
                sp.GetRequiredService<IApplicationModeService>(),
                () => (sp.GetRequiredService<IMainWindowProvider>().MainWindow as MainWindow)?.NavigationFrame
                    ?? throw new InvalidOperationException("The main navigation frame is unavailable."),
                () => (sp.GetRequiredService<IMainWindowProvider>().MainWindow as MainWindow)?.SuspendForUninstall()
                    ?? throw new InvalidOperationException("The main application window is unavailable."),
                sp.GetRequiredService<ScanCancellationNotifications>()));
        services.AddSingleton<IExternalAppsItemsProvider>(sp => sp.GetRequiredService<ExternalAppsViewModel>());
        services.AddSingleton<SoftwareAppsViewModel>();

        return services;
    }
}
