param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$testRoot=Join-Path $root ('.artifacts\conversation\'+[guid]::NewGuid().ToString('N'))
$data=Join-Path $testRoot 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$executable=Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if(-not (Test-Path -LiteralPath $executable)){throw 'Build the application first.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
[JXConversationWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
function Wait-Until([scriptblock]$Condition,[string]$Failure,[int]$Timeout=15000){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do{if(& $Condition){return};Start-Sleep -Milliseconds 100}while($timer.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}
function Find-Id([string]$Id){
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do{
        $element=$script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        if($null -ne $element){return $element}
        Start-Sleep -Milliseconds 100
    }while($timer.ElapsedMilliseconds -lt 5000)
    throw "UI element missing after layout wait: $Id"
}
function Find-Name([string]$Name){
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Name)
    return $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-Id([string]$Id){([Windows.Automation.InvokePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()}
function Set-Value([string]$Id,[string]$Value){([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value)}
function Select-Protocol([string]$Name,[string]$Guide){
    $combo=Find-Id 'ChatProtocol'
    ([Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    Wait-Until {$null -ne (Find-Name $Name)} 'The requested protocol option was not exposed.'
    ([Windows.Automation.SelectionItemPattern](Find-Name $Name).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until {(Find-Id 'ChatProtocolGuide').Current.Name -like $Guide} 'Protocol guidance did not update.'
}
function Start-TestApp {
    $script:process=Start-Process -FilePath $executable -ArgumentList @('--data-dir',('"'+$data+'"')) -PassThru -WindowStyle Hidden
    Wait-Until { $script:process.Refresh(); $script:windowHandle=$script:process.MainWindowHandle; $script:windowHandle -ne [IntPtr]::Zero } 'The native window did not appear.' 30000
    $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:windowHandle)
    ([Windows.Automation.SelectionItemPattern](Find-Id 'ConversationNavigation').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until {(Find-Id 'ChatStatus').Current.Name -notlike 'Configure a provider to begin*'} 'Conversation initialization did not finish.'
}
function Stop-TestApp {
    if($null -ne $script:process){
        if(-not $script:process.HasExited){$script:process.CloseMainWindow() | Out-Null; if(-not $script:process.WaitForExit(10000)){throw 'Conversation shutdown did not complete.'}}
        if($script:process.ExitCode -ne 0){throw 'The native application exited with an error.'}
        $script:process.Dispose(); $script:process=$null
    }
}
function Save-Window([string]$Name='conversation.png') {
    $rectangle=New-Object JXConversationWindow+Rect
    if(-not [JXConversationWindow]::GetWindowRect($script:windowHandle,[ref]$rectangle)){throw 'Window bounds unavailable.'}
    $bitmap=New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics=[Drawing.Graphics]::FromImage($bitmap); $context=$graphics.GetHdc()
    try{if(-not [JXConversationWindow]::PrintWindow($script:windowHandle,$context,2)){throw 'Own-window capture failed.'}}
    finally{$graphics.ReleaseHdc($context);$graphics.Dispose()}
    try{$bitmap.Save((Join-Path $testRoot $Name),[Drawing.Imaging.ImageFormat]::Png)}finally{$bitmap.Dispose()}
}
$server=New-Object JXConversationFixture
$script:process=$null
try{
    Start-TestApp
    if($server.RequestCount -ne 0){throw 'Unexpected request during initialization.'}
    $voiceExpander=[Windows.Automation.ExpandCollapsePattern](Find-Id 'VoiceExpander').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $voiceExpander.Expand()
    Wait-Until {(Find-Id 'VoiceStatus').Current.Name -like 'Inventory refreshed*'} 'Voice inventory did not finish.'
    $microphoneSelection=[Windows.Automation.SelectionPattern](Find-Id 'VoiceMicrophone').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
    if($microphoneSelection.Current.GetSelection().Count -ne 0){throw 'A microphone was selected without user action.'}
    $microphoneConsent=[Windows.Automation.TogglePattern](Find-Id 'VoiceMicrophoneConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $speechConsent=[Windows.Automation.TogglePattern](Find-Id 'VoiceSpeechConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($microphoneConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off -or $speechConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Voice consent was not off by default.'}
    $microphoneConsent.Toggle()
    if((Find-Id 'VoiceStart').Current.IsEnabled -or (Find-Id 'VoiceHold').Current.IsEnabled){throw 'Recording was allowed without explicit microphone selection.'}
    $voicePrompt='Review-only native voice transcript fixture.'
    Set-Value 'ChatInput' 'Existing draft.'
    Set-Value 'VoiceTranscript' $voicePrompt
    Invoke-Id 'VoiceAddTranscript'
    Wait-Until {([Windows.Automation.ValuePattern](Find-Id 'ChatInput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value -like ('Existing draft.*'+$voicePrompt)} 'Reviewed transcript was not appended to the composer.'
    if($server.RequestCount -ne 0){throw 'Adding a transcript unexpectedly contacted AI.'}
    $speechConsent.Toggle()
    Wait-Until {$speechConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::On} 'Speech consent did not turn on.'
    if((Find-Id 'VoiceReadReply').Current.IsEnabled){throw 'Read reply was enabled without a completed answer.'}
    $speechConsent.Toggle()
    Wait-Until {$speechConsent.Current.ToggleState -eq [Windows.Automation.ToggleState]::Off} 'Speech consent did not turn off before conversation tests.'
    Wait-Until {-not (Find-Id 'VoiceReadReply').Current.IsEnabled} 'Read reply remained enabled after revoking speech consent.'
    if((Find-Id 'GlobalVoiceStatus').Current.Name -ne 'Microphone off'){throw 'Global microphone indicator did not remain off.'}
    $workspaceScroll=[Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    $workspaceScroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,40)
    Start-Sleep -Milliseconds 250
    Save-Window 'voice-input.png'
    $workspaceScroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll,80)
    Start-Sleep -Milliseconds 250
    Save-Window 'voice.png'
    $voiceExpander.Collapse()
    Set-Value 'ChatInput' ''
    Select-Protocol 'Anthropic Messages (2023-06-01)' 'Anthropic Messages*'
    Set-Value 'ChatWorkspace' 'wrkspc_native_fixture'
    $freshConsent=[Windows.Automation.TogglePattern](Find-Id 'ChatConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($freshConsent.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Changing protocol/workspace did not require fresh consent.'}
    Select-Protocol 'Gemini generateContent' 'Gemini generateContent*'
    Select-Protocol 'OpenAI-compatible / local' 'OpenAI-compatible/local*'
    if($server.RequestCount -ne 0){throw 'Changing protocol unexpectedly made a network request.'}
    Set-Value 'ChatEndpoint' ('http://127.0.0.1:'+$server.Port+'/v1/')
    Set-Value 'ChatModel' 'deterministic-ui-fixture'
    $toggle=[Windows.Automation.TogglePattern](Find-Id 'ChatConsent').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($toggle.Current.ToggleState -ne [Windows.Automation.ToggleState]::On){$toggle.Toggle()}
    Invoke-Id 'ChatSave'
    Wait-Until {(Find-Id 'ChatSend').Current.IsEnabled} 'The consented configuration was not saved.'
    if($server.RequestCount -ne 0){throw 'Saving configuration contacted the fixture.'}
    $prompt='ui-loopback-message-337895'
    Set-Value 'ChatInput' $prompt; Invoke-Id 'ChatSend'
    Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'Response complete*'} 'The native conversation did not complete.'
    if($server.RequestCount -ne 1){throw 'Unexpected number of conversation requests.'}
    if($null -eq (Find-Name 'Deterministic local fixture answer. No external provider was contacted.')){throw 'The answer was not rendered in the native transcript.'}
    Set-Value 'ChatInput' 'cancel-fixture'; Invoke-Id 'ChatSend'
    Wait-Until {$server.RequestCount -eq 2 -and $null -ne (Find-Name 'Partial fixture output')} 'Partial streaming output was not rendered.'
    Invoke-Id 'ChatStop'
    Wait-Until {(Find-Id 'ChatStatus').Current.Name -like 'Canceled.*' -and (Find-Id 'ChatSend').Current.IsEnabled} 'Stop did not return the conversation to an idle state.'
    if($null -eq (Find-Name 'Incomplete')){throw 'The canceled response was not marked incomplete.'}
    Save-Window
    Invoke-Id 'ChatClear'
    $value=[Windows.Automation.ValuePattern](Find-Id 'ChatInput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    if($value.Current.Value -ne ''){throw 'New conversation did not clear the composer.'}
    Stop-TestApp
    foreach($file in Get-ChildItem -LiteralPath $data -Recurse -File){
        $fileText=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($file.FullName))
        if($fileText.Contains($prompt) -or $fileText.Contains($voicePrompt)){throw 'Conversation or voice transcript was persisted in app data.'}
    }
    Start-TestApp
    Wait-Until {(Find-Id 'ChatSend').Current.IsEnabled} 'Saved provider configuration did not survive restart.'
    if($null -ne (Find-Name 'Deterministic local fixture answer. No external provider was contacted.')){throw 'A session conversation unexpectedly reappeared after restart.'}
    if($server.RequestCount -ne 2){throw 'Restart unexpectedly contacted the provider.'}
    ([Windows.Automation.ExpandCollapsePattern](Find-Id 'VoiceExpander').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    Wait-Until {(Find-Id 'VoiceStatus').Current.Name -like 'Inventory refreshed*'} 'Restarted voice inventory did not finish.'
    foreach($id in @('VoiceMicrophoneConsent','VoiceSpeechConsent')){
        if(([Windows.Automation.TogglePattern](Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Voice consent persisted across restart.'}
    }
    if(([Windows.Automation.ValuePattern](Find-Id 'VoiceTranscript').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value -ne ''){throw 'Voice transcript unexpectedly reappeared after restart.'}
    Stop-TestApp
    if($null -ne $server.Failure){throw ('The test fixture failed: '+$server.Failure)}
    [pscustomobject]@{Success=$true;Checks=@('Native conversation navigation','Anthropic/Gemini native protocol selection','Workspace field and fresh consent','UIA endpoint/model/consent save','No requests on initialize/save/restart','Real loopback HTTP response rendered','Partial streaming output','Native Stop cancellation','Incomplete-state labeling','Clear conversation','No conversation content persisted','Configuration survives restart','Graceful exit','Voice consent off by default','No recording without explicit microphone selection','Reviewed transcript appends without sending','Voice consent resets across restart','No voice transcript persisted');Host=(Get-CimInstance Win32_OperatingSystem).Caption;RealProviderAcceptance=$false;Windows11Acceptance=$false;Fixture='Deterministic loopback server, not an AI model';Screenshot=(Join-Path $testRoot 'conversation.png')} | ConvertTo-Json -Depth 4 | Tee-Object -FilePath (Join-Path $testRoot 'conversation-tests.json')
}catch{
    try{if($null -ne $script:process -and -not $script:process.HasExited){Save-Window}}catch{}
    throw
}finally{
    if($null -ne $script:process){if(-not $script:process.HasExited){Stop-Process -Id $script:process.Id};$script:process.Dispose()}
    $server.Dispose()
}
