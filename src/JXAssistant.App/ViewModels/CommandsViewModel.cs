using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Commands;

namespace JXAssistant.App.ViewModels;

public sealed partial class CommandsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly CommandPermissions permissions;
    private readonly CommandBroker broker;
    private readonly ICommandInventory inventory;
    private CancellationTokenSource? operation;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool busy, disposed;
    private long revision;
    private int actionIndex;
    private double volume = 25;
    private bool muted = true;
    private string source = "", destination = "", filter = "", clipboardText = "", output = "";
    private string status = "No Windows capability is enabled. Choose permissions for this session, then create an action preview.";
    private ApplicationChoice? application;
    private AudioChoice? audio;
    private CommandPreview? preview;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ApplicationChoice> Applications { get; } = [];
    public ObservableCollection<AudioChoice> AudioOutputs { get; } = [];
    public ObservableCollection<CommandFileItem> Files { get; } = [];
    public Task WhenIdle => busy ? idle.Task : Task.CompletedTask;
    public bool IsBusy => busy;
    public bool IsIdle => !busy;
    public string Status { get => status; private set => Set(ref status, value); }
    public string Output { get => output; private set => Set(ref output, value); }
    public CommandPreview? Preview => preview;
    public string PreviewTitle => preview?.Title ?? "No approved action";
    public string PreviewDescription => preview?.Description ?? "Create a preview to see exact targets and changes. Previewing does not execute the action.";
    public bool CanCaptureRoutineAction => CanPreview && !HasImportedSuggestion && !HasTaskPlan;
    public bool CanApprove => !busy && !disposed && preview is not null && SuggestionIsCurrent && TaskPlanInputsMatch;
    public bool CanPreview => !busy && !disposed && SuggestionIsCurrent && TaskPlanInputsMatch && actionIndex is >= 0 and <= 8 && Allowed(RequiredCapability)
        && (RequiredCapability != CommandCapability.ScopedFiles || permissions.Snapshot.FileRoot is not null)
        && (actionIndex != 0 || application is not null) && (actionIndex is not (1 or 2) || audio is not null);
    public string FileRoot => permissions.Snapshot.FileRoot ?? "No folder selected. Relative paths will be restricted to the folder you choose.";
    public bool AllowApplications { get => Allowed(CommandCapability.Applications); set => permissions.SetAllowed(CommandCapability.Applications, value); }
    public bool AllowAudio { get => Allowed(CommandCapability.Audio); set => permissions.SetAllowed(CommandCapability.Audio, value); }
    public bool AllowClipboard { get => Allowed(CommandCapability.Clipboard); set => permissions.SetAllowed(CommandCapability.Clipboard, value); }
    public bool AllowFiles { get => Allowed(CommandCapability.ScopedFiles); set => permissions.SetAllowed(CommandCapability.ScopedFiles, value); }
    public bool IsApplicationAction => actionIndex == 0;
    public bool IsAudioAction => actionIndex is 1 or 2;
    public bool IsVolumeAction => actionIndex == 1;
    public bool IsMuteAction => actionIndex == 2;
    public bool IsClipboardWrite => actionIndex == 4;
    public bool IsFileAction => actionIndex is >= 5 and <= 8;
    public bool IsTransfer => actionIndex is 7 or 8;
    public bool IsListing => actionIndex == 5;
    public string SourceLabel => actionIndex switch { 5 => "Relative folder (empty = selected root)", 6 => "New relative folder", _ => "Source relative file" };
    public int ActionIndex
    {
        get => actionIndex;
        set
        {
            if (!Set(ref actionIndex, value)) return;
            Edit();
            foreach (var name in new[] { nameof(IsApplicationAction), nameof(IsAudioAction), nameof(IsVolumeAction), nameof(IsMuteAction), nameof(IsClipboardWrite), nameof(IsFileAction), nameof(IsTransfer), nameof(IsListing), nameof(SourceLabel) }) Changed(name);
        }
    }
    public ApplicationChoice? SelectedApplication { get => application; set { if (Set(ref application, value)) Edit(); } }
    public AudioChoice? SelectedAudio { get => audio; set { if (Set(ref audio, value)) Edit(); } }
    public double VolumePercent { get => volume; set { if (Set(ref volume, value)) Edit(); } }
    public bool Muted { get => muted; set { if (Set(ref muted, value)) Edit(); } }
    public string SourcePath { get => source; set { if (Set(ref source, value)) Edit(); } }
    public string DestinationPath { get => destination; set { if (Set(ref destination, value)) Edit(); } }
    public string NameFilter { get => filter; set { if (Set(ref filter, value)) Edit(); } }
    public string ClipboardText { get => clipboardText; set { if (Set(ref clipboardText, value)) Edit(); } }
    private CommandCapability RequiredCapability => actionIndex switch
    {
        0 => CommandCapability.Applications, 1 or 2 => CommandCapability.Audio,
        3 or 4 => CommandCapability.Clipboard, >= 5 and <= 8 => CommandCapability.ScopedFiles, _ => CommandCapability.None
    };

    public CommandsViewModel(CommandPermissions permissions, CommandBroker broker, ICommandInventory inventory)
    {
        this.permissions = permissions; this.broker = broker; this.inventory = inventory;
        permissions.Changed += PermissionsChanged;
    }
    private bool Allowed(CommandCapability capability) => capability != CommandCapability.None && (permissions.Snapshot.Allowed & capability) == capability;

    private void PermissionsChanged()
    {
        StopTaskPlanForReason("Session Windows permissions or folder scope changed."); NotifyTaskPlan(); DiscardImportedSuggestion(); Cancel(); ClearOutput();
        if (!AllowApplications) { application = null; Changed(nameof(SelectedApplication)); Applications.Clear(); }
        if (!AllowAudio) { audio = null; Changed(nameof(SelectedAudio)); AudioOutputs.Clear(); }
        foreach (var name in new[] { nameof(AllowApplications), nameof(AllowAudio), nameof(AllowClipboard), nameof(AllowFiles), nameof(FileRoot), nameof(CanPreview) }) Changed(name);
        Status = "Session permissions changed. Previous approvals were revoked; create a fresh preview.";
    }

    public void ReportFolderSelectionUnavailable()
    {
        Cancel();
        Status = "Windows could not open the folder picker. No new folder scope was granted. Check desktop availability and try again.";
    }

    public void SetFileRoot(string? root)
    {
        if (!AllowFiles) { Status = CommandRules.Explain(CommandFailure.PermissionDenied); return; }
        try { permissions.SetFileRoot(root); }
        catch (CommandException error) { Status = CommandRules.Explain(error.Failure); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { Status = CommandRules.Explain(CommandFailure.OutsideScope); }
    }

    public Task RefreshInventoryAsync(CancellationToken token) => RunAsync(async cancellation =>
    {
        var captured = revision;
        IReadOnlyList<ApplicationChoice>? apps = null;
        IReadOnlyList<AudioChoice>? outputs = null;
        if (AllowApplications) apps = await inventory.GetApplicationsAsync(cancellation);
        if (AllowAudio) outputs = await inventory.GetAudioAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (captured != revision) return;
        application = null; audio = null;
        Changed(nameof(SelectedApplication)); Changed(nameof(SelectedAudio));
        Applications.Clear(); AudioOutputs.Clear();
        if (apps is not null) foreach (var item in apps.Take(4096)) Applications.Add(item);
        if (outputs is not null) foreach (var item in outputs.Take(128)) AudioOutputs.Add(item);
        Status = $"Found {Applications.Count} supported application targets and {AudioOutputs.Count} output devices for enabled capabilities. Choose targets explicitly; no action ran.";
    }, token, false);

    public CommandRequest CaptureRoutineAction()
    {
        if (!CanPreview || HasImportedSuggestion || HasTaskPlan) throw new CommandException(CommandFailure.InvalidRequest);
        var request = Request(); CommandRules.Validate(request); return request;
    }

    private CommandRequest Request() => actionIndex switch
    {
        0 when application is not null => new LaunchApplicationCommand(application.Id),
        1 when audio is not null && double.IsFinite(volume) && volume is >= 0 and <= 100 => new SetVolumeCommand(audio.Id, (int)Math.Round(volume)),
        2 when audio is not null => new SetMuteCommand(audio.Id, muted),
        3 => new ReadClipboardCommand(), 4 => new WriteClipboardCommand(clipboardText),
        5 => new ListFolderCommand(source, filter), 6 => new CreateFolderCommand(source),
        7 => new CopyFileCommand(source, destination), 8 => new MoveFileCommand(source, destination),
        _ => throw new CommandException(CommandFailure.InvalidRequest)
    };

    public Task PrepareAsync(CancellationToken token) => RunAsync(async cancellation =>
    {
        ValidateTaskPlanStep();
        var captured = revision;
        var plan = taskPlan; var step = taskPlanStep;
        var next = await broker.PrepareAsync(Request(), cancellation);
        if (captured != revision || cancellation.IsCancellationRequested || disposed) { broker.Discard(next.Id); return; }
        if (plan is not null)
        {
            try { if (!ReferenceEquals(taskPlan, plan) || step is null) throw new CommandException(CommandFailure.StateChanged); ValidateTaskPlanStep(); plan.BindPreview(step, next.Id); }
            catch { broker.Discard(next.Id); throw; }
        }
        preview = next; PreviewChanged();
        Status = "Preview ready. Nothing has executed. Review the exact action, then choose Review and run for a separate confirmation.";
    }, token, false);

    public Task ExecuteApprovedAsync(Guid id, CancellationToken token)
    {
        if (!SuggestionIsCurrent) { DiscardImportedSuggestion(); Status = CommandRules.Explain(CommandFailure.ExpiredApproval); return Task.CompletedTask; }
        if (preview?.Id != id || !CanApprove) { Status = CommandRules.Explain(CommandFailure.ExpiredApproval); return Task.CompletedTask; }
        var kind = preview.Kind; preview = null; PreviewChanged();
        return RunAsync(async cancellation =>
        {
            ValidateTaskPlanStep();
            var captured = revision;
            var plan = taskPlan; var step = taskPlanStep;
            if (plan is not null) { if (step is null) throw new CommandException(CommandFailure.StateChanged); plan.BeginDispatch(step, id); NotifyTaskPlan(); }
            var result = await broker.ExecuteApprovedAsync(id, cancellation);
            CompleteTaskPlanStep(plan, step, result);
            if (captured != revision || cancellation.IsCancellationRequested || disposed) return;
            Status = result.Status + ": " + result.Summary;
            Output = result.Text;
            Files.Clear();
            if (result.Files is not null) foreach (var item in result.Files) Files.Add(item);
        }, token, true, kind);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken token, bool executing, CommandKind? kind = null)
    {
        if (busy || disposed) return;
        if (!SuggestionIsCurrent) { DiscardImportedSuggestion(); return; }
        ClearOutput();
        if (!executing) DiscardPreview();
        busy = true; idle = new(TaskCreationOptions.RunContinuationsAsynchronously); BusyChanged();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, importedSuggestion?.Revoked ?? CancellationToken.None);
        cancellation.CancelAfter(TimeSpan.FromSeconds(60)); operation = cancellation; runningKind = kind;
        Status = executing ? "Running the approved action. Stop cannot undo changes already dispatched." : "Preparing Windows metadata. No action has executed.";
        try { cancellation.Token.ThrowIfCancellationRequested(); await action(cancellation.Token); }
        catch (CommandException error) { if (!disposed) Status = CommandRules.Explain(error.Failure); }
        catch (OperationCanceledException) { if (!disposed) Status = executing ? "Stopped. Windows may already have changed; inspect the target before retrying." : "Canceled. No action was executed."; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!disposed) Status = executing ? "The action could not be verified. Inspect Windows before retrying; changes may already exist." : "Windows metadata could not be prepared. No action was executed."; }
        finally
        {
            if (executing && taskPlan is not null && (cancellation.IsCancellationRequested || taskPlan.Phase == JXAssistant.Core.Routines.RoutinePhase.Executing)) StopTaskPlanForReason("An executing step was canceled or could not return a verified result.");
            operation = null; runningKind = null; busy = false; BusyChanged(); NotifyTaskPlan(); idle.TrySetResult();
            if (cancellation.IsCancellationRequested && !disposed)
                Status = executing ? "Stopped. Windows may already have changed; inspect the target before retrying." : "Canceled. No action was executed.";
        }
    }

    private void Edit() { if (busy) StopTaskPlanForReason("Command inputs changed while metadata or execution was in progress."); Cancel(); ClearOutput(); Changed(nameof(CanPreview)); NotifyTaskPlan(); }
    private void DiscardPreview() { if (preview is not null) broker.Discard(preview.Id); preview = null; PreviewChanged(); }
    private void PreviewChanged() { Changed(nameof(Preview)); Changed(nameof(PreviewTitle)); Changed(nameof(PreviewDescription)); Changed(nameof(CanApprove)); }
    private void BusyChanged() { Changed(nameof(IsBusy)); Changed(nameof(IsIdle)); Changed(nameof(CanPreview)); Changed(nameof(CanApprove)); }
    public void ClearOutput() { Output = ""; Files.Clear(); }
    public void Cancel()
    {
        revision++; DiscardPreview(); broker.Invalidate();
        try { operation?.Cancel(); } catch (ObjectDisposedException) { }
        Status = busy ? "Stop requested. Windows may already have changed; wait for cleanup before retrying." : "Pending action canceled. Create a fresh preview to continue.";
    }
    public void Dispose() { if (disposed) return; disposed = true; taskPlanRegistration.Dispose(); var previous = taskPlan; taskPlan = null; taskPlanStep = null; DiscardImportedSuggestion(); previous?.Dispose(); Cancel(); ClearOutput(); permissions.Changed -= PermissionsChanged; }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; Changed(name); return true; }
    private void Changed(string? name) { PropertyChanged?.Invoke(this, new(name)); if (name == nameof(CanPreview)) PropertyChanged?.Invoke(this, new(nameof(CanCaptureRoutineAction))); }
}
