# DeskMole privacy policy

This notice covers DeskMole for Windows, version 26.12.30. It describes the desktop app and its optional extensions. Microsoft processes Store account, installation and distribution data separately.

## What DeskMole accesses on your PC

DeskMole requests administrator access at startup. This lets it inspect and maintain Windows, including protected files and settings. The data it reads depends on the features you use.

- The dashboard and system tools read device information, hardware identifiers, Windows configuration, installed software, drivers, running processes, network information and performance counters.
- Cleanup, recovery and preview features can read file names, paths, contents, user profiles, application traces, registry entries and Windows event logs. An administrator can access data from other accounts on the PC.
- Network tools can display saved Wi-Fi profiles and passwords in plain text. Keep this view private.
- Preferences can include your language, pinned items and a weather location. Backup and history features record settings, actions and recovery data so you can review or reverse supported changes.

DeskMole processes this information locally for these functions. It does not automatically send your diagnostic logs, personal files or Wi-Fi passwords to the developer.

## When information leaves the PC

Online services receive your public IP address, request time and technical request information. The service you contact can process and retain this information under its own privacy policy.

| Feature | Recipient and purpose |
| --- | --- |
| App updates | DeskMole contacts GitHub for release information and requested downloads. When enabled, background checks run approximately once a day. |
| Software and tools | WinGet sources, Microsoft and software publishers receive search terms, package identifiers or download requests to find, install or update software. |
| Driver search and downloads | Windows Update, Microsoft Update Catalog and hardware vendors may receive hardware IDs, firmware identifiers, model details and Windows version information to identify compatible drivers and provide packages. |
| Weather | Searching for a place sends the search text to Photon at komoot. The weather widget sends the selected latitude and longitude to Open-Meteo when it refreshes forecasts. |
| Network tests | The speed test exchanges test traffic with Cloudflare. Other network checks contact the selected hosts or DNS servers to measure connectivity. |

DeskMole does not sell personal information or use it for targeted advertising. External websites, installers and tools that you open have their own data practices.

## Storage, retention and your choices

DeskMole stores preferences, logs, change history, cached downloads and recovery data under `%ProgramData%\DeskMole`. It uses Windows permissions to restrict access. Administrators and SYSTEM can access protected storage. Account-specific folders also allow access by the corresponding account. Treat exports and backups as sensitive.

At log startup, DeskMole removes diagnostic sessions older than 30 days and keeps up to 50 prior sessions. This limit does not apply to all files. Other records can remain until a feature's retention limit applies or you remove them. Files you export remain at the location you choose.

- Turn off automatic update checks or the weather feature to stop their background requests. Skip online searches and tests if you do not want to contact those services.
- Review your saved preferences, clear diagnostics or remove unneeded backups. Keep recovery data until you are sure you no longer need it.
- Do not assume uninstalling the app removes shared data. Before removing remaining data, close the app and its extensions, save any recovery files you need and check whether other users rely on them. Removing backups can prevent recovery.
- To ask about data held by a third-party service, contact that service directly.

## Contact

For privacy questions, corrections or deletion requests related to information you shared with the project, contact the DeskMole maintainer through [GitHub Issues](https://github.com/sh1zen/DeskMole/issues). Issues are public. Describe the request without including personal information. Never post passwords, unredacted logs, identifying screenshots or private files. The maintainer cannot access or remove data stored only on your PC.
