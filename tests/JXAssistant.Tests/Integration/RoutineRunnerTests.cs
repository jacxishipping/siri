using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class RoutineRunnerTests
{
    [Fact] public async Task OrderedStepsNeedSeparateLiveApprovalAndOnlyVerifiedStepsAdvance()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        var draft = fixture.Draft(new CreateFolderCommand("work"), new CopyFileCommand("brief.txt", "work/brief.txt"));
        fixture.Backend.Preparing = (request, token) => { if (request is CopyFileCommand) Assert.IsType<CreateFolderCommand>(Assert.Single(fixture.Backend.Executed)); return Task.CompletedTask; };
        await fixture.Runner.StartAsync(draft); Assert.Empty(fixture.Backend.Prepared); Assert.Empty(fixture.Backend.Executed);
        var first = await fixture.Runner.PrepareNextAsync(); Assert.Single(fixture.Backend.Prepared); Assert.Empty(fixture.Backend.Executed);
        await fixture.Runner.ApproveAsync(first!); Assert.Single(fixture.Backend.Executed); Assert.Equal(1, fixture.Runner.Current!.NextStep); Assert.True(fixture.Runner.Current.IsActive);
        var second = await fixture.Runner.PrepareNextAsync(); Assert.Equal(2, fixture.Backend.Prepared.Count);
        await fixture.Runner.ApproveAsync(second!); Assert.Equal(RoutinePhase.Completed, fixture.Runner.Current.Phase);
        var history = Assert.Single(await fixture.Store.GetHistoryAsync()); Assert.Equal(RoutinePhase.Completed, history.Phase); Assert.All(history.Steps, step => Assert.Equal(RoutineStepPhase.Verified, step.Phase));
        Assert.DoesNotContain("Transient secret output", System.Text.Json.JsonSerializer.Serialize(history));
    }
    [Fact] public async Task ReconstructedApprovalAndOldPreviewAreNotAuthority()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand()));
        var first = (await fixture.Runner.PrepareNextAsync())!;
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(first with { }));
        var second = (await fixture.Runner.PrepareNextAsync())!;
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(first));
        await Assert.ThrowsAsync<CommandException>(() => fixture.Broker.ExecuteApprovedAsync(first.Command.Id));
        await fixture.Runner.ApproveAsync(second); await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(second)); Assert.Single(fixture.Backend.Executed);
    }
    [Theory] [InlineData(CommandStatus.Unverified)] [InlineData(CommandStatus.Rejected)] [InlineData(CommandStatus.InterruptedAfterDispatch)] [InlineData(CommandStatus.CanceledBeforeDispatch)]
    public async Task NonverifiedResultStopsBeforePreparingAnotherAction(CommandStatus status)
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); fixture.Backend.Executing = (_, _) => Task.FromResult(new CommandResult(status, "Synthetic result"));
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand(), new ReadClipboardCommand()));
        await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!);
        Assert.False(fixture.Runner.Current!.IsActive); Assert.Equal(0, fixture.Runner.Current.NextStep);
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.PrepareNextAsync()); Assert.Single(fixture.Backend.Prepared); Assert.Single(fixture.Backend.Executed);
    }
    [Fact] public async Task MonotonicExpiryStillAppliesWhenWallClockMovesBackward()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand()));
        var approval = (await fixture.Runner.PrepareNextAsync())!; fixture.Clock.Advance(TimeSpan.FromMinutes(2), false); fixture.Clock.Utc -= TimeSpan.FromDays(1);
        var result = await fixture.Runner.ApproveAsync(approval); Assert.Equal(CommandStatus.Rejected, result.Status); Assert.Empty(fixture.Backend.Executed);
    }
    [Fact] public async Task PermissionChangeRevokesTheRunAndCannotBeLaunderedByReenable()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand()));
        var approval = (await fixture.Runner.PrepareNextAsync())!; fixture.Permissions.SetAllowed(CommandCapability.Clipboard, false); fixture.Permissions.SetAllowed(CommandCapability.Clipboard, true);
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(approval)); await fixture.Runner.CancelAsync(); Assert.Empty(fixture.Backend.Executed);
    }
    [Fact] public async Task CancellationDuringDispatchIsUncertainAndDoesNotRollbackEarlierSteps()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.Executing = async (_, token) => { if (fixture.Backend.Executed.Count == 1) return new(CommandStatus.Verified, "First verified"); dispatched.SetResult(); await Task.Delay(Timeout.Infinite, token); return new(CommandStatus.Verified, "Never reached"); };
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand(), new ReadClipboardCommand(), new ReadClipboardCommand()));
        await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!);
        var approval = (await fixture.Runner.PrepareNextAsync())!; var running = fixture.Runner.ApproveAsync(approval); await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5)); fixture.Runner.RequestStop();
        var result = await running; Assert.Equal(CommandStatus.InterruptedAfterDispatch, result.Status); Assert.Equal(2, fixture.Backend.Executed.Count);
        Assert.Equal(RoutineStepPhase.Verified, fixture.Runner.Current!.Steps[0].Phase); Assert.Equal(RoutineStepPhase.InterruptedAfterDispatch, fixture.Runner.Current.Steps[1].Phase); Assert.Equal(RoutineStepPhase.Pending, fixture.Runner.Current.Steps[2].Phase);
    }
    [Fact] public async Task CanceledPreviewDoesNotExecuteAndStartingAgainNeverReplaysAutomatically()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var definition = fixture.Draft(new ReadClipboardCommand()); await fixture.Runner.StartAsync(definition);
        var approval = (await fixture.Runner.PrepareNextAsync())!; await fixture.Runner.CancelAsync();
        await Assert.ThrowsAsync<CommandException>(() => fixture.Broker.ExecuteApprovedAsync(approval.Command.Id));
        await fixture.Runner.StartAsync(definition); Assert.Empty(fixture.Backend.Executed); Assert.Null(fixture.Runner.Approval);
    }
    [Fact] public async Task DispatchIntentIsDurableBeforeBackendReceivesTheAction()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        fixture.Backend.Executing = async (_, _) => { var run = Assert.Single(await fixture.Store.GetHistoryAsync()); Assert.Equal(RoutinePhase.Executing, run.Phase); Assert.Equal(RoutineStepPhase.Dispatching, run.Steps[0].Phase); return new(CommandStatus.Verified, "Verified"); };
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!);
    }
    [Fact] public async Task FailedPreDispatchJournalPreventsAnyNativeDispatch()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var approval = (await fixture.Runner.PrepareNextAsync())!;
        fixture.Spy.FailWrites = true; await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(approval)); Assert.Empty(fixture.Backend.Executed); Assert.False(fixture.Runner.Current!.IsActive); Assert.NotEmpty(fixture.Runner.HistoryWarning);
    }
    [Fact] public async Task OptedOutHistoryDoesNotBackfillWhenEnabledDuringARun()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(history: false); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Store.SetOptionsAsync(new(true, true));
        await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!); Assert.Empty(await fixture.Store.GetHistoryAsync());
    }
    [Fact] public async Task HistoryRevocationBetweenPreviewAndApprovalStopsBeforeDispatch()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var approval = (await fixture.Runner.PrepareNextAsync())!;
        await fixture.Store.SetOptionsAsync(new(true, false)); await fixture.Store.SetOptionsAsync(new(true, true));
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.ApproveAsync(approval)); Assert.Empty(fixture.Backend.Executed); Assert.Empty(await fixture.Store.GetHistoryAsync());
    }
    [Fact] public async Task RunCanBeUsedWithoutPersistingEitherDefinitionsOrHistory()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(false, false); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!);
        Assert.Equal(RoutinePhase.Completed, fixture.Runner.Current!.Phase); Assert.Empty(await fixture.Store.GetDefinitionsAsync()); Assert.Empty(await fixture.Store.GetHistoryAsync());
    }
    [Fact] public async Task BackendExceptionAfterDispatchIsUnverifiedNotRetried()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); fixture.Backend.Executing = (_, _) => throw new IOException("sensitive synthetic exception");
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand(), new ReadClipboardCommand())); var result = await fixture.Runner.ApproveAsync((await fixture.Runner.PrepareNextAsync())!);
        Assert.Equal(CommandStatus.Unverified, result.Status); Assert.DoesNotContain("sensitive", result.Summary); Assert.Single(fixture.Backend.Executed);
    }
    [Fact] public async Task CancelAsyncWaitsForActiveDispatchInsteadOfFailingBusy()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.Executing = async (_, token) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return new(CommandStatus.Verified, "Never reached"); };
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand()));
        var approval = (await fixture.Runner.PrepareNextAsync())!; var execution = fixture.Runner.ApproveAsync(approval);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); var stopping = fixture.Runner.CancelAsync();
        await Task.WhenAll(execution, stopping); Assert.Equal(RoutinePhase.Canceled, fixture.Runner.Current!.Phase);
        Assert.Equal(RoutineStepPhase.InterruptedAfterDispatch, fixture.Runner.Current.Steps[0].Phase); Assert.Single(fixture.Backend.Executed);
    }
    [Fact] public async Task ConcurrentOperationIsRejectedWithoutStealingApproval()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.Preparing = async (_, token) => { entered.SetResult(); await release.Task.WaitAsync(token); };
        await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var preparing = fixture.Runner.PrepareNextAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Runner.PrepareNextAsync()); fixture.Runner.RequestStop(); release.TrySetResult(); Assert.Null(await preparing); Assert.Empty(fixture.Backend.Executed);
    }
}
