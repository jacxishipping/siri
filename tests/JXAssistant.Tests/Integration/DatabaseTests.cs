using JXAssistant.Core;
using JXAssistant.Infrastructure;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Tests.Integration;

public sealed class DatabaseTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    private SqliteDiagnosticsRepository Repository => new(workspace.Paths);

    [Fact] public async Task InitializationIsIdempotentAndCreatesRealDatabase()
    {
        var repository = Repository;
        await repository.InitializeAsync();
        await repository.InitializeAsync();
        Assert.True(File.Exists(workspace.Paths.Database));
        Assert.Equal(new DatabaseSummary(1, 0), await repository.GetSummaryAsync());
    }
    [Fact] public async Task EventsPersistAcrossRepositoryInstances()
    {
        await Repository.InitializeAsync();
        await Repository.AppendAsync(LifecycleEvent.Started);
        await Repository.AppendAsync(LifecycleEvent.SettingsSaved);
        Assert.Equal(2, (await Repository.GetSummaryAsync()).EventCount);
    }
    [Fact] public async Task ClearDeletesEventsButPreservesSchema()
    {
        await Repository.InitializeAsync();
        await Repository.AppendAsync(LifecycleEvent.Started);
        await Repository.ClearAsync();
        Assert.Equal(new DatabaseSummary(1, 0), await Repository.GetSummaryAsync());
    }
    [Theory] [InlineData(2)] [InlineData(-1)]
    public async Task UnsupportedSchemaIsRejectedWithoutDowngrade(int version)
    {
        await using var connection = new SqliteConnection($"Data Source={workspace.Paths.Database};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version={version};";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.InitializeAsync());
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal(version, Convert.ToInt32(await command.ExecuteScalarAsync()));
    }
    [Fact] public async Task RetentionDeletesOnlyExpiredEvents()
    {
        await Repository.InitializeAsync();
        await using (var connection = new SqliteConnection($"Data Source={workspace.Paths.Database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO diagnostic_events(timestamp_utc,event_kind) VALUES($time,'Started');";
            command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.AddDays(-40).ToString("O"));
            await command.ExecuteNonQueryAsync();
        }
        await Repository.AppendAsync(LifecycleEvent.Started);
        await Repository.PruneAsync(14);
        Assert.Equal(1, (await Repository.GetSummaryAsync()).EventCount);
    }
    [Fact] public async Task EventStorageIsBounded()
    {
        await Repository.InitializeAsync();
        await using (var connection = new SqliteConnection($"Data Source={workspace.Paths.Database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "WITH RECURSIVE numbers(value) AS (SELECT 1 UNION ALL SELECT value+1 FROM numbers WHERE value<1010) INSERT INTO diagnostic_events(timestamp_utc,event_kind) SELECT $time,'Started' FROM numbers;";
            command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }
        await Repository.AppendAsync(LifecycleEvent.SettingsSaved);
        Assert.Equal(1000, (await Repository.GetSummaryAsync()).EventCount);
    }
    [Fact] public async Task CancellationIsObserved()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Repository.InitializeAsync(cancel.Token));
    }
    [Fact] public async Task UnknownEventCannotStoreArbitraryData()
    {
        await Repository.InitializeAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.AppendAsync((LifecycleEvent)42));
        Assert.Equal(0, (await Repository.GetSummaryAsync()).EventCount);
    }
    [Theory] [InlineData(0)] [InlineData(91)]
    public async Task InvalidRetentionFailsBeforeDatabaseAccess(int days) => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.PruneAsync(days));
}