using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core;
using JXAssistant.Core.AI;
using JXAssistant.Core.Memory;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Infrastructure.Memory;

public sealed partial class SqlitePersonalStore(DataPaths paths, ISecretProtector protector, TimeProvider clock) : IPersonalStore, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object state = new();
    private readonly Guid storeId = Guid.NewGuid();
    private readonly ProtectedPersonalCodec codec = new(protector);
    private PersonalOptions options = new();
    private bool ready;
    private long generation;
    private long memoryGeneration;
    private long optionRevision;
    public PersonalOptions Options { get { lock (state) return options; } }
    public bool IsReady { get { lock (state) return ready; } }
    private string DatabasePath => Path.Combine(paths.Root, "personal.db");
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (IsReady) return;
        await RunAsync(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version is < 0 or > 2) throw new PersonalDataException("Personal storage belongs to an unsupported version. It was not opened or downgraded.");
            using var transaction = connection.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE IF NOT EXISTS personal_options(id INTEGER PRIMARY KEY CHECK(id=1), history INTEGER NOT NULL, memory INTEGER NOT NULL, retention INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS personal_items(id TEXT PRIMARY KEY, kind INTEGER NOT NULL, created_utc INTEGER NOT NULL, payload BLOB NOT NULL); INSERT OR IGNORE INTO personal_options VALUES(1,0,0,30); PRAGMA user_version=2;";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT history,memory,retention FROM personal_options WHERE id=1;";
            PersonalOptions loaded;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.GetInt32(0) is < 0 or > 1 || reader.GetInt32(1) is < 0 or > 1) throw new PersonalDataException("Personal privacy settings are invalid. Saving remains disabled.");
                loaded = new(reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetInt32(2));
                loaded.Validate();
            }
            DeleteDisabled(connection, transaction, loaded);
            Prune(connection, transaction, loaded);
            CheckCapacity(connection, transaction);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            lock (state) { options = loaded; ready = true; generation++; }
            return true;
        }, cancellationToken, requireReady: false);
    }
    public HistoryTicket? BeginHistory()
    {
        lock (state) return ready && options.HistoryEnabled ? new(storeId, generation) : null;
    }
    public async Task<bool> RecordTurnAsync(HistoryTicket? ticket, string prompt, string answer, CancellationToken cancellationToken = default)
    {
        if (!Allows(ticket)) return false;
        PersonalRules.ValidateText(prompt, PersonalRules.MaximumPromptCharacters);
        PersonalRules.ValidateText(answer, PersonalRules.MaximumAnswerCharacters);
        return await RunAsync(connection =>
        {
            if (!Allows(ticket)) return false;
            using var transaction = connection.BeginTransaction();
            Prune(connection, transaction, Options);
            var now = clock.GetUtcNow().ToUniversalTime();
            var item = new PersonalItem(Guid.NewGuid(), PersonalKind.History, PersonalRules.TurnTitle(prompt), $"You:\n{prompt}\n\nJX:\n{answer}", now, now, 1);
            Insert(connection, transaction, item, update: false);
            using var trim = connection.CreateCommand(); trim.Transaction = transaction;
            trim.CommandText = "DELETE FROM personal_items WHERE kind=0 AND id NOT IN (SELECT id FROM personal_items WHERE kind=0 ORDER BY created_utc DESC,rowid DESC LIMIT 200);";
            trim.ExecuteNonQuery();
            CheckCapacity(connection, transaction);
            lock (state)
            {
                if (!AllowsUnderLock(ticket)) return false;
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            return true;
        }, cancellationToken);
    }
    private bool Allows(HistoryTicket? ticket) { lock (state) return AllowsUnderLock(ticket); }
    private bool AllowsUnderLock(HistoryTicket? ticket) => ready && options.HistoryEnabled && ticket?.Store == storeId && ticket.Generation == generation;
    public async Task SetOptionsAsync(PersonalOptions requested, CancellationToken cancellationToken = default)
    {
        requested.Validate();
        InvalidatePersonalContexts();
        long revision;
        lock (state)
        {
            revision = ++optionRevision;
            if (!requested.HistoryEnabled) { options = options with { HistoryEnabled = false }; generation++; }
            if (!requested.MemoryEnabled) { options = options with { MemoryEnabled = false }; memoryGeneration++; }
        }
        await RunAsync(connection =>
        {
            using var transaction = connection.BeginTransaction();
            DeleteDisabled(connection, transaction, requested);
            Prune(connection, transaction, requested);
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "UPDATE personal_options SET history=$history,memory=$memory,retention=$retention WHERE id=1;";
            command.Parameters.AddWithValue("$history", requested.HistoryEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$memory", requested.MemoryEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$retention", requested.RetentionDays);
            command.ExecuteNonQuery();
            lock (state)
            {
                if (revision != optionRevision) throw new PersonalDataException("Privacy settings changed again. Refresh to review the current settings.");
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                options = requested;
            }
            return true;
        }, cancellationToken);
    }
    public Task<IReadOnlyList<PersonalMatch>> SearchAsync(PersonalKind kind, string query, CancellationToken cancellationToken = default)
    {
        ValidateKind(kind);
        if (query.Length > 200) throw new ArgumentException("Search is limited to 200 characters.");
        return RunAsync<IReadOnlyList<PersonalMatch>>(connection =>
        {
            Prune(connection, null, Options);
            if (!Options.Allows(kind)) return Array.Empty<PersonalMatch>();
            var snapshot = ReadKind(connection, kind, cancellationToken);
            if (!Options.Allows(kind)) return Array.Empty<PersonalMatch>();
            return snapshot.Where(item => query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(item => new PersonalMatch(item.Id, item.Kind, item.Title, item.CreatedUtc, item.Revision, item.Origin)).ToArray();
        }, cancellationToken);
    }
    public Task<PersonalItem?> ReadAsync(Guid id, CancellationToken cancellationToken = default) => RunAsync(connection =>
    {
        Prune(connection, null, Options);
        var item = ReadOne(connection, null, id);
        return item is not null && Options.Allows(item.Kind) ? item : null;
    }, cancellationToken);
    public Task<PersonalItem> SaveMemoryAsync(Guid? id, long expectedRevision, string title, string text, CancellationToken cancellationToken = default)
    {
        PersonalRules.ValidateText(title, 120, true); PersonalRules.ValidateText(text, PersonalRules.MaximumMemoryCharacters);
        InvalidatePersonalContexts();
        long permit;
        lock (state)
        {
            if (!ready || !options.MemoryEnabled) throw new PersonalDataException("Enable personal memory before saving a note.");
            permit = memoryGeneration;
        }
        return RunAsync(connection =>
        {
            lock (state) if (!options.MemoryEnabled || permit != memoryGeneration) throw new PersonalDataException("Personal memory permission changed. The note was not saved.");
            using var transaction = connection.BeginTransaction();
            Prune(connection, transaction, Options);
            var old = id is null ? null : ReadOne(connection, transaction, id.Value);
            if (id is not null && (old is null || old.Kind != PersonalKind.Memory || old.Revision != expectedRevision))
                throw new PersonalDataException("This note changed, expired or was deleted. Refresh before editing it.");
            var now = clock.GetUtcNow().ToUniversalTime();
            if (old is not null && now < old.ModifiedUtc) now = old.ModifiedUtc;
            var item = new PersonalItem(id ?? Guid.NewGuid(), PersonalKind.Memory, title, text, old?.CreatedUtc ?? now, now, (old?.Revision ?? 0) + 1, old?.Origin ?? PersonalOrigin.Local);
            Insert(connection, transaction, item, old is not null);
            CheckCapacity(connection, transaction);
            lock (state)
            {
                if (!options.MemoryEnabled || permit != memoryGeneration) throw new PersonalDataException("Personal memory permission changed. The note was not saved.");
                cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
            }
            return item;
        }, cancellationToken);
    }
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        InvalidatePersonalContexts();
        return RunAsync(connection =>
        {
        using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM personal_items WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString("N")); command.ExecuteNonQuery();
        lock (state) generation++;
        return true;
        }, cancellationToken);
    }
    public Task ClearAsync(PersonalKind kind, CancellationToken cancellationToken = default)
    {
        ValidateKind(kind);
        InvalidatePersonalContexts();
        lock (state) { if (kind == PersonalKind.History) generation++; else memoryGeneration++; }
        return RunAsync(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM personal_items WHERE kind=$kind;";
            command.Parameters.AddWithValue("$kind", (int)kind); command.ExecuteNonQuery();
            return true;
        }, cancellationToken);
    }
    public Task PruneAsync(CancellationToken cancellationToken = default) => RunAsync(connection => { Prune(connection, null, Options); return true; }, cancellationToken);
    public Task<byte[]> ExportAsync(PersonalKind kind, CancellationToken cancellationToken = default)
    {
        ValidateKind(kind);
        return RunAsync(connection =>
        {
            Prune(connection, null, Options);
            var entries = Options.Allows(kind) ? ReadKind(connection, kind, cancellationToken) : [];
            if (!Options.Allows(kind)) entries.Clear();
            return JsonSerializer.SerializeToUtf8Bytes(new { Format = "JXAssistant.Personal", Version = 2, ExportedUtc = clock.GetUtcNow(), Kind = kind.ToString(), Entries = entries });
        }, cancellationToken);
    }
    private List<PersonalItem> ReadKind(SqliteConnection connection, PersonalKind kind, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT id,payload FROM personal_items WHERE kind=$kind ORDER BY created_utc DESC,rowid DESC LIMIT 201;";
        command.Parameters.AddWithValue("$kind", (int)kind);
        using var reader = command.ExecuteReader();
        var items = new List<PersonalItem>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (items.Count == PersonalRules.MaximumItemsPerKind) throw new PersonalDataException("Personal storage exceeds its record limit. No partial search or export was returned.");
            items.Add(codec.Decode(Guid.ParseExact(reader.GetString(0), "N"), kind, (byte[])reader[1]));
        }
        return items;
    }
    private PersonalItem? ReadOne(SqliteConnection connection, SqliteTransaction? transaction, Guid id)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT kind,payload FROM personal_items WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var kind = (PersonalKind)reader.GetInt32(0); ValidateKind(kind);
        return Options.Allows(kind) ? codec.Decode(id, kind, (byte[])reader[1]) : null;
    }
    private void Insert(SqliteConnection connection, SqliteTransaction transaction, PersonalItem item, bool update)
    {
        var payload = codec.Encode(item);
        try
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = update ? "UPDATE personal_items SET payload=$payload WHERE id=$id;" : "INSERT INTO personal_items(id,kind,created_utc,payload) VALUES($id,$kind,$created,$payload);";
            command.Parameters.AddWithValue("$id", item.Id.ToString("N"));
            if (!update) { command.Parameters.AddWithValue("$kind", (int)item.Kind); command.Parameters.AddWithValue("$created", item.CreatedUtc.UtcTicks); }
            command.Parameters.Add("$payload", SqliteType.Blob).Value = payload;
            command.ExecuteNonQuery();
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }
    private void Prune(SqliteConnection connection, SqliteTransaction? transaction, PersonalOptions current)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "DELETE FROM personal_items WHERE created_utc <= $cutoff;";
        command.Parameters.AddWithValue("$cutoff", clock.GetUtcNow().AddDays(-current.RetentionDays).UtcTicks); command.ExecuteNonQuery();
    }
    private static void DeleteDisabled(SqliteConnection connection, SqliteTransaction transaction, PersonalOptions current)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "DELETE FROM personal_items WHERE (kind=0 AND $history=0) OR (kind=1 AND $memory=0);";
        command.Parameters.AddWithValue("$history", current.HistoryEnabled ? 1 : 0); command.Parameters.AddWithValue("$memory", current.MemoryEnabled ? 1 : 0); command.ExecuteNonQuery();
    }
    private static void CheckCapacity(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(SUM(LENGTH(payload)),0),SUM(CASE WHEN kind=1 THEN 1 ELSE 0 END),SUM(CASE WHEN kind=0 THEN 1 ELSE 0 END) FROM personal_items;";
        using var reader = command.ExecuteReader(); reader.Read();
        if (reader.GetInt64(0) > 16777216 || (!reader.IsDBNull(1) && reader.GetInt64(1) > PersonalRules.MaximumItemsPerKind) || (!reader.IsDBNull(2) && reader.GetInt64(2) > PersonalRules.MaximumItemsPerKind))
            throw new PersonalDataException("Personal storage is full (200 notes / 16 MiB protected content). Delete or export records before saving more. No note was silently evicted.");
    }
    private async Task<T> RunAsync<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken, bool requireReady = true)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireReady && !IsReady) throw new PersonalDataException("Personal storage is unavailable. Saving is disabled; review local storage permissions.");
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(DatabasePath) && new FileInfo(DatabasePath).Length > 67108864) throw new PersonalDataException("Personal storage exceeds its file limit. It was not read or modified.");
                Directory.CreateDirectory(paths.Root);
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5 }.ToString());
                connection.Open();
                using var command = connection.CreateCommand(); command.CommandText = "PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA secure_delete=ON; PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;"; command.ExecuteNonQuery();
                return action(connection);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (PersonalDataException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            throw new PersonalDataException("Personal data could not be saved or unlocked for this Windows user. No unprotected fallback was used. Check storage permissions or restore a compatible encrypted database.");
        }
        finally { gate.Release(); }
    }
    private static void ValidateKind(PersonalKind kind) { if (!Enum.IsDefined(kind)) throw new ArgumentException("Choose history or personal memory."); }
    public void Dispose() { InvalidatePersonalContexts(); lock (state) ready = false; gate.Dispose(); }
}
