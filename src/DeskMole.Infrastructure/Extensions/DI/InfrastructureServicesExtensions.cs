using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DeskMole.Core.Features.Common.Events;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Infrastructure.Features.Common.Events;
using DeskMole.Infrastructure.Features.Common.EventHandlers;
using DeskMole.Infrastructure.Features.Common.Services;
using DeskMole.Core.Features.Utilities;
using DeskMole.Infrastructure.Features.Utilities;
using DeskMole.Infrastructure.Features.Extensions;
using DeskMole.Infrastructure.Features.Hardware;
using DeskMole.Core.Features.Drivers.Interfaces;
using DeskMole.Core.Features.Optimize.Interfaces;
using DeskMole.Infrastructure.Features.Drivers;
using DeskMole.Infrastructure.Features.Disks;
using DeskMole.Infrastructure.Features.Optimize.Services;

namespace DeskMole.Infrastructure.Extensions.DI;

/// <summary>
/// Extension methods for registering infrastructure services.
/// </summary>
public static class InfrastructureServicesExtensions
{
    /// <summary>
    /// Registers infrastructure services for the DeskMole application.
    /// </summary>
    /// <param name="services">The service collection to configure</param>
    /// <returns>The service collection for method chaining</returns>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        // Core Infrastructure Services (Singleton - Cross-cutting concerns)
        services.AddSingleton<IConfigImportState, ConfigImportState>();
        // One domain state owner shared by headless services and the WinUI shell.
        services.AddSingleton<DeskMole.Core.Features.Common.Services.ConfigReviewService>();
        services.AddSingleton<IConfigReviewService>(sp => sp.GetRequiredService<DeskMole.Core.Features.Common.Services.ConfigReviewService>());
        services.AddSingleton<IConfigReviewModeService>(sp => sp.GetRequiredService<DeskMole.Core.Features.Common.Services.ConfigReviewService>());
        services.AddSingleton<IConfigReviewDiffService>(sp => sp.GetRequiredService<DeskMole.Core.Features.Common.Services.ConfigReviewService>());
        services.AddSingleton<IConfigReviewBadgeService>(sp => sp.GetRequiredService<DeskMole.Core.Features.Common.Services.ConfigReviewService>());
        services.AddSingleton<IApplicationModeService>(sp => sp.GetRequiredService<DeskMole.Core.Features.Common.Services.ConfigReviewService>());
        services.AddSingleton<IConsoleProcessExecutor, ProcessExecutor>();
        services.AddSingleton<IProcessExecutor>(sp => sp.GetRequiredService<IConsoleProcessExecutor>());
        services.AddSingleton<IInternetSpeedTest>(_ => new CloudflareInternetSpeedTest(new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseDrainSize = 0,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15)
        }) { Timeout = Timeout.InfiniteTimeSpan }, TimeProvider.System));
        services.AddSingleton<DeskMole.Core.Features.Security.ISecurityBackend, DeskMole.Infrastructure.Features.Security.WindowsSecurityBackend>();
        services.AddSingleton<DeskMole.Core.Features.Security.ISecurityScanService, DeskMole.Core.Features.Security.SecurityScanService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Drivers.DriverPowerShell>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Drivers.IDriverInfInspector, DeskMole.Infrastructure.Features.Drivers.WindowsDriverInfInspector>();
        services.AddSingleton<DeskMole.Core.Features.Drivers.Interfaces.IDriverInventorySource, DeskMole.Infrastructure.Features.Drivers.WindowsDriverInventorySource>();
        HardwareServices.AddServices(services);
        services.AddSingleton<IDriverPackageService, OfficialDriverPackageService>();
        services.AddSingleton<DeskMole.Core.Features.Drivers.Interfaces.IDriverScanService, DeskMole.Core.Features.Drivers.Services.DriverScanService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Drivers.WindowsDriverRemovalBackend>();
        services.AddSingleton<DeskMole.Core.Features.Drivers.Interfaces.IDriverRemovalBackend>(sp =>
            sp.GetRequiredService<DeskMole.Infrastructure.Features.Drivers.WindowsDriverRemovalBackend>());
        services.AddSingleton<DeskMole.Core.Features.Drivers.Interfaces.IDriverRemovalService, DeskMole.Core.Features.Drivers.Services.DriverRemovalService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.CleanerFileScanner>();
        services.AddSingleton<DeskMole.Core.Features.SoftwareApps.Interfaces.IUninstallResidueService,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.UninstallResidueService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.IUninstallRegistryProfiles,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.WindowsUninstallRegistryProfiles>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.IUninstallAccountSessions,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.WindowsUninstallAccountSessions>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.IUninstallPackageSource,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.WindowsUninstallPackageSource>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.IUninstallScanFolders,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.WindowsUninstallScanFolders>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.IUninstallProcessSource,
            DeskMole.Infrastructure.Features.SoftwareApps.Uninstall.WindowsUninstallProcessSource>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerShortcutReader, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerShortcutReader>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerSystemFolders, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerSystemFolders>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerProcessMonitor, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerProcessMonitor>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerBackupVault, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerBackupVault>();
        services.AddSingleton<DeskMole.Core.Features.Cleaner.Interfaces.ICleanerBackupService, DeskMole.Infrastructure.Features.Cleaner.CleanerBackupService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.CleanerRegistryScanner>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerRegistrySessions>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerRegistrySessions>(provider =>
            provider.GetRequiredService<DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerRegistrySessions>());
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerRegistryProfiles, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerRegistryProfiles>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerRegistryHiveAccess, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerRegistryHiveAccess>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.ICleanerRegistryRecovery>(sp => sp.GetRequiredService<DeskMole.Infrastructure.Features.Cleaner.CleanerRegistryScanner>());
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.IRegistryHiveOperations, DeskMole.Infrastructure.Features.Cleaner.WindowsRegistryHiveOperations>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Cleaner.RegistryHiveCompactor>();
        services.AddSingleton<DeskMole.Core.Features.Cleaner.Interfaces.ICleanerBackend, DeskMole.Infrastructure.Features.Cleaner.WindowsCleanerBackend>();
        services.AddSingleton<DeskMole.Core.Features.Cleaner.Interfaces.ICleanerService, DeskMole.Core.Features.Cleaner.Services.CleanerService>();
        services.AddSingleton<ILogService, DeskMole.Core.Features.Common.Services.LogService>();
        services.AddSingleton<IInteractiveUserService, InteractiveUserService>();
        services.AddSingleton<AppDataStorage>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Experimental.IExperimentalFeatureBackend,
            DeskMole.Infrastructure.Features.AdvancedTools.Experimental.WindowsExperimentalFeatureBackend>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Experimental.IExperimentalRecoveryStore,
            DeskMole.Infrastructure.Features.AdvancedTools.Experimental.ExperimentalRecoveryStore>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Experimental.IExperimentalProfileFile,
            DeskMole.Infrastructure.Features.AdvancedTools.Experimental.ExperimentalProfileFile>();
        services.AddSingleton<ISystemInfoProvider, SystemInfoProvider>();
        services.AddSingleton<DeskMole.Infrastructure.Features.SystemInformation.ISystemInformationQuery, DeskMole.Infrastructure.Features.SystemInformation.WindowsSystemInformationQuery>();
        services.AddSingleton<DeskMole.Core.Features.SystemInformation.Interfaces.ISystemInformationService, DeskMole.Infrastructure.Features.SystemInformation.WindowsSystemInformationService>();
        services.AddSingleton<DeskMole.Core.Features.Benchmark.IBenchmarkService, DeskMole.Infrastructure.Features.Benchmark.WindowsBenchmarkService>();
        services.AddSingleton<IShadowCopyCatalog, WindowsShadowCopyCatalog>();
        services.AddSingleton<ShadowVersions>();
        services.AddSingleton<DiskFileDeletion>(_ => new(path => new RestartManagerFileSession(path)));
        services.AddSingleton<DeskMole.Core.Features.Disks.IDiskToolsService, WindowsDiskToolsService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Extensions.HardwareMonitorSensors>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Extensions.ISystemMonitorProbe, DeskMole.Infrastructure.Features.Extensions.WindowsSystemMonitorProbe>();
        services.AddSingleton<DeskMole.Core.Features.Extensions.ISystemMonitorService, DeskMole.Infrastructure.Features.Extensions.WindowsSystemMonitorService>();
        services.AddSingleton<DeskMole.Core.Features.Extensions.ISystemMonitorStartupService, DeskMole.Infrastructure.Features.Extensions.SystemMonitorStartupService>();
        services.AddSingleton<DeskMole.Core.Features.Extensions.INotchStartupService, DeskMole.Infrastructure.Features.Extensions.NotchStartupService>();
        services.AddSingleton<WindowsRegistryService>();
        services.AddSingleton<IWindowsRegistryService>(sp => sp.GetRequiredService<WindowsRegistryService>());
        services.AddSingleton<DeskMole.Infrastructure.Features.Optimize.Services.NetworkTuningOriginalStore>();
        services.AddSingleton<DeskMole.Core.Features.Optimize.Interfaces.IOptimizationToolsService, DeskMole.Infrastructure.Features.Optimize.Services.OptimizationToolsService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Customize.Services.IContextMenuStore, DeskMole.Infrastructure.Features.Customize.Services.WindowsContextMenuStore>();
        services.AddSingleton<DeskMole.Core.Features.Customize.Interfaces.IContextMenuService, DeskMole.Infrastructure.Features.Customize.Services.ContextMenuService>();
        services.AddSingleton<IEnvironmentVariableStore, WindowsEnvironmentVariableStore>();
        services.AddSingleton<IEnvironmentEditorService, EnvironmentEditorService>();
        services.AddSingleton<IHostsEditorService, HostsEditorService>();
        services.AddSingleton<IBatteryWmi, BatteryWmi>();
        services.AddSingleton<BatteryPercentageReader>(WindowsDesktopStatus.ReadBatteryPercentage);
        services.AddSingleton<IBatteryChargeService, BatteryChargeService>();
        services.AddSingleton<IConnectionAdapterSource, WindowsConnectionAdapters>();
        services.AddSingleton<IConnectionService, ConnectionService>();
        services.AddSingleton<ISavedWifiSource, WindowsSavedWifi>();
        services.AddSingleton<ISavedWifiService, SavedWifiService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IEventLogStore, DeskMole.Infrastructure.Features.Management.WindowsEventLogStore>();
        services.AddSingleton<DeskMole.Core.Features.Management.IEventLogCleanupService, DeskMole.Infrastructure.Features.Management.EventLogCleanupService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IWindowsServicingBackend, DeskMole.Infrastructure.Features.Management.WindowsServicingBackend>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IAutorunBackend, DeskMole.Infrastructure.Features.Management.AutorunPowerShellBackend>();
        services.AddSingleton<DeskMole.Core.Features.Management.IAutorunService, DeskMole.Infrastructure.Features.Management.AutorunService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.WindowsProcessPorts>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IProcessMonitorSource, DeskMole.Infrastructure.Features.Management.WindowsProcessSource>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.WindowsProcessFiles>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IProcessOpenFileSource>(sp =>
            sp.GetRequiredService<DeskMole.Infrastructure.Features.Management.WindowsProcessFiles>());
        services.AddSingleton<DeskMole.Core.Features.Management.IFileUsageService, DeskMole.Infrastructure.Features.Management.WindowsFileUsageService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Management.IProcessNetworkSource, DeskMole.Infrastructure.Features.Management.WindowsProcessNetwork>();
        services.AddSingleton<DeskMole.Core.Features.Management.IProcessMonitorService, DeskMole.Infrastructure.Features.Management.ProcessMonitorService>();
        services.AddSingleton<DeskMole.Core.Features.Management.IWindowsServicingService, DeskMole.Infrastructure.Features.Management.WindowsServicingService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IConnectionHistorySource, WindowsConnectionHistory>();
        services.AddSingleton<IConnectionTrafficService, ConnectionTrafficService>();
        services.AddSingleton<IConnectionHistoryCache, ConnectionHistoryCache>();
        // Dependency Manager
        services.AddSingleton<IDependencyManager, DeskMole.Core.Features.Common.Services.DependencyManager>();

        // Windows Services
        services.AddSingleton<IWindowsVersionService, WindowsVersionService>();
        services.AddSingleton<IWindowsUIManagementService, WindowsUIManagementService>();

        // User Preferences Service
        services.AddSingleton<UserPreferencesService>();
        services.AddSingleton<IUserPreferencesService>(sp => sp.GetRequiredService<UserPreferencesService>());

        // New Badge Service (tracks which settings are new in current release)

        // Localization Service
        services.AddSingleton<ILocalizationService, LocalizationService>();

        // Event Bus (Singleton - Message routing)
        services.AddSingleton<IEventBus, EventBus>();

        // Initialization Service
        services.AddSingleton<IInitializationService, DeskMole.Core.Features.Common.Services.InitializationService>();

        // Settings Registry
        services.AddSingleton<IGlobalSettingsRegistry, DeskMole.Core.Features.Common.Services.GlobalSettingsRegistry>();

        // Global Settings Preloader (registers bypassed settings in the global registry)
        services.AddSingleton<IGlobalSettingsPreloader, GlobalSettingsPreloader>();

        // File System Service
        services.AddSingleton<IFileSystemService, FileSystemService>();

        // Power Scheme Operations (P/Invoke wrapper for plan-level power operations)
        services.AddSingleton<IPowerSchemeOperations, PowerSchemeOperations>();

        // User-facing structured change receipts (ChangeHistory.jsonl)
        services.AddSingleton<IChangeHistoryService, ChangeHistoryService>();
        services.AddSingleton<TimeMachineStore>();
        services.AddSingleton<TimeMachineScheduledTasks>();
        services.AddSingleton<TimeMachineService>();
        services.AddSingleton<ITimeMachineRetentionService>(provider => provider.GetRequiredService<TimeMachineService>());

        // System Parameters (wraps User32 SystemParametersInfo P/Invoke)
        services.AddSingleton<ISystemParametersService, SystemParametersService>();

        // PowerShell Runner
        services.AddSingleton<IPowerShellRunner, DeskMole.Infrastructure.Features.Common.Utilities.PowerShellRunner>();

        // Driver Categorizer
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Interfaces.IDriverCategorizer,
            DeskMole.Infrastructure.Features.AdvancedTools.Helpers.DriverCategorizer>();

        // Windows handlers and their dispatchers are composed in Infrastructure.
        services.AddSettingServices();
        services.AddSingleton<ISystemSettingsDiscoveryService, SystemSettingsDiscoveryService>();
        services.AddSingleton<IProcessRestartManager, ProcessRestartManager>();
        services.AddSingleton<IPowerCfgApplier, PowerCfgApplier>();
        services.AddSingleton<ISettingDependencyResolver, SettingDependencyResolver>();
        services.AddSingleton<IRecommendedSettingsApplier, RecommendedSettingsApplier>();
        services.AddSingleton<ISettingOperationExecutor, SettingOperationExecutor>();
        services.AddSingleton<ISettingApplicationService, SettingApplicationService>();

        // ComboBox Services
        services.AddSingleton<IComboBoxSetupService, ComboBoxSetupService>();
        services.AddSingleton<IComboBoxResolver, ComboBoxResolver>();
        services.AddSingleton<IPowerPlanComboBoxService, PowerPlanComboBoxService>();

        // Settings Compatibility
        services.AddSingleton<ICompatibleSettingsRegistry, CompatibleSettingsRegistry>();
        services.AddSingleton<IWindowsCompatibilityFilter, WindowsCompatibilityFilter>();
        services.AddSingleton<IHardwareCompatibilityFilter, HardwareCompatibilityFilter>();
        services.AddSingleton<IHardwareDetectionService, HardwareDetectionService>();

        // Script Services
        services.AddSingleton<IPowerSettingsQueryService, PowerSettingsQueryService>();
        services.AddSingleton<IPowerSettingsValidationService, PowerSettingsValidationService>();

        // System Services
        services.AddSingleton<IScheduledTaskService, ScheduledTaskService>();
        services.AddSingleton<ISystemBackupService, SystemBackupService>();
        services.AddSingleton<ISystemRestoreService, SystemRestoreService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.Common.Interfaces.ISystemRestorePointStore, WindowsRestorePointStore>();
        services.AddSingleton<IVersionService, VersionService>();

        // Script Services
        services.AddSingleton<IRemovalScriptUpdateService, RemovalScriptUpdateService>();

        // Task Progress Service
        services.AddSingleton<ITaskProgressService, TaskProgressService>();

        // Tooltip Services
        services.AddSingleton<ITooltipDataService, TooltipDataService>();
        services.AddSingleton<TooltipRefreshEventHandler>();

        // Configuration Application Bridge (for config import/export)
        services.AddSingleton<IConfigurationApplicationBridgeService, ConfigurationApplicationBridgeService>();

        // Policy Cleanup Service (for Windows Defaults import)
        services.AddSingleton<IPolicyCleanupService, PolicyCleanupService>();

        // Advanced Tools Services — DISM Process Runner (shared utility)
        services.AddSingleton<IDismProcessRunner, DismProcessRunner>();

        // Advanced Tools Services — WIM/ISO decomposed services
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Interfaces.IWimImageService,
            DeskMole.Infrastructure.Features.AdvancedTools.Services.WimImageService>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Interfaces.IOscdimgToolManager,
            DeskMole.Infrastructure.Features.AdvancedTools.Services.OscdimgToolManager>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Interfaces.IIsoService,
            DeskMole.Infrastructure.Features.AdvancedTools.Services.IsoService>();
        services.AddSingleton<DeskMole.Core.Features.AdvancedTools.Interfaces.IWimCustomizationService,
            DeskMole.Infrastructure.Features.AdvancedTools.Services.WimCustomizationService>();
        services.AddSingleton<DeskMole.Infrastructure.Features.AdvancedTools.Services.AutounattendScriptBuilder>();

        // Http Client
        services.TryAddSingleton<System.Net.Http.HttpClient>();

        return services;
    }
}
