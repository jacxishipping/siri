# Development status

Updated November 29, 2026.

## Summary

**The foundation, four native chat protocols, bounded live push-to-talk/desktop speech and manually approved Windows commands with optional AI-origin drafts are implemented with limited local verification. Windows 11, physical audio and authorized real-provider acceptance are still pending.** This is not a completed voice assistant or production release. The user-authorized expanded roadmap is advancing without pretending the Server host passes Windows 11 gates. The full voice/native-controls/desktop-agent/memory/routines/release objective remains unfinished.

## Discovery and environment

- Repository initially empty apart from Git metadata; no applicable AGENTS.md. No prior source was overwritten. The initial milestone was later committed and pushed at the user request; current AI development changes are a subsequent worktree increment.
- Host: Windows Server 2025 Datacenter 10.0.26100 x64, not Windows 11.
- Initial toolchain: .NET 8.0.34 runtime only, no SDK/Visual Studio instances; Windows Kits Include empty. Git was not on PATH.
- AudioSrv/AudioEndpointBuilder running, Remote Audio endpoint reported. No physical microphone or recording verified.
- Official Microsoft release/API documentation and NuGet metadata inspected before selecting APIs; architecture/speech/identity/security evaluation written before implementation.
- Private stable SDK 11.0.100 downloaded from Microsoft and SHA512 verified. Windows App SDK WinUI 2.7.0, Windows SDK BuildTools 10.0.28000.2957, and .NET 11 packages are pinned; package lock files are present.
- No global SDK/workload installation, machine PATH change, signing trust, cloud resources, paid calls, model downloads or irreversible OS change. The initial dotnet first run automatically created an untrusted localhost development certificate; only that exact certificate was removed after checking its development OID, thumbprint and creation-time correlation. Scripts now disable development-certificate generation.
- The bundled apply_patch launcher returned Access denied. New files were created with scoped UTF-8 writes. The new solution is maintained explicitly because the installed dotnet sln add command failed on duplicate referenced-project discovery.

## Implemented

- Native WinUI/Fluent dashboard, settings, diagnostics, about/privacy, static status visual and real busy state.
- MVVM, interfaces, DI, cancellation-aware operations, graceful initialization/shutdown and per-user single-instance activation.
- Validated atomic JSON preferences, visible corrupt-file recovery preserving the source, theme selection and application.
- Real transactional/versioned SQLite initialization, opt-in lifecycle records, retention/count limits and confirmed history clearing. No personal or conversational memory.
- Bounded asynchronous structured logs with fixed operational names and no user payloads/exception messages; rotation and retention.
- Real Shell_NotifyIcon integration, Open/Exit menu implementation, optional close-to-tray with a fallback, RegisterHotKey activation/collision reporting, and Explorer-restart recovery code.
- Live native OS/runtime/audio-endpoint inventory without recording or requesting capture permission.
- Reproducible bootstrap/build/run/test scripts, locked restore, self-contained unpackaged x64 output and isolated native smoke reports/screenshots.

## AI increment implemented

- Native Conversation navigation/view, plain-text selectable transcript, Ctrl+Enter Send, Stop, session clearing and saved endpoint/model/request-limit settings.
- Four native protocol adapters: OpenAI-compatible, OpenAI Chat Completions, Anthropic Messages (2023-06-01) and Gemini generateContent. Optional streaming/nonstreaming and temperature controls are protocol-aware. No model/server is bundled or downloaded; real-provider acceptance remains pending.
- Current-user Windows DPAPI vault with endpoint/protocol-scoped entropy, atomic key replacement and explicit key removal. Actual DPAPI round-trip, tampering and wrong-scope tests passed.
- Explicit endpoint consent; unsaved changes/consent-off block sending immediately, including direct send calls. Initialization/save/restart do not contact providers.
- HTTPS or literal-loopback HTTP only, no redirects/cookies, bounded request context/SSE/response/tool fragments, cancellation, total deadlines, and retries only for explicit transient rejections before content. No automatic retry of partial/ambiguous requests.
- In-memory completed-turn context only, cleared on endpoint/protocol/model change. Incomplete/refused/filtered/blocked-action turns are not reused. Model tool proposals cannot execute anything.
- Deterministic real-loopback and actual-native-UI integration tests are clearly labeled test fixtures, not evidence of real model quality or provider authorization.

## Live voice increment implemented (not full voice acceptance)

- Session-only microphone and spoken-reply consent, explicit microphone selection, installed recognizer/language and voice/rate selection. Inventory does not start audio. No model/language pack is downloaded.
- Selected-endpoint NAudio.Wasapi 3.3.0 shared PCM feeds live Microsoft System.Speech 11.0.0 dictation: 128,000-byte queue, 30-second/960,000-byte lifetime bound, provisional text, release finalization, abort/unblocking/clearing and fail-closed overrun. No wake word or background listening.
- Reviewed transcript appends without sending/overwriting the composer; only explicit Send reaches AI. Successful completed plain-text replies alone may be spoken; separate speech consent, limits and cancellation. Stop/navigation/deactivation invalidate even late automatic readback.
- Global status/Stop outside scroll area; pointer release/cancel/capture-loss and handled keyboard event paths; accessible Start/Finish; shutdown awaits cleanup. Actual physical input/acoustic behavior is not yet certified.
- Native endpoint state/add/remove/default notifications feed UI-safe recovery notices. Selected loss discards the turn and revokes selection/consent; reconnect/default changes never auto-select or record. Deliberate push-to-talk interruption awaits playback cleanup; releasing/canceling during that wait prevents late capture. Audio buffers are cleared best-effort, not promised secure erasure.
- Native nonrecording probe: 0 capture endpoints, 1 desktop recognizer, 5 voices, actual 123,268-byte in-memory synthesized WAV. Synthetic-silence recognition used the production SAPI recognition function. Actual SAPI also consumed live PCM and produced provisional/final dictation of generated speech before the producer ended; see `.artifacts/voice/live-pcm-proof.json`. These are not physical recording/playback or general quality evidence.

## Manual Windows commands increment

- Core typed permission broker, independent native backend checks, exact immutable two-minute/single-use previews, native default-Cancel confirmation, one execution at a time, Stop/revocation and honest unverified/after-dispatch outcomes. No automatic retry or rollback claim.
- OS application discovery; classic no-argument launch proved with a newly built test-owned executable and temporary own Start Menu shortcut, cleaned afterward. Packaged activation is compiled but unverified. Core Audio inventory/readback code exists; no audible volume/mute change was made.
- Clipboard read/write ran only on a newly created private window station in a single-use helper process: seven core checks, then six boundary checks (padding, maximum prefix, oversized/unterminated/malformed UTF-16 and invalid replacement). The normal clipboard was never accessed; private station release was checked after helper exit.
- Scoped files: actual temporary-folder list/create/copy/move, SHA-256/no-overwrite publication, source/parent identity changes, traversal/reparse/hard-link rejection and limits. Native UI folder selection → preview → separate approval → actual folder creation/readback passed five file-workflow checks. Earlier separate default-off and canceled clipboard-dialog checks did not read clipboard text; a single combined full UI run is not claimed.
- A targeted three-check native lifecycle run verified close-to-tray cancels approval, second-instance restoration reactivates the command workspace, fresh previews work after restoration and normal exit completes. Root Escape now has a single activity-cancellation handler; actual keyboard acceptance remains pending. Evidence: `.artifacts/commands/b3cc5bd61ffb4ea6ba53811308c7145b/commands-ui.json`.
- Paths/results/capabilities/scopes are not app-persisted. Product automation/UIA, autonomous AI execution, recycling, PowerShell and full native-control/Windows 11 acceptance remain unfinished. See docs/WINDOWS_COMMANDS.md.

## AI-origin draft review increment

- Additional session-default-off consent offers only fixed schemas for currently enabled native capabilities; file schemas also require an explicitly selected folder. No inventory or absolute scope path is supplied to the model automatically.
- Strict complete-batch validation, bounded counts/arguments, duplicate/extra/unknown field rejection and typed inputs. Each locally minted review ID can be taken once; drafts carry the original user request, permission version, five-minute expiry and revocation token.
- Explicit review imports inputs only. Native preview and separate default-Cancel human approval remain mandatory; there is no conversation executor, automatic tool loop or result upload. Stop, configuration/key/permission changes and new requests revoke the origin and suppress late private output.
- Final Release solution build: zero warnings/errors. Final xUnit report: 349 passed, zero failed/skipped. All four protocols also passed escaped full-length Unicode clipboard-draft streaming tests with opt-in, still-bounded frame limits.
- Native eight-check loopback/UI workflow verified actual approved folder creation, cancel/edit/Stop boundaries, invalid-batch refusal, context/result non-upload, restart default-off and nonpersistence. Light layout and a separate dark 900x760 review/confirmation were inspected; the confirmation now follows the selected application theme. These are Server-host/own-fixture tests, not authorized real-model, physical-audio, keyboard/accessibility or Windows 11 acceptance. See docs/AI_COMMAND_PROPOSALS.md for exact evidence and sequence.

## Local screen increment (full desktop-agent phase unfinished)

- Integrated a separate session-default-off Screen tools workspace: explicit API/language metadata check, real Windows picker for each one-shot WGC frame, preview and separately requested installed-language local OCR. No screenshot/OCR enters AI, speech, commands, history or an automatic export path.
- Owned/bounded image buffers, OCR text/line/word limits, no alternate capture/language/provider fallback, expiry, Stop/revocation/navigation/hide/shutdown cleanup and late-result suppression. Native source labels are bounded/escaped; screen text remains untrusted data, not authorization. Managed buffers are wiped best-effort; OS/GPU/string erasure is not guaranteed.
- Actual owned-window WGC and Windows OCR passed ten backend checks at `.artifacts/screen/4dc38941642343be9f0e5c9640a4e4e0/native-screen.json`. Fresh own fixture text was recognized, not a precomputed result. A native engine maximum of 10,000 exposed and corrected a mistaken engine-limit/frame-limit conflation, with regression tests.
- Five actual dark 900x760 native consent-only UI checks passed at `.artifacts/screen-ui/d356398198244247a3155cf82e539062/screen-ui.json`. Product picker attempts returned null with foreground HWND zero; interactive picker approval/Cancel, product preview/OCR and Windows 11/physical-display acceptance remain unverified. The backend own-window test seam does not prove picker approval. See docs/SCREEN_TOOLS.md.
- Final full Release build: zero warnings/errors. Final `.artifacts/tests/screen-increment.trx`: 406/406 passed, including 57 screen-specific tests; expiry also rejects wall-clock rollback. The consent-only UI run preceded the final null-selection/expiry refinements; the final suite covers those refinements. Final changed-page dark 900x760 visual/default-off QA is at `.artifacts/screen-ui/4980f8d049e240c2851fdf280a7ca631/visual.json`; its PNG was inspected with no clipping of visible controls or global Stop.
- Model vision sharing, UI Automation, multistep approved task execution/pause/resume/cancel/recovery, injection resistance at those action boundaries and all other open seven-stage gates remain unfinished.

## Verified command results

| Command | Actual result |
| --- | --- |
| Initial native proof build/launch | Compiled; native HWND observed; normal close exited 0 |
| `scripts/Build.ps1 -Configuration Release -LockedMode` | Passed, zero warnings and zero errors |
| `scripts/Test.ps1 -Configuration Release` | Earlier run: 271 passed, zero failed, zero skipped (foundation, four chat protocols, actual DPAPI/loopback, limited voice and command broker/viewmodel/native-file tests) |
| `scripts/Smoke-Test.ps1 -Configuration Release` | Actual WinUI launch; nonzero HWND; schema 1; tray added; zero default diagnostic records; clean exit 0 |
| `scripts/Test-Windows.ps1 -Configuration Release` | Historical 10-check pass; current voice regression incomplete: SendInput inserted 0, Win32Error 5. Not a current full pass |
| `scripts/Test-FailureModes.ps1 -Configuration Release` | All 4 failure-mode groups passed, including 3 early-close launches |
| `scripts/Test-Conversation.ps1 -Configuration Release` | All 18 actual-native-UI/deterministic-loopback and nonrecording voice-control checks passed |
| `scripts/Test-Windows11Host.ps1` | Correctly returned exit 2: Server is not an eligible Windows 11 workstation; overall acceptance remains false |

Native lifecycle checks: UIA save of real preferences, dark-theme persistence, tray registration, hotkey registration, second-instance activation/exit, close-to-tray, real Ctrl+Alt+J restoration, graceful exit and SQLite history after restart. Screenshots of the actual light dashboard/dark settings were opened and visually inspected; caption-theme contrast was corrected and reverified.

Failure-mode groups: corrupt settings are preserved/recovered, disabled tray/hotkey remain unregistered, an independently reserved real shortcut forces an honest failed smoke result, and shutting down while initialization is in flight exits cleanly on three launches.

One initial native test attempt raced atomic replacement while reading settings; the test reader now explicitly allows delete sharing and transient I/O retry, rather than interfering with the app's write. One subsequent SendInput attempt was rejected on the remote host; the helper now captures count/Win32 error for diagnosis, and a later complete Release run passed. Do not infer unrestricted or consistently available desktop input from this host. Supported Windows 11 repeatability remains a release gate.

## Evidence in this checkout

- `.artifacts/tests/jxassistant.trx`: earlier manual-command Release results (271/271).
- `.artifacts/tests/proposal-increment.trx`: final AI-draft increment Release results (349/349).
- `.artifacts/ai-commands/87c0b4375c2f492c8d53726d8b9934a5/ai-commands-ui.json`: eight functional native loopback checks; adjacent light-mode own-window PNGs.
- `.artifacts/ai-commands/b76af05436274ad4a77908171a146877/ai-commands-visual.json`: later dark 900x760 review/confirmation, canceled without execution; own-window rendering inspected.
- `.artifacts/smoke/bc7c96c8e24742529a5b90f135fe174a/report.json`: manual-command native smoke, initialization 2221 ms on this host, not a performance target.
- `.artifacts/windows/e213ff7484a84aabb9b820981cc33636/windows-tests.json`: historical successful foundation lifecycle checks, not a current voice-regression pass; adjacent actual-window PNGs and restart report. Current incomplete run: `.artifacts/windows/332ed138a9914c52b664fab9a4383a89/` and `.artifacts/voice-Test-Windows.log` (SendInput rejected).
- `.artifacts/failure-modes/c821387a8d3940128c277c2940d180c9/failure-modes.json`: current successful Release failure cases.
- `.artifacts/conversation/198693f698d84e51bbfd2c8e2a932ad1/conversation-tests.json`: 18-check native conversation/nonrecording-voice report and adjacent own-window PNGs; voice input/output layouts were visually inspected. `.artifacts/voice/native-capabilities.json`: limited native speech probe.
- `.artifacts/acceptance/current-host.json`: factual host/display/audio inventory and unrun manual checklist; Server-host rejection verified.

Artifacts are intentionally ignored by Git and are not normal user app data. Each native test used its own directory; no test changed normal `%LOCALAPPDATA%/JXAssistant` settings.

## Remaining acceptance gates and limitations

- Windows 11 clean-machine standard-user launch/install compatibility, Narrator/keyboard audit, high contrast/DPI/multimonitor and resize checks.
- Manual notification-menu interaction/overflow behavior and Explorer restart recovery; registration is tested, these visual/lifecycle cases are not yet certified.
- Physical audio, permissions, disconnection, wake-word accuracy and acoustic latency; endpoint enumeration is not capture verification.
- Production performance targets, independent security review, signed MSIX/installer, clean update/rollback/uninstall.
- Ordinary JSON/SQLite are not encrypted. Only credential files use current-user DPAPI; same-user malware/administrators remain outside its protection boundary. Logical diagnostic/key deletion and session clearing are not secure-erasure guarantees. Operational logs remain separate from diagnostic-history consent.
- Authorized real-provider conversation remains unverified; no real credentials or paid calls were used. Four native protocol adapters exist; capability-aware routing/token budgeting remain pending. Live desktop speech, deliberate interruption and endpoint notifications exist; wake word, acoustic barge-in, autonomous AI execution, broader app/window management, recycle/deletion/PowerShell, automation/UIA product tools, model-based screen understanding, personal memory, routines, proactive monitoring and release updates remain unimplemented. Manual commands exist with the acceptance limits in docs/WINDOWS_COMMANDS.md. The UI does not simulate them.

See `docs/ARCHITECTURE.md`, `docs/VOICE_ENGINE.md`, `docs/TESTING.md`, `IMPLEMENTATION_ROADMAP.md`, `SECURITY.md`, and `installer/README.md` for decisions and the next gates.
