# JX Assistant

A real native Windows assistant foundation: **C# / .NET 11, WinUI 3, Windows App SDK 2.7**. No Electron, Tauri, web shell, Python runtime, cloud requirement or simulated OS commands.

Third-party dependency/model notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

**This is a development build, not a finished voice assistant.** The native foundation, four chat protocols, session-consented Windows desktop speech with explicit one-utterance pause detection and a manually approved Windows commands workspace with optional AI-origin drafts are implemented with limited local verification. Authorized real-provider, physical-audio and Windows 11 acceptance remain pending. An experimental one-shot local wake word now starts one selected-engine dictation turn behind separate default-off consents; measured false-wake and physical acceptance remains open. Acoustic barge-in, automatic AI execution and autonomous desktop control remain unavailable. Opt-in encrypted local history, user-authored memory notes and manually authored reminders are available. Running-app reminders and named, manually reviewed routines are real; standard-user Windows notification delivery, closed-app scheduling, automatic routine triggers and broader proactive features remain unfinished. See [development status](DEVELOPMENT_STATUS.md) and the [roadmap](IMPLEMENTATION_ROADMAP.md).

## What works

- Fluent native dashboard, settings, diagnostics and about/privacy views; light/dark/system themes.
- Native conversation workspace with configurable endpoint/model, streaming or nonstreaming replies, Stop, explicit failure/incomplete states and in-memory context.
- Current-user Windows DPAPI credential storage, bound to the exact normalized endpoint/protocol. Keys are not written to ordinary configuration, SQLite or logs.
- Endpoint consent and explicit Send; no probes or automatic paid calls. Unsaved configuration changes and consent revocation block Send immediately.
- Bounded HTTP/SSE parsing, HTTPS/literal-loopback validation, no redirects/cookies, total deadlines and conservative configurable retries.
- Validated, atomically saved local preferences with visible corrupt-file recovery.
- Real versioned SQLite database, opt-in bounded lifecycle history, retention and confirmed clearing.
- Content-free, bounded/rotated structured diagnostic logging.
- Session-default-off Windows command permissions, exact expiring previews, separate approval, cancellation and native result readback.
- Named ordered routines reusing that broker, live per-action review, verified-only advancement, cancellation and optional protected definitions/outcome history.
- Opt-in protected personal notes/history with explicit local search and exact, one-use saved-context review before an AI request; no silent recall.
- Real notification-area icon with Open/Exit; optional close-to-tray with a safe exit fallback.
- Optional Ctrl+Alt+J activation, visible registration failures and single-instance activation.
- Actual OS and audio-endpoint inventory. Enumeration does **not** grant microphone permission or record audio.
- Cancellation-aware initialization/operations, graceful shutdown and isolated native smoke mode.

## Configure text conversation

Open **Conversation**, choose the implemented API protocol, enter your provider's versioned base URL and exact model ID, and optionally enter its API key. The local default URL does not start or install a model server. OpenAI-compatible/local uses `max_tokens`; OpenAI Chat Completions uses `max_completion_tokens`. Temperature is omitted unless explicitly enabled. Native Anthropic Messages (explicitly pinned to supported version 2023-06-01) and Gemini generateContent adapters are also implemented. Anthropic workspace ID is optional when required by the key; Gemini keys are sent in a header, not the URL.

Explicitly allow sending to the endpoint, then **Save configuration**. Saving is local only. **Send** or Ctrl+Enter submits the current prompt and bounded completed context to the saved provider; provider charges/retention policies may apply. Stop cancels without claiming to undo remote processing or charges. No credentials or paid-provider approval were provided during automated development tests, which use a clearly labeled deterministic loopback fixture rather than a real model.

Provider context stays in session memory. Local history is off by default; when separately enabled before sending, completed ordinary text turns are protected and saved locally. New conversation clears session context, not saved history; changing the provider endpoint/protocol/model also clears session context. Saved history and notes are not automatically recalled or sent. Incomplete, filtered, refused and action-proposal turns are not reused as successful context. Chat cannot execute actions. Optional AI-origin drafts require separate review and human approval in Windows commands.

## Optional Windows desktop speech

In **Conversation > Voice and microphone**, refresh devices/engines, explicitly select a microphone and enable microphone access for this session. Hold **Hold to talk** (or Space/Enter while focused) and release to transcribe; **Start recording / Finish recording** provides an accessible alternative. The live pipeline recognizes while capturing, with provisional text and at most 30 seconds of input. Optional **wake phrase + one-turn dictation** is separate: verify user-supplied local model files, review their terms and enable distinct session consents before starting. A match captures one utterance through the selected Windows dictation engine; review it before Add/Send. Nothing is sent to JX automatically. Monitoring stops after 15 minutes, cancellation, page exit or deactivation and does not rearm. Setup and limits: [WAKE_WORDS.md](docs/WAKE_WORDS.md).

Review the transcript and **Add transcript to Message**; this appends without sending. Explicit **Send** then shares text with the configured AI endpoint. Audio is not saved or submitted by JX. Separately opt into **Speak completed replies**, choose an installed desktop voice and rate, or read the latest completed answer. Output uses the Windows default playback device. Voice consents and the voice editor do not persist across restart. Once reviewed transcript text is explicitly added and sent as a chat message, enabled local chat history can save the completed text turn.

Activity status and Stop remain outside the scroll area. The Windows commands workspace shows its own command status/Stop after canceling voice; other views retain the voice indicator and **Stop voice**. Stop/Escape, navigating away, hiding, app deactivation or shutdown cancels audio and invalidates pending automatic readback. Endpoint notifications revoke a disconnected mic selection/consent; a reconnected/default mic is never selected or started automatically. Refresh, reselect and renew consent to recover. See `docs/VOICE_ENGINE.md` for limits, trusted-engine assumptions and pending physical/Windows 11 tests.

## Manually approved Windows commands

Open **Windows commands**. Capabilities start off on every launch. Enable only the categories you need; refresh allowed applications/audio outputs, or choose a local folder using the native folder picker. A selected folder is not a whole-filesystem grant, and it is not saved by JX.

Choose an action and exact target, then **Create action preview**. Previewing reads authorized metadata but does not run the action or read clipboard text. **Review and run…** opens a separate confirmation with Cancel as the default. Approvals expire after two minutes, are single-use and are revoked by edits, permission changes, Stop, navigation or deactivation. After **Approve and run**, check the verified/rejected/unverified result. Stop is not rollback; never blindly retry an uncertain effect.

Supported requests: discovered application launch with no arbitrary arguments, selected-output volume/mute, bounded plain-text clipboard read/write, and selected-folder list/create/copy/move of regular files. Copy is limited to 128 MiB, no overwrite; traversal/reparse/hard-link content escapes are rejected. Clipboard text is limited to 16,384 UTF-16 characters and is imported only after approval. Results stay in session memory, not command history. Windows clipboard history/cloud sync, shell recent-folder history and other applications are outside JX's control.

Chat cannot execute these actions. No PowerShell, recursive/deletion operation, arbitrary program arguments, window-management automation or elevation fallback is exposed. Packaged activation and actual audio changes still need independent acceptance; see [command architecture and evidence](docs/WINDOWS_COMMANDS.md).

### Optional AI action drafts

First grant only the needed capabilities in **Windows commands**; file actions also require a selected local folder. In **Conversation > Windows action suggestions**, enable **Offer action drafts for this session**, then explicitly Send a request. This extra consent starts off on every launch and is not saved.

A supported model may return draft cards. **Review in Windows commands...** imports inputs only, not an approval or an executable preview. Compare the original request with the proposed inputs, select any unresolved installed application or audio output, create an exact native preview, and separately approve it. Audio targets always require local selection; application names resolve automatically only to a unique exact discovered display name.

Only fixed, permission-scoped proposal schemas are offered to the provider. Local inventory, selected absolute scope paths, clipboard contents and native results are not automatically uploaded. There is no automatic tool loop. Drafts expire after five minutes; Stop, new chat requests, configuration/key changes and permission changes revoke their source. Edits require a fresh preview. Results remain in the Windows workspace and do not enter later AI context. See [proposal boundaries and evidence](docs/AI_COMMAND_PROPOSALS.md).

### Ordered AI task plans (native handoff acceptance open)

An additional session-default-off mode can propose one named plan containing one to eight supported Windows actions. Review the original request, typed steps and dependencies; each step still needs a fresh native preview and separate default-Cancel approval through the existing broker. Only Verified results permit the next explicit review. Idle focus loss pauses review; explicit resume restores no approval or deadline. There is no automatic execution, retry, rollback, routine transfer or result upload.

The AI-plan increment passed 818 tests, including 57 plan-specific cases and two real, separately approved Windows file-backend effects. Native WinUI acceptance remains open: the final Dark probe paused before first approval and Light stopped at its foreground guard. This is not an autonomous agent or Windows 11 certification. See [ordered task plans and exact evidence](docs/AI_TASK_PLANS.md).

## Local screen capture and OCR

Open **Screen tools**, enable session-only consent and explicitly check Windows availability. **Capture once...** requires a fresh Windows picker selection for one frozen frame; select an installed OCR language and explicitly **Read text locally**. Screen content is untrusted data, never instructions or action permission, and is not automatically sent to chat, spoken, saved or executed. Stop/navigation/hiding/revocation/expiry clear the context; there is no background monitor or capture fallback.

Actual own-window native capture and Windows OCR are verified on this Server host. The native UI's default-off consent controls are verified, but interactive picker approval, product preview/OCR and Windows 11 hardware acceptance remain unverified. This is not complete screen understanding or a desktop agent. See [workflow, limits and precise evidence](docs/SCREEN_TOOLS.md).

## Manually staged desktop tasks

Open **Desktop tasks** for default-off, separately consented UI Automation. Enter an exact process name, explicitly select its window, inspect bounded control metadata, then enable actions and manually stage up to eight exact Edit/Invoke steps. Create a fresh preview and separately confirm; Pause/Resume/Stop remain outside the scroll area. App/screen/model text never supplies authority or generates these plans. Preparation reads current editable values locally for precondition hashes; nothing is sent to a model. Stop is not rollback.

The isolated native helper and owned-window workflow are verified locally, including a published app with real edits/result-checked invocation and explicit pauses/cancellation. This is not general app, Windows 11 or security certification; durable recovery and AI planning remain unfinished. See [desktop tasks](docs/DESKTOP_TASKS.md) for limits, evidence and reproduction. Published builds must include app PRI/XBF resources and the entire `AutomationHost` subdirectory.

## Opt-in memory and history

Open **Memory & history** for separate, default-off local-history and personal-note consent. Completed text turns save only if history consent was already enabled when the request began and remains valid at commit. Notes are explicitly authored or imported after review; neither saved notes nor history automatically enter AI prompts. Search, note editing, selected/all deletion, plaintext JSON export and 1-365-day retention controls are implemented. Disabling a data kind logically deletes its saved records; failures are explicitly reported and can leave on-disk settings/data intact. Conversation now offers separately enabled saved-context selection for one request: at most four current records/8,000 title/text characters, exact destination/model/JSON disclosure, default Cancel and expiring one-use approval. Ordinary Send cannot bypass this review. No Windows action tools or automatic spoken readback are enabled for that request; its augmented question/answer are excluded from later AI context. Separately opted-in history can still save the original question/answer, which may reveal saved information. User-copied ordinary drafts retain normal chat behavior. Structured preferences, full account/downgrade recovery, further optional recall, automatic routine triggers and broader proactive features remain open. Reminders are a separate opt-in workspace with their own limits and acceptance gates. See [MEMORY_AND_HISTORY.md](docs/MEMORY_AND_HISTORY.md).

### Reviewed JSON import and compatible migration

Memory & history now offers explicit native selection of one version 1/2 JX export, complete read-only per-record review and separate default-Cancel approval. Import adds new protected records with Imported provenance, preserves original age/content, skips exact duplicates/expired entries, and never overwrites or evicts existing data. Storage permission remains separate. Compatible schema 1 payloads upgrade to schema 2; this is not a production rollback or account-recovery system.

The earlier import regression passed 898 tests, including 80 import cases and actual Windows DPAPI migration/import; it is not a claim that the latest full suite is clean. Staged owned native checks verify review/Cancel, approved commit, persistent Unicode readback and duplicate refusal; Light review/Cancel also passes. Four later owned Server-host stages pass actual native export Save/Cancel and ordinary native window-close while either import/export picker is pending (12 checks, app/worker exits zero). At that export milestone, no completed import approval was replayed, no product code changed and the 898-test regression was not rerun. Windows 11/accessibility, shell tray behavior, account recovery and release acceptance remain open. See [import boundaries](docs/PERSONAL_IMPORT.md) and [exact native export evidence](docs/PERSONAL_EXPORT_ACCEPTANCE.md).

## Opt-in reminders

Open **Reminders** for separately consented local once/daily/weekly schedules, exact native save previews, local search/edit/delete, 10-minute snooze, Dismiss, quiet hours, retention and disable-and-purge. Due attention updates while JX remains open, including in the tray; reminders never execute their text or contact AI. Scheduling while JX is closed/asleep is not implemented. Windows alerts and sharing readable details are independent default-off choices; this elevated Server host verifies honest native refusal, not successful standard-user notification delivery. See [REMINDERS.md](docs/REMINDERS.md) for precise behavior, accumulated owned-data evidence and remaining acceptance.

## Named routines

Open **Routines**, name a draft, then compose supported typed actions in **Windows commands > Add to routine draft**. Reorder/remove actions and optionally enable separate local-definition/history storage. **Start routine** executes nothing by itself: each action needs a fresh exact native preview and its own Cancel-default confirmation. Only a verified result unlocks the next action; dependent create-folder/copy workflows are supported. Stop does not roll back earlier changes or replay uncertain work. AI-origin drafts cannot be transferred into manual routines.

Saved definitions and execution history are independent default-off opt-ins with current-user-protected payloads, deletion and bounded retention. Definitions can contain private paths or clipboard replacement text; outcome history excludes targets/outputs. No voice, schedule, startup, background or AI trigger runs a routine. See [ROUTINES.md](docs/ROUTINES.md) for limits/evidence and [the full eight-feature plan](docs/ENHANCEMENT_PLAN.md) for unfinished enhancements.

## Explicit sign-in startup (limited acceptance)

Settings now offers separate default-off current-user sign-in registration, exact read-only command/data disclosure, default Cancel, one-use expiry, conflict refusal and verified removal. It opens the ordinary visible app; it grants no microphone, AI, command/routine or closed-app scheduling permission. Native Dark registration/restart/removal and Light review/Cancel pass eight checks; the temporary QA entry was removed. Actual sign-in/standard-user Windows 11 and signed-release acceptance remain open.

All 58 startup cases pass. The startup-milestone full regression retained a task-plan failure (955/956); a later deterministic reproducer exposed obsolete child cleanup clearing a replacement plan. The parent/child revocation ordering is now fixed and the latest full regression passes **960/960**, including four new lifecycle cases. This does not establish full native plan handoff or Windows 11 acceptance; see [task-plan evidence](docs/AI_TASK_PLANS.md). See [startup boundaries, evidence and recovery limits](docs/SIGN_IN_STARTUP.md).

## Build and run

Windows x64, internet for initial Microsoft SDK/NuGet restore. Product target: Windows 11 build 22000 or later. No administrator privileges, Visual Studio install or cloud account is required for the unpackaged development build.

From the repository in PowerShell:

```powershell
.\scripts\Bootstrap.ps1
.\scripts\Build.ps1
.\scripts\Test.ps1
.\scripts\Smoke-Test.ps1
.\scripts\Run.ps1
```

Bootstrap downloads pinned .NET SDK 11.0.100 from Microsoft, verifies its SHA512 using Microsoft's release metadata, and extracts it to ignored `.tools/dotnet`. It does not modify machine PATH, install workloads, trust certificates or change execution policy. Build references NuGet Windows SDK BuildTools 10.0.28000.2957, so an installed Windows SDK/Visual Studio is not required on the verified host. `global.json` pins the SDK; `packages.lock.json` files pin package graphs. Use `Build.ps1 -LockedMode` in CI. PowerShell scripts must be run from a trusted checkout according to your own execution policy.

```powershell
.\scripts\Build.ps1 -Configuration Release -LockedMode
.\scripts\Test.ps1 -Configuration Release
.\scripts\Test-Windows.ps1 -Configuration Release
.\scripts\Test-FailureModes.ps1 -Configuration Release
.\scripts\Test-Conversation.ps1 -Configuration Release
.\scripts\Test-Windows11Host.ps1
```

`Test-Windows.ps1` requires an interactive Windows desktop. It operates only on a fresh isolated JX app-data directory, uses UI Automation to save settings, verifies tray/hotkey registration, second-instance activation, close-to-tray, real global shortcut restoration, graceful exit and persistent state after restart. It briefly sends the registered Ctrl+Alt+J shortcut to Windows and captures **only its own test window** for visual QA. Do not run concurrent copies of the native tests; they intentionally reserve the same shortcut.

The executable and **all adjacent self-contained deployment files** are under:

`src/JXAssistant.App/bin/x64/Release/net11.0-windows10.0.26100.0/win-x64/`

Do not copy the exe alone. This folder is an unsigned development artifact, not an installer or clean-machine release. See [packaging](installer/README.md).

For a coherent unsigned artifact, run `scripts/Publish.ps1 -Configuration Release -OutputDirectory <new-or-empty-absolute-folder>`. It performs locked same-project/platform restore and an actual publish build, checks native resources/helper files and matching assembly hashes. Do not substitute `--no-build` after a solution build with different dependency platform mappings; stale dependencies can produce an app that builds yet cannot initialize. Publishing is not signing, installation/update/rollback or runtime acceptance.

## Local data and privacy

Default: `%LOCALAPPDATA%\JXAssistant`.

| Item | Contents |
| --- | --- |
| `settings.json` | Nonsecret preferences only; saved on explicit Save |
| `ai-settings.json` | Nonsecret protocol, endpoint, model, limits and explicit sending consent |
| `credentials/<scope>.bin` | Current-user DPAPI ciphertext bound to the endpoint/protocol; saved only when a key is supplied |
| `jxassistant.db` | Schema and optional start/stop/settings-save event types, at most 1,000 retained events |
| `personal.db` | Separate opt-in history/notes; content protected by current-user DPAPI, metadata/settings unencrypted; 200 turns, 200 notes, shared 16 MiB protected-content cap |
| `reminders.db` | Separate opt-in schedules; current-user DPAPI payloads, unencrypted timing/count/privacy metadata; 200 records / 8 MiB protected-content cap |
| `routines.db` | Separate default-off definitions/outcome history; current-user DPAPI payloads, unencrypted ID/revision/time/privacy metadata; 100 definitions / 200 history records / 16 MiB protected content |
| `logs/jx-*.jsonl` | Fixed event names/IDs and exception type/HResult, at most seven rotated files |

Diagnostic history is **off by default**. Disabling it stops new lifecycle records, but existing records remain until cleared or expired. Clear requires confirmation. Logical SQLite deletion is not a secure-erasure guarantee. Logs remain separate for operational errors and contain no prompt/audio/screenshot/key/exception-message content. Ordinary configuration and diagnostic SQLite are not encrypted. API-key files and the separate opted-in personal-content payloads receive current-user DPAPI protection; metadata and privacy settings do not. This is not a boundary against same-user malware or administrators. Opted-in completed text turns may be saved in protected local history; JX cannot guarantee memory/pagefile secure erasure or control provider retention. Runtime network requests occur only on explicit consented Send. See [SECURITY.md](SECURITY.md).

`--data-dir <absolute-directory>` changes the local directory. `--smoke-test <absolute-report-path>` requires an explicit data directory and launches the actual native window, verifies HWND/database/requested native registrations, writes JSON and exits. Test artifacts live in ignored `.artifacts/`; tests never overwrite normal user settings.

`Test-Conversation.ps1` exercises the actual native UI against an isolated deterministic loopback HTTP server, including streaming, Stop, incomplete labeling, clearing, restart and nonpersistence. It is not real-model acceptance. `Test-Windows11Host.ps1` inventories the host and emits a pending manual matrix; exit 2 correctly rejects this Server host, while exit 0 means host eligibility only, never overall acceptance.

## Structure and next gate

- `src/JXAssistant.App`: WinUI views/MVVM and DI composition.
- `src/JXAssistant.Core`: platform-neutral contracts and validated state.
- `src/JXAssistant.Infrastructure`: JSON, SQLite and structured logs.
- `src/JXAssistant.Windows`: native notification/hotkey/single-instance, speech, inventory and typed Windows command backends.
- `src/JXAssistant.AutomationHost`: self-contained on-demand UIA worker, separate from the WinUI shell; deployed under `AutomationHost`.
- `tests/JXAssistant.Tests`: unit, integration and security test folders; native UI tests are separate PowerShell scripts.
- `tests/JXAssistant.NativeCommandProbe`: standalone disposable native test helper, not part of the application or an AI tool.
- `docs/ARCHITECTURE.md`: system design, future module boundaries, speech/KWS evaluation, permissions and source references.

Future modules are documented rather than shipped as empty implementations. **The current development host is Windows Server 2025, not Windows 11.** Server launch/test success does not satisfy the Windows 11 acceptance gate. Supported Windows 11 lifecycle, theme, tray, keyboard, accessibility and physical-audio verification remain required. User-authorized implementation is advancing while these external acceptance gates remain explicitly unverified.