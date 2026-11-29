param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[switch]$VisualOnly,[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/personal-context-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Saved-context QA must stay within its owned evidence root.'}
if(-not $ApplicationDirectory){throw 'Supply a coherent native application publish directory.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXPersonalContextWindow {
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
  if(-not $workerProcess.WaitForExit(240000)){& (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null;throw ('Owned saved-context QA worker timed out: '+$testRoot)}
  $reportPath=Join-Path $testRoot 'personal-context-ui.json'
  if(-not (Test-Path -LiteralPath $reportPath)){throw ('Native QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8|ConvertFrom-Json
  [uint32]$exitCode=259;$known=[JXPersonalContextWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('Saved-context native QA not accepted: '+$reportPath)}
 }finally{$workerProcess.Dispose()}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -Path (Join-Path $PSScriptRoot 'Support/PersonalContextFixture.cs')
$data=Join-Path $testRoot 'data';$null=New-Item -ItemType Directory -Path $data -Force
@{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
$server=New-Object JXPersonalContextFixture
$endpoint='http://127.0.0.1:'+$server.Port+'/v1/'
@{BaseUrl=$endpoint;Model='owned-memory-context-fixture';Enabled=$true;Streaming=$true;MaxContextCharacters=24000;MaxRetries=0}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
$script:process=$null;$script:handle=[IntPtr]::Zero;$script:ui=$null;$script:appHandle=[IntPtr]::Zero
$checks=New-Object 'Collections.Generic.List[string]';$stage='startup'
$report=[ordered]@{Success=$false;Theme=$Theme;VisualOnly=[bool]$VisualOnly;EvidenceDirectory=$testRoot;Checks=@();RequestCount=0;AppExits=@();Error=$null;Limitation='Owned native controls, one protected test note and an explicitly configured loopback fixture only. No real provider, account, microphone, export picker, Windows 11 hardware or Narrator acceptance.'}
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
 [uint32]$owner=0;[JXPersonalContextWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXPersonalContextWindow]::IsIconic($script:handle) -or -not [JXPersonalContextWindow]::IsWindowVisible($script:handle)){
  [JXPersonalContextWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXPersonalContextWindow]::IsIconic($script:handle) -and [JXPersonalContextWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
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
  if(-not $element.Current.IsOffscreen -and $bounds.Top -ge ($windowBounds.Top+54) -and $bounds.Bottom -le ($windowBounds.Bottom-78)){return $element}
 }
 throw ('Could not reveal own-app control for inspection: '+$Id)
}
function Capture-Window([string]$Name){
 Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 $width=[Math]::Min(900,$screen.Width-40);$height=[Math]::Min(760,$screen.Height-40)
 if(-not [JXPersonalContextWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXPersonalContextWindow+Rect
 if(-not [JXPersonalContextWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXPersonalContextWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXPersonalContextWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Focus-Element($Element){
 if($Element.Current.ProcessId -ne $script:process.Id){throw 'Refusing to focus outside the spawned application.'}
 Own-Window;[JXPersonalContextWindow]::SetForegroundWindow($script:handle)|Out-Null
 if($Element.Current.IsKeyboardFocusable){$Element.SetFocus();Wait-Until {$Element.Current.HasKeyboardFocus} 'Owned control could not receive focus.' 3000}
}
function Invoke-Element($Element){if(-not $Element.Current.IsEnabled){throw 'Owned action is disabled.'};Focus-Element $Element;([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
function Invoke-Id([string]$Id){$element=Reveal-Id $Id;Invoke-Element $element}
function Set-Value([string]$Id,[string]$Value){$element=Reveal-Id $Id;Focus-Element $element;([Windows.Automation.ValuePattern]$element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value);Wait-Until {(Read-Value $Id) -ceq $Value} ('Owned value did not update: '+$Id)}
function Read-Value([string]$Id){return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value}
function Toggle-State([string]$Id){return ([Windows.Automation.TogglePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState}
function Toggle-Id([string]$Id){$element=Reveal-Id $Id;Focus-Element $element;([Windows.Automation.TogglePattern]$element.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()}
function Select-Navigation([string]$Id){Own-Window;([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select();Start-Sleep -Milliseconds 100}
function Dialog-Action([string]$Name){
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
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;if($script:handle -eq [IntPtr]::Zero){return $false};$name=New-Object Text.StringBuilder 128;[uint32]$owner=0;[JXPersonalContextWindow]::GetWindowText($script:handle,$name,128)|Out-Null;[JXPersonalContextWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null;return $owner -eq $script:process.Id -and $name.ToString() -ceq 'JX Assistant'} 'Exact native app window did not appear.' 30000
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle);Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 if(-not [JXPersonalContextWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),[Math]::Min(900,$screen.Width-40),[Math]::Min(760,$screen.Height-40),68)){throw 'Owned window sizing failed.'}
 Select-Navigation 'ConversationNavigation'
 Wait-Until {(Find-Id 'ChatSend').Current.IsEnabled} 'Loopback configuration did not load.'
}
function Stop-App {
 if($null -eq $script:process){return}
 if(-not $script:process.HasExited){
  Own-Window;[uint32]$owner=0;[JXPersonalContextWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
  if($owner -ne $script:process.Id){throw 'Owned process/window identity mismatch before shutdown.'}
  if(-not [JXPersonalContextWindow]::PostMessage($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned close request could not be posted.'}
  if(-not $script:process.WaitForExit(15000)){throw 'Native app did not close, including pending disclosure cleanup.'}
 }
 [uint32]$code=259;if(-not [JXPersonalContextWindow]::GetExitCodeProcess($script:appHandle,[ref]$code)){throw 'Native application exit could not be read.'}
 $report.AppExits+=@($code);if($code -ne 0){throw ('Native application exit was nonzero: '+$code)}
 $script:process.Dispose();$script:process=$null
}
function Expand-Context {
 $pattern=[Windows.Automation.ExpandCollapsePattern](Find-Id 'ChatPersonalExpander').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
 if($pattern.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded){$null=Reveal-Id 'ChatPersonalExpander';$pattern.Expand()}
 Wait-Until {$null -ne (Find-Id 'ChatPersonalStatus')} 'Saved context did not realize.'
}
function Select-Context {
 if((Toggle-State 'ChatPersonalConsent') -ne [Windows.Automation.ToggleState]::On){Toggle-Id 'ChatPersonalConsent';Wait-Until {(Toggle-State 'ChatPersonalConsent') -eq [Windows.Automation.ToggleState]::On} 'Explicit saved-context permission did not turn on.'}
 Set-Value 'ChatPersonalQuery' 'owned-context-note';Invoke-Id 'ChatPersonalSearch'
 Wait-Until {(Find-Id 'ChatPersonalStatus').Current.Name -like '1 local match*'} 'One owned note was not found.'
 Invoke-Id 'ChatPersonalAdd';Wait-Until {(Find-Id 'ChatPersonalSelectionState').Current.Name -like '1 selected*'} 'The owned note was not selected.'
}
try {
 Start-App;Expand-Context
 $stage='defaults'
 if((Toggle-State 'ChatPersonalConsent') -ne [Windows.Automation.ToggleState]::Off -or (Find-Id 'ChatPersonalSearch').Current.IsEnabled -or (Find-Id 'ChatPersonalReview').Current.IsEnabled){throw 'Saved-context search/review was not default off.'}
 if($server.RequestCount -ne 0){throw 'Startup contacted the fixture without sending.'}
 $checks.Add('Saved-context selection defaults off; startup and opening its panel send nothing.')
 $stage='owned protected note fixture'
 Select-Navigation 'PersonalNavigation';Wait-Until {(Find-Id 'PersonalStatus').Current.Name -notlike 'History and memory are off by default*'} 'Personal store did not initialize.'
 if((Find-Id 'HistoryConsentButton').Current.Name -cne 'Enable local history'){throw 'Owned fresh history was not off.'}
 Invoke-Id 'MemoryConsentButton';Dialog-Action 'Enable locally'
 Wait-Until {(Find-Id 'MemoryConsentButton').Current.Name -like 'Turn off*'} 'Owned note storage was not explicitly enabled.'
 Invoke-Id 'PersonalNew';Set-Value 'PersonalTitle' 'owned-context-note'
 $noteText='owned-context-private-fixture-'+[char]0x4F60+[char]0x597D
 Set-Value 'PersonalText' $noteText;Invoke-Id 'PersonalSave'
 Wait-Until {(Find-Id 'PersonalStatus').Current.Name -like 'Note protected*'} 'Owned note was not protected and saved.'
 Select-Navigation 'ConversationNavigation';Expand-Context;Select-Context
 $question='owned-memory-specific-question'
 Set-Value 'ChatInput' $question
 if($server.RequestCount -ne 0){throw 'Local search or selection unexpectedly sent a request.'}
 $checks.Add('Native local search/select loads one explicitly saved Unicode note without network disclosure.')
 $stage='exact native review and cancel'
 Invoke-Id 'ChatPersonalReview'
 Wait-Until {(Read-Value 'ChatPersonalPreviewText').Length -gt 0} 'Native disclosure value did not realize.' 5000
 $preview=Read-Value 'ChatPersonalPreviewText'
 $report['PreviewTextShape']=@{Characters=$preview.Length;CarriageReturns=($preview.ToCharArray()|Where-Object {$_ -eq [char]13}).Count;LineFeeds=($preview.ToCharArray()|Where-Object {$_ -eq [char]10}).Count;HasEndpoint=$preview.Contains($endpoint);HasModel=$preview.Contains('owned-memory-context-fixture')}
 $preview=$preview.Replace(([string][char]13+[char]10),[string][char]10).Replace([string][char]13,[string][char]10)
 $marker='Exact current user message:'+[char]10;$markerIndex=$preview.LastIndexOf($marker,[StringComparison]::Ordinal)
 if($markerIndex -lt 0 -or -not $preview.Contains($endpoint) -or -not $preview.Contains('owned-memory-context-fixture')){throw 'Native disclosure omitted its exact destination or payload.'}
 $previewBody=$preview.Substring($markerIndex+$marker.Length);$parsed=$previewBody|ConvertFrom-Json
 if(@($parsed.saved_records).Count -ne 1 -or $parsed.saved_records[0].title -cne 'owned-context-note' -or $parsed.saved_records[0].text -cne $noteText -or $parsed.request -cne $question){throw 'Native JSON disclosure does not match the exact owned saved record and request.'}
 $previewControl=Find-Id 'ChatPersonalPreviewText'
 if(-not ([Windows.Automation.ValuePattern]$previewControl.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.IsReadOnly){throw 'The approved payload preview was editable.'}
 Capture-Window 'saved-context-disclosure.png';Dialog-Action 'Cancel'
 Wait-Until {(Find-Id 'ChatPersonalStatus').Current.Name -like 'Saved-context preview canceled*'} 'The disclosure was not canceled.'
 if($server.RequestCount -ne 0){throw 'Cancel disclosed saved context.'}
 $checks.Add('Read-only native disclosure shows exact destination/model/Unicode JSON; actual Cancel sends nothing.')
 if(-not $VisualOnly){
  $stage='approved one-use handoff'
  Invoke-Id 'ChatPersonalReview';$null=Find-Id 'ChatPersonalPreviewText';Dialog-Action 'Approve and send once'
  Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'Response complete using the reviewed saved context once*'} 'Approved saved-context reply did not complete.' 30000
  if($server.RequestCount -ne 1){throw 'Approved saved context was missing or sent more than once.'}
  $sent=$server.Requests[0]|ConvertFrom-Json
  $sentContent=[string]$sent.messages[-1].content
  $sentCanonical=$sentContent.Replace(([string][char]13+[char]10),[string][char]10).Replace([string][char]13,[string][char]10)
  $hasTools=$null -ne $sent.tools -and @($sent.tools).Count -gt 0
  $report['PayloadComparison']=@{ModelMatches=$sent.model -ceq 'owned-memory-context-fixture';NativeCharacters=$previewBody.Length;SentCharacters=$sentContent.Length;CanonicalTextMatches=$sentCanonical -ceq $previewBody;HasWindowsTools=$hasTools}
  if($sent.model -cne 'owned-memory-context-fixture' -or $sentCanonical -cne $previewBody -or $hasTools){throw 'Provider-bound JSON differs from the exact native disclosure after native line-ending normalization, or offered Windows tools.'}
  Wait-Until {(Find-Id 'ChatPersonalSelectionState').Current.Name -like '0 selected*'} 'Used saved-context selection was not cleared.'
  if((Find-Id 'ChatPersonalReview').Current.IsEnabled){throw 'Used saved context remained approved.'}
  $checks.Add('Fresh approval sends exactly the reviewed JSON once to the real product loopback adapter, without Windows tools; selection is consumed.')
  $stage='later-context isolation'
  Set-Value 'ChatInput' 'owned-followup-without-saved-context';Invoke-Id 'ChatSend'
  Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'Response complete. No Windows action*'} 'Ordinary follow-up did not complete.' 30000
  if($server.RequestCount -ne 2){throw 'Unexpected follow-up replay.'}
  $follow=$server.Requests[1]|ConvertFrom-Json
  if(@($follow.messages).Count -ne 2){throw 'Saved-context turn or reply leaked into automatic future conversation context.'}
  foreach($message in $follow.messages){if($message.content.Contains($noteText) -or $message.content.Contains($question) -or $message.content.Contains('Owned saved-context answer canary.')){throw 'Saved information reappeared in a later ordinary request.'}}
  $checks.Add('Actual later HTTP request contains neither the saved note, its augmented question nor the personalized answer.')
  $stage='explicit withdrawal'
  Select-Context;Toggle-Id 'ChatPersonalConsent';Wait-Until {(Toggle-State 'ChatPersonalConsent') -eq [Windows.Automation.ToggleState]::Off} 'Saved-context permission did not turn off.'
  Wait-Until {(Find-Id 'ChatPersonalSelectionState').Current.Name -like '0 selected*'} 'Turning off saved context did not clear selection.'
  if($server.RequestCount -ne 2){throw 'Withdrawal triggered an unexpected send.'}
  $checks.Add('Turning off context selection clears a newly selected record without any additional request.')
 }
 $stage='panel rendering';$null=Reveal-Id 'ChatPersonalQuery';Capture-Window 'saved-context-panel.png'
 if(-not $VisualOnly){
  $stage='restart session consent';Stop-App;Start-App;Expand-Context
  if((Toggle-State 'ChatPersonalConsent') -ne [Windows.Automation.ToggleState]::Off -or (Find-Id 'ChatPersonalSelectionState').Current.Name -notlike '0 selected*' -or $server.RequestCount -ne 2){throw 'Restart restored context selection/approval or sent automatically.'}
  $checks.Add('Restart preserves no session context permission, selection or approval and makes no automatic request.')
  $stage='pending disclosure shutdown';Select-Context;Set-Value 'ChatInput' 'owned-shutdown-disclosure-question';Invoke-Id 'ChatPersonalReview';$null=Find-Id 'ChatPersonalPreviewText'
  Stop-App;if($server.RequestCount -ne 2){throw 'Closing a pending in-app disclosure sent a request.'}
  $checks.Add('Shutdown while the new in-app disclosure is pending exits normally without sending. This is not native file-picker acceptance.')
 }else{$stage='visual-only shutdown';Stop-App}
 if($server.Failure){throw ('Owned loopback fixture failed: '+$server.Failure)}
 $report.Success=$true
}catch{$report.Error=$_.Exception.ToString()}
finally{
 if($script:process){try{Stop-App}catch{$report.Success=$false;if(-not $report.Error){$report.Error=$_.Exception.ToString()};if(-not $script:process.HasExited){$script:process.Kill();$script:process.WaitForExit()};$script:process.Dispose();$script:process=$null}}
 $report.RequestCount=$server.RequestCount;$report.Checks=@($checks.ToArray());$report['LastStage']=$stage
 $server.Dispose();$report|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $testRoot 'personal-context-ui.json') -Encoding UTF8
}
if(-not $report.Success){exit 1}
