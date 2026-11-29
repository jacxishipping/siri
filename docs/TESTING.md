# Testing and acceptance

## Automated layers

`Test.ps1`: xUnit tests use real temporary JSON/SQLite/filesystem/logger services. Domain validation, bounds, malformed/oversized/locked files, atomic concurrent saves, cancellation, migrations, future-schema rejection, retention, count cap, history deletion and logging leakage are covered. View-model tests use a test-only inventory implementation; no test inventory is shipped in the application. Test cleanup resolves and bounds its unique directory before recursive deletion.

`Smoke-Test.ps1`: real unpackaged WinUI launch, HWND, schema, requested tray/hotkey registrations, JSON result and graceful exit. An explicit unique directory prevents changing real settings. Smoke success is not a full accessibility or Windows 11 certification.

`Test-Windows.ps1`: actual UI Automation controls save appearance/privacy/native preferences, then verify on disk; native icon and hotkey registration results are checked; second instance exits after activation; close hides a live process; actual Ctrl+Alt+J input restores the window; close-to-tray is then disabled through the UI and exit is verified; a second launch verifies persisted theme/history and native registrations. Own-window PrintWindow images allow visual inspection without implementing product screen capture.

`Test-FailureModes.ps1`: real corrupt-settings recovery, disabled integrations, an actual externally reserved hotkey conflict producing a failed result, and graceful close during initialization on three launches. No simulated API success is substituted.

Native input requires an interactive input desktop and may be rejected by Windows/UIPI/remote-session conditions. The test reports failures rather than bypassing these boundaries. An earlier foundation Release run passed, but the current voice regression run stopped when SendInput inserted 0 events with Win32Error 5. This is a current incomplete lifecycle run, not a pass; do not bypass the input boundary or infer Windows 11 repeatability.

## AI increment evidence

The xUnit suite now also verifies actual Windows DPAPI round trips/tamper/wrong-scope rejection; nonsecret settings/recovery; provider request serialization; credential isolation; streaming/nonstreaming; Unicode/multiline/BOM SSE; deadlines/cancellation; limits/truncation; conservative retries; server-body privacy; context pruning; immediate consent revocation; duplicate-send rejection; and blocked proposals. Real TcpListener tests prove first-token delivery before completion and production HttpClient redirect rejection. Test-only HTTP handlers/providers do not ship in the application.

`Test-Conversation.ps1` uses the actual WinUI controls and a deterministic loopback TCP fixture. It verifies endpoint/model/consent save without network probes, rendered responses/partial output, Stop and incomplete state, clearing/nonpersistence, restart and graceful exit. UIA waits for animated layout before requiring a control. It captures only its own test window. The fixture is not a real AI model and cannot establish provider quality/authentication acceptance.

`Test-Windows11Host.ps1` records OS product/build, display/audio inventory and an unrun manual matrix. Exit 2 rejects non-Windows-11 hosts. Exit 0 means only host eligibility; overall acceptance always remains false until separate hardware/manual evidence exists. Inventory never proves microphone permission or capture works.

## First voice increment evidence (limited scope)

The earlier manual-command xUnit report has 271 passing tests; the later AI-draft increment has 349 passing tests as recorded below. Voice tests cover consent in both view model/native service, explicit selection, no duplicate capture/fallback/retry, release vs cancel, device-failure revocation, late progress, lifetime/disposal, transcript/draft preservation and append-without-send, separate playback consent, rate/text bounds, sanitized errors, completed-answer-only readback, and invalidation of pending readback after Stop/navigation/deactivation.

Real Windows tests inspect installed endpoints/engines, reject unconsented/pre-canceled/previously released operations before capture, reject a nonexistent selected endpoint without fallback, process synthetic PCM silence through the actual SAPI recognition function, and synthesize to an in-memory WAV without selecting a speaker output. On this host: 0 capture endpoints, 1 dictation engine, 5 voices; the memory WAV was 123,268 bytes. Engine-specific tests cannot establish acoustic quality; if no installed recognizer exists their recognition branches cannot run. See `.artifacts/voice/native-capabilities.json` and the test result scope.

The actual-native Conversation harness now has 18 checks, including voice consent default-off/restart reset, explicit mic selection gating, review-only transcript append without AI requests, no transcript persistence, global idle indicator and disabled readback without a complete reply. It does not record physical audio or certify press/release/keyboard input. Own-window voice PNGs were inspected. It waits for toggle-state changes before proceeding; invoking two UIA toggles without waiting is not reliable evidence.

Additional tests exercise the live PCM ring buffer, complete-vs-temporary-read semantics, abort/cancellation, backlog/lifetime bounds, consumption before producer completion, and real SAPI partial/final dictation of generated speech while input remains open. `.artifacts/voice/live-pcm-proof.json` records the limited synthetic-audio scope and timestamp; it is not microphone or general ASR-quality proof. Endpoint-notification registration is reported in native capabilities, not equated with physical hot-unplug validation.

View-model tests cover intentional playback interruption with no input/output overlap, release/Stop/lifetime cancellation/consent loss during delayed playback cleanup, pending-work shutdown barriers, live-preview review boundaries, late-stage progress, audio overrun, selected/unrelated device changes, explicit reconnect recovery, rapid-reconnect loss handling and notification unsubscription. These fake-service tests do not prove physical audio behavior.

See `VOICE_ENGINE.md` for live-PTT limits and unimplemented wake-word/VAD/echo/noise/acoustic-barge-in/neural/streaming-playback requirements.

## Manual command increment evidence

`CommandBrokerTests`, `CommandsViewModelTests` and `WindowsCommandTests` cover default-off gates, no dispatch from preview, exact/single-use/expired/evicted approvals, revocation/cancel/busy cases, late-output suppression, audit constraints, valid/malformed Unicode and actual isolated filesystem behavior. Native file tests create only their own temporary files; traversal/reparse/hard-link/source/parent races, no-overwrite, 128 MiB and 200-entry limits are included. Repeated transfer tests guard native rename-buffer termination and held-handle lifetime.

`scripts/Test-Commands.ps1 -Configuration Release -FileOnly` passed five actual native UI checks: Windows App SDK folder picker chooses a test-owned folder, a separate approval is required before actual creation, result is read back, edits revoke approval, restart resets capabilities and app data contains no command targets. The report is `.artifacts/commands/cb72d1ea74e54857a1a0db94b0ef988b/commands-ui.json`; own-window PNG was inspected. Earlier default-off/clipboard-preview/canceled-confirmation checks passed separately without reading the clipboard; earlier combined attempts stopped at picker-harness discovery. A full combined run is not claimed. The picker path field required documented Win32 control messaging because it was not exposed by this host's UIA provider; this is not keyboard/Narrator acceptance.

`scripts/Test-NativeCommands.ps1 -Configuration Release -Mode Application` passed actual OS discovery and launching only the test-owned native probe executable, with process-image verification and cleanup. A uniquely named own Start Menu shortcut is removed in finally. Audio inventory only; no volume writes. Packaged activation is unverified.

Native clipboard core tests (`.artifacts/commands/isolated-clipboard.json`, seven checks) ran in a new private window station, followed by `-Mode ClipboardBoundaries` (`.artifacts/commands/native-6838b57e8a954c9d9bd5c523d37f0a64/isolated-clipboard.json`, six new checks). The disposable helper never reattaches the normal station; helper exit and private station release were verified. It tests real Win32 ownership/Unicode/sequence/bounds without accessing the interactive clipboard. It may fail if the account cannot create an isolated station; there is no elevation or real-clipboard fallback. The full combined native mode is available for future reproduction, not claimed as one recorded run.

All these results are Windows Server local evidence, not Windows 11, arbitrary application readiness, audible hardware, independent security review or completion of the full native-controls phase. See WINDOWS_COMMANDS.md.

## AI-origin draft increment evidence

Final Release build has zero warnings/errors; `.artifacts/tests/proposal-increment.trx` records 349 passed, zero failed/skipped. The 78 added cases cover the finite schemas, permission filtering, exact/duplicate/extra/unknown/mistyped arguments, safe relative inputs, batch all-or-nothing, context cost, all four request dialects, full-length escaped Unicode arguments, bounded larger clipboard-only SSE frames, default-off consent, complete-turn-only offers, one-use review IDs, configuration/key/permission/Stop revocation, queued UI cleanup, local target selection and late private-output suppression. Fake providers/backends remain test-only.

`scripts/Test-AiCommands.ps1 -Configuration Release` passed eight real native loopback/UI checks, including only an explicitly approved own-folder creation. Evidence: `.artifacts/ai-commands/87c0b4375c2f492c8d53726d8b9934a5/ai-commands-ui.json`. Separate `-VisualOnly` evidence at `.artifacts/ai-commands/b76af05436274ad4a77908171a146877/ai-commands-visual.json` captures dark 900x760 conversation/editor/default-Cancel confirmation and cancels without executing. Own-window images were inspected. The eight-check run preceded later clipboard-frame/status-copy and theme refinements; final protocol/regression tests and the targeted native visual build/check cover those refinements, not a claimed second full functional UI run. The visual harness scrolls its own controls into view before focusing and waits for dialog layout; an offscreen/background control must not be treated as an approved action or a reason to weaken focus-loss cancellation.

No personal clipboard, audible output change, arbitrary application launch, paid call or real model is used. These tests do not certify Windows 11, Narrator/keyboard/DPI/multimonitor, physical audio, provider model quality or a product desktop agent. See AI_COMMAND_PROPOSALS.md.

## Local screen increment evidence (limited scope)

Final screen-increment Release build: zero warnings/errors. `.artifacts/tests/screen-increment.trx`: 406/406 passed, including 57 screen-specific tests. Core/view-model screen tests exercise explicit consent/language/source gating, owned pixels, bounds/conversion, late/canceled/expired results and untrusted instruction text. Actual native own-window WGC/OCR passed ten checks in `.artifacts/screen/4dc38941642343be9f0e5c9640a4e4e0/native-screen.json`; only a freshly generated own-window fixture was captured. This test uses an internal own-process capture-item seam and does not prove native picker consent.

`scripts/Test-Screen.ps1 -Configuration Release -ConsentOnly` passed five native 900x760 dark-theme consent/metadata/revocation/Stop/navigation/restart checks at `.artifacts/screen-ui/d356398198244247a3155cf82e539062/screen-ui.json`. These did not capture or recognize an image in product UI. Full mode requires an interactive foreground window and real picker Cancel/own-source approval/preview/OCR. On this Server host, actual picker calls returned null and foreground HWND was zero; no picker thumbnail/private desktop was captured or substitute source selected. Full mode remains unverified, not passed by the limited mode. See SCREEN_TOOLS.md.

## Required manual Windows 11 matrix (pending)

- Clean Windows 11 x64 build 22000+ and current build: all deployment files present, no development tools, standard nonadministrator user.
- Light/dark/high contrast, system-theme change, 100/150/200% DPI, multiple monitors, small window and keyboard-only navigation.
- Narrator names, focus order, error/notice announcement and dialog focus trapping; UIA smoke is not an accessibility audit.
- Notification icon Open/Exit, overflow-area placement, Explorer restart and icon recovery, shortcut conflict, shortcut disable/unregister.
- Close-to-tray with/without available notification area, multiple launches, shutdown during initialization/save/refresh.
- Real microphone privacy allow/deny for desktop apps; hold/release by mouse and Space/Enter, accessible Start/Finish, capture loss/cancel/30-second cap, global indicator/Stop/Escape, focus/navigation/tray/shutdown cancellation, no automatic resumption/fallback on unplug, actual ASR accuracy and speaker playback/latency. Missing devices/engines, disabled audio services and remote sessions must fail honestly; inventory is not permission/capture evidence.
- Invalid/locked preferences, full/read-only disk, corrupted/newer database, recovery notices and no false completion.
- Diagnostic-history opt-in/disable/delete/retention; inspect logs for absence of user content and secrets.
- Measure actual startup/idle CPU/memory on Windows 11 hardware before declaring targets.

No paid provider test, recording, model download, destructive OS action or private-data inspection is part of these tests. Authorized real-provider testing is still required. Full acoustic voice/Windows 11 acceptance, native actions, desktop automation, persistent intelligence and release work require their own broader behavioral/security gates; these are not established by the limited tests above.