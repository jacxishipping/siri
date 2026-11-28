param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $root ('.artifacts\failure-modes\' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$executable = Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the application first.' }
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class JXFailureProbe {
    [DllImport("user32.dll",SetLastError=true)] public static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window,int id);
}
"@
function New-Case([string]$Name,[string]$Settings) {
    $directory = Join-Path $testRoot $Name
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $directory 'settings.json'),$Settings)
    return $directory
}
function Invoke-Probe([string]$Directory) {
    $report = Join-Path $Directory 'smoke.json'
    $process = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$Directory+'"'),'--smoke-test',('"'+$report+'"')) -PassThru -WindowStyle Hidden
    try {
        if(-not $process.WaitForExit(30000)){throw 'Failure-mode smoke timed out.'}
        if(-not(Test-Path -LiteralPath $report)){throw 'Native process did not write a result.'}
        return [pscustomobject]@{Report=(Get-Content -LiteralPath $report -Raw | ConvertFrom-Json);ExitCode=$process.ExitCode}
    } finally {if(-not $process.HasExited){Stop-Process -Id $process.Id}; $process.Dispose()}
}
$corrupt = New-Case 'corrupt-settings' 'invalid-json-preserve-this'
$recovery = Invoke-Probe $corrupt
if(-not $recovery.Report.Success -or $recovery.ExitCode -ne 0){throw 'Corrupt-setting recovery failed.'}
$backups = @(Get-ChildItem -LiteralPath $corrupt -Filter '*.corrupt')
if($backups.Count -ne 1 -or [IO.File]::ReadAllText($backups[0].FullName) -ne 'invalid-json-preserve-this'){throw 'Invalid preferences were not preserved.'}
$disabled = New-Case 'disabled-integrations' '{"TrayEnabled":false,"ShortcutEnabled":false}'
$without = Invoke-Probe $disabled
if(-not $without.Report.Success -or $without.Report.TrayIconAdded -or $without.Report.ShortcutRegistered){throw 'Disabled integrations were not respected.'}
$collision = New-Case 'shortcut-collision' '{"ShortcutEnabled":true}'
$reserved = [JXFailureProbe]::RegisterHotKey([IntPtr]::Zero,0x1357,0x4003,0x4A)
if(-not $reserved){throw 'Cannot reserve the test shortcut. Close other Ctrl+Alt+J owners and retry.'}
try {
    $conflict = Invoke-Probe $collision
    if($conflict.Report.Success -or $conflict.Report.ShortcutRegistered -or $conflict.ExitCode -eq 0){throw 'Shortcut collision was falsely reported as success.'}
} finally {[JXFailureProbe]::UnregisterHotKey([IntPtr]::Zero,0x1357) | Out-Null}
for($iteration=0;$iteration -lt 3;$iteration++){
    $directory = New-Case "early-close-$iteration" '{}'
    $process = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$directory+'"')) -PassThru -WindowStyle Hidden
    try {
        $timer=[Diagnostics.Stopwatch]::StartNew()
        do {$process.Refresh(); if($process.MainWindowHandle -ne 0){break}; Start-Sleep -Milliseconds 20} while($timer.ElapsedMilliseconds -lt 10000)
        if($process.MainWindowHandle -eq 0){throw 'Early-close window did not appear.'}
        $process.CloseMainWindow() | Out-Null
        if(-not $process.WaitForExit(10000) -or $process.ExitCode -ne 0){throw 'Shutdown during initialization failed.'}
    } finally {if(-not $process.HasExited){Stop-Process -Id $process.Id}; $process.Dispose()}
}
[pscustomobject]@{Success=$true;Checks=@('Corrupt settings preserved and recovered','Disabled native integrations respected','Real hotkey collision reports failure','Shutdown during initialization (three launches)');Host=$recovery.Report.Host;Directory=$testRoot} | ConvertTo-Json -Depth 4 | Tee-Object -FilePath (Join-Path $testRoot 'failure-modes.json')