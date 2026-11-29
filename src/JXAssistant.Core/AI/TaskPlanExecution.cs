using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;

namespace JXAssistant.Core.AI;

public sealed class TaskPlanExecution : IDisposable
{
    private readonly CommandPermissions permissions;
    private readonly TimeProvider clock;
    private readonly long started;
    private readonly TimeSpan lifetime;
    private readonly CancellationTokenSource cancellation;
    private CommandSuggestion? current;
    private Guid? preview;
    private bool disposed;
    public TaskPlanSuggestion Source { get; }
    public RoutinePhase Phase { get; private set; } = RoutinePhase.Reviewing;
    public int NextStep { get; private set; }
    public bool IsPaused { get; private set; }
    public IReadOnlyList<RoutineStepPhase> Outcomes => Array.AsReadOnly(outcomes.ToArray());
    private readonly RoutineStepPhase[] outcomes;
    public CancellationToken Revoked => cancellation.Token;
    public bool IsCurrent => !disposed && Phase is RoutinePhase.Reviewing or RoutinePhase.Executing
        && !cancellation.IsCancellationRequested && !Source.Revoked.IsCancellationRequested
        && permissions.Snapshot.Version == Source.PermissionVersion
        && clock.GetElapsedTime(started) is var elapsed && elapsed >= TimeSpan.Zero && elapsed < lifetime;
    public bool CanBeginStep => IsCurrent && !IsPaused && current is null && NextStep < Source.Plan.Steps.Length;
    public TaskPlanExecution(TaskPlanSuggestion source, CommandPermissions permissions, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(source);
        this.permissions = permissions; this.clock = clock; Source = source;
        if (source.Id == Guid.Empty || source.Plan is null || source.Plan.Steps.IsDefaultOrEmpty || source.Plan.Steps.Length > TaskPlans.MaximumSteps
            || string.IsNullOrWhiteSpace(source.Plan.Name) || source.Plan.Name.Length > 120 || string.IsNullOrWhiteSpace(source.UserRequest) || source.UserRequest.Length > 16000)
            throw new AiException(AiFailure.ToolBlocked);
        foreach (var draft in source.Plan.Steps)
        {
            if (draft is null || (TaskPlans.Required(draft) & permissions.Snapshot.Allowed) != TaskPlans.Required(draft)) throw new AiException(AiFailure.ToolBlocked);
            if (draft is DirectCommandDraft direct) CommandRules.Validate(direct.Request);
        }
        var remaining = source.ExpiresUtc - clock.GetUtcNow();
        lifetime = remaining < TimeSpan.FromMinutes(5) ? remaining : TimeSpan.FromMinutes(5);
        if (lifetime <= TimeSpan.Zero || source.Revoked.IsCancellationRequested || source.PermissionVersion != permissions.Snapshot.Version)
            throw new CommandException(CommandFailure.ExpiredApproval);
        started = clock.GetTimestamp(); cancellation = CancellationTokenSource.CreateLinkedTokenSource(source.Revoked);
        cancellation.CancelAfter(lifetime); outcomes = new RoutineStepPhase[source.Plan.Steps.Length];
    }
    private void RequireCurrent()
    {
        if (!IsCurrent) { Stop(); throw new CommandException(CommandFailure.ExpiredApproval); }
        if (IsPaused) throw new CommandException(CommandFailure.StateChanged);
    }
    public CommandSuggestion BeginStep()
    {
        RequireCurrent();
        if (!CanBeginStep) throw new CommandException(CommandFailure.Busy);
        var draft = Source.Plan.Steps[NextStep];
        current = new(Guid.NewGuid(), CommandSuggestions.Describe(draft), draft, Source.UserRequest, Source.PermissionVersion, Source.ExpiresUtc, Revoked);
        outcomes[NextStep] = RoutineStepPhase.Reviewing; return current;
    }
    public void ValidateResolution(CommandSuggestion expected, CommandRequest request, ApplicationChoice? application, AudioChoice? output)
    {
        RequireCurrent();
        if (!ReferenceEquals(current, expected) || !TaskPlans.Matches(current.Draft, request, application, output))
            throw new CommandException(CommandFailure.StateChanged);
    }
    public void BindPreview(CommandSuggestion expected, Guid id)
    {
        RequireCurrent(); if (!ReferenceEquals(current, expected) || id == Guid.Empty) throw new CommandException(CommandFailure.StateChanged);
        preview = id;
    }
    public void BeginDispatch(CommandSuggestion expected, Guid id)
    {
        RequireCurrent();
        if (!ReferenceEquals(current, expected) || preview != id || Phase != RoutinePhase.Reviewing) throw new CommandException(CommandFailure.ExpiredApproval);
        preview = null; Phase = RoutinePhase.Executing; outcomes[NextStep] = RoutineStepPhase.Dispatching;
    }
    public void Complete(CommandSuggestion expected, CommandResult result)
    {
        if (!ReferenceEquals(current, expected) || NextStep >= outcomes.Length || outcomes[NextStep] is not (RoutineStepPhase.Dispatching or RoutineStepPhase.InterruptedAfterDispatch))
            throw new CommandException(CommandFailure.StateChanged);
        var canContinue = IsCurrent;
        outcomes[NextStep] = result.Status switch
        {
            CommandStatus.Verified => RoutineStepPhase.Verified,
            CommandStatus.Unverified => RoutineStepPhase.Unverified,
            CommandStatus.Rejected => RoutineStepPhase.Rejected,
            CommandStatus.CanceledBeforeDispatch => RoutineStepPhase.CanceledBeforeDispatch,
            _ => RoutineStepPhase.InterruptedAfterDispatch
        };
        current = null; preview = null;
        if (result.Status == CommandStatus.Verified)
        {
            NextStep++;
            Phase = NextStep == outcomes.Length ? RoutinePhase.Completed : canContinue ? RoutinePhase.Reviewing : RoutinePhase.Canceled;
        }
        else Phase = result.Status is CommandStatus.CanceledBeforeDispatch or CommandStatus.InterruptedAfterDispatch ? RoutinePhase.Canceled : RoutinePhase.Stopped;
        if (!canContinue && NextStep < outcomes.Length && outcomes[NextStep] == RoutineStepPhase.Pending) outcomes[NextStep] = RoutineStepPhase.CanceledBeforeDispatch;
    }
    public void PauseReview()
    {
        if (!IsCurrent || Phase != RoutinePhase.Reviewing) { Stop(); return; }
        preview = null; IsPaused = true;
    }
    public void ResumeReview()
    {
        if (!IsCurrent || Phase != RoutinePhase.Reviewing) { Stop(); throw new CommandException(CommandFailure.ExpiredApproval); }
        preview = null; IsPaused = false;
    }
    public void Stop()
    {
        if (disposed) return;
        preview = null; IsPaused = false;
        if (Phase is RoutinePhase.Reviewing or RoutinePhase.Executing)
        {
            if (NextStep < outcomes.Length) outcomes[NextStep] = outcomes[NextStep] == RoutineStepPhase.Dispatching
                ? RoutineStepPhase.InterruptedAfterDispatch : RoutineStepPhase.CanceledBeforeDispatch;
            Phase = RoutinePhase.Canceled;
        }
        try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
    }
    public void Dispose() { if (disposed) return; Stop(); disposed = true; cancellation.Dispose(); }
}
