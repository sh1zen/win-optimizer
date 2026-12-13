# Driver catalog and downloads

**Drivers** compares devices and installed drivers with enabled official
sources. A scan collects the Windows version, build, and architecture.
It also collects the PC and board make and model, and the ordered hardware
and compatible IDs for each device. Each source checks the local model,
Windows platform, or present devices it supports. Windows Update is always
included in automatic selection. **Settings → Drivers** shows the detected
sources and saves manual source selections and NVIDIA channels. Reset the
driver settings to return to automatic selection. See the
[driver guide](../../../../docs/DRIVERS.md) for the scan and removal procedures.

## Source coverage

| Source | Coverage |
| --- | --- |
| Windows Update | Native public WUA metadata search with optional offers. Explicit acquisition requests the exact offer revision and exports bundled payloads. |
| Microsoft Update Catalog | Searches up to 12 detected IDs, up to three at a time. Examines up to six first-page listings per ID to retain up to two resolved offers in hardware order. Resolves independent listings concurrently and records offers in listing order. Uses the build requirements for the running Windows generation, reads the declared architecture and hardware IDs, and resolves files and digests through the official download dialog. |
| NVIDIA | Resolves the detected GPU through NVIDIA’s product matrix. Queries Windows and architecture-specific Game Ready and Studio releases, plus professional and legacy branches where the product can be identified. Explicit downloads request license acceptance. |
| AMD | Resolves the detected GPU or APU and identified board chipset through AMD’s product directory. Reads matching Windows release cards and chipset component versions from release notes. Keeps Adrenalin branches and optional releases separate. |
| Intel | Scoped download pages for Arc and Core Ultra graphics, Intel 7th–14th generation graphics families, Wi-Fi, Bluetooth, AX200 legacy releases, Ethernet and chipset INF packages. |
| Realtek | Public PCIe Ethernet metadata and legacy Windows 10 HDA releases. The publisher’s interactive download step opens in the browser. Components without a usable public catalog can be reviewed through Microsoft or the PC maker. |
| ASUS and MSI | Product-level driver services for a detected support model. |
| Gigabyte and ASRock | Gigabyte’s product directory and download panels, or ASRock’s public board index and product driver tables. Ambiguous revisions and challenged pages are reported. |
| Dell | Client CAB index and matching model manifests, with the complete client CAB as a fallback. |
| HP | HPIA platform and SoftPaq reference CABs for a listed SMBIOS platform and exact Windows build. |
| Lenovo | Lenovo machine-type and OS System Update manifests. Package descriptors supply the original installer names and digests. |
| Acer | The official product driver table for the detected x64 Windows PC. Records must match the model and Windows version named in Acer's package links. Use the official support page for ZIP downloads without a published digest. |

Use **Sources** to review coverage for this scan. Open a source row to read its
notices. Providers can return partial results, report an unsupported model, hit
a publisher challenge or work from cached metadata. The catalog describes
releases found in the sources and products checked.
The inventory requests the required PnP properties in one batch and associates
them with devices by instance ID. It skips calculating sizes for packages bound
only to connected devices.

## Adapter ownership

Add publisher and model rules in the producer's folder under [Hardware](../Hardware).
Each driver adapter checks the required machine, board, or component evidence and
defines its approved HTTPS destinations and source-specific request settings.
[`DriverDistributionPolicy`](../Hardware/DriverDistributionPolicy.cs) applies
that rule to each request and cache lookup.
Register adapters in [`HardwareServices`](../Hardware/HardwareServices.cs).
Drivers Settings reads names and channel options from the
[Core source catalog](../../../WinOptimizer.Core/Features/Hardware/DriverSourceCatalog.cs).

## Matching and verification

Discovery collects source metadata, package descriptors, and declared device IDs.
Windows Update offers also carry native applicability. **Driver candidates**
shows offers that pass the source's target and identifier checks. A clock marks
offers that still need package verification.
For matching Microsoft Catalog listings of the same release, Core compares all
download URLs and published digests. It keeps one row when they match and the
listings target the same connected devices. The row retains the source references
and uses the first applicable listing for download.

After the user selects a download, verification uses exact PnP identifiers in
signed INF Models sections applicable to the running Windows version.
Device-specific hardware IDs retain subsystem and revision fields. The comparison
uses the installed device's driver date and version and the matching DDInstall
section's `DriverVer`, inheriting the INF's global value when needed.
Software-component drivers are compared with their own installed bindings. Component
details show the Models section, version, and signed catalog evidence.

The app selects a verified upgrade per device and comparable release channel,
preferring device-specific matches before newer dates and versions. OEM
recommendations come from publisher metadata.

The default filter requires verified WHQL evidence for matching INF/catalog pairs.
Turning off the filter also admits valid Authenticode signatures from publishers
in the Windows Trusted Publishers store. A publisher WHQL claim and a valid
installer or catalog signature are displayed separately.
**Sources** shows metadata coverage. **Download selected** starts a cancellable
operation with a 2 GiB transfer limit per package. The app applies the matching
and certification rules before publishing the verified package.

## Acquisition and cache

Downloads follow publisher-provided HTTPS URLs through approved distribution hosts.
Archives need published digest evidence for publication. Executable packages require a
valid Authenticode signature. Driver inspection reads CAB, ZIP and 7z archives and
supported signed self-extractors, including one level of nested archives. Installers
that unpack only at run time retain an explicit inspection limitation. Packages that
require a CAPTCHA or publisher-managed license step offer a link to official support.

The app saves the original package after confirming its verified content hashes. It removes
workspace files on cancellation or failure. Scans and package operations
leave the Windows Driver Store unchanged.

Usable metadata is reused for 12 hours and revalidated with publisher HTTP validators
where available. During an access challenge the scan reports the block and can use
earlier usable metadata. The metadata cache keeps up to 14 days of data and is pruned
toward 256 MiB.
Verified payloads are reused for seven days and pruned toward 4 GiB. Pruning runs on
subsequent catalog or package activity. Saved downloads remain available in the Drivers
download folder.
