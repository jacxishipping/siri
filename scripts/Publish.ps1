param([ValidateSet('Debug','Release')][string]$Configuration='Release',[string]$OutputDirectory)
. "$PSScriptRoot\Common.ps1"
if(-not $OutputDirectory){$OutputDirectory=Join-Path $RepositoryRoot ('.artifacts\publish\'+[guid]::NewGuid().ToString('N')+'\app')}
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $output){if(-not (Test-Path -LiteralPath $output -PathType Container) -or (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1)){throw 'Publish only into a new or empty directory; previous artifacts are not merged or deleted.'}}
Push-Location $RepositoryRoot
try {
 $project='src\JXAssistant.App\JXAssistant.App.csproj'
 Invoke-Dotnet restore $project '--property:Platform=x64' ('--property:Configuration='+$Configuration) --locked-mode --nologo
 Invoke-Dotnet publish $project -c $Configuration '--property:Platform=x64' --no-restore --nologo -o $output
 Copy-Item -LiteralPath (Join-Path $RepositoryRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $output 'THIRD_PARTY_NOTICES.md')
 $required=@('THIRD_PARTY_NOTICES.md','JXAssistant.App.exe','JXAssistant.App.dll','JXAssistant.Core.dll','JXAssistant.Infrastructure.dll','JXAssistant.Windows.dll','sherpa-onnx.dll','sherpa-onnx-c-api.dll','onnxruntime.dll','JXAssistant.App.pri','MainWindow.xbf','Views\RoutineView.xbf','Views\VoiceControls.xbf','Views\ConversationView.xbf','Views\CommandsView.xbf','Views\PersonalView.xbf','Views\SignInStartupView.xbf','AutomationHost\JXAssistant.AutomationHost.exe')
 $manifest=foreach($relative in $required){
  $file=Join-Path $output $relative
  if(-not (Test-Path -LiteralPath $file -PathType Leaf)){throw ('Required native publish file is missing: '+$relative)}
  [pscustomobject]@{Path=$relative;Bytes=(Get-Item -LiteralPath $file).Length;Sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash}
 }
 $build=Join-Path $RepositoryRoot "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64"
 foreach($relative in @('JXAssistant.App.dll','JXAssistant.Core.dll','JXAssistant.Infrastructure.dll','JXAssistant.Windows.dll','sherpa-onnx.dll','sherpa-onnx-c-api.dll','onnxruntime.dll','JXAssistant.App.pri','Views\RoutineView.xbf','Views\VoiceControls.xbf','Views\ConversationView.xbf','Views\CommandsView.xbf','Views\PersonalView.xbf','Views\SignInStartupView.xbf')){
  if((Get-FileHash -LiteralPath (Join-Path $output $relative) -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath (Join-Path $build $relative) -Algorithm SHA256).Hash){throw ('Published assembly/resource does not match the just-built native application: '+$relative)}
 }
 [pscustomobject]@{BuiltUtc=[DateTime]::UtcNow.ToString('o');Configuration=$Configuration;Architecture='x64';ReleaseAcceptance='Not established. Artifact presence and matching hashes are not signing, installation or runtime acceptance.';Files=@($manifest)} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'publish-manifest.json') -Encoding UTF8
 Write-Host ('Published coherent native artifact: '+$output)
} finally {Pop-Location}
