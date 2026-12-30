# Architecture

Use the [getting started guide](docs/GETTING-STARTED.md) to install and use the
app. This document describes the components that own data and operations.
Feature references describe local rules and Windows interfaces.

## Project boundaries

| Project | Owns | Project dependencies |
| --- | --- | --- |
| `DeskMole.Core` | Domain models, catalogues, state, contracts and domain services such as Cleaner and driver classification | None |
| `DeskMole.Application` | Configuration presets/load/export/execution/review, uninstall orchestration, background update scheduling and preference save queues | Core |
| `DeskMole.Infrastructure` | Windows APIs/processes, setting handlers, app discovery/removal, persistence and hardware access | Core, WindowsPackageManager.Interop |
| `DeskMole.UI` | WinUI pages, controls, view models, navigation and desktop adapters | Core, Application, Infrastructure |
| `WindowsPackageManager.Interop` | WinGet WinRT projections, metadata and COM factories | None |

`CompositionRoot` calls `AddInfrastructureServices`, `AddApplicationServices` and
`AddUIServices`. Application and Infrastructure do not reference each other or UI.
Infrastructure's `AddSettingServices` registers application/discovery dispatchers
and their handlers; the power interface and handler share one singleton.

Test hosts, boundaries and commands are in the [test guide](tests/README.md).

## Build configuration

| Owner | Responsibility |
| --- | --- |
| Project manifests | Frameworks, dependencies and x86 and x64 application runtime selection |
| `global.json` | Shared .NET SDK selection for local builds and CI |
| `Directory.Build.props` | Output roots, `DeskMoleBuildRoot`, shared Windows projection version and WinRT metadata selection |
| `Directory.Build.targets` | Release symbol-copy policy and compiler PDB output groups |
| `Version.props` | Shared date-version defaults, validation and application metadata |
| `build.ps1` / `extras/Resolve-MSBuild.ps1` | Local build entry point, exclusive output-directory lock and Visual Studio discovery |
| UI publish targets | Runtime payload, compiled XAML resource index and distribution license files |
| `extras/build-and-package.ps1` | Dependency refresh, build/test/publish orchestration, symbol export, signing and installer inputs |
| `extras/DeskMole.Installer.iss` | Installed payload, regular/portable integration and uninstallation |
| `build-installer.yml` / `release.yml` | Release builds for x86 and x64, x64 installer validation and tag-triggered publication |
| `CHANGELOG.md` | Curated release notes |
| `THIRD-PARTY-NOTICES.txt` | Dependency versions, component attribution and license notices |

`build.ps1` holds an exclusive, delete-on-close file handle per build root while
running MSBuild and validating its output. Build/restore use MSBuild's static graph.
The default build roots are `build/` for x64 and `build/x86/` for x86.
Packaging resolves one version for the x64 installer, refreshes
bundled dependencies, builds Release, runs checks and publishes with `NoBuild=true`.
Its UI compilation check reuses Release project outputs. Symbols are exported
before signing. Application signing uses the published dependency manifest to
select project assemblies and includes the application and companion hosts.
Inno Setup signs the installer and its generated executables. Packaging verifies
the embedded signatures before accepting the selected signed outputs.
Installer compilation cleans its unique temporary inputs on every exit.
The WinUI project excludes Mono's native assets from the Windows payload.
LibreHardwareMonitor uses the Windows hardware path on this target.
The packaged installer test runs in the disposable GitHub-hosted Windows VM in
CI and uses Windows Sandbox for local development.
See the [development guide](docs/DEVELOPMENT.md) for build commands, output
paths, and release instructions. See the [test guide](tests/README.md) for
validation commands.

## Startup, navigation and lifetime

`App` builds the service host on a worker while the UI thread creates
`MainWindow` and `StartupLoadingView`. It waits for the host before initializing
protected storage. The loader and shell use one native window.
`WindowSizeManager` restores placement from the startup snapshot before activation.
The loader and shell share extended title-bar geometry. `App` uses one preference
snapshot for language, theme, window placement, sidebar and accent.
It applies each before its first presentation. The shell uses `AppCanvasBrush`
for its solid, theme-aware background. It groups title bar size changes
into one update of the clickable regions on the dispatcher.
At 100% zoom, the grid stretches the content to the viewport. At higher zoom
levels, `UiZoomManager` scales the content and adjusts its layout size.
`LocalizationService` defers the initial catalogue read until the first lookup.
It shares the first English catalogue with the fallback lookup.
`SettingsViewModel` loads language options on a worker thread alongside
the other preferences and refreshes the selection when the options arrive.
`SoftwareAppsViewModel` restores list
presentation separately from inventory discovery.

`LogService.StartLogAsync` owns shared diagnostic initialization and its writer.
UI's `StartupOrchestrator` owns shell setup, deferred inventory and the initial
configuration backup; `StartupUiCoordinator` owns first-frame navigation/readiness.
It opens `DashboardPage` before starting deferred Windows Apps inventory and backup.
The Dashboard reads Windows drive capacity on each visit and reuses a complete
device summary for up to 30 seconds. Refresh explicitly requests all summary
categories. A failed read clears the affected values and shows a warning. CPU,
memory, and temperature sampling runs while the page is visible and resumes
after a failed sample.
The Bench quick action opens `BenchmarkPage` in the shell journal under Dashboard.
`BenchmarkViewModel` owns the displayed results, test sequence, and cancellation from the page.
Infrastructure's `WindowsBenchmarkService` reuses the system inventory, reads CPU and
graphics metadata, and runs bounded workloads off the UI thread. Disk writes use an
exclusive delete-on-close file on a validated fixed volume.
The GPU test resolves the chosen DXGI adapter by its local identifier and uses
Direct3D 11 timestamp queries to time bounded batches of FP32 shader work.
The Software & Apps page initializes its tabs when visited.
The settings catalogue overlaps the power compatibility checks with construction
of the other features, and publishes all completed snapshots in catalogue order.
`WindowsAppsViewModel` shares its load task. Infrastructure's `AppStatusDiscoveryService`
combines package/component evidence. `WindowsComponentStatusSource` reads capabilities
and features in one serialized DISM session, with a separate deadline per query.
AppX metadata reuses fresh registrations from the same account when available;
the installation detection cache retains package names.
AppX artwork inventory reads lower-priority account scopes only for unresolved
names. The resolver overlaps logo reads and publishes cache entries in list order.
The initial backup follows inventory loading. Startup records completion only if
the export succeeds within its 30-second wait. Failed or timed-out attempts retry
on the next launch; timed-out exports continue with later failures logged.

`NavigationRouter` maps details to owning sections. The main Frame owns the journal;
nested frames render content. `PageFadeTransition` animates the shell frame's opacity
after navigation commits and honors the Windows animation setting.
Settings owns transient subscriptions and category
navigation. `ApplicationCloseService` obtains consent before the shutdown hook drains
operations and preference writes, then waits for the captured task to release its
resources. Closing the main window exits the shell. Updates first drain the Preview
and desktop widget companions, then launch the installer and exit the shell.

Application's `BackgroundUpdateCheckService` owns persistent daily update
scheduling. It waits 30 seconds at startup and saves the UTC attempt time before
running the enabled checks. `RemovalScriptUpdateService` refreshes the shared
sign-in script under the same lock used for saving removal selections.
Infrastructure's `VersionService` owns release lookup and installer acquisition.
The scheduler reports successful release lookups to `UpdateCheckViewModel`, which
owns UI dispatch, cancellation, the title-bar summary and update notification state.
`UpdateToast` presents that state over the shell and dismisses the up-to-date notice.
`ScanCancellationPresentation` displays stopped scan notices over the shell and
returns an active interrupted review to its originating page, pruning the review
entry from the navigation history. View models publish once their scan stops.
Release lookup failures propagate to the manual check's error presentation.
`VersionService` pins the installer download to the tag that supplies its
GitHub SHA-256 digest. It reports transfer progress when the response gives the
installer size. `UpdateCheckViewModel` provides the percentage to the circular
indicator in `UpdateToast`. The service verifies the staged file against the
digest and validates its executable structure before making it available for
relaunch.

## Configuration and application mode

Core's `ConfigurationItem` defines `.deskmole` records. Application owns
presets and load/export/execution/review through its configuration services.
UI adapters supply app selections, pickers, dialogs and overlays.
Imports select Windows and external apps for removal only when the matching
record sets `IsSelected` to `true`.
Configuration loading decodes file, backup and embedded inputs from streams.
It preserves byte-order mark handling and validates the schema before review.
Direct and reviewed imports use the same executor for settings results, verified
Windows Apps removal outcomes and shell refresh after writes. A completed import
can start the separately selected external-app removal.
Configuration application and answer-file generation skip settings that have no
definition in the current catalogue.
`FeatureConfigurationSnapshot` collects and groups discovered state for configuration
and answer-file exports; each exporter owns its item format.
Exports use interpreted state without the per-device registry reads needed by UI tooltips.
The answer-file generator reads the active power plan for AC or DC values that
still need system evidence after resolving the configuration.
Its registry command emitter formats toggle and selection writes, including
individual binary bytes and bits. Definition-based toggles use the selected state
for bit writes. Captured values supply their own bit state.
`SelectedAppsProvider` initializes the Windows Apps list and supplies its current
selection to Autounattend and the WIM workflow.
`WindowsAppConfigurationMapper` owns record projection for exports, WIM and
Autounattend, including localized names and AppX/capability/feature precedence.

Core's singleton `ConfigReviewService` owns application mode, review differences,
Test-mode drafts (`Builder`) and typed `BuilderEdit` snapshots. Infrastructure aliases
its mode/review/diff/badge interfaces to that instance. `SettingViewModelFactory`
restores drafts; setting view models retain their presentation baselines.
System-operation reservations prevent real writes from overlapping Test mode.
The power-plan deletion command holds a reservation through deletion and list refresh.
Exit restores presentation before clearing drafts; Apply captures edits, exits the
mode and invokes normal configuration execution. Failed/cancelled exports retain drafts.

`BuildVersionGate` owns Windows setting compatibility and message tokens, shared by
import checking, filtering, catalogue decoration and feature recommendations.
Restore calls `ConfigurationService.ImportConfigurationAsync` to apply the
selected import options directly. The separate review workflow starts through
`IConfigReviewOrchestrationService.EnterReviewModeAsync`. Restore does not
start that workflow.
`ConfigActionSelection` owns action-only sections for direct and reviewed imports.
`ConfigReviewOrchestrationService` selects sections as it filters approved items.
`ConfigImportBatch` manages the overlay, import flags and change history batch
for direct and reviewed imports.
The executor translates approved Taskbar and Start Menu cleanup into a single
action per feature. The settings bridge handles the results of imported writes and
routes wallpaper-only requests through the theme handler using the current theme.
The registered special handler owns each setting's apply result. Windows Defaults
clears individual catalogue-owned policy values through the registry service.
`WimUtilViewModel` coordinates its steps; Infrastructure owns image/ISO operations
and UI owns wizard presentation and file pickers. Its XML step uses the local
Autounattend generator or a user-selected answer file; `WimCustomizationService`
reads the complete answer-file XML with a forward-only reader and copies its
original bytes and selected drivers into the
extracted media. `WindowsSetupMedia` shares required-file validation between
extraction and selection of existing media. Extraction owns the ISO mount through
drive lookup and cleanup and verifies dismount before reporting completion.
The DISM progress runner reports live lines and uses the process executor's
captured streams for the final command output.
Step completion is bound to media revisions, input/output paths and the current
attempt. Extraction rejects sources inside the workspace and invalidates dependent
steps before replacing media. XML, driver and image edits invalidate ISO evidence;
asynchronous results publish only for their captured media revision.
WIM and ESD deletion share one confirmation, media invalidation and format refresh
flow in the image-format view model.
`IsoService` owns a temporary ISO beside the destination, validates it and publishes
through atomic replacement or a move. Failure or cancellation cleans the temporary
artifact and preserves the existing destination.
Task owners use `CompleteOwnedTask` with their captured cancellation source.
Progress callbacks bind to the task active at creation and discard updates after
completion or replacement, including parallel-script slots.
`WimImageService` exports every edition and verifies the destination inventory before
replacing the source. `DriverCategorizer` stages complete driver packages and rolls back its own copies on failure or cancellation. It excludes the media tree from discovery and payload enumeration.
`WimCustomizationService` integrates a returning driver script with existing
`SetupComplete.cmd` commands. Cancellation stops owned processes and retains verified output.

## Settings and presentation

`SettingsViewModel` owns categories, search and reset scope. Application's
`PreferenceSaveQueue<T>` orders snapshots; feature owners validate values and
Infrastructure's `UserPreferencesService` persists typed JSON. Shared preference
owners synchronize sidebar, color, updates and extension consumers.
Its atomic field-update operation owns read/merge/write synchronization;
`WindowSizeManager` submits only its five placement fields.

Optimize/Customize share `SectionPageView`, `BaseSettingsFeatureViewModel` and
`SettingsLoadingService`. During page load, the service reads Windows settings
on a worker thread and creates view models on the UI thread.
`PowerSettingsQueryService` stops a native enumeration on the first Windows
error or incomplete GUID. It logs the failure and leaves failed plan reads uncached.
Core defines the ordered setting factories in
`FeatureDefinitions.SettingProviders`. The registry and catalogue tests use
the same factories. Each factory creates its group on demand.
`CompatibleSettingsRegistry` prepares the catalogue on a worker before the
shell opens Dashboard. It owns filtered/authoring
snapshots and an ID-to-definition/owner index. `ComboBoxValueResolver` matches
observations to catalogue options; `ComboBoxResolver` adds discovery/index access.
`SystemSettingsDiscoveryService` queries scheduled task states through one scheduler
session per discovery batch, retaining each setting's independent result.
Setting application commits a preset selection after its compatible children
succeed. Partial writes publish observed state to the setting view model.
`IPowerSchemeOperations` supplies native Windows results to the power settings applier.
Core's `PowerSettingUnits` defines the scale between display and stored values.
Configuration import, native application, recommendation resolution and setting
controls use that scale. Catalogue toggle resolution and numeric badges share
`SettingValueComparison` to match observed values with recommendations and defaults.
The Windows 11 Widgets switch uses the current user's `TaskbarDa` value.
The setting executor verifies a changed value before restarting Explorer.
If Windows rejects the change, the direct switch offers Windows Taskbar settings.
The Taskbar page reads the preference again when the window regains focus.
Windows Defaults cleanup still covers both legacy Widgets policy values.
`SettingTemplates` aligns the input edge across regular, expanded, and child
cards. Compact cards can place wide inputs below their text along the same edge.
`TooltipDataService` owns technical-detail eligibility and metadata snapshots;
`TechnicalDetailsButton` and `TechnicalDetailsManager` own their presentation/lifetime.

`ContextMenuViewModel` owns program groups and filtering. `ProgramIconSource`
loads local artwork with bounded concurrency through `DesktopAppIconSource` and
creates WinUI images on the dispatcher. `ContextMenuService` owns guarded operations
and inventory authority; `WindowsContextMenuStore` owns registry scopes, reversible
registration edits and readback.

`NetworkOptimizationViewModel` and `FeatureOptimizationViewModel` use
`OptimizationToolsService` for guarded native/settings operations. Core's
`NetworkTuningCatalog` owns control IDs, source/write parameters, constraints and suggestions,
including the machine policy for Delivery Optimization background bandwidth.
`NetworkTuningOriginalStore` saves each first available value under the protected
machine state directory. The service supplies it alongside live Windows readback.
The Network card summarizes TCP auto-tuning and RSS from the same readback used
by the individual editors in Network settings.
The view model combines search with a comparison of the live value and the
displayed suggestion. A setting without a fixed suggestion uses its saved original.
The [network guide](src/DeskMole.Infrastructure/Features/Optimize/README.md)
defines their boundary formats. The Internet page uses `IInternetSpeedTest` for
explicit, cancellable measurements. `CloudflareInternetSpeedTest` owns HTTPS
probes, payload limits and timing. The view model keeps the two latest successful
results in memory for comparison. The Internet page also uses `IConnectionService`
for Windows VPN inventory and settings navigation. Its DNS control uses
`ICompatibleSettingsRegistry` and `ISettingApplicationService` for the existing
`gaming-dns-server` setting. The Internet page opens `ConnectionPage` from
**Stats** and `SavedWifiPage` from **Saved Wi-Fi passwords**. Both pages use the
shell journal for Back navigation and retain Internet as the selected sidebar
section. Feature actions use `ISettingApplicationService` and
`ISystemSettingsDiscoveryService`.

| Shared owner | Responsibility |
| --- | --- |
| `PageHeader`, `NavigationCard`, `PageStyles.xaml` | Shared card, segmented control and page layout styles. Navigation cards support row and tile layouts. |
| `UniformWrapPanel` | Adapts the number of columns to the available width. Catalog tiles have equal heights and 12-DIP gaps. |
| `InteractiveSurfaceResources.xaml` | Shared hover and pressed colors resolved by the toolkit card and WinUI templates |
| `AppColorResources`, `FeatureIcons.xaml`, `CustomIconCatalog` | Theme-aware canvas and live accent brushes for actions, progress, selections and alerts. Original vector artwork and semantic icon-name lookup. |
| `PopupHandler`, `PopupStyles.xaml`, `DialogService` | Modal queue, native popup construction, placement, theme/bounds and domain dialog adapter |
| `TaskProgressService` / `TaskProgressViewModel` / `TaskProgressControl` | Shared task state, queue position, output and cancellation in the title-bar task popup. Pages can present their own progress. |
| `TerminalProgressBar` | Block character recognition shared by WinGet, task progress and the terminal dialog |
| `ScrollBarAutoHide` | Control-scoped idle visibility and input subscriptions |
| `AppBranding` | UI image URI and shell icon path; [application artwork](src/DeskMole.UI/Assets/ICON-ATTRIBUTION.md) |

The title bar and Settings support commands use `IProcessExecutor` to open the
PayPal destination owned by UI's `SupportLinks` in the user's browser.

Page stacks use `PageCardSpacing` between visible blocks. Inline notices leave the
layout when closed. `SettingsCardStackPanel` also skips zero-height item containers
in grouped settings lists so search filtering keeps the same card spacing.

Optimize, Control, and Customize use `CatalogPageView` for the heading and
top-aligned, scrollable card grid. `SectionPageView` supplies settings categories,
shortcuts, and detail navigation for Optimize and Customize. Advanced Tools
aligns its scrollable card grid to the top below its heading. Advanced Tools and
Extensions use the available width for their overview tiles. Extensions keeps
each switch on its tile and shows extension errors below the grid.

## App inventory and sorting

`AppIconResolver` reads installed-package artwork through `IAppxIconSource` and
registered desktop `DisplayIcon` resources through `IDesktopAppIconSource`.
`AppxIconSource` checks its cache for the requested package names. It reads
packages for the current user, then all users, then provisioned packages.
It stops when it finds all requested names and keeps the first match for each.
`DesktopAppIconSource` validates local paths, expands interactive-user variables,
preserves signed resource indices and releases native icon/GDI handles after PNG
encoding. `AppIconResolver` owns versioned PNG caches and glyph fallbacks;
`BaseDefinition` owns the default icon-pack value. Vector authoring and generation
are documented in the [artwork guide](src/DeskMole.UI/Assets/ICON-ATTRIBUTION.md#interface-artwork).

`ExternalAppsService` merges the installation catalogue with `IInstalledProgramSource`
registrations, retaining catalogue identities for matching products and leaving
matching Windows Apps with their owning catalogue. `WindowsInstalledProgramSource`
reads machine and interactive-user uninstall roots in both registry views through
`IWindowsRegistryService`, including its alternate-account elevation redirection.
The registry service resolves the hive independently of its native root handle.
Registry tests supply private hive handles at that boundary.
Discovered entries carry stable registry-derived IDs and exact registration paths;
installation status, metadata and fresh uninstall-command lookup use that identity.
`WindowsUninstallCommandSource` uses this shared inventory for catalogue entries,
requiring one exact-name or fingerprint match before rereading the command.
`WindowsAppxDeployment` owns interactive-account selection and the WinRT/process
boundary shared by AppX discovery and package removal. Its inventory contract
requires an account read that can return registration details. Calling-account removal
uses WinRT, and alternate-account removal targets the interactive SID.
`AppPaths` shares application-path expansion across metadata, icons, portable
discovery and removal through `IInteractiveUserService` folder bindings.

`AppStatusDiscoveryService` refreshes each installed definition's nullable `AppMetadata`
through `IAppMetadataSource`. Infrastructure's `WindowsAppMetadataSource` reads uninstall
registrations, matching AppX packages and interactive-user UserAssist history.
It indexes exact identities and latest usage once per refresh. External Apps shares
one registry snapshot between catalogue discovery, status checks and desktop icons.
The icon resolver checks the current resource when it reads the icon. The program
inventory reads each registration's fields through a single open registry key.
Discovery owns shared provider generations and registry-expression caches; metadata
owns package-size caches. Page view models reconcile inventory and batch presentation
updates. Shared WinGet/AppX reads survive until invalidation; old reads cannot
repopulate a new generation. UI's `AppSortHelper` supplies the comparison shared by
table, card and compact views, with localized groups and name/ID ties.
`SoftwareAppsViewModel` applies the Recent filter to both inventory tabs.
`RecentInstallationFilter` matches reported installation dates within the last
20 days. Each tab combines this filter with its existing search and visibility
rules. The Leftovers tab uses its own search.

## Application removal

`ILeftoverService` owns standalone leftover scan selections, separately from app
uninstallation and configuration selection. Infrastructure's `WindowsLeftoverSource`
combines account-bound uninstall registrations, `IInstallerInventory` references
and cache discovery; `LeftoverDirectoryScanner` owns installation-folder evidence.
`IUninstallScanFolders` distinguishes dedicated installation roots from shared app-data
roots. Folder evidence is an obsolete installation record or an independently verified
empty installation leaf; recorded executable paths can establish missing optional ARP
locations. Current product identity and exact paths protect active data. Per-user cache
evidence retains its SID and Local AppData binding through backup and recovery.
`WindowsInstallerInventory` owns product/patch states; `WindowsInstallerSourceLists`
owns native repair-source enumeration and exact registration checks.
`WindowsLeftoverSource` also owns MSI activity, restart and queued-file protections.
Native all-user MSI coverage governs its managed cache. Account-hive gaps protect
bundle caches and data-containing folders and remain visible in scan notices; empty
installation leaves have an independent filesystem proof. Exact cache metadata
references protect their target or named directory without claiming sibling caches.
`LeftoverService` revalidates scan-issued IDs and uses
`UninstallBackupStore`/`UninstallResourceEditor` for typed registry and
file backup, deletion and recovery. Evidence retains its account and filesystem
boundary. `LeftoverAppsViewModel` owns the third tab's results and confirmation;
`SoftwareAppsViewModel` routes tab/search/actions and excludes cleanup from Builder
and configuration-review modes. Local rules are in the [leftover guide](src/DeskMole.Infrastructure/Features/SoftwareApps/Leftover/README.md).
Uninstall backup recovery observes the shared task lifecycle and completes only its
captured task; its dialog releases the progress subscription when closed.

Application's `AppUninstallWorkflow` is shared by Windows Apps, External Apps and
configuration execution. Core defines native outcomes, verification states and
opaque selectable resource IDs. Infrastructure's `UninstallResidueService` owns
inspection sessions, targeted folder monitoring and cleanup/recovery coordination:

- `UninstallDiscovery` resolves products, registrations and account paths;
  `UninstallInspection` rechecks installation/process evidence and shared references.
- `IUninstallRegistryProfiles` includes registered user/service profiles;
  `IUninstallAccountSessions` reuses `WindowsCleanerRegistrySessions` for live and
  offline hive lifetimes. Its native mount boundary scopes backup/restore privileges
  and preserves Windows status codes in reported failures. Cleaner retains its own selected account scopes.
- `UninstallResourceEditor` revalidates exact resource evidence before mutation.
- `UninstallBackupStore` owns authenticated `manifest.uninstall` sessions and
  verified payloads in the Cleaner vault, with a separate format/recovery list.

UI's `UninstallResidueReview` owns result-page navigation, recovery dialogs, dispatch
and deferred review lifetimes. Its native-uninstaller scope uses `UninstallWindowSuspension`
to disable/minimize the window and restore its previous enabled/maximized state on every exit.
`MainWindow` rejects closing while that scope is active. `UninstallResiduePage` keeps the session alive until
navigation away, blocks navigation during scan/cleanup/recovery and expires its journal
entries on exit. `UninstallResidueNode` builds selection trees. `ExternalAppUninstallService` owns
registered desktop commands and automatic providers. The Windows-app workflow
passes selected catalogue entries to `WindowsAppUninstallService`. It routes them
through those commands or the shared Windows servicing job and returns one native
outcome per entry. Windows servicing reports restart requirements.
`BloatRemovalService` executes the current selection in a temporary script, reads
per-target outcomes and serializes saved sign-in changes with template maintenance.
Scheduled removal and Autounattend share the generator. `ScriptPaths` defines the
sign-in task name and script location for removal, template maintenance and
answer-file generation. The scheduled task must be enabled before the sign-in plan
can be confirmed. Cancelled uninstall batches retain completed native outcomes
for review. The interactive servicing script checks a cancellation event between
servicing operations and keeps both AppX removal phases together.
`UninstallInspection` checks Windows servicing state for
capabilities and optional features. Session verification publishes outcomes after removal
completes; leftover scanning starts on request. The review presents files/folders
and registry in separate steps, retaining selections and limiting cleanup to the
current step. Page view models reconcile verified removals before review, then
invalidate status caches and recheck inventory before releasing their busy state,
including after failure or cancellation. Configuration workflows defer review until
enclosing overlays close. Cleanup accepts current selectable IDs,
revalidates evidence and publishes a verified backup before deletion; recovery
preserves conflicting destination data.

`WinGetPackageInstaller` runs WinGet removals and reports command progress.
Its removal check distinguishes explicit package absence from inventory failure
and propagates cancellation. `WinGetCliRunner` translates unlimited CLI timeouts
to `Timeout.Infinite` at the interactive-user process boundary. It owns linked
wall-clock and idle deadlines for all transports, renewing only the idle deadline
on output. `WinGetExitCodes` maps HRESULTs from the bundled WinGet release.
`WinGetOutputLines` manages transcript callbacks and reports transient progress
for both installation and removal. `ConPtyProcess` parses terminal escape
sequences and formats progress bars.

## Scan overviews

Cleaner, Drivers, Security, Repair, and File Recovery use a full-width
illustrated WinUI banner for scan actions. Options, maintenance tools, volumes,
or results follow the banner. Each feature shows its status and statistics
in the banner or with the controls and results they describe.
`ScanBannerArtwork` uses the shared trailing-edge alignment for these banners
and Disks tool headers. Each illustration has one packaged PNG. The control
decodes it on load and applies the current accent hue to its pixels. The
recoloring preserves transparency and shading. `AppColorResources` supplies
the live accent brush, banner gradient, and outline.

## Cleaner

The singleton `CleanerViewModel` owns scan/review presentation for both Cleaner
pages. `CleanerSettingsViewModel` owns validated options and per-area account
selections; `Cleaner.SelectedAreas` owns scan-area persistence.
`CleanerCategoryReport` references the same selectable items and preserves the areas
selected at scan start, including empty categories. Cleanup freezes the confirmed
selection and aggregates per-finding outcomes into numerical category reports;
technical diagnostics remain separate from report counters.
During review, it owns references to the area's actionable result groups and cached
selection totals. `CleanerViewModel.SelectedCategory` controls the right pane while
the left pane retains all scanned areas, including empty and protected-only areas.
Groups and findings retain their identity across category changes; cleanup uses the
global selection. Protected findings stay in scan evidence and category counts.
After cleanup, `CleanerViewModel` rebuilds the groups from actionable findings
without a successful outcome. The same two panes show read-only groups and
inline category totals. The original scan and confirmed selection supply the totals.

Core's `CleanerService` deduplicates file paths across categories in stage order,
serializes scan/apply operations and retains the current
immutable evidence and scan-owned options. Callers submit finding IDs, not rebuilt
targets. `ICleanerBackend` separates domain ordering from Windows work:

| Infrastructure owner | Responsibility |
| --- | --- |
| `CleanerFileScanner` / `CleanerAccounts` | Profile-scoped file/privacy/shortcut discovery, source labels and account/root evidence |
| `CleanerFileDeletion` | Exclusive-handle path/metadata validation and deletion |
| `CleanerRegistryScanner` / `WindowsCleanerRegistryEditor` | Typed reference discovery, registry views, per-account probe caches and revalidation before deletion |
| `RegistryHiveCompactor` | System and selected account hive analysis, diagnostic findings, and revalidation of reviewed files for compaction |
| `RegistryRestart` | Per-hive restart requests, pending status and post-restart verification |
| `CleanerBackupService` | File/value payload verification, manifests and conflict-preserving recovery |
| `WindowsCleanerBackupVault` | Protected directories, ownership/reparse checks and account-bound DPAPI metadata |

`ICleanerBackupService.ListAsync` lists saved backups by creation time.
`RestoreAsync` checks the payloads before restoring missing items. These
operations are available through the service API. Settings has no restore
command. TimeMachine handles supported registry changes separately.

Disk maintenance uses `defrag.exe`. `ICleanerProcessMonitor` isolates application
activity checks. `GroupedResultsList` and `SelectableResultGroup` reference the
same result items as cleanup and own category selection/expansion presentation.
The shared selection contract is `ISelectableResultItem`.
`CleanerRegistryValue` owns native payload-size estimates shared by registry and
privacy scans. Findings carry those bytes through row/group totals and the selection
cache; they describe data size rather than registry-hive disk-space recovery.
Its optional `ResultReport` supplies ordered presentation sections and label/value
rows. `CleanerDiskReport` structures native disk output without changing the scan
evidence; `GroupedResultsList` selects the inline report template for these items.

`CleanerPaths` owns directory boundaries and traversal; account sessions cache
folder bindings until disposal. `CleanerProgressReporter` coalesces pending UI
measurements. Scan events carry the ordered areas and completed count so the
page can show the current area and retain completed status across coalesced
updates. The page uses the shared task output and cancellation token.
Privacy and junk inventory keeps one ordered entry per candidate path.
Inspection uses batches of 64 and up to four workers. Backup copies use at most
four concurrent file payloads. Completed scans publish
immutable plans; selected backup preparation must finish before any mutation.
Failed/cancelled scans cannot supply a cleanup plan, and consumed findings cannot replay.
Apply results retain original findings with confirmed successes and failures, including
partial outcomes when cancelled during execution. File-length estimates from successful
deletions, removed registry payloads, completed maintenance operations and scheduled
registry work remain distinct.

Registry defragmentation analyzes the standard system hive files and the selected
accounts' primary and classes hives. It deletes each temporary export from the
restricted backup vault after analysis. Cleaner displays diagnostics alongside
the reviewed hives. Eligible targets are `SOFTWARE`, `SYSTEM`,
`.DEFAULT`, `NTUSER.DAT` and `UsrClass.dat`. Account classes use the physical
SID_Classes root when active. SAM and SECURITY are diagnostic only.

Registry compaction runs per reviewed hive. For signed-out profiles,
Cleaner releases its own mount and checks a private copy. `OfflineHive`
uses Windows offreg to compare keys, raw values and key security descriptors.
Cleaner verifies hashes after same-volume replacement and attempts to restore
the verified original if the installed content differs.

For active hives, the view model requests separate confirmation.
`RegistryRestart` compares independent exports through the native operations
provider. It persists a receipt before requesting `RegReplaceKeyW` and
blocks duplicate requests during that boot. Pending requests do not count
as completed operations. Windows uses the prepared snapshot at restart.
Later changes can be lost. The next scan compares file lengths, verifies
the backup digest and compares a fresh export with that backup. Differences
can include legitimate changes. Cleaner cannot recover a failed Windows boot.

Cleaner's Events cleanup card opens `EventsCleanupPage` with Cleaner as its sidebar
owner. `EventLogCleanupService` owns serialization, selection authorization and mode
reservations; `WindowsEventLogStore` owns local channel APIs and protected EVTX storage.

## Disks

The WinUI Disks overview uses the available width to arrange the tool catalog
in one to four columns.
The sidebar, cards, and program search use the shell's navigation journal.
The overview, tool forms, and file recovery share the Disks styles.
Each tool form uses a full-width illustrated banner. The input and action
cards share a row on wide windows and stack on narrow windows. The result
card appears below the workspace.
Each tool page owns file and volume selection and confirmations.
Its session retains progress and results across navigation. System-changing
commands hold the application's Normal mode operation reservation and use
shared task progress. The Core disk contract exposes file locks, USB ejection
results, shadow versions, hash verification, and volume operations.

Infrastructure owns local path validation and the Windows boundaries. It uses
Restart Manager and verified file handles for deletion, icacls for inherited
permissions, VSS for previous versions, and Configuration Manager and Kernel-PnP
events for USB. Shadow restores copy to a new path on a user-selected
volume. Cleaner and Disks share the Windows volume analysis and media-aware
optimization implementation.

The SHA-256 page accepts paths through the Windows picker and the drop area.
When the page opens, the native drop handler registers the window that hosts
the form. It converts the drop point from Windows screen coordinates to the
WinUI content coordinates and accepts paths within the drop area.
The page sends each selected item to the disk hash operation. The batch
reports results by path and retains a readable error for each item that fails.

The deleted-file recovery page shows the selected volume on a single rounded card
surface. The page scans mounted NTFS, FAT and exFAT volumes
through a read-only Windows handle. Infrastructure keeps surviving file
records and directory entries, including records with partial or unavailable
data. It uses allocation maps to estimate how many logical bytes are available.
The scan joins the interactive account's Recycle Bin indexes with surviving
payloads to recover their original paths and removes raw index records from
the catalog. The NTFS reader checks extension records referenced by resident
attribute lists before adding their data extents. It retains the records it
used so restore can detect changes. Deep scan uses the same allocation maps
to visit free cluster ranges. `SignatureFormats` validates file starts and
boundaries. `ZipSignature` checks ZIP and ZIP64 directories and reads bounded
package metadata to determine the document type. `SignatureRecovery` reuses
the discovery block and allocates read windows when format checks or hashing
need more bytes.
It adds new entries with generated names, unknown paths, and a content digest.
Restore verifies the digest and current cluster allocation for those entries.
The page indexes the catalog by
source folder and extension, filters by quality, and holds the selection
across filters. Unfiltered views reuse the catalog indexes. The folder pane
shows direct children. The breadcrumb opens
ancestor folders and the full catalog. The file list clips scrolling rows to
its viewport above the selection bar. The configured Desktop path comes
from interactive user settings. Restoration reopens the source and checks volume identity,
records and current allocations or Recycle Bin payload identity before
reading the selected data. On the source volume,
it stages the selected data in bounded memory before creating any output.
It publishes complete files in a new destination folder and reports failures
by file. Original folder paths are preserved when the catalog can resolve them.

The disk file workflow opens one Restart Manager session per operation that
queries or releases locks on a verified file. The session owns native lock
enumeration, shutdown requests, and cleanup.

## Security

Core's `SecurityScanService` owns serialized scans/fixes and immutable report
authority. `SecurityCheck` maps standard/deep checks; fixes carry selected check IDs
and consume their evidence. `ISecurityBackend` isolates native work.

Infrastructure's `WindowsSecurityBackend` owns encoded PowerShell requests,
interactive-user targeting and atomic read/compare/write/readback units. Existing
privacy checks use the settings owners. UI's singleton `SecurityViewModel` owns
the report, result categories, selection and task presentation. `SecurityPage`
shows the standard and deep scan commands above the scan categories. During a
scan, it uses the shared task output and cancellation token.
Results show counts, unavailable checks, and technical evidence from the report.
Only completed scans publish applicable reports. Fixes require confirmation and
normal mode, recheck evidence and verify readback; cancellation retains completed
receipts and active native write units finish before stopping.

## Hardware adapters and policies

Keep model-dependent Windows access in [Infrastructure Hardware](src/DeskMole.Infrastructure/Features/Hardware).
Each manufacturer has one folder with separate files for its adapters and rules.
For example, [Lenovo](src/DeskMole.Infrastructure/Features/Hardware/Lenovo)
contains its firmware provider, charge driver, and driver catalog adapter.
Shared catalogs and contracts sit at the root of `Hardware`. The battery catalog
resolves a firmware provider and OEM guidance. Driver adapters check Windows
inventory and query their own catalogs. Inventory rules classify Windows system
and chassis types, graphics adapters, and virtual machines.
`X86ProcessorIdentity` decodes processor family, model, and stepping for Bench.
`HardwareServices` registers the adapters. Services outside this layer read Windows
evidence or use the capabilities and classifications they receive.

The UI project imports the [apphost compatibility properties](src/DeskMole.Infrastructure/Features/Hardware/AppHostCompatibility.props)
from this layer. The same compatibility setting applies to the x64 and x86 builds.

[Core Hardware](src/DeskMole.Core/Features/Hardware) owns driver source metadata,
saved source and channel preferences, and the hardware-specific optimization
definitions. It uses the same manufacturer names for its folders. The UI binds to
the source catalog. The optimization catalog imports
the definitions at their existing positions. Public types, preference keys, and
settings IDs retain their existing contracts.

## Drivers

Core's `DriverScanService` resolves the automatic source selection against local
inventory. Each adapter owns its platform and hardware checks. A scan uses its
current inventory for automatic selection and honors a saved manual source mask.
`UseAutomaticSources` takes precedence. If it is unset, only the full set
of supported sources enables automatic detection.
The service shares the inventory and immutable preferences with each enabled
source, bounds concurrent discovery and collects per-source outcomes. It
reports workflow phases and the detected devices to `DriversViewModel`. The
page's progress card displays installed driver versions from that inventory.
The title-bar task popup receives live output and shares cancellation with the page.
`DriverCatalogMatching` owns candidate applicability, INF-level comparisons,
selection of verified upgrades per device and release channel, and the identity
rules for source revisions and verified payloads. `DriverScanService` returns
metadata offers pending package verification. Microsoft Update Catalog searches
only present devices. Pending drivers require a matching present device ID.
BIOS notices without payloads or IDs require a matching make and model.
After target and device checks,
matching selects the highest numeric pending version for each driver name,
device set and NVIDIA channel. It groups equivalent names, versions and byte
sizes. If size or version is missing, Microsoft listings must match by file
URLs and digests. The first matching listing supplies the download. The row
keeps the other source references for that release. `DriversViewModel` presents verified
and pending candidates in one list. `DriverResultsView` marks pending rows with
a clock in both layouts. The view model requests publisher consent when the user
selects a licensed package for download. Licensed records require a license
or publisher page. Cancellation preserves published packages and their paths.
Source metadata, package digests and contained INF/catalog
evidence retain their provenance.
`DriverRemovalService` owns selection revalidation and per-item results.

Infrastructure supplies PnP, DISM and SMBIOS inventory and uses native WUA for offers
and exact-revision exports on request. Microsoft Update Catalog fetches up to
three hardware-ID search pages at a time. It queries distinct supported IDs
from the inventory and uses resource GUIDs for UEFI firmware. It resolves independent listings
concurrently and records results in hardware and listing order. The driver
inventory reads the required PnP properties in one batch and joins them by
device instance ID. It uses separate reads for source detection and removal
revalidation. Source detection reads present PnP devices and SMBIOS without
enumerating the driver store. The scan skips size reads for packages bound
only to connected devices. Removal revalidation reads package bindings and
measures the selected packages. Inventory also reads the SMBIOS BIOS version.
Other adapters collect metadata through `OfficialDriverHttp`. It bounds each
metadata request and uses Windows curl for Intel product pages. Providers
apply their own search deadlines so completed offers survive a timeout.
It uses the hardware layer's `DriverDistributionPolicy` to select the publisher's
hosts, headers, and cache identity. It checks each request and redirect and caches
usable raw responses and scoped catalogs. Publisher parsers and descriptor resolution
remain with their adapters. `OfficialDriverPackageService` owns explicit archive
acquisition, hash checks, the content cache and atomic publication. It applies the
scan's upgrade and certification policy before saving a package. `DriverPackageInspector`
reports extraction and INF verification as it starts each operation. It uses
`DriverScanWorkspace` for isolated extraction and `WindowsDriverInfInspector` for
SetupAPI Models and DDInstall selection. The catalog signature worker releases Windows trust
handles before workspace cleanup. `WindowsDriverRemovalBackend`
executes PnPUtil identities. UI's transient `DriversViewModel` owns tasks and
selection. `DriverSettingsViewModel` loads saved policy for the Drivers page
separately from hardware detection for the settings editor. The Drivers page reads
the policy after its first frame and creates `DriverResultsView` when a report is
available. `DriverResultItem` projects the evidence into display rows.
Source-specific notices appear in the **Sources** row details. The page shows
local inventory notices and operation failures above the results.
Removal rechecks exact package/device
identities; bound, inbox and boot-critical packages remain protected. Cancellation
stops between native removals and preserves completed results.
Removal discovery reads all package and device bindings and normally measures
only the selected packages before comparing them with the original inventory.

## Experimental Windows features

Core owns the typed configuration, build profiles and recovery contracts.
Application's `ExperimentalCatalog` selects a bundle by feature, build,
revision and OS architecture. Bundles can carry different component IDs,
states, variants and dependencies. Built-in declarations take precedence.
The UI explicitly imports local profile sets through the existing picker.
Infrastructure parses the bounded JSON document and Application validates the
profiles before saving them to protected state. Discovery and writes resolve
the authoritative mapping for the installed release independently. Missing
evidence keeps activation unavailable. Enable, disable and restore check
shared IDs in the selected bundles before touching either store.

The native backend also enumerates runtime and startup feature configurations
in bulk with bounded buffers and independent error reporting. Application
groups both views by ID, orders configurations by priority, and excludes IDs
with a verified mapping for the current release. The discovery snapshot holds
the inventory in memory.

Infrastructure's native backend follows the configuration semantics documented
in [ViVe v0.3.4](https://github.com/thebookisclosed/ViVe/tree/v0.3.4). The
runtime API reads the effective configuration and verifies each User-priority
change against that view. A higher-priority result blocks changes whose prior
User state cannot be verified. Persistence uses the selected ID under
`FeatureManagement\Overrides\8`, verifies the stored values and checks
Windows boot status. The native Boot query reflects the startup snapshot.
Pending state survives refreshes and app restarts until a later boot confirms
the expected User configuration. The page presents these three observations
separately from feature availability.

Discovery compares the saved User overrides with the targets for each action
in the verified bundle. The page uses that match for the exclusive Enable or
Disable selection. A missing, mixed, or unreadable configuration can leave
both choices unselected.

The application serializes changes under a Normal-mode system-operation
reservation. Before changing either store it atomically persists the receipt
in the protected machine-wide `State/ExperimentalFeatures.v1.json` file.
Checkpoints distinguish verified, interrupted and unstarted writes per ID and
store. Undo compares current observations with the receipt before restoring
the saved values, and can resume an interrupted recovery. Restore default
removes only the selected User-priority entries. Cancellation stops at the
next store boundary. Activity and errors appear under Windows Tools in the
journal. The WinUI page owns search, presentation and explicit user actions.
Unfinished recovery can be deferred across Windows updates and resumed only
on the receipt's original release.

## Extension, Control, and Repair

`UtilitiesPage` presents SysMonitor, Preview and Notch. The overview and
extension settings share the Extension sidebar selection in the shell journal.
`ManagementPage` presents the environment editor, hosts
editor and battery charge controls alongside the other Control tools. Detail
pages retain their owning sidebar section in the shell journal.
The Repair sidebar opens `WindowsStatusPage`. `WindowsStatusViewModel` owns
progress, repair consent, and the latest servicing receipt. Starting diagnosis
opens the Results page. The page shows progress during the read-only health
check and displays the current report when it finishes. `WindowsServicingLog`
reads the part of the CBS log written during the current command and passes
verified component identities in the scan result. The Results page displays
these identities in a scrollable list. `WindowsDiagnosisProgress` combines
native DISM and SFC percentages and uses measured phase timings to estimate the
remaining time. The report offers repair when diagnosis
confirms a repairable problem. The confirmation captures whether to run SFC
after DISM. Results replaces the diagnosis card with the active step and its
native progress during repair. A failed local repair can request separate
consent for one Windows Update retry with the same SFC choice. The view model
starts a new progress sequence for the retry. Native servicing selects and
applies repair files.
The servicing backend flushes a verification marker in protected application state
before repair. The service clears it when it verifies the result. Cancellation
reaches the active repair command and skips later steps. Confirmed shutdown
waits for the owned processes to stop. A marker found on entry calls for
a new diagnosis.

The Refresh button in the Component store card requests the size, reclaimable
package count, and cleanup recommendation from DISM. The backend reads the
current CBS analysis for package identities when its count matches DISM.
The card owns the analysis outcome. Results owns diagnosis, repair, and cleanup
reports. The bar uses DISM percentages when available. Cancel sends Ctrl+C to
the analysis console. After a short grace period, the process executor stops
the owned process tree and bounds output draining. Application close uses the
same cancellation path. Confirmed repair or cleanup
invalidates the card's result. Cleanup checks health, then Windows selects the
superseded components to remove.

Singleton utility view models retain drafts across navigation. `UtilityViewModel`
owns mode/localization subscriptions and operation presentation. Explicit page
entry loads tool data; writes use normal-mode reservations and shutdown draining.
The environment editor confirms draft disposal before refresh or scope changes and
publishes a scope only after its read succeeds.

`SystemBackupService` owns restore-point phase ordering, cancellation and verification
timing. `WindowsSystemBackupBackend` owns WMI, shadow-storage commands, native creation
and restoration of temporary throttle settings. Cancellation stops between native
units and propagates to process work; active synchronous native calls finish cleanup.

| Feature | Owners and boundaries |
| --- | --- |
| Environment editor | `EnvironmentEditorService` serializes compare-before-write edits; `WindowsEnvironmentVariableStore` preserves raw registry string types and interactive-user targeting. PATH rows project the same raw draft. |
| Hosts editor | Core's `HostsText` / `HostsSyntax` own parsing and validation. `HostsEditorViewModel` owns one draft; `HostsEditorService` owns the fixed path, revision, encoding, backup and atomic replacement. |
| Battery | The [battery model catalog](src/DeskMole.Infrastructure/Features/Hardware/BatteryModelCatalog.cs) registers providers and resolves their OEM support. Manufacturer folders own the model and firmware checks, setup links, and native protocols. `BatteryChargeService` uses the resolved provider to validate, apply, and confirm the requested thresholds. `BatteryWmi` marshals shared WMI data, and `BatteryTelemetryReader` joins standard Windows sensors. See the [provider guide](src/DeskMole.Infrastructure/Features/Utilities/README.md). |
| Stats | `NetworkOptimizePage` starts loading the saved chart. On each visit, `ConnectionPage` starts drawing, live sampling, and a Windows history read after its first frame. The view model shows the last chart and capture time during the refresh. `ConnectionTrafficService` polls adapter counters for Core's bounded `ConnectionTrafficWindow`. `WindowsConnectionHistory` keeps up to four profile reads in flight. It batches contiguous 24-hour days with the trailing partial day when their boundaries align. If a batch cannot supply the expected buckets, it retries the completed days and the partial day separately. |
| Saved Wi-Fi | `SavedWifiService` checks account scope; `WindowsSavedWifi` enumerates native WLAN profiles and reads keys in memory. The transient `SavedWifiViewModel` owns a page-scoped snapshot, with no persistence or logging of credentials. |
| Windows servicing | `WindowsServicingService` owns ordered health checks, repair phases, restart gates, and cancellation of the active command. `WindowsServicingBackend` owns privileges, the verification marker, and DISM/SFC process boundaries. See the [servicing guide](src/DeskMole.Infrastructure/Features/Management/README.md). |
| Autoruns | `AutorunService` owns snapshot/write authority and the app's per-account sign-in task. `ApplicationStartupExecutable` checks installation protection before `IScheduledTaskService` registers the launch. `AutorunPowerShellBackend` owns native scripts and `AutorunCsvReader` validates advanced inventory. See the [autorun guide](src/DeskMole.Infrastructure/Features/Management/AUTORUNS.md). |
| Process monitor | `ProcessMonitorViewModel` samples while its tab is active and applies search and sort changes to the current rows. `ProcessMonitorService` owns serialized samples and selected-process resources. `WindowsProcessSource`, `WindowsProcessPorts`, `WindowsProcessFiles` and `WindowsProcessNetwork` own native boundaries. `ProcessTrafficLedger` aggregates bounded ETW totals. See the [measurement guide](src/DeskMole.Infrastructure/Features/Management/PROCESS-MONITOR.md). |
| Task Manager | `TaskManagerPage` owns the Overview and File usage tabs. Sidebar navigation opens Overview. Process monitor search opens the same view and focuses process search. `TaskManagerPerformance` holds the live charts and local inventory. `ProcessMonitorView` lays out the charts, process list and inspector. The File usage tab uses the shared `WindowsFileDrop` helper to receive native shell drops. `WindowsFileUsageService` validates the path, serializes scans and checks process identity before ending a task. `WindowsProcessFiles` shares the native file snapshot worker with the Process monitor. |

The Stats history cache stores one chart at
`%ProgramData%/DeskMole/Users/<SID>/StatsHistory.json` in the protected
interactive account directory. It stores the capture time, aggregate daily
counts, and profile coverage. It validates reads and replaces the file
atomically. The view model reuses the loaded snapshot in memory across visits.
It derives totals and the chart scale when it publishes a snapshot. A failed
Windows refresh preserves the displayed chart.

`ApplicationStartupViewModel` presents the app's sign-in task in the Info section
of Settings → General. It reads the scheduler state when General opens and after
changes through `IAutorunService`.

The ordinary Autoruns inventory identifies entries managed in Windows Startup
settings. The details panel opens that page for those entries. Direct changes
require write authority from the ordinary inventory. Deletion has its own
capability and uses the same snapshot gate and Normal mode reservation.
The native script rechecks the registration before removal.

Autoruns requests artwork when it displays or selects a row. Its shared
`ProgramIconSource` reads installed package logos or local executable resources
and creates WinUI images on the dispatcher. The artwork does not affect the
startup snapshot or its write authority.

Process monitor uses the same source to load executable artwork for displayed
rows. `ProcessMonitorViewModel` shares each lookup across live processes with
the same image path. The row template shows a generic icon until artwork is
available.

`ManagementPowerShellRunner` materializes embedded scripts into exclusive temporary
files. An encoded loader hashes the bytes read from disk before executing that
same buffer; request JSON travels separately as base64 data. The runner deletes
temporary scripts after command completion. `Sysinternals-Cache.ps1` owns
allowlisted Microsoft tool acquisition, Authenticode validation, reparse checks
and executable read locks for Autorunsc. The Autoruns guide defines its consent,
executable, arguments and cache subdirectory.

The Process monitor open-file query uses the embedded `Read-ProcessFiles.ps1`
worker. The worker reads Windows process snapshots and resolves paths under
the current account's access rights. The runner cancels the worker on timeout
or navigation. The service validates the process lifetime before publishing
the snapshot.

## Desktop widget companion

`DesktopWidgetsApplication` runs SysMonitor and Notch in the separate elevated
`DeskMole-widgets.exe` process. Either widget's SID-scoped logon task can
start the single companion. The widget settings buttons activate the main app
at the relevant settings page. `ExtensionApplicationLifetime` drains sensor
sessions when the companion exits. `WidgetPreferencesWatcher` applies committed
settings changes on each process's dispatcher, and `UserPreferencesService` holds
an exclusive account-scoped file handle across preference transactions.
SysMonitor, Notch, and Preview apply the same saved accent on startup and after
the preference document changes. The widgets use shapes, labels, and line
patterns to distinguish states and series that share the accent.

## SysMonitor

`ExtensionsViewModel` owns validated `SystemMonitorOptions` under
`Extensions.SysMonitor`. It coordinates preference persistence with
`SystemMonitorStartupService`, which shares SID-scoped logon task registration
through `IScheduledTaskService` with `NotchStartupService`.

`SystemMonitorWidgetHost` owns the window and sampling lifetime.
`SystemMonitorReadingsViewModel` formats snapshots and retains CPU history;
`MonitorMetricSection` owns per-sensor histories. `SystemMonitorPanel`,
`SystemMonitorWindow` and `SystemMonitorMetricChart` own layout, native sizing and charts.

Infrastructure's `WindowsSystemMonitorService` serializes samples and calculates
deltas through `ISystemMonitorProbe`. `WindowsSystemMonitorProbe` owns native/WMI
reads; `HardwareMonitorSensors` serializes native updates and PawnIO
discovery. Readers share one LibreHardwareMonitor computer per process.
When CPU temperature or fan readings are missing, the probe checks local WMI
providers and uses `FirmwareSensors` to decode Acer gaming and HP BIOS readings.
Dashboard skips firmware fan commands. Compact and Task Manager readers skip
these providers. The last reader closes it after all updates finish. `SystemMonitorMetric` carries typed readings across layers. Samples do
not overlap; new/reset counters establish baselines. Histories stay bounded in
memory, and shutdown drains native reads before releasing handles.

## Notch

`NotchExtension` serializes the interactive user's `Extensions.Notch.Enabled`,
`Extensions.Notch.StartWithWindows` and `Extensions.Notch.Modules` preferences
and owns one desktop window. It reconciles the Notch logon task with the effective
startup choice when activation preferences change. It stores
compact pins independently in `Extensions.Notch.PinnedModules`, defaulting to
Clock. `Extensions.Notch.CompactOrder` stores the readout order, with one shared
position for the local time and date or the focus timer. Audio visualizer combines microphone
activity and playback peaks in one compact slot. The compact window uses the
intersection of enabled and pinned modules and previews a drag before saving the drop.
`Extensions.Notch.SysInfo.Enabled` controls the dashboard readings as a group.
The main module list reserves space beside each switch for the Sys info
navigation action.
The Sys info settings page edits individual reading selections and pins, which
stay saved when the group is off. Device batteries takes its enabled state and
compact pin directly from the module and pin preferences.
`Extensions.Notch.Content` stores the selected weather location and Quick access pins. The Extensions
card and `NotchSettingsPage` share its confirmed selection. The companion restores
opted-in widgets during sign-in and keeps running while a widget is active.

`NotchWindow` routes toolbar and wheel input to the same enabled view
selection. The expanded header centers view icons and window actions as one
row. The viewport fills the panel below it. The Media view places artwork
and track details to the left of the playback and volume controls.
`Extensions.Notch.BlurBackground` defaults to
false. When enabled on a supported system, `NotchWindow` attaches the shared
acrylic backdrop after expansion. It releases the backdrop when the user
disables blur or before collapse. The compact bar and the unblurred panel
share a solid black background. A taller view resizes the client area before revealing
the new outline. This lets WinUI render the area before the page slides in.
`NotchWindow` renders the compact clock, `FocusTimer`,
and system meters. `Extensions.Notch.Placement` stores the outline and Windows display
device. `NotchFrame` shapes and positions the native window within the active
display's work area, with the primary display as the fallback.
`NotchWindow.Calendar.cs` owns the selected day, week strip, agenda and
reminder views. Overview reuses the native monthly calendar. `DesktopCalendar`
queries the Windows appointment store in read-only mode. If no events are
available, it checks the running classic Outlook calendar on a worker.
Reminders reads 90 extra days of appointments and filters on alert time.
The view cancels pending requests and releases its events when it closes.

`NotchScreenTime` starts a five-second timer only for the enabled module.
`DesktopScreenTime` serializes foreground sampling and local history writes
on workers. `ScreenTimeHistory` splits intervals at local midnight and skips
gaps over 15 seconds. It merges case variants on reload. Widget shutdown
waits for the last save. Only the daily limit, dates, process names and seconds
go to the current user's local application data. The UI resolves icons from
paths held in memory. Overview shows the daily summary.

`DesktopMediaSession` reads and controls the current Windows media session
while its view is open. If the cover is missing or unreadable, Notch uses the
session's app ID to load its AppsFolder icon. Seek requests carry the displayed track revision and
are bounded by the current session's seek range. The Media view uses Notch's
default audio endpoint peak reader during playback. Peak sampling has its own
session so changes to playback leave the other readings active.
The Overview reflows the selected live views into four slots. The dedicated
tabs share those control instances and reading sessions. `Extensions.Notch.Content`
stores the independent Overview switch and slot order. Dragging a view tab onto
a slot replaces its tile or swaps it with that view's existing tile.

`NotchReadings` keeps separate sampling sessions for enabled system counters,
batteries and retained daily traffic while the widget is active. It reads
Windows volume capacity separately while the primary metrics are visible. The compact
`WindowsSystemMonitorService` keeps one counter baseline and enables GPU hardware
reads independently. View-specific work can change without resetting those sessions.
`NotchDashboard` draws percentage rings for CPU, RAM, Windows volume capacity,
and GPU load. It places download and upload together below the meters. The
uptime column shows days, hours, and minutes on the right. The Notch window
fits Sys info to the measured readings and leaves the view scrollable on
shorter displays.
`NotchBatteriesPanel` renders a scrollable card per measured battery, sharing
the labels and charging state used by the compact badges.
`WindowsDesktopAudio` reads Core Audio input sessions and the default playback
endpoint's volume, mute state and output peaks. It applies playback volume and mute
changes for Quick Settings.
`WindowsDesktopStatus` reads power, supported WMI brightness, paired Bluetooth
connections and enabled USB and audio interfaces. `NotchReadings` samples
Bluetooth and local interfaces independently and uses the shared GATT reader
for new LE connections.
`NotchQuickSettings` coalesces slider edits from Quick Settings and Media.
It samples all controls while Quick Settings is visible. The dedicated Media
view requests only the default output volume and shares the volume write path.
`WindowsDesktopQuickSettings` applies changes through Core Audio, WMI, WinRT radio
control and the AC or DC power-mode API. For the desktop account, `WindowsNightLight`
updates the recognized CloudStore state record and `WindowsDoNotDisturb` sets the
shell's manual notification profile through COM. The panel rereads Windows after a
change and routes unavailable radio or power controls to the corresponding Settings pages.
`NotchStatusChanges` groups interfaces by shared physical container ID and
compares confirmed samples so the window can show the latest transition in its
transient status banner. `WindowsDesktopFrameRate`
owns an opt-in, in-memory DXGI/D3D9 ETW session and samples the busiest swap chain
from the foreground fullscreen process on the primary display.
`DesktopPlaceSearch` adapts Astro's Photon location search. The Notch settings
cancel superseded lookups and save the selected label and coordinates.
`DesktopWeather` uses the selected coordinates for forecast requests.
It fetches and caches current conditions and local forecasts together while weather is
visible. `NotchWindow` shows current conditions in Overview and adds the hourly and
daily forecast in the dedicated Weather view. `NotchWeatherIcon` adapts Astro's native
vector paths. Each layer uses a weather-specific color independent of the app accent.
Quick access opens a native
file picker owned by the Notch window. `WindowsDesktopApplications` reads AppsFolder
entries and their Shell icons on workers. Quick access copies icon pixels into a
cached XAML bitmap before releasing the Shell bitmap. `NotchExtension` saves app targets and
display names alongside local pins in one ordered list. Pinned items open through
the interactive Explorer shell shared with desktop extension launching.
`NotchFileShare` offers a user-selected local file to
Windows Share through the Notch window's share contract.

## Preview

`PreviewSettingsViewModel` shares the confirmed settings between the Extensions
overview and Preview details and allows one settings request at a time.
`PreviewExtensionSettings` stores background opacity under the desktop account's
Preview registry key. It applies changes through the same settings channel.
`TintedDesktopBackdrop` owns the Preview window's desktop acrylic controller and tint.
Enabling the shortcut starts the non-elevated Preview
process in the background if needed. Settings requests use that instance when
available. Sign-in registration belongs to the desktop account and can be
changed independently of the shortcut listener.
`PreviewSpaceInput` registers the file popup's window handle as a Raw Input
keyboard sink while the feature is active. It observes a single unmodified
Space key press and passes the Windows message through. `ExplorerPreviewSelection` captures
native focus in the desktop icon view or active Explorer tab. It resolves
the selected filesystem paths on a worker through typed Shell COM calls and
checks that the view still owns focus before the popup opens.

`FilePreviewLoader` prepares read-only snapshots on a worker thread.
`FolderPreviewReader` collects recursive counts, logical size and allocated
file data in a cancellable scan while retaining a bounded list of direct entries.
It queries allocation through Windows metadata handles and reuses a stream
information buffer across files. File systems without stream query support
provide allocation through standard file information.
`OfficePreviewText` reads Office and OpenDocument excerpts. Preview shares the
stored Shell Link reader with Cleaner. Snapshots retain the selected path separately from
the local path used for rendering. `PreviewApplication` opens one resident
popup for the selection. `PreviewSurface` requests each item on demand as
the user moves through the selection. Moving to a different item cancels the
previous load and releases its rendering resources.
`PreviewSurface` measures the summary at the available client width.
`DesktopPopupPlacement` fits the result and the native frame within the monitor work area.
`WindowsPreviewIcon` resolves Windows association artwork on a worker,
independently of file-content loading. Preview and Software & Apps share the
native icon renderer. `PreviewSurface` owns the current file's cancellation, image decode, PDF
rendering and playback. The Open action passes the selected path to
`IProcessExecutor` for Windows shell activation. Dismissing the popup releases
preview resources. Disabling
the shortcut also unregisters Raw Input. During an app update, the settings
channel asks the resident Preview process to release the popup and exit.

## System information and Restore

`WindowsSystemInformationService` owns query definitions, normalization and the
last completed `ISystemInformationService.CachedSnapshot`. `WindowsSystemInformationQuery`
isolates local WMI calls and native object lifetimes. The service overlaps up to
four independent queries and publishes sections in catalogue order. Transient
page view models reuse that snapshot; explicit refresh replaces it. Typed values, availability and
timestamp cross the UI boundary unchanged. `ISystemInfoProvider` serves the
separate diagnostic-log summary.

`DashboardViewModel` requests the inventory categories it displays and reuses
its completed summary for 30 seconds across cached page visits. The full inventory
keeps its own snapshot. `DashboardPage` owns the visible sampling session. Its
dedicated reader collects CPU and memory counters and reuses the SysMonitor
hardware sensors and local WMI fallback for temperature. Every two seconds,
`DashboardTemperature` charts the highest reported sensor value in degrees
Celsius and identifies the sensor in the card tooltip. The chart keeps up to 60
samples per visit and leaves gaps for missing readings. Metric gauges publish
changes at their displayed precision. Quick actions use the shell journal.
The shell title bar hosts `ProgramSearch` across pages. It provides search from
the Optimize, Control, and Customize overviews. It presents results over
the shell content with an in-app acrylic backdrop. `ProgramSearchService` builds
the on-demand index from installed translations, registered Windows settings and
localized tool destinations. It rebuilds the index when the settings registry
becomes ready. A query keeps up to 12 eligible results. Exact titles rank
above title prefixes, then other title matches, then descriptions and keywords.
Ties favor shorter display titles, then catalogue order.
Results use the active language and mode. Selecting a
result records its destination in the shell
journal, including category and setting details where the page supports them.

`RestoreViewModel` owns configuration commands and restore-point presentation.
`IConfigurationService` handles configurations; `ISystemRestoreService` owns
protection state, point inventory and targeted deletion.
`WindowsRestorePointStore` isolates WMI and `SRRemoveRestorePoint` calls on worker
threads. `ISystemBackupService` owns point creation and verification.

## Storage

TimeMachine reuses paged `IChangeHistoryService` receipts for daily history.
It groups receipts by date as each page arrives.
Account-specific records carry an interactive SID and are filtered in TimeMachine.
Opening a day searches the remaining journal pages for matching receipts and
preserves their append order. The view caches matching receipts until the next
page or refresh. Each review checks recovery availability again. Timeline
pagination keeps its own cursor.
`TimeMachineService` reads saved snapshots for inspection, owns snapshot comparison,
and routes selected resources to the
registry, scheduler, preferences, Cleaner and Drivers owners. Those owners
recheck live state before writing. Cancelled batches retain completed resource
results. Preferences retain logical values, including
absence. Registry entries retain the original value kind and raw data. Drivers
export and hash the selected package before deletion, then verify its saved files
during review and before staging it again. Cleaner file receipts store path
metadata.

`TimeMachineStore` owns account-scoped manifests, driver payloads, atomic
publication, targeted snapshot deletion and expiration. `TimeMachineService`
applies the persisted retention limit and coordinates policy changes with
expiration. Listing collects retained snapshots during the same sweep.
Expiration isolates unreadable manifests and logs cleanup failures.

`AppLogEntry.Topic` stores a stable subject. `LogService.BeginTopic` scopes it to
the current asynchronous operation; nested and concurrent flows retain independent
topics. Original setting receipts keep their typed kind, group, values and batch.
`ChangeHistoryService` binds each batch to its originating asynchronous operation.
`ActivityJournalService` in Application merges saved diagnostics and receipts through
the existing storage contracts. A query session owns bounded source buffers and
reverse byte cursors. It merges buffered source heads by timestamp and source order
and closes files between pages.

`LogsAndHistoryViewModel` owns topic/type/search controls and grouped presentation.
Groups reference the original presentation rows; a new page preserves expansion.
`LogTopics` assigns message subjects when a writing workflow has no explicit topic.
Readers use the topic stored in each diagnostic record.

`AppDataPaths` in Core owns the layout beneath `%ProgramData%/DeskMole`;
path resolution performs no IO. Infrastructure's `AppDataStorage` owns explicit
initialization and validates ownership, permissions and filesystem boundaries.
Shared executables, machine state and recovery data are writable only by
Administrators and SYSTEM; account folders additionally grant their account access.
`InitializeAsync` completes before preferences, logging and feature work. It
checks owners, protected permissions and filesystem paths. It normalizes
launching-account-owned directories to administrator ownership, rejects other
owners except Administrators and SYSTEM, and rejects links and junctions before use.
It applies permissions when the owner or access rules differ from the required descriptor.

Inno Setup owns retention/deletion of the shared store and targeted Windows trace
cleanup, separately from tracked installation files. Profile registry sessions
mount offline hives only for cleanup and release them in a `finally` block. Task Scheduler
owns task and folder removal through its COM API.
The [uninstallation guide](docs/GETTING-STARTED.md#remove-the-app-and-its-data)
describes data retention and full cleanup. The uninstaller validates the store,
profile, and Prefetch boundaries before it removes traces and shared data.
Access, mount, or deletion failures stop uninstallation before it removes the
tracked installation files.

| Data | Subpath / owner |
| --- | --- |
| Personal preferences | `Users/<interactive SID>/Config/UserPreferences.json`; `UserPreferencesService` |
| Configuration snapshots including user settings | `Users/<interactive SID>/Backups/Configurations`; Application configuration services |
| Diagnostic sessions and startup log | `Logs`; Core logging services |
| Change receipts | `History/ChangeHistory.jsonl`; `ChangeHistoryService` |
| TimeMachine snapshots and recovery | `Backups/TimeMachine/<interactive SID>`; `TimeMachineStore` |
| Cleaner and uninstall recovery | `Backups/Cleaner/<protecting account SID>`; authenticated, account-bound vault |
| Hosts, event archives and power plans | `Backups/Hosts`, `Backups/EventLogs`, `Backups/PowerPlans` |
| Shared app icons and WinGet exports | `Cache/Icons`, `Cache/WinGet` |
| Optional Microsoft tools | `Tools/autoruns` stores the verified Sysinternals cache. |
| Persistent removal scripts | `Scripts` |
| Windows installation customization scripts and logs | `Unattend/Scripts`, `Unattend/Logs` |
| Installer downloads and extracted app payloads | `Downloads`, `Apps` |
| Temporary exports, scripts and WIM work | `Temp`; operation owners clean their workspaces |
| Disabled startup entries | `State/Autoruns` |
| Account completion and disabled startup state | `Users/<SID>/State/Customizations`, `Users/<SID>/State/Autoruns` |

Generated and embedded PowerShell share `AppStorageScript` for path validation,
verified atomic JSON publication and completion markers. Disabled registry startup
entries retain their command and registry type in JSON; disabled startup files
retain their bytes and source metadata on disk. Registry writes implement Windows
configuration, startup restoration and Windows integration such as file
associations, uninstall registration and Registry Editor navigation.

`LogPageReader` reads UTF-8 blocks from the end of each session. The journal
uses the returned byte cursor to load older entries. Diagnostic records use typed JSON Lines.
At session startup, retention removes sessions older than 30 days and keeps at most
50 previous sessions. Clearing diagnostics serializes with the active writer;
change history has no clear operation. System-information snapshots, process
observations and widget telemetry remain in memory.
