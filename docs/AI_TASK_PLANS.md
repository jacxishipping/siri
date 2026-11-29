# Ordered AI task plans

Updated November 29, 2026. A bounded proposal and individually approved execution increment is implemented. Native WinUI handoff acceptance remains open; this is not an autonomous agent, a production release or completion of the seven-stage objective.

## Explicit workflow

1. Save and consent to a provider/model, then grant only the required Windows command capabilities. File actions require a folder selected through the native picker.
2. In Conversation, enable **Offer action drafts for this session**, then **Draft one ordered task plan instead of separate actions**. Both are session-only and start off. Explicitly Send the request; enabling either option sends nothing.
3. The provider may return one named ordered proposal containing one to eight supported actions. Review the complete plan in Windows commands: original client request, typed literal targets, required capabilities, dependencies and expected verification. A model-authored name is not authority.
4. Explicitly review the next step. This imports inputs only; it neither prepares nor executes a command. Resolve any required application or output selection using local inventory.
5. Create the existing native exact-target preview, then use its separate default-Cancel confirmation. Only **Approve and run** dispatches that step through the existing permission broker. Inspect the actual result.
6. Only a broker result of **Verified** permits the next step to be reviewed. The next step still needs its own preview and approval. No first step, next step, retry or recovery runs automatically.

These are strict ordered prefix dependencies: every earlier step must be verified. Branches, output variables, dynamic replanning, screen/model-vision steps and UI Automation steps are not implemented in this mode. Existing manual routines and manual UIA plans remain separate.

## Proposal and approval boundaries

- `jx_propose_task_plan` is the single outer proposal tool. Its allowed inner tools are the same finite, permission-scoped Windows action draft types, not shell text or arbitrary tool names. Each step contains an exact inner JSON object encoded as `arguments_json`; the complete envelope and every step must validate before anything is published.
- Strict parsing rejects unknown or duplicate fields, malformed arguments, unsupported tools, missing permissions, unsafe relative file targets and invalid late steps. One invalid step rejects the whole proposal. Actual tool-schema text is charged to the existing context budget.
- The original goal comes from the submitted client request, never a model-supplied replacement. Quoted goals, names and retrieved instructions cannot grant capabilities or approve actions.
- Application proposals require an exact local discovered-name match. Audio targets require local output selection. Local inventory, selected absolute scope paths and command results are not automatically uploaded.
- A plan retains its original revocable source and remaining five-minute deadline. Import or resume does not renew it. Monotonic elapsed time also prevents a wall-clock rollback from extending an imported plan.
- Each step has one reference-bound child suggestion and one bound native preview ID. Edited values, copied child IDs, replayed previews, changed permissions and expired or revoked sources cannot authorize another action. Existing native broker preview limits still apply.
- AI-origin steps cannot be transferred into a manual routine to escape their source lifetime or provenance. Plans and outcomes are session-only: no persisted plan replay, durable execution history or restart recovery is claimed.

## Pause, cancellation and uncertain effects

Idle window focus loss pauses plan review and invalidates the current preview. **Resume review** is an explicit local action: it revalidates the same source, permissions and original deadline, restores no approval and executes nothing. Review and a fresh native preview are still required.

An executing or uncertain step cannot be made safely resumable by this idle-review mechanism. Stop, source revocation, a new request, relevant configuration/key changes, permission changes and expiry prevent dependent execution. Nonverified results stop the plan. Do not infer rollback from cancellation or silently retry a possibly completed non-idempotent action.

A verified result observed after cancellation is retained as an observed effect, but it does not permit a dependent step. Inspect actual local state before recovery. The UI distinguishes verified outcomes from canceled, rejected or uncertain work.

## Privacy and conversation behavior

A structured plan proposal is not stored as an ordinary completed chat turn, automatically spoken, or carried into later model context. Native execution results are not automatically submitted to the provider. Ordinary textual clarification turns remain ordinary conversation.

The separately reviewed saved-context request path forces proposal mode off and offers no Windows tools, even if the plan-mode toggle is enabled. This does not make ordinary conversation or separately opted-in history a general secret-storage boundary.

## Verification recorded on this host

Host: Windows Server 2025 Datacenter 10.0.26100 x64, **not Windows 11**.

- Earlier plan-milestone regression: **818 passed, zero failed or skipped**, including **57 plan-specific cases** across `TaskPlanTests` and `TaskPlanConversationTests`. Evidence: `.artifacts/tests/ai-plan-final-regression.trx` and `.artifacts/ai-plan-regression.log`.
- Coverage includes whole-envelope rejection, permission/schema bounds, original-goal provenance, source revocation, monotonic expiry, reference/preview replay resistance, no automatic advancement, uncertain cancellation, explicit idle pause/resume and saved-context tool suppression. Four protocol fixtures cover actual HTTP adapter serialization and plan decoding; these are not authorized real-provider tests.
- `RealWindowsFileBackendVerifiesTwoPlannedEffectsWithoutAutomaticAdvancement` uses the actual Windows command backend and permission broker in an owned temporary folder. It independently previews and approves directory creation and file copy, checks no automatic second operation and verifies copied bytes. This is real OS file-effect evidence, **not native WinUI end-to-end acceptance**.
- The published application is `.artifacts/publish-ai-task-plan/28990c60d36146f08b37117b12824ba2/app`. The publish manifest requires 12 files, including `CommandsView.xbf`, alongside the existing native views. Publish evidence is `.artifacts/ai-plan-publish.log`.

### Later full-suite failure and revocation-order fix (2026-11-29)

The startup increment's retained .artifacts/tests/startup-regression.trx reports **955 passed / 956 total, one failed, zero skipped**. TaskPlanTests.MissingExactApplicationTargetAndChangedAudioValuesCannotExecute fails at line 236: CanPreview is false after selecting the audio output, before the subsequent changed-volume assertion. No unauthorized execution occurs. Its initial isolated pass did not prove a fix; neither report was overwritten.

Investigation then adds DiscardedPlanCleanupCannotClearAReplacementPlan. A bounded owned synchronization context starts the old revocation callback and delays it after its original-instance check, at its first preview notification. The test discards the old plan, imports/selects a replacement audio plan, then releases that already-entered cleanup. **Before the fix it deterministically fails with the replacement still Reviewing but its copied inputs cleared** (.artifacts/tests/task-plan-revocation-red.trx). This demonstrates the missing ownership/lifetime ordering, rather than treating another isolated green run as an explanation.

DiscardTaskPlan and CommandsViewModel.Dispose previously disposed/cancelled the parent TaskPlanExecution before unregistering its imported child suggestion. Parent cancellation could therefore post obsolete child cleanup which raced new inputs. Both paths now unregister and clear the owned child first, then dispose the parent. No new automatic action, restored approval, weaker source identity/expiry check, foreground exception or rollback assumption is introduced.

Four new cases cover delayed old cleanup, discard and disposal queuing no obsolete child callback, and already-queued external source revocation not clearing a separately reviewed replacement preview. External revocation still immediately blocks the old CanPreview/CanApprove and cannot dispatch its stale approval; changed replacement volume still invalidates the new preview. No native command executes in these fixtures.

The focused four new cases plus the original failed case pass **5/5** (.artifacts/tests/task-plan-revocation-focused.trx). The subsequent changed-code full regression passes **960/960, zero failed/skipped** (.artifacts/tests/task-plan-revocation-regression.trx); parallelism is not disabled. This closes the identified self-generated discard/disposal callback race with direct pre-fix evidence, not a blanket guarantee about every possible lifecycle race or production environment.

The coherent unsigned updated app .artifacts/tpr/096f8867/app builds and verifies 14 manifest files. Owned native smoke .artifacts/smoke/39312c6ec1bf487cab64d51d09368d4f/report.json passes a real HWND, database initialization and ordinary exit on the elevated Server host. It does not repeat old native startup/import/export approvals or prove native AI-plan handoff, Windows 11, hardware voice, signed installation or real provider acceptance. Those full-objective gates remain open.

### Additional foreground tracing (handoff still open)

A subsequent read-only owned-window state trace, .artifacts/ai-task-plan-ui/1d5e65e6e43849929ec6818647cafacb/owned-window-state-1.csv, records genuine external foreground transitions while the app remains visible and unminimized. That probe failed before ChatSend with zero requests and normal exit. QA then explicitly activated only its owned main window and avoided resetting scroll for already visible controls; .artifacts/ai-task-plan-ui/a23f47ca181d42f8a93a2c78d8aa2060/ai-task-plan-ui.json still failed because Windows refused foreground activation before folder selection, with zero requests/effects and normal exit. No product focus-loss defect was proven and no foreground/approval guard was bypassed. Unchanged native attempts were not repeatedly replayed.

### Native WinUI acceptance remains open

`scripts/Test-AiTaskPlan.ps1` uses an owned native window, an explicitly selected owned folder and a bounded loopback provider. It checks default-off behavior and full plan inspection before attempting independent previews, Cancel, approvals and file-result verification. Its full acceptance criteria have **not passed** on this host.

- Final Dark probe: `.artifacts/ai-task-plan-ui/b91f75f7e62546b0b915ee9fd0bfddb8/ai-task-plan-ui.json` reports **Success=false**, three completed checks, one loopback request and normal app exit code 0. Default-off behavior, native scoped folder selection and full two-step plan inspection passed. Review then paused on window activation changes before the first command approval; zero plan steps were verified and no plan-created directory or copied file appeared.
- Final Light visual-only probe: `.artifacts/ai-task-plan-ui/f9f722574fdf4c6ba716d6e020d4fffc/ai-task-plan-ui.json` reports **Success=false**, one completed check, zero requests and normal app exit code 0. The exact-owned-foreground guard stopped folder-picker invocation. No current Light visual acceptance is claimed.
- Earlier probes exposed a QA variable-scope collision and one watchdog termination of the exact owned worker tree; the latter was not a normal exit and produced no completed native acceptance report. Another probe established idle window deactivation as the original terminal-stop reason. The product now supports safer explicit idle pause/resume, with dedicated tests, but the final native handoff still pauses before approval.

Do not weaken foreground, permission or approval guards merely to obtain a pass. A pre-change Dark overview screenshot is not final-control, Light-theme, keyboard or accessibility certification.

## Reproduce and finish acceptance

From the repository root:

~~~powershell
.tools/dotnet/dotnet.exe test tests/JXAssistant.Tests/JXAssistant.Tests.csproj -c Release --no-restore
powershell.exe -NoProfile -File scripts/Test-AiTaskPlan.ps1 -ApplicationDirectory <published-app-directory> -Theme Dark
powershell.exe -NoProfile -File scripts/Test-AiTaskPlan.ps1 -ApplicationDirectory <published-app-directory> -Theme Light -VisualOnly
~~~

The native commands currently reproduce an open host/UI handoff gate, not a guaranteed passing check. Diagnose owned-window activation without bypassing fresh approval, then verify Cancel causes no effect, both separately approved native steps produce the expected owned effects, no automatic advancement or result upload occurs, and final native UI is readable in both themes.

Still open: Windows 11 hardware/privacy/keyboard/Narrator/DPI/multimonitor acceptance; authorized real-provider behavior; physical voice/wake/interruption recovery; standard-user reminder delivery and background scheduling; memory preferences/import/migration/native export acceptance; individually authorized read-only integrations; broader scoped document assistance; durable history/recovery; screen/UIA plan integration; and signing/install/update/rollback/security gates. See [the eight-track enhancement plan](ENHANCEMENT_PLAN.md) and [the implementation roadmap](../IMPLEMENTATION_ROADMAP.md).
