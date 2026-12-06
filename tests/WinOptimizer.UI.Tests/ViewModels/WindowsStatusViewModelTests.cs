using Moq;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.UI.Features.Common.Interfaces;
using WinOptimizer.UI.Features.Common.Services;
using WinOptimizer.UI.Features.Management.ViewModels;
using WinOptimizer.UI.Tests.Helpers;
using Xunit;

namespace WinOptimizer.UI.Tests.ViewModels;

/// <summary>Checks real servicing commands against fake dialogs and a fake service, never the local OS.</summary>
public sealed class WindowsStatusViewModelTests : IDisposable
{
    private readonly Mock<IWindowsServicingService> _service = new();
    private readonly Mock<IDialogService> _dialogs = new();
    private readonly Mock<IApplicationModeService> _mode = new();
    private readonly Mock<ILocalizationService> _localization = new();
    private readonly Mock<ITaskProgressService> _tasks = new();
    private readonly List<CancellationTokenSource> _sources = [];
    private CancellationTokenSource? _current;

    public WindowsStatusViewModelTests()
    {
        _localization.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => key);
        _tasks.SetupGet(service => service.CurrentTaskCancellationSource).Returns(() => _current);
        _tasks.Setup(service => service.StartTask(It.IsAny<string>(), true, false, true)).Returns(() =>
        { _current = new(); _sources.Add(_current); return _current; });
        _tasks.Setup(service => service.CompleteTask()).Callback(() => _current = null);
        _dialogs.Setup(dialog => dialog.ShowConfirmationAsync(It.IsAny<ConfirmationRequest>())).ReturnsAsync(new ConfirmationResponse { Confirmed = true });
        _service.Setup(service => service.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WindowsServicingRequest request, IProgress<WindowsServicingProgress>? _, CancellationToken _) =>
                new WindowsServicingReport(request, DateTimeOffset.Now, WindowsServicingState.ReviewFileResults, WindowsImageHealth.Healthy,
                    [new(WindowsServicingStep.RepairFiles, true, 0, WindowsImageHealth.Unknown, false, "SFC native result")]));
    }

    private WindowsStatusViewModel Create(ScanCancellationNotifications? notifications = null) => new(_service.Object, _dialogs.Object,
        _localization.Object, _mode.Object, new ExtensionTestDispatcher(), _tasks.Object, notifications);

    [Fact]
    public void OpeningTheToolDoesNotRunCommandsOrEnableResetBase()
    {
        using var vm = Create(); Assert.False(vm.ResetBase); Assert.False(vm.HasReport);
        Assert.False(vm.RunCommand.CanExecute("Repair"));
        Assert.Equal("WindowsStatus_Title", vm.SectionTitle); _service.VerifyNoOtherCalls();
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ResetBaseRequiresConfirmationAndAnInitiallyUncheckedAcknowledgement(bool confirmed, bool acknowledged)
    {
        _dialogs.Setup(dialog => dialog.ShowConfirmationAsync(It.IsAny<ConfirmationRequest>())).ReturnsAsync(new ConfirmationResponse { Confirmed = confirmed, CheckboxChecked = acknowledged });
        using var vm = Create(); vm.ResetBase = true;
        await vm.RunCommand.ExecuteAsync("Cleanup");
        _dialogs.Verify(dialog => dialog.ShowConfirmationAsync(It.Is<ConfirmationRequest>(request =>
            !request.CheckboxInitiallyChecked && request.CheckboxText != null && request.Message == "WindowsStatus_ConfirmResetBase")), Times.Once);
        _service.Verify(service => service.RunAsync(It.Is<WindowsServicingRequest>(request => request.ResetBase && request.Action == WindowsServicingAction.Cleanup),
            It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()), confirmed && acknowledged ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task RepairCannotRunBeforeDiagnosis()
    {
        using var vm = Create(); await vm.RunCommand.ExecuteAsync("Repair");
        Assert.False(vm.HasReport); _service.VerifyNoOtherCalls(); _dialogs.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(WindowsServicingState.Completed, "WindowsStatus_ReclaimableNamesUnavailable")]
    [InlineData(WindowsServicingState.Failed, "WindowsStatus_OperationFailed")]
    [InlineData(WindowsServicingState.RestartRequired, "WindowsStatus_RestartRequiredTitle")]
    public async Task StoreAnalysisDisplaysItsOutcomeWithoutCreatingAResultsReport(WindowsServicingState state, string expectedText)
    {
        _service.Setup(service => service.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WindowsServicingRequest request, IProgress<WindowsServicingProgress>? _, CancellationToken _) =>
                new WindowsServicingReport(request, DateTimeOffset.Now, state, WindowsImageHealth.Unknown,
                    [new(WindowsServicingStep.AnalyzeStore, state == WindowsServicingState.Completed, null, WindowsImageHealth.Unknown, false, "DISM")
                        { StoreAnalysis = state == WindowsServicingState.Completed ? new(null, true) { ReclaimablePackages = 2 } : null }]));
        using var vm = Create();

        await vm.RunCommand.ExecuteAsync("AnalyzeStore");

        Assert.False(vm.ShowReport);
        Assert.Null(vm.Report);
        Assert.Equal(state, vm.StoreScanReport?.State);
        Assert.Contains(expectedText, vm.StoreScanSummary);
    }

    [Theory]
    [InlineData(WinOptimizerMode.Builder)]
    [InlineData(WinOptimizerMode.ConfigReview)]
    public async Task TestAndReviewModesBlockEvenDiagnosticCommands(WinOptimizerMode mode)
    {
        _mode.SetupGet(service => service.CurrentMode).Returns(mode);
        using var vm = Create(); Assert.False(vm.RunCommand.CanExecute("Diagnosis"));
        await vm.RunCommand.ExecuteAsync("Diagnosis"); _service.VerifyNoOtherCalls(); _dialogs.VerifyNoOtherCalls();
    }


    [Fact]
    public async Task InlineCancellationKeepsTheOperationReservedUntilTheWorkerStops()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<WindowsServicingReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.Setup(service => service.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
            .Returns(() => { started.TrySetResult(); return finished.Task; });
        var notifications = new ScanCancellationNotifications();
        var notices = new List<ScanCancellationNotice>();
        notifications.Cancelled += notices.Add;
        using var vm = Create(notifications); var running = vm.RunCommand.ExecuteAsync("Diagnosis"); await started.Task;
        Assert.False(vm.RunCommand.CanExecute("Repair")); Assert.False(vm.WaitForWriteAsync().IsCompleted);
        Assert.True(vm.IsOperationRunning);
        Assert.True(vm.CancelOperationCommand.CanExecute(null));
        vm.CancelOperationCommand.Execute(null);
        Assert.True(_current!.IsCancellationRequested);
        Assert.True(vm.IsCancelling);
        Assert.False(vm.CancelOperationCommand.CanExecute(null));
        Assert.Empty(notices);
        _tasks.Verify(service => service.StartTask(It.IsAny<string>(), true, false, true), Times.Once);
        finished.SetResult(new(new(WindowsServicingAction.Diagnosis), DateTimeOffset.Now, WindowsServicingState.Cancelled, WindowsImageHealth.Unknown, []));
        await running; await vm.WaitForWriteAsync();
        Assert.False(vm.IsBusy);
        Assert.False(vm.HasReport);
        Assert.Equal("WindowsStatus_StateCancelled", Assert.Single(notices).Message);
        Assert.False(vm.IsOperationRunning);
        Assert.False(vm.IsCancelling);
        Assert.Equal("WindowsStatus_DiagnosisShort", vm.DiagnosisLabel);
    }

    [Theory]
    [InlineData(WindowsImageHealth.Repairable, WindowsFileIntegrity.Healthy, true)]
    [InlineData(WindowsImageHealth.Healthy, WindowsFileIntegrity.Corrupt, true)]
    [InlineData(WindowsImageHealth.Healthy, WindowsFileIntegrity.Healthy, false)]
    [InlineData(WindowsImageHealth.Unknown, WindowsFileIntegrity.Unknown, false)]
    [InlineData(WindowsImageHealth.NonRepairable, WindowsFileIntegrity.Corrupt, false)]
    public async Task RepairIsOfferedOnlyForDiagnosedRepairableProblems(WindowsImageHealth health, WindowsFileIntegrity files, bool repairable)
    {
        _service.Setup(service => service.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Diagnosis(health, files));
        using var vm = Create();
        await vm.RunCommand.ExecuteAsync("Diagnosis");
        Assert.Equal(repairable, vm.NeedsRepair);
        Assert.Equal(repairable, vm.RunCommand.CanExecute("Repair"));
        if (!repairable) return;

        var diagnosis = vm.Report;
        _dialogs.Setup(dialog => dialog.ShowConfirmationAsync(It.IsAny<ConfirmationRequest>())).ReturnsAsync(new ConfirmationResponse());
        await vm.RunCommand.ExecuteAsync("Repair");
        Assert.Same(diagnosis, vm.Report);
        Assert.True(vm.NeedsRepair);
        _service.Verify(service => service.RunAsync(It.Is<WindowsServicingRequest>(request => request.Action == WindowsServicingAction.Repair),
            It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(WindowsServicingState.Failed, false, true, 1, 1)]
    [InlineData(WindowsServicingState.Failed, true, true, 2, 1)]
    [InlineData(WindowsServicingState.Failed, true, false, 2, 1)]
    [InlineData(WindowsServicingState.RestartRequired, true, true, 1, 0)]
    public async Task WindowsUpdateRequiresSeparateConsentAndKeepsTheSfcChoice(WindowsServicingState localState, bool consent,
        bool includeSfc, int attempts, int prompts)
    {
        var requests = new List<WindowsServicingRequest>();
        _service.Setup(service => service.RunAsync(It.IsAny<WindowsServicingRequest>(), It.IsAny<IProgress<WindowsServicingProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WindowsServicingRequest request, IProgress<WindowsServicingProgress>? _, CancellationToken _) =>
            {
                if (request.Action == WindowsServicingAction.Diagnosis) return Diagnosis(WindowsImageHealth.Repairable, WindowsFileIntegrity.Corrupt);
                requests.Add(request);
                return new WindowsServicingReport(request, DateTimeOffset.Now, localState, WindowsImageHealth.Unknown, [])
                { RepairVerificationPending = true };
            });
        _dialogs.Setup(dialog => dialog.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value => value.Message == "WindowsStatus_ConfirmRepair")))
            .ReturnsAsync(new ConfirmationResponse { Confirmed = true, SwitchOn = includeSfc });
        _dialogs.Setup(dialog => dialog.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value => value.Message == "WindowsStatus_WindowsUpdateAllowed")))
            .ReturnsAsync(new ConfirmationResponse { Confirmed = consent });
        using var vm = Create();
        await vm.RunCommand.ExecuteAsync("Diagnosis");
        await vm.RunCommand.ExecuteAsync("Repair");

        Assert.Equal(attempts, requests.Count);
        Assert.False(requests[0].AllowWindowsUpdate);
        Assert.All(requests, request => Assert.Equal(!includeSfc, request.SkipSfc));
        Assert.Equal(consent && prompts > 0, vm.Report!.Request.AllowWindowsUpdate);
        Assert.False(vm.NeedsRepair);
        Assert.True(vm.RepairVerificationPending);
        _dialogs.Verify(dialog => dialog.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value =>
            value.Message == "WindowsStatus_ConfirmRepair" && value.SwitchText == "WindowsStatus_IncludeSfc" && value.SwitchInitiallyOn)), Times.Once);
        _dialogs.Verify(dialog => dialog.ShowConfirmationAsync(It.Is<ConfirmationRequest>(value =>
            value.Message == "WindowsStatus_WindowsUpdateAllowed" && value.ConfirmButtonText == "Button_Download")), Times.Exactly(prompts));
    }

    [Fact]
    public async Task OpeningRepairReadsTheCheckpointWithoutStartingServicing()
    {
        _service.Setup(service => service.HasPendingRepairAsync()).ReturnsAsync(true);
        using var vm = Create();
        await vm.ReadRepairVerificationAsync();
        Assert.True(vm.RepairVerificationPending);
        Assert.False(vm.RunCommand.CanExecute("Repair"));
        _service.Verify(service => service.HasPendingRepairAsync(), Times.Once);
        _service.VerifyNoOtherCalls();
    }

    private static WindowsServicingReport Diagnosis(WindowsImageHealth health, WindowsFileIntegrity files) =>
        new(new(WindowsServicingAction.Diagnosis), DateTimeOffset.Now,
            health == WindowsImageHealth.Healthy && files == WindowsFileIntegrity.Healthy ? WindowsServicingState.Completed
            : health != WindowsImageHealth.Unknown || files == WindowsFileIntegrity.Corrupt ? WindowsServicingState.NeedsAttention
            : WindowsServicingState.ReviewFileResults, health,
            [new(WindowsServicingStep.VerifyFiles, true, 0, WindowsImageHealth.Unknown, false, "SFC") { FileIntegrity = files }]);


    public void Dispose() { foreach (var source in _sources) source.Dispose(); }
}
