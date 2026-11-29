# Reviewed personal-data import and schema migration

Updated November 29, 2026. The explicit export-based import path, imported provenance and compatible schema migration are implemented with bounded tests and staged owned native evidence. This is not full account recovery, Windows 11 validation, native export acceptance or production readiness. The full seven-stage objective remains active.

## User workflow

1. In **Memory & history**, separately enable storage for the type being imported. Import never enables history or personal memory and cannot bypass either consent.
2. Choose **Choose JX export to review...** and explicitly select one existing local JSON file through the native open picker. No folder scanning, background import, network path or model request is used.
3. Inspect the read-only review: export version/type/date, retention, counts of additions/duplicates/expired records, and each record's original ID/revision, new local ID/revision, original timestamps, title and full untrusted text. The selector inspects records; all entries marked Add are proposed. It is not a per-record inclusion selector.
4. **Cancel** is the default. Only the separate **Import N new records** button requests commit. If nothing is eligible, commit is disabled. Navigating away or application-lifetime cancellation revokes the pending operation.
5. Search the imported record normally. It is labeled **Imported external data**, including after edits/restart and in separately reviewed saved-context disclosure. Imported history is not presented as proof that the conversation really happened.

The summary and record pane scroll independently where needed. Native review comparisons normalize only CR/CRLF/LF presentation; the immutable parsed text and saved text are not rewritten or truncated. No file is modified by selecting or reading it.

## Portable format and bounded parsing

- Accept only UTF-8 JXAssistant.Personal exports, versions 1 and 2, at most 32 MiB and 200 entries of one type. A leading UTF-8 BOM is accepted; UTF-16, malformed Unicode/JSON, comments, additional JSON values, unknown/duplicate/missing fields, mixed kinds, repeated source IDs and unknown versions fail the complete import.
- All IDs, text limits and revisions validate before publication. Timestamps must be UTC, creation must not follow modification, modification must not follow export, and export must not be in the future. Incorrect device clocks can therefore require correction and a fresh export/review; timestamps are not silently adjusted.
- Version 1 entries contain Id, Kind, Title, Text, CreatedUtc, ModifiedUtc and Revision. Version 2 also contains Origin. Imported Origin values are never trusted as local provenance: every addition is stamped Imported regardless of the source claim.
- Parsing copies the input into an owned bounded buffer. The parser's copy and the viewmodel's source byte buffer are cleared; the latter is cleared before native disclosure. Managed strings, snapshots, OS caches and the original plaintext source are not guaranteed securely erased.
- The file reader opens only the explicitly selected absolute .json path, outside JX private/application folders. It rejects network/device/alternate-stream/reparse paths, checks the size before allocation and uses a read-only stream. These path checks are not a defense against hostile same-user aliases, hard links or filesystem races.

## Add-only policy and execution lifetime

Every addition gets a new GUID, revision 1 and Imported origin. Original title, text, creation and modification times are preserved. Source IDs cannot overwrite local records. Source revisions are visible in review but do not become local edit authority.

Exact duplicates are identified by kind, title, text and original creation/modification timestamps, independent of ID/revision/origin. Duplicates within the file or already present locally are skipped. Entries expired under the current 1-365-day retention are also skipped; importing never refreshes their age. Import does not evict existing records. Normal future history trimming and retention still apply after import.

The store issues a reference-bound one-use review, with two-minute monotonic expiry and the current privacy/data epoch. Copies/forgeries, replay, replacement review, opt-out/re-enable, relevant local changes and newly expired entries require fresh review. Commit also rechecks persisted privacy settings and the complete baseline of the destination kind inside its transaction, catching another store instance's intervening writes.

All additions are protected using the destination's current-user secret protector and committed in one SQLite transaction. Per-kind 200-record and shared 16 MiB protected-payload limits still apply. Encryption errors, late capacity failure, stale permission and cancellation before commit roll back the transaction; no partial batch is accepted and no unprotected fallback is used. The review is consumed even when commit fails. There is no automatic retry.

Cancellation after a completed commit does not undo it. Refresh/search before relying on state. No automatic backup restoration, rollback executor, merge/replace mode or source-file deletion exists. Import invalidates an earlier saved-context disclosure; storage/import consent never grants permission to send imported information to a provider or execute embedded instructions.

## Schema migration and recovery limits

Personal SQLite schema 2 retains the existing tables and protected chunk format, adding Imported provenance to the protected record model. Initialization transactionally upgrades compatible schema 0/1 to 2 while retaining privacy settings and valid records. A legacy protected payload without Origin decodes as Local. Invalid legacy settings roll the schema transaction back; future versions above 2 are refused rather than replaced or downgraded.

New exports use portable version 2. Version 1 exports remain importable after explicit review. The export-based path re-protects additions using the destination protector, rather than copying account-bound ciphertext. Independent-key fixtures verify this boundary; an actual second Windows account migration has not been tested. Actual Windows DPAPI tests cover a synthetic legacy record and new imported data under the current account.

Older development binaries that support only schema 1 cannot open a migrated schema 2 database. There is no signed upgrade/backup/rollback/recovery system yet. Do not infer a production-safe downgrade or complete account/data recovery from compatible-payload tests. Later owned Server-host native export Save/Cancel and ordinary window-close with either picker pending pass in four scoped stages; see PERSONAL_EXPORT_ACCEPTANCE.md. This is not Windows 11, shell tray or recovery acceptance.

## Evidence recorded on this Server host

Host: Windows Server 2025 Datacenter 10.0.26100 x64, not Windows 11.

- Full regression: **898 passed, zero failed/skipped** in .artifacts/tests/personal-import-regression.trx; **80 import-specific cases** cover strict parsing, consent, exact disclosure, source-buffer clearing, duplicate/expiry limits, forged/stale/replayed reviews, external database/policy changes, late quota/encryption failures, cancellation/revocation, saved-context invalidation, compatible legacy migration and actual current-user Windows DPAPI. Build and publish have no warnings/errors.
- Coherent unsigned app: .artifacts/publish-personal-import/20634544ae9a44038b2657da1354d048/app. The manifest requires and hash-verifies **13 files**, now including PersonalView.xbf. This proves artifact consistency, not release acceptance.
- Initial Dark report .artifacts/personal-import-ui/694c773defef4ee9be704f4c2606f97c/personal-import-ui.json is **failed**, not discarded: native picker/read-only full Unicode review and actual Cancel passed; a separately approved import then committed, but a QA variable-scope collision blocked record selection. Independent read-only SQLite metadata confirms schema 2 and one memory row. Its app exit was 0.
- Next Dark report .artifacts/personal-import-ui/52050433fd8b48fcab9be499056e40da/personal-import-ui.json is also **failed**: two checks completed, NativeCommitReported=true, app exit 0. QA then rejected ambiguous same-name selectors elsewhere in the native tree. The QA selector was narrowed to visible/enabled items with the exact ComboBox selection container and unique runtime identity; product approval was not weakened.
- Only the unfinished stages were continued against that same committed owned fixture. .artifacts/personal-import-ui/265d1e42699c46d09def950158702513/personal-import-ui.json **passes two post-commit checks**: a new app process reloads exactly one imported record with full Unicode text, source SHA256 unchanged and no plaintext content found in the database; reopening the same source proposes zero additions with commit disabled, and Cancel/fresh search retain exactly one record. No import approval or write was replayed; app exit 0.
- Light visual-only .artifacts/personal-import-ui/2c93da6f73d541959a2f1f0d42537b39/personal-import-ui.json **passes two checks**: defaults/provider disabled, actual owned native file selection, full read-only disclosure and Cancel. App exit 0. Independent final audit checks the owned database remains empty after Cancel. Dark summary/provenance-list and Light summary/metadata views were inspected at 900x728. Full Unicode content was asserted through native ValuePattern; no general keyboard/Narrator/scaling certification is implied.

This is staged native evidence, not a newly rerun single uninterrupted full pass. Preserve the failed reports and scope of each passing continuation. Later export/lifecycle acceptance reuses only a copy of the already committed owned protected fixture, without replaying import consent or approval: four modes, 12 checks, actual native Save/Cancel and import/export pending-picker ordinary window-close, all native app/worker exits zero. See PERSONAL_EXPORT_ACCEPTANCE.md and .artifacts/personal-export-native-audit.json; no product change or repeat of the 898-test regression was needed.

~~~powershell
.tools/dotnet/dotnet.exe test tests/JXAssistant.Tests/JXAssistant.Tests.csproj -c Release --no-restore
powershell.exe -NoProfile -File scripts/Test-PersonalImport.ps1 -ApplicationDirectory <published-app> -Theme Dark
powershell.exe -NoProfile -File scripts/Test-PersonalImport.ps1 -ApplicationDirectory <published-app> -Theme Light -VisualOnly
~~~

The QA-only CommittedEvidenceDirectory option verifies the remaining persisted-readback/duplicate stages of a prior owned fixture with matching source SHA256, disabled provider and normal prior exit; it does not replay import approval. It is not a product recovery or background-import feature.

Remaining: actual cross-account recovery; structured approved preferences and further explicitly authorized recall; independent sensitive-data review; Windows 11 hardware/accessibility/real-provider/physical-audio acceptance; standard-user notification/background scheduling; AI-plan native foreground handoff; signed installer/update/rollback and the rest of the seven-stage objective. See MEMORY_AND_HISTORY.md and ENHANCEMENT_PLAN.md.
