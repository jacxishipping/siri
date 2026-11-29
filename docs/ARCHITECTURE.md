# JX Assistant architecture

Discovery date: November 28, 2026. Current scope: native foundation plus a text-conversation development increment, not a finished autonomous assistant. See AI_ENGINE.md for implemented transport/credential/session details.

## Environment and version selection

The repository initially contains only Git metadata and no applicable AGENTS.md. Host: **Windows Server 2025 Datacenter, 10.0.26100, x64**, not Windows 11. .NET 8.0.34 runtimes are installed, with no SDK. Visual Studio Installer reports no installed instances/workloads. Windows Kits directories exist but Include is empty. Audio services run and PnP reports Remote Audio; physical microphone availability is not established. No recording was performed.

Microsoft's live stable metadata identifies .NET SDK **11.0.100**, released November 10, 2026, and Windows App SDK **2.7.0**, released November 17, 2026. Pin both, and Windows SDK BuildTools **10.0.28000.2957**; validate their compatibility through a real build and launch. SDK installation is private to ignored `.tools/dotnet`, SHA512-verified against Microsoft release metadata, without machine PATH, workload or registry changes. Target net11.0-windows10.0.26100.0, minimum Windows 11 build 22000. A native XAML proof-of-build precedes further implementation. Record unsupported combinations rather than assuming compatibility.

## Trust boundary and product behavior

Native C#/WinUI 3, Fluent Design and MVVM; no browser shell, Python application runtime, mandatory cloud or Ollama. Every capability reports Available, Unavailable or Error honestly. The chat engine cannot record audio, execute Windows commands or capture screens. Session-consented voice controls and separately approved native commands have independent boundaries. Text conversation requires explicit saved endpoint consent and Send. Unimplemented controls are absent or clearly disabled with an explanation, never fake working toggles.

Future execution: understand -> typed plan -> schema validation -> policy/approval -> bounded execution -> independent verification -> audit -> actual result. External content and model output are untrusted data. Providers cannot call Windows services directly. Approval binds exact parameters, plan revision, expiry, user and single execution, not a string in the conversation.

## Layers and dependency direction

| Module | Responsibilities | Dependencies |
| --- | --- | --- |
| App | WinUI views, view models, DI composition, lifecycle | Core, Infrastructure, Windows |
| Core | Preferences, state/results, interfaces | BCL only |
| Infrastructure | Atomic JSON preferences, SQLite migrations/events, bounded logging | Core, Microsoft.Data.Sqlite, logging |
| Windows | Notification icon, global hotkey, OS/audio discovery | Core, Win32/WinRT |
| AutomationHost | On-demand, isolated MTA UI Automation pattern access; no product window | Core, WindowsDesktop UIA/Win32 |
| AI (Phase 2) | Provider adapters, SSE streaming, tool proposals | Core, never Windows execution |
| Security (Phase 2/4) | Credential vault, policy, approval tokens | Core, native credential APIs |
| Speech / Audio (Phase 3) | Optional experimental local KWS, selected Windows SAPI ASR/TTS, bounded capture/VAD/playback | Core, worker threads |
| Tools / Automation (Phase 4/5) | Schemas, verified tools, durable typed plans | Core, Security, Windows |
| Vision (Phase 5) | Consent-mediated capture, OCR, model routing | Core, Security |
| Memory (Phase 6) | Authorized memory, search, retention, import/export | Core, Infrastructure |

The modular Microsoft.WindowsAppSDK.WinUI distribution is used instead of the aggregate package, avoiding unrelated AI/ML/widgets dependencies. Only implemented modules receive compiled projects. Future module directories have documentation rather than empty implementations pretending to be production features. Unit, integration, security and Windows tests evolve with implementations.

## Phase 1 presentation and lifecycle

NavigationView hosts Assistant, Conversation (including session-consented voice), Settings, Diagnostics and About. Show a native status orb, true capability states, OS/build/audio inventory and local storage health. Settings persist theme, notification icon, close behavior, activation shortcut and diagnostic-history consent. Microphone, speech and provider controls are exposed only with their operational consent flows. Sign-in startup now has its own separate reviewed Settings component rather than a saved enablement toggle; actual sign-in delivery remains unverified. UI updates use DispatcherQueue and asynchronous commands; INotifyPropertyChanged separates views from service operations. DI composes services only at the app boundary.

Use a per-user Local named mutex plus activation event for one instance. Second launch requests foreground activation of the existing window. Native notification-area integration uses Shell_NotifyIconW and a dedicated Win32 hidden/message window, with Open/Exit context menu and Explorer TaskbarCreated recovery. Ctrl+Alt+J uses RegisterHotKey(MOD_NOREPEAT); collisions are surfaced. Close-to-tray requires explicit preference and a successfully added icon; otherwise closing exits. Dispose hotkey, icon/window, activation handles and DI services on exit.

## Persistence and diagnostics

Default directory: `%LOCALAPPDATA%/JXAssistant`. Tests/smoke use an explicit isolated override. JSON stores nonsecret preferences only, validates enums and invariants, serializes operations and writes via same-directory temporary file/atomic replacement. Preserve malformed configuration as a timestamped corrupt file and visibly report recovery. Do not silently reset valid files after a permissions/I/O error.

SQLite uses parameterized SQL, WAL, foreign keys, busy timeout, transactional schema migration, schema-version rejection, cancellation, bounded retention and minimal opt-in lifecycle events. No conversations or personal memory in Phase 1. History can be disabled/deleted. Local JSON and diagnostic SQLite are not encrypted. The later personal repository protects content payloads with current-user DPAPI, but metadata/settings remain plaintext; neither is a boundary against administrators or same-user malware.

Structured ILoggerProvider uses a bounded background queue, daily/size rotation and retention. Log fixed operational messages, event IDs and exception type/HResult only; never exception messages/objects, user prompts, file contents, credentials, headers or settings bodies. Logging is distinct from opt-in diagnostic database history. Foundation initialization and preferences make no network requests. The conversation increment contacts only a saved, explicitly consented provider on Send.

## Packaging, identity and permissions

Start with an **unpackaged x64 self-contained** WinUI executable (`WindowsPackageType=None`, WindowsAppSDKSelfContained). No global runtime install, elevation, registry startup entry, signing certificate or store account is required. Optional current-user startup registration is installed only after its separate Settings approval, never by ordinary launch or saving preferences. Manifest: asInvoker, supported Windows, PerMonitorV2. This is a build artifact, not an installer or signed release.

If adopting Windows.Media.SpeechRecognition later, first introduce verified MSIX identity, microphone capability and privacy/consent handling. The implemented first voice pipeline instead uses desktop System.Speech/SAPI with explicit WASAPI endpoint capture in the unpackaged app; see VOICE_ENGINE.md. Do not assume that an unpackaged WinRT API reference implies usable recognition. Native GraphicsCapturePicker requires HWND initialization and user choice; consent cannot be replaced with a manifest flag. Packaged StartupTask remains explicit opt-in. Signing, trust, App Installer/update policy, rollback and clean-machine install/uninstall gates belong to Phase 7.

## Speech and wake-word evaluation

- **Windows.Media.SpeechRecognition:** native grammar/continuous APIs, package/permission/language dependencies; dictation may use online services. Not a general custom always-on keyword engine.
- **Windows.Media.SpeechSynthesis:** installed native voices, stream playback; voice quality varies. Cancellation must stop audio, not only synthesis.
- **Windows.Media.Audio or WASAPI:** native capture, explicit device/consent, worker-owned buffers and reconnect handling. No monitoring by default.
- **Local whisper.cpp/ONNX recognizer:** optional offline provider; approved model downloads, license and hardware benchmarks required.
- **Cloud speech:** optional, credentials/cost/network-consent required. Never transmit audio merely to test connectivity.
- **sherpa-onnx keyword spotting:** plausible local native KWS; inspect native bindings/model licenses, vocabulary constraints, false accepts and CPU before selection.
- **Porcupine:** local KWS alternative with access-key/license/custom-model provisioning constraints, not mandatory.
- **openWakeWord:** optional evaluation only; Python-first deployment is not acceptable as the main runtime, and a native ONNX path needs validation.

Separate IWakeWordProvider, ISpeechRecognizer, ISpeechSynthesizer, IAudioCapture, VAD and playback. Implement push-to-talk/half-duplex before promising acoustic barge-in. Expose device/permission/recording/transmission state independently. Immediate mute must end capture. Only offer custom phrases when the provider/model supports them.

The current reusable endpoint layer is Core SpeechEndpointDetector plus the existing bounded SapiPcmStream/native capture owner. VoiceInput explicitly selects PushToTalk or AutomaticEndpoint; only the latter requests communications capture and adds 20 ms PCM energy decisions. Accepted ASR segments can confirm activity, but the detector is not a wake-word provider or an authority to send/execute. VoiceUpdate reports calibration, terminal reason and limited processing capability separately. The single exclusive voice operation still prevents simultaneous capture/playback. No always-listening loop or new model/package is introduced. See VOICE_ENGINE.md for exact bounds, uncertainty and scoped evidence.

## AI and native tool evolution

Phase 2 increment implemented: configurable OpenAI-compatible/OpenAI Chat Completions, Anthropic Messages and Gemini generateContent protocols, endpoint/model/limits, current-user DPAPI credentials, cancellable bounded SSE/nonstreaming and total deadlines. Capability-aware routing/token budgeting and authorized real-provider acceptance remain pending. See AI_ENGINE.md. HTTPS except explicit loopback providers; never leak Authorization across redirects. Capability matrix distinguishes OpenAI-compatible behavior from actual OpenAI, Gemini, Anthropic and local adapter support. No paid test calls without approval.

The manual command increment uses Core CommandPermissions/CommandBroker and sealed typed requests; WindowsCommandBackend composes OS application discovery/activation, Core Audio, Win32 clipboard and held-handle scoped-file operations. CommandsViewModel/CommandsView are a separate native workspace, with exact immutable previews and a default-Cancel approval dialog. No AI executor is registered. Optional CommandSuggestions schemas and strict whole-batch parsing produce short-lived revocable drafts; ConversationViewModel exposes one-use review IDs, and explicit user navigation imports inputs into CommandsViewModel without preparing or running an action. Native data/results never enter provider context automatically. See AI_COMMAND_PROPOSALS.md and WINDOWS_COMMANDS.md for implemented limits, disposable native tests and pending acceptance.

Future AI tools must declare input/output schemas, capability/permission, timeout, cancellation, typed result and audit/verification. Unknown tools/arguments fail closed. Levels: 0 read-only, 1 low-risk, 2 sensitive, 3 destructive/high-impact. Sensitive/destructive approvals bind exact operations. Do not execute raw AI-generated PowerShell; use structured allowlists, controlled subprocesses, bounded stdout/stderr, kill-tree cancellation, exit-code and independent outcome verification. Execution policy is not a security boundary. Never bypass UAC or secure desktop. Default file deletion uses recycle bin.

## Ordered AI proposal increment (native handoff acceptance open)

Core TaskPlans exposes one strict permission-scoped outer proposal schema and validates the entire one-to-eight-step envelope before publication. ConversationContext accounts for the actual nested schema cost; the four existing provider adapters serialize the alternate plan tool. ConversationViewModel stamps the actual submitted request and issues one revocable, session-only source with the original five-minute deadline. Reviewed saved-context requests force proposal tools off.

TaskPlanExecution is a bounded session coordinator, not an autonomous executor. It requires strict earlier-Verified dependencies, reference-bound child suggestions and exact one-use native preview IDs. CommandsTaskPlans connects explicit native review to the existing CommandBroker; importing a plan or reviewing a step executes nothing. Each actual broker result is observed before cancellation cleanup, preserving known effects without enabling dependent work after cancellation. No first/next-step loop, result upload, persisted plan recovery or manual-routine transfer exists.

Idle focus loss clears approval and pauses review. Explicit resume revalidates the same source, permissions and deadline and still requires a fresh preview. Executing or uncertain work stops instead. Tests pass, including actual Windows backend effects, but native WinUI activation/approval handoff acceptance remains open on the Server host. See [AI_TASK_PLANS.md](AI_TASK_PLANS.md).

## Local screen increment

`IScreenService`/`ScreenFrame`/`OcrPixels` define bounded, owned local image data. `WindowsScreenService` implements one-shot picker-mediated WGC and installed-language Windows OCR. `ScreenViewModel` and `ScreenView` form an independent default-off workspace with explicit source/language actions, deadlines, expiry, Stop and late-result suppression; DI performs no startup capture/OCR probe. No chat schema, model-context, command broker or planner consumes this data. Production entry always uses the OS picker; an internal friend-assembly seam supports only disposable own-process native tests. Backend capture/OCR and consent-only UI evidence do not prove picker approval. UIA/multistep/model-vision work remains unfinished. See SCREEN_TOOLS.md.

## Consented desktop-task increment

Core/Automation owns immutable native identities, typed manual plans, session permissions and the one-use bounded runner. UiAutomationViewModel/View provides a separate default-off workbench with explicit process/window/control selection and exact native confirmation; it never imports app/OCR/model text into an action plan. WindowsUiAutomation independently checks permission versions and supervises fresh job-limited MTA AutomationHost processes over bounded private JSON. The WinUI shell does not load the helper's WPF UIA assemblies; the worker is not a sandbox against same-user malware or an elevation path.

Only supported writable Edit/ValuePattern and InvokePattern with an independent exact Name postcondition are implemented. Pause/Resume/Stop, focus handling, uncertain outcomes and cleanup preserve already completed effects, with no automatic retry or rollback. Build/publish copy the entire on-demand helper beneath AutomationHost; publication explicitly includes the app PRI/loose XBF files, which actual startup requires. A build-only/private project reference avoids leaking helper apphosts into the primary publish root. See DESKTOP_TASKS.md for deadlines, data reads, evidence and unimplemented coverage/recovery.

## Opt-in personal-data increment

Core `Memory` defines bounded personal-record/consent/history-ticket/export contracts. Infrastructure `SqlitePersonalStore` uses a separate versioned `personal.db`, serialized worker-thread operations, parameterized SQL, transactions, busy timeout, secure-delete requests and DELETE journaling (distinct from the diagnostic database's WAL). No encrypted-content fallback or automatic corrupt/newer-schema replacement is used. Consent flags and retention persist; immediate in-process revocation plus commit-time ticket checks prevent late history resurrection. `ProtectedPersonalCodec` chunks JSON within the existing DPAPI protector's size contract and binds each chunk to its identity/kind/position. This is protected payload storage, not whole-database encryption or anti-rollback protection.

The WinUI `PersonalViewModel`/view owns local search, manual notes/revisions, read-only history, delete/disable/retention and explicit plaintext export. A one-minute UI timer attempts retention while idle; launch and data access also prune. There is no closed-app service. `ConversationViewModel` captures consent before provider dispatch and separately reports persistence failures without relabeling a complete provider answer incomplete. Neither notes nor saved history automatically enter provider context. The explicit reference action refuses to replace an occupied composer and never sends. Native export uses an owned Windows App SDK picker and an independently guarded file writer; owned Server-host native Save/Cancel and pending-picker ordinary window-close checks now pass, without product changes; see PERSONAL_EXPORT_ACCEPTANCE.md. Reminders and manually approved routines now have separate repositories/services/workspaces described below; automatic triggers and broader proactive behavior remain unfinished. See MEMORY_AND_HISTORY.md.

## Reviewed personal import and compatible migration

PersonalImportRules strictly parses bounded whole version 1/2 exports. PersonalImportReader reads only an explicitly selected local JSON path. IPersonalImportStore/SqlitePersonalImports issue reference-bound monotonic two-minute reviews with current privacy/data epoch and a complete destination-kind baseline. Commit consumes review authority, rechecks persisted policy/baseline in one transaction, protects additions with the destination codec, enforces quotas and commits all or none. It never overwrites, evicts or executes imported content. Original creation/modification times remain; new IDs/revision 1/Imported origin distinguish external data from verified local history. Search, editor and saved-context disclosure retain that origin even after editing/restart.

PersonalViewModel/PersonalView connect a real owned native open picker to read-only per-record review with default Cancel, navigation/lifetime cancellation and temporary-byte clearing. Import invalidates earlier saved-context disclosure and never enables tools or provider use. Schema 0/1 upgrades transactionally to 2 with legacy Origin defaulting Local; future versions above 2 are refused. New exports use version 2. Full account/backup/downgrade recovery is not established. Separate later owned Server-host native Save/Cancel and ordinary window-close with import/export pickers pending pass; these are not Windows 11 or shell tray acceptance. See PERSONAL_EXPORT_ACCEPTANCE.md. See PERSONAL_IMPORT.md.

## Reviewed one-request personal context

Core `PersonalContextSnapshot` and `IPersonalContextSource` separate bounded saved records from disclosure authority: public value construction cannot forge the exact issued source lease. The store issues at most one current snapshot, binds it to its revocation epoch and a two-minute monotonic lifetime, and enforces separate kind consent and retention. Prepare/validate use serialized store access; validation rereads protected record identity/revisions/content and persisted privacy options, rejecting cross-instance edits, deletion, tampering and policy drift. Immediate in-process invalidation cancels active context requests where possible. The final current-snapshot check occurs immediately before provider handoff, not as an atomic database/network transaction. None of this establishes anti-rollback or same-user-malware protection.

The separate Conversation view-model partial owns explicit session-default-off local search, at most four selections/8,000 combined title/text characters, and an immutable review bound to the exact request, current/saved configuration and selection. The native default-Cancel dialog shows destination/protocol/model and the exact current-user JSON; approval stays disabled unless the complete multiline text is realized without loss (native line separators are canonicalized only for comparison). Cancel, edits, navigation/deactivation and source invalidation revoke the pending review. Reviewed requests force proposal capabilities to None, quote saved content as untrusted data and do not append their augmented turn or response to later conversation context. Automatic spoken readback is skipped; separately enabled history may persist the original question/answer, including information revealed by the answer. The legacy explicit reference-to-draft path remains ordinary user-copied text, not a revocable one-use lease. See MEMORY_AND_HISTORY.md and TESTING.md.

## Consented reminder increment

Core.Reminders defines validated local-zone schedules, immutable records/revisions, independent consent options, notification leases and ReminderService. Infrastructure.Reminders owns the separate serialized protected SQLite repository; it advances schedules and commits a durable Pending occurrence before external notification dispatch. Recovery marks an unfinished claim Uncertain instead of replaying it. The app's WindowsReminderNotifications adapter uses the Windows App SDK notification manager/builder only after explicit native-alert consent; keeping this adapter with the App SDK host avoids a fake cross-platform fallback. Default generic text and optional readable excerpts have different disclosure boundaries.

ReminderViewModel and the native view provide expiring exact review, revision-bound CRUD/snooze/dismiss, persistent privacy-failure warnings and navigation clearing. Background service events are marshalled through the window DispatcherQueue and refresh metadata/counts only, not unsaved editor/list content. Startup restores saved consent, and shutdown cancels/awaits scheduler/view-model work before service disposal. The global due InfoBar does not automatically activate the window. Runtime is open-app/tray only; closed-app background scheduling, automatic routine planning/triggers, broader proactive providers and standard-user notification/Windows 11 acceptance remain separate unfinished architecture/release gates. See REMINDERS.md.

## Named routine increment

Core.Routines adds immutable typed definitions, ordered run snapshots and RoutineRunner; it reuses CommandPermissions/CommandBroker for every native preparation/execution. An exact live step approval is consumed once, expires against monotonic elapsed time, and cannot advance on a nonverified result. Preparing after each verified step supports genuine file dependencies without inventing future state. Stop is cancellation, not rollback; permission/lifecycle changes revoke pending work and no background/voice/AI trigger executes a run.

Infrastructure.Routines owns routines.db and purpose-bound protected chunks. Definition and outcome-history storage are separate default-off options. Execution journaling commits Dispatching before the broker call; startup marks unfinished attempts Interrupted, never replays them. Consent generations prevent old runs recreating deleted history; pre-dispatch journal failure blocks dispatch, while post-dispatch persistence failure explicitly leaves uncertainty. History contains names/kinds/outcomes/times, not targets or command outputs. The App workspace exposes native review, composition transfer, history and privacy/retention controls. See ROUTINES.md for exact bounds and evidence, and ENHANCEMENT_PLAN.md for all remaining tracks.

Project publication must build the same platform dependency graph rather than reuse a differently mapped solution's stale output. scripts/Publish.ps1 validates required native files and hashes against the just-built app; those checks do not establish signing or release acceptance.

## Explicit current-user sign-in startup

Core exposes immutable registration snapshots and an inspect/apply contract. The Windows service owns one fixed current-user Run REG_SZ value and a serialization gate; it inspects without repair, validates local executable/data paths root-first against reparse points, bounds/strictly decodes registry strings, reconstructs the exact Windows-quoted command and refuses conflicting targets. Apply reinspects the reviewed snapshot, checks cancellation before mutation and verifies readback. A failed or cancelled attempt is not rollback and is not replayed automatically.

SignInStartupViewModel owns two-minute monotonic, exact-instance, single-use reviews and revocation. A native read-only ContentDialog checks the complete disclosure and defaults to Cancel. The Settings view is separate from preference saving; no preference can silently reinstall the entry. App DI owns the service/view model; navigation/deactivation/Stop/shutdown revoke review and shutdown waits for in-flight work. The publish manifest includes SignInStartupView.xbf among 14 required files.

This is not a provider/command/routine capability and grants no microphone or automatic execution permissions. It starts the ordinary visible app with its fixed data directory, not a closed-app scheduler. Registration state is not proof of actual OS sign-in launch or Startup apps policy enablement. Signed installation, update/uninstall migration, standard-user Windows 11 sign-in and background reminder scheduling remain separate open gates. See SIGN_IN_STARTUP.md for current evidence, including the historical 955/956 ordered-plan failure. Its later parent/child revocation-order fix and current 960/960 regression are recorded in AI_TASK_PLANS.md; full native plan handoff remains open.

## Verification gates and risks

Build/test coherent milestones; launch actual WinUI with an isolated smoke data directory and verify HWND, database and graceful exit. Server-host success is not Windows 11 acceptance. Windows 11 manual lifecycle/settings/theme/tray/hotkey/accessibility acceptance remains mandatory. The user-authorized expanded roadmap permits implementation progress while that external gate is pending; Server-host AI development does not satisfy or waive it. No physical audio, latency, clean-install, MSIX, security review or production-readiness claims from compilation. UIA/visual checks supplement manual testing. Performance targets remain unmeasured until tested on real Windows 11 hardware.

Risks: missing desktop XAML tools, Server runtime support, interactive-session limitations, tray availability in remote sessions, package-identity speech constraints, hardware brightness/audio controls, UIA coverage/UIPI, local-model licensing and CPU, credentials in untrusted endpoints, app-data migrations and cancellation of destructive work.

## Official references checked November 28, 2026

- https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json
- https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json
- https://learn.microsoft.com/windows/apps/windows-app-sdk/stable-channel
- https://api.nuget.org/v3-flatcontainer/microsoft.windowsappsdk/2.7.0/microsoft.windowsappsdk.nuspec
- https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps
- https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-self-contained-apps
- https://learn.microsoft.com/windows/apps/design/input/speech-recognition
- https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-registerhotkey
- https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shell_notifyiconw

Additional API references: https://learn.microsoft.com/uwp/api/windows.devices.enumeration.deviceinformation.findallasync and https://learn.microsoft.com/windows/apps/windows-app-sdk/windowing/windowing-overview .

SDK inspection and builds must validate chosen signatures. NAudio.Wasapi 3.3.0 is the selected/pinned WASAPI wrapper; Microsoft System.Speech 11.0.0 supplies installed desktop SAPI recognition/TTS. Other local speech/KWS candidates remain evaluations, not shipped providers. The live bounded PCM pipeline, explicit automatic endpoint mode/communications request, deliberate playback interruption and endpoint notifications are implemented; acoustic/Windows 11 acceptance and remaining advanced voice features are still pending. See VOICE_ENGINE.md for transport/EOF and safety details.