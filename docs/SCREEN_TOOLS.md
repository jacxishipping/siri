# Local screen capture and OCR

Updated November 29, 2026. This is the first desktop-agent increment, not a completed autonomous assistant.

## Implemented workflow

1. Open **Screen tools**. Consent is session-only and starts off. Starting JX, loading preferences or opening this page does not capture anything or initialize an OCR engine.
2. Enable local screen tools, then explicitly **Check Windows availability**. This reads capture API support and installed OCR language metadata, not pixels. API support does not prove that a particular source or interactive session can be captured.
3. **Capture once...** opens the actual Windows Graphics Capture picker, initialized with JX's own HWND. Every product capture requires a fresh source selection. A null selection is reported as no source, not proof of user cancellation or a successful permission test. There is no PrintWindow/BitBlt fallback, hidden window-ID capture path, automatic retry or recording loop.
4. Review the frozen image. Explicitly select an installed OCR language, then **Read text locally**. Windows.Media.Ocr reads only that image, with no model download, automatic language change or provider fallback. OCR is not automatically run after capture.
5. Treat the text as untrusted data. It has no Send, speech, command-import, planner, clipboard-write, save, history or model-context binding. A user may still explicitly select/copy text using ordinary Windows text controls; this is not an automatic clipboard action or an authorization grant.

A separate bottom-of-window Stop stays outside scrolling; Escape also stops screen work. Revocation, Stop, leaving the workspace, hiding/closing and shutdown discard the image/readout and invalidate late results. Ordinary focus loss clears screen state; the OS picker is an explicit exception while choosing/capturing the one requested source. The image lease expires after five minutes using a monotonic cancellation timer as well as its displayed UTC expiry, so clock rollback cannot extend access; accessors withhold expired data immediately, and the UI timer clears the preview/readout when it can process events. Suspension or an unresponsive UI prevents a hard wall-clock memory-erasure guarantee. There is no automatic recapture after navigation, activation or expiry.

## Native implementation and limits

- Core: `IScreenService`, owned/disposable `ScreenFrame`, `ScreenReadout`, bounded grayscale `OcrPixels`.
- Windows: D3D11 hardware or WARP device, free-threaded Windows Graphics Capture frame pool with one buffer, one BGRA8 SDR frame, cursor disabled, normal OS capture policy/border preserved. No alternate capture mechanism is used. The frame has a ten-second deadline after source selection.
- Frames: at most 8,192 pixels on either axis and 16,777,216 total pixels. Source resize/closure is rejected; the service does not silently substitute another source. HDR/color fidelity and protected surfaces need independent acceptance; blank output is not proof of permission or an empty source.
- OCR: locally box-downsampled grayscale without upscaling, preserving aspect ratio within integer rounding. Native engines may report a maximum greater than the frame limit: the actual engine on this host reports 10,000. This is not rejected or confused with JX's independent image bounds. Recognition has a thirty-second view-model deadline and honors frame expiry/revocation.
- Readouts: at most 32,768 UTF-16 characters, 1,024 lines, 4,096 characters per line and 8,192 words. Overflow is rejected as a whole. Empty OCR does not establish that the image contains no text. Language/frame/dimension provenance is checked before publication.
- Captured source labels are bounded and escape control/direction characters. Text renders as plain selectable text, not executable markup or instructions. Screen-derived text never grants permission.
- Known owned managed pixel buffers are wiped best-effort on release. Strings, WinRT copies, drivers, GPU memory, pagefiles and crash dumps cannot be promised securely erased. JX does not persist screenshots or OCR; capture necessarily passes through separately trusted Windows components.

## Evidence and limits

- Final full Release build passed with zero warnings/errors; `.artifacts/tests/screen-increment.trx` records 406/406 passing tests, including 57 screen-specific tests. Core/view-model tests cover default-off gating, metadata-only refresh, explicit language/source selection, bounds, grayscale/alpha conversion, cancellation, revocation, disposal, expiry, concurrent/late results, unavailable engines and untrusted instruction text. These are not native picker or OCR accuracy evidence.
- Actual native backend proof: `.artifacts/screen/4dc38941642343be9f0e5c9640a4e4e0/native-screen.json`. WGC captured only a newly created test-owned window and actual en-US Windows OCR recognized its fresh `LOCAL OCR TEST 47291` content, including untrusted instruction-like text. Ten backend checks passed; no AI provider or command executor participated. The saved `own-frame.png` was visually inspected and contains only that fixture.
- The standalone NativeCommandProbe uses an internal test seam to construct a capture item for its own newly created process/window only. That bypass is not exposed in product UI or AI schemas and is **not** proof of picker permission/approval. No user desktop, application content or picker thumbnails were captured in this proof.
- Five actual WinUI consent-only checks passed at 900x760 in dark mode: `.artifacts/screen-ui/d356398198244247a3155cf82e539062/screen-ui.json`. They cover default-off controls, explicit metadata refresh, revocation, visible Stop/navigation without capture, and graceful restart/default-off. They do not prove image preview/OCR through the picker.
- On this Server host, product picker attempts returned null with no observed picker window; foreground HWND was zero even after own-app focus requests. WTS reported Active and input-desktop read access succeeded, so this is **not** labeled a disconnected/locked session or a diagnosed Windows bug. Interactive source approval, Cancel-button behavior, product image preview and OCR UI acceptance remain unverified. No alternate capture method was added to hide the limitation.

## Reproduce

Build the app and `tests/JXAssistant.NativeCommandProbe` in the same configuration. Run `scripts/Test-Screen.ps1 -Configuration Release -ConsentOnly` for the limited UI check. On a genuinely interactive desktop, omit `-ConsentOnly` to require real picker Cancel, selection/approval of a unique new own fixture, preview, local OCR, Stop/navigation cleanup and restart. The full harness refuses to infer approval if the own app cannot obtain a foreground window. It does not select a substitute source or capture the picker UI. A failed/limited check is not full acceptance.

For native backend proof, invoke the built probe DLL with `--screen <new-report-path>`. Its report and PNG contain only freshly generated own-window content. `--screen-source` is a disposable test fixture mode used by the UI harness, not a product integration.

## Remaining full-goal work

Actual Windows 11/standard-user/keyboard/Narrator/high-contrast/DPI/multimonitor/HDR/privacy/protected-window acceptance; working real-picker preview/OCR end to end; explicitly consented model vision sharing/explanation; general-application UI Automation and durable multistep recovery beyond the manually staged consented UIA increment (see DESKTOP_TASKS.md); prompt-injection defenses across those action boundaries. Full persistent intelligence beyond the separate local history/notes increment (see MEMORY_AND_HISTORY.md), reminders/routines, real-provider/physical-audio acceptance and release/security work remain separate unfinished requirements.

## Primary API contracts inspected

Microsoft Learn: Windows Graphics Capture, GraphicsCapturePicker, SoftwareBitmap.CreateCopyFromSurfaceAsync and OcrEngine. The test-only CreateForWindow ABI/IIDs were verified against Microsoft's win32metadata Windows.Graphics.Capture.Interop.h and windows.graphics.capture.h; the production entry uses only the OS picker.
