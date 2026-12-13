$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$scripts = Join-Path $PSScriptRoot '..\src\WinOptimizer.Infrastructure\Features\Cleaner\Scripts'
. (Join-Path $scripts 'Invoke-RegistryDefrag.ps1')

# Compile the same native rename helper the scheduler embeds in WinPE.
$tokens = $null
$parseErrors = $null
$scheduler = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $scripts 'Schedule-RegistryDefrag.ps1'), [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -ne 0) { throw ($parseErrors -join [Environment]::NewLine) }
$helper = $scheduler.Find({
    param($node)
    $node -is [Management.Automation.Language.StringConstantExpressionAst] -and
        $node.Value.Contains('public static class WinOptimizerRegistryDefrag')
}, $true)
Add-Type -TypeDefinition $helper.Value

function Assert-Equal($Expected, $Actual, [string]$Message) {
    if ($Expected -ne $Actual) { throw "$Message Expected '$Expected', got '$Actual'." }
}

# Fake the registry loader and exporter. Verify the file operations on real local NTFS fixtures.
function Invoke-RegistryTool([string[]]$Arguments) {
    switch ($Arguments[0]) {
        'load' {
            if ($Arguments[2] -notmatch '\\hive-\d{3}\\(working|export)\.hiv$') {
                throw "The registry loader received a live path: $($Arguments[2])"
            }
            Assert-CleanHive $Arguments[2]
        }
        'save' {
            if ($script:rejectExport) { throw 'Simulated export failure' }
            $bytes = [byte[]]::new(4096)
            [Text.Encoding]::ASCII.GetBytes('regf').CopyTo($bytes, 0)
            [IO.File]::WriteAllBytes($Arguments[2], $bytes)
        }
        'compare' {
            Assert-Equal '/s,/on' ($Arguments[3..4] -join ',') 'The verification must compare all keys and values without printing them.'
            if ($script:rejectComparison) { throw 'Simulated content mismatch' }
        }
        'unload' { }
        default { throw "Unexpected registry operation: $($Arguments[0])" }
    }
}

function Get-FileHashValue([string]$Path) {
    if ($Path -eq $script:rejectInstalled -and (Get-Item -LiteralPath $Path).Length -eq 4096) {
        $script:rejectInstalled = $null
        $script:restoreReadFailures = 1
        throw 'Simulated verification failure after replacement'
    }
    if ($script:restoreReadFailures -gt 0 -and $Path -eq $script:rejectRestoreBackup) {
        $script:restoreReadFailures--
        throw 'Simulated backup read failure'
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function New-FixtureHive([string]$Job, [string]$Name, [bool]$WithLog) {
    $path = Join-Path $Job $Name
    $bytes = [byte[]]::new(16384)
    [Text.Encoding]::ASCII.GetBytes('regf').CopyTo($bytes, 0)
    [IO.File]::WriteAllBytes($path, $bytes)
    if ($WithLog) { [IO.File]::WriteAllText($path + '.LOG1', 'original log') }
    [pscustomobject]@{ Path = $path; Job = $Job; RelativePath = $Name }
}

function Invoke-BcdCommand([string]$System, [string[]]$Arguments) {
    Assert-Equal 'fixture' $System 'The harness must never call BCDEdit.'
    $exit = 0
    $message = ''
    $manager = '{9dea862c-5cdd-4e70-acc1-f32b344d4795}'
    switch ($Arguments[0]) {
        '/bootsequence' {
            Assert-Equal '/remove' $Arguments[2] 'Disarm only the generated loader.'
            $script:bootEvents.Add('disarm')
            $script:loader = $Arguments[1]
        }
        '/enum' {
            Assert-Equal '/v' $Arguments[2] 'BCD checks must use full identifiers.'
            switch ($Arguments[1]) {
                '{bootmgr}' {
                    $script:bootEvents.Add('verify-disarm')
                    $message = if ($script:rejectDisarm) { "$manager Windows boot sequence $script:loader" } else { $manager }
                }
                '{default}' {
                    $script:bootEvents.Add('verify-default')
                    $message = if ($script:rejectDefault) { '{00000000-0000-0000-0000-000000000001}' } else { $script:windowsLoader }
                }
                'all' { $message = "$manager $script:rejectBootEntry" }
                default { throw "Unexpected boot enumeration: $($Arguments[1])" }
            }
        }
        '/delete' {
            Assert-Equal '/cleanup' $Arguments[2] 'Delete only the named BCD object and its references.'
            $script:bootEntries.Add($Arguments[1])
            if ($Arguments[1] -in $script:rejectBootEntry, $script:alreadyRemoved) {
                $exit = 1
                $message = "Simulated BCDEdit failure for $($Arguments[1])"
            }
        }
        default { throw "Unexpected BCD operation: $($Arguments[0])" }
    }
    [pscustomobject]@{ ExitCode = $exit; Text = $message }
}

function Resolve-JobVolumes($Plan) {
    $script:bootEvents.Add('resolve')
    foreach ($volume in $Plan.Volumes) {
        [pscustomobject]@{ Job = $volume.Fixture; Root = [IO.Path]::GetPathRoot($volume.Fixture); Plan = $volume }
    }
}

function Assert-ColdShutdown([string]$Root) { }

function New-FixturePlan([string]$Job, [string[]]$Names) {
    $paths = @($Names | ForEach-Object { (Join-Path $Job $_).Substring(3) })
    [pscustomobject]@{
        Job = 'WinOptimizer.RegistryDefrag-' + [guid]::NewGuid().ToString('N')
        Loader = [guid]::NewGuid().ToString('B')
        Device = [guid]::NewGuid().ToString('B')
        WindowsLoader = $script:windowsLoader
        Volumes = @([pscustomobject]@{ Fixture = $Job; System = $true; Hives = $paths })
    }
}

$testRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\build'))
$fixture = Join-Path $testRoot ('registry-defrag-tests-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
try {
    $script:rejectExport = $false
    $script:rejectComparison = $false
    $script:rejectInstalled = $null
    $script:restoreReadFailures = 0
    $script:rejectRestoreBackup = $null
    $script:rejectDisarm = $false
    $script:rejectDefault = $false
    $script:windowsLoader = [guid]::NewGuid().ToString('B')
    $script:alreadyRemoved = 'missing-loader'
    $script:bootEvents = [Collections.Generic.List[string]]::new()
    $completedJob = Join-Path $fixture 'completed'
    [void][IO.Directory]::CreateDirectory($completedJob)
    Claim-MaintenanceJob $completedJob
    $replayed = $true
    try { Claim-MaintenanceJob $completedJob }
    catch [IO.IOException] { $replayed = $false }
    Assert-Equal $false $replayed 'A claimed job must never run twice.'
    $completed = New-FixtureHive $completedJob 'NTUSER.DAT' $false
    $originalHash = Get-FileHashValue $completed.Path
    $result = Invoke-HiveTransaction @($completed) { param($receipt) Write-Receipt $completedJob $receipt }
    Assert-Equal 'Completed' $result.State 'Compaction failed.'
    Assert-Equal 1 $result.Compacted 'Compaction count is wrong.'
    Assert-Equal 4096 (Get-Item -LiteralPath $completed.Path).Length 'The replacement was not installed.'
    Assert-Equal $originalHash (Get-FileHashValue (Join-Path $completedJob 'hive-000\original.hiv')) 'The verified original was lost.'
    Assert-Equal 'Completed' ((Get-Content -Raw -LiteralPath (Join-Path $completedJob 'result.json') | ConvertFrom-Json).State) 'The receipt is incorrect.'

    $plan = [pscustomobject]@{ Loader = 'loader'; Device = 'device' }
    foreach ($failedEntry in 'loader', 'device', '', 'already-removed') {
        $script:bootEntries = [Collections.Generic.List[string]]::new()
        $script:rejectBootEntry = if ($failedEntry -eq 'already-removed') { '' } else { $failedEntry }
        $plan.Loader = if ($failedEntry -eq 'already-removed') { $script:alreadyRemoved } else { 'loader' }
        foreach ($name in 'boot.sdi', 'boot.wim') { [IO.File]::WriteAllText((Join-Path $completedJob $name), 'fixture') }
        Write-Receipt $completedJob $result -CleanupPending $true
        $pending = Get-Content -Raw -LiteralPath (Join-Path $completedJob 'result.json') | ConvertFrom-Json
        Assert-Equal $true $pending.CleanupPending 'The provisional receipt must report pending boot cleanup.'

        Complete-MaintenanceBoot 'fixture' $plan $completedJob $result

        $receipt = Get-Content -Raw -LiteralPath (Join-Path $completedJob 'result.json') | ConvertFrom-Json
        Assert-Equal 'Completed' $receipt.State 'Boot cleanup must preserve the compaction outcome.'
        Assert-Equal $false $receipt.CleanupPending 'The receipt must contain the final cleanup outcome.'
        $expectedOrder = switch ($failedEntry) {
            'loader' { 'loader,loader' }
            'device' { 'loader,device,device' }
            'already-removed' { 'missing-loader,device' }
            default { 'loader,device' }
        }
        Assert-Equal $expectedOrder ($script:bootEntries -join ',') 'Incorrect boot-entry removal order or retry count.'
        if ($script:rejectBootEntry -and ($receipt.CleanupErrors -join ' ') -notmatch "Simulated BCDEdit failure for $failedEntry") {
            throw 'A failed boot cleanup must be recorded.'
        }
        if (-not $script:rejectBootEntry) { Assert-Equal 0 @($receipt.CleanupErrors).Count 'Safe cleanup reported an error.' }
        foreach ($name in 'boot.sdi', 'boot.wim') {
            Assert-Equal ([bool]$script:rejectBootEntry) ([IO.File]::Exists((Join-Path $completedJob $name))) 'Boot images must be retained until both entries are removed.'
        }
    }

    $failedJob = Join-Path $fixture 'failed'
    [void][IO.Directory]::CreateDirectory($failedJob)
    $failed = New-FixtureHive $failedJob 'SYSTEM' $true
    $script:rejectExport = $true
    $result = Invoke-HiveTransaction @($failed)
    Assert-Equal 'Failed' $result.State 'Export failure should block replacement.'
    Assert-Equal $originalHash (Get-FileHashValue $failed.Path) 'Export failure modified the original.'
    Assert-Equal 'original log' ([IO.File]::ReadAllText($failed.Path + '.LOG1')) 'Export failure modified the original log.'

    $compareJob = [IO.Directory]::CreateDirectory((Join-Path $fixture 'mismatch')).FullName
    $mismatch = New-FixtureHive $compareJob 'SYSTEM' $true
    $script:rejectExport = $false
    $script:rejectComparison = $true
    $result = Invoke-HiveTransaction @($mismatch)
    Assert-Equal 'Failed' $result.State 'A difference in registry values must prevent installation.'
    Assert-Equal $originalHash (Get-FileHashValue $mismatch.Path) 'Comparison failure modified the original.'

    $rollbackJob = Join-Path $fixture 'restored'
    [void][IO.Directory]::CreateDirectory($rollbackJob)
    $first = New-FixtureHive $rollbackJob 'SOFTWARE' $true
    $second = New-FixtureHive $rollbackJob 'SYSTEM' $true
    $script:rejectComparison = $false
    $script:rejectInstalled = $second.Path
    $script:rejectRestoreBackup = Join-Path $rollbackJob 'hive-001\original.hiv'
    $result = Invoke-HiveTransaction @($first, $second)
    Assert-Equal 'Restored' $result.State 'Both attempted replacements should be restored.'
    Assert-Equal 0 $result.Compacted 'Rolled-back replacements were counted.'
    foreach ($hive in $first, $second) {
        Assert-Equal $originalHash (Get-FileHashValue $hive.Path) 'The original hive was not restored.'
        Assert-Equal 'original log' ([IO.File]::ReadAllText($hive.Path + '.LOG1')) 'The original log was not restored.'
    }

    $blockedJob = [IO.Directory]::CreateDirectory((Join-Path $fixture 'blocked')).FullName
    $blocked = New-FixtureHive $blockedJob 'SOFTWARE' $true
    $script:rejectDisarm = $true
    $script:bootEvents.Clear()
    try { Invoke-MaintenanceJob 'fixture' (New-FixturePlan $blockedJob @('SOFTWARE')); throw 'Expected disarm failure.' }
    catch { if ($_.Exception.Message -notlike 'Cannot disarm the one-time*') { throw } }
    Assert-Equal 'disarm,verify-disarm,disarm,verify-disarm' ($script:bootEvents -join ',') 'The worker must check disarming twice at most, before handling hives.'
    Assert-Equal $false (Test-Path -LiteralPath (Join-Path $blockedJob 'started')) 'Disarm failure started the job.'
    Assert-Equal $originalHash (Get-FileHashValue $blocked.Path) 'Disarm failure modified the hive.'
    $script:rejectDisarm = $false
    $script:rejectDefault = $true
    $script:bootEvents.Clear()
    try { Invoke-MaintenanceJob 'fixture' (New-FixturePlan $blockedJob @('SOFTWARE')); throw 'Expected default boot failure.' }
    catch { Assert-Equal 'Cannot confirm the original Windows boot entry.' $_.Exception.Message 'A changed default boot entry must block compaction.' }
    Assert-Equal 'disarm,verify-disarm,verify-default' ($script:bootEvents -join ',') 'The worker must verify fallback before handling hives.'
    Assert-Equal $originalHash (Get-FileHashValue $blocked.Path) 'Default boot failure modified the hive.'
    $script:rejectDefault = $false

    $freshJob = [IO.Directory]::CreateDirectory((Join-Path $fixture 'fresh')).FullName
    $fresh = New-FixtureHive $freshJob 'SOFTWARE' $true
    $freshPlan = New-FixturePlan $freshJob @('SOFTWARE')
    $script:bootEntries.Clear()
    Invoke-MaintenanceJob 'fixture' $freshPlan
    $freshResult = Get-Content -Raw -LiteralPath (Join-Path $freshJob 'result.json') | ConvertFrom-Json
    Assert-Equal 'Completed' $freshResult.State 'The first boot did not compact the verified hive.'
    $freshHash = Get-FileHashValue $fresh.Path
    Assert-Equal $false ($freshHash -eq $originalHash) 'The compacted hive was not installed.'
    $script:rejectExport = $true
    Invoke-MaintenanceJob 'fixture' $freshPlan
    $script:rejectExport = $false
    Assert-Equal $freshHash (Get-FileHashValue $fresh.Path) 'A completed job was replayed.'
    Assert-Equal 2 $script:bootEntries.Count 'A completed job repeated boot cleanup.'

    foreach ($scenario in 'before-write', 'after-log', 'after-replace', 'new-log', 'damaged-backup', 'recovery-exhausted') {
        $job = [IO.Directory]::CreateDirectory((Join-Path $fixture $scenario)).FullName
        $target = New-FixtureHive $job 'SYSTEM' $true
        $plan = New-FixturePlan $job @('SYSTEM')
        Claim-MaintenanceJob $job
        $prepared = New-PreparedHive (Get-MaintenanceTargets $plan) 0
        switch ($scenario) {
            'before-write' { }
            'after-log' {
                Write-DurableJson (Join-Path $prepared.Folder 'attempted') $true
                $log = $prepared.Logs[0]
                [WinOptimizerRegistryDefrag]::Move($log.Path, $log.Parked, $false)
            }
            default { Install-PreparedHive $prepared }
        }
        $script:bootEntries.Clear()
        $script:bootEvents.Clear()
        if ($scenario -eq 'new-log') { [IO.File]::WriteAllText(($target.Path + '.LOG2'), 'written by Windows') }
        if ($scenario -eq 'damaged-backup') { [IO.File]::WriteAllText($prepared.Original.Backup, 'corrupted backup') }
        if ($scenario -eq 'recovery-exhausted') { Claim-MaintenanceJob $job 'recovery-started' }
        if ($scenario -eq 'after-replace') {
            # Recover from the verified log backup even if the parked log is unavailable.
            [IO.File]::Delete($prepared.Logs[0].Parked)
        }
        $recoveryBlocked = $scenario -in 'new-log', 'damaged-backup', 'recovery-exhausted'
        $canReboot = $true
        try { Invoke-MaintenanceJob 'fixture' $plan }
        catch {
            if ($_.Exception.Message -notlike 'Registry recovery needs attention.*') { throw }
            $canReboot = $false
        }
        $receiptPath = Join-Path $job 'result.json'
        $receipt = Get-Content -Raw -LiteralPath $receiptPath | ConvertFrom-Json
        Assert-Equal (-not $recoveryBlocked) $canReboot 'Unsafe recovery must remain in the console.'
        Assert-Equal 'disarm' $script:bootEvents[0] 'Boot disarming must precede recovery.'
        if ($recoveryBlocked) {
            Assert-Equal 'RestoreFailed' $receipt.State 'Unsafe recovery was not recorded.'
            Assert-Equal 0 $script:bootEntries.Count 'Blocked recovery must preserve its WinPE image.'
            Assert-Equal $prepared.CandidateHash (Get-FileHashValue $target.Path) 'Recovery overwrote a hive without verification.'
            if ($scenario -eq 'new-log') {
                Assert-Equal 'written by Windows' ([IO.File]::ReadAllText($target.Path + '.LOG2')) 'Recovery removed later data.'
                try { Invoke-MaintenanceJob 'fixture' $plan; throw 'Expected replay guard.' }
                catch { if ($_.Exception.Message -notlike 'Registry recovery needs attention.*') { throw } }
                $receipt = Get-Content -Raw -LiteralPath $receiptPath | ConvertFrom-Json
                if (($receipt.Errors -join ' ') -notmatch 'A registry log changed') { throw 'Re-entry erased the original recovery error.' }
            }
        }
        else {
            Assert-Equal $(if ($scenario -eq 'before-write') { 'Failed' } else { 'Restored' }) $receipt.State 'Incorrect interrupted job outcome.'
            Assert-Equal $originalHash (Get-FileHashValue $target.Path) 'Recovery did not preserve the original hive.'
            Assert-Equal 'original log' ([IO.File]::ReadAllText($target.Path + '.LOG1')) 'Recovery did not restore the original log.'
            Assert-Equal 2 $script:bootEntries.Count 'Safe recovery did not clean up both BCD entries.'
            Invoke-MaintenanceJob 'fixture' $plan
            Assert-Equal $originalHash (Get-FileHashValue $target.Path) 'Re-entry after a receipt tried to compact again.'
        }
    }
    Write-Output 'Registry defragmentation transaction checks passed.'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $fixture).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -ne $testRoot -or
        [IO.Path]::GetFileName($resolved) -notmatch '^registry-defrag-tests-[a-f0-9]{32}$') { throw 'Invalid fixture path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
