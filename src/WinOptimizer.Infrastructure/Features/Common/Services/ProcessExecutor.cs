using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Common.Models;

namespace WinOptimizer.Infrastructure.Features.Common.Services;

/// <summary>
/// Default implementation of <see cref="IProcessExecutor"/> that wraps <see cref="System.Diagnostics.Process"/>.
/// </summary>
public class ProcessExecutor : IConsoleProcessExecutor
{
    private static readonly TimeSpan ConsoleInterruptGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CancelledProcessDrain = TimeSpan.FromSeconds(2);

    public async Task<ProcessExecutionResult> ExecuteAsync(
        string fileName,
        string arguments,
        CancellationToken ct = default)
        => await ExecuteCapturedAsync(new ProcessStartInfo { FileName = fileName, Arguments = arguments }, null, ct)
            .ConfigureAwait(false);

    /// <summary>Executes a local tool with structured arguments and bounded diagnostic capture.</summary>
    public Task<ProcessExecutionResult> ExecuteAsync(string fileName, IReadOnlyList<string> arguments,
        string workingDirectory, int captureLimit, CancellationToken ct)
    {
        var start = new ProcessStartInfo { FileName = fileName, WorkingDirectory = workingDirectory };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return ExecuteCapturedAsync(start, captureLimit, ct);
    }

    private static async Task<ProcessExecutionResult> ExecuteCapturedAsync(ProcessStartInfo start, int? captureLimit,
        CancellationToken ct, bool boundCancellation = false)
    {
        ct.ThrowIfCancellationRequested();
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        using var process = new Process { StartInfo = start };

        process.Start();
        using var output = process.StandardOutput;
        using var error = process.StandardError;
        using var stopIo = boundCancellation ? new CancellationTokenSource() : null;
        var ioToken = stopIo?.Token ?? CancellationToken.None;

        // Read stdout and stderr concurrently to avoid deadlocks
        var stdoutTask = CaptureAsync(output, captureLimit, ioToken);
        var stderrTask = CaptureAsync(error, captureLimit, ioToken);

        await WaitForOwnedProcessAsync(process,
            Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(ioToken)), ct, stopIo: stopIo).ConfigureAwait(false);

        return new ProcessExecutionResult
        {
            ExitCode = process.ExitCode,
            StandardOutput = stdoutTask.Result,
            StandardError = stderrTask.Result
        };
    }

    private static async Task<string> CaptureAsync(System.IO.StreamReader reader, int? limit, CancellationToken ct)
    {
        if (limit is null) return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        var captured = new StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) is var count && count != 0)
            captured.Append(buffer, 0, Math.Min(count, limit.Value - captured.Length));
        return captured.ToString();
    }

    public Task<ProcessExecutionResult> ExecuteWithStreamingAsync(
        string fileName,
        string arguments,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null,
        CancellationToken ct = default) =>
        ExecuteStreamingAsync(fileName, arguments, onOutputLine, onErrorLine, ct, interruptConsole: false);

    public Task<ProcessExecutionResult> ExecuteWithConsoleInterruptAsync(
        string fileName, string arguments, Action<string>? onOutputLine, CancellationToken ct) =>
        ExecuteStreamingAsync(fileName, arguments, onOutputLine, null, ct, interruptConsole: true);

    private static async Task<ProcessExecutionResult> ExecuteStreamingAsync(
        string fileName, string arguments, Action<string>? onOutputLine, Action<string>? onErrorLine,
        CancellationToken ct, bool interruptConsole)
    {
        ct.ThrowIfCancellationRequested();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        process.Start();
        using var output = process.StandardOutput;
        using var error = process.StandardError;
        using var stopIo = interruptConsole ? new CancellationTokenSource() : null;
        var ioToken = stopIo?.Token ?? CancellationToken.None;

        var readOutput = Task.Run(async () =>
        {
            while (await output.ReadLineAsync(ioToken).ConfigureAwait(false) is { } line)
            {
                stdout.AppendLine(line);
                onOutputLine?.Invoke(line);
            }
        }, CancellationToken.None);

        var readError = Task.Run(async () =>
        {
            while (await error.ReadLineAsync(ioToken).ConfigureAwait(false) is { } line)
            {
                stderr.AppendLine(line);
                onErrorLine?.Invoke(line);
            }
        }, CancellationToken.None);

        await WaitForOwnedProcessAsync(process,
            Task.WhenAll(readOutput, readError, process.WaitForExitAsync(ioToken)), ct,
            interruptConsole, stopIo).ConfigureAwait(false);

        return new ProcessExecutionResult
        {
            ExitCode = process.ExitCode,
            StandardOutput = stdout.ToString(),
            StandardError = stderr.ToString()
        };
    }

    /// <summary>Waits for the owned process and its pipes, including after a cancellation request.</summary>
    private static async Task WaitForOwnedProcessAsync(Process process, Task completion, CancellationToken ct,
        bool interruptConsole = false, CancellationTokenSource? stopIo = null)
    {
        try
        {
            await completion.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!interruptConsole || !await TryInterruptConsoleAsync(process, completion).ConfigureAwait(false))
                await TerminateOwnedProcessAsync(process, completion, stopIo).ConfigureAwait(false);
            throw;
        }
        ct.ThrowIfCancellationRequested();
    }

    private static async Task TerminateOwnedProcessAsync(Process process, Task completion, CancellationTokenSource? stopIo)
    {
        // Stop owned children too (for example SFC under PowerShell).
        try { process.Kill(entireProcessTree: true); }
        catch (Exception ex) when ((ex is InvalidOperationException or Win32Exception) && process.HasExited) { }
        catch (AggregateException ex) when (stopIo is not null)
        {
            AbortProcessIo(completion, stopIo);
            throw new InvalidOperationException("Windows could not terminate the cancelled process tree.", ex);
        }

        if (stopIo is null)
        {
            await completion.ConfigureAwait(false);
            return;
        }

        try { await completion.WaitAsync(CancelledProcessDrain).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            if (completion.IsCompleted)
            {
                await completion.ConfigureAwait(false);
                return;
            }

            // An inherited pipe can stay open after the owned process has exited.
            AbortProcessIo(completion, stopIo);
            if (!process.HasExited)
                throw new InvalidOperationException("The cancelled process did not exit after termination was requested.");
        }
    }

    private static void AbortProcessIo(Task completion, CancellationTokenSource stopIo)
    {
        stopIo.Cancel();
        _ = completion.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static async Task<bool> TryInterruptConsoleAsync(Process process, Task completion)
    {
        using var grace = new CancellationTokenSource(ConsoleInterruptGrace);
        try
        {
            if (!process.HasExited && !await SendConsoleInterruptAsync(process, grace.Token).ConfigureAwait(false) &&
                !process.HasExited) return false;
        }
        catch (OperationCanceledException) when (grace.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { return false; }

        try { await completion.WaitAsync(grace.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (grace.IsCancellationRequested) { return false; }
        return true;
    }

    private static async Task<bool> SendConsoleInterruptAsync(Process process, CancellationToken ct)
    {
        // Attach from a separate process because console attachment affects the entire caller.
        // Hold the owned process handle while the helper uses its ID.
        _ = process.SafeHandle;
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
        };
        var script = ConsoleInterruptScript + "\n[ConsoleInterrupt]::Send(" +
            process.Id.ToString(CultureInfo.InvariantCulture) + ", $PID)";
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            start.ArgumentList.Add(argument);

        var signal = await ExecuteCapturedAsync(start, null, ct, boundCancellation: true).ConfigureAwait(false);
        return signal.Succeeded;
    }

    private const string ConsoleInterruptScript = """
        $ErrorActionPreference = 'Stop'
        Add-Type -TypeDefinition @'
        using System;
        using System.ComponentModel;
        using System.Runtime.InteropServices;

        public static class ConsoleInterrupt
        {
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool FreeConsole();
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool AttachConsole(uint processId);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern uint GetConsoleProcessList([Out] uint[] ids, uint length);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);

            public static void Send(uint target, uint sender)
            {
                if (!FreeConsole() || !AttachConsole(target))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                // Ctrl+C reaches every process on the attached console. Require
                // the private console that contains only the tool and this helper.
                var ids = new uint[2];
                if (GetConsoleProcessList(ids, 2) != 2 || !Array.Exists(ids, id => id == target) ||
                    !Array.Exists(ids, id => id == sender))
                    throw new InvalidOperationException("The tool does not own an isolated console.");

                if (!SetConsoleCtrlHandler(IntPtr.Zero, true) || !GenerateConsoleCtrlEvent(0, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        '@
        """;

    public void KillProcessesByName(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var process in processes)
        {
            try
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            catch
            {
                // Best-effort kill — process may have already exited
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    public async Task<int?> ShellExecuteAsync(
        string fileName,
        string? arguments = null,
        bool waitForExit = false,
        CancellationToken ct = default)
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = true
        });

        if (process == null)
            return null;

        if (waitForExit)
        {
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                return process.ExitCode;
            }
            finally
            {
                process.Dispose();
            }
        }

        // Fire-and-forget: dispose immediately to release the native handle.
        // The child process continues running independently.
        process.Dispose();
        return 0;
    }
}
