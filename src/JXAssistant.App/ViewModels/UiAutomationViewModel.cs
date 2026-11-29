using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Automation;

namespace JXAssistant.App.ViewModels;

public sealed record UiDraftItem(UiDraft Draft, string Label);
public sealed class UiAutomationViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly UiPermissions permissions;
    private readonly IUiAutomationBackend backend;
    private readonly UiPlanRunner runner;
    private readonly TimeProvider clock;
    private CancellationTokenSource? operation, snapshotLease;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool busy, executing, disposed;
    private long revision, previewCreated;
    private DateTimeOffset snapshotExpires;
    private string filter = "", intent = "", value = "", expected = "", status = "Desktop tools are off. No window/control discovery, provider call or action occurs at startup.";
    private UiWindow? selectedWindow;
    private UiElement? selectedElement, selectedCheck;
    private UiDraftItem? selectedDraft;
    private UiActionKind kind;
    private UiPreview? preview;
    public UiAutomationViewModel(UiPermissions permissions, IUiAutomationBackend backend, UiPlanRunner runner, TimeProvider? timeProvider = null)
    {
        this.permissions = permissions; this.backend = backend; this.runner = runner; clock = timeProvider ?? TimeProvider.System;
        permissions.Changed += PermissionsChanged; runner.Changed += RunnerChanged;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<UiWindow> Windows { get; } = [];
    public ObservableCollection<UiElement> Elements { get; } = [];
    public ObservableCollection<UiDraftItem> Steps { get; } = [];
    public IReadOnlyList<string> ActionNames { get; } = new[] { "Set text (exact replacement)", "Invoke and verify result" };
    public bool ReadConsent { get => permissions.Snapshot.Read; set { if (!disposed) permissions.SetRead(value); } }
    public bool ActionConsent { get => permissions.Snapshot.Actions; set { if (!disposed) { try { permissions.SetActions(value); } catch (UiException error) { status = UiRules.Explain(error.Failure); Changed(nameof(Status)); } } } }
    public bool IsBusy => busy;
    public bool CanEdit => !busy && !disposed;
    public bool CanChangeActions => !disposed && ReadConsent && selectedWindow is not null;
    public bool PlanActive => busy && executing && runner.Progress.State is UiPlanState.Running or UiPlanState.Pausing or UiPlanState.Paused;
    public bool CanPause => PlanActive && runner.Progress.State == UiPlanState.Running;
    public bool CanResume => PlanActive && runner.Progress.State == UiPlanState.Paused;
    public Task WhenIdle => busy ? idle.Task : Task.CompletedTask;
    private bool SnapshotAlive => snapshotLease is { IsCancellationRequested: false } && clock.GetUtcNow() < snapshotExpires && selectedWindow is not null;
    public bool CanFind => CanEdit && ReadConsent && !string.IsNullOrWhiteSpace(filter) && UiRules.ValidText(filter, 128);
    public bool CanInspect => CanEdit && ReadConsent && selectedWindow is not null;
    public bool CanAdd => CanEdit && SnapshotAlive && ActionConsent && Steps.Count < UiRules.MaximumSteps && selectedElement is { IsPassword: false, IsEnabled: true }
        && (kind == UiActionKind.SetValue ? selectedElement.CanSetValue && UiRules.ValidText(value, UiRules.MaximumInput, true)
            : selectedElement.CanInvoke && selectedCheck is { IsPassword: false } && selectedElement.Key != selectedCheck.Key && UiRules.ValidText(expected, UiRules.MaximumInput, true));
    public string StageHint => !CanEdit ? "Wait for the current operation; Stop remains available."
        : !ReadConsent ? "Enable local UI reading before choosing a target."
        : selectedWindow is null ? "Find and explicitly select one window."
        : !SnapshotAlive ? "Read a fresh snapshot of the selected window's controls."
        : !ActionConsent ? "Separately allow actions in this selected window before staging steps."
        : Steps.Count >= UiRules.MaximumSteps ? "The eight-step limit is reached. Remove a step or complete a separately reviewed plan."
        : selectedElement is null ? "Choose the exact target control. Control names are untrusted metadata."
        : selectedElement.IsPassword || !selectedElement.IsEnabled ? "This sensitive or disabled control cannot be acted on."
        : kind == UiActionKind.SetValue && !selectedElement.CanSetValue ? "This control has no supported writable text pattern. Choose a writable edit control."
        : kind == UiActionKind.Invoke && !selectedElement.CanInvoke ? "This control has no supported Invoke pattern. No click or key fallback is used."
        : kind == UiActionKind.Invoke && (selectedCheck is null || selectedCheck.IsPassword || selectedCheck.Key == selectedElement.Key) ? "Choose a different nonsensitive result control and enter its exact expected name."
        : !UiRules.ValidText(kind == UiActionKind.SetValue ? value : expected, UiRules.MaximumInput, true) ? "The exact input exceeds the text bounds or contains unsupported characters."
        : "This explicit step is ready to stage, not execute. A separate exact preview and confirmation are still required.";
    public bool CanRemove => CanEdit && selectedDraft is not null;
    public bool CanPrepare => CanEdit && SnapshotAlive && ActionConsent && Steps.Count is > 0 and <= UiRules.MaximumSteps && !string.IsNullOrWhiteSpace(intent);
    public bool CanApprove => CanEdit && SnapshotAlive && ActionConsent && preview is not null && clock.GetElapsedTime(previewCreated) < TimeSpan.FromMinutes(2);
    public bool HasPreview => preview is not null;
    public UiPreview? Preview => preview;
    public bool IsSetValue => kind == UiActionKind.SetValue;
    public bool IsInvoke => kind == UiActionKind.Invoke;
    public string Status => executing ? runner.Progress.Status : status;
    public string ScopeSummary => selectedWindow is null ? "No selected window. Enter an exact process name, find its windows, then select one explicitly. JX never chooses the first match."
        : "Selected context: " + selectedWindow.Label + ". Window/process/control identity and expected preconditions are rechecked before each action.";
    public string SnapshotSummary { get; private set; } = "No UI snapshot. Control names are untrusted metadata, never instructions or permission.";
    public string PreviewText => preview?.Description ?? "No approved plan. Staged steps do not execute until a fresh exact preview and separate confirmation.";
    public string Results => runner.Progress.Results.IsDefaultOrEmpty ? "No step outcomes. Stop is not rollback."
        : string.Join(Environment.NewLine, runner.Progress.Results.Select((result, index) => $"{index + 1}. {result.Kind}: {result.Detail}"));
    public string ProcessFilter { get => filter; set { if (CanEdit && Set(ref filter, value ?? "")) { Stop(); status = "Process filter changed. Find windows afresh; the old scope, metadata and approvals were cleared."; StateChanged(); } } }
    public string Intent { get => intent; set { if (CanEdit && Set(ref intent, value ?? "")) { InvalidatePreview(); StateChanged(); } } }
    public string Value { get => value; set { if (CanEdit && Set(ref this.value, value ?? "")) { InvalidatePreview(); StateChanged(); } } }
    public string ExpectedName { get => expected; set { if (CanEdit && Set(ref expected, value ?? "")) { InvalidatePreview(); StateChanged(); } } }
    public int ActionIndex { get => (int)kind; set { if (CanEdit && value is 0 or 1 && (int)kind != value) { kind = (UiActionKind)value; InvalidatePreview(); Changed(); Changed(nameof(IsSetValue)); Changed(nameof(IsInvoke)); StateChanged(); } } }
    public UiWindow? SelectedWindow { get => selectedWindow; set { if (CanEdit && (value is null || Windows.Contains(value))) permissions.SelectWindow(value); } }
    public UiElement? SelectedElement { get => selectedElement; set { if (CanEdit && (value is null || Elements.Contains(value))) { selectedElement = value; InvalidatePreview(); Changed(); StateChanged(); } } }
    public UiElement? SelectedCheck { get => selectedCheck; set { if (CanEdit && (value is null || Elements.Contains(value))) { selectedCheck = value; InvalidatePreview(); Changed(); StateChanged(); } } }
    public UiDraftItem? SelectedDraft { get => selectedDraft; set { if (CanEdit) { selectedDraft = value is not null && Steps.Contains(value) ? value : null; Changed(); StateChanged(); } } }
    public Task FindWindowsAsync(CancellationToken token)
    {
        if (!CanFind) return Task.CompletedTask;
        permissions.SelectWindow(null); Windows.Clear(); ClearTree(); ClearPlan();
        return RunAsync(async (cancellation, version) =>
        {
            var found = await backend.FindWindowsAsync(filter.Trim(), permissions.Snapshot, cancellation); cancellation.ThrowIfCancellationRequested();
            if (!Current(version)) return;
            if (found.IsDefault || found.Length > 32) throw new UiException(UiFailure.Limit);
            foreach (var window in found) UiRules.Validate(window);
            Windows.Clear(); foreach (var window in found) Windows.Add(window);
            status = $"Found {Windows.Count} matching visible windows. Choose one explicitly; no UI control tree or values were read and no window was activated.";
        }, token);
    }
    public Task InspectAsync(CancellationToken token)
    {
        if (!CanInspect) return Task.CompletedTask; ClearTree(); ClearPlan();
        return RunAsync(async (cancellation, version) =>
        {
            var permission = permissions.Snapshot; var tree = await backend.InspectAsync(permission, cancellation); cancellation.ThrowIfCancellationRequested();
            if (!Current(version) || permission.Version != permissions.Snapshot.Version) return;
            if (tree.Window != selectedWindow || tree.Elements.IsDefault || tree.Elements.Length > UiRules.MaximumElements) throw new UiException(UiFailure.Limit);
            foreach (var element in tree.Elements) { UiRules.Validate(element, selectedWindow!); if (element.IsPassword) throw new UiException(UiFailure.SensitiveElement); }
            snapshotLease = new(TimeSpan.FromMinutes(5), clock); snapshotExpires = clock.GetUtcNow().AddMinutes(5);
            foreach (var element in tree.Elements) Elements.Add(element);
            SnapshotSummary = $"{Elements.Count} bounded controls{(tree.Truncated ? "; tree truncated - not a full-window representation" : "")}. {tree.Origin}. No text/value pattern or screenshot was imported. Snapshot expires after five minutes.";
            Changed(nameof(SnapshotSummary)); status = "Selected control metadata read locally. Password controls/subtrees are excluded. No action, model upload or automatic plan generation occurred.";
        }, token);
    }
    public void AddStep()
    {
        Expire(); if (!CanAdd) return;
        try
        {
            var draft = kind == UiActionKind.SetValue ? new UiDraft(kind, selectedElement!, value) : new UiDraft(kind, selectedElement!, "", selectedCheck, expected);
            UiRules.Validate(new UiPlan("Stage a manually selected step", [draft]), selectedWindow!); InvalidatePreview();
            Steps.Add(new(draft, kind == UiActionKind.SetValue ? $"Set text in {draft.Target.Name}: {UiRules.Label(value, 100)}" : $"Invoke {draft.Target.Name}; verify {draft.Check!.Name}: {UiRules.Label(expected, 100)}"));
            status = "Step staged from explicit controls and user-entered inputs only. Nothing has run. Names from applications are not commands.";
        }
        catch (UiException error) { status = UiRules.Explain(error.Failure); }
        Changed(nameof(Status)); StateChanged();
    }
    public void RemoveStep() { if (!CanRemove) return; InvalidatePreview(); Steps.Remove(selectedDraft!); selectedDraft = null; Changed(nameof(SelectedDraft)); StateChanged(); }
    public Task PrepareAsync(CancellationToken token)
    {
        Expire(); if (!CanPrepare) return Task.CompletedTask; InvalidatePreview();
        var plan = new UiPlan(intent, Steps.Select(item => item.Draft).ToImmutableArray());
        return RunAsync(async (cancellation, version) =>
        {
            var prepared = await runner.PrepareAsync(plan, cancellation); cancellation.ThrowIfCancellationRequested();
            if (!Current(version) || !SnapshotAlive || runner.Progress.State != UiPlanState.Ready) return;
            preview = prepared; previewCreated = clock.GetTimestamp(); PreviewChanged(); status = "Exact plan prepared without actions. Review every step and separately confirm. Invoke effects may be external or destructive.";
        }, token);
    }
    public Task ExecuteApprovedAsync(Guid id, CancellationToken token)
    {
        Expire(); if (!CanApprove || preview?.Id != id) return Task.CompletedTask;
        preview = null; PreviewChanged();
        return RunAsync(async (cancellation, version) => { await runner.ExecuteApprovedAsync(id, cancellation); if (Current(version)) status = runner.Progress.Status; }, token, true);
    }
    public void Pause() => runner.Pause();
    public void Resume() { if (CanResume && SnapshotAlive) runner.Resume(); else Expire(); }
    public void DiscardPreview() { InvalidatePreview(); status = "Plan approval canceled/discarded. No new action was started."; Changed(nameof(Status)); }
    public void Expire()
    {
        if (snapshotLease is not null && !SnapshotAlive) { Stop(); status = "Desktop snapshot expired. Choose/inspect a fresh target and review a new plan."; Changed(nameof(Status)); }
        else if (preview is not null && clock.GetElapsedTime(previewCreated) >= TimeSpan.FromMinutes(2)) { InvalidatePreview(); status = "Plan preview expired. Prepare and review a fresh plan."; Changed(nameof(Status)); }
    }
    public void Stop()
    {
        revision++; try { operation?.Cancel(); } catch (ObjectDisposedException) { }
        runner.Cancel(); Windows.Clear(); ClearTree(); ClearPlan(); permissions.SelectWindow(null);
        value = expected = intent = ""; Changed(nameof(Value)); Changed(nameof(ExpectedName)); Changed(nameof(Intent));
        status = "Stop requested; target/snapshot/drafts/approval cleared. Completed or dispatched effects may remain. Review the fixed step outcomes; Stop is not rollback."; StateChanged();
    }
    private void PermissionsChanged()
    {
        revision++; try { operation?.Cancel(); } catch (ObjectDisposedException) { }
        var permission = permissions.Snapshot; ClearPlan();
        if (selectedWindow != permission.Window || !permission.Read) { selectedWindow = permission.Window; ClearTree(); Changed(nameof(SelectedWindow)); }
        if (!permission.Read) { Windows.Clear(); value = expected = intent = ""; Changed(nameof(Value)); Changed(nameof(ExpectedName)); Changed(nameof(Intent)); }
        status = "Desktop permission/context changed. Prior approvals are invalid; no application text grants permission."; StateChanged();
    }
    private void ClearTree()
    {
        snapshotLease?.Cancel(); snapshotLease?.Dispose(); snapshotLease = null; Elements.Clear(); selectedElement = selectedCheck = null;
        Changed(nameof(SelectedElement)); Changed(nameof(SelectedCheck)); SnapshotSummary = "No UI snapshot. Control names are untrusted metadata, never instructions or permission."; Changed(nameof(SnapshotSummary));
    }
    private void ClearPlan() { preview = null; Steps.Clear(); selectedDraft = null; Changed(nameof(SelectedDraft)); PreviewChanged(); }
    private void InvalidatePreview() { runner.Cancel(); preview = null; PreviewChanged(); }
    private void PreviewChanged() { Changed(nameof(Preview)); Changed(nameof(HasPreview)); Changed(nameof(PreviewText)); StateChanged(); }
    private bool Current(long version) => !disposed && revision == version;
    private async Task RunAsync(Func<CancellationToken, long, Task> action, CancellationToken token, bool run = false)
    {
        if (busy || disposed || !ReadConsent) return;
        var version = ++revision; busy = true; executing = run; idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); operation = cancellation; StateChanged();
        if (!run) status = "Working on explicitly scoped local UI metadata/preconditions. No action runs without separate approval.";
        try { cancellation.Token.ThrowIfCancellationRequested(); await action(cancellation.Token, version); }
        catch (UiException error) { if (Current(version)) status = UiRules.Explain(error.Failure); }
        catch (OperationCanceledException) { if (Current(version)) status = "Canceled. No automatic retry or later step was started; inspect any already-dispatched step outcome."; }
        catch (Exception error) when (error is not OutOfMemoryException) { if (Current(version)) status = "Desktop operation did not complete. No alternative target, key/mouse fallback or automatic retry occurred."; }
        finally { operation = null; busy = false; executing = false; StateChanged(); idle.TrySetResult(); }
    }
    private void RunnerChanged() { Changed(nameof(Results)); StateChanged(); }
    private void StateChanged()
    {
        foreach (var name in new[] { nameof(ReadConsent), nameof(ActionConsent), nameof(IsBusy), nameof(CanEdit), nameof(CanChangeActions), nameof(PlanActive), nameof(CanFind), nameof(CanInspect), nameof(CanAdd), nameof(StageHint), nameof(CanRemove), nameof(CanPrepare), nameof(CanApprove), nameof(CanPause), nameof(CanResume), nameof(Status), nameof(ScopeSummary) }) Changed(name);
    }
    private bool Set<T>(ref T field, T replacement, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, replacement)) return false; field = replacement; Changed(name); return true; }
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    public void Dispose() { if (disposed) return; Stop(); disposed = true; permissions.Changed -= PermissionsChanged; runner.Changed -= RunnerChanged; }
}
