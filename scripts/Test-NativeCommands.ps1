param([ValidateSet('Debug','Release')][string]$Configuration='Release', [ValidateSet('All','Clipboard','ClipboardBoundaries','Application')][string]$Mode='All')
. "$PSScriptRoot\Common.ps1"
$project=Join-Path $RepositoryRoot 'tests\JXAssistant.NativeCommandProbe\JXAssistant.NativeCommandProbe.csproj'
Invoke-Dotnet restore $project --locked-mode
Invoke-Dotnet build $project -c $Configuration --no-restore --nologo
$probe=Join-Path $RepositoryRoot "tests\JXAssistant.NativeCommandProbe\bin\$Configuration\net11.0-windows10.0.26100.0\JXAssistant.NativeCommandProbe.exe"
$evidence=Join-Path $RepositoryRoot ('.artifacts\commands\native-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXNativeCommandObjects { [DllImport("shell32.dll", CharSet=CharSet.Unicode)] public static extern void SHChangeNotify(uint change, uint flags, string first, IntPtr second); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr OpenWindowStationW(string name, bool inherit, uint access); [DllImport("user32.dll")] public static extern bool CloseWindowStation(IntPtr station); }'
function Run-Probe([string]$Action,[string]$Report) {
    $process=Start-Process -FilePath $probe -ArgumentList @($Action,('"'+$Report+'"')) -PassThru -WindowStyle Hidden
    try {
        if(-not $process.WaitForExit(90000)){$process.Kill();$process.WaitForExit();throw 'Disposable native probe timed out; no real-resource fallback.'}
        if(-not (Test-Path -LiteralPath $Report)){throw 'Disposable probe did not write evidence.'}
        $result=Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
        if($process.ExitCode -ne 0 -or -not $result.Success){throw ('Native probe failed: '+$result.Stage)}
        return $result
    } finally { $process.Dispose() }
}
if($Mode -in @('All','Clipboard','ClipboardBoundaries')) {
    $report=Join-Path $evidence 'isolated-clipboard.json'
    $argument=if($Mode -eq 'ClipboardBoundaries'){'--clipboard-boundaries'}else{'--clipboard'}
    $result=Run-Probe $argument $report
    if($result.StationName -notmatch '^JXPrivateClipboardProbe_[a-f0-9]{32}$'){throw 'Unexpected isolation object identity.'}
    $station=[JXNativeCommandObjects]::OpenWindowStationW($result.StationName,$false,1)
    $errorCode=[Runtime.InteropServices.Marshal]::GetLastWin32Error()
    if($station -ne [IntPtr]::Zero){[JXNativeCommandObjects]::CloseWindowStation($station) | Out-Null;throw 'Private station survived disposable probe exit.'}
    if($errorCode -ne 2){throw 'Private station release could not be established.'}
    $result | Add-Member -NotePropertyName PrivateStationReleased -NotePropertyValue $true
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $report -Encoding UTF8
    Write-Host "Isolated clipboard checks passed: $($result.Checks). The interactive clipboard was not accessed."
}
if($Mode -in @('All','Application')) {
    $programs=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    if(-not (Test-Path -LiteralPath $programs -PathType Container)){throw 'Current-user Start Menu directory is unavailable.'}
    $shortcut=Join-Path $programs ('JX test-owned native fixture '+[guid]::NewGuid().ToString('N')+'.lnk')
    if(Test-Path -LiteralPath $shortcut){throw 'Test shortcut already exists; refusing overwrite.'}
    if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($shortcut)) -ne [IO.Path]::GetFullPath($programs)){throw 'Shortcut escaped the current-user Start Menu directory.'}
    $shell=$null; $link=$null
    try {
        $shell=New-Object -ComObject WScript.Shell
        $link=$shell.CreateShortcut($shortcut)
        $link.TargetPath=$probe
        $link.WorkingDirectory=Split-Path $probe -Parent
        $link.Description='Disposable JX integration fixture; no user application or external service.'
        $link.Save()
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) | Out-Null; $link=$null
        [JXNativeCommandObjects]::SHChangeNotify(2,5,$shortcut,[IntPtr]::Zero)
        $result=Run-Probe '--application' (Join-Path $evidence 'application.json')
        Write-Host "Test-owned application launch verified. Read-only inventory: $($result.DiscoveredApplications) applications, $($result.ReadOnlyAudioOutputs) outputs. No audible volume change."
    } finally {
        if($null -ne $link){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) | Out-Null}
        if($null -ne $shell){[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null}
        if(Test-Path -LiteralPath $shortcut){Remove-Item -LiteralPath $shortcut;[JXNativeCommandObjects]::SHChangeNotify(4,5,$shortcut,[IntPtr]::Zero)}
        if(Test-Path -LiteralPath $shortcut){throw 'Owned test shortcut cleanup failed.'}
    }
}
Write-Host "Native command evidence: $evidence"
