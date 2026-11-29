using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;

namespace JXAssistant.App.ViewModels;

public sealed partial class CommandsViewModel
{
    private readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
    private CommandSuggestion? importedSuggestion;
    private CancellationTokenRegistration suggestionRegistration;
    private CommandKind? runningKind;
    public bool HasImportedSuggestion => importedSuggestion is not null;
    public string ImportedUserRequest => importedSuggestion?.UserRequest ?? "";
    public string SuggestedApplication => importedSuggestion?.Draft is ApplicationCommandDraft applicationDraft ? applicationDraft.Name : "";
    public string SuggestionNotice => "AI-origin draft, not authorization. Compare with your original request and review every exact native target below. Edits still require a fresh preview. This draft expires after five minutes; Stop, new chat requests, configuration changes and permission changes revoke it. Results stay local.";
    public bool IsApprovedApplicationLaunchRunning => busy && runningKind == CommandKind.LaunchApplication;
    private bool SuggestionIsCurrent
    {
        get { var suggestion = importedSuggestion; return suggestion is null || IsCurrent(suggestion); }
    }
    private bool IsCurrent(CommandSuggestion suggestion) => !suggestion.Revoked.IsCancellationRequested
        && suggestion.PermissionVersion == permissions.Snapshot.Version && suggestion.ExpiresUtc > DateTimeOffset.UtcNow;

    public async Task ImportCommandSuggestionAsync(CommandSuggestion suggestion, CancellationToken token)
    {
        if (busy || disposed) return;
        if (taskPlan is not null && !ReferenceEquals(taskPlanStep, suggestion)) { Status = "Discard the current AI plan before reviewing a separate draft."; return; }
        DiscardImportedSuggestion(); Cancel(); ClearOutput();
        if (!IsCurrent(suggestion)) { Status = "The AI draft expired or its permissions changed. Nothing executed."; return; }
        ResetSuggestionInputs();
        switch (suggestion.Draft)
        {
            case ApplicationCommandDraft: actionIndex = 0; break;
            case VolumeCommandDraft volumeDraft: actionIndex = 1; volume = volumeDraft.Percent; break;
            case MuteCommandDraft muteDraft: actionIndex = 2; muted = muteDraft.Muted; break;
            case DirectCommandDraft { Request: ReadClipboardCommand }: actionIndex = 3; break;
            case DirectCommandDraft { Request: WriteClipboardCommand write }: actionIndex = 4; clipboardText = write.Text; break;
            case DirectCommandDraft { Request: ListFolderCommand list }: actionIndex = 5; source = list.Directory; filter = list.NameFilter; break;
            case DirectCommandDraft { Request: CreateFolderCommand create }: actionIndex = 6; source = create.Path; break;
            case DirectCommandDraft { Request: CopyFileCommand copy }: actionIndex = 7; source = copy.Source; destination = copy.Destination; break;
            case DirectCommandDraft { Request: MoveFileCommand move }: actionIndex = 8; source = move.Source; destination = move.Destination; break;
            default: Status = "Unsupported AI draft. Nothing executed."; NotifySuggestionInputs(); return;
        }
        if (!Allowed(RequiredCapability) || (RequiredCapability == CommandCapability.ScopedFiles && permissions.Snapshot.FileRoot is null))
        { ResetSuggestionInputs(); NotifySuggestionInputs(); Status = "The required session permission or file scope is unavailable. Nothing executed."; return; }
        importedSuggestion = suggestion;
        suggestionRegistration = suggestion.Revoked.Register(() =>
        {
            void Revoke()
            {
                if (ReferenceEquals(importedSuggestion, suggestion)) DiscardImportedSuggestion();
            }
            if (uiContext is null) Revoke(); else uiContext.Post(_ => Revoke(), null);
        });
        NotifySuggestionInputs(); NotifySuggestionOrigin();
        await RunAsync(async cancellation =>
        {
            var captured = revision;
            if (suggestion.Draft is ApplicationCommandDraft applicationDraft)
            {
                var found = await inventory.GetApplicationsAsync(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (captured != revision || !ReferenceEquals(importedSuggestion, suggestion) || !IsCurrent(suggestion)) return;
                Applications.Clear(); foreach (var target in found.Take(4096)) Applications.Add(target);
                var exact = Applications.Where(target => target.Name.Equals(applicationDraft.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                application = exact.Length == 1 ? exact[0] : null;
                Changed(nameof(SelectedApplication));
                Status = application is null ? "AI draft imported. Select the intended installed application yourself; no unique exact display-name match was found. Then create a native preview. Nothing executed."
                    : "AI draft imported. A unique installed display-name match is selected; inspect its exact executable in a native preview before approval. Nothing executed.";
            }
            else if (suggestion.Draft is VolumeCommandDraft or MuteCommandDraft)
            {
                var found = await inventory.GetAudioAsync(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (captured != revision || !ReferenceEquals(importedSuggestion, suggestion) || !IsCurrent(suggestion)) return;
                AudioOutputs.Clear(); foreach (var target in found.Take(128)) AudioOutputs.Add(target);
                audio = null; Changed(nameof(SelectedAudio));
                Status = "AI draft imported. Choose the output device yourself, then create a native preview. Nothing executed.";
            }
            else Status = "AI draft imported, not approved. Compare its inputs with your original request, then create a native preview. Nothing executed.";
        }, token, false);
    }

    public void DiscardImportedSuggestion()
    {
        if (importedSuggestion is null) return;
        Cancel(); ClearOutput();
        importedSuggestion = null; suggestionRegistration.Dispose(); suggestionRegistration = default;
        ResetSuggestionInputs(); NotifySuggestionInputs(); NotifySuggestionOrigin();
        Status = busy ? "AI draft revoked. An already dispatched change may exist; wait for cleanup and inspect Windows."
            : "AI draft discarded and its inputs cleared. No new action executed. Enter a manual command or request a fresh draft.";
    }
    public void Stop()
    {
        if (taskPlan is not null) StopTaskPlan();
        if (importedSuggestion is null) Cancel(); else DiscardImportedSuggestion();
        ClearOutput();
    }
    private void ResetSuggestionInputs()
    {
        actionIndex = 0; application = null; audio = null; volume = 25; muted = true;
        source = ""; destination = ""; filter = ""; clipboardText = "";
    }
    private void NotifySuggestionOrigin()
    {
        Changed(nameof(HasImportedSuggestion)); Changed(nameof(ImportedUserRequest)); Changed(nameof(SuggestedApplication)); Changed(nameof(SuggestionNotice));
    }
    private void NotifySuggestionInputs()
    {
        foreach (var name in new[] { nameof(ActionIndex), nameof(SelectedApplication), nameof(SelectedAudio), nameof(VolumePercent), nameof(Muted), nameof(SourcePath), nameof(DestinationPath), nameof(NameFilter), nameof(ClipboardText),
            nameof(IsApplicationAction), nameof(IsAudioAction), nameof(IsVolumeAction), nameof(IsMuteAction), nameof(IsClipboardWrite), nameof(IsFileAction), nameof(IsTransfer), nameof(IsListing), nameof(SourceLabel), nameof(CanPreview), nameof(CanApprove) }) Changed(name);
    }
}
