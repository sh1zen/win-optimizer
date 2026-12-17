# Process monitor

Open **Task Manager → Overview**. Live performance charts sit above the process
list. The inspector shows local hardware until you select a process.
The list samples automatically while visible. Search by process name, PID
or executable path. Search and sort changes
apply immediately to the latest sample. Click a heading to sort the flat list.
Click the same heading again to reverse the direction. An arrow marks the
active order. Measurements start largest-first. Names and PIDs start ascending.
Unavailable measurements stay last, with name and process identity
breaking ties. Live updates and search retain the selected order and process.
Choose **Process tree** in the order selector to restore the hierarchy and its
expanded/collapsed branches. Numeric headings are centered in their columns.
Numeric values align to the right. CPU bars stay
within the CPU column. Rows show executable artwork when Windows provides it.
**Bytes read** and **Bytes written** are cumulative process I/O counters. They
include file, device, and network operations. **Network** sums sent and received
bytes from the selected process's explicit TCP/UDP capture. A dash indicates
an unavailable measurement. Scroll the table horizontally in a narrow window.
Rows with unavailable artwork show a generic app icon. Select a row for
details, ports, open-file references and explicitly started traffic observation.
Use the refresh icon in the inspector header to read the selected process's
metadata and ports again. The inspector shows each distinct warning once.
Each sample reuses one executable-path buffer. The endpoint reader returns
its temporary buffers after parsing the selected process's entries. The port
rows stay in place when the endpoint data is unchanged.
The monitor observes processes; it does not terminate/suspend them or close handles.

## Task Manager file usage

The Overview samples CPU, physical memory, and active adapter rates about once
per second. The same sampler reads available storage and GPU sensors from
LibreHardwareMonitor. The cards chart the highest reported storage throughput
and GPU load, with the contributing sensor named on each card. Network plots
show separate download and upload traces. Each chart retains up to 60 samples
for the current visit. A missing reading leaves a gap. The process list samples
separately about every two seconds. Leaving Overview ends both sessions.

The **File usage** tab starts one local scan when the user selects or drops a
file or folder, or refreshes the current path. The page keeps the drop area
and selected path above the scrolling results. WinUI storage items and native
shell file drops use the same path selection and scan. The native handler
converts the drop point to XAML coordinates before it checks the drop area.
The scan validates the local drive
path and rejects reparse points. For a single file, the worker queries Windows
for process IDs with `FileProcessIdsUsingFileInformation`. It closes the query
handle and checks each candidate's snapshot for matching paths. If the file
system cannot supply the list, the worker checks all accessible processes.
Folder scans also check all accessible processes. Folder matches
include its descendants and use a directory boundary. Each row shows the
process ID and handle count. If a process has matching descendants, select
the path in its row to see all distinct full paths from the snapshot.
The counters include
walked handles, processes that could not be inspected and unavailable file
paths. A scan can miss protected processes, aliases and files with no open
file handle. Navigation cancels the worker. The scan is limited to 25 seconds.

**End task** requires confirmation and Normal mode. The service opens one
handle for the selected PID, verifies its creation time on that handle and
rejects critical processes. It also excludes win-optimizer, service-session
processes and processes from other user sessions. After Windows confirms the
exit, the page refreshes the current path.

## Measurements and coverage

- A process identity includes PID and Windows creation time. The service checks
  that identity around selected-process reads and capture. Reused PIDs cannot
  inherit a previous process's details or traffic. Exited selections retain dated
  snapshots and disable new queries.
- CPU uses cumulative kernel/user time over the measured sampling interval,
  normalized by all logical processors. The first sample, inaccessible counters,
  resets and gaps over ten seconds show an unavailable rate. Working set and
  private bytes are separate measurements. I/O rates are general process I/O;
  they include sources other than disk and are not network totals.
- Command line and owner come from a selected-process WMI query; description and
  publisher are executable version metadata, not verified digital signatures.
  Protected/system processes remain visible with diagnostics and unknown values.
- Ports use IP Helper's owning-PID TCP/UDP tables for IPv4 and IPv6. TCP includes
  state and remote endpoint; a UDP binding has no remote peer in those tables.
  Ports refresh while selected. No DNS lookups are performed.
- The **Open files** tab takes a dated snapshot of open files and directories
  each time you open it or select another process while it is visible.
  The query uses the app's built-in reader. Windows
  access restrictions can limit coverage. The list excludes pipes, device
  endpoints, and memory-mapped images without an open file handle.

## Observed traffic

**Start observation** requires administrator rights and creates one uniquely named,
owned real-time ETW session through Microsoft TraceEvent. Typed TCP/UDP
send/receive events cover IPv4 and IPv6; TraceEvent uses the event payload's process
identity. Event sizes aggregate by protocol and remote IP for the selected process
from that observation's start. This is observed transport traffic, not retained
Windows history, interface wire-byte accounting or traffic from before observation.
Retransmit/copy events are not separately added.

Local adapter addresses identify the remote endpoint and refresh during observation.
Ambiguous tuples are counted as unattributed; they never invent a remote host.
Same-address loopback tuples remain attributable. Distinct local addresses on a
local-to-local connection may be ambiguous. Up to 4096 remote-IP/protocol pairs are
retained; extra events contribute to the visible capacity/unattributed indication.
The page reports ETW session lost-event counts (or unavailable), attribution gaps
and capture failures. A zero observed total does not establish complete coverage.

No packet payloads or ETL files are collected. Totals stay in bounded application
memory. Stop, selection change, page navigation and shutdown dispose the owned
session; shutdown drains pending native queries. Other applications' sessions are
not stopped. Process-lifetime validation before and after reads prevents publishing
new events after identity loss; the last validated snapshot remains available.

## Native file snapshots

The [script runner](../../../../ARCHITECTURE.md#extension-control-and-repair)
launches the embedded `Read-ProcessFiles.ps1` worker with the process ID and
creation time. The worker checks the process lifetime, walks a Windows process
snapshot, and resolves paths through temporary copies of file handles.
Windows PowerShell compiles the worker against .NET Framework. The worker owns
each native process handle through a safe handle that calls `CloseHandle`.
The worker closes its own handles and leaves the target handles open. The
service rechecks the lifetime before publishing the results.
The query has a 15-second deadline. Windows may omit paths for handles that
close during the query or cannot be inspected. The snapshot reports unavailable
paths and returns an error if acquisition fails.

## Validation

- Core: `ProcessMetricTests` covers baselines, rates and process-parent graphs.
- Infrastructure: `ProcessMonitorServiceTests`, `ProcessTrafficLedgerTests`,
  `ProcessPortsAndFilesTests` and `ManagementPowerShellRunnerTests` exercise fake
  OS boundaries, native table bytes, session lifetime and authenticated
  embedded script composition. An owned temporary file tests native open-file
  acquisition and stale process identity rejection.
- The [native UI suite](../../../../tests/README.md#focused-checks) builds the actual WinUI page and runs
  view-model cases plus EN/IT, light/dark, three widths, all four tabs and short
  windows. It checks the placement of executable and fallback icons in the tree.
  It also checks the refresh action, position, tooltip, and accessible name in
  the inspector header. It also checks that each visit to **Open files** starts
  one query. The suite uses synthetic process, icon, file and network data.

Native acquisition, protected-process coverage and ETW availability depend on the
Windows host and privileges and require integration verification on that host.

## Microsoft references

- [Process snapshot capture](https://learn.microsoft.com/en-us/windows/win32/api/processsnapshot/nf-processsnapshot-psscapturesnapshot)
- [File path from an open handle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)
- [TraceEvent source and documentation](https://github.com/microsoft/perfview/tree/main/src/TraceEvent)
- [TCP/IP ETW provider](https://learn.microsoft.com/en-us/windows/win32/etw/tcpip)
- [Owning-PID TCP tables](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedtcptable)
- [Owning-PID UDP tables](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedudptable)
