using System.Collections.ObjectModel;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;

namespace JXAssistant.App.ViewModels;

public sealed partial class ConversationViewModel
{
    private bool offerCommandSuggestions;
    private bool suggestionsExpanded;
    private bool draftOrderedTaskPlan;
    private TaskPlanSuggestion? proposedTaskPlan;
    public bool DraftOrderedTaskPlan { get => draftOrderedTaskPlan; set { if (Set(ref draftOrderedTaskPlan, value)) RevokeCommandSuggestions(true); } }
    public bool HasTaskPlanSuggestion => proposedTaskPlan is not null;
    public string TaskPlanSuggestionSummary => proposedTaskPlan is { } plan ? $"{plan.Plan.Name}: {plan.Plan.Steps.Length} strictly ordered step(s). Review the original request, typed inputs and dependencies in Windows commands. Nothing executed." : "";
    private long suggestionEpoch;
    private CancellationTokenSource? suggestionLifetime;
    public ObservableCollection<CommandSuggestion> Suggestions { get; } = [];
    public bool HasSuggestions => Suggestions.Count > 0;
    public bool CanStop => IsSending || (IsBusy && requestCancellation is not null) || suggestionLifetime is not null;
    public bool SuggestionsExpanded { get => suggestionsExpanded; set => Set(ref suggestionsExpanded, value); }
    public bool OfferCommandSuggestions
    {
        get => offerCommandSuggestions;
        set { if (Set(ref offerCommandSuggestions, value)) RevokeCommandSuggestions(true); }
    }
    private CommandCapability AvailableProposalCapabilities
    {
        get
        {
            var snapshot = commandPermissions.Snapshot;
            return snapshot.FileRoot is null ? snapshot.Allowed & ~CommandCapability.ScopedFiles : snapshot.Allowed;
        }
    }
    public string SuggestionPermissions => AvailableProposalCapabilities == CommandCapability.None
        ? "No eligible Windows capabilities. Enable only the capabilities you need in Windows commands; file actions also require a selected folder."
        : "Eligible session capabilities: " + AvailableProposalCapabilities + ". No local inventory, folder path, clipboard contents or action results are uploaded.";

    private void CommandPermissionsChanged()
    {
        RevokeCommandSuggestions(OfferCommandSuggestions);
        Changed(nameof(SuggestionPermissions));
    }
    private void RevokeCommandSuggestions(bool cancelRequest = false)
    {
        suggestionEpoch++;
        suggestionLifetime?.Cancel(); suggestionLifetime?.Dispose(); suggestionLifetime = null;
        Suggestions.Clear(); proposedTaskPlan = null; Changed(nameof(HasTaskPlanSuggestion)); Changed(nameof(TaskPlanSuggestionSummary)); Changed(nameof(HasSuggestions)); Changed(nameof(CanStop));
        if (cancelRequest) requestCancellation?.Cancel();
    }
    private void PublishCommandSuggestions(IReadOnlyList<CommandDraft> drafts, string prompt, long version)
    {
        suggestionLifetime = new();
        suggestionLifetime.CancelAfter(TimeSpan.FromMinutes(5));
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        foreach (var draft in drafts)
            Suggestions.Add(new(Guid.NewGuid(), CommandSuggestions.Describe(draft), draft, prompt, version, expires, suggestionLifetime.Token));
        Changed(nameof(HasSuggestions)); Changed(nameof(CanStop)); SuggestionsExpanded = true;
    }
    private void PublishTaskPlan(TaskPlanProposal plan, string prompt, long version)
    {
        suggestionLifetime = new(); suggestionLifetime.CancelAfter(TimeSpan.FromMinutes(5));
        proposedTaskPlan = new(Guid.NewGuid(), plan, prompt, version, DateTimeOffset.UtcNow.AddMinutes(5), suggestionLifetime.Token);
        Changed(nameof(HasTaskPlanSuggestion)); Changed(nameof(TaskPlanSuggestionSummary)); Changed(nameof(CanStop)); SuggestionsExpanded = true;
    }
    public TaskPlanSuggestion? TakeTaskPlanSuggestion()
    {
        var plan = proposedTaskPlan;
        if (plan is null || disposed || busy) return null;
        proposedTaskPlan = null; Changed(nameof(HasTaskPlanSuggestion)); Changed(nameof(TaskPlanSuggestionSummary));
        if (!OfferCommandSuggestions || !DraftOrderedTaskPlan || plan.Revoked.IsCancellationRequested
            || plan.PermissionVersion != commandPermissions.Snapshot.Version || plan.ExpiresUtc <= DateTimeOffset.UtcNow)
        { Status = "The AI plan expired or its permissions changed. Request a fresh plan; nothing executed."; return null; }
        return plan;
    }
    public CommandSuggestion? TakeCommandSuggestion(Guid id)
    {
        var suggestion = Suggestions.FirstOrDefault(item => item.Id == id);
        if (suggestion is null || disposed || busy) return null;
        Suggestions.Remove(suggestion); Changed(nameof(HasSuggestions));
        if (!OfferCommandSuggestions || suggestion.Revoked.IsCancellationRequested
            || suggestion.PermissionVersion != commandPermissions.Snapshot.Version || suggestion.ExpiresUtc <= DateTimeOffset.UtcNow)
        { Status = "This AI draft expired or its permission changed. Send a fresh request; nothing executed."; return null; }
        return suggestion;
    }
}
