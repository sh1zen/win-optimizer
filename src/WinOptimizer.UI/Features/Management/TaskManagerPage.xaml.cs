using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Extensions;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.SystemInformation.Interfaces;
using WinOptimizer.Core.Features.SystemInformation.Models;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.UI.Features.Common.Helpers;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Management.ViewModels;

namespace WinOptimizer.UI.Features.Management;

internal enum TaskManagerTab { Processes }

public sealed partial class TaskManagerPage : Page
{
    private readonly ILocalizationService _localization;
    private readonly IFilePickerService _picker;
    private readonly IFileUsageService _files;
    private readonly IDialogService _dialogs;
    private readonly ISystemInformationService _inventory;
    private readonly Func<ISystemMonitorService> _createMonitor;
    private readonly Func<TaskManagerPerformance, ProcessMonitorView> _createProcessView;
    private readonly SemaphoreSlim _performanceGate = new(1, 1);
    private CancellationTokenSource? _performance;
    private CancellationTokenSource? _fileOperation;
    private WindowsFileDrop? _fileDrop;
    private string? _selectedPath;
    private bool _visible;
    private bool _focusProcessSearch;

    public TaskManagerPage() : this(App.Services.GetRequiredService<ILocalizationService>(),
        App.Services.GetRequiredService<IFilePickerService>(), App.Services.GetRequiredService<IFileUsageService>(),
        App.Services.GetRequiredService<IDialogService>(), App.Services.GetRequiredService<ISystemInformationService>(),
        () => App.Services.GetRequiredKeyedService<ISystemMonitorService>(typeof(TaskManagerPage)),
        performance => new ProcessMonitorView(App.Services.GetRequiredService<ProcessMonitorViewModel>(), performance)) { }

    public TaskManagerPage(ILocalizationService localization, IFilePickerService picker, IFileUsageService files,
        IDialogService dialogs, ISystemInformationService inventory, Func<ISystemMonitorService> createMonitor,
        Func<TaskManagerPerformance, ProcessMonitorView> createProcessView)
    {
        _localization = localization;
        _picker = picker;
        _files = files;
        _dialogs = dialogs;
        _inventory = inventory;
        _createMonitor = createMonitor;
        _createProcessView = createProcessView;
        InitializeComponent();
        // The compositor still uses the outgoing view during the Pivot transition.
        Sections.PivotItemUnloaded += (_, args) =>
        {
            if (args.Item == OverviewSection && !ReferenceEquals(Sections.SelectedItem, OverviewSection))
                OverviewSection.Content = null;
        };
        Loaded += (_, _) => { _visible = true; UpdateSection(); };
        Unloaded += (_, _) => { _visible = false; UpdateSection(); };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _focusProcessSearch = e.Parameter is TaskManagerTab.Processes;
        Sections.SelectedItem = OverviewSection;
    }

    private string T(string key) => _localization.GetString(key);
    private void SectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_visible) UpdateSection();
    }
    private bool FileSectionVisible => _visible && Sections.SelectedItem as PivotItem == FileUsageSection;
    private void DropAreaLoaded(object sender, RoutedEventArgs e)
    {
        if (FileSectionVisible) _fileDrop ??= new WindowsFileDrop(DropArea, ReceivePaths);
    }

    private void DropAreaUnloaded(object sender, RoutedEventArgs e) => StopFileDrop();

    private void StopFileDrop()
    {
        _fileDrop?.Dispose();
        _fileDrop = null;
        DropHighlight.Visibility = Visibility.Collapsed;
    }

    private void UpdateSection()
    {
        if (!_visible || !ReferenceEquals(Sections.SelectedItem, OverviewSection))
        {
            _performance?.Cancel();
            _performance = null;
            if (!_visible) OverviewSection.Content = null;
        }
        else if (_performance is null)
        {
            var performance = new TaskManagerPerformance(_localization);
            var view = _createProcessView(performance);
            view.FocusSearchOnLoad = _focusProcessSearch;
            _focusProcessSearch = false;
            _performance = new();
            OverviewSection.Content = view;
            _ = RunPerformanceAsync(performance, _performance);
        }

        if (FileSectionVisible)
        {
            if (DropArea.IsLoaded) _fileDrop ??= new WindowsFileDrop(DropArea, ReceivePaths);
        }
        else
        {
            StopFileDrop();
            _fileOperation?.Cancel();
        }
    }

    private async Task RunPerformanceAsync(TaskManagerPerformance performance, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            await _performanceGate.WaitAsync(token);
            try
            {
                var monitor = _createMonitor();
                var inventory = LoadInventoryAsync(performance, token);
                try
                {
                    while (true)
                    {
                        try
                        {
                            var sample = await monitor.ReadAsync(token);
                            token.ThrowIfCancellationRequested();
                            performance.Publish(sample);
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            performance.ReportFailure(ex);
                        }
                        await Task.Delay(TimeSpan.FromSeconds(1), token);
                    }
                }
                finally
                {
                    try { await monitor.StopAsync(); }
                    finally { await inventory; }
                }
            }
            finally { _performanceGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) performance.ReportFailure(ex);
            System.Diagnostics.Trace.TraceError(ex.ToString());
        }
        finally
        {
            if (ReferenceEquals(_performance, lifetime)) _performance = null;
            lifetime.Dispose();
        }
    }

    private async Task LoadInventoryAsync(TaskManagerPerformance performance, CancellationToken token)
    {
        try
        {
            var sections = await _inventory.ReadSectionsAsync(
                [SystemInformationCategory.Processors, SystemInformationCategory.Memory,
                 SystemInformationCategory.Graphics, SystemInformationCategory.Storage], token);
            token.ThrowIfCancellationRequested();
            performance.SetInventory(sections);
        }
        catch (SystemInformationException) when (!token.IsCancellationRequested)
        {
            performance.SetInventory([]);
        }
    }

    private async void ChooseFileClick(object sender, RoutedEventArgs e) =>
        await ChooseTargetAsync(() => _picker.PickFile([T("Disks_AllFiles"), "*.*"], T("Disks_SelectFile")));

    private async void ChooseFolderClick(object sender, RoutedEventArgs e) =>
        await ChooseTargetAsync(() => _picker.PickFolder(T("Disks_SelectFolder")));

    private async Task ChooseTargetAsync(Func<string?> pick)
    {
        try
        {
            if (pick() is { } path) await SelectTargetAsync(path);
        }
        catch (COMException ex) { ShowError(ex.Message); }
    }

    private void TargetDragOver(object sender, DragEventArgs e)
    {
        var canDrop = FileSectionVisible && _fileOperation is null && e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = canDrop ? DataPackageOperation.Copy : DataPackageOperation.None;
        DropHighlight.Visibility = canDrop ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void TargetDragLeave(object sender, DragEventArgs e) => DropHighlight.Visibility = Visibility.Collapsed;

    private async void TargetDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DropHighlight.Visibility = Visibility.Collapsed;
        if (!FileSectionVisible || _fileOperation is not null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var dropSession = _fileDrop;
        var deferral = e.GetDeferral();
        string? path = null;
        try { path = FirstPath((await e.DataView.GetStorageItemsAsync()).Select(item => item.Path)); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            if (FileSectionVisible && dropSession == _fileDrop) ShowError(ex.Message);
        }
        finally { deferral.Complete(); }
        if (path is not null && dropSession == _fileDrop) await SelectTargetAsync(path);
    }

    private static string? FirstPath(IEnumerable<string> paths) =>
        paths.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));

    private async void ReceivePaths(IReadOnlyList<string> paths)
    {
        if (FirstPath(paths) is { } path) await SelectTargetAsync(path);
    }

    private async Task SelectTargetAsync(string path)
    {
        if (!FileSectionVisible || _fileOperation is not null) return;
        _selectedPath = path;
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        TargetName.Text = name.Length == 0 ? path : name;
        TargetPath.Text = path;
        ToolTipService.SetToolTip(TargetPath, path);
        TargetCard.Visibility = Visibility.Visible;
        await CheckSelectedAsync();
    }

    private async void CheckAgainClick(object sender, RoutedEventArgs e) => await CheckSelectedAsync();

    private Task CheckSelectedAsync() => _selectedPath is { } path
        ? RunFileActionAsync(token => ScanAsync(path, token)) : Task.CompletedTask;

    private async Task ScanAsync(string path, CancellationToken token)
    {
        ClearResults();
        var result = await _files.FindAsync(path, token);
        token.ThrowIfCancellationRequested();
        var action = T("TaskManager_End");
        FileResults.ItemsSource = result.Processes.Select(process => new FileUsageRow(process, action,
            _localization.GetString("TaskManager_Handles", process.HandleCount), path)).ToArray();
        FileSummary.Text = _localization.GetString("TaskManager_Found", result.Processes.Count, result.CapturedAt.LocalDateTime);
        ScanCoverage.Text = _localization.GetString("TaskManager_Checked", result.HandlesChecked,
            result.UnavailableProcesses, result.UnavailablePaths);
        ResultHeader.Visibility = Visibility.Visible;
    }

    private async void EndTaskClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FileUsageProcess { TerminableIdentity: { } identity } process } ||
            _selectedPath is not { } path) return;

        await RunFileActionAsync(async token =>
        {
            var response = await _dialogs.ShowConfirmationAsync(new()
            {
                Title = T("TaskManager_End"),
                Message = _localization.GetString("TaskManager_Confirm", process.Name, process.Pid),
                ConfirmButtonText = T("TaskManager_End"),
                CancelButtonText = T("Button_Cancel")
            });
            token.ThrowIfCancellationRequested();
            if (!response.Confirmed) return;
            await _files.EndTaskAsync(identity, token);
            if (token.IsCancellationRequested)
            {
                ClearResults();
                return;
            }
            await ScanAsync(path, token);
        });
    }

    private async Task RunFileActionAsync(Func<CancellationToken, Task> action)
    {
        if (!FileSectionVisible || _fileOperation is not null) return;
        using var lifetime = new CancellationTokenSource();
        _fileOperation = lifetime;
        FileError.IsOpen = false;
        UpdateFileControls();
        try { await action(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is UtilityOperationException or Win32Exception or IOException or
            UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!lifetime.IsCancellationRequested) ShowError(ex.Message); }
        finally
        {
            _fileOperation = null;
            UpdateFileControls();
        }
    }

    private void UpdateFileControls()
    {
        var busy = _fileOperation is not null;
        ChooseFile.IsEnabled = ChooseFolder.IsEnabled = !busy;
        CheckAgain.IsEnabled = !busy && _selectedPath is not null;
        if (busy) DropHighlight.Visibility = Visibility.Collapsed;
        ScanProgress.IsActive = busy;
        ScanProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearResults()
    {
        FileResults.ItemsSource = null;
        FileSummary.Text = ScanCoverage.Text = "";
        ResultHeader.Visibility = Visibility.Collapsed;
        FileError.IsOpen = false;
    }

    private void ShowError(string message)
    {
        FileError.Message = message;
        FileError.IsOpen = true;
    }
}

public sealed record FileUsageRow(FileUsageProcess Process, string EndTaskLabel, string Handles, string Target)
{
    public string Name => Process.Name;
    public string ActionName => $"{EndTaskLabel} · {Name} · PID {Process.Pid}";
    public string Details => $"PID {Process.Pid} · {Handles}";
    public Visibility PathVisibility => Process.Paths.Count == 1 &&
        string.Equals(System.IO.Path.TrimEndingDirectorySeparator(Process.Paths[0]),
            System.IO.Path.TrimEndingDirectorySeparator(Target), StringComparison.OrdinalIgnoreCase)
        ? Visibility.Collapsed : Visibility.Visible;
    public string Path
    {
        get
        {
            var first = System.IO.Path.GetRelativePath(Target, Process.Paths[0]);
            if (first == ".") first = Process.Paths[0];
            return Process.Paths.Count == 1 ? first : $"{first} (+{Process.Paths.Count - 1:N0})";
        }
    }
    public string AllPaths => string.Join(Environment.NewLine, Process.Paths);
    public bool CanEnd => Process.TerminableIdentity is not null;
}
