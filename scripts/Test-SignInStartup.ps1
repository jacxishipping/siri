param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[ValidateSet('Workflow','VisualOnly')][string]$Mode='Workflow',[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/startup-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Startup QA must stay within its owned evidence root.'}
if(-not $ApplicationDirectory){throw 'Supply a coherent native application publish directory.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXStartupWindow {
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
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;
public sealed class JXStartupSlotValue { public bool Exists; public string Command; }
public static class JXStartupSlot {
 private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
 private const string ValueName = "JXAssistant";
 [DllImport("advapi32.dll",EntryPoint="RegQueryValueExW",CharSet=CharSet.Unicode)] private static extern int Query(IntPtr key,string name,int reserved,out uint type,[Out] byte[] data,ref uint size);
 public static JXStartupSlotValue Read() {
  using(var key=Registry.CurrentUser.OpenSubKey(KeyPath,false)) {
   if(key==null)return new JXStartupSlotValue{Exists=false};
   uint size=0,type;var error=Query(key.Handle.DangerousGetHandle(),ValueName,0,out type,null,ref size);
   if(error==2)return new JXStartupSlotValue{Exists=false};
   if(error!=0)throw new System.ComponentModel.Win32Exception(error);
   var unknown=new JXStartupSlotValue{Exists=true};
   if(type!=1||size<2||size>522||size%2!=0)return unknown;
   var bytes=new byte[size];var capacity=size;error=Query(key.Handle.DangerousGetHandle(),ValueName,0,out type,bytes,ref capacity);
   if(error!=0||type!=1||capacity!=size||bytes[bytes.Length-1]!=0||bytes[bytes.Length-2]!=0)return unknown;
   try { var text=new UnicodeEncoding(false,false,true).GetString(bytes,0,bytes.Length-2);foreach(var value in text)if(char.IsControl(value))return unknown;return new JXStartupSlotValue{Exists=true,Command=text}; }
   catch(DecoderFallbackException){return unknown;}
  }
 }
 public static bool RemoveExact(string expected) {
  var current=Read();if(!current.Exists)return false;
  if(!string.Equals(current.Command,expected,StringComparison.Ordinal))throw new InvalidOperationException("Nonmatching startup entry left untouched.");
  using(var key=Registry.CurrentUser.OpenSubKey(KeyPath,true)) {
   if(key==null)return false;
   if(!string.Equals(Read().Command,expected,StringComparison.Ordinal))throw new InvalidOperationException("Startup entry changed before owned cleanup; left untouched.");
   key.DeleteValue(ValueName,false);key.Flush();
  }
  if(Read().Exists)throw new InvalidOperationException("Owned startup cleanup absence was not verified.");return true;
 }
}
'@
function Remove-OwnedStartupIfPresent {
 $manifestPath=Join-Path $testRoot 'owned-startup.json'
 if(-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)){return $false}
 $manifest=Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8|ConvertFrom-Json
 $expectedData=[IO.Path]::GetFullPath((Join-Path $testRoot 'data'))
 $expected='"'+$executable+'" --data-dir "'+$expectedData+'"'
 if($manifest.Scope -cne 'JXStartupOwnedQa.v1' -or $manifest.PreexistingSlotAbsent -ne $true -or $manifest.Application -cne $executable -or $manifest.DataDirectory -cne $expectedData -or $manifest.ExpectedCommand -cne $expected){throw 'Owned startup cleanup manifest identity mismatch; no registry entry was touched.'}
 return [JXStartupSlot]::RemoveExact($expected)
}

if(-not $Worker){
 $runner=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
 $arguments=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Theme',$Theme,'-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"'),'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
 $arguments+=@('-Mode',$Mode)
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 try {
  if(-not $workerProcess.WaitForExit(240000)){
    & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null
    $checkpoint=Join-Path $testRoot 'checkpoint.json';$last=if(Test-Path -LiteralPath $checkpoint){Get-Content -LiteralPath $checkpoint -Raw|ConvertFrom-Json}else{$null}
    $removed=Remove-OwnedStartupIfPresent
    @{Success=$false;TimedOut=$true;KilledOnlyOwnedWorkerTree=$true;OwnedStartupSafetyCleanup=$removed;LastCheckpoint=$last;Error='Native UIA worker exceeded its watchdog. No normal-exit, native removal or startup-launch claim.'}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $testRoot 'startup-ui.json') -Encoding UTF8
    throw ('Owned Startup QA worker timed out: '+$testRoot)
   }
  $reportPath=Join-Path $testRoot 'startup-ui.json'
  if(-not (Test-Path -LiteralPath $reportPath)){throw ('Native QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8|ConvertFrom-Json
  [uint32]$exitCode=259;$known=[JXStartupWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('Startup native QA not accepted: '+$reportPath)}
 }finally{try{if(Remove-OwnedStartupIfPresent){throw 'Worker left its owned startup entry; safety cleanup removed it. Native removal acceptance is not established.'}}finally{$workerProcess.Dispose()}}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -Path (Join-Path $PSScriptRoot 'Support/OwnedWindowStateTrace.cs')
$script:windowTrace=$null;$script:launchNumber=0

$data=[IO.Path]::GetFullPath((Join-Path $testRoot 'data'));$null=New-Item -ItemType Directory -Path $data -Force
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
@{BaseUrl='http://127.0.0.1:9/v1/';Model='owned-disabled-startup-qa';Enabled=$false;Streaming=$true;MaxContextCharacters=24000;MaxRetries=0}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
$expectedCommand='"'+$executable+'" --data-dir "'+$data+'"'
if($expectedCommand.Length -gt 260){throw 'Owned startup command exceeds the product limit; no truncation or registration.'}
if([JXStartupSlot]::Read().Exists){throw 'A preexisting JXAssistant startup entry exists. It was not read into evidence, overwritten or removed; no native write test was started.'}
@{Scope='JXStartupOwnedQa.v1';PreexistingSlotAbsent=$true;Application=$executable;DataDirectory=$data;ExpectedCommand=$expectedCommand}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'owned-startup.json') -Encoding UTF8
$script:process=$null;$script:handle=[IntPtr]::Zero;$script:ui=$null;$script:appHandle=[IntPtr]::Zero
$checks=New-Object 'Collections.Generic.List[string]';$stage='startup';$script:lastOperation=$null
$report=[ordered]@{Success=$false;Theme=$Theme;Mode=$Mode;EvidenceDirectory=$testRoot;Checks=@();ProviderConfigured=$false;AppExits=@();NativeRegistrationVerified=$false;NativeRemovalVerified=$false;OwnedStartupSafetyCleanup=$false;ActualSignInLaunchVerified=$false;Windows11Acceptance=$false;Error=$null;Limitation='Owned app/data only and temporary exact current-user startup slot; no real credentials, paid calls, audio, arbitrary startup entries, Task Scheduler, logout/reboot, actual sign-in, Windows 11 or general accessibility certification.'}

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
 [uint32]$owner=0;[JXStartupWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXStartupWindow]::IsIconic($script:handle) -or -not [JXStartupWindow]::IsWindowVisible($script:handle)){
  if($script:windowTrace){$script:windowTrace.Mark('Restore owned window: '+$script:lastOperation)}
  [JXStartupWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXStartupWindow]::IsIconic($script:handle) -and [JXStartupWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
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
 if(-not [JXStartupWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXStartupWindow+Rect
 if(-not [JXStartupWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXStartupWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXStartupWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Activate-OwnedWindow {
 Own-Window
 if($script:windowTrace){$script:windowTrace.Mark('Explicit owned-window activation: '+$script:lastOperation)}
 [JXStartupWindow]::SetForegroundWindow($script:handle)|Out-Null
 Wait-Until {[JXStartupWindow]::GetForegroundWindow() -eq $script:handle} 'The owned main window did not become foreground; no control invoked.' 3000
}
function Focus-Element($Element){
 if($Element.Current.ProcessId -ne $script:process.Id){throw 'Refusing to focus outside the spawned application.'}
 Activate-OwnedWindow
 if($Element.Current.IsKeyboardFocusable){$Element.SetFocus();Wait-Until {$Element.Current.HasKeyboardFocus} 'Owned control could not receive focus.' 3000}
}
function Invoke-Element($Element){$script:lastOperation='Invoke '+$Element.Current.AutomationId;Activate-OwnedWindow;if($Element.Current.ProcessId -ne $script:process.Id -or $Element.Current.IsOffscreen -or -not $Element.Current.IsEnabled){throw ('Owned action is unavailable: '+$Element.Current.AutomationId)};if([JXStartupWindow]::GetForegroundWindow() -ne $script:handle){throw ('The exact owned main window is not foreground for native invocation: '+$Element.Current.AutomationId)};([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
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
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;if($script:handle -eq [IntPtr]::Zero){return $false};$name=New-Object Text.StringBuilder 128;[uint32]$owner=0;[JXStartupWindow]::GetWindowText($script:handle,$name,128)|Out-Null;[JXStartupWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null;return $owner -eq $script:process.Id -and $name.ToString() -ceq 'JX Assistant'} 'Exact native app window did not appear.' 30000
 $script:launchNumber++;$script:windowTrace=[OwnedWindowStateTrace]::new($script:handle,[uint32]$script:process.Id,(Join-Path $testRoot ('owned-window-state-'+$script:launchNumber+'.csv')))
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle);Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 if(-not [JXStartupWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),[Math]::Min(900,$screen.Width-40),[Math]::Min(760,$screen.Height-40),68)){throw 'Owned window sizing failed.'}
 Select-Navigation 'SettingsNavigation'
 Wait-Until {(Find-Id 'StartupRefresh').Current.IsEnabled} 'Native startup settings did not initialize.'
}
function Stop-App {
 if($null -eq $script:process){return}
 if(-not $script:process.HasExited){
  Own-Window;[uint32]$owner=0;[JXStartupWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
  if($owner -ne $script:process.Id){throw 'Owned process/window identity mismatch before shutdown.'}
  if(-not [JXStartupWindow]::PostMessage($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned close request could not be posted.'}
  if(-not $script:process.WaitForExit(15000)){throw 'Native app did not close, including pending disclosure cleanup.'}
 }
 [uint32]$code=259;if(-not [JXStartupWindow]::GetExitCodeProcess($script:appHandle,[ref]$code)){throw 'Native application exit could not be read.'}
 $report.AppExits+=@($code);if($code -ne 0){throw ('Native application exit was nonzero: '+$code)}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $script:process.Dispose();$script:process=$null
}



function Assert-Review([bool]$Register) {
 Wait-Until {$null -ne (Find-Id 'StartupReviewDetails')} 'Native exact-command startup disclosure did not appear.'
 $details=Find-Id 'StartupReviewDetails';$pattern=[Windows.Automation.ValuePattern]$details.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
 if(-not $pattern.Current.IsReadOnly){throw 'Native startup disclosure is not read-only.'}
 $prefix="Current Windows user only. This readable Windows registry entry contains the application/data paths, not credentials. It is outside encrypted-memory retention.
Registry value: HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run\JXAssistant

Exact command:
$expectedCommand

Application:
$executable

Data folder:
$data

"
 $body=if($Register){'Registering opens the ordinary visible JX window at sign-in using this exact local application and data folder. It does not start microphone recording, wake-word listening, AI requests, Windows commands or routine execution. Separately enabled reminders may run while JX is open. Windows Startup apps policy may disable or delay launch. Moving/updating the application does not silently rewrite this entry. This is not a background service, wake-from-sleep task or closed-app reminder scheduler.'}else{'Remove only the matching JXAssistant sign-in entry shown above. This does not close the running app, delete data, remove Windows notifications or change another application''s startup registration.'}
 $line=[string][char]10;$carriage=[string][char]13
 $suffix=$line+$line+'Approval is one-use and expires after two minutes. Current registration is rechecked before applying. Cancellation after a Windows write is not rollback; uncertain changes require a fresh inspection, never an automatic retry.'
 $expected=($prefix+$body+$suffix).Replace(($carriage+$line),$line).Replace($carriage,$line)
 $actual=$pattern.Current.Value.Replace(($carriage+$line),$line).Replace($carriage,$line)
 if($actual -cne $expected){@{ExpectedLength=$expected.Length;ActualLength=$actual.Length;ExactCommandPresent=$actual.Contains($expectedCommand);ReadOnly=$pattern.Current.IsReadOnly}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'review-mismatch.json') -Encoding UTF8;throw 'Complete native startup disclosure differs; no approval invoked.'}
 $report['NativeFullDisclosureVerified']=$true
}
function Refresh-Startup([bool]$Registered) {
 Invoke-Id 'StartupRefresh'
 Wait-Until {(Find-Id 'StartupCommand').Current.Name -ceq $expectedCommand} 'Native startup command does not match exact owned application/data.'
 $button=if($Registered){'StartupRemove'}else{'StartupRegister'}
 Wait-Until {(Find-Id $button).Current.IsEnabled} 'Current native startup state is not ready for the requested review.'
}
try {
 $stage='default inspection and disclosure Cancel';Start-App;Refresh-Startup $false
 if([JXStartupSlot]::Read().Exists){throw 'Inspecting startup changed its registration.'}
 $checks.Add('Default/inspection are read-only; only the exact own application and isolated data command is displayed, provider/tray remain disabled and no startup slot exists.')
 $null=Reveal-Id 'StartupRegister';Capture-Window 'startup-defaults.png'
 Invoke-Id 'StartupRegister';Assert-Review $true;Capture-Window 'startup-review.png';Dialog-Action 'Cancel'
 if([JXStartupSlot]::Read().Exists){throw 'Cancelling native startup disclosure created an entry.'}
 $checks.Add('Actual complete read-only native sign-in disclosure matches every command/path/policy character; native Cancel creates no startup value.')
 if($Mode -eq 'VisualOnly'){Stop-App}
 else {
  $stage='approved native registration';Refresh-Startup $false;Invoke-Id 'StartupRegister';Assert-Review $true;Dialog-Action 'Register sign-in startup'
  Wait-Until {([JXStartupSlot]::Read()).Command -ceq $expectedCommand -and (Find-Id 'StartupRegistrationState').Current.Name -like 'This exact current-user sign-in command is registered*'} 'Native approval did not produce and read back the exact owned Run value.'
  $report.NativeRegistrationVerified=$true;$checks.Add('One separately approved native action creates the exact current-user REG_SZ Run command and product readback verifies it; no automatic microphone/provider/tool/background scheduling permission is granted.')
  Stop-App
  if(([JXStartupSlot]::Read()).Command -cne $expectedCommand){throw 'Closing the app unexpectedly changed its approved sign-in entry.'}
  $stage='restart inspect and removal Cancel';Start-App;Refresh-Startup $true
  $checks.Add('A new isolated app process inspects the same persistent exact sign-in entry without rewriting it; ordinary close is not registration rollback.')
  Invoke-Id 'StartupRemove';Assert-Review $false;Dialog-Action 'Cancel'
  if(([JXStartupSlot]::Read()).Command -cne $expectedCommand){throw 'Cancel on removal changed the owned entry.'}
  $checks.Add('Actual native removal disclosure is exact/read-only; Cancel preserves the same approved startup command without touching another value.')
  $stage='approved native removal';Refresh-Startup $true;Invoke-Id 'StartupRemove';Assert-Review $false;Dialog-Action 'Remove sign-in entry'
  Wait-Until {-not [JXStartupSlot]::Read().Exists -and (Find-Id 'StartupRegistrationState').Current.Name -like 'Not registered:*'} 'Native approval did not remove and verify absence of its matching Run value.'
  $report.NativeRemovalVerified=$true;$checks.Add('Separate native approval removes only the matching current-user entry and verifies absence; no logout/reboot/sign-in delivery, other startup values or Windows-managed StartupApproved state is claimed.')
  $null=Reveal-Id 'StartupRegister';Capture-Window 'startup-removed.png';Stop-App
 }
 if([JXStartupSlot]::Read().Exists){throw 'QA must leave the initially absent startup slot absent.'}
 $report.Success=$true
}catch{$report.Error=$_.Exception.GetType().FullName+': '+$_.Exception.Message;throw}
finally {
 try{if($script:process){Stop-App}}catch{$report['CleanupError']=$_.Exception.GetType().FullName+': '+$_.Exception.Message;$report.Success=$false}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 try{if(Remove-OwnedStartupIfPresent){$report.OwnedStartupSafetyCleanup=$true;$report.Success=$false;$report['CleanupNotice']='Exact owned startup value removed by test safety cleanup, not native product removal acceptance.'}}catch{$report['StartupCleanupError']=$_.Exception.GetType().FullName+': '+$_.Exception.Message;$report.Success=$false}
 $report['LastStage']=$stage;$report['LastOperation']=$script:lastOperation;$report.Checks=$checks.ToArray()
 $report|ConvertTo-Json -Depth 7|Set-Content -LiteralPath (Join-Path $testRoot 'startup-ui.json') -Encoding UTF8
}
