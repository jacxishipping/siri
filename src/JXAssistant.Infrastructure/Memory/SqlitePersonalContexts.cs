using JXAssistant.Core.Memory;

namespace JXAssistant.Infrastructure.Memory;

public sealed partial class SqlitePersonalStore : IPersonalContextSource
{
    private long contextEpoch;
    private long issuedContextEpoch;
    private long issuedContextTimestamp;
    private PersonalContextSnapshot? issuedContext;
    public event Action? ContextInvalidated;
    public long ContextVersion { get { lock (state) return contextEpoch; } }
    private void InvalidatePersonalContexts()
    {
        lock (state) { contextEpoch++; issuedContext = null; issuedImport = null; importBaseline = []; }
        NotifyPersonalContextInvalidated();
    }
    private void NotifyPersonalContextInvalidated()
    {
        var handlers = ContextInvalidated?.GetInvocationList();
        if (handlers is null) return;
        foreach (var handler in handlers)
            try { ((Action)handler)(); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
    }
    public void RevokeContext(PersonalContextSnapshot snapshot)
    {
        lock (state)
        {
            if (!ReferenceEquals(snapshot, issuedContext)) return;
            issuedContext = null;
        }
    }
    public bool IsContextCurrent(PersonalContextSnapshot snapshot)
    {
        lock (state)
        {
            var elapsed = clock.GetElapsedTime(issuedContextTimestamp, clock.GetTimestamp());
            return snapshot is not null && ready && ReferenceEquals(snapshot, issuedContext) && issuedContextEpoch == contextEpoch
                && elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(2)
                && snapshot.Records.All(item => options.Allows(item.Kind) && item.CreatedUtc > clock.GetUtcNow().AddDays(-options.RetentionDays));
        }
    }
    public Task<PersonalContextSnapshot> PrepareContextAsync(IReadOnlyList<PersonalContextReference> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var references = records.Take(PersonalContextRules.MaximumRecords + 1).ToArray();
        if (references.Length is < 1 or > PersonalContextRules.MaximumRecords || references.Any(item => item is null || item.Id == Guid.Empty || item.Revision < 1)
            || references.Select(item => item.Id).Distinct().Count() != references.Length)
            throw new PersonalDataException("Select one to four distinct current saved records.");
        long permit; lock (state) permit = contextEpoch;
        return RunAsync(connection =>
        {
            Prune(connection, null, Options);
            var items = references.Select(reference =>
            {
                var item = ReadOne(connection, null, reference.Id);
                if (item is null || item.Revision != reference.Revision) throw new PersonalDataException("A selected saved record changed, expired or was deleted. Search and select it again; nothing was sent.");
                return item;
            }).ToArray();
            var snapshot = PersonalContextSnapshot.Create(items);
            lock (state)
            {
                if (!ready || permit != contextEpoch || items.Any(item => !options.Allows(item.Kind)))
                    throw new PersonalDataException("Personal data permission changed. Review the current records again; nothing was sent.");
                cancellationToken.ThrowIfCancellationRequested();
                issuedContext = snapshot; issuedContextEpoch = contextEpoch; issuedContextTimestamp = clock.GetTimestamp();
            }
            return snapshot;
        }, cancellationToken);
    }
    public Task ValidateContextAsync(PersonalContextSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return RunAsync(connection =>
        {
            if (!IsContextCurrent(snapshot)) throw new PersonalDataException("Saved-context review expired or was revoked. Review again; nothing was sent.");
            using var policy = connection.CreateCommand();
            policy.CommandText = "SELECT history,memory,retention FROM personal_options WHERE id=1;";
            using (var reader = policy.ExecuteReader())
            {
                if (!reader.Read() || reader.GetInt32(0) is < 0 or > 1 || reader.GetInt32(1) is < 0 or > 1 || new PersonalOptions(reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetInt32(2)) != Options)
                    throw new PersonalDataException("Persisted privacy settings changed. Refresh personal storage before sending saved context.");
            }
            Prune(connection, null, Options);
            foreach (var expected in snapshot.Records)
                if (ReadOne(connection, null, expected.Id) != expected)
                    throw new PersonalDataException("A selected saved record changed, expired or was deleted. Review its current contents again; nothing was sent.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsContextCurrent(snapshot)) throw new PersonalDataException("Saved-context permission changed during validation. Nothing was sent.");
            return true;
        }, cancellationToken);
    }
}
