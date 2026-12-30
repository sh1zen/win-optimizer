using Moq;
using DeskMole.Core.Features.Common.Constants;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.UI.Features.AdvancedTools;
using DeskMole.UI.Features.Cleaner;
using DeskMole.UI.Features.Extensions;
using DeskMole.UI.Features.Extensions.Notch;
using DeskMole.UI.Features.Extensions.Preview;
using DeskMole.UI.Features.Optimize.Pages;
using DeskMole.UI.Features.Restore;
using DeskMole.UI.Features.SystemInformation;
using DeskMole.UI.Features.Utilities;
using DeskMole.UI.Features.Management;
using DeskMole.UI.Features.SoftwareApps;
using DeskMole.UI.Features.Common.Interfaces;
using DeskMole.UI.Helpers;
using DeskMole.UI.Tests.Helpers;
using Xunit;

namespace DeskMole.UI.Tests.ViewModels;

/// <summary>Exercises policies shared by sidebar navigation and the native Frame journal.</summary>
public sealed class NavigationRouterTests
{
    [Fact]
    public void DetailAndResultPagesKeepTheirOwningSidebarSectionSelected()
    {
        var router = new NavigationRouter(null, null, new ExtensionTestDispatcher());
        Assert.Equal("Cleaner", router.GetTagForCurrentPage(typeof(CleanerResultsPage)));
        Assert.Equal("Repair", router.GetTagForCurrentPage(typeof(WindowsStatusResultsPage)));
        Assert.Equal("Cleaner", router.GetTagForCurrentPage(typeof(EventsCleanupPage)));
        Assert.Equal("TimeMachine", router.GetTagForCurrentPage(typeof(DeskMole.UI.Features.TimeMachine.TimeMachinePage)));
        Assert.Equal("Security", router.GetTagForCurrentPage(typeof(DeskMole.UI.Features.Security.SecurityPage)));
        Assert.Equal("Customize", router.GetTagForCurrentPage(typeof(DeskMole.UI.Features.Customize.Pages.ContextMenuCustomizePage)));
        foreach (var page in new[] { typeof(NetworkOptimizePage), typeof(ConnectionPage), typeof(SavedWifiPage) })
            Assert.Equal("Internet", router.GetTagForCurrentPage(page));
        Assert.Equal("Optimize", router.GetTagForCurrentPage(typeof(FeaturesOptimizePage)));
        Assert.Equal("AdvancedTools", router.GetTagForCurrentPage(typeof(RestorePage)));
        Assert.Equal("AdvancedTools", router.GetTagForCurrentPage(typeof(SystemInformationPage)));
        foreach (var page in new[] { typeof(UtilitiesPage), typeof(SystemMonitorSettingsPage), typeof(NotchSettingsPage), typeof(NotchSysInfoPage), typeof(PreviewPage) })
            Assert.Equal("Functionalities", router.GetTagForCurrentPage(page));
        Assert.Equal("TaskManager", router.GetTagForCurrentPage(typeof(TaskManagerPage)));
        foreach (var page in new[] { typeof(ManagementPage), typeof(EnvironmentEditorPage), typeof(HostsEditorPage), typeof(BatteryChargePage), typeof(AutorunsPage) })
            Assert.Equal("Management", router.GetTagForCurrentPage(page));
        Assert.Null(router.GetTagForCurrentPage(null));
        Assert.Null(router.GetTagForCurrentPage(typeof(NavigationRouterTests)));
    }

    [Fact]
    public void ReviewPolicyAppliesToHistoryDestinationsAndReevaluatesWhenReviewEnds()
    {
        var review = new Mock<IConfigReviewService>();
        review.SetupGet(service => service.IsInReviewMode).Returns(true);
        var router = new NavigationRouter(review.Object, null, new ExtensionTestDispatcher());
        Assert.False(router.CanNavigateTo(null));
        Assert.False(router.CanNavigateTo(typeof(AdvancedToolsPage)));
        Assert.True(router.CanNavigateTo(typeof(SoftwareAppsPage)));
        Assert.True(router.CanNavigateTo(typeof(SystemMonitorSettingsPage)));
        review.SetupGet(service => service.IsInReviewMode).Returns(false);
        Assert.True(router.CanNavigateTo(typeof(AdvancedToolsPage)));
    }

    [Fact]
    public void CompletedSoftwareAppsVisitsTrackReviewFeaturesAndDispatchBadgeUpdates()
    {
        var review = new Mock<IConfigReviewService>();
        review.SetupGet(service => service.IsInReviewMode).Returns(true);
        var badges = new Mock<INavBadgeService>();
        Action? changed = null;
        badges.Setup(service => service.SubscribeToSoftwareAppsChanges(It.IsAny<Action>()))
            .Callback<Action>(callback => changed = callback);
        var router = new NavigationRouter(review.Object, badges.Object, new ExtensionTestDispatcher());
        var updates = 0;
        router.OnNavigated(typeof(SystemMonitorSettingsPage), () => updates++);
        review.Verify(service => service.MarkFeatureVisited(It.IsAny<string>()), Times.Never);
        router.OnNavigated(typeof(SoftwareAppsPage), () => updates++);
        review.Verify(service => service.MarkFeatureVisited(FeatureIds.WindowsApps), Times.Once);
        review.Verify(service => service.MarkFeatureVisited(FeatureIds.ExternalApps), Times.Once);
        Assert.NotNull(changed);
        changed();
        Assert.Equal(1, updates);
        review.SetupGet(service => service.IsInReviewMode).Returns(false);
        router.OnNavigated(typeof(SoftwareAppsPage), () => updates++);
        review.Verify(service => service.MarkFeatureVisited(FeatureIds.WindowsApps), Times.Once);
        badges.Verify(service => service.SubscribeToSoftwareAppsChanges(It.IsAny<Action>()), Times.Once);
    }
}
