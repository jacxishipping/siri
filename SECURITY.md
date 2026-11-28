# Security and privacy

The foundation runs asInvoker. It has no AI execution, microphone recording, screen capture, third-party plugins, autonomous native commands, startup registration or runtime network requests. SDK/NuGet traffic is development-time only.

Preferences and minimal opt-in diagnostic lifecycle records live in current-user LocalAppData. Logs exclude user content, secrets and exception messages. JSON and SQLite are **not encrypted**; same-user processes and administrators can read them. Diagnostic history is not personal memory or conversation history.

## Subsequent-phase invariants

- Credentials: Windows Credential Manager or verified Windows-protected store, never ordinary settings, SQLite or logs.
- Untrusted document/web/screen/model data is not executable authority.
- Unknown tools fail closed; sensitive/high-impact operations require exact, expiring, one-use approval.
- Never bypass UAC, secure desktop or user consent. No silent background monitoring.
- Default deletion uses recycle bin. Permanent deletion and power/security changes require separate confirmations.
- Cancellation cannot be reported as success; never blindly retry non-idempotent operations.
- Untrusted plugins require capability brokering and process isolation.
- Validate endpoints, redirect/credential scope, response limits and explicit loopback exceptions.

Do not include secrets in bug reports. No independent security audit, production readiness, safe autonomous execution or signed release is claimed. Add security regression tests with each capability.