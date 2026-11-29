# AI engine implementation and acceptance

The full roadmap remains in scope. Windows 11 hardware acceptance is not waived by development on this Server host. Real-provider, physical-audio, desktop-agent and signed-release gates require their own evidence.

## Architecture for this increment

- Add a native Conversation workspace without replacing dashboard/settings/diagnostics. Reuse Fluent theme brushes, Segoe UI, native focus behavior and the existing blue accent. The transcript/composer are primary; provider configuration is collapsible. No web view or decorative redesign.
- Separate configuration, transport, session state and Windows credential protection. Implement OpenAI-compatible Chat Completions and the OpenAI output-token dialect. Other provider protocols must not appear as available until implemented and tested.
- Endpoints/models are user-configured. No probes, downloads, paid requests or network activity at startup or when saving settings. A saved endpoint-consent switch and explicit Send action are required for requests.
- Store nonsecret configuration atomically in ai-settings.json. Protect credentials using current-user Windows DPAPI with an endpoint/provider-bound purpose. Never reuse credentials after an endpoint change; never log credentials, prompts, responses, server bodies or arbitrary exception messages.
- Require HTTPS except literal loopback HTTP. Reject embedded credentials, query strings, fragments and redirects. Disable automatic redirects and cookies in production transport.
- Bound configuration, context, response bytes, SSE lines/events, tool-call accumulation and transcript. Support streaming/nonstreaming, total deadlines, cancellation and bounded retries only for explicit transient HTTP rejections before any content. Never automatically replay a partial or ambiguous failed request.
- Model output is untrusted plain text. Aggregate/validate complete tool-proposal turns but never execute them from chat. Optional session consent offers fixed permission-scoped draft schemas; a user imports a draft into the separate native permission/preview/confirmation workflow. No automatic provider continuation or native-result upload. See AI_COMMAND_PROPOSALS.md.
- Provider context is session-only. Diagnostic SQLite is not conversational or personal memory. Separate opt-in local history now saves only future completed ordinary text turns with valid start/commit consent; it never automatically recalls saved records or notes. A personal-store failure does not invalidate a completed provider answer. Session clearing does not delete saved history. See MEMORY_AND_HISTORY.md.

## Verification and remaining gates

Test protocol parsing, bounded input, cancellation, truncation, retry behavior, credential isolation and actual Windows DPAPI. Exercise actual loopback HTTP/native UI with an explicitly deterministic test server; this does not establish real-model quality or authorized provider access.

External gates remain: actual Windows 11/standard-user/multimonitor/audio acceptance; authorized real-provider conversation; permission-reviewed native controls/desktop workflows; complete memory/reminder/routine acceptance; independent security review; signed install/update/rollback/uninstall. No mocked response or Server screenshot satisfies these gates.

## Native provider expansion

Implement Anthropic Messages and Gemini generateContent/streamGenerateContent directly, not through pretend OpenAI adapters. Preserve the shared bounded transport, consent, cancellation, retry and credential boundaries. Model names remain user-entered; there is no default-model upgrade or paid connectivity probe.

Pin Anthropic Messages to the supported 2023-06-01 contract and legacy x-api-key authentication deliberately. Official versioning documentation describes breaking auth/system/stop/parameter changes in 2026-10-21; the response schema reference still exposes the legacy stop_reason form. Do not silently combine versions. A later version upgrade requires a separate mapped/tested adapter. Optional anthropic-workspace-id supports keys requiring explicit workspace routing and participates in credential scope.

Gemini uses x-goog-api-key in a header, never a query-string key. Only the fixed nonsecret alt=sse query is generated for streaming. System instructions, user/model roles, function proposals, safety blocks and terminal finish reasons are mapped explicitly. Thinking/signature content is not displayed or added to conversation context.

Anthropic requires message_start/block lifecycle/message_delta/message_stop ordering. Gemini requires a terminal finish reason. Both fail closed on malformed, unsupported, truncated or oversized responses; neither receives execution authority. Optional opted-in schemas create drafts for separate human review only. Provider pause/context-limit/refusal/filter outcomes must not become successful remembered turns.

Protocol/loopback/native-UI tests prove adapter behavior only. Authorized external-provider acceptance remains pending without credentials/paid-call approval.

## Official references

- https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create
- https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata
- https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptunprotectdata
- https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclienthandler.allowautoredirect

- https://platform.claude.com/docs/en/api/versioning
- https://platform.claude.com/docs/en/api/messages
- https://platform.claude.com/docs/en/build-with-claude/streaming
- https://aistudio.google.com/api-reference/generate-content/stream-generate-content
- https://ai.google.dev/gemini-api/docs/quickstart
