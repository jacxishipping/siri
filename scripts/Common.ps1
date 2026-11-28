$ErrorActionPreference = 'Stop'
$RepositoryRoot = Split-Path $PSScriptRoot -Parent
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$privateDotnet = Join-Path $RepositoryRoot '.tools\dotnet\dotnet.exe'
if (Test-Path -LiteralPath $privateDotnet) {
    $Dotnet = $privateDotnet
    $env:DOTNET_ROOT = Split-Path $privateDotnet -Parent
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
} else {
    $Dotnet = (Get-Command dotnet -ErrorAction Stop).Source
}
function Invoke-Dotnet {
    & $Dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE" }
}