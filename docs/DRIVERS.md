# Scan, download, and remove Windows drivers

## Check for driver updates

![Drivers scan results with sample unused packages and tabs for disconnected devices and driver candidates](images/drivers.jpg)

1. Open **Drivers**.
2. Select **Scan**. Follow device detection, source checks, and results preparation
   in the progress card. The scan reads catalog metadata and package descriptors.
   Select **View details**
   to show the installed driver versions for connected devices in the progress
   card. Select **Cancel scan** to stop at any time.
3. Open **Sources** to see which driver sources the scan could check. Open a row
   for that source's notices.
4. Open **Driver candidates** to review offers from official sources. The clock
   beside a driver name marks an offer that still needs package verification.
   Compare the listed release, package size, and available device information.
   Microsoft Catalog listings for the same download and matched devices appear
   in one row. Open the row details to see its source references.

Verified candidates appear first. Their signed INF matches a connected device
and the running version of Windows. The app compares the driver date and
version from the device's applicable INF install section with the installed
driver and selects the best verified update for each matching device and release channel.

The app enables **Only show WHQL-tested driver updates** by default in
**Settings → Drivers**. The app enables Windows Update and selects other
sources based on the detected PC, motherboard, and connected devices.
For example, it enables ASUS for a supported ASUS model and NVIDIA for a
connected NVIDIA GPU. Acer is available for supported Windows PCs.
Use a source switch to save your own selection. Reset **Settings → Drivers**
to restore automatic selection. Use **Filter settings** to edit scan
preferences from the results page, then select **Scan again** to apply them.

Select **Download selected** to download and verify the chosen packages. Review
the publisher license when prompted. The app checks the signed INF, the upgrade
match, and the saved WHQL filter before it saves a package under
`%ProgramData%\win-optimizer\Downloads\Drivers`. The clock disappears when an
offer becomes a verified candidate.
Select **Open official support** if the publisher manages the download.

Open the task icon in the title bar and select **Cancel** to stop a download. Scans
and downloads read driver information without changing device bindings. See
[official driver sources, package verification, and downloads](../src/WinOptimizer.Infrastructure/Features/Drivers/README.md).

## Remove unused packages or disconnected devices

1. Select unused packages or open **Disconnected devices** and use **Search
   devices** to find entries by name or instance ID. The table checkbox selects
   the results currently shown. Individual selections stay selected across
   searches and categories.
2. Select **Uninstall selected**.
3. Confirm removal.
4. Examine the results for failures and restart requirements.

Removal requires administrator permissions. The app checks the current
inventory again and protects bound, changed, inbox, and boot-critical packages.
Select a disconnected device only if you intend to remove its registration.
Windows can detect the device again when you connect it. To remove its
driver package, select the package separately.

Cancellation stops the queue between Windows removal operations. The results
show the operations that completed. See
[driver package recovery](CONFIGURATION-RECOVERY.md#driver-package-and-cleanup-recovery).
