param([Parameter(Mandatory = $true)][string]$ScriptPath)
$ErrorActionPreference = 'Stop'

# Replace only the Windows Update COM boundary; execute the bundled production script.
function Assert-True($condition, [string]$message) {
    if (-not $condition) { throw $message }
}
function New-TestCollection([object[]]$values) {
    $collection = [pscustomobject]@{ Values = $values; Count = $values.Count }
    $collection | Add-Member ScriptMethod Item { param($index) $this.Values[$index] }
    return $collection
}
function New-TestUpdate([string]$id, [object[]]$children = @(), [bool]$license = $true) {
    $offer = [pscustomobject]@{
        Identity = [pscustomobject]@{ UpdateID = $id; RevisionNumber = 7 }
        Title = 'Official test driver'; DriverProvider = 'Test'; DriverClass = 'Net'
        DriverHardwareID = 'PCI\TEST'; DriverVerDate = [datetime]'2026-01-01'; MaxDownloadSize = 4096
        EulaAccepted = $license; IsDownloaded = $true; BundledUpdates = (New-TestCollection $children)
        DownloadCode = 2; DownloadHResult = 0
    }
    $offer | Add-Member ScriptMethod CopyFromCache {
        param($destination, $extract)
        if ($this.BundledUpdates.Count -gt 0) { throw 'Parent bundles cannot be copied.' }
        [IO.File]::WriteAllText((Join-Path $destination 'driver.inf'), $this.Identity.UpdateID)
    }
    return $offer
}
function New-Object {
    param([string]$ComObject)
    if ($ComObject -eq 'Microsoft.Update.Session') { return $script:testSession }
    if ($ComObject -eq 'Microsoft.Update.UpdateColl') {
        $collection = [pscustomobject]@{ Values = [Collections.Generic.List[object]]::new() }
        $collection | Add-Member ScriptMethod Add { param($update) $this.Values.Add($update); return $this.Values.Count - 1 }
        return $collection
    }
    throw "Unexpected COM request: $ComObject"
}
$testSearcher = [pscustomobject]@{ ServerSelection = 0; Online = $false }
$testSearcher | Add-Member ScriptMethod Search {
    param($criteria)
    Assert-True ($this.ServerSelection -eq 2 -and $this.Online) 'Expected the public online Windows Update service.'
    Assert-True ($criteria -eq "IsInstalled=0 and IsHidden=0 and Type='Driver' and DeploymentAction=*") 'Expected an unrestricted deployment search for nonhidden, uninstalled drivers.'
    if ($script:testSearchFailure) { return [pscustomobject]@{ ResultCode = 4 } }
    return [pscustomobject]@{ ResultCode = 2; Updates = (New-TestCollection $script:testOffers) }
}
$script:testSession = [pscustomobject]@{ ClientApplicationID = '' }
$script:testSession | Add-Member ScriptMethod CreateUpdateSearcher { return $script:testSearcher }
$script:testSession | Add-Member ScriptMethod CreateUpdateDownloader {
    $downloader = [pscustomobject]@{ Updates = $null; Priority = 2 }
    $downloader | Add-Member ScriptMethod Download {
        $script:testDownloadJobs.Add($this.Updates.Values.Count)
        $script:testDownloadPriorities.Add($this.Priority)
        $results = foreach ($offer in $this.Updates.Values) {
            Assert-True ($offer.EulaAccepted -and -not $offer.IsDownloaded) 'Only uncached, licensed offers belong in a download job.'
            if ($offer.DownloadCode -eq 2) { $offer.IsDownloaded = $true }
            [pscustomobject]@{ ResultCode = $offer.DownloadCode; HResult = $offer.DownloadHResult }
        }
        $download = [pscustomobject]@{ Results = @($results) }
        $download | Add-Member ScriptMethod GetUpdateResult { param($position) $this.Results[$position] }
        return $download
    }
    return $downloader
}
$testId = 'd4335ba6-fd4e-4081-9bb5-379f7fa346bc'
$testChildId = '5de1ae26-a3c1-4100-b126-35fa00000001'
$testOtherId = '5de1ae26-a3c1-4100-b126-35fa00000002'
$workspace = Join-Path (Split-Path -Parent $ScriptPath) 'payloads'
$script:testDownloadJobs = [Collections.Generic.List[int]]::new()
$script:testDownloadPriorities = [Collections.Generic.List[int]]::new()

# Metadata search retains cached, uncached and license-gated offers. It never creates a workspace.
$script:testOffers = @((New-TestUpdate $testChildId), (New-TestUpdate $testOtherId), (New-TestUpdate $testId -license $false))
$script:testOffers[1].IsDownloaded = $false
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True ($result.Updates.Count -eq 3) 'Metadata discovery must retain all optional offers.'
Assert-True ($result.Updates[2].LicenseRequired -and $result.Updates[2].PayloadError -eq '') 'Metadata must report license requirements without attempting acquisition.'
Assert-True ($script:testDownloadJobs.Count -eq 0) 'Metadata discovery must never start a download.'
Assert-True (-not (Test-Path -LiteralPath $workspace)) 'Metadata discovery must never export cached payloads.'

# Explicit acquisition checks the exact revision and exports separate bundle members.
$requestedUpdate = $testId
$requestedRevision = 6
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True ($result.Updates.Count -eq 0 -and $script:testDownloadJobs.Count -eq 0) 'A different revision must not be downloaded.'
$requestedRevision = 7
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True ($result.Updates[0].PayloadError -like '*license*') 'An unaccepted license must block explicit acquisition.'
Assert-True ($script:testDownloadJobs.Count -eq 0) 'An unaccepted license must prevent download.'

$script:testOffers[2] = New-TestUpdate $testId @(
    (New-TestUpdate $testChildId @((New-TestUpdate $testOtherId))),
    (New-TestUpdate $testOtherId))
$script:testOffers[2].IsDownloaded = $false
$script:testOffers[2].DownloadCode = 4
$script:testOffers[2].DownloadHResult = 0x80240022
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True ($result.Updates[0].PayloadError -like '*80240022*') 'A failed download must preserve its HRESULT.'
Assert-True (-not (Test-Path -LiteralPath $workspace)) 'A failed download must not export payloads.'
$script:testDownloadJobs.Clear()
$script:testDownloadPriorities.Clear()
$script:testOffers[2].DownloadCode = 2
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True (($script:testDownloadJobs -join ',') -eq '1') 'Only the requested offer belongs in the download job.'
Assert-True (($script:testDownloadPriorities -join ',') -eq '2') 'Explicit acquisition should retain the downloader default priority.'
Assert-True ($result.Updates.Count -eq 1 -and $result.Updates[0].Id -eq $testId -and $result.Updates[0].PayloadError -eq '') 'The requested offer must be returned.'
Assert-True ([IO.File]::ReadAllText((Join-Path $workspace "$testId\0\0\driver.inf")) -eq $testOtherId) 'Nested payload missing.'
Assert-True ([IO.File]::ReadAllText((Join-Path $workspace "$testId\1\driver.inf")) -eq $testOtherId) 'Sibling payload missing.'
$requestedUpdate = $null

$script:testOffers = @()
$result = (. $ScriptPath) | ConvertFrom-Json
Assert-True ($result.Updates.Count -eq 0) 'A successful empty search must return an empty collection.'
$script:testSearchFailure = $true
$testFailed = $false
try { . $ScriptPath | Out-Null } catch { $testFailed = $_.Exception.Message -like '*did not complete*' }
Assert-True $testFailed 'Failed searches must not return a successful empty result.'
Write-Output 'Driver update script scenarios passed.'
