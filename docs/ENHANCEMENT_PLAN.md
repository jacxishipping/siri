# Eight-feature enhancement plan

Updated November 29, 2026. This is the user's complete enhancement scope, not a replacement for the seven-stage Windows 11/provider/voice/commands/desktop/memory/release goal. Only scoped evidence establishes progress; compilation and a Server-host test run do not close hardware, provider, account or release gates.

## 1. Routine engine — first usable increment implemented

Named immutable ordered workflows now reuse the existing command permission broker, live exact per-step previews, Cancel-default approval, verified-only advancement, optional protected definitions/outcome history and stop-without-rollback semantics. Native owned-folder create/copy, persistence/restart/purge and focused cancellation have scoped evidence; see ROUTINES.md. Routine-milestone regression: 640 passing tests, including 62 routine cases; the later automatic-endpoint increment has 700 passing tests.

Still open: advanced routine editing, voice discovery/drafting, explicitly enabled schedule triggers, task/routine interoperability and broader Windows command coverage. Any trigger can propose/open a run; it must not manufacture permission or silently refresh one-use approval. A visual workflow designer remains later than the reliable engine, as requested in the master specification.

## 2. Hands-free voice — experimental one-shot local wake handoff implemented

Explicit one-utterance capture adds bounded ambient-energy calibration, automatic pause ending, no-speech/hard-time discard and a Windows communications-processing request. Experimental dedicated local keyword spotting can start one dictation turn using a verified user-supplied model; microphone, wake and model-terms consent are separate. Activity remains visible, transcript review is mandatory, and nothing auto-sends, rearms or executes. We do not bundle model weights. Earlier tests and new synthetic/provider regressions are not physical Windows 11 acceptance. See VOICE_ENGINE.md and WAKE_WORDS.md.

Still measure physical false-wake rates, CPU/power, endpoint/noise/echo behavior, mic loss/sleep-resume and Windows 11 permissions. Validate model publisher terms; weights stay external and are never auto-downloaded. Improve natural barge-in, spoken-response chunking and controls without changing displayed answers or silently reading private history. Do not infer field accuracy from synthetic samples.

Acceptance requires actual Windows 11 microphones/speakers, noisy and quiet rooms, playback echo, false wakes, latency/CPU/power measurements, mic unplug/replug, privacy-setting denial, sleep/resume and accessible Stop. Microphone activity must remain visible in every capture/listening state. No default always-listening or silent engine/device substitution.

## 3. Reliable reminders — running-app schedules implemented, delivery gates open

Retain the implemented once/daily/weekly protected schedules, real due attention, durable claims, quiet hours, snooze/dismiss, independent notification/detail consent and navigation-only activation. Finish successful standard-user Windows registration/display/activation/cleanup; this elevated Server session proves refusal, not success.

Add verified sleep/resume catch-up and explicitly enabled startup/background scheduling with one scheduler owner and durable deduplication. Show whether JX must remain open; disclose lock-screen/OS-history exposure and notification suppression. Never turn a reminder's text or activation payload into a command. Verify real restart/crash/sleep scenarios without blind notification replay or claiming OS acceptance proves a banner was seen.

## 4. AI task planning — bounded ordered proposals implemented; native handoff acceptance open

Implemented a separate session-default-off proposal mode for one named plan of one to eight existing permission-scoped Windows actions. The complete proposal is parsed before publication; native review shows the actual original request, typed literal targets, strict earlier-step dependencies and expected verification. Each step requires its own fresh broker preview and separate default-Cancel approval. Only an actual Verified result enables review of the next step; there is no automatic advancement, retry, rollback, result upload or transfer into a manual routine.

Idle focus loss invalidates approval and pauses review. Explicit resume revalidates the original source, permissions and unchanged deadline, restores no approval and runs nothing. Executing/uncertain work cannot use that recovery path. Final regression: 818 passing tests, including 57 plan-specific cases and a real Windows backend two-effect test. Native WinUI probes remain failed/open: Dark paused before first approval; Light stopped at the foreground guard. These are not GUI end-to-end or Windows 11 acceptance.

Remaining: resolve and accept native handoff, integrate separately consented screen/UIA tools, and design durable history/recovery without replaying uncertain effects. Branches, variables and dynamic replanning are not implemented. See [boundaries, evidence and acceptance gaps](AI_TASK_PLANS.md).

## 5. Useful personal memory — reviewed context/import implemented; preferences/recovery open

Implemented explicit local saved-note/history selection in Conversation: session-default-off, at most four records/8,000 title/text characters, read-only destination/protocol/model/exact-JSON preview and one-use approval bound to the request/configuration/record revisions, with two-minute monotonic expiry and final source/policy validation. Cancel sends nothing. No Windows tools, automatic readback or automatic carry-forward of the augmented turn/answer; opted-in history can retain the original question/answer, which may reveal saved information. Native owned-loopback checks and 61 new boundary cases pass; the full regression is 761/761. See MEMORY_AND_HISTORY.md and TESTING.md.

Still add separately approved structured preferences and any further explicitly authorized contextual-recall behavior. Preserve easy exclude/disable controls and no silent extraction, recall, backfill or cross-provider reuse. Existing user-copied ordinary drafts are not retroactively covered by snapshot revocation.

Implemented versioned 1/2 import with whole-file dry-run validation, complete read-only per-record default-Cancel review, an explicit add-only/no-overwrite policy, new IDs/Imported provenance, duplicate/expiry skips, one-use current-state review and atomic protected commit. Compatible schema 1-to-2 migration and failure rollback are covered. The earlier import regression passed 898 tests, including 80 import cases; staged owned native checks cover selected-file review/Cancel, approved commit, persisted Unicode readback and duplicate refusal without replaying completed steps. See PERSONAL_IMPORT.md. Four later owned Server-host native stages now pass actual export Save/Cancel and ordinary main-window close with import/export pickers pending (12 checks, all app/worker exits zero), without product changes or replayed import approval. See PERSONAL_EXPORT_ACCEPTANCE.md; this is not Windows 11 or shell tray acceptance. Still complete actual cross-account/backup/downgrade recovery and structured approved preferences. Import/file-writer tests alone are not native export acceptance. Retain opt-out generation checks, search/edit/delete, retention and persistent failed-privacy warnings.

## 6. Calendar, tasks and weather — not implemented

Start with independently authorized read-only integrations and clearly selected accounts/providers. Request only needed read scopes, protect tokens, expose disconnect/revocation and show freshness/errors rather than stale information as current. Do not grant mail, write or broad account access for a morning briefing.

Weather needs an explicitly supplied location with its privacy/network disclosure; do not infer precise location silently. Calendar/task content is untrusted reference data, not authority to change Windows or create/send anything. Acceptance needs the user's authorized accounts, expired/revoked/offline tests, timezone/DST coverage and honest partial briefing results. Writing calendar/tasks is a later, separately approved capability.

## 7. Scoped document assistance — bounded folder commands exist; document understanding open

Extend explicit folder selection to bounded name/date/type search; do not silently index the computer. Handle scope changes, reparse links, inaccessible/network paths, cancellation, result caps and freshness. Open/summarize only documents explicitly selected by the user, in bounded format parsers with archive/decompression limits; never execute macros or document instructions.

Show exactly which extracted content would go to the configured AI endpoint. Propose file organization as typed create/copy/move changes with exact previews and verified results, not an opaque bulk script. Keep original files recoverable and stop on state changes or uncertain results; deletion and overwrite require their own future policy.

## 8. Unified control center — separate native workspaces exist; unified view open

Aggregate live session capabilities/folder scopes, separately retained data categories, real connected-account grants, mic/screen states, active conversations/routines/desktop tasks, notification availability and recent verified/uncertain outcomes. Link to the owning native control instead of showing a decorative enabled toggle or inferring authority from saved history.

Add a compact voice/command panel without replacing the native shell. Provide clear individual Stop and Stop all behavior; explain that dispatched effects can remain. Keep private payloads collapsed, distinguish last-observed state from current verified state, and make keyboard/Narrator/high-contrast/scaling/multimonitor operation part of acceptance.

## Cross-cutting release gates — startup registration implemented; release open

- Actual Windows 11 hardware: microphone OS permissions, tray/Explorer recovery, keyboard and Narrator access, high contrast, multiple monitors and display scaling. This development host is Windows Server 2025, not acceptance hardware.
- Authorized real AI providers: streaming, cancellation, reconnect/recovery, explicit errors, credential revocation and provider-specific behavior. No real credentials, account consent or paid call is fabricated by tests.
- Desktop capture/OCR/UI Automation: actual picker/capture/preview/OCR acceptance and broader target/postcondition coverage, recovery and injected-content defenses. Existing own-window backend/manual-plan tests remain limited evidence.
- Sensitive-data protection: import/export/migrations, least privilege, failure controls, threat review, rollback/backups, protected account tokens and minimized logs; DPAPI is not a boundary against same-user malware or administrators.
- Production: separate default-off startup registration now has exact-command review, conflict refusal and verified removal, with eight owned Server native checks and 58 new passing cases (SIGN_IN_STARTUP.md). Actual sign-in/standard-user policy, clean install/uninstall integration, signed installer, authenticated updates/rollback, measured performance, accessibility and security remain open. The historical 955/956 task-plan failure now has a deterministic obsolete-child-cleanup reproducer and a targeted revocation-order fix; the latest full regression passes 960/960, but native plan handoff and platform acceptance remain open. The coherent 14-file unsigned publish is not a release.

Next implementation work can proceed on local voice/routine planning boundaries while external hardware/account gates remain explicitly pending. Do not mark this plan or the persistent goal complete until every required behavior is true and verified in its actual scope.
