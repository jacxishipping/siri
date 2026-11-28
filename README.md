# JX Assistant

A real native Windows assistant foundation: **C# / .NET 11, WinUI 3, Windows App SDK 2.7**. No Electron, Tauri, web shell, Python runtime, cloud requirement or simulated OS commands.

**This is Phase 1, not a finished voice assistant.** AI, speech, wake-word detection, native command execution, autonomous desktop control and personal memory are not implemented. They are explicitly unavailable in the UI. See [development status](DEVELOPMENT_STATUS.md) and the [roadmap](IMPLEMENTATION_ROADMAP.md).

## What works

- Fluent native dashboard, settings, diagnostics and about/privacy views; light/dark/system themes.
- Validated, atomically saved local preferences with visible corrupt-file recovery.
- Real versioned SQLite database, opt-in bounded lifecycle history, retention and confirmed clearing.
- Content-free, bounded/rotated structured diagnostic logging.
- Real notification-area icon with Open/Exit; optional close-to-tray with a safe exit fallback.
- Optional Ctrl+Alt+J activation, visible registration failures and single-instance activation.
- Actual OS and audio-endpoint inventory. Enumeration does **not** grant microphone permission or record audio.
- Cancellation-aware initialization/operations, graceful shutdown and isolated native smoke mode.

## Build and run

Windows x64, internet for initial Microsoft SDK/NuGet restore. Product target: Windows 11 build 22000 or later. No administrator privileges, Visual Studio install or cloud account is required for the unpackaged development build.

From the repository in PowerShell:

```powershell
.\scripts\Bootstrap.ps1
.\scripts\Build.ps1
.\scripts\Test.ps1
.\scripts\Smoke-Test.ps1
.\scripts\Run.ps1
```

Bootstrap downloads pinned .NET SDK 11.0.100 from Microsoft, verifies its SHA512 using Microsoft's release metadata, and extracts it to ignored `.tools/dotnet`. It does not modify machine PATH, install workloads, trust certificates or change execution policy. Build references NuGet Windows SDK BuildTools 10.0.28000.2957, so an installed Windows SDK/Visual Studio is not required on the verified host. `global.json` pins the SDK; `packages.lock.json` files pin package graphs. Use `Build.ps1 -LockedMode` in CI. PowerShell scripts must be run from a trusted checkout according to your own execution policy.

```powershell
.\scripts\Build.ps1 -Configuration Release -LockedMode
.\scripts\Test.ps1 -Configuration Release
.\scripts\Test-Windows.ps1 -Configuration Release
.\scripts\Test-FailureModes.ps1 -Configuration Release
```

`Test-Windows.ps1` requires an interactive Windows desktop. It operates only on a fresh isolated JX app-data directory, uses UI Automation to save settings, verifies tray/hotkey registration, second-instance activation, close-to-tray, real global shortcut restoration, graceful exit and persistent state after restart. It briefly sends the registered Ctrl+Alt+J shortcut to Windows and captures **only its own test window** for visual QA. Do not run concurrent copies of the native tests; they intentionally reserve the same shortcut.

The executable and **all adjacent self-contained deployment files** are under:

`src/JXAssistant.App/bin/x64/Release/net11.0-windows10.0.26100.0/win-x64/`

Do not copy the exe alone. This folder is an unsigned development artifact, not an installer or clean-machine release. See [packaging](installer/README.md).

## Local data and privacy

Default: `%LOCALAPPDATA%\JXAssistant`.

| Item | Contents |
| --- | --- |
| `settings.json` | Nonsecret preferences only; saved on explicit Save |
| `jxassistant.db` | Schema and optional start/stop/settings-save event types, at most 1,000 retained events |
| `logs/jx-*.jsonl` | Fixed event names/IDs and exception type/HResult, at most seven rotated files |

Diagnostic history is **off by default**. Disabling it stops new lifecycle records, but existing records remain until cleared or expired. Clear requires confirmation. Logical SQLite deletion is not a secure-erasure guarantee. Logs remain separate for operational errors and contain no prompt/audio/screenshot/key/exception-message content. Local files are not encrypted; same-user processes and administrators can read them. Runtime makes no network requests in this phase. See [SECURITY.md](SECURITY.md).

`--data-dir <absolute-directory>` changes the local directory. `--smoke-test <absolute-report-path>` requires an explicit data directory and launches the actual native window, verifies HWND/database/requested native registrations, writes JSON and exits. Test artifacts live in ignored `.artifacts/`; tests never overwrite normal user settings.

## Structure and next gate

- `src/JXAssistant.App`: WinUI views/MVVM and DI composition.
- `src/JXAssistant.Core`: platform-neutral contracts and validated state.
- `src/JXAssistant.Infrastructure`: JSON, SQLite and structured logs.
- `src/JXAssistant.Windows`: documented Win32 notification/hotkey/single-instance and WinRT inventory.
- `tests/JXAssistant.Tests`: unit, integration and security test folders; native UI tests are separate PowerShell scripts.
- `docs/ARCHITECTURE.md`: system design, future module boundaries, speech/KWS evaluation, permissions and source references.

Future modules are documented rather than shipped as empty implementations. **The current development host is Windows Server 2025, not Windows 11.** Server launch/test success does not satisfy the Windows 11 acceptance gate. Phase 2 starts after supported Windows 11 lifecycle, theme, tray, keyboard and accessibility verification, not after documentation alone.