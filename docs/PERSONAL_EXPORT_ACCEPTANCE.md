# Native personal export and pending-picker acceptance

Recorded November 29, 2026 on Windows Server 2025 Datacenter 10.0.26100 x64, **not Windows 11**. This closes only the owned-fixture native Save/Cancel and ordinary window-close lifecycle gaps below. It does not complete memory/recovery, tray, accessibility, release acceptance or the seven-stage objective.

## Scope and fixture

The coherent unsigned artifact is .artifacts/publish-personal-import/20634544ae9a44038b2657da1354d048/app, already verified against its 13-file publish manifest. No product source changed or republish was needed for these checks. The earlier 898/898 regression, including 80 import cases, was not rerun merely to repeat completed stages.

scripts/Test-PersonalExport.ps1 reuses only a copy of data/personal.db from the owned import fixture .artifacts/personal-import-ui/52050433fd8b48fcab9be499056e40da. That earlier report remains failed after its completed native commit; NativeCommitReported=true, provider disabled, source SHA256 and normal exit establish the narrower reusable fixture. No completed import consent/approval or commit was replayed. The original source/database hashes are checked unchanged after each case.

Each new case gets an isolated .artifacts/personal-export-ui/<id>/data directory. The provider, tray, shortcut and diagnostic history are disabled. The existing New note action selects the personal-note kind using a blank unsaved draft; no note is saved or privacy permission changed. Picker discovery combines owned UIA scopes with exact native PID, unique HWND and main-window owner-chain checks. It never selects or closes an unowned picker.

## Four completed native stages

Each report is personal-export-ui.json beneath the listed evidence directory. Each passes three checks, with actual native app and worker exit codes both zero.

| Mode | Evidence directory ID | Verified behavior |
| --- | --- | --- |
| Save | 7e64843b7bed4ec69b7a952b69c485b2 | Actual plaintext disclosure, owned native Save picker, exact suggested-name/control identity, exact filename input and readback, actual selected-file write and product success status. |
| Cancel | 926608c2dbb348259f38287177da46b2 | Actual owned Save picker Cancel returns the product's cancelled status; no export is created. |
| ShutdownExport | 0f387339f17841c8829f83dd40374c1a | An actual export picker is visibly pending, with owner/PID rechecked immediately before ordinary native main-window close; app exits zero and picker is destroyed without an export. |
| ShutdownImport | 0344a4943af84e279a4f19acb2f0c009 | The same lifecycle checks pass with an actual import picker pending, before any file is selected; no import or export is performed. |

The native filename edit on this host is the unique Edit control 1001 within its ComboBox. Before changing it, QA verifies the product's suggested name. Bounded WM_SETTEXT/WM_GETTEXT operate only on the PID/root-checked edit, with exact full-path readback before native Save. There is no coordinate/global-key fallback, direct file-writer bypass or fake picker-success result.

Both shutdown cases post WM_CLOSE only to the exact owned main HWND with CloseToTray=false, exercising the existing OnClosing/ShutdownAsync path and lifetime-linked picker cancellation. No forced kill, synthetic tray callback or menu navigation is used in the passing shutdown cases. This is **not** a shell tray-icon gesture, tray Exit acceptance, sleep/resume, crash/forced-termination recovery, cancellation rollback or general closed-app scheduling proof.

The selected export is version 2, Memory, exactly one full Unicode record, Imported origin, revision 1, the protected store's new ID (not the source ID), and unchanged original creation/modification timestamps. Its SHA256 is 4D271881C6582F9C2C22185EA0974305B7819173AFBD6FD6117DED622E9B8D1B. The export is deliberately readable and remains outside JX retention/deletion.

## Independent read-only audit and visual scope

.artifacts/personal-export-native-audit.json records all four reports and worker exits, 12 scoped checks, SQLite integrity/schema 2, byte-identical protected rows and privacy settings compared with the seed, unchanged original source hash, absence of the owned title/text plaintext canaries from database bytes, and no leftover temporary export files. Only Save has an owned-export.json, whose ID/content/provenance/timestamps and SHA256 match the expected record. No owned product process remains after the checks.

The exact-owned-HWND 900x728 Dark result image was inspected. It preserves the existing native shell and readable import/export controls. Status/content assertions use native properties and file readback, not an inference from the screenshot. No desktop or native picker directory-list screenshot was taken. This does not certify Narrator, general keyboard operation, high contrast, multiple monitors or scaling.

## Negative evidence retained

- ec78e21a51a74bda8e57f227e2a38386: initial root-only UIA picker discovery omitted a nested owned picker scope.
- 664da54f85554b6e937dde95d4027ddb: picker found, but the harness incorrectly required the import-style filename edit ID 1152 rather than the observed Save edit 1001.
- c11368ef96f94762bf7358fe7254fa1d: unrelated notes ComboBox popup lost visibility/focus. The final harness uses the existing New note control with exact selection-container readback instead of weakening focus guards.
- 4ef18284331246cea978a1a0ade2d766: cross-process child Edit readback incorrectly used GetWindowText. The corrected bounded WM_GETTEXT path passed; no product export change was required.
- aa58763b51cd4d8d8c5611cee5231b53, 74d4bd637ff24cbf89a3baa9ae59fd6c and 443065b16df64d76b01e8d5332fcccea: an injected owned notification callback opened a native menu, but this host exposed it only as a UIA Pane without menu items. These are not shell-gesture or successful Exit evidence.
- 0561cd4d3ce040cfa3131e2f597d0622: attempted owned-menu key messages did not establish Exit activation. It is not proof of a product shutdown deadlock. That unsuccessful synthetic menu route was removed from the harness; ordinary native window-close acceptance was tested separately and passed.

Failed reports remain failed. This is staged acceptance after QA corrections, not a newly rerun uninterrupted import/export journey or proof that the unsuccessful menu routes worked.

## Reproduction

~~~powershell
$published = '.artifacts/publish-personal-import/20634544ae9a44038b2657da1354d048/app'
$seed = '.artifacts/personal-import-ui/52050433fd8b48fcab9be499056e40da'
foreach ($mode in @('Save','Cancel','ShutdownExport','ShutdownImport')) {
    powershell.exe -NoProfile -File scripts/Test-PersonalExport.ps1 -ApplicationDirectory $published -SeedEvidenceDirectory $seed -Mode $mode -Theme Dark
}
~~~

The seed is an explicitly identified prior owned QA artifact, not normal user data or a product backup/import interface. The outer worker has a 240-second watchdog confined to its own process tree; timeout never counts as graceful shutdown. Same-user filesystem aliases/races and a maliciously altered test environment are not security boundaries.

Remaining: actual cross-account/backup/downgrade recovery; structured approved preferences and further separately authorized recall; Windows 11 hardware/accessibility/real-provider/physical-audio acceptance; native shell tray behavior; standard-user notification delivery/activation and sleep/background/startup scheduling; native AI-plan handoff; signed installation/update/rollback; independent security review and the rest of all eight feature tracks. The full seven-stage goal remains active and unfinished.
