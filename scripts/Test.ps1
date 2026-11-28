param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
. "$PSScriptRoot\Common.ps1"
Push-Location $RepositoryRoot
try {
    Invoke-Dotnet test tests/JXAssistant.Tests/JXAssistant.Tests.csproj -c $Configuration --nologo --logger 'trx;LogFileName=foundation.trx' --results-directory .artifacts/tests
} finally { Pop-Location }