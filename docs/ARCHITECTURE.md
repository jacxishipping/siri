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
| AI (Phase 2) | Provider adapters, SSE streaming, tool proposals | Core, never Windows execution |
| Security (Phase 2/4) | Credential vault, policy, approval tokens | Core, native credential APIs |
| Speech / Audio (Phase 3) | Separate wake-word, ASR, TTS, capture/VAD/playback | Core, worker threads |
| Tools / Automation (Phase 4/5) | Schemas, verified tools, durable typed plans | Core, Security, Windows |
| Vision (Phase 5) | Consent-mediated capture, OCR, model routing | Core, Security |
| Memory (Phase 6) | Authorized memory, search, retention, import/export | Core, Infrastructure |

The modular Microsoft.WindowsAppSDK.WinUI distribution is used instead of the aggregate package, avoiding unrelated AI/ML/widgets dependencies. Only implemented modules receive compiled projects. Future module directories have documentation rather than empty implementations pretending to be production features. Unit, integration, security and Windows tests evolve with implementations.

## Phase 1 presentation and lifecycle

NavigationView hosts Assistant, Conversation (including session-consented voice), Settings, Diagnostics and About. Show a native status orb, true capability states, OS/build/audio inventory and local storage health. Settings persist theme, notification icon, close behavior, activation shortcut and diagnostic-history consent. No startup, microphone, voice or provider toggle is offered until operational. UI updates use DispatcherQueue and asynchronous commands; INotifyPropertyChanged separates views from service operations. DI composes services only at the app boundary.

Use a per-user Local named mutex plus activation event for one instance. Second launch requests foreground activation of the existing window. Native notification-area integration uses Shell_NotifyIconW and a dedicated Win32 hidden/message window, with Open/Exit context menu and Explorer TaskbarCreated recovery. Ctrl+Alt+J uses RegisterHotKey(MOD_NOREPEAT); collisions are surfaced. Close-to-tray requires explicit preference and a successfully added icon; otherwise closing exits. Dispose hotkey, icon/window, activation handles and DI services on exit.

## Persistence and diagnostics

Default directory: `%LOCALAPPDATA%/JXAssistant`. Tests/smoke use an explicit isolated override. JSON stores nonsecret preferences only, validates enums and invariants, serializes operations and writes via same-directory temporary file/atomic replacement. Preserve malformed configuration as a timestamped corrupt file and visibly report recovery. Do not silently reset valid files after a permissions/I/O error.

SQLite uses parameterized SQL, WAL, foreign keys, busy timeout, transactional schema migration, schema-version rejection, cancellation, bounded retention and minimal opt-in lifecycle events. No conversations or personal memory in Phase 1. History can be disabled/deleted. Local JSON/SQLite are not encrypted; Windows account ACLs are the current boundary, not protection against administrators.

Structured ILoggerProvider uses a bounded background queue, daily/size rotation and retention. Log fixed operational messages, event IDs and exception type/HResult only; never exception messages/objects, user prompts, file contents, credentials, headers or settings bodies. Logging is distinct from opt-in diagnostic database history. Foundation initialization and preferences make no network requests. The conversation increment contacts only a saved, explicitly consented provider on Send.

## Packaging, identity and permissions

Start with an **unpackaged x64 self-contained** WinUI executable (`WindowsPackageType=None`, WindowsAppSDKSelfContained). No global runtime install, elevation, registry startup entry, signing certificate or store account is required. Manifest: asInvoker, supported Windows, PerMonitorV2. This is a build artifact, not an installer or signed release.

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

## AI and native tool evolution

Phase 2 increment implemented: configurable OpenAI-compatible/OpenAI Chat Completions, Anthropic Messages and Gemini generateContent protocols, endpoint/model/limits, current-user DPAPI credentials, cancellable bounded SSE/nonstreaming and total deadlines. Capability-aware routing/token budgeting and authorized real-provider acceptance remain pending. See AI_ENGINE.md. HTTPS except explicit loopback providers; never leak Authorization across redirects. Capability matrix distinguishes OpenAI-compatible behavior from actual OpenAI, Gemini, Anthropic and local adapter support. No paid test calls without approval.

The manual command increment uses Core CommandPermissions/CommandBroker and sealed typed requests; WindowsCommandBackend composes OS application discovery/activation, Core Audio, Win32 clipboard and held-handle scoped-file operations. CommandsViewModel/CommandsView are a separate native workspace, with exact immutable previews and a default-Cancel approval dialog. No AI executor is registered. Optional CommandSuggestions schemas and strict whole-batch parsing produce short-lived revocable drafts; ConversationViewModel exposes one-use review IDs, and explicit user navigation imports inputs into CommandsViewModel without preparing or running an action. Native data/results never enter provider context automatically. See AI_COMMAND_PROPOSALS.md and WINDOWS_COMMANDS.md for implemented limits, disposable native tests and pending acceptance.

Future AI tools must declare input/output schemas, capability/permission, timeout, cancellation, typed result and audit/verification. Unknown tools/arguments fail closed. Levels: 0 read-only, 1 low-risk, 2 sensitive, 3 destructive/high-impact. Sensitive/destructive approvals bind exact operations. Do not execute raw AI-generated PowerShell; use structured allowlists, controlled subprocesses, bounded stdout/stderr, kill-tree cancellation, exit-code and independent outcome verification. Execution policy is not a security boundary. Never bypass UAC or secure desktop. Default file deletion uses recycle bin.

## Local screen increment

`IScreenService`/`ScreenFrame`/`OcrPixels` define bounded, owned local image data. `WindowsScreenService` implements one-shot picker-mediated WGC and installed-language Windows OCR. `ScreenViewModel` and `ScreenView` form an independent default-off workspace with explicit source/language actions, deadlines, expiry, Stop and late-result suppression; DI performs no startup capture/OCR probe. No chat schema, model-context, command broker or planner consumes this data. Production entry always uses the OS picker; an internal friend-assembly seam supports only disposable own-process native tests. Backend capture/OCR and consent-only UI evidence do not prove picker approval. UIA/multistep/model-vision work remains unfinished. See SCREEN_TOOLS.md.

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

SDK inspection and builds must validate chosen signatures. NAudio.Wasapi 3.3.0 is the selected/pinned WASAPI wrapper; Microsoft System.Speech 11.0.0 supplies installed desktop SAPI recognition/TTS. Other local speech/KWS candidates remain evaluations, not shipped providers. The live bounded PCM pipeline, deliberate playback interruption and endpoint notifications are implemented; acoustic/Windows 11 acceptance and remaining advanced voice features are still pending. See VOICE_ENGINE.md for transport/EOF and safety details.