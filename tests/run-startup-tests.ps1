# Verifies shell readiness, deferred inventory/backup, first-frame rendering and section navigation with fake OS boundaries.
[CmdletBinding()]
param([string]$MSBuildPath, [string]$BuildRoot, [switch]$All)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$startupRoot = Split-Path -Parent $PSScriptRoot
if (-not $BuildRoot) { $BuildRoot = Join-Path $startupRoot 'build/startup-validation' }
$startupExecutable = & (Join-Path $PSScriptRoot 'Build-NativeTestHost.ps1') `
    -ProjectName DeskMole.Startup.Tests -BuildRoot $BuildRoot -MSBuildPath $MSBuildPath -DisableSharedCompilation
[string[]]$arguments = if ($All) { (Join-Path $BuildRoot 'winui-result.txt'), '--all' }
                     else { Join-Path $BuildRoot 'startup-result.txt' }
& $startupExecutable @arguments
if ($LASTEXITCODE -ne 0) { throw "Startup checks failed: $LASTEXITCODE" }
