using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using Microsoft.UI.Xaml.Controls;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Services;
using WinOptimizer.UI.Features.Common.Utilities;
using WinOptimizer.UI.Features.Utilities.ViewModels;

namespace WinOptimizer.UI.Features.Management.ViewModels;

/// <summary>Owns explicit servicing requests, repair options and retained operation reports.</summary>
public partial class WindowsStatusViewModel : UtilityViewModel
{
    private const string RepairTitleKey = "WindowsStatus_Title";
    private readonly IWindowsServicingService _service;
    private readonly IDialogService _dialogs;
    private readonly ITaskProgressService _tasks;
    private readonly ScanCancellationNotifications? _scanNotifications;
    private CancellationTokenSource? _activeTask;
    protected override string TitleKey => RepairTitleKey;
    [ObservableProperty] public partial bool ResetBase { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRepair), nameof(ReportSummary))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial bool RepairVerificationPending { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport), nameof(ShowReport), nameof(ShowReportCard), nameof(ReportTitle), nameof(ReportSummary), nameof(ReportSeverity), nameof(ReportIcon), nameof(ReportActionLabel))]
    [NotifyPropertyChangedFor(nameof(NeedsRepair), nameof(ReportHealthNote), nameof(ProblemCount), nameof(ProblemCategory), nameof(FileIntegrityNote))]
    [NotifyPropertyChangedFor(nameof(AffectedComponentIdentities), nameof(HasAffectedComponentIdentities))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial WindowsServicingReport? Report { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStoreScan), nameof(StoreScanSummary))]
    public partial WindowsServicingReport? StoreScanReport { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveAction), nameof(IsOperationRunning), nameof(OperationLabel), nameof(ProgressTitle))]
    [NotifyPropertyChangedFor(nameof(IsDiagnosing), nameof(ShowReport), nameof(ShowReportCard), nameof(ReportActionLabel))]
    [NotifyPropertyChangedFor(nameof(ProgressCaption), nameof(ProgressPercent), nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(CancelOperationCommand))]
    private partial WindowsServicingRequest? ActiveRequest { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressTitle), nameof(ProgressCaption), nameof(ProgressPercent), nameof(IsProgressIndeterminate))]
    public partial WindowsServicingProgress? OperationProgress { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressCaption))]
    [NotifyCanExecuteChangedFor(nameof(CancelOperationCommand))]
    public partial bool IsCancelling { get; private set; }

    public bool HasReport => Report != null;
    public WindowsServicingAction? ActiveAction => ActiveRequest?.Action;
    public bool IsDiagnosing => ActiveAction == WindowsServicingAction.Diagnosis;
    public bool ShowReport => HasReport && !IsDiagnosing;
    public bool ShowReportCard => ShowReport && ActiveAction != WindowsServicingAction.Repair;
    public bool IsOperationRunning => ActiveAction.HasValue;
    public string OperationLabel => ActiveRequest is { AllowWindowsUpdate: true }
        ? Text("WindowsStatus_WindowsUpdateRepair") : GetActionLabel(ActiveAction);
    public string ProgressTitle => OperationProgress is { } progress ? Text("WindowsStatus_Step" + progress.Step) : OperationLabel;
    public string ProgressCaption => IsCancelling ? Text("Progress_Cancelling")
        : ActiveAction == WindowsServicingAction.Diagnosis ? DiagnosisProgressCaption()
        : ActiveAction == WindowsServicingAction.Repair ? RepairProgressCaption()
        : ActiveAction == WindowsServicingAction.AnalyzeStore
            ? OperationProgress?.OverallPercent is { } percent ? (Math.Floor(percent) / 100).ToString("P0", CultureInfo.CurrentCulture) : ""
        : OperationProgress is { } progress ? $"{progress.Completed:N0} / {progress.Total:N0}" : "";
    public double ProgressPercent => ActiveAction == WindowsServicingAction.Repair ? OperationProgress?.StepPercent ?? 0
        : OperationProgress?.OverallPercent ?? (OperationProgress is { Total: > 0 } progress ? 100.0 * progress.Completed / progress.Total : 0);
    public bool IsProgressIndeterminate => ActiveAction switch
    {
        WindowsServicingAction.Diagnosis => false,
        WindowsServicingAction.Repair => OperationProgress?.StepPercent == null,
        WindowsServicingAction.AnalyzeStore => OperationProgress?.OverallPercent == null,
        _ => OperationProgress is not { Total: > 1 }
    };

    private string RepairProgressCaption()
    {
        if (OperationProgress is not { Total: > 0 } progress) return "";
        var culture = CultureInfo.CurrentCulture;
        var stepCount = string.Format(culture, Text("WindowsStatus_RepairStepCount"), progress.Completed + 1, progress.Total);
        return progress.StepPercent is { } percent ? $"{stepCount} · {(Math.Floor(percent) / 100).ToString("P0", culture)}" : stepCount;
    }

    private string DiagnosisProgressCaption()
    {
        var culture = CultureInfo.CurrentCulture;
        var percent = (Math.Floor(ProgressPercent) / 100).ToString("P0", culture);
        if (ProgressPercent >= 100) return percent;
        if (OperationProgress?.EstimatedRemaining is not { } remaining)
            return $"{percent} · {Text("WindowsStatus_EstimatingTime")}";

        var duration = remaining.TotalHours >= 1
            ? string.Format(culture, "{0}:{1:00}:{2:00}", (int)remaining.TotalHours, remaining.Minutes, remaining.Seconds)
            : remaining.ToString(@"m\:ss", culture);
        var key = OperationProgress.EstimateIsForCurrentStep ? "WindowsStatus_PhaseTimeRemaining" : "WindowsStatus_TimeRemaining";
        return $"{percent} · {string.Format(culture, Text(key), duration)}";
    }
    public string CancelLabel => Text("Button_Cancel");
    public string ReportActionLabel => IsDiagnosing ? DiagnosisLabel : GetActionLabel(Report?.Request.Action);
    public string Hint => Text("WindowsStatus_Hint");
    public string RepairVerificationNotice => Text("WindowsStatus_RepairVerificationPending");
    public string DiagnosisLabel => Text("WindowsStatus_DiagnosisShort");
    public string AnalyzeLabel => Text("WindowsStatus_AnalyzeStore");
    public string ComponentStoreLabel => Text("WindowsStatus_ComponentStore");
    public string RefreshStoreLabel => Text("Button_Refresh");
    public string DeleteStoreComponentsLabel => Text("Button_Delete");
    public string ReportRepairLabel => Text("WindowsStatus_RepairShort");
    public string CleanupLabel => Text("WindowsStatus_Cleanup");
    public string CleanupDescription => Text("WindowsStatus_CleanupDescription");
    public string ResetBaseLabel => Text("WindowsStatus_ResetBase");
    public string LogsHint => Text("WindowsStatus_Logs");
    public string DocsLabel => Text("WindowsStatus_Docs");
    public string ResultsLabel => Text("WindowsStatus_Results");
    public string MaintenanceLabel => Text("WindowsStatus_Maintenance");
    public bool NeedsRepair => !RepairVerificationPending && Report is { Request.Action: WindowsServicingAction.Diagnosis,
        State: WindowsServicingState.NeedsAttention or WindowsServicingState.Failed,
        ImageHealth: not WindowsImageHealth.NonRepairable } report &&
        (report.ImageHealth == WindowsImageHealth.Repairable || report.FileIntegrity == WindowsFileIntegrity.Corrupt);
    public string IntroTitle => Text("WindowsStatus_ScanTitle");
    public string IntroDescription => Text("WindowsStatus_ScanDescription");

    /// <summary>Names the requested operation consistently in progress and completed reports.</summary>
    private string GetActionLabel(WindowsServicingAction? action) => action switch
    {
        WindowsServicingAction.Diagnosis => DiagnosisLabel,
        WindowsServicingAction.AnalyzeStore => AnalyzeLabel,
        WindowsServicingAction.Repair => ReportRepairLabel,
        WindowsServicingAction.Cleanup => CleanupLabel,
        _ => ""
    };

    public string ReportTitle => Report switch
    {
        null => "",
        { State: WindowsServicingState.RestartRequired } => Text("WindowsStatus_RestartRequiredTitle"),
        { State: WindowsServicingState.Failed } => Text("WindowsStatus_OperationFailed"),
        { State: WindowsServicingState.NeedsAttention, ImageHealth: WindowsImageHealth.Repairable or WindowsImageHealth.NonRepairable } report =>
            Text("WindowsStatus_Health" + report.ImageHealth),
        { State: WindowsServicingState.NeedsAttention, FileIntegrity: WindowsFileIntegrity.Corrupt } => Text("WindowsStatus_FilesCorrupt"),
        { State: WindowsServicingState.NeedsAttention } => Text("WindowsStatus_HealthUnknown"),
        _ => Text("WindowsStatus_OperationCompleted")
    };

    /// <summary>Distinguishes detected corruption from a repair or cleanup that actually stopped.</summary>
    public string ReportSummary => Report switch
    {
        null => "",
        { State: WindowsServicingState.NeedsAttention, ImageHealth: WindowsImageHealth.NonRepairable } => Text("WindowsStatus_StateNonRepairable"),
        { State: WindowsServicingState.NeedsAttention, Request.Action: WindowsServicingAction.Repair } => Text("WindowsStatus_StateRepairIncomplete"),
        { State: WindowsServicingState.NeedsAttention, Request.Action: WindowsServicingAction.Cleanup, ImageHealth: WindowsImageHealth.Repairable } => Text("WindowsStatus_StateCleanupNeedsRepair"),
        { State: WindowsServicingState.NeedsAttention, Request.Action: WindowsServicingAction.Diagnosis } when NeedsRepair => Text("WindowsStatus_StateRepairable"),
        { State: WindowsServicingState.Completed, Request: { Action: WindowsServicingAction.Repair, SkipSfc: true } } => Text("WindowsStatus_StoreRepairCompleted"),
        { State: WindowsServicingState.Completed, Request.Action: WindowsServicingAction.Diagnosis or WindowsServicingAction.Repair } => Text("WindowsStatus_HealthVerified"),
        _ => Text("WindowsStatus_State" + Report.State)
    };
    public string ReportActionError => Text("WindowsStatus_StateFailed");
    public string FileIntegrityNote => Report is { FileIntegrity: WindowsFileIntegrity.Corrupt,
        ImageHealth: WindowsImageHealth.Repairable or WindowsImageHealth.NonRepairable } ? Text("WindowsStatus_FilesCorrupt") : "";
    public string ReportHealthNote => Report is { State: WindowsServicingState.RestartRequired or WindowsServicingState.Failed or WindowsServicingState.ReviewFileResults,
        ImageHealth: not WindowsImageHealth.Unknown } report ? Text("WindowsStatus_Health" + report.ImageHealth) : "";
    private bool HasStoreProblems => Report?.ImageHealth is WindowsImageHealth.Repairable or WindowsImageHealth.NonRepairable;
    private WindowsComponentStoreFindings? StoreFindings => Report?.Steps.FirstOrDefault(step => step.StoreFindings != null)?.StoreFindings;

    /// <summary>Distinguishes a component count from a count of corruption findings.</summary>
    public string ProblemCount => !HasStoreProblems ? "" : StoreFindings switch
    {
        { AffectedComponents: { } count } => string.Format(Text("WindowsStatus_AffectedComponentCount"), count),
        { DetectedProblems: var count } => string.Format(Text("WindowsStatus_DetectedProblemCount"), count),
        _ => Text("WindowsStatus_ComponentCountUnavailable")
    };
    public IReadOnlyList<string> AffectedComponentIdentities => HasStoreProblems ? StoreFindings?.AffectedComponentIdentities ?? [] : [];
    public bool HasAffectedComponentIdentities => AffectedComponentIdentities.Count > 0;
    public string ProblemCategory => HasStoreProblems && !HasAffectedComponentIdentities
        ? StoreFindings?.SingleComponentName ?? Text("WindowsStatus_ProblemCategory") : "";
    public bool HasStoreScan => StoreScanReport != null;
    public string StoreScanSummary
    {
        get
        {
            if (StoreScanReport is not { } report) return "";
            var status = report.State switch
            {
                WindowsServicingState.Completed => "",
                WindowsServicingState.Failed => Text("WindowsStatus_OperationFailed") + Environment.NewLine + Text("WindowsStatus_StateFailed"),
                WindowsServicingState.RestartRequired => Text("WindowsStatus_RestartRequiredTitle") + Environment.NewLine + Text("WindowsStatus_StateRestartRequired"),
                _ => Text("WindowsStatus_State" + report.State)
            };
            if (report.Steps.FirstOrDefault(step => step.Step == WindowsServicingStep.AnalyzeStore)?.StoreAnalysis is not { } analysis)
                return status.Length > 0 ? status : Text("WindowsStatus_AnalysisUnavailable");

            var identities = analysis.ReclaimablePackageIdentities.Count > 0
                ? string.Join(Environment.NewLine, analysis.ReclaimablePackageIdentities)
                : analysis.ReclaimablePackages is > 0 ? Text("WindowsStatus_ReclaimableNamesUnavailable") : "";
            return string.Join(Environment.NewLine, new[]
            {
                status, FormatStoreSize(analysis), FormatReclaimablePackages(analysis), identities,
                FormatCleanupAdvice(analysis), Text("WindowsStatus_ReclaimableSpaceUnavailable")
            }.Where(text => text.Length > 0));
        }
    }

    private string FormatStoreSize(WindowsComponentStoreAnalysis analysis) => analysis.SizeBytes is { } size
        ? string.Format(Text("WindowsStatus_StoreSize"), ByteSizeFormatter.FormatBytes(size, CultureInfo.CurrentCulture)) : "";
    private string FormatReclaimablePackages(WindowsComponentStoreAnalysis analysis) => analysis.ReclaimablePackages is { } count
        ? string.Format(Text("WindowsStatus_ReclaimablePackages"), count) : "";
    private string FormatCleanupAdvice(WindowsComponentStoreAnalysis analysis) => analysis.CleanupRecommended switch
    {
        true => Text("WindowsStatus_CleanupRecommended"),
        false => Text("WindowsStatus_CleanupNotRecommended"),
        null => ""
    };
    public InfoBarSeverity ReportSeverity => Report?.State switch
    {
        WindowsServicingState.Failed => InfoBarSeverity.Error,
        WindowsServicingState.NeedsAttention or WindowsServicingState.RestartRequired => InfoBarSeverity.Warning,
        WindowsServicingState.Completed => InfoBarSeverity.Success,
        _ => InfoBarSeverity.Informational
    };
    public Icon ReportIcon => Report?.State == WindowsServicingState.RestartRequired ? Icon.ArrowClockwise : ReportSeverity switch
    {
        InfoBarSeverity.Error => Icon.ErrorCircle,
        InfoBarSeverity.Warning => Icon.Warning,
        InfoBarSeverity.Success => Icon.CheckmarkCircle,
        _ => Icon.Info
    };

    public WindowsStatusViewModel(IWindowsServicingService service, IDialogService dialogs,
        ILocalizationService localization, IApplicationModeService mode, IDispatcherService dispatcher, ITaskProgressService tasks,
        ScanCancellationNotifications? scanNotifications = null)
        : base(localization, mode, dispatcher, tasks, RepairTitleKey)
    { _service = service; _dialogs = dialogs; _tasks = tasks; _scanNotifications = scanNotifications; }

    public async Task ReadRepairVerificationAsync()
    {
        if (!IsIdle || Report != null) return;
        try
        {
            var pending = await _service.HasPendingRepairAsync();
            if (IsIdle && Report == null) RepairVerificationPending = pending;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (IsIdle && Report == null) { Status = ex.Message; IsError = true; }
        }
    }

    private bool CanRun(string? actionName) => CanWrite &&
        (actionName != nameof(WindowsServicingAction.Repair) || NeedsRepair);

    /// <summary>Runs a confirmed repair locally and requests separate consent for a Windows Update retry.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAsync(string actionName) => ExecuteAsync(async () =>
    {
        if (!Enum.TryParse<WindowsServicingAction>(actionName, out var action) || !Enum.IsDefined(action))
            throw new ArgumentException("Unknown Windows servicing action.");
        if (action == WindowsServicingAction.Repair && !NeedsRepair) return;
        var request = new WindowsServicingRequest(action, ResetBase: action == WindowsServicingAction.Cleanup && ResetBase);
        if (action is WindowsServicingAction.Repair or WindowsServicingAction.Cleanup)
        {
            var confirmation = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
            {
                Title = Title,
                Message = Text(request.ResetBase ? "WindowsStatus_ConfirmResetBase" : action == WindowsServicingAction.Repair ? "WindowsStatus_ConfirmRepair" : "WindowsStatus_ConfirmCleanup"),
                CheckboxText = request.ResetBase ? Text("WindowsStatus_ResetBaseAcknowledgement") : null,
                CheckboxInitiallyChecked = false,
                SwitchText = action == WindowsServicingAction.Repair ? Text("WindowsStatus_IncludeSfc") : null,
                ConfirmButtonText = action == WindowsServicingAction.Repair ? ReportRepairLabel : CleanupLabel,
                CancelButtonText = Text("Button_Cancel")
            });
            if (!confirmation.Confirmed || request.ResetBase && !confirmation.CheckboxChecked) return;
            if (action == WindowsServicingAction.Repair) request = request with { SkipSfc = !confirmation.SwitchOn };
        }
        var task = _tasks.CurrentTaskCancellationSource ?? throw new InvalidOperationException("The servicing task was not started.");
        if (action is WindowsServicingAction.Repair or WindowsServicingAction.Cleanup) StoreScanReport = null;
        WindowsServicingReport report;
        _activeTask = task;
        Task<WindowsServicingReport> RunAttemptAsync(WindowsServicingRequest attempt)
        {
            OperationProgress = null;
            ActiveRequest = attempt;
            var progress = new Progress<WindowsServicingProgress>(value =>
            {
                if (ReferenceEquals(ActiveRequest, attempt) && !task.IsCancellationRequested) OperationProgress = value;
            });
            return _service.RunAsync(attempt, progress, task.Token);
        }

        try
        {
            report = await RunAttemptAsync(request);
            if (action is WindowsServicingAction.Diagnosis or WindowsServicingAction.Repair)
                RepairVerificationPending = report.RepairVerificationPending;
            if (action == WindowsServicingAction.Repair && !task.IsCancellationRequested && report is
                { State: WindowsServicingState.Failed or WindowsServicingState.NeedsAttention, ImageHealth: not WindowsImageHealth.NonRepairable })
            {
                var consent = await _dialogs.ShowConfirmationAsync(new ConfirmationRequest
                {
                    Title = Title,
                    Message = Text("WindowsStatus_WindowsUpdateAllowed"),
                    ConfirmButtonText = Text("Button_Download"),
                    CancelButtonText = Text("Button_Cancel")
                });
                if (consent.Confirmed && !task.IsCancellationRequested)
                {
                    report = await RunAttemptAsync(request with { AllowWindowsUpdate = true });
                    RepairVerificationPending = report.RepairVerificationPending;
                }
            }
        }
        catch (OperationCanceledException) when (task.IsCancellationRequested)
        { NotifyCancellation(action); return; }
        finally
        {
            _activeTask = null;
            ActiveRequest = null;
            OperationProgress = null;
            IsCancelling = false;
        }
        if (report.State == WindowsServicingState.Cancelled)
        {
            NotifyCancellation(action);
            return;
        }
        if (action == WindowsServicingAction.AnalyzeStore)
            StoreScanReport = report;
        else
            Report = report;
    }, write: true, canCancel: true, showInTaskBar: false);

    private void NotifyCancellation(WindowsServicingAction action) =>
        _scanNotifications?.Publish(this, GetActionLabel(action), Text("WindowsStatus_StateCancelled"));

    private bool CanCancelOperation() => IsOperationRunning && !IsCancelling;

    /// <summary>Requests cancellation from the inline progress card for the active servicing command.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void CancelOperation()
    {
        if (_activeTask is not { } task || !CanCancelOperation()) return;
        IsCancelling = true;
        task.Cancel();
    }

    protected override void NotifyActions() => RunCommand.NotifyCanExecuteChanged();
}
