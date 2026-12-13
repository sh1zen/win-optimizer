$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-RegularEntry([string]$Path) {
    $entry = Get-Item -LiteralPath $Path -Force
    do {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Registry maintenance cannot follow a link or mount point: $Path"
        }
        $entry = if ($entry -is [IO.FileInfo]) { $entry.Directory } else { $entry.Parent }
    } while ($null -ne $entry)
}

function Get-FileHashValue([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Write-DurableJson([string]$Path, $Value) {
    $temporary = $Path + '-' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 6))
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew)
        try {
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        }
        finally { $stream.Dispose() }
        [WinOptimizerRegistryDefrag]::Move($temporary, $Path, $true)
    }
    finally { [IO.File]::Delete($temporary) }
}

# Flush the backup to disk and check it against the inactive source before any hive is changed.
function Copy-Verified([string]$Source, [string]$Destination) {
    $hash = Get-FileHashValue $Source
    $inputStream = [IO.File]::OpenRead($Source)
    try {
        $outputStream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew)
        try {
            $inputStream.CopyTo($outputStream)
            $outputStream.Flush($true)
        }
        finally { $outputStream.Dispose() }
    }
    finally { $inputStream.Dispose() }
    if ((Get-FileHashValue $Destination) -ne $hash) { throw "Backup verification failed: $Source" }
    return $hash
}

function Assert-CleanHive([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $header = $reader.ReadUInt32()
        $primarySequence = $reader.ReadUInt32()
        $secondarySequence = $reader.ReadUInt32()
        if ($header -ne 0x66676572 -or $primarySequence -ne $secondarySequence) {
            throw "The hive lacks a clean registry header. Restart Windows normally and scan again: $Path"
        }
    }
    finally { $reader.Dispose() }
}

function Assert-ColdShutdown([string]$Root) {
    $hibernate = Join-Path $Root 'hiberfil.sys'
    if (-not (Test-Path -LiteralPath $hibernate)) { return }
    Assert-RegularEntry $hibernate
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($hibernate))
    try {
        $signature = [Text.Encoding]::ASCII.GetString($reader.ReadBytes(4))
        if ($signature -ne "WAKE" -and $signature -ne [string]::new([char]0, 4)) {
            throw 'Windows has a saved hibernation state. Use Restart and schedule registry compaction again.'
        }
    }
    finally { $reader.Dispose() }
}

function Invoke-RegistryTool([string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $output = & (Join-Path ([Environment]::SystemDirectory) 'reg.exe') @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "reg.exe $($Arguments[0]) failed ($LASTEXITCODE). $($output -join ' ')" }
}

# Verify the export's keys and values against the working copy before touching the original.
function Export-CompactHive([string]$Working, [string]$Candidate) {
    $key = 'HKLM\WinOptimizer_Defrag_' + [guid]::NewGuid().ToString('N')
    $exportKey = 'HKLM\WinOptimizer_Defrag_' + [guid]::NewGuid().ToString('N')
    Invoke-RegistryTool @('load', $key, $Working)
    try {
        Invoke-RegistryTool @('save', $key, $Candidate)
        Invoke-RegistryTool @('load', $exportKey, $Candidate)
        try { Invoke-RegistryTool @('compare', $key, $exportKey, '/s', '/on') }
        finally { Invoke-RegistryTool @('unload', $exportKey) }
    }
    finally { Invoke-RegistryTool @('unload', $key) }
    Assert-CleanHive $Candidate
}

function Backup-File([string]$Path, [string]$Backup) {
    [pscustomobject]@{
        Name = [IO.Path]::GetFileName($Backup)
        SHA256 = Copy-Verified $Path $Backup
        Sddl = (Get-Acl -LiteralPath $Path).Sddl
        Attributes = [int][IO.File]::GetAttributes($Path)
    }
}

function Read-BackupEntry([string]$Path, [string]$Folder, $Entry) {
    if ($Entry.SHA256 -cnotmatch '^[A-F0-9]{64}$') { throw 'Invalid registry backup checksum.' }
    $security = [Security.AccessControl.FileSecurity]::new()
    $security.SetSecurityDescriptorSddlForm($Entry.Sddl)
    [pscustomobject]@{
        Path = $Path; Backup = (Join-Path $Folder $Entry.Name); Hash = $Entry.SHA256
        Security = $security; Attributes = [IO.FileAttributes]$Entry.Attributes
    }
}

function Get-PreparedHive($Target, [string]$Folder, $Manifest) {
    if ($Manifest.Original -cne $Target.RelativePath -or $Manifest.Hive.Name -cne 'original.hiv' -or
        $Manifest.SHA256 -cne $Manifest.Hive.SHA256 -or $Manifest.CandidateHash -cnotmatch '^[A-F0-9]{64}$') {
        throw 'Registry backup manifest does not match the reviewed hive.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $logs = @(foreach ($log in $Manifest.Logs) {
        if ($log.Name -cnotmatch '^original\.hiv(\.LOG[12]?)$' -or -not $seen.Add($log.Name)) {
            throw 'Invalid registry log in the backup manifest.'
        }
        $suffix = $Matches[1]
        $entry = Read-BackupEntry ($Target.Path + $suffix) $Folder $log
        $entry | Add-Member -NotePropertyName Parked -NotePropertyValue (Join-Path $Folder "parked$suffix")
        $entry
    })
    [pscustomobject]@{
        Original = (Read-BackupEntry $Target.Path $Folder $Manifest.Hive); Logs = $logs
        Candidate = (Join-Path $Folder 'compacted.hiv'); CandidateHash = $Manifest.CandidateHash
        Savings = $Manifest.Savings; Folder = $Folder
    }
}

function New-PreparedHive($Target, [int]$Index) {
    Assert-RegularEntry $Target.Path
    Assert-CleanHive $Target.Path
    $folder = Join-Path $Target.Job ('hive-{0:D3}' -f $Index)
    [void][IO.Directory]::CreateDirectory($folder)
    $backup = Join-Path $folder 'original.hiv'
    $original = Backup-File $Target.Path $backup
    $logs = @(foreach ($suffix in '.LOG', '.LOG1', '.LOG2') {
        $path = $Target.Path + $suffix
        if (Test-Path -LiteralPath $path) {
            Assert-RegularEntry $path
            Backup-File $path ($backup + $suffix)
        }
    })
    $working = Join-Path $folder 'working.hiv'
    $null = Copy-Verified $backup $working
    $export = Join-Path $folder 'export.hiv'
    Export-CompactHive $working $export
    $candidate = Join-Path $folder 'compacted.hiv'
    $candidateHash = Copy-Verified $export $candidate
    $savings = (Get-Item -LiteralPath $backup -Force).Length - (Get-Item -LiteralPath $candidate -Force).Length
    foreach ($scratch in 'working.hiv', 'export.hiv') {
        foreach ($suffix in '', '.LOG', '.LOG1', '.LOG2') {
            [IO.File]::Delete((Join-Path $folder ($scratch + $suffix)))
        }
    }
    $manifest = [pscustomobject]@{
        Original = $Target.RelativePath; SHA256 = $original.SHA256; Hive = $original; Logs = $logs
        CandidateHash = $candidateHash; Savings = $savings
    }
    Write-DurableJson (Join-Path $folder 'backup.json') $manifest
    Get-PreparedHive $Target $folder $manifest
}

function Move-HiveFile([string]$Source, $Entry) {
    $stagedAcl = [Security.AccessControl.FileSecurity]::new()
    $stagedAcl.SetSecurityDescriptorBinaryForm($Entry.Security.GetSecurityDescriptorBinaryForm())
    $stagedAcl.SetAccessRuleProtection($true, $true)
    Set-Acl -LiteralPath $Source -AclObject $stagedAcl
    # These attributes describe the file entry. NTFS manages allocation attributes such as SparseFile.
    $preserved = [IO.FileAttributes]'ReadOnly, Hidden, System, Archive, NotContentIndexed'
    $attributes = $Entry.Attributes -band $preserved
    if ($attributes -eq 0) { $attributes = [IO.FileAttributes]::Normal }
    [IO.File]::SetAttributes($Source, $attributes)
    [WinOptimizerRegistryDefrag]::Move($Source, $Entry.Path, $true)
    Set-Acl -LiteralPath $Entry.Path -AclObject $Entry.Security
}

function Install-PreparedHive($Hive) {
    Write-DurableJson (Join-Path $Hive.Folder 'attempted') $true
    # Persist log moves before publishing the clean replacement. Each main file has a clean header.
    foreach ($log in $Hive.Logs) { [WinOptimizerRegistryDefrag]::Move($log.Path, $log.Parked, $false) }
    Move-HiveFile $Hive.Candidate $Hive.Original
    if ((Get-FileHashValue $Hive.Original.Path) -ne $Hive.CandidateHash) {
        throw "Installed hive verification failed: $($Hive.Original.Path)"
    }
}

function Assert-VerifiedBackup($Entry) {
    Assert-RegularEntry $Entry.Backup
    if ((Get-FileHashValue $Entry.Backup) -ne $Entry.Hash) {
        throw "The original registry backup could not be verified: $($Entry.Backup)"
    }
}

function Restore-BackupEntry($Entry, [string]$Folder, [string]$Parked = '') {
    Assert-VerifiedBackup $Entry
    if (Test-Path -LiteralPath $Entry.Path) {
        Assert-RegularEntry $Entry.Path
        if ((Get-FileHashValue $Entry.Path) -eq $Entry.Hash) {
            Set-Acl -LiteralPath $Entry.Path -AclObject $Entry.Security
            return
        }
    }
    if ($Parked -and (Test-Path -LiteralPath $Parked)) {
        Assert-RegularEntry $Parked
        if ((Get-FileHashValue $Parked) -eq $Entry.Hash) {
            [WinOptimizerRegistryDefrag]::Move($Parked, $Entry.Path, $true)
        }
        else { $Parked = '' }
    }
    else { $Parked = '' }
    if (-not $Parked) {
        $restore = Join-Path $Folder ('restore-' + [guid]::NewGuid().ToString('N') + '.tmp')
        try {
            $null = Copy-Verified $Entry.Backup $restore
            Move-HiveFile $restore $Entry
        }
        finally { [IO.File]::Delete($restore) }
    }
    if ((Get-FileHashValue $Entry.Path) -ne $Entry.Hash) { throw "Restored registry file verification failed: $($Entry.Path)" }
}

function Restore-PreparedHive($Hive) {
    Restore-BackupEntry $Hive.Original $Hive.Folder
    foreach ($log in $Hive.Logs) {
        Restore-BackupEntry $log $Hive.Folder $log.Parked
    }
}

function Restore-AttemptedHives([object[]]$Hives, [string]$Reason) {
    $errors = [Collections.Generic.List[string]]::new()
    $errors.Add($Reason)
    for ($i = $Hives.Count - 1; $i -ge 0; $i--) {
        for ($attempt = 0; $attempt -lt 2; $attempt++) {
            try { Restore-PreparedHive $Hives[$i]; break }
            catch { if ($attempt -eq 1) { $errors.Add($_.Exception.Message) } }
        }
    }
    $state = if ($errors.Count -gt 1) { 'RestoreFailed' } elseif ($Hives.Count -gt 0) { 'Restored' } else { 'Failed' }
    [pscustomobject]@{ State = $state; Compacted = 0; Errors = $errors.ToArray() }
}

# Prepare every hive first. Reverse every attempted replacement if any target fails.
function Invoke-HiveTransaction([object[]]$Targets, [scriptblock]$RecordSuccess) {
    $attempted = [Collections.Generic.List[object]]::new()
    try {
        $prepared = for ($index = 0; $index -lt $Targets.Count; $index++) {
            New-PreparedHive $Targets[$index] $index
        }
        foreach ($hive in $prepared) {
            if ($hive.Savings -le 4096) { continue }
            $attempted.Add($hive)
            Install-PreparedHive $hive
        }
        $result = [pscustomobject]@{ State = 'Completed'; Compacted = $attempted.Count; Errors = @() }
        if ($null -ne $RecordSuccess) { & $RecordSuccess $result }
        return $result
    }
    catch {
        Restore-AttemptedHives $attempted.ToArray() $_.Exception.Message
    }
}

function Restore-InterruptedMaintenance([object[]]$Targets) {
    # Check every attempted hive before restoring any of them. A later Windows boot may have written new data.
    $hives = @(for ($index = 0; $index -lt $Targets.Count; $index++) {
        $target = $Targets[$index]
        $folder = Join-Path $target.Job ('hive-{0:D3}' -f $index)
        $attempted = Join-Path $folder 'attempted'
        if (-not (Test-Path -LiteralPath $attempted)) { continue }
        Assert-RegularEntry $attempted
        $manifest = Join-Path $folder 'backup.json'
        Assert-RegularEntry $manifest
        $hive = Get-PreparedHive $target $folder (ConvertFrom-Json ([IO.File]::ReadAllText($manifest)))
        Assert-VerifiedBackup $hive.Original
        Assert-RegularEntry $target.Path
        $currentHash = Get-FileHashValue $target.Path
        if ($currentHash -ne $hive.Original.Hash -and $currentHash -ne $hive.CandidateHash) {
            throw "The registry hive changed after maintenance started: $($target.Path)"
        }
        foreach ($log in $hive.Logs) { Assert-VerifiedBackup $log }
        foreach ($suffix in '.LOG', '.LOG1', '.LOG2') {
            $path = $target.Path + $suffix
            if (-not (Test-Path -LiteralPath $path)) { continue }
            Assert-RegularEntry $path
            $log = $hive.Logs | Where-Object Path -EQ $path
            if ($null -eq $log -or (Get-FileHashValue $path) -ne $log.Hash) {
                throw "A registry log changed after maintenance started: $path"
            }
        }
        $hive
    })
    Restore-AttemptedHives $hives 'Registry maintenance was interrupted.'
}

function Resolve-JobVolumes($Plan) {
    $drives = [IO.DriveInfo]::GetDrives() | Where-Object {
        $_.IsReady -and $_.DriveType -eq 'Fixed' -and $_.DriveFormat -eq 'NTFS' -and
        $_.Name -ne [IO.Path]::GetPathRoot([Environment]::SystemDirectory)
    }
    foreach ($volume in $Plan.Volumes) {
        $matches = @(
            foreach ($drive in $drives) {
                $folder = Join-Path $drive.Name $Plan.Job
                $marker = Join-Path $folder 'volume.id'
                if (Test-Path -LiteralPath $marker) {
                    Assert-RegularEntry $marker
                    if ([IO.File]::ReadAllText($marker) -ceq $volume.Id) {
                        [pscustomobject]@{ Job = $folder; Root = $drive.Name }
                    }
                }
            }
        )
        if ($matches.Count -ne 1) { throw 'Cannot identify exactly one offline volume for a reviewed hive.' }
        [pscustomobject]@{ Job = $matches[0].Job; Root = $matches[0].Root; Plan = $volume }
    }
}

function Write-Receipt([string]$Job, $Result, [bool]$CleanupPending = $false, [string[]]$CleanupErrors = @()) {
    $receipt = [pscustomobject]@{
        State = $Result.State; Compacted = $Result.Compacted; Errors = $Result.Errors
        CleanupPending = $CleanupPending; CleanupErrors = $CleanupErrors
    }
    Write-DurableJson (Join-Path $Job 'result.json') $receipt
}

function Invoke-BcdCommand([string]$System, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $lines = & (Join-Path $System 'bcdedit.exe') @Arguments 2>&1
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Text = ($lines -join [Environment]::NewLine) }
}

function Disable-MaintenanceBoot([string]$System, [string]$Loader) {
    # Verify the generated loader has no remaining boot-manager references, including the one-time sequence.
    $bootManager = '{9dea862c-5cdd-4e70-acc1-f32b344d4795}'
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $remove = Invoke-BcdCommand $System @('/bootsequence', $Loader, '/remove')
        $status = Invoke-BcdCommand $System @('/enum', '{bootmgr}', '/v')
        if ($status.ExitCode -eq 0 -and $status.Text -match [regex]::Escape($bootManager) -and
            $status.Text -notmatch [regex]::Escape($Loader)) {
            return
        }
    }
    throw "Cannot disarm the one-time registry maintenance boot. $($remove.Text) $($status.Text)"
}

function Assert-DefaultWindowsBoot([string]$System, [string]$WindowsLoader) {
    $default = Invoke-BcdCommand $System @('/enum', '{default}', '/v')
    $id = [regex]::Match($default.Text, '\{[a-fA-F0-9-]{36}\}').Value
    if ($default.ExitCode -ne 0 -or $id -ne $WindowsLoader) { throw 'Cannot confirm the original Windows boot entry.' }
}

function Invoke-BootEntryRemoval([string]$System, [string]$Entry) {
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $remove = Invoke-BcdCommand $System @('/delete', $Entry, '/cleanup')
        if ($remove.ExitCode -eq 0) { return }
        # A previous cleanup may already have removed this entry.
        $status = Invoke-BcdCommand $System @('/enum', 'all', '/v')
        if ($status.ExitCode -eq 0 -and $status.Text -match '\{9dea862c-5cdd-4e70-acc1-f32b344d4795\}' -and
            $status.Text -notmatch [regex]::Escape($Entry)) { return }
    }
    throw "BCDEdit could not remove boot entry $Entry (exit $($remove.ExitCode)). $($remove.Text)"
}

function Complete-MaintenanceBoot([string]$System, $Plan, [string]$Job, $Result) {
    $errors = [Collections.Generic.List[string]]::new()
    try {
        Invoke-BootEntryRemoval $System $Plan.Loader
        Invoke-BootEntryRemoval $System $Plan.Device
        # The boot images are safe to discard once both generated BCD objects are gone.
        foreach ($name in 'boot.sdi', 'boot.wim') {
            try { [IO.File]::Delete((Join-Path $Job $name)) }
            catch { $errors.Add("Could not remove ${name}: $($_.Exception.Message)") }
        }
    }
    catch { $errors.Add($_.Exception.Message) }

    try { Write-Receipt $Job $Result -CleanupErrors $errors.ToArray() }
    catch { Write-Warning "Could not publish the boot cleanup result: $($_.Exception.Message)" }
    foreach ($issue in $errors) { Write-Warning $issue }
}

function Claim-MaintenanceJob([string]$Job, [string]$Marker = 'started') {
    $claim = [IO.File]::Open((Join-Path $Job $Marker), [IO.FileMode]::CreateNew)
    try { $claim.Flush($true) }
    finally { $claim.Dispose() }
}

function Get-MaintenanceTargets($Plan) {
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($volume in (Resolve-JobVolumes $Plan)) {
        foreach ($relative in $volume.Plan.Hives) {
            $path = [IO.Path]::GetFullPath((Join-Path $volume.Root $relative))
            if ($relative -cne $path.Substring(3) -or -not $path.StartsWith($volume.Root, [StringComparison]::OrdinalIgnoreCase) -or
                -not $seen.Add($path)) {
                throw 'Invalid or duplicate offline hive path.'
            }
            [pscustomobject]@{ Path = $path; Job = $volume.Job; RelativePath = $relative }
        }
    }
}

function Invoke-MaintenanceJob([string]$System, $Plan) {
    $identifier = '^\{[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}\}$'
    if ($plan.Job -cnotmatch '^WinOptimizer\.RegistryDefrag-[a-f0-9]{32}$' -or
        $plan.Loader -cnotmatch $identifier -or $plan.Device -cnotmatch $identifier -or
        $plan.WindowsLoader -cnotmatch $identifier -or $plan.Loader -in $plan.Device, $plan.WindowsLoader -or
        $plan.Device -eq $plan.WindowsLoader) {
        throw 'Invalid maintenance job.'
    }
    $systemVolume = @($plan.Volumes | Where-Object System)
    if ($systemVolume.Count -ne 1) { throw 'Invalid maintenance system volume.' }

    Disable-MaintenanceBoot $system $plan.Loader
    Assert-DefaultWindowsBoot $system $plan.WindowsLoader
    $offlineWindows = Resolve-JobVolumes ([pscustomobject]@{ Job = $plan.Job; Volumes = $systemVolume })
    $job = $offlineWindows.Job
    $started = Join-Path $job 'started'
    $interrupted = Test-Path -LiteralPath $started
    if ($interrupted) { Assert-RegularEntry $started }
    else { Claim-MaintenanceJob $job }
    $prior = $null
    $receipt = Join-Path $job 'result.json'
    try {
        $result = $null
        if ($interrupted -and (Test-Path -LiteralPath $receipt)) {
            Assert-RegularEntry $receipt
            $prior = ConvertFrom-Json ([IO.File]::ReadAllText($receipt))
            if ($prior.State -in 'Completed', 'Restored', 'Failed') {
                if (-not $prior.CleanupPending -and @($prior.CleanupErrors).Count -eq 0) { return }
                $result = $prior
            }
        }
        if ($null -eq $result) {
            Assert-ColdShutdown $offlineWindows.Root
            $targets = @(Get-MaintenanceTargets $plan)
            if ($targets.Count -eq 0) { throw 'The maintenance plan contains no hives.' }
            if ($interrupted) {
                Claim-MaintenanceJob $job 'recovery-started'
                $result = Restore-InterruptedMaintenance $targets
            }
            else {
                $result = Invoke-HiveTransaction $targets {
                    param($success)
                    Write-Receipt $job $success -CleanupPending $true
                }
            }
        }
    }
    catch {
        # Keep the original error if a previous recovery already failed.
        if ($null -ne $prior -and $prior.PSObject.Properties['State'] -and $prior.State -eq 'RestoreFailed' -and
            (Test-Path -LiteralPath (Join-Path $job 'recovery-started'))) {
            $result = $prior
        }
        else {
            $state = if ($interrupted) { 'RestoreFailed' } else { 'Failed' }
            $result = [pscustomobject]@{ State = $state; Compacted = 0; Errors = @($_.Exception.Message) }
        }
    }
    if ($result.State -ne 'Completed') {
        foreach ($issue in $result.Errors) { Write-Warning $issue }
        try { Write-Receipt $job $result -CleanupPending $true }
        catch { Write-Warning $_.Exception.Message }
    }
    if ($result.State -eq 'RestoreFailed') {
        throw "Registry recovery needs attention. Review the protected job directory $job before restarting."
    }

    Complete-MaintenanceBoot $system $plan $job $result
    Assert-DefaultWindowsBoot $system $plan.WindowsLoader
}

function Start-RegistryMaintenance {
    if (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\MiniNT')) {
        throw 'Registry maintenance must run in Windows PE.'
    }
    $system = [Environment]::SystemDirectory
    $plan = ConvertFrom-Json ([IO.File]::ReadAllText((Join-Path $system 'RegistryDefrag.json')))
    $mutex = [Threading.Mutex]::new($false, 'Global\WinOptimizer.RegistryDefrag')
    $ownsMutex = $false
    try {
        try { $ownsMutex = $mutex.WaitOne(0) }
        catch [Threading.AbandonedMutexException] { $ownsMutex = $true }
        if (-not $ownsMutex) { throw 'Registry maintenance is already running.' }
        Add-Type -Path (Join-Path $system 'WinOptimizer.RegistryDefrag.dll')
        [WinOptimizerRegistryDefrag]::EnableRestorePrivilege()
        Invoke-MaintenanceJob $system $plan
        & (Join-Path $system 'wpeutil.exe') reboot
        if ($LASTEXITCODE -ne 0) { throw 'Windows PE could not restart the computer.' }
    }
    finally {
        if ($ownsMutex) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

if ($MyInvocation.InvocationName -ne '.') { Start-RegistryMaintenance }
