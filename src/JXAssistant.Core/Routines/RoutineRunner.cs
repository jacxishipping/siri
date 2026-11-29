using System.Collections.Immutable;
using JXAssistant.Core.Commands;

namespace JXAssistant.Core.Routines;

public sealed class RoutineRunner : IDisposable
{
    private readonly CommandBroker broker;
    private readonly CommandPermissions permissions;
    private readonly IRoutineStore store;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object synchronization = new();
    private RoutineRun? run;
    private ImmutableArray<RoutineAction> actions = [];
    private RoutineApproval? approval;
    private RoutineHistoryTicket? ticket;
    private CancellationTokenSource? cancellation;
    private long preparedAt;
    private bool stopRequested, disposed;
    public event Action? Changed;
    public RoutineRun? Current { get { lock (synchronization) return run; } }
    public RoutineApproval? Approval { get { lock (synchronization) return approval; } }
    public bool StopRequested { get { lock (synchronization) return stopRequested; } }
    public CommandResult? LastResult { get; private set; }
    public string HistoryWarning { get; private set; } = "";

    public RoutineRunner(CommandBroker broker, CommandPermissions permissions, IRoutineStore store, TimeProvider clock)
    {
        this.broker = broker; this.permissions = permissions; this.store = store; this.clock = clock;
        permissions.Changed += RequestStop;
    }
    public async Task StartAsync(RoutineDefinition definition, CancellationToken token = default)
    {
        await EnterAsync(token);
        try
        {
            if (Current?.IsActive == true) throw new RoutineException("Finish or cancel the current routine first.");
            if (!store.IsReady) throw new RoutineException("Routine storage has not initialized. No action was started.");
            RoutineRules.Validate(definition);
            cancellation?.Dispose(); cancellation = new();
            actions = definition.Actions; ticket = store.BeginHistory(); LastResult = null; HistoryWarning = "";
            var now = clock.GetUtcNow().ToUniversalTime();
            lock (synchronization)
            {
                stopRequested = false;
                run = new(Guid.NewGuid(), 1, definition.Name, now, now, null, RoutinePhase.Reviewing, 0,
                    actions.Select(action => new RoutineStepResult(action.Kind, RoutineStepPhase.Pending)).ToImmutableArray());
            }
            try { await RecordAsync(token); }
            catch { SetTerminal(RoutinePhase.Stopped); throw; }
            Notify();
        }
        finally { gate.Release(); }
    }
    public async Task<RoutineApproval?> PrepareNextAsync(CancellationToken token = default)
    {
        await EnterAsync(token);
        try
        {
            RequireActive(); DiscardApproval(); LastResult = null;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation!.Token);
            try
            {
                var current = Current!;
                var preview = await broker.PrepareAsync(actions[current.NextStep].ToCommand(), linked.Token);
                lock (synchronization)
                {
                    if (stopRequested || linked.IsCancellationRequested) { broker.Discard(preview.Id); throw new OperationCanceledException(linked.Token); }
                    approval = new(current.Id, current.NextStep, preview); preparedAt = clock.GetTimestamp();
                }
                UpdateStep(RoutineStepPhase.Reviewing, RoutinePhase.Reviewing);
                await RecordAsync(linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                Notify(); return Approval;
            }
            catch (OperationCanceledException) { await FinishAsync(RoutinePhase.Canceled); return null; }
            catch { await FinishAsync(RoutinePhase.Stopped); throw; }
        }
        finally { gate.Release(); }
    }
    public async Task<CommandResult> ApproveAsync(RoutineApproval expected, CancellationToken token = default)
    {
        await EnterAsync(token);
        try
        {
            RequireActive();
            lock (synchronization)
            {
                if (!ReferenceEquals(approval, expected) || run!.Id != expected.RunId || run.NextStep != expected.Step)
                    throw new RoutineException("This is not the current, exact routine approval. Create a fresh preview.");
                approval = null;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation!.Token);
            try
            {
                if (clock.GetElapsedTime(preparedAt) >= TimeSpan.FromMinutes(2)) throw new CommandException(CommandFailure.ExpiredApproval);
                linked.Token.ThrowIfCancellationRequested();
                UpdateStep(RoutineStepPhase.Dispatching, RoutinePhase.Executing);
                await RecordAsync(linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                LastResult = await broker.ExecuteApprovedAsync(expected.Command.Id, linked.Token);
                var phase = LastResult.Status switch
                {
                    CommandStatus.Verified => RoutineStepPhase.Verified,
                    CommandStatus.Unverified => RoutineStepPhase.Unverified,
                    CommandStatus.Rejected => RoutineStepPhase.Rejected,
                    CommandStatus.CanceledBeforeDispatch => RoutineStepPhase.CanceledBeforeDispatch,
                    _ => RoutineStepPhase.InterruptedAfterDispatch
                };
                UpdateStep(phase, RoutinePhase.Reviewing);
                if (phase == RoutineStepPhase.Verified)
                {
                    var current = Current!;
                    var next = current.NextStep + 1;
                    var updated = Now();
                    Set(current with { Revision = current.Revision + 1, NextStep = next, UpdatedUtc = updated,
                        Phase = next == actions.Length ? RoutinePhase.Completed : RoutinePhase.Reviewing,
                        EndedUtc = next == actions.Length ? updated : null });
                    if (next < actions.Length && linked.IsCancellationRequested) SetTerminal(RoutinePhase.Canceled);
                }
                else SetTerminal(phase is RoutineStepPhase.CanceledBeforeDispatch or RoutineStepPhase.InterruptedAfterDispatch ? RoutinePhase.Canceled : RoutinePhase.Stopped);
                await RecordFinalAsync();
                Notify(); return LastResult;
            }
            catch (OperationCanceledException)
            {
                LastResult = new(CommandStatus.CanceledBeforeDispatch, "Routine canceled before this command was sent to the broker. Earlier verified changes remain; cancellation is not rollback.");
                UpdateStep(RoutineStepPhase.CanceledBeforeDispatch, RoutinePhase.Reviewing);
                await FinishAsync(RoutinePhase.Canceled); return LastResult;
            }
            catch (CommandException error)
            {
                LastResult = new(CommandStatus.Rejected, CommandRules.Explain(error.Failure));
                UpdateStep(RoutineStepPhase.Rejected, RoutinePhase.Reviewing);
                await FinishAsync(RoutinePhase.Stopped); return LastResult;
            }
            catch
            {
                await FinishAsync(RoutinePhase.Stopped); throw;
            }
            finally { broker.Discard(expected.Command.Id); }
        }
        finally { gate.Release(); }
    }
    public void RequestStop()
    {
        CancellationTokenSource? source;
        lock (synchronization) { stopRequested = true; source = cancellation; }
        DiscardApproval();
        try { source?.Cancel(); } catch (ObjectDisposedException) { }
        Notify();
    }
    public async Task CancelAsync(CancellationToken token = default)
    {
        RequestStop();
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Current?.IsActive == true) await FinishAsync(RoutinePhase.Canceled);
        }
        finally { gate.Release(); }
    }
    private async Task EnterAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!await gate.WaitAsync(0, token)) throw new RoutineException("A routine operation is still in progress. Wait for its result before continuing.");
        if (disposed) { gate.Release(); throw new ObjectDisposedException(nameof(RoutineRunner)); }
    }
    private void RequireActive()
    {
        if (Current?.IsActive != true) throw new RoutineException("Start a routine before reviewing an action.");
        if (StopRequested) throw new RoutineException("This run was stopped. Cancel it before starting a new run; earlier changes are not undone.");
    }
    private DateTimeOffset Now()
    {
        var value = clock.GetUtcNow().ToUniversalTime();
        var previous = Current?.UpdatedUtc;
        return previous is { } floor && value < floor ? floor : value;
    }
    private void UpdateStep(RoutineStepPhase phase, RoutinePhase runPhase)
    {
        var current = Current!;
        Set(current with { Revision = current.Revision + 1, UpdatedUtc = Now(), Phase = runPhase,
            Steps = current.Steps.SetItem(current.NextStep, current.Steps[current.NextStep] with { Phase = phase }) });
    }
    private void SetTerminal(RoutinePhase phase)
    {
        DiscardApproval(); var current = Current;
        if (current?.IsActive != true) return;
        var steps = current.Steps;
        if (current.NextStep < steps.Length && steps[current.NextStep].Phase is RoutineStepPhase.Pending or RoutineStepPhase.Reviewing)
            steps = steps.SetItem(current.NextStep, steps[current.NextStep] with { Phase = RoutineStepPhase.CanceledBeforeDispatch });
        else if (current.NextStep < steps.Length && steps[current.NextStep].Phase == RoutineStepPhase.Dispatching)
            steps = steps.SetItem(current.NextStep, steps[current.NextStep] with { Phase = RoutineStepPhase.InterruptedAfterDispatch });
        var updated = Now();
        Set(current with { Revision = current.Revision + 1, UpdatedUtc = updated, EndedUtc = updated, Phase = phase, Steps = steps });
    }
    private async Task FinishAsync(RoutinePhase phase) { SetTerminal(phase); await RecordFinalAsync(); Notify(); }
    private async Task RecordAsync(CancellationToken token)
    {
        if (ticket is not null && !await store.RecordAsync(ticket, Current!, token))
            throw new RoutineException("Execution history consent changed. No further step will be dispatched; start a new run after reviewing privacy settings.");
    }
    private async Task RecordFinalAsync()
    {
        try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6)); await RecordAsync(timeout.Token); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { HistoryWarning = "The latest result could not be recorded. Saved history may show an interrupted attempt. Check Windows before retrying; completed changes were not rolled back."; }
    }
    private void Set(RoutineRun value) { lock (synchronization) run = value; }
    private void DiscardApproval()
    {
        RoutineApproval? previous;
        lock (synchronization) { previous = approval; approval = null; }
        if (previous is not null) broker.Discard(previous.Command.Id);
    }
    private void Notify() { try { Changed?.Invoke(); } catch (Exception error) when (error is not OutOfMemoryException) { } }
    public void ClearResult() { LastResult = null; Notify(); }
    public void Dispose()
    {
        if (disposed) return;
        RequestStop(); disposed = true; permissions.Changed -= RequestStop; cancellation?.Dispose(); Changed = null;
    }
}
