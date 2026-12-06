using WinOptimizer.Core.Features.Common.Enums;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Owns phase ordering, restart gates and cancellation of active servicing commands.</summary>
internal sealed class WindowsServicingService(IWindowsServicingBackend backend, IApplicationModeService mode, TimeProvider clock) : IWindowsServicingService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TimeSpan[]? _diagnosisDurations;

    public Task<bool> HasPendingRepairAsync() => backend.HasPendingRepairAsync();

    public async Task<WindowsServicingReport> RunAsync(WindowsServicingRequest request,
        IProgress<WindowsServicingProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Action) || request.ResetBase && request.Action != WindowsServicingAction.Cleanup ||
            (request.AllowWindowsUpdate || request.SkipSfc) && request.Action != WindowsServicingAction.Repair)
            throw new ArgumentException("Invalid Windows servicing action or options.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var reservation = mode.BeginSystemOperation();
            if (mode.CurrentMode != WinOptimizerMode.Normal)
                throw new InvalidOperationException("Windows servicing requires normal application mode.");
            var restartPending = await backend.IsRestartPendingAsync().ConfigureAwait(false);
            var checksRepair = request.Action is WindowsServicingAction.Diagnosis or WindowsServicingAction.Repair;
            var repairPending = checksRepair && await backend.HasPendingRepairAsync().ConfigureAwait(false);
            var results = new List<WindowsServicingStepResult>();
            var health = WindowsImageHealth.Unknown;
            WindowsServicingReport Report(WindowsServicingState state) => new(request, DateTimeOffset.Now, state, health, results.ToArray())
            { RepairVerificationPending = repairPending };
            if (restartPending && request.Action != WindowsServicingAction.AnalyzeStore)
                return Report(WindowsServicingState.RestartRequired);
            if (cancellationToken.IsCancellationRequested) return Report(WindowsServicingState.Cancelled);
            if (request.Action == WindowsServicingAction.Repair && !repairPending)
            {
                await backend.SetRepairPendingAsync(true).ConfigureAwait(false);
                repairPending = true;
            }
            var steps = Plan(request);
            using var diagnosis = request.Action == WindowsServicingAction.Diagnosis
                ? new WindowsDiagnosisProgress(clock, steps, _diagnosisDurations, progress) : null;
            foreach (var step in steps)
            {
                if (cancellationToken.IsCancellationRequested) return Report(WindowsServicingState.Cancelled);
                var stepProgress = new WindowsServicingProgress(step, results.Count, steps.Length);
                if (diagnosis != null) diagnosis.StartStep(results.Count);
                else progress?.Report(stepProgress);
                Action<double>? nativeProgress = diagnosis == null || progress == null ? null : diagnosis.OnNativeProgress;
                if (progress != null && request.Action is WindowsServicingAction.Repair or WindowsServicingAction.AnalyzeStore)
                {
                    var lastPercent = 0d;
                    nativeProgress = percent =>
                    {
                        if (!(percent > lastPercent && percent <= 100)) return;
                        lastPercent = percent;
                        progress.Report(request.Action == WindowsServicingAction.Repair
                            ? stepProgress with { StepPercent = percent }
                            : stepProgress with { OverallPercent = percent });
                    };
                }
                WindowsServicingStepResult result;
                try { result = await backend.RunStepAsync(step, request, cancellationToken, nativeProgress).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                { return Report(WindowsServicingState.Cancelled); }
                catch (Exception ex) when (ex is UtilityOperationException or IOException or UnauthorizedAccessException or
                    System.ComponentModel.Win32Exception or InvalidOperationException)
                { result = new(step, false, null, WindowsImageHealth.Unknown, false, ex.Message); }
                finally { diagnosis?.FinishStep(); }
                results.Add(result);
                if (!result.Succeeded) return Report(WindowsServicingState.Failed);
                if (step is WindowsServicingStep.CheckHealth or WindowsServicingStep.ScanHealth or WindowsServicingStep.RestoreHealth)
                    health = result.Health;
                if (result.RestartNeeded || step == WindowsServicingStep.RepairFiles &&
                    await backend.IsRestartPendingAsync().ConfigureAwait(false)) return Report(WindowsServicingState.RestartRequired);
                if ((request.Action == WindowsServicingAction.Cleanup && step == WindowsServicingStep.CheckHealth || step == WindowsServicingStep.RestoreHealth)
                    && health != WindowsImageHealth.Healthy)
                    return Report(WindowsServicingState.NeedsAttention);
            }
            if (cancellationToken.IsCancellationRequested) return Report(WindowsServicingState.Cancelled);
            if (restartPending) return Report(WindowsServicingState.RestartRequired);
            if (!checksRepair) return Report(WindowsServicingState.Completed);
            if (diagnosis != null)
            {
                if (diagnosis.Durations.All(duration => duration > TimeSpan.Zero)) _diagnosisDurations = diagnosis.Durations;
                diagnosis.Complete();
            }

            var files = results[^1].FileIntegrity;
            var problemFound = health is WindowsImageHealth.Repairable or WindowsImageHealth.NonRepairable || files == WindowsFileIntegrity.Corrupt;
            var verified = health != WindowsImageHealth.Unknown && (request.SkipSfc || files != WindowsFileIntegrity.Unknown);
            if (repairPending && verified && (!problemFound || request.Action == WindowsServicingAction.Diagnosis))
            {
                await backend.SetRepairPendingAsync(false).ConfigureAwait(false);
                repairPending = false;
            }
            return Report(problemFound ? WindowsServicingState.NeedsAttention : verified
                ? WindowsServicingState.Completed : WindowsServicingState.ReviewFileResults);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Repair uses the component store before SFC; component cleanup is an independent workflow.</summary>
    private static WindowsServicingStep[] Plan(WindowsServicingRequest request) => request.Action switch
    {
        WindowsServicingAction.Diagnosis => [WindowsServicingStep.ScanHealth, WindowsServicingStep.VerifyFiles],
        WindowsServicingAction.AnalyzeStore => [WindowsServicingStep.AnalyzeStore],
        WindowsServicingAction.Repair when request.SkipSfc => [WindowsServicingStep.RestoreHealth],
        WindowsServicingAction.Repair => [WindowsServicingStep.RestoreHealth, WindowsServicingStep.RepairFiles, WindowsServicingStep.VerifyFiles],
        WindowsServicingAction.Cleanup => [WindowsServicingStep.CheckHealth, WindowsServicingStep.Cleanup],
        _ => throw new ArgumentOutOfRangeException(nameof(request))
    };
}

/// <summary>Isolates privileges, restart discovery, recovery state, and the built-in servicing tools.</summary>
internal interface IWindowsServicingBackend
{
    Task<bool> IsRestartPendingAsync();
    Task<bool> HasPendingRepairAsync();
    Task SetRepairPendingAsync(bool pending);
    Task<WindowsServicingStepResult> RunStepAsync(WindowsServicingStep step, WindowsServicingRequest request,
        CancellationToken cancellationToken, Action<double>? progress = null);
}
