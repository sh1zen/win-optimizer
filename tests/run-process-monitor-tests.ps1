# Exercises live read-only sampling followed by simulated file and process actions.
[CmdletBinding()]
param([string]$MSBuildPath, [string]$BuildRoot, [ValidateRange(1,100)][int]$Cycles = 6)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$statusRoot = Split-Path -Parent $PSScriptRoot
if (-not $BuildRoot) { $BuildRoot = Join-Path $statusRoot 'build/process-monitor-tests' }
$statusExecutable = & (Join-Path $PSScriptRoot 'Build-NativeTestHost.ps1') `
    -ProjectName WinOptimizer.ProcessMonitor.Tests -BuildRoot $BuildRoot -MSBuildPath $MSBuildPath
& $statusExecutable `
    (Join-Path $statusRoot 'build/test-results/process-monitor') $Cycles
if ($LASTEXITCODE -ne 0) { throw "Process monitor checks failed: $LASTEXITCODE" }
