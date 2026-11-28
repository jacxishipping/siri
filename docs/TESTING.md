# Testing and acceptance

## Automated layers

`Test.ps1`: xUnit tests use real temporary JSON/SQLite/filesystem/logger services. Domain validation, bounds, malformed/oversized/locked files, atomic concurrent saves, cancellation, migrations, future-schema rejection, retention, count cap, history deletion and logging leakage are covered. View-model tests use a test-only inventory implementation; no test inventory is shipped in the application. Test cleanup resolves and bounds its unique directory before recursive deletion.

`Smoke-Test.ps1`: real unpackaged WinUI launch, HWND, schema, requested tray/hotkey registrations, JSON result and graceful exit. An explicit unique directory prevents changing real settings. Smoke success is not a full accessibility or Windows 11 certification.

`Test-Windows.ps1`: actual UI Automation controls save appearance/privacy/native preferences, then verify on disk; native icon and hotkey registration results are checked; second instance exits after activation; close hides a live process; actual Ctrl+Alt+J input restores the window; close-to-tray is then disabled through the UI and exit is verified; a second launch verifies persisted theme/history and native registrations. Own-window PrintWindow images allow visual inspection without implementing product screen capture.

`Test-FailureModes.ps1`: real corrupt-settings recovery, disabled integrations, an actual externally reserved hotkey conflict producing a failed result, and graceful close during initialization on three launches. No simulated API success is substituted.

Native input requires an interactive input desktop and may be rejected by Windows/UIPI/remote-session conditions. The test reports failures rather than bypassing these boundaries. A rejected SendInput attempt occurred on this remote Server host before a complete Release run passed; Windows 11 repeatability is still pending.

## Required manual Windows 11 matrix (pending)

- Clean Windows 11 x64 build 22000+ and current build: all deployment files present, no development tools, standard nonadministrator user.
- Light/dark/high contrast, system-theme change, 100/150/200% DPI, multiple monitors, small window and keyboard-only navigation.
- Narrator names, focus order, error/notice announcement and dialog focus trapping; UIA smoke is not an accessibility audit.
- Notification icon Open/Exit, overflow-area placement, Explorer restart and icon recovery, shortcut conflict, shortcut disable/unregister.
- Close-to-tray with/without available notification area, multiple launches, shutdown during initialization/save/refresh.
- Missing capture devices, disabled audio services, remote sessions and hot-unplug during enumeration; no capture-permission claim.
- Invalid/locked preferences, full/read-only disk, corrupted/newer database, recovery notices and no false completion.
- Diagnostic-history opt-in/disable/delete/retention; inspect logs for absence of user content and secrets.
- Measure actual startup/idle CPU/memory on Windows 11 hardware before declaring targets.

No paid provider test, recording, model download, destructive OS action or private-data inspection is part of these tests. Phases 2–7 add their own behavioral/security gates.