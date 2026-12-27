using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinOptimizer.UI.Features.Common.Services;
using CommunityToolkit.Mvvm.Input;
using WinOptimizer.Core.Features.Cleaner.Interfaces;
using WinOptimizer.Core.Features.Cleaner.Models;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Models;

namespace WinOptimizer.UI.Features.Cleaner.ViewModels;

/// <summary>Shared category icons and readable byte sizes for the Cleaner presentation.</summary>
internal static class CleanerVisuals
{
    public static FluentIcons.Common.Icon IconFor(CleanerArea area) => area switch
    {
        CleanerArea.Privacy => FluentIcons.Common.Icon.ShieldLock,
        CleanerArea.JunkFiles => FluentIcons.Common.Icon.Delete,
        CleanerArea.Shortcuts => FluentIcons.Common.Icon.Link,
        CleanerArea.RegistryDefrag => FluentIcons.Common.Icon.Database,
        CleanerArea.Registry => FluentIcons.Common.Icon.Storage,
        CleanerArea.Disk => FluentIcons.Common.Icon.HardDrive,
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N1} GB",
        >= 1048576 => $"{bytes / 1048576d:N1} MB",
        >= 1024 => $"{bytes / 1024d:N1} KB",
        _ => $"{bytes:N0} B"
    };
}

/// <summary>Selectable scan result; diagnostic entries cannot be applied.</summary>
public sealed class CleanerResultItem(CleanerFinding finding, ILocalizationService localization) : ObservableObject, ISelectableResultItem
{
    public bool ShowSelection { get; internal set; } = true;
    public int DetailMaxLines => Finding.Area == CleanerArea.Disk ? 0 : HasDiagnostic ? 2 : 1;
    public CleanerFinding Finding { get; } = finding;
    public ResultReport? Report { get; } = finding is { Area: CleanerArea.Disk, Target: CleanerDiskTarget disk }
        ? CleanerDiskReport.Parse(disk.Root, finding.Detail, finding.UnavailableReason) : null;
    public bool CanClean => Finding.CanClean;
    private bool HasDiagnostic => Finding.UnavailableReason is not null || !CanClean && Finding.Area == CleanerArea.RegistryDefrag;
    public string Title => localization.GetString(Finding.LabelKey);
    /// <summary>Shows the disk identity and full native analysis without leading blank report lines.</summary>
    public string Detail
    {
        get
        {
            var detail = Finding.Area == CleanerArea.Disk && Finding.Target is CleanerDiskTarget disk
                ? $"{disk.Root}{Environment.NewLine}{Finding.Detail.Trim()}".TrimEnd()
                : Finding.Detail;
            if (!HasDiagnostic) return detail;
            var reason = Finding.UnavailableReason ?? localization.GetString(Finding.Bytes > 0
                ? "Cleaner_RegistryDefragAnalysisOnly" : "Cleaner_RegistryDefragNoSavings");
            return $"{detail}{Environment.NewLine}{reason}";
        }
    }
    public string Size => Finding.Bytes > 0 ? CleanerVisuals.FormatSize(Finding.Bytes) : "";
    public FluentIcons.Common.Icon Icon => CleanerVisuals.IconFor(Finding.Area);
    private bool _isSelected = finding.CanClean && finding.Area != CleanerArea.Registry;
    public bool IsSelected { get => _isSelected; set { if (ShowSelection) SetProperty(ref _isSelected, CanClean && value); } }
    public void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        if (HasDiagnostic) OnPropertyChanged(nameof(Detail));
    }
}

/// <summary>Coordinates explicit scanning, review and confirmed cleanup with global task cancellation.</summary>
public partial class CleanerViewModel : ObservableObject, IDisposable
{
    private readonly ICleanerService _cleaner;
    private readonly ILocalizationService _localization;
    private readonly IDialogService _dialogs;
    private readonly ITaskProgressService _tasks;
    private readonly ILogService _log;
    private readonly IUserPreferencesService _preferences;
    private Task? _areaSelectionLoadTask;
    private Task _areaSelectionSaveTask = Task.CompletedTask;
    private bool _areaSelectionLoaded;
    private bool _restoringAreaSelection;
    private bool _areaSelectionEdited;
    private const string AreaSelectionPreference = "Cleaner.SelectedAreas";
    private CancellationTokenSource? _operationCts;
    private IReadOnlyList<CleanerArea> _scanSelection = [];
    private CleanerOptions? _scannedOptions;
    private int _selectedCount;
    private long _selectedBytes;
    private readonly Dictionary<CleanerArea, CleanerCategoryReport> _reportsByArea = [];
    private bool _reportCancelled;
    private int _reportErrorCount;
    private enum RunResult { Completed, Cancelled, Failed }
    public CleanerSettingsViewModel Settings { get; }
    public ObservableCollection<CleanerChoice<CleanerArea>> Areas { get; } = [];
    public IReadOnlyList<CleanerScanAreaCard> ScanAreaCards { get; }
    public ObservableCollection<CleanerResultItem> Results { get; } = [];
    public ObservableCollection<SelectableResultGroup> ResultGroups { get; } = [];
    public ObservableCollection<CleanerCategoryReport> CategoryReports { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCategoryGroups), nameof(HasCategoryItems), nameof(HasEmptyCategory), nameof(ShowFileSpace), nameof(ShowRegistryData))]
    public partial CleanerCategoryReport? SelectedCategory { get; set; }
    public IReadOnlyList<SelectableResultGroup> SelectedCategoryGroups => SelectedCategory?.ReviewGroups ?? [];
    public bool HasCategoryItems => SelectedCategory is { ReviewGroups.Count: > 0 };
    public bool HasEmptyCategory => SelectedCategory is { ReviewGroups.Count: 0 };
    public bool ShowFileSpace => HasCleanupReport && SelectedCategory is { HasFileSelection: true };
    public bool ShowRegistryData => HasCleanupReport && SelectedCategory is { HasRegistrySelection: true };
    public bool CanBrowseResults => HasCleanupReport ? IsIdle : CanSelectResults;
    public string CategoriesLabel => Text("SystemInfo_Categories");
    public string NoSelectableItemsLabel => Text("Cleaner_NoSelectableResults");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanChooseAreas), nameof(CanSelectResults), nameof(CanBrowseResults), nameof(HasStatus), nameof(HasScanStatus), nameof(ReportDescription))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ApplyCommand))]
    public partial bool IsBusy { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategorySummary), nameof(AreasLabel))]
    [NotifyCanExecuteChangedFor(nameof(CancelScanCommand), nameof(ShowScanDetailsCommand))]
    public partial bool IsScanning { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanProgressDescription))]
    [NotifyCanExecuteChangedFor(nameof(CancelScanCommand))]
    public partial bool IsScanCancelling { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanProgressTitle), nameof(ScanProgressDescription), nameof(ScanIcon),
        nameof(IsScanIndeterminate), nameof(ScanPercentage))]
    public partial CleanerProgress? ScanProgress { get; private set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanChooseAreas))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    public partial bool IsLoadingSelection { get; private set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasAreaSelectionError))]
    public partial string AreaSelectionError { get; private set; } = "";
    public bool HasAreaSelectionError => !string.IsNullOrEmpty(AreaSelectionError);
    public bool CanChooseAreas => IsIdle && !IsLoadingSelection;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus), nameof(HasScanStatus))] public partial string Status { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotices))] public partial string Notices { get; set; } = "";
    [ObservableProperty] public partial bool HasCleanupReport { get; private set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasScanStatus), nameof(HasEmptyResults), nameof(RequiresRescan), nameof(CanSelectResults))] public partial bool HasScanned { get; private set; }
    public bool IsIdle => !IsBusy;
    public bool HasStatus => IsIdle && !string.IsNullOrWhiteSpace(Status);
    public bool HasScanStatus => HasStatus && !HasScanned && !HasCleanupReport;
    public bool HasNotices => !string.IsNullOrWhiteSpace(Notices);
    public bool HasResults => Results.Count > 0;
    public bool HasEmptyResults => HasScanned && !HasResults;
    public bool RequiresRescan => HasScanned && !ReferenceEquals(_scannedOptions, Settings.Options);
    public bool CanSelectResults => IsIdle && HasScanned && !RequiresRescan;
    public int ResultCount => Results.Count;
    public int SelectedCount => _selectedCount;
    public string SelectedSize => CleanerVisuals.FormatSize(_selectedBytes);
    public bool HasSummary => HasScanned || HasCleanupReport;
    public bool ShowReviewItems => HasResults && !HasCleanupReport;
    public int RemovedCount => CategoryReports.Sum(report => report.RemovedCount);
    public int ReportErrorCount => _reportErrorCount;
    public string ReportTitle => HasCleanupReport ? Text("Cleaner_ReportTitle") : ResultsLabel;
    public string ReportDescription => HasCleanupReport ? ReportState : ReviewDescription;
    public string OutcomeLabel => HasCleanupReport ? Text("Cleaner_ReportRemoved") : SelectedLabel;
    public int OutcomeCount => HasCleanupReport ? RemovedCount : SelectedCount;
    public string IssueLabel => Text(HasCleanupReport ? "Cleaner_ReportErrors" : "Cleaner_ReportProtected");
    public int IssueCount => HasCleanupReport ? ReportErrorCount : Results.Count(item => !item.CanClean);
    public string ReportSpace => HasCleanupReport
        ? CategoryReports.Any(report => report.HasFileSelection)
            ? CleanerVisuals.FormatSize(CategoryReports.Sum(report => report.EstimatedFreedFileBytes)) : "—"
        : SelectedSize;
    private string ReportState => IsBusy ? "" : _reportCancelled ? Text("Cleaner_ReportCancelled")
        : _reportErrorCount > 0 ? Text("Logs_Level_Warning") : Text("Logs_Level_Success");
    public string CategorySummary => string.Format(Text("Cleaner_CategorySummary"),
        IsScanning ? _scanSelection.Count : Areas.Count(area => area.IsSelected), Areas.Count);
    public string ReviewDescription => Text("Cleaner_ReviewDescription");
    public string ReviewLabel => Text("Cleaner_ReviewResults");
    public string ScanAreasLabel => Text("Cleaner_ScanAreas");
    public string AreasLabel => IsScanning ? ScanAreasLabel : Text("Cleaner_Areas");
    public string FoundLabel => Text("Cleaner_Found");
    public string SelectedLabel => Text("Cleaner_Selected");
    public string SpaceLabel => Text(HasCleanupReport ? "Cleaner_ReportFreed" : "Cleaner_SelectedSpace");
    public string IntroTitle => Text("Cleaner_IntroTitle");
    public string IntroDescription => Text("Cleaner_IntroDescription");
    public string Title => Text("Nav_Cleaner");
    public string Description => Text("Cleaner_Description");
    public string EventsCleanupDisplayName => Text("EventsCleanup_Title");
    public string EventsCleanupDescription => Text("EventsCleanup_TitleDescription");
    public string ScanLabel => Text("Cleaner_Scan");
    public string ScanInProgressLabel => Text("Cleaner_ScanInProgress");
    public string CancelScanLabel => Text("Cleaner_CancelScan");
    public string ScanDetailsLabel => Text("Cleaner_ViewScanDetails");
    public string ScanResultsHint => Text("Cleaner_ScanResultsHint");
    public string ReviewStepLabel => Text("Cleaner_ReviewStepLabel");
    public string CleanStepLabel => Text("Cleaner_CleanStepLabel");
    private CleanerArea? ActiveScanArea => ScanProgress?.ScanStage?.ActiveArea;
    public FluentIcons.Common.Icon ScanIcon => ActiveScanArea is { } area ? CleanerVisuals.IconFor(area) : FluentIcons.Common.Icon.Broom;
    public bool IsScanIndeterminate => ScanProgress?.IsIndeterminate ?? true;
    public double ScanPercentage => ScanProgress?.Percentage ?? 0;
    public string ScanProgressTitle => Text(ActiveScanArea is { } area ? "Cleaner_Scanning_" + area :
        ScanProgress?.ScanStage is { } stage && stage.CompletedAreas == stage.Areas.Count ? "Cleaner_PreparingReview" : "Cleaner_ScanActive");
    public string ScanProgressDescription
    {
        get
        {
            if (IsScanCancelling) return Text("Progress_Cancelling");
            if (ScanProgress is { ScanStage.ActiveArea: null }) return "";
            return ScanProgress is { IsIndeterminate: false } value ? FormatProgress(value, ProgressMessage(value)) :
                Text(ActiveScanArea == CleanerArea.Shortcuts ? "Cleaner_ShortcutInventory" : "Cleaner_Discovering");
        }
    }
    public string ApplyLabel => Text("Cleaner_Apply");
    public string SelectAllLabel => Text("Cleaner_SelectAll");
    public string ClearLabel => Text("Cleaner_ClearSelection");
    public string ResultsLabel => Text("Cleaner_Results");
    public string CancelLabel => Text("Button_Cancel");
    private string Text(string key) => _localization.GetString(key);

    private readonly ScanCancellationNotifications? _scanNotifications;

    public CleanerViewModel(ICleanerService cleaner, CleanerSettingsViewModel settings, ILocalizationService localization,
        IDialogService dialogs, ITaskProgressService tasks, ILogService log,
        IApplicationModeService applicationModeService, IUserPreferencesService preferences, ScanCancellationNotifications? scanNotifications = null)
    {
        _cleaner = cleaner; Settings = settings; _localization = localization; _dialogs = dialogs; _tasks = tasks; _log = log;
        _preferences = preferences;
        _scanNotifications = scanNotifications;
        _applicationModeService = applicationModeService;
        _applicationModeService.ModeChanged += OnApplicationModeChanged;
        foreach (var area in Enum.GetValues<CleanerArea>())
        {
            var choice = new CleanerChoice<CleanerArea>(area, $"Cleaner_{area}", localization, descriptionKey: $"Cleaner_{area}_Description")
            { IsSelected = area is not (CleanerArea.Disk or CleanerArea.RegistryDefrag), Icon = CleanerVisuals.IconFor(area) };
            choice.PropertyChanged += OnSelectionChanged;
            Areas.Add(choice);
        }
        ScanAreaCards = Areas.Select(choice => new CleanerScanAreaCard(choice, localization)).ToArray();
        Settings.PropertyChanged += OnSettingsChanged;
        _localization.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Restores the scan selection once before loading Cleaner settings and Windows choices.</summary>
    public async Task InitializeAsync()
    {
        await (_areaSelectionLoadTask ??= LoadAreaSelectionAsync());
        await Settings.LoadAsync();
    }

    /// <summary>Loads validated area identifiers without writing them back or overwriting edits made during loading.</summary>
    private async Task LoadAreaSelectionAsync()
    {
        IsLoadingSelection = true;
        try
        {
            var selected = await _preferences.GetPreferenceAsync(AreaSelectionPreference, Areas.Where(x => x.IsSelected).Select(x => x.Value).ToArray());
            if (!_areaSelectionEdited)
            {
                if (selected is null || selected.Any(area => !Enum.IsDefined(area)))
                    throw new ArgumentException(Text("Cleaner_InvalidSelection"));
                _restoringAreaSelection = true;
                foreach (var area in Areas) area.IsSelected = selected.Contains(area.Value);
            }
            _areaSelectionLoaded = true;
            AreaSelectionError = "";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log.LogError($"Cleaner scan selection load: {ex.Message}", ex);
            AreaSelectionError = string.Format(Text("Cleaner_SelectionLoadFailed"), ex.Message);
        }
        finally
        {
            _restoringAreaSelection = false;
            IsLoadingSelection = false;
            ScanCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Serializes selection snapshots so rapid edits cannot persist an older selection last.</summary>
    private async Task SaveAreaSelectionAsync(Task precedingSave, CleanerArea[] selected)
    {
        await precedingSave;
        try
        {
            var saved = await _preferences.SetPreferenceAsync(AreaSelectionPreference, selected);
            if (!saved.Success) throw new IOException(saved.ErrorMessage ?? "Unable to save Cleaner scan selection.");
            AreaSelectionError = "";
        }
        catch (Exception ex)
        {
            _log.LogError($"Cleaner scan selection save: {ex.Message}", ex);
            AreaSelectionError = string.Format(Text("Cleaner_SelectionSaveFailed"), ex.Message);
        }
    }

    /// <summary>Waits for pending preference writes before the application shuts down.</summary>
    public async Task FlushAreaSelectionAsync()
    {
        Task pending;
        do
        {
            pending = _areaSelectionSaveTask;
            await pending;
        } while (!ReferenceEquals(pending, _areaSelectionSaveTask));
    }

    private bool CanScan() => CanChooseAreas && (_areaSelectionLoaded || _areaSelectionEdited) && Areas.Any(x => x.IsSelected);
    private readonly IApplicationModeService _applicationModeService;
    private bool IsTrialMode => _applicationModeService.CurrentMode == WinOptimizer.Core.Features.Common.Enums.WinOptimizerMode.Builder;
    private void OnApplicationModeChanged(object? sender, EventArgs e)
    {
        ApplyCommand.NotifyCanExecuteChanged();
        if (IsTrialMode) Status = Text("TrialMode_Blocked");
    }
    private bool CanApply() => !IsTrialMode && !IsBusy && ReferenceEquals(_scannedOptions, Settings.Options) && _selectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (_tasks.IsTaskRunning) { Status = Text("Cleaner_Wait"); return; }
        await InitializeAsync();
        if (!CanScan()) return;
        if (Settings.IsBusy) { Status = Text("Cleaner_Wait"); return; }
        if (!Settings.IsLoaded) { Status = Settings.Status; return; }
        if (!await Settings.FlushAsync()) { Status = Settings.Status; return; }
        if (_tasks.IsTaskRunning) { Status = Text("Cleaner_Wait"); return; }
        var options = Settings.Options;
        var selectedAreas = Areas.Where(area => area.IsSelected).Select(area => area.Value).ToArray();
        var completed = await RunAsync(async ct =>
        {
            _scanSelection = selectedAreas;
            IsScanning = true;
            var owner = _operationCts;
            IProgress<bool> cancellation = new Progress<bool>(_ =>
            {
                if (IsScanning && ReferenceEquals(owner, _operationCts)) IsScanCancelling = true;
            });
            using var registration = ct.Register(() => cancellation.Report(true));
            ClearResults();
            HasScanned = false;
            Notices = "";
            _scannedOptions = null;
            var report = await _cleaner.ScanAsync(options, selectedAreas, CreateProgress(), ct);
            foreach (var finding in report.Findings)
            {
                ct.ThrowIfCancellationRequested();
                var item = new CleanerResultItem(finding, _localization);
                item.PropertyChanged += OnSelectionChanged;
                Results.Add(item);
                if (item.IsSelected) { _selectedCount++; _selectedBytes += item.Finding.Bytes; }
                if (Results.Count % 128 == 0) await Task.Yield();
            }
            ct.ThrowIfCancellationRequested();
            // Include diagnostic hives alongside the selectable ones during review.
            var groupsByArea = BuildGroups(Results.Where(item => item.CanClean || item.Finding.Area == CleanerArea.RegistryDefrag));
            var itemsByArea = Results.GroupBy(item => item.Finding.Area).ToDictionary(group => group.Key, group => group.ToArray());
            foreach (var area in selectedAreas)
            {
                var category = new CleanerCategoryReport(area, itemsByArea.GetValueOrDefault(area) ?? [],
                    groupsByArea.GetValueOrDefault(area)?.ToArray() ?? [], _localization);
                CategoryReports.Add(category);
                _reportsByArea.Add(area, category);
            }
            SelectedCategory = CategoryReports.FirstOrDefault(category => category.HasSelectableItems) ?? CategoryReports.FirstOrDefault();
            RefreshResultSummary();
            Notices = string.Join(Environment.NewLine, report.Notices);
            var bytesFound = Results.Where(item => item.CanClean || item.Finding.Area != CleanerArea.RegistryDefrag)
                .Sum(item => item.Finding.Bytes);
            Status = string.Format(Text("Cleaner_ScanComplete"), Results.Count, CleanerVisuals.FormatSize(bytesFound), report.CheckedItems);
            if (HasNotices)
                _tasks.UpdateDetailedProgress(new TaskProgressDetail { StatusText = Status, TerminalOutput = Notices });
        });
        // Publish review availability only after the entire operation has stopped successfully.
        if (completed == RunResult.Completed)
        {
            _scannedOptions = options;
            HasScanned = true;
            ApplyCommand.NotifyCanExecuteChanged();
        }
        RefreshReport();
        if (completed == RunResult.Cancelled) _scanNotifications?.Publish(this, Title, Status);
    }

    private bool CanCancelScan() => IsScanning && !IsScanCancelling;

    /// <summary>Requests cancellation on the same task observed by the shell.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelScan))]
    private void CancelScan()
    {
        if (!CanCancelScan()) return;
        IsScanCancelling = true;
        _operationCts?.Cancel();
    }

    /// <summary>Shows the active task output and its subsequent updates.</summary>
    [RelayCommand(CanExecute = nameof(IsScanning))]
    private Task ShowScanDetailsAsync() => _dialogs.ShowTaskOutputDialogAsync(
        Text("Dialog_TerminalOutput_Title"), _tasks.GetTerminalOutputLines());

    partial void OnIsScanningChanged(bool value) => RefreshScanAreas();

    partial void OnScanProgressChanged(CleanerProgress? oldValue, CleanerProgress? newValue)
    {
        if (!ReferenceEquals(oldValue?.ScanStage, newValue?.ScanStage)) RefreshScanAreas();
    }

    /// <summary>Derives each card's status from the frozen selection and ordered scan progress.</summary>
    private void RefreshScanAreas()
    {
        var stage = ScanProgress?.ScanStage;
        var completed = stage?.Areas.Take(stage.CompletedAreas) ?? [];
        foreach (var card in ScanAreaCards)
        {
            var area = card.Choice.Value;
            card.SetState(!IsScanning ? CleanerAreaScanState.Ready :
                !_scanSelection.Contains(area) ? CleanerAreaScanState.NotSelected :
                stage?.ActiveArea == area ? CleanerAreaScanState.Scanning :
                completed.Contains(area) ? CleanerAreaScanState.Scanned : CleanerAreaScanState.Queued);
        }
    }

    /// <summary>Describes each area represented in the cleanup snapshot and its applicable backup policy.</summary>
    private string DescribeSelectionForConfirmation(IReadOnlyList<CleanerFinding> selected)
    {
        var lines = new List<string> { string.Format(Text("Cleaner_Confirm"), selected.Count) };
        foreach (var area in selected.Select(finding => finding.Area).Distinct())
        {
            lines.Add(Text(area switch
            {
                CleanerArea.Privacy => "Cleaner_PrivacyConfirmation",
                CleanerArea.JunkFiles => "Cleaner_JunkFilesConfirmation",
                CleanerArea.Shortcuts => "Cleaner_ShortcutsConfirmation",
                CleanerArea.RegistryDefrag => "Cleaner_RegistryDefragConfirmation",
                CleanerArea.Registry => "Cleaner_RegistryConfirmation",
                CleanerArea.Disk => "Cleaner_DiskConfirmation",
                _ => throw new ArgumentOutOfRangeException(nameof(area))
            }));
        }
        if (selected.Any(finding => finding.Target is CleanerFileTarget or CleanerRegistryTarget))
            lines.Add(Text(Settings.Options.BackupBeforeCleaning ? "Cleaner_BackupOn" : "Cleaner_BackupOff"));
        return string.Join(Environment.NewLine, lines);
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (IsTrialMode) { Status = Text("TrialMode_Blocked"); return; }
        if (_tasks.IsTaskRunning) { Status = Text("Cleaner_Wait"); return; }
        if (!await Settings.FlushAsync()) { Status = Settings.Status; return; }
        if (!ReferenceEquals(_scannedOptions, Settings.Options)) { Status = Text("Cleaner_Rescan"); return; }
        var selected = Results.Where(x => x.IsSelected).Select(x => x.Finding).ToArray();
        var ids = selected.Select(finding => finding.Id).ToArray();
        // Lock both commands while the confirmation dialog is open.
        IsBusy = true;
        try
        {
            var answer = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
            {
                Title = Title, Message = DescribeSelectionForConfirmation(selected),
                ConfirmButtonText = ApplyLabel, CancelButtonText = CancelLabel
            });
            if (!answer.Confirmed) return;
            var active = selected.Where(item => item.Target is CleanerHiveTarget { RequiresRestart: true })
                .Select(item => item.Detail).ToArray();
            if (active.Length > 0)
            {
                var restart = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
                {
                    Title = Text("WindowsStatus_RestartRequiredTitle"),
                    Message = Text("Cleaner_HiveRestartWarning") + Environment.NewLine + string.Join(Environment.NewLine, active),
                    ConfirmButtonText = ApplyLabel, CancelButtonText = CancelLabel
                });
                if (!restart.Confirmed) return;
            }
            if (IsTrialMode) { Status = Text("TrialMode_Blocked"); return; }
            if (!ReferenceEquals(_scannedOptions, Settings.Options) || _tasks.IsTaskRunning) { Status = Text("Cleaner_Rescan"); return; }
        }
        catch (Exception ex)
        {
            _log.LogError($"Cleaner confirmation: {ex.Message}", ex);
            Status = ex.Message;
            return;
        }
        finally { IsBusy = false; }
        var confirmed = ids.ToHashSet();
        foreach (var category in CategoryReports) category.SnapshotSelection(confirmed);
        HasCleanupReport = true;
        RefreshReport();
        IReadOnlyList<CleanerItemResult> outcomes = [];
        var run = await RunAsync(async ct =>
        {
            var result = await _cleaner.ApplyAsync(ids, CreateProgress(), ct);
            outcomes = result.Items;
            _reportErrorCount = result.Errors.Count;
            _reportCancelled = result.IsCancelled;
            Status = result.IsCancelled ? Text("Cleaner_Cancelled") : string.Format(Text("Cleaner_ApplyComplete"), result.Completed, result.Errors.Count);
            if (outcomes.Any(item => item.PendingRestart)) Status += Environment.NewLine + Text("Common_RestartRequired");
            Notices = string.Join(Environment.NewLine, new[] { Notices }.Concat(result.Errors).Where(text => !string.IsNullOrWhiteSpace(text)));
            // Record the final outcome independently of coalesced progress updates.
            var output = result.Errors.Count > 0 ? $"{Status}{Environment.NewLine}{Notices}" : Status;
            _tasks.UpdateDetailedProgress(new TaskProgressDetail
            {
                StatusText = Title,
                TerminalOutput = output,
                DetailedMessage = output,
                LogLevel = result.Errors.Count > 0 ? WinOptimizer.Core.Features.Common.Enums.LogLevel.Error : WinOptimizer.Core.Features.Common.Enums.LogLevel.Info
            });
        });
        if (run == RunResult.Cancelled)
        {
            _reportCancelled = true;
        }
        if (run == RunResult.Failed) _reportErrorCount++;
        ShowRemainingItems(outcomes);
        _scannedOptions = null;
        RefreshReviewState();
        RefreshReport();
    }

    private Dictionary<CleanerArea, List<SelectableResultGroup>> BuildGroups(IEnumerable<CleanerResultItem> items)
    {
        var groupsByArea = new Dictionary<CleanerArea, List<SelectableResultGroup>>();
        foreach (var group in items
                     .GroupBy(item => (item.Finding.Area, item.Finding.LabelKey)))
        {
            var bytes = group.Where(item => item.CanClean).Sum(item => item.Finding.Bytes);
            var resultGroup = new SelectableResultGroup(group.Key.LabelKey, group.ToArray(),
                bytes > 0 ? CleanerVisuals.FormatSize(bytes) : "", CleanerVisuals.IconFor(group.Key.Area), _localization);
            ResultGroups.Add(resultGroup);
            if (!groupsByArea.TryGetValue(group.Key.Area, out var categoryGroups))
                groupsByArea.Add(group.Key.Area, categoryGroups = []);
            categoryGroups.Add(resultGroup);
        }
        return groupsByArea;
    }

    /// <summary>Keep the original scan totals and show only unfinished work, even after cancellation or backup failure.</summary>
    private void ShowRemainingItems(IReadOnlyList<CleanerItemResult> outcomes)
    {
        var completed = outcomes.Where(item => item.Succeeded).Select(item => item.Finding.Id).ToHashSet();
        var byArea = outcomes.ToLookup(item => item.Finding.Area);
        ClearGroups();
        foreach (var item in Results) item.ShowSelection = false;
        var groups = BuildGroups(Results.Where(item => item.CanClean && !completed.Contains(item.Finding.Id)));
        foreach (var category in CategoryReports)
        {
            category.ReviewGroups = groups.GetValueOrDefault(category.Area) ?? [];
            category.SetOutcomes(byArea[category.Area]);
        }
        if (!HasCategoryItems)
            SelectedCategory = CategoryReports.FirstOrDefault(category => category.ReviewGroups.Count > 0) ?? SelectedCategory;
        OnPropertyChanged(nameof(SelectedCategoryGroups));
        OnPropertyChanged(nameof(HasCategoryItems));
        OnPropertyChanged(nameof(HasEmptyCategory));
    }

    private async Task<RunResult> RunAsync(Func<CancellationToken, Task> operation)
    {
        IsBusy = true;
        CancellationTokenSource? cts = null;
        try
        {
            cts = _tasks.StartTask(Title, isIndeterminate: true);
            _operationCts = cts;
            await operation(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            return RunResult.Completed;
        }
        catch (OperationCanceledException)
        {
            if (_scannedOptions is null) { ClearResults(); HasScanned = false; }
            Status = Text("Cleaner_Cancelled");
            return RunResult.Cancelled;
        }
        catch (Exception ex)
        {
            if (_scannedOptions is null) ClearResults();
            _log.LogError($"Cleaner: {ex.Message}", ex);
            Status = ex.Message;
            _tasks.UpdateDetailedProgress(new TaskProgressDetail
            {
                LogLevel = WinOptimizer.Core.Features.Common.Enums.LogLevel.Error,
                StatusText = Title, TerminalOutput = ex.Message
            });
            return RunResult.Failed;
        }
        finally
        {
            if (IsScanning)
            {
                IsScanning = false;
                ScanProgress = null;
                IsScanCancelling = false;
                _scanSelection = [];
            }
            _operationCts = null;
            if (cts is not null) _tasks.CompleteTask();
            IsBusy = false;
        }
    }

    private IProgress<CleanerProgress> CreateProgress()
    {
        var owner = _operationCts;
        return new CleanerProgressReporter(value =>
        {
            // Ignore callbacks queued by an operation that has already stopped or been cancelled.
            if (!IsBusy || !ReferenceEquals(owner, _operationCts) || owner?.IsCancellationRequested != false) return;
            if (IsScanning && value.ScanStage is not null) ScanProgress = value;
            var message = ProgressMessage(value);
            var status = value.IsIndeterminate
                ? $"{message} — {Text("Cleaner_Discovering")}: {value.Completed:N0}"
                : FormatProgress(value, message);
            _tasks.UpdateDetailedProgress(new TaskProgressDetail
            {
                Progress = value.Percentage, IsIndeterminate = value.IsIndeterminate,
                StatusText = message, TerminalOutput = status, IsProgressIndicator = true
            });
        });
    }

    private string ProgressMessage(CleanerProgress value) =>
        value.Message.StartsWith("Cleaner_", StringComparison.Ordinal) ? Text(value.Message) : value.Message;

    private string FormatProgress(CleanerProgress value, string message) =>
        string.Format(Text("Cleaner_MeasuredProgress"), message, value.Stage, value.Stages, value.Completed, value.Total, value.Percentage);

    [RelayCommand] private void SelectAll() { if (CanSelectResults) foreach (var result in Results) result.IsSelected = true; }
    [RelayCommand] private void ClearSelection() { if (CanSelectResults) foreach (var result in Results) result.IsSelected = false; }
    private void ClearGroups()
    {
        foreach (var group in ResultGroups) group.Dispose();
        ResultGroups.Clear();
    }

    private void ClearResults()
    {
        ClearGroups();
        foreach (var result in Results) result.PropertyChanged -= OnSelectionChanged;
        Results.Clear();
        CategoryReports.Clear();
        SelectedCategory = null;
        _reportsByArea.Clear();
        HasCleanupReport = false;
        _reportCancelled = false;
        _reportErrorCount = 0;
        _selectedCount = 0;
        _selectedBytes = 0;
        RefreshResultSummary();
        RefreshReport();
    }

    /// <summary>Publishes counters after a scan/reset; selection changes update their cached totals in constant time.</summary>
    private void RefreshResultSummary()
    {
        OnPropertyChanged(nameof(ResultCount));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasEmptyResults));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedSize));
        OnPropertyChanged(nameof(ShowReviewItems));
    }
    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CleanerResultItem.IsSelected)) return;
        if (sender is CleanerResultItem result)
        {
            _selectedCount += result.IsSelected ? 1 : -1;
            _selectedBytes += result.IsSelected ? result.Finding.Bytes : -result.Finding.Bytes;
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(SelectedSize));
            OnPropertyChanged(nameof(OutcomeCount));
            OnPropertyChanged(nameof(ReportSpace));
            if (!HasCleanupReport && _reportsByArea.TryGetValue(result.Finding.Area, out var category)) category.SelectionChanged(result);
        }
        else
        {
            if (!_restoringAreaSelection)
            {
                _areaSelectionEdited = true;
                _areaSelectionSaveTask = SaveAreaSelectionAsync(_areaSelectionSaveTask, Areas.Where(x => x.IsSelected).Select(x => x.Value).ToArray());
            }
            ScanCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CategorySummary));
        }
        ApplyCommand.NotifyCanExecuteChanged();
    }
    /// <summary>Marks a consumed or changed scan read-only until a fresh scan supplies current evidence.</summary>
    private void RefreshReviewState()
    {
        OnPropertyChanged(nameof(RequiresRescan));
        OnPropertyChanged(nameof(CanSelectResults));
        OnPropertyChanged(nameof(CanBrowseResults));
        ApplyCommand.NotifyCanExecuteChanged();
    }
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(Settings.Options)) RefreshReviewState(); }
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(string.Empty);
        foreach (var area in Areas) area.RefreshText();
        foreach (var card in ScanAreaCards) card.RefreshText();
        foreach (var result in Results) result.RefreshText();
        foreach (var group in ResultGroups) group.RefreshText();
        foreach (var report in CategoryReports) report.RefreshText();
    }

    /// <summary>Publishes numerical scan/cleanup snapshots independently from technical diagnostic text.</summary>
    private void RefreshReport()
    {
        foreach (var property in new[] { nameof(HasCleanupReport), nameof(HasSummary), nameof(ShowReviewItems), nameof(ShowFileSpace), nameof(ShowRegistryData),
            nameof(RemovedCount), nameof(ReportErrorCount), nameof(ReportTitle), nameof(ReportDescription), nameof(OutcomeLabel),
            nameof(OutcomeCount), nameof(IssueLabel), nameof(IssueCount), nameof(ReportSpace), nameof(SpaceLabel),
            nameof(HasScanStatus) }) OnPropertyChanged(property);
    }
    public void Dispose()
    {
        _applicationModeService.ModeChanged -= OnApplicationModeChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
        Settings.PropertyChanged -= OnSettingsChanged;
        foreach (var area in Areas) area.PropertyChanged -= OnSelectionChanged;
        ClearResults();
    }
}
