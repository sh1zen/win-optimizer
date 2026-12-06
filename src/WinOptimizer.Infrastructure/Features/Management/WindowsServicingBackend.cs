using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using WinOptimizer.Core.Features.Common.Constants;
using WinOptimizer.Core.Features.Common.Interfaces;
using WinOptimizer.Core.Features.Management;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Common.Services;

namespace WinOptimizer.Infrastructure.Features.Management;

/// <summary>Uses structured DISM PowerShell results, the shared DISM CLI runner and Unicode-safe SFC output.</summary>
internal sealed class WindowsServicingBackend(IConsoleProcessExecutor processes, IDismProcessRunner dism, IFileSystemService files) : IWindowsServicingBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new() { RespectRequiredConstructorParameters = true };
    private const string ProgressPrefix = "WINOPT_PROGRESS:";

    private static string RepairCheckpoint => Path.Combine(AppDataPaths.State, "WindowsRepair.pending");

    public Task<bool> IsRestartPendingAsync() => Task.Run(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Restart win-optimizer as administrator to use Windows servicing.");
        using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var updates = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return servicing != null || updates != null;
    });

    public Task<bool> HasPendingRepairAsync() => Task.Run(() =>
    {
        var path = RepairCheckpoint;
        AppDataStorage.ValidatePath(path);
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new IOException("Windows repair checkpoint must be a file.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    });

    public Task SetRepairPendingAsync(bool pending) => Task.Run(() =>
    {
        var path = RepairCheckpoint;
        AppDataStorage.ValidatePath(path);
        if (!pending) { File.Delete(path); return; }
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1, FileOptions.WriteThrough);
        stream.WriteByte(1);
        stream.Flush(flushToDisk: true);
    });

    public async Task<WindowsServicingStepResult> RunStepAsync(WindowsServicingStep step, WindowsServicingRequest request,
        CancellationToken cancellationToken, Action<double>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (step == WindowsServicingStep.AnalyzeStore)
        {
            using var analysisLog = WindowsServicingLog.Open(files);
            Action<string>? onDismOutput = progress == null ? null : line =>
            {
                if (DismProcessRunner.ReadProgressPercent(line) is { } percent) progress(percent);
            };
            var analysis = await processes.ExecuteWithConsoleInterruptAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"),
                "/Online /English /NoRestart /Cleanup-Image /AnalyzeComponentStore", onDismOutput, cancellationToken).ConfigureAwait(false);
            var succeeded = analysis.ExitCode is 0 or 3010;
            var output = analysis.StandardOutput + analysis.StandardError;
            var store = succeeded ? ReadStoreAnalysis(output) : null;
            if (store?.ReclaimablePackages is > 0 and var count && analysisLog != null)
            {
                var packages = await analysisLog.ReadReclaimablePackagesAsync(count, cancellationToken).ConfigureAwait(false);
                store = store with { ReclaimablePackageIdentities = packages };
            }
            return new(step, succeeded, analysis.ExitCode, WindowsImageHealth.Unknown, analysis.ExitCode == 3010, output)
            {
                StoreAnalysis = store
            };
        }
        if (step == WindowsServicingStep.Cleanup)
        {
            var arguments = "/Online /English /NoRestart /Cleanup-Image /StartComponentCleanup" + (request.ResetBase ? " /ResetBase" : "");
            var (code, output) = await dism.RunProcessWithProgressAsync(Path.Combine(Environment.SystemDirectory, "dism.exe"),
                arguments, null, cancellationToken).ConfigureAwait(false);
            return new(step, code is 0 or 3010, code, WindowsImageHealth.Unknown, code == 3010, output);
        }
        var payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new
        { Step = step.ToString(), request.AllowWindowsUpdate, ReportProgress = progress != null }));
        var script = "$request = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + payload + "')) | ConvertFrom-Json\n" + ToolScript;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var log = step is WindowsServicingStep.ScanHealth or WindowsServicingStep.VerifyFiles
            ? WindowsServicingLog.Open(files) : null;
        Action<string>? onOutputLine = progress == null ? null : line =>
        {
            if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal) &&
                int.TryParse(line.AsSpan(ProgressPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var percent) && percent <= 100)
                progress(percent);
        };
        var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var argumentsForTool = "-NoProfile -NonInteractive -EncodedCommand " + encoded;
        var result = step == WindowsServicingStep.RestoreHealth
            ? await processes.ExecuteWithConsoleInterruptAsync(executable, argumentsForTool, onOutputLine, cancellationToken).ConfigureAwait(false)
            : await processes.ExecuteWithStreamingAsync(executable, argumentsForTool, onOutputLine, ct: cancellationToken).ConfigureAwait(false);
        var toolOutput = progress == null ? result.StandardOutput : string.Join('\n', result.StandardOutput.Split('\n')
            .Where(line => !line.StartsWith(ProgressPrefix, StringComparison.Ordinal)));
        if (!result.Succeeded)
            return new(step, false, result.ExitCode, WindowsImageHealth.Unknown, false, toolOutput + Environment.NewLine + result.StandardError);
        try
        {
            var response = JsonSerializer.Deserialize<ToolResponse>(toolOutput, JsonOptions)
                ?? throw new JsonException("The servicing response was empty.");
            if (response.Health == null || response.Output == null) throw new JsonException("Required servicing fields were null.");
            var health = response.Health switch
            {
                "Healthy" => WindowsImageHealth.Healthy,
                "Repairable" => WindowsImageHealth.Repairable,
                "NonRepairable" => WindowsImageHealth.NonRepairable,
                _ => WindowsImageHealth.Unknown
            };
            var fileIntegrity = step == WindowsServicingStep.VerifyFiles && log != null
                ? await log.ReadFileIntegrityAsync(response.Success, cancellationToken).ConfigureAwait(false) : WindowsFileIntegrity.Unknown;
            return new(step, response.Success || fileIntegrity == WindowsFileIntegrity.Corrupt, response.ExitCode, health, response.RestartNeeded, response.Output)
            {
                StoreFindings = step == WindowsServicingStep.ScanHealth && log != null && response.Success &&
                    health is WindowsImageHealth.Repairable or WindowsImageHealth.NonRepairable
                    ? await log.ReadFindingsAsync(cancellationToken).ConfigureAwait(false) : null,
                FileIntegrity = fileIntegrity
            };
        }
        catch (JsonException ex) { throw new UtilityOperationException("Windows servicing returned invalid result data. " + result.StandardError, ex); }
    }

    /// <summary>Reads the user-facing values from DISM's English analysis.</summary>
    private static WindowsComponentStoreAnalysis? ReadStoreAnalysis(string output)
    {
        decimal? size = null;
        bool? cleanup = null;
        int? reclaimablePackages = null;
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            if (separator < 0) continue;
            var label = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (label.SequenceEqual("Actual Size of Component Store"))
            {
                var space = value.IndexOf(' ');
                if (space <= 0 || !decimal.TryParse(value[..space], NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var amount)) continue;
                var unit = value[space..].Trim() switch
                {
                    "bytes" or "B" => 1L,
                    "KB" => 1L << 10,
                    "MB" => 1L << 20,
                    "GB" => 1L << 30,
                    "TB" => 1L << 40,
                    _ => 0L
                };
                if (unit > 0 && amount <= long.MaxValue / (decimal)unit) size = amount * unit;
            }
            else if (label.SequenceEqual("Component Store Cleanup Recommended"))
            {
                cleanup = value switch { "Yes" => true, "No" => false, _ => null };
            }
            else if (label.SequenceEqual("Number of Reclaimable Packages") &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                reclaimablePackages = count;
            }
        }
        return size.HasValue || cleanup.HasValue || reclaimablePackages.HasValue
            ? new(size, cleanup) { ReclaimablePackages = reclaimablePackages } : null;
    }

    private sealed record ToolResponse(bool Success, int ExitCode, string Health, bool RestartNeeded, string Output);

    // Transport the servicing step and consent as data. Windows owns every repair source and file replacement.
    internal const string ToolScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        try {
            if ($request.Step -in @('VerifyFiles', 'RepairFiles')) {
                $start = [Diagnostics.ProcessStartInfo]::new()
                $start.FileName = Join-Path ([Environment]::SystemDirectory) 'sfc.exe'
                $start.Arguments = if ($request.Step -eq 'VerifyFiles') { '/verifyonly' } else { '/scannow' }
                $start.UseShellExecute = $false; $start.CreateNoWindow = $true
                $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
                $start.StandardOutputEncoding = [Text.Encoding]::Unicode
                $start.StandardErrorEncoding = [Text.Encoding]::Unicode
                $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
                try {
                    if (-not $process.Start()) { throw 'SFC did not start.' }
                    if ($request.ReportProgress) {
                        $stderr = $process.StandardError.ReadToEndAsync()
                        $stdout = [Text.StringBuilder]::new()
                        while ($null -ne ($line = $process.StandardOutput.ReadLine())) {
                            $null = $stdout.AppendLine($line)
                            $match = [regex]::Match($line, '(?<![0-9.,])([0-9]{1,3})(?:[.,][0-9]+)?\s*[%٪％]')
                            if ($match.Success) { [Console]::WriteLine('WINOPT_PROGRESS:' + $match.Groups[1].Value) }
                        }
                        $process.WaitForExit()
                        $output = $stdout.ToString() + $stderr.GetAwaiter().GetResult()
                    } else {
                        $stdout = $process.StandardOutput.ReadToEndAsync()
                        $stderr = $process.StandardError.ReadToEndAsync()
                        $process.WaitForExit()
                        $output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
                    }
                    [pscustomobject]@{ Success=($process.ExitCode -eq 0); ExitCode=$process.ExitCode; Health='Unknown'; RestartNeeded=$false; Output=$output } | ConvertTo-Json -Compress
                } finally { $process.Dispose() }
            } else {
                $parameters = @{ Online=$true; NoRestart=$true; ErrorAction='Stop'; WarningVariable='warnings'; WarningAction='SilentlyContinue' }
                switch ($request.Step) {
                    'CheckHealth' { $parameters.CheckHealth=$true }
                    'ScanHealth' { $parameters.ScanHealth=$true }
                    'RestoreHealth' {
                        $parameters.RestoreHealth=$true
                        if (-not $request.AllowWindowsUpdate) { $parameters.LimitAccess=$true }
                    }
                    default { throw 'Unsupported Windows servicing step.' }
                }
                if ($request.ReportProgress) {
                    $worker = [System.Management.Automation.PowerShell]::Create()
                    try {
                        $parameters.WarningAction = 'Continue'
                        $null = $worker.AddScript('param($options) Import-Module Dism -ErrorAction Stop; Repair-WindowsImage @options').AddArgument($parameters)
                        $running = $worker.BeginInvoke()
                        do {
                            $finished = $running.AsyncWaitHandle.WaitOne(100)
                            foreach ($record in $worker.Streams.Progress.ReadAll()) {
                                if ($record.PercentComplete -ge 0 -and $record.ParentActivityId -eq -1) {
                                    [Console]::WriteLine('WINOPT_PROGRESS:' + $record.PercentComplete)
                                }
                            }
                        } until ($finished)
                        try { $result = $worker.EndInvoke($running) | ForEach-Object { $_ } }
                        catch {
                            $reason = $worker.InvocationStateInfo.Reason
                            if ($reason -is [System.Management.Automation.RuntimeException] -and $reason.ErrorRecord) {
                                throw $reason.ErrorRecord
                            }
                            throw
                        }
                        $warnings = $worker.Streams.Warning | ForEach-Object { $_ }
                    } finally { $worker.Dispose() }
                } else {
                    Import-Module Dism -ErrorAction Stop
                    $result = Repair-WindowsImage @parameters
                }
                if ($null -eq $result) { throw 'DISM returned no operation result.' }
                if ($null -eq $result.PSObject.Properties['RestartNeeded']) { throw 'DISM returned no restart status.' }
                $health = if ($null -ne $result.ImageHealthState) { [string]$result.ImageHealthState } else { 'Unknown' }
                $output = ($result | Format-List * | Out-String) + ($warnings | Out-String)
                [pscustomobject]@{ Success=$true; ExitCode=0; Health=$health; RestartNeeded=[bool]$result.RestartNeeded; Output=$output } | ConvertTo-Json -Compress
            }
        } catch {
            [pscustomobject]@{ Success=$false; ExitCode=[int]$_.Exception.HResult; Health='Unknown'; RestartNeeded=$false; Output=($_ | Out-String) } | ConvertTo-Json -Compress
        }
        """;
}
