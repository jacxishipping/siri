using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class RoutineViewModelTests
{
    private sealed class Inventory : ICommandInventory
    {
        public Task<IReadOnlyList<ApplicationChoice>> GetApplicationsAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationChoice>>([]);
        public Task<IReadOnlyList<AudioChoice>> GetAudioAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<AudioChoice>>([]);
    }
    [Fact] public async Task DraftCompositionReorderingAndRemovalNeverCallNativeBackend()
    {
        using var fixture = new RoutineFixture(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "Start work";
        Assert.True(model.AddAction(new ReadClipboardCommand())); Assert.True(model.AddAction(new LaunchApplicationCommand("owned-app"))); model.MoveAction(-1);
        Assert.Equal(CommandKind.LaunchApplication, model.Actions[0].Kind); model.RemoveAction(); Assert.Single(model.Actions); Assert.Empty(fixture.Backend.Prepared); Assert.Empty(fixture.Backend.Executed); Assert.False(model.CanSave); Assert.True(model.CanStart);
    }
    [Fact] public async Task ActiveRunIsAnImmutableSnapshotAndEveryActionHasItsOwnPreview()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "Focus mode"; model.AddAction(new ReadClipboardCommand()); model.AddAction(new ReadClipboardCommand()); await model.StartAsync();
        model.Name = "Changed"; Assert.Equal("Focus mode", model.Name); Assert.False(model.AddAction(new ReadClipboardCommand())); Assert.False(model.CanEdit);
        await model.PrepareAsync(); var approval = model.Approval!; await model.ApproveAsync(approval with { }); Assert.Empty(fixture.Backend.Executed); await model.ApproveAsync(approval); Assert.Single(fixture.Backend.Executed); Assert.False(model.CanApprove); Assert.True(model.CanPrepare); await model.StopAsync();
        Assert.False(model.CanStop); Assert.Contains("cancellation is not rollback", model.Status);
    }
    [Fact] public async Task OptedInSaveLoadEditAndDeleteAreRealStoreOperations()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "Start work"; model.AddAction(new ReadClipboardCommand()); await model.SaveAsync(); Assert.Single(model.Definitions);
        model.NewDraft(); model.SelectDefinition(model.Definitions[0]); Assert.Equal("Start work", model.Name); model.Name = "Focus mode"; await model.SaveAsync(); Assert.Equal("Focus mode", Assert.Single(await fixture.Store.GetDefinitionsAsync()).Name); await model.DeleteAsync(); Assert.Empty(model.Definitions); Assert.Single(model.Actions);
    }
    [Fact] public async Task InvalidNameIsHandledWithoutEscapingAsyncUiHandler()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "\uD800"; model.AddAction(new ReadClipboardCommand()); await model.SaveAsync(); Assert.Contains("Check the routine", model.Status); Assert.Empty(await fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task StopDuringDispatchWaitsForResultAndKeepsHonestOutcome()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "Stop test"; model.AddAction(new ReadClipboardCommand());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); fixture.Backend.Executing = async (_, token) => { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return new(CommandStatus.Verified, "never"); };
        await model.StartAsync(); await model.PrepareAsync(); var execution = model.ApproveAsync(model.Approval!); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); var stop = model.StopAsync(); await Task.WhenAll(execution, stop);
        Assert.True(model.IsIdle); Assert.Contains("InterruptedAfterDispatch", model.RunSteps); Assert.Contains("may already have changed", model.Output); Assert.Equal(RoutinePhase.Canceled, Assert.Single(model.History).Phase);
    }
    [Fact] public async Task PrivacyFailureKeepsPersistentWarningAndDoesNotPretendOffWasSaved()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync();
        File.Move(fixture.DatabasePath, fixture.DatabasePath + ".owned-backup"); Directory.CreateDirectory(fixture.DatabasePath);
        await model.UpdateOptionsAsync(new(false, false)); Assert.True(model.Options.SaveHistory); Assert.NotEmpty(model.PrivacyWarning); model.NewDraft(); Assert.NotEmpty(model.PrivacyWarning);
    }
    [Fact] public async Task ClearingDisplayedOutputDoesNotRewriteSavedHistory()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var model = new RoutineViewModel(fixture.Store, fixture.Runner, fixture.Clock); await model.InitializeAsync(); model.Name = "Read owned clipboard"; model.AddAction(new ReadClipboardCommand()); await model.StartAsync(); await model.PrepareAsync(); await model.ApproveAsync(model.Approval!);
        Assert.Contains("Transient secret", model.Output); model.ClearOutput(); Assert.Empty(model.Output); Assert.Equal(RoutinePhase.Completed, Assert.Single(model.History).Phase); Assert.DoesNotContain("Transient", model.HistoryDetails);
    }
    [Fact] public async Task ManualCommandTransferCapturesTypedInputsButNeverBackendStateOrApproval()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var commands = new CommandsViewModel(fixture.Permissions, fixture.Broker, new Inventory()) { ActionIndex = 4, ClipboardText = "Intended manual text" };
        var captured = Assert.IsType<WriteClipboardCommand>(commands.CaptureRoutineAction()); Assert.Equal("Intended manual text", captured.Text); Assert.Empty(fixture.Backend.Prepared); Assert.Empty(fixture.Backend.Executed);
        fixture.Permissions.SetAllowed(CommandCapability.Clipboard, false); Assert.Throws<CommandException>(() => commands.CaptureRoutineAction());
    }
    [Fact] public async Task AiOriginDraftCannotBeLaunderedThroughRoutineComposition()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); using var commands = new CommandsViewModel(fixture.Permissions, fixture.Broker, new Inventory()); var draft = new DirectCommandDraft(new WriteClipboardCommand("AI text"));
        await commands.ImportCommandSuggestionAsync(new(Guid.NewGuid(), CommandSuggestions.Describe(draft), draft, "Original request", fixture.Permissions.Snapshot.Version, DateTimeOffset.UtcNow.AddMinutes(5), CancellationToken.None), CancellationToken.None);
        commands.ClipboardText = "Edited AI text"; Assert.True(commands.HasImportedSuggestion); Assert.Throws<CommandException>(() => commands.CaptureRoutineAction()); Assert.Empty(fixture.Backend.Executed);
    }
    [Theory] [InlineData(CommandKind.LaunchApplication)] [InlineData(CommandKind.SetVolume)] [InlineData(CommandKind.SetMute)] [InlineData(CommandKind.ReadClipboard)] [InlineData(CommandKind.WriteClipboard)] [InlineData(CommandKind.ListFolder)] [InlineData(CommandKind.CreateFolder)] [InlineData(CommandKind.CopyFile)] [InlineData(CommandKind.MoveFile)]
    public void SupportedTypedActionsRoundTripWithoutShellOrExtraFields(CommandKind kind)
    {
        CommandRequest request = kind switch
        {
            CommandKind.LaunchApplication => new LaunchApplicationCommand("app-id"), CommandKind.SetVolume => new SetVolumeCommand("output-id", 20), CommandKind.SetMute => new SetMuteCommand("output-id", true),
            CommandKind.ReadClipboard => new ReadClipboardCommand(), CommandKind.WriteClipboard => new WriteClipboardCommand("exact text"), CommandKind.ListFolder => new ListFolderCommand("folder", "report"),
            CommandKind.CreateFolder => new CreateFolderCommand("new-folder"), CommandKind.CopyFile => new CopyFileCommand("a.txt", "b.txt"), _ => new MoveFileCommand("a.txt", "b.txt")
        };
        Assert.Equal(request, RoutineAction.FromCommand(request).ToCommand());
    }
}
