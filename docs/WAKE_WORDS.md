# Optional local wake-word dictation

## Status

This is an experimental foreground, one-shot wake-to-dictation feature, not a continuously running background service. The wake spotter runs locally; a detected phrase starts exactly one utterance through the selected installed Windows desktop dictation engine. JX does not automatically send the transcript, execute commands, rearm the wake detector, or store a raw recording. Review the selected SAPI engine’s own processing terms and behavior; JX does not certify that third-party engines process audio only on this device.

The Windows app and sherpa-onnx runtime are pinned dependencies. Model weights are **not bundled, copied, or downloaded by JX**. Obtain them from the publisher and review the exact model terms before use or redistribution. The app requires a separate acknowledgment before local model inference. That acknowledgment is not a license grant.

## Model folder

Obtain the supported English keyword-spotting model and phone dictionary directly from the [sherpa-onnx keyword-spotting model catalog](https://k2-fsa.github.io/sherpa/onnx/kws/pretrained_models/index.html) and review the model card/terms there. Put these five files together in a dedicated local fixed-drive folder:

- `encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx`
- `decoder-epoch-13-avg-2-chunk-16-left-64.onnx`
- `joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx`
- `tokens.txt`
- `en.phone`

In **Conversation > Voice and microphone**, enter that folder path and phrase, then select **Verify local model and phrase**. The app checks all five expected file sizes and SHA-256 hashes, parses the English phones/tokens, and shows the model fingerprint before capture. Unsupported paths, missing/tampered files, reparse-point folders and non-fixed/network paths fail closed. The app does not extract or download archives.

The pinned model is the sherpa-onnx zipformer Chinese/English keyword model. At the time this integration was prepared, the test set used the 2025-12-20 model archive; the app accepts only the exact file hashes listed in its provider implementation. The default phrase is `Hey JX`; `JX` expands to the English letter names `J` and `X`. Custom phrases accept 1–6 ASCII-English words supported by the included `en.phone` dictionary. Sensitivity changes sherpa’s keyword threshold and is **not calibrated**; changing the phrase or setting invalidates the model review and requires re-verification.

## Permissions and flow

1. Refresh the installed device list and explicitly choose a microphone and SAPI recognizer.
2. Enable the separate session-only microphone permission.
3. Inspect and accept the model publisher’s applicable terms; enable the local-model-use acknowledgment.
4. Enable the separate session-only wake-monitor permission and choose **Start wake phrase + one-turn dictation**.
5. Watch the live microphone indicator. A match starts one automatically endpointed utterance with the selected SAPI engine. Review the transcript before adding it to Message and pressing Send.
6. Use Stop to cancel. Navigation, collapse, app deactivation, cancellation, device loss and a 15-minute limit stop monitoring. No fallback microphone is opened. The detector does not rearm after one match.

A false wake can produce an unrelated transcript, so the transcript is never auto-sent or run as a command. The service holds a bounded short in-memory audio queue and clears owned packet buffers best-effort; this does not guarantee erasure of Windows/driver/engine buffers, crash dumps, or pagefiles.

## Validation limits

`SherpaWakeWordNativeTests` uses a user-supplied pinned model plus SAPI-generated PCM held only in memory. The earlier local evaluation exercised two positive phrases, three unrelated synthetic sentences and synthetic silence (2/2 positive, 0/4 negative). These tiny synthetic checks are regression fixtures, not an accuracy/false-accept estimate. They do not validate a physical microphone, room noise, speaker echo, Windows 11 privacy, driver loss/resume, sustained CPU/power, or the selected SAPI engine’s data handling. This host has no active capture endpoint; Windows 11 hardware acceptance is still required.