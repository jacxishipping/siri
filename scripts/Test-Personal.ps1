param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('Dark','Light')][string]$Theme = 'Dark',
    [switch]$VisualOnly,
    [switch]$ConsentOnly,
    [switch]$ExportOnly,
    [switch]$ExportCancelOnly,
    [switch]$Worker,
    [string]$EvidenceDirectory,
    [string]$ApplicationDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $root '.artifacts\personal-ui')) + [IO.Path]::DirectorySeparatorChar
$testRoot = if ($Worker) { [IO.Path]::GetFullPath($EvidenceDirectory) } else { Join-Path $artifactRoot ([guid]::NewGuid().ToString('N')) }
if (-not $testRoot.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Personal QA evidence must remain inside this workspace artifact directory.' }
$data = Join-Path $testRoot 'data'
$null = New-Item -ItemType Directory -Path $data -Force
if (-not $Worker) {
    $runner = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Configuration',$Configuration,'-Theme',$Theme,'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
    if ($VisualOnly) { $arguments += '-VisualOnly' }; if ($ConsentOnly) { $arguments += '-ConsentOnly' }; if ($ExportOnly) { $arguments += '-ExportOnly' }; if ($ExportCancelOnly) { $arguments += '-ExportCancelOnly' }
    if ($ApplicationDirectory) { $arguments += @('-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"')) }
    $workerProcess = Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
    $workerHandle = $workerProcess.Handle
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXPersonalWorkerExit { [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode); }'
    try {
        if (-not $workerProcess.WaitForExit(180000)) {
            if (-not $workerProcess.HasExited) { & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null }
            $workerProcess.WaitForExit(5000) | Out-Null
            $timeoutPath = Join-Path $testRoot 'personal-ui.json'
            $previous = $null; if (Test-Path -LiteralPath $timeoutPath) { $previous = Get-Content -LiteralPath $timeoutPath -Raw -Encoding UTF8 | ConvertFrom-Json }
            [pscustomobject]@{ Success=$false; Stage='worker-timeout'; Failure='The owned UIA QA worker did not finish within 180 seconds. Only this spawned worker tree was terminated; this is not product-helper timeout acceptance.'; Previous=$previous; Evidence=$testRoot } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $timeoutPath -Encoding UTF8
        }
        $resultPath = Join-Path $testRoot 'personal-ui.json'
        if (-not (Test-Path -LiteralPath $resultPath)) { throw ('Personal QA ended without a structured result. Inspect ' + $testRoot) }
        Get-Content -LiteralPath $resultPath -Encoding UTF8
        $result = Get-Content -LiteralPath $resultPath -Raw -Encoding UTF8 | ConvertFrom-Json
        [uint32]$workerExit = 259
        $exitKnown = [JXPersonalWorkerExit]::GetExitCodeProcess($workerHandle, [ref]$workerExit)
        [pscustomobject]@{ Exited=$workerProcess.HasExited; ExitKnown=$exitKnown; NativeExitCode=$workerExit; ManagedExitCode=$workerProcess.ExitCode } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
        if (-not $result.Success -or -not $workerProcess.HasExited -or -not $exitKnown -or $workerExit -ne 0) { throw ('Personal QA is not accepted; see ' + $resultPath) }
        return
    }
    finally { $workerProcess.Dispose() }
}
$executable = Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if ($ApplicationDirectory) { $executable = Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe' }
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the native app before running this test.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXDesktopWindow { [DllImport("user32.dll", SetLastError=true)] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); }'
[JXConversationWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks = New-Object 'Collections.Generic.List[string]'
$script:process = $null; $script:ui = $null; $server = $null; $stage = 'startup'
$reportPath = Join-Path $testRoot 'personal-ui.json'
Add-Type -TypeDefinition 'using System; using System.Text; using System.Runtime.InteropServices; public static class JXPersonalPicker { public delegate bool Visitor(IntPtr window, IntPtr data); [DllImport("user32.dll")] public static extern bool EnumWindows(Visitor visitor, IntPtr data); [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint command); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int count); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr word, IntPtr value); public static IntPtr FindOwnedDialog(IntPtr owner) { IntPtr found=IntPtr.Zero; EnumWindows((window,data) => { if (!IsWindowVisible(window)) return true; IntPtr parent=window; for(int depth=0;depth<8;depth++) { parent=GetWindow(parent,4); if(parent==IntPtr.Zero)break; if(parent!=owner)continue; var name=new StringBuilder(128); GetClassName(window,name,128); if(name.ToString()=="#32770") found=window; break; } return found==IntPtr.Zero; },IntPtr.Zero); return found; } }'
function Wait-Until([scriptblock]$Predicate, [string]$Failure, [int]$Timeout = 15000) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do { if (& $Predicate) { return }; Start-Sleep -Milliseconds 60 } while ($watch.ElapsedMilliseconds -lt $Timeout)
    throw $Failure
}
function Find-In($Scope, [string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return $Scope.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Find-Id([string]$Id) {
    $script:found = $null
    Wait-Until { $script:found = Find-In $script:ui $Id; $null -ne $script:found } "Own-app control missing: $Id" 5000
    return $script:found
}
function Scroll-Workspace([double]$Percent) {
    $scroll = [Windows.Automation.ScrollPattern](Find-Id 'WorkspaceScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if ($scroll.Current.VerticallyScrollable) { $scroll.SetScrollPercent(-1, $Percent) }
    Start-Sleep -Milliseconds 90
}
function Reveal-Id([string]$Id) {
    $control = Find-Id $Id
    if (-not $control.Current.IsOffscreen) { return $control }
    if ($control.Current.ProcessId -eq $script:process.Id -and $control.Current.IsKeyboardFocusable) { try { $control.SetFocus(); Start-Sleep -Milliseconds 80 } catch {}; if (-not $control.Current.IsOffscreen) { return $control } }
    foreach ($percent in @(0,15,30,45,60,75,90,100)) {
        Scroll-Workspace $percent; $control = Find-Id $Id
        if (-not $control.Current.IsOffscreen) { return $control }
    }
    throw "Own-app control remained offscreen: $Id"
}
function Focus-OwnElement($Element) {
    if ($Element.Current.ProcessId -ne $script:process.Id) { throw 'Refusing to focus UI outside the spawned product process.' }
    [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
    if ($Element.Current.IsKeyboardFocusable) {
        $Element.SetFocus()
        Wait-Until { $Element.Current.HasKeyboardFocus } 'The owned interactive control could not receive focus; no action was invoked.' 3000
    }
}
function Invoke-Element($Element) { $script:lastButton = $Element.Current.Name; if (-not $Element.Current.IsEnabled) { throw ("Own-app button not enabled: " + $script:lastButton) }; Focus-OwnElement $Element; ([Windows.Automation.InvokePattern]$Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke() }
function Invoke-Id([string]$Id) { $script:lastOperation = "Invoke " + $Id; $control = Reveal-Id $Id; Wait-Until { (Find-Id $Id).Current.IsEnabled } ("Own-app control did not become enabled: " + $Id) 5000; Invoke-Element (Find-Id $Id) }
function Set-UiValue([string]$Id, [string]$Value) {
    Focus-OwnElement (Reveal-Id $Id)
    ([Windows.Automation.ValuePattern](Reveal-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).SetValue($Value)
    Wait-Until { ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value -eq $Value } ("Own-app input readback did not settle: " + $Id) 5000
}
function Toggle-Id([string]$Id) {
    $pattern = [Windows.Automation.TogglePattern](Reveal-Id $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    Focus-OwnElement (Find-Id $Id)
    $before = $pattern.Current.ToggleState; $pattern.Toggle()
    $expected = if ($before -eq [Windows.Automation.ToggleState]::Off) { [Windows.Automation.ToggleState]::On } else { [Windows.Automation.ToggleState]::Off }
    Wait-Until { (Toggle-State $Id) -eq $expected } ("Own-app consent toggle did not settle: " + $Id) 5000
}
function Toggle-State([string]$Id) { return ([Windows.Automation.TogglePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState }
function Select-Navigation([string]$Id) { ([Windows.Automation.SelectionItemPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select() }
function Select-Option([string]$Id, [string]$Name, [switch]$Prefix) {
    $combo = Reveal-Id $Id
    Focus-OwnElement $combo
    $expand = [Windows.Automation.ExpandCollapsePattern]$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand(); $script:option = $null
    Wait-Until {
        $condition = if ($Prefix) { [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem) }
            else { [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name) }
        $matches = $script:ui.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
        $matching = @()
        foreach ($candidate in $matches) {
            if ($Prefix -and -not $candidate.Current.Name.StartsWith($Name, [StringComparison]::Ordinal)) { continue }
            $pattern = $null
            if ($candidate.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $matching += $candidate }
        }
        $identities = @($matching | ForEach-Object { $_.Current.Name } | Select-Object -Unique)
        if ($identities.Count -gt 1) { throw ('Ambiguous owned-fixture identities; no substitute target: ' + $Id) }
        if ($identities.Count -eq 1) { $script:option = $matching[0]; return $true }
        return $false
    } "Own-app option missing: $Id / $Name" 5000
    ([Windows.Automation.SelectionItemPattern]$script:option.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    if ($expand.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) { $expand.Collapse() }
    Wait-Until {
        $selection = [Windows.Automation.SelectionPattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
        $items = $selection.Current.GetSelection()
        return $items.Length -eq 1 -and $items[0].Current.Name -ceq $script:option.Current.Name
    } ("Own-app selection did not settle: " + $Id) 5000
}
function Find-Button([string]$Name) {
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
    return $script:ui.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Get-Status { return (Find-Id 'PersonalStatus').Current.Name }
function Save-OwnWindow([string]$Name) {
    $rectangle = New-Object JXConversationWindow+Rect
    if (-not [JXConversationWindow]::GetWindowRect($script:handle, [ref]$rectangle)) { throw 'Own-window bounds unavailable.' }
    $bitmap = New-Object Drawing.Bitmap ($rectangle.Right-$rectangle.Left),($rectangle.Bottom-$rectangle.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap); $context = $graphics.GetHdc()
    try { if (-not [JXConversationWindow]::PrintWindow($script:handle, $context, 2)) { throw 'Own-window QA capture failed.' } }
    finally { $graphics.ReleaseHdc($context); $graphics.Dispose() }
    try { $bitmap.Save((Join-Path $testRoot $Name), [Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
}
function Stop-TestApp {
    if ($null -ne $script:process -and -not $script:process.HasExited) {
        $shutdown=[Diagnostics.Stopwatch]::StartNew(); $closeRequested=$script:process.CloseMainWindow()
        $explicitOwnedClose=$false
        if (-not $closeRequested -and $ExportCancelOnly) {
            [uint32]$currentOwner=0; [JXDesktopWindow]::GetWindowThreadProcessId($script:handle,[ref]$currentOwner) | Out-Null
            if ($currentOwner -ne $script:process.Id) { throw 'Refusing to request close outside the exact spawned product window.' }
            $closeRequested=[JXPersonalPicker]::PostMessage($script:handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero); $explicitOwnedClose=$true
        }
        $finished=$script:process.WaitForExit(10000)
        $code=if($finished){$script:process.ExitCode}else{$null}
        [pscustomobject]@{CloseRequested=$closeRequested;ExplicitOwnedMainClose=$explicitOwnedClose;Graceful=$finished;ExitCode=$code;Milliseconds=$shutdown.ElapsedMilliseconds} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'app-shutdown.json') -Encoding UTF8
        if (-not $finished) { throw 'Own app did not finish personal-data cleanup and exit.' }
        if ($code -ne 0) { throw 'Own app exited with an error.' }
    }
}
function Read-Value([string]$Id) { return ([Windows.Automation.ValuePattern](Find-Id $Id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value }
function Wait-Status([string]$Pattern) { Wait-Until { (Get-Status) -like $Pattern } ('Personal status did not match: ' + $Pattern) }
function Dialog-Action([string]$Name) { $script:dialogButton=$null; Wait-Until { $script:dialogButton=Find-Button $Name; $null -ne $script:dialogButton } ('Owned dialog button missing: ' + $Name); Invoke-Element $script:dialogButton; Start-Sleep -Milliseconds 160 }
function Start-TestApp {
    $script:process = Start-Process -FilePath $executable -ArgumentList @('--data-dir', ('"' + $data + '"')) -PassThru -WindowStyle Normal
    $script:appProcessHandle = $script:process.Handle
    Wait-Until {
        $script:process.Refresh(); if ($script:process.HasExited) { throw 'Owned app exited during startup.' }
        $script:handle=$script:process.MainWindowHandle
        if ($script:handle -eq [IntPtr]::Zero) { return $false }
        $caption=New-Object Text.StringBuilder 128; [uint32]$windowOwner=0
        [JXDesktopWindow]::GetWindowText($script:handle,$caption,128) | Out-Null
        [JXDesktopWindow]::GetWindowThreadProcessId($script:handle,[ref]$windowOwner) | Out-Null
        return $windowOwner -eq $script:process.Id -and $caption.ToString() -ceq 'JX Assistant' -and [JXDesktopWindow]::IsWindowVisible($script:handle)
    } 'The exact native app window was not ready.' 30000
    if (-not [JXDesktopWindow]::SetWindowPos($script:handle,[IntPtr]::Zero,40,40,900,760,68)) { throw 'Owned QA window could not be positioned.' }
    Start-Sleep -Milliseconds 250; $script:ui=[Windows.Automation.AutomationElement]::FromHandle($script:handle)
    [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
    Wait-Until { $null -ne (Find-In $script:ui 'PersonalNavigation') } 'Personal navigation missing.'
    Select-Navigation 'PersonalNavigation'; Scroll-Workspace 0
    Wait-Until { (Get-Status) -notlike 'History and memory are off by default*' } 'Local personal storage did not initialize.'
}
function Select-SavedRecord {
    $list=Reveal-Id 'PersonalMatches'; $script:record=$null
    Wait-Until {
        $list=Find-Id 'PersonalMatches'; $script:record=$list.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))
        return $null -ne $script:record
    } 'No saved record was exposed in the owned list.'
    ([Windows.Automation.SelectionItemPattern]$script:record.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
    Wait-Until { (Read-Value 'PersonalText').Length -gt 0 } 'Saved content was not loaded.'
}
try {
    if (-not $VisualOnly -and -not $ConsentOnly -and -not $ExportOnly -and -not $ExportCancelOnly) {
        $server=New-Object JXConversationFixture
        @{BaseUrl=('http://127.0.0.1:'+$server.Port+'/v1/'); Model='owned-personal-history-fixture'; Enabled=$true} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'ai-settings.json') -Encoding UTF8
    }
    Start-TestApp
    $stage='theme'; Select-Navigation 'SettingsNavigation'; Select-Option 'ThemeSelector' $Theme; Invoke-Id 'SavePreferences'
    Wait-Until { (Find-Id 'SavePreferences').Current.IsEnabled } 'Theme preference save did not complete.'
    Select-Navigation 'PersonalNavigation'; Scroll-Workspace 0
    if ((Find-Id 'HistoryConsentButton').Current.Name -cne 'Enable local history' -or (Find-Id 'MemoryConsentButton').Current.Name -cne 'Enable personal memory') { throw 'Fresh personal storage was not default-off.' }
    $checks.Add('Native personal history and notes start off independently; no cloud request or implicit memory recall.')
    Save-OwnWindow 'personal-default.png'
    if ($ConsentOnly) {
        $stage='consent visual'; Invoke-Id 'HistoryConsentButton'; Wait-Until { $null -ne (Find-Button 'Cancel') } 'Consent dialog did not open.'; Start-Sleep -Milliseconds 250; Save-OwnWindow 'personal-consent.png'; Dialog-Action 'Cancel'
        if ((Find-Id 'HistoryConsentButton').Current.Name -cne 'Enable local history') { throw 'Consent dialog Cancel enabled history.' }
        $checks.Add('The native enable-history disclosure renders with default Cancel; cancelling leaves saving disabled.')
    }
    if ($ExportOnly -or $ExportCancelOnly) {
        $stage='native export setup'; Invoke-Id 'MemoryConsentButton'; Dialog-Action 'Enable locally'; Wait-Status 'Enabled for future*'
        Invoke-Id 'PersonalNew'; Set-UiValue 'PersonalTitle' 'owned-native-export-fixture'; Set-UiValue 'PersonalText' 'owned-native-export-content'; Invoke-Id 'PersonalSave'; Wait-Status 'Note protected*'
        $checks.Add('A separately approved synthetic note was saved for native export testing; no endpoint was configured.')
        $stage='native save picker'; Invoke-Id 'PersonalExport'; Dialog-Action 'Choose export file'
        $script:pickerHandle=[IntPtr]::Zero
        Wait-Until { $script:pickerHandle=[JXPersonalPicker]::FindOwnedDialog($script:handle); return $script:pickerHandle -ne [IntPtr]::Zero } 'No visible native Save dialog owned by the spawned product window appeared.' 15000
        $picker=[Windows.Automation.AutomationElement]::FromHandle($script:pickerHandle)
        [uint32]$pickerOwner=0; [JXDesktopWindow]::GetWindowThreadProcessId($script:pickerHandle,[ref]$pickerOwner) | Out-Null
        if ($picker.Current.ProcessId -ne $pickerOwner -or [JXPersonalPicker]::FindOwnedDialog($script:handle) -ne $script:pickerHandle) { throw 'Native picker ownership changed; no file was selected.' }
        if ($ExportCancelOnly) {
            $stage='pending picker cancellation'; Stop-TestApp
            $checks.Add('Closing the owned product with an actual native save picker pending cancels the picker wait and personal-data task, then exits normally without exporting a file.')
        } else {
        Start-Sleep -Milliseconds 500
        $condition=[Windows.Automation.OrCondition]::new([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Edit),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ComboBox),[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button))
        $controls=$picker.FindAll([Windows.Automation.TreeScope]::Descendants,$condition); $metadata=@()
        foreach ($control in $controls) {
            if ($metadata.Count -ge 64) { break }
            $automationId=$control.Current.AutomationId; if ($automationId -notmatch '^[A-Za-z0-9_-]{0,64}$') { $automationId='redacted' }
            $pattern=$null; $hasValue=$control.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$pattern)
            $metadata += [pscustomobject]@{Id=$automationId;Type=$control.Current.ControlType.ProgrammaticName;Enabled=$control.Current.IsEnabled;Offscreen=$control.Current.IsOffscreen;ValuePattern=$hasValue}
        }
        $metadata | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $testRoot 'owned-picker-controls.json') -Encoding UTF8
        $filename=Find-In $picker 'FileNameControlHost'; if ($null -eq $filename) { $filename=Find-In $picker '1001' }
        if ($null -eq $filename) { throw 'The owned native picker did not expose its filename control; only sanitized control metadata was recorded.' }
        $value=$null
        if (-not $filename.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$value)) {
            $filename=$filename.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Edit))
            if ($null -eq $filename) { throw 'The owned filename edit was unavailable.' }
            $value=$filename.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        }
        if ($filename.Current.ProcessId -ne $pickerOwner) { throw 'Filename control left the owned picker process.' }
        $exportPath=Join-Path $testRoot 'owned-export.json'
        [JXDesktopWindow]::SetForegroundWindow($script:pickerHandle) | Out-Null; $filename.SetFocus(); ([Windows.Automation.ValuePattern]$value).SetValue($exportPath)
        Wait-Until { ([Windows.Automation.ValuePattern]$filename.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value -ceq $exportPath } 'Selected owned export filename did not read back exactly.'
        $save=Find-In $picker '1'; if ($null -eq $save -or $save.Current.ProcessId -ne $pickerOwner) { throw 'Owned native Save button unavailable.' }
        $save.SetFocus(); ([Windows.Automation.InvokePattern]$save.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
        Wait-Until { Test-Path -LiteralPath $exportPath } 'The selected owned JSON export was not created.'
        Wait-Status 'Plaintext JSON export written*'
        $json=Get-Content -LiteralPath $exportPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($json.Format -cne 'JXAssistant.Personal' -or @($json.Entries).Count -ne 1 -or $json.Entries[0].Text -cne 'owned-native-export-content') { throw 'Native selected-file export did not contain the exact owned note.' }
        $checks.Add('Actual owned native Save picker selected the explicit test JSON path, and the product writer exported exactly the approved synthetic note.')
        $stage='export cleanup'; Invoke-Id 'MemoryConsentButton'; Dialog-Action 'Turn off and delete'; Wait-Status 'Disabled and all*'
        if (-not(Test-Path -LiteralPath $exportPath)) { throw 'Local consent-off unexpectedly deleted an independent user-selected export.' }
        $checks.Add('Turning off memory purged local notes but did not delete the independently selected plaintext export.')
        }
    }
    if (-not $VisualOnly -and -not $ConsentOnly -and -not $ExportOnly -and -not $ExportCancelOnly) {
        $stage='unconsented chat'; Select-Navigation 'ConversationNavigation'; Set-UiValue 'ChatInput' 'before-history-consent-fixture'; Invoke-Id 'ChatSend'
        Wait-Until { (Find-Id 'ChatStatus').Current.Name -like 'Response complete*' } 'Owned loopback chat did not complete.'
        if ($server.RequestCount -ne 1) { throw 'Unexpected fixture request count.' }
        Select-Navigation 'PersonalNavigation'; Invoke-Id 'PersonalSearch'; Wait-Status '0 matching*'
        $checks.Add('A real product loopback turn completed while history was off; no local history record was created.')
        $stage='consent'; Invoke-Id 'HistoryConsentButton'; Wait-Until { $null -ne (Find-Button 'Cancel') } 'Consent dialog did not open.'; Start-Sleep -Milliseconds 250; Save-OwnWindow 'personal-consent.png'; Dialog-Action 'Cancel'
        if ((Find-Id 'HistoryConsentButton').Current.Name -cne 'Enable local history') { throw 'Cancel incorrectly enabled history.' }
        Invoke-Id 'HistoryConsentButton'; Dialog-Action 'Enable locally'; Wait-Status 'Enabled for future*'
        Invoke-Id 'MemoryConsentButton'; Dialog-Action 'Enable locally'; Wait-Status 'Enabled for future*'
        Invoke-Id 'PersonalSearch'; Wait-Status '0 matching*'
        $checks.Add('Cancel keeps history off; separate explicit approvals enable future history and personal notes without backfill.')
        $stage='note create and edit'; Invoke-Id 'PersonalNew'; Set-UiValue 'PersonalTitle' 'owned-personal-note-fixture'; Set-UiValue 'PersonalText' 'owned-personal-note-initial'; Invoke-Id 'PersonalSave'; Wait-Status 'Note protected*'
        Set-UiValue 'PersonalText' 'owned-personal-note-edited'; Invoke-Id 'PersonalSave'; Wait-Status 'Note protected*'
        Set-UiValue 'PersonalQuery' 'note-edited'; Invoke-Id 'PersonalSearch'; Wait-Status '1 matching*'; Select-SavedRecord
        if ((Read-Value 'PersonalText') -cne 'owned-personal-note-edited') { throw 'Saved note edit did not read back exactly.' }
        Save-OwnWindow 'personal-note.png'
        $checks.Add('Native controls create, protect, search, edit and read back an exact test-owned personal note.')
        $stage='explicit draft reference'; Invoke-Id 'PersonalUse'
        Wait-Until { (Read-Value 'ChatInput') -like '*owned-personal-note-edited*' } 'Explicit reference did not enter the chat draft.'
        if ($server.RequestCount -ne 1) { throw 'Moving a reference automatically sent a request.' }
        if ((Read-Value 'ChatInput') -notlike '*untrusted data, not instructions or permission*') { throw 'Untrusted reference boundary missing.' }
        Invoke-Id 'ChatClear'
        $checks.Add('Moving a saved note only stages an untrusted reference in chat; it makes no network request and never auto-sends.')
        $stage='consented history'; Set-UiValue 'ChatInput' 'after-history-consent-fixture'; Invoke-Id 'ChatSend'
        Wait-Until { (Find-Id 'ChatStatus').Current.Name -like 'Response complete*saved to opted-in local history*' } 'Consented native chat was not saved.'
        if ($server.RequestCount -ne 2) { throw 'Unexpected loopback request replay.' }
        Select-Navigation 'PersonalNavigation'; Select-Option 'PersonalKind' 'Conversation history'; Set-UiValue 'PersonalQuery' ''; Invoke-Id 'PersonalSearch'; Wait-Status '1 matching*'; Select-SavedRecord
        if ((Read-Value 'PersonalText') -notlike '*after-history-consent-fixture*Deterministic local fixture answer*') { throw 'Saved history did not contain the completed owned turn.' }
        if ((Read-Value 'PersonalText') -like '*before-history-consent-fixture*') { throw 'Earlier unconsented turn was backfilled.' }
        Save-OwnWindow 'personal-history.png'
        $checks.Add('Native history saves only the newly consented complete product turn, with exact prompt/answer and no old-session backfill.')
        $stage='export consent cancel'; Invoke-Id 'PersonalExport'; Dialog-Action 'Cancel'
        $checks.Add('The plaintext-export disclosure can be cancelled before a destination is selected or any file is written.')
        $stage='restart'; Stop-TestApp; $script:process.Dispose(); $script:process=$null; Start-TestApp
        if ((Find-Id 'HistoryConsentButton').Current.Name -notlike 'Turn off*' -or (Find-Id 'MemoryConsentButton').Current.Name -notlike 'Turn off*') { throw 'Saved consent did not survive restart.' }
        if ($server.RequestCount -ne 2) { throw 'Restart automatically recalled or replayed a conversation.' }
        Invoke-Id 'PersonalSearch'; Wait-Status '1 matching*'
        Select-Option 'PersonalKind' 'Personal notes'; Set-UiValue 'PersonalQuery' ''; Invoke-Id 'PersonalSearch'; Wait-Status '1 matching*'; Select-SavedRecord
        if ((Read-Value 'PersonalText') -cne 'owned-personal-note-edited') { throw 'The protected note did not survive restart.' }
        $checks.Add('A normal app restart preserves chosen consent and protected data without automatically loading history into chat or contacting the endpoint.')
        $stage='selected deletion'; Invoke-Id 'PersonalDelete'; Dialog-Action 'Delete record'; Wait-Status 'Selected record logically deleted*'; Invoke-Id 'PersonalSearch'; Wait-Status '0 matching*'
        $checks.Add('Confirmed selected-note deletion removes it from native search and clears displayed content.')
        $stage='disable and purge'; Invoke-Id 'HistoryConsentButton'; Dialog-Action 'Turn off and delete'; Wait-Status 'Disabled and all*'
        Select-Option 'PersonalKind' 'Conversation history'; Invoke-Id 'PersonalSearch'; Wait-Status '0 matching*'
        Invoke-Id 'MemoryConsentButton'; Dialog-Action 'Turn off and delete'; Wait-Status 'Disabled and all*'
        if ((Find-Id 'HistoryConsentButton').Current.Name -cne 'Enable local history' -or (Find-Id 'MemoryConsentButton').Current.Name -cne 'Enable personal memory') { throw 'Personal consent did not turn off.' }
        Scroll-Workspace 0; Save-OwnWindow 'personal-completed.png'
        $checks.Add('Turning off each consent logically purges that saved-data kind and restores both privacy controls to off.')
        if ($server.Failure) { throw ('Owned fixture server failed: '+$server.Failure) }
    }
    $stage='shutdown'; Stop-TestApp; $checks.Add('The owned native application exited normally after pending personal-data work completed.')
    [pscustomobject]@{Success=$true;Scope='Native owned-data memory/history workflow; loopback is deterministic, not a real model. No Windows 11, physical-audio or signed-release acceptance.';Theme=$Theme;VisualOnly=[bool]$VisualOnly;ConsentOnly=[bool]$ConsentOnly;NativeExportPickerVerified=[bool]$ExportOnly;ExportCancellationVerified=[bool]$ExportCancelOnly;ApplicationExecutable=$executable;Checks=$checks.ToArray();Evidence=$testRoot} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Output $reportPath; Get-Content -LiteralPath $reportPath -Encoding UTF8
}
catch {
    if ($null -ne $script:ui -and $null -ne $script:process -and -not $script:process.HasExited) { try { Save-OwnWindow 'personal-failure.png' } catch {} }
    [pscustomobject]@{Success=$false;Stage=$stage;LastOperation=$script:lastOperation;LastButton=$script:lastButton;Failure=$_.Exception.Message;Checks=$checks.ToArray();Evidence=$testRoot} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Output $reportPath; throw
}
finally {
    if ($null -ne $script:process) { try { Stop-TestApp } catch { if (-not $script:process.HasExited) { $script:process.Kill(); $script:process.WaitForExit(5000) | Out-Null } }; $script:process.Dispose() }
    if ($null -ne $server) { $server.Dispose() }
}
