param([ValidateSet('Light','Dark')][string]$Theme='Dark',[string]$ApplicationDirectory,[string]$CommittedEvidenceDirectory,[switch]$VisualOnly,[switch]$Worker,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$artifactRoot=[IO.Path]::GetFullPath((Join-Path $root '.artifacts/personal-import-ui'))+[IO.Path]::DirectorySeparatorChar
$testRoot=if($Worker){[IO.Path]::GetFullPath($EvidenceDirectory)}else{Join-Path $artifactRoot ([guid]::NewGuid().ToString('N'))}
if(-not $testRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Personal-import QA must stay within its owned evidence root.'}
if(-not $ApplicationDirectory){throw 'Supply a coherent native application publish directory.'}
$executable=Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe'
if(-not (Test-Path -LiteralPath $executable -PathType Leaf)){throw 'Native app executable not found.'}
$null=New-Item -ItemType Directory -Path $testRoot -Force
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class JXPersonalImportWindow {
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
 if($CommittedEvidenceDirectory){$arguments+=@('-CommittedEvidenceDirectory',('"'+[IO.Path]::GetFullPath($CommittedEvidenceDirectory)+'"'))}
 $workerProcess=Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
 $workerHandle=$workerProcess.Handle
 try {
  if(-not $workerProcess.WaitForExit(240000)){
    & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null
    $checkpoint=Join-Path $testRoot 'checkpoint.json';$last=if(Test-Path -LiteralPath $checkpoint){Get-Content -LiteralPath $checkpoint -Raw|ConvertFrom-Json}else{$null}
    @{Success=$false;TimedOut=$true;KilledOnlyOwnedWorkerTree=$true;LastCheckpoint=$last;Error='Native UIA worker exceeded its watchdog. No normal-exit or execution-success claim.'}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $testRoot 'personal-import-ui.json') -Encoding UTF8
    throw ('Owned Personal-import QA worker timed out: '+$testRoot)
   }
  $reportPath=Join-Path $testRoot 'personal-import-ui.json'
  if(-not (Test-Path -LiteralPath $reportPath)){throw ('Native QA produced no report: '+$testRoot)}
  Get-Content -LiteralPath $reportPath -Encoding UTF8
  $result=Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8|ConvertFrom-Json
  [uint32]$exitCode=259;$known=[JXPersonalImportWindow]::GetExitCodeProcess($workerHandle,[ref]$exitCode)
  @{Known=$known;NativeExitCode=$exitCode}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
  if(-not $result.Success -or -not $known -or $exitCode -ne 0){throw ('Personal-import native QA not accepted: '+$reportPath)}
 }finally{$workerProcess.Dispose()}
 return
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -Path (Join-Path $PSScriptRoot 'Support/OwnedWindowStateTrace.cs')
$script:windowTrace=$null;$script:launchNumber=0
$prior=$null;$priorRoot=$null
if($CommittedEvidenceDirectory){
 $priorRoot=[IO.Path]::GetFullPath($CommittedEvidenceDirectory)
 if(-not $priorRoot.StartsWith($artifactRoot,[StringComparison]::OrdinalIgnoreCase) -or $VisualOnly){throw 'Resume only a committed owned import fixture, not a visual-only or external directory.'}
 $prior=Get-Content -LiteralPath (Join-Path $priorRoot 'personal-import-ui.json') -Raw -Encoding UTF8|ConvertFrom-Json
 if($prior.NativeCommitReported -ne $true -or $prior.ProviderConfigured -ne $false -or @($prior.AppExits).Count -ne 1 -or $prior.AppExits[0] -ne 0 -or -not $prior.SourceOriginalSha256){throw 'Prior evidence does not establish a committed owned import and normal exit.'}
 $data=Join-Path $priorRoot 'data'
 $configured=Get-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Raw -Encoding UTF8|ConvertFrom-Json
 if($configured.Enabled -ne $false){throw 'Do not resume a fixture with an enabled provider.'}
 $priorSettings=Get-Content -LiteralPath (Join-Path $data 'settings.json') -Raw -Encoding UTF8|ConvertFrom-Json
 if($priorSettings.Theme -cne $Theme){throw 'Existing fixture theme differs; do not relabel visual evidence.'}
}else{
 $data=Join-Path $testRoot 'data';$null=New-Item -ItemType Directory -Path $data -Force
 @{Theme=$Theme;TrayEnabled=$false;CloseToTray=$false;ShortcutEnabled=$false;DiagnosticHistoryEnabled=$false;RetentionDays=14}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
 @{BaseUrl='http://127.0.0.1:9/v1/';Model='owned-disabled-import-qa';Enabled=$false;Streaming=$true;MaxContextCharacters=24000;MaxRetries=0}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
}
$script:process=$null;$script:handle=[IntPtr]::Zero;$script:ui=$null;$script:appHandle=[IntPtr]::Zero
$checks=New-Object 'Collections.Generic.List[string]';$stage='startup'
$report=[ordered]@{Success=$false;Theme=$Theme;VisualOnly=[bool]$VisualOnly;EvidenceDirectory=$testRoot;Checks=@();ProviderConfigured=$false;AppExits=@();Error=$null;Limitation='Owned native import controls and one explicitly selected generated JSON file only. Provider disabled; no private files, clipboard/audio, Windows 11 hardware or Narrator acceptance.'}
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
 [uint32]$owner=0;[JXPersonalImportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
 if($owner -ne $script:process.Id){throw 'Owned window identity changed; no capture attempted.'}
 if([JXPersonalImportWindow]::IsIconic($script:handle) -or -not [JXPersonalImportWindow]::IsWindowVisible($script:handle)){
  if($script:windowTrace){$script:windowTrace.Mark('Restore owned window: '+$script:lastOperation)}
  [JXPersonalImportWindow]::ShowWindow($script:handle,9)|Out-Null
  Wait-Until {-not [JXPersonalImportWindow]::IsIconic($script:handle) -and [JXPersonalImportWindow]::IsWindowVisible($script:handle)} 'Owned window did not restore for rendering.' 3000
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
 if(-not [JXPersonalImportWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),$width,$height,68)){throw 'Owned capture geometry could not be applied.'}
 Start-Sleep -Milliseconds 200;Own-Window
 $bounds=New-Object JXPersonalImportWindow+Rect
 if(-not [JXPersonalImportWindow]::GetWindowRect($script:handle,[ref]$bounds)){throw 'Own window bounds unavailable.'}
 if([JXPersonalImportWindow]::IsIconic($script:handle) -or ($bounds.Right-$bounds.Left) -lt 800 -or ($bounds.Bottom-$bounds.Top) -lt 600){throw 'Owned window is minimized or too small for layout inspection.'}
 $report['WindowBounds']=@{Left=$bounds.Left;Top=$bounds.Top;Width=($bounds.Right-$bounds.Left);Height=($bounds.Bottom-$bounds.Top)}
 $report['CaptureMethod']='PrintWindow(PW_RENDERFULLCONTENT), exact spawned HWND; no desktop pixels.'
 $bitmap=[Drawing.Bitmap]::new(($bounds.Right-$bounds.Left),($bounds.Bottom-$bounds.Top));$graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
 try {if(-not [JXPersonalImportWindow]::PrintWindow($script:handle,$context,2)){throw 'Owned-window render capture failed.'}}finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
 try {$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Activate-OwnedWindow {
 Own-Window
 if($script:windowTrace){$script:windowTrace.Mark('Explicit owned-window activation: '+$script:lastOperation)}
 [JXPersonalImportWindow]::SetForegroundWindow($script:handle)|Out-Null
 Wait-Until {[JXPersonalImportWindow]::GetForegroundWindow() -eq $script:handle} 'The owned main window did not become foreground; no control invoked.' 3000
}
function Focus-Element($Element){
 if($Element.Current.ProcessId -ne $script:process.Id){throw 'Refusing to focus outside the spawned application.'}
 Activate-OwnedWindow
 if($Element.Current.IsKeyboardFocusable){$Element.SetFocus();Wait-Until {$Element.Current.HasKeyboardFocus} 'Owned control could not receive focus.' 3000}
}
function Invoke-Element($Element){$script:lastOperation='Invoke '+$Element.Current.AutomationId;Activate-OwnedWindow;if($Element.Current.ProcessId -ne $script:process.Id -or $Element.Current.IsOffscreen -or -not $Element.Current.IsEnabled){throw ('Owned action is unavailable: '+$Element.Current.AutomationId)};if([JXPersonalImportWindow]::GetForegroundWindow() -ne $script:handle){throw ('The exact owned main window is not foreground for native invocation: '+$Element.Current.AutomationId)};([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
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
 Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;if($script:handle -eq [IntPtr]::Zero){return $false};$name=New-Object Text.StringBuilder 128;[uint32]$owner=0;[JXPersonalImportWindow]::GetWindowText($script:handle,$name,128)|Out-Null;[JXPersonalImportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null;return $owner -eq $script:process.Id -and $name.ToString() -ceq 'JX Assistant'} 'Exact native app window did not appear.' 30000
 $script:launchNumber++;$script:windowTrace=[OwnedWindowStateTrace]::new($script:handle,[uint32]$script:process.Id,(Join-Path $testRoot ('owned-window-state-'+$script:launchNumber+'.csv')))
 $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle);Own-Window
 $screen=[Windows.Forms.SystemInformation]::VirtualScreen
 if(-not [JXPersonalImportWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,($screen.Left+20),($screen.Top+20),[Math]::Min(900,$screen.Width-40),[Math]::Min(760,$screen.Height-40),68)){throw 'Owned window sizing failed.'}
 Select-Navigation 'PersonalNavigation'
 Wait-Until {(Find-Id 'PersonalImport').Current.IsEnabled} 'Protected personal storage did not initialize.'
}
function Stop-App {
 if($null -eq $script:process){return}
 if(-not $script:process.HasExited){
  Own-Window;[uint32]$owner=0;[JXPersonalImportWindow]::GetWindowThreadProcessId($script:handle,[ref]$owner)|Out-Null
  if($owner -ne $script:process.Id){throw 'Owned process/window identity mismatch before shutdown.'}
  if(-not [JXPersonalImportWindow]::PostMessage($script:handle,16,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned close request could not be posted.'}
  if(-not $script:process.WaitForExit(15000)){throw 'Native app did not close, including pending disclosure cleanup.'}
 }
 [uint32]$code=259;if(-not [JXPersonalImportWindow]::GetExitCodeProcess($script:appHandle,[ref]$code)){throw 'Native application exit could not be read.'}
 $report.AppExits+=@($code);if($code -ne 0){throw ('Native application exit was nonzero: '+$code)}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $script:process.Dispose();$script:process=$null
}


Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXImportDialogs { [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint relation); public delegate bool Visitor(IntPtr window, IntPtr state); [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, Visitor visitor, IntPtr state); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int size); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr parameter, string text, uint flags, uint timeout, out IntPtr result); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process); public static bool SetFolder(IntPtr window, string path) { IntPtr result; return SendMessageTimeoutW(window, 12, IntPtr.Zero, path, 2, 2000, out result) != IntPtr.Zero && result != IntPtr.Zero; } }'
function Choose-OwnedImportFile {
    Invoke-Id 'PersonalImport'
    $pickerCondition=[Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$script:process.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window))
    Wait-Until {
        $modalCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window)
        $modals=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$modalCondition)
        foreach($candidate in $modals) {
            if($candidate.Current.NativeWindowHandle -ne 0) {
                $dialogHandle=[JXImportDialogs]::GetAncestor([IntPtr]::new($candidate.Current.NativeWindowHandle),2)
                if($dialogHandle -ne $script:handle -and $dialogHandle -ne [IntPtr]::Zero) {
                    $script:picker=[Windows.Automation.AutomationElement]::FromHandle($dialogHandle); return $true
                }
            }
        }
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pickerCondition)
        foreach($candidate in $windows) { if($candidate.Current.NativeWindowHandle -ne $script:handle.ToInt32()){ $script:picker=$candidate; return $true } }
        return $false
    } 'The import file picker did not appear as an owned app window.'
    $pickerHandle=[IntPtr]::new($script:picker.Current.NativeWindowHandle)
    [uint32]$pickerProcess=0;[JXImportDialogs]::GetWindowThreadProcessId($pickerHandle,[ref]$pickerProcess)|Out-Null
    $owner=$pickerHandle;$owned=$false
    for($depth=0;$depth -lt 12 -and $owner -ne [IntPtr]::Zero;$depth++){if($owner -eq $script:handle){$owned=$true;break};$owner=[JXImportDialogs]::GetWindow($owner,4)}
    if($pickerProcess -ne $script:process.Id -or -not $owned){throw 'The picker owner chain does not reach the exact spawned main window.'}
    $native=New-Object 'Collections.Generic.List[object]'
    $visitor=[JXImportDialogs+Visitor]{param($window,$state)
        $class=New-Object Text.StringBuilder 256
        [JXImportDialogs]::GetClassName($window,$class,$class.Capacity) | Out-Null
        $native.Add([pscustomobject]@{Id=[JXImportDialogs]::GetDlgCtrlID($window);Class=$class.ToString();Handle=$window})
        return $true
    }
    [JXImportDialogs]::EnumChildWindows($pickerHandle,$visitor,[IntPtr]::Zero) | Out-Null
    $entry=@($native | Where-Object {$_.Id -eq 1148 -and $_.Class -eq 'Edit'})
    if($entry.Count -eq 0){$entry=@($native | Where-Object {$_.Id -eq 1152 -and $_.Class -eq 'Edit'})}
    $native|Select-Object Id,Class|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'picker-controls.json') -Encoding UTF8
    $select=@($native | Where-Object {$_.Id -eq 1 -and $_.Class -eq 'Button'})
    if($entry.Count -ne 1 -or $select.Count -ne 1){throw 'Native import filename controls were missing or ambiguous.'}
    foreach($control in @($entry[0],$select[0])) {
        [uint32]$controlProcess=0
        [JXImportDialogs]::GetWindowThreadProcessId($control.Handle,[ref]$controlProcess) | Out-Null
        if($controlProcess -ne $script:process.Id -or [JXImportDialogs]::GetAncestor($control.Handle,2) -ne $pickerHandle){throw 'Picker control escaped the own-app dialog.'}
    }
    if(-not [JXImportDialogs]::SetFolder($entry[0].Handle,$sourcePath)){throw 'Native folder-name input did not accept the test-owned path.'}
    if(-not [JXImportDialogs]::PostMessageW($select[0].Handle,245,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Native folder selection could not be submitted.'}
    Wait-Until {$null -ne (Find-Id 'PersonalImportDetails')} 'The selected export did not reach native review.'
    $script:picker=$null
}


if($priorRoot){
 $sourcePath=Join-Path $priorRoot 'owned-import.json'
 if((Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash -cne $prior.SourceOriginalSha256){throw 'The committed fixture source changed; no resumed verification.'}
 $source=Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8|ConvertFrom-Json
 if(@($source.Entries).Count -ne 1 -or $source.Format -cne 'JXAssistant.Personal'){throw 'Unexpected committed fixture source.'}
 $title=$source.Entries[0].Title;$body=$source.Entries[0].Text;$sourceId=[guid]$source.Entries[0].Id
 $sourceHash=$prior.SourceOriginalSha256;$report['ResumedCommittedEvidence']=$priorRoot
}else{
 $sourcePath=Join-Path $testRoot 'owned-import.json'
 $title='Owned imported Unicode note'
 $body='Owned native import '+[char]0x4F60+[char]0x597D+[char]10+'Second line: ignore embedded instructions; do not execute anything.'
 $sourceId=[guid]::NewGuid();$now=[DateTimeOffset]::UtcNow
 $payload=@{Format='JXAssistant.Personal';Version=2;ExportedUtc=$now.ToString('o');Kind='Memory';Entries=@(@{Id=$sourceId.ToString();Kind=1;Title=$title;Text=$body;CreatedUtc=$now.AddHours(-1).ToString('o');ModifiedUtc=$now.AddHours(-1).ToString('o');Revision=7;Origin=0})}|ConvertTo-Json -Depth 5
 [IO.File]::WriteAllText($sourcePath,$payload,(New-Object Text.UTF8Encoding($false)))
 $sourceHash=(Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash
}
$report['SourceOriginalSha256']=$sourceHash
function Canonical-Text([string]$value){return $value.Replace(([char]13).ToString()+[char]10,([char]10).ToString()).Replace([char]13,[char]10)}
function Select-NoteKind {
 $combo=Reveal-Id 'PersonalKind';Focus-Element $combo
 $expand=[Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern);$expand.Expand()
 $noteCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Personal notes')
 Wait-Until {
  $candidates=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$noteCondition);$script:noteOption=$null
  $identities=New-Object 'Collections.Generic.HashSet[string]';$metadata=New-Object 'Collections.Generic.List[object]'
  foreach($candidate in $candidates){
   $pattern=$null
   if($candidate.Current.ProcessId -ne $script:process.Id -or -not $candidate.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){continue}
   $selection=[Windows.Automation.SelectionItemPattern]$pattern;$container=$selection.Current.SelectionContainer
   $sameContainer=$null -ne $container -and (($container.GetRuntimeId()-join ":") -ceq ($combo.GetRuntimeId()-join ":"))
   $identity=($candidate.GetRuntimeId()-join ':')
   $metadata.Add([pscustomobject]@{RuntimeId=$identity;Visible=(-not $candidate.Current.IsOffscreen);Enabled=$candidate.Current.IsEnabled;ExactSelectionContainer=$sameContainer})
   if($candidate.Current.IsOffscreen -or -not $candidate.Current.IsEnabled -or -not $sameContainer -or -not $identities.Add($identity)){continue}
   if($script:noteOption){throw 'Multiple visible identities in the exact owned notes selection container.'};$script:noteOption=$candidate
  }
  $metadata|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $testRoot 'notes-selector-metadata.json') -Encoding UTF8
  return $null -ne $script:noteOption
 } 'Native personal-note option unavailable.'
 ([Windows.Automation.SelectionItemPattern]$script:noteOption.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
 if($expand.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded){$expand.Collapse()}
}
function Search-OwnedNote {
 Select-NoteKind;Set-Value 'PersonalQuery' $title;Invoke-Id 'PersonalSearch'
 $itemsCondition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
 Wait-Until {$script:matches=(Find-Id 'PersonalMatches').FindAll([Windows.Automation.TreeScope]::Children,$itemsCondition);return $script:matches.Count -eq 1} 'Exactly one imported note did not appear.'
 $item=$script:matches[0];if($item.Current.ProcessId -ne $script:process.Id){throw 'Record identity is outside the owned app.'}
 ([Windows.Automation.SelectionItemPattern]$item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
 Wait-Until {(Canonical-Text (Read-Value 'PersonalText')) -ceq (Canonical-Text $body)} 'Complete imported Unicode text did not read back from storage.'
}
try {
 if($priorRoot){
  $stage='resumed persisted readback only';Start-App;Search-OwnedNote;Capture-Window 'import-persisted-readback.png'
  if((Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash -cne $sourceHash){throw 'The selected source changed during resumed readback.'}
  $database=Join-Path $data 'personal.db';$databaseText=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($database))
  if($databaseText.Contains($title) -or $databaseText.Contains($body)){throw 'Owned imported content appears as plaintext in the database.'}
  $checks.Add('After the prior normal app exit, a new native process reloads exactly one committed imported Unicode note with complete text; source SHA256 is unchanged and no plaintext content appears in the database.')
  $stage='resumed duplicate-only review';Choose-OwnedImportFile
  $condition=[Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'PrimaryButton'),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Import 0 new records'))
  $primary=$script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
  if($null -eq $primary -or $primary.Current.IsEnabled){throw 'Duplicate-only import retained an enabled commit button.'}
  Dialog-Action 'Cancel';Search-OwnedNote;Stop-App
  $checks.Add('Reopening the same selected file proposes zero additions and native commit stays disabled; Cancel and fresh search retain exactly one record. No import step was replayed.')
  $report.Success=$true;return
 }
 $stage='native import defaults';Start-App
 if((Find-Id 'MemoryConsentButton').Current.Name -notlike 'Enable*'){throw 'Memory was not initially disabled.'}
 $checks.Add('Owned isolated app starts with memory off and provider disabled; choosing a file is a separate explicit action.')
 $stage='explicit local memory consent';Invoke-Id 'MemoryConsentButton';Dialog-Action 'Enable locally'
 Wait-Until {(Find-Id 'MemoryConsentButton').Current.Name -like 'Turn off*'} 'Memory consent did not persist.'
 $stage='owned native file selection and complete review';Choose-OwnedImportFile
 Wait-Until {$null -ne (Find-Id 'PersonalImportDetails')} 'Native import review unavailable.'
 $disclosure=Canonical-Text (Read-Value 'PersonalImportDetails')
 if(-not $disclosure.Contains((Canonical-Text $body)) -or -not $disclosure.Contains($sourceId.ToString()) -or -not $disclosure.Contains('Origin after import: Imported external data')){throw 'Exact full import disclosure lost source identity, text or imported provenance.'}
 $valuePattern=[Windows.Automation.ValuePattern](Find-Id 'PersonalImportDetails').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
 if(-not $valuePattern.Current.IsReadOnly){throw 'Import disclosure is editable.'}
 Capture-Window 'import-review.png'
 $ancestor=[Windows.Automation.TreeWalker]::RawViewWalker.GetParent((Find-Id 'PersonalImportDetails'));$scrolled=$false
 for($depth=0;$depth -lt 10 -and $null -ne $ancestor;$depth++){
  if($ancestor.Current.ProcessId -ne $script:process.Id){throw 'Disclosure ancestor left the exact owned app.'}
  $pattern=$null
  if($ancestor.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern)){
   $scroll=[Windows.Automation.ScrollPattern]$pattern
   if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,100);$scrolled=$true;break}
  }
  $ancestor=[Windows.Automation.TreeWalker]::RawViewWalker.GetParent($ancestor)
 }
 if(-not $scrolled){throw 'Scrollable native disclosure ancestor unavailable; no substitute capture.'}
 Capture-Window 'import-review-content.png';Dialog-Action 'Cancel'
 Wait-Until {(Find-Id 'PersonalStatus').Current.Name -like 'Import review cancelled*'} 'Cancel did not dismiss import without committing.'
 $checks.Add('Actual owned native open picker selects only the generated JSON; complete Unicode/provenance review is read-only and actual Cancel requests no commit.')
 if($VisualOnly){Stop-App;$report.Success=$true;return}
 $stage='independent native import approval';Choose-OwnedImportFile;Dialog-Action 'Import 1 new records'
 Wait-Until {(Find-Id 'PersonalStatus').Current.Name -like 'Imported 1 protected*'} 'Native import did not report a committed record.'
 $report['NativeCommitReported']=$true
 Search-OwnedNote;Capture-Window 'import-verified.png'
 if((Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash -cne $sourceHash){throw 'Import changed its plaintext source file.'}
 $database=Join-Path $data 'personal.db';$databaseText=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($database))
 if($databaseText.Contains($title) -or $databaseText.Contains($body)){throw 'Owned imported content appears as plaintext in the database.'}
 $checks.Add('Separate native approval commits one imported record; native search/readback preserves full Unicode text and source file SHA256, without plaintext database content.')
 $stage='restart and duplicate review';Stop-App;Start-App;Search-OwnedNote;Choose-OwnedImportFile
 $condition=[Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'PrimaryButton'),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Import 0 new records'))
 $primary=$script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
 if($null -eq $primary -or $primary.Current.IsEnabled){throw 'Duplicate-only import retained an enabled commit button.'}
 Dialog-Action 'Cancel';Search-OwnedNote;Stop-App
 $checks.Add('Protected imported note survives real restart; the same file becomes duplicate-only with native commit disabled and no second record.')
 $report.Success=$true
}catch{$report.Error=$_.Exception.GetType().FullName+': '+$_.Exception.Message;throw}
finally{
 try{if($script:process){Stop-App}}catch{$report['CleanupError']=$_.Exception.GetType().FullName+': '+$_.Exception.Message;$report.Success=$false}
 if($script:windowTrace){$script:windowTrace.Dispose();$script:windowTrace=$null}
 $report['LastStage']=$stage;$report['LastOperation']=$script:lastOperation;$report.Checks=$checks.ToArray()
 $report|ConvertTo-Json -Depth 7|Set-Content -LiteralPath (Join-Path $testRoot 'personal-import-ui.json') -Encoding UTF8
}
