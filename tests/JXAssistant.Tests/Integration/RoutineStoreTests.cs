using System.Collections.Immutable;
using System.Text;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;
using JXAssistant.Infrastructure.Routines;
using JXAssistant.Tests.Support;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Tests.Integration;

public sealed class RoutineStoreTests
{
    [Fact] public async Task BothStorageConsentsDefaultOffAndAreIndependent()
    {
        using var fixture = new RoutineFixture(); await fixture.Store.InitializeAsync(); Assert.Equal(new RoutineOptions(), fixture.Store.Options); Assert.Null(fixture.Store.BeginHistory());
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())));
        await fixture.Store.SetOptionsAsync(new(true, false)); Assert.NotNull(await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand()))); Assert.Null(fixture.Store.BeginHistory());
        await fixture.Store.SetOptionsAsync(new(false, true)); Assert.Empty(await fixture.Store.GetDefinitionsAsync()); Assert.NotNull(fixture.Store.BeginHistory());
    }
    [Fact] public async Task NamedDefinitionsRoundTripAndConflictOnStaleEditsOrDelete()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var draft = fixture.Draft(new WriteClipboardCommand("owned secret"));
        var first = await fixture.Store.SaveAsync(draft); Assert.Equal(1, first.Revision); var second = await fixture.Store.SaveAsync(first with { Name = "Focus mode" }); Assert.Equal(2, second.Revision);
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SaveAsync(first)); await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.DeleteAsync(first.Id, first.Revision));
        Assert.Equal("Focus mode", Assert.Single(await fixture.Store.GetDefinitionsAsync()).Name); await fixture.Store.DeleteAsync(second.Id, second.Revision); Assert.Empty(await fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task NamesTargetsAndClipboardPayloadAreNotPlaintextInDatabase()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var draft = fixture.Draft(new WriteClipboardCommand("private payload 57B213")) with { Name = "private routine F78B21" }; await fixture.Store.SaveAsync(draft);
        var bytes = await File.ReadAllBytesAsync(fixture.DatabasePath); var text = Encoding.UTF8.GetString(bytes); Assert.DoesNotContain("private payload", text); Assert.DoesNotContain("private routine", text);
        using var reopened = new SqliteRoutineStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock); await reopened.InitializeAsync(); Assert.Equal(draft.Actions[0], Assert.Single(await reopened.GetDefinitionsAsync()).Actions[0]);
    }
    [Fact] public async Task LongUnicodePayloadUsesBoundedProtectedChunks()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var text = string.Concat(Enumerable.Repeat("\uD83D\uDD12", 8000)); var draft = fixture.Draft(new WriteClipboardCommand(text), new WriteClipboardCommand(text)); await fixture.Store.SaveAsync(draft);
        Assert.All(fixture.Protector.PlaintextSizes, length => Assert.InRange(length, 1, 32768)); Assert.Equal(text, Assert.Single(await fixture.Store.GetDefinitionsAsync()).Actions[1].Text);
    }
    [Fact] public async Task TurningOffDefinitionsPurgesWithoutResurrectingOrChangingHistoryConsent()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Store.SetOptionsAsync(new(false, true));
        Assert.Empty(await fixture.Store.GetDefinitionsAsync()); Assert.True(fixture.Store.Options.SaveHistory); await fixture.Store.SetOptionsAsync(new(true, true)); Assert.Empty(await fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task TurningOffHistoryRevokesTicketsAndPurgesWithoutResurrection()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var ticket = fixture.Store.BeginHistory()!;
        await fixture.Store.SetOptionsAsync(new(true, false)); await fixture.Store.SetOptionsAsync(new(true, true)); Assert.False(await fixture.Store.RecordAsync(ticket, fixture.Runner.Current! with { Revision = 9 })); Assert.Empty(await fixture.Store.GetHistoryAsync());
    }
    [Fact] public async Task CrashRecoveryMarksDispatchedStepUncertainAndNeverExecutes()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand(), new ReadClipboardCommand())); var current = fixture.Runner.Current!;
        var dispatching = current with { Revision = 2, Phase = RoutinePhase.Executing, Steps = current.Steps.SetItem(0, current.Steps[0] with { Phase = RoutineStepPhase.Dispatching }) }; await fixture.Store.RecordAsync(fixture.Store.BeginHistory()!, dispatching);
        using var restarted = new SqliteRoutineStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock); await restarted.InitializeAsync(); var recovered = Assert.Single(await restarted.GetHistoryAsync());
        Assert.Equal(RoutinePhase.Interrupted, recovered.Phase); Assert.Equal(RoutineStepPhase.InterruptedAfterDispatch, recovered.Steps[0].Phase); Assert.Equal(RoutineStepPhase.Pending, recovered.Steps[1].Phase); Assert.Empty(fixture.Backend.Executed);
    }
    [Fact] public async Task CrashBeforeDispatchIsNotRecordedAsSuccessful()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Runner.PrepareNextAsync();
        using var restarted = new SqliteRoutineStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock); await restarted.InitializeAsync(); var recovered = Assert.Single(await restarted.GetHistoryAsync()); Assert.Equal(RoutinePhase.Interrupted, recovered.Phase); Assert.Equal(RoutineStepPhase.CanceledBeforeDispatch, recovered.Steps[0].Phase);
    }
    [Fact] public async Task ClearHistoryRevokesCurrentTicket()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var ticket = fixture.Store.BeginHistory()!; await fixture.Store.ClearHistoryAsync(); Assert.False(await fixture.Store.RecordAsync(ticket, fixture.Runner.Current! with { Revision = 2 })); Assert.Empty(await fixture.Store.GetHistoryAsync());
    }
    [Fact] public async Task RetentionPrunesFinishedHistoryButNotDefinitions()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); await fixture.Runner.CancelAsync(); fixture.Clock.Advance(TimeSpan.FromDays(31));
        Assert.Empty(await fixture.Store.GetHistoryAsync()); Assert.Single(await fixture.Store.GetDefinitionsAsync());
    }
    [Theory] [InlineData(0)] [InlineData(366)]
    public async Task InvalidRetentionDoesNotChangeConsent(int days)
    {
        using var fixture = new RoutineFixture(); await fixture.Store.InitializeAsync(); await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SetOptionsAsync(new(true, true, days))); Assert.Equal(new RoutineOptions(), fixture.Store.Options);
    }
    [Fact] public async Task ProtectedRecordIdentityCannotBeSwapped()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var first = await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())); var second = await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand()));
        await SqlAsync(fixture.DatabasePath, $"UPDATE routine_records SET payload=(SELECT payload FROM routine_records WHERE id='{first.Id:N}') WHERE id='{second.Id:N}';");
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task MetadataCannotOverrideProtectedRevision()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())); await SqlAsync(fixture.DatabasePath, "UPDATE routine_records SET revision=123;"); await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task FailedProtectionDoesNotOverwriteDefinitionOrExposeSecretException()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var saved = await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())); fixture.Protector.Fail = true;
        var error = await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SaveAsync(saved with { Name = "Sensitive attempted edit" })); Assert.DoesNotContain("synthetic secret", error.Message); fixture.Protector.Fail = false; Assert.Equal(saved.Name, Assert.Single(await fixture.Store.GetDefinitionsAsync()).Name);
    }
    [Fact] public async Task NewerSchemaIsNotResetOrDowngraded()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await SqlAsync(fixture.DatabasePath, "PRAGMA user_version=2;"); using var newer = new SqliteRoutineStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock); await Assert.ThrowsAsync<RoutineException>(() => newer.InitializeAsync()); Assert.False(newer.IsReady);
    }
    [Fact] public async Task FinalHistoryCannotBeRewrittenOrReopened()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Runner.StartAsync(fixture.Draft(new ReadClipboardCommand())); var ticket = fixture.Store.BeginHistory()!; await fixture.Runner.CancelAsync(); var final = fixture.Runner.Current!;
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.RecordAsync(ticket, final with { Revision = final.Revision + 1 }));
    }
    [Theory] [InlineData(-1)] [InlineData(16)] [InlineData(100)]
    public void InvalidActionKindIsRejected(int kind) => Assert.Throws<RoutineException>(() => new RoutineAction((CommandKind)kind).ToCommand());
    [Fact] public void UnusedFieldsCannotSmuggleExtraInstructions()
        => Assert.Throws<RoutineException>(() => new RoutineAction(CommandKind.ReadClipboard, Text: "run arbitrary shell").ToCommand());
    [Fact] public void MoreThanSixteenActionsAndInvalidUnicodeAreRejected()
    {
        using var fixture = new RoutineFixture(); Assert.Throws<RoutineException>(() => RoutineRules.Validate(fixture.Draft(Enumerable.Repeat<CommandRequest>(new ReadClipboardCommand(), 17).ToArray())));
        Assert.Throws<ArgumentException>(() => RoutineRules.Validate(fixture.Draft(new ReadClipboardCommand()) with { Name = "\uD800" }));
    }
    [Fact] public async Task DefinitionsAreBoundedWithoutSilentlyEvictingNamedWorkflows()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        for (var index = 0; index < 100; index++) await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand()) with { Name = $"Owned routine {index}" });
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand())));
        Assert.Equal(100, (await fixture.Store.GetDefinitionsAsync()).Count);
    }
    [Fact] public async Task OversizedUnicodeDefinitionHasNoPlaintextOrPartialFallback()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync();
        var text = string.Concat(Enumerable.Repeat("\uD83D\uDD12", 8000)); var draft = fixture.Draft(Enumerable.Repeat<CommandRequest>(new WriteClipboardCommand(text), 16).ToArray());
        await Assert.ThrowsAsync<RoutineException>(() => fixture.Store.SaveAsync(draft)); Assert.Empty(await fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task DifferentProtectorCannotOpenSavedDefinitions()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); await fixture.Store.SaveAsync(fixture.Draft(new ReadClipboardCommand()));
        using var other = new PersonalProtector(); using var unreadable = new SqliteRoutineStore(fixture.Workspace.Paths, other, fixture.Clock);
        await Assert.ThrowsAsync<RoutineException>(() => unreadable.InitializeAsync()); Assert.False(unreadable.IsReady);
        Assert.Single(await fixture.Store.GetDefinitionsAsync());
    }
    [Fact] public async Task HistoryRetainsAtMostTwoHundredRecordsAndDoesNotEvictActiveAttempt()
    {
        using var fixture = new RoutineFixture(); await fixture.EnableAsync(); var ticket = fixture.Store.BeginHistory()!;
        var firstId = Guid.Empty;
        for (var index = 0; index < 201; index++)
        {
            var now = fixture.Clock.Utc; var id = Guid.NewGuid(); if (index == 0) firstId = id;
            var run = new RoutineRun(id, 1, $"Owned history {index}", now, now, now, RoutinePhase.Canceled, 0, [new(CommandKind.ReadClipboard, RoutineStepPhase.CanceledBeforeDispatch)]);
            Assert.True(await fixture.Store.RecordAsync(ticket, run)); fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        }
        var history = await fixture.Store.GetHistoryAsync(); Assert.Equal(200, history.Count); Assert.DoesNotContain(history, item => item.Id == firstId);
        var active = new RoutineRun(Guid.NewGuid(), 1, "Active owned attempt", fixture.Clock.Utc, fixture.Clock.Utc, null, RoutinePhase.Reviewing, 0, [new(CommandKind.ReadClipboard, RoutineStepPhase.Pending)]);
        Assert.True(await fixture.Store.RecordAsync(ticket, active)); history = await fixture.Store.GetHistoryAsync(); Assert.Equal(200, history.Count); Assert.Contains(history, item => item.Id == active.Id && item.IsActive);
    }
    private static async Task SqlAsync(string path, string sql)
    { using var connection = new SqliteConnection($"Data Source={path};Pooling=False"); await connection.OpenAsync(); using var command = connection.CreateCommand(); command.CommandText = sql; await command.ExecuteNonQueryAsync(); }
}
