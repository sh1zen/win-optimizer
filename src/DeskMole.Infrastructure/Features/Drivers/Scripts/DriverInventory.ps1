# Read-only inventory. Missing binding evidence suppresses unreferenced-package claims.
$devices = @(if (-not $sourceDetectionOnly) { Get-PnpDevice -ErrorAction Stop })
$connected = @(Get-PnpDevice -PresentOnly -ErrorAction Stop)
if ($sourceDetectionOnly) { $devices = $connected }
$present = @{}
foreach ($device in $connected) { $present[$device.InstanceId] = $true }
$notices = [Collections.Generic.List[string]]::new()
$bindingsComplete = $true
$propertiesByDevice = @{}
$bindingKey = 'DEVPKEY_Device_DriverInfPath'
if ($devices.Count -gt 0) {
    $keys = @($bindingKey, 'DEVPKEY_Device_DriverVersion', 'DEVPKEY_Device_DriverDate', 'DEVPKEY_Device_HardwareIds',
        'DEVPKEY_Device_CompatibleIds', 'DEVPKEY_Device_Manufacturer', 'DEVPKEY_Device_MatchingDeviceId', 'DEVPKEY_Device_DriverProvider')
    $propertyErrors = @()
    try {
        # Concurrent CIM calls can repeat the properties of one device and omit another.
        Get-PnpDeviceProperty -InputObject $devices -KeyName $keys -ThrottleLimit 1 -ErrorAction SilentlyContinue -ErrorVariable propertyErrors |
            ForEach-Object {
                if ($_.Type -eq 'Error') {
                    $bindingsComplete = $false
                    $notices.Add(('{0}: Windows could not read {1}.' -f $_.DeviceID, $_.KeyName))
                }
                else {
                    $instanceId = $_.DeviceID
                    if (-not $propertiesByDevice.ContainsKey($instanceId)) { $propertiesByDevice[$instanceId] = @{} }
                    $propertiesByDevice[$instanceId][$_.KeyName] = $_.Data
                }
            }
    }
    catch { $propertyErrors += $_ }
    foreach ($propertyError in $propertyErrors) {
        $bindingsComplete = $false
        $notices.Add(('Device properties: {0}' -f $propertyError.Exception.Message))
    }
}
$inventory = [Collections.Generic.List[object]]::new()
$connectedInfs = @{}
$disconnectedInfs = @{}
foreach ($device in $devices) {
    $properties = $propertiesByDevice[$device.InstanceId]
    if ($null -eq $properties) { $properties = @{} }
    if (-not $properties.ContainsKey($bindingKey)) {
        $bindingsComplete = $false
        $notices.Add(('{0}: Windows did not return driver binding evidence.' -f $device.InstanceId))
    }
    $infName = [string]$properties[$bindingKey]
    $isPresent = $present.ContainsKey($device.InstanceId)
    if ($scanInventory -and $infName) {
        if ($isPresent) { $connectedInfs[$infName] = $true }
        else { $disconnectedInfs[$infName] = $true }
    }
    $inventory.Add(@{
        InstanceId = [string]$device.InstanceId
        Name = $(if ($device.FriendlyName) { [string]$device.FriendlyName } else { [string]$device.InstanceId })
        ClassName = [string]$device.Class
        InfName = $infName
        Present = $isPresent
        Version = [string]$properties['DEVPKEY_Device_DriverVersion']
        Date = $(if ($properties['DEVPKEY_Device_DriverDate']) { ([DateTime]$properties['DEVPKEY_Device_DriverDate']).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) } else { '' })
        HardwareIds = [string[]]@($properties['DEVPKEY_Device_HardwareIds'] | Where-Object { $_ })
        CompatibleIds = [string[]]@($properties['DEVPKEY_Device_CompatibleIds'] | Where-Object { $_ })
        Manufacturer = [string]$properties['DEVPKEY_Device_Manufacturer']
        MatchingDeviceId = [string]$properties['DEVPKEY_Device_MatchingDeviceId']
        DriverProvider = [string]$properties['DEVPKEY_Device_DriverProvider']
    })
}
$packageSizes = @{}
$selectedNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
if ($measureSelectedOnly) {
    foreach ($name in $selectedPackages) { [void]$selectedNames.Add([string]$name) }
}
$storeRoot = [IO.Path]::GetFullPath((Join-Path $env:windir 'System32\DriverStore\FileRepository')) + [IO.Path]::DirectorySeparatorChar
function Measure-DriverPackage([string]$infPath) {
    # Measure each package directory once, including shared package paths, without traversing reparse points.
    $directory = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($infPath))
    if (-not $directory.StartsWith($storeRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Package path is outside the driver store.' }
    if (-not $packageSizes.ContainsKey($directory)) {
        $pending = [Collections.Generic.Stack[string]]::new()
        $pending.Push($directory)
        $bytes = [long]0
        while ($pending.Count -gt 0) {
            $folder = Get-Item -LiteralPath $pending.Pop() -Force -ErrorAction Stop
            if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Driver package contains a reparse point.' }
            foreach ($entry in @(Get-ChildItem -LiteralPath $folder.FullName -Force -ErrorAction Stop)) {
                if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Driver package contains a reparse point.' }
                if ($entry.PSIsContainer) { $pending.Push($entry.FullName) } else { $bytes += $entry.Length }
            }
        }
        $packageSizes[$directory] = $bytes
    }
    return $packageSizes[$directory]
}
$packages = @(if (-not $sourceDetectionOnly) {
    Get-WindowsDriver -Online -ErrorAction Stop | ForEach-Object {
        $driver = $_
        $publishedName = [IO.Path]::GetFileName([string]$driver.Driver)
        $size = $null
        # A package bound only to connected devices has no size in the scan results.
        $connectedOnly = $scanInventory -and $connectedInfs.ContainsKey($publishedName) -and -not $disconnectedInfs.ContainsKey($publishedName)
        if (-not $connectedOnly -and (-not $measureSelectedOnly -or $selectedNames.Contains($publishedName))) {
            try { $size = Measure-DriverPackage ([string]$driver.OriginalFileName) }
            catch { $notices.Add(('{0}: Package size unavailable: {1}' -f $driver.Driver, $_.Exception.Message)) }
        }
        @{
            PublishedName = $publishedName
            OriginalName = [IO.Path]::GetFileName([string]$driver.OriginalFileName)
            Provider = [string]$driver.ProviderName
            ClassName = [string]$driver.ClassName
            Version = [string]$driver.Version
            Inbox = [bool]$driver.Inbox
            BootCritical = [bool]$driver.BootCritical
            Date = $(if ($driver.Date) { ([DateTime]$driver.Date).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) } else { '' })
            SizeBytes = $size
        }
    }
})
$system = @{}
if (-not $measureSelectedOnly) {
    try {
        $computer = Get-CimInstance Win32_ComputerSystem -ErrorAction Stop
        $board = Get-CimInstance Win32_BaseBoard -ErrorAction Stop | Select-Object -First 1
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $version = [version]$os.Version
        $processors = [string[]]@(Get-CimInstance Win32_Processor -ErrorAction Stop | ForEach-Object { $_.Name } | Where-Object { $_ } | Select-Object -Unique)
        $biosVersion = ''
        try { $biosVersion = [string](Get-CimInstance Win32_BIOS -ErrorAction Stop).SMBIOSBIOSVersion }
        catch { $notices.Add(('BIOS: {0}' -f $_.Exception.Message)) }
        $system = @{
            BiosVersion = $biosVersion
            Manufacturer = [string]$computer.Manufacturer
            Model = [string]$computer.Model
            Sku = [string]$computer.SystemSKUNumber
            BoardManufacturer = [string]$board.Manufacturer
            BoardProduct = [string]$board.Product
            BoardVersion = [string]$board.Version
            ProcessorNames = $processors
            Major = $version.Major
            Minor = $version.Minor
            Build = $version.Build
            ProductType = [int]$os.ProductType
            SuiteMask = [int]$os.SuiteMask
            DisplayVersion = [string](Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' DisplayVersion -ErrorAction SilentlyContinue)
        }
    }
    catch { $notices.Add(('System identity: {0}' -f $_.Exception.Message)) }
}
@{ Devices = @($inventory.ToArray()); Packages = $packages; BindingsComplete = $bindingsComplete; Notices = @($notices.ToArray()); System = $system } | ConvertTo-Json -Depth 6 -Compress
