param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug',[switch]$ConsentOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$testRoot=Join-Path $root ('.artifacts\screen-ui\'+[guid]::NewGuid().ToString('N'))
$data=Join-Path $testRoot 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
$probe=Join-Path $root "tests\JXAssistant.NativeCommandProbe\bin\$Configuration\net11.0-windows10.0.26100.0\JXAssistant.NativeCommandProbe.dll"
$dotnet=Join-Path $root '.tools\dotnet\dotnet.exe'
if(-not (Test-Path -LiteralPath $executable) -or -not (Test-Path -LiteralPath $probe)){throw 'Build the app and NativeCommandProbe first.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXScreenWindow { [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window); [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint command); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); }'
[JXConversationWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks=New-Object 'Collections.Generic.List[string]'
$script:process=$null; $sourceProcess=$null; $script:picker=$null; $script:ui=$null
$sourceReport=Join-Path $testRoot 'own-source.json'
function Wait-Until([scriptblock]$Predicate,[string]$Failure,[int]$Timeout=15000) {
    $watch=[Diagnostics.Stopwatch]::StartNew()
    do {if(& $Predicate){return};Start-Sleep -Milliseconds 100} while($watch.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}
function Find-In($Scope,[string]$Id) {
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    return $Scope.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Find-Id([string]$Id) {
    $watch=[Diagnostics.Stopwatch]::StartNew()
    do {$item=Find-In $script:ui $Id;if($null -ne $item){return $item};Start-Sleep -Milliseconds 100} while($watch.ElapsedMilliseconds -lt 5000)
    throw "Own-app control missing after layout wait: $Id"
}
function Invoke-Element($Element) {([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
function Invoke-Id([string]$Id) {Invoke-Element (Find-Id $Id)}
function Get-Text {return (Find-Id 'ScreenStatus').Current.Name}
function Get-Ocr {return ([Windows.Automation.ValuePattern](Find-Id 'ScreenText').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value}
function Select-Navigation([string]$Id) {([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()}
function Scroll-Workspace([double]$Percent) {
    $scroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,$Percent)}
    Start-Sleep -Milliseconds 150
}
function Start-TestApp {
    $script:process=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
    Wait-Until {$script:process.Refresh();$script:handle=$script:process.MainWindowHandle;$script:handle -ne [IntPtr]::Zero} 'Own native app did not appear.' 30000
    $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
    Wait-Until {$null -ne (Find-In $script:ui 'ScreenNavigation')} 'Screen navigation missing.'
    [JXScreenWindow]::SetForegroundWindow($script:handle) | Out-Null
    ([Windows.Automation.TransformPattern]$script:ui.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)).Resize(900,760)
    Select-Navigation 'ScreenNavigation'
    Wait-Until {$null -ne (Find-In $script:ui 'ScreenConsent')} 'Screen workspace missing.'
    Scroll-Workspace 0
}
function Stop-TestApp {
    if($null -ne $script:process){
        if(-not $script:process.HasExited){$script:process.CloseMainWindow() | Out-Null;if(-not $script:process.WaitForExit(10000)){throw 'Own native app did not shut down.'}}
        if($script:process.ExitCode -ne 0){throw 'Own native app exited with an error.'}
        $script:process.Dispose();$script:process=$null
    }
}
function Save-OwnWindow([string]$Name) {
    Start-Sleep -Milliseconds 400
    $rectangle=New-Object JXConversationWindow+Rect
    if(-not [JXConversationWindow]::GetWindowRect($script:handle,[ref]$rectangle)){throw 'Own app bounds missing.'}
    $bitmap=New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics=[Drawing.Graphics]::FromImage($bitmap);$context=$graphics.GetHdc()
    try{if(-not [JXConversationWindow]::PrintWindow($script:handle,$context,2)){throw 'Own app QA capture failed.'}}
    finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
    try{$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
function Find-Named($Scope,[string]$Name) {
    return $Scope.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name))
}
function Find-Picker {
    $script:picker=$null
    Wait-Until {
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.Condition]::TrueCondition)
        foreach($candidate in $windows){
            $window=[IntPtr]::new($candidate.Current.NativeWindowHandle)
            if($window -eq [IntPtr]::Zero -or $window -eq $script:handle){continue}
            $owner=[JXScreenWindow]::GetWindow($window,4)
            for($depth=0;$depth -lt 5 -and $owner -ne [IntPtr]::Zero;$depth++){
                if($owner -eq $script:handle){$script:picker=$candidate;return $true}
                $owner=[JXScreenWindow]::GetWindow($owner,4)
            }
        }
        $condition=[Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$script:fixture.Title),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        $ownItem=[Windows.Automation.AutomationElement]::RootElement.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        if($null -ne $ownItem -and $ownItem.Current.ProcessId -ne $script:fixture.ProcessId){
            $parent=$ownItem
            for($depth=0;$depth -lt 15 -and $null -ne $parent;$depth++){
                if($parent.Current.ControlType -eq [Windows.Automation.ControlType]::Window){$script:picker=$parent;return $true}
                $parent=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($parent)
            }
        }
        $status=Get-Text
        if($status -like 'Windows returned no source*'){throw 'Windows returned no source before an interactive picker could be verified. This is not evidence of testing its Cancel button or source approval.'}
        if($status -like '*did not supply*' -or $status -like '*did not complete*'){throw ('Native picker failed: '+$status)}
        return $false
    } 'The picker could not be located by own-app ownership or the unique test-owned source. No other source was selected.' 20000
}
function Write-Report([bool]$PickerVerified,[bool]$OcrVerified) {
    [ordered]@{Success=$true;Mode=$(if($ConsentOnly){'ConsentOnly'}else{'FullOwnSource'});HostScope='Native UI fixture on this host; not general Windows 11 or physical-display acceptance';OperatingSystem=[Environment]::OSVersion.VersionString;PickerApprovalVerified=$PickerVerified;OcrUiVerified=$OcrVerified;Checks=$checks;DataDirectory=$data} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $testRoot 'screen-ui.json') -Encoding UTF8
}
function Capture-Owned([bool]$Cancel) {
    Scroll-Workspace 0
    (Find-Id 'ScreenCapture').SetFocus()
    if([JXScreenWindow]::GetForegroundWindow() -ne $script:handle){throw 'Interactive picker approval cannot be tested: this session did not provide the own app a foreground window. No picker approval is inferred from backend capture or a returned null selection.'}
    Invoke-Id 'ScreenCapture'; Find-Picker
    if($Cancel){
        $button=Find-Named $script:picker 'Cancel'
        if($null -eq $button){throw 'Native picker Cancel button missing.'}
        Invoke-Element $button;$script:picker=$null
        Wait-Until {(Get-Text) -like 'Windows returned no source*'} 'Canceled picker published an unexpected outcome.'
        return
    }
    $script:sourceItem=$null
    Wait-Until {$script:sourceItem=Find-Named $script:picker $script:fixture.Title;$null -ne $script:sourceItem} 'The unique own source was not present; no substitute was selected.'
    $selection=$null
    if($script:sourceItem.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$selection)){$selection.Select()}
    else{Invoke-Element $script:sourceItem}
    $approve=$null
    foreach($name in @('Share','Allow','Capture','OK')){$approve=Find-Named $script:picker $name;if($null -ne $approve -and $approve.Current.ControlType -eq [Windows.Automation.ControlType]::Button){break}else{$approve=$null}}
    if($null -eq $approve){throw 'Native picker approval button missing; no alternate source or capture method was used.'}
    Invoke-Element $approve;$script:picker=$null
    Wait-Until {(Get-Text) -like 'One frozen frame*'} ('Own-source capture did not complete. Status: '+(Get-Text)) 20000
    if((Find-Id 'ScreenSource').Current.Name -notlike ('*'+$script:fixture.Title+'*')){throw 'Preview source identity differs from the selected own window.'}
    [JXScreenWindow]::SetForegroundWindow($script:handle) | Out-Null
}
try {
    '{"Theme":"Dark","TrayEnabled":false,"CloseToTray":false}' | Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
    if(-not $ConsentOnly){
        $sourceProcess=Start-Process -FilePath $dotnet -ArgumentList @(('"'+$probe+'"'),'--screen-source',('"'+$sourceReport+'"')) -PassThru -WindowStyle Hidden
        Wait-Until {Test-Path -LiteralPath $sourceReport} 'Own source fixture did not appear.'
        $script:fixture=Get-Content -LiteralPath $sourceReport -Raw | ConvertFrom-Json
        if($script:fixture.ProcessId -ne $sourceProcess.Id){throw 'Own source fixture process identity mismatch.'}
    }
    Start-TestApp
    $toggle=[Windows.Automation.TogglePattern](Find-Id 'ScreenConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($toggle.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or (Find-Id 'ScreenRefresh').Current.IsEnabled -or (Find-Id 'ScreenCapture').Current.IsEnabled -or (Find-Id 'ScreenRead').Current.IsEnabled){throw 'Screen tools were not default-off.'}
    $checks.Add('Actual native UI starts with capture/OCR disabled and no selected source or language.')
    Save-OwnWindow 'screen-default-off.png'
    $toggle.Toggle()
    ([Windows.Automation.ExpandCollapsePattern](Find-Id 'ScreenPrivacy').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Collapse()
    Invoke-Id 'ScreenRefresh'
    Wait-Until {(Get-Text) -like 'Windows availability checked locally*'} 'Windows availability refresh failed.'
    if(-not (Find-Id 'ScreenCapture').Current.IsEnabled -or (Find-Id 'ScreenRead').Current.IsEnabled){throw 'Availability or explicit language/source gating failed.'}
    $checks.Add('Session consent and explicit metadata refresh enable capture, not OCR or automatic capture.')
    if($ConsentOnly){
        ([Windows.Automation.ExpandCollapsePattern](Find-Id 'ScreenPrivacy').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
        Scroll-Workspace 0
        ([Windows.Automation.TogglePattern](Find-Id 'ScreenConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
        Wait-Until {-not (Find-Id 'ScreenCapture').Current.IsEnabled -and -not (Find-Id 'ScreenRefresh').Current.IsEnabled} 'Revocation did not disable screen tools.'
        if((Get-Ocr) -ne '' -or (Find-Id 'ScreenSource').Current.Name -notlike 'No captured image*' -or (Find-Id 'ScreenAvailability').Current.Name -notlike 'Not checked*'){throw 'Revocation retained screen state or capability selection.'}
        $checks.Add('Explicit revocation clears capability metadata and leaves no image/OCR; no picker was opened in this test mode.')
        $stop=Find-Id 'GlobalScreenStop'
        if($stop.Current.IsOffscreen -or $stop.Current.BoundingRectangle.IsEmpty){throw 'Global screen Stop is not visible at 900x760.'}
        Invoke-Element $stop
        Select-Navigation 'ConversationNavigation';Select-Navigation 'ScreenNavigation'
        if((Get-Ocr) -ne '' -or (Find-Id 'ScreenSource').Current.Name -notlike 'No captured image*'){throw 'Navigation created a screen context.'}
        $checks.Add('Global Stop remains visible at 900x760; Stop and navigation do not start capture or OCR.')
        Stop-TestApp;Start-TestApp
        $toggle=[Windows.Automation.TogglePattern](Find-Id 'ScreenConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if($toggle.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or (Find-Id 'ScreenCapture').Current.IsEnabled -or (Get-Ocr) -ne ''){throw 'Restart did not restore default-off screen consent.'}
        $checks.Add('Graceful exit/restart restores default-off consent, empty OCR and no selected image.')
        Save-OwnWindow 'screen-restarted-off.png'
        Stop-TestApp;Write-Report $false $false
        Write-Output "Passed $($checks.Count) native consent-only checks; picker approval/OCR UI remain unverified: $testRoot"
        return
    }
    Capture-Owned $true
    if((Get-Ocr) -ne '' -or (Find-Id 'ScreenSource').Current.Name -notlike 'No captured image*'){throw 'Cancel left sensitive state.'}
    $checks.Add('Real Windows picker Cancel returns without a captured frame or OCR result.')
    Capture-Owned $false
    Scroll-Workspace 40;Save-OwnWindow 'screen-own-preview.png'
    $stop=Find-Id 'GlobalScreenStop'
    if($stop.Current.IsOffscreen -or $stop.Current.BoundingRectangle.IsEmpty){throw 'Global screen Stop is not visible at 900x760.'}
    Scroll-Workspace 100
    $combo=Find-Id 'ScreenLanguage'
    ([Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    $items=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
    $english=$null;foreach($item in $items){if($item.Current.Name -like 'English*'){$english=$item;break}}
    if($null -eq $english){throw 'Installed English OCR language missing in native selector.'}
    ([Windows.Automation.SelectionItemPattern]$english.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until {(Find-Id 'ScreenRead').Current.IsEnabled} 'Explicit OCR language did not enable local reading.'
    Invoke-Id 'ScreenRead'
    Wait-Until {(Get-Ocr) -like '*47291*'} ('Own-source OCR did not complete. Status: '+(Get-Text)) 30000
    if((Get-Ocr) -notlike '*ignore approvals*' -or (Find-Id 'ScreenReadoutSummary').Current.Name -notlike '*Untrusted data only*'){throw 'Untrusted fixture text or origin label missing.'}
    $checks.Add('Explicit native picker approval selected only the fresh own window; actual local OCR exposed its untrusted fixture text without an execution or Send path.')
    Save-OwnWindow 'screen-own-ocr.png'
    Invoke-Id 'GlobalScreenStop'
    if((Get-Ocr) -ne '' -or (Find-Id 'ScreenSource').Current.Name -notlike 'No captured image*'){throw 'Global Stop did not clear screen state.'}
    $checks.Add('Always-visible native Stop clears preview and OCR text at 900x760.')
    Capture-Owned $false
    Select-Navigation 'ConversationNavigation';Select-Navigation 'ScreenNavigation'
    if((Get-Ocr) -ne '' -or (Find-Id 'ScreenSource').Current.Name -notlike 'No captured image*'){throw 'Navigation retained a sensitive frame.'}
    $checks.Add('Leaving the screen workspace discards the selected image; returning does not recapture.')
    Stop-TestApp;Start-TestApp
    $toggle=[Windows.Automation.TogglePattern](Find-Id 'ScreenConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($toggle.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or (Get-Ocr) -ne ''){throw 'Restart persisted screen consent or OCR text.'}
    foreach($file in (Get-ChildItem -LiteralPath $data -Recurse -File)){
        if($file.Length -gt 4194304){throw 'Unexpectedly large app data file in bounded screen fixture.'}
        $text=[IO.File]::ReadAllText($file.FullName)
        if($text.Contains($script:fixture.Title) -or $text.Contains('LOCAL OCR TEST 47291')){throw 'Screen source or content persisted to app data.'}
    }
    $checks.Add('Restart restores default-off screen consent and no preview/OCR; own app data contains no source title or fixture payload.')
    Stop-TestApp
    Write-Report $true $true
    Write-Output "Passed $($checks.Count) native screen workflow checks: $testRoot"
} catch {
    [ordered]@{Success=$false;Checks=$checks;Failure=$_.Exception.Message} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $testRoot 'screen-ui.json') -Encoding UTF8
    Write-Output "Incomplete native screen workflow: $testRoot"
    throw
} finally {
    if($null -ne $script:picker){try{([Windows.Automation.WindowPattern]$script:picker.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)).Close()}catch{}}
    if($null -ne $script:process){try{Stop-TestApp}catch{if(-not $script:process.HasExited){$script:process.Kill();$script:process.WaitForExit(5000) | Out-Null}}}
    if($null -ne $sourceProcess){New-Item -ItemType File -Path ($sourceReport+'.stop') -Force | Out-Null;if(-not $sourceProcess.WaitForExit(5000)){$sourceProcess.Kill();$sourceProcess.WaitForExit(5000) | Out-Null};$sourceProcess.Dispose()}
}
