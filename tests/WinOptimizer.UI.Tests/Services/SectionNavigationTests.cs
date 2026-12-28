using System.Collections.ObjectModel;
using FluentIcons.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Moq;
using WinOptimizer.Core.Features.Common.Events;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.UI.Features.Common.Controls;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Models;
using WinOptimizer.UI.Features.Management;
using WinOptimizer.UI.Features.Optimize.ViewModels;
using WinOptimizer.UI.Helpers;
using WinOptimizer.UI.Tests.Helpers;
using Xunit;

namespace WinOptimizer.UI.Tests.Services;

/// <summary>Exercises section history and shell routing on a real WinUI Frame with fake settings.</summary>
public sealed class SectionNavigationTests
{
    [Fact]
    public async Task OverviewGridWrapsCategoriesAndShortcutsTogetherAndExposesNavigation()
    {
        var frame = new Frame();
        var window = new Window { Content = frame };
        try
        {
            frame.Navigate(typeof(NavigationSectionPage));
            var page = Assert.IsType<NavigationSectionPage>(frame.Content);
            var catalog = Assert.IsType<CatalogPageView>(page.Sections.FindName("Catalog"));
            var panel = Assert.IsType<UniformWrapPanel>(catalog.FindName("CardGrid"));
            window.Activate();
            await StartupUiCoordinator.RunAfterFirstRenderAsync(page, () => Task.CompletedTask);
            var cards = panel.Children.Cast<NavigationCard>().ToArray();
            Assert.Equal(3, cards.Length);
            Assert.All(cards, card => Assert.True(card.IsTile));
            Assert.Equal("Extra tool", cards[2].Title);

            panel.Width = 960;
            page.UpdateLayout();
            var first = cards[0].TransformToVisual(panel).TransformPoint(default);
            var last = cards[2].TransformToVisual(panel).TransformPoint(default);
            Assert.Equal(first.Y, last.Y, 0.5);
            Assert.Equal(panel.ActualWidth, last.X + cards[2].ActualWidth, 0.5);
            var icon = Assert.IsType<Border>(cards[0].FindName("IconTile"));
            var title = Assert.IsType<TextBlock>(cards[0].FindName("CardTitle"));
            var chevron = Assert.IsType<FontIcon>(cards[0].FindName("Chevron"));
            var iconPosition = icon.TransformToVisual(cards[0]).TransformPoint(default);
            var titlePosition = title.TransformToVisual(cards[0]).TransformPoint(default);
            var chevronPosition = chevron.TransformToVisual(cards[0]).TransformPoint(default);
            Assert.True(titlePosition.Y >= iconPosition.Y + icon.ActualHeight);
            Assert.Equal(cards[0].ActualWidth - iconPosition.X, chevronPosition.X + chevron.ActualWidth, 1d);

            panel.Width = 460;
            page.UpdateLayout();
            var second = cards[1].TransformToVisual(panel).TransformPoint(default);
            Assert.Equal(first.X, second.X, 0.5);
            Assert.Equal(cards[0].ActualHeight + 12, second.Y, 0.5);
            Assert.Equal(panel.ActualWidth, cards[1].ActualWidth, 0.5);

            var nativeCard = Assert.IsType<CommunityToolkit.WinUI.Controls.SettingsCard>(cards[0].FindName("Card"));
            var peer = new CommunityToolkit.WinUI.Controls.SettingsCardAutomationPeer(nativeCard);
            Assert.True(nativeCard.IsTabStop);
            Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
            Assert.Equal(cards[0].Title, peer.GetName());
            Assert.NotNull(peer.GetPattern(PatternInterface.Invoke));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void RepairSidebarButtonOpensServicingAndStaysSelectedInHistory()
    {
        var router = new NavigationRouter(null, null, new ExtensionTestDispatcher());
        var sidebar = new NavSidebar();
        var frame = new Frame();
        sidebar.ItemClicked += (_, e) => router.NavigateToPage(frame, e.NavigationTag?.ToString());
        frame.Navigated += (_, e) => sidebar.SelectedTag = router.GetTagForCurrentPage(e.SourcePageType);
        frame.Navigate(typeof(NavigationOtherPage));

        var repair = Assert.IsType<NavButton>(sidebar.GetButton("Repair"));
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(new NavButtonAutomationPeer(repair).GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        Assert.IsType<WindowsStatusPage>(frame.Content);
        Assert.Equal("Repair", sidebar.SelectedTag);
        Assert.True(repair.IsSelected);
        invoke.Invoke();
        Assert.Single(frame.BackStack);

        frame.GoBack();
        Assert.False(repair.IsSelected);
        frame.GoForward();
        Assert.IsType<WindowsStatusPage>(frame.Content);
        Assert.True(repair.IsSelected);
    }

    [Fact]
    public void BackReturnsToSectionOverviewAndForwardRestoresTheDetail()
    {
        var frame = new Frame();
        frame.Navigate(typeof(NavigationOtherPage));
        frame.Navigate(typeof(NavigationSectionPage));
        var page = Assert.IsType<NavigationSectionPage>(frame.Content);
        NavigationRouter.NavigateWithinSection(frame, new SectionPageNavigation("First"));
        Assert.True(page.IsInDetailPage);
        Assert.Equal(2, frame.BackStack.Count);

        frame.GoBack();
        Assert.Same(page, frame.Content);
        Assert.False(page.IsInDetailPage);
        Assert.True(frame.CanGoForward);
        NavigationRouter.NavigateWithinSection(frame);
        Assert.True(frame.CanGoForward);
        frame.GoForward();
        Assert.True(page.IsInDetailPage);
        Assert.Equal("First", page.ViewModel.CurrentSectionKey);
        frame.GoBack();
        frame.GoBack();
        Assert.IsType<NavigationOtherPage>(frame.Content);
    }

    [Fact]
    public void ReturningHomeRecordsTheOverviewAndRepeatedHomeClicksPreserveHistory()
    {
        var frame = new Frame();
        frame.Navigate(typeof(NavigationSectionPage));
        var page = Assert.IsType<NavigationSectionPage>(frame.Content);
        NavigationRouter.NavigateWithinSection(frame);
        Assert.Empty(frame.BackStack);
        NavigationRouter.NavigateWithinSection(frame, new SectionPageNavigation("Second"));
        NavigationRouter.NavigateWithinSection(frame);
        Assert.False(page.IsInDetailPage);
        Assert.Equal(2, frame.BackStack.Count);
        NavigationRouter.NavigateWithinSection(frame);
        Assert.Equal(2, frame.BackStack.Count);
        frame.GoBack();
        Assert.Equal("Second", page.ViewModel.CurrentSectionKey);
        frame.GoForward();
        Assert.False(page.IsInDetailPage);
    }

    [Fact]
    public void SearchDestinationsSurviveForwardAndCachedReentryFromAnotherSection()
    {
        var frame = new Frame();
        frame.Navigate(typeof(NavigationSectionPage));
        var page = Assert.IsType<NavigationSectionPage>(frame.Content);
        NavigationRouter.NavigateWithinSection(frame, new SectionPageNavigation("First",
            new SettingDefinition
            {
                Id = "taskbar", Name = "Taskbar", Description = ""
            }));
        Assert.Equal("taskbar setting", NavigationDetailPage.LastParameter);
        frame.Navigate(typeof(NavigationOtherPage));
        frame.GoBack();
        Assert.Same(page, frame.Content);
        Assert.Equal("First", page.ViewModel.CurrentSectionKey);
        Assert.Equal("taskbar setting", NavigationDetailPage.LastParameter);
        frame.GoBack();
        Assert.False(page.IsInDetailPage);
        NavigationRouter.NavigateWithinSection(frame, new SectionPageNavigation("Second"));
        Assert.Equal("Second", page.ViewModel.CurrentSectionKey);
        Assert.False(frame.CanGoForward);
    }
}

/// <summary>Hosts the production section control and navigation owner with synthetic feature boundaries.</summary>
public sealed partial class NavigationSectionPage : Page, ISectionNavigationPage
{
    public SectionPageView Sections { get; } = new();
    public ISectionPageViewModel ViewModel { get; }
    public bool IsInDetailPage => ViewModel.IsInDetailPage;

    public NavigationSectionPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
        var model = new Mock<ISectionPageViewModel>();
        model.SetupProperty(vm => vm.CurrentSectionKey, "Overview");
        model.SetupGet(vm => vm.IsInDetailPage).Returns(() => model.Object.CurrentSectionKey != "Overview");
        model.SetupGet(vm => vm.IsNotLoading).Returns(true);
        model.SetupGet(vm => vm.SearchText).Returns("");
        model.Setup(vm => vm.InitializeAsync()).Returns(Task.CompletedTask);
        var feature = new Mock<ISettingsFeatureViewModel>();
        feature.SetupGet(vm => vm.DisplayName).Returns("Category");
        feature.SetupGet(vm => vm.Settings).Returns(new ObservableCollection<SettingItemViewModel>());
        model.Setup(vm => vm.GetSectionViewModel(It.IsAny<string>())).Returns(feature.Object);
        ViewModel = model.Object;
        var localization = new Mock<ILocalizationService>();
        localization.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => key);
        localization.Setup(service => service.GetString("Setting_taskbar_Name")).Returns("taskbar setting");
        var routes = new[] { "First", "Second" }.Select((key, index) =>
        {
            var section = new Mock<ISectionInfo>();
            section.SetupGet(item => item.Key).Returns(key);
            section.SetupGet(item => item.ModuleId).Returns(key);
            section.SetupGet(item => item.IconGlyphKey).Returns("UpdateIconSymbol");
            return new SectionPageRoute(section.Object,
                index == 0 ? typeof(NavigationDetailPage) : typeof(NavigationSecondDetailPage));
        });
        Sections.OverviewCards.Add(new NavigationCard { IsTile = true, Title = "Extra tool" });
        Sections.Configure(ViewModel, routes, Icon.Settings, localization.Object,
            new Mock<IConfigReviewService>().Object, new Mock<IEventBus>().Object,
            destination => NavigationRouter.NavigateWithinSection(Frame, destination));
        Content = Sections;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e) =>
        await Sections.ActivateAsync(e.Parameter as SectionPageNavigation);

    protected override void OnNavigatedFrom(NavigationEventArgs e) => Sections.Deactivate();
}

/// <summary>Represents another sidebar section without OS calls.</summary>
public sealed partial class NavigationOtherPage : Page
{
    public NavigationOtherPage() => InitializeComponent();
}

/// <summary>Captures the search parameter passed to a detail by the production section control.</summary>
public sealed partial class NavigationDetailPage : Page
{
    public NavigationDetailPage() => InitializeComponent();
    public static object? LastParameter { get; private set; }
    protected override void OnNavigatedTo(NavigationEventArgs e) => LastParameter = e.Parameter;
}

/// <summary>Provides an independent second category for history branching checks.</summary>
public sealed partial class NavigationSecondDetailPage : Page
{
    public NavigationSecondDetailPage() => InitializeComponent();
}
