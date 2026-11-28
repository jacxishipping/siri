$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot -Parent
$version = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
$install = Join-Path $root '.tools\dotnet'
$executable = Join-Path $install 'dotnet.exe'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
if (Test-Path -LiteralPath $executable) {
    $installed = & $executable --version
    if ($LASTEXITCODE -eq 0 -and $installed -eq $version) { Write-Output "Private SDK $version already available."; return }
    throw 'A different or incomplete private SDK exists. Inspect .tools/dotnet before replacing it.'
}
$channel = ($version -split '\.')[0] + '.0'
$metadata = Invoke-RestMethod "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json"
$sdk = $metadata.releases | ForEach-Object { $_.sdks } | Where-Object { $_.version -eq $version } | Select-Object -First 1
if ($null -eq $sdk) { throw 'Pinned stable SDK not found in Microsoft release metadata.' }
$archiveInfo = $sdk.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'dotnet-sdk-win-x64.zip' } | Select-Object -First 1
if ($null -eq $archiveInfo) { throw 'Windows x64 SDK archive not found.' }
$uri = [uri]$archiveInfo.url
if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'builds.dotnet.microsoft.com') { throw 'Unexpected SDK download host.' }
New-Item -ItemType Directory -Path $install -Force | Out-Null
$archive = Join-Path $root '.tools\dotnet-sdk.zip'
Invoke-WebRequest $uri.AbsoluteUri -UseBasicParsing -OutFile $archive
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $archiveInfo.hash) { throw 'SDK SHA512 verification failed. Archive was not executed.' }
Expand-Archive -LiteralPath $archive -DestinationPath $install
& $executable --info
if ($LASTEXITCODE -ne 0) { throw 'Extracted SDK failed to run.' }
Remove-Item -LiteralPath $archive
Write-Output 'SDK installed in the repository only. No machine PATH or workloads were changed.'