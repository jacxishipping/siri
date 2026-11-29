param([string]$OutputPath)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if([string]::IsNullOrWhiteSpace($OutputPath)){$OutputPath=Join-Path $root ('.artifacts\acceptance\'+[guid]::NewGuid().ToString('N')+'\host.json')}
if(-not [IO.Path]::IsPathRooted($OutputPath)){throw 'The report path must be absolute.'}
$os=Get-CimInstance Win32_OperatingSystem
$computer=Get-CimInstance Win32_ComputerSystem
$eligible=$os.ProductType -eq 1 -and [int]$os.BuildNumber -ge 22000 -and $os.Caption -match 'Windows 11'
Add-Type -AssemblyName System.Windows.Forms
$monitors=@([Windows.Forms.Screen]::AllScreens | ForEach-Object {
    [pscustomobject]@{Device=$_.DeviceName;Primary=$_.Primary;Width=$_.Bounds.Width;Height=$_.Bounds.Height;BitsPerPixel=$_.BitsPerPixel}
})
$audio=@(Get-CimInstance Win32_SoundDevice | Select-Object Name,Status)
$manual=@(
    'Clean-machine standard-user launch with no development tools',
    'Physical microphone privacy consent: allow, deny, revoke and retry',
    'Physical microphone/speaker selection, disconnect and recovery',
    'Notification Open/Exit, overflow placement and Explorer restart',
    'Keyboard-only navigation, focus order and Ctrl+Enter/Stop',
    'Narrator labels, state announcements and confirmation dialogs',
    'Light, dark, high contrast and live theme changes',
    '100/150/200 percent scaling and cross-monitor moves',
    'Resize/minimize/restore and multiple-instance behavior',
    'Startup, idle CPU/memory and measured acoustic latency',
    'Authorized real-provider conversation with protected credentials',
    'Signed clean install, update, rollback and uninstall'
) | ForEach-Object {[pscustomobject]@{Check=$_;Outcome='NotRun';Evidence=''}}
$report=[pscustomobject]@{
    RecordedUtc=[DateTime]::UtcNow.ToString('o');Host=$os.Caption;Version=$os.Version;Build=[int]$os.BuildNumber;
    ProductType=[int]$os.ProductType;Architecture=$os.OSArchitecture;MachineModel=$computer.Model;
    HostEligibleForWindows11Acceptance=$eligible;OverallAcceptance=$false;
    Reason=if($eligible){'Host is eligible, but hardware/manual/provider/release checks remain unverified.'}else{'This is not a Windows 11 workstation. Server results cannot certify Windows 11.'};
    InteractiveSession=([Environment]::UserInteractive -and (Get-Process -Id $PID).SessionId -gt 0);
    Displays=$monitors;AudioInventory=$audio;ManualChecks=$manual;
    Limitations='Inventory is not permission/capture/device-recovery validation. No recording, key access, network request, or machine configuration change is performed.'
}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($OutputPath)) | Out-Null
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
Write-Output ('REPORT='+$OutputPath)
Write-Output ('WINDOWS11_HOST_ELIGIBLE='+$eligible)
Write-Output 'OVERALL_ACCEPTANCE=False'
if(-not $eligible){exit 2}
