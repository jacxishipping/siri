# Implementation roadmap

Each phase has a behavioral gate. Unimplemented capabilities remain unavailable.

1. **Native foundation (implemented; Windows 11 acceptance pending):** WinUI shell, MVVM/DI, preferences, structured logs, SQLite, tray, hotkey, single instance. Gate: build/tests, actual launch, then Windows 11 manual lifecycle/settings/tray/hotkey checks.
2. **AI engine:** real configurable OpenAI-compatible streaming, protected credentials, cancellation, validated tool proposals. Gate: authorized real-provider conversation; no paid requests without approval.
3. **Voice:** identity/permissions, capture, pluggable local wake word, ASR/TTS, interruption, device recovery. Gate: real Windows 11 mic/speaker tests and measured acoustics.
4. **Native controls:** discovered applications, verified launch, Core Audio, scoped file operations/recycle bin, clipboard, controlled PowerShell, permission engine. Gate: independently observed results and security regression tests.
5. **Desktop agent:** UIA, consent capture/OCR/vision, durable typed plans, pause/resume/cancel/recovery. Gate: approved multistep desktop workflow, verified results, injection resistance.
6. **Persistent intelligence:** opt-in memory/history, searchable SQLite, edit/delete/import/export/retention, routines and proactive opt-ins. Gate: authorized persistence and verified deletion/disable controls.
7. **Release:** signed MSIX, installer/update/rollback, startup opt-in, diagnostics, accessibility/security review. Gate: clean Windows 11 install, operation, update and uninstall.

The current host is Windows Server 2025, with only Remote Audio detected. Windows 11 and physical-audio validation remain external gates. Only actual Phase 1 projects are compiled; future module boundaries are documented. No cloud infrastructure, paid API calls, model downloads, privileged application actions or irreversible OS changes during this milestone.