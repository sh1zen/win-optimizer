# Battery charge providers

`BatteryChargeService` reads the computer and battery inventory and asks
[`BatteryModelCatalog`](../Hardware/BatteryModelCatalog.cs) for the firmware provider
and any official support route. The service validates the requested percentage,
applies it with that provider, and checks fresh firmware readback.
When Windows reports one battery, the service also checks whether it is still
charging above the reported limit. The page checks that condition when opened
and after applying a limit. Discovery does not apply settings. Writes require
normal application mode and the appropriate firmware/Windows permissions.

## Model-specific code

Keep identity rules, support links, machine types, and firmware checks in the
manufacturer's battery files under [Hardware](../Hardware). For example, the
[Lenovo folder](../Hardware/Lenovo) contains its battery firmware and charge driver
next to its driver catalog adapter. Register firmware providers and list their
support rules in [`BatteryModelCatalog.cs`](../Hardware/BatteryModelCatalog.cs).
List a support rule on its own for manufacturers that only offer OEM guidance.
The service and view use the returned capabilities and setup data.

## Battery readings

Every discovery reads active standard Windows battery WMI classes through the same
boundary. `BatteryTelemetryReader` joins static data, full capacity, status, cycle
count and temperature by `InstanceName`, keeping batteries separate even when
providers return different orders or incomplete data. Failures identify the source
and do not disable independent OEM charging controls. Missing sensors and unknown
sentinels remain unavailable. A zero cycle count does not establish counter support.

Capacity and rates are converted to Wh/W only when capabilities establish absolute
units. Voltage is converted from mV to V, and battery temperature from tenths of
Kelvin to Celsius. Health is full capacity divided by design capacity; wear is the
nonnegative loss from 100%. Current is estimated from the active power flow and
voltage. Runtime is remaining energy divided by discharge power while discharging;
it varies with workload. These readings do not measure total AC wall power.
The page displays the reading time. Initial discovery, support rechecks and applying
a charge limit collect fresh readings. Charge-limit controls sit above battery
details and power readings. The selector offers firmware-supported percentages:
60%, 70%, and 90% are available on compatible Dell custom ranges and ASUS endpoints.
Acer, Lenovo, Framework, and LG offer fixed 80% and 100% choices on supported
hardware. Dynabook and Toshiba offer 80% when BIOS Eco Charge Mode is writable.
Surface offers 80% when the battery driver reports fixed charging support.
Compatible MSI models also offer 60%.

Windows contracts: [static battery data](https://learn.microsoft.com/en-us/windows/win32/api/batclass/ns-batclass-battery_wmi_static_data),
[status and rate units](https://learn.microsoft.com/en-us/windows/win32/power/battery-status-str),
[relative capacity and cycle counters](https://learn.microsoft.com/en-us/windows/win32/power/battery-information-str),
[temperature units](https://learn.microsoft.com/en-us/windows/win32/power/battery-query-information-str).

| Manufacturer | Existing endpoint | Offered limits |
| --- | --- | --- |
| Dell | Agentless BIOS WMI attributes | Advertised custom ranges and Standard mode |
| HP | Instrumented BIOS Battery Health Manager | Advertised legacy and current 80% and full-charge modes |
| ASUS | Installed System Control Interface driver | Readable charge-limit endpoint |
| Acer | `root\wmi:BatteryControl` | Fixed 80%/100% when health mode is advertised |
| Lenovo | Power Manager driver on compatible single-battery ThinkPads, or Energy Management driver on listed Legion and LOQ machine types | 80% or full charge |
| MSI | `root\wmi:MSI_ACPI` on the listed boards and firmware | 60%, 80%, or full charge |
| Framework | Installed Windows Chrome EC driver with the charge-limit command | 80% or full charge, subject to the existing minimum |
| LG | Active `root\wmi:Method_ULong2` endpoint from LG Platform Manager (`ACPI\LGEX0820`) | 80% or 100% when firmware reports a compatible threshold |
| Dynabook / Toshiba | BIOS WMI advertises writable Eco Charge Mode | 80% |
| Microsoft Surface | Surface Battery Client Driver or Surface Integration device | 80% when firmware advertises fixed charge mode |
| Samsung | OEM app or firmware guidance | Charging controls from the manufacturer on supported models |
| Other manufacturers | Manufacturer guidance | No direct control without a compatible provider |

## Restart threshold

Dell's Custom mode provides separate start and stop thresholds. The **Resume
charging** selector offers fixed levels below the stop limit, relative options
10 or 20 percentage points below it, and **Soonest supported** for the highest
accepted restart threshold. The choices follow the advertised start range
and increment and must be at least five points below the selected stop limit.
For example, with an 80% stop limit, 20 points below the limit sets a 60% restart
threshold. A 100% stop limit can use **100% (Standard charging)** or a supported restart
threshold in Custom mode. Apply verifies firmware readback, and the firmware retains
the settings after the app closes. See [Dell's charging attribute reference](https://dl.dell.com/topicspdf/command-powershell-provider_reference-guide4_en-us.pdf).

## Installing OEM support

`BatteryModelCatalog` resolves official installation routes, package names, and help
links from the manufacturer's support rule. `BatteryChargeState.Issue` distinguishes an absent interface, unsupported or
locked firmware, access denial, failed discovery and a manufacturer without a direct
provider. A recommendation is independent of `SupportedLimits` and cannot enable writes.
For ASUS, device-open errors 2/3 mean the existing driver endpoint is unavailable;
error 5 means access denial, and other errors retain their diagnostics.

Select **Install OEM support…** to open the catalogued official route and choose
the exact model and Windows version. **Optional driver updates** opens Windows
Settings for relevant driver-based routes; firmware-only paths use **Check model
support…**. Access denial, locked settings and read errors show corrective guidance
without installation actions. Unknown manufacturers receive no package suggestion.

Installation actions are unavailable in Test/review modes. Recheck is read-only,
reruns discovery, and removes the helper only when firmware control is detected.
Devices without a direct provider use their OEM app's charging controls where
supported. Installing OEM software does not establish firmware capability.

OEM references: [ASUS](https://www.asus.com/support/faq/1045651/),
[Lenovo ACPI driver recovery](https://support.lenovo.com/us/en/solutions/ht513315),
[HP firmware support](https://support.hp.com/us-en/document/c06465959),
[MSI Battery Master](https://us.msi.com/support/technical_details/NB_Laptop_Battery),
[Samsung Settings](https://www.samsung.com/us/support/galaxy-battery/galaxy-book-battery/),
[LG](https://www.lg.com/us/support/help-library/lg-laptop-battery-battery-is-charged-only-up-to-80--20154629826640),
[Surface Smart Charging](https://support.microsoft.com/en-us/surface/battery/smart-charging-on-surface),
[Framework UEFI](https://guides.frame.work/Guide/Enabling%2BBattery%2BSaver%2BFunctionality%2Bin%2BBIOS/392), and
[Dynabook / Toshiba Eco Charge Mode](https://support.dynabook.com/support/viewContentDetail?contentId=4009346).

## LG Platform Manager

`LgBatteryFirmware` requires one active physical `ACPI\LGEX0820` instance of
`Method_ULong2`. `GetULong` reads offset `0x10C`. The low byte of `OutData` must
report 80 or 100 and `OutStatus` must report success. `SetULong` uses the same
offset, the new percentage, and `Flags=0`. The app confirms the change with a
fresh read. Install the LG software and driver for the exact model if the
endpoint is missing. See the [LG driver catalog entry](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=dde20d84-12a6-4d27-9a4f-663f525d15e5)
and the [public LG firmware command reference](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lg-laptop.c).

## Dynabook and Toshiba Eco Charge Mode

`DynabookBatteryFirmware` checks `QueryBiosSettings` for `ecoChargeMode` and
`QueryBiosSettingsParameter` for the supported values. The setting must allow
writes and the BIOS must expose the documented `BiosSetting` instance. Apply
enables Eco Charge Mode and confirms the setting by reading it again. The app
offers only the 80% mode. When Eco Charge Mode is off, the current limit is
unknown. See the [Dynabook BIOS WMI guide](https://aps2.support.emea.dynabook.com/kb0/TSB3803HR0000R06_dynabook-BIOS-WMI-Interface-Guide.pdf)
and [Eco Charge Mode](https://emea.dynabook.com/eco-charge-mode).

## Surface Smart Charging

`SurfaceChargeDevice` locates a unique active battery client or integration
interface. `SurfaceBatteryFirmware` reads the firmware's mode mask before it
offers a fixed 80% limit. Apply sends the fixed mode and threshold. A fresh
read must report both fixed mode and 80% to confirm the change. Adaptive and
unlimited modes have no fixed limit. Use the Surface app to switch to a different
mode. See [Microsoft Smart Charging](https://support.microsoft.com/en-us/surface/battery/smart-charging-on-surface)
and the [public driver protocol reference](https://github.com/TonbiLX/surface-charge-limit#how-it-works).

## Acer protocol

`AcerBatteryFirmware` uses the existing `root\wmi:BatteryControl` endpoint through
the shared WMI boundary:

1. Query active `BatteryControl` instances. Prefer a unique APGe instance, otherwise
   require a single active instance. Reject ambiguous or unnamed endpoints.
2. Invoke `GetBatteryHealthControlStatus` on the selected instance with byte-valued
   `uBatteryNo=1`, `uFunctionQuery=1`, and two zero reserved bytes.
3. Require bit `0x01` in `uFunctionList`. Decode `uFunctionStatus`, a five-byte array:
   the first byte being nonzero means 80% health mode; zero means full charging.
4. Invoke `SetBatteryHealthControl` with `uBatteryNo=1`, `uFunctionMask=1`,
   `uFunctionStatus=1` for 80% or `0` for 100%, and five zero `uReservedIn` bytes.
   Calibration and other firmware functions are independent of this mask.
5. Require a zero `uReturn` value from `SetBatteryHealthControl` and reread
   health mode through the service before confirming the requested setting.

The protocol addresses battery number 1. Its firmware capabilities and permission
requirements vary by model. The endpoint being present does not establish that
health mode is supported. A failed read leaves direct control unavailable and
publishes the diagnostic. OEM tools or firmware resets can change the setting later.
No service configuration or driver installation is part of this workflow.

References: [Acer's feature documentation](https://community.acer.com/en/kb/articles/19027-battery-charge-limit-function-on-acer-notebooks),
[Acer WMI battery driver](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/acer-wmi-battery.c).

## Lenovo charging control

`LenovoBatteryFirmware` uses the Windows product name and machine type to select
the charging interface. It checks the installed driver and reads the charge
setting before it offers either percentage. Unsupported models keep the Lenovo
Vantage support path.

- On compatible ThinkPads with one battery, Power Manager programs the primary
  battery to stop at 80% and resume below 75%. Selecting 100% clears both
  thresholds and restores automatic charging. The provider verifies both driver
  values after a write.
- On the machine types below, Energy Management reads and changes the firmware's
  Conservation Mode. The app turns off rapid charging first if it is active.
  Selecting 100% turns off Conservation Mode. The service confirms the resulting
  mode through a new read.

| Product | Machine types |
| --- | --- |
| [Legion 5 Gen 7](https://download.lenovo.com/pccbbs/pubs/legion_5_15_7/html_en/EN/ug_notice.html) | `82RB`, `82RC`, `82RD`, `82RE` |
| [Legion Slim 5 Gen 8 (16-inch)](https://download.lenovo.com/pccbbs/pubs/legion_slim_5/html_en/EN/common_topics_2022-8_RTM_updated/intro_battery_mode_conservation.html) | `82Y9`, `82YA`, `82YB` |
| [Legion 9i Gen 8](https://download.lenovo.com/pccbbs/pubs/legion9_16irx8/html/html_en/moreinfo_stay_energetic.html) | `83AG` |
| [Legion Pro 7i Gen 9](https://download.lenovo.com/pccbbs/pubs/legion_pro7_16/user_guide/en/help_stay_energetic.html), [Pro 5i Gen 9](https://download.lenovo.com/pccbbs/pubs/legion_pro5_16irx9/ug/html_en/en/common_topics_2022-8_RTM_updated/intro_battery_mode_conservation.html), [5i Gen 9](https://download.lenovo.com/pccbbs/pubs/legion5_16irx9/html_en/EN/ug_notice.html), [7i Gen 9](https://download.lenovo.com/pccbbs/pubs/legion_slim7_16irx9/user_guide/en/help_stay_energetic.html) | `83DE`, `83DF`, `83DG`, `83FD` |
| [Legion 5 and 5i Gen 10 (15-inch)](https://doi-product-assets.s3.amazonaws.com/pub/User-Manual/1086059928.pdf#page=5) | `83F0`, `83F1`, `83LY`, `83M0`, `83N2` |
| [LOQ Gen 8](https://download.lenovo.com/pccbbs/pubs/loq_15_16/html_en/EN/ug_notice.html) | `82XT`, `82XU`, `82XV`, `82XW`, `82YC`, `83EU` |
| [LOQ Gen 9](https://pcsupport.lenovo.com/us/en/products/laptops-and-netbooks/gaming-series/loq-15arp9/83jc/solutions/ht515879) | `83DV`, `83DX`, `83FQ`, `83GS`, `83JC` |
| [LOQ 15AHP10 and 15IRX10](https://support.lenovo.com/us/en/documentation/sg10197/intro_battery_mode_normal?language=en) | `83JE`, `83JG`, `83Q1` |

Other Lenovo firmware can use a different conservation threshold. The Energy
Management driver reports the selected mode. The listed machine types have a
documented 80% conservation limit. Both interfaces use the installed OEM driver
and release its handle after each operation.

See [Lenovo's ThinkPad threshold guidance](https://forums.lenovo.com/t5/Lenovo-Vantage-Knowledge-Base/Q-amp-A-setting-a-ThinkPad-battery-charge-threshold-by-script/ta-p/4345631),
[ThinkPad threshold driver operations](https://github.com/XYUU/BatteryUtils/blob/master/BatteryUtils/FormMain.cs),
[Power Manager charge-mode operations](https://github.com/wesmar/lbm/blob/main/README.md), and
[Energy Management charge-mode operations](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit/blob/master/LenovoLegionToolkit.Lib/Features/BatteryFeature.cs).

## HP Battery Health Manager mode names

Maximize My Battery Health, Maximize Battery Health, and Maximize Battery Health
Management select HP's 80% mode. Maximize My Battery Duration and Minimize
Battery Health Management select full charging. The firmware must advertise a
mode before the app offers it. HP's adaptive mode can change the charge limit
based on use. Some HP firmware displays the available full charge as 100% even
when it limits charging to 80% of design capacity. See the [HP Battery Health
Manager guide](https://support.hp.com/sk-en/document/ish_4449597-3519507-16).

## MSI battery control

- Claw 8 EX AI+ (`MS-1T91`) reads `MSI_ACPI.Get_AP`. A write changes the charge
  byte in the returned package and sends it with `Set_AP`. The app checks the
  package layout and preserves the other settings. [Claw protocol measurements](https://github.com/Stev3FrencH/ClawConfigurator/blob/main/docs/hardware-notes.md)
- Raider GE78 HX 13V (`MS-17S1`) must report EC firmware `17S1IMS1.114`.
  The app uses `MSI_ACPI.Get_Data` and `Set_Data` for the battery limit register.
  [Raider protocol measurements](https://github.com/wygodad/ghostdeck/blob/main/docs/TECHNICAL.md)

Both paths require a valid battery-limit response before the app offers 60%,
80% or 100%. The battery service confirms the new value with a fresh read.

## Framework battery control

The provider uses the installed Windows Chrome EC driver and the Framework
charge-limit command. It reads the current limits before showing the choices.
It preserves the firmware minimum and checks both limits again after Apply.
An existing minimum above 80% leaves only the 100% choice. Driver and firmware
availability vary by model. See [Framework's EC command implementation](https://github.com/FrameworkComputer/framework-system/blob/main/framework_lib/src/chromium_ec/mod.rs)
and [Windows driver requirements](https://github.com/FrameworkComputer/framework-system/blob/main/framework_lib/src/chromium_ec/windows.rs).

## Cross-manufacturer limits

Windows [Smart charging is manufacturer-specific](https://support.microsoft.com/en-us/windows/experience/power-battery/use-smart-charging-in-windows).
Power-plan battery thresholds configure low-battery actions, not a charge cap.
Extending coverage requires an OEM protocol, capability discovery and verified
readback; brand detection alone cannot authorize writes.
