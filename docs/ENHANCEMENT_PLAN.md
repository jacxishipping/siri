# Eight-feature enhancement plan

Updated November 29, 2026. This is the user's complete enhancement scope, not a replacement for the seven-stage Windows 11/provider/voice/commands/desktop/memory/release goal. Only scoped evidence establishes progress; compilation and a Server-host test run do not close hardware, provider, account or release gates.

## 1. Routine engine — first usable increment implemented

Named immutable ordered workflows now reuse the existing command permission broker, live exact per-step previews, Cancel-default approval, verified-only advancement, optional protected definitions/outcome history and stop-without-rollback semantics. Native owned-folder create/copy, persistence/restart/purge and focused cancellation have scoped evidence; see ROUTINES.md. Current regression: 640 passing tests, including 62 routine cases.

Still open: advanced routine editing, voice discovery/drafting, explicitly enabled schedule triggers, task/routine interoperability and broader Windows command coverage. Any trigger can propose/open a run; it must not manufacture permission or silently refresh one-use approval. A visual workflow designer remains later than the reliable engine, as requested in the master specification.

## 2. Hands-free voice — not implemented

Existing bounded session-consented push-to-talk, desktop recognition/speech, manual interruption and endpoint notifications are a foundation, not acoustic acceptance. Add an optional local wake-word engine with explicit model/download/license consent, automatic utterance endpoint detection, measured noise/echo behavior and natural interruption. Improve spoken-response chunking and voice controls without changing the original displayed answer or silently reading private history.

Acceptance requires actual Windows 11 microphones/speakers, noisy and quiet rooms, playback echo, false wakes, latency/CPU/power measurements, mic unplug/replug, privacy-setting denial, sleep/resume and accessible Stop. Microphone activity must remain visible in every capture/listening state. No default always-listening or silent engine/device substitution.

## 3. Reliable reminders — running-app schedules implemented, delivery gates open

Retain the implemented once/daily/weekly protected schedules, real due attention, durable claims, quiet hours, snooze/dismiss, independent notification/detail consent and navigation-only activation. Finish successful standard-user Windows registration/display/activation/cleanup; this elevated Server session proves refusal, not success.

Add verified sleep/resume catch-up and explicitly enabled startup/background scheduling with one scheduler owner and durable deduplication. Show whether JX must remain open; disclose lock-screen/OS-history exposure and notification suppression. Never turn a reminder's text or activation payload into a command. Verify real restart/crash/sleep scenarios without blind notification replay or claiming OS acceptance proves a banner was seen.

## 4. AI task planning — individual drafts and manual desktop plans exist; AI multistep integration open

Turn an original request into a bounded inspectable multistep proposal with original-goal provenance, exact typed targets, dependencies, required capabilities and expected verification. Connect only explicitly approved steps to the existing broker/routine/UI Automation tools. Preserve AI-origin revocation through edits; current AI drafts intentionally cannot be transferred into manual routines as an authority shortcut.

Planning is not execution. Unknown tools, missing targets, changed permissions, expired approval, instructions in retrieved content and nonverified postconditions stop the plan. Show completed versus uncertain effects and request fresh review before recovery. Never infer rollback from cancellation, silently replay a non-idempotent step or upload local results without separate disclosure.

## 5. Useful personal memory — manual protected notes/history exist; contextual intelligence open

Add separately approved preference records and optional contextual recall. Before each AI request show exactly which saved records/excerpts, source labels and purpose will enter its context, with bounded size and an easy exclude/disable control. Bind that approval to the current request/provider/record revisions; stale consent cannot authorize a different prompt. No silent extraction, recall, backfill or cross-provider reuse.

Complete versioned import with dry-run validation and explicit merge/replace policy, migration/error/recovery coverage, and the real native export picker's approved save/cancel/shutdown acceptance. Existing file-writer and deterministic memory tests are not native export acceptance. Retain opt-out generation checks, search/edit/delete, retention and persistent failed-privacy warnings.

## 6. Calendar, tasks and weather — not implemented

Start with independently authorized read-only integrations and clearly selected accounts/providers. Request only needed read scopes, protect tokens, expose disconnect/revocation and show freshness/errors rather than stale information as current. Do not grant mail, write or broad account access for a morning briefing.

Weather needs an explicitly supplied location with its privacy/network disclosure; do not infer precise location silently. Calendar/task content is untrusted reference data, not authority to change Windows or create/send anything. Acceptance needs the user's authorized accounts, expired/revoked/offline tests, timezone/DST coverage and honest partial briefing results. Writing calendar/tasks is a later, separately approved capability.

## 7. Scoped document assistance — bounded folder commands exist; document understanding open

Extend explicit folder selection to bounded name/date/type search; do not silently index the computer. Handle scope changes, reparse links, inaccessible/network paths, cancellation, result caps and freshness. Open/summarize only documents explicitly selected by the user, in bounded format parsers with archive/decompression limits; never execute macros or document instructions.

Show exactly which extracted content would go to the configured AI endpoint. Propose file organization as typed create/copy/move changes with exact previews and verified results, not an opaque bulk script. Keep original files recoverable and stop on state changes or uncertain results; deletion and overwrite require their own future policy.

## 8. Unified control center — separate native workspaces exist; unified view open

Aggregate live session capabilities/folder scopes, separately retained data categories, real connected-account grants, mic/screen states, active conversations/routines/desktop tasks, notification availability and recent verified/uncertain outcomes. Link to the owning native control instead of showing a decorative enabled toggle or inferring authority from saved history.

Add a compact voice/command panel without replacing the native shell. Provide clear individual Stop and Stop all behavior; explain that dispatched effects can remain. Keep private payloads collapsed, distinguish last-observed state from current verified state, and make keyboard/Narrator/high-contrast/scaling/multimonitor operation part of acceptance.

## Cross-cutting release gates — unchanged

- Actual Windows 11 hardware: microphone OS permissions, tray/Explorer recovery, keyboard and Narrator access, high contrast, multiple monitors and display scaling. This development host is Windows Server 2025, not acceptance hardware.
- Authorized real AI providers: streaming, cancellation, reconnect/recovery, explicit errors, credential revocation and provider-specific behavior. No real credentials, account consent or paid call is fabricated by tests.
- Desktop capture/OCR/UI Automation: actual picker/capture/preview/OCR acceptance and broader target/postcondition coverage, recovery and injected-content defenses. Existing own-window backend/manual-plan tests remain limited evidence.
- Sensitive-data protection: import/export/migrations, least privilege, failure controls, threat review, rollback/backups, protected account tokens and minimized logs; DPAPI is not a boundary against same-user malware or administrators.
- Production: signed installer, clean standard-user install/uninstall, explicitly enabled startup, authenticated updates and rollback, measured performance, accessibility review and security hardening. The coherent unsigned publish artifact is not a release.

Next implementation work can proceed on local voice/routine planning boundaries while external hardware/account gates remain explicitly pending. Do not mark this plan or the persistent goal complete until every required behavior is true and verified in its actual scope.
