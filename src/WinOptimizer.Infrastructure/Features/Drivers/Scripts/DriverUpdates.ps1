# Query the public Windows Update service. An explicit acquisition also supplies a private workspace.
$session = New-Object -ComObject Microsoft.Update.Session
$session.ClientApplicationID = 'win-optimizer Driver Scan'
$searcher = $session.CreateUpdateSearcher()
$searcher.ServerSelection = 2 # ssWindowsUpdate; never substitute a configured third-party/WSUS source.
$searcher.Online = $true
# Include optional offers beyond WUA's implicit DeploymentAction='Installation' restriction.
$search = $searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Driver' and DeploymentAction=*")
if ([int]$search.ResultCode -notin @(2, 3)) { throw 'Windows Update did not complete the driver search successfully.' }

# WUA requires CopyFromCache on individual bundled updates, not their parent offer.
function Export-DriverPayload {
    param($update, [string]$destination)
    if (-not $update.EulaAccepted) { throw 'Review this driver license in Windows Update before package verification.' }
    [void][IO.Directory]::CreateDirectory($destination)
    if ($update.BundledUpdates.Count -gt 0) {
        for ($childIndex = 0; $childIndex -lt $update.BundledUpdates.Count; $childIndex++) {
            Export-DriverPayload $update.BundledUpdates.Item($childIndex) (Join-Path $destination ([string]$childIndex))
        }
        return
    }
    $update.CopyFromCache($destination, $false)
}

function Test-DriverLicense($update) {
    if (-not $update.EulaAccepted) { return $false }
    for ($childIndex = 0; $childIndex -lt $update.BundledUpdates.Count; $childIndex++) {
        if (-not (Test-DriverLicense $update.BundledUpdates.Item($childIndex))) { return $false }
    }
    return $true
}

$offers = [Collections.Generic.List[object]]::new()
$selected = $null
for ($index = 0; $index -lt $search.Updates.Count; $index++) {
    $update = $search.Updates.Item($index)
    $id = ([Guid]$update.Identity.UpdateID).ToString('D')
    $revision = [int]$update.Identity.RevisionNumber
    if ($requestedUpdate -and ($id -ne $requestedUpdate -or $revision -ne $requestedRevision)) { continue }
    $offer = @{
        Id = $id
        Revision = $revision
        Title = [string]$update.Title
        Provider = [string]$update.DriverProvider
        Manufacturer = [string]$update.DriverManufacturer
        ClassName = [string]$update.DriverClass
        HardwareId = [string]$update.DriverHardwareID
        Date = $(if ($update.DriverVerDate) { ([DateTime]$update.DriverVerDate).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) } else { '' })
        ReleaseDate = $(if ($update.LastDeploymentChangeTime) { ([DateTime]$update.LastDeploymentChangeTime).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) } else { '' })
        SizeBytes = [long]$update.MaxDownloadSize
        PayloadError = ''
        LicenseRequired = $false
    }
    try { $offer.LicenseRequired = -not (Test-DriverLicense $update) }
    catch { $offer.PayloadError = $_.Exception.Message }
    $offers.Add($offer)
    if ($requestedUpdate) { $selected = $update }
}

if ($requestedUpdate -and $offers.Count -eq 1 -and $offers[0].PayloadError -eq '') {
    $offer = $offers[0]
    try {
        if ($offer.LicenseRequired) {
            throw 'Review this driver license in Windows Update before downloading the package.'
        }
        if ($offer.SizeBytes -gt 2147483648) {
            throw 'This Windows Update package exceeds the 2 GiB acquisition limit.'
        }
        if (-not $selected.IsDownloaded) {
            $collection = New-Object -ComObject Microsoft.Update.UpdateColl
            $position = $collection.Add($selected)
            $downloader = $session.CreateUpdateDownloader()
            $downloader.Updates = $collection
            $result = $downloader.Download().GetUpdateResult($position)
            if ([int]$result.ResultCode -ne 2) {
                throw ('Driver package download failed: 0x{0:X8}' -f $result.HResult)
            }
        }
        Export-DriverPayload $selected (Join-Path $workspace $offer.Id)
    }
    catch { $offer.PayloadError = $_.Exception.Message }
}

@{ Updates = @($offers.ToArray()); Partial = ([int]$search.ResultCode -eq 3) } | ConvertTo-Json -Depth 5 -Compress
