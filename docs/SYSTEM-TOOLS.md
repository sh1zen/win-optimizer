# Manage Windows startup, processes, and system health

Open **Control** for startup and system configuration tools. Open **Task Manager**
for process monitoring. Test mode and configuration review block changes to
environment variables, the hosts file, and battery firmware. These changes
require the applicable Windows or firmware permissions.

## Edit environment variables

Open **Environment variables editor**. Use the list or text view to edit user
or system variables. You can change the order of the entries in `PATH`.
Select **Save** to apply the changes.

The editor saves values without expansion. User edits apply to the signed-in
account, also when you run the app with another administrator's credentials.
Restart affected programs to use the new values.

Before a refresh or scope change, the editor asks what to do with unsaved
edits. If the editor cannot read the new scope, it keeps the current draft.

## Edit the hosts file

Open **Hosts File Editor**. Use the list or text mode to edit IPv4 or IPv6
mappings, aliases, comments, and switches. Select **Save changes** to apply
the edits.

The editor validates the draft, checks for external changes, and verifies a
backup. It preserves the file encoding and permissions. Use **Undo last save**
to restore the previous version through the same checks.

## Set a battery charge limit

For a single battery, the charge display uses the Windows system percentage
when available. Otherwise, it uses the battery inventory estimate.

Open **Battery charge limit** and choose **Stop charging at**. The list includes
60%, 70%, and 90% when supported. On compatible Dell firmware, use **Resume charging**
to pick a fixed battery level, restart 10 or 20 percentage points below the
stop limit, or use **Soonest supported** for the highest restart threshold the
firmware accepts. The available choices depend on the selected stop limit. For a 100%
stop limit, choose **100% (Standard charging)** to use the firmware's normal charging
behavior when that mode is available.

Select **Apply limit** to write the settings. The page displays the confirmed
firmware values and available health, capacity, and power measurements. Open the
page again after reconnecting AC power to check whether charging has stopped. If
the battery is still charging above the reported limit, the page shows a warning
and links to the manufacturer's instructions. Choose **80%** to limit charging
and **100%** to restore full charging when the device offers those choices.
Compatible LG laptops offer both choices through LG Platform Manager.
Compatible Dynabook and Toshiba laptops offer **80%** through BIOS Eco Charge Mode.
Compatible Surface devices offer **80%** when the battery driver reports fixed
charge mode. Use the Surface app to return to adaptive charging.
Compatible MSI models also offer 60%. **Resume charging** displays
**Firmware-controlled** when the device manages the restart threshold.

Support depends on the device, firmware, and drivers. See
[battery support and firmware requirements](../src/WinOptimizer.Infrastructure/Features/Utilities/README.md).
On a compatible Samsung Galaxy Book, use the battery protection controls in
[Samsung Settings or Book Settings](https://www.samsung.com/us/support/troubleshoot/TSG10001493/).

## Manage startup entries

Open **Autorun management** to see user, shared, and system startup entries.
Select an entry and use its state switch to confirm a supported change. See
[startup sources, permissions, and Microsoft Autorunsc](../src/WinOptimizer.Infrastructure/Features/Management/AUTORUNS.md).

To open the app at sign-in, see
[Start win-optimizer at sign-in](GETTING-STARTED.md#start-win-optimizer-at-sign-in).

## Task Manager

Open **Task Manager** below **TimeMachine** in the sidebar.

- Use **Overview** to view live CPU, memory, storage, network and GPU charts
  above the process list. Search and sort the list as you work. The adjacent
  system panel shows local hardware and switches to process details when you
  select a row. GPU usage shows engine load. If storage throughput is missing,
  the app checks Windows for the combined read and write rate per physical disk.
- Use **File usage** to find processes that have a local file or folder open.
  Drop a local file or folder from File Explorer onto the drop area above the
  results. You can also choose **Select file** or **Select folder**.
  The selected name and full path appear above the results. Select **Refresh**
  beside the path to check again. Each row shows the process name, ID and
  matching handle count. For a folder, select the path in a row to view and
  copy all matching paths. A row omits the path if it matches only the selected
  item.

Select **End task** on an eligible result to stop that process. Save your work
before you confirm. Task Manager checks the results again after the process
exits. Protected processes and files opened through another path can be
absent from the results.

### Monitor processes

Use the process list on **Overview** to see the process tree, CPU, memory, I/O, process
details, and TCP or UDP ports. The list refreshes automatically while the tab
is open. **Bytes read** and **Bytes written** show totals for the process
lifetime. **Network** shows bytes recorded by the selected process's traffic
capture. Scroll the table horizontally to reach all columns in a narrow window.
Type in the search box or choose a sort order to update the list immediately.
Each row shows the executable icon when available
or a generic app icon. Select a process, then use the refresh icon in the
upper-right corner of the details panel to update its metadata and ports.
Select **Open files** to list the process's open files and directories.
The list refreshes when you return to the tab or select another process while
the tab is open. Windows permissions determine which processes you can
inspect.

See [process measurements and permissions](../src/WinOptimizer.Infrastructure/Features/Management/PROCESS-MONITOR.md)
for sort options, open-file queries, and network traffic.

## Diagnose and repair Windows

Open **Repair** in the sidebar and select **Diagnose** for a full diagnosis.
Follow each phase in the progress card on **Results**. The report appears on
the same page at completion. It summarizes the outcome and shows the next step.
The report shows the component identities that Windows provides in a scrollable
list below the count. If Windows cannot identify every affected component, the
report shows the number of detected problems. The analysis can also show the
component store size and whether Windows recommends cleanup.
Cancelling returns to the overview and shows a notification once the operation
stops. Windows keeps the changes made by completed commands.
Use **Repair** in a report that recommends it. In the confirmation, leave SFC
on to repair and verify protected system files after DISM. Turn it off to run
DISM only. The progress card replaces the diagnosis report during repair.
It shows the current step and the percentage that DISM or SFC reports for it.
The bar animates while it waits for a percentage. If you allow the retry through
Windows Update, the card identifies the new attempt.
The repair report appears when the operation finishes.
Use **Cancel** to interrupt the active repair phase and skip the remaining phases.
Run **Diagnose** again before starting another repair.
Return to the overview to run **Diagnose** again or reopen the latest report.
Repair and component cleanup require confirmation. Select the **Info** icon
next to the page title for requirements, log locations, and Microsoft's repair guidance.
See [Windows servicing operations](../src/WinOptimizer.Infrastructure/Features/Management/README.md)
for repair sources, restart restrictions, ResetBase, and cancellation.
