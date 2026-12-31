# Administrator access in DeskMole 26.12.30

DeskMole requests administrator access through Windows User Account Control
(UAC) when you open the main app. Decline the request to stop startup.
The main process stays elevated until you close it. This includes the dashboard
and read-only views. Test mode stages supported changes but does not reduce
the privileges of the process.

## Why the app requests access at launch

DeskMole keeps machine recovery data separate from ordinary user files.
Before the dashboard loads, it prepares protected folders, checks ownership,
and applies access control lists. This prevents a standard user from replacing
shared recovery files used by a later elevated restore. If preparation fails,
DeskMole reports the problem and exits. Do not grant everyone write access
to work around this error.

An ordinary desktop process can display system information. Full trust alone
does not give it permission to change the Windows Driver Store or replace the
system hosts file. A user profile can hold preferences but cannot by itself
provide a trusted store for machine recovery data. A separate privileged
helper could narrow the scope of elevation. That design would require moving
storage preparation and protected operations behind a validated interface.
This release performs them in the elevated session.

## Write targets and safeguards

| Operation | Destination and controls |
| --- | --- |
| Startup and app data | `%ProgramData%\DeskMole` contains state, logs, history, backups, caches, downloads, tools and temporary files. Account data uses `Users\<SID>` under this root. Protected directory setup rejects links and junctions in the path. It checks existing ownership and assigns ownership to Administrators. |
| Hosts editor | The editor targets `%SystemRoot%\System32\drivers\etc\hosts`. It validates syntax and checks for external edits. It rejects a linked file, backs up the original under `%ProgramData%\DeskMole\Backups\Hosts`, and uses a temporary file for replacement. Saving requires Normal mode. |
| Driver maintenance | Scanning does not install or remove drivers. After confirmation, DeskMole passes a validated OEM INF name or an exact device instance ID to Windows PnPUtil. Windows manages the Driver Store and device registration. Removal does not request forced deletion or automatic restart. |
| Cleanup and recovery | Review the files, folders and registry entries in the selected operation. Deletion, permission changes and restores can affect protected locations and other accounts. Recovery coverage varies by operation. |
| Exports and installation media | The destination depends on your selected export file, recovery folder or Windows media workspace. Check the path before continuing. |
| Windows settings and software | Selected actions can change user and machine registry keys, network settings, power plans and scheduled tasks. Windows tools and software installers manage their own destinations. |

These are operation-specific destinations. The app has no process-wide
filesystem sandbox. Review the target of each action before applying it.

## Inspect the app without applying changes

On a test PC, open DeskMole and approve UAC. Open **Drivers** and select
**Scan**. Review the inventory and source coverage. Stop before **Uninstall
selected**. You can also inspect the hosts file without saving it. Startup
and scans can still write local state, logs and caches.

See [driver maintenance](DRIVERS.md), [configuration and recovery](CONFIGURATION-RECOVERY.md)
and the [privacy policy](../PRIVACY.md). For support, use
[GitHub Issues](https://github.com/sh1zen/DeskMole/issues). Remove private
paths and identifiers before posting.
