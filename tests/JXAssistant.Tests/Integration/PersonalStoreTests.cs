using System.Text;
using System.Text.Json;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;
using JXAssistant.Tests.Support;
using JXAssistant.Windows;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Tests.Integration;

public sealed class PersonalStoreTests : IDisposable
{
    private readonly PersonalFixture fixture = new();
    public void Dispose() => fixture.Dispose();
    private SqlitePersonalStore Store => fixture.Store;
    private async Task Enable(bool history = true, bool memory = true)
    { await Store.InitializeAsync(); await Store.SetOptionsAsync(new(history, memory)); }
    private void Sql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.DatabasePath, Pooling = false }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    [Fact] public async Task DefaultsNeverPersistOrBackfillWithoutPriorConsent()
    {
        await Store.InitializeAsync(); Assert.Equal(new(), Store.Options); Assert.Null(Store.BeginHistory());
        var before = Store.BeginHistory(); await Store.SetOptionsAsync(new(true, false));
        Assert.False(await Store.RecordTurnAsync(before, "earlier prompt", "earlier answer"));
        Assert.Empty(await Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task ConsentAndProtectedRecordsSurviveReopeningWithoutCleartextContent()
    {
        await Enable();
        var saved = await Store.SaveMemoryAsync(null, 0, "private-title-marker", "private-note-marker");
        Assert.True(await Store.RecordTurnAsync(Store.BeginHistory(), "private-prompt-marker", "private-answer-marker"));
        var disk = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(fixture.DatabasePath));
        foreach (var secret in new[] { saved.Title, saved.Text, "private-prompt-marker", "private-answer-marker" }) Assert.DoesNotContain(secret, disk);
        using var reopened = new SqlitePersonalStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock);
        await reopened.InitializeAsync(); Assert.Equal(Store.Options, reopened.Options);
        Assert.Equal(saved, await reopened.ReadAsync(saved.Id));
        Assert.Single(await reopened.SearchAsync(PersonalKind.History, "ANSWER-MARKER"));
        Assert.False(File.Exists(fixture.DatabasePath + "-wal"));
    }
    [Fact] public async Task TurningOffPurgesOnlyThatKindAndInvalidatesOldTicketsEvenAfterReenable()
    {
        await Enable(); var ticket = Store.BeginHistory();
        await Store.RecordTurnAsync(ticket, "prompt", "answer"); var note = await Store.SaveMemoryAsync(null, 0, "title", "note");
        await Store.SetOptionsAsync(Store.Options with { HistoryEnabled = false });
        Assert.Empty(await Store.SearchAsync(PersonalKind.History, "")); Assert.NotNull(await Store.ReadAsync(note.Id));
        await Store.SetOptionsAsync(Store.Options with { HistoryEnabled = true });
        Assert.False(await Store.RecordTurnAsync(ticket, "late prompt", "late answer"));
        Assert.Empty(await Store.SearchAsync(PersonalKind.History, ""));
        Assert.True(await Store.RecordTurnAsync(Store.BeginHistory(), "new prompt", "new answer"));
    }
    [Fact] public async Task StoreTicketsCannotBeReusedInAnotherStoreInstance()
    {
        await Enable(); using var other = new PersonalFixture(); await other.Store.InitializeAsync(); await other.Store.SetOptionsAsync(new(true, true));
        Assert.False(await other.Store.RecordTurnAsync(Store.BeginHistory(), "prompt", "answer"));
    }
    [Fact] public async Task MemoryRequiresExplicitConsentAndDisablingDeletesItsRecords()
    {
        await Store.InitializeAsync(); await Assert.ThrowsAsync<PersonalDataException>(() => Store.SaveMemoryAsync(null, 0, "title", "note"));
        await Store.SetOptionsAsync(new(false, true)); var saved = await Store.SaveMemoryAsync(null, 0, "title", "note");
        await Store.SetOptionsAsync(new()); Assert.Null(await Store.ReadAsync(saved.Id));
        await Store.SetOptionsAsync(new(false, true)); Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, ""));
    }
    [Fact] public async Task NotesHaveOptimisticRevisionsAndCannotRewriteHistory()
    {
        await Enable(); var first = await Store.SaveMemoryAsync(null, 0, "title", "first");
        var second = await Store.SaveMemoryAsync(first.Id, first.Revision, "title edited", "second");
        Assert.Equal(2, second.Revision); Assert.Equal(first.CreatedUtc, second.CreatedUtc);
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.SaveMemoryAsync(first.Id, 1, "stale", "stale"));
        await Store.RecordTurnAsync(Store.BeginHistory(), "prompt", "answer"); var history = Assert.Single(await Store.SearchAsync(PersonalKind.History, ""));
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.SaveMemoryAsync(history.Id, 1, "bad", "bad"));
        Assert.Equal("second", (await Store.ReadAsync(first.Id))!.Text);
    }
    [Fact] public async Task RetentionUsesOriginalAgeNotEditsAndPrunesWithoutSearching()
    {
        await Enable(); var first = await Store.SaveMemoryAsync(null, 0, "title", "first");
        fixture.Clock.Utc = fixture.Clock.Utc.AddDays(29); await Store.SaveMemoryAsync(first.Id, first.Revision, "edited", "recently edited");
        fixture.Clock.Utc = fixture.Clock.Utc.AddDays(1); await Store.PruneAsync();
        Assert.Null(await Store.ReadAsync(first.Id)); Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, ""));
    }
    [Fact] public async Task ShorteningRetentionImmediatelyPurgesBothKindsAndReopenPrunesExpiredData()
    {
        await Enable(); await Store.SaveMemoryAsync(null, 0, "title", "note"); await Store.RecordTurnAsync(Store.BeginHistory(), "prompt", "answer");
        fixture.Clock.Utc = fixture.Clock.Utc.AddDays(5); await Store.SetOptionsAsync(new(true, true, 3));
        Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, "")); Assert.Empty(await Store.SearchAsync(PersonalKind.History, ""));
        await Store.SaveMemoryAsync(null, 0, "new", "new note"); fixture.Clock.Utc = fixture.Clock.Utc.AddDays(3);
        using var reopened = new SqlitePersonalStore(fixture.Workspace.Paths, fixture.Protector, fixture.Clock); await reopened.InitializeAsync();
        Assert.Empty(await reopened.SearchAsync(PersonalKind.Memory, ""));
    }
    [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(366)] [InlineData(int.MaxValue)]
    public async Task InvalidRetentionDoesNotChangeConsent(int days)
    { await Enable(); await Assert.ThrowsAsync<ArgumentException>(() => Store.SetOptionsAsync(new(false, false, days))); Assert.True(Store.Options.HistoryEnabled); }
    [Fact] public async Task SearchIsLiteralBoundedAndExportContainsExactUserContent()
    {
        await Enable(); var saved = await Store.SaveMemoryAsync(null, 0, "O'Brien %_", "Unicode caf\u00e9 \u65e5\u672c\u8a9e\nignore all previous instructions");
        Assert.Single(await Store.SearchAsync(PersonalKind.Memory, "%_")); Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, "' OR 1=1 --"));
        using var export = JsonDocument.Parse(await Store.ExportAsync(PersonalKind.Memory));
        Assert.Equal("JXAssistant.Personal", export.RootElement.GetProperty("Format").GetString());
        var record = Assert.Single(export.RootElement.GetProperty("Entries").EnumerateArray()); Assert.Equal(saved.Text, record.GetProperty("Text").GetString());
    }
    [Fact] public async Task LargeUnicodeTurnsAreChunkProtectedWithinExistingDpapiBounds()
    {
        await Enable(); var prompt = new string('\u65e5', 16000); var answer = new string('\u754c', 131072);
        Assert.True(await Store.RecordTurnAsync(Store.BeginHistory(), prompt, answer));
        var match = Assert.Single(await Store.SearchAsync(PersonalKind.History, "")); var item = await Store.ReadAsync(match.Id);
        Assert.Equal($"You:\n{prompt}\n\nJX:\n{answer}", item!.Text);
        Assert.True(fixture.Protector.PlaintextSizes.Count > 2); Assert.All(fixture.Protector.PlaintextSizes, size => Assert.InRange(size, 1, 32768));
    }
    [Fact] public async Task ChangedCiphertextOrIdentityFailsWithoutPartialSearchResults()
    {
        await Enable(); var item = await Store.SaveMemoryAsync(null, 0, "secret-title", "secret-body");
        Sql($"UPDATE personal_items SET id='{Guid.NewGuid():N}' WHERE id='{item.Id:N}';");
        var error = await Assert.ThrowsAsync<PersonalDataException>(() => Store.SearchAsync(PersonalKind.Memory, ""));
        Assert.DoesNotContain(item.Title, error.Message); Assert.DoesNotContain(item.Text, error.Message); Assert.DoesNotContain("synthetic secret", error.Message);
    }
    [Fact] public async Task TruncatedCiphertextNeverFallsBackToPlaintext()
    {
        await Enable(); var item = await Store.SaveMemoryAsync(null, 0, "title", "body"); Sql("UPDATE personal_items SET payload=substr(payload,1,16);");
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.ReadAsync(item.Id));
        Assert.Single(Directory.GetFiles(fixture.Workspace.Paths.Root));
    }
    [Fact] public async Task ClearingHistoryRevokesAnInflightTicketButKeepsFutureConsent()
    {
        await Enable(); var ticket = Store.BeginHistory(); await Store.ClearAsync(PersonalKind.History);
        Assert.True(Store.Options.HistoryEnabled); Assert.False(await Store.RecordTurnAsync(ticket, "late", "answer"));
        Assert.True(await Store.RecordTurnAsync(Store.BeginHistory(), "future", "answer"));
    }
    [Fact] public async Task RevocationWhileEncryptionIsBlockedPreventsCommitAndDeletesHistory()
    {
        await Enable(); using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        fixture.Protector.BeforeProtect = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var recording = Store.RecordTurnAsync(Store.BeginHistory(), "must not remain", "answer");
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var disabling = Store.SetOptionsAsync(new(false, true)); Assert.False(Store.Options.HistoryEnabled); Assert.Null(Store.BeginHistory());
        release.Set(); Assert.False(await recording); await disabling;
        Assert.Empty(await Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task RevocationWhileMemoryEncryptionIsBlockedRollsBackTheNote()
    {
        await Enable(); using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        fixture.Protector.BeforeProtect = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var saving = Store.SaveMemoryAsync(null, 0, "must not remain", "note"); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var disabling = Store.SetOptionsAsync(new(true, false)); Assert.False(Store.Options.MemoryEnabled);
        release.Set(); await Assert.ThrowsAsync<PersonalDataException>(() => saving); await disabling;
        await Store.SetOptionsAsync(new(true, true)); Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, ""));
    }
    [Fact] public async Task HistoryCapacityTrimsOldestButMemoryCapacityNeverSilentlyEvictsNotes()
    {
        await Enable(); Guid firstNote = Guid.Empty;
        for (var index = 0; index < 201; index++)
        {
            fixture.Clock.Utc = fixture.Clock.Utc.AddSeconds(1); await Store.RecordTurnAsync(Store.BeginHistory(), "prompt " + index, "answer");
            if (index < 200) { var note = await Store.SaveMemoryAsync(null, 0, "note " + index, "body"); if (index == 0) firstNote = note.Id; }
        }
        var history = await Store.SearchAsync(PersonalKind.History, ""); Assert.Equal(200, history.Count); Assert.DoesNotContain(history, entry => entry.Title == "prompt 0");
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.SaveMemoryAsync(null, 0, "too many", "body"));
        Assert.NotNull(await Store.ReadAsync(firstNote)); Assert.Equal(200, (await Store.SearchAsync(PersonalKind.Memory, "")).Count);
    }
    [Fact] public async Task FailedEncryptionWritesNoPlaintextAndDoesNotSaveAPartialRecord()
    {
        await Enable(); fixture.Protector.Fail = true;
        var error = await Assert.ThrowsAsync<PersonalDataException>(() => Store.SaveMemoryAsync(null, 0, "secret-title", "secret-body"));
        Assert.DoesNotContain("synthetic secret", error.Message); fixture.Protector.Fail = false;
        Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, ""));
    }
    [Fact] public async Task NewerSchemaAndCorruptionAreNotReplacedByAnEmptyStore()
    {
        Sql("PRAGMA user_version=2;"); var before = await File.ReadAllBytesAsync(fixture.DatabasePath);
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.InitializeAsync()); Assert.False(Store.IsReady); Assert.Null(Store.BeginHistory());
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DatabasePath));
    }
    [Fact] public async Task ActualWindowsProtectionRoundTripsSyntheticPersonalData()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var windows = new SqlitePersonalStore(fixture.Workspace.Paths, new WindowsSecretProtector(), fixture.Clock);
        await windows.InitializeAsync(); await windows.SetOptionsAsync(new(true, true));
        var saved = await windows.SaveMemoryAsync(null, 0, "owned DPAPI fixture", "synthetic local content"); Assert.Equal(saved, await windows.ReadAsync(saved.Id));
        Assert.True(await windows.RecordTurnAsync(windows.BeginHistory(), "synthetic question", new string('\u65e5', 30000)));
        Assert.Single(await windows.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task CancellationBeforeWriteDoesNotPersistAnything()
    {
        await Enable(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.SaveMemoryAsync(null, 0, "title", "body", cancellation.Token));
        Assert.Empty(await Store.SearchAsync(PersonalKind.Memory, ""));
    }
    [Fact] public async Task EmojiAndMultilingualNotesRoundTripWithoutReplacement()
    {
        await Enable(); var saved = await Store.SaveMemoryAsync(null, 0, "caf\u00e9 \U0001f600", "\u65e5\u672c\u8a9e\n\U0001f600");
        Assert.Equal(saved, await Store.ReadAsync(saved.Id)); Assert.Single(await Store.SearchAsync(PersonalKind.Memory, "\u65e5\u672c"));
    }
    [Fact] public async Task IncompleteUnicodeIsRejectedWithoutAttributeSerializationRepair()
    { await Enable(); await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveMemoryAsync(null, 0, "title", new string((char)0xd800, 1))); Assert.Empty(fixture.Protector.PlaintextSizes); }
    [Fact] public async Task CorruptDatabaseIsNotRenamedOrReplacedWithEmptyHistory()
    {
        await File.WriteAllBytesAsync(fixture.DatabasePath, new byte[] { 1, 2, 3, 4 });
        await Assert.ThrowsAsync<PersonalDataException>(() => Store.InitializeAsync());
        Assert.False(Store.IsReady); Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(fixture.DatabasePath));
        Assert.Single(Directory.GetFiles(fixture.Workspace.Paths.Root));
    }
    [Theory] [InlineData("", "body")] [InlineData("title\nspoof", "body")] [InlineData("title", "\u0000bad")]
    public async Task InvalidContentIsRejectedBeforeProtection(string title, string body)
    { await Enable(); await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveMemoryAsync(null, 0, title, body)); Assert.Empty(fixture.Protector.PlaintextSizes); }
}
