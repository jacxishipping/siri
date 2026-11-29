namespace JXAssistant.Core.Commands;

[Flags] public enum CommandCapability { None = 0, Applications = 1, Audio = 2, Clipboard = 4, ScopedFiles = 8 }
public enum CommandKind { LaunchApplication, SetVolume, SetMute, ReadClipboard, WriteClipboard, ListFolder, CreateFolder, CopyFile, MoveFile }
public enum CommandFailure { PermissionDenied, InvalidRequest, ExpiredApproval, StateChanged, OutsideScope, Unsupported, Busy, LimitExceeded, Unavailable, Failed, InvalidText }
public enum CommandStatus { Verified, Unverified, Rejected, CanceledBeforeDispatch, InterruptedAfterDispatch }
public enum CommandAuditPhase { Prepared, Denied, ApprovalConsumed, Verified, Unverified, Interrupted }
public sealed class CommandException(CommandFailure failure) : Exception("The native command did not complete.")
{
    public CommandFailure Failure { get; } = failure;
}
public abstract record CommandRequest;
public sealed record LaunchApplicationCommand(string ApplicationId) : CommandRequest;
public sealed record SetVolumeCommand(string EndpointId, int Percent) : CommandRequest;
public sealed record SetMuteCommand(string EndpointId, bool Muted) : CommandRequest;
public sealed record ReadClipboardCommand : CommandRequest;
public sealed record WriteClipboardCommand(string Text) : CommandRequest;
public sealed record ListFolderCommand(string Directory, string NameFilter = "") : CommandRequest;
public sealed record CreateFolderCommand(string Path) : CommandRequest;
public sealed record CopyFileCommand(string Source, string Destination) : CommandRequest;
public sealed record MoveFileCommand(string Source, string Destination) : CommandRequest;
public sealed record PermissionSnapshot(CommandCapability Allowed, string? FileRoot, long Version);
public abstract record CommandState;
public sealed record PreparedCommand(CommandRequest Request, string Title, string Description, CommandState State);
public sealed record CommandPreview(Guid Id, CommandKind Kind, string Title, string Description, DateTimeOffset ExpiresUtc);
public sealed record CommandFileItem(string Name, bool IsDirectory, long Bytes, DateTimeOffset ModifiedUtc);
public sealed record CommandResult(CommandStatus Status, string Summary, string Text = "", IReadOnlyList<CommandFileItem>? Files = null);
public sealed record CommandAudit(CommandKind Kind, CommandAuditPhase Phase, DateTimeOffset TimestampUtc);
public sealed record ApplicationChoice(string Id, string Name, string Executable, bool Packaged);
public sealed record AudioChoice(string Id, string Name, int Volume, bool Muted);
public interface ICommandBackend
{
    Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token);
    Task<CommandResult> ExecuteAsync(PreparedCommand prepared, PermissionSnapshot permission, CancellationToken token);
}
public interface ICommandInventory
{
    Task<IReadOnlyList<ApplicationChoice>> GetApplicationsAsync(CancellationToken token);
    Task<IReadOnlyList<AudioChoice>> GetAudioAsync(CancellationToken token);
}
public static class CommandRules
{
    public static (CommandKind Kind, CommandCapability Capability) Describe(CommandRequest request) => request switch
    {
        LaunchApplicationCommand => (CommandKind.LaunchApplication, CommandCapability.Applications),
        SetVolumeCommand => (CommandKind.SetVolume, CommandCapability.Audio),
        SetMuteCommand => (CommandKind.SetMute, CommandCapability.Audio),
        ReadClipboardCommand => (CommandKind.ReadClipboard, CommandCapability.Clipboard),
        WriteClipboardCommand => (CommandKind.WriteClipboard, CommandCapability.Clipboard),
        ListFolderCommand => (CommandKind.ListFolder, CommandCapability.ScopedFiles),
        CreateFolderCommand => (CommandKind.CreateFolder, CommandCapability.ScopedFiles),
        CopyFileCommand => (CommandKind.CopyFile, CommandCapability.ScopedFiles),
        MoveFileCommand => (CommandKind.MoveFile, CommandCapability.ScopedFiles),
        _ => throw new CommandException(CommandFailure.Unsupported)
    };
    private static bool WellFormed(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]))
            {
                if (++index >= text.Length || !char.IsLowSurrogate(text[index])) return false;
            }
            else if (char.IsLowSurrogate(text[index])) return false;
        }
        return true;
    }
    public static void Validate(CommandRequest request)
    {
        _ = Describe(request);
        static bool Identifier(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 2048 && !value.Any(char.IsControl);
        static bool Relative(string? value, bool allowEmpty = false) => value is not null && value.Length <= 2048
            && (allowEmpty || value.Length > 0) && !value.Any(char.IsControl);
        var valid = request switch
        {
            LaunchApplicationCommand command => Identifier(command.ApplicationId),
            SetVolumeCommand command => Identifier(command.EndpointId) && command.Percent is >= 0 and <= 100,
            SetMuteCommand command => Identifier(command.EndpointId),
            ReadClipboardCommand => true,
            WriteClipboardCommand command => command.Text is { Length: <= 16384 } && !command.Text.Contains('\0') && WellFormed(command.Text),
            ListFolderCommand command => Relative(command.Directory, true) && command.NameFilter is { Length: <= 100 } && !command.NameFilter.Any(char.IsControl),
            CreateFolderCommand command => Relative(command.Path),
            CopyFileCommand command => Relative(command.Source) && Relative(command.Destination) && !command.Source.Equals(command.Destination, StringComparison.OrdinalIgnoreCase),
            MoveFileCommand command => Relative(command.Source) && Relative(command.Destination) && !command.Source.Equals(command.Destination, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        if (!valid) throw new CommandException(CommandFailure.InvalidRequest);
    }
    public static string Explain(CommandFailure failure) => failure switch
    {
        CommandFailure.PermissionDenied => "This capability is not allowed for this session. Enable it explicitly before requesting a preview.",
        CommandFailure.ExpiredApproval => "This approval is missing, expired, revoked or already used. Create a fresh preview.",
        CommandFailure.StateChanged => "The target or permissions no longer match the preview, or Windows rejected a no-overwrite change. Inspect the target and create a fresh preview; the action was not verified.",
        CommandFailure.OutsideScope => "The path is outside the selected local folder, uses an unsupported alias/reparse point, or crosses a protected boundary.",
        CommandFailure.Unsupported => "This command or target is not supported. No fallback shell command was executed.",
        CommandFailure.Busy => "Another command is still running or stopping. Wait and create a fresh preview.",
        CommandFailure.LimitExceeded => "The operation exceeds its file, listing or text limit. Choose a smaller operation.",
        CommandFailure.Unavailable => "The selected Windows resource is unavailable or could not be accessed without additional privileges.",
        CommandFailure.InvalidText => "Windows text is not well-formed Unicode. It was not imported.",
        CommandFailure.InvalidRequest => "Choose valid command inputs. Shell strings, invalid paths and unbounded arguments are not accepted.",
        _ => "The native command could not complete. Inspect the target before retrying; no raw error details were saved."
    };
}
