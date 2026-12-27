using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Disks;
using WinOptimizer.UI.Features.Common.Helpers;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Utilities;
using Windows.Storage;
using Launcher = Windows.System.Launcher;

namespace WinOptimizer.UI.Features.Disks;

public sealed partial class DiskRecoveryPage : Page
{
    private readonly ILocalizationService _text = App.Services.GetRequiredService<ILocalizationService>();
    private readonly IApplicationModeService _mode = App.Services.GetRequiredService<IApplicationModeService>();
    private readonly IDiskToolsService _tools = App.Services.GetRequiredService<IDiskToolsService>();
    private readonly IFilePickerService _picker = App.Services.GetRequiredService<IFilePickerService>();
    private readonly IDialogService _dialogs = App.Services.GetRequiredService<IDialogService>();
    private readonly DispatcherQueueTimer _searchTimer;
    private readonly HashSet<int> _selected = [];
    private readonly HashSet<int> _completed = [];
    private IReadOnlyList<DiskRecoveryVolume>? _volumes;
    private RecoveryBrowser? _browser;
    private RecoveryFolderChoice? _folder;
    private RecoveryFileRow[] _visible = [];
    private CancellationTokenSource? _queryCancellation;
    private DiskRecoveryResult? _output;
    private string? _activity;
    private int _percent;
    private bool _updatingFilters;
    private bool _bulkSelection;
    private bool _choosingDestination;
    private int _visibleSelectable;
    private int _visibleSelected;

    public DiskToolsViewModel Operation { get; } = App.Services.GetRequiredService<DiskToolSessions>().Get(DiskTool.Recovery);

    public DiskRecoveryPage()
    {
        InitializeComponent();
        PopupHandler.AttachMenu(FolderLocations, ["RootLocation", "DesktopLocation", "UnknownLocation"], FlyoutPlacementMode.Bottom);
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(200);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += async (_, _) => await UpdateFilesAsync();
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }

    public string T(string key) => _text.GetString(key);
    private string T(string key, params object[] args) => _text.GetString(key, args);

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _text.LanguageChanged += Language_Changed;
        _mode.ModeChanged += Mode_Changed;
        Operation.PropertyChanged += Operation_Changed;
        Bindings.Update();
        UpdateControls();
        if (_volumes is null && !Operation.IsBusy) await RefreshVolumesAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _text.LanguageChanged -= Language_Changed;
        _mode.ModeChanged -= Mode_Changed;
        Operation.PropertyChanged -= Operation_Changed;
    }

    private void Language_Changed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(async () =>
    {
        Bindings.Update();
        ShowVolumes();
        BuildBrowserFilters();
        UpdateControls();
        await UpdateFilesAsync();
    });

    private void Mode_Changed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Operation.RefreshAvailability);
    private void Operation_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DiskToolsViewModel.CanWrite) or nameof(DiskToolsViewModel.CanCancel)) UpdateControls();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshVolumesAsync();

    private async Task RefreshVolumesAsync()
    {
        await Operation.RunAsync(async ct =>
        {
            _volumes = await _tools.GetRecoveryVolumesAsync(ct);
            ShowVolumes();
        });
        UpdateControls();
    }

    private void ShowVolumes()
    {
        if (_volumes is null) return;
        var root = (Volumes.SelectedItem as RecoveryVolumeRow)?.Volume.Root;
        var rows = _volumes.Select(volume =>
        {
            var label = string.IsNullOrWhiteSpace(volume.Label) ? T("Recovery_Drive") : volume.Label;
            var used = Math.Max(0, volume.TotalBytes - volume.FreeBytes);
            var culture = CultureInfo.CurrentCulture;
            return new RecoveryVolumeRow(volume, $"{label} ({volume.Root[..2]})",
                volume.CanScan ? volume.FileSystem : $"{volume.FileSystem} · {T("Recovery_Unsupported")}",
                T("Recovery_DriveCapacity", ByteSizeFormatter.FormatBytes(used, culture), ByteSizeFormatter.FormatBytes(volume.TotalBytes, culture)),
                volume.TotalBytes <= 0 ? 0 : Math.Clamp(100d * used / volume.TotalBytes, 0, 100));
        }).ToArray();
        Volumes.ItemsSource = rows;
        Volumes.SelectedItem = rows.FirstOrDefault(row => row.Volume.Root == root) ??
            rows.FirstOrDefault(row => row.Volume.CanScan) ?? rows.FirstOrDefault();
    }

    private void Volumes_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (Volumes.SelectedItem is not RecoveryVolumeRow { Volume.CanScan: true } row) return;
        var deepScan = ReferenceEquals(sender, StartDeepScan);
        var browser = await RunWithProgressAsync("Recovery_Scanning", async (progress, ct) =>
        {
            var scan = await _tools.ScanDeletedFilesAsync(row.Volume.Root, progress, ct, deepScan);
            return await Task.Run(() => new RecoveryBrowser(scan, ct), ct);
        });
        if (browser is null) return;
        _browser = browser;
        _folder = null;
        _selected.Clear();
        _completed.Clear();
        BuildBrowserFilters();
        UpdateControls();
        await UpdateFilesAsync();
        Search.Focus(FocusState.Programmatic);
    }

    private void ChangeSource_Click(object sender, RoutedEventArgs e)
    {
        _browser = null;
        _folder = null;
        _visible = [];
        _visibleSelectable = _visibleSelected = 0;
        _selected.Clear();
        _completed.Clear();
        _output = null;
        _searchTimer.Stop();
        _queryCancellation?.Cancel();
        Search.Text = "";
        CompactFolders.ItemsSource = Folders.ItemsSource = FileTypes.ItemsSource = Qualities.ItemsSource = FileList.ItemsSource = null;
        FolderBreadcrumb.ItemsSource = null;
        Operation.Report("");
        UpdateControls();
        Volumes.Focus(FocusState.Programmatic);
    }

    private void BuildBrowserFilters()
    {
        if (_browser is not { } browser) return;
        var current = (FileTypes.SelectedItem as RecoveryTypeChoice)?.Extension;
        var currentQuality = (Qualities.SelectedItem as RecoveryQualityChoice)?.Quality;
        var types = new[] { new RecoveryTypeChoice(null, T("Recovery_AllTypes")) }
            .Concat(browser.Extensions.Select(extension => new RecoveryTypeChoice(extension,
                extension.Length == 0 ? T("Recovery_NoExtension") : extension[1..].ToUpperInvariant())))
            .ToArray();
        _updatingFilters = true;
        FileTypes.ItemsSource = types;
        FileTypes.SelectedItem = types.FirstOrDefault(type => type.Extension == current) ?? types[0];
        var qualities = new[] { new RecoveryQualityChoice(null, T("Recovery_AllQualities")) }
            .Concat(Enum.GetValues<DiskRecoveryQuality>().Select(quality => new RecoveryQualityChoice(quality, QualityLabel(quality))))
            .ToArray();
        Qualities.ItemsSource = qualities;
        Qualities.SelectedItem = qualities.FirstOrDefault(choice => choice.Quality == currentQuality) ?? qualities[0];
        _updatingFilters = false;
        ShowFolderChoices();
    }

    private void ShowFolderChoices()
    {
        if (_browser is not { } browser) return;
        var folder = _folder?.Path ?? "";
        RecoveryFolderChoice[] children = _folder?.Unknown == true ? [] : browser.Children(folder)
            .Select(path => new RecoveryFolderChoice(path, Path.GetFileName(path))).ToArray();
        _updatingFilters = true;
        CompactFolders.ItemsSource = Folders.ItemsSource = children;
        CompactFolders.SelectedItem = null;
        CompactFolders.Visibility = Visible(children.Length != 0);
        _updatingFilters = false;

        var root = new RecoveryFolderChoice("", browser.Scan.Source);
        var unknown = new RecoveryFolderChoice(null, T("Recovery_UnknownFolder"), true);
        var crumbs = new List<RecoveryFolderChoice> { new(null, T("Disks_AllFiles")) };
        if (_folder?.Unknown == true) crumbs.Add(unknown);
        else if (_folder is not null)
        {
            crumbs.Add(root);
            var ancestors = new Stack<RecoveryFolderChoice>();
            for (var path = folder; path.Length != 0; path = RecoveryBrowser.Parent(path))
                ancestors.Push(new RecoveryFolderChoice(path, Path.GetFileName(path)));
            crumbs.AddRange(ancestors);
        }
        FolderBreadcrumb.ItemsSource = crumbs;

        RootLocation.Text = root.Label;
        RootLocation.Tag = root;
        DesktopLocation.Tag = browser.DesktopFolder is { } desktop ? new RecoveryFolderChoice(desktop, T("Recovery_Desktop")) : null;
        DesktopLocation.Visibility = Visible(DesktopLocation.Tag is not null);
        UnknownLocation.Tag = unknown;
        UnknownLocation.Visibility = Visible(browser.HasUnknown);
    }

    private async void Folders_ItemClick(object sender, ItemClickEventArgs e) =>
        await SelectFolderAsync(e.ClickedItem);

    private async void CompactFolders_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingFilters) await SelectFolderAsync(CompactFolders.SelectedItem);
    }

    private async void FolderBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs e) =>
        await SelectFolderAsync(e.Item);

    private async void FolderLocation_Click(object sender, RoutedEventArgs e) =>
        await SelectFolderAsync(((MenuFlyoutItem)sender).Tag);

    private async Task SelectFolderAsync(object? item)
    {
        if (item is not RecoveryFolderChoice choice) return;
        var target = choice is { Path: null, Unknown: false } ? null : choice;
        if (target?.Path == _folder?.Path && target?.Unknown == _folder?.Unknown) return;
        _folder = target;
        ShowFolderChoices();
        await UpdateFilesAsync();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_browser is null) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingFilters) await UpdateFilesAsync();
    }

    private async Task UpdateFilesAsync()
    {
        if (_browser is not { } browser) return;
        _searchTimer.Stop();
        _queryCancellation?.Cancel();
        using var request = new CancellationTokenSource();
        _queryCancellation = request;
        var folder = _folder;
        var extension = (FileTypes.SelectedItem as RecoveryTypeChoice)?.Extension;
        var quality = (Qualities.SelectedItem as RecoveryQualityChoice)?.Quality;
        var query = Search.Text;
        try
        {
            var matches = await Task.Run(() => browser.Match(folder?.Path, folder?.Unknown == true, extension, quality, query, request.Token), request.Token);
            if (request.IsCancellationRequested || browser != _browser) return;
            var unknown = T("Recovery_UnknownFolder");
            var estimated = T("Recovery_Estimated");
            var signature = T("Recovery_FoundBySignature");
            var restored = T("Recovery_RestoredItem");
            var culture = CultureInfo.CurrentCulture;
            var rows = new RecoveryFileRow[matches.Count];
            int selectableCount = 0, selectedCount = 0;
            for (int index = 0; index < matches.Count; index++)
            {
                var item = matches[index];
                var path = item.Folder is null ? unknown : Path.Join(browser.Scan.Source, item.Folder);
                var complete = _completed.Contains(item.Id);
                var selectable = item.CanRestore && !complete;
                var selected = _selected.Contains(item.Id);
                if (selectable) selectableCount++;
                if (selected) selectedCount++;
                var qualityLabel = QualityLabel(item.Quality);
                var details = Path.Join(path, item.Name);
                if (complete) details += Environment.NewLine + restored;
                var estimateLabel = item.FoundBySignature ? signature : estimated;
                if (item.IsEstimated) details += Environment.NewLine + estimateLabel;
                rows[index] = new RecoveryFileRow(item, path, details, estimateLabel, qualityLabel, selectable,
                    selected, SelectionChanged, culture);
            }
            _visible = rows;
            FileList.ItemsSource = _visible;
            _visibleSelectable = selectableCount;
            _visibleSelected = selectedCount;
            EmptyResults.Text = T(browser.Scan.Files.Count == 0 ? "Recovery_NoFiles" : "Recovery_NoMatches");
            EmptyResults.Visibility = Visible(matches.Count == 0);
            ResultsCount.Text = T("Recovery_ResultsCount", matches.Count, browser.Scan.Files.Count);
            UpdateSelection();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_queryCancellation == request) _queryCancellation = null;
        }
    }

    private void SelectionChanged(int id, bool selected)
    {
        if (selected ? _selected.Add(id) : _selected.Remove(id))
            _visibleSelected += selected ? 1 : -1;
        if (!_bulkSelection) UpdateSelection();
    }

    private void SelectVisible_Click(object sender, RoutedEventArgs e)
    {
        var rows = _visible.Where(row => row.IsSelectable).ToArray();
        var select = rows.Any(row => row.IsSelected != true);
        _bulkSelection = true;
        foreach (var row in rows) row.IsSelected = select;
        _bulkSelection = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        SelectVisible.IsChecked = _visibleSelected == 0 ? false : _visibleSelected == _visibleSelectable ? true : null;
        SelectVisible.IsEnabled = !Operation.IsBusy && !_choosingDestination && _visibleSelectable != 0;
        SelectedCount.Text = T("Recovery_SelectedCount", _selected.Count);
        Recover.IsEnabled = _browser is not null && _selected.Count != 0 && Operation.CanWrite && !_choosingDestination;
    }

    private async void Recover_Click(object sender, RoutedEventArgs e)
    {
        if (_browser is not { } browser || !Operation.CanWrite || _selected.Count == 0 || _choosingDestination) return;
        var selection = _selected.Order().ToArray();
        _choosingDestination = true;
        UpdateControls();
        try
        {
            if (_picker.PickFolder(T("Disks_RestoreDestination")) is not { } folder) return;
            if (string.Equals(Path.GetPathRoot(folder), browser.Scan.Source, StringComparison.OrdinalIgnoreCase))
            {
                var confirm = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
                {
                    Title = T("Recovery_SameVolume"),
                    Message = T("Recovery_SameVolumeMessage"),
                    Items = [folder],
                    ConfirmButtonText = T("Recovery_Restore"),
                    CancelButtonText = T("Button_Cancel")
                });
                if (!confirm.Confirmed) return;
            }
            if (_browser != browser || !Operation.CanWrite) return;
            _output = null;
            var outcome = await RunWithProgressAsync("Recovery_Restoring",
                (progress, ct) => _tools.RecoverDeletedFilesAsync(browser.Scan, selection, folder, progress, ct), write: true);
            if (outcome is null) return;
            _output = outcome;
            _completed.UnionWith(outcome.Recovered);
            _selected.ExceptWith(outcome.Recovered);
            var summary = T("Recovery_Outcome", outcome.Recovered.Count, outcome.Failed.Count);
            if (outcome.Cancelled) summary += " " + T("Disks_Cancelled");
            Operation.Report(summary, outcome.Failed.Count != 0 ? InfoBarSeverity.Warning :
                outcome.Cancelled ? InfoBarSeverity.Informational : InfoBarSeverity.Success);
            await UpdateFilesAsync();
        }
        finally
        {
            _choosingDestination = false;
            UpdateControls();
        }
    }

    private async Task<T?> RunWithProgressAsync<T>(string activity, Func<IProgress<int>, CancellationToken, Task<T>> action,
        bool write = false) where T : class
    {
        T? result = null;
        await Operation.RunAsync(async ct =>
        {
            _activity = activity;
            _percent = 0;
            UpdateControls();
            var progress = new Progress<int>(value =>
            {
                if (_activity != activity) return;
                _percent = value;
                UpdateStatus();
            });
            result = await action(progress, ct);
        }, write: write);
        _activity = null;
        UpdateControls();
        return result;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Operation.Cancel();

    private async void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        if (_output?.Folder is not { } path) return;
        await Operation.RunAsync(async _ =>
        {
            if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path)))
                throw new IOException(path);
        }, clearResult: false);
    }

    private async void OutputDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_output is not { Failed.Count: > 0 } outcome) return;
        var list = new ListView { MaxHeight = 380, SelectionMode = ListViewSelectionMode.None };
        list.ItemsSource = outcome.Failed.Select(failure =>
            $"{Path.Join(failure.Item.Folder, failure.Item.Name)}{Environment.NewLine}{failure.Reason}").ToArray();
        await _dialogs.ShowCustomContentDialogAsync(T("Recovery_Details"), list, T("Button_Close"));
    }

    private void UpdateControls()
    {
        if (ScanHeading is null || Qualities is null || OpenOutput is null) return;
        var scan = _browser is not null;
        var busy = Operation.IsBusy;
        VolumeChooser.Visibility = Visible(!scan);
        Results.Visibility = Visible(scan);
        RefreshVolumes.Visibility = StartScan.Visibility = StartDeepScan.Visibility = Visible(!scan);
        ChangeSource.Visibility = Visible(scan);
        RefreshVolumes.IsEnabled = ChangeSource.IsEnabled = !busy && !_choosingDestination;
        StartScan.IsEnabled = StartDeepScan.IsEnabled = !busy && Volumes.SelectedItem is RecoveryVolumeRow { Volume.CanScan: true };
        Volumes.IsEnabled = FileList.IsEnabled = Folders.IsEnabled = CompactFolders.IsEnabled =
            Search.IsEnabled = FileTypes.IsEnabled = Qualities.IsEnabled = FolderBreadcrumb.IsEnabled =
            FolderLocations.IsEnabled = !busy && !_choosingDestination;
        CancelOperation.Visibility = Visible(Operation.CanCancel);
        ProgressTrack.Visibility = Visible(busy);
        Progress.IsIndeterminate = _activity is null;
        OpenOutput.Visibility = Visible(_output?.Folder is not null);
        OutputDetails.Visibility = Visible(_output is { Failed.Count: > 0 });
        OpenOutput.IsEnabled = OutputDetails.IsEnabled = !busy;
        ScanHeading.Text = T(scan ? "Cleaner_Results" : "Scan_ReadyTitle");
        SourceTitle.Text = _browser?.Scan.Source ?? (Volumes.SelectedItem as RecoveryVolumeRow)?.Name ?? "";
        SourceTitle.Visibility = Visible((scan || _activity is not null) && SourceTitle.Text.Length > 0);
        UpdateStatus();
        UpdateSelection();
    }

    private void UpdateStatus()
    {
        Progress.Value = _percent;
        OperationStatus.Text = _activity is not null ? T(_activity, _percent) :
            _browser is not null ? T(Operation.CanWrite ? "Recovery_Select" : "Disks_NormalMode") :
            _volumes is { Count: 0 } ? T("Recovery_NoVolumes") :
            Volumes.SelectedItem is RecoveryVolumeRow row ? row.Name + " · " + row.Format : T("Recovery_ChooseDrive");
    }

    private void ScanBanner_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ScanArtwork.Visibility = Visible(e.NewSize.Width >= 620);

    private void FilterToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 580;
        Grid.SetColumnSpan(Search, compact ? 4 : 2);
        Grid.SetRow(FileTypes, compact ? 1 : 0);
        Grid.SetRow(Qualities, compact ? 1 : 0);
        Grid.SetColumn(FileTypes, compact ? 0 : 2);
        Grid.SetColumn(Qualities, compact ? 2 : 3);
        Grid.SetColumnSpan(FileTypes, compact ? 2 : 1);
        Grid.SetColumnSpan(Qualities, compact ? 2 : 1);
        ((Grid)sender).RowSpacing = compact ? 8 : 0;
    }

    private void ResultsLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 680;
        FolderColumn.Width = narrow ? new GridLength(0) : new GridLength(184);
        FolderRow.Height = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        TableRow.Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        FolderPane.Visibility = Visible(!narrow);
        CompactFolderPane.Visibility = Visible(narrow);
        Grid.SetRow(FilePane, narrow ? 1 : 0);
        FilePane.Margin = narrow ? new Thickness(12, 4, 12, 0) : new Thickness(0, 0, 12, 0);
    }

    private void FileList_SizeChanged(object sender, SizeChangedEventArgs e) =>
        FileListClip.Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height);

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private string QualityLabel(DiskRecoveryQuality quality) => quality switch
    {
        DiskRecoveryQuality.Complete => T("Recovery_QualityComplete"),
        DiskRecoveryQuality.Estimated => T("Recovery_QualityEstimated"),
        DiskRecoveryQuality.Partial => T("Recovery_QualityPartial"),
        _ => T("Recovery_QualityUnavailable")
    };
}

public sealed record RecoveryVolumeRow(DiskRecoveryVolume Volume, string Name, string Format, string Space, double UsedPercent);
public sealed record RecoveryFolderChoice(string? Path, string Label, bool Unknown = false)
{
    public override string ToString() => Label;
}

internal sealed record RecoveryTypeChoice(string? Extension, string Label)
{
    public override string ToString() => Label;
}

internal sealed record RecoveryQualityChoice(DiskRecoveryQuality? Quality, string Label)
{
    public override string ToString() => Label;
}

public sealed class RecoveryFileRow(DiskRecoveryItem item, string path, string details, string estimateLabel, string qualityLabel, bool selectable, bool selected,
    Action<int, bool> changed, CultureInfo culture) : ObservableObject
{
    private bool? _selected = selected;
    public string Name => item.Name;
    public string PathLabel { get; } = path;
    public string Details { get; } = details;
    public string EstimateLabel { get; } = estimateLabel;
    public string QualityLabel { get; } = qualityLabel;
    public double Health => item.HealthPercent;
    public string HealthText => (item.HealthPercent / 100d).ToString("P0", culture);
    public Visibility EstimateVisibility => item.IsEstimated ? Visibility.Visible : Visibility.Collapsed;
    public string Size => ByteSizeFormatter.FormatBytes(item.Size, culture);
    public string Type => item.Extension.Length == 0 ? "–" : item.Extension[1..].ToUpperInvariant();
    public string Modified => item.Modified is { } date
        ? (date.Kind == DateTimeKind.Utc ? date.ToLocalTime() : date).ToString("d", culture) : "–";
    public bool IsSelectable { get; } = selectable;
    public bool? IsSelected
    {
        get => _selected;
        set
        {
            if (IsSelectable && SetProperty(ref _selected, value)) changed(item.Id, value == true);
        }
    }
}
