# Repair

Repair exposes servicing for the running Windows installation. Opening the
page reads the pending repair state. Use an action to start Windows servicing.
Administrator rights and normal application mode are required.

## Diagnose and repair

Select **Diagnose** to check the component store and protected system files without
repairing them. Select **Repair** in the report when it identifies a repairable
problem. Select **Info** on the overview for requirements, logs, and Microsoft's
repair guidance. Use **Results** to reopen the latest diagnosis, repair, or
cleanup report.

Diagnose opens **Results** and combines the percentages reported by DISM and SFC
into one progress bar. The report appears on the same page at completion.
The remaining-time estimate uses measured progress. During the first run, DISM
can show an estimate for its phase alone. Later runs in the same app session use
the measured phase durations to estimate the full remaining time. If progress
stalls, the app withdraws the estimate until it has enough information again.

| Action | Ordered operations | Outcome |
| --- | --- | --- |
| Diagnose | DISM `/ScanHealth` → SFC `/verifyonly` | Checks the component store and protected files. |
| Repair | DISM `/RestoreHealth` → SFC `/scannow` → SFC `/verifyonly` | Repairs the store first, then protected files. Verifies the repaired files. |
| Component store → Refresh | DISM `/AnalyzeComponentStore` | Shows the store size, reclaimable packages, and cleanup recommendation in the card. |
| Component store → Delete | DISM `/CheckHealth` → `/StartComponentCleanup` | Removes the superseded components Windows selects after the store passes the health check. |

DISM reports image health through its PowerShell result. The app reads the CBS log
entries appended during the current SFC verification. It requires completed evidence
before it reports a healthy result. The DISM detection summary identifies distinct
affected components when each finding includes a component identity.

First confirm repair using configured servicing sources with Windows Update access
disabled. If repair fails or problems remain, the app offers one retry with Windows
Update enabled when DISM can still attempt repair. Windows obtains the repair files
under the current servicing policy and performs the replacements. The app uses
Windows servicing throughout. A nonrepairable result requires a separate recovery
decision.

## Component store

Select the **Refresh** icon in the top-right corner of the **Component store**
card. The card shows the analysis outcome. The progress bar uses the DISM
percentage when available. The app lists package identities when the completed
CBS analysis accounts for the DISM package count. The analysis reports the size
of the store. A reclaimable byte estimate per package or cleanup option is
unavailable.

Select **Delete** and confirm. After the quick health check, DISM selects the
components to remove across the store. The **ResetBase** option removes all
superseded versions across the store. It requires a separate acknowledgement
because it prevents uninstalling currently installed update packages.

## Completion, interruption, and restart

The app records a pending repair verification in protected application state before
the first repair command. When a repair stops or the app or PC is interrupted, the
marker remains until a new diagnosis obtains a verdict or a repair is verified.
Open Repair to see the pending verification. Run **Diagnose** again before starting a
new repair. The app does not resume writes on startup.

Cancel during **Refresh** gives DISM up to five seconds to respond to Ctrl+C
and exit. If the interrupt fails or DISM stays open, the app terminates the
process tree it started and gives its output up to two seconds to drain.
Confirmed application close uses the same cancellation path. Windows can
continue work already handed to its shared servicing service.
During diagnosis or cleanup, Cancel stops the owned process tree. During an
active repair command, Cancel waits for Windows to finish the command and skips
the remaining steps. Normal application shutdown waits for that work to finish.
Completed native changes remain applied. Forced termination or power loss can
interrupt Windows servicing.

The app checks restart requirements before diagnosis, repair, and cleanup. A native
restart request stops subsequent commands. Restart Windows when requested, then
diagnose again. Phase results keep native error codes and output.

Windows writes detailed logs to these files.

- `%WINDIR%\Logs\DISM\dism.log`
- `%WINDIR%\Logs\CBS\CBS.log`

## Microsoft references

- [Repair a Windows image](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/repair-a-windows-image)
- [Repair-WindowsImage: structured health, source, LimitAccess and NoRestart](https://learn.microsoft.com/en-us/powershell/module/dism/repair-windowsimage)
- [Read corruption summaries in the CBS log](https://learn.microsoft.com/en-us/troubleshoot/windows-server/installing-updates-features-roles/fix-windows-update-errors#step-1-analyze-the-cbslog-file)
- [Configure a Windows repair source](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/configure-a-windows-repair-source)
- [Component-store analysis and actual size](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/determine-the-actual-size-of-the-winsxs-folder)
- [Component cleanup and ResetBase consequences](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/clean-up-the-winsxs-folder)
- [Microsoft's DISM-before-SFC repair sequence](https://support.microsoft.com/en-us/windows/experience/backup-recovery/using-system-file-checker-in-windows)
- [SFC verification and repair switches](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sfc)
- [Interpret the SFC entries in CBS.log](https://learn.microsoft.com/en-us/troubleshoot/windows-client/installing-updates-features-roles/analyze-sfc-program-log-file-entries)

## Validation

Infrastructure tests use fake servicing boundaries and isolated PowerShell workers
to verify process tree cancellation, including when a worker receives Ctrl+C
and stays open. The
presentation host runs the real view-model commands and page with simulated
reports; tests do not run DISM, SFC, native repairs or component cleanup.
Commands and domain filters are in the
[test guide](../../../../tests/README.md).
