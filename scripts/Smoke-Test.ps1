param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug',[string]$ApplicationDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $root ('.artifacts\smoke\' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $testRoot 'data'
$report = Join-Path $testRoot 'report.json'
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$executable = Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if ($ApplicationDirectory) { $executable = Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe' }
$applicationRoot = Split-Path $executable -Parent
foreach ($relative in @('sherpa-onnx.dll','sherpa-onnx-c-api.dll','onnxruntime.dll','JXAssistant.App.pri','MainWindow.xbf','Views\UiAutomationView.xbf','AutomationHost\JXAssistant.AutomationHost.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $applicationRoot $relative))) { throw ('Required native resource/helper is missing; build or republish the whole application: ' + $relative) }
}
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the application first.' }
$process = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"'),'--smoke-test',('"'+$report+'"')) -PassThru -WindowStyle Hidden
try {
    if (-not $process.WaitForExit(30000)) { throw 'Native smoke launch timed out.' }
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report)) { throw 'Native process did not report a successful exit.' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if (-not $result.Success -or $result.WindowHandle -eq 0 -or $result.Database.SchemaVersion -ne 1) { throw 'Native window/database verification failed.' }
    Get-Content -LiteralPath $report -Raw
    Write-Output "Report: $report"
} finally {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id }
    $process.Dispose()
}