# Voice engine implementation and acceptance

## Implemented native pipeline

The unpackaged desktop app uses Microsoft's System.Speech 11.0.0 desktop SAPI recognition/synthesis and selected-endpoint WASAPI capture through NAudio.Wasapi 3.3.0. It does not use Windows.Media.SpeechRecognition or assume its MSIX identity/permission requirements are satisfied. Installed desktop dictation engines and enabled voices are enumerated, not assumed to exist on Windows 11. Missing engines/devices fail honestly; no model, language pack, account or software is installed automatically. IVoiceService keeps the implementation replaceable by a separately evaluated speech provider.

WASAPI shared-mode input requests mono 16-bit PCM at 16 kHz through the Windows audio engine's conversion. Only the explicitly selected active capture endpoint ID is opened. No default-device stream routing or loopback/system-output capture is enabled. Unsupported formats/privacy denials fail rather than changing devices or bypassing Windows controls.

## Live PCM and provisional text

WASAPI now feeds SAPI while the hold is active rather than waiting for release. SapiPcmStream is a bounded, non-rewindable producer/consumer adapter: 128,000 queued bytes (four seconds of this format), at most 960,000 lifetime bytes / 30 seconds of capture. Producer writes do not wait for the recognizer. Queue overrun fails the entire turn instead of silently dropping or corrupting audio. Consumed queue regions and aborted buffers are cleared best-effort. This is not secure erasure of copies in the OS, driver, SAPI, managed strings, pagefile or crash dumps.

The pinned System.Speech SpStreamWrapper snapshots Stream.Length and forwards one managed Read per COM read. The adapter reports unknown length (-1) while live and fulfills the requested read until producer completion/abort. Returning a short temporary read caused the actual installed engine to end input prematurely; the corrected behavior is regression-tested against real SAPI. Position queries are supported, not arbitrary seeking. No recording file is used.

SAPI hypotheses and recognized segments update a provisional preview while capturing. The local confidence threshold is 0.35, not a calibrated quality guarantee. Only after release/Finish does the recorder stop/dispose, the input producer complete and the final transcript become reviewable. Stop, cancellation, overrun or loss discards the turn. Late queued capture updates cannot change the indicator back to recording after finalization. Recognition has a 45-second deadline from recognition start; capture itself remains limited to 30 seconds.

Live preview is neither a reviewed transcript nor an AI request. The user must review and Add transcript to Message (append without overwriting), then explicitly Send to share text with the consented AI endpoint. No spoken intent directly executes an OS command.

## Deliberate interruption and endpoint recovery

Push-to-talk / Start can interrupt an existing spoken reply when mic selection and session consent are valid. Playback is canceled and fully cleaned up before any microphone opens; input/output do not overlap. Releasing, pressing Stop, losing consent/device, deactivation or shutdown while playback is still stopping invalidates the pending recording. A later cleanup must not start a microphone the user has already released. WhenIdle includes this transition so shutdown cannot dispose the service early. This is deliberate button/key interruption, not acoustic or hands-free barge-in.

Core Audio endpoint state/add/remove/default notifications are registered on inventory when supported. Native notifications are marshalled into the view-model context; no audio device is opened by receiving a notification. Selected-mic loss revokes selection/consent and cancels the turn. Even a delayed disconnect after rapid reconnection conservatively invalidates that selected mic. Reconnection/default-device changes never resume capture or choose another mic: refresh, explicit selection and renewed consent are required. If notification registration fails, inventory reports that manual refresh is necessary; WASAPI capture failures still fail the turn. Notification registrations are disposed on shutdown.

## Privacy, UI and playback invariants

- Inventory does not record or play audio. Mic and spoken-reply consent default off at each process launch and are session-only; the native service independently validates consent.
- Audio remains in process memory, never logged, written as a recording or sent through JX's HTTP provider. The voice editor remains session-only. Reviewed text explicitly added and sent to chat becomes an ordinary text turn; separately enabled local chat history can then save that completed turn. Audio itself is not saved by the personal repository.
- The microphone/status indicator and Stop voice remain outside scrolling. Stop/Escape, consent revocation, navigation, hiding/closing, app deactivation and shutdown cancel voice activity. Stop/navigation/deactivation also invalidate pending automatic readback, even if a late AI response arrives after cancellation while idle.
- The hold control handles pointer/key routed events consumed by native Button handling. A normal release finishes; capture loss while pressed or a pointer-cancel discards. Losing focus while actively holding cancels; disabling the hold control after capture has ended must not itself cancel recognition. Accessible Start/Finish is provided separately. Physical pointer/keyboard behavior still requires Windows 11 acceptance.
- Speech output is plain text from successful completed assistant turns only: no SSML interpretation, tool arguments, hidden reasoning, refusals or incomplete answers. It requires separate session consent and a selected enabled installed voice. Text is limited to 4,000 characters, rate to whole values -5 through 5, and playback uses the Windows default output device.
- Native recognition/capture/playback and stop/disposal run off the UI thread. JX configures no cloud speech endpoint. Installed third-party SAPI engines remain separately trusted software; their behavior is outside JX's implementation.

## Evidence and outstanding acceptance

The current suite has 226 passing tests, including bounded transport/EOF/abort/overrun tests, actual SAPI consumption of a still-open PCM stream and actual partial/final dictation of generated PCM before producer completion. The generated-audio test does not open a mic or play sound; it proves stream/recognizer integration, not physical acoustics or general accuracy. See `.artifacts/voice/live-pcm-proof.json` (timestamped limited-scope evidence). Installed-engine-specific branches cannot run if the required engine/voice is missing; test counts alone cannot establish their availability.

The nonrecording native inventory reports zero capture endpoints, one desktop recognizer and five voices on this Windows Server host; in-memory WAV synthesis and notification registration are also reported. The 18 native Conversation UI checks cover consent/selection gating and review-only transcript handling, not real microphone capture. See `.artifacts/voice/native-capabilities.json` and `TESTING.md`.

Actual Windows 11 standard-user/privacy/device tests, physical capture/playback/latency, keyboard/hold and unplug/replug validation, local wake-word provider/model/licensing, VAD/automatic endpointing, noise suppression/AEC, acoustic barge-in, neural/streamed sentence playback, automatic language detection, additional local/cloud speech providers and voice-specific accessibility/security acceptance remain unfinished. No wake-word/background listening or automatic reconnect recording is offered. The full seven-stage goal remains active.

## Primary references inspected

- https://learn.microsoft.com/en-us/dotnet/api/system.speech.recognition.speechrecognitionengine.setinputtoaudiostream
- https://learn.microsoft.com/en-us/dotnet/api/system.speech.recognition.speechrecognitionengine.installedrecognizers
- https://learn.microsoft.com/en-us/dotnet/api/system.speech.synthesis.speechsynthesizer
- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/System.Speech/src/Internal/SapiInterop/SpStreamWrapper.cs
- https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/System.Speech/src/Internal/SapiInterop/SpAudioStreamWrapper.cs
- https://github.com/naudio/NAudio/releases/tag/v3.3.0
- https://github.com/naudio/NAudio/blob/v3.3.0/src/NAudio.Wasapi/WasapiRecorderBuilder.cs
- https://github.com/naudio/NAudio/blob/v3.3.0/src/NAudio.Wasapi/WasapiRecorder.cs
- https://github.com/naudio/NAudio/blob/v3.3.0/src/NAudio.Wasapi/CoreAudioApi/MMDeviceNotificationClient.cs
