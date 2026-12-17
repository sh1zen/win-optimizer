param([ValidateRange(1,100)][int]$Cycles = 4)
$ErrorActionPreference='Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this test from an elevated Windows PowerShell window so UI Automation can access the application.'
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=Split-Path $PSScriptRoot
$log=Join-Path $root 'build/logs/task-usage-smoke.txt'
function Write-CheckPoint($value) { Add-Content -LiteralPath $log -Value ("{0:HH:mm:ss.fff} {1}" -f (Get-Date),$value) }
function Find-AppControl([string[]]$names) {
    for ($i=0;$i -lt 60;$i++) {
        $app.Refresh()
        if ($app.HasExited) {throw "exit $($app.ExitCode)"}
        if ($app.MainWindowHandle -ne 0) {
            $window=[Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            foreach($label in $names) {
                $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$label)
                $item=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
                if($item -and $item.Current.IsEnabled){return $item}
            }
        }
        Start-Sleep -Milliseconds 180
    }
    throw "Timeout $names"
}
try {
    if (Get-Process -Name win-optimizer -ErrorAction SilentlyContinue) {throw 'Already running'}
    $app=Start-Process -FilePath "$root/build/win-optimizer.exe" -WorkingDirectory "$root/build" -PassThru
    Write-CheckPoint "started $($app.Id)"
    $task=Find-AppControl @('Task Manager')
    Write-CheckPoint 'opening task manager'
    $task.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    for ($cycle=0;$cycle -lt $Cycles;$cycle++){
        $file=Find-AppControl @('File usage','File in uso')
        Start-Sleep -Milliseconds 1300
        Write-CheckPoint 'opening file usage'
        $file.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $button=Find-AppControl @('Select file','Scegli file')
        Start-Sleep -Milliseconds 1300
        Write-CheckPoint 'returning to overview'
        $overview=Find-AppControl @('Overview','Riepilogo')
        $overview.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $app.Refresh()
        Write-CheckPoint "cycle $($cycle+1) private=$($app.PrivateMemorySize64) handles=$($app.HandleCount) cpu=$($app.TotalProcessorTime.TotalSeconds)"
    }
    Start-Sleep -Seconds 2
    if($app.HasExited){throw "exit $($app.ExitCode)"}
    Write-CheckPoint 'passed'
} catch {Write-CheckPoint $_.Exception.Message;exit 1}
finally {if($app -and !$app.HasExited){$app.CloseMainWindow() | Out-Null; $app.WaitForExit(6000) | Out-Null}}
