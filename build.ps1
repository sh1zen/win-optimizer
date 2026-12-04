#requires -Version 5.1

<#
.SYNOPSIS
Builds win-optimizer with Visual Studio MSBuild and restores NuGet packages.
.DESCRIPTION
Requires the .NET 11 SDK, the Windows SDK, and Visual
Studio 2026 / MSBuild 18 or later with the .NET desktop and C++ desktop
workloads (or Build Tools).
The default build writes the executable to build/win-optimizer.exe and the log
to build/logs/build.log. Use -Platform x86 to write the output under build/x86.
Version.props supplies the YY.MM.DD build-date version. Use -Version to select
an explicit date for a release.
Only one build can use an output directory at a time.
.EXAMPLE
.\build.ps1
.EXAMPLE
.\build.ps1 -Configuration Debug -Clean
.EXAMPLE
.\build.ps1 -NoRestore
.EXAMPLE
.\build.ps1 -MSBuildPath 'C:\tools\MSBuild.exe'
.EXAMPLE
.\build.ps1 -BuildRoot .\build\isolated
.EXAMPLE
.\build.ps1 -Platform x86
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Clean,
    [switch]$NoRestore,
    [string]$MSBuildPath,
    [string]$BuildRoot,
    [ValidatePattern('^[0-9]{2}\.[0-9]{2}\.[0-9]{2}$')]
    [string]$Version,
    [ValidateSet('x64', 'x86')]
    [string]$Platform = 'x64'
)

$ErrorActionPreference = 'Stop'
# Check native exit codes explicitly, including in PowerShell 7 hosts.
$PSNativeCommandUseErrorActionPreference = $false

$projectPath = Join-Path $PSScriptRoot 'src\WinOptimizer.UI\WinOptimizer.UI.csproj'
if (-not $BuildRoot) {
    $outputDirectory = if ($Platform -eq 'x86') { 'build/x86' } else { 'build' }
    $BuildRoot = Join-Path $PSScriptRoot $outputDirectory
}
# A trailing forward slash also survives PowerShell 5.1's native argument quoting.
$BuildRoot = [System.IO.Path]::GetFullPath($BuildRoot).TrimEnd('\', '/') + '/'
$exePath = Join-Path $BuildRoot 'win-optimizer.exe'
$buildLog = Join-Path $BuildRoot 'logs\build.log'

if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "UI project not found: $projectPath"
}

$null = [IO.Directory]::CreateDirectory($BuildRoot)
$lockPath = Join-Path $BuildRoot '.win-optimizer-build.lock'
$buildLock = $null
try {
    try {
        # Windows deletes the lock when the handle closes, including on process termination.
        $buildLock = [IO.FileStream]::new($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    }
    catch [IO.IOException] {
        if ($_.Exception.HResult -eq 0x80070020) { # ERROR_SHARING_VIOLATION
            throw "Another build is already running in '$BuildRoot'. Retry when it finishes or use a different -BuildRoot."
        }
        throw
    }

    $MSBuildPath = & (Join-Path $PSScriptRoot 'extras\Resolve-MSBuild.ps1') -MSBuildPath $MSBuildPath

    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $buildLog) -Force
    $target = if ($Clean) { 'Rebuild' } else { 'Build' }
    $buildArguments = @(
        $projectPath
        '-maxCpuCount'
        '-graphBuild'
        "-target:$target"
        "-property:Configuration=$Configuration"
        "-property:Platform=$Platform"
        "-property:WinOptimizerBuildRoot=$BuildRoot"
        '-verbosity:minimal'
        '-nologo'
        '-fileLogger'
        "-fileLoggerParameters:LogFile=$buildLog;Verbosity=normal;Encoding=UTF-8"
    )
    if (-not $NoRestore) { $buildArguments += @('-restore', '-property:RestoreUseStaticGraphEvaluation=true') }
    if ($Version) { $buildArguments += "-property:WinOptimizerVersion=$Version" }

    Write-Host "Building win-optimizer ($Configuration/$Platform) using $MSBuildPath" -ForegroundColor Cyan
    # Resolve relative project paths from the repository root.
    $originalPath = $env:PATH
    Push-Location -LiteralPath $PSScriptRoot
    try {
        # MSBuild's SDK resolver needs dotnet even when its directory is absent from PATH.
        if (-not (Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue)) {
            $programFiles64 = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
            $dotnetDirectory = Join-Path $programFiles64 'dotnet'
            if (-not (Test-Path -LiteralPath (Join-Path $dotnetDirectory 'dotnet.exe') -PathType Leaf)) {
                throw 'dotnet.exe not found. Install the x64 .NET 11 SDK or add its directory to PATH.'
            }
            $env:PATH = "$dotnetDirectory;$originalPath"
        }

        & $MSBuildPath @buildArguments
        if ($LASTEXITCODE -ne 0) {
            throw "MSBuild failed with exit code $LASTEXITCODE. Full log: $buildLog"
        }
        if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
            throw "MSBuild completed but the executable was not found: $exePath"
        }
    }
    finally {
        $env:PATH = $originalPath
        Pop-Location
    }

    Write-Host "Build succeeded: $exePath" -ForegroundColor Green
    Write-Host "Build log: $buildLog"
}
finally {
    if ($null -ne $buildLock) { $buildLock.Dispose() }
}
