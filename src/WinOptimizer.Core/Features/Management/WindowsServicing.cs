namespace WinOptimizer.Core.Features.Management;

public enum WindowsServicingAction { Diagnosis = 1, AnalyzeStore, Repair, Cleanup }
public enum WindowsServicingStep { CheckHealth, ScanHealth, AnalyzeStore, RestoreHealth, VerifyFiles, RepairFiles, Cleanup }
public enum WindowsImageHealth { Unknown, Healthy, Repairable, NonRepairable }
public enum WindowsFileIntegrity { Unknown, Healthy, Corrupt }
public enum WindowsServicingState { Completed, ReviewFileResults, NeedsAttention, Failed, RestartRequired, Cancelled }

/// <summary>Immutable servicing intent. Windows Update requires explicit consent during repair.</summary>
public sealed record WindowsServicingRequest(WindowsServicingAction Action, bool ResetBase = false, bool AllowWindowsUpdate = false)
{
    /// <summary>Runs a repair without either SFC phase.</summary>
    public bool SkipSfc { get; init; }
}
public sealed record WindowsServicingStepResult(WindowsServicingStep Step, bool Succeeded, int? ExitCode,
    WindowsImageHealth Health, bool RestartNeeded, string Output)
{
    public WindowsComponentStoreAnalysis? StoreAnalysis { get; init; }
    public WindowsComponentStoreFindings? StoreFindings { get; init; }
    public WindowsFileIntegrity FileIntegrity { get; init; }
}
/// <summary>Measurements and advice reported by Windows for a component-store analysis.</summary>
public sealed record WindowsComponentStoreAnalysis(decimal? SizeBytes, bool? CleanupRecommended)
{
    public int? ReclaimablePackages { get; init; }
    public IReadOnlyList<string> ReclaimablePackageIdentities { get; init; } = [];
}
/// <summary>Corruption detected by a full scan, with a distinct component count when every finding names a component.</summary>
public sealed record WindowsComponentStoreFindings(int DetectedProblems, int? AffectedComponents, string? SingleComponentName)
{
    public IReadOnlyList<string> AffectedComponentIdentities { get; init; } = [];
}
public sealed record WindowsServicingProgress(WindowsServicingStep Step, int Completed, int Total)
{
    public double? OverallPercent { get; init; }
    public double? StepPercent { get; init; }
    public TimeSpan? EstimatedRemaining { get; init; }
    public bool EstimateIsForCurrentStep { get; init; }
}
public sealed record WindowsServicingReport(WindowsServicingRequest Request, DateTimeOffset CompletedAt,
    WindowsServicingState State, WindowsImageHealth ImageHealth, IReadOnlyList<WindowsServicingStepResult> Steps)
{
    public bool RepairVerificationPending { get; init; }
    public WindowsFileIntegrity FileIntegrity => Steps.LastOrDefault(step => step.Step == WindowsServicingStep.VerifyFiles)?.FileIntegrity
        ?? WindowsFileIntegrity.Unknown;
}

/// <summary>Runs explicit local Windows servicing workflows and returns completed steps even when stopped.</summary>
public interface IWindowsServicingService
{
    Task<bool> HasPendingRepairAsync();
    Task<WindowsServicingReport> RunAsync(WindowsServicingRequest request,
        IProgress<WindowsServicingProgress>? progress, CancellationToken cancellationToken);
}
