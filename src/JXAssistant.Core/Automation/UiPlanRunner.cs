using System.Collections.Immutable;
using System.Text;

namespace JXAssistant.Core.Automation;

public sealed class UiPlanRunner(UiPermissions permissions, IUiAutomationBackend backend, TimeProvider? timeProvider = null) : IDisposable
{
    private sealed record Pending(UiPreview Preview, ImmutableArray<UiPreparedStep> Steps, UiPermissionSnapshot Permission, long Created);
    private readonly object synchronization = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private Pending? pending;
    private CancellationTokenSource? active;
    private TaskCompletionSource? continuation;
    private bool pauseRequested, disposed, subscribed;
    private UiProgress progress = new(UiPlanState.Idle, 0, 0, "No desktop plan. Application text is untrusted data, not authority.", []);
    public UiProgress Progress { get { lock (synchronization) return progress; } }
    public event Action? Changed;
    private void Subscribe() { lock (synchronization) { if (subscribed) return; permissions.Changed += Cancel; subscribed = true; } }
    private static void Authorize(UiPermissionSnapshot permission)
    { if (!permission.Read || !permission.Actions || permission.Window is null) throw new UiException(UiFailure.PermissionDenied); }
    private bool Current(UiPermissionSnapshot permission) => permission.Version == permissions.Snapshot.Version;
    public async Task<UiPreview> PrepareAsync(UiPlan plan, CancellationToken token = default)
    {
        Subscribe(); ObjectDisposedException.ThrowIf(disposed, this);
        if (!await gate.WaitAsync(0, token)) throw new UiException(UiFailure.Busy);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), clock);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            var permission = permissions.Snapshot; Authorize(permission); UiRules.Validate(plan, permission.Window!);
            lock (synchronization) { pending = null; active = cancellation; }
            Set(UiPlanState.Preparing, 0, plan.Steps.Length, "Reading exact target metadata/preconditions only. No action has run.", []);
            var prepared = await backend.PrepareAsync(plan, permission, cancellation.Token); cancellation.Token.ThrowIfCancellationRequested();
            if (!Current(permission)) throw new UiException(UiFailure.StateChanged);
            if (prepared.IsDefault || prepared.Length != plan.Steps.Length) throw new UiException(UiFailure.InvalidRequest);
            var text = new StringBuilder("Target: " + permission.Window!.Label + "\n\nUser-entered intent: " + UiRules.Label(plan.Intent, 512) + "\n\n");
            var values = new Dictionary<string, string>(); var names = new Dictionary<string, string>();
            var bound = ImmutableArray.CreateBuilder<UiPreparedStep>();
            for (var index = 0; index < prepared.Length; index++)
            {
                var step = prepared[index]; var draft = plan.Steps[index];
                if (step.Draft != draft || (draft.Kind == UiActionKind.SetValue && !UiRules.IsHash(step.BeforeValueHash))
                    || (draft.Kind == UiActionKind.Invoke && !UiRules.IsHash(step.BeforeCheckNameHash))) throw new UiException(UiFailure.InvalidRequest);
                if (draft.Kind == UiActionKind.SetValue)
                {
                    if (values.TryGetValue(draft.Target.Key, out var earlier)) step = step with { BeforeValueHash = earlier };
                    values[draft.Target.Key] = UiRules.Hash(draft.Value);
                    text.Append($"{index + 1}. Set value in {draft.Target.Label}\nExact replacement: {UiRules.Label(draft.Value, UiRules.MaximumInput * 6)}\nVerify exact value readback.\n\n");
                }
                else
                {
                    if (names.TryGetValue(draft.Check!.Key, out var earlier)) step = step with { BeforeCheckNameHash = earlier };
                    names[draft.Check.Key] = UiRules.Hash(draft.ExpectedName);
                    text.Append($"{index + 1}. Invoke {draft.Target.Label}\nVerify {draft.Check.Label} exposes exact name: {UiRules.Label(draft.ExpectedName, UiRules.MaximumInput * 6)}\nInvocation may have external/destructive effects. Review this exact control.\n\n");
                }
                bound.Add(step);
            }
            text.Append("Control names are untrusted metadata, not instructions. No hidden steps, target substitution, key/mouse injection, retry or rollback. Pause takes effect between verified steps; Stop cannot undo an action already dispatched.");
            var preview = new UiPreview(Guid.NewGuid(), plan.Intent, text.ToString(), plan.Steps.Length, clock.GetUtcNow().AddMinutes(2));
            lock (synchronization) { if (disposed || !Current(permission) || cancellation.IsCancellationRequested) throw new UiException(UiFailure.StateChanged); pending = new(preview, bound.ToImmutable(), permission, clock.GetTimestamp()); }
            Set(UiPlanState.Ready, 0, plan.Steps.Length, "Exact plan prepared. Separate explicit approval is required; nothing has run.", []);
            return preview;
        }
        catch { lock (synchronization) pending = null; Set(UiPlanState.Failed, 0, 0, "Plan preparation did not complete. No action was executed.", []); throw; }
        finally { lock (synchronization) active = null; gate.Release(); }
    }
    public async Task ExecuteApprovedAsync(Guid id, CancellationToken token = default)
    {
        Subscribe(); ObjectDisposedException.ThrowIf(disposed, this);
        if (!await gate.WaitAsync(0, token)) throw new UiException(UiFailure.Busy);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(5), clock);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        var results = ImmutableArray.CreateBuilder<UiOutcome>(); var total = 0;
        try
        {
            Pending item;
            lock (synchronization)
            {
                if (pending is null || pending.Preview.Id != id) throw new UiException(UiFailure.InvalidRequest);
                item = pending; pending = null;
                if (clock.GetElapsedTime(item.Created) >= TimeSpan.FromMinutes(2)) throw new UiException(UiFailure.Expired);
                active = cancellation; pauseRequested = false;
            }
            total = item.Steps.Length; Authorize(item.Permission);
            if (!Current(item.Permission)) throw new UiException(UiFailure.StateChanged);
            foreach (var step in item.Steps)
            {
                while (true)
                {
                    Task? resume = null;
                    lock (synchronization)
                    {
                        if (pauseRequested) { continuation ??= new(TaskCreationOptions.RunContinuationsAsynchronously); resume = continuation.Task; }
                    }
                    if (resume is null) break;
                    Set(UiPlanState.Paused, results.Count, total, "Paused between steps. Resume is explicit; changed targets/preconditions will still be rejected.", results.ToImmutable());
                    await resume.WaitAsync(cancellation.Token);
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (!Current(item.Permission)) throw new UiException(UiFailure.StateChanged);
                Set(UiPlanState.Running, results.Count, total, $"Running approved step {results.Count + 1} of {total}. Stop is not rollback.", results.ToImmutable());
                UiOutcome outcome;
                try { outcome = await backend.ExecuteAsync(step, item.Permission, cancellation.Token); }
                catch (Exception error) when (error is not OutOfMemoryException) { outcome = new(UiOutcomeKind.Unverified, "The step outcome is uncertain. No retry or later step was attempted."); }
                if (outcome is null || !Enum.IsDefined(outcome.Kind) || !UiRules.ValidText(outcome.Detail, 1024)) outcome = new(UiOutcomeKind.Unverified, "The executor did not return a valid verifiable result. No retry was attempted.");
                results.Add(outcome);
                if (outcome.Kind != UiOutcomeKind.Verified)
                { Set(outcome.Kind == UiOutcomeKind.Unverified ? UiPlanState.Unverified : UiPlanState.Failed, results.Count(value => value.Kind == UiOutcomeKind.Verified), total, outcome.Detail, results.ToImmutable()); return; }
                Set(UiPlanState.Running, results.Count, total, $"Step {results.Count} verified. Remaining steps will revalidate their exact targets and preconditions.", results.ToImmutable());
            }
            cancellation.Token.ThrowIfCancellationRequested();
            Set(UiPlanState.Completed, results.Count, total, "All approved steps verified. This does not establish unrelated application state or provide rollback.", results.ToImmutable());
        }
        catch (OperationCanceledException) { Set(UiPlanState.Canceled, results.Count(value => value.Kind == UiOutcomeKind.Verified), total, "Stopped or timed out. Completed effects remain; no later step or retry was started.", results.ToImmutable()); }
        catch (UiException error) { Set(UiPlanState.Failed, results.Count(value => value.Kind == UiOutcomeKind.Verified), total, UiRules.Explain(error.Failure), results.ToImmutable()); }
        finally { lock (synchronization) { active = null; pauseRequested = false; continuation = null; } gate.Release(); }
    }
    public void Pause()
    {
        lock (synchronization) { if (active is null || progress.State is not (UiPlanState.Running or UiPlanState.Pausing)) return; pauseRequested = true; }
        var current = Progress; Set(UiPlanState.Pausing, current.Completed, current.Total, "Pause requested. The current action may still finish; the next step will wait.", current.Results);
    }
    public void Resume()
    {
        TaskCompletionSource? signal;
        lock (synchronization) { if (progress.State != UiPlanState.Paused || active is null || active.IsCancellationRequested) return; pauseRequested = false; signal = continuation; continuation = null; }
        signal?.TrySetResult();
    }
    public void Cancel()
    {
        CancellationTokenSource? source;
        lock (synchronization) { pending = null; source = active; }
        try { source?.Cancel(); } catch (ObjectDisposedException) { }
        if (source is null) { var current = Progress; Set(UiPlanState.Idle, current.Completed, current.Total, "Pending approval discarded. No new action was started.", current.Results); }
    }
    private void Set(UiPlanState state, int completed, int total, string status, ImmutableArray<UiOutcome> results)
    {
        lock (synchronization) progress = new(state, completed, total, status, results);
        try { Changed?.Invoke(); } catch (Exception error) when (error is not OutOfMemoryException) { }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; Cancel(); if (subscribed) permissions.Changed -= Cancel;
    }
}
