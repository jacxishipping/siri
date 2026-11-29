# AI-origin Windows action drafts

Updated November 29, 2026. This is one implemented connection within the full seven-stage objective, not completion of Windows controls, autonomous desktop automation, hardware acceptance or production readiness.

A separate session-default-off ordered-plan mode now wraps one to eight of these same finite Windows actions. It retains original-request provenance, source revocation, typed full-plan review and fresh per-step broker approval; it is not an autonomous tool loop. Native WinUI handoff acceptance remains open. See [ordered task plans, evidence and limits](AI_TASK_PLANS.md). The single-action workflow below remains available.

## User-visible workflow

1. Explicitly grant the needed session capability in Windows commands. File operations also require a folder chosen through the native picker.
2. Enable Conversation > Windows action suggestions > Offer action drafts for this session. This starts off and is never persisted.
3. Explicitly Send a request to the already consented/saved provider. A compatible model may return a supported structured proposal; no capability is probed or enabled automatically.
4. Review in Windows commands consumes a locally minted review ID and imports typed inputs only. The original user request remains separately visible as context, not an approval. Application names resolve only to a unique exact discovered display name; ambiguous/unmatched names require local selection. Audio always requires local output selection.
5. Create a native preview of the exact current targets, then use the separate default-Cancel confirmation. Only Approve and run can reach the native broker. Read the verified/rejected/unverified result locally; Stop is not rollback.

The model cannot select a scope, grant permissions, invent an executable/device/approval ID, execute shell text or approve a proposal. It receives no automatic local inventory, absolute scope path, clipboard contents, folder entries or native results. User-entered prompts are still sent under endpoint consent; do not paste secrets. There is no automatic tool-result message, continuation, retry of an effect or agent loop. Proposal turns and local native results are excluded from future provider context and automatic voice readback.

## Implemented boundaries

- CommandSuggestions defines nine finite draft functions over the existing application/audio/clipboard/scoped-file capabilities. Unknown capability bits fail closed. No raw shell, arguments, plugin invocation, recursive/deletion action or elevation fallback is introduced.
- The complete tool turn must terminate consistently before any draft is published. At most eight calls, unique bounded IDs, offered names, an object root, exact required case-sensitive fields, no duplicate/extra fields, correct types, bounded well-formed text and safe relative path syntax. Native preparation independently enforces the actual scope, target identity and operation limits. A mixed valid/invalid batch publishes nothing.
- ProviderRequests emits protocol-native draft schemas: Chat Completions functions, Anthropic input_schema and Gemini parametersJsonSchema. Default chat still omits tools entirely. Schema overhead and the draft-only instruction consume the conservative local context-character budget; this is not a tokenizer or model-capacity guarantee. Unsupported tool models return an error, not a hidden downgrade or automatic retry.
- Tool arguments are bounded to 131072 characters so JSON escaping does not silently reduce the native 16384-UTF-16-unit clipboard limit. SSE lines/events remain 65536 characters by default; only an explicitly offered clipboard capability permits 262144-character frames. Total responses remain 2 MiB, decoded text 131072 characters and tool count eight. Tests cover full-length escaped Unicode across all four protocols and both larger line/event rejection paths.
- Locally minted review IDs are separate from model call IDs and consumed once. Each draft carries the original request, permission version, five-minute expiry and revocable source token. New Send, Stop, conversation clearing, opt-out, settings/key changes, permission changes and disposal revoke that source. Import and approval recheck expiry/version; pending and running native work links cancellation, and late private output is suppressed.
- Editing an imported draft invalidates its native preview without removing its AI provenance. Explicit discard clears the imported inputs before manual work can begin. Revocation blocks approval before queued UI cleanup; a stale queued callback checks its exact source and cannot cancel a later manual preview. Native previews retain their independent two-minute one-use lifetime.
- Window deactivation still cancels pending/other work. Verification of an already human-approved application launch may finish after natural focus transfer; it grants no additional action. Global Stop, navigation, shutdown, source and permission revocation still cancel it. Running-image verification does not certify GUI/task readiness.
- Drafts, targets, scope and output remain in session memory. Existing fixed-enum audit events contain no paths, clipboard data, arguments, prompts or raw exceptions. Clearing managed references is not secure erasure; Windows clipboard history, pagefiles, shell history and provider retention are outside this guarantee. Personal memory/history remains unimplemented.

## Evidence in this checkout

- Final Release solution build: zero warnings/errors. `.artifacts/tests/proposal-increment.trx`: **349 passed, zero failed/skipped**, 78 added cases over the earlier 271-test manual-command increment. Parser/schema/context, all four native protocol payloads/streaming, consent, revocation, queued cleanup, one-use review, exact local targets and late-output tests are included. Fake handlers/backends are test-only; this is not real-model acceptance.
- `scripts/Test-AiCommands.ps1 -Configuration Release`: **eight native loopback/UI checks passed**, report `.artifacts/ai-commands/87c0b4375c2f492c8d53726d8b9934a5/ai-commands-ui.json`. An actual OS-selected newly created test folder was changed only after exact preview and separate UI approval. Canceled approval, edited/stopped draft, mixed unavailable-tool batch, no automatic continuation/result upload, context exclusion, restart default-off and app nonpersistence were checked. Four explicit Sends reached only the deterministic loopback fixture. Light-mode own-window review/confirmation/result screenshots were captured; review/confirmation were inspected.
- `scripts/Test-AiCommands.ps1 -Configuration Release -VisualOnly`: later dark 900x760 own-window conversation, editor and theme-matched default-Cancel confirmation captured and inspected; report `.artifacts/ai-commands/b76af05436274ad4a77908171a146877/ai-commands-visual.json`. It cancels without executing a native action. The test scrolls its own controls into view, obtains focus and waits for dialog layout rather than weakening application focus-loss revocation. A captured light dialog inside the dark workspace exposed a theme mismatch; CommandsView now explicitly uses its ActualTheme for the confirmation.
- The eight-check functional run preceded the later clipboard-frame/status-copy and dialog-theme refinements. Final protocol/regression build/tests and the targeted native visual check cover those refinements; a second complete functional UI run after them is not claimed. Earlier failed UI attempts remain artifacts, not passing evidence.

No actual personal clipboard read/write, audible volume change, arbitrary user application launch, model download, paid provider request, UAC bypass or normal user settings change was used for this increment. Test paths and screenshots are isolated under ignored .artifacts. Developer UIA is not a shipped desktop-automation feature.

## Remaining full-objective gates

Actual Windows 11 standard-user/hardware, microphone permissions, physical speech/interruption/device recovery, keyboard/Narrator/high-contrast/DPI/multimonitor, packaged-app and audible output acceptance remain pending. These are Windows Server/remote-session fixtures, not substitutes. Authorized conversations/proposal acceptance against real configured providers require separately provided access and cost approval; none was supplied for development tests.

Wake word/acoustic barge-in, broader application/window controls, recycle-bin deletion/controlled PowerShell, consented capture/OCR/UIA product tools, durable multistep pause/resume/cancel/recovery with injection resistance, opt-in memory/history/routines/reminders/proactive controls, sensitive-data hardening, independent security/performance/accessibility review and signed install/update/rollback/startup/uninstall remain in the full roadmap. No automatic agent, history or deployment feature is represented by a placeholder toggle.

## Primary API references

- https://platform.openai.com/docs/guides/function-calling
- https://platform.claude.com/docs/en/agents-and-tools/tool-use/implement-tool-use
- https://ai.google.dev/gemini-api/docs/function-calling
- https://ai.google.dev/api/caching#FunctionDeclaration
- https://learn.microsoft.com/windows/apps/develop/ui/controls/dialogs-and-flyouts/dialogs
