namespace WinOptimizer.Core.Features.Management;

/// <summary>One process with matching file or directory handles from a local scan.</summary>
public sealed record FileUsageProcess(int Pid, string Name, ProcessIdentity? TerminableIdentity,
    int HandleCount, IReadOnlyList<string> Paths);

public sealed record FileUsageSnapshot(DateTimeOffset CapturedAt, IReadOnlyList<FileUsageProcess> Processes,
    long HandlesChecked, int UnavailableProcesses, int UnavailablePaths);

public interface IFileUsageService
{
    Task<FileUsageSnapshot> FindAsync(string path, CancellationToken cancellationToken);
    Task EndTaskAsync(ProcessIdentity identity, CancellationToken cancellationToken);
}
