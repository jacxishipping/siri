param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug', [switch]$LockedMode)
. "$PSScriptRoot\Common.ps1"
Push-Location $RepositoryRoot
try {
    $restoreArguments = @('restore','JXAssistant.slnx','--property:Platform=x64',('--property:Configuration='+$Configuration))
    if ($LockedMode) { $restoreArguments += '--locked-mode' }
    Invoke-Dotnet @restoreArguments
    Invoke-Dotnet build 'JXAssistant.slnx' -c $Configuration '--property:Platform=x64' --no-restore --nologo
} finally { Pop-Location }