# Clean junk files and maintain disks and the registry

## Scan and clean

![Cleaner scan options alongside a sample cleanup report showing items removed, errors, and estimated disk space freed](images/cleaner.jpg)

1. Open **Cleaner**.
2. Select the scan options.
3. Select **Scan**. The progress card highlights the active scan area. Use
   **View details** for live output or **Cancel scan** to stop.
4. Select a category on the left.
5. Select the items to clean on the right.
6. Select **Clean selected items**.
7. Review the selected operations and any backup or restart information, then
   confirm the cleanup.

Use **Select all results** or **Clear selection** to change selections across
the scan. Each category shows the numbers of items found, selected, and
protected. Changing the category keeps the selections and expanded groups.

Cleaner saves the scan options. Scan again after you change the options or
before you start a second cleanup. Failed or canceled scans supply no cleanup
plan.

Use **Settings → Cleaner** to change the scan targets, file age, registry
categories, deep scan, cache locations, or drive. Privacy, junk, registry,
and shortcut scans each have an **Accounts to scan** card below their options.
Cleaner selects the signed-in account by default. Clear all accounts to scan only the enabled
common locations. Cleaner reports unavailable profiles.

## Scan coverage and protections

| Scan | Coverage and limits |
| --- | --- |
| Junk files | Default locations include user and Windows temporary folders, diagnostic logs, WER reports, crash dumps, temporary Internet files, thumbnails, and DirectX shader caches. Diagnostic logs include CBS archives and DISM, Setup, and Windows Update logs. Cleaner uses your saved exclusions. You can add installed-app LocalCache and TempState folders. These rules exclude Windows Installer, the component store, and Prefetch. |
| Privacy traces | Cleaner checks known browser cache and history locations and Windows and app traces. You can add Office and WinRAR history, jump lists, offline browser caches, and Defender support logs. Removal of jump lists also removes pinned items. The scan can miss portable apps and custom paths. |
| Broken shortcuts | Cleaner checks selected desktop, Start menu, and recent-document locations for confirmed missing local targets. It keeps shortcuts with unresolved or unavailable network targets. The recent-document scan is on by default and has a separate switch from the privacy-history scan. Cleaner reports a result only once if two scans find it. |
| Registry cleanup | Cleaner checks typed references in the applicable registry views. Select each registry value that you want to remove. Service, virtual-device, and firewall findings are diagnostic. Cleaner checks references and file evidence again before cleanup. |
| Registry defragmentation | Cleaner checks the standard Windows system hives and the hives of the selected registry accounts. See the [compaction procedure](#defragment-the-registry). |
| Disk optimization | Disk analysis shows the target drive and the full Windows report. You can select the report text. |

Cleaner lists recent junk files and protects them by default if their
modification age is less than seven days. You can set the limit from 0 to
365 days. Set it to 0 to include recent inactive files.

Cleaner protects locked files and files that an app uses after the scan starts.
The results show the reason and prevent selection. Close the app that uses
the file. Then scan again.

## Read results and check recovery options

The cleanup report keeps the scan layout. Select a category on the left to
see its totals on the right. The totals show how many items Cleaner found,
how many you selected, and how many operations completed, failed, or did
not start. Cleaner also shows how many items it removed.

Expand a group below the totals to inspect the remaining items. The list
includes items you left unchecked and selected items that failed or did
not run. Protected items count toward the totals only. Completed operations
stay out of the list even if you canceled the cleanup. Scan again to make
a new selection.

**Selected data size** includes file lengths and estimated registry-value data.
The estimate excludes registry metadata and measures selected data only.
Cleaner estimates disk space freed from files that it removed. Category
details show file space and removed registry data where applicable. The
report counts maintenance as completed operations and shows sizes in B, KB,
MB, or GB.

Open **View details** during the scan. Keep the dialog open to read notices
when the scan finishes. Use the cleanup task's details for diagnostic output.

Cleaner backs up eligible files and registry values by default. Check the
backup status in the confirmation dialog before you clean.

Use [TimeMachine](CONFIGURATION-RECOVERY.md#driver-package-and-cleanup-recovery)
to restore supported registry values. File deletion records contain only
path information. The app has no screen for restoring a complete Cleaner
backup. The recovery API can list backups and restore missing items. It
preserves current data if there is a conflict.

## Defragment the registry

The standard scan checks `SOFTWARE`, `SYSTEM`, `SAM`, `SECURITY`, and `.DEFAULT`.
It also checks each selected account's `NTUSER.DAT` and `UsrClass.dat` when present.
The results show the space estimate or the reason a hive could not be checked.
Select eligible `SOFTWARE`, `SYSTEM`, `.DEFAULT`, `NTUSER.DAT` and `UsrClass.dat`
files with significant savings. `SAM` and `SECURITY` remain diagnostic only.
Separate snapshots cannot guarantee a consistent account and security database.

1. Scan **Defragment registry** with administrator rights.
2. Review the space estimates. Select only the files you intend to compact.
3. Close applications and finish updates before you apply the selection.
4. For active hives, review the additional warning before you confirm.
   Windows will use a copy prepared now. You can lose registry changes
   made after the export, including changes made during shutdown.
5. Check each result. If replacement is pending, restart Windows immediately.
   Cleaner does not restart the computer. Scan again after restart to compare
   file sizes. Cleaner checks the backup digest and compares current data
   and permissions with the backup. Windows can legitimately change values
   during restart. A difference does not establish corruption.

Cleaner requires a protected backup directory on the same volume and
savings of more than 4 KiB. It does not need ADK or Windows PE.

For a signed-out profile, Cleaner releases its temporary mount and compacts
a private copy of a clean `NTUSER.DAT` or `UsrClass.dat`. It compares keys, value types, data
and security descriptors, including different permissions on child keys.
It checks the original and installed files after replacement.

For active hives, Cleaner compares
two exports before it requests replacement at the next Windows start.
Pending requests do not count as completed operations. Each request is
independent. There is no automatic recovery if Windows fails to start.

An error on one hive does not undo earlier successful operations. Keep
the `.hiv`, `.source`, and `.sha256` files in the protected `hive-*` backup
folder together. Recovery from a retained backup is manual. Verify the
source and digest first. Restoring an old hive can discard later changes.

## Clear Windows event channels

1. Open **Cleaner → Events cleanup**.
2. Select the event channels to clear.
3. Check the selection count and file size above the list.
4. Select **Clear selected logs** and confirm.
5. Examine the result below each affected channel.

Windows creates EVTX backups. The results show failures and archive
verification errors for each channel. Partial cleanup shows a summary.
Complete failure or an archive problem shows an error. Use Event Viewer
to open an archive.
