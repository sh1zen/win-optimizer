using System.ComponentModel;
using FluentIcons.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using WinOptimizer.Core.Features.Common.Events;
using WinOptimizer.Core.Features.Common.Events.Settings;
using WinOptimizer.Core.Features.Common.Events.UI;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Localization;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Models;
using WinOptimizer.UI.Features.Common.ViewModels;

namespace WinOptimizer.UI.Features.Common.Controls;

/// <summary>Supplies settings categories and their navigation to the shared catalog layout.</summary>
public sealed partial class SectionPageView : UserControl
{
    private IConfigReviewService _review = null!;
    private ILocalizationService _localization = null!;
    private IEventBus _events = null!;
    private ISubscriptionToken? _appliedSubscription;
    private ISubscriptionToken? _refreshedSubscription;
    private bool _active;
    private int _activation;
    private bool _refreshQueued;
    private bool _applySearchOnRefresh;
    private Action<SectionPageNavigation?> _navigate = null!;

    public ISectionPageViewModel ViewModel { get; private set; } = null!;
    public IReadOnlyList<SectionNavigationItem> Items { get; private set; } = [];
    public Icon Icon { get; private set; }

    /// <summary>Lets each section owner place shortcuts after its settings categories in the same grid.</summary>
    public UIElementCollection OverviewCards => Catalog.Cards;

    public SectionPageView() => InitializeComponent();

    /// <summary>Receives the page's catalogue and dependencies explicitly before its first load.</summary>
    public void Configure(ISectionPageViewModel viewModel, IEnumerable<SectionPageRoute> routes, Icon icon,
        ILocalizationService localization, IConfigReviewService review, IEventBus events,
        Action<SectionPageNavigation?> navigate)
    {
        ViewModel = viewModel;
        Icon = icon;
        _localization = localization;
        _review = review;
        _events = events;
        _navigate = navigate;
        Items = routes.Select(route => new SectionNavigationItem(route,
            viewModel.GetSectionViewModel(route.Section.Key)
                ?? throw new InvalidOperationException($"Missing feature for section {route.Section.Key}."),
            localization, review)).ToArray();

        var template = (DataTemplate)Resources["SectionCardTemplate"];
        for (int index = 0; index < Items.Count; index++)
        {
            var card = (NavigationCard)template.LoadContent();
            card.DataContext = Items[index];
            OverviewCards.Insert(index, card);
        }
    }

    /// <summary>Initializes settings and scopes subscriptions to the cached page's active navigation lifetime.</summary>
    public async Task ActivateAsync(SectionPageNavigation? destination = null)
    {
        Deactivate();
        _active = true;
        int activation = ++_activation;
        ViewModel.PropertyChanged += OnViewModelChanged;
        _review.ReviewModeChanged += OnReviewModeChanged;
        _review.BadgeStateChanged += OnBadgeStateChanged;
        foreach (var item in Items) item.Feature.PropertyChanged += OnFeatureChanged;
        _appliedSubscription = _events.Subscribe<SettingAppliedEvent>(_ => QueueRefresh(false));
        _refreshedSubscription = _events.Subscribe<SettingsRefreshedEvent>(_ => QueueRefresh(true));
        ShowDestination(destination);
        await ViewModel.InitializeAsync();
        if (_active && _activation == activation) RefreshPresentation(true);
    }

    /// <summary>Releases subscriptions without disposing singleton feature view models or cached settings.</summary>
    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        ++_activation;
        _refreshQueued = false;
        _applySearchOnRefresh = false;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        _review.ReviewModeChanged -= OnReviewModeChanged;
        _review.BadgeStateChanged -= OnBadgeStateChanged;
        foreach (var item in Items) item.Feature.PropertyChanged -= OnFeatureChanged;
        _appliedSubscription?.Dispose();
        _appliedSubscription = null;
        _refreshedSubscription?.Dispose();
        _refreshedSubscription = null;
        ViewModel.OnNavigatedFrom();
    }

    /// <summary>Routes category selection through the shell journal.</summary>
    public void NavigateToSection(string sectionKey, string? searchText = null)
    {
        _navigate(new SectionPageNavigation(sectionKey, searchText));
    }

    /// <summary>Renders the shell journal's destination without creating a second navigation history.</summary>
    private void ShowDestination(SectionPageNavigation? destination)
    {
        var item = Items.FirstOrDefault(item => item.Key == destination?.SectionKey);
        if (item == null)
        {
            ViewModel.CurrentSectionKey = "Overview";
            InnerContentFrame.Content = null;
            UpdateContentVisibility();
            RefreshPresentation(false);
            return;
        }

        ViewModel.CurrentSectionKey = item.Key;
        var searchText = destination?.SearchText;
        if (destination?.Setting is { } setting)
        {
            var key = SettingLocalizationKeys.Name(setting);
            searchText = _localization.GetString(key);
            if (searchText == $"[{key}]") searchText = setting.Name;
        }
        if (!string.IsNullOrWhiteSpace(searchText)) item.Feature.ApplySearchFilter(searchText);
        if (!InnerContentFrame.Navigate(item.Route.PageType, searchText, new SuppressNavigationTransitionInfo()))
            throw new InvalidOperationException($"Cannot navigate to section {item.Key}.");
        if (_review.IsInReviewMode) _review.MarkFeatureVisited(item.Route.Section.ModuleId);
    }

    /// <summary>Returns to the overview and recomputes badges from the current setting state.</summary>
    public void NavigateToOverview() => _navigate(null);

    private void InnerContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        ViewModel.CurrentSectionKey = Items.Single(item => item.Route.PageType == e.SourcePageType).Key;
        UpdateContentVisibility();
        RefreshPresentation(true);
    }

    /// <summary>Shows the selected detail page or the category overview.</summary>
    private void UpdateContentVisibility() => Catalog.ShowDetail(ViewModel.IsInDetailPage);

    private void RefreshPresentation(bool applySearch)
    {
        foreach (var item in Items)
        {
            if (applySearch) item.Feature.ApplySearchFilter(ViewModel.SearchText);
            item.Refresh();
        }
    }

    /// <summary>Ignores queued updates after leaving the page, including a later cached activation.</summary>
    private void QueueRefresh(bool applySearch)
    {
        if (!_active) return;
        _applySearchOnRefresh |= applySearch;
        if (_refreshQueued) return;
        _refreshQueued = true;
        int activation = _activation;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_active || _activation != activation) return;
            bool filter = _applySearchOnRefresh;
            _applySearchOnRefresh = false;
            _refreshQueued = false;
            RefreshPresentation(filter);
        });
    }

    private void OnReviewModeChanged(object? sender, EventArgs e) => QueueRefresh(true);
    private void OnBadgeStateChanged(object? sender, EventArgs e) => QueueRefresh(false);
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.PageTitle)) QueueRefresh(false);
    }

    private void OnFeatureChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ISettingsFeatureViewModel.DisplayName)
            or nameof(ISettingsFeatureViewModel.GroupDescriptionText) or nameof(ISettingsFeatureViewModel.Settings))
            QueueRefresh(e.PropertyName == nameof(ISettingsFeatureViewModel.Settings));
    }

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SectionNavigationItem item })
        {
            NavigateToSection(item.Key);
        }
    }
}
