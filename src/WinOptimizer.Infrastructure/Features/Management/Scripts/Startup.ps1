param([Parameter(Mandatory=$true)][string]$RequestBase64)
# Native startup inventory and reversible controls. Never execute a registered command.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
$request = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($RequestBase64)) | ConvertFrom-Json
$rows = New-Object 'Collections.Generic.List[object]'
$warnings = New-Object 'Collections.Generic.List[string]'

function Encode-Identity($value) {
    [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($value | ConvertTo-Json -Depth 8 -Compress)))
}
function Get-Hash([string]$text) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try { [Convert]::ToBase64String($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))) } finally { $hash.Dispose() }
}
function Add-Row($identity, [string]$name, [string]$category, [string]$location, [string]$command,
    [string]$image, [string]$publisher, [string]$profile, $enabled, [bool]$editable, [string]$details, [string]$packageFullName,
    [bool]$managedInWindowsStartupSettings, [bool]$deleteOnly) {
    $rows.Add([pscustomobject]@{ Id=(Encode-Identity $identity); Name=$name; Category=$category; Location=$location;
        Command=$command; ImagePath=$image; Publisher=$publisher; Signer=''; Profile=$profile;
        Enabled=$enabled; CanToggle=$editable; Details=$details; PackageFullName=$packageFullName;
        ManagedInWindowsStartupSettings=$managedInWindowsStartupSettings; CanDelete=($editable -or $deleteOnly) })
}
function Get-StartupCommandImage([string]$command) {
    if ($command -match '^\s*(?:"(?<image>[^"\r\n]+?\.exe)"|(?<image>[^"\r\n]+?\.exe))(?=\s|$)') {
        return $Matches.image
    }
    return ''
}
function Open-ApprovalKey($root, [string]$branch) {
    # StartupApproved belongs to the native Explorer registry view, including Run32 records.
    $hive = if ($root.Name -eq 'HKEY_LOCAL_MACHINE') { [Microsoft.Win32.RegistryHive]::LocalMachine } else { [Microsoft.Win32.RegistryHive]::CurrentUser }
    $view = if ([Environment]::Is64BitOperatingSystem) { [Microsoft.Win32.RegistryView]::Registry64 } else { [Microsoft.Win32.RegistryView]::Registry32 }
    $approvalRoot=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
    try {
        return $approvalRoot.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\' + $branch)
    } finally { $approvalRoot.Dispose() }
}
function Read-Approval($key, [string]$name) {
    if ($null -eq $key) { return $true }
    $value = $key.GetValue($name, $null)
    if ($null -eq $value) { return $true }
    if ($value -isnot [byte[]] -or $value.Length -lt 1) { return $null }
    switch ($value[0]) { 2 { return $true }; 6 { return $true }; 3 { return $false }; 7 { return $false }; default { return $null } }
}
function Get-Approval($root, [string]$branch, [string]$name) {
    $key = Open-ApprovalKey $root $branch
    try { Read-Approval $key $name }
    finally { if ($key) { $key.Dispose() } }
}
# Storage names hash the complete source identity; registry value names never become filesystem paths.
function Get-StorageName([string]$identity) {
    $hash=[Security.Cryptography.SHA256]::Create()
    try { ([BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($identity)))).Replace('-','').ToLowerInvariant() }
    finally { $hash.Dispose() }
}
function Get-AutorunStorage([bool]$machine) {
    $root=if ($machine) { Get-WinOptimizerDataRoot } else {
        Get-WinOptimizerUserDirectory ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
    }
    Join-Path $root 'State\Autoruns'
}
function Get-RegistryStoragePath($id) {
    Assert-RegistryIdentity $id
    $root=Get-AutorunStorage ($id.Hive -eq 'LocalMachine')
    $directory=Join-Path $root ('Registry\' + $id.View)
    $name=Get-StorageName ($id.Hive + "`n" + $id.View + "`n" + $id.Key + "`n" + $id.Name)
    Join-Path $directory ($name + '.json')
}
function Assert-RegistrySnapshot($key,$id) {
    if ($key.GetValueNames() -notcontains $id.Name -or [string]$key.GetValueKind($id.Name) -cne $id.Kind -or
        [string]$key.GetValue($id.Name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) -cne $id.Value) {
        throw 'The startup value changed since the scan. Refresh before changing it.'
    }
}
function Assert-SavedRegistrySnapshot($saved,$id) {
    Assert-RegistryIdentity $saved
    foreach ($field in @('Hive','View','Key','Name','Value','Kind')) {
        if ([string]$saved.$field -cne [string]$id.$field) { throw 'The saved startup entry changed. Refresh before changing it.' }
    }
}
function Save-DisabledRegistryValue($source,$id,[string]$path) {
    Assert-RegistryIdentity $id
    Assert-RegistrySnapshot $source $id
    $saved=Read-WinOptimizerJson $path
    if ($null -ne $saved) {
        Assert-SavedRegistrySnapshot $saved $id
    } else {
        Save-WinOptimizerJson $path @{Type='Registry'; Hive=$id.Hive; View=$id.View; Key=$id.Key;
            Name=$id.Name; Stored=$true; Value=$id.Value; Kind=$id.Kind}
    }
    Assert-SavedRegistrySnapshot (Read-WinOptimizerJson $path) $id
    Assert-RegistrySnapshot $source $id
    $source.DeleteValue($id.Name,$true); $source.Flush()
}
function Restore-DisabledRegistryValue($destination,$id,[string]$path) {
    $saved=Read-WinOptimizerJson $path
    if ($null -eq $saved) { throw 'The saved startup entry is missing.' }
    Assert-SavedRegistrySnapshot $saved $id
    if ($destination.GetValueNames() -contains $id.Name) { throw 'An active startup entry already exists. Nothing was overwritten.' }
    $destination.SetValue($id.Name,$id.Value,[Microsoft.Win32.RegistryValueKind]$id.Kind); $destination.Flush()
    Assert-RegistrySnapshot $destination $id
    Assert-SavedRegistrySnapshot (Read-WinOptimizerJson $path) $id
    [IO.File]::Delete($path)
}
function Remove-StartupRegistryValue($active,$id,[string]$path) {
    Assert-WinOptimizerStoragePath $path
    if ($id.Stored) {
        if ($active -and $active.GetValueNames() -contains $id.Name) { throw 'An active startup entry already exists. Refresh before deleting it.' }
        $saved=Read-WinOptimizerJson $path
        if ($null -eq $saved) { throw 'The saved startup entry is missing.' }
        Assert-SavedRegistrySnapshot $saved $id
        [IO.File]::Delete($path)
    } else {
        if ([IO.File]::Exists($path)) { throw 'A saved startup entry already exists. Refresh before deleting it.' }
        Assert-RegistrySnapshot $active $id
        $active.DeleteValue($id.Name,$true); $active.Flush()
    }
}
# Validates each saved record once and groups it under its original registry key.
function Read-SavedRegistryItems($hive,$view) {
    $saved=@{}
    $storage=Join-Path (Get-AutorunStorage ($hive -eq 'LocalMachine')) ('Registry\' + $view)
    Assert-WinOptimizerStoragePath $storage
    if ([IO.Directory]::Exists($storage)) {
        foreach ($file in [IO.Directory]::EnumerateFiles($storage,'*.json')) {
            $record=Read-WinOptimizerJson $file
            Assert-RegistryIdentity $record
            if ((Get-RegistryStoragePath $record) -ine $file) { throw 'A saved startup record has an invalid identity.' }
            if ($record.Hive -eq [string]$hive -and $record.View -eq [string]$view) {
                if (-not $saved.ContainsKey($record.Key)) { $saved[$record.Key]=[Collections.Generic.List[object]]::new() }
                $saved[$record.Key].Add($record)
            }
        }
    }
    return $saved
}
function Read-Registry($hive,$view) {
    $root=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
    try {
        $saved=Read-SavedRegistryItems $hive $view
        foreach ($leaf in @('Run','RunOnce')) {
            $path='SOFTWARE\Microsoft\Windows\CurrentVersion\' + $leaf
            $active=$root.OpenSubKey($path)
            $approvalKey=$null
            try {
                $records=New-Object 'Collections.Generic.List[object]'
                $activeNames=@()
                if ($active) {
                    $activeNames=$active.GetValueNames()
                    foreach ($name in $activeNames) {
                        $records.Add([pscustomobject]@{Type='Registry'; Hive=[string]$hive; View=[string]$view; Key=$path; Name=$name;
                            Stored=$false; Value=$active.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames); Kind=[string]$active.GetValueKind($name)})
                    }
                }
                if ($saved.ContainsKey($path)) { $records.AddRange($saved[$path]) }
                if ($leaf -eq 'Run' -and $records.Count -gt 0) {
                    $branch=if ($view -eq 'Registry32' -and [Environment]::Is64BitOperatingSystem) { 'Run32' } else { 'Run' }
                    $approvalKey=Open-ApprovalKey $root $branch
                }
                foreach ($id in $records) {
                    $supported=$id.Kind -in @('String','ExpandString')
                    $approval=Read-Approval $approvalKey $id.Name
                    $conflict=if ($id.Stored) { $active -and $activeNames -contains $id.Name }
                        else { $supported -and $id.Name.Length -gt 0 -and [IO.File]::Exists((Get-RegistryStoragePath $id)) }
                    $details=if ($conflict) { 'Both an active entry and a saved entry exist. Resolve the conflict before changing this entry.' }
                        elseif ($approval -ne $true) { 'Windows controls this startup state. Use Windows Startup settings.' }
                        elseif ($id.Stored) { 'Disabled by win-optimizer; its original command and registry type are saved on disk.' }
                        else { 'Registry startup command. Disabling preserves its original command and registry type on disk.' }
                    $enabled=if ($id.Stored) { $false } else { $approval }
                    $windowsManaged=$supported -and $id.Name.Length -gt 0 -and -not $id.Stored -and -not $conflict -and $approval -ne $true
                    Add-Row $id $id.Name 'Logon' ("{0} ({1})\{2}" -f $hive,$view,$path) ([string]$id.Value) (Get-StartupCommandImage ([string]$id.Value)) '' ([string]$hive) $enabled `
                        ($supported -and $id.Name.Length -gt 0 -and -not $conflict -and $approval -eq $true) $details `
                        -managedInWindowsStartupSettings $windowsManaged
                }
            } finally {
                if ($approvalKey) { $approvalKey.Dispose() }
                if ($active) { $active.Dispose() }
            }
        }
    } finally { $root.Dispose() }
}
function Test-PlainPath([string]$path) {
    $item = New-Object IO.FileInfo($path)
    while ($null -ne $item) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $false }
        if ($item -is [IO.FileInfo]) { $item = $item.Directory } else { $item = $item.Parent }
    }
    return $true
}
function Get-StartupStoragePaths([string]$folder,[string]$name) {
    if ($folder -notin @([Environment]::GetFolderPath('Startup'),[Environment]::GetFolderPath('CommonStartup')) -or
        [string]::IsNullOrWhiteSpace($name) -or $name.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or $name.EndsWith('.') -or $name.EndsWith(' ') -or [IO.Path]::GetFileName($name) -cne $name -or $name -in @('.','..')) { throw 'Invalid startup file identity.' }
    $directory=Join-Path (Get-AutorunStorage ($folder -eq [Environment]::GetFolderPath('CommonStartup'))) 'Startup'
    $stem=Get-StorageName ($folder + "`n" + $name)
    @{Directory=$directory; Record=(Join-Path $directory ($stem + '.json')); Payload=(Join-Path $directory ($stem + '.payload' + [IO.Path]::GetExtension($name)))}
}
function Read-StartupFolder([string]$folder,[string]$scope) {
    $records=New-Object 'Collections.Generic.List[object]'
    if ([IO.Directory]::Exists($folder)) {
        foreach ($file in [IO.Directory]::EnumerateFiles($folder)) {
            $name=[IO.Path]::GetFileName($file)
            if ($name -ieq 'desktop.ini') { continue }
            $hash=if (Test-PlainPath $file) { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash } else { '' }
            $records.Add([pscustomobject]@{Type='File'; Folder=$folder; Name=$name; Stored=$false; Hash=$hash; Scope=$scope})
        }
    }
    $storage=Join-Path (Get-AutorunStorage ($folder -eq [Environment]::GetFolderPath('CommonStartup'))) 'Startup'
    Assert-WinOptimizerStoragePath $storage
    if ([IO.Directory]::Exists($storage)) {
        foreach ($file in [IO.Directory]::EnumerateFiles($storage,'*.json')) {
            $id=Read-WinOptimizerJson $file
            $paths=Get-StartupStoragePaths $id.Folder $id.Name
            if ($paths.Record -ine $file) { throw 'A saved startup file has an invalid identity.' }
            if ($id.Folder -eq $folder) { $records.Add($id) }
        }
    }
    if ($records.Count -eq 0) { return }
    $root=if ($folder -eq [Environment]::GetFolderPath('CommonStartup')) { [Microsoft.Win32.Registry]::LocalMachine } else { [Microsoft.Win32.Registry]::CurrentUser }
    $approvalKey=Open-ApprovalKey $root 'StartupFolder'
    try {
        foreach ($id in $records) {
            $paths=Get-StartupStoragePaths $folder $id.Name
            $original=Join-Path $folder $id.Name
            $file=if ($id.Stored) { $paths.Payload } else { $original }
            Assert-WinOptimizerStoragePath $paths.Payload
            $plain=[IO.File]::Exists($file) -and (Test-PlainPath $file)
            $unchanged=$plain -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ceq $id.Hash
            $conflict=if ($id.Stored) { [IO.File]::Exists($original) } else { [IO.File]::Exists($paths.Record) }
            $command=$original; $image=$original
            if ($plain -and [IO.Path]::GetExtension($id.Name) -ieq '.lnk') {
                $shell=$null; $shortcut=$null
                try {
                    $shell=New-Object -ComObject WScript.Shell; $shortcut=$shell.CreateShortcut($file)
                    $image=[string]$shortcut.TargetPath; $command=($image + ' ' + $shortcut.Arguments).Trim()
                } catch { $warnings.Add("Shortcut ${file}: $($_.Exception.Message)") }
                finally { if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }; if ($shell) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) } }
            }
            $approval=Read-Approval $approvalKey $id.Name
            $enabled=if ($id.Stored) { $false } else { $approval }
            # A previous delete may have removed the payload before its record could be removed.
            $deleteOnly=$id.Stored -and $id.Type -eq 'File' -and $id.Hash -match '^[0-9A-Fa-f]{64}$' -and
                -not $conflict -and $approval -eq $true -and -not (Test-Path -LiteralPath $paths.Payload)
            $details=if ($conflict) { 'An active file and a saved file have the same source. Resolve the conflict before changing it.' }
                elseif ($deleteOnly) { 'The saved startup file is missing. You can delete its remaining record.' }
                elseif (-not $unchanged) { 'The startup file is missing, changed or redirected. Inspect the saved data.' }
                elseif ($approval -ne $true) { 'Windows controls this startup state. Use Windows Startup settings.' }
                elseif ($id.Stored) { 'The original startup file is preserved in application data.' }
                else { 'Disabling preserves this file in application data.' }
            $windowsManaged=-not $id.Stored -and $unchanged -and -not $conflict -and $approval -ne $true
            Add-Row $id $id.Name 'Startup folders' $folder $command $image '' $scope $enabled `
                ($unchanged -and -not $conflict -and $approval -eq $true) $details -managedInWindowsStartupSettings $windowsManaged -deleteOnly $deleteOnly
        }
    } finally { if ($approvalKey) { $approvalKey.Dispose() } }
}
function Read-TaskRegistration($task) {
    # Hash the same XML used to select and describe the task.
    $xmlText = [string]$task.Xml
    $definition = [xml]$xmlText
    if ($null -eq $definition.SelectSingleNode("//*[local-name()='BootTrigger' or local-name()='LogonTrigger']")) { return }
    $actions = $definition.SelectNodes("//*[local-name()='Exec']")
    $commands = @($actions | ForEach-Object { ([string]$_.Command + ' ' + [string]$_.Arguments).Trim() })
    $image = if ($actions.Count -gt 0) { ([string]$actions[0].Command).Trim().Trim('"') } else { '' }
    $command = $commands -join "`n"
    $path = [string]$task.Path
    $enabled = [bool]$task.Enabled
    $system = $path.StartsWith('\Microsoft\', [StringComparison]::OrdinalIgnoreCase)
    $identity = @{Type='Task'; Path=$path; Hash=(Get-Hash $xmlText); Enabled=$enabled}
    Add-Row $identity $task.Name 'Scheduled tasks' $path $command $image ([string]$definition.Task.RegistrationInfo.Author) `
        ([string]$definition.Task.Principals.Principal.UserId) $enabled (-not $system) `
        ($(if ($system) { 'System task: inspect only.' } else { 'Boot/logon task. Disabling changes the whole task, including any other triggers.' }))
}
function Read-Tasks($folder) {
    foreach ($task in $folder.GetTasks(1)) {
        try { Read-TaskRegistration $task }
        catch { $warnings.Add("Task $($task.Path): $($_.Exception.Message)") }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($task) }
    }
    foreach ($child in $folder.GetFolders(0)) {
        try { Read-Tasks $child } catch { $warnings.Add("Task folder $($child.Path): $($_.Exception.Message)") }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($child) }
    }
}
function Read-PackagedTasks {
    foreach ($package in Get-AppxPackage -ErrorAction Stop) {
        try {
            $manifest = Get-AppxPackageManifest -Package $package -ErrorAction Stop
            foreach ($node in $manifest.SelectNodes("//*[local-name()='Extension' and contains(@Category,'startupTask')]//*[local-name()='StartupTask']")) {
                $name = [string]$node.DisplayName
                if (-not $name -or $name.StartsWith('ms-resource:')) { $name = $package.Name + ' / ' + $node.TaskId }
                $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\' + $package.PackageFamilyName + '\' + $node.TaskId)
                $enabled = $null
                try { if ($key) { switch ($key.GetValue('State', -1)) { 0 { $enabled=$false }; 1 { $enabled=$false }; 2 { $enabled=$true }; 3 { $enabled=$false }; 4 { $enabled=$true } } } }
                finally { if ($key) { $key.Dispose() } }
                $extension = $node.ParentNode
                $exe = [string]$extension.Executable
                if (-not $exe) { $exe = [string]$extension.ParentNode.ParentNode.Executable }
                $image = if ($exe) { Join-Path $package.InstallLocation $exe } else { '' }
                Add-Row @{Type='Package'; Family=$package.PackageFamilyName; Task=[string]$node.TaskId} $name 'Windows apps' `
                    $package.PackageFamilyName $image $image ([string]$package.Publisher) $env:USERNAME $enabled $false `
                    'Declared packaged startup task. The reported state may be unavailable; manage this app in Windows Startup settings.' $package.PackageFullName `
                    -managedInWindowsStartupSettings $true
            }
        } catch { $warnings.Add("Package $($package.Name): $($_.Exception.Message)") }
    }
}
function Assert-RegistryIdentity($id) {
    if ($id.Hive -notin @('CurrentUser','LocalMachine') -or $id.View -notin @('Registry32','Registry64') -or
        $id.Key -notin @('SOFTWARE\Microsoft\Windows\CurrentVersion\Run','SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce') -or
        $id.Kind -notin @('String','ExpandString') -or [string]::IsNullOrEmpty($id.Name)) { throw 'Invalid startup registry identity.' }
}
function Write-Registry($id,[bool]$enabled,[bool]$delete) {
    Assert-RegistryIdentity $id
    if (-not $delete -and $enabled -ne [bool]$id.Stored) { throw 'Refresh this entry before changing it.' }
    $root=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]$id.Hive,[Microsoft.Win32.RegistryView]$id.View)
    $active=$null
    try {
        $branch=if ($id.View -eq 'Registry32' -and [Environment]::Is64BitOperatingSystem) { 'Run32' } else { 'Run' }
        if ($id.Key.EndsWith('\Run') -and (Get-Approval $root $branch $id.Name) -ne $true) { throw 'Windows startup approval changed. Refresh and use Windows Startup settings.' }
        $active=if ($enabled -and -not $delete) { $root.CreateSubKey($id.Key,$true) }
            else { $root.OpenSubKey($id.Key,(-not $delete -or -not $id.Stored)) }
        if (-not $active -and (-not $delete -or -not $id.Stored)) { throw 'The startup key changed since the scan. Refresh before changing it.' }
        $path=Get-RegistryStoragePath $id
        if ($delete) { Remove-StartupRegistryValue $active $id $path }
        elseif ($enabled) { Restore-DisabledRegistryValue $active $id $path }
        else { Save-DisabledRegistryValue $active $id $path }
    } finally { if ($active) { $active.Dispose() }; $root.Dispose() }
}
function Test-StartupFileSnapshot([string]$path,[string]$hash) {
    [IO.File]::Exists($path) -and (Test-PlainPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ceq $hash
}
function Move-PreservedStartupFile([string]$source, [string]$destination, [string]$savedFolder, [string]$hash) {
    if (-not (Test-StartupFileSnapshot $source $hash)) { throw 'The startup file changed. Refresh before changing it.' }
    [void][IO.Directory]::CreateDirectory($savedFolder)
    if (-not (Test-PlainPath $savedFolder)) { throw 'The disabled startup folder is redirected. No file was moved.' }
    [IO.File]::Move($source, $destination)
}
function Write-File($id,[bool]$enabled,[bool]$delete) {
    $paths=Get-StartupStoragePaths $id.Folder $id.Name
    if ($id.Type -ne 'File' -or (-not $delete -and $enabled -ne [bool]$id.Stored) -or $id.Hash -notmatch '^[0-9A-Fa-f]{64}$') { throw 'Invalid startup file identity.' }
    Assert-WinOptimizerStoragePath $paths.Record
    $root=if ($id.Folder -eq [Environment]::GetFolderPath('CommonStartup')) { [Microsoft.Win32.Registry]::LocalMachine } else { [Microsoft.Win32.Registry]::CurrentUser }
    if ((Get-Approval $root 'StartupFolder' $id.Name) -ne $true) { throw 'Windows startup approval changed. Use Windows Startup settings.' }
    if ($delete) { Remove-StartupFileEntry $id $paths }
    elseif ($enabled) { Restore-DisabledStartupFile $id $paths }
    else { Save-DisabledStartupFile $id $paths }
}
function Save-DisabledStartupFile($id,$paths) {
    $original=Join-Path $id.Folder $id.Name
    Assert-WinOptimizerStoragePath $paths.Record
    Assert-WinOptimizerStoragePath $paths.Payload
    if ([IO.File]::Exists($paths.Record) -or [IO.File]::Exists($paths.Payload)) { throw 'A saved startup file already exists.' }
    if (-not (Test-StartupFileSnapshot $original $id.Hash)) {
        throw 'The startup file changed since the scan. Refresh before changing it.'
    }
    Save-WinOptimizerJson $paths.Record @{Type='File'; Folder=$id.Folder; Name=$id.Name; Stored=$true; Hash=$id.Hash; Scope=$id.Scope}
    try { Move-PreservedStartupFile $original $paths.Payload $paths.Directory $id.Hash }
    catch {
        if (-not [IO.File]::Exists($paths.Payload)) { [IO.File]::Delete($paths.Record) }
        throw
    }
}
function Assert-SavedStartupFileSnapshot($id,[string]$path) {
    $saved=Read-WinOptimizerJson $path
    if ($null -eq $saved -or $saved.Hash -cne $id.Hash -or $saved.Folder -cne $id.Folder -or $saved.Name -cne $id.Name) { throw 'The saved startup file changed. Refresh the inventory.' }
}
function Restore-DisabledStartupFile($id,$paths) {
    Assert-WinOptimizerStoragePath $paths.Record
    Assert-WinOptimizerStoragePath $paths.Payload
    Assert-SavedStartupFileSnapshot $id $paths.Record
    Move-PreservedStartupFile $paths.Payload (Join-Path $id.Folder $id.Name) $id.Folder $id.Hash
    [IO.File]::Delete($paths.Record)
}
function Remove-StartupFileEntry($id,$paths) {
    Assert-WinOptimizerStoragePath $paths.Record
    Assert-WinOptimizerStoragePath $paths.Payload
    $original=Join-Path $id.Folder $id.Name
    if ($id.Stored) {
        if (Test-Path -LiteralPath $original) { throw 'An active startup file already exists. Refresh before deleting it.' }
        Assert-SavedStartupFileSnapshot $id $paths.Record
        if (Test-Path -LiteralPath $paths.Payload) {
            if (-not (Test-StartupFileSnapshot $paths.Payload $id.Hash)) { throw 'The saved startup file changed. Refresh before deleting it.' }
            [IO.File]::Delete($paths.Payload)
        }
        [IO.File]::Delete($paths.Record)
    } else {
        if ((Test-Path -LiteralPath $paths.Record) -or (Test-Path -LiteralPath $paths.Payload)) {
            throw 'A saved startup file already exists. Refresh before deleting it.'
        }
        if (-not (Test-StartupFileSnapshot $original $id.Hash)) { throw 'The startup file changed. Refresh before deleting it.' }
        [IO.File]::Delete($original)
    }
}
function Apply-TaskChange($folder,$task,$id,[bool]$enabled,[bool]$delete) {
    $xmlText=[string]$task.Xml
    if ($task.Path -ine $id.Path -or (Get-Hash $xmlText) -cne $id.Hash -or [bool]$task.Enabled -ne [bool]$id.Enabled) {
        throw 'The task changed. Refresh before changing it.'
    }
    $definition=[xml]$xmlText
    if ($null -eq $definition.SelectSingleNode("//*[local-name()='BootTrigger' or local-name()='LogonTrigger']")) { throw 'This task cannot be changed here.' }
    if ($delete) { $folder.DeleteTask($task.Name,0) }
    else {
        $task.Enabled=$enabled
        if ([bool]$task.Enabled -ne $enabled) { throw 'The scheduler did not retain the requested state.' }
    }
}
function Write-Task($id,[bool]$enabled,[bool]$delete) {
    $path=[string]$id.Path
    if (-not $path.StartsWith('\') -or $path.StartsWith('\Microsoft\',[StringComparison]::OrdinalIgnoreCase)) { throw 'System tasks cannot be changed here.' }
    $separator=$path.LastIndexOf('\')
    $name=$path.Substring($separator+1)
    $folderPath=$path.Substring(0,[Math]::Max(1,$separator))
    $scheduler = New-Object -ComObject Schedule.Service; $folder=$null; $task=$null
    try {
        $scheduler.Connect(); $folder=$scheduler.GetFolder($folderPath); $task=$folder.GetTask($name)
        Apply-TaskChange $folder $task $id $enabled $delete
    } finally {
        foreach ($com in @($task,$folder,$scheduler)) { if ($com) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) } }
    }
}
try {
    if ($request.Action -in @('Write','Delete')) {
        $id = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($request.Entry.Id)) | ConvertFrom-Json
        $delete = $request.Action -eq 'Delete'
        switch ($id.Type) {
            'Registry' { Write-Registry $id ([bool]$request.Enabled) $delete }
            'File' { Write-File $id ([bool]$request.Enabled) $delete }
            'Task' { Write-Task $id ([bool]$request.Enabled) $delete }
            default { throw 'This entry must be managed in Windows.' }
        }
        @{Applied=$true} | ConvertTo-Json -Compress
    } elseif ($request.Action -eq 'Read') {
        $views = if ([Environment]::Is64BitOperatingSystem) { @('Registry64','Registry32') } else { @('Registry32') }
        foreach ($hive in @('CurrentUser','LocalMachine')) {
            foreach ($view in $views) {
                # HKCU Run is shared between registry views; enumerate it once.
                if ($hive -eq 'CurrentUser' -and $view -eq 'Registry32' -and [Environment]::Is64BitOperatingSystem) { continue }
                try { Read-Registry ([Microsoft.Win32.RegistryHive]$hive) ([Microsoft.Win32.RegistryView]$view) }
                catch { $warnings.Add("Registry $hive / ${view}: $($_.Exception.Message)") }
            }
        }
        foreach ($scope in @('Startup','CommonStartup')) {
            try { Read-StartupFolder ([Environment]::GetFolderPath($scope)) ($(if ($scope -eq 'Startup') { $env:USERNAME } else { 'All users' })) }
            catch { $warnings.Add("Startup folder ${scope}: $($_.Exception.Message)") }
        }
        try { Read-PackagedTasks } catch { $warnings.Add("Windows apps: $($_.Exception.Message)") }
        $scheduler=$null; $folder=$null
        try { $scheduler=New-Object -ComObject Schedule.Service; $scheduler.Connect(); $folder=$scheduler.GetFolder('\'); Read-Tasks $folder }
        catch { $warnings.Add("Scheduled tasks: $($_.Exception.Message)") }
        finally { foreach ($com in @($folder,$scheduler)) { if ($com) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) } } }
        @{Entries=@($rows.ToArray()); Warnings=@($warnings.ToArray()); Coverage=("{0}\{1}; machine Run/RunOnce, startup folders, current-account Windows apps, accessible boot/logon tasks. Advanced view covers additional loading points." -f $env:USERDOMAIN,$env:USERNAME)} | ConvertTo-Json -Depth 8 -Compress
    } else { throw 'Unsupported startup operation.' }
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
