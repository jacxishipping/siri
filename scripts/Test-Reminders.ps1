param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('Dark','Light')][string]$Theme = 'Dark',
    [switch]$VisualOnly,
    [switch]$ConsentOnly,
    [switch]$NotificationsOnly,
    [switch]$Worker,
    [string]$EvidenceDirectory,
    [string]$ApplicationDirectory,
    [string]$ResumeEvidence,
    [switch]$ResumeAfterDue
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$scopeCount=0; foreach($flag in @($VisualOnly,$ConsentOnly,$NotificationsOnly)){if($flag){$scopeCount++}}
if($scopeCount -gt 1 -or ($ResumeEvidence -and $scopeCount -gt 0)){throw 'Choose one QA scope; scoped visual/notification probes cannot be combined with continuation.'}
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $root '.artifacts\reminders-ui')) + [IO.Path]::DirectorySeparatorChar
$testRoot = if ($Worker) { [IO.Path]::GetFullPath($EvidenceDirectory) } else { Join-Path $artifactRoot ([guid]::NewGuid().ToString('N')) }
if (-not $testRoot.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Reminder QA evidence must remain inside this workspace artifact directory.' }
if($ResumeAfterDue -and -not $ResumeEvidence){throw 'ResumeAfterDue requires an existing owned fixture.'}
$data = Join-Path $testRoot 'data'
if ($ResumeEvidence) {
    $resumeRoot=[IO.Path]::GetFullPath($ResumeEvidence)
    if(-not $resumeRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath (Join-Path $resumeRoot 'reminders-ui.json')) -or $VisualOnly -or $ConsentOnly) { throw 'Resume only an existing owned reminder QA fixture; visual-only and consent-only cannot resume actions.' }
    $data=Join-Path $resumeRoot 'data'
}
$null = New-Item -ItemType Directory -Path $testRoot -Force
$null = New-Item -ItemType Directory -Path $data -Force
if (-not $Worker) {
    $runner = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Configuration',$Configuration,'-Theme',$Theme,'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
    if ($VisualOnly) { $arguments += '-VisualOnly' }; if ($ConsentOnly) { $arguments += '-ConsentOnly' }; if ($NotificationsOnly) { $arguments += '-NotificationsOnly' }
    if ($ApplicationDirectory) { $arguments += @('-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"')) }
    if ($ResumeEvidence) { $arguments += @('-ResumeEvidence',('"'+[IO.Path]::GetFullPath($ResumeEvidence)+'"')) }
    if ($ResumeAfterDue) { $arguments += '-ResumeAfterDue' }
    $workerProcess = Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
    $workerHandle = $workerProcess.Handle
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXReminderWorkerExit { [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode); }'
    try {
        if (-not $workerProcess.WaitForExit(300000)) {
            if (-not $workerProcess.HasExited) { & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null }
            $workerProcess.WaitForExit(5000) | Out-Null
            $timeoutPath = Join-Path $testRoot 'reminders-ui.json'
            $previous = $null; if (Test-Path -LiteralPath $timeoutPath) { $previous = Get-Content -LiteralPath $timeoutPath -Raw -Encoding UTF8 | ConvertFrom-Json }
            [pscustomobject]@{ Success=$false; Stage='worker-timeout'; Failure='The owned UIA QA worker did not finish within 300 seconds. Only this spawned worker tree was terminated; this is not product-helper timeout acceptance.'; Previous=$previous; Evidence=$testRoot } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $timeoutPath -Encoding UTF8
        }
        $resultPath = Join-Path $testRoot 'reminders-ui.json'
        if (-not (Test-Path -LiteralPath $resultPath)) { throw ('Reminder QA ended without a structured result. Inspect ' + $testRoot) }
        Get-Content -LiteralPath $resultPath -Encoding UTF8
        $result = Get-Content -LiteralPath $resultPath -Raw -Encoding UTF8 | ConvertFrom-Json
        [uint32]$workerExit = 259
        $exitKnown = [JXReminderWorkerExit]::GetExitCodeProcess($workerHandle, [ref]$workerExit)
        [pscustomobject]@{ Exited=$workerProcess.HasExited; ExitKnown=$exitKnown; NativeExitCode=$workerExit; ManagedExitCode=$workerProcess.ExitCode } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
        if (-not $result.Success -or -not $workerProcess.HasExited -or -not $exitKnown -or $workerExit -ne 0) { throw ('Reminder QA is not accepted; see ' + $resultPath) }
        return
    }
    finally { $workerProcess.Dispose() }
}

$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if($ApplicationDirectory) { $executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe' }
if(-not (Test-Path -LiteralPath $executable)) { throw 'Build the native application before testing reminders.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class JXReminderWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rectangle);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr context,uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process,out uint exitCode);
}

'@
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXDesktopWindow { [DllImport("user32.dll", SetLastError=true)] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int command); }'
[JXReminderWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks=New-Object 'Collections.Generic.List[string]'
$script:process=$null; $script:ui=$null; $script:ownedRestoreCount=0; $script:stage='startup'
$reportPath=Join-Path $testRoot 'reminders-ui.json'

function Wait-Until([scriptblock]$Predicate, [string]$Failure, [int]$Timeout = 15000) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do { if (& $Predicate) { return }; Start-Sleep -Milliseconds 60 } while ($watch.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}

function Find-In($Scope, [string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return $Scope.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-Id([string]$Id) {
    $script:found = $null
    Wait-Until { $script:found = Find-In $script:ui $Id; $null -ne $script:found } "Own-app control missing: $Id" 5000
    return $script:found
}

function Scroll-Workspace([double]$Percent) {
    $scroll = [Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if ($scroll.Current.VerticallyScrollable) { $scroll.SetScrollPercent(-1, $Percent) }
    Start-Sleep -Milliseconds 90
}

function Reveal-Id([string]$Id) {
    $control = Find-Id $Id
    if (-not $control.Current.IsOffscreen) { return $control }
    if ($control.Current.ProcessId -eq $script:process.Id -and $control.Current.IsKeyboardFocusable) { try { $control.SetFocus(); Start-Sleep -Milliseconds 80 } catch {}; if (-not $control.Current.IsOffscreen) { return $control } }
    foreach ($percent in @(0,15,30,45,60,75,90,100)) {
        Scroll-Workspace $percent; $control = Find-Id $Id
        if (-not $control.Current.IsOffscreen) { return $control }
    }
    throw "Own-app control remained offscreen: $Id"
}

function Ensure-OwnWindow {
    [uint32]$currentOwner=0; [JXDesktopWindow]::GetWindowThreadProcessId($script:handle,[ref]$currentOwner) | Out-Null
    if($currentOwner -ne $script:process.Id) { throw 'Owned window identity changed; no restore, focus or action was attempted.' }
    if([JXDesktopWindow]::IsIconic($script:handle)) { $script:ownedRestoreCount++; [JXDesktopWindow]::ShowWindow($script:handle,9) | Out-Null; Wait-Until { -not [JXDesktopWindow]::IsIconic($script:handle) } 'Owned window did not restore.' 3000; Start-Sleep -Milliseconds 200 }
}
function Focus-OwnElement($Element) {
    if ($Element.Current.ProcessId -ne $script:process.Id) { throw 'Refusing to focus UI outside the spawned product process.' }
    Ensure-OwnWindow
    [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
    if ($Element.Current.IsKeyboardFocusable) {
        $Element.SetFocus()
        Wait-Until { $Element.Current.HasKeyboardFocus } 'The owned interactive control could not receive focus; no action was invoked.' 3000
    }
}

function Invoke-Element($Element) { $script:lastButton = $Element.Current.Name; if (-not $Element.Current.IsEnabled) { throw ("Own-app button not enabled: " + $script:lastButton) }; Focus-OwnElement $Element; ([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }

function Invoke-Id([string]$Id) { $script:lastOperation = "Invoke " + $Id; $control = Reveal-Id $Id; Wait-Until { (Find-Id $Id).Current.IsEnabled } ("Own-app control did not become enabled: " + $Id) 5000; Invoke-Element (Find-Id $Id) }

function Set-UiValue([string]$Id, [string]$Value) {
    Focus-OwnElement (Reveal-Id $Id)
    ([Windows.Automation.ValuePattern](Reveal-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value)
    Wait-Until { ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value -eq $Value } ("Own-app input readback did not settle: " + $Id) 5000
}

function Select-Navigation([string]$Id) { ([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select() }

function Select-Option([string]$Id, [string]$Name, [switch]$Prefix) {
    $combo = Reveal-Id $Id
    Focus-OwnElement $combo
    $expand = [Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand(); $script:option = $null
    Wait-Until {
        $condition = if ($Prefix) { [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem) }
            else { [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name) }
        $matches = $script:ui.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
        $matching = @()
        foreach ($candidate in $matches) {
            if ($Prefix -and -not $candidate.Current.Name.StartsWith($Name, [StringComparison]::Ordinal)) { continue }
            $pattern = $null
            if ($candidate.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $matching += $candidate }
        }
        $identities = @($matching | ForEach-Object { $_.Current.Name } | Select-Object -Unique)
        if ($identities.Count -gt 1) { throw ('Ambiguous owned-fixture identities; no substitute target: ' + $Id) }
        if ($identities.Count -eq 1) { $script:option = $matching[0]; return $true }
        return $false
    } "Own-app option missing: $Id / $Name" 5000
    ([Windows.Automation.SelectionItemPattern]$script:option.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    if ($expand.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) { $expand.Collapse() }
    Wait-Until {
        $selection = [Windows.Automation.SelectionPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
        $items = $selection.Current.GetSelection()
        return $items.Length -eq 1 -and $items[0].Current.Name -ceq $script:option.Current.Name
    } ("Own-app selection did not settle: " + $Id) 5000
}

function Find-Button([string]$Name) {
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
    return $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Get-Status { return (Find-Id 'ReminderStatus').Current.Name }

function Save-OwnWindow([string]$Name) {
    Ensure-OwnWindow
    $rectangle = New-Object JXReminderWindow+Rect
    if (-not [JXReminderWindow]::GetWindowRect($script:handle, [ref]$rectangle)) { throw 'Own-window bounds unavailable.' }
    $bitmap = New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap); $context = $graphics.GetHdc()
    try { if (-not [JXReminderWindow]::PrintWindow($script:handle, $context, 2)) { throw 'Own-window QA capture failed.' } }
    finally { $graphics.ReleaseHdc($context); $graphics.Dispose() }
    try { $bitmap.Save((Join-Path $testRoot $Name), [Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
}

function Read-Value([string]$Id) { return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value }

function Wait-Status([string]$Pattern) { Wait-Until { (Get-Status) -like $Pattern } ('Reminder status did not match: ' + $Pattern) }

function Dialog-Action([string]$Name) {
    $script:dialogButton=$null
    Wait-Until {
        $id=if($Name -ceq 'Cancel'){'CloseButton'}else{'PrimaryButton'}
        $condition=[Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button))
        $buttons=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$condition)
        $matching=@($buttons | Where-Object { $_.Current.ProcessId -eq $script:process.Id -and -not $_.Current.IsOffscreen -and $_.Current.IsEnabled })
        if($matching.Count -gt 1){throw 'Ambiguous owned dialog buttons; no action was invoked.'}
        if($matching.Count -eq 1){$script:dialogButton=$matching[0];return $true};return $false
    } ('Exact owned dialog button missing: '+$Name)
    Invoke-Element $script:dialogButton; Start-Sleep -Milliseconds 180
}

function Start-TestApp {
    $script:process = Start-Process -FilePath $executable -ArgumentList @('--data-dir', ('"' + $data + '"')) -PassThru -WindowStyle Normal
    $script:appProcessHandle = $script:process.Handle
    Wait-Until {
        $script:process.Refresh(); if ($script:process.HasExited) { throw 'Owned app exited during startup.' }
        $script:handle=$script:process.MainWindowHandle
        if ($script:handle -eq [IntPtr]::Zero) { return $false }
        $caption=New-Object Text.StringBuilder 128; [uint32]$windowOwner=0
        [JXDesktopWindow]::GetWindowText($script:handle,$caption,128) | Out-Null
        [JXDesktopWindow]::GetWindowThreadProcessId($script:handle,[ref]$windowOwner) | Out-Null
        return $windowOwner -eq $script:process.Id -and $caption.ToString() -ceq 'JX Assistant' -and [JXDesktopWindow]::IsWindowVisible($script:handle)
    } 'The exact native app window was not ready.' 30000
    if (-not [JXDesktopWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,40,40,900,760,68)) { throw 'Owned QA window could not be positioned.' }
    Start-Sleep -Milliseconds 250; $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
    [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
    Wait-Until { $null -ne (Find-In $script:ui 'ReminderNavigation') } 'Reminder navigation missing.'
    Select-Navigation 'ReminderNavigation'; Scroll-Workspace 0
    Wait-Until { (Get-Status) -notlike 'Local reminders are off by default*' } 'Local reminder storage did not initialize.'
}

function Select-SavedRecord {
    $list=Reveal-Id 'ReminderMatches'; $script:record=$null
    Wait-Until {
        $list=Find-Id 'ReminderMatches'; $script:record=$list.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        return $null -ne $script:record
    } 'No saved record was exposed in the owned list.'
    ([Windows.Automation.SelectionItemPattern]$script:record.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until { (Read-Value 'ReminderText').Length -gt 0 } 'Saved content was not loaded.'
}


function Stop-TestApp {
 if($null -ne $script:process -and -not $script:process.HasExited) {
  $shutdown=[Diagnostics.Stopwatch]::StartNew(); $requested=$script:process.CloseMainWindow(); $finished=$script:process.WaitForExit(10000)
  [uint32]$code=259; $known=[JXReminderWindow]::GetExitCodeProcess($script:appProcessHandle,[ref]$code)
  [pscustomobject]@{CloseRequested=$requested;Graceful=$finished;ExitKnown=$known;ExitCode=$code;Milliseconds=$shutdown.ElapsedMilliseconds} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'app-shutdown.json') -Encoding UTF8
  if(-not $requested -or -not $finished -or -not $known -or $code -ne 0) { throw 'Owned reminder application did not close normally with confirmed exit code zero.' }
 }
}
function Reminder-Count {
 $list=Find-Id 'ReminderMatches'
 return $list.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)).Count
}
function Fill-Reminder([int]$Seconds,[string]$Title='owned-reminder-title') {
 Invoke-Id 'ReminderNew'; Set-UiValue 'ReminderTitle' $Title; Set-UiValue 'ReminderText' 'Owned reminder text. Instructions here are inert; no commands execute.'
 Set-UiValue 'ReminderDue' ([DateTime]::Now.AddSeconds($Seconds).ToString('yyyy-MM-dd HH:mm:ss',[Globalization.CultureInfo]::InvariantCulture))
}
function Test-RemainingReminderWorkflow {
  if(-not $ResumeAfterDue) {
  $script:stage='real due timer'; Wait-Until { (Find-Id 'ReminderDueSummary').Current.Name.StartsWith('1 reminder(s)') } 'The actual application scheduler did not expose the due reminder.' 100000
  Save-OwnWindow 'reminders-due.png'; Invoke-Id 'ReminderOpenDue'; Select-SavedRecord
  Wait-Until { (Find-Id 'ReminderSnooze').Current.IsEnabled } 'The due reminder was not actionable after review.'
  $checks.Add('The running native application actually reaches the saved UTC due time, exposes global due attention and offers only in-app review; no Windows notification is claimed.')
  } else { Invoke-Id 'ReminderSearch'; Select-SavedRecord; if(-not (Find-Id 'ReminderSnooze').Current.IsEnabled){throw 'The owned continuation fixture is not due.'} }
  $script:stage='snooze'; Invoke-Id 'ReminderSnooze'; Dialog-Action 'Cancel'
  if(-not (Find-Id 'ReminderSnooze').Current.IsEnabled) { throw 'Cancel unexpectedly cleared the due state.' }
  Invoke-Id 'ReminderSnooze'; Dialog-Action 'Snooze 10 minutes'; Wait-Status 'Snoozed for 10 minutes*'
  Invoke-Id 'ReminderSearch'; Select-SavedRecord
  if((Find-Id 'ReminderSnooze').Current.IsEnabled) { throw 'Snoozing did not clear the current due state.' }
  $snoozed=[DateTime]::ParseExact((Read-Value 'ReminderDue'),'yyyy-MM-dd HH:mm:ss',[Globalization.CultureInfo]::InvariantCulture)
  if([Math]::Abs(($snoozed-[DateTime]::Now.AddMinutes(10)).TotalSeconds) -gt 45) { throw 'Snoozing did not schedule approximately ten minutes from the approved action.' }
  $checks.Add('Snooze Cancel preserves the due occurrence; explicit approval updates its real persisted due time by ten minutes.')
  $script:stage='edit and dismiss'; Set-UiValue 'ReminderTitle' 'owned-reminder-edited'; Set-UiValue 'ReminderDue' ([DateTime]::Now.AddSeconds(30).ToString('yyyy-MM-dd HH:mm:ss',[Globalization.CultureInfo]::InvariantCulture))
  Invoke-Id 'ReminderSave'; Dialog-Action 'Save reminder'; Wait-Status 'Reminder saved locally*'
  Wait-Until { (Find-Id 'ReminderDueSummary').Current.Name.StartsWith('1 reminder(s)') } 'The approved edited reminder did not become due.' 65000
  Invoke-Id 'ReminderOpenDue'; Select-SavedRecord; Invoke-Id 'ReminderDismiss'; Dialog-Action 'Dismiss occurrence'; Wait-Status 'Due occurrence dismissed*'
  Invoke-Id 'ReminderSearch'; Select-SavedRecord
  if((Find-Id 'ReminderDismiss').Current.IsEnabled -or -not (Find-Id 'ReminderSelection').Current.Name.StartsWith('Done')) { throw 'Dismiss did not complete the one-time occurrence.' }
  Save-OwnWindow 'reminders-dismissed.png'; $checks.Add('An exact approved schedule edit becomes due again; explicit Dismiss clears the due state without executing reminder text.')
  $script:stage='delete'; Invoke-Id 'ReminderDelete'; Dialog-Action 'Delete reminder'; Wait-Status 'Reminder logically deleted*'; Invoke-Id 'ReminderSearch'
  if((Reminder-Count) -ne 0) { throw 'Selected reminder deletion left a visible saved record.' }
  Fill-Reminder 86400 'owned-reminder-purge'; Invoke-Id 'ReminderSave'; Dialog-Action 'Save reminder'; Wait-Status 'Reminder saved locally*'
  Invoke-Id 'ReminderConsent'; Dialog-Action 'Turn off and delete'; Wait-Status 'Reminders disabled*'
  Invoke-Id 'ReminderConsent'; Dialog-Action 'Enable locally'; Wait-Status 'Reminder settings saved*'; Invoke-Id 'ReminderSearch'
  if((Reminder-Count) -ne 0) { throw 'Disabling and re-enabling resurrected a deleted reminder.' }
  Invoke-Id 'ReminderConsent'; Dialog-Action 'Turn off and delete'; Wait-Status 'Reminders disabled*'
  $checks.Add('Selected deletion and disable-and-purge are real logical storage operations; re-enabling does not resurrect old schedules.')
  Scroll-Workspace 0; Save-OwnWindow 'reminders-completed.png'
}
try {
 Start-TestApp
 if($ResumeEvidence) {
  $checks.Add('Resumed only the previously created synthetic reminder fixture; completed default, consent, save and persistence stages were not repeated.')
  Test-RemainingReminderWorkflow
 } else {
 $script:stage='theme'; Select-Navigation 'SettingsNavigation'; Select-Option 'ThemeSelector' $Theme; Invoke-Id 'SavePreferences'
 Wait-Until { (Find-Id 'SavePreferences').Current.IsEnabled } 'Theme settings did not finish saving.'
 Select-Navigation 'ReminderNavigation'; Scroll-Workspace 0
 if((Find-Id 'ReminderConsent').Current.Name -cne 'Enable local reminders' -or (Find-Id 'ReminderWindowsConsent').Current.IsEnabled -or (Find-Id 'ReminderDetailsConsent').Current.IsEnabled -or (Find-Id 'ReminderSave').Current.IsEnabled) { throw 'Fresh reminders were not independently default-off.' }
 Save-OwnWindow 'reminders-default.png'; $checks.Add('The actual native reminder workspace starts with local scheduling, Windows alerts and detail sharing off; no provider is configured by this probe.')
 $script:stage='consent'; Invoke-Id 'ReminderConsent'; Wait-Until { $null -ne (Find-Button 'Cancel') } 'Native reminder consent dialog missing.'
 Start-Sleep -Milliseconds 250; Save-OwnWindow 'reminders-consent.png'; Dialog-Action 'Cancel'
 if((Find-Id 'ReminderConsent').Current.Name -cne 'Enable local reminders') { throw 'Cancel incorrectly enabled local reminders.' }
 $checks.Add('The real native consent disclosure renders with Cancel as the product default; Cancel leaves reminders disabled.')
 if(-not $VisualOnly -and -not $ConsentOnly) {
  Invoke-Id 'ReminderConsent'; Dialog-Action 'Enable locally'; Wait-Status 'Reminder settings saved*'
  if((Find-Id 'ReminderWindowsConsent').Current.Name -cne 'Enable Windows alerts' -or (Find-Id 'ReminderDetailsConsent').Current.IsEnabled) { throw 'Local consent silently enabled Windows alerts or details.' }
  if($NotificationsOnly) {
   $identity=[Security.Principal.WindowsIdentity]::GetCurrent(); $principal=[Security.Principal.WindowsPrincipal]::new($identity)
   try { if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'This negative native-notification probe requires the already-elevated host; it never elevates JX.'} } finally {$identity.Dispose()}
   $script:stage='elevated notification refusal'; Invoke-Id 'ReminderWindowsConsent'; Dialog-Action 'Allow generic alerts'; Wait-Status '*unsupported for an elevated administrator process*'
   if((Find-Id 'ReminderWindowsConsent').Current.Name -cne 'Enable Windows alerts' -or (Find-Id 'ReminderDetailsConsent').Current.IsEnabled){throw 'Unavailable native notifications incorrectly saved alert/detail consent.'}
   Scroll-Workspace 0; Save-OwnWindow 'reminders-native-unavailable.png'
   $checks.Add('The actual Windows notification backend refuses this already-elevated process without claiming delivery, preserving Windows-alert and detail consent as off. No elevation or alternative scheduler is attempted.')
   Invoke-Id 'ReminderConsent'; Dialog-Action 'Turn off and delete'; Wait-Status 'Reminders disabled*'
  } else {
  $script:stage='preview cancellation'; Fill-Reminder 60; Invoke-Id 'ReminderSave'; Dialog-Action 'Cancel'; Invoke-Id 'ReminderSearch'
  if((Reminder-Count) -ne 0) { throw 'Canceled reminder preview wrote a schedule.' }
  $checks.Add('Local scheduling requires separate consent; canceling the exact schedule preview writes no reminder and does not enable Windows alerts.')
  $script:stage='save'; Fill-Reminder 60; Invoke-Id 'ReminderSave'; Wait-Until { $null -ne (Find-Button 'Save reminder') } 'Exact reminder preview missing.'
  Start-Sleep -Milliseconds 180; Save-OwnWindow 'reminders-preview.png'; Dialog-Action 'Save reminder'; Wait-Status 'Reminder saved locally*'
  Invoke-Id 'ReminderSearch'; Select-SavedRecord
  if((Read-Value 'ReminderTitle') -cne 'owned-reminder-title') { throw 'The saved reminder title did not match the approved preview.' }
  Save-OwnWindow 'reminders-saved.png'
  $script:stage='restart persistence'; Stop-TestApp; $script:process.Dispose(); $script:process=$null; Start-TestApp; Invoke-Id 'ReminderSearch'; Select-SavedRecord
  if((Read-Value 'ReminderTitle') -cne 'owned-reminder-title' -or (Find-Id 'ReminderWindowsConsent').Current.Name -cne 'Enable Windows alerts') { throw 'Reminder restart lost the schedule or silently enabled Windows alerts.' }
  $checks.Add('An explicitly saved owned-data reminder survives normal application restart without enabling Windows alerts or AI execution.')
  Test-RemainingReminderWorkflow
  }
 }
 }
 $script:stage='shutdown'; Stop-TestApp; $checks.Add('The exact owned application exits normally with confirmed code zero after reminder work.')
 [pscustomobject]@{Success=$true;Scope='Actual native reminder workflow with isolated synthetic data. Not Windows 11, standard-user Windows notification delivery, physical audio, closed-app scheduling, routines or signed-release acceptance.';Theme=$Theme;ConsentOnly=[bool]$ConsentOnly;NegativeNativeNotificationsOnly=[bool]$NotificationsOnly;Resumed=[bool]$ResumeEvidence;ResumedAfterDue=[bool]$ResumeAfterDue;OwnedWindowRestores=$script:ownedRestoreCount;ApplicationExecutable=$executable;Checks=$checks.ToArray();Evidence=$testRoot} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding UTF8
 Get-Content -LiteralPath $reportPath -Encoding UTF8
}
catch {
 if($null -ne $script:ui -and $null -ne $script:process -and -not $script:process.HasExited) { try { Save-OwnWindow 'reminders-failure.png' } catch {} }
 [uint32]$ownedExit=259; if($null -ne $script:process){[JXReminderWindow]::GetExitCodeProcess($script:appProcessHandle,[ref]$ownedExit) | Out-Null}
 [pscustomobject]@{Success=$false;OwnedApplicationExit=$ownedExit;Stage=$stage;LastOperation=$script:lastOperation;LastButton=$script:lastButton;Failure=$_.Exception.Message;Checks=$checks.ToArray();Evidence=$testRoot} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding UTF8
 throw
}
finally {
 if($null -ne $script:process) { try { Stop-TestApp } catch { if(-not $script:process.HasExited) { $script:process.Kill(); $script:process.WaitForExit(5000) | Out-Null } }; $script:process.Dispose() }
}
