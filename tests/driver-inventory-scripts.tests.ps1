param([Parameter(Mandatory)][string]$ScriptPath)
$ErrorActionPreference = 'Stop'

# Replace the Windows and filesystem reads while executing the bundled inventory script.
$testDevice = [pscustomobject]@{ InstanceId = 'PCI\TEST'; FriendlyName = 'Test adapter'; Class = 'Net' }
$sharedDevice = [pscustomobject]@{ InstanceId = 'PCI\SHARED'; FriendlyName = 'Shared adapter'; Class = 'Net' }
$disconnectedDevice = [pscustomobject]@{ InstanceId = 'PCI\ABSENT'; FriendlyName = 'Absent adapter'; Class = 'Net' }
$store = Join-Path $env:windir 'System32\DriverStore\FileRepository'
$visited = [Collections.Generic.List[string]]::new()
$pnpQueries = [Collections.Generic.List[bool]]::new()
$propertyQuerySizes = [Collections.Generic.List[int]]::new()
function Get-PnpDevice {
    param([switch]$PresentOnly, $ErrorAction)
    $pnpQueries.Add([bool]$PresentOnly)
    $testDevice
    $sharedDevice
    if (-not $PresentOnly) { $disconnectedDevice }
}
function Get-PnpDeviceProperty {
    [CmdletBinding()]
    param([object[]]$InputObject, [string[]]$KeyName, [int]$ThrottleLimit)
    if ($ThrottleLimit -ne 1 -or $KeyName.Count -ne 8) { throw 'Expected a batch of the required driver properties.' }
    $propertyQuerySizes.Add($InputObject.Count)
    for ($index = $InputObject.Count - 1; $index -ge 0; $index--) {
        $inputDevice = $InputObject[$index]
        if ($propertyReadFails -and $inputDevice.InstanceId -eq $disconnectedDevice.InstanceId) {
            Write-Error 'Fixture could not read disconnected device properties.'
            continue
        }
        $inf = if ($inputDevice.InstanceId -eq $testDevice.InstanceId) { 'OEM2.inf' } else { 'oem3.inf' }
        $values = @{
            DEVPKEY_Device_DriverInfPath = $inf
            DEVPKEY_Device_DriverVersion = '1.0'
            DEVPKEY_Device_DriverDate = [datetime]'2026-01-02'
            DEVPKEY_Device_HardwareIds = @('PCI\VEN_1234&DEV_5678&SUBSYS_00011111', 'PCI\VEN_1234&DEV_5678')
            DEVPKEY_Device_CompatibleIds = @('PCI\CC_0200')
            DEVPKEY_Device_Manufacturer = 'Test OEM'
            DEVPKEY_Device_MatchingDeviceId = 'PCI\VEN_1234&DEV_5678'
        }
        foreach ($key in $KeyName) {
            $type = if ($values.ContainsKey($key)) { 'Value' } else { 'Empty' }
            [pscustomobject]@{ DeviceID = $inputDevice.InstanceId.ToLowerInvariant(); KeyName = $key; Type = $type; Data = $values[$key] }
        }
    }
}
function Get-CimInstance {
    param($ClassName, $ErrorAction)
    switch ($ClassName) {
        'Win32_ComputerSystem' { [pscustomobject]@{ Manufacturer = 'Test OEM'; Model = 'Test Model'; SystemSKUNumber = '0123' } }
        'Win32_BaseBoard' { [pscustomobject]@{ Manufacturer = 'Test Board OEM'; Product = 'Test Board'; Version = '1.1' } }
        'Win32_OperatingSystem' { [pscustomobject]@{ Version = '10.0.26100'; ProductType = 1; SuiteMask = 272 } }
        'Win32_BIOS' { [pscustomobject]@{ SMBIOSBIOSVersion = 'V1.22' } }
        'Win32_Processor' { [pscustomobject]@{ Name = 'Test Processor' } }
        default { throw "Unexpected CIM class $ClassName" }
    }
}
function Get-ItemPropertyValue { param($Path, $Name, $ErrorAction) '24H2' }
function Get-WindowsDriver {
    param([switch]$Online, $ErrorAction)
    foreach ($index in 1, 2, 3) {
        [pscustomobject]@{
            Driver = "oem$index.inf"; OriginalFileName = (Join-Path $store "package$index\test.inf")
            ProviderName = 'Vendor'; ClassName = 'Net'; Version = '1.0'; Inbox = $false; BootCritical = $false
        }
    }
}
function Get-Item {
    param($LiteralPath, [switch]$Force, $ErrorAction)
    $visited.Add([IO.Path]::GetFileName($LiteralPath))
    [pscustomobject]@{ FullName = $LiteralPath; Attributes = [IO.FileAttributes]::Directory }
}
function Get-ChildItem {
    param($LiteralPath, [switch]$Force, $ErrorAction)
    [pscustomobject]@{ Attributes = [IO.FileAttributes]::Normal; PSIsContainer = $false; Length = 2048 }
}

$scanInventory = $true
$full = (& $ScriptPath) | ConvertFrom-Json
if (($propertyQuerySizes -join ',') -ne '3' -or -not $full.BindingsComplete -or
    $full.Devices[0].InfName -ne 'OEM2.inf' -or $full.Devices[0].Date -ne '2026-01-02' -or
    $full.Devices[0].MatchingDeviceId -ne 'PCI\VEN_1234&DEV_5678') {
    throw 'The scan must batch PnP reads, join properties by instance ID, and allow empty optional properties.'
}
if (($visited -join ',') -ne 'package1,package3' -or $full.Packages[0].SizeBytes -ne 2048 -or
    $null -ne $full.Packages[1].SizeBytes -or $full.Packages[2].SizeBytes -ne 2048 -or
    $full.Devices[2].Present -or $full.Devices[2].InfName -ne 'oem3.inf') {
    throw 'The scan must size both unused packages and packages bound to a disconnected device.'
}
if ($full.System.BiosVersion -ne 'V1.22' -or $full.System.Build -ne 26100 -or $full.System.BoardVersion -ne '1.1' -or $full.System.Model -ne 'Test Model' -or
    $full.System.ProcessorNames[0] -ne 'Test Processor' -or
    $full.Devices[0].HardwareIds.Count -ne 2 -or $full.Devices[0].CompatibleIds[0] -ne 'PCI\CC_0200') {
    throw 'Scan evidence must retain the Windows/OEM context and separate ordered PnP identifiers.'
}
$visited.Clear()
$scanInventory = $false
$measureSelectedOnly = $true
$selectedPackages = @('OEM1.INF')
$targeted = (& $ScriptPath) | ConvertFrom-Json
if (($visited -join ',') -ne 'package1' -or $targeted.Packages[0].SizeBytes -ne 2048 -or $null -ne $targeted.Packages[1].SizeBytes) {
    throw 'Removal must measure only the exact selected package, regardless of case.'
}
if (-not $targeted.BindingsComplete -or $targeted.Devices[0].InfName -ne 'oem2.inf' -or $targeted.Packages.Count -ne 3) {
    throw 'Removal must keep complete binding and driver-store inventory evidence.'
}
$visited.Clear()
$selectedPackages = @()
$deviceOnly = (& $ScriptPath) | ConvertFrom-Json
if ($visited.Count -ne 0 -or -not $deviceOnly.Devices[0].Present -or $deviceOnly.Packages.Count -ne 3) {
    throw 'A device-only selection must keep presence evidence without traversing package folders.'
}
$measureSelectedOnly = $false
$sourceDetectionOnly = $true
$pnpQueries.Clear()
$propertyQuerySizes.Clear()
$sourceDetection = (& $ScriptPath) | ConvertFrom-Json
if ($pnpQueries.Count -ne 1 -or -not $pnpQueries[0] -or ($propertyQuerySizes -join ',') -ne '2' -or
    $visited.Count -ne 0 -or $sourceDetection.Packages.Count -ne 0 -or
    -not $sourceDetection.Devices[0].Present -or $sourceDetection.Devices[0].HardwareIds.Count -ne 2 -or
    $sourceDetection.System.Model -ne 'Test Model') {
    throw 'Source detection must read present device IDs and system identity without querying the driver store.'
}
$sourceDetectionOnly = $false
$scanInventory = $true
$propertyReadFails = $true
$incomplete = (& $ScriptPath) | ConvertFrom-Json
if ($incomplete.BindingsComplete -or $incomplete.Devices[0].InfName -ne 'OEM2.inf' -or
    $incomplete.Notices -notcontains 'Device properties: Fixture could not read disconnected device properties.' -or
    $incomplete.Notices -notcontains 'PCI\ABSENT: Windows did not return driver binding evidence.') {
    throw 'A failed device read must be reported and must not discard bindings returned for other devices.'
}
Write-Output 'Driver inventory script scenarios passed.'
