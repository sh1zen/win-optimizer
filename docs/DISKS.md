# Disks

Open **Disks** in the sidebar and select a tool from the grid. Use the app's
**Back** button to return to the overview. Choose a file, folder, or drive in
the input card. Run the operation from the **Actions** card. On a narrow
window, the actions appear below the input. Check the **Results** card
after the operation.
Actions that modify files, permissions, or devices are available in
**Normal** mode.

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

Drag one or more files or folders from File Explorer onto the drop area.
You can also click the area and select files in the Windows dialog. Use
**Select folders** in that dialog to pick one or more folders. A new
selection replaces the previous list.

Enter an expected digest to compare it with each item. Select
**Calculate SHA-256** and check the results card below the input card.
A folder digest includes relative names, empty folders, and file contents.
Compare it with a folder digest from this tool.

## Recover deleted files

1. Select the local NTFS, FAT or exFAT volume that contained the files. The
   selected card is highlighted to its rounded edges. Each card shows the file
   system, used space, and total capacity. Select
   **Scan for files** to read surviving filesystem records and your Recycle Bin.
   Select **Deep scan** to include a search for file signatures in the
   volume's free clusters. Check the source volume and progress in the banner.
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
   The file list scrolls above the selection bar. The bar shows the number
   selected and the number shown out of the scan total. The selection stays
   active when you change folders or filters. Select **Recover selected** and
   choose an existing folder.
4. Open the output folder from the result. WinOptimizer creates a new
   `Recovered-…` folder, recreates known source folders and puts files with an
   unknown path in `_Unknown location`. Files with duplicate output names
   receive a numeric suffix.

You can select a folder on the source volume. WinOptimizer reads the selected
files into available memory before writing there. If the selection exceeds the
memory budget, select fewer files or choose another volume. A different volume
also protects other deleted files from being overwritten by the recovery.

### Deep scan

Deep scan looks for supported headers at cluster boundaries. It checks the
structure and end of each candidate. It searches contiguous free space for
files up to 8 GiB. Individual formats also have their own size limits.

| Format | Extensions |
| --- | --- |
| Documents and books | PDF, RTF, EPUB |
| Word | DOCX, DOCM, DOTX, DOTM |
| Excel | XLSX, XLSM, XLSB, XLTX, XLTM |
| PowerPoint | PPTX, PPTM, POTX, POTM, PPSX, PPSM |
| OpenDocument | ODT, OTT, ODM, ODS, OTS, ODP, OTP, ODG, OTG, ODF, ODB |
| Archives | ZIP, including ZIP64 |
| Images and audio | JPEG, PNG, GIF, WAV |

Deep scan identifies ZIP-based documents from their declared media types.
It lists recognizable archives with unknown document types as ZIP. A PDF
with incremental changes may be recovered at its first valid revision.

Files found by signature appear as **Estimated** under **Unknown location**.
WinOptimizer assigns a name from the starting cluster and the detected
extension. If the standard scan already has a complete entry for the same
disk range, the results keep that entry with its original name. Restore
checks the current allocation and verifies that the bytes match the scan.
Deep scan uses the allocation map of a mounted volume. Overwritten or
discarded data and files split across nonadjacent clusters can remain
unrecoverable.

### Recovery conditions

Select the volume that contains the configured Desktop if Windows redirected
it. A file in the
Recycle Bin appears under its original path when its index survives. After
the bin is emptied, the scan can use surviving index and payload records.
Recycle Bin index files are excluded from the results. A surviving payload
can appear with its generated name when the original path is unavailable.
On NTFS, recovery supports the uncompressed, unencrypted default stream.
The scan can join surviving NTFS data extents referenced by a resident
attribute list. An incomplete map can leave a file partially recoverable.
On FAT and exFAT, the scan follows readable directory entries. A missing
cluster chain can make the file content an estimate, even at 100% health.
For raw disk data, 100% health means the scan could account for every logical
byte using the surviving metadata and allocation map. A cluster can appear
free after an SSD discards its original bytes. The allocation map can also
change after the scan. Review per-file errors after recovery.
