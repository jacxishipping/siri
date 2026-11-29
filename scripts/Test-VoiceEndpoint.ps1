param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts\voice-endpoint-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Voice QA evidence must stay within its owned artifact root.'}
if(-not $ApplicationDirectory){throw 'Supply the directory of a coherently built or published native app.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class JXVoiceEndpointWindow {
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
}
'@
if(-not $Worker){
 $runner=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
 $arguments=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Theme',$Theme,'-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"'),'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 try {
  if(-not $workerProcess.WaitForExit(120000)){& (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null;throw ('Owned voice QA worker timed out: '+$testRoot)}
  $report=Join-Path $testRoot 'voice-endpoint-ui.json'
  if(-not (Test-Path -LiteralPath $report)){throw ('Voice QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $report -Encoding UTF8
  $result=Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
  [uint32]$exitCode=259; $known=[JXVoiceEndpointWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('Voice UI QA not accepted: '+$report)}
 } finally {$workerProcess.Dispose()}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
$data=Join-Path $testRoot 'data'; $null=New-Item -ItemType Directory -Path $data -Force
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
$script:process=$null; $script:handle=[IntPtr]::Zero; $script:ui=$null
$checks=New-Object 'Collections.Generic.List[string]'
$report=[ordered]@{Success=$false;Theme=$Theme;EvidenceDirectory=$testRoot;Checks=@();NativeExitCode=$null;Limitation='Own-window default-off controls only. No microphone, speaker, live wake session, network provider, physical AEC/noise, Windows 11 hardware or Narrator acceptance.';Error=$null}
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
 [uint32]$owner=0;[JXVoiceEndpointWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXVoiceEndpointWindow]::IsIconic($script:handle) -or -not [JXVoiceEndpointWindow]::IsWindowVisible($script:handle)){
  [JXVoiceEndpointWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXVoiceEndpointWindow]::IsIconic($script:handle) -and [JXVoiceEndpointWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
 }
}
function Reveal-Id([string]$Id){
 $scroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
 foreach($percent in @(0,5,10,15,20,25,30,35,40,45,50,55,60,65,70,75,80,85,90,95,100)){
  Own-Window
  if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,$percent);Start-Sleep -Milliseconds 90}
  Own-Window
  $element=Find-Id $Id; $bounds=$element.Current.BoundingRectangle
  $windowBounds=$script:ui.Current.BoundingRectangle
  if(-not $element.Current.IsOffscreen -and $bounds.Top -ge ($windowBounds.Top+120) -and $bounds.Bottom -le ($windowBounds.Top+440)){return $element}
 }
 throw ('Could not reveal own-app control for inspection: '+$Id)
}
function Capture-Window([string]$Name){
 Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 $width=[Math]::Min(900,$screen.Width-40);$height=[Math]::Min(760,$screen.Height-40)
 if(-not [JXVoiceEndpointWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXVoiceEndpointWindow+Rect
 if(-not [JXVoiceEndpointWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXVoiceEndpointWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXVoiceEndpointWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
try {
 $script:process=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
 $nativeHandle=$script:process.Handle
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;$script:handle -ne [IntPtr]::Zero} 'Native app window did not appear.' 30000
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 $width=[Math]::Min(900,$screen.Width-40);$height=[Math]::Min(760,$screen.Height-40)
 if($width -lt 800 -or $height -lt 600){throw 'Available desktop is too small for this native QA layout.'}
 if(-not [JXVoiceEndpointWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Own window could not be positioned.'}
 ([Windows.Automation.SelectionItemPattern](Find-Id 'ConversationNavigation').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
 $expander=[Windows.Automation.ExpandCollapsePattern](Find-Id 'VoiceExpander').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
 $expander.Expand()
 try {Wait-Until {(Find-Id 'VoiceStatus').Current.Name -like 'Inventory refreshed*'} 'Voice inventory did not finish.'}
 catch {
  $voiceStatus='unavailable';try{$voiceStatus=(Find-Id 'VoiceStatus').Current.Name}catch{}
  try{Capture-Window 'voice-inventory-timeout.png'}catch{}
  throw ('Voice inventory did not finish. Visible status: '+$voiceStatus)
 }
 $selection=[Windows.Automation.SelectionPattern](Find-Id 'VoiceMicrophone').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
 if($selection.Current.GetSelection().Count -ne 0){throw 'A microphone was selected without an explicit selection.'}
 $microphoneConsent=[Windows.Automation.TogglePattern](Find-Id 'VoiceMicrophoneConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 $speechConsent=[Windows.Automation.TogglePattern](Find-Id 'VoiceSpeechConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 if($microphoneConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or $speechConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Voice permissions were not off by default.'}
 $wakeConsent=[Windows.Automation.TogglePattern](Find-Id 'WakeWordConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 $modelConsent=[Windows.Automation.TogglePattern](Find-Id 'WakeModelTermsConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 if($wakeConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or $modelConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Wake/model permissions were not off by default.'}
 if((Find-Id 'WakeWordStart').Current.IsEnabled -or (Find-Id 'WakeModelInspect').Current.IsEnabled){throw 'Wake actions enabled without model path/verification.'}
 $checks.Add('No microphone selection; mic, wake, model-use and playback permissions default off.')
 foreach($id in @('VoiceAutoStart','VoiceStart','VoiceHold','VoiceFinish','VoiceStop')){if((Find-Id $id).Current.IsEnabled){throw ('Voice action enabled before consent/selection: '+$id)}}
 foreach($id in @('WakeWordStart')){if((Find-Id $id).Current.IsEnabled){throw 'Wake activation was enabled without explicit verification/consent.'}}
 $checks.Add('Manual, automatic and wake capture are disabled; Finish/Stop are idle.')
 $auto=Find-Id 'VoiceAutoStart'
 if($auto.Current.ControlType -ne [Windows.Automation.ControlType]::Button -or $auto.Current.HelpText -notlike '*not wake-word*' -or $auto.Current.HelpText -notlike '*30-second*'){throw 'Automatic capture lacks native button semantics or truthful help text.'}
 $disclosure=(Find-Id 'VoiceAutoDisclosure').Current.Name
 foreach($text in @('1.2-second','8 seconds','30-second','no automatic Send','wake-word','duplex')){if($disclosure -notlike ('*'+$text+'*')){throw ('Missing automatic capture disclosure: '+$text)}}
 if((Find-Id 'VoiceProcessingNotice').Current.Name -notlike '*quality depend*'){throw 'Processing notice implies unverified effects.'}
 $checks.Add('One-utterance button exposes bounds and no auto-Send or duplex claims.')
 $null=Reveal-Id 'WakeWordConsent';$wakeConsent.Toggle();Wait-Until {$wakeConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::On} 'Wake-session consent did not change.'
 if((Find-Id 'WakeWordStart').Current.IsEnabled){throw 'Wake-session permission alone enabled unreviewed model capture.'}
 $wakeConsent.Toggle();Wait-Until {$wakeConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::Off} 'Wake-session consent did not return off.'
 $null=Reveal-Id 'WakeModelTermsConsent';$modelConsent.Toggle();Wait-Until {$modelConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::On} 'Model-use consent did not change.'
 if((Find-Id 'WakeWordStart').Current.IsEnabled){throw 'Model-use acknowledgment alone enabled unreviewed/unselected capture.'}
 $modelConsent.Toggle();Wait-Until {$modelConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::Off} 'Model-use consent did not return off.'
 $checks.Add('Separate wake/model acknowledgments alone never enable capture or start a microphone.')
 $null=Reveal-Id 'VoiceMicrophoneConsent';$microphoneConsent.Toggle()
 Wait-Until {$microphoneConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::On} 'Session permission toggle did not change.'
 if((Find-Id 'VoiceAutoStart').Current.IsEnabled -or (Find-Id 'VoiceStart').Current.IsEnabled -or (Find-Id 'VoiceHold').Current.IsEnabled){throw 'Consent alone allowed recording without a selected microphone.'}
 $microphoneConsent.Toggle();Wait-Until {$microphoneConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::Off} 'Session permission did not return off.'
 $checks.Add('Microphone consent alone never opens or enables an unselected microphone.')
 Capture-Window 'voice-selection.png'
 $null=Reveal-Id 'VoiceAutoStart';Capture-Window 'voice-one-utterance.png'
 $null=Reveal-Id 'WakeModelDirectory';Capture-Window 'voice-wake-controls.png'
 if((Find-Id 'GlobalVoiceStatus').Current.Name -ne 'Microphone off'){throw 'Global microphone indicator was not off.'}
 $checks.Add('Global activity indicator remains off; exact owned-window screenshots captured.')
 $expander.Collapse();Start-Sleep -Milliseconds 100
 if((Find-Id 'GlobalVoiceStatus').Current.Name -ne 'Microphone off'){throw 'Collapsing voice changed its idle indicator.'}
 $checks.Add('Collapsing the panel leaves voice stopped; no automatic listening is armed.')
 $script:process.CloseMainWindow()|Out-Null
 if(-not $script:process.WaitForExit(15000)){throw 'Owned app did not shut down cleanly.'}
 [uint32]$appExit=259
 if(-not [JXVoiceEndpointWindow]::GetExitCodeProcess($nativeHandle,[ref]$appExit)){throw 'Native app exit code could not be read.'}
 $report.NativeExitCode=$appExit
 if($appExit -ne 0){throw ('Native app exit was nonzero: '+$appExit)}
 $report.Success=$true
} catch {$report.Error=$_.Exception.ToString();if($script:handle -ne [IntPtr]::Zero){[uint32]$foregroundOwner=0;$foreground=[JXVoiceEndpointWindow]::GetForegroundWindow();[JXVoiceEndpointWindow]::GetWindowThreadProcessId($foreground,[ref]$foregroundOwner)|Out-Null;$report['WindowState']=@{OwnedHandle=$script:handle.ToInt64();Visible=[JXVoiceEndpointWindow]::IsWindowVisible($script:handle);Iconic=[JXVoiceEndpointWindow]::IsIconic($script:handle);ForegroundHandle=$foreground.ToInt64();ForegroundOwner=$foregroundOwner;OwnedProcess=$script:process.Id}}}
finally {
 if($script:process){if(-not $script:process.HasExited){$script:process.CloseMainWindow()|Out-Null;if(-not $script:process.WaitForExit(5000)){$script:process.Kill();$script:process.WaitForExit()}};$script:process.Dispose()}
 $report.Checks=@($checks.ToArray())
 $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'voice-endpoint-ui.json') -Encoding UTF8
}
if(-not $report.Success){exit 1}
