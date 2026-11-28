param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $root ('.artifacts\windows\' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $testRoot 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$executable = Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the application first.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class JXNativeTest {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit, Size=32)] public struct InputData { [FieldOffset(0)] public Keyboard Keyboard; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public InputData Data; }
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    public static uint LastInputCount;
    public static int LastInputError;
    public static bool ActivateShortcut() {
        ushort[] keys = {0x11,0x12,0x4A,0x4A,0x12,0x11};
        Input[] inputs = new Input[6];
        for (int index=0; index<inputs.Length; index++) {
            inputs[index].Type=1;
            inputs[index].Data.Keyboard.Key=keys[index];
            inputs[index].Data.Keyboard.Flags=index>=3 ? 2u : 0u;
        }
        LastInputCount=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf(typeof(Input)));
        LastInputError=Marshal.GetLastWin32Error();
        return LastInputCount==inputs.Length;
    }
}
"@
[JXNativeTest]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
function Wait-Until([scriptblock]$Condition,[string]$Failure,[int]$Timeout=10000) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do { if (& $Condition) { return }; Start-Sleep -Milliseconds 100 } while ($timer.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}
function Find-Id([string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $element = $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    if ($null -eq $element) { throw "UI element missing: $Id" }
    return $element
}
function Find-Name([string]$Name) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name)
    $element = $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    if ($null -eq $element) { throw "UI element missing: $Name" }
    return $element
}
function Invoke-Element($Element) { ([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }
function Set-Toggle([string]$Id,[bool]$Enabled) {
    $pattern = [Windows.Automation.TogglePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $expected = if ($Enabled) { [Windows.Automation.ToggleState]::On } else { [Windows.Automation.ToggleState]::Off }
    if ($pattern.Current.ToggleState -ne $expected) { $pattern.Toggle() }
}
function Read-Preferences {
    if (-not (Test-Path -LiteralPath $settingsPath)) { return $null }
    try {
        $stream = [IO.FileStream]::new($settingsPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        $reader = [IO.StreamReader]::new($stream)
        try { return ($reader.ReadToEnd() | ConvertFrom-Json) }
        finally { $reader.Dispose() }
    } catch [IO.IOException] { return $null }
}
function Save-Window([string]$Name) {
    $rectangle = New-Object JXNativeTest+Rect
    if (-not [JXNativeTest]::GetWindowRect($script:windowHandle,[ref]$rectangle)) { throw 'Window bounds unavailable.' }
    $bitmap = New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $context = $graphics.GetHdc()
    try { if (-not [JXNativeTest]::PrintWindow($script:windowHandle,$context,2)) { throw 'Own-window capture failed.' } }
    finally { $graphics.ReleaseHdc($context); $graphics.Dispose() }
    $path = Join-Path $testRoot ($Name+'.png')
    $bitmap.Save($path,[Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Output "Screenshot: $path"
}
$process = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
try {
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne 0 } 'Main WinUI window did not appear.'
    $script:windowHandle = $process.MainWindowHandle
    $script:ui = [Windows.Automation.AutomationElement]::FromHandle($script:windowHandle)
    Wait-Until { $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Native foundation ready'); $null -ne $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition) } 'Foundation did not initialize.' 20000
    Start-Sleep -Milliseconds 400
    Save-Window 'assistant'
    Invoke-Element (Find-Name 'Open settings')
    $theme = Find-Id 'ThemeSelector'
    ([Windows.Automation.ExpandCollapsePattern]$theme.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    $dark = Find-Name 'Dark'
    ([Windows.Automation.SelectionItemPattern]$dark.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Set-Toggle 'TrayToggle' $true
    Set-Toggle 'CloseToTrayToggle' $true
    Set-Toggle 'ShortcutToggle' $true
    Set-Toggle 'HistoryToggle' $true
    Invoke-Element (Find-Id 'SavePreferences')
    $settingsPath = Join-Path $data 'settings.json'
    Wait-Until { $saved=Read-Preferences; if($null -eq $saved){return $false}; $saved.Theme -eq 'Dark' -and $saved.ShortcutEnabled -and $saved.CloseToTray -and $saved.DiagnosticHistoryEnabled } 'UI settings did not persist.'
    Start-Sleep -Milliseconds 600
    $integration = (Find-Id 'IntegrationStatus').Current.Name
    if ($integration -notlike '*Tray: registered*' -or $integration -notlike '*Ctrl+Alt+J: registered*') { throw "Native registration failed: $integration" }
    Save-Window 'settings-dark'
    $second = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
    try { if(-not $second.WaitForExit(10000) -or $second.ExitCode -ne 0){throw 'Second instance did not activate and exit.'} } finally { if(-not $second.HasExited){Stop-Process -Id $second.Id}; $second.Dispose() }
    $process.CloseMainWindow() | Out-Null
    Wait-Until { -not [JXNativeTest]::IsWindowVisible($script:windowHandle) } 'Close-to-tray did not hide the window.'
    if ($process.HasExited) { throw 'Close-to-tray exited the process.' }
    if (-not [JXNativeTest]::ActivateShortcut()) { throw "Test input was not accepted by Windows. Inserted=$([JXNativeTest]::LastInputCount); Win32Error=$([JXNativeTest]::LastInputError)" }
    Wait-Until { [JXNativeTest]::IsWindowVisible($script:windowHandle) } 'Registered global shortcut did not restore the app.'
    Set-Toggle 'CloseToTrayToggle' $false
    Invoke-Element (Find-Id 'SavePreferences')
    Wait-Until { $saved=Read-Preferences; $null -ne $saved -and -not $saved.CloseToTray } 'Close behavior did not save.'
    Start-Sleep -Milliseconds 300
    $process.CloseMainWindow() | Out-Null
    if(-not $process.WaitForExit(10000) -or $process.ExitCode -ne 0){throw 'Application did not exit gracefully.'}
    $report = Join-Path $testRoot 'restart.json'
    $restart = Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"'),'--smoke-test',('"'+$report+'"')) -PassThru -WindowStyle Hidden
    try {
        if(-not $restart.WaitForExit(30000) -or $restart.ExitCode -ne 0){throw 'Restart failed.'}
        $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if(-not $result.Success -or $result.Theme -ne 'Dark' -or -not $result.ShortcutRegistered -or -not $result.TrayIconAdded -or $result.Database.EventCount -lt 4){throw 'Restart preferences/native/database verification failed.'}
        [pscustomobject]@{Success=$true; Checks=@('Native WinUI launch','UIA preferences save','Dark theme persistence','Tray registration','Hotkey registration','Single instance activation','Close-to-tray','Real global hotkey restoration','Graceful exit','SQLite history across restart'); Host=$result.Host; Report=$report} | ConvertTo-Json -Depth 4 | Tee-Object -FilePath (Join-Path $testRoot 'windows-tests.json')
    } finally {if(-not $restart.HasExited){Stop-Process -Id $restart.Id}; $restart.Dispose()}
} finally {
    if(-not $process.HasExited){Stop-Process -Id $process.Id}
    $process.Dispose()
}