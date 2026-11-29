# Named, manually approved routines

Updated November 29, 2026. This is a bounded routine-engine increment, not a completed hands-free assistant or production release. The complete seven-stage goal and eight-feature enhancement plan remain active; see ENHANCEMENT_PLAN.md.

## What is available

The native Routines workspace supports names such as **Start work** and **Focus mode**, ordered typed actions, reorder/remove/edit-by-recomposition, optional saved definitions, per-step live native previews, separate confirmations, verified results, cancellation and optional execution history. It uses the existing CommandPermissions and CommandBroker, not a second execution backend.

Supported actions are the broker's existing open-application, output-volume/mute, clipboard-read/write, selected-folder listing/create-folder/copy-file/move-file commands. No shell strings, coordinates, arbitrary keystrokes, scripting, elevation, destructive delete, shutdown, calendar, weather or simulated focus-settings actions were added. The separate UI Automation runner is not silently converted into a native command routine.

Examples must use targets explicitly chosen on the current device: Start work can open selected discovered apps in order; Focus mode can set a selected audio output and open selected work apps. These names do not enable Windows Focus settings, a timer or any unsupported capability.

## Use the workspace

1. Open Routines, name the session draft, then choose **Compose action**.
2. In Windows commands, enable only the current session's required capability. Choose an actual discovered app/output, or use the native folder picker for an explicit local folder scope.
3. Fill the typed inputs and choose **Add to routine draft**. This copies a manually authored request, never permission, backend state or approval. AI-origin drafts are rejected even after editing; a future AI planner needs its own provenance/revocation design.
4. Repeat to compose up to 16 actions. Inspect stored draft details, reorder or remove selected actions. Editing an existing action currently means remove/recompose/reorder, not an advanced visual workflow designer.
5. Optionally enable **saved routines** and explicitly save the definition. That opt-in is independent of execution-history consent. A session draft can run without either persistence opt-in.
6. Choose **Start routine**, then **Preview next action**. Starting does not prepare or execute any Windows action.
7. Inspect the exact live preview and separate Cancel-default native review. **Approve this action** authorizes only that one preview. After a verified result, create and approve a new preview for the next action.

Dependent steps are genuinely supported: creating a folder can be followed by copying into it because the copy is prepared only after the folder creation has been verified. Future state is never fabricated to prepare all actions in advance. File paths resolve against the folder explicitly selected for this session; a definition does not restore an old folder grant.

## Authority, ordering and uncertainty

- A run owns an immutable snapshot of its name and typed requests. UI editing is disabled while the run is active. Structural validation rejects unknown kinds, unused smuggled fields, invalid input and over-limit definitions.
- Only the exact in-memory RoutineApproval instance can approve the current run/index. Reconstructed records, old previews and replayed approval are rejected. The underlying broker consumes its preview once and independently rechecks permissions and native preconditions.
- A preview expires after two minutes. The runner additionally checks monotonic elapsed time so a backwards wall-clock adjustment cannot extend approval. Re-preview discards the previous broker preview.
- Only Verified advances the index. Unverified, rejected, interrupted and canceled results stop the run. A later action is not prepared, dispatched or silently retried.
- Permission changes request cancellation and discard the routine preview; disabling then re-enabling a capability cannot restore it. Navigation, hide/close, focus loss, global Stop and shutdown revoke pending routine work. An approved application launch can transfer focus without being misreported as canceled solely because its target opened; it does not authorize another action.
- Stop requests cooperative cancellation and waits for in-flight work to report its outcome. A dispatched action can already have changed Windows. Earlier verified changes remain; **cancellation is not rollback**. Start again creates a new run, not automatic recovery/replay of uncertain steps.
- Before dispatch, an opted-in journal commits Dispatching. A crash after that commit is conservatively uncertain, including the narrow crash window before the broker actually starts Windows work. Startup marks unfinished runs Interrupted; it never executes them.
- If a required pre-dispatch history write fails, no command is sent. A failure to save a later result leaves an explicit warning that disk history can still show an interrupted attempt. Native effects are not relabeled as undone.

The existing shared broker still serializes actual command execution. A routine is not a transaction, a permission lease for unrelated commands, an exactly-once guarantee or a rollback mechanism.

## Data and retention

Both durable options default off. The separate routines.db contains definitions and execution records, not native permission grants. Definitions can include private app/device IDs, relative paths and clipboard replacement text. History stores the routine name, action kinds, per-step outcomes and timestamps; it does not save native preview text, targets, clipboard contents, file listings, raw errors or result output. It is a limited outcome history, not a full target-level security audit.

Payloads use the existing current-user Windows DPAPI protector in purpose-bound chunks of at most 32 KiB. The purpose includes record ID, record kind, chunk position/count and total length. Protected identities/revisions/timestamps are checked against plaintext SQLite metadata. There is no plaintext fallback, automatic corrupt-store reset or newer-schema downgrade.

Limits: 100 saved definitions, 200 retained history records, 16 actions/run, 512 KiB serialized plaintext/record, 1 MiB protected record, 16 MiB total protected payload and 32 MiB database file. Definitions are never silently evicted. Oldest terminal history can roll out at the 200-record bound; active attempts are not chosen for that eviction. History retention is 1–365 days, default 30, enforced on startup/history access/writes/settings changes. Saved definitions do not expire. There is no closed-app retention service.

Turning a category off logically deletes its saved records; re-enabling does not resurrect them. Clearing/disabling history revokes generation tickets, so an in-flight old run cannot recreate it. Enabling history midway through a run does not backfill earlier activity. A failed durable privacy change is persistently disclosed because settings/data may remain on disk; retry before relying on an opt-out across restart.

Session drafts survive navigation so actions can be composed across workspaces; **New draft** or exit removes that draft from the current UI/session. Leaving the workspace clears displayed command output and cancels the run, but does not promise secure memory erasure. Windows clipboard history, opened apps, copied files and backups are outside routine deletion. SQLite metadata/settings remain readable. Same-user malware, administrators, rollback, copied databases and secure memory/disk erasure are outside DPAPI's boundary. Routines never enter AI context automatically.

Routine import/export, advanced visual editing, voice/schedule triggers and broader proactive execution are not implemented. They must not bypass per-step authorization when added.

## Implementation

- Core/Routines: typed serialization-safe actions, immutable definitions/run records, validation and RoutineRunner state machine.
- Infrastructure/Routines: separate serialized/versioned SQLite store and protected chunk codec.
- App: RoutineViewModel and Fluent RoutineView; explicit manual transfer from Windows commands; lifecycle/global Stop integration.
- No new network calls, accounts, microphone monitoring, background service, startup task or auto-execution trigger.

## Verification and evidence

Final Release regression: **640/640 passed, zero failed/skipped**, including **62 routine cases** in .artifacts/tests/routines-regression-final.trx. Earlier 578/514 counts belong to the reminder/personal milestones, not the current total. Routine tests cover typed round trips, 16-step/100-definition/200-history/serialized-size bounds, protected records and tamper/wrong-protector handling, revisions, opt-out generations, retention, interrupted recovery, live dependency ordering, exact identity/single use/monotonic expiry, permission revocation, stop during dispatch, direct CancelAsync waiting, journal failure and AI-origin transfer rejection. This does not establish physical audio or Windows 11 acceptance.

Native evidence is accumulated across distinct scopes, not claimed as one uninterrupted final full-workflow run:

- .artifacts/routines-ui/5005e9bf43774a008fc9ad4f272bae75/routines-ui.json: nine actual native workflow checks complete. The real folder picker selects only its own fixture; save/review Cancel is inert; the existing broker creates a folder then separately copies an owned file with content readback; restart preserves one definition and two terminal histories while restoring no permission; opt-out/purge/re-enable does not resurrect records. App shutdown confirms exit zero. The outer PowerShell wrapper incorrectly rejected its nullable managed worker ExitCode; native worker exit was not captured in this earlier probe. This is not a clean successful final wrapper run. Completed workflow stages were not replayed merely to hide that harness issue.
- .artifacts/routines-ui/9860a6f0119d4d4b8808a72448758219: focused current-engine published Dark probe, four checks, confirmed worker/app native exit zero. Stop after actual verified folder creation preserves that change, marks dependent CopyFile CanceledBeforeDispatch and creates no copy. The active run never silently continues. Screenshot inspected at 900×760.
- .artifacts/routines-ui/ed1b202810454fd7add210693575410c: final published Light visual/privacy/disclosure probe, three checks, confirmed worker/app native exit zero. Default drafting is visible, consent Cancel remains inert, and the command workspace explicitly distinguishes optional routine retention from transient command results. No command was dispatched in this scope. Light/Dark and action-review screenshots were inspected; this is not keyboard/Narrator/DPI/multimonitor certification.

Final published artifact: .artifacts/publish-routines/46a9c1f4e81d4afd906fe2cc76a66bf5/app. It contains app PRI, loose XBF including RoutineView, and isolated AutomationHost. Its publish-manifest.json records required-file hashes and explicitly does not claim release acceptance. The earlier focused cancellation artifact is 40268172806443ea8d2a6668e0763164; its routine engine is unchanged in the final artifact, which adds the command-retention disclosure.

A negative no-build publish at 4f3b0a3b7e594328a7e774ce090071b1 crashed before initialization: the new App assembly/PRI/XBF were combined with stale x64 Core/Infrastructure assemblies; that Core did not contain RoutineRunner. Evidence: .artifacts/routines-ui/0a91ecbefd6149adb4c5b1cc6f2bacd9. Full graph publication corrected the mismatch. scripts/Publish.ps1 now performs a locked project-graph restore and a real same-platform publish build, refuses nonempty output directories, verifies required resources/helper files and compares published native assemblies/resources with the just-built app. Do not use --no-build after a solution build with different dependency platform mappings. File/hash checks are not installation/signing/runtime acceptance.

## Reproduce

Use PowerShell from the repository root:

~~~powershell
.\scripts\Build.ps1 -Configuration Release -LockedMode
.\.tools\dotnet\dotnet.exe test tests\JXAssistant.Tests\JXAssistant.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~Routine
.\scripts\Publish.ps1 -Configuration Release -OutputDirectory C:\absolute\new-empty-artifact\app
.\scripts\Test-Routines.ps1 -Configuration Release -Theme Dark
.\scripts\Test-Routines.ps1 -Theme Dark -CancellationOnly -ApplicationDirectory C:\absolute\published-artifact\app
.\scripts\Test-Routines.ps1 -Theme Light -VisualOnly -ApplicationDirectory C:\absolute\published-artifact\app
~~~

QA uses isolated synthetic data/approved folders under .artifacts/routines-ui, exact owned process/window identity, native control patterns/owned folder-picker controls, unique modal template IDs plus names, bounded worker lifetime, and only its spawned process tree for cleanup. It does not read or change the real clipboard, launch arbitrary user apps or use coordinate/keyboard fallbacks. Windows 11 hardware, real-provider credentials, wake word/acoustic interruption, standard-user notifications/background scheduling, native personal export save, independent security/accessibility review and signed installation/update/rollback remain open gates.
