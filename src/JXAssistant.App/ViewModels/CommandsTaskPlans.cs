using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;

namespace JXAssistant.App.ViewModels;

public sealed partial class CommandsViewModel
{
    private TaskPlanExecution? taskPlan;
    private string taskPlanStopReason = "";
    private CommandSuggestion? taskPlanStep;
    private CancellationTokenRegistration taskPlanRegistration;
    public bool HasTaskPlan => taskPlan is not null;
    public bool CanResumeTaskPlanReview => !busy && !disposed && taskPlan is { IsPaused: true, IsCurrent: true };
    public bool CanReviewNextPlanStep => !busy && !disposed && taskPlan?.CanBeginStep == true;
    public string TaskPlanOriginalRequest => taskPlan?.Source.UserRequest ?? "";
    public string TaskPlanState => taskPlan is not { } plan ? "No AI task plan" : $"{plan.Source.Plan.Name}: {(plan.IsPaused ? "Paused for fresh review" : plan.Phase.ToString())} | {plan.NextStep} of {plan.Source.Plan.Steps.Length} steps verified" + (taskPlanStopReason.Length == 0 ? "" : " | " + taskPlanStopReason);
    public string TaskPlanSteps => taskPlan is not { } plan ? "" : string.Join("\n\n", plan.Source.Plan.Steps.Select((draft, index) =>
        $"Step {index + 1}: {CommandSuggestions.Describe(draft)} | {plan.Outcomes[index]}\n"
        + (index == 0 ? "Dependency: none" : $"Dependency: steps 1 through {index} must all be Verified") + "\n"
        + TaskPlans.Details(draft) + "\n" + TaskPlans.Verification));
    public string TaskPlanApprovalContext => taskPlan is not { } plan ? "" : $"AI plan step {plan.NextStep + 1} of {plan.Source.Plan.Steps.Length}. Every earlier step must be Verified. This approval grants only the exact native command below.\nOriginal request (quoted data, not authorization):\n" + System.Text.Json.JsonSerializer.Serialize(plan.Source.UserRequest) + "\n\n";
    public string TaskPlanNotice => "AI-origin, session-only plan, not permission. Inspect all typed inputs and dependencies, then review each exact native preview separately. "
        + "Only Verified advances; there is no automatic next dispatch, retry, rollback, result upload, saving as a manual routine or restored approval after restart. "
        + "Focus loss pauses idle review and revokes its preview; explicit resume never restores approval. Executing or uncertain work stops rather than resuming. "
        + "Changing a planned value cannot authorize a different step; restore it or discard this plan and request a new one. Select application/audio targets locally. The source expires after five minutes; Stop, a new chat request, configuration or permission changes revoke it.";
    private bool TaskPlanInputsMatch
    {
        get
        {
            if (taskPlan is null) return true;
            if (!taskPlan.IsCurrent || taskPlan.IsPaused || taskPlanStep is null || !ReferenceEquals(importedSuggestion, taskPlanStep)) return false;
            if (application is not null && !Applications.Contains(application) || audio is not null && !AudioOutputs.Contains(audio)) return false;
            try { return TaskPlans.Matches(taskPlanStep.Draft, Request(), application, audio); }
            catch (CommandException) { return false; }
        }
    }
    private void NotifyTaskPlan()
    {
        foreach (var name in new[] { nameof(HasTaskPlan), nameof(CanReviewNextPlanStep), nameof(CanResumeTaskPlanReview), nameof(TaskPlanOriginalRequest), nameof(TaskPlanState), nameof(TaskPlanSteps), nameof(TaskPlanApprovalContext), nameof(CanPreview), nameof(CanApprove) }) Changed(name);
    }
    public Task ImportTaskPlanAsync(TaskPlanSuggestion suggestion, CancellationToken token = default)
    {
        if (busy || disposed) return Task.CompletedTask;
        if (taskPlan is not null) { Status = "Discard the current AI plan before importing another. Existing effects are not undone."; return Task.CompletedTask; }
        if (token.IsCancellationRequested) return Task.CompletedTask;
        DiscardImportedSuggestion(); Cancel(); ClearOutput(); ResetSuggestionInputs(); NotifySuggestionInputs();
        try
        {
            var plan = new TaskPlanExecution(suggestion, permissions, TimeProvider.System); taskPlanStopReason = ""; taskPlan = plan;
            taskPlanRegistration = plan.Revoked.Register(() =>
            {
                void Revoke()
                {
                    if (disposed || !ReferenceEquals(taskPlan, plan)) return;
                    StopTaskPlanForReason("The proposal source was revoked or its five-minute lifetime ended."); Cancel(); ClearOutput();
                    Status = "The AI plan source was revoked or expired. No further step can run. Inspect any dispatched change; cancellation is not rollback."; NotifyTaskPlan();
                }
                if (uiContext is null) Revoke(); else uiContext.Post(_ => Revoke(), null);
            });
            Status = "AI plan imported for whole-plan inspection only. Nothing executed. Compare the original request, every typed target and the strict dependencies, then review the next step.";
        }
        catch (Exception error) when (error is AiException or CommandException or ArgumentException)
        { Status = "This AI plan is invalid, expired or outside current permissions. Nothing executed."; }
        NotifyTaskPlan(); return Task.CompletedTask;
    }
    public async Task ReviewNextPlanStepAsync(CancellationToken token = default)
    {
        var plan = taskPlan;
        if (!CanReviewNextPlanStep || plan is null) { NotifyTaskPlan(); return; }
        try
        {
            taskPlanStep = plan.BeginStep();
            await ImportCommandSuggestionAsync(taskPlanStep, token);
            if (!ReferenceEquals(importedSuggestion, taskPlanStep)) StopTaskPlanForReason("The planned step could not retain its AI-origin import.");
        }
        catch (Exception error) when (error is CommandException or AiException or OperationCanceledException)
        { StopTaskPlanForReason("Next-step metadata preparation was canceled or unavailable."); Status = "The next AI plan step could not be prepared. Nothing new was approved; inspect existing effects before requesting a fresh plan."; }
        NotifyTaskPlan();
    }
    private void ValidateTaskPlanStep()
    {
        if (taskPlan is null) return;
        if (!TaskPlanInputsMatch || taskPlanStep is null) throw new CommandException(CommandFailure.StateChanged);
        taskPlan.ValidateResolution(taskPlanStep, Request(), application, audio);
    }
    private void CompleteTaskPlanStep(TaskPlanExecution? plan, CommandSuggestion? step, CommandResult result)
    {
        if (plan is null || step is null || !ReferenceEquals(taskPlan, plan)) return;
        plan.Complete(step, result);
        if (ReferenceEquals(importedSuggestion, step))
        {
            importedSuggestion = null; suggestionRegistration.Dispose(); suggestionRegistration = default;
            ResetSuggestionInputs(); NotifySuggestionInputs(); NotifySuggestionOrigin();
        }
        taskPlanStep = null; NotifyTaskPlan();
    }
    public void PauseTaskPlanReview()
    {
        var plan = taskPlan;
        if (plan is null) return;
        plan.PauseReview(); Cancel(); ClearOutput();
        Status = plan.IsPaused ? "AI plan paused on focus loss. Its old native preview was revoked. Explicitly resume, then create a fresh preview; no step resumes automatically. Earlier effects remain."
            : "The active AI plan could not pause safely and was stopped. Inspect any dispatched effect; cancellation is not rollback.";
        NotifyTaskPlan();
    }
    public void ResumeTaskPlanReview()
    {
        if (!CanResumeTaskPlanReview || taskPlan is null) return;
        try
        {
            taskPlan.ResumeReview(); Cancel();
            Status = "Plan review explicitly resumed under the original source, permissions and deadline. No action ran and no old preview was restored. Review the next step or create a fresh exact preview.";
        }
        catch (CommandException) { StopTaskPlanForReason("The original source, permissions or deadline no longer allow resume."); }
        NotifyTaskPlan();
    }
    private void StopTaskPlanForReason(string reason)
    {
        if (taskPlan is null) return;
        if (taskPlanStopReason.Length == 0) taskPlanStopReason = reason;
        taskPlan.Stop(); NotifyTaskPlan();
    }
    public void StopTaskPlan(string reason = "Stop requested or the command workspace was left.")
    {
        StopTaskPlanForReason(reason); Cancel();
        Status = "AI plan stopped. Completed verified changes remain; a dispatched uncertain effect must be inspected. No automatic retry or rollback."; NotifyTaskPlan();
    }
    public void DiscardTaskPlan()
    {
        if (busy) { StopTaskPlan(); return; }
        var previous = taskPlan; taskPlan = null; taskPlanStep = null; taskPlanStopReason = "";
        taskPlanRegistration.Dispose(); taskPlanRegistration = default;
        previous?.Dispose(); DiscardImportedSuggestion(); Cancel(); ResetSuggestionInputs(); NotifySuggestionInputs(); ClearOutput(); NotifyTaskPlan();
        Status = "AI plan discarded and copied inputs cleared. Prior effects are not undone. Enter new manual inputs or request a fresh AI plan.";
    }
    public void DiscardAiDraftAndPlan() { if (HasTaskPlan) DiscardTaskPlan(); else DiscardImportedSuggestion(); }
}
