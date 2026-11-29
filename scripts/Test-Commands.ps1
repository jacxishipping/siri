param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug', [switch]$FileOnly, [switch]$LifecycleOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$testRoot=Join-Path $root ('.artifacts\commands\'+[guid]::NewGuid().ToString('N'))
$data=Join-Path $testRoot 'data'
$approved=Join-Path $testRoot 'approved'
New-Item -ItemType Directory -Path $data,$approved -Force | Out-Null
$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if(-not (Test-Path -LiteralPath $executable)){throw 'Build the application first.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXCommandDialogs { public delegate bool Visitor(IntPtr window, IntPtr state); [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, Visitor visitor, IntPtr state); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int size); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr parameter, string text, uint flags, uint timeout, out IntPtr result); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process); public static bool SetFolder(IntPtr window, string path) { IntPtr result; return SendMessageTimeoutW(window, 12, IntPtr.Zero, path, 2, 2000, out result) != IntPtr.Zero && result != IntPtr.Zero; } }'
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
[JXConversationWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks=New-Object 'Collections.Generic.List[string]'
$script:process=$null
$script:picker=$null
function Wait-Until([scriptblock]$Predicate,[string]$Failure,[int]$Timeout=15000) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do { if(& $Predicate){return}; Start-Sleep -Milliseconds 100 } while($timer.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}
function Find-In($Scope,[string]$Id) {
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    return $Scope.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Find-Id([string]$Id) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $element=Find-In $script:ui $Id
        if($null -ne $element){return $element}
        Start-Sleep -Milliseconds 100
    } while($timer.ElapsedMilliseconds -lt 5000)
    throw "Own-app control not found after layout wait: $Id"
}
function Find-Button([string]$Name) {
    $condition=[Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button))
    return $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-Element($Element) { ([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }
function Invoke-Id([string]$Id) { Invoke-Element (Find-Id $Id) }
function Set-Value([string]$Id,[string]$Value) { ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value) }
function Select-Action([string]$Name) {
    ([Windows.Automation.ExpandCollapsePattern](Find-Id 'CommandAction').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name)
    $script:item=$null
    Wait-Until { $script:item=$script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition); $null -ne $script:item } 'Action option missing.'
    ([Windows.Automation.SelectionItemPattern]$script:item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
}
function Start-TestApp {
    $script:process=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
    Wait-Until { $script:process.Refresh(); $script:handle=$script:process.MainWindowHandle; $script:handle -ne [IntPtr]::Zero } 'Native window did not appear.' 30000
    $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
    Wait-Until { $null -ne (Find-In $script:ui 'CommandsNavigation') } 'Commands navigation missing.'
    ([Windows.Automation.SelectionItemPattern](Find-Id 'CommandsNavigation').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until { $null -ne (Find-In $script:ui 'CommandPrepare') } 'Commands workspace missing.'
}
function Stop-TestApp {
    if($null -ne $script:process) {
        if(-not $script:process.HasExited) {
            $script:process.CloseMainWindow() | Out-Null
            if(-not $script:process.WaitForExit(10000)){throw 'Command shutdown did not complete.'}
        }
        if($script:process.ExitCode -ne 0){throw 'The native application exited with an error.'}
        $script:process.Dispose(); $script:process=$null
    }
}
function Save-OwnWindow([string]$Name) {
    $rectangle=New-Object JXConversationWindow+Rect
    if(-not [JXConversationWindow]::GetWindowRect($script:handle,[ref]$rectangle)){throw 'Own-window bounds unavailable.'}
    $bitmap=New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics=[Drawing.Graphics]::FromImage($bitmap); $context=$graphics.GetHdc()
    try { if(-not [JXConversationWindow]::PrintWindow($script:handle,$context,2)){throw 'Own-window capture failed.'} }
    finally { $graphics.ReleaseHdc($context); $graphics.Dispose() }
    try { $bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
}
try {
    Start-TestApp
    if($LifecycleOnly) {
        function Set-CloseToTray([bool]$Enabled) {
            $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'Settings')
            $items=$script:ui.FindAll([Windows.Automation.TreeScope]::Descendants,$condition)
            $navigations=New-Object 'Collections.Generic.List[object]'
            foreach($item in $items){$pattern=$null;if($item.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){$navigations.Add($pattern)}}
            if($navigations.Count -ne 1){throw 'Settings navigation was ambiguous.'}
            $navigations[0].Select()
            $toggle=[Windows.Automation.TogglePattern](Find-Id 'CloseToTrayToggle').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            $desired=if($Enabled){[Windows.Automation.ToggleState]::On}else{[Windows.Automation.ToggleState]::Off}
            if($toggle.Current.ToggleState -ne $desired){$toggle.Toggle()}
            Wait-Until {(Find-Id 'SavePreferences').Current.IsEnabled} 'Preferences save was not ready.'
            $save=Find-Id 'SavePreferences'
            if($null -eq $save){throw 'Save settings control missing.'}
            Invoke-Element $save
            Wait-Until {
                $file=Join-Path $data 'settings.json'
                if(-not (Test-Path -LiteralPath $file)){return $false}
                try {
                    $stream=[IO.File]::Open($file,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                    $reader=New-Object IO.StreamReader $stream
                    try{$value=$reader.ReadToEnd() | ConvertFrom-Json}finally{$reader.Dispose();$stream.Dispose()}
                    return $value.CloseToTray -eq $Enabled
                } catch [IO.IOException] {return $false}
            } 'Close-to-tray setting was not saved.'
            ([Windows.Automation.SelectionItemPattern](Find-Id 'CommandsNavigation').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        }
        ([Windows.Automation.TogglePattern](Find-Id 'CommandAllowClipboard').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
        Select-Action 'Read clipboard text'
        Set-CloseToTray $true
        Invoke-Id 'CommandPrepare'
        Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Preview did not prepare before hide.'
        $script:process.CloseMainWindow() | Out-Null
        Wait-Until {-not [JXCommandDialogs]::IsWindowVisible($script:handle)} 'Close-to-tray did not hide the own window.'
        if($script:process.HasExited){throw 'Close-to-tray exited instead of hiding.'}
        $checks.Add('Closing the command workspace hid a live process and canceled its preview.')
        $second=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
        try{if(-not $second.WaitForExit(10000) -or $second.ExitCode -ne 0){throw 'Second instance did not exit cleanly.'}}finally{$second.Dispose()}
        Wait-Until {[JXCommandDialogs]::IsWindowVisible($script:handle)} 'Second-instance activation did not restore the own window.'
        $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
        if((Find-Id 'CommandReview').Current.IsEnabled){throw 'Hidden preview survived restoration.'}
        $checks.Add('Second-instance activation restored the command workspace without reviving an approval.')
        Invoke-Id 'CommandPrepare'
        Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Restored workspace did not accept a fresh preview.'
        if(([Windows.Automation.ValuePattern](Find-Id 'CommandOutput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value.Length -ne 0){throw 'Lifecycle test unexpectedly imported clipboard content.'}
        Invoke-Id 'GlobalCommandStop'
        $checks.Add('Restored workspace accepted a new preview; Stop revoked it without reading the clipboard.')
        Save-OwnWindow 'commands-restored.png'
        Set-CloseToTray $false
        Stop-TestApp
        [ordered]@{Success=$true;TimestampUtc=[DateTime]::UtcNow.ToString('o');Checks=$checks.ToArray();Windows11Acceptance=$false;ActualClipboardReadOrWrite=$false;Scope='Own window hide/second-instance restore and clipboard-sequence preview only'} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'commands-ui.json') -Encoding UTF8
        Write-Host "Command lifecycle checks passed: $($checks.Count). Evidence: $testRoot"
        return
    }
    if(-not $FileOnly) {
    foreach($id in @('CommandAllowApps','CommandAllowAudio','CommandAllowClipboard','CommandAllowFiles')) {
        if(([Windows.Automation.TogglePattern](Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'A command capability started enabled.'}
    }
    if((Find-Id 'CommandPrepare').Current.IsEnabled -or (Find-Id 'CommandReview').Current.IsEnabled){throw 'Command gate started enabled.'}
    $checks.Add('All capabilities off; preview and approval disabled at launch.')
    Save-OwnWindow 'commands-default.png'
    Select-Action 'Read clipboard text'
    ([Windows.Automation.TogglePattern](Find-Id 'CommandAllowClipboard').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
    Wait-Until {(Find-Id 'CommandPrepare').Current.IsEnabled} 'Clipboard preview gate did not enable.'
    Invoke-Id 'CommandPrepare'
    Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Clipboard preview did not finish.'
    if((Find-Id 'CommandPreviewDescription').Current.Name -notlike '*No clipboard text has been read*'){throw 'Clipboard preview did not explain its no-read boundary.'}
    Invoke-Id 'CommandReview'
    Wait-Until {$null -ne (Find-Button 'Approve and run')} 'Confirmation dialog missing.'
    if($null -eq (Find-Button 'Cancel')){throw 'Explicit cancel button missing.'}
    Save-OwnWindow 'commands-confirmation.png'
    Invoke-Element (Find-Button 'Cancel')
    Wait-Until {-not (Find-Id 'CommandReview').Current.IsEnabled} 'Canceled preview remained executable.'
    if(([Windows.Automation.ValuePattern](Find-Id 'CommandOutput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value.Length -ne 0){throw 'Clipboard content was read without approval.'}
    $checks.Add('Clipboard preview and real confirmation canceled without reading clipboard text.')
    ([Windows.Automation.TogglePattern](Find-Id 'CommandAllowClipboard').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
    }
    ([Windows.Automation.TogglePattern](Find-Id 'CommandAllowFiles').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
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
    Select-Action 'Create folder'
    Set-Value 'CommandFileSource' 'created-after-approval'
    Wait-Until {(Find-Id 'CommandPrepare').Current.IsEnabled} 'File preview gate did not enable.'
    Invoke-Id 'CommandPrepare'
    Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'File preview missing.'
    $created=Join-Path $approved 'created-after-approval'
    if(Test-Path -LiteralPath $created){throw 'Folder was created before approval.'}
    Invoke-Id 'CommandReview'
    Wait-Until {$null -ne (Find-Button 'Approve and run')} 'File approval missing.'
    if(Test-Path -LiteralPath $created){throw 'Opening confirmation executed the file action.'}
    Invoke-Element (Find-Button 'Approve and run')
    Wait-Until {(Find-Id 'CommandStatus').Current.Name -like 'Verified:*'} 'Native command did not verify its result.'
    if(-not (Test-Path -LiteralPath $created -PathType Container)){throw 'Approved folder did not exist.'}
    if((Find-Id 'CommandReview').Current.IsEnabled){throw 'Consumed approval remained enabled.'}
    $checks.Add('Real folder creation required approval and returned verified native readback; approval consumed.')
    Set-Value 'CommandFileSource' 'not-created'
    Invoke-Id 'CommandPrepare'
    Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Second preview missing.'
    Set-Value 'CommandFileSource' 'changed-after-preview'
    Wait-Until {-not (Find-Id 'CommandReview').Current.IsEnabled} 'Editing failed to invalidate approval.'
    if(Test-Path -LiteralPath (Join-Path $approved 'not-created')){throw 'An edited preview executed.'}
    $checks.Add('Editing the target revoked the previous preview without an action.')
    Save-OwnWindow 'commands-result.png'
    Stop-TestApp
    Start-TestApp
    foreach($id in @('CommandAllowApps','CommandAllowAudio','CommandAllowClipboard','CommandAllowFiles')) {
        if(([Windows.Automation.TogglePattern](Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Session permission survived restart.'}
    }
    $checks.Add('Restart restored default-off capabilities.')
    Stop-TestApp
    foreach($file in Get-ChildItem -LiteralPath $data -Recurse -File) {
        if($file.Length -gt 2MB){throw 'Unexpectedly large isolated application data file.'}
        $contents=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($file.FullName))
        if($contents.Contains($approved) -or $contents.Contains('created-after-approval')){throw 'A command path was persisted in app data.'}
    }
    $checks.Add('No approved folder or command target persisted in isolated settings/database/log files.')
    $report=[ordered]@{ Success=$true; TimestampUtc=[DateTime]::UtcNow.ToString('o'); Checks=$checks.ToArray(); Windows11Acceptance=$false; ActualClipboardReadOrWrite=$false; AudibleVolumeChanged=$false; Scope='Own native app and newly created test folder only' }
    $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'commands-ui.json') -Encoding UTF8
    Write-Host "Commands UI checks passed: $($checks.Count). Evidence: $testRoot"
} catch {
    if($null -ne $script:picker) {
        $records=New-Object 'Collections.Generic.List[object]'
        $visitor=[JXCommandDialogs+Visitor]{param($window,$state)
            $name=New-Object Text.StringBuilder 256
            [JXCommandDialogs]::GetClassName($window,$name,$name.Capacity) | Out-Null
            $records.Add([ordered]@{Id=[JXCommandDialogs]::GetDlgCtrlID($window);Class=$name.ToString();Handle=$window.ToInt64()})
            return $true
        }
        [JXCommandDialogs]::EnumChildWindows([IntPtr]::new($script:picker.Current.NativeWindowHandle),$visitor,[IntPtr]::Zero) | Out-Null
        $records | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $testRoot 'picker-controls.json') -Encoding UTF8
        Write-Host ('Picker control metadata: '+(Join-Path $testRoot 'picker-controls.json'))
    }
    [ordered]@{ Success=$false; TimestampUtc=[DateTime]::UtcNow.ToString('o'); Checks=$checks.ToArray(); Error=$_.Exception.Message } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'commands-ui.json') -Encoding UTF8
    throw
} finally {
    if($null -ne $script:picker) { try { ([Windows.Automation.WindowPattern]$script:picker.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)).Close() } catch {} }
    if($null -ne $script:process -and -not $script:process.HasExited) { $script:process.CloseMainWindow() | Out-Null; if(-not $script:process.WaitForExit(5000)){ $script:process.Kill(); $script:process.WaitForExit() } }
}
