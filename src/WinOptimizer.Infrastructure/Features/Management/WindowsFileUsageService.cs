using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Disks;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Finds matching file handles and ends only an explicitly selected process lifetime.</summary>
internal sealed class WindowsFileUsageService(WindowsProcessFiles files, IApplicationModeService mode) : IFileUsageService
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint TerminateAccess = 0x0001;
    private const uint SynchronizeAccess = 0x00100000;
    private readonly SemaphoreSlim _scanGate = new(1, 1);

    public async Task<FileUsageSnapshot> FindAsync(string path, CancellationToken cancellationToken)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(async () =>
            {
                var target = DiskPaths.LocalPath(path, allowRoot: true);
                var root = DiskPaths.Drive(Path.GetPathRoot(target)!).Name;
                var folder = DiskPaths.CheckTree(target, root)!.Value.HasFlag(FileAttributes.Directory);
                var result = await files.FindAsync(target, folder, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var processes = result.Processes.Select(match =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var identity = new ProcessIdentity(match.Pid, match.StartedAtUtcTicks);
                    return new FileUsageProcess(match.Pid, match.Name, CanEnd(identity) ? identity : null,
                        match.Files.Length, match.Files.Select(file => file.Path)
                            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray());
                }).OrderBy(process => process.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(process => process.Pid).ToArray();
                return new FileUsageSnapshot(DateTimeOffset.Now, processes, result.HandlesChecked,
                    result.UnavailableProcesses, result.UnavailablePaths);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _scanGate.Release(); }
    }

    private static bool CanEnd(ProcessIdentity identity)
    {
        if (!IsInCurrentUserSession(identity.Pid)) return false;
        using var handle = WindowsProcessSource.OpenProcess(QueryLimitedInformation | TerminateAccess, false, identity.Pid);
        return !handle.IsInvalid && TryReadLifetime(handle, out var created) && created == identity.StartedAtUtcTicks &&
            IsProcessCritical(handle, out var critical) && !critical;
    }

    public Task EndTaskAsync(ProcessIdentity identity, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var reservation = mode.BeginNormalModeSystemOperation();
        if (!identity.CanInspect || !IsInCurrentUserSession(identity.Pid))
            throw new UtilityOperationException("Select an accessible process in the current Windows session.");
        using var handle = WindowsProcessSource.OpenProcess(QueryLimitedInformation | TerminateAccess | SynchronizeAccess,
            false, identity.Pid);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!TryReadLifetime(handle, out var created) || created != identity.StartedAtUtcTicks)
            throw new UtilityOperationException("The selected process has exited or changed identity. Check the path again.");
        if (!IsProcessCritical(handle, out var critical)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (critical) throw new UtilityOperationException("Windows marks this process as critical.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!TerminateProcess(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var wait = WaitForSingleObject(handle, 5000);
        if (wait == 258) throw new UtilityOperationException("Windows has not confirmed that the process exited. Check again.");
        if (wait != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
    }, cancellationToken);

    private static bool TryReadLifetime(SafeProcessHandle handle, out long started)
    {
        started = 0;
        if (!WindowsProcessSource.GetProcessTimes(handle, out var created, out var exited, out _, out _) ||
            exited.Ticks != 0) return false;
        started = DateTime.FromFileTimeUtc(created.Ticks).Ticks;
        return true;
    }

    private static bool IsInCurrentUserSession(int pid) => pid > 0 && pid != Environment.ProcessId &&
        ProcessIdToSessionId(pid, out var session) && session != 0 &&
        ProcessIdToSessionId(Environment.ProcessId, out var current) && session == current;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool critical);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
