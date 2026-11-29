using System.Collections.Immutable;
using System.Text.Json.Serialization;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Memory;

namespace JXAssistant.Core.Routines;

public sealed class RoutineException(string message) : Exception(message);
public enum RoutinePhase { Reviewing, Executing, Completed, Canceled, Stopped, Interrupted }
public enum RoutineStepPhase { Pending, Reviewing, Dispatching, Verified, Unverified, Rejected, CanceledBeforeDispatch, InterruptedAfterDispatch }
public sealed record RoutineOptions(bool SaveDefinitions = false, bool SaveHistory = false, int RetentionDays = 30)
{
    public void Validate() { if (RetentionDays is < 1 or > 365) throw new RoutineException("Choose history retention of 1 to 365 days."); }
}
public sealed record RoutineAction(CommandKind Kind, string Target = "", string Destination = "", int Percent = 0, bool Muted = false, string Text = "")
{
    public CommandRequest ToCommand()
    {
        CommandRequest command = Kind switch
        {
            CommandKind.LaunchApplication => new LaunchApplicationCommand(Target),
            CommandKind.SetVolume => new SetVolumeCommand(Target, Percent),
            CommandKind.SetMute => new SetMuteCommand(Target, Muted),
            CommandKind.ReadClipboard => new ReadClipboardCommand(),
            CommandKind.WriteClipboard => new WriteClipboardCommand(Text),
            CommandKind.ListFolder => new ListFolderCommand(Target, Text),
            CommandKind.CreateFolder => new CreateFolderCommand(Target),
            CommandKind.CopyFile => new CopyFileCommand(Target, Destination),
            CommandKind.MoveFile => new MoveFileCommand(Target, Destination),
            _ => throw new RoutineException("This routine action is unsupported.")
        };
        CommandRules.Validate(command);
        if (FromCommand(command) != this) throw new RoutineException("The routine action contains fields that do not belong to this command.");
        return command;
    }
    public static RoutineAction FromCommand(CommandRequest command)
    {
        CommandRules.Validate(command);
        return command switch
        {
            LaunchApplicationCommand item => new(CommandKind.LaunchApplication, item.ApplicationId),
            SetVolumeCommand item => new(CommandKind.SetVolume, item.EndpointId, Percent: item.Percent),
            SetMuteCommand item => new(CommandKind.SetMute, item.EndpointId, Muted: item.Muted),
            ReadClipboardCommand => new(CommandKind.ReadClipboard),
            WriteClipboardCommand item => new(CommandKind.WriteClipboard, Text: item.Text),
            ListFolderCommand item => new(CommandKind.ListFolder, item.Directory, Text: item.NameFilter),
            CreateFolderCommand item => new(CommandKind.CreateFolder, item.Path),
            CopyFileCommand item => new(CommandKind.CopyFile, item.Source, item.Destination),
            MoveFileCommand item => new(CommandKind.MoveFile, item.Source, item.Destination),
            _ => throw new RoutineException("This routine action is unsupported.")
        };
    }
    [JsonIgnore] public string Label => Kind switch
    {
        CommandKind.LaunchApplication => "Open application: " + Target,
        CommandKind.SetVolume => $"Set output volume to {Percent}%: {Target}",
        CommandKind.SetMute => $"{(Muted ? "Mute" : "Unmute")} output: {Target}",
        CommandKind.ReadClipboard => "Read clipboard text (result stays in this session)",
        CommandKind.WriteClipboard => "Replace clipboard text (review exact text at execution)",
        CommandKind.ListFolder => $"List folder: {(Target.Length == 0 ? "selected root" : Target)}; name contains: {Text}",
        CommandKind.CreateFolder => "Create folder: " + Target,
        CommandKind.CopyFile => $"Copy file: {Target} -> {Destination}",
        CommandKind.MoveFile => $"Move file: {Target} -> {Destination}",
        _ => "Unsupported action"
    };
}
public sealed record RoutineDefinition(Guid Id, long Revision, string Name, ImmutableArray<RoutineAction> Actions, DateTimeOffset CreatedUtc, DateTimeOffset ModifiedUtc);
public sealed record RoutineStepResult(CommandKind Kind, RoutineStepPhase Phase);
public sealed record RoutineRun(Guid Id, long Revision, string Name, DateTimeOffset StartedUtc, DateTimeOffset UpdatedUtc, DateTimeOffset? EndedUtc,
    RoutinePhase Phase, int NextStep, ImmutableArray<RoutineStepResult> Steps)
{
    [JsonIgnore] public bool IsActive => Phase is RoutinePhase.Reviewing or RoutinePhase.Executing;
    [JsonIgnore] public string Label => $"{StartedUtc.ToLocalTime():g} | {Name} | {Phase}";
    [JsonIgnore] public string Description => string.Join("\n", Steps.Select((step, index) => $"{index + 1}. {step.Kind}: {step.Phase}"));
}
public sealed record RoutineApproval(Guid RunId, int Step, CommandPreview Command);
public sealed record RoutineHistoryTicket(Guid Store, long Generation);
public interface IRoutineStore
{
    bool IsReady { get; }
    RoutineOptions Options { get; }
    Task InitializeAsync(CancellationToken token = default);
    Task SetOptionsAsync(RoutineOptions options, CancellationToken token = default);
    Task<IReadOnlyList<RoutineDefinition>> GetDefinitionsAsync(CancellationToken token = default);
    Task<RoutineDefinition> SaveAsync(RoutineDefinition definition, CancellationToken token = default);
    Task DeleteAsync(Guid id, long expectedRevision, CancellationToken token = default);
    RoutineHistoryTicket? BeginHistory();
    Task<bool> RecordAsync(RoutineHistoryTicket ticket, RoutineRun run, CancellationToken token = default);
    Task<IReadOnlyList<RoutineRun>> GetHistoryAsync(CancellationToken token = default);
    Task ClearHistoryAsync(CancellationToken token = default);
}
public static class RoutineRules
{
    public const int MaximumSteps = 16;
    public static void Validate(RoutineDefinition item)
    {
        PersonalRules.ValidateText(item.Name, 120, true);
        if (item.Id == Guid.Empty || item.Revision < 0 || item.Actions.IsDefaultOrEmpty || item.Actions.Length > MaximumSteps
            || item.CreatedUtc.Offset != TimeSpan.Zero || item.ModifiedUtc.Offset != TimeSpan.Zero || item.ModifiedUtc < item.CreatedUtc)
            throw new RoutineException("A routine needs a name and 1 to 16 supported actions.");
        foreach (var action in item.Actions) { if (action is null) throw new RoutineException("A routine action is missing."); _ = action.ToCommand(); }
    }
    public static void Validate(RoutineRun run)
    {
        PersonalRules.ValidateText(run.Name, 120, true);
        if (run.Id == Guid.Empty || run.Revision < 1 || !Enum.IsDefined(run.Phase) || run.Steps.IsDefaultOrEmpty || run.Steps.Length > MaximumSteps
            || run.NextStep < 0 || run.NextStep > run.Steps.Length || run.StartedUtc.Offset != TimeSpan.Zero || run.UpdatedUtc.Offset != TimeSpan.Zero
            || run.UpdatedUtc < run.StartedUtc || (run.EndedUtc is { } end && (end.Offset != TimeSpan.Zero || end < run.StartedUtc || end != run.UpdatedUtc))
            || run.IsActive == run.EndedUtc.HasValue || run.Steps.Any(step => step is null || !Enum.IsDefined(step.Kind) || !Enum.IsDefined(step.Phase)))
            throw new RoutineException("The execution history record is invalid.");
        for (var index = 0; index < run.Steps.Length; index++)
        {
            var phase = run.Steps[index].Phase;
            if ((index < run.NextStep && phase != RoutineStepPhase.Verified) || (index > run.NextStep && phase != RoutineStepPhase.Pending))
                throw new RoutineException("Execution history has an invalid step order.");
        }
        if (run.Phase == RoutinePhase.Completed && run.NextStep != run.Steps.Length) throw new RoutineException("Completion requires every step to be verified.");
        if (run.NextStep == run.Steps.Length && run.Phase != RoutinePhase.Completed) throw new RoutineException("Execution history has an invalid completion state.");
        if (run.NextStep < run.Steps.Length)
        {
            var current = run.Steps[run.NextStep].Phase;
            if ((run.Phase == RoutinePhase.Reviewing && current is not (RoutineStepPhase.Pending or RoutineStepPhase.Reviewing))
                || (run.Phase == RoutinePhase.Executing && current != RoutineStepPhase.Dispatching)
                || (!run.IsActive && current is RoutineStepPhase.Pending or RoutineStepPhase.Reviewing or RoutineStepPhase.Dispatching or RoutineStepPhase.Verified))
                throw new RoutineException("Execution history has an inconsistent current step.");
        }
    }
}
