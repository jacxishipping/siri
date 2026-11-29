# Security and privacy

The app runs asInvoker. Microphone recording and spoken replies require separate, explicit session consent and user actions. It has no screen capture, third-party plugin execution, autonomous command execution or startup registration. A separate Windows commands workspace supports explicitly confirmed manual actions; chat cannot invoke it. Text conversation contacts a saved provider only on explicit Send after endpoint consent. SDK/NuGet traffic is development-time only; no automatic model download, provider probe or paid call is performed.

## Implemented AI boundaries

- Nonsecret preferences/AI configuration and opt-in diagnostic lifecycle records live in current-user LocalAppData. Ordinary JSON/SQLite are **not encrypted**; diagnostics are not conversation/personal memory.
- API keys are stored separately as current-user Windows DPAPI ciphertext, with endpoint/protocol-bound purpose entropy. Actual round-trip, tampering and wrong-scope tests exist. DPAPI is not a boundary against same-user malware or administrators; plaintext managed strings exist transiently during entry/request processing.
- Changing an endpoint/protocol never transfers its saved credential. Unsaved edits and toggled-off consent block sending immediately, including the keyboard/direct-send path. Saving a changed endpoint/protocol/model clears previous conversation context.
- HTTPS is required except literal loopback HTTP. URL userinfo, base-URL queries/fragments, redirects and cookies are rejected/disabled. Loopback services are still trusted only by the user's explicit endpoint choice; local HTTP is not TLS.
- Request context, response bytes, SSE lines/events, decoded text, tool fragments and transcript are bounded. Total deadlines and Stop propagate cancellation. Default retries are zero; optional retries apply only to explicit transient HTTP rejections before content. Partial/ambiguous failed requests are never replayed automatically. Cancellation cannot undo provider processing/charges.
- Prompts/responses/API keys/headers/server error bodies/arbitrary exception messages are not logged. Model output is untrusted plain text, not HTML or executable instructions. Tool proposals are structurally checked and blocked; no tool executor is offered in this increment.
- Conversations remain in session memory only; completed turns alone enter later context. Refused/filtered/incomplete/action-proposal turns do not. Clearing drops references, not a secure-erasure guarantee; OS pagefiles/crash dumps and provider retention are outside this promise. Deleting encrypted key files and SQLite records is not guaranteed physical erasure.

## Implemented first voice boundaries (hardware acceptance pending)

- Inventory does not capture or play audio. No microphone is automatically selected. Consent defaults off on each launch; the native service independently validates it before touching input/output.
- Capture uses only the chosen WASAPI endpoint, is bounded to 30 seconds/960,000 PCM bytes, and feeds a 128,000-byte live SAPI queue. Overrun discards the turn instead of dropping samples. The recorder stops/disposes before final input completion; live text stays provisional. No default-device routing/fallback or loopback recording. Endpoint notifications revoke lost selection/consent without auto-resumption.
- Audio is memory-only, cleared best-effort on release, never logged/written as a recording or sent by JX. Transcripts are session-only and require review/add followed by explicit Send to reach AI. This is not secure erasure of OS/SAPI/driver buffers, pagefiles or crash dumps.
- Only successful completed assistant plain text may enter automatic readback; no SSML, reasoning, tool arguments, refusals or incomplete text. Playback has separate consent, selected installed voice, bounded text/rate and cancellation. Stop/navigation/deactivation also invalidate late replies before they can start playback.
- Deliberate push-to-talk interruption awaits playback cleanup before opening a mic; release, Stop, loss or cancellation during that wait prevents a delayed recording. This is not acoustic barge-in. A global status and Stop remain outside scrolling. Cancellation only signals from the UI; native stop/disposal runs off-thread. Missing engines/devices fail honestly. Installed third-party SAPI engines remain separately trusted software; no JX cloud-speech provider or model download is configured.
- Physical microphone permissions, acoustic quality, hot-unplug, playback and Windows 11 accessibility/security acceptance are **not established** by inventory, synthetic-silence recognition, in-memory WAV synthesis or fake-service tests. See docs/VOICE_ENGINE.md.

## Implemented manual-command boundaries (limited acceptance)

- Session capabilities start off. Discovered app launch, selected-output audio, plain-text clipboard and a separately picked local folder are distinct grants. Changes revoke previews and signal cancellation. The in-process broker is an intent/approval boundary, not protection against code execution or same-user malware.
- Immutable exact previews expire after two minutes, have unpredictable one-use IDs, and are consumed even on busy/failing/interrupted attempts. A native default-Cancel confirmation precedes execution; model proposals are still blocked. One execution at a time, a 60-second deadline, native precondition checks and no blind retry. Stop cannot undo dispatched changes.
- Classic launch uses an OS-discovered existing executable, no arbitrary arguments or shell/elevation fallback, held image/path identities and process-image readback. Packaged activation is compiled but not independently accepted. Process identity is not application/task readiness. Audio uses a chosen render endpoint and property readback; audible changes were not exercised on this host.
- Clipboard preview reads a sequence number, never private text. Approval is required before bounded strict Unicode import or replacement. Writes warn that other formats are cleared. Development native clipboard tests used a disposable private window station; no interactive clipboard was read or changed. Windows clipboard history/cloud sync and shell recent-folder history remain outside JX's control.
- File commands are local-folder scoped: no traversal, device/ADS/UNC alias, reparse traversal, multiply linked source, overwrite, recursive operation or deletion. Parent/source identities are held/rechecked; copy uses bounded hashing and unique owned staging; no-overwrite publication/move occurs by native handle. Path/size bounds and race tests do not substitute for an independent security audit or compatibility with all filesystem/cloud providers.
- Command audit records carry fixed kind/phase enums and timestamps only. Paths, clipboard data, arguments and raw exceptions are not logged or persisted in JSON/SQLite/history. Displayed output clears on leaving the workspace; dropping managed references is not secure erasure. Windows may maintain its own state. UIA used by developer tests does not mean a product desktop-agent permission exists.

## Future-phase invariants, not implemented capabilities

- Untrusted document/web/screen/model data is not executable authority.
- Unknown tools fail closed; sensitive/high-impact operations require exact, expiring, one-use approval.
- Never bypass UAC, secure desktop or user consent. No silent background monitoring.
- Default deletion uses recycle bin. Permanent deletion and power/security changes require separate confirmations.
- Cancellation cannot be reported as success; never blindly retry non-idempotent operations.
- Untrusted plugins require capability brokering and process isolation.
- Voice/capture, native controls, automation, memory/routines, signing/update and provider-specific adapters require independent acceptance and security regression tests.

Do not include secrets in bug reports or chat. No independent security audit, authorized real-provider acceptance, production readiness, safe autonomous execution or signed release is claimed. Windows 11 hardware acceptance is pending on this Windows Server host. See docs/AI_ENGINE.md, docs/VOICE_ENGINE.md and DEVELOPMENT_STATUS.md.