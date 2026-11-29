using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core;
using JXAssistant.Core.AI;
using JXAssistant.Core.Reminders;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Infrastructure.Reminders;

public sealed class SqliteReminderRepository(DataPaths paths, ISecretProtector protector, TimeProvider clock) : IReminderRepository, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object state = new();
    private readonly Guid storeId = Guid.NewGuid();
    private ReminderOptions options = new();
    private bool ready;
    private long generation;
    private long settingsRevision;
    public bool IsReady { get { lock (state) return ready; } }
    public ReminderOptions Options { get { lock (state) return options; } }
    private string DatabasePath => Path.Combine(paths.Root, "reminders.db");
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (IsReady) return Task.CompletedTask;
        return RunAsync(connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(command.ExecuteScalar());
            if (version is < 0 or > 1) throw new ReminderException("Reminder storage belongs to an unsupported version. It was not replaced or downgraded.");
            using var transaction = connection.BeginTransaction(); command.Transaction = transaction;
            command.CommandText = "CREATE TABLE IF NOT EXISTS reminder_options(id INTEGER PRIMARY KEY CHECK(id=1),payload TEXT NOT NULL); CREATE TABLE IF NOT EXISTS reminders(id TEXT PRIMARY KEY,revision INTEGER NOT NULL,next_due INTEGER,updated_utc INTEGER NOT NULL,attention INTEGER NOT NULL,payload BLOB NOT NULL); INSERT OR IGNORE INTO reminder_options VALUES(1,'{}'); PRAGMA user_version=1;"; command.ExecuteNonQuery();
            command.CommandText = "SELECT payload FROM reminder_options WHERE id=1;";
            var json = (string?)command.ExecuteScalar() ?? throw new ReminderException("Reminder privacy settings are unavailable.");
            if (json.Length > 4096) throw new ReminderException("Reminder privacy settings exceed their limit.");
            var loaded = JsonSerializer.Deserialize<ReminderOptions>(json) ?? throw new ReminderException("Reminder privacy settings are invalid."); loaded.Validate();
            if (!loaded.Enabled) { command.CommandText = "DELETE FROM reminders;"; command.ExecuteNonQuery(); }
            else
            {
                Prune(connection, transaction, loaded); CheckCapacity(connection, transaction);
                foreach (var item in ReadItems(connection, transaction, cancellationToken))
                    if (item.Delivery == ReminderDelivery.Pending) Write(connection, transaction, item with { Delivery = ReminderDelivery.Uncertain, Revision = item.Revision + 1 }, false);
            }
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit();
            lock (state) { options = loaded; ready = true; generation++; }
            return true;
        }, cancellationToken, requireReady: false);
    }
    public async Task SetOptionsAsync(ReminderOptions requested, CancellationToken cancellationToken = default)
    {
        requested.Validate(); long revision;
        lock (state)
        {
            revision = ++settingsRevision; generation++;
            if (!requested.Enabled) options = options with { Enabled = false, WindowsNotifications = false, IncludeDetails = false };
            else if (!requested.WindowsNotifications) options = options with { WindowsNotifications = false, IncludeDetails = false };
            else if (!requested.IncludeDetails) options = options with { IncludeDetails = false };
        }
        await RunAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
            if (!requested.Enabled) { command.CommandText = "DELETE FROM reminders;"; command.ExecuteNonQuery(); }
            Prune(connection, transaction, requested);
            command.CommandText = "UPDATE reminder_options SET payload=$payload WHERE id=1;"; command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(requested)); command.ExecuteNonQuery();
            lock (state)
            {
                if (revision != settingsRevision) throw new ReminderException("Reminder settings changed again. Review the current settings before retrying.");
                cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); options = requested;
            }
            return true;
        }, cancellationToken);
    }
    public Task<IReadOnlyList<ReminderItem>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (query.Length > 200) throw new ArgumentException("Reminder search is limited to 200 characters.");
        return RunAsync<IReadOnlyList<ReminderItem>>(connection =>
        {
            if (!Options.Enabled) return Array.Empty<ReminderItem>();
            Prune(connection, null, Options); CheckCapacity(connection, null);
            var items = ReadItems(connection, null, cancellationToken).Where(item => query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Text.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Options.Enabled ? items : Array.Empty<ReminderItem>();
        }, cancellationToken);
    }
    public Task<ReminderItem> SaveAsync(Guid? id, long expectedRevision, ReminderDraft draft, CancellationToken cancellationToken = default)
    {
        draft.Validate(clock.GetUtcNow()); var permit = RevokeAndCapture(requireEnabled: true);
        return RunAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(); EnsurePermit(permit); Prune(connection, transaction, Options);
            var old = id is null ? null : ReadOne(connection, transaction, id.Value); CheckRevision(old, id, expectedRevision);
            var now = clock.GetUtcNow().ToUniversalTime(); draft.Validate(now);
            if (old is not null && now < old.UpdatedUtc) now = old.UpdatedUtc;
            var item = new ReminderItem(id ?? Guid.NewGuid(), draft.Title, draft.Text, draft.Schedule, old?.CreatedUtc ?? now, now, draft.DueUtc, null, null, false, ReminderDelivery.None, (old?.Revision ?? 0) + 1);
            Write(connection, transaction, item, old is null); CheckCapacity(connection, transaction);
            lock (state) { EnsurePermitUnderLock(permit); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); }
            return item;
        }, cancellationToken);
    }
    public Task<IReadOnlyList<ReminderLease>> ClaimDueAsync(int maximum, CancellationToken cancellationToken = default)
    {
        if (maximum is < 1 or > 10) throw new ArgumentException("Claim between one and ten reminders at a time.");
        return RunAsync<IReadOnlyList<ReminderLease>>(connection =>
        {
            if (!Options.Enabled) return Array.Empty<ReminderLease>();
            long permit; ReminderOptions current; lock (state) { permit = generation; current = options; }
            using var transaction = connection.BeginTransaction(); Prune(connection, transaction, current);
            var now = clock.GetUtcNow().ToUniversalTime();
            var candidates = ReadItems(connection, transaction, cancellationToken).Where(item => item.NextDueUtc is { } due && due <= now).Take(maximum).ToArray();
            var leases = new List<ReminderLease>();
            foreach (var candidate in candidates)
            {
                var updated = now < candidate.UpdatedUtc ? candidate.UpdatedUtc : now;
                var item = candidate with { LastOccurrenceUtc = candidate.NextDueUtc, NextDueUtc = candidate.Schedule.NextAfter(now), ClaimId = Guid.NewGuid(), Attention = true, Delivery = ReminderDelivery.Pending, UpdatedUtc = updated, Revision = candidate.Revision + 1 };
                Write(connection, transaction, item, false); leases.Add(new(storeId, permit, item, current.WindowsNotifications, current.IncludeDetails));
            }
            lock (state) { EnsurePermitUnderLock(permit); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); }
            return leases;
        }, cancellationToken);
    }
    public bool IsCurrent(ReminderLease lease) { lock (state) return ready && options.Enabled && lease.StoreId == storeId && lease.Generation == generation; }
    public Task CompleteDeliveryAsync(ReminderLease lease, ReminderDelivery delivery, CancellationToken cancellationToken = default)
    {
        if (delivery is ReminderDelivery.Pending or ReminderDelivery.None || !Enum.IsDefined(delivery)) throw new ArgumentException("Choose a terminal reminder delivery outcome.");
        return RunAsync(connection =>
        {
            if (lease.StoreId != storeId) return false;
            using var transaction = connection.BeginTransaction(); var item = ReadOne(connection, transaction, lease.Item.Id);
            if (item is null || item.ClaimId != lease.Item.ClaimId || item.Revision != lease.Item.Revision) return false;
            Write(connection, transaction, item with { Delivery = delivery, Revision = item.Revision + 1 }, false);
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); return true;
        }, cancellationToken);
    }
    public Task ActAsync(Guid id, long expectedRevision, ReminderAction action, int snoozeMinutes = 10, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(action) || snoozeMinutes is < 1 or > 1440) throw new ArgumentException("Choose Dismiss or Snooze, with snooze from 1 to 1440 minutes.");
        var permit = RevokeAndCapture(requireEnabled: true);
        return RunAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(); var item = ReadOne(connection, transaction, id); CheckRevision(item, id, expectedRevision);
            if (!item!.Attention) throw new ReminderException("This reminder is not currently due. Refresh before dismissing or snoozing it.");
            var now = clock.GetUtcNow().ToUniversalTime(); if (now < item.UpdatedUtc) now = item.UpdatedUtc;
            var next = action == ReminderAction.Snooze ? clock.GetUtcNow().AddMinutes(snoozeMinutes).ToUniversalTime() : item.NextDueUtc;
            var changed = item with { NextDueUtc = next, Attention = false, UpdatedUtc = now, Delivery = ReminderDelivery.InApp, Revision = item.Revision + 1 };
            Write(connection, transaction, changed, false);
            lock (state) { EnsurePermitUnderLock(permit); cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); }
            return true;
        }, cancellationToken);
    }
    public Task DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        RevokeAndCapture(requireEnabled: false);
        return RunAsync(connection =>
        {
            using var transaction = connection.BeginTransaction(); CheckRevision(ReadOne(connection, transaction, id), id, expectedRevision);
            using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = "DELETE FROM reminders WHERE id=$id;"; command.Parameters.AddWithValue("$id", id.ToString("N")); command.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested(); transaction.Commit(); return true;
        }, cancellationToken);
    }
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        RevokeAndCapture(requireEnabled: false);
        return RunAsync(connection => { using var command = connection.CreateCommand(); command.CommandText = "DELETE FROM reminders;"; command.ExecuteNonQuery(); return true; }, cancellationToken);
    }
    public Task<int> CountAttentionAsync(CancellationToken cancellationToken = default) => RunAsync(connection =>
    {
        if (!Options.Enabled) return 0; Prune(connection, null, Options);
        return ReadItems(connection, null, cancellationToken).Count(item => item.Attention);
    }, cancellationToken);
    private long RevokeAndCapture(bool requireEnabled)
    {
        lock (state)
        {
            if (requireEnabled && (!ready || !options.Enabled)) throw new ReminderException("Enable local reminders before saving or changing a schedule.");
            return ++generation;
        }
    }
    private void EnsurePermit(long permit) { lock (state) EnsurePermitUnderLock(permit); }
    private void EnsurePermitUnderLock(long permit) { if (!ready || !options.Enabled || generation != permit) throw new ReminderException("Reminder consent or records changed. No stale schedule or notification was approved."); }
    private static void CheckRevision(ReminderItem? item, Guid? id, long expected)
    { if ((id is null && expected != 0) || (id is not null && (item is null || item.Revision != expected))) throw new ReminderException("The reminder changed, expired or was deleted. Refresh before editing or approving an action."); }
    private List<ReminderItem> ReadItems(SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken, Guid? id = null, long? dueTicks = null)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        var predicate = id is not null ? "id=$id" : dueTicks is not null ? "next_due IS NOT NULL AND next_due <= $due" : "1=1";
        command.CommandText = "SELECT id,revision,next_due,payload,updated_utc,attention FROM reminders WHERE " + predicate + " ORDER BY CASE WHEN next_due IS NULL THEN 1 ELSE 0 END,next_due,id LIMIT 201;";
        if (id is not null) command.Parameters.AddWithValue("$id", id.Value.ToString("N"));
        if (dueTicks is not null) command.Parameters.AddWithValue("$due", dueTicks.Value);
        using var reader = command.ExecuteReader(); var items = new List<ReminderItem>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (items.Count == 200) throw new ReminderException("Reminder storage exceeds its 200-record limit; no partial result was returned.");
            var recordId = Guid.ParseExact(reader.GetString(0), "N"); var cipher = (byte[])reader[3]; byte[]? plaintext = null;
            try
            {
                if (cipher.Length is < 1 or > 65536) throw new CryptographicException();
                plaintext = protector.Unprotect(cipher, Purpose(recordId));
                if (plaintext.Length is < 1 or > 32768) throw new CryptographicException();
                var item = JsonSerializer.Deserialize<ReminderItem>(plaintext) ?? throw new CryptographicException(); item.Validate();
                if (item.Id != recordId || item.Revision != reader.GetInt64(1) || item.NextDueUtc?.UtcTicks != (reader.IsDBNull(2) ? null : reader.GetInt64(2)) || item.UpdatedUtc.UtcTicks != reader.GetInt64(4) || (item.Attention ? 1L : 0L) != reader.GetInt64(5)) throw new CryptographicException();
                items.Add(item);
            }
            finally { CryptographicOperations.ZeroMemory(cipher); if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
        }
        return items;
    }
    private ReminderItem? ReadOne(SqliteConnection connection, SqliteTransaction transaction, Guid id)
        => ReadItems(connection, transaction, CancellationToken.None, id: id).SingleOrDefault();
    private void Write(SqliteConnection connection, SqliteTransaction transaction, ReminderItem item, bool insert)
    {
        item.Validate(); var plaintext = JsonSerializer.SerializeToUtf8Bytes(item); byte[]? cipher = null;
        try
        {
            if (plaintext.Length > 32768) throw new ReminderException("This reminder exceeds its protected-content limit.");
            cipher = protector.Protect(plaintext, Purpose(item.Id)); if (cipher.Length is < 1 or > 65536) throw new CryptographicException();
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = insert ? "INSERT INTO reminders(id,revision,next_due,updated_utc,attention,payload) VALUES($id,$revision,$due,$updated,$attention,$payload);"
                : "UPDATE reminders SET revision=$revision,next_due=$due,updated_utc=$updated,attention=$attention,payload=$payload WHERE id=$id;";
            command.Parameters.AddWithValue("$id", item.Id.ToString("N")); command.Parameters.AddWithValue("$revision", item.Revision);
            command.Parameters.AddWithValue("$due", (object?)item.NextDueUtc?.UtcTicks ?? DBNull.Value); command.Parameters.AddWithValue("$updated", item.UpdatedUtc.UtcTicks); command.Parameters.AddWithValue("$attention", item.Attention ? 1 : 0);
            command.Parameters.Add("$payload", SqliteType.Blob).Value = cipher; command.ExecuteNonQuery();
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); if (cipher is not null) CryptographicOperations.ZeroMemory(cipher); }
    }
    private void Prune(SqliteConnection connection, SqliteTransaction? transaction, ReminderOptions current)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        var cutoff = clock.GetUtcNow().AddDays(-current.RetentionDays);
        var expired = ReadItems(connection, transaction, CancellationToken.None).Where(item => item.NextDueUtc is null && item.UpdatedUtc <= cutoff).ToArray();
        command.CommandText = "DELETE FROM reminders WHERE id=$id;";
        var id = command.Parameters.Add("$id", SqliteType.Text);
        foreach (var item in expired) { id.Value = item.Id.ToString("N"); command.ExecuteNonQuery(); }
    }
    private static void CheckCapacity(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*),COALESCE(SUM(LENGTH(payload)),0) FROM reminders;"; using var reader = command.ExecuteReader(); reader.Read();
        if (reader.GetInt32(0) > 200 || reader.GetInt64(1) > 8388608) throw new ReminderException("Reminder storage is full (200 records / 8 MiB protected content). Delete records before saving more; nothing was silently evicted.");
    }
    private async Task<T> RunAsync<T>(Func<SqliteConnection,T> action, CancellationToken cancellationToken, bool requireReady = true)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireReady && !IsReady) throw new ReminderException("Reminder storage is unavailable. Saving and scheduling remain disabled.");
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(DatabasePath) && new FileInfo(DatabasePath).Length > 16777216) throw new ReminderException("Reminder storage exceeds its file limit. It was not read or replaced.");
                Directory.CreateDirectory(paths.Root);
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false, DefaultTimeout = 5 }.ToString()); connection.Open();
                using var command = connection.CreateCommand(); command.CommandText = "PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA secure_delete=ON; PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;"; command.ExecuteNonQuery(); return action(connection);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (ReminderException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            throw new ReminderException("Reminder storage could not be saved or unlocked for this Windows user. No plaintext fallback or empty replacement was used.");
        }
        finally { gate.Release(); }
    }
    private static string Purpose(Guid id) => "JXAssistant.Reminder.v1|" + id.ToString("N");
    public void Dispose() => gate.Dispose();
}
