# Disks

Open **Disks** in the sidebar and select a tool card. Use the app's **Back**
button to return to the overview. Actions that modify
files, permissions, or devices are available in **Normal** mode.

| Operation | How to use it |
| --- | --- |
| **Unlock and force delete** | Select one file. Use **Find locking processes** to see names and PIDs, **Unlock file** to close the processes holding it open, or **Force delete** to permanently remove the file and close its lockers if needed. |
| **Repair permissions** | Select a file or folder and confirm **Reset inherited permissions**. Windows replaces the selected item's custom access rules with the defaults inherited from its parent. |
| **Previous versions** | Select a file or folder, or enter its original path if it is missing. Find a version in an existing Windows shadow copy, select it, and choose a folder for the restored copy. The restored item keeps its name. Choose a destination where that name is available. |
| **Verify SHA-256** | Drop files or folders onto the selection area, or click it to open the Windows picker. Calculate one digest per item. An optional 64-character digest is compared with each item. |
| **Safely eject USB** | Select USB storage with an assigned drive letter and eject it. Windows attempts to eject the physical device and all its volumes. If a process vetoes the request, the app shows its name and PID when Windows supplies them. |
| **Recover deleted files** | Scan a local volume. Review file health, filter the results, and select files to recover. Choose a destination folder. |
| **Analyze and defragment** | Choose a fixed volume and analyze it or start optimization. Windows selects the operation for the storage type, such as defragmentation on a hard disk or retrim on an SSD. |

## Verify SHA-256

Drop one or more files or folders onto the selection area. You can also click
the area and select files in the Windows dialog. Use **Select folders** in
that dialog to pick one or more folders. A new selection replaces the
previous list.

Select **Calculate SHA-256**. If you enter an expected digest, the tool
compares each item's digest with it. A folder digest includes relative names,
empty folders, and file contents. Compare it with a folder digest from this
tool.

## Recover deleted files

1. Select the local NTFS, FAT or exFAT volume that contained the files. The app
   highlights the selected volume. Select **Scan for files** in the top banner.
   Check the source volume and progress
   in the same banner. The scan reads surviving filesystem records and the
   accessible Recycle Bin for your account on the selected volume.
2. Select a child folder to open it. Select a segment in the path above the
   results to return to a parent folder. Open the folder menu to choose the
   volume root, **Desktop**, or **Unknown location** when available. Select
   **All files** in the path to search the entire catalog. Use the file type
   and quality filters together, or search for a name or path. Use `*` for any number of
   characters and `?` for one character.
   For example, enter `*.jpg` to find JPEG files with that extension. Search
   covers the selected folder and its subfolders.
3. Check the **Health** column. The percentage estimates the share of the
   file that the scan can reconstruct. The quality filter shows complete,
   estimated, partial or unavailable files. Check complete or estimated files
   to recover them. Partial and unavailable files stay visible for review.
   The summary below the results shows the number selected and the number
   shown out of the scan total. The selection stays active when you change
   folders or filters. Select **Recover selected** and choose an existing folder.
4. Open the output folder from the result. WinOptimizer creates a new
   `Recovered-…` folder, recreates known source folders and puts files with an
   unknown path in `_Unknown location`. Files with duplicate output names
   receive a numeric suffix.

You can select a folder on the source volume. WinOptimizer reads the selected
files into available memory before writing there. If the selection exceeds the
memory budget, select fewer files or choose another volume. A different volume
also protects other deleted files from being overwritten by the recovery.

Results depend on the surviving metadata and data. Select the volume that
contains the configured Desktop if Windows redirected it. A file in the
Recycle Bin appears under its original path when its index survives. After
the bin is emptied, the scan can use surviving index and payload records.
On NTFS, recovery supports the uncompressed, unencrypted default stream.
On FAT and exFAT, the scan follows readable directory entries. A missing
cluster chain can make the file content an estimate, even at 100% health.
The allocation map can change after the scan. SSDs can discard deleted data
while their clusters are free. Review per-file errors after recovery.
For signature-based recovery or a damaged or reformatted volume, see
[Microsoft Windows File Recovery](https://support.microsoft.com/en-us/windows/experience/backup-recovery/windows-file-recovery).
