param([ValidateSet('Debug','Release')][string]$Configuration='Release',[ValidateSet('Light','Dark')][string]$Theme='Dark',[switch]$VisualOnly,[switch]$CancellationOnly,[switch]$Worker,[string]$EvidenceDirectory,[string]$ApplicationDirectory)
$ErrorActionPreference='Stop'
if($VisualOnly -and $CancellationOnly){throw 'Choose either visual-only or cancellation-only QA.'}
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts\routines-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Routine QA must stay within its owned artifact directory.'}
$data=Join-Path $testRoot 'data'; $approved=Join-Path $testRoot 'approved'
$null=New-Item -ItemType Directory -Path $data,$approved -Force
if(-not $Worker){
 $runner=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
 $arguments=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Configuration',$Configuration,'-Theme',$Theme,'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
 if($VisualOnly){$arguments+='-VisualOnly'}; if($CancellationOnly){$arguments+='-CancellationOnly'}; if($ApplicationDirectory){$arguments+=@('-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"'))}
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXRoutineWorkerExit { [DllImport("kernel32.dll",SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process,out uint exitCode); }'
 try {
  if(-not $workerProcess.WaitForExit(240000)) { & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null; throw ('Owned routine QA worker timed out. Inspect '+$testRoot) }
  $reportPath=Join-Path $testRoot 'routines-ui.json'; if(-not (Test-Path -LiteralPath $reportPath)){throw ('Routine QA returned no structured report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json
  [uint32]$workerExit=259; $exitKnown=[JXRoutineWorkerExit]::GetExitCodeProcess($workerHandle,[ref]$workerExit)
  [pscustomobject]@{Exited=$workerProcess.HasExited;ExitKnown=$exitKnown;NativeExitCode=$workerExit;ManagedExitCode=$workerProcess.ExitCode} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $exitKnown -or $workerExit -ne 0){throw ('Routine QA not accepted: '+$reportPath)}
 } finally {$workerProcess.Dispose()}
 return
}
$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if($ApplicationDirectory){$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'}
if(-not (Test-Path -LiteralPath $executable)){throw 'Build or publish the native app before routine QA.'}
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
[IO.File]::WriteAllText((Join-Path $approved 'source.txt'),'Owned routine source only.',[Text.UTF8Encoding]::new($false))
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXCommandDialogs { public delegate bool Visitor(IntPtr window, IntPtr state); [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, Visitor visitor, IntPtr state); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int size); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr parameter, string text, uint flags, uint timeout, out IntPtr result); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process); public static bool SetFolder(IntPtr window, string path) { IntPtr result; return SendMessageTimeoutW(window, 12, IntPtr.Zero, path, 2, 2000, out result) != IntPtr.Zero && result != IntPtr.Zero; } }'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class JXRoutineWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rectangle);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr context,uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process,out uint exitCode);
}

'@
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXDesktopWindow { [DllImport("user32.dll", SetLastError=true)] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int command); }'
[JXRoutineWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks=New-Object 'Collections.Generic.List[string]'
$script:process=$null; $script:ui=$null; $script:ownedRestoreCount=0; $script:stage='startup'
$reportPath=Join-Path $testRoot 'routines-ui.json'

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

function Get-Status { return (Find-Id 'RoutineStatus').Current.Name }

function Save-OwnWindow([string]$Name) {
    Ensure-OwnWindow
    $rectangle = New-Object JXRoutineWindow+Rect
    if (-not [JXRoutineWindow]::GetWindowRect($script:handle, [ref]$rectangle)) { throw 'Own-window bounds unavailable.' }
    $bitmap = New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap); $context = $graphics.GetHdc()
    try { if (-not [JXRoutineWindow]::PrintWindow($script:handle, $context, 2)) { throw 'Own-window QA capture failed.' } }
    finally { $graphics.ReleaseHdc($context); $graphics.Dispose() }
    try { $bitmap.Save((Join-Path $testRoot $Name), [Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
}

function Read-Value([string]$Id) { return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value }

function Wait-Status([string]$Pattern) { Wait-Until { (Get-Status) -like $Pattern } ('Routine status did not match: ' + $Pattern) }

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
    $script:process = Start-Process -FilePath $executable -ArgumentList @('--data-dir', ('"' + $data + '"')) -PassThru -WindowStyle Hidden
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
    Wait-Until { $null -ne (Find-In $script:ui 'RoutineNavigation') } 'Reminder navigation missing.'
    Select-Navigation 'RoutineNavigation'; Scroll-Workspace 0
    Wait-Until { (Get-Status) -notlike 'Compose a named routine*' } 'Routine storage did not initialize.'
}


function Stop-TestApp {
 if($null -ne $script:process -and -not $script:process.HasExited) {
  $shutdown=[Diagnostics.Stopwatch]::StartNew(); $requested=$script:process.CloseMainWindow(); $finished=$script:process.WaitForExit(10000)
  [uint32]$code=259; $known=[JXRoutineWindow]::GetExitCodeProcess($script:appProcessHandle,[ref]$code)
  [pscustomobject]@{CloseRequested=$requested;Graceful=$finished;ExitKnown=$known;ExitCode=$code;Milliseconds=$shutdown.ElapsedMilliseconds} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'app-shutdown.json') -Encoding UTF8
  if(-not $requested -or -not $finished -or -not $known -or $code -ne 0) { throw 'Owned routine application did not close normally with confirmed exit code zero.' }
 }
}

function Choose-OwnedFolder {
    Invoke-Id 'CommandChooseFolder'
    $condition=[Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:process.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window))
    Wait-Until {
        $modalCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window)
        $modals=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$modalCondition)
        foreach($candidate in $modals) {
            if($candidate.Current.NativeWindowHandle -ne 0) {
                $dialogHandle=[JXCommandDialogs]::GetAncestor([IntPtr]::new($candidate.Current.NativeWindowHandle),2)
                if($dialogHandle -ne $script:handle -and $dialogHandle -ne [IntPtr]::Zero) {
                    $script:picker=[Windows.Automation.AutomationElement]::FromHandle($dialogHandle); return $true
                }
            }
        }
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$condition)
        foreach($candidate in $windows) { if($candidate.Current.NativeWindowHandle -ne $script:handle.ToInt32()){ $script:picker=$candidate; return $true } }
        return $false
    } 'The folder picker did not appear as an owned app window.'
    $pickerHandle=[IntPtr]::new($script:picker.Current.NativeWindowHandle)
    $native=New-Object 'Collections.Generic.List[object]'
    $visitor=[JXCommandDialogs+Visitor]{param($window,$state)
        $class=New-Object Text.StringBuilder 256
        [JXCommandDialogs]::GetClassName($window,$class,$class.Capacity) | Out-Null
        $native.Add([pscustomobject]@{Id=[JXCommandDialogs]::GetDlgCtrlID($window);Class=$class.ToString();Handle=$window})
        return $true
    }
    [JXCommandDialogs]::EnumChildWindows($pickerHandle,$visitor,[IntPtr]::Zero) | Out-Null
    $entry=@($native | Where-Object {$_.Id -eq 1152 -and $_.Class -eq 'Edit'})
    $select=@($native | Where-Object {$_.Id -eq 1 -and $_.Class -eq 'Button'})
    if($entry.Count -ne 1 -or $select.Count -ne 1){throw 'Native folder controls were missing or ambiguous.'}
    foreach($control in @($entry[0],$select[0])) {
        [uint32]$controlProcess=0
        [JXCommandDialogs]::GetWindowThreadProcessId($control.Handle,[ref]$controlProcess) | Out-Null
        if($controlProcess -ne $script:process.Id -or [JXCommandDialogs]::GetAncestor($control.Handle,2) -ne $pickerHandle){throw 'Picker control escaped the own-app dialog.'}
    }
    if(-not [JXCommandDialogs]::SetFolder($entry[0].Handle,$approved)){throw 'Native folder-name input did not accept the test-owned path.'}
    if(-not [JXCommandDialogs]::PostMessageW($select[0].Handle,245,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Native folder selection could not be submitted.'}
    Wait-Until {(Find-Id 'CommandRoot').Current.Name -eq $approved} 'The explicitly selected folder was not applied.'
    $script:picker=$null
    $checks.Add('Native folder picker selected only this test-owned local folder.')
}
function List-Count([string]$Id){return (Find-Id $Id).FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)).Count}
function Toggle-Id([string]$Id){$control=Reveal-Id $Id;Focus-OwnElement $control;([Windows.Automation.TogglePattern]$control.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()}
function Run-NextAction {
 Invoke-Id 'RoutinePrepare'; Wait-Until {(Find-Id 'RoutineReview').Current.IsEnabled} 'A live routine preview was not offered.'
 Invoke-Id 'RoutineReview'; Dialog-Action 'Approve this action'
 Wait-Until {(Find-Id 'RoutinePrepare').Current.IsEnabled -or (Find-Id 'RoutineStart').Current.IsEnabled} 'The approved action did not finish.'
}
try {
 Start-TestApp
 if(-not (Get-Status).StartsWith('Routines ready.')){throw ('Storage did not initialize: '+(Get-Status))}
 if((Find-Id 'RoutineConsentState').Current.Name -notlike 'Saved routines: off. Execution history: off.*'){throw 'Routine persistence did not start independently off.'}
 Scroll-Workspace 0;Save-OwnWindow 'routines-default.png';$checks.Add('Actual native workspace starts with both persistence consents off; no provider or native action is used at startup.')
 $script:stage='cancel-default privacy consent';Invoke-Id 'RoutineDefinitionsConsent';Start-Sleep -Milliseconds 200;Save-OwnWindow 'routines-consent.png';Dialog-Action 'Cancel'
 if((Find-Id 'RoutineConsentState').Current.Name -notlike 'Saved routines: off.*'){throw 'Cancel changed saved-routine consent.'}
 $checks.Add('Actual privacy disclosure renders, defaults to Cancel, and Cancel does not enable saved definitions.')
 if(-not $VisualOnly){
 $script:stage='enable independent persistence';Invoke-Id 'RoutineDefinitionsConsent';Dialog-Action 'Enable saving';Wait-Status 'Routine privacy settings applied*'
 Invoke-Id 'RoutineHistoryConsent';Dialog-Action 'Enable history';Wait-Status 'Routine privacy settings applied*'
 $script:stage='explicit native folder scope';Invoke-Id 'RoutineCompose';Wait-Until {$null -ne (Find-In $script:ui 'CommandAllowFiles')} 'Commands workspace missing.'
 Toggle-Id 'CommandAllowFiles';Choose-OwnedFolder
 $script:stage='compose ordered actions';Select-Option 'CommandAction' 'Create folder';Set-UiValue 'CommandFileSource' 'created-by-routine';Invoke-Id 'CommandAddRoutine'
 Wait-Until {(List-Count 'RoutineActions') -eq 1} 'The first typed draft was not transferred.'
 Invoke-Id 'RoutineCompose';Select-Option 'CommandAction' 'Copy file';Set-UiValue 'CommandFileSource' 'source.txt';Set-UiValue 'CommandFileDestination' 'created-by-routine/copy.txt';Invoke-Id 'CommandAddRoutine'
 Wait-Until {(List-Count 'RoutineActions') -eq 2} 'The second typed draft was not transferred.'
 if(Test-Path -LiteralPath (Join-Path $approved 'created-by-routine')){throw 'Composing unexpectedly changed the target.'}
 Set-UiValue 'RoutineName' 'Owned Start work'
 if($CancellationOnly){
  $script:stage='stop after a verified native change';Invoke-Id 'RoutineStart';Run-NextAction
  Invoke-Id 'RoutineStop';Wait-Until {(Find-Id 'RoutineStart').Current.IsEnabled} 'Stop did not finalize the native run.'
  $state=(Find-Id 'RoutineRunState').Current.Name;$steps=(Find-Id 'RoutineRunSteps').Current.Name
  if($state -notlike '*Canceled*1 of 2 actions verified*' -or $steps -notlike '*CreateFolder: Verified*CopyFile: CanceledBeforeDispatch*'){throw 'Stop did not preserve the verified first step and cancel the next before dispatch.'}
  if(-not (Test-Path -LiteralPath (Join-Path $approved 'created-by-routine') -PathType Container) -or (Test-Path -LiteralPath (Join-Path $approved 'created-by-routine/copy.txt'))){throw 'The observed native state contradicts cancellation without rollback.'}
  Scroll-Workspace 0;Save-OwnWindow 'routines-stopped-after-verified.png'
  $checks.Add('Actual Stop after a verified native create-folder preserves that change, records CopyFile as CanceledBeforeDispatch, creates no copy and finalizes the run without rollback.')
  Stop-TestApp
  [pscustomobject]@{Success=$true;Theme=$Theme;CancellationOnly=$true;Checks=$checks.ToArray();ApplicationExecutable=$executable;Evidence=$testRoot;Scope='Owned native Stop between two dependent file actions on the current published artifact. Not a repeat of the completed full routine persistence workflow or Windows 11/voice/release acceptance.'} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding UTF8
  return
 }
 Invoke-Id 'RoutineSave';Dialog-Action 'Cancel'
 if((List-Count 'RoutineDefinitions') -ne 0){throw 'Cancel saved a definition.'}
 Invoke-Id 'RoutineSave';Dialog-Action 'Save definition';Wait-Status 'Routine saved locally*'
 $checks.Add('Two typed actions are composed through the real command workspace without execution; save Cancel is inert and explicit save persists one named definition.')
 $script:stage='cancel exact live action';Invoke-Id 'RoutineStart';Invoke-Id 'RoutinePrepare';Wait-Until {(Find-Id 'RoutineReview').Current.IsEnabled} 'The first preview was unavailable.'
 if((Find-Id 'RoutinePreview').Current.Name -notlike ('*'+$approved+'*')){throw 'The live preview omitted the exact selected root.'}
 Invoke-Id 'RoutineReview';Start-Sleep -Milliseconds 200;Save-OwnWindow 'routines-action-review.png';Dialog-Action 'Cancel'
 Wait-Until {(Find-Id 'RoutineStart').Current.IsEnabled} 'Cancel did not stop the run.'
 if(Test-Path -LiteralPath (Join-Path $approved 'created-by-routine')){throw 'Cancel executed a native file action.'}
 $checks.Add('Exact native create-folder review names the real selected scope; Cancel ends the run without creating the folder.')
 $script:stage='real first action';Invoke-Id 'RoutineStart';Run-NextAction
 if(-not (Test-Path -LiteralPath (Join-Path $approved 'created-by-routine') -PathType Container)){throw 'Approved native folder creation was not independently observed.'}
 if(Test-Path -LiteralPath (Join-Path $approved 'created-by-routine/copy.txt')){throw 'The second action ran without its own live approval.'}
 if((Find-Id 'RoutineRunState').Current.Name -notlike '*1 of 2 actions verified*'){throw 'First action was not marked verified.'}
 Scroll-Workspace 0;Save-OwnWindow 'routines-first-verified.png'
 $checks.Add('The actual existing permission broker creates only the approved folder, verifies it, and waits without dispatching the dependent copy action.')
 $script:stage='real dependent second action';Run-NextAction
 $copy=Join-Path $approved 'created-by-routine/copy.txt';if(-not (Test-Path -LiteralPath $copy) -or [IO.File]::ReadAllText($copy) -cne 'Owned routine source only.'){throw 'The separately approved copy did not match owned source content.'}
 if((Find-Id 'RoutineRunState').Current.Name -notlike '*Completed*2 of 2 actions verified*'){throw 'Completed state was not supported by two verified results.'}
 Scroll-Workspace 0;Save-OwnWindow 'routines-completed.png';$checks.Add('A fresh live preview after folder creation enables the dependent file copy; independent file content readback supports both verified steps and Completed history.')
 $script:stage='real restart and no auto execution';Stop-TestApp;Start-TestApp
 if((List-Count 'RoutineDefinitions') -ne 1 -or (List-Count 'RoutineHistory') -ne 2 -or (Find-Id 'RoutineRunState').Current.Name -cne 'No active run'){throw 'Restart did not preserve only consented definitions/history without resuming.'}
 Select-Navigation 'CommandsNavigation';foreach($id in @('CommandAllowApps','CommandAllowAudio','CommandAllowClipboard','CommandAllowFiles')){if(([Windows.Automation.TogglePattern](Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'A routine persisted native permission.'}}
 Select-Navigation 'RoutineNavigation';$checks.Add('Actual restart retains one protected definition and both terminal history entries, resumes nothing and restores no native permission.')
 $script:stage='privacy purge';Invoke-Id 'RoutineDefinitionsConsent';Dialog-Action 'Turn off and delete';Wait-Status 'Routine privacy settings applied*'
 Invoke-Id 'RoutineHistoryConsent';Dialog-Action 'Turn off and delete';Wait-Status 'Routine privacy settings applied*'
 Invoke-Id 'RoutineDefinitionsConsent';Dialog-Action 'Enable saving';Wait-Status 'Routine privacy settings applied*';Invoke-Id 'RoutineHistoryConsent';Dialog-Action 'Enable history';Wait-Status 'Routine privacy settings applied*'
 if((List-Count 'RoutineDefinitions') -ne 0 -or (List-Count 'RoutineHistory') -ne 0){throw 'A disabled category resurrected records after re-enabling.'}
 Invoke-Id 'RoutineDefinitionsConsent';Dialog-Action 'Turn off and delete';Wait-Status 'Routine privacy settings applied*';Invoke-Id 'RoutineHistoryConsent';Dialog-Action 'Turn off and delete';Wait-Status 'Routine privacy settings applied*'
 $checks.Add('Turning off each category logically deletes its records; re-enabling does not resurrect them. Both persistence consents are finally off.')
 }
 if($VisualOnly){
  $script:stage='explicit routine retention disclosure';Select-Navigation 'CommandsNavigation';$notice=Reveal-Id 'CommandRetentionNotice'
  if($notice.Current.Name -notlike '*Adding an action to a routine is different*separate consent and confirmation*'){throw 'The command workspace omitted its separate routine-retention disclosure.'}
  Save-OwnWindow 'commands-routine-retention.png';$checks.Add('The actual command workspace explains that explicitly saved routine definitions can retain private targets or clipboard replacement text, unlike transient command results. No command was dispatched.')
 }
 $script:stage='normal shutdown';Stop-TestApp
 [pscustomobject]@{Success=$true;Theme=$Theme;VisualOnly=[bool]$VisualOnly;Checks=$checks.ToArray();ApplicationExecutable=$executable;Evidence=$testRoot;Scope=$(if($VisualOnly){'Owned native default/privacy/retention-disclosure visuals only. No command was dispatched; not full workflow or Windows 11/voice/provider/release acceptance.'}else{'Owned native WinUI routine workflow and actual broker-backed file operations only. Not Windows 11 hardware, physical audio, wake word, provider, voice/schedule triggers, standard-user notifications or signed-release acceptance.'})} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding UTF8
} catch {
 try {Save-OwnWindow 'routines-failure.png'}catch{}
 [pscustomobject]@{Success=$false;Stage=$script:stage;Failure=$_.Exception.Message;LastOperation=$script:lastOperation;LastButton=$script:lastButton;Checks=$checks.ToArray();Evidence=$testRoot} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding UTF8
 throw
} finally {if($null -ne $script:process){if(-not $script:process.HasExited){$null=$script:process.CloseMainWindow();if(-not $script:process.WaitForExit(7000)){$script:process.Kill()}};$script:process.Dispose()}}
