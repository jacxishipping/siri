param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Debug',
    [ValidateSet('Dark','Light')][string]$Theme = 'Dark',
    [switch]$VisualOnly,
    [switch]$ConsentOnly,
    [switch]$Worker,
    [string]$EvidenceDirectory,
    [string]$ApplicationDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $root '.artifacts\desktop-ui')) + [IO.Path]::DirectorySeparatorChar
$testRoot = if ($Worker) { [IO.Path]::GetFullPath($EvidenceDirectory) } else { Join-Path $artifactRoot ([guid]::NewGuid().ToString('N')) }
if (-not $testRoot.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Desktop QA evidence must remain inside this workspace artifact directory.' }
$data = Join-Path $testRoot 'data'
$null = New-Item -ItemType Directory -Path $data -Force
if (-not $Worker) {
    $runner = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Configuration',$Configuration,'-Theme',$Theme,'-Worker','-EvidenceDirectory',('"'+$testRoot+'"'))
    if ($VisualOnly) { $arguments += '-VisualOnly' }; if ($ConsentOnly) { $arguments += '-ConsentOnly' }
    if ($ApplicationDirectory) { $arguments += @('-ApplicationDirectory',('"'+[IO.Path]::GetFullPath($ApplicationDirectory)+'"')) }
    $workerProcess = Start-Process -FilePath $runner -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $testRoot 'worker.stdout.log') -RedirectStandardError (Join-Path $testRoot 'worker.stderr.log')
    $workerHandle = $workerProcess.Handle
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXDesktopWorkerExit { [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode); }'
    try {
        if (-not $workerProcess.WaitForExit(110000)) {
            if (-not $workerProcess.HasExited) { & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $workerProcess.Id /T /F | Out-Null }
            $workerProcess.WaitForExit(5000) | Out-Null
            $timeoutPath = Join-Path $testRoot 'desktop-ui.json'
            $previous = $null; if (Test-Path -LiteralPath $timeoutPath) { $previous = Get-Content -LiteralPath $timeoutPath -Raw -Encoding UTF8 | ConvertFrom-Json }
            [pscustomobject]@{ Success=$false; Stage='worker-timeout'; Failure='The owned UIA QA worker did not finish within 110 seconds. Only this spawned worker tree was terminated; this is not product-helper timeout acceptance.'; Previous=$previous; Evidence=$testRoot } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $timeoutPath -Encoding UTF8
        }
        $resultPath = Join-Path $testRoot 'desktop-ui.json'
        if (-not (Test-Path -LiteralPath $resultPath)) { throw ('Desktop QA ended without a structured result. Inspect ' + $testRoot) }
        Get-Content -LiteralPath $resultPath -Encoding UTF8
        $result = Get-Content -LiteralPath $resultPath -Raw -Encoding UTF8 | ConvertFrom-Json
        [uint32]$workerExit = 259
        $exitKnown = [JXDesktopWorkerExit]::GetExitCodeProcess($workerHandle, [ref]$workerExit)
        [pscustomobject]@{ Exited=$workerProcess.HasExited; ExitKnown=$exitKnown; NativeExitCode=$workerExit; ManagedExitCode=$workerProcess.ExitCode } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'worker-exit.json') -Encoding UTF8
        if (-not $result.Success -or -not $workerProcess.HasExited -or -not $exitKnown -or $workerExit -ne 0) { throw ('Desktop QA is not accepted; see ' + $resultPath) }
        return
    }
    finally { $workerProcess.Dispose() }
}
$executable = Join-Path $root "src\JXAssistant.App\bin\x64\$Configuration\net11.0-windows10.0.26100.0\win-x64\JXAssistant.App.exe"
if ($ApplicationDirectory) { $executable = Join-Path ([IO.Path]::GetFullPath($ApplicationDirectory)) 'JXAssistant.App.exe' }
$probe = Join-Path $root "tests\JXAssistant.NativeCommandProbe\bin\$Configuration\net11.0-windows10.0.26100.0\JXAssistant.NativeCommandProbe.exe"
if (-not (Test-Path -LiteralPath $executable) -or -not (Test-Path -LiteralPath $probe)) { throw 'Build the app and NativeCommandProbe first.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'Support\ConversationFixture.cs')
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class JXDesktopWindow { [DllImport("user32.dll", SetLastError=true)] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int count); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); }'
[JXConversationWindow]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) | Out-Null
$checks = New-Object 'Collections.Generic.List[string]'
$script:process = $null; $sourceProcess = $null; $script:ui = $null; $stage = 'startup'
$sourceReport = Join-Path $testRoot 'own-source.json'
$reportPath = Join-Path $testRoot 'desktop-ui.json'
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
function Get-Status { return (Find-Id 'DesktopStatus').Current.Name }
function Get-OwnedState { return Get-Content -LiteralPath ($sourceReport + '.state.json') -Raw -Encoding UTF8 | ConvertFrom-Json }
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
        $script:process.CloseMainWindow() | Out-Null
        if (-not $script:process.WaitForExit(10000)) { throw 'Own app did not finish desktop cleanup and exit.' }
        if ($script:process.ExitCode -ne 0) { throw 'Own app exited with an error.' }
    }
}
function Find-AndInspect {
    [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
    (Reveal-Id 'DesktopProcessFilter').SetFocus(); Start-Sleep -Milliseconds 100
    Invoke-Id 'DesktopFindWindows'
    Wait-Until { (Get-Status) -like 'Found *' } 'Filtered native window inventory did not complete.'
    Select-Option 'DesktopWindow' ($script:source.Title + ' | ' + $script:source.ProcessName + ' (' + $script:source.ProcessId + ') | window 0x' + ('{0:X}' -f [long]$script:source.Handle))
    Wait-Until { (Find-Id 'DesktopInspect').Current.IsEnabled -and (Find-Id 'DesktopScope').Current.Name.Contains($script:source.Title) } 'Explicit selected-window binding did not settle or was canceled by focus loss.' 5000
    Invoke-Id 'DesktopInspect'
    Wait-Until { (Get-Status) -like 'Selected control metadata read locally*' } 'Native selected-window inspection did not complete.'
    if ((Toggle-State 'DesktopActionConsent') -ne [Windows.Automation.ToggleState]::Off) { throw 'Window selection did not reset action consent.' }
    Toggle-Id 'DesktopActionConsent'
}
function Stage-Plan([string]$First, [string]$Second, [string]$CheckName) {
    Select-Option 'DesktopAction' 'Set text (exact replacement)'
    Select-Option 'DesktopElement' 'Input | type 50004 | id 2001 | node ' -Prefix
    Set-UiValue 'DesktopValue' $First; Invoke-Id 'DesktopAdd'
    Set-UiValue 'DesktopValue' $Second; Invoke-Id 'DesktopAdd'
    Select-Option 'DesktopAction' 'Invoke and verify result'
    Select-Option 'DesktopElement' 'Apply | type 50000 | id 2002 | node ' -Prefix
    Select-Option 'DesktopCheck' ($CheckName + ' | type 50020 | id 2003 | node ') -Prefix
    Set-UiValue 'DesktopExpected' ('Applied: ' + $Second); Invoke-Id 'DesktopAdd'
    Set-UiValue 'DesktopIntent' 'Change only the owned fixture input, invoke Apply once, and verify its result label.'
    Invoke-Id 'DesktopPrepare'
    Wait-Until { (Find-Id 'DesktopApprove').Current.IsEnabled } 'Exact plan preview was not produced.'
}
function Open-Review {
    Invoke-Id 'DesktopApprove'
    Wait-Until { $button = Find-Button 'Approve exact plan'; $null -ne $button -and $button.Current.IsEnabled -and -not $button.Current.IsOffscreen -and $null -ne (Find-Button 'Cancel') } 'Separate native confirmation missing.'
    Start-Sleep -Milliseconds 200
}
function Approve-AndPause {
    Open-Review; Invoke-Element (Find-Button 'Approve exact plan')
    Wait-Until { (Find-Id 'DesktopPause').Current.IsEnabled } 'Approved execution never exposed Pause.' 5000
    Invoke-Id 'DesktopPause'
    Wait-Until { (Get-Status) -like 'Paused between steps*' } 'Pause did not hold the remaining approved steps.' 12000
    if (-not (Find-Id 'DesktopResume').Current.IsEnabled) { throw 'Paused plan has no explicit Resume.' }
}
try {
    $start = [Diagnostics.ProcessStartInfo]::new($probe, ('--desktop-source "' + $sourceReport + '"'))
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.EnvironmentVariables['DOTNET_ROOT'] = Join-Path $root '.tools\dotnet'
    $sourceProcess = [Diagnostics.Process]::Start($start)
    Wait-Until { Test-Path -LiteralPath $sourceReport } 'Owned native fixture did not appear.' 20000
    $script:source = Get-Content -LiteralPath $sourceReport -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $script:source.Success -or $script:source.ProcessId -ne $sourceProcess.Id) { throw 'Owned fixture identity mismatch.' }
    $script:process = Start-Process -FilePath $executable -ArgumentList @('--data-dir', ('"' + $data + '"')) -PassThru -WindowStyle Normal
    Wait-Until {
        $script:process.Refresh(); if ($script:process.HasExited) { throw 'The spawned native app exited during startup.' }
        $script:handle = $script:process.MainWindowHandle
        if ($script:handle -eq [IntPtr]::Zero) { return $false }
        $caption = New-Object Text.StringBuilder 128; [uint32]$owner = 0
        [JXDesktopWindow]::GetWindowText($script:handle, $caption, 128) | Out-Null
        [JXDesktopWindow]::GetWindowThreadProcessId($script:handle, [ref]$owner) | Out-Null
        return $owner -eq $script:process.Id -and $caption.ToString() -ceq 'JX Assistant' -and [JXDesktopWindow]::IsWindowVisible($script:handle)
    } 'The exact spawned native app window did not become visible and ready.' 30000
    if (-not [JXDesktopWindow]::SetWindowPos($script:handle, [IntPtr]::Zero, 40, 40, 900, 760, 68)) { throw 'The exact owned test window could not be positioned for visual QA.' }
    Start-Sleep -Milliseconds 300
    $script:ui = [Windows.Automation.AutomationElement]::FromHandle($script:handle)
    $script:foregroundZeroAtStart = [JXDesktopWindow]::GetForegroundWindow() -eq [IntPtr]::Zero
    $script:activationSucceeded = [JXDesktopWindow]::SetForegroundWindow($script:handle)
    Start-Sleep -Milliseconds 200
    Wait-Until { $null -ne (Find-In $script:ui 'DesktopNavigation') } 'Integrated Desktop tasks navigation missing.'
    $stage = 'theme selection'; Select-Navigation 'SettingsNavigation'
    Select-Option 'ThemeSelector' $Theme; Invoke-Id 'SavePreferences'
    Wait-Until { (Find-Id 'SavePreferences').Current.IsEnabled } 'Isolated theme preferences did not finish saving.'
    Select-Navigation 'DesktopNavigation'; Wait-Until { $null -ne (Find-In $script:ui 'DesktopReadConsent') } 'Desktop workspace missing.'
    Scroll-Workspace 0
    $script:keyboardFocusSucceeded = $false
    try { (Find-Id 'DesktopReadConsent').SetFocus(); $script:keyboardFocusSucceeded = $true } catch { }
    if ((Toggle-State 'DesktopReadConsent') -ne [Windows.Automation.ToggleState]::Off -or (Toggle-State 'DesktopActionConsent') -ne [Windows.Automation.ToggleState]::Off) { throw 'Desktop reading/actions did not start off.' }
    if ((Find-Id 'DesktopFindWindows').Current.IsEnabled -or (Find-Id 'DesktopInspect').Current.IsEnabled -or (Find-Id 'DesktopApprove').Current.IsEnabled) { throw 'An unauthorized desktop operation is enabled.' }
    $checks.Add('Fresh native WinUI workspace starts with separate read/action consent off and no executable target or plan.')
    Save-OwnWindow 'desktop-default.png'
    if ($ConsentOnly) {
        Toggle-Id 'DesktopReadConsent'
        if ((Find-Id 'DesktopFindWindows').Current.IsEnabled -or (Find-Id 'DesktopActionConsent').Current.IsEnabled) { throw 'Consent without a process/window enabled discovery/actions.' }
        Toggle-Id 'DesktopReadConsent'; Scroll-Workspace 0; Save-OwnWindow 'desktop-final-off.png'; Stop-TestApp
        $checks.Add('Read consent alone started no discovery/action; disabling it and normal app shutdown completed.')
        [pscustomobject]@{ Success=$true; Scope='Native default-off consent UI only; no window discovery, control inspection, approved action, model or physical Windows 11 acceptance.'; Theme=$Theme; Checks=$checks.ToArray(); Evidence=$testRoot } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $reportPath -Encoding UTF8
        return
    }
    $stage = 'filtered inspection'; Toggle-Id 'DesktopReadConsent'
    Set-UiValue 'DesktopProcessFilter' $script:source.ProcessName; Find-AndInspect
    if ((Get-OwnedState).Value -ne '' -or (Get-OwnedState).Invocations -ne 0) { throw 'Discovery/consent changed the own fixture.' }
    $checks.Add('Actual filtered window discovery, explicit selection and bounded UIA reading changed nothing in the owned fixture.')
    $stage = 'manual plan staging'; Stage-Plan 'JX native approved first' 'JX native approved second' 'Ready'
    if ((Get-OwnedState).Value -ne '' -or (Get-OwnedState).Invocations -ne 0) { throw 'Staging/preparation performed an action.' }
    Scroll-Workspace 100; Save-OwnWindow 'desktop-preview.png'
    $checks.Add('Three manually staged typed steps and exact native preconditions produced a preview without any action.')
    $stage = 'separate approval cancellation'; Open-Review; Save-OwnWindow 'desktop-confirmation.png'; Invoke-Element (Find-Button 'Cancel')
    Wait-Until { -not (Find-Id 'DesktopApprove').Current.IsEnabled } 'Canceled preview remained executable.'
    if ((Get-OwnedState).Value -ne '' -or (Get-OwnedState).Invocations -ne 0) { throw 'Cancel performed an action.' }
    Wait-Until { $null -eq (Find-Button 'Approve exact plan') -and $null -eq (Find-Button 'Cancel') } 'Canceled dialog did not close.'
    Start-Sleep -Milliseconds 250; $script:afterCancelStatus = Get-Status; Save-OwnWindow 'desktop-canceled.png'
    $checks.Add('Separate native Cancel discarded the exact approval and left the fixture unchanged.')
    if (-not $VisualOnly) {
        $stage = 'approved pause and resume'; Invoke-Id 'GlobalDesktopStop'; Find-AndInspect
        Stage-Plan 'JX native approved first' 'JX native approved second' 'Ready'
        Approve-AndPause
        if ((Get-OwnedState).Invocations -ne 0 -or (Get-OwnedState).Value -notlike 'JX native approved *') { throw 'Pause did not preserve only completed edits before invocation.' }
        Save-OwnWindow 'desktop-paused.png'; $checks.Add('Native Pause held later actions between verified steps; Resume was separately enabled.')
        [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
        Invoke-Id 'DesktopResume'
        Wait-Until { (Get-Status) -like 'All approved steps verified*' -or (Get-Status) -like 'Paused between steps*' } 'Resumed plan neither verified nor safely paused.' 20000
        if ((Get-Status) -like 'Paused between steps*') {
            $state = Get-OwnedState
            if ($state.Value -ne 'JX native approved second' -or $state.Invocations -ne 0) { throw 'Unexpected state at the second verified pause boundary.' }
            $checks.Add('An owned-target focus transition paused the next boundary again; no automatic resume or repeated action occurred.')
            [JXDesktopWindow]::SetForegroundWindow($script:handle) | Out-Null
            Invoke-Id 'DesktopResume'
        }
        Wait-Until { (Get-Status) -like 'All approved steps verified*' } 'Explicitly resumed plan did not verify all approved steps.' 20000
        $state = Get-OwnedState
        if ($state.Value -ne 'JX native approved second' -or $state.Invocations -ne 1) { throw 'Own fixture did not contain the exact verified approved effects.' }
        if ((Find-Id 'DesktopApprove').Current.IsEnabled) { throw 'Consumed approval remained enabled.' }
        Save-OwnWindow 'desktop-completed.png'; $checks.Add('Explicit Resume completed two exact readback-verified edits and one Invoke with the approved result-label postcondition; approval was consumed.')
        $stage = 'cancel paused task'; Invoke-Id 'GlobalDesktopStop'; Find-AndInspect
        Stage-Plan 'JX native cancel first' 'JX native cancel second' 'Applied: JX native approved second'; Approve-AndPause
        Invoke-Id 'GlobalDesktopStop'; Wait-Until { -not (Find-Id 'DesktopResume').Current.IsEnabled -and (Find-Id 'DesktopProcessFilter').Current.IsEnabled } 'Stop did not finish active plan cleanup.'
        Start-Sleep -Milliseconds 500
        if ((Get-OwnedState).Invocations -ne 1) { throw 'Stop ran the remaining Invoke or retried an earlier one.' }
        if ((Toggle-State 'DesktopActionConsent') -ne [Windows.Automation.ToggleState]::Off) { throw 'Stop retained action consent.' }
        $checks.Add('Global Stop canceled a second paused plan, cleared target/action consent and did not invoke or roll back already completed edits.')
    }
    $stage = 'revocation and shutdown'; Toggle-Id 'DesktopReadConsent'
    if ((Find-Id 'DesktopInspect').Current.IsEnabled -or (Find-Id 'DesktopApprove').Current.IsEnabled) { throw 'Read revocation left executable desktop state.' }
    Scroll-Workspace 0; Save-OwnWindow 'desktop-final-off.png'; Stop-TestApp
    $checks.Add('Read revocation disabled scoped actions and the integrated app shut down normally after cleanup.')
    [pscustomobject]@{ Success=$true; Scope='Real native WinUI product workflow against a test-owned WPF UIA window only; not Windows 11, arbitrary-app, accessibility or security acceptance.'; Theme=$Theme; ApplicationExecutable=$executable; VisualOnly=[bool]$VisualOnly; Checks=$checks.ToArray(); Evidence=$testRoot } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Output $reportPath; Get-Content -LiteralPath $reportPath -Encoding UTF8
}
catch {
    $script:stageHint = $null; try { $hint = Find-In $script:ui 'DesktopStageHint'; if ($null -ne $hint) { $script:stageHint = $hint.Current.Name } } catch {}
    if ($null -ne $script:ui -and $null -ne $script:process -and -not $script:process.HasExited) { try { Save-OwnWindow 'desktop-failure.png' } catch {} }
    [pscustomobject]@{ Success=$false; Stage=$stage; LastOperation=$script:lastOperation; LastButton=$script:lastButton; AfterCancelStatus=$script:afterCancelStatus; StageHint=$script:stageHint; ForegroundZeroAtStart=$script:foregroundZeroAtStart; ActivationSucceeded=$script:activationSucceeded; KeyboardFocusSucceeded=$script:keyboardFocusSucceeded; ForegroundZeroAtFailure=([JXDesktopWindow]::GetForegroundWindow() -eq [IntPtr]::Zero); Failure=$_.Exception.Message; Checks=$checks.ToArray(); Evidence=$testRoot } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Output $reportPath; throw
}
finally {
    if ($null -ne $script:process) { try { Stop-TestApp } catch { if (-not $script:process.HasExited) { $script:process.Kill(); $script:process.WaitForExit(5000) | Out-Null } }; $script:process.Dispose() }
    if ($null -ne $sourceProcess) {
        [IO.File]::WriteAllText(($sourceReport + '.stop'), '')
        if (-not $sourceProcess.WaitForExit(6000)) { $sourceProcess.Kill(); $sourceProcess.WaitForExit(3000) | Out-Null }
        $sourceProcess.Dispose()
    }
}
