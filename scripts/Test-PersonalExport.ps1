param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[string]$SeedEvidenceDirectory,[ValidateSet('Save','Cancel','ShutdownExport','ShutdownImport')][string]$Mode='Save',[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/personal-export-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Personal-export QA must stay within its owned evidence root.'}
if(-not $ApplicationDirectory){throw 'Supply a coherent native application publish directory.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXPersonalExportWindow {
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
 if(-not $SeedEvidenceDirectory){throw 'Supply an owned committed import fixture; no user data is reused.'}
 $arguments+=@('-Mode',$Mode,'-SeedEvidenceDirectory',('"'+[IO.Path]::GetFullPath($SeedEvidenceDirectory)+'"'))
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 try {
  if(-not $workerProcess.WaitForExit(240000)){
    & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null
    $checkpoint=Join-Path $testRoot 'checkpoint.json';$last=if(Test-Path -LiteralPath $checkpoint){Get-Content -LiteralPath $checkpoint -Raw|ConvertFrom-Json}else{$null}
    @{Success=$false;TimedOut=$true;KilledOnlyOwnedWorkerTree=$true;LastCheckpoint=$last;Error='Native UIA worker exceeded its watchdog. No normal-exit or execution-success claim.'}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $testRoot 'personal-export-ui.json') -Encoding UTF8
    throw ('Owned Personal-export QA worker timed out: '+$testRoot)
   }
  $reportPath=Join-Path $testRoot 'personal-export-ui.json'
  if(-not (Test-Path -LiteralPath $reportPath)){throw ('Native QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8|ConvertFrom-Json
  [uint32]$exitCode=259;$known=[JXPersonalExportWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('Personal-export native QA not accepted: '+$reportPath)}
 }finally{$workerProcess.Dispose()}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -Path (Join-Path $PSScriptRoot 'Support/OwnedWindowStateTrace.cs')
$script:windowTrace=$null;$script:launchNumber=0
$seedRoot=[IO.Path]::GetFullPath($SeedEvidenceDirectory)
$seedScope=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/personal-import-ui'))+[IO.Path]::DirectorySeparatorChar
if(-not $seedRoot.StartsWith($seedScope,[StringComparison]::OrdinalIgnoreCase)){throw 'Seed must remain within owned personal-import evidence.'}
foreach($path in @($seedRoot,(Join-Path $seedRoot 'data'),(Join-Path $seedRoot 'data/personal.db'),(Join-Path $seedRoot 'owned-import.json'),(Join-Path $seedRoot 'personal-import-ui.json'))){if((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Do not reuse a reparse-path fixture.'}}
$seedReport=Get-Content -LiteralPath (Join-Path $seedRoot 'personal-import-ui.json') -Raw -Encoding UTF8|ConvertFrom-Json
if($seedReport.NativeCommitReported -ne $true -or $seedReport.ProviderConfigured -ne $false -or @($seedReport.AppExits).Count -ne 1 -or $seedReport.AppExits[0] -ne 0){throw 'Seed must establish an owned committed record, disabled provider and normal prior exit.'}
$seedSource=Join-Path $seedRoot 'owned-import.json'
if((Get-FileHash -LiteralPath $seedSource -Algorithm SHA256).Hash -cne $seedReport.SourceOriginalSha256){throw 'Owned fixture source hash changed.'}
$seedDocument=Get-Content -LiteralPath $seedSource -Raw -Encoding UTF8|ConvertFrom-Json
if($seedDocument.Format -cne 'JXAssistant.Personal' -or $seedDocument.Kind -cne 'Memory' -or @($seedDocument.Entries).Count -ne 1){throw 'Expected one owned imported note.'}
$expected=$seedDocument.Entries[0]
$data=Join-Path $testRoot 'data';$null=New-Item -ItemType Directory -Path $data -Force
$sourceDatabase=Join-Path $seedRoot 'data/personal.db';$sourceDatabaseHash=(Get-FileHash -LiteralPath $sourceDatabase -Algorithm SHA256).Hash
$inputStream=[IO.File]::Open($sourceDatabase,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try{$outputStream=[IO.File]::Open((Join-Path $data 'personal.db'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None);try{$inputStream.CopyTo($outputStream)}finally{$outputStream.Dispose()}}finally{$inputStream.Dispose()}
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
@{BaseUrl='http://127.0.0.1:9/v1/';Model='owned-disabled-export-qa';Enabled=$false;Streaming=$true;MaxContextCharacters=24000;MaxRetries=0}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
$script:process=$null;$script:handle=[IntPtr]::Zero;$script:ui=$null;$script:appHandle=[IntPtr]::Zero
$checks=New-Object 'Collections.Generic.List[string]';$stage='startup'
$report=[ordered]@{Success=$false;Theme=$Theme;Mode=$Mode;EvidenceDirectory=$testRoot;Checks=@();ProviderConfigured=$false;AppExits=@();Error=$null;Limitation='Owned seeded protected note, native picker and application controls only. Provider disabled. No private files, clipboard/audio, Windows 11 hardware, shell tray gesture or Narrator acceptance.'}
function Save-QAProgress([string]$Operation){
 if($script:windowTrace){$script:windowTrace.Mark($Operation)}
 $progress=[ordered]@{Stage=$stage;Operation=$Operation;ProviderConfigured=$false;CompletedChecks=$checks.Count;UpdatedUtc=[DateTime]::UtcNow.ToString('o')}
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
 [uint32]$owner=0;[JXPersonalExportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXPersonalExportWindow]::IsIconic($script:handle) -or -not [JXPersonalExportWindow]::IsWindowVisible($script:handle)){
  if($script:windowTrace){$script:windowTrace.Mark('Restore owned window: '+$script:lastOperation)}
  [JXPersonalExportWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXPersonalExportWindow]::IsIconic($script:handle) -and [JXPersonalExportWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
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
 if(-not [JXPersonalExportWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXPersonalExportWindow+Rect
 if(-not [JXPersonalExportWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXPersonalExportWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXPersonalExportWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Activate-OwnedWindow {
 Own-Window
 if($script:windowTrace){$script:windowTrace.Mark('Explicit owned-window activation: '+$script:lastOperation)}
 [JXPersonalExportWindow]::SetForegroundWindow($script:handle)|Out-Null
 Wait-Until {[JXPersonalExportWindow]::GetForegroundWindow() -eq $script:handle} 'The owned main window did not become foreground; no control invoked.' 3000
}
function Focus-Element($Element){
 if($Element.Current.ProcessId -ne $script:process.Id){throw 'Refusing to focus outside the spawned application.'}
 Activate-OwnedWindow
 if($Element.Current.IsKeyboardFocusable){$Element.SetFocus();Wait-Until {$Element.Current.HasKeyboardFocus} 'Owned control could not receive focus.' 3000}
}
function Invoke-Element($Element){$script:lastOperation='Invoke '+$Element.Current.AutomationId;Activate-OwnedWindow;if($Element.Current.ProcessId -ne $script:process.Id -or $Element.Current.IsOffscreen -or -not $Element.Current.IsEnabled){throw ('Owned action is unavailable: '+$Element.Current.AutomationId)};if([JXPersonalExportWindow]::GetForegroundWindow() -ne $script:handle){throw ('The exact owned main window is not foreground for native invocation: '+$Element.Current.AutomationId)};([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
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
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;if($script:handle -eq [IntPtr]::Zero){return $false};$name=New-Object Text.StringBuilder 128;[uint32]$owner=0;[JXPersonalExportWindow]::GetWindowText($script:handle,$name,128)|Out-Null;[JXPersonalExportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null;return $owner -eq $script:process.Id -and $name.ToString() -ceq 'JX Assistant'} 'Exact native app window did not appear.' 30000
 $script:launchNumber++;$script:windowTrace=[OwnedWindowStateTrace]::new($script:handle,[uint32]$script:process.Id,(Join-Path $testRoot ('owned-window-state-'+$script:launchNumber+'.csv')))
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle);Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 if(-not [JXPersonalExportWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),[Math]::Min(900,$screen.Width-40),[Math]::Min(760,$screen.Height-40),68)){throw 'Owned window sizing failed.'}
 Select-Navigation 'PersonalNavigation'
 Wait-Until {(Find-Id 'PersonalExport').Current.IsEnabled} 'Protected personal storage did not initialize.'
}
function Stop-App {
 if($null -eq $script:process){return}
 if(-not $script:process.HasExited){
  Own-Window;[uint32]$owner=0;[JXPersonalExportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
  if($owner -ne $script:process.Id){throw 'Owned process/window identity mismatch before shutdown.'}
  if(-not [JXPersonalExportWindow]::PostMessage($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned close request could not be posted.'}
  if(-not $script:process.WaitForExit(15000)){throw 'Native app did not close, including pending disclosure cleanup.'}
 }
 [uint32]$code=259;if(-not [JXPersonalExportWindow]::GetExitCodeProcess($script:appHandle,[ref]$code)){throw 'Native application exit could not be read.'}
 $report.AppExits+=@($code);if($code -ne 0){throw ('Native application exit was nonzero: '+$code)}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $script:process.Dispose();$script:process=$null
}


function Select-NoteKind {
 Invoke-Id 'PersonalNew'
 Wait-Until {
  $combo=Find-Id 'PersonalKind'
  $selection=[Windows.Automation.SelectionPattern]$combo.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
  $selected=@($selection.Current.GetSelection())
  if($selected.Count -ne 1 -or $selected[0].Current.ProcessId -ne $script:process.Id -or $selected[0].Current.Name -cne 'Personal notes'){return $false}
  $item=[Windows.Automation.SelectionItemPattern]$selected[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
  $container=$item.Current.SelectionContainer
  return $null -ne $container -and (($container.GetRuntimeId()-join ':') -ceq ($combo.GetRuntimeId()-join ':'))
 } 'Existing New note action did not select the exact owned personal-note kind.'
 $report['NotesSelectionRoute']='Existing native New note action; unsaved empty draft only, no note save or permission approval.'
}


Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXExportDialogs {
 public delegate bool Visitor(IntPtr window, IntPtr state);
 [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr window, Visitor visitor, IntPtr state);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
 [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint relation);
 [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags);
 [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr window);
 [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder value,int count);
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window,uint message,IntPtr parameter,StringBuilder text,uint flags,uint timeout,out IntPtr result);
 public static string ReadFilename(IntPtr window) { var text = new StringBuilder(4096); IntPtr result; if (SendMessageTimeoutW(window,13,new IntPtr(text.Capacity),text,2,2000,out result) == IntPtr.Zero) throw new TimeoutException("Owned native filename readback timed out."); return text.ToString(); }
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window,uint message,IntPtr parameter,string text,uint flags,uint timeout,out IntPtr result);
 [DllImport("user32.dll",SetLastError=true)] public static extern bool PostMessageW(IntPtr window,uint message,IntPtr parameter,IntPtr data);
 public static bool SetFilename(IntPtr window,string value){IntPtr result;return SendMessageTimeoutW(window,12,IntPtr.Zero,value,2,2000,out result)!=IntPtr.Zero && result!=IntPtr.Zero;}
}
'@
function Find-OwnedPicker {
 $pickerFilter=[Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:process.Id),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window))
 Wait-Until {
  $candidates=New-Object 'Collections.Generic.List[object]'
  foreach($candidate in $script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$pickerFilter)){$candidates.Add($candidate)}
  foreach($candidate in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pickerFilter)){$candidates.Add($candidate)}
  $identities=New-Object 'Collections.Generic.HashSet[long]';$metadata=New-Object 'Collections.Generic.List[object]'
  $script:pickerHandle=[IntPtr]::Zero
  foreach($candidate in $candidates){
   $native=[IntPtr]::new($candidate.Current.NativeWindowHandle);if($native -eq [IntPtr]::Zero){continue}
   $handle=[JXExportDialogs]::GetAncestor($native,2);if($handle -eq $script:handle -or $handle -eq [IntPtr]::Zero -or -not $identities.Add($handle.ToInt64())){continue}
   $owner=$handle;$owned=$false
   for($depth=0;$depth -lt 12 -and $owner -ne [IntPtr]::Zero;$depth++){if($owner -eq $script:handle){$owned=$true;break};$owner=[JXExportDialogs]::GetWindow($owner,4)}
   [uint32]$ownerProcess=0;[JXExportDialogs]::GetWindowThreadProcessId($handle,[ref]$ownerProcess)|Out-Null
   $visible=[JXExportDialogs]::IsWindowVisible($handle)
   $metadata.Add([pscustomobject]@{ExactProcess=($ownerProcess -eq $script:process.Id);ExactOwnerChain=$owned;Visible=$visible})
   if($owned -and $ownerProcess -eq $script:process.Id -and $visible){if($script:pickerHandle -ne [IntPtr]::Zero){throw 'Ambiguous owned picker windows.'};$script:pickerHandle=$handle}
  }
  $metadata|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'picker-discovery.json') -Encoding UTF8
  return $script:pickerHandle -ne [IntPtr]::Zero
 } 'Native picker with exact spawned PID and main-window owner chain did not appear.'
 $script:pickerControls=New-Object 'Collections.Generic.List[object]'
 $visitor=[JXExportDialogs+Visitor]{param($window,$state)
  $class=New-Object Text.StringBuilder 256;[JXExportDialogs]::GetClassName($window,$class,$class.Capacity)|Out-Null
  $script:pickerControls.Add([pscustomobject]@{Id=[JXExportDialogs]::GetDlgCtrlID($window);Class=$class.ToString();Handle=$window});return $true
 }
 [JXExportDialogs]::EnumChildWindows($script:pickerHandle,$visitor,[IntPtr]::Zero)|Out-Null
 $script:pickerControls|Select-Object Id,Class|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'picker-controls.json') -Encoding UTF8
}
function Owned-PickerControl([int]$Id,[string]$Class){
 $matches=@($script:pickerControls|Where-Object{$_.Id -eq $Id -and $_.Class -ceq $Class})
 if($matches.Count -ne 1){throw 'Missing or ambiguous own-picker native control.'}
 [uint32]$owner=0;[JXExportDialogs]::GetWindowThreadProcessId($matches[0].Handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id -or [JXExportDialogs]::GetAncestor($matches[0].Handle,2) -ne $script:pickerHandle){throw 'Native control escaped its exact owned picker.'}
 return $matches[0].Handle
}
function Exit-WithPendingPicker {
 [uint32]$owner=0;[JXExportDialogs]::GetWindowThreadProcessId($script:pickerHandle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id -or -not [JXExportDialogs]::IsWindowVisible($script:pickerHandle)){throw 'Exact native picker is not pending; shutdown not requested.'}
 $ancestor=$script:pickerHandle;$owned=$false
 for($depth=0;$depth -lt 12 -and $ancestor -ne [IntPtr]::Zero;$depth++){if($ancestor -eq $script:handle){$owned=$true;break};$ancestor=[JXExportDialogs]::GetWindow($ancestor,4)}
 [JXExportDialogs]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if(-not $owned -or $owner -ne $script:process.Id){throw 'Pending-picker/main ownership changed; shutdown not requested.'}
 $report['PendingNativePickerVerifiedBeforeClose']=$true;$report['NativeTrayCallbackInjected']=$false;$report['ShellTrayGestureVerified']=$false
 if(-not [JXExportDialogs]::PostMessageW($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Exact owned native close request could not be queued.'}
 if(-not $script:process.WaitForExit(15000)){throw 'Product did not exit normally after exact native main-window close with its picker pending.'}
 [uint32]$code=259;if(-not [JXPersonalExportWindow]::GetExitCodeProcess($script:appHandle,[ref]$code) -or $code -ne 0){throw 'Pending-picker exit was not code zero.'}
 if([JXExportDialogs]::IsWindow($script:pickerHandle)){throw 'Actual picker remained after product shutdown.'}
 $report.AppExits+=@($code);$report['ExitWhileNativePickerPendingVerified']=$true
 $report['NativeShutdownRoute']='WM_CLOSE posted only to the exact owned main HWND, through existing OnClosing/ShutdownAsync; no shell gesture, menu input, test hook or forced kill.'
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null};$script:process.Dispose();$script:process=$null
}
$exportPath=Join-Path $testRoot 'owned-export.json'
$report['SeedEvidenceDirectory']=$seedRoot;$report['SeedSourceSha256']=$seedReport.SourceOriginalSha256;$report['NativeExportPickerVerified']=$false;$report['NativeCancelVerified']=$false;$script:pickerHandle=[IntPtr]::Zero
try {
 $stage='owned protected fixture startup';Start-App;Select-NoteKind
 $checks.Add('A fresh isolated app instance reads a copy of the prior owned protected record under the same Windows account; provider remains disabled and no import approval is replayed.')
 $stage='native disclosure and pending picker'
 if($Mode -eq 'ShutdownImport'){Invoke-Id 'PersonalImport'}else{Invoke-Id 'PersonalExport';Capture-Window 'export-disclosure.png';Dialog-Action 'Choose export file'}
 Find-OwnedPicker
 if(Test-Path -LiteralPath $exportPath){throw 'Export appeared before native file selection.'}
 $checks.Add('Actual native picker is visible with exact spawned PID and a verified owner chain; no destination file exists before selection.')
 if($Mode -like 'Shutdown*'){
  $stage='existing native window close with picker pending';Exit-WithPendingPicker
  if(Test-Path -LiteralPath $exportPath){throw 'Closing a pending picker wrote a file.'}
  $checks.Add('The exact owned main-window close route cancels the actual pending picker/task and exits normally with no export. No forced kill, synthetic menu input or shell icon gesture is used.')
 }elseif($Mode -eq 'Cancel'){
  $stage='native picker Cancel';$cancel=Owned-PickerControl 2 'Button'
  if(-not [JXExportDialogs]::PostMessageW($cancel,245,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned native Cancel could not be submitted.'}
  Wait-Until {(Find-Id 'PersonalStatus').Current.Name -like 'Export cancelled*'} 'Native picker Cancel did not return without writing.'
  if(Test-Path -LiteralPath $exportPath){throw 'Native picker Cancel created an export.'}
  $report.NativeCancelVerified=$true;$checks.Add('Actual native Save picker Cancel returns without choosing or writing any destination.');Stop-App
 }else{
  $stage='exact native filename and Save'
  $entry=@($script:pickerControls|Where-Object{$_.Id -eq 1152 -and $_.Class -ceq 'Edit'})
  if($entry.Count -eq 0){$entry=@($script:pickerControls|Where-Object{$_.Id -eq 1001 -and $_.Class -ceq 'Edit'})}
  if($entry.Count -ne 1){throw 'Exact native filename edit is unavailable or ambiguous; no key input.'}
  $filename=Owned-PickerControl $entry[0].Id 'Edit';$save=Owned-PickerControl 1 'Button'
  $parentClass=New-Object Text.StringBuilder 256;[JXExportDialogs]::GetClassName([JXExportDialogs]::GetParent($filename),$parentClass,$parentClass.Capacity)|Out-Null
  $suggested=[JXExportDialogs]::ReadFilename($filename)
  $report['NativeFilenameParentClass']=$parentClass.ToString();$report['NativeSuggestedNameVerified']=($suggested -cin @('jx-personal-export','jx-personal-export.json'))
  if($parentClass.ToString() -cne 'ComboBox' -or -not $report.NativeSuggestedNameVerified){throw 'Native filename identity or suggested default did not match; nothing changed.'}
  $report['NativeFilenameControlId']=$entry[0].Id
  if(-not [JXExportDialogs]::SetFilename($filename,$exportPath)){throw 'Native filename input did not accept the exact owned target.'}
  $readback=[JXExportDialogs]::ReadFilename($filename)
  if($readback -cne $exportPath){throw 'Native filename readback differs; Save not invoked.'}
  if(-not [JXExportDialogs]::PostMessageW($save,245,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Native Save could not be submitted.'}
  Wait-Until {(Test-Path -LiteralPath $exportPath) -and (Find-Id 'PersonalStatus').Current.Name -like 'Plaintext JSON export written*'} 'Owned selected-file export was not written and reported.'
  $json=Get-Content -LiteralPath $exportPath -Raw -Encoding UTF8|ConvertFrom-Json
  if($json.Format -cne 'JXAssistant.Personal' -or $json.Version -ne 2 -or $json.Kind -cne 'Memory' -or @($json.Entries).Count -ne 1){throw 'Native export envelope differs.'}
  $item=$json.Entries[0]
  if($item.Title -cne $expected.Title -or $item.Text -cne $expected.Text -or $item.Kind -ne 1 -or $item.Origin -ne 1 -or $item.Revision -ne 1 -or [guid]$item.Id -eq [guid]::Empty -or [guid]$item.Id -eq [guid]$expected.Id -or [DateTimeOffset]$item.CreatedUtc -ne [DateTimeOffset]$expected.CreatedUtc -or [DateTimeOffset]$item.ModifiedUtc -ne [DateTimeOffset]$expected.ModifiedUtc){throw 'Exact Unicode/content/provenance/timestamps in native export differ.'}
  if(@(Get-ChildItem -LiteralPath $testRoot -File -Filter '*.jx-export.tmp').Count){throw 'Export left a temporary plaintext file.'}
  $report.NativeExportPickerVerified=$true;$report['ExportSha256']=(Get-FileHash -LiteralPath $exportPath -Algorithm SHA256).Hash
  $checks.Add('Actual native Save receives the exact owned filename and writes one complete Unicode version-2 record with imported provenance, original age and no temporary file; no source/import replay was needed.')
  Capture-Window 'export-written.png';Stop-App
 }
 if((Get-FileHash -LiteralPath $sourceDatabase -Algorithm SHA256).Hash -cne $sourceDatabaseHash -or (Get-FileHash -LiteralPath $seedSource -Algorithm SHA256).Hash -cne $seedReport.SourceOriginalSha256){throw 'QA modified the prior fixture instead of its isolated copy.'}
 $report.Success=$true
}catch{$report.Error=$_.Exception.GetType().FullName+': '+$_.Exception.Message;throw}
finally{
 try{if($script:process){Stop-App}}catch{$report['CleanupError']=$_.Exception.GetType().FullName+': '+$_.Exception.Message;$report.Success=$false}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $report['LastStage']=$stage;$report['LastOperation']=$script:lastOperation;$report.Checks=$checks.ToArray()
 $report|ConvertTo-Json -Depth 7|Set-Content -LiteralPath (Join-Path $testRoot 'personal-export-ui.json') -Encoding UTF8
}
