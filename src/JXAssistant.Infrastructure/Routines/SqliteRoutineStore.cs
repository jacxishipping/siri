using System.Security.Cryptography;
using JXAssistant.Core;
using JXAssistant.Core.AI;
using JXAssistant.Core.Routines;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Infrastructure.Routines;

public sealed class SqliteRoutineStore(DataPaths paths, ISecretProtector protector, TimeProvider clock) : IRoutineStore, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object synchronization = new();
    private readonly ProtectedRoutineCodec codec = new(protector);
    private readonly Guid storeId = Guid.NewGuid();
    private RoutineOptions options = new();
    private long historyGeneration;
    private bool ready;
    public bool IsReady { get { lock (synchronization) return ready; } }
    public RoutineOptions Options { get { lock (synchronization) return options; } }
    private string DatabasePath => Path.Combine(paths.Root, "routines.db");
    public async Task InitializeAsync(CancellationToken token = default)
    {
        if (IsReady) return;
        await RunAsync((connection, transaction) =>
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version is < 0 or > 1) throw new RoutineException("Routine storage uses an unsupported schema. It was not reset or downgraded.");
            command.CommandText = "CREATE TABLE IF NOT EXISTS routine_options(id INTEGER PRIMARY KEY CHECK(id=1), definitions INTEGER NOT NULL, history INTEGER NOT NULL, retention INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS routine_records(id TEXT PRIMARY KEY, kind INTEGER NOT NULL CHECK(kind IN(0,1)), revision INTEGER NOT NULL, updated_ticks INTEGER NOT NULL, payload BLOB NOT NULL); INSERT OR IGNORE INTO routine_options VALUES(1,0,0,30); PRAGMA user_version=1;";
            command.ExecuteNonQuery(); command.CommandText = "SELECT definitions,history,retention FROM routine_options WHERE id=1;";
            RoutineOptions loaded;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.GetInt32(0) is < 0 or > 1 || reader.GetInt32(1) is < 0 or > 1) throw new RoutineException("Routine privacy settings are invalid. No saved routine is authorized to run.");
                loaded = new(reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetInt32(2)); loaded.Validate();
            }
            DeleteDisabled(connection, transaction, loaded);
            var histories = Read<RoutineRun>(connection, transaction, 1);
            foreach (var run in histories.Where(item => item.IsActive))
            {
                var now = clock.GetUtcNow().ToUniversalTime(); if (now < run.UpdatedUtc) now = run.UpdatedUtc;
                var phase = run.Steps[run.NextStep].Phase == RoutineStepPhase.Dispatching ? RoutineStepPhase.InterruptedAfterDispatch : RoutineStepPhase.CanceledBeforeDispatch;
                var recovered = run with { Revision = run.Revision + 1, Phase = RoutinePhase.Interrupted, UpdatedUtc = now, EndedUtc = now,
                    Steps = run.Steps.SetItem(run.NextStep, run.Steps[run.NextStep] with { Phase = phase }) };
                Write(connection, transaction, recovered.Id, 1, recovered.Revision, recovered.UpdatedUtc, recovered);
            }
            Prune(connection, transaction, loaded);
            token.ThrowIfCancellationRequested(); transaction.Commit();
            lock (synchronization) { options = loaded; ready = true; historyGeneration++; }
            return true;
        }, token, false);
    }
    public async Task SetOptionsAsync(RoutineOptions next, CancellationToken token = default)
    {
        next.Validate();
        lock (synchronization) historyGeneration++;
        await RunAsync((connection, transaction) =>
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "UPDATE routine_options SET definitions=$definitions,history=$history,retention=$retention WHERE id=1;";
            command.Parameters.AddWithValue("$definitions", next.SaveDefinitions ? 1 : 0); command.Parameters.AddWithValue("$history", next.SaveHistory ? 1 : 0); command.Parameters.AddWithValue("$retention", next.RetentionDays); command.ExecuteNonQuery();
            DeleteDisabled(connection, transaction, next); Prune(connection, transaction, next);
            token.ThrowIfCancellationRequested(); transaction.Commit();
            lock (synchronization) options = next;
            return true;
        }, token);
    }
    public Task<IReadOnlyList<RoutineDefinition>> GetDefinitionsAsync(CancellationToken token = default) => RunAsync<IReadOnlyList<RoutineDefinition>>((connection, transaction) =>
    {
        if (!Options.SaveDefinitions) return [];
        return Read<RoutineDefinition>(connection, transaction, 0).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }, token);
    public Task<RoutineDefinition> SaveAsync(RoutineDefinition definition, CancellationToken token = default)
    {
        RoutineRules.Validate(definition);
        return RunAsync((connection, transaction) =>
        {
            if (!Options.SaveDefinitions) throw new RoutineException("Saving routine definitions is off. Your session draft has not been saved.");
            var items = Read<RoutineDefinition>(connection, transaction, 0);
            var previous = items.SingleOrDefault(item => item.Id == definition.Id);
            if ((previous is null && definition.Revision != 0) || (previous is not null && previous.Revision != definition.Revision)) throw new RoutineException("This saved routine changed or was deleted. Reload before editing; no record was overwritten.");
            if (previous is null && items.Count >= 100) throw new RoutineException("The 100-routine limit is reached. Delete a routine before saving another.");
            var now = clock.GetUtcNow().ToUniversalTime(); if (previous is not null && now < previous.ModifiedUtc) now = previous.ModifiedUtc;
            var saved = definition with { Revision = (previous?.Revision ?? 0) + 1, CreatedUtc = previous?.CreatedUtc ?? now, ModifiedUtc = now };
            Write(connection, transaction, saved.Id, 0, saved.Revision, saved.ModifiedUtc, saved);
            CheckCapacity(connection, transaction); token.ThrowIfCancellationRequested(); transaction.Commit(); return saved;
        }, token);
    }
    public async Task DeleteAsync(Guid id, long expectedRevision, CancellationToken token = default)
    {
        await RunAsync((connection, transaction) =>
        {
            var item = Read<RoutineDefinition>(connection, transaction, 0).SingleOrDefault(item => item.Id == id);
            if (!Options.SaveDefinitions || item is null || item.Revision != expectedRevision) throw new RoutineException("The routine changed or was deleted. Reload before deleting.");
            Delete(connection, transaction, id); token.ThrowIfCancellationRequested(); transaction.Commit(); return true;
        }, token);
    }
    public RoutineHistoryTicket? BeginHistory()
    { lock (synchronization) return ready && options.SaveHistory ? new(storeId, historyGeneration) : null; }
    private bool Allows(RoutineHistoryTicket ticket)
    { lock (synchronization) return ready && options.SaveHistory && ticket.Store == storeId && ticket.Generation == historyGeneration; }
    public Task<bool> RecordAsync(RoutineHistoryTicket ticket, RoutineRun run, CancellationToken token = default)
    {
        RoutineRules.Validate(run);
        if (!Allows(ticket)) return Task.FromResult(false);
        return RunAsync((connection, transaction) =>
        {
            if (!Allows(ticket)) return false;
            Prune(connection, transaction, Options);
            var previous = Read<RoutineRun>(connection, transaction, 1).SingleOrDefault(item => item.Id == run.Id);
            if (previous is not null && (previous.Revision >= run.Revision || !previous.IsActive)) throw new RoutineException("Execution history was already finalized or changed. It was not overwritten.");
            Write(connection, transaction, run.Id, 1, run.Revision, run.UpdatedUtc, run);
            var histories = Read<RoutineRun>(connection, transaction, 1);
            foreach (var old in histories.Where(item => !item.IsActive).OrderBy(item => item.UpdatedUtc).Take(Math.Max(0, histories.Count - 200))) Delete(connection, transaction, old.Id);
            CheckCapacity(connection, transaction);
            token.ThrowIfCancellationRequested(); if (!Allows(ticket)) return false;
            transaction.Commit(); return true;
        }, token);
    }
    public Task<IReadOnlyList<RoutineRun>> GetHistoryAsync(CancellationToken token = default) => RunAsync<IReadOnlyList<RoutineRun>>((connection, transaction) =>
    {
        if (!Options.SaveHistory) return [];
        Prune(connection, transaction, Options);
        var result = Read<RoutineRun>(connection, transaction, 1).OrderByDescending(item => item.StartedUtc).ToArray(); transaction.Commit(); return result;
    }, token);
    public async Task ClearHistoryAsync(CancellationToken token = default)
    {
        lock (synchronization) historyGeneration++;
        await RunAsync((connection, transaction) =>
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "DELETE FROM routine_records WHERE kind=1;"; command.ExecuteNonQuery(); token.ThrowIfCancellationRequested(); transaction.Commit(); return true;
        }, token);
    }
    private List<T> Read<T>(SqliteConnection connection, SqliteTransaction transaction, int kind)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT id,revision,updated_ticks,LENGTH(payload),payload FROM routine_records WHERE kind=$kind LIMIT 302;"; command.Parameters.AddWithValue("$kind", kind);
        using var reader = command.ExecuteReader(); var result = new List<T>();
        while (reader.Read())
        {
            if (result.Count >= (kind == 0 ? 100 : 201) || !Guid.TryParseExact(reader.GetString(0), "N", out var id) || reader.GetInt64(3) is < 17 or > ProtectedRoutineCodec.MaximumCiphertext) throw new RoutineException("Routine storage exceeds its bounds or has invalid metadata.");
            var value = (byte[])reader.GetValue(4);
            try
            {
                var item = codec.Decode<T>(value, id, kind);
                var valid = item switch
                {
                    RoutineDefinition definition => ValidateDefinition(definition, id, reader.GetInt64(1), reader.GetInt64(2)),
                    RoutineRun run => ValidateRun(run, id, reader.GetInt64(1), reader.GetInt64(2)),
                    _ => false
                };
                if (!valid) throw new RoutineException("Routine metadata does not match its protected record.");
                result.Add(item);
            }
            finally { CryptographicOperations.ZeroMemory(value); }
        }
        return result;
    }
    private static bool ValidateDefinition(RoutineDefinition item, Guid id, long revision, long ticks)
    { RoutineRules.Validate(item); return item.Revision >= 1 && item.Id == id && item.Revision == revision && item.ModifiedUtc.UtcTicks == ticks; }
    private static bool ValidateRun(RoutineRun item, Guid id, long revision, long ticks)
    { RoutineRules.Validate(item); return item.Id == id && item.Revision == revision && item.UpdatedUtc.UtcTicks == ticks; }
    private void Write<T>(SqliteConnection connection, SqliteTransaction transaction, Guid id, int kind, long revision, DateTimeOffset updated, T item)
    {
        var value = codec.Encode(item, id, kind);
        try
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT INTO routine_records(id,kind,revision,updated_ticks,payload) VALUES($id,$kind,$revision,$updated,$payload) ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,updated_ticks=excluded.updated_ticks,payload=excluded.payload WHERE routine_records.kind=excluded.kind;";
            command.Parameters.AddWithValue("$id", id.ToString("N")); command.Parameters.AddWithValue("$kind", kind); command.Parameters.AddWithValue("$revision", revision); command.Parameters.AddWithValue("$updated", updated.UtcTicks); command.Parameters.AddWithValue("$payload", value);
            if (command.ExecuteNonQuery() != 1) throw new RoutineException("A routine identity conflicts with another record. Nothing was overwritten.");
        }
        finally { CryptographicOperations.ZeroMemory(value); }
    }
    private static void Delete(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "DELETE FROM routine_records WHERE id=$id;"; command.Parameters.AddWithValue("$id", id.ToString("N")); command.ExecuteNonQuery();
    }
    private static void DeleteDisabled(SqliteConnection connection, SqliteTransaction transaction, RoutineOptions current)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "DELETE FROM routine_records WHERE (kind=0 AND $definitions=0) OR (kind=1 AND $history=0);";
        command.Parameters.AddWithValue("$definitions", current.SaveDefinitions ? 1 : 0); command.Parameters.AddWithValue("$history", current.SaveHistory ? 1 : 0); command.ExecuteNonQuery();
    }
    private void Prune(SqliteConnection connection, SqliteTransaction transaction, RoutineOptions current)
    {
        var cutoff = clock.GetUtcNow().ToUniversalTime().AddDays(-current.RetentionDays);
        _ = Read<RoutineDefinition>(connection, transaction, 0);
        foreach (var run in Read<RoutineRun>(connection, transaction, 1).Where(item => item.EndedUtc <= cutoff)) Delete(connection, transaction, run.Id);
        CheckCapacity(connection, transaction);
    }
    private static void CheckCapacity(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "SELECT COUNT(*),COALESCE(SUM(LENGTH(payload)),0) FROM routine_records;";
        using var reader = command.ExecuteReader(); reader.Read();
        if (reader.GetInt64(0) > 300 || reader.GetInt64(1) > 16777216) throw new RoutineException("Routine storage is full (100 definitions / 200 history entries / 16 MiB). Delete records before saving more.");
    }
    private async Task<T> RunAsync<T>(Func<SqliteConnection, SqliteTransaction, T> action, CancellationToken token, bool requireReady = true)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (requireReady && !IsReady) throw new RoutineException("Routine storage is unavailable. No unprotected fallback was used.");
            return await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(DatabasePath) && new FileInfo(DatabasePath).Length > 33554432) throw new RoutineException("Routine database exceeds 32 MiB. It was not read or modified.");
                Directory.CreateDirectory(paths.Root);
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false, DefaultTimeout = 5 }.ToString());
                connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA secure_delete=ON; PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;"; command.ExecuteNonQuery();
                using var transaction = connection.BeginTransaction(); return action(connection, transaction);
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (RoutineException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { throw new RoutineException("Routine storage could not be saved or unlocked for this Windows user. No plaintext fallback or automatic reset was used."); }
        finally { gate.Release(); }
    }
    public void Dispose() => gate.Dispose();
}
