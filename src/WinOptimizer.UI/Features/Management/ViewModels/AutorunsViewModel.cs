using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using Microsoft.UI.Xaml.Media;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Customize.Interfaces;
using WinOptimizer.UI.Features.Utilities.ViewModels;

namespace WinOptimizer.UI.Features.Management.ViewModels;

/// <summary>Loads configured points for the selected mode and confirms individual startup changes.</summary>
public partial class AutorunsViewModel : UtilityViewModel
{
    private readonly IAutorunService _service;
    private readonly IDialogService _dialogs;
    private readonly ILocalizationService _localization;
    private AutorunInventory? _inventory;
    private AutorunRow[] _allRows = [];
    private string[] _categoryOptions;
    private bool _loaded;
    protected override string TitleKey => "Autoruns_Title";
    public ObservableCollection<AutorunRow> Rows { get; } = [];
    public ObservableCollection<AutorunGroup> Groups { get; } = [];
    public IReadOnlyList<string> CategoryOptions => _categoryOptions;

    [ObservableProperty] public partial bool Advanced { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand))] public partial bool LicenseAccepted { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategoryIndex))]
    public partial string? SelectedCategory { get; set; }
    public int CategoryIndex
    {
        get => SelectedCategory is { } category ? Math.Max(0, Array.IndexOf(_categoryOptions, category, 1)) : 0;
        set
        {
            if ((uint)value < (uint)_categoryOptions.Length)
                SelectedCategory = value == 0 ? null : _categoryOptions[value];
        }
    }
    [ObservableProperty] public partial int StateFilter { get; set; }
    [ObservableProperty] public partial bool HideVerifiedMicrosoft { get; set; }
    [ObservableProperty] public partial AutorunRow? SelectedRow { get; set; }

    public string AdvancedLabel => Text("Autoruns_Advanced");
    public string LicenseLabel => Text("Autoruns_License");
    public string ScanLabel => Text(Advanced ? "Autoruns_ScanAdvanced" : "Utilities_Refresh");
    public string SearchLabel => Text("Autoruns_Search");
    public string SearchPlaceholder => Text("SoftwareApps_SearchLabel");
    public string ActionsLabel => Text("Settings_GroupTools");
    public string CategoryLabel => Text("Autoruns_Category");
    public string AllLabel => Text("Autoruns_All");
    public string AllStatesLabel => Text("Autoruns_AllStates");
    public string ClearFiltersLabel => Text("Autoruns_ClearFilters");
    public string EnabledLabel => Text("Autoruns_Enabled");
    public string DisabledLabel => Text("Autoruns_Disabled");
    public string UnknownLabel => Text("Autoruns_Unknown");
    public string EntriesLabel => Text("Cleaner_Registry_Startup");
    public string ApplicationLabel => Text("Settings_GroupApplication");
    public string StateLabel => Text("Security_CurrentState");
    public string DetailsLabel => Text("ProcessMonitor_Details");
    public string OnLabel => Text("Common_On");
    public string OffLabel => Text("Common_Off");
    public string HideMicrosoftLabel => Text("Autoruns_HideMicrosoft");
    public string Hint => Text(Advanced ? "Autoruns_AdvancedHint" : "Autoruns_Hint");
    public string WindowsSettingsLabel => Text("Autoruns_WindowsSettings");
    public string EnableLabel => Text("Autoruns_Enable");
    public string DisableLabel => Text("Autoruns_Disable");
    public string DeleteLabel => Text("Button_Delete");
    public string WarningLabel => Text("Autoruns_Warning");
    public string LocationLabel => Text("Autoruns_Location");
    public string CommandLabel => Text("Autoruns_Command");
    public string PublisherLabel => Text("Autoruns_Publisher");
    public string ProfileLabel => Text("Autoruns_Profile");
    public string SignerLabel => Text("Autoruns_Signer");
    public string EmptyLabel => Text(_inventory == null
        ? Advanced && !LicenseAccepted ? "Autoruns_ConsentRequired" : "Autoruns_NotScanned"
        : "Autoruns_Empty");
    public bool IsEmpty => !IsBusy && Rows.Count == 0;
    public string CountSummary => string.Format(Text("Autoruns_Count"), Rows.Count, _allRows.Length);
    public string VisibleCount => string.Format(Text("SystemInfo_EntryCount"), Rows.Count);
    public string SnapshotSummary => _inventory == null ? "" : $"{_inventory.CapturedAt:g} · {_inventory.Coverage}";
    public string Warnings => _inventory == null ? "" : string.Join("\n", _inventory.Warnings);
    public bool HasWarnings => !string.IsNullOrEmpty(Warnings);
    public bool HasSelection => SelectedRow != null;
    public string SelectedName => SelectedRow?.Entry.Name ?? Text("Autoruns_SelectEntry");
    public Icon SelectedIcon => SelectedRow?.Icon ?? Icon.Apps;
    public string SelectedEntryCategory => SelectedRow?.Entry.Category ?? "";
    public bool SelectedEnabled => SelectedRow?.Entry.Enabled == true;
    public bool ShowStartupToggle => !Advanced && SelectedRow?.Entry is { CanToggle: true, Enabled: not null };
    public bool ShowWindowsStartupSettings => !Advanced && SelectedRow?.Entry is { CanToggle: false, ManagedInWindowsStartupSettings: true };
    public bool ShowDelete => !Advanced && SelectedRow?.Entry is { CanDelete: true, Enabled: not null };
    public bool ShowReadOnlyHint => HasSelection && !ShowStartupToggle && !ShowWindowsStartupSettings && !ShowDelete;
    public bool CanChangeSelected => CanEnable || CanDisable;
    public string SelectedLocation => SelectedRow?.Entry.Location ?? "";
    public string SelectedCommand => SelectedRow?.Entry.Command ?? "";
    public string SelectedImage => SelectedRow?.Entry.ImagePath ?? "";
    public string SelectedPublisher => SelectedRow?.Entry.Publisher ?? "";
    public string SelectedSigner => SelectedRow?.Entry.Signer ?? "";
    public string SelectedProfile => SelectedRow?.Entry.Profile ?? "";
    public string SelectedDetails => SelectedRow?.Entry.Details ?? "";
    public bool HasSelectedCommand => !string.IsNullOrWhiteSpace(SelectedCommand);
    public bool HasDistinctSelectedImage => !string.IsNullOrWhiteSpace(SelectedImage) &&
        !string.Equals(SelectedImage.Trim().Trim('"'), SelectedCommand.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);
    public bool HasSelectedLaunchInfo => HasSelectedCommand || HasDistinctSelectedImage;
    public bool HasSelectedDetails => !string.IsNullOrWhiteSpace(SelectedDetails);
    public IReadOnlyList<AutorunDetailField> SelectedMetadata => new AutorunDetailField[]
    {
        new(CategoryLabel, SelectedEntryCategory),
        new(ProfileLabel, SelectedProfile),
        new(LocationLabel, SelectedLocation),
        new(PublisherLabel, SelectedPublisher),
        new(SignerLabel, SelectedSigner)
    }.Where(detail => !string.IsNullOrWhiteSpace(detail.Value)).ToArray();
    public string SelectedState => Text(SelectedRow?.Entry.Enabled switch { true => "Autoruns_Enabled", false => "Autoruns_Disabled", _ => "Autoruns_Unknown" });
    public string ControlHint => Text(ShowStartupToggle ? "Autoruns_ControlHint" : "Autoruns_ReadOnly");
    public bool CanScan => IsIdle && (!Advanced || LicenseAccepted);
    public bool CanEnable => CanWrite && ShowStartupToggle && SelectedRow?.Entry.Enabled == false;
    public bool CanDisable => CanWrite && ShowStartupToggle && SelectedEnabled;
    public bool CanDelete => CanWrite && ShowDelete;

    public AutorunsViewModel(IAutorunService service, IDialogService dialogs, ILocalizationService localization,
        IApplicationModeService mode, IDispatcherService dispatcher, ITaskProgressService tasks)
        : base(localization, mode, dispatcher, tasks, "Nav_Management")
    {
        _service = service;
        _dialogs = dialogs;
        _localization = localization;
        _categoryOptions = [AllLabel];
    }

    /// <summary>First entry loads native startup sources; mode changes and consent load through the refresh command.</summary>
    public Task LoadAsync() => _loaded || Advanced ? Task.CompletedTask : RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task RefreshAsync() => CanScan ? ExecuteAsync(ReadAsync) : Task.CompletedTask;

    private async Task ReadAsync()
    {
        ClearInventory();
        var inventory = await _service.ReadAsync(Advanced ? AutorunView.Advanced : AutorunView.Startup, LicenseAccepted, CancellationToken.None);
        _inventory = inventory; _loaded = true;
        _allRows = inventory.Entries.OrderBy(entry => entry.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Location, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).Select(entry => new AutorunRow(entry, _localization)).ToArray();
        _categoryOptions = [AllLabel, .. _allRows.Select(row => row.Entry.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];
        ApplyFilter(); OnPropertyChanged(string.Empty);
    }

    private void ClearInventory()
    {
        _inventory = null;
        _allRows = [];
        Rows.Clear();
        Groups.Clear();
        _categoryOptions = [AllLabel];
        SelectedCategory = null;
        SelectedRow = null;
        OnPropertyChanged(string.Empty);
    }

    partial void OnAdvancedChanged(bool value)
    {
        ClearInventory(); _loaded = false; NotifyActions();
        if (CanScan) _ = RefreshCommand.ExecuteAsync(null);
    }
    // First consent starts the pending advanced scan through the same guarded operation as Refresh.
    partial void OnLicenseAcceptedChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyLabel)); OnPropertyChanged(nameof(CanScan));
        if (value && Advanced && _inventory == null && CanScan) _ = RefreshCommand.ExecuteAsync(null);
    }
    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryChanged(string? value) => ApplyFilter();
    partial void OnStateFilterChanged(int value) => ApplyFilter();
    partial void OnHideVerifiedMicrosoftChanged(bool value) => ApplyFilter();
    partial void OnSelectedRowChanged(AutorunRow? oldValue, AutorunRow? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
        OnPropertyChanged(string.Empty);
        NotifyActions();
    }

    /// <summary>Filters the retained snapshot; changing filters never starts another OS scan.</summary>
    private void ApplyFilter()
    {
        var selected = SelectedRow;
        Rows.Clear();
        Groups.Clear();
        var grouped = new Dictionary<AutorunScope, List<AutorunRow>>();
        foreach (var row in _allRows)
        {
            var entry = row.Entry;
            if (SelectedCategory != null && entry.Category != SelectedCategory) continue;
            if (StateFilter == 1 && entry.Enabled != true || StateFilter == 2 && entry.Enabled != false || StateFilter == 3 && entry.Enabled.HasValue) continue;
            if (Advanced && HideVerifiedMicrosoft && row.IsVerifiedMicrosoft) continue;
            if (!string.IsNullOrWhiteSpace(SearchText) && !row.SearchContent.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
            Rows.Add(row);
            if (!grouped.TryGetValue(row.Scope, out var group)) grouped.Add(row.Scope, group = []);
            group.Add(row);
        }
        foreach (var scope in Enum.GetValues<AutorunScope>())
            if (grouped.TryGetValue(scope, out var group)) Groups.Add(new(scope, group, _localization));
        SelectedRow = selected != null && Rows.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(CountSummary)); OnPropertyChanged(nameof(VisibleCount)); OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void ClearFilters() { SearchText = ""; SelectedCategory = null; StateFilter = 0; HideVerifiedMicrosoft = false; }

    [RelayCommand(CanExecute = nameof(CanEnable))] private Task EnableAsync() => CanEnable ? ChangeAsync(true) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanDisable))] private Task DisableAsync() => CanDisable ? ChangeAsync(false) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanDelete))] private Task DeleteAsync() => CanDelete ? ChangeAsync(null) : Task.CompletedTask;

    private Task ChangeAsync(bool? enabled) => ExecuteAsync(async () =>
    {
        var entry = SelectedRow?.Entry ?? throw new InvalidOperationException("Select a startup entry first.");
        var label = enabled switch { true => EnableLabel, false => DisableLabel, _ => DeleteLabel };
        var response = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
        {
            Title = label, Message = Text(enabled.HasValue ? "Autoruns_Confirm" : "Autoruns_DeleteConfirm"),
            Items = [entry.Name, entry.Location, entry.Command],
            ConfirmButtonText = label, CancelButtonText = Text("Button_Cancel")
        });
        if (!response.Confirmed) return;
        if (enabled is bool requestedState)
            await _service.SetEnabledAsync(entry.Id, requestedState, CancellationToken.None);
        else
            await _service.DeleteAsync(entry.Id, CancellationToken.None);
        await ReadAsync();
        if (enabled.HasValue)
            SelectedRow = Rows.FirstOrDefault(row => row.Entry.Id == entry.Id);
        Status = Text(enabled.HasValue ? "Autoruns_Changed" : "Autoruns_Deleted");
    }, write: true);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task OpenWindowsSettingsAsync() => ExecuteAsync(_service.OpenStartupSettingsAsync);

    protected override void NotifyActions()
    {
        RefreshCommand.NotifyCanExecuteChanged(); EnableCommand.NotifyCanExecuteChanged(); DisableCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OpenWindowsSettingsCommand.NotifyCanExecuteChanged(); ClearFiltersCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEnable)); OnPropertyChanged(nameof(CanDisable)); OnPropertyChanged(nameof(CanScan)); OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanChangeSelected));
    }

    protected override void RefreshLocalizedText()
    {
        _categoryOptions = [AllLabel, .. _categoryOptions.Skip(1)];
        foreach (var row in _allRows) row.RefreshText();
        base.RefreshLocalizedText();
    }

    /// <summary>Refreshes group labels in place when the application language changes.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is "" or null)
            foreach (var group in Groups) group.RefreshText();
    }
}

/// <summary>Separates personal, shared and built-in system scopes without resolving or guessing account identities.</summary>
public enum AutorunScope { User, AllUsers, System, Unspecified }

public sealed record AutorunDetailField(string Label, string Value);

/// <summary>Groups references to the filtered rows and presents their localized scope and count.</summary>
public sealed class AutorunGroup(AutorunScope scope, IReadOnlyList<AutorunRow> rows, ILocalizationService localization) : ObservableObject
{
    public AutorunScope Scope { get; } = scope;
    public IReadOnlyList<AutorunRow> Rows { get; } = rows;
    public string Header => $"{localization.GetString($"Autoruns_Scope_{Scope}")} ({Rows.Count})";
    public void RefreshText() => OnPropertyChanged(nameof(Header));
}

/// <summary>Retains the authoritative registration and builds searchable display text once per scan.</summary>
public sealed partial class AutorunRow(AutorunEntry entry, ILocalizationService? localization = null) : ObservableObject
{
    private bool _iconRequested;

    public AutorunEntry Entry { get; } = entry;
    public AutorunScope Scope { get; } = ClassifyScope(entry);
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial ImageSource? AppIcon { get; private set; }
    public string StateGlyph => Entry.Enabled switch { true => "✓", false => "−", _ => "?" };
    public Icon Icon => Entry.Category switch
    {
        "Scheduled tasks" or "Scheduled Tasks" => Icon.Clock,
        "Startup folders" => Icon.Folder,
        "Services" or "Drivers" => Icon.Settings,
        _ => Icon.Apps
    };
    public string State => localization?.GetString(Entry.Enabled switch
        { true => "Autoruns_Enabled", false => "Autoruns_Disabled", _ => "Autoruns_Unknown" }) ?? StateGlyph;

    internal async Task LoadAppIconAsync(IProgramIconSource icons)
    {
        if (_iconRequested) return;
        _iconRequested = true;
        if (Entry.PackageFullName is { Length: > 0 } package)
            AppIcon = await icons.LoadPackageAsync(package);
        if (AppIcon is null && Entry.ImagePath.Length > 0)
            AppIcon = await icons.LoadAsync(Entry.ImagePath);
    }

    public void RefreshText() => OnPropertyChanged(nameof(State));
    /// <summary>Matches Microsoft's reported signer names, never an arbitrary company-name substring.</summary>
    public bool IsVerifiedMicrosoft
    {
        get
        {
            var signer = Entry.Signer.Trim();
            return signer.Equals("(Verified) Microsoft Corporation", StringComparison.OrdinalIgnoreCase) ||
                signer.Equals("(Verified) Microsoft Windows", StringComparison.OrdinalIgnoreCase) ||
                signer.Equals("(Verified) Microsoft Windows Publisher", StringComparison.OrdinalIgnoreCase) ||
                signer.Equals("(Verified) Microsoft Windows Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase);
        }
    }
    public string SearchContent { get; } = string.Join("\n", entry.Name, entry.Category, entry.Location, entry.Command, entry.ImagePath, entry.Publisher, entry.Signer, entry.Profile, entry.Details);

    /// <summary>Uses reported account/scope aliases first, falling back only to an explicit registry hive.</summary>
    private static AutorunScope ClassifyScope(AutorunEntry entry)
    {
        var profile = entry.Profile.Trim().Replace(" ", "").ToUpperInvariant();
        if (profile is "SYSTEM" or "LOCALSYSTEM" or ".DEFAULT" or "S-1-5-18" or "S-1-5-19" or "S-1-5-20" or
            "LOCALSERVICE" or "NETWORKSERVICE" or "NTAUTHORITY\\SYSTEM" or "NTAUTHORITY\\LOCALSERVICE" or "NTAUTHORITY\\NETWORKSERVICE")
            return AutorunScope.System;
        if (profile is "LOCALMACHINE" or "ALLUSERS") return AutorunScope.AllUsers;
        if (profile.Length > 0) return AutorunScope.User;
        if (entry.Location.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase) ||
            entry.Location.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase)) return AutorunScope.AllUsers;
        if (entry.Location.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase) ||
            entry.Location.StartsWith("HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase)) return AutorunScope.User;
        return AutorunScope.Unspecified;
    }
}
