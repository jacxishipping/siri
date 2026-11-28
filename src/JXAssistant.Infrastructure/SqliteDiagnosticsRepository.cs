using JXAssistant.Core;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Infrastructure;

public sealed class SqliteDiagnosticsRepository(DataPaths paths) : IDiagnosticsRepository
{
    private string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = paths.Database,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
        DefaultTimeout = 5
    }.ToString();

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.Root);
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (version is < 0 or > 1) throw new InvalidOperationException("The database belongs to a newer version of JX Assistant. Do not downgrade its data.");
        command.CommandText = "PRAGMA journal_mode=WAL;";
        await command.ExecuteScalarAsync(cancellationToken);
        if (version == 0)
        {
            await using var transaction = connection.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE IF NOT EXISTS diagnostic_events(id INTEGER PRIMARY KEY, timestamp_utc TEXT NOT NULL, event_kind TEXT NOT NULL); PRAGMA user_version=1;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public async Task<DatabaseSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        command.CommandText = "SELECT COUNT(*) FROM diagnostic_events;";
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        return new(version, count);
    }

    public async Task AppendAsync(LifecycleEvent kind, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO diagnostic_events(timestamp_utc,event_kind) VALUES($time,$kind); DELETE FROM diagnostic_events WHERE id NOT IN (SELECT id FROM diagnostic_events ORDER BY id DESC LIMIT 1000);";
        command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$kind", kind.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task PruneAsync(int retentionDays, CancellationToken cancellationToken = default)
    {
        if (retentionDays is < 1 or > 90) throw new ArgumentOutOfRangeException(nameof(retentionDays));
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM diagnostic_events WHERE timestamp_utc < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", DateTimeOffset.UtcNow.AddDays(-retentionDays).ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM diagnostic_events;";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}