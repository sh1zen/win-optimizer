using System.Text;
using System.Text.Json;
using Moq;
using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Infrastructure.Features.Management;
using Xunit;

namespace WinOptimizer.Infrastructure.Tests.Utilities;

/// <summary>Exercises the production workflow and tool boundary without running DISM, SFC or registry queries.</summary>
public sealed class WindowsServicingTests
{
    private readonly Backend _backend;
    private readonly Mock<IApplicationModeService> _mode = new();
    private readonly List<WindowsServicingStep> _visited = [];

    public WindowsServicingTests()
    {
        _mode.Setup(service => service.BeginSystemOperation()).Returns(Mock.Of<IDisposable>());
        _backend = new Backend(_visited);
    }

    private WindowsServicingService Create(TimeProvider? clock = null) => new(_backend, _mode.Object, clock ?? TimeProvider.System);
    private static WindowsServicingStepResult Success(WindowsServicingStep step) => new(step, true, 0, WindowsImageHealth.Healthy, false, "Native output")
    { FileIntegrity = step == WindowsServicingStep.VerifyFiles ? WindowsFileIntegrity.Healthy : WindowsFileIntegrity.Unknown };

    [Theory]
    [InlineData(WindowsFileIntegrity.Healthy, WindowsServicingState.Completed, false)]
    [InlineData(WindowsFileIntegrity.Corrupt, WindowsServicingState.NeedsAttention, false)]
    [InlineData(WindowsFileIntegrity.Unknown, WindowsServicingState.ReviewFileResults, true)]
    public async Task DiagnosisVerifiesHealthAndRechecksPendingRepairs(WindowsFileIntegrity files, WindowsServicingState state, bool pending)
    {
        _backend.RepairPending = true;
        _backend.Results[WindowsServicingStep.VerifyFiles] = Success(WindowsServicingStep.VerifyFiles) with { FileIntegrity = files };
        var report = await Create().RunAsync(new(WindowsServicingAction.Diagnosis), null, CancellationToken.None);
        Assert.Equal(new[] { WindowsServicingStep.ScanHealth, WindowsServicingStep.VerifyFiles }, _visited);
        Assert.Equal(state, report.State);
        Assert.Equal(pending, report.RepairVerificationPending);
        Assert.Equal(pending, _backend.RepairPending);
    }

    [Fact]
    public async Task DiagnosisCombinesNativeProgressAndReusesMeasuredPhaseDurations()
    {
        var clock = new ProgressClock();
        var service = Create(clock);
        var updates = new ProgressRecorder();
        _backend.ReportNativeProgress = (step, report) =>
        {
            clock.Advance(10);
            report(step == WindowsServicingStep.ScanHealth ? 10 : 25);
            clock.Advance(10);
            report(step == WindowsServicingStep.ScanHealth ? 30 : 50);
            if (step == WindowsServicingStep.ScanHealth)
            {
                clock.Advance(31);
                report(20);
                report(100);
                clock.Advance(9);
            }
            else clock.Advance(10);
        };

        await service.RunAsync(new(WindowsServicingAction.Diagnosis), updates, CancellationToken.None);

        Assert.Equal(0, updates.Values[0].OverallPercent);
        Assert.Null(updates.Values[0].EstimatedRemaining);
        Assert.Contains(updates.Values, value => value.OverallPercent == 15 && value.EstimateIsForCurrentStep &&
            value.EstimatedRemaining == TimeSpan.FromSeconds(40));
        Assert.Contains(updates.Values, value => value.OverallPercent == 15 && value.EstimatedRemaining == null);
        Assert.Contains(updates.Values, value => value.Step == WindowsServicingStep.VerifyFiles && value.OverallPercent == 50);
        Assert.Contains(updates.Values, value => value.OverallPercent == 75 && !value.EstimateIsForCurrentStep &&
            value.EstimatedRemaining == TimeSpan.FromSeconds(20));
        Assert.Equal(100, updates.Values[^1].OverallPercent);
        Assert.All(updates.Values.Zip(updates.Values.Skip(1)), pair => Assert.True(pair.First.OverallPercent <= pair.Second.OverallPercent));

        updates.Values.Clear();
        await service.RunAsync(new(WindowsServicingAction.Diagnosis), updates, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(90), updates.Values[0].EstimatedRemaining);
        Assert.False(updates.Values[0].EstimateIsForCurrentStep);
        var secondPhaseStart = updates.Values.First(value => value.Step == WindowsServicingStep.VerifyFiles);
        Assert.Equal(100 * 60.0 / 90, secondPhaseStart.OverallPercent!.Value, precision: 6);
    }

    [Fact]
    public async Task StoreAnalysisPublishesIncreasingNativePercentages()
    {
        _backend.ReportNativeProgress = (_, report) =>
        {
            foreach (var percent in new[] { 0d, 15.5, 15.5, 10, 55, 120, double.NaN, 100 }) report(percent);
        };
        var updates = new ProgressRecorder();
        await Create().RunAsync(new(WindowsServicingAction.AnalyzeStore), updates, CancellationToken.None);
        Assert.Equal(new double?[] { null, 15.5, 55, 100 }, updates.Values.Select(update => update.OverallPercent));
        Assert.All(updates.Values, update => Assert.Equal(WindowsServicingStep.AnalyzeStore, update.Step));
    }

    private sealed class ProgressClock : TimeProvider
    {
        private long _timestamp;
        private TimerCallback? _tick;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _tick = callback;
            return Mock.Of<ITimer>();
        }
        public void Advance(int seconds)
        {
            _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
            _tick?.Invoke(null);
        }
    }

    private sealed class ProgressRecorder : IProgress<WindowsServicingProgress>
    {
        public List<WindowsServicingProgress> Values { get; } = [];
        public void Report(WindowsServicingProgress value) => Values.Add(value);
    }

    [Fact]
    public async Task RepairSetsTheCheckpointBeforeDismAndClearsItAfterSfcVerification()
    {
        _backend.AfterStep = _ => Assert.True(_backend.RepairPending);
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, CancellationToken.None);
        Assert.Equal(new[] { WindowsServicingStep.RestoreHealth, WindowsServicingStep.RepairFiles, WindowsServicingStep.VerifyFiles }, _visited);
        Assert.Equal(WindowsServicingState.Completed, report.State);
        Assert.False(report.RepairVerificationPending);
        Assert.False(_backend.RepairPending);
        Assert.All(report.Steps, step => Assert.Equal("Native output", step.Output));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public async Task RepairReportsNativeProgressSeparatelyForEachStep(bool skipSfc, int total)
    {
        _backend.ReportNativeProgress = (_, report) =>
        {
            foreach (var percent in new[] { 0d, 25.5, 25.5, 20, double.NaN, 110, 75, 100 }) report(percent);
        };
        var updates = new ProgressRecorder();
        var result = await Create().RunAsync(new(WindowsServicingAction.Repair, AllowWindowsUpdate: true) { SkipSfc = skipSfc },
            updates, CancellationToken.None);

        Assert.Equal(WindowsServicingState.Completed, result.State);
        Assert.Equal(total * 4, updates.Values.Count);
        foreach (var (phase, index) in result.Steps.Select((phase, index) => (phase, index)))
        {
            var phaseUpdates = updates.Values.Where(update => update.Step == phase.Step).ToArray();
            Assert.Equal(new double?[] { null, 25.5, 75, 100 }, phaseUpdates.Select(update => update.StepPercent));
            Assert.All(phaseUpdates, update =>
            {
                Assert.Equal(index, update.Completed);
                Assert.Equal(total, update.Total);
                Assert.Null(update.OverallPercent);
            });
        }
    }

    [Theory]
    [InlineData(WindowsImageHealth.Healthy, false, WindowsServicingState.Completed, false)]
    [InlineData(WindowsImageHealth.Healthy, true, WindowsServicingState.RestartRequired, true)]
    [InlineData(WindowsImageHealth.Repairable, false, WindowsServicingState.NeedsAttention, true)]
    public async Task RepairWithoutSfcCompletesOnlyWhenTheStoreIsVerified(WindowsImageHealth health, bool needsRestart,
        WindowsServicingState state, bool pending)
    {
        _backend.Results[WindowsServicingStep.RestoreHealth] = Success(WindowsServicingStep.RestoreHealth) with
        { Health = health, RestartNeeded = needsRestart };
        _backend.AfterStep = _ => Assert.True(_backend.RepairPending);
        var progress = new ProgressRecorder();
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair) { SkipSfc = true }, progress, CancellationToken.None);

        Assert.Equal(WindowsServicingStep.RestoreHealth, Assert.Single(_visited));
        Assert.Equal(1, Assert.Single(progress.Values).Total);
        Assert.Equal(state, report.State);
        Assert.Equal(health, report.ImageHealth);
        Assert.Equal(WindowsFileIntegrity.Unknown, report.FileIntegrity);
        Assert.Equal(pending, report.RepairVerificationPending);
        Assert.Equal(pending, _backend.RepairPending);
    }

    [Theory]
    [InlineData(WindowsImageHealth.Unknown)]
    [InlineData(WindowsImageHealth.Repairable)]
    [InlineData(WindowsImageHealth.NonRepairable)]
    public async Task AnUnhealthyRestoreDoesNotStartSfc(WindowsImageHealth health)
    {
        _backend.Results[WindowsServicingStep.RestoreHealth] = Success(WindowsServicingStep.RestoreHealth) with { Health = health };
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.NeedsAttention, report.State); Assert.Single(report.Steps);
        Assert.Equal(health, report.ImageHealth);
    }

    [Fact]
    public async Task FailedRestoreRetainsItsCodeAndStopsBeforeSfc()
    {
        _backend.Results[WindowsServicingStep.RestoreHealth] = new(WindowsServicingStep.RestoreHealth, false, unchecked((int)0x800f081f), WindowsImageHealth.Unknown, false, "Source files missing");
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.Failed, report.State); Assert.Contains("missing", Assert.Single(report.Steps).Output);
        Assert.DoesNotContain(WindowsServicingStep.RepairFiles, _visited);
        Assert.True(report.RepairVerificationPending);
    }

    [Theory]
    [InlineData(WindowsServicingAction.Diagnosis)]
    [InlineData(WindowsServicingAction.Repair)]
    [InlineData(WindowsServicingAction.Cleanup)]
    public async Task PendingRestartBlocksDiagnosisAndMutatingPlans(WindowsServicingAction action)
    {
        _backend.RestartPending = true;
        var report = await Create().RunAsync(new(action), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.RestartRequired, report.State); Assert.Empty(report.Steps); Assert.Empty(_visited);
    }

    [Fact]
    public async Task RestartReportedByDismStopsFurtherCommands()
    {
        _backend.Results[WindowsServicingStep.RestoreHealth] = Success(WindowsServicingStep.RestoreHealth) with { RestartNeeded = true };
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.RestartRequired, report.State); Assert.Single(report.Steps);
    }

    [Fact]
    public async Task RestartRequestedByFileRepairSkipsVerificationAndRetainsTheCheckpoint()
    {
        _backend.AfterStep = step => _backend.RestartPending = step == WindowsServicingStep.RepairFiles;
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.RestartRequired, report.State);
        Assert.Equal(WindowsServicingStep.RepairFiles, _visited[^1]);
        Assert.True(report.RepairVerificationPending);
    }

    [Fact]
    public async Task CleanupChecksHealthBeforeDeletingComponents()
    {
        var report = await Create().RunAsync(new(WindowsServicingAction.Cleanup), null, CancellationToken.None);
        Assert.Equal(new[] { WindowsServicingStep.CheckHealth, WindowsServicingStep.Cleanup }, _visited);
        Assert.False(report.Request.ResetBase);
    }

    [Fact]
    public async Task CleanupStopsIfTheStoreIsNotKnownHealthy()
    {
        _backend.Results[WindowsServicingStep.CheckHealth] = Success(WindowsServicingStep.CheckHealth) with { Health = WindowsImageHealth.Repairable };
        var report = await Create().RunAsync(new(WindowsServicingAction.Cleanup), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.NeedsAttention, report.State); Assert.Single(report.Steps);
    }

    [Fact]
    public async Task CancellationAfterCompletedPhaseRetainsItsReceipt()
    {
        using var cancellation = new CancellationTokenSource();
        _backend.AfterStep = _ => cancellation.Cancel();
        var report = await Create().RunAsync(new(WindowsServicingAction.Repair), null, cancellation.Token);
        Assert.Equal(WindowsServicingState.Cancelled, report.State); Assert.Single(report.Steps);
    }

    [Fact]
    public async Task CancellationAfterTheFinalPhaseStillRetainsItsReceipt()
    {
        using var cancellation = new CancellationTokenSource();
        _backend.AfterStep = _ => cancellation.Cancel();
        var report = await Create().RunAsync(new(WindowsServicingAction.AnalyzeStore), null, cancellation.Token);
        Assert.Equal(WindowsServicingState.Cancelled, report.State);
        Assert.Equal(WindowsServicingStep.AnalyzeStore, Assert.Single(report.Steps).Step);
    }

    [Theory]
    [InlineData(WindowsServicingAction.Diagnosis, WindowsServicingStep.VerifyFiles)]
    [InlineData(WindowsServicingAction.AnalyzeStore, WindowsServicingStep.AnalyzeStore)]
    [InlineData(WindowsServicingAction.Repair, WindowsServicingStep.RestoreHealth)]
    [InlineData(WindowsServicingAction.Repair, WindowsServicingStep.RepairFiles)]
    [InlineData(WindowsServicingAction.Repair, WindowsServicingStep.VerifyFiles)]
    [InlineData(WindowsServicingAction.Cleanup, WindowsServicingStep.Cleanup)]
    public async Task CancellationInterruptsActivePhaseAndReleasesTheWorkflow(WindowsServicingAction action, WindowsServicingStep activeStep)
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reservation = new Mock<IDisposable>();
        _mode.Setup(service => service.BeginSystemOperation()).Returns(reservation.Object);
        _backend.RunStep = async (step, token) =>
        {
            if (step == activeStep)
            {
                Assert.Equal(cancellation.Token, token);
                started.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return Success(step);
        };
        var service = Create();
        var pending = service.RunAsync(new(action), null, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        var report = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(WindowsServicingState.Cancelled, report.State);
        Assert.Equal(_visited.Take(_visited.Count - 1), report.Steps.Select(result => result.Step));
        Assert.Equal(activeStep, _visited[^1]);
        Assert.Equal(action == WindowsServicingAction.Repair, report.RepairVerificationPending);
        Assert.Equal(report.RepairVerificationPending, _backend.RepairPending);
        reservation.Verify(resource => resource.Dispose(), Times.Once);

        _backend.RunStep = null;
        var next = await service.RunAsync(new(WindowsServicingAction.Diagnosis), null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(WindowsServicingState.Completed, next.State);
        Assert.False(next.RepairVerificationPending);
    }

    [Fact]
    public async Task UnrequestedCancellationIsNotReportedAsUserCancellation()
    {
        _backend.RunStep = (_, _) => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Create().RunAsync(new(WindowsServicingAction.Diagnosis), null, CancellationToken.None));
    }

    [Theory]
    [InlineData(WinOptimizerMode.Builder)]
    [InlineData(WinOptimizerMode.ConfigReview)]
    public async Task TestAndReviewModesDoNotReachTheSystemBoundary(WinOptimizerMode mode)
    {
        _mode.SetupGet(service => service.CurrentMode).Returns(mode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create().RunAsync(new(WindowsServicingAction.Diagnosis), null, CancellationToken.None));
        Assert.Equal(0, _backend.Preparations);
    }

    [Fact]
    public async Task ResetBaseCannotBeAppliedToAnotherOperation()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Create().RunAsync(new(WindowsServicingAction.Repair, ResetBase: true), null, CancellationToken.None));
        Assert.Empty(_visited);
    }

    [Fact]
    public async Task NativeTransportFailureRetainsCompletedDiagnosticSteps()
    {
        _backend.FailingStep = WindowsServicingStep.VerifyFiles;
        var report = await Create().RunAsync(new(WindowsServicingAction.Diagnosis), null, CancellationToken.None);
        Assert.Equal(WindowsServicingState.Failed, report.State); Assert.Equal(2, report.Steps.Count);
        Assert.Null(report.Steps[1].ExitCode); Assert.Equal("Tool unavailable", report.Steps[1].Output);
    }

    private sealed class Backend(List<WindowsServicingStep> visited) : IWindowsServicingBackend
    {
        public bool RestartPending;
        public bool RepairPending;
        public int Preparations;
        public WindowsServicingStep? FailingStep;
        public Action<WindowsServicingStep>? AfterStep;
        public Action<WindowsServicingStep, Action<double>>? ReportNativeProgress;
        public Func<WindowsServicingStep, CancellationToken, Task<WindowsServicingStepResult>>? RunStep;
        public Dictionary<WindowsServicingStep, WindowsServicingStepResult> Results { get; } = [];
        public Task<bool> IsRestartPendingAsync()
        { Preparations++; return Task.FromResult(RestartPending); }
        public Task<bool> HasPendingRepairAsync() => Task.FromResult(RepairPending);
        public Task SetRepairPendingAsync(bool pending) { RepairPending = pending; return Task.CompletedTask; }
        public Task<WindowsServicingStepResult> RunStepAsync(WindowsServicingStep step, WindowsServicingRequest request,
            CancellationToken cancellationToken, Action<double>? progress = null)
        {
            visited.Add(step);
            if (step == FailingStep) throw new IOException("Tool unavailable");
            if (RunStep != null) return RunStep(step, cancellationToken);
            if (progress != null) ReportNativeProgress?.Invoke(step, progress);
            AfterStep?.Invoke(step);
            return Task.FromResult(Results.GetValueOrDefault(step) ?? Success(step));
        }
    }

    [Theory]
    [InlineData(WindowsServicingStep.ScanHealth)]
    [InlineData(WindowsServicingStep.VerifyFiles)]
    public async Task BackendStreamsValidNativePercentagesAndKeepsTheResultSeparate(WindowsServicingStep step)
    {
        string[] lines = ["WINOPT_PROGRESS:25", "WINOPT_PROGRESS:101", "WINOPT_PROGRESS:-1", "WINOPT_PROGRESS:80",
            """{"Success":true,"ExitCode":0,"Health":"Healthy","RestartNeeded":false,"Output":"Native result"}"""];
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Action<string>>(), null, CancellationToken.None))
            .Callback<string, string, Action<string>, Action<string>?, CancellationToken>((_, _, output, _, _) =>
            {
                foreach (var line in lines) output(line);
            })
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = string.Join('\n', lines) });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());
        var percentages = new List<double>();

        var result = await backend.RunStepAsync(step, new(WindowsServicingAction.Diagnosis), CancellationToken.None, percentages.Add);

        Assert.Equal(new[] { 25.0, 80.0 }, percentages);
        Assert.True(result.Succeeded);
        Assert.Equal("Native result", result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackendUsesStructuredHealthAndOnlyAllowsWindowsUpdateWithConsent(bool allowDownload)
    {
        var process = new Mock<IConsoleProcessExecutor>();
        string? encoded = null;
        var percentages = new List<double>();
        const string progressLine = "WINOPT_PROGRESS:25";
        const string response = """{"Success":true,"ExitCode":0,"Health":"Repairable","RestartNeeded":false,"Output":"risultato Windows"}""";
        process.Setup(executor => executor.ExecuteWithConsoleInterruptAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Action<string>>(), CancellationToken.None))
            .Callback<string, string, Action<string>, CancellationToken>((_, args, output, _) =>
            {
                encoded = args.Split(' ')[^1];
                output(progressLine);
            })
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = progressLine + "\n" + response });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());
        var request = new WindowsServicingRequest(WindowsServicingAction.Repair, AllowWindowsUpdate: allowDownload);
        var result = await backend.RunStepAsync(WindowsServicingStep.RestoreHealth, request, CancellationToken.None, percentages.Add);
        Assert.Equal(WindowsImageHealth.Repairable, result.Health); Assert.Equal("risultato Windows", result.Output);
        Assert.Equal(new[] { 25.0 }, percentages);
        Assert.NotNull(encoded);
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
        var payload = script.Split("FromBase64String('")[1].Split("')")[0];
        using var data = JsonDocument.Parse(Convert.FromBase64String(payload));
        Assert.Equal(allowDownload, data.RootElement.GetProperty("AllowWindowsUpdate").GetBoolean());
        Assert.True(data.RootElement.GetProperty("ReportProgress").GetBoolean());
        Assert.Contains("if (-not $request.AllowWindowsUpdate) { $parameters.LimitAccess=$true }", script);
        Assert.Contains("'/verifyonly'", script); Assert.Contains("'/scannow'", script);
        Assert.Contains("NoRestart=$true", script); Assert.Contains("StandardOutputEncoding = [Text.Encoding]::Unicode", script);
    }

    [Fact]
    public async Task InvalidToolJsonCannotMasqueradeAsSuccess()
    {
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(), null, null, CancellationToken.None))
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = "{}" });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());
        await Assert.ThrowsAsync<WinOptimizer.Core.Features.Utilities.UtilityOperationException>(() => backend.RunStepAsync(WindowsServicingStep.ScanHealth, new(WindowsServicingAction.Diagnosis), CancellationToken.None));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("FutureState")]
    public async Task UnrecognizedHealthNeverBecomesAHealthyVerdict(string health)
    {
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(), null, null, CancellationToken.None))
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = JsonSerializer.Serialize(new { Success = true, ExitCode = 0, Health = health, RestartNeeded = false, Output = "Native output" }) });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());
        var result = await backend.RunStepAsync(WindowsServicingStep.ScanHealth, new(WindowsServicingAction.Diagnosis), CancellationToken.None);
        Assert.Equal(WindowsImageHealth.Unknown, result.Health);
    }

    [Theory]
    [InlineData("Detect only", 2, false, false, false, 2, 1)]
    [InlineData("Detect only", 3, false, false, true, 3, 2)]
    [InlineData("Detect only", 3, false, false, false, 3, null)]
    [InlineData("Detect only", 3, false, true, false, 3, null)]
    [InlineData("Detect only", 2, true, false, false, null, null)]
    [InlineData("Detect and Repair", 2, false, false, false, null, null)]
    public async Task StoreScanUsesOnlyTheNewUnambiguousDetectionSummary(string operation, int total, bool duplicate, bool unidentified, bool includesPackage,
        int? expectedProblems, int? expectedComponents)
    {
        const string component = "amd64_microsoft-windows-example_31bf3856ad364e35_10.0.26100.1_none_23b3b3ece690d77b";
        const string package = "Example-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
        using var log = new MemoryStream();
        log.Write(Encoding.UTF8.GetBytes("Checking System Update Readiness.\nOperation: Detect only\nTotal Detected Corruption: 51\n"));
        var files = new Mock<IFileSystemService>();
        files.Setup(service => service.FileExists(It.IsAny<string>())).Returns(true);
        files.Setup(service => service.OpenReadShared(It.IsAny<string>())).Returns(log);
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(), null, null, CancellationToken.None))
            .Callback(() =>
            {
                var summary = $"""
                    2026-01-01 00:00:00, Info CBS    Checking System Update Readiness.
                    (p) CSI Payload Corrupt (n) {component}\first.dll
                    (p) CSI Payload Corrupt (n) {component}\second.dll
                    {(includesPackage ? $"(p) CBS MUM Corrupt (n) {package}.mum\n" : "")}
                    {(unidentified ? "(p) CSI Store Metadata Corrupt\n" : "")}Summary:
                    Operation: {operation}
                    Total Detected Corruption: {total}
                    """ + "\n";
                log.Write(Encoding.UTF8.GetBytes(duplicate ? summary + summary : summary));
            })
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = """{"Success":true,"ExitCode":0,"Health":"Repairable","RestartNeeded":false,"Output":"Scan completed"}""" });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), files.Object);

        var result = await backend.RunStepAsync(WindowsServicingStep.ScanHealth, new(WindowsServicingAction.Diagnosis), CancellationToken.None);

        Assert.Equal(WindowsImageHealth.Repairable, result.Health);
        if (expectedProblems is not { } problems)
        {
            Assert.Null(result.StoreFindings);
            return;
        }

        var findings = Assert.IsType<WindowsComponentStoreFindings>(result.StoreFindings);
        Assert.Equal(problems, findings.DetectedProblems);
        Assert.Equal(expectedComponents, findings.AffectedComponents);
        Assert.Equal(expectedComponents == 1 ? "microsoft-windows-example" : null, findings.SingleComponentName);
        string[] expectedIdentities = includesPackage ? [component, package] : total == 2 || unidentified ? [component] : [];
        Assert.Equal(expectedIdentities, findings.AffectedComponentIdentities);
    }

    [Theory]
    [InlineData("[SR] Verify complete\n", true, WindowsFileIntegrity.Healthy)]
    [InlineData("[SR] Repairing corrupted file example.dll from store\n[SR] Verify complete\n", true, WindowsFileIntegrity.Corrupt)]
    [InlineData("[SR] Cannot repair member file example.dll\n[SR] Verify complete\n", false, WindowsFileIntegrity.Corrupt)]
    [InlineData("[SR] Verify complete\n", false, WindowsFileIntegrity.Unknown)]
    [InlineData("[SR] Verify complete\n[SR] Verifying 100 (0x00000064) components\n", true, WindowsFileIntegrity.Unknown)]
    [InlineData("", true, WindowsFileIntegrity.Unknown)]
    public async Task FileVerificationReadsOnlyNewCompletedSfcEvidence(string appended, bool succeeded, WindowsFileIntegrity expected)
    {
        using var log = new MemoryStream();
        log.Write(Encoding.UTF8.GetBytes("[SR] Beginning Verify and Repair transaction\n[SR] Cannot repair member file old.dll\n[SR] Verify complete\n"));
        var files = new Mock<IFileSystemService>();
        files.Setup(service => service.FileExists(It.IsAny<string>())).Returns(true);
        files.Setup(service => service.OpenReadShared(It.IsAny<string>())).Returns(log);
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(), null, null, CancellationToken.None))
            .Callback(() => log.Write(Encoding.UTF8.GetBytes("[SR] Beginning Verify and Repair transaction\n" + appended)))
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = JsonSerializer.Serialize(new
            { Success = succeeded, ExitCode = succeeded ? 0 : 1, Health = "Unknown", RestartNeeded = false, Output = "SFC" }) });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), files.Object);

        var result = await backend.RunStepAsync(WindowsServicingStep.VerifyFiles, new(WindowsServicingAction.Diagnosis), CancellationToken.None);

        Assert.Equal(expected, result.FileIntegrity);
        Assert.Equal(succeeded || expected == WindowsFileIntegrity.Corrupt, result.Succeeded);
    }

    [Fact]
    public async Task AnalysisUsesInterruptibleDismAndReadsItsProgress()
    {
        var process = new Mock<IConsoleProcessExecutor>(MockBehavior.Strict);
        process.Setup(executor => executor.ExecuteWithConsoleInterruptAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"),
            "/Online /English /NoRestart /Cleanup-Image /AnalyzeComponentStore", It.IsAny<Action<string>>(), CancellationToken.None))
            .Callback<string, string, Action<string>, CancellationToken>((_, _, output, _) =>
            {
                output("Deployment Image Servicing and Management tool");
                output("[=========             16.4%                               ]");
            })
            .ReturnsAsync(new ProcessExecutionResult { ExitCode = 3010, StandardOutput = "Restart required" });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());
        var updates = new List<double>();
        var result = await backend.RunStepAsync(WindowsServicingStep.AnalyzeStore, new(WindowsServicingAction.AnalyzeStore),
            CancellationToken.None, updates.Add);
        Assert.True(result.Succeeded); Assert.True(result.RestartNeeded);
        Assert.Equal(16.4, Assert.Single(updates));
        process.VerifyAll();
    }

    [Theory]
    [InlineData(0, "8.25 GB", "Yes", "3", 8858370048L, true, 3)]
    [InlineData(0, "512 bytes", "No", "0", 512L, false, 0)]
    [InlineData(0, "unknown", "No", null, null, false, null)]
    [InlineData(0, "1.00 KB", "unknown", "-1", 1024L, null, null)]
    [InlineData(0, "unknown", "unknown", "4", null, null, 4)]
    [InlineData(0, "unknown", "unknown", "unknown", null, null, null)]
    [InlineData(5, "8.25 GB", "Yes", "3", null, null, null)]
    public async Task AnalysisExposesOnlyReportedMeasurementsAndAdvice(int exitCode, string size, string advice,
        string? packages, long? expectedSize, bool? expectedAdvice, int? expectedPackages)
    {
        var output = $"Windows Explorer Reported Size of Component Store : 15.00 GB\r\nActual Size of Component Store : {size}\r\nComponent Store Cleanup Recommended : {advice}";
        if (packages != null) output += $"\r\nNumber of Reclaimable Packages : {packages}";
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithConsoleInterruptAsync(It.IsAny<string>(), It.IsAny<string>(), null, CancellationToken.None))
            .ReturnsAsync(new ProcessExecutionResult { ExitCode = exitCode, StandardOutput = output });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), Mock.Of<IFileSystemService>());

        var result = await backend.RunStepAsync(WindowsServicingStep.AnalyzeStore, new(WindowsServicingAction.AnalyzeStore), CancellationToken.None);

        WindowsComponentStoreAnalysis? expected = expectedSize.HasValue || expectedAdvice.HasValue || expectedPackages.HasValue
            ? new(expectedSize, expectedAdvice) { ReclaimablePackages = expectedPackages } : null;
        Assert.Equal(expected, result.StoreAnalysis);
        Assert.Equal(output, result.Output);
    }

    [Theory]
    [InlineData("matching", true)]
    [InlineData("count-mismatch", false)]
    [InlineData("missing-identity", false)]
    [InlineData("missing-completion", false)]
    [InlineData("other-session", false)]
    [InlineData("other-analysis", false)]
    public async Task AnalysisListsOnlyPackagesFromOneCompletedCbsAnalysis(string evidence, bool identified)
    {
        const string first = "Example-A~0123456789abcdef~amd64~~10.0.1.0";
        const string second = "Example-B~0123456789abcdef~amd64~~10.0.2.0";
        const string session = "1_2";
        const string start = "CBS    Analyze: processing started.  Client: DISM Package Manager Provider, Session: ";
        const string packageSuffix = "] is a top-level package and is deeply superseded";
        using var log = new MemoryStream();
        log.Write(Encoding.UTF8.GetBytes(start + "1_0\n"));
        var files = new Mock<IFileSystemService>();
        files.Setup(service => service.FileExists(It.IsAny<string>())).Returns(true);
        files.Setup(service => service.OpenReadShared(It.IsAny<string>())).Returns(log);
        var process = new Mock<IConsoleProcessExecutor>();
        process.Setup(executor => executor.ExecuteWithConsoleInterruptAsync(It.IsAny<string>(), It.IsAny<string>(), null, CancellationToken.None))
            .Callback(() =>
            {
                var lines = new List<string> { start + session, "CBS    [" + second + packageSuffix };
                if (evidence != "missing-identity") lines.Add("CBS    [" + first + packageSuffix);
                var cbsCount = evidence == "count-mismatch" ? 3 : 2;
                lines.Add($"CBS    Analyze: Component store analysis complete Explorer size: 80 Superseded Packages: {cbsCount} Cleanup recommended: 1");
                if (evidence != "missing-completion")
                {
                    var completedSession = evidence == "other-session" ? "1_1" : session;
                    lines.Add($"CBS    Analyze: processing complete.  Session: {completedSession} [HRESULT = 0x00000000 - S_OK]");
                }
                if (evidence == "other-analysis") lines.Add(start + "1_3");
                log.Write(Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
            })
            .ReturnsAsync(new ProcessExecutionResult { StandardOutput = "Number of Reclaimable Packages : 2" });
        var backend = new WindowsServicingBackend(process.Object, Mock.Of<IDismProcessRunner>(), files.Object);

        var result = await backend.RunStepAsync(WindowsServicingStep.AnalyzeStore, new(WindowsServicingAction.AnalyzeStore), CancellationToken.None);

        var analysis = Assert.IsType<WindowsComponentStoreAnalysis>(result.StoreAnalysis);
        Assert.Equal(2, analysis.ReclaimablePackages);
        Assert.Equal(identified ? new[] { first, second } : [], analysis.ReclaimablePackageIdentities);
    }

    [Theory]
    [InlineData(WindowsServicingStep.CheckHealth)]
    [InlineData(WindowsServicingStep.ScanHealth)]
    [InlineData(WindowsServicingStep.AnalyzeStore)]
    [InlineData(WindowsServicingStep.VerifyFiles)]
    [InlineData(WindowsServicingStep.RestoreHealth)]
    [InlineData(WindowsServicingStep.RepairFiles)]
    [InlineData(WindowsServicingStep.Cleanup)]
    public async Task BackendForwardsCancellationToEveryNativeTool(WindowsServicingStep step)
    {
        using var cancellation = new CancellationTokenSource();
        var process = new Mock<IConsoleProcessExecutor>(MockBehavior.Strict);
        var runner = new Mock<IDismProcessRunner>(MockBehavior.Strict);
        if (step is WindowsServicingStep.AnalyzeStore or WindowsServicingStep.RestoreHealth)
            process.Setup(executor => executor.ExecuteWithConsoleInterruptAsync(It.IsAny<string>(), It.IsAny<string>(), null, cancellation.Token))
                .Callback(() => cancellation.Cancel())
                .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        else if (step == WindowsServicingStep.Cleanup)
            runner.Setup(dism => dism.RunProcessWithProgressAsync(It.IsAny<string>(), It.IsAny<string>(), null, cancellation.Token))
                .Callback(() => cancellation.Cancel())
                .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        else
            process.Setup(executor => executor.ExecuteWithStreamingAsync(It.IsAny<string>(), It.IsAny<string>(), null, null, cancellation.Token))
                .Callback(() => cancellation.Cancel())
                .ThrowsAsync(new OperationCanceledException(cancellation.Token));
        var backend = new WindowsServicingBackend(process.Object, runner.Object, Mock.Of<IFileSystemService>());
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            backend.RunStepAsync(step, new(WindowsServicingAction.Diagnosis), cancellation.Token));
        process.VerifyAll();
        runner.VerifyAll();
    }

    [Theory]
    [InlineData(false, "/Online /English /NoRestart /Cleanup-Image /StartComponentCleanup")]
    [InlineData(true, "/Online /English /NoRestart /Cleanup-Image /StartComponentCleanup /ResetBase")]
    public async Task CleanupRunsOnceWithResetBaseOnlyWhenExplicitlyRequested(bool resetBase, string arguments)
    {
        var runner = new Mock<IDismProcessRunner>();
        runner.Setup(dism => dism.RunProcessWithProgressAsync(It.IsAny<string>(), arguments, null, CancellationToken.None)).ReturnsAsync((0, "Cleanup completed"));
        var backend = new WindowsServicingBackend(Mock.Of<IConsoleProcessExecutor>(), runner.Object, Mock.Of<IFileSystemService>());
        var result = await backend.RunStepAsync(WindowsServicingStep.Cleanup, new(WindowsServicingAction.Cleanup, ResetBase: resetBase), CancellationToken.None);
        Assert.True(result.Succeeded);
        runner.Verify(dism => dism.RunProcessWithProgressAsync(It.IsAny<string>(), arguments, null, CancellationToken.None), Times.Once);
        runner.VerifyNoOtherCalls();
    }
}
