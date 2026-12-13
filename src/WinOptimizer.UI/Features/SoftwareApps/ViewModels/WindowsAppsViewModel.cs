using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Collections;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Extensions;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Common.Utils;
using WinOptimizer.Core.Features.SoftwareApps.Interfaces;
using WinOptimizer.Core.Features.SoftwareApps.Models;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.ViewModels;
using WinOptimizer.UI.Features.SoftwareApps;
using WinOptimizer.UI.Features.SoftwareApps.Models;

namespace WinOptimizer.UI.Features.SoftwareApps.ViewModels;

/// <summary>
/// ViewModel for the Windows Apps tab in the SoftwareApps feature.
/// </summary>
public partial class WindowsAppsViewModel : BaseViewModel, IWindowsAppsItemsProvider
{
    private readonly IWindowsAppsService _windowsAppsService;
    private readonly IAppUninstallWorkflow _uninstallWorkflow;
    private readonly ILogService _logService;
    private readonly IDialogService _dialogService;
    private readonly ILocalizationService _localizationService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IThemeService _themeService;
    private readonly IAppIconResolver _iconResolver;

    public WindowsAppsViewModel(
        IWindowsAppsService windowsAppsService,
        IAppUninstallWorkflow uninstallWorkflow,
        ILogService logService,
        IDialogService dialogService,
        ILocalizationService localizationService,
        IDispatcherService dispatcherService,
        IThemeService themeService,
        IAppIconResolver iconResolver)
    {
        _windowsAppsService = windowsAppsService;
        _uninstallWorkflow = uninstallWorkflow;
        _logService = logService;
        _dialogService = dialogService;
        _localizationService = localizationService;
        _dispatcherService = dispatcherService;
        _themeService = themeService;
        _iconResolver = iconResolver;

        _localizationService.LanguageChanged += OnLanguageChanged;
        _windowsAppsService.WinGetReady += OnWinGetInstalled;

        Items = new ObservableCollection<AppItemViewModel>();
        ItemsView = new AdvancedCollectionView(Items, true);
        ItemsView.Filter = FilterItem;
        AppSortHelper.ApplySortDescriptions(ItemsView, SortMode);

        // Initialize partial property defaults (after Items/ItemsView,
        // since OnSearchTextChanged uses ItemsView)
        StatusText = "Ready";
        SearchText = string.Empty;
    }

    public ObservableCollection<AppItemViewModel> Items { get; }
    public AdvancedCollectionView ItemsView { get; }

    public IEnumerable<AppItemViewModel> WindowsAppsFiltered => AppSortHelper.Order(
        Items.Where(app => IsAppPackage(app) && FilterItem(app)),
        SortMode);

    public IEnumerable<AppItemViewModel> CapabilitiesFiltered => AppSortHelper.Order(
        Items.Where(a =>
            !string.IsNullOrEmpty(a.Definition.CapabilityName) &&
            FilterItem(a)),
        SortMode);

    public IEnumerable<AppItemViewModel> OptionalFeaturesFiltered => AppSortHelper.Order(
        Items.Where(a =>
            !string.IsNullOrEmpty(a.Definition.OptionalFeatureName) &&
            FilterItem(a)),
        SortMode);

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    partial void OnIsLoadingChanged(bool value) => ToggleSelectAllVisibleAppsCommand.NotifyCanExecuteChanged();

    [ObservableProperty]
    public partial bool IsInitialized { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; }
    private SearchHelper.PreparedSearch _search;
    private RecentInstallationFilter? _recentInstallationFilter;

    [ObservableProperty]
    public partial AppSortMode SortMode { get; set; } = AppSortMode.GroupAsc;

    /// <summary>Includes device-retained packages without broadening the current-account installation state.</summary>
    [ObservableProperty]
    public partial bool ShowHiddenInstalledApps { get; set; }

    partial void OnShowHiddenInstalledAppsChanged(bool value)
    {
        if (!value)
        {
            foreach (var item in Items.Where(item => !item.IsInstalled))
                item.IsSelected = false;
        }
        ItemsView.RefreshFilter();
        NotifyCardViewProperties();
        NotifySelectionStateChanged();
        if (value && IsInitialized)
            RefreshInstallationStatusAsync().FireAndForget(_logService);
    }

    public string ShowHiddenInstalledAppsLabel => _localizationService.GetString("WindowsApps_ShowHiddenInstalled");
    public string HiddenInstalledAppsText => _localizationService.GetString("WindowsApps_ShowHiddenInstalled_Short");
    public string ShowHiddenInstalledAppsTooltip => _localizationService.GetString("WindowsApps_ShowHiddenInstalled_Tooltip");

    partial void OnSortModeChanged(AppSortMode value)
    {
        AppSortHelper.ApplySortDescriptions(ItemsView, value);
        NotifyCardViewProperties();
    }

    public string SectionAppsHeader => _localizationService.GetString("WindowsApps_Section_Apps") ?? "Installed apps";
    public string SelectAllLabel => _localizationService.GetString("Common_SelectAll");
    public string SectionCapabilitiesHeader => _localizationService.GetString("WindowsApps_Section_Capabilities") ?? "Windows Capabilities";
    public string SectionOptionalFeaturesHeader => _localizationService.GetString("WindowsApps_Section_OptionalFeatures") ?? "Windows Optional Features";

    private static bool IsAppPackage(AppItemViewModel app) =>
        app.Definition.AppxPackageName?.Length > 0 &&
        string.IsNullOrEmpty(app.Definition.CapabilityName) &&
        string.IsNullOrEmpty(app.Definition.OptionalFeatureName);

    private IEnumerable<AppItemViewModel> VisibleAppPackages =>
        ItemsView.OfType<AppItemViewModel>().Where(IsAppPackage);

    public bool AreAllVisibleAppsSelected => VisibleAppPackages.Any() && VisibleAppPackages.All(app => app.IsSelected);

    private bool CanToggleSelectAllVisibleApps() => !IsLoading && VisibleAppPackages.Any();

    /// <summary>Changes selection within the filtered app packages and publishes the result once.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleSelectAllVisibleApps))]
    private void ToggleSelectAllVisibleApps()
    {
        var apps = VisibleAppPackages.ToArray();
        bool select = apps.Any(app => !app.IsSelected);

        _updatingRows = true;
        try
        {
            foreach (var app in apps)
                app.IsSelected = select;
        }
        finally { _updatingRows = false; }
        NotifySelectionStateChanged();
    }

    private void NotifySelectionStateChanged()
    {
        OnPropertyChanged(nameof(HasSelectedItems));
        OnPropertyChanged(nameof(AreAllVisibleAppsSelected));
        SelectedItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    [ObservableProperty]
    public partial bool IsTaskRunning { get; set; }

    public event EventHandler? SelectedItemsChanged;

    public bool HasSelectedItems => Items.Any(a => a.IsSelected);

    partial void OnSearchTextChanged(string value)
    {
        _search = SearchHelper.Prepare(value);
        RefreshInventoryFilter();
    }

    internal void SetRecentInstallationFilter(RecentInstallationFilter? filter)
    {
        if (_recentInstallationFilter is null && filter is null) return;
        _recentInstallationFilter = filter;
        RefreshInventoryFilter();
    }

    private void RefreshInventoryFilter()
    {
        using (ItemsView.DeferRefresh())
        {
            ItemsView.RefreshFilter();
        }
        NotifyCardViewProperties();
    }

    private void NotifyCardViewProperties()
    {
        OnPropertyChanged(nameof(WindowsAppsFiltered));
        OnPropertyChanged(nameof(CapabilitiesFiltered));
        OnPropertyChanged(nameof(OptionalFeaturesFiltered));
        OnPropertyChanged(nameof(AreAllVisibleAppsSelected));
        ToggleSelectAllVisibleAppsCommand.NotifyCanExecuteChanged();
    }

    private bool FilterItem(object obj)
    {
        if (obj is AppItemViewModel app)
        {
            return (app.IsInstalled || (ShowHiddenInstalledApps && app.IsRetainedOnDevice)) &&
                (_recentInstallationFilter?.Includes(app.InstallationDate) ?? true) &&
                _search.Matches([app.Name, app.Description, app.Id]);
        }
        return false;
    }

    /// <summary>
    /// Loads items - alias for LoadAppsAndCheckInstallationStatusAsync for ConfigurationService compatibility.
    /// </summary>
    public Task LoadItemsAsync() => LoadAppsAndCheckInstallationStatusAsync();

    private readonly object _loadGate = new();
    private Task? _loadTask;

    /// <summary>
    /// Loads definitions, installation status and icons once. Deferred initialization,
    /// UI navigation and first-run backup share the same task. The dispatcher keeps
    /// collection updates and continuations on the UI thread regardless of the caller.
    /// </summary>
    [RelayCommand]
    public Task LoadAppsAndCheckInstallationStatusAsync()
    {
        lock (_loadGate)
        {
            return _loadTask ??= _dispatcherService.RunOnUIThreadWithContextAsync(
                LoadAppsAndCheckInstallationStatusCoreAsync);
        }
    }

    private async Task LoadAppsAndCheckInstallationStatusCoreAsync()
    {
        IsLoading = true;
        StatusText = _localizationService.GetString("Progress_LoadingWindowsApps");

        try
        {
            foreach (var item in Items)
                item.Dispose();
            Items.Clear();

            var allItems = await _windowsAppsService.GetAppsAsync();
            var apps = allItems.Where(x => x.AppxPackageName?.Length > 0 || (x.WinGetPackageId != null && x.WinGetPackageId.Length > 0));
            var capabilities = allItems.Where(x => !string.IsNullOrEmpty(x.CapabilityName));
            var features = allItems.Where(x => !string.IsNullOrEmpty(x.OptionalFeatureName));

            LoadAppsIntoItems(apps.Concat(capabilities).Concat(features));
        }
        catch (Exception ex)
        {
            _logService.LogError("[WindowsAppsViewModel] Error loading app definitions", ex);
            StatusText = $"Error loading apps: {ex.Message}";
        }

        // Status discovery reads package identities; icon resolution writes only
        // icon paths. Run both against the loaded definitions, retaining the UI
        // context for publication and waiting for both before declaring readiness.
        var iconTask = ResolveIconsAsync();
        try
        {
            StatusText = _localizationService.GetString("Progress_CheckingInstallStatus");
            await CheckInstallationStatusAsync();
        }
        catch (Exception ex)
        {
            _logService.LogWarning(
                $"[WindowsAppsViewModel] Install status check failed, items loaded without status ({ex.GetType().FullName}, HRESULT=0x{ex.HResult:X8}): {ex.Message}");
        }

        await iconTask;

        try
        {
            NotifySelectionStateChanged();
            IsInitialized = true;
            StatusText = $"Loaded {Items.Count} items";
            NotifyCardViewProperties();
        }
        catch (Exception ex)
        {
            _logService.LogWarning(
                $"[WindowsAppsViewModel] Error finalizing ({ex.GetType().FullName}, HRESULT=0x{ex.HResult:X8}): {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void LoadAppsIntoItems(IEnumerable<ItemDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            var viewModel = new AppItemViewModel(
                definition,
                _localizationService,
                _dispatcherService,
                _themeService);
            viewModel.PropertyChanged += Item_PropertyChanged;
            Items.Add(viewModel);
        }
    }

    private bool _updatingRows;

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppItemViewModel.IsSelected))
        {
            if (!_updatingRows) NotifySelectionStateChanged();
        }
        else if (e.PropertyName is nameof(AppItemViewModel.IsInstalled) or nameof(AppItemViewModel.IsRetainedOnDevice))
        {
            if (sender is AppItemViewModel app && !app.IsInstalled &&
                !(ShowHiddenInstalledApps && app.IsRetainedOnDevice))
                app.IsSelected = false;
            if (_updatingRows) return;
            ItemsView.RefreshFilter();
            NotifyCardViewProperties();
            NotifySelectionStateChanged();
        }
    }

    /// <summary>Publishes one card/filter/sort update for a batch of installation changes.</summary>
    private void UpdateInventoryRows(Action update)
    {
        _updatingRows = true;
        try
        {
            using (ItemsView.DeferRefresh())
            {
                update();
                ItemsView.RefreshFilter();
                ItemsView.RefreshSorting();
            }
        }
        finally { _updatingRows = false; }
        NotifyCardViewProperties();
        NotifySelectionStateChanged();
    }

    [RelayCommand]
    /// <summary>
    /// Resolves AppX icons for installed entries and notifies their ViewModels.
    /// Failures are logged and swallowed — icon resolution must never block the load flow.
    /// </summary>
    private async Task ResolveIconsAsync()
    {
        try
        {
            var definitions = Items.Select(item => item.Definition).ToList();
            // Windows Apps get theme adaptation — backplate crop + light/dark
            // variant synthesis for monochrome system icons.
            await _iconResolver.ResolveBatchAsync(definitions, applyThemeAdaptation: true);

            foreach (var item in Items)
                item.NotifyIconChanged();
        }
        catch (Exception ex)
        {
            _logService.LogWarning($"[WindowsAppsViewModel] Icon resolution failed: {ex.Message}");
        }
    }

    // Serializes the install-status re-check. It runs from the Refresh button,
    // the WinGetReady event and cached uninstall reconciliation. Overlapping
    // callers queue here so older scans cannot overwrite verified removals.
    private readonly SemaphoreSlim _statusCheckGate = new(1, 1);

    public async Task CheckInstallationStatusAsync()
    {
        if (_windowsAppsService == null) return;

        await _statusCheckGate.WaitAsync();
        try
        {
            var definitions = Items.Select(item => item.Definition).ToList();
            var statusResults = await _windowsAppsService.CheckBatchInstalledAsync(definitions);
            HashSet<string>? devicePackages = null;
            if (ShowHiddenInstalledApps)
            {
                // Failure must remain visible while preserving the independent account status results.
                try
                {
                    devicePackages = await _windowsAppsService.GetDevicePackageNamesAsync();
                }
                catch (Exception ex)
                {
                    _logService.LogError("Error checking device-retained Windows apps", ex);
                    await _dialogService.ShowWarningAsync(ex.Message, ShowHiddenInstalledAppsLabel);
                }
            }

            // NotificationDeferrer.Dispose() fires VectorChanged events the bound
            // DataGrid handles by reading its ItemsSource DependencyProperty —
            // DPs throw WinRT HRESULT off the UI thread.
            _logService.LogDebug(
                $"[WindowsAppsViewModel] CheckInstallationStatusAsync pre-dispatch HasThreadAccess={_dispatcherService.HasThreadAccess}");
            await _dispatcherService.RunOnUIThreadAsync(() =>
            {
                UpdateInventoryRows(() =>
                {
                    foreach (var item in Items)
                    {
                        item.ApplyInstallationStatus(statusResults.TryGetValue(item.Definition.Id, out var isInstalled) ? isInstalled : null);
                        item.NotifyMetadataChanged();
                        item.IsRetainedOnDevice = devicePackages is not null &&
                            item.Definition.AppxPackageName?.Any(devicePackages.Contains) == true;
                    }
                });
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            _logService.LogError(
                $"Error checking installation status ({ex.GetType().FullName}, HRESULT=0x{ex.HResult:X8}): {ex.Message}",
                ex);
            StatusText = $"Error checking status: {ex.Message}";
        }
        finally
        {
            _statusCheckGate.Release();
        }
    }

    [RelayCommand]
    public async Task RefreshInstallationStatusAsync()
    {
        if (!IsInitialized)
        {
            StatusText = _localizationService.GetString("Progress_WaitForInitialLoad");
            return;
        }

        IsLoading = true;
        StatusText = _localizationService.GetString("Progress_RefreshingStatus");

        try
        {
            _windowsAppsService.InvalidateStatusCache();
            await CheckInstallationStatusAsync();
            NotifyCardViewProperties();
            StatusText = $"Refreshed status for {Items.Count} items";
        }
        catch (Exception ex)
        {
            _logService.LogError("Error refreshing status", ex);
            StatusText = $"Error refreshing: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void OnWinGetInstalled(object? sender, EventArgs e)
    {
        _dispatcherService.RunOnUIThreadAsync(async () =>
        {
            if (IsInitialized)
            {
                _logService.LogInformation("WinGet installed — refreshing Windows Apps installation status");
                _windowsAppsService.InvalidateStatusCache();
                await CheckInstallationStatusAsync();
                NotifyCardViewProperties();
            }
        }).FireAndForget(_logService);
    }

    /// <summary>
    /// Shows removal summary and asks for confirmation.
    /// </summary>
    /// <returns>Tuple of (Confirmed, SaveScripts).</returns>
    public async Task<(bool Confirmed, bool SaveScripts)> ShowRemovalSummaryAndConfirm()
    {
        var selectedItems = Items.Where(a => a.IsSelected).ToList();
        if (selectedItems.Count == 0) return (true, true);

        var itemNames = selectedItems.Select(a => a.Name).ToList();
        var checkboxText = _localizationService.GetString("Dialog_SaveRemovalScripts");
        var r = await _dialogService.ShowConfirmationAsync(
            AppOperationConfirmation.Build(itemNames, checkboxText, _localizationService));
        bool confirmed = r.Confirmed;
        bool checkboxChecked = r.CheckboxChecked;
        return (confirmed, checkboxChecked);
    }

    /// <summary>
    /// Removes selected apps with optional confirmation skip (for ConfigurationService compatibility).
    /// </summary>
    public async Task<OperationResult<AppUninstallResult>> RemoveApps(bool skipConfirmation = false, bool saveRemovalScripts = true)
    {
        var selectedItems = Items.Where(a => a.IsSelected).ToList();
        if (selectedItems.Count == 0) return OperationResult<AppUninstallResult>.Succeeded(new([], []));

        if (!skipConfirmation)
        {
            var itemNames = selectedItems.Select(a => a.Name).ToList();
            var checkboxText = _localizationService.GetString("Dialog_SaveRemovalScripts");
            var r = await _dialogService.ShowConfirmationAsync(
                AppOperationConfirmation.Build(itemNames, checkboxText, _localizationService));
            bool confirmed = r.Confirmed;
            bool checkboxChecked = r.CheckboxChecked;
            if (!confirmed) return OperationResult<AppUninstallResult>.Cancelled();
            saveRemovalScripts = checkboxChecked;
        }

        return await RemoveAppsInternalAsync(selectedItems, saveRemovalScripts);
    }

    [RelayCommand]
    public async Task RemoveAppsAsync()
    {
        var selectedItems = Items.Where(a => a.IsSelected).ToList();
        if (selectedItems.Count == 0)
        {
            await _dialogService.ShowWarningAsync(
                "Please select at least one item for removal.",
                "No Items Selected");
            return;
        }

        var itemNames = selectedItems.Select(a => a.Name).ToList();
        var checkboxText = _localizationService.GetString("Dialog_SaveRemovalScripts");
        var r = await _dialogService.ShowConfirmationAsync(
            AppOperationConfirmation.Build(itemNames, checkboxText, _localizationService));
        bool confirmed = r.Confirmed;
        bool saveScripts = r.CheckboxChecked;
        if (!confirmed) return;

        await RemoveAppsInternalAsync(selectedItems, saveScripts);
    }

    private async Task<OperationResult<AppUninstallResult>> RemoveAppsInternalAsync(List<AppItemViewModel> selectedItems, bool saveRemovalScripts)
    {
        IsTaskRunning = true;
        StatusText = _localizationService.GetString("Progress_Task_RemovingWindowsApps");

        try
        {
            var definitions = selectedItems.Select(a => a.Definition).ToList();
            var result = await _uninstallWorkflow.UninstallAsync(definitions, AppUninstallKind.Windows, saveRemovalScripts,
                refreshInventory: result => _dispatcherService.RunOnUIThreadWithContextAsync(() => ApplyUninstallResultAsync(result)));
            var removed = result.Applications.Where(app => app.State == UninstallVerificationState.Removed)
                .Select(app => app.AppId).ToHashSet(StringComparer.Ordinal);
            StatusText = _localizationService.GetString("UninstallResidue_Outcome", removed.Count, selectedItems.Count);
            return OperationResult<AppUninstallResult>.Succeeded(result);
        }
        catch (OperationCanceledException)
        {
            StatusText = _localizationService.GetString("UninstallResidue_Cancelled");
            return OperationResult<AppUninstallResult>.Cancelled(StatusText);
        }
        catch (Exception ex)
        {
            _logService.LogError("Error removing apps", ex);
            StatusText = $"Error: {ex.Message}";
            return OperationResult<AppUninstallResult>.Failed(ex.Message, ex);
        }
        finally
        {
            _windowsAppsService.InvalidateStatusCache();
            ClearSelections();
            try
            {
                // Recheck the inventory only after the uninstall workflow has fully returned.
                IsLoading = true;
                await CheckInstallationStatusAsync();
            }
            finally
            {
                IsLoading = false;
                IsTaskRunning = false;
            }
        }
    }

    /// <summary>Applies verified removal evidence to cached rows, retaining device-retention evidence.</summary>
    private async Task ApplyUninstallResultAsync(AppUninstallResult result)
    {
        await _statusCheckGate.WaitAsync();
        try
        {
            var removed = result.Applications.Where(app => app.State == UninstallVerificationState.Removed)
                .Select(app => app.AppId).ToHashSet(StringComparer.Ordinal);
            UpdateInventoryRows(() =>
            {
                foreach (var item in Items.Where(item => removed.Contains(item.Id)))
                {
                    item.ApplyInstallationStatus(false);
                    item.Definition.Metadata = null;
                    item.NotifyMetadataChanged();
                }
            });
        }
        finally { _statusCheckGate.Release(); }
    }

    [RelayCommand]
    public void ClearSelections()
    {
        foreach (var item in Items)
        {
            item.IsSelected = false;
        }
        NotifySelectionStateChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(SectionAppsHeader));
        OnPropertyChanged(nameof(SelectAllLabel));
        OnPropertyChanged(nameof(SectionCapabilitiesHeader));
        OnPropertyChanged(nameof(SectionOptionalFeaturesHeader));
        OnPropertyChanged(nameof(ShowHiddenInstalledAppsLabel));
        OnPropertyChanged(nameof(HiddenInstalledAppsText));
        OnPropertyChanged(nameof(ShowHiddenInstalledAppsTooltip));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _localizationService.LanguageChanged -= OnLanguageChanged;
            _windowsAppsService.WinGetReady -= OnWinGetInstalled;
            foreach (var item in Items)
            {
                item.PropertyChanged -= Item_PropertyChanged;
                item.Dispose();
            }
            _statusCheckGate.Dispose();
        }
        base.Dispose(disposing);
    }
}
