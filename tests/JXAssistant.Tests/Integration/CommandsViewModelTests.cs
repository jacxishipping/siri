using JXAssistant.App.ViewModels;
using JXAssistant.Core.Commands;

namespace JXAssistant.Tests.Integration;

public sealed class CommandsViewModelTests
{
    private sealed record State : CommandState;
    private sealed class Native : ICommandBackend, ICommandInventory
    {
        public int Inventories, Previews, Executions;
        public Func<CancellationToken, Task>? Preparing, Running;
        public Task<IReadOnlyList<ApplicationChoice>> GetApplicationsAsync(CancellationToken token)
        { Inventories++; return Task.FromResult<IReadOnlyList<ApplicationChoice>>([new("app-id", "Test app", "test.exe", false)]); }
        public Task<IReadOnlyList<AudioChoice>> GetAudioAsync(CancellationToken token)
        { Inventories++; return Task.FromResult<IReadOnlyList<AudioChoice>>([new("device-id", "Test output", 25, false)]); }
        public async Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
        { Previews++; if (Preparing is not null) await Preparing(token); return new(request, "Exact preview", "Test-only backend", new State()); }
        public async Task<CommandResult> ExecuteAsync(PreparedCommand command, PermissionSnapshot permission, CancellationToken token)
        { Executions++; if (Running is not null) await Running(token); return new(CommandStatus.Verified, "Test only", "session-only clipboard fixture"); }
    }
    [Fact] public async Task ConstructionAndGrantingPermissionsNeverProbeOrExecute()
    {
        var permission = new CommandPermissions(); var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        Assert.False(model.AllowApplications); Assert.False(model.AllowAudio); Assert.False(model.AllowClipboard); Assert.False(model.AllowFiles); Assert.False(model.CanPreview);
        model.AllowApplications = true; model.AllowAudio = true;
        Assert.Equal(0, native.Inventories); Assert.Equal(0, native.Executions);
        await model.RefreshInventoryAsync(CancellationToken.None); Assert.Equal(2, native.Inventories);
        Assert.Null(model.SelectedApplication); Assert.Null(model.SelectedAudio); Assert.False(model.CanPreview);
        model.SelectedApplication = model.Applications.Single(); Assert.True(model.CanPreview);
    }
    [Fact] public async Task NoConfirmationOrWrongIdCannotExecuteAndEditingInvalidatesPreview()
    {
        var permission = new CommandPermissions(); var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        model.AllowClipboard = true; model.ActionIndex = 4; model.ClipboardText = "intended";
        await model.PrepareAsync(CancellationToken.None); var preview = Assert.IsType<CommandPreview>(model.Preview);
        Assert.Equal(0, native.Executions); await model.ExecuteApprovedAsync(Guid.NewGuid(), CancellationToken.None); Assert.Equal(0, native.Executions);
        model.ClipboardText = "changed"; Assert.Null(model.Preview);
        await model.ExecuteApprovedAsync(preview.Id, CancellationToken.None); Assert.Equal(0, native.Executions);
        await model.PrepareAsync(CancellationToken.None); await model.ExecuteApprovedAsync(model.Preview!.Id, CancellationToken.None);
        Assert.Equal(1, native.Executions); Assert.Null(model.Preview); Assert.Contains("session-only", model.Output);
        model.ClearOutput(); Assert.Empty(model.Output);
    }
    [Fact] public async Task FileRootDoesNotGrantCapabilityAndIsSessionOnly()
    {
        var permission = new CommandPermissions(); var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        model.ActionIndex = 5; model.SetFileRoot(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "not-read")));
        Assert.Null(permission.Snapshot.FileRoot); Assert.False(model.CanPreview);
        model.AllowFiles = true; Assert.False(model.CanPreview); model.SetFileRoot(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "not-read")));
        Assert.True(model.CanPreview); await model.PrepareAsync(CancellationToken.None); Assert.NotNull(model.Preview);
        model.AllowFiles = false; Assert.Null(model.Preview); Assert.False(model.CanPreview); Assert.Equal(0, native.Executions);
        Assert.Equal(CommandCapability.None, new CommandPermissions().Snapshot.Allowed); Assert.Null(new CommandPermissions().Snapshot.FileRoot);
    }
    [Fact] public async Task CancelDuringPreparationNeverPublishesALateApproval()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var permission = new CommandPermissions(); var native = new Native { Preparing = async _ => { started.SetResult(); await release.Task; } };
        using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        model.AllowClipboard = true; model.ActionIndex = 3;
        var run = model.PrepareAsync(CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); Assert.False(model.WhenIdle.IsCompleted);
        model.Cancel(); release.SetResult(); await run; await model.WhenIdle;
        Assert.Null(model.Preview); Assert.False(model.IsBusy); Assert.Equal(0, native.Executions);
    }
    [Theory] [InlineData(true)] [InlineData(false)] public async Task StopOrRevocationSuppressesLateSensitiveResults(bool revoke)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var permission = new CommandPermissions(); var native = new Native { Running = async _ => { started.SetResult(); await release.Task; } };
        using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        model.AllowClipboard = true; model.ActionIndex = 3; await model.PrepareAsync(CancellationToken.None);
        var run = model.ExecuteApprovedAsync(model.Preview!.Id, CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (revoke) model.AllowClipboard = false; else model.Cancel();
        Assert.False(model.WhenIdle.IsCompleted); release.SetResult(); await run; await model.WhenIdle;
        Assert.Empty(model.Output); Assert.Null(model.Preview); Assert.Contains("already have changed", model.Status);
    }
    [Fact] public async Task RefreshOnlyTouchesEnabledInventoriesAndClearsSelectionsOnRevocation()
    {
        var permission = new CommandPermissions(); var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        await model.RefreshInventoryAsync(CancellationToken.None); Assert.Equal(0, native.Inventories);
        model.AllowAudio = true; await model.RefreshInventoryAsync(CancellationToken.None); Assert.Equal(1, native.Inventories); Assert.Empty(model.Applications);
        model.ActionIndex = 1; model.SelectedAudio = model.AudioOutputs.Single(); await model.PrepareAsync(CancellationToken.None); Assert.NotNull(model.Preview);
        model.AllowAudio = false; Assert.Empty(model.AudioOutputs); Assert.Null(model.SelectedAudio); Assert.Null(model.Preview);
    }
}
