using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core.Memory;
using Microsoft.Data.Sqlite;

namespace JXAssistant.Infrastructure.Memory;

public sealed partial class SqlitePersonalStore : IPersonalImportStore
{
    private PersonalImportReview? issuedImport;
    private long issuedImportEpoch;
    private long issuedImportTimestamp;
    private PersonalItem[] importBaseline = [];

    public Task<PersonalImportReview> PrepareImportAsync(ReadOnlyMemory<byte> json, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = PersonalImportRules.Parse(json, clock.GetUtcNow());
        long permit; lock (state) permit = contextEpoch;
        return RunAsync(connection =>
        {
            var policy = Options;
            if (!policy.Allows(document.Kind)) throw new PersonalDataException("Enable storage for this record type separately before importing. Import never enables it.");
            ValidateImportPolicy(connection, null, policy);
            var baseline = ReadKind(connection, document.Kind, cancellationToken).ToArray();
            var keys = baseline.Select(ImportKey).ToHashSet(StringComparer.Ordinal);
            var cutoff = clock.GetUtcNow().AddDays(-policy.RetentionDays);
            var entries = document.Entries.Select(source => source.CreatedUtc <= cutoff
                ? new PersonalImportEntry(source, null, PersonalImportDisposition.Expired)
                : !keys.Add(ImportKey(source)) ? new PersonalImportEntry(source, null, PersonalImportDisposition.Duplicate)
                : new PersonalImportEntry(source, source with { Id = Guid.NewGuid(), Revision = 1, Origin = PersonalOrigin.Imported }, PersonalImportDisposition.Add)).ToArray();
            var review = new PersonalImportReview(document, entries, policy);
            if (baseline.Length + review.AddCount > PersonalRules.MaximumItemsPerKind)
                throw new PersonalDataException("Import would exceed 200 records of this type. Nothing was imported or evicted; delete records or apply retention, then review again.");
            lock (state)
            {
                if (!ready || permit != contextEpoch || options != policy) throw StaleImport();
                cancellationToken.ThrowIfCancellationRequested();
                issuedImport = review; issuedImportEpoch = contextEpoch; issuedImportTimestamp = clock.GetTimestamp(); importBaseline = baseline;
            }
            return review;
        }, cancellationToken);
    }
    public void RevokeImport(PersonalImportReview review)
    {
        lock (state) if (ReferenceEquals(issuedImport, review)) { issuedImport = null; importBaseline = []; }
    }
    public Task<int> CommitImportAsync(PersonalImportReview review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        long permit; long timestamp; PersonalItem[] baseline;
        lock (state)
        {
            if (!ReferenceEquals(review, issuedImport)) throw StaleImport();
            permit = issuedImportEpoch; timestamp = issuedImportTimestamp; baseline = importBaseline;
            issuedImport = null; importBaseline = [];
            ValidateImportPermit(review, permit, timestamp);
        }
        return RunAsync(connection =>
        {
            lock (state) ValidateImportPermit(review, permit, timestamp);
            using var transaction = connection.BeginTransaction();
            ValidateImportPolicy(connection, transaction, review.Policy);
            if (!ReadKind(connection, review.Kind, cancellationToken, transaction).SequenceEqual(baseline)) throw StaleImport();
            foreach (var entry in review.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Disposition == PersonalImportDisposition.Add && entry.Target is { } target) Insert(connection, transaction, target, update: false);
            }
            CheckCapacity(connection, transaction);
            lock (state)
            {
                ValidateImportPermit(review, permit, timestamp);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                contextEpoch++; issuedContext = null; issuedImport = null; importBaseline = [];
            }
            NotifyPersonalContextInvalidated();
            return review.AddCount;
        }, cancellationToken);
    }
    private void ValidateImportPermit(PersonalImportReview review, long permit, long timestamp)
    {
        var elapsed = clock.GetElapsedTime(timestamp, clock.GetTimestamp());
        if (!ready || permit != contextEpoch || options != review.Policy || !options.Allows(review.Kind) || elapsed < TimeSpan.Zero || elapsed >= TimeSpan.FromMinutes(2)
            || review.Entries.Any(entry => entry.Target is { } target && target.CreatedUtc <= clock.GetUtcNow().AddDays(-options.RetentionDays))) throw StaleImport();
    }
    private static void ValidateImportPolicy(SqliteConnection connection, SqliteTransaction? transaction, PersonalOptions policy)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT history,memory,retention FROM personal_options WHERE id=1;";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(0) is < 0 or > 1 || reader.GetInt32(1) is < 0 or > 1
            || new PersonalOptions(reader.GetInt32(0) == 1, reader.GetInt32(1) == 1, reader.GetInt32(2)) != policy) throw StaleImport();
    }
    private static string ImportKey(PersonalItem item)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { item.Kind, item.Title, item.Text, item.CreatedUtc, item.ModifiedUtc });
        try { return Convert.ToHexString(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private static PersonalDataException StaleImport() => new("Import review changed, expired or was revoked. Nothing from this attempt was committed; select and review the source again.");
}
