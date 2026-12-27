using WinOptimizer.Core.Features.Cleaner.Interfaces;
using WinOptimizer.Core.Features.Cleaner.Models;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;
using WinOptimizer.Infrastructure.Features.Common.Services;
using WinOptimizer.Infrastructure.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Cleaner;

/// <summary>Dispatches cleanup to the component that owns each Windows resource.</summary>
public sealed class WindowsCleanerBackend(CleanerFileScanner files, CleanerRegistryScanner registry,
    RegistryHiveCompactor compactor, IProcessExecutor processes, TimeMachineStore? timeMachine = null) : ICleanerBackend
{
    public string BackupDirectory => registry.BackupDirectory;
    public Task<IReadOnlyList<CleanerApplication>> GetApplicationsAsync(CancellationToken ct) => files.GetApplicationsAsync(ct);
    public Task<CleanerApplicationInventory> GetApplicationsAsync(CleanerOptions options, CancellationToken ct) => files.GetApplicationsAsync(options, ct);
    public Task<IReadOnlyList<CleanerRegistryAccount>> GetRegistryAccountsAsync(CancellationToken ct) =>
        Task.Run(registry.GetAccounts, ct);
    public Task<IReadOnlyList<string>> GetDrivesAsync(CancellationToken ct) => Task.Run<IReadOnlyList<string>>(
        () => DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed).Select(x => x.RootDirectory.FullName).ToArray(), ct);

    public async Task<CleanerScanResult> ScanAsync(CleanerArea area, CleanerOptions options, IProgress<CleanerProgress>? progress, CancellationToken ct)
    {
        options.Validate();
        switch (area)
        {
            case CleanerArea.Privacy:
                var privacyFiles = await files.ScanAsync(area, options, ct,
                    progress is null ? null : new StageProgress(progress, 1)).ConfigureAwait(false);
                var privacyRegistry = await Task.Run(() => registry.ScanPrivacy(options, ct,
                    progress is null ? null : new StageProgress(progress, 2)), ct).ConfigureAwait(false);
                return new(privacyFiles.Findings.Concat(privacyRegistry.Findings).ToArray(),
                    privacyFiles.Notices.Concat(privacyRegistry.Notices).ToArray())
                    { CheckedItems = privacyFiles.CheckedItems + privacyRegistry.CheckedItems };
            case CleanerArea.JunkFiles:
            case CleanerArea.Shortcuts:
                return await files.ScanAsync(area, options, ct, progress).ConfigureAwait(false);
            case CleanerArea.Registry:
                return await Task.Run(() => registry.Scan(options, ct, progress), ct).ConfigureAwait(false);
            case CleanerArea.Disk:
                var analysis = await VolumeOptimization.RunAsync(processes, options.DiskRoot, analyzeOnly: true, ct).ConfigureAwait(false);
                if (!analysis.Succeeded) return new([], [$"{options.DiskRoot}: {analysis.StandardError} {analysis.StandardOutput}"]);
                return new([new(Guid.NewGuid(), area, "Cleaner_Disk", analysis.StandardOutput,
                    0, true, new CleanerDiskTarget(options.DiskRoot))], []);
            case CleanerArea.RegistryDefrag:
                return await Task.Run(() => compactor.Scan(options, ct, progress), ct).ConfigureAwait(false);
            default:
                throw new ArgumentOutOfRangeException(nameof(area));
        }
    }

    public async Task CleanAsync(CleanerFinding finding, CleanerOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (finding.Target)
        {
            case CleanerFileTarget file:
                await Task.Run(() => files.Clean(file), ct).ConfigureAwait(false);
                timeMachine?.Record(LogTopic.Cleaner, file.Path, "File deleted");
                break;
            case CleanerRegistryTarget value:
                await registry.CleanAsync(value, ct).ConfigureAwait(false);
                break;
            case CleanerHiveTarget hive:
                var backup = await Task.Run(() => compactor.Compact(hive, ct), ct).ConfigureAwait(false);
                timeMachine?.Record(LogTopic.Cleaner, hive.KeyPath, hive.RequiresRestart
                    ? $"Registry replacement pending restart. Backup: {backup}"
                    : $"Registry hive compacted. Backup: {backup}");
                break;
            case CleanerDiskTarget disk:
                var result = await VolumeOptimization.RunAsync(processes, disk.Root, analyzeOnly: false, ct).ConfigureAwait(false);
                if (!result.Succeeded) throw new IOException($"Disk optimization failed: {result.StandardError} {result.StandardOutput}");
                timeMachine?.Record(LogTopic.Cleaner, disk.Root, "Drive optimized");
                break;
            default:
                throw new InvalidOperationException("Unsupported cleanup target.");
        }
    }

    /// <summary>Maps file and registry discovery into one privacy stage without posting asynchronous late callbacks.</summary>
    private sealed class StageProgress(IProgress<CleanerProgress> progress, int stage) : IProgress<CleanerProgress>
    {
        public void Report(CleanerProgress value) => progress.Report(value with { Stage = stage, Stages = 2 });
    }
}
