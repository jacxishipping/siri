# Windows commands: implemented increment and acceptance

Updated November 29, 2026. This is a manual native-command increment, not completion of the full Windows-control phase or Windows 11 acceptance. AI proposals remain blocked; there is no conversation tool executor.

## Operational path

The Windows commands workspace exposes nine sealed typed requests: discovered application launch, selected-output volume/mute, plain-text clipboard read/write, and selected-local-folder list/create/copy/move. Every action follows permission → immutable preview → separate native confirmation (Cancel by default) → execution → result/readback. Inventory refresh and preparing authorized metadata are not execution; clipboard text is not read for a preview.

CommandPermissions is session-only and defaults off. A folder picked through the Windows App SDK FolderPicker is an independent local scope, not a filesystem-wide grant; JX does not save it. The OS picker may retain recent locations outside JX's app data. Permission/scope changes revoke pending approvals and signal cancellation. Stop, navigation, deactivation, hiding and shutdown discard pending work; restoring from tray requires a fresh preview and reactivates the workspace. A single root Escape accelerator cancels voice/commands when the app receives it; actual keyboard/Narrator acceptance remains pending.

CommandBroker stores at most eight previews for two minutes. Unpredictable IDs are consumed once, including busy/failing/interrupted attempts. Edits invalidate previews. One execution at a time, a 60-second deadline, permission-version/native-target rechecks and no automatic effect retry. The trusted native UI alone calls ExecuteApprovedAsync after confirmation. This in-process intent contract is not a boundary against code execution or same-user malware.

Results distinguish verified, rejected, unverified, canceled before dispatch and interrupted after dispatch. Cancellation cannot promise to undo changes already dispatched. A native error/uncertain outcome must not be presented as success or automatic rollback. Audit events carry fixed kind/phase enums and timestamps only, never paths, clipboard text, arguments or raw exceptions. Capabilities/scopes/previews/results remain in memory, not JSON/SQLite/history; dropping references is not secure erasure.

## Native backends

- **Applications:** Shell AppsFolder discovery filters documents/URLs/argument-dependent entries instead of treating every item as a launch command. Classic launch requires a discovered existing executable, held path/image identity, no arbitrary arguments, UseShellExecute=false and process-image readback. Packaged launch uses the registered AUMID and IApplicationActivationManager, but packaged acceptance is unverified. A running PID/image is not proof that a window finished loading or a task succeeded. No elevation/shell fallback.
- **Audio:** stable selected active render endpoint, current-volume/mute snapshot, changed-state rejection, property setter and readback. No default-device migration. Discovery was exercised; actual audible volume/mute changes were deliberately not made during development, so write/hardware acceptance is pending.
- **Clipboard:** OpenClipboard, sequence preconditions, strict CF_UNICODETEXT and a same-process real owner HWND. Preparing reads only the sequence. Import scans at most 16,385 UTF-16 units for a terminator, allowing allocator padding but refusing oversize/unterminated/malformed text; payload limit is 16,384 units. Writes allocate before EmptyClipboard, transfer GMEM_MOVEABLE ownership correctly and read back before reporting verification. Clearing other formats is warned in the exact preview. Other apps, Windows history/cloud sync and pagefiles are outside JX's control.
- **Scoped files:** local relative paths only; no traversal, ADS/device/UNC alias, protected-system-root or reparse traversal. Multiply linked content sources are refused. Parent/root/source handles retain critical paths and identity is rechecked against the preview. Listing is nonrecursive, at most 200 accessible entries/10,000 scanned, metadata only. Create makes one new directory under an existing parent. Copy is one regular file ≤128 MiB, streamed SHA-256 plus destination readback, unique owned staging, no-overwrite native publication. Move/rename retains source identity and publishes without replacing. The FILE_RENAME_INFO buffer is zero-padded/terminated and uses byte lengths; repeated-transfer tests guard that native boundary. Owned staging cleanup is by handle, not deletion of an arbitrary destination path.

No arbitrary shell/PowerShell, executable arguments, recursive operation, overwrite, permanent/recycle deletion, elevation fallback, process/window management or autonomous agent is exposed. These remain requirements rather than silently substituted features. Unsupported filesystem/cloud/reparse/cross-volume cases may be rejected rather than falling back unsafely.

## Recorded local evidence

- Release build: zero warnings/errors. `.artifacts/tests/jxassistant.trx`: 271 passed, zero failed/skipped. Broker/viewmodel tests cover approval expiry/use/revocation/cancel/busy, stale results and Unicode. Real temporary-file integration covers create/list/copy/move, source/parent replacement, traversal/reparse/hard links, no-overwrite, 128 MiB/200-entry bounds and repeated native transfers.
- Native file UI, `.artifacts/commands/cb72d1ea74e54857a1a0db94b0ef988b/commands-ui.json`: five checks passed. Real OS folder picker → exact preview → separate confirmation → actual directory creation/readback; editing invalidation, restart default-off and no app-persisted target data. Own-window rendering inspected. The picker name field was hidden by this host's UIA provider, so the test used checked own-dialog Win32 control messaging, not simulated global input or a scope backdoor.
- Native command lifecycle, `.artifacts/commands/b3cc5bd61ffb4ea6ba53811308c7145b/commands-ui.json`: three checks passed. Close-to-tray hid the live command workspace and revoked its preview; second-instance activation restored it without reviving approval; a new preview and Stop worked after restore, followed by graceful exit. No clipboard text was read.
- Earlier default-off and clipboard-preview/canceled-confirmation checks passed separately; those combined attempts stopped at the picker-harness discovery stage. A single full combined UI run after harness repair is not claimed. Reproduce the recorded focused modes with Test-Commands.ps1 -FileOnly / -LifecycleOnly.
- `.artifacts/commands/native-ef3bb870b55e47efb088159205bfe6dd/application.json`: OS discovery and actual launch of only the newly built test-owned executable verified by running process image. The uniquely named own Start Menu shortcut and child were cleaned up. Read-only inventory found 55 supported application entries (including that fixture) and one audio output. This does not certify arbitrary applications or packaged activation.
- `.artifacts/commands/isolated-clipboard.json`: seven real native clipboard core checks in a new private window station. `.artifacts/commands/native-6838b57e8a954c9d9bd5c523d37f0a64/isolated-clipboard.json`: six later padding/prefix/oversize/unterminated/malformed-Unicode boundary checks. The single-use helper never reattaches the real station; process exit and private station release were checked. No interactive clipboard was inspected/changed. These were separate recorded runs, not one combined-mode claim.
- Current smoke: `.artifacts/smoke/bc7c96c8e24742529a5b90f135fe174a/report.json` (2,221 ms initialization on this host, not a target). Conversation regression: 18 native loopback/nonrecording-voice checks in `.artifacts/conversation/198693f698d84e51bbfd2c8e2a932ad1/conversation-tests.json`. Failure modes: four groups in `.artifacts/failure-modes/c821387a8d3940128c277c2940d180c9/failure-modes.json`. The later UI-only root accelerator/tray-restoration build and targeted lifecycle checks are recorded separately above.

Test-NativeCommands.ps1 builds a standalone locked test helper, not shipped in the app. Clipboard tests fail without a new isolated station; no elevation or real-clipboard fallback. Its no-argument fixture mode is a bounded 60-second test process; only this own executable is launched/terminated by the application probe. Test UIA targets JX and its own picker; it is not a shipped product UIA agent.

## Remaining acceptance and scope

Windows Server 2025 build 26100 is the current host, not Windows 11. Windows 11 standard-user/keyboard/Narrator/DPI/multimonitor acceptance, packaged launch, real user-approved audio/clipboard behavior, arbitrary application readiness, filesystem/cloud compatibility and independent security review remain pending. Do not infer them from fake backends, private stations, read-only discovery or own-window tests.

The broader phase still needs approved typed AI proposals, app/window management, recycle-bin deletion, controlled PowerShell and their security tests. The full objective also retains wake word/acoustic voice, authorized model acceptance, consented capture/OCR/UIA/multistep recovery, opt-in memory/routines and signed installation/update/rollback/security work.

## Primary references inspected

- https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-iapplicationactivationmanager-activateapplication
- https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-setclipboarddata
- https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getclipboardsequencenumber
- https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_rename_info
- https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-createfilew
- https://learn.microsoft.com/windows/apps/develop/files/pickers-cpp-win32
- https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-createwindowstationw
