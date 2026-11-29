using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;

namespace JXAssistant.App.ViewModels;

public sealed class RoutineViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IRoutineStore store;
    private readonly RoutineRunner runner;
    private readonly TimeProvider clock;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool busy, disposed;
    private string name = "", status = "Compose a named routine. Nothing runs until you review and approve each exact action.", privacyWarning = "", retention = "30";
    private RoutineDefinition? loaded;
    private RoutineAction? selectedAction;
    private RoutineRun? selectedHistory;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RoutineAction> Actions { get; } = [];
    public ObservableCollection<RoutineDefinition> Definitions { get; } = [];
    public ObservableCollection<RoutineRun> History { get; } = [];
    public Task WhenIdle => busy ? idle.Task : Task.CompletedTask;
    public bool IsIdle => !busy && !disposed;
    public bool CanEdit => IsIdle && runner.Current?.IsActive != true;
    public bool HasRun => runner.Current is not null;
    public bool HasOutput => runner.LastResult is not null;
    public bool HasPrivacyWarning => PrivacyWarning.Length > 0;
    public bool HasHistoryWarning => runner.HistoryWarning.Length > 0;
    public bool CanManageAction => CanEdit && SelectedAction is not null;
    public bool CanDeleteSaved => CanEdit && loaded is not null && Options.SaveDefinitions;
    public bool CanStart => CanEdit && Actions.Count > 0 && !string.IsNullOrWhiteSpace(Name);
    public bool CanSave => CanStart && store.IsReady && store.Options.SaveDefinitions;
    public bool CanPrepare => IsIdle && runner.Current?.IsActive == true && !runner.StopRequested;
    public bool CanApprove => CanPrepare && runner.Approval is not null;
    public bool CanStop => runner.Current?.IsActive == true;
    public bool IsApplicationLaunchRunning => busy && runner.Current?.Phase == RoutinePhase.Executing
        && runner.Current.Steps[runner.Current.NextStep].Kind == CommandKind.LaunchApplication;
    public string Name { get => name; set { if (CanEdit && Set(ref name, value)) Notify(); } }
    public RoutineAction? SelectedAction { get => selectedAction; set { if (Set(ref selectedAction, value)) { Changed(nameof(ActionDetails)); Changed(nameof(CanManageAction)); } } }
    public string ActionDetails => selectedAction is null ? "Select an action to inspect its stored draft. Final native targets and live state are reviewed at execution."
        : selectedAction.Label + (selectedAction.Kind == CommandKind.WriteClipboard ? "\n\nExact replacement text:\n" + selectedAction.Text : "");
    public string Status { get => status; private set => Set(ref status, value); }
    public string PrivacyWarning { get => privacyWarning; private set { if (Set(ref privacyWarning, value)) Changed(nameof(HasPrivacyWarning)); } }
    public string RetentionText { get => retention; set => Set(ref retention, value); }
    public RoutineOptions Options => store.Options;
    public string DefinitionsAction => store.Options.SaveDefinitions ? "Turn off and delete saved routines…" : "Enable saved routines…";
    public string HistoryAction => store.Options.SaveHistory ? "Turn off and delete execution history…" : "Enable execution history…";
    public string ConsentState => $"Saved routines: {(Options.SaveDefinitions ? "on" : "off")}. Execution history: {(Options.SaveHistory ? "on" : "off")}. History retention: {Options.RetentionDays} days.";
    public RoutineApproval? Approval => runner.Approval;
    public string RunState => runner.Current is not { } current ? "No active run" : $"{current.Name}: {(runner.StopRequested && current.IsActive ? "stop requested" : current.Phase)} | {current.NextStep} of {current.Steps.Length} actions verified";
    public string RunSteps => runner.Current?.Description ?? "Start a routine, then create a live preview for its first action. Steps are never skipped or silently retried.";
    public string Preview => runner.Approval is { } current ? $"Action {current.Step + 1}: {current.Command.Title}\n{current.Command.Description}" : "No current approval. Create a fresh preview for the next action.";
    public string Output => runner.LastResult is not { } result ? "" : result.Summary + (result.Text.Length > 0 ? "\n\n" + result.Text : "")
        + (result.Files is not null ? "\n\n" + string.Join("\n", result.Files.Select(file => $"{file.Name} | {file.Bytes} bytes | {file.ModifiedUtc:O}")) : "");
    public string HistoryWarning => runner.HistoryWarning;
    public RoutineRun? SelectedHistory { get => selectedHistory; set { if (Set(ref selectedHistory, value)) Changed(nameof(HistoryDetails)); } }
    public string HistoryDetails => selectedHistory is null ? "History stores action kinds and outcomes, not clipboard contents, file listings, native previews or raw errors." : selectedHistory.Label + "\n" + selectedHistory.Description;
    public RoutineViewModel(IRoutineStore store, RoutineRunner runner, TimeProvider clock)
    { this.store = store; this.runner = runner; this.clock = clock; runner.Changed += Notify; }
    public Task InitializeAsync(CancellationToken token = default) => RunAsync(async () => { await store.InitializeAsync(token); retention = store.Options.RetentionDays.ToString(); await RefreshAsync(token); Status = "Routines ready. Saving and execution never grant Windows permissions; enable session capabilities in Windows commands."; }, token);
    public bool AddAction(CommandRequest request)
    {
        if (!CanEdit) { Status = "Cancel or finish the active run before changing its definition."; return false; }
        try
        {
            if (Actions.Count >= RoutineRules.MaximumSteps) throw new RoutineException("A routine supports at most 16 actions.");
            var action = RoutineAction.FromCommand(request); Actions.Add(action); SelectedAction = action;
            Status = $"Action {Actions.Count} added to the session draft. No command ran and nothing was saved automatically."; Notify(); return true;
        }
        catch (Exception error) when (error is RoutineException or CommandException or ArgumentException) { Status = "That action could not be added. Check its typed inputs and the 16-action limit."; return false; }
    }
    public void NewDraft()
    {
        if (!CanEdit) return; loaded = null; name = ""; Actions.Clear(); SelectedAction = null; runner.ClearResult(); Status = "New session draft. Give it a name, then compose actions in Windows commands."; Notify();
    }
    public void SelectDefinition(RoutineDefinition definition)
    {
        if (!CanEdit || !Definitions.Contains(definition)) return;
        loaded = definition; name = definition.Name; Actions.Clear(); foreach (var action in definition.Actions) Actions.Add(action); SelectedAction = null;
        Status = "Loaded a saved definition as a draft. It does not restore permissions or approval; every run needs fresh live previews."; Notify();
    }
    public void RemoveAction() { if (!CanEdit || SelectedAction is null) return; Actions.Remove(SelectedAction); SelectedAction = null; Notify(); }
    public void MoveAction(int direction)
    {
        if (!CanEdit || SelectedAction is null || direction is not (-1 or 1)) return;
        var index = Actions.IndexOf(SelectedAction); if (index < 0 || index + direction < 0 || index + direction >= Actions.Count) return;
        Actions.Move(index, index + direction); Notify();
    }
    private RoutineDefinition Draft()
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var item = new RoutineDefinition(loaded?.Id ?? Guid.NewGuid(), loaded?.Revision ?? 0, Name, Actions.ToImmutableArray(), loaded?.CreatedUtc ?? now, now < loaded?.CreatedUtc ? loaded.CreatedUtc : now);
        RoutineRules.Validate(item); return item;
    }
    public Task SaveAsync(CancellationToken token = default)
    {
        if (!CanSave) return Task.CompletedTask;
        return RunAsync(async () => { loaded = await store.SaveAsync(Draft(), token); await RefreshAsync(token); Status = "Routine saved locally for this Windows user. No action ran."; }, token);
    }
    public Task DeleteAsync(CancellationToken token = default)
    {
        if (!CanEdit || loaded is null) return Task.CompletedTask;
        var item = loaded;
        return RunAsync(async () => { await store.DeleteAsync(item.Id, item.Revision, token); loaded = null; await RefreshAsync(token); Status = "Saved routine logically deleted. The session draft remains until New draft or exit."; }, token);
    }
    public Task StartAsync(CancellationToken token = default)
    {
        if (!CanStart) return Task.CompletedTask;
        return RunAsync(async () => { await runner.StartAsync(Draft(), token); Status = "Run started; no Windows action has executed. Preview the next action, then approve it separately."; }, token);
    }
    public Task PrepareAsync(CancellationToken token = default)
    {
        if (!CanPrepare) return Task.CompletedTask;
        return RunAsync(async () => { await runner.PrepareNextAsync(token); Status = "Live preview ready. Review its exact targets and changes. Approval expires after two minutes and is consumed once."; }, token);
    }
    public Task ApproveAsync(RoutineApproval expected, CancellationToken token = default)
    {
        if (!CanApprove || !ReferenceEquals(expected, runner.Approval)) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await runner.ApproveAsync(expected, token);
            Status = result.Status == CommandStatus.Verified ? runner.Current?.Phase == RoutinePhase.Completed ? "Every action was independently verified. Routine complete." : "Action verified. Create a fresh preview for the next action; it has not executed yet."
                : "Routine stopped on a nonverified result. Inspect the result and Windows state before starting a new run. Stop is not rollback.";
            await RefreshAsync(token);
        }, token);
    }
    public async Task StopAsync()
    {
        runner.RequestStop(); Status = "Stop requested. A dispatched action may already have changed Windows; cancellation is not rollback.";
        if (busy) await WhenIdle;
        if (!disposed && runner.Current?.IsActive == true) await RunAsync(async () => { await runner.CancelAsync(); await RefreshAsync(CancellationToken.None); }, CancellationToken.None);
        Notify();
    }
    public void ClearOutput() => runner.ClearResult();
    public Task RefreshHistoryAsync(CancellationToken token = default) => RunAsync(() => RefreshAsync(token), token);
    public Task ClearHistoryAsync(CancellationToken token = default) => RunAsync(async () => { await runner.CancelAsync(); await store.ClearHistoryAsync(token); await RefreshAsync(token); Status = "Saved execution history logically deleted. This does not undo actions or erase backups."; }, token);
    public Task UpdateOptionsAsync(RoutineOptions next, CancellationToken token = default) => RunAsync(async () =>
    {
        await runner.CancelAsync();
        try { await store.SetOptionsAsync(next, token); PrivacyWarning = ""; await RefreshAsync(token); Status = "Routine privacy settings applied. Disabled categories were logically deleted; this is not secure erasure."; }
        catch { PrivacyWarning = "The privacy change could not be confirmed. Saved data or consent may remain on disk. Retry after checking storage; no unprotected fallback was used."; throw; }
    }, token);
    public void ReportReviewUnavailable() { runner.RequestStop(); Status = "The native review was unavailable. No approval was granted; cancel this run and create a fresh preview."; Notify(); }
    private async Task RefreshAsync(CancellationToken token)
    {
        var definitions = await store.GetDefinitionsAsync(token); var history = await store.GetHistoryAsync(token);
        Definitions.Clear(); foreach (var item in definitions) Definitions.Add(item);
        History.Clear(); foreach (var item in history) History.Add(item);
        if (SelectedHistory is not null && !History.Contains(SelectedHistory)) SelectedHistory = null;
        retention = Options.RetentionDays.ToString(); Notify();
    }
    private async Task RunAsync(Func<Task> action, CancellationToken token)
    {
        if (busy || disposed) return;
        busy = true; idle = new(TaskCreationOptions.RunContinuationsAsynchronously); Notify();
        try { token.ThrowIfCancellationRequested(); await action(); }
        catch (OperationCanceledException) { Status = "Operation canceled. Inspect any dispatched action; cancellation is not rollback."; }
        catch (CommandException error) { Status = CommandRules.Explain(error.Failure); }
        catch (RoutineException error) { Status = error.Message; }
        catch (ArgumentException) { Status = "Check the routine name, action inputs and limits. No unsupported action was authorized."; }
        catch (Exception error) when (error is not OutOfMemoryException) { Status = "The routine operation could not be verified. Inspect Windows before retrying; no automatic retry was attempted."; }
        finally
        {
            if (runner.StopRequested && runner.Current?.IsActive == true)
            { try { await runner.CancelAsync(); } catch (Exception error) when (error is not OutOfMemoryException) { } }
            busy = false; idle.TrySetResult(); Notify();
        }
    }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(property); return true; }
    private void Changed(string? property) => PropertyChanged?.Invoke(this, new(property));
    private void Notify() { foreach (var property in new[] { nameof(Name), nameof(IsIdle), nameof(CanEdit), nameof(HasRun), nameof(HasOutput), nameof(HasPrivacyWarning), nameof(HasHistoryWarning), nameof(CanManageAction), nameof(CanDeleteSaved), nameof(CanStart), nameof(CanSave), nameof(CanPrepare), nameof(CanApprove), nameof(CanStop), nameof(DefinitionsAction), nameof(HistoryAction), nameof(ConsentState), nameof(RunState), nameof(RunSteps), nameof(Preview), nameof(Output), nameof(HistoryWarning), nameof(RetentionText) }) Changed(property); }
    public void Dispose() { if (disposed) return; disposed = true; runner.RequestStop(); runner.Changed -= Notify; }
}
