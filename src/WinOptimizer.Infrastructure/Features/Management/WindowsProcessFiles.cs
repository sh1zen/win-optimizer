using System.Text.Json;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Reads selected-process file snapshots and supplies the separate path search.</summary>
internal sealed class WindowsProcessFiles(IProcessExecutor processes, string? temporaryDirectory = null) : IProcessOpenFileSource
{
    private readonly ManagementPowerShellRunner _shell = new(processes, temporaryDirectory);
    public async Task<ProcessFileSnapshot> ReadAsync(ProcessIdentity identity, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var output = await _shell.RunAsync("Read-ProcessFiles", new { identity.Pid, identity.StartedAtUtcTicks },
                deadline.Token, "Open-file query").ConfigureAwait(false);
            return ParseSnapshot(output, identity);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new UtilityOperationException("Windows did not finish reading the open files in time. Try again.");
        }
    }

    internal static ProcessFileSnapshot ParseSnapshot(string output, ProcessIdentity identity)
    {
        try
        {
            var data = JsonSerializer.Deserialize<NativeOutput>(output, new JsonSerializerOptions { RespectRequiredConstructorParameters = true });
            if (data?.Files == null || data.Diagnostic == null || data.Files.Any(file =>
                file == null || file.ObjectType != "File" || string.IsNullOrEmpty(file.Handle) || string.IsNullOrEmpty(file.Path)))
                throw new JsonException("Incomplete file snapshot.");
            return new(identity, DateTimeOffset.Now, data.Files, data.Diagnostic);
        }
        catch (JsonException ex) { throw new UtilityOperationException("Windows returned an invalid open-file snapshot.", ex); }
    }

    private sealed record NativeOutput(ProcessOpenFile[] Files, string Diagnostic);

    internal async Task<UsageOutput> FindAsync(string path, bool folder, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var output = await _shell.RunAsync("Read-ProcessFiles", new { Path = path, Folder = folder },
                deadline.Token, "File usage scan").ConfigureAwait(false);
            return ParseUsage(output);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new UtilityOperationException("Windows did not finish checking file usage in time. Try again.");
        }
    }

    internal static UsageOutput ParseUsage(string output)
    {
        try
        {
            var data = JsonSerializer.Deserialize<UsageOutput>(output,
                new JsonSerializerOptions { RespectRequiredConstructorParameters = true });
            if (data?.Processes is null || data.HandlesChecked < 0 || data.UnavailableProcesses < 0 ||
                data.UnavailablePaths < 0 || data.Processes.Any(process =>
                    process is null || process.Pid <= 0 || process.StartedAtUtcTicks <= 0 ||
                    string.IsNullOrWhiteSpace(process.Name) || process.Files is not { Length: > 0 } ||
                    process.Files.Any(file => file is null || file.ObjectType != "File" ||
                        string.IsNullOrEmpty(file.Handle) || string.IsNullOrEmpty(file.Path))))
                throw new JsonException("Incomplete file usage scan.");
            return data;
        }
        catch (JsonException ex) { throw new UtilityOperationException("Windows returned an invalid file usage scan.", ex); }
    }

    internal sealed record UsageOutput(UsageProcess[] Processes, long HandlesChecked, int UnavailableProcesses, int UnavailablePaths);
    internal sealed record UsageProcess(int Pid, long StartedAtUtcTicks, string Name, ProcessOpenFile[] Files);
}
