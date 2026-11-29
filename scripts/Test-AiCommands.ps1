param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug', [switch]$VisualOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$testRoot=Join-Path $root ('.artifacts\ai-commands\'+[guid]::NewGuid().ToString('N'))
$data=Join-Path $testRoot 'data'
$approved=Join-Path $testRoot 'approved'
New-Item -ItemType Directory -Path $data,$approved -Force | Out-Null
$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if(-not (Test-Path -LiteralPath $executable)){throw 'Build the application first.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXCommandDialogs { public delegate bool Visitor(IntPtr window, IntPtr state); [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, Visitor visitor, IntPtr state); [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr window); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, System.Text.StringBuilder value, int size); [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr parameter, string text, uint flags, uint timeout, out IntPtr result); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process); public static bool SetFolder(IntPtr window, string path) { IntPtr result; return SendMessageTimeoutW(window, 12, IntPtr.Zero, path, 2, 2000, out result) != IntPtr.Zero && result != IntPtr.Zero; } }'
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
Add-Type -Path (Join-Path $PSScriptRoot 'Support\CommandProposalFixture.cs')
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
function Select-Navigation([string]$Id) { ([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select() }
function Expand-Section([string]$Id,[bool]$Expand) {
    $pattern=[Windows.Automation.ExpandCollapsePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if($Expand){$pattern.Expand()}else{$pattern.Collapse()}
}
function Get-Value([string]$Id) { return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value }
function Send-Fixture([string]$Prompt,[string]$Expected) {
    $before=$server.RequestCount
    Set-Value 'ChatInput' $Prompt; Invoke-Id 'ChatSend'
    Wait-Until {$server.RequestCount -eq $before+1} 'The new explicit Send did not reach the loopback fixture.'
    Wait-Until {(Find-Id 'ChatStatus').Current.Name -like $Expected -and (Find-Id 'ChatSend').Current.IsEnabled} 'The deterministic proposal turn did not complete.'
    if($server.Failure){throw ('The loopback fixture failed: '+$server.Failure)}
}
$server=New-Object JXCommandProposalFixture
try {
    if($VisualOnly){
        '{"Theme":"Dark","TrayEnabled":false}' | Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
    }
    Start-TestApp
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
    Expand-Section 'CommandPermissionsExpansion' $false
    $checks.Add('Explicit native picker granted only the newly created test folder; other capabilities stayed off.')
    Select-Navigation 'ConversationNavigation'
    Set-Value 'ChatEndpoint' ('http://127.0.0.1:'+$server.Port+'/v1/')
    Set-Value 'ChatModel' 'deterministic-command-ui-fixture'
    ([Windows.Automation.TogglePattern](Find-Id 'ChatConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Toggle()
    Invoke-Id 'ChatSave'
    Wait-Until {(Find-Id 'ChatSend').Current.IsEnabled} 'Fixture configuration did not save.'
    Expand-Section 'ChatSuggestions' $true
    $offer=[Windows.Automation.TogglePattern](Find-Id 'ChatOfferCommands').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($offer.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'AI command suggestions were not default off.'}
    if($server.RequestCount -ne 0){throw 'Saving or permission changes unexpectedly contacted the provider.'}
    $offer.Toggle()
    Send-Fixture 'jx-ui-first-draft - create the requested fixture folder' 'Windows action drafts are ready*'
    $request=$server.LastRequest | ConvertFrom-Json
    if(@($request.tools).Count -ne 4){throw 'The provider received the wrong capability catalog.'}
    if(@($request.tools | Where-Object {$_.function.name -notmatch '^jx_(list_folder|create_folder|copy_file|move_file)$'}).Count -ne 0){throw 'An ungranted capability was advertised.'}
    foreach($message in $request.messages){if($message.content.Contains($approved)){throw 'The selected local absolute path was uploaded.'}}
    $created=Join-Path $approved 'created-after-ai-approval'
    if(Test-Path -LiteralPath $created){throw 'The proposal executed before review.'}
    $checks.Add('A consented Send advertised only four file proposal schemas; the local scope path was not uploaded and no action ran.')
    if($VisualOnly){
        Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXProposalVisualWindow { [DllImport("user32.dll",SetLastError=true)] public static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags); }'
        [uint32]$windowProcess=0
        [JXCommandDialogs]::GetWindowThreadProcessId($script:handle,[ref]$windowProcess) | Out-Null
        if($windowProcess -ne $script:process.Id){throw 'Visual resize escaped the own application window.'}
        if(-not [JXProposalVisualWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,0,0,900,760,22)){throw 'Own-window resize failed.'}
        $visualScroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
        $visualScroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,55)
        Start-Sleep -Milliseconds 300; Save-OwnWindow 'dark-conversation-draft.png'
    }
    Invoke-Id 'ChatReviewCommand'
    Wait-Until {(Get-Value 'CommandFileSource') -eq 'created-after-ai-approval'} 'The AI draft did not import through native navigation.'
    if((Find-Id 'CommandReview').Current.IsEnabled){throw 'Importing a draft automatically created an executable preview.'}
    if((Find-Id 'CommandOriginalRequest').Current.Name -notlike 'jx-ui-first-draft*'){throw 'Original user-request provenance was lost.'}
    $scroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,0)
    Start-Sleep -Milliseconds 200
    Save-OwnWindow 'ai-draft-review.png'
    if($VisualOnly){
        $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,60)
        Start-Sleep -Milliseconds 200
        $prepare=Find-Id 'CommandPrepare'
        $prepare.SetFocus()
        Wait-Until {$prepare.Current.HasKeyboardFocus} 'The own-window preview control did not receive focus.'
        Invoke-Id 'CommandPrepare'; Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Dark-theme native preview absent.'
        Invoke-Id 'CommandReview'; Wait-Until {$null -ne (Find-Button 'Approve and run')} 'Dark-theme native confirmation absent.'
        Wait-Until {$button=Find-Button 'Approve and run'; $null -ne $button -and -not $button.Current.IsOffscreen -and $button.Current.BoundingRectangle.Width -gt 100} 'The dark confirmation had not completed layout.'
        Start-Sleep -Milliseconds 350
        Save-OwnWindow 'dark-draft-confirmation.png'
        Invoke-Element (Find-Button 'Cancel')
        Wait-Until {-not (Find-Id 'CommandReview').Current.IsEnabled} 'Canceled visual preview stayed executable.'
        if(Test-Path -LiteralPath $created){throw 'Visual-only review created an unapproved folder.'}
        $checks.Add('Dark-theme 900x760 conversation, AI-origin editor and native default-Cancel confirmation captured without executing an action.')
        Stop-TestApp
        [ordered]@{Success=$true;TimestampUtc=[DateTime]::UtcNow.ToString('o');Mode='VisualOnly';Theme='Dark';RequestedWindowSize='900x760';Checks=$checks.ToArray();NativeActionExecuted=$false;Windows11Acceptance=$false} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'ai-commands-visual.json') -Encoding UTF8
        Write-Host "AI draft visual checks captured without execution. Evidence: $testRoot"
        return
    }
    Invoke-Id 'CommandPrepare'
    Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'The native preview was not created.'
    if(Test-Path -LiteralPath $created){throw 'Previewing executed the action.'}
    Invoke-Id 'CommandReview'
    Wait-Until {$null -ne (Find-Button 'Approve and run')} 'The separate approval dialog was absent.'
    Save-OwnWindow 'ai-draft-confirmation.png'
    Invoke-Element (Find-Button 'Cancel')
    Wait-Until {-not (Find-Id 'CommandReview').Current.IsEnabled} 'Canceled approval stayed executable.'
    if(Test-Path -LiteralPath $created){throw 'Canceling the dialog executed the action.'}
    $checks.Add('Imported AI inputs retained original-request provenance; both native preview and canceled separate confirmation had no filesystem effect.')
    Invoke-Id 'CommandPrepare'; Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Fresh preview missing after cancellation.'
    Invoke-Id 'CommandReview'; Wait-Until {$null -ne (Find-Button 'Approve and run')} 'Fresh confirmation absent.'
    Invoke-Element (Find-Button 'Approve and run')
    Wait-Until {(Find-Id 'CommandStatus').Current.Name -like 'Verified:*' -and (Test-Path -LiteralPath $created -PathType Container)} 'Explicitly approved native folder creation did not verify.'
    if((Find-Id 'CommandReview').Current.IsEnabled){throw 'The consumed approval remained executable.'}
    if($server.RequestCount -ne 1){throw 'A native result triggered an automatic provider call.'}
    $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,100)
    Start-Sleep -Milliseconds 200; Save-OwnWindow 'ai-draft-verified.png'
    $checks.Add('Explicit UI approval created the real test folder, returned Verified and consumed the approval, without a provider continuation or result upload.')
    Select-Navigation 'ConversationNavigation'
    Send-Fixture 'jx-ui-second-draft - create another fixture folder' 'Windows action drafts are ready*'
    Invoke-Id 'ChatReviewCommand'
    Wait-Until {(Get-Value 'CommandFileSource') -eq 'second-ai-draft'} 'Second AI draft did not import.'
    Invoke-Id 'CommandPrepare'; Wait-Until {(Find-Id 'CommandReview').Current.IsEnabled} 'Second preview absent.'
    Set-Value 'CommandFileSource' 'edited-not-approved'
    Wait-Until {-not (Find-Id 'CommandReview').Current.IsEnabled} 'Editing did not revoke the imported preview.'
    Invoke-Id 'GlobalCommandStop'
    Wait-Until {$null -eq (Find-In $script:ui 'CommandFileSource') -and $null -eq (Find-In $script:ui 'CommandSuggestionNotice') -and -not (Find-Id 'CommandReview').Current.IsEnabled} 'Global Stop did not reset the AI-origin editor and revoke its preview.'
    foreach($name in @('second-ai-draft','edited-not-approved')){if(Test-Path -LiteralPath (Join-Path $approved $name)){throw 'An edited or stopped draft executed.'}}
    $checks.Add('Editing revoked the prior preview; global Stop discarded AI inputs without creating either unapproved folder.')
    Select-Navigation 'ConversationNavigation'
    Send-Fixture 'jx-ui-invalid-batch - reject the entire fixture batch' 'The model proposed*'
    if($null -ne (Find-In $script:ui 'ChatReviewCommand')){throw 'A partially invalid batch published an executable draft.'}
    if(Test-Path -LiteralPath (Join-Path $approved 'invalid-batch-must-not-execute')){throw 'A partial batch executed.'}
    $checks.Add('A batch containing a valid file draft and unavailable shell tool was rejected in full.')
    Send-Fixture 'jx-ui-plain-followup' 'Response complete*'
    $request=$server.LastRequest | ConvertFrom-Json
    if(@($request.messages).Count -ne 2){throw 'Proposal or failed turns entered future provider context.'}
    foreach($message in $request.messages){
        foreach($value in @($approved,'created-after-ai-approval','second-ai-draft','invalid-batch-must-not-execute')){
            if($message.content.Contains($value)){throw 'Local command state or result entered provider context.'}
        }
    }
    if($server.RequestCount -ne 4){throw 'Unexpected provider call count.'}
    $checks.Add('The next ordinary chat contained no proposal turns, native targets or results; only four explicit Sends reached loopback.')
    Stop-TestApp; Start-TestApp
    foreach($id in @('CommandAllowApps','CommandAllowAudio','CommandAllowClipboard','CommandAllowFiles')){
        if(([Windows.Automation.TogglePattern](Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Native capability persisted across restart.'}
    }
    Select-Navigation 'ConversationNavigation'; Expand-Section 'ChatSuggestions' $true
    if(([Windows.Automation.TogglePattern](Find-Id 'ChatOfferCommands').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'AI proposal consent persisted across restart.'}
    if($null -ne (Find-In $script:ui 'ChatReviewCommand') -or $server.RequestCount -ne 4){throw 'Restart restored a draft or contacted the provider.'}
    Stop-TestApp
    foreach($file in Get-ChildItem -LiteralPath $data -Recurse -File){
        if($file.Length -gt 2MB){throw 'Unexpectedly large isolated data file.'}
        $contents=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($file.FullName))
        foreach($value in @($approved,'jx-ui-first-draft','created-after-ai-approval','second-ai-draft')){if($contents.Contains($value)){throw 'Conversation or command data persisted unexpectedly.'}}
    }
    $checks.Add('Restart restored default-off proposal/native permissions with no drafts, background calls or persisted command/conversation payloads.')
    [ordered]@{Success=$true;TimestampUtc=[DateTime]::UtcNow.ToString('o');Checks=$checks.ToArray();ExplicitProviderRequests=$server.RequestCount;RealProviderAcceptance=$false;Windows11Acceptance=$false;Scope='Own native window, deterministic loopback and newly created test folder only';PersonalClipboardAccess=$false;AudibleVolumeChanged=$false} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'ai-commands-ui.json') -Encoding UTF8
    Write-Host "AI command UI checks passed: $($checks.Count). Evidence: $testRoot"
} catch {
    if($null -eq $script:picker -and $null -ne $script:process -and -not $script:process.HasExited){
        try{Save-OwnWindow 'failed-own-window.png'}catch{}
        $metadata=New-Object 'Collections.Generic.List[object]'
        foreach($id in @('ChatStatus','ChatSend','ChatReviewCommand','CommandStatus','CommandAction','CommandFileSource','CommandReview','CommandSuggestionNotice')){
            $element=Find-In $script:ui $id
            if($null -ne $element){$metadata.Add([ordered]@{Id=$id;Name=$element.Current.Name;Enabled=$element.Current.IsEnabled})}
        }
        $metadata | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $testRoot 'failed-own-controls.json') -Encoding UTF8
    }
    [ordered]@{Success=$false;TimestampUtc=[DateTime]::UtcNow.ToString('o');Checks=$checks.ToArray();Error=$_.Exception.Message} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'ai-commands-ui.json') -Encoding UTF8
    Write-Host "Failed native proposal evidence: $testRoot"
    throw
} finally {
    if($null -ne $script:picker){try{([Windows.Automation.WindowPattern]$script:picker.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)).Close()}catch{}}
    if($null -ne $script:process -and -not $script:process.HasExited){$script:process.CloseMainWindow() | Out-Null;if(-not $script:process.WaitForExit(5000)){$script:process.Kill();$script:process.WaitForExit()}}
    $server.Dispose()
}
