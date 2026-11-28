param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
. "$PSScriptRoot\Common.ps1"
$executable = Join-Path $RepositoryRoot "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if (-not (Test-Path -LiteralPath $executable)) { & "$PSScriptRoot\Build.ps1" -Configuration $Configuration }
& $executable