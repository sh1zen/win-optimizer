using Microsoft.UI.Xaml.Controls;
using DeskMole.Core.Features.Common.Constants;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Services;
using DeskMole.UI.Features.AdvancedTools;
using DeskMole.UI.Features.Benchmark;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Features.Customize;
using DeskMole.UI.Features.Optimize;
using DeskMole.UI.Features.Optimize.Pages;
using DeskMole.UI.Features.Settings;
using DeskMole.UI.Features.Restore;
using DeskMole.UI.Features.Cleaner;
using DeskMole.UI.Features.Disks;
using DeskMole.UI.Features.Drivers;
using DeskMole.UI.Features.SystemInformation;
using DeskMole.UI.Features.Extensions;
using DeskMole.UI.Features.Extensions.Notch;
using DeskMole.UI.Features.Extensions.Preview;
using DeskMole.UI.Features.Utilities;
using DeskMole.UI.Features.Management;
using DeskMole.UI.Features.SoftwareApps;
using DeskMole.UI.Features.Dashboard;

namespace DeskMole.UI.Helpers;

/// <summary>
/// Handles page navigation routing, tag-to-Type mapping, and review mode feature tracking.
/// Extracted from MainWindow to reduce code-behind complexity.
/// </summary>
internal sealed class NavigationRouter
{
    public const string DashboardTag = "Dashboard";

    private readonly IConfigReviewService? _configReviewService;
    private readonly INavBadgeService? _navBadgeService;
    private readonly IDispatcherService _dispatcher;

    private static readonly Dictionary<string, Type> TagToPageType = new()
    {
        [DashboardTag] = typeof(DashboardPage),
        ["Settings"] = typeof(SettingsPage),
        ["TimeMachine"] = typeof(DeskMole.UI.Features.TimeMachine.TimeMachinePage),
        ["TaskManager"] = typeof(TaskManagerPage),
        ["Functionalities"] = typeof(UtilitiesPage),
        ["Restore"] = typeof(RestorePage),
        ["Optimize"] = typeof(OptimizePage),
        ["Internet"] = typeof(NetworkOptimizePage),
        ["Cleaner"] = typeof(CleanerPage),
        ["Disks"] = typeof(DisksPage),
        ["Drivers"] = typeof(DriversPage),
        ["SystemInformation"] = typeof(SystemInformationPage),
        ["Management"] = typeof(ManagementPage),
        ["Repair"] = typeof(WindowsStatusPage),
        ["Security"] = typeof(DeskMole.UI.Features.Security.SecurityPage),
        ["EventsCleanup"] = typeof(EventsCleanupPage),
        ["Autoruns"] = typeof(AutorunsPage),
        ["SysMonitor"] = typeof(SystemMonitorSettingsPage),
        ["Notch"] = typeof(NotchSettingsPage),
        ["Customize"] = typeof(CustomizePage),
        ["AdvancedTools"] = typeof(AdvancedToolsPage),
        ["SoftwareApps"] = typeof(SoftwareAppsPage),
    };

    private static readonly Dictionary<string, string> PageTypeNameToTag = new()
    {
        [nameof(DashboardPage)] = DashboardTag,
        [nameof(BenchmarkPage)] = DashboardTag,
        [nameof(SettingsPage)] = "Settings",
        [nameof(DeskMole.UI.Features.TimeMachine.TimeMachinePage)] = "TimeMachine",
        [nameof(TaskManagerPage)] = "TaskManager",
        [nameof(RestorePage)] = "AdvancedTools",
        [nameof(OptimizePage)] = "Optimize",
        [nameof(NetworkOptimizePage)] = "Internet",
        [nameof(ConnectionPage)] = "Internet",
        [nameof(SavedWifiPage)] = "Internet",
        [nameof(FeaturesOptimizePage)] = "Optimize",
        [nameof(CleanerPage)] = "Cleaner",
        [nameof(DisksPage)] = "Disks",
        [nameof(DiskToolPage)] = "Disks",
        [nameof(DiskRecoveryPage)] = "Disks",
        [nameof(DriversPage)] = "Drivers",
        [nameof(SystemInformationPage)] = "AdvancedTools",
        [nameof(UtilitiesPage)] = "Functionalities",
        [nameof(EnvironmentEditorPage)] = "Management",
        [nameof(HostsEditorPage)] = "Management",
        [nameof(BatteryChargePage)] = "Management",
        [nameof(ManagementPage)] = "Management",
        [nameof(WindowsStatusPage)] = "Repair",
        [nameof(WindowsStatusResultsPage)] = "Repair",
        [nameof(DeskMole.UI.Features.Security.SecurityPage)] = "Security",
        [nameof(EventsCleanupPage)] = "Cleaner",
        [nameof(AutorunsPage)] = "Management",
        [nameof(SystemMonitorSettingsPage)] = "Functionalities",
        [nameof(NotchSettingsPage)] = "Functionalities",
        [nameof(NotchSysInfoPage)] = "Functionalities",
        [nameof(PreviewPage)] = "Functionalities",
        [nameof(CleanerResultsPage)] = "Cleaner",
        [nameof(CustomizePage)] = "Customize",
        [nameof(DeskMole.UI.Features.Customize.Pages.ContextMenuCustomizePage)] = "Customize",
        [nameof(AdvancedToolsPage)] = "AdvancedTools",
        [nameof(SoftwareAppsPage)] = "SoftwareApps",
        [nameof(UninstallResiduePage)] = "SoftwareApps",
    };

    public NavigationRouter(
        IConfigReviewService? configReviewService,
        INavBadgeService? navBadgeService,
        IDispatcherService dispatcher)
    {
        _configReviewService = configReviewService;
        _navBadgeService = navBadgeService;
        _dispatcher = dispatcher;
    }

    /// <summary>
    /// Navigates the content frame to the page corresponding to the given tag.
    /// Sidebar destinations open their section overview; repeated overviews do not add entries.
    /// </summary>
    /// <param name="frame">The content frame to navigate.</param>
    /// <param name="tag">The navigation tag (e.g., "SoftwareApps", "Optimize").</param>
    /// <param name="parameter">Optional navigation parameter.</param>
    public void NavigateToPage(Frame frame, string? tag, object? parameter = null)
    {
        StartupLogger.Log("NavigationRouter", $"NavigateToPage called with tag: {tag}");

        if (tag == null || !TagToPageType.TryGetValue(tag, out var pageType))
        {
            StartupLogger.Log("NavigationRouter", $"Skipping navigation - unknown tag: {tag}");
            return;
        }

        StartupLogger.Log("NavigationRouter", $"Resolved page type: {pageType.Name}");

        if (CanNavigateTo(pageType))
        {
            try
            {
                StartupLogger.Log("NavigationRouter", $"Navigating to {pageType.Name}...");
                var result = NavigateToDestination(frame, pageType, parameter);
                StartupLogger.Log("NavigationRouter", $"Navigate result: {result}");

            }
            catch (Exception ex)
            {
                StartupLogger.Log("NavigationRouter", $"Navigation EXCEPTION: {ex}");
            }
        }
        else
        {
            StartupLogger.Log("NavigationRouter", "Skipping navigation - restricted destination");
        }
    }

    /// <summary>Records a nested destination on its owning section's shell entry, retaining native Back/Forward.</summary>
    public static void NavigateWithinSection(Frame frame, object? destination = null)
    {
        NavigateToDestination(frame, frame.CurrentSourcePageType, destination);
    }

    /// <summary>Shares overview reset and duplicate-entry policy between sidebar and nested navigation.</summary>
    internal static bool NavigateToDestination(Frame frame, Type pageType, object? parameter)
    {
        if (frame.CurrentSourcePageType == pageType && parameter == null &&
            frame.Content is not ISectionNavigationPage { IsInDetailPage: true }) return false;
        return frame.Navigate(pageType, parameter);
    }

    /// <summary>Applies the same review restriction to sidebar routes and journal destinations.</summary>
    public bool CanNavigateTo(Type? pageType) => pageType != null &&
        !(_configReviewService?.IsInReviewMode == true && pageType == typeof(AdvancedToolsPage));

    /// <summary>Tracks completed visits equally for new navigation, Back and Forward.</summary>
    public void OnNavigated(Type? pageType, Action applyNavBadges)
    {
        if (pageType != typeof(SoftwareAppsPage) || _configReviewService?.IsInReviewMode != true) return;
        _configReviewService.MarkFeatureVisited(FeatureIds.WindowsApps);
        _configReviewService.MarkFeatureVisited(FeatureIds.ExternalApps);
        _navBadgeService?.SubscribeToSoftwareAppsChanges(() => _dispatcher.RunOnUIThread(applyNavBadges));
    }

    /// <summary>
    /// Gets the navigation tag for the currently displayed page type.
    /// </summary>
    public string? GetTagForCurrentPage(Type? pageType)
    {
        if (pageType == null) return null;
        return PageTypeNameToTag.GetValueOrDefault(pageType.Name);
    }
}
