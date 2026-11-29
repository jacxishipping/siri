# Explicit current-user sign-in startup

This is a default-off sign-in registration increment, not background reminder scheduling, verified real sign-in delivery or a production installer. The full seven-stage objective and all eight feature tracks remain unfinished.

## User workflow and authority

Open **Settings** and use **Inspect sign-in registration**. Inspection does not create, repair, remove or enable an entry. This control is separate from **Save preferences**; there is no startup-enabled JSON preference that can silently restore or overwrite a Windows choice.

When the fixed current-user slot is absent, **Review sign-in startup...** shows the complete exact executable, quoted command, data folder and registry location. The read-only native ContentDialog defaults to Cancel. Only its separate approval requests registration. Removing registration requires its own exact review and approval; Cancel preserves it. Closing the running app does not remove an already approved entry.

The registered command is the ordinary visible app with a fixed --data-dir argument. It does not grant microphone recording, wake-word listening, AI requests, Windows commands, routine execution or private-file monitoring. Separately enabled reminders may process while JX is open; startup does not grant their independent storage/Windows-alert/detail permissions. Startup is not an AI tool, routine step or command-broker capability.

The only product mutation is the **JXAssistant** REG_SZ value beneath **HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run**. No HKLM entry, Task Scheduler task, service, shell script, elevation or StartupApproved value is installed/edited. Registered means this exact value exists, not that Windows will launch it: Startup apps policy can still disable or delay launch. No attempt is made to override that policy.

A different, malformed, oversized or unreadable value in that same slot is a conflict: both change actions are refused. JX never automatically replaces/removes it. Other startup values are not enumerated. A separate data folder or moved executable is not silently substituted into an old entry. Remove the matching entry from its original copy before relocating it; unresolved stale/conflicting entries require deliberate inspection in Windows. Installer/update/uninstall migration is not implemented.

## Review, path and verification boundaries

- Reviews are immutable, reference-bound and one-use, with two-minute monotonic expiry. Refresh, replacement, Cancel, navigation, focus loss, Stop/Escape and lifetime shutdown revoke unused review. A late inspection cannot revive it.
- The complete native TextBox disclosure is line-preserving/read-only. AcceptsReturn is set before Text, and canonical CR/CRLF/LF readback must match before display and again before approval. A truncated/altered disclosure cannot authorize a change.
- Native application/data paths must exist on local fixed volumes. Relative, UNC/device, alternate-stream, quote/control-character, ambiguous trailing-dot/space and reparse paths are rejected. Ancestors are checked root-first before traversing descendants; no network-path fallback is used. Same-user filesystem races/aliases are not a security boundary.
- The command is capped at **260 UTF-16 characters by JX**, never truncated. Exact Windows quoting covers spaces, Unicode and trailing drive-root backslashes. Registration always targets the running JXAssistant.App.exe, not a user/model-supplied executable or arbitrary arguments.
- Native registry reads are bounded before allocation and strictly require terminated valid UTF-16 REG_SZ without embedded controls. Expand-string/binary/oversized/racing values fail closed rather than being expanded or repaired.
- A serialized native operation reinspects the exact current entry/target against the reviewed snapshot immediately before its write, then reads back registration or absence. Returned state must also match the exact approved command/application/data in the view model. A readback failure or mismatch is uncertain, not success.
- An attempted Windows write can have an effect even if its API/flush/readback later fails or cancellation occurs. No automatic retry or rollback is performed. An observed verified result after cancellation is retained as such; refresh before requesting another change. Shutdown waits for active registration work before disposing native resources.

This is a path registration, not a signed/pinned executable guarantee. Replacing files at the location can change what later runs; use a trusted stable installation. The path/data folder are readable Windows registry data outside encrypted personal-memory retention. Removing this one value is not secure erasure, removal of Windows-managed metadata, deletion of application data or proof that no other startup mechanism exists. Malicious software running as the same user or an administrator is outside this protection boundary.

## Evidence on November 29, 2026

Host: **Windows Server 2025 Datacenter 10.0.26100 x64, elevated development session**, not standard-user Windows 11 acceptance. No real logout/reboot/sign-in cycle was performed.

- Native Release app build and locked coherent publication succeed without warnings/errors. Final unsigned app: .artifacts/su/f07d4385/app. Its publish manifest requires and hash-verifies **14 files**, adding Views/SignInStartupView.xbf. Independent audit rechecks every size/hash. This is not signing, installer or release acceptance.
- **All 58 new startup cases pass** in the broader .artifacts/tests/startup-regression.trx: exact one-use review, expiry/revocation, late results/cancellation without rollback, conflicts/stale snapshots, safe errors, actual Windows argument parsing including Unicode/drive roots, path/length limits, bounded malformed registry decoding, concurrent calls and uncertain write/delete/readback failures. Unit registry stores are isolated fakes and do not register real startup values.
- **At this startup milestone, the full regression was not clean: 955 passed / 956 total, one failed, zero skipped.** The then-untouched TaskPlanTests.MissingExactApplicationTargetAndChangedAudioValuesCannotExecute failed at line 236 and passed alone; that isolated pass did not prove a fix. The later task-plan investigation adds a deterministic pre-fix reproducer of obsolete child cleanup clearing a replacement plan, fixes parent/child revocation ordering and passes a new full 960/960 regression. Both earlier reports are retained, no parallelism/approval guard was disabled and completed native startup approvals were not repeated. See AI_TASK_PLANS.md and TESTING.md; native plan handoff remains open.
- Initial focused .artifacts/tests/startup-focused.trx has 54 passed / 55, one test assertion-order error: the replay status replaced the earlier cancellation status before the assertion. The assertion order was corrected without changing cancellation semantics. Only that case and three new exact-returned-target negatives were rerun in startup-corrected-cases.trx (4/4); the subsequent full run passes all 58 startup cases.
- **Dark native full workflow:** .artifacts/startup-ui/1e9c573287a7447aa2266d6ea7b19785/startup-ui.json passes **six checks**. Defaults/inspection and actual disclosure Cancel do not register anything; separately approved native registration creates and verifies the exact real HKCU Run value; a new app process inspects the persistent entry; removal Cancel preserves it; separate native removal verifies absence. Both app exits and worker exit are zero. No safety-cleanup fallback was needed.
- **Light native visual-only:** .artifacts/startup-ui/2d46d1b6f978462cafdffe37817ac3f4/startup-ui.json passes **two checks**, actual complete disclosure/Cancel and normal exit zero, without registration. Dark/Light owned-window views and dialogs were visually inspected at 900x728. Cancel is the visually emphasized default. This is not keyboard-only/Narrator/high-contrast/DPI/multiple-monitor certification.
- Independent .artifacts/startup-native-audit.json verifies those eight native checks, all native app/worker exits, exact owned command/data manifests, provider/tray disabled, empty personal stores, all 14 publish hashes and current startup-slot absence. No owned product process remains. Prior completed import/export approvals were not replayed.

## Reproduction and QA safety

Run from the repository root. **Workflow temporarily registers this isolated QA instance in the real current-user startup slot, then removes it.** Do not run it to replace an existing user registration: it refuses any preexisting slot. VisualOnly performs no registration.

~~~powershell
$published = '.artifacts/su/f07d4385/app'
.tools/dotnet/dotnet.exe test tests/JXAssistant.Tests/JXAssistant.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~SignInStartup'
powershell.exe -NoProfile -File scripts/Test-SignInStartup.ps1 -ApplicationDirectory $published -Theme Dark -Mode Workflow
powershell.exe -NoProfile -File scripts/Test-SignInStartup.ps1 -ApplicationDirectory $published -Theme Light -Mode VisualOnly
~~~

The script uses only .artifacts/startup-ui/<id>/data, its exact spawned PID/HWND and native controls. Complete disclosure characters are compared before approval; native state and the actual bounded registry value are independently checked. A 240-second own-worker-tree watchdog does not count as graceful exit. Worker and parent safety cleanup can remove only the exact expected command after an owned manifest proves the slot was initially absent. A changed/unowned command is left untouched and reported. Needing this safety cleanup makes native removal acceptance fail; the passing workflow did not need it. StartupApproved and unrelated entries are never cleaned up by the script.

## Remaining gates

Actual sign-in behavior, Windows Startup apps disable/policy behavior, standard-user Windows 11, multi-monitor/scaling/keyboard/Narrator/high-contrast, stable trusted installation, signed installer/update/rollback/uninstall and independent security/performance review remain open. This does not implement closed-app/sleep-time reminder scheduling, successful standard-user notification delivery/activation, wake word, automatic routines or other proactive permissions. The identified task-plan discard/disposal ordering race has a later deterministic fix and 960/960 full regression; native AI-plan handoff still remains open. The full seven-stage goal stays active; artifact presence, unit cases and this narrow native workflow do not complete it.
