using System.Runtime.Versioning;
using JXAssistant.Core.Commands;
using JXAssistant.Windows.Commands;

namespace JXAssistant.Tests.Integration;

[SupportedOSPlatform("windows10.0.22000")]
public sealed class WindowsCommandTests
{
    private static (CommandPermissions Permission, CommandBroker Broker) Create(string root)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.ScopedFiles, true); permission.SetFileRoot(root);
        return (permission, new CommandBroker(permission, new WindowsCommandBackend(permission)));
    }
    private static async Task<CommandResult> Approve(CommandBroker broker, CommandRequest request)
    {
        var preview = await broker.PrepareAsync(request);
        return await broker.ExecuteApprovedAsync(preview.Id);
    }
    [Fact] public async Task NativeCreateListCopyAndMoveVerifyOwnTemporaryFilesOnly()
    {
        using var workspace = new TemporaryWorkspace(); var (_, broker) = Create(workspace.Paths.Root); using var owner = broker;
        Assert.Equal(CommandStatus.Verified, (await Approve(broker, new CreateFolderCommand("destination"))).Status);
        var source = Path.Combine(workspace.Paths.Root, "source.txt"); await File.WriteAllTextAsync(source, "JX isolated integration content\n" + new string('a', 150000));
        var copy = await Approve(broker, new CopyFileCommand("source.txt", "destination\\copied.txt"));
        Assert.True(copy.Status == CommandStatus.Verified, copy.Status + ": " + copy.Summary); Assert.Equal(await File.ReadAllBytesAsync(source), await File.ReadAllBytesAsync(Path.Combine(workspace.Paths.Root, "destination", "copied.txt")));
        var move = await Approve(broker, new MoveFileCommand("destination\\copied.txt", "destination\\moved.txt"));
        Assert.True(move.Status == CommandStatus.Verified, move.Status + ": " + move.Summary); Assert.False(File.Exists(Path.Combine(workspace.Paths.Root, "destination", "copied.txt")));
        var list = await Approve(broker, new ListFolderCommand("destination", "moved"));
        Assert.Equal(CommandStatus.Verified, list.Status); Assert.Equal("moved.txt", Assert.Single(list.Files!).Name);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(workspace.Paths.Root, "destination"), ".jx-copy-*.tmp"));
    }
    [Theory] [InlineData("..\\escape.txt")] [InlineData("C:\\Windows\\win.ini")] [InlineData("\\\\server\\share\\test")]
    [InlineData("file.txt:stream")] [InlineData("CON.txt")] [InlineData("trailing. ")] [InlineData("a\\..\\b")]
    [InlineData("a//b")] [InlineData("a\\.\\b")] [InlineData("LPT1")] public async Task ScopedPathsRejectTraversalAliasesAndDevices(string path)
    {
        using var workspace = new TemporaryWorkspace(); var (_, broker) = Create(workspace.Paths.Root); using var owner = broker;
        Assert.Equal(CommandFailure.OutsideScope, (await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new CreateFolderCommand(path)))).Failure);
    }
    [Theory] [InlineData(false)] [InlineData(true)] public async Task ExistingDestinationIsNeverOverwritten(bool moving)
    {
        using var workspace = new TemporaryWorkspace(); var (_, broker) = Create(workspace.Paths.Root); using var owner = broker;
        await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "source"), "source");
        var preview = await broker.PrepareAsync(moving ? new MoveFileCommand("source", "destination") : new CopyFileCommand("source", "destination"));
        await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "destination"), "untouched");
        var result = await broker.ExecuteApprovedAsync(preview.Id);
        Assert.True(result.Status == CommandStatus.Rejected, result.Status + ": " + result.Summary); Assert.Equal("untouched", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "destination")));
        Assert.Equal("source", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "source"))); Assert.Empty(Directory.EnumerateFiles(workspace.Paths.Root, ".jx-copy-*.tmp"));
    }
    [Fact] public async Task SourceAndSelectedRootChangesInvalidateApproval()
    {
        using var workspace = new TemporaryWorkspace(); var (permission, broker) = Create(workspace.Paths.Root); using var owner = broker;
        await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "source"), "before");
        var preview = await broker.PrepareAsync(new CopyFileCommand("source", "copy"));
        await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "source"), "changed source length");
        Assert.Equal(CommandStatus.Rejected, (await broker.ExecuteApprovedAsync(preview.Id)).Status); Assert.False(File.Exists(Path.Combine(workspace.Paths.Root, "copy")));
        preview = await broker.PrepareAsync(new ListFolderCommand("")); permission.SetFileRoot(null);
        await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(preview.Id));
    }
    [Fact] public async Task ReparseRootAndDescendantsCannotEscapeSelectedFolder()
    {
        using var workspace = new TemporaryWorkspace(); var actual = Path.Combine(workspace.Paths.Root, "actual"); Directory.CreateDirectory(actual);
        var link = Path.Combine(workspace.Paths.Root, "link"); Directory.CreateSymbolicLink(link, actual);
        var (_, broker) = Create(workspace.Paths.Root); using var owner = broker;
        Assert.Equal(CommandFailure.OutsideScope, (await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new ListFolderCommand("link")))).Failure);
        var (_, linkedBroker) = Create(link); using var linkedOwner = linkedBroker;
        Assert.Equal(CommandFailure.OutsideScope, (await Assert.ThrowsAsync<CommandException>(() => linkedBroker.PrepareAsync(new CreateFolderCommand("not-created")))).Failure);
        Assert.False(Directory.Exists(Path.Combine(actual, "not-created")));
    }
    [Fact] public async Task ParentReplacementAndHardLinksCannotBroadenApprovedFileScope()
    {
        using var workspace = new TemporaryWorkspace();
        var selected = Path.Combine(workspace.Paths.Root, "selected"); Directory.CreateDirectory(selected);
        await File.WriteAllTextAsync(Path.Combine(selected, "source"), "original");
        var (_, broker) = Create(selected); using var owner = broker;
        var preview = await broker.PrepareAsync(new CopyFileCommand("source", "copy"));
        Directory.Move(selected, Path.Combine(workspace.Paths.Root, "original-selected")); Directory.CreateDirectory(selected);
        await File.WriteAllTextAsync(Path.Combine(selected, "source"), "replacement");
        Assert.Equal(CommandStatus.Rejected, (await broker.ExecuteApprovedAsync(preview.Id)).Status);
        Assert.False(File.Exists(Path.Combine(selected, "copy")));
        var outside = Path.Combine(workspace.Paths.Root, "outside"); await File.WriteAllTextAsync(outside, "outside selected folder");
        Assert.True(CreateHardLinkW(Path.Combine(selected, "linked"), outside, 0));
        Assert.Equal(CommandFailure.OutsideScope, (await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new CopyFileCommand("linked", "copy")))).Failure);
        Assert.Equal("outside selected folder", await File.ReadAllTextAsync(outside));
    }
    [Fact] public async Task FileAndListingBoundsFailWithoutPublishingDestination()
    {
        using var workspace = new TemporaryWorkspace(); var (_, broker) = Create(workspace.Paths.Root); using var owner = broker;
        var large = Path.Combine(workspace.Paths.Root, "large"); using (var file = File.Create(large)) file.SetLength(128L * 1024 * 1024 + 1);
        Assert.Equal(CommandFailure.LimitExceeded, (await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new CopyFileCommand("large", "not-published")))).Failure);
        Assert.False(File.Exists(Path.Combine(workspace.Paths.Root, "not-published")));
        Directory.CreateDirectory(Path.Combine(workspace.Paths.Root, "many"));
        for (var index = 0; index < 201; index++) await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "many", "entry" + index), "fixture");
        var result = await Approve(broker, new ListFolderCommand("many")); Assert.Equal(CommandStatus.Rejected, result.Status); Assert.Null(result.Files);
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, nint security);
    [Fact] public async Task RepeatedNativeTransfersRetainOwnedHandlesUntilVerification()
    {
        using var workspace = new TemporaryWorkspace();
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.ScopedFiles, true); permission.SetFileRoot(workspace.Paths.Root);
        var backend = new WindowsCommandBackend(permission);
        for (var index = 0; index < 20; index++)
        {
            await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Root, "source" + index), "isolated native transfer " + index);
            var copy = await backend.PrepareAsync(new CopyFileCommand("source" + index, "copy" + index), permission.Snapshot, CancellationToken.None);
            var copied = await backend.ExecuteAsync(copy, permission.Snapshot, CancellationToken.None);
            Assert.True(copied.Status == CommandStatus.Verified, copied.Status + ": " + copied.Summary);
            var move = await backend.PrepareAsync(new MoveFileCommand("copy" + index, "moved" + index), permission.Snapshot, CancellationToken.None);
            var moved = await backend.ExecuteAsync(move, permission.Snapshot, CancellationToken.None);
            Assert.True(moved.Status == CommandStatus.Verified, moved.Status + ": " + moved.Summary);
        }
    }
    [Fact] public async Task NativeInventoriesRequireCapabilityAndClipboardPreviewDoesNotReadText()
    {
        var permission = new CommandPermissions(); var backend = new WindowsCommandBackend(permission);
        await Assert.ThrowsAsync<CommandException>(() => backend.GetApplicationsAsync(CancellationToken.None));
        await Assert.ThrowsAsync<CommandException>(() => backend.GetAudioAsync(CancellationToken.None));
        permission.SetAllowed(CommandCapability.Clipboard, true); using var broker = new CommandBroker(permission, backend);
        var preview = await broker.PrepareAsync(new ReadClipboardCommand()); Assert.Contains("No clipboard text has been read", preview.Description);
        var result = await broker.ExecuteApprovedAsync(preview.Id); Assert.Equal(CommandStatus.Rejected, result.Status);
        Assert.Empty(result.Text);
    }
}
