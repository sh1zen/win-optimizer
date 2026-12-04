using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Core.Features.Common.Interfaces;

/// <summary>Runs console tools that can handle Ctrl+C to cancel native work.</summary>
public interface IConsoleProcessExecutor : IProcessExecutor
{
    /// <summary>Sends Ctrl+C to the owned console. If it does not exit in time, terminates the owned process tree and bounds output draining.</summary>
    Task<ProcessExecutionResult> ExecuteWithConsoleInterruptAsync(
        string fileName, string arguments, Action<string>? onOutputLine, CancellationToken ct);
}
