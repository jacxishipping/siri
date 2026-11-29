param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[switch]$VisualOnly,[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/ai-task-plan-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'AI-plan QA must stay within its owned evidence root.'}
if(-not $ApplicationDirectory){throw 'Supply a coherent native application publish directory.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXAiTaskPlanWindow {
 [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
 [DllImport("kernel32.dll",SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process,out uint exitCode);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int command);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect bounds);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr context,uint flags);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr word,IntPtr value);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window,StringBuilder text,int count);
}
'@
if(-not $Worker){
 $runner=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
 $arguments=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Theme',$Theme,'-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"'),'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
 if($VisualOnly){$arguments+='-VisualOnly'}
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 try {
  if(-not $workerProcess.WaitForExit(240000)){
    & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null
    $checkpoint=Join-Path $testRoot 'checkpoint.json';$last=if(Test-Path -LiteralPath $checkpoint){Get-Content -LiteralPath $checkpoint -Raw|ConvertFrom-Json}else{$null}
    @{Success=$false;TimedOut=$true;KilledOnlyOwnedWorkerTree=$true;LastCheckpoint=$last;Error='Native UIA worker exceeded its watchdog. No normal-exit or execution-success claim.'}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $testRoot 'ai-task-plan-ui.json') -Encoding UTF8
    throw ('Owned AI-plan QA worker timed out: '+$testRoot)
   }
  $reportPath=Join-Path $testRoot 'ai-task-plan-ui.json'
  if(-not (Test-Path -LiteralPath $reportPath)){throw ('Native QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8|ConvertFrom-Json
  [uint32]$exitCode=259;$known=[JXAiTaskPlanWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('AI-plan native QA not accepted: '+$reportPath)}
 }finally{$workerProcess.Dispose()}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -Path (Join-Path $PSScriptRoot 'Support/AiTaskPlanFixture.cs')
Add-Type -Path (Join-Path $PSScriptRoot 'Support/OwnedWindowStateTrace.cs')
$script:windowTrace=$null;$script:launchNumber=0
$data=Join-Path $testRoot 'data';$null=New-Item -ItemType Directory -Path $data -Force
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
$server=New-Object JXAiTaskPlanFixture
$endpoint='http://127.0.0.1:'+$server.Port+'/v1/'
@{BaseUrl=$endpoint;Model='owned-ai-plan-fixture';Enabled=$true;Streaming=$true;MaxContextCharacters=24000;MaxRetries=0}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
$script:process=$null;$script:handle=[IntPtr]::Zero;$script:ui=$null;$script:appHandle=[IntPtr]::Zero
$checks=New-Object 'Collections.Generic.List[string]';$stage='startup'
$report=[ordered]@{Success=$false;Theme=$Theme;VisualOnly=[bool]$VisualOnly;EvidenceDirectory=$testRoot;Checks=@();RequestCount=0;AppExits=@();Error=$null;Limitation='Owned native controls, an explicitly chosen test-only folder and loopback model fixture only. No real provider, private files, clipboard/audio, Windows 11 hardware or Narrator acceptance.'}
function Save-QAProgress([string]$Operation){
 if($script:windowTrace){$script:windowTrace.Mark($Operation)}
 $progress=[ordered]@{Stage=$stage;Operation=$Operation;RequestCount=$server.RequestCount;CompletedChecks=$checks.Count;UpdatedUtc=[DateTime]::UtcNow.ToString('o')}
 [IO.File]::WriteAllText((Join-Path $testRoot 'checkpoint.json'),($progress|ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
}
function Wait-Until([scriptblock]$Condition,[string]$Failure,[int]$Timeout=10000){
 $watch=[Diagnostics.Stopwatch]::StartNew()
 do {if($script:process -and $script:process.HasExited){throw 'Owned app exited before QA finished.'};if(& $Condition){return};Start-Sleep -Milliseconds 60}while($watch.ElapsedMilliseconds -lt $Timeout)
 throw $Failure
}
function Find-Id([string]$Id){
 $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
 $watch=[Diagnostics.Stopwatch]::StartNew();$element=$null
 do {if($script:process.HasExited){throw 'Owned app exited while waiting for a control.'};$element=$script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition);if($null -ne $element){break};Start-Sleep -Milliseconds 60}while($watch.ElapsedMilliseconds -lt 5000)
 if($null -eq $element){throw ('Own-app control missing after native layout settled: '+$Id)}
 if($element.Current.ProcessId -ne $script:process.Id){throw 'UIA control process identity mismatch.'}
 return $element
}
function Own-Window {
 if($script:windowTrace){$script:windowTrace.Mark('Inspect owned window: '+$script:lastOperation)}
 [uint32]$owner=0;[JXAiTaskPlanWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXAiTaskPlanWindow]::IsIconic($script:handle) -or -not [JXAiTaskPlanWindow]::IsWindowVisible($script:handle)){
  if($script:windowTrace){$script:windowTrace.Mark('Restore owned window: '+$script:lastOperation)}
  [JXAiTaskPlanWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXAiTaskPlanWindow]::IsIconic($script:handle) -and [JXAiTaskPlanWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
 }
}
function Reveal-Id([string]$Id){
 $present=Find-Id $Id;$presentBounds=$present.Current.BoundingRectangle;$windowBounds=$script:ui.Current.BoundingRectangle
 if(-not $present.Current.IsOffscreen -and $presentBounds.Top -ge ($windowBounds.Top+54) -and $presentBounds.Bottom -le ($windowBounds.Bottom-78)){return $present}
 $scroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
 foreach($percent in @(0,5,10,15,20,25,30,35,40,45,50,55,60,65,70,75,80,85,90,95,100)){
  Own-Window
  if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,$percent);Start-Sleep -Milliseconds 90}
  Own-Window
  $element=Find-Id $Id; $bounds=$element.Current.BoundingRectangle
  $windowBounds=$script:ui.Current.BoundingRectangle
  if(-not $element.Current.IsOffscreen -and $bounds.Top -ge ($windowBounds.Top+54) -and $bounds.Bottom -le ($windowBounds.Bottom-78)){return $element}
 }
 throw ('Could not reveal own-app control for inspection: '+$Id)
}
function Capture-Window([string]$Name){
 Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 $width=[Math]::Min(900,$screen.Width-40);$height=[Math]::Min(760,$screen.Height-40)
 if(-not [JXAiTaskPlanWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXAiTaskPlanWindow+Rect
 if(-not [JXAiTaskPlanWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXAiTaskPlanWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXAiTaskPlanWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Activate-OwnedWindow {
 Own-Window
 if($script:windowTrace){$script:windowTrace.Mark('Explicit owned-window activation: '+$script:lastOperation)}
 [JXAiTaskPlanWindow]::SetForegroundWindow($script:handle)|Out-Null
 Wait-Until {[JXAiTaskPlanWindow]::GetForegroundWindow() -eq $script:handle} 'The owned main window did not become foreground; no control invoked.' 3000
}
function Focus-Element($Element){
 if($Element.Current.ProcessId -ne $script:process.Id){throw 'Refusing to focus outside the spawned application.'}
 Activate-OwnedWindow
 if($Element.Current.IsKeyboardFocusable){$Element.SetFocus();Wait-Until {$Element.Current.HasKeyboardFocus} 'Owned control could not receive focus.' 3000}
}
function Invoke-Element($Element){$script:lastOperation='Invoke '+$Element.Current.AutomationId;Activate-OwnedWindow;if($Element.Current.ProcessId -ne $script:process.Id -or $Element.Current.IsOffscreen -or -not $Element.Current.IsEnabled){throw ('Owned action is unavailable: '+$Element.Current.AutomationId)};if([JXAiTaskPlanWindow]::GetForegroundWindow() -ne $script:handle){throw ('The exact owned main window is not foreground for native invocation: '+$Element.Current.AutomationId)};([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
function Invoke-Id([string]$Id){Save-QAProgress ('Reveal/Invoke '+$Id);$element=Reveal-Id $Id;Invoke-Element $element;Save-QAProgress ('Invoked '+$Id)}
function Set-Value([string]$Id,[string]$Value){$element=Reveal-Id $Id;Focus-Element $element;([Windows.Automation.ValuePattern]$element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value);Wait-Until {(Read-Value $Id) -ceq $Value} ('Owned value did not update: '+$Id)}
function Read-Value([string]$Id){return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value}
function Toggle-State([string]$Id){return ([Windows.Automation.TogglePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState}
function Toggle-Id([string]$Id){Save-QAProgress ('Toggle '+$Id);$element=Reveal-Id $Id;Focus-Element $element;([Windows.Automation.TogglePattern]$element.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()}
function Select-Navigation([string]$Id){Save-QAProgress ('Navigate '+$Id);Own-Window;([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select();Start-Sleep -Milliseconds 100}
function Dialog-Action([string]$Name){
 Save-QAProgress ('Native dialog '+$Name)
 $script:dialogButton=$null
 Wait-Until {
  $id=if($Name -ceq 'Cancel'){'CloseButton'}else{'PrimaryButton'}
  $condition=[Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button))
  $matches=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$condition)
  $visible=@($matches|Where-Object {$_.Current.ProcessId -eq $script:process.Id -and -not $_.Current.IsOffscreen -and $_.Current.IsEnabled})
  if($visible.Count -gt 1){throw 'Ambiguous native dialog action; nothing invoked.'}
  if($visible.Count -eq 1){$script:dialogButton=$visible[0];return $true};return $false
 } ('Exact native dialog button missing: '+$Name)
 Invoke-Element $script:dialogButton;Start-Sleep -Milliseconds 150
}
function Start-App {
 $script:process=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
 $script:appHandle=$script:process.Handle
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;if($script:handle -eq [IntPtr]::Zero){return $false};$name=New-Object Text.StringBuilder 128;[uint32]$owner=0;[JXAiTaskPlanWindow]::GetWindowText($script:handle,$name,128)|Out-Null;[JXAiTaskPlanWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null;return $owner -eq $script:process.Id -and $name.ToString() -ceq 'JX Assistant'} 'Exact native app window did not appear.' 30000
 $script:launchNumber++;$script:windowTrace=[OwnedWindowStateTrace]::new($script:handle,[uint32]$script:process.Id,(Join-Path $testRoot ('owned-window-state-'+$script:launchNumber+'.csv')))
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle);Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 if(-not [JXAiTaskPlanWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),[Math]::Min(900,$screen.Width-40),[Math]::Min(760,$screen.Height-40),68)){throw 'Owned window sizing failed.'}
 Select-Navigation 'ConversationNavigation'
 Wait-Until {(Find-Id 'ChatSend').Current.IsEnabled} 'Loopback configuration did not load.'
}
function Stop-App {
 if($null -eq $script:process){return}
 if(-not $script:process.HasExited){
  Own-Window;[uint32]$owner=0;[JXAiTaskPlanWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
  if($owner -ne $script:process.Id){throw 'Owned process/window identity mismatch before shutdown.'}
  if(-not [JXAiTaskPlanWindow]::PostMessage($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned close request could not be posted.'}
  if(-not $script:process.WaitForExit(15000)){throw 'Native app did not close, including pending disclosure cleanup.'}
 }
 [uint32]$code=259;if(-not [JXAiTaskPlanWindow]::GetExitCodeProcess($script:appHandle,[ref]$code)){throw 'Native application exit could not be read.'}
 $report.AppExits+=@($code);if($code -ne 0){throw ('Native application exit was nonzero: '+$code)}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $script:process.Dispose();$script:process=$null
}

Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXAiPlanDialogs { [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint relation); public delegate bool Visitor(IntPtr window, IntPtr state); [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, Visitor visitor, IntPtr state); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int size); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr parameter, string text, uint flags, uint timeout, out IntPtr result); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process); public static bool SetFolder(IntPtr window, string path) { IntPtr result; return SendMessageTimeoutW(window, 12, IntPtr.Zero, path, 2, 2000, out result) != IntPtr.Zero && result != IntPtr.Zero; } }'
$approved=Join-Path $testRoot 'approved';$null=New-Item -ItemType Directory -Path $approved -Force
[IO.File]::WriteAllText((Join-Path $approved 'source.txt'),('Owned AI plan source '+[char]0x4F60+[char]0x597D),(New-Object Text.UTF8Encoding($false)))
function Choose-OwnedFolder {
    Invoke-Id 'CommandChooseFolder'
    $pickerCondition=[Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:process.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window))
    Wait-Until {
        $modalCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window)
        $modals=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$modalCondition)
        foreach($candidate in $modals) {
            if($candidate.Current.NativeWindowHandle -ne 0) {
                $dialogHandle=[JXAiPlanDialogs]::GetAncestor([IntPtr]::new($candidate.Current.NativeWindowHandle),2)
                if($dialogHandle -ne $script:handle -and $dialogHandle -ne [IntPtr]::Zero) {
                    $script:picker=[Windows.Automation.AutomationElement]::FromHandle($dialogHandle); return $true
                }
            }
        }
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pickerCondition)
        foreach($candidate in $windows) { if($candidate.Current.NativeWindowHandle -ne $script:handle.ToInt32()){ $script:picker=$candidate; return $true } }
        return $false
    } 'The folder picker did not appear as an owned app window.'
    $pickerHandle=[IntPtr]::new($script:picker.Current.NativeWindowHandle)
    [uint32]$pickerProcess=0;[JXAiPlanDialogs]::GetWindowThreadProcessId($pickerHandle,[ref]$pickerProcess)|Out-Null
    $owner=$pickerHandle;$owned=$false
    for($depth=0;$depth -lt 12 -and $owner -ne [IntPtr]::Zero;$depth++){if($owner -eq $script:handle){$owned=$true;break};$owner=[JXAiPlanDialogs]::GetWindow($owner,4)}
    if($pickerProcess -ne $script:process.Id -or -not $owned){throw 'The picker owner chain does not reach the exact spawned main window.'}
    $native=New-Object 'Collections.Generic.List[object]'
    $visitor=[JXAiPlanDialogs+Visitor]{param($window,$state)
        $class=New-Object Text.StringBuilder 256
        [JXAiPlanDialogs]::GetClassName($window,$class,$class.Capacity) | Out-Null
        $native.Add([pscustomobject]@{Id=[JXAiPlanDialogs]::GetDlgCtrlID($window);Class=$class.ToString();Handle=$window})
        return $true
    }
    [JXAiPlanDialogs]::EnumChildWindows($pickerHandle,$visitor,[IntPtr]::Zero) | Out-Null
    $entry=@($native | Where-Object {$_.Id -eq 1152 -and $_.Class -eq 'Edit'})
    $select=@($native | Where-Object {$_.Id -eq 1 -and $_.Class -eq 'Button'})
    if($entry.Count -ne 1 -or $select.Count -ne 1){throw 'Native folder controls were missing or ambiguous.'}
    foreach($control in @($entry[0],$select[0])) {
        [uint32]$controlProcess=0
        [JXAiPlanDialogs]::GetWindowThreadProcessId($control.Handle,[ref]$controlProcess) | Out-Null
        if($controlProcess -ne $script:process.Id -or [JXAiPlanDialogs]::GetAncestor($control.Handle,2) -ne $pickerHandle){throw 'Picker control escaped the own-app dialog.'}
    }
    if(-not [JXAiPlanDialogs]::SetFolder($entry[0].Handle,$approved)){throw 'Native folder-name input did not accept the test-owned path.'}
    if(-not [JXAiPlanDialogs]::PostMessageW($select[0].Handle,245,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Native folder selection could not be submitted.'}
    Wait-Until {(Find-Id 'CommandRoot').Current.Name -eq $approved} 'The explicitly selected folder was not applied.'
    $script:picker=$null
}
function Expand-Suggestions {
 $pattern=[Windows.Automation.ExpandCollapsePattern](Find-Id 'ChatSuggestions').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
 if($pattern.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded){$null=Reveal-Id 'ChatSuggestions';$pattern.Expand()}
}
function Resume-ExplicitPlanReview {
 if((Find-Id 'CommandPlanResume').Current.IsEnabled){Invoke-Id 'CommandPlanResume';if((Find-Id 'CommandReview').Current.IsEnabled){throw 'Resume restored an old approval.'}}
}
function Get-CommandStatus { return (Find-Id 'CommandStatus').Current.Name }
try {
 Start-App;Expand-Suggestions
 if((Toggle-State 'ChatPlanMode') -ne [Windows.Automation.ToggleState]::Off -or (Toggle-State 'ChatOfferCommands') -ne [Windows.Automation.ToggleState]::Off -or $server.RequestCount -ne 0){throw 'AI plan consent did not start independently off.'}
 $checks.Add('Native plan mode and offered-action consent default off; startup sends no provider request or action.')
 $stage='explicit test-only folder scope';Select-Navigation 'CommandsNavigation'
 Toggle-Id 'CommandAllowFiles';Choose-OwnedFolder
 if((Find-Id 'CommandRoot').Current.Name -cne $approved){throw 'The approved folder scope differs from the owned fixture.'}
 $checks.Add('Actual native folder picker explicitly selects only the owned fixture root with exact process/control/owner-chain checks.')
 $stage='bounded model proposal';Select-Navigation 'ConversationNavigation';Expand-Suggestions
 Toggle-Id 'ChatOfferCommands';Toggle-Id 'ChatPlanMode'
 $goal='Create created-by-ai-plan, then copy source.txt to created-by-ai-plan/copy.txt.'
 Set-Value 'ChatInput' $goal;Invoke-Id 'ChatSend'
 Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'An ordered task plan is ready*'} 'The bounded AI plan did not publish.' 30000
 if($server.RequestCount -ne 1){throw 'Plan generation made an unexpected request count.'}
 $sent=$server.Requests[0]|ConvertFrom-Json
 if(@($sent.tools).Count -ne 1 -or $sent.tools[0].function.name -cne 'jx_propose_task_plan' -or $server.Requests[0].Contains($approved)){throw 'Plan schema disclosure leaked a folder root or offered other tools.'}
 if(Test-Path -LiteralPath (Join-Path $approved 'created-by-ai-plan')){throw 'Model proposal executed before any review.'}
 Invoke-Id 'ChatReviewPlan'
 Wait-Until {(Find-Id 'CommandPlanState').Current.Name -like '*0 of 2 steps verified*'} 'The plan did not import for inspection.'
 $steps=(Find-Id 'CommandPlanSteps').Current.Name
 if((Find-Id 'CommandPlanOriginalRequest').Current.Name -cne $goal -or -not $steps.Contains('created-by-ai-plan/copy.txt') -or -not $steps.Contains('Dependency: steps 1 through 1 must all be Verified')){throw 'Whole-plan inspection omitted original goal, typed inputs or dependency.'}
 if((Find-Id 'CommandPrepare').Current.IsEnabled){throw 'Plan import made an action directly executable.'}
 if($VisualOnly){$null=Reveal-Id 'CommandPlanOriginalRequest';Capture-Window 'ai-plan-overview.png';$stage='visual-only overview shutdown';Stop-App;$report.Success=$true;return}
 $checks.Add('One plan-only loopback request produces two inspectable ordered typed steps, original-goal provenance and strict verified dependencies; import executes nothing.')
 $stage='exact first-step native preview';Resume-ExplicitPlanReview;Invoke-Id 'CommandPlanNext'
 if((Find-Id 'CommandAddRoutine').Current.IsEnabled){throw 'AI plan provenance could be laundered into a manual routine.'}
 Resume-ExplicitPlanReview;Invoke-Id 'CommandPrepare';Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'First exact native preview unavailable.'
 Invoke-Id 'CommandReview';Start-Sleep -Milliseconds 200;Dialog-Action 'Cancel'
 if(Test-Path -LiteralPath (Join-Path $approved 'created-by-ai-plan')){throw 'Cancel created the planned folder.'}
 $checks.Add('First step retains AI origin, cannot enter a manual routine and needs a separate exact native disclosure; actual Cancel makes no filesystem change.')
 if(-not $VisualOnly){
  $stage='first independently approved action';Resume-ExplicitPlanReview;Invoke-Id 'CommandPrepare';Invoke-Id 'CommandReview';Dialog-Action 'Approve and run'
  Wait-Until {(Find-Id 'CommandPlanState').Current.Name -like '*1 of 2 steps verified*'} 'First action did not independently verify.'
  if(-not (Test-Path -LiteralPath (Join-Path $approved 'created-by-ai-plan') -PathType Container) -or (Test-Path -LiteralPath (Join-Path $approved 'created-by-ai-plan/copy.txt'))){throw 'Verified first-step state or no-automatic-next behavior contradicts the filesystem.'}
  if((Find-Id 'CommandPrepare').Current.IsEnabled -or $server.RequestCount -ne 1){throw 'First result authorized another dispatch or was uploaded.'}
  $checks.Add('First actual approved broker action creates the owned directory and verifies it; no dependent copy, approval reuse, automatic next dispatch or result upload.')
  $stage='second independently approved action';Resume-ExplicitPlanReview;Invoke-Id 'CommandPlanNext';Resume-ExplicitPlanReview;Invoke-Id 'CommandPrepare';Invoke-Id 'CommandReview';Dialog-Action 'Approve and run'
  Wait-Until {(Find-Id 'CommandPlanState').Current.Name -like '*Completed*2 of 2 steps verified*'} 'Second action did not independently verify.'
  $sourceHash=(Get-FileHash -LiteralPath (Join-Path $approved 'source.txt') -Algorithm SHA256).Hash
  $copyHash=(Get-FileHash -LiteralPath (Join-Path $approved 'created-by-ai-plan/copy.txt') -Algorithm SHA256).Hash
  if($sourceHash -cne $copyHash -or (Find-Id 'CommandPlanNext').Current.IsEnabled -or (Find-Id 'CommandPrepare').Current.IsEnabled -or $server.RequestCount -ne 1){throw 'Completed plan data, terminal state or no-upload boundary failed.'}
  $report['SourceAndCopySha256']=$copyHash;$null=Reveal-Id 'CommandPlanState';Capture-Window 'ai-plan-verified.png'
  $checks.Add('Second exact fresh native approval copies only the owned file; actual SHA256 matches, both steps are Verified and terminal controls cannot replay it. Results remain local.')
  $stage='ordinary follow-up excludes plan and effects';Select-Navigation 'ConversationNavigation';Expand-Suggestions;Toggle-Id 'ChatOfferCommands';Set-Value 'ChatInput' 'Owned unrelated follow-up';Invoke-Id 'ChatSend'
  Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'Response complete. No Windows action*'} 'Ordinary follow-up failed.'
  if($server.RequestCount -ne 2 -or $server.Requests[1].Contains('created-by-ai-plan') -or $server.Requests[1].Contains($copyHash) -or $server.Requests[1].Contains('Owned AI plan source')){throw 'Plan provenance or local results entered a later provider request.'}
  $checks.Add('Actual ordinary follow-up HTTP request contains neither prior plan proposal/original goal nor file content/hash/results.')
  $stage='restart defaults';Stop-App;Start-App;Expand-Suggestions
  if((Toggle-State 'ChatPlanMode') -ne [Windows.Automation.ToggleState]::Off -or (Toggle-State 'ChatOfferCommands') -ne [Windows.Automation.ToggleState]::Off -or $server.RequestCount -ne 2){throw 'Restart restored plan consent or made an automatic request.'}
  $checks.Add('Restart restores no AI plan mode, action-offer consent, approval or automatic request.')
 }
 $stage='normal shutdown';Stop-App;$report.Success=$true
} catch {$report.Error=$_.Exception.ToString();if($script:process -and -not $script:process.HasExited){try{$report['NativeStatus']=Get-CommandStatus;$report['PlanState']=(Find-Id 'CommandPlanState').Current.Name}catch{}}}
finally {
 if($script:process){try{Stop-App}catch{$report.Success=$false;$report['CleanupError']=$_.Exception.ToString();if(-not $script:process.HasExited){$script:process.Kill();$script:process.WaitForExit(5000)|Out-Null};$script:process.Dispose();$script:process=$null}}
 $report.Checks=@($checks.ToArray());$report.RequestCount=$server.RequestCount;$report['LastStage']=$stage;$report['LastOperation']=$script:lastOperation;if($server.Failure){$report['FixtureFailure']=$server.Failure;$report.Success=$false};$server.Dispose()
 $report|ConvertTo-Json -Depth 7|Set-Content -LiteralPath (Join-Path $testRoot 'ai-task-plan-ui.json') -Encoding UTF8
}
if(-not $report.Success){exit 1}
