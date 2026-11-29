using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;

namespace JXAssistant.Tests.Integration;

public sealed class CommandSuggestionReviewTests
{
    private sealed record State : CommandState;
    private sealed class Native : ICommandBackend, ICommandInventory
    {
        public int Previews, Executions, Inventories;
        public bool Ambiguous;
        public Task? InventoryWait, ExecutionWait;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CommandRequest? LastRequest;
        public async Task<IReadOnlyList<ApplicationChoice>> GetApplicationsAsync(CancellationToken token)
        {
            Inventories++; Entered.TrySetResult(); if (InventoryWait is not null) await InventoryWait;
            return Ambiguous ? [new("one", "Fixture", "one.exe", false), new("two", "Fixture", "two.exe", false)] : [new("one", "Fixture", "one.exe", false)];
        }
        public Task<IReadOnlyList<AudioChoice>> GetAudioAsync(CancellationToken token)
        { Inventories++; return Task.FromResult<IReadOnlyList<AudioChoice>>([new("output", "Fixture output", 50, false)]); }
        public Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
        { Previews++; LastRequest = request; return Task.FromResult(new PreparedCommand(request, "Native preview", "Exact fixture target", new State())); }
        public async Task<CommandResult> ExecuteAsync(PreparedCommand prepared, PermissionSnapshot permission, CancellationToken token)
        {
            Executions++; Entered.TrySetResult(); if (ExecutionWait is not null) await ExecutionWait;
            return new(CommandStatus.Verified, "Fixture verified", "private local result - never upload");
        }
    }
    private static CommandSuggestion Suggestion(CommandPermissions permission, CommandDraft draft, CancellationToken token = default)
        => new(Guid.NewGuid(), CommandSuggestions.Describe(draft), draft, "Original fixture request", permission.Snapshot.Version, DateTimeOffset.UtcNow.AddMinutes(5), token);

    [Fact] public async Task ImportOnlyPopulatesInputsAndRequiresBothNativePreviewAndSeparateApproval()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new DirectCommandDraft(new WriteClipboardCommand("intended text"))), CancellationToken.None);
        Assert.True(model.HasImportedSuggestion); Assert.Equal("Original fixture request", model.ImportedUserRequest);
        Assert.Equal("intended text", model.ClipboardText); Assert.Equal(0, native.Inventories); Assert.Equal(0, native.Previews); Assert.Equal(0, native.Executions);
        Assert.Null(model.Preview); await model.ExecuteApprovedAsync(Guid.NewGuid(), CancellationToken.None); Assert.Equal(0, native.Executions);
        await model.PrepareAsync(CancellationToken.None); Assert.Equal(1, native.Previews); Assert.Equal(0, native.Executions);
        await model.ExecuteApprovedAsync(model.Preview!.Id, CancellationToken.None); Assert.Equal(1, native.Executions);
        Assert.Contains("private local", model.Output); Assert.True(model.HasImportedSuggestion);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ApplicationNamesResolveOnlyToUniqueExactNativeMatches(bool ambiguous)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Applications, true);
        var native = new Native { Ambiguous = ambiguous }; using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new ApplicationCommandDraft("Fixture")), CancellationToken.None);
        Assert.Equal(!ambiguous, model.SelectedApplication is not null); Assert.Equal(!ambiguous, model.CanPreview);
        Assert.Equal(0, native.Previews); Assert.Equal(0, native.Executions);
        model.DiscardImportedSuggestion();
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new ApplicationCommandDraft("Fixt")), CancellationToken.None);
        Assert.Null(model.SelectedApplication); Assert.False(model.CanPreview);
    }

    [Fact] public async Task AudioTargetMustBeSelectedLocallyEvenIfOnlyOneExists()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Audio, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new VolumeCommandDraft(30)), CancellationToken.None);
        Assert.Single(model.AudioOutputs); Assert.Null(model.SelectedAudio); Assert.False(model.CanPreview); Assert.Equal(30, model.VolumePercent);
        model.SelectedAudio = model.AudioOutputs[0]; await model.PrepareAsync(CancellationToken.None);
        Assert.Equal(new SetVolumeCommand("output", 30), native.LastRequest); Assert.Equal(0, native.Executions);
    }

    [Theory] [InlineData("expired")] [InlineData("permission")] [InlineData("canceled")]
    public async Task InvalidSourcesCannotImportOrPrepare(string reason)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        using var source = new CancellationTokenSource(); var suggestion = Suggestion(permission, new DirectCommandDraft(new ReadClipboardCommand()), source.Token);
        if (reason == "expired") suggestion = suggestion with { ExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(-1) };
        if (reason == "permission") permission.SetAllowed(CommandCapability.Clipboard, false);
        if (reason == "canceled") source.Cancel();
        await model.ImportCommandSuggestionAsync(suggestion, CancellationToken.None);
        Assert.False(model.HasImportedSuggestion); Assert.Null(model.Preview); Assert.Equal(0, native.Previews); Assert.Equal(0, native.Executions);
    }

    [Fact] public async Task RevocationInvalidatesAPreviewAndCannotBeLaunderedByEditing()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        using var source = new CancellationTokenSource();
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new DirectCommandDraft(new WriteClipboardCommand("first")), source.Token), CancellationToken.None);
        await model.PrepareAsync(CancellationToken.None); var first = model.Preview!;
        model.ClipboardText = "edited"; Assert.Null(model.Preview); Assert.True(model.HasImportedSuggestion);
        await model.PrepareAsync(CancellationToken.None); var second = model.Preview!;
        source.Cancel(); await model.ExecuteApprovedAsync(second.Id, CancellationToken.None);
        Assert.Equal(0, native.Executions); Assert.False(model.CanApprove);
        await Task.Yield(); model.Stop(); Assert.Empty(model.ClipboardText); Assert.False(model.HasImportedSuggestion);
        await model.ExecuteApprovedAsync(first.Id, CancellationToken.None); Assert.Equal(0, native.Executions);
    }

    [Fact] public async Task RevokedLateInventoryCannotPopulateTargets()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Applications, true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new Native { InventoryWait = release.Task }; using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        using var source = new CancellationTokenSource();
        var importing = model.ImportCommandSuggestionAsync(Suggestion(permission, new ApplicationCommandDraft("Fixture"), source.Token), CancellationToken.None);
        await native.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); source.Cancel(); release.TrySetResult(); await importing;
        Assert.Empty(model.Applications); Assert.Null(model.SelectedApplication); Assert.Null(model.Preview); Assert.Equal(0, native.Executions);
    }

    [Fact] public async Task RevokedLateExecutionCannotDisplayOrReuseItsPrivateOutput()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new Native { ExecutionWait = release.Task }; using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        using var source = new CancellationTokenSource();
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new DirectCommandDraft(new ReadClipboardCommand()), source.Token), CancellationToken.None);
        await model.PrepareAsync(CancellationToken.None); var running = model.ExecuteApprovedAsync(model.Preview!.Id, CancellationToken.None);
        await native.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); source.Cancel(); release.TrySetResult(); await running;
        Assert.Empty(model.Output); Assert.Empty(model.Files); Assert.Null(model.Preview); Assert.Equal(1, native.Executions);
        Assert.Contains("Windows", model.Status);
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<Action> pending = new();
        public override void Post(SendOrPostCallback callback, object? state) => pending.Enqueue(() => callback(state));
        public void Drain() { while (pending.TryDequeue(out var callback)) callback(); }
    }

    [Fact] public async Task QueuedRevocationBlocksApprovalBeforeUiCleanupAndCannotCancelLaterManualWork()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native);
        var queued = new QueuedContext(); var previous = SynchronizationContext.Current;
        CommandsViewModel model;
        try { SynchronizationContext.SetSynchronizationContext(queued); model = new(permission, broker, native); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        using (model)
        using (var source = new CancellationTokenSource())
        {
            await model.ImportCommandSuggestionAsync(Suggestion(permission, new DirectCommandDraft(new ReadClipboardCommand()), source.Token), CancellationToken.None);
            await model.PrepareAsync(CancellationToken.None); var old = model.Preview!;
            source.Cancel(); Assert.True(model.HasImportedSuggestion); Assert.False(model.CanApprove);
            await model.ExecuteApprovedAsync(old.Id, CancellationToken.None); Assert.Equal(0, native.Executions); Assert.Null(model.Preview);
            model.ActionIndex = 4; model.ClipboardText = "fresh manual"; await model.PrepareAsync(CancellationToken.None);
            var current = model.Preview; queued.Drain(); Assert.Same(current, model.Preview); Assert.True(model.CanApprove);
        }
    }

    [Fact] public async Task ApprovedApplicationVerificationIsIdentifiedButGlobalStopStillCancelsIt()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Applications, true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new Native { ExecutionWait = release.Task }; using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new ApplicationCommandDraft("Fixture")), CancellationToken.None);
        Assert.False(model.IsApprovedApplicationLaunchRunning);
        await model.PrepareAsync(CancellationToken.None); var running = model.ExecuteApprovedAsync(model.Preview!.Id, CancellationToken.None);
        Assert.True(model.IsApprovedApplicationLaunchRunning); model.Stop(); release.TrySetResult(); await running;
        Assert.False(model.IsApprovedApplicationLaunchRunning); Assert.Empty(model.Output); Assert.Equal(1, native.Executions);
    }

    [Fact] public async Task OldRevocationCannotCancelANewManualPreview()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var native = new Native(); using var broker = new CommandBroker(permission, native); using var model = new CommandsViewModel(permission, broker, native);
        using var source = new CancellationTokenSource();
        await model.ImportCommandSuggestionAsync(Suggestion(permission, new DirectCommandDraft(new ReadClipboardCommand()), source.Token), CancellationToken.None);
        model.DiscardImportedSuggestion(); model.ActionIndex = 4; model.ClipboardText = "manual";
        await model.PrepareAsync(CancellationToken.None); var preview = model.Preview;
        source.Cancel(); await Task.Yield(); Assert.Same(preview, model.Preview); Assert.True(model.CanApprove);
    }
}
