# Tests

Run commands from the repository root. Use the Windows toolchain in the
[development guide](../docs/DEVELOPMENT.md#build-requirements). Native UI hosts
need cached NuGet packages. They use test data and simulate Windows interfaces.
Native UI hosts write their results under `build/`. Hosts with a dedicated
results directory use `build/test-results/<suite>/`.

## Main suites

```powershell
./extras/run-DeskMole-tests.ps1
```

The runner executes Core, Application, Infrastructure and integration suites,
saving TRX results under `build/test-results/<run ID>/`. It separately **builds**
UI tests under `build/ui-test-build/`. To execute the complete WinUI suite on
an interactive Windows desktop, run `./tests/run-startup-tests.ps1 -All`.
The native Startup host loads the UI test assembly and runs its facts and
inline theory rows on the WinUI dispatcher. It writes the result to
`build/startup-validation/winui-result.txt`. Without `-All`, the host runs
the focused startup checks and writes `startup-result.txt`.
Packaging uses `-UseExistingReleaseBuild` to compile UI tests against the Release
application already built under `build/`, preserving its binaries and reusing its
project outputs. Standalone runs keep the separate Debug build.
Failed test names, messages and stack traces from TRX are printed in the CI log.
`-SkipUITests` omits that build check; `-IntegrationOnly` runs only integration tests.

The network script fixture runs in a collection that does not overlap other
Infrastructure tests. Its noninteractive Windows PowerShell worker has a two-minute
deadline; a timeout terminates its process tree and reports captured output.
Process executor tests also run in a collection that does not overlap other
Infrastructure tests. The Ctrl+C fixture allows two minutes for PowerShell startup
and worker compilation. After the worker reports readiness, the test requests
cancellation and checks Ctrl+C delivery and process exit within 12 seconds.
WinGet deadline tests advance a controlled clock to check inactivity renewal and
expiration across output, error and progress channels without real-time delays.
Abandoned MSI mutex checks wait for native thread termination before inspecting ownership.
Update scheduling tests advance a controlled clock to check the startup delay,
daily interval and saved preferences. Script refresh tests verify that replacing
the shared sign-in script preserves the saved package selections.

Focused native UI runners share `Build-NativeTestHost.ps1` for MSBuild discovery,
cached NuGet restore and executable validation. Each runner owns its build location
and scenarios. `NUGET_PACKAGES` selects the cache; otherwise the user cache is used.
Startup and Software & Apps share `NativeTestCases` for fact/inline-data execution
and fixture disposal on the WinUI dispatcher.
The Software & Apps host checks the Recent and Hidden toolbar buttons at four
widths. Fake installation dates cover the 20-day boundary, unknown dates,
and the combination with search and hidden apps in the inventory views.
The application owns Windows App SDK runtime initialization for these hosts.
The Startup host opens Optimize, Control, and Customize from title-bar search.
It checks that settings discovery runs off the UI thread and that the UI
thread creates the setting view models.
It checks the heading-to-card spacing in those pages and Advanced Tools at
desktop and compact widths.
The Startup host checks Dashboard drive readings on navigation and Refresh.
It also checks the temperature card at three widths and uses fake sensors to
verify the highest reading, missing samples, and recovery.
It checks navigation from Internet to Stats and Saved Wi-Fi, including shell
Back from each page. The Network host checks that the two Internet header icons
stay on one row at compact and desktop widths. It checks their tooltips and
accessible names in English and Italian.
The Startup host verifies that Stats renders before it reads history and shows
the cached chart, capture time, and live traffic while Windows history loads.
The Network host checks history totals, cache preload from Internet, cached
rendering during refresh, a new read on reopening, and cancellation.
Infrastructure traffic tests check calendar boundaries and Windows request
batching. Cache tests reopen the saved file and check recovery and write order.
It also verifies that a failed telemetry sample clears the reading and the next
sample restores it. It checks exclusive Experimental Features selection,
separate cards, and rediscovery after a rejected change.
The Startup host checks column alignment, row density,
and the display of event log results at desktop and compact widths.
The Startup, Security, and Windows servicing hosts exercise
scan commands and full-width banners in Cleaner, Drivers, Security, Repair,
and File Recovery. These hosts check the trailing artwork alignment. The
Windows servicing host also checks live recoloring and preserved artwork alpha
in light and dark themes. The Startup host checks full-card volume selection,
drive capacity labels, scrolling results, and selection bar spacing at compact
and desktop widths. The Security
host checks the scan actions and category cards at compact and desktop widths.
The Windows servicing host checks the order of
options and statistics. It also scrolls through the affected component list at
compact and desktop widths and checks the report when no identities are available.
The host checks that repair progress hides the diagnosis card. It checks the SFC
switch and the Windows Update retry label, step count, and native percentage.
It checks both the model and the rendered progress bar before sending the
first retry percentage.
The servicing tests cover DISM-only execution, progress per step, outcomes, and
cancellation during both DISM and SFC repair with the verification marker retained.
The Popup host checks the right edge of switches in regular, expandable, and
child setting rows. It checks the Windows Settings prompt for a rejected Widgets
change. It checks the hover, pressed, disabled, and normal states of the Notch
tile in Extensions. It checks that background blur defaults to off, changes
on the open panel, and survives a reload. It checks that the expanded Notch
toolbar and idle Media player are centered. It checks that a cover replaces
the player icon when it arrives. It checks track details,
playback controls, and independent volume slider. It checks that the timeline
appears for a track with a duration. It also
checks Notch module switch alignment with and without a navigation column.
It checks the full viewport width and wheel navigation with one and multiple views.
The Calendar scenario uses simulated events to check the weekly strip, agenda,
the 90-day reminder lookup, calendar launch request and the six-row month layout.
The Screen time scenario checks app totals, the seven-day view, limit edits,
and a pending save during shutdown. Run the Infrastructure filter `FullyQualifiedName~ScreenTimeTests`
for local day boundaries, inactivity, case-insensitive reload and retention.
The Quick Settings scenario checks the single row of eight icons, tooltips,
accessible names, and links to Windows Settings.
The Sys info scenario checks the four rings, Windows volume sampling, and the
single network row below the rings. The
context-menu host uses an embedded executable icon to
check local extraction and the fallback for an unavailable icon.

## Focused checks

Build and packaging checks:

| Area | Command |
| --- | --- |
| Release platform selection, graph build/restore, build lock contention and cleanup, native build failures and environment restoration | `./tests/build-script.tests.ps1` |
| Build-date version, overrides and application metadata | `./tests/versioning.tests.ps1` |
| TRX diagnostics, failure detection and UI-build reuse | `./tests/test-runner.tests.ps1` |
| Signing decisions/paths, noninteractive options and temporary-file cleanup | `./tests/packaging.tests.ps1` |
| Release/Debug settings, runtime prerequisites and matching PDBs | `./tests/build-output.tests.ps1` (after publishing and exporting symbols; PowerShell 7) |
| UI suites against published assemblies/runtimes | `./tests/run-published-ui-tests.ps1 -Suite Startup` or `-Suite SoftwareApps` (after publishing) |
| Installer version, portable payload, license files, compiled resources, runtimes and languages | `./tests/packaged-payload.tests.ps1` (Windows Sandbox, after packaging) |

Native UI hosts:

| Area | Command |
| --- | --- |
| Internet speed test, network tuning, DNS and VPN controls, and Stats | `./tests/run-network-tests.ps1` |
| Security | `./tests/run-security-tests.ps1` |
| Context menus | `./tests/run-context-menu-tests.ps1` |
| Software & Apps, inventory updates and post-uninstall reconciliation | `./tests/run-software-apps-tests.ps1` |
| Autoruns inventory, inline registration details, startup controls and deletion, state indicators, app icons, and responsive layout | `./tests/run-autoruns-tests.ps1` |
| Task Manager live performance, hardware inventory, process search, sorting and responsive inspector, native file drops and confirmed process actions | `./tests/run-process-monitor-tests.ps1`. Add `-Cycles 24` to measure private bytes, managed memory, handles and cumulative CPU seconds during repeated tab changes. |
| Live navigation between Overview and File usage in the built x64 app | Close the app. In elevated Windows PowerShell, run `./tests/task-usage-smoke.ps1 -Cycles 24`. Use the English or Italian UI. Check private bytes, handle count and cumulative CPU seconds in `build/logs/task-usage-smoke.txt`. |
| SysMonitor preferences and widget scaling | `./tests/run-system-monitor-tests.ps1` |
| Windows servicing | `./tests/run-windows-status-tests.ps1` |
| Popups, technical details, Extensions tile layout, Preview and Notch | `./tests/run-popup-tests.ps1` |
| Topic journal and history | `./tests/run-journal-tests.ps1` |
| Startup, safe close/restart, widget shutdown, battery controls, update presentation, support links, backup/task ownership, environment drafts, window placement, Cleaner, Drivers, Disks, WIM, navigation and overview tile layout, saved Wi-Fi, settings and icons | `./tests/run-startup-tests.ps1` |

Windows PowerShell fixtures with fake OS boundaries:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./tests/security-scripts.tests.ps1
./tests/autoruns-storage.tests.ps1
```

## Test boundaries

Disk file tests use real temporary files and simulate Restart Manager at the
lock-session boundary. Recovery tests use in-memory NTFS, FAT and exFAT
fixtures. They check read-only listing, allocation-based quality, source-volume
staging, selected output, and cancellation without mounting a volume. Recycle
Bin fixtures check original Desktop paths, missing payloads, changed file
identities, and exclusion of raw index files. NTFS fixtures check data extents
with stale, reused, and changed extension records. The startup host checks
the Deep scan action, signature results, child folders, breadcrumb navigation,
Desktop shortcuts, quality filtering, and file health with a fake disk service.
Deep scan fixtures cover discovery without metadata on NTFS, FAT, and exFAT.
They check damaged signatures, allocation changes, duplicate ranges,
cancellation, and byte-for-byte restore. Sparse test volumes exercise the
larger scan limit and ZIP64 data offsets. The disk fixtures also check
document package classification and bound the read count for small files
found in one discovery block.

Registry service and context-menu tests exercise native `RegistryKey` APIs on
empty temporary hives opened with `RegLoadAppKey`. Each fixture owns its handles
and file. Context-menu notifications and hardware inventory use synthetic
providers. The default test runner can run with host registry writes denied.
`PowerSettingsQueryServiceTests` checks end of enumeration, Windows errors
and incomplete power GUIDs. Power-setting write tests simulate the native scheme operations, including Windows
errors during lookup, AC/DC writes and activation.
Lenovo charging tests simulate firmware inventory and driver requests. They cover
eligibility, the 80% and 100% settings, denied access, and mismatched readback.
HP tests verify legacy and current BIOS mode names. MSI tests check board and
firmware selection, WMI packages, and readback. Framework driver fixtures verify
the available choices and preservation of the existing minimum.
LG fixtures cover the active Platform Manager endpoint, the charge threshold,
and rejected or unconfirmed writes. Dynabook and Toshiba fixtures cover the
advertised Eco Charge Mode, BIOS permissions, and fresh readback.
Surface fixtures verify fixed-mode discovery, the native request bytes, rejected
and unconfirmed writes, and access errors.
Utility composition tests verify that `BatteryModelCatalog` selects the registered
provider and its setup route from Windows identity data. They also cover devices
that only have setup guidance and devices with no matching rule.
Driver fixtures check adapter selection, paired PC and board identities,
PCI and USB compatible model IDs, present-device filtering, BIOS notices
and publisher URL boundaries. The Startup
host checks that catalog-defined channel choices retain their saved values.
`SystemInfoProviderTests` and `HardwareMonitorSensorsTests` use synthetic inventory
and sensors to check classifications supplied by the hardware layer. The sensor
fixtures also check that one monitor cannot close during another monitor’s update.
Run `SystemMonitorTests` for sensor selection, Acer capability masks, and HP
numeric units. These checks use synthetic firmware data.
The Task Manager host exercises live Dashboard shutdown and Overview sampling
before it checks simulated sensor failures and file operations.
`HardwareIdentityTests` uses synthetic CPUID signatures and Windows system type
codes. For apphost property changes, evaluate `CETCompat` with MSBuild for x64
and x86, then verify the affected build outputs.
Configuration regressions verify policy cleanup against the private hive and
simulate Windows Update, theme and Explorer failures at the OS boundaries.
Update and WIM regressions use fake HTTP and ISO executors with disposable
fixtures for installer staging, answer-file bytes and media validation.

Registry defragmentation tests use synthetic exports and temporary hive files.
They cover approved roots, account mount lifetime, changed paths, damaged
exports, unchanged file sizes, partial outcomes, and retained backups.
Restart tests check pending requests and compare data against retained backups.

For an opt-in Windows integration check, build Release x64 under
`build/isolated`. Run `./tests/registry-hive-private.tests.ps1` in
PowerShell 7 with .NET 10 or later. Three temporary hives exercise
size reduction, data, backups and distinct key security descriptors.
Add `-SimulateRestart` in an elevated session to exercise active exports
and receipts for synthetic SYSTEM, SOFTWARE, .DEFAULT, NTUSER.DAT and
UsrClass.dat cases. Check the backup digest, data and permissions after
the simulated restart. The script simulates
the replacement request, file switch and boot identity. It does not queue
a real replacement, modify live hives or restart Windows.

Autounattend checks parse the assembled script with Windows PowerShell and verify
package and registry output, including byte values and definition-based bit writes.
Answer-file integration tests cover real catalogue settings and AC/DC values.
Core tests cover fractional display-unit truncation, and native WIM tests exercise
the image deletion commands. Package removal tests execute the generated servicing
logic with fake Windows cmdlets and verify preservation of saved sign-in selections.
The native Software & Apps and Startup hosts cover app removal reconciliation and
TimeMachine retention reset with fake providers.
The Software & Apps host checks Windows and external app imports with explicit
and missing selection flags.

Cleaner hard-link regressions use isolated files under the system temporary folder,
which must support local NTFS hard links. Workload timings report discovery,
inspection, verified backup and deletion separately; timings have no pass/fail threshold.

Published UI checks run a temporary copy of the production payload. The local
installer test requires Windows Sandbox. The guest runs
with networking and device redirection disabled, reads from read-only input
folders, and writes its result to a dedicated temporary host folder. The test
copies the guest log to `build/logs/PackagedPayload-Sandbox.log`.

GitHub Actions runs the installer test with Windows PowerShell in the fresh
`windows-2025` VM for the job. The `-GitHubHostedRunner` switch requires a
GitHub-hosted Windows runner.

See the [language-resource guide](../src/DeskMole.UI/Features/Common/Localization/README.md)
for translation coverage and format validation.

## Domain filters

For focused Infrastructure checks, set the project once and choose a filter below:

```powershell
$infrastructureTests = './tests/DeskMole.Infrastructure.Tests/DeskMole.Infrastructure.Tests.csproj'
dotnet test $infrastructureTests --filter 'FullyQualifiedName~PowerShellRunner'
```

Quote combined filters containing `|` in PowerShell.

| Area | Filter |
| --- | --- |
| WIM/ISO conversion, safe ISO replacement, setup commands and driver packages | `FullyQualifiedName~AdvancedTools` |
| Process cancellation and PowerShell validation | `FullyQualifiedName~ProcessExecutorTests\|FullyQualifiedName~PowerShellRunner` |
| Native uninstall ownership, WinGet deadlines and removal verification | `FullyQualifiedName~WindowsUninstallCommandSourceTests\|FullyQualifiedName~WindowsInstalledProgramSourceTests\|FullyQualifiedName~WinGetPackageInstallerTests\|FullyQualifiedName~ExternalAppUninstallServiceTests` |
| AppX account discovery and removal | `FullyQualifiedName~AppxPackageSourceTests\|FullyQualifiedName~WindowsAppxDeploymentTests\|FullyQualifiedName~ExternalAppUninstallServiceTests` |
| Discovery caching, invalidation, provider overlap and registry matching | `FullyQualifiedName~AppStatusDiscoveryServiceTests` |
| Portable-app account paths and unavailable folders | `FullyQualifiedName~PortableAppAccountTests` |
| Desktop/AppX icons, caching and registration matching | `FullyQualifiedName~AppIconResolverTests\|FullyQualifiedName~DesktopAppIconSourceTests\|FullyQualifiedName~WindowsInstalledProgramSourceTests` |
| Leftover discovery, MSI states, installation folders and recovery | `FullyQualifiedName~LeftoverServiceTests\|FullyQualifiedName~WindowsInstallerInventoryTests\|FullyQualifiedName~UninstallResidueServiceTests` |
| Cleaner discovery, backup/recovery and path checks | `FullyQualifiedName~Cleaner` |
| Registry hive analysis, account scope, lifecycle and Windows errors | `FullyQualifiedName~RegistryHiveCompactorTests\|FullyQualifiedName~CleanerAccountScopeTests\|FullyQualifiedName~WindowsCleanerRegistryHiveAccessTests\|FullyQualifiedName~CleanerRegistrySessionsTests` |
| Battery firmware, telemetry, OEM support, and utility registrations | `FullyQualifiedName~Utilities.Battery\|FullyQualifiedName~BatteryFirmwareTests\|FullyQualifiedName~UtilityCompositionTests` |
| Windows servicing and cancellation | `FullyQualifiedName~WindowsServicingTests\|FullyQualifiedName~ProcessExecutorTests\|FullyQualifiedName~DismProcessRunnerTests` |
| Optimize orchestration, fake native scripts and speed measurement | `FullyQualifiedName~OptimizationToolsServiceTests\|FullyQualifiedName~NetworkTuningTests\|FullyQualifiedName~InternetSpeedTestTests` |
| Stats history snapshots and Windows usage reads | `FullyQualifiedName~ConnectionHistoryCacheTests\|FullyQualifiedName~ConnectionTrafficServiceTests` |
| Security Windows boundary | `FullyQualifiedName~WindowsSecurityBackendTests` |
| Driver inventory, provider response fixtures, cache and package acquisition, and fake Windows Update scripts | `FullyQualifiedName~Drivers` |
| Autoruns | `FullyQualifiedName~Autorun` |
| Disk tools, deleted-file scanning, and selected recovery | `FullyQualifiedName~DiskToolsTests\|FullyQualifiedName~DiskRecoveryTests` |
| Process identity, native open files and folders, and exit of an owned process | `FullyQualifiedName~ProcessMonitorServiceTests\|FullyQualifiedName~ProcessPortsAndFilesTests` |
| Shared task ownership, queue progress and terminal output | `FullyQualifiedName~TaskProgressServiceTests` |
| Widgets writes, verification, restart and legacy policy cleanup | `FullyQualifiedName~SettingOperationExecutorTests\|FullyQualifiedName~PolicyCleanupServiceTests` |

To display the isolated 1,000-file workload timings and allocations:

```powershell
dotnet test $infrastructureTests --filter FullyQualifiedName~CleanerFilePerformanceTests --logger 'console;verbosity=detailed'
```

Other projects:

```powershell
# Configuration and preference queues
dotnet test ./tests/DeskMole.Application.Tests/DeskMole.Application.Tests.csproj
# Security scan authority
dotnet test ./tests/DeskMole.Core.Tests/DeskMole.Core.Tests.csproj --filter FullyQualifiedName~SecurityScanServiceTests
# Driver matching, package identity, source outcomes and removal protection
dotnet test ./tests/DeskMole.Core.Tests/DeskMole.Core.Tests.csproj --filter FullyQualifiedName~Drivers
# Language resources
dotnet test ./tests/DeskMole.IntegrationTests/DeskMole.IntegrationTests.csproj --filter FullyQualifiedName~Localization
# Check preset item types and resolve each setting ID in its feature
dotnet test ./tests/DeskMole.IntegrationTests/DeskMole.IntegrationTests.csproj --filter FullyQualifiedName~ConfigSchemaValidationTests
# Preview file and folder metadata, text, Office packages and path checks
dotnet test ./tests/DeskMole.IntegrationTests/DeskMole.IntegrationTests.csproj --filter FullyQualifiedName~FilePreview
```

The startup host covers Drivers preferences, separate download and removal
selection, the driver list in **View details**, task cancellation, and license
review after selecting a package to download. It also checks the combined
candidate list and the pending marker at desktop and compact widths.
The host checks that source notices appear in the source row details and that
inventory notices and removal errors remain visible on the page.
Infrastructure tests run the driver script fixtures in Windows PowerShell with
owned temporary directories and fake Windows boundaries. The Windows Update
fixture checks metadata scans and exact-revision acquisition. The inventory
fixture checks batched PnP reads, incomplete binding evidence, and package
sizing for result rows and selected removals. The Infrastructure Drivers filter
also checks that Microsoft Catalog lookups overlap and results keep their order.
It covers inventories with more than 12 IDs, UEFI resources, Acer BIOS rows,
Intel product pages, Killer variants, throttled Microsoft searches and request timeouts.
The Core Drivers filter checks automatic and manual selection, BIOS version
reporting, UEFI version comparisons, stale results,
numeric version ordering, NVIDIA channels and source references. It checks
Microsoft file identity when size or version is missing.

```powershell
dotnet test $infrastructureTests --filter 'FullyQualifiedName~UpdateScript_SearchesWithoutDownloads|FullyQualifiedName~InventoryScript_MeasuresPackagesNeededForScanResultsOrRemoval'
```


`network-tuning-scripts.tests.ps1` is a worker invoked by `NetworkTuningTests`;
its payload is supplied by that suite.

## Preview desktop checks

Use an installed or portable build for these checks. See the
[Preview guide](../docs/PREVIEW.md) for controls and supported formats.

1. Turn on **Preview with Space**. Verify that the popup stays closed until
   you select a local file and press **Space**. Minimize the main window.
   Verify that the popup opens on the first press. Press **Esc** to close it.
2. Select a File Explorer folder with subfolders. Open its preview.
   Compare size and counts with Windows **Properties**. Open **Folder
   contents** to verify the direct entries.
   Repeat with a large folder. Select a mix of files and folders and press
   **Space**. Verify that one popup opens and that **Previous item** and
   **Next item** keep the position and preview content in sync. Move away
   from the large folder while its preview loads. Verify that the next
   item stays visible when the folder scan stops.
3. Open previews for Unicode text, a DOCX, a two-page PDF, a PNG, and an audio
   file. Verify the content, PDF page controls, and playback. Verify the
   result for a shortcut to the text file, a broken shortcut, and an
   Internet shortcut.
4. Switch File Explorer tabs. Select a different file and open its preview.
   Verify that the popup shows the file from the active tab. Verify that
   **Space** still works in search, the address bar, a rename field, and a
   text editor.
5. Turn off **Preview with Space**. Verify that **Space** does not open the
   popup. Turn the same switch on. Verify that the popup opens again.
6. Run DeskMole with administrator permissions. Verify both Preview
   switches from the desktop account. Verify background activation at
   sign-in. Verify that the background Preview process exits during an
   update. Repeat for both installation types.
