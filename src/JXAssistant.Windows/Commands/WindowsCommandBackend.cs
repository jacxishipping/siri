using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using JXAssistant.Core.Commands;

namespace JXAssistant.Windows.Commands;

[SupportedOSPlatform("windows10.0.22000")]
public sealed class WindowsCommandBackend(CommandPermissions permissions) : ICommandBackend, ICommandInventory
{
    public nint OwnerWindow { private get; set; }

    private void Check(CommandCapability capability, long? version = null)
    {
        var permission = permissions.Snapshot;
        if ((permission.Allowed & capability) != capability) throw new CommandException(CommandFailure.PermissionDenied);
        if (version is not null && permission.Version != version) throw new CommandException(CommandFailure.StateChanged);
    }

    public async Task<IReadOnlyList<ApplicationChoice>> GetApplicationsAsync(CancellationToken token)
    {
        var version = permissions.Snapshot.Version;
        Check(CommandCapability.Applications, version);
        try
        {
            var result = await WindowsApplicationCommands.OnStaAsync(() => WindowsApplicationCommands.Inventory(token), token);
            Check(CommandCapability.Applications, version);
            return result;
        }
        catch (Exception error) when (IsNativeFailure(error)) { throw new CommandException(CommandFailure.Unavailable); }
    }

    public async Task<IReadOnlyList<AudioChoice>> GetAudioAsync(CancellationToken token)
    {
        var version = permissions.Snapshot.Version;
        Check(CommandCapability.Audio, version);
        try
        {
            var result = await Task.Run(() => WindowsAudioCommands.Inventory(token), token);
            Check(CommandCapability.Audio, version);
            return result;
        }
        catch (Exception error) when (IsNativeFailure(error)) { throw new CommandException(CommandFailure.Unavailable); }
    }

    public async Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
    {
        CommandRules.Validate(request);
        Check(CommandRules.Describe(request).Capability, permission.Version);
        try
        {
            var result = await WindowsApplicationCommands.OnStaAsync(() => Prepare(request, permission, token), token);
            Check(CommandRules.Describe(request).Capability, permission.Version);
            return result;
        }
        catch (Exception error) when (IsNativeFailure(error)) { throw new CommandException(CommandFailure.Unavailable); }
    }

    private static PreparedCommand Prepare(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request is LaunchApplicationCommand launch)
        {
            var state = WindowsApplicationCommands.Prepare(launch.ApplicationId, token);
            return new(request, "Open application", $"Open: {state.Application.Name}\nTarget: {state.Application.Executable}\nApplication ID: {state.Application.Id}\nNo arguments, shell fallback or elevation. Running-process verification does not prove task readiness.", state);
        }
        if (request is SetVolumeCommand or SetMuteCommand)
        {
            var id = request is SetVolumeCommand volume ? volume.EndpointId : ((SetMuteCommand)request).EndpointId;
            var state = WindowsAudioCommands.Snapshot(id);
            var change = request is SetVolumeCommand setting ? $"Volume → {setting.Percent}%" : ((SetMuteCommand)request).Muted ? "Mute output" : "Unmute output";
            return new(request, "Change output audio", $"Output: {state.Name}\nCurrent volume: {(int)Math.Round(state.Volume * 100)}%; muted: {state.Muted}\nChange: {change}\nWindows readback only; audible playback is not verified. Device/state changes invalidate approval.", state);
        }
        if (request is ReadClipboardCommand or WriteClipboardCommand)
        {
            var description = request is WriteClipboardCommand write
                ? $"Replace the Windows clipboard with this exact plain text ({write.Text.Length} characters):\n\n{write.Text}\n\nThis clears other clipboard formats. Other apps, clipboard history and cloud sync are outside JX's control."
                : "Read up to 16,384 characters of Windows plain-text clipboard content and show it in this session. No clipboard text has been read to prepare this preview. Other formats are not imported.";
            if (description.Length > 32768) throw new CommandException(CommandFailure.LimitExceeded);
            return new(request, request is ReadClipboardCommand ? "Read clipboard text" : "Replace clipboard text", description, WindowsClipboardCommands.Snapshot());
        }
        var root = permission.FileRoot ?? throw new CommandException(CommandFailure.PermissionDenied);
        var files = WindowsScopedFiles.Prepare(request, root);
        var detail = $"Selected folder: {root}\nTarget: {files.Source.FullPath}";
        if (files.Destination is not null) detail += $"\nDestination: {files.Destination.FullPath}";
        if (request is ListFolderCommand list) detail += $"\nName contains: {list.NameFilter}\nAt most 200 accessible entries; no recursion or file-content reads.";
        else if (request is CopyFileCommand) detail += "\nOne regular file, at most 128 MiB. SHA-256 readback; no overwrite. A uniquely named temporary staging file is used in the destination folder.";
        else if (request is MoveFileCommand) detail += "\nMove/rename one regular file; no overwrite. Existing file handles or cross-volume moves may be rejected.";
        else detail += "\nCreate one new folder only; its parent must already exist. No overwrite.";
        return new(request, CommandRules.Describe(request).Kind switch
        {
            CommandKind.ListFolder => "List approved folder", CommandKind.CreateFolder => "Create folder",
            CommandKind.CopyFile => "Copy file", _ => "Move or rename file"
        }, detail, files);
    }

    public async Task<CommandResult> ExecuteAsync(PreparedCommand prepared, PermissionSnapshot permission, CancellationToken token)
    {
        Check(CommandRules.Describe(prepared.Request).Capability, permission.Version);
        try
        {
            return await WindowsApplicationCommands.OnStaAsync(() =>
            {
                Check(CommandRules.Describe(prepared.Request).Capability, permission.Version);
                token.ThrowIfCancellationRequested();
                return prepared.State switch
                {
                    WindowsApplicationCommands.State application when prepared.Request is LaunchApplicationCommand => WindowsApplicationCommands.Execute(application, token),
                    WindowsAudioCommands.State audio when prepared.Request is SetVolumeCommand or SetMuteCommand => WindowsAudioCommands.Execute(prepared.Request, audio, token),
                    WindowsClipboardCommands.State clipboard when prepared.Request is ReadClipboardCommand or WriteClipboardCommand => WindowsClipboardCommands.Execute(prepared.Request, clipboard, OwnerWindow, token),
                    WindowsScopedFiles.State files when files.Root == permission.FileRoot => WindowsScopedFiles.Execute(prepared.Request, files, token),
                    _ => throw new CommandException(CommandFailure.InvalidRequest)
                };
            }, token);
        }
        catch (CommandException error)
        {
            return new(CommandStatus.Rejected, CommandRules.Explain(error.Failure));
        }
    }

    private static bool IsNativeFailure(Exception error) => error is IOException or UnauthorizedAccessException or COMException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException;
}
