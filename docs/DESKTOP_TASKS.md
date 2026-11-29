# Consented desktop tasks

This is a manually staged, bounded UI Automation increment, not an autonomous AI agent or general application-compatibility/security certification. The main app remains WinUI 3. Screen tools are separate; screenshots, OCR, chat and application text do not generate these plans or grant permission.

## Use the workspace

1. Open **Desktop tasks**. Read and action consent start off on each app launch. No discovery or helper starts merely because the workspace exists.
2. Enable local reading and enter an exact process basename, without `.exe`. Find its matching visible windows; JX does not select the first result. Choose one explicitly. Window labels include process ID and HWND to distinguish duplicate captions.
3. Read that window's controls. Inspection returns bounded names, automation IDs, runtime IDs and supported-pattern flags, not Text/Value pattern contents or screenshots. Names are untrusted metadata and can contain private or misleading text. Password controls/subtrees are excluded using the provider's IsPassword flag; this is not general secret detection.
4. Separately allow actions for that selected window. Select an exact target. Control labels and the final preview include automation/runtime identifiers to disambiguate identical names.
5. Stage at most eight typed steps. **Set text** replaces a writable UIA Edit control's exact value, including clearing it. **Invoke** requires a different nonsensitive result control and its exact expected Name. No coordinates, synthetic keys or unsupported-pattern fallback are available.
6. Enter the plan's intent and create an exact preview. Preparation reads selected editable values locally to bind preconditions, returning hashes rather than those current values. User-entered replacements and identifiers appear in the preview. Hashing is an identity/state check, not encryption or a secure-erasure promise. Nothing is uploaded to a model.
7. Review every target, replacement and postcondition in the separate native dialog. Cancel is the default. A preview expires after two monotonic minutes and is single-use; editing inputs, changing permissions/context or canceling discards it.
8. Pause waits for the current action and holds the next step. Resume is explicit and rechecks context/preconditions. Losing JX focus before execution clears pending context; during execution it requests a pause. An approved target may itself take focus, so another explicit Resume can be necessary. Leaving/hiding/closing, Escape, global Stop, revocation and shutdown cancel future work.

Stop is not rollback. Completed or dispatched effects can remain. A failed or uncertain step stops the plan without retries or later steps. Invoke verification establishes only that the pattern returned and the approved UI Name postcondition was observed; it does not establish email delivery, deletion or unrelated external effects.

## Native architecture and bounds

- Core defines immutable window/control/step contracts, session permissions and a serialized one-use plan runner. Window context binds HWND, PID, process creation time, thread, caption hash and process name; controls bind runtime ID, type, name/automation-ID hashes and window context. Reused or changed targets are rejected, not replaced by similarly named controls.
- The Windows proxy independently checks live permission versions and starts a fresh `AutomationHost/JXAssistant.AutomationHost.exe` per request. It assigns the child to a 512 MiB kill-on-close job before sending bounded JSON over private standard pipes. No service, HTTP endpoint, arbitrary command, plugin or elevation mechanism is exposed.
- The self-contained WindowsDesktop helper uses managed UI Automation on an MTA thread. The primary app does not reference its WPF assemblies at runtime. The helper is an on-demand worker, not a second application shell or a security sandbox against same-user malware or a malicious target/provider.
- Discovery requires the exact process filter and is bounded to 32 matching windows/2,048 enumerated windows; titles are queried only after process filtering. Targets must be visible, uncloaked, same-session top-level windows on a normal Default desktop, excluding JX itself and shell/desktop windows.
- Inspection is bounded to 128 controls/eight levels. UI snapshots expire after five minutes using a monotonic lease plus UTC expiry. Stop/revocation/navigation clear retained window/control metadata, user-entered values, drafts and previews; dropping managed/OS copies is not secure erasure.
- Preparation has a 30-second runner deadline, execution a five-minute deadline including pauses, each worker call a 12-second outer deadline and an eight-second cooperative inner budget. A provider can hang within a call; the proxy terminates its own worker. An uncertain post-dispatch outcome is never automatically replayed.
- Requests/responses are bounded to 262,144/524,288 characters, use nonce correlation and strict JSON/enum handling. Labels escape control/format characters; hashes use strict UTF-16 so malformed surrogates cannot collapse into replacement-character identities. Current editable values are bounded after provider access; no raw precondition values or exception text are returned/logged by the broker.
- Supported native operations are ValuePattern and InvokePattern with exact readback/postcondition checks. Normal OS/UIPI limits are not bypassed. Virtualized controls, browser/cross-process providers, changing captions and unsupported controls can fail closed and require a fresh inspection/plan.

The helper adds approximately 172 MiB to this self-contained development build and starts per call. Startup/per-step cost and production memory/latency still need measurement. Build and publish deploy the whole helper subdirectory; the primary directory must not contain a stray helper apphost. Publish also explicitly includes the app PRI and loose XBF resources; an earlier executable-only publish failed actual startup and is not a usable artifact.

## Verification on November 29, 2026

- Release xUnit: **458 passed, zero failed/skipped**, including **52 desktop-specific cases**. Coverage includes default-off/read-only boundaries, exact/single-use/expired approvals, clock rollback, sensitive/foreign targets, native substitution rejection, ordered preconditions, pause/resume/cancel/deadlines, late results, cache/context invalidation, input bounds and instruction-like metadata that cannot create/authorize a step.
- Native backend: `.artifacts/desktop/7f59ed3983a541e7bf651f035aa00416/native-desktop.json` records ten actual checks against a newly created WPF fixture, including password exclusion, real edits/invocation, pause/resume/cancel, no replay and uncertain-postcondition stopping. This is not arbitrary-app acceptance; a legacy Win32 fixture exposed no usable patterns on this host and no click/key fallback was added.
- Published product UI: `.artifacts/desktop-ui/4090338399c34d88a97c9d44cc8c19aa/desktop-ui.json` records nine completed native WinUI workflow checks against only the owned fixture. It includes real preview/Cancel, two exact edits, explicit focus-related pauses/resumes, one result-checked Invoke, a second paused plan canceled without rollback and normal app cleanup. The initial wrapper falsely rejected this completed worker because redirected process exit metadata was null; a separate probe reproduced that issue. The runner now retains its process handle and checks the native exit code. The workflow was not replayed just to recover the same result.
- The final published Light consent-only run `.artifacts/desktop-ui/64525f255f284c64bcfed2f13467141c/desktop-ui.json` plus `worker-exit.json` confirms default-off UI, consent alone performs no discovery/action, revocation and wrapper exit zero. Dark preview/confirmation/paused/completed and Light default-off own-window images are adjacent to those reports.
- Publish `.artifacts/publish-desktop/d323a397c6e841ff87330db1c1c4814c/app` includes app PRI/XBF and matching isolated helper binaries. Actual published native startup/database/graceful exit is recorded by `.artifacts/smoke/9765eaf448c74f21ab438dc02124c98a/report.json`. These are unsigned existing-host development artifacts, not installers or clean-machine proofs.

Artifacts are ignored by Git. Test data/windows were newly created; no personal application, clipboard, microphone, private screen or real provider was used. The successful reports do not erase earlier failed setup/foreground/publish experiments.

## Remaining gates

Actual Windows 11 hardware/standard-user, keyboard/Narrator/high-contrast/DPI/multimonitor, general UIA application coverage and independent security/injection-resistance acceptance remain pending. The current host is Windows Server 2025. Interactive product screen-picker approval/preview/OCR remain unverified separately. There is no consented model vision, AI-generated UI plan executor, durable/restart recovery, reminder/routine engine or signed/update-ready release. A subsequent separate opt-in local history/notes increment is documented in MEMORY_AND_HISTORY.md; it does not persist or authorize desktop tasks. The complete seven-stage objective remains active.

## Reproduce

After the documented restore/build and standalone NativeCommandProbe build:

```powershell
.\scripts\Test-Desktop.ps1 -Configuration Release -Theme Dark
.\scripts\Test-Desktop.ps1 -Configuration Release -Theme Light -ConsentOnly
.\scripts\Smoke-Test.ps1 -Configuration Release -ApplicationDirectory '<absolute published app directory>'
.\scripts\Test-Desktop.ps1 -Configuration Release -Theme Dark -ApplicationDirectory '<absolute published app directory>'
```

These are interactive, own-window tests. The UI harness positions only its spawned JX frame for 900 x 760 visual QA and focuses its own controls to model user interaction; this is not a product coordinate/input fallback. The outer 110-second watchdog can terminate only its own spawned worker tree. It does not waive focus-loss cancellation or auto-resume an uncertain task.
