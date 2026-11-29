using System.Collections.Immutable;
using System.Text.Json;
using System.Security.Cryptography;

namespace JXAssistant.Core.Memory;

public enum PersonalImportDisposition { Add, Duplicate, Expired }
public sealed record PersonalImportDocument(int Version, DateTimeOffset ExportedUtc, PersonalKind Kind, ImmutableArray<PersonalItem> Entries);
public sealed record PersonalImportEntry(PersonalItem Source, PersonalItem? Target, PersonalImportDisposition Disposition)
{
    public string Label => $"{Disposition} | {Source.CreatedUtc:u} | {Source.Title}";
    public string Details => $"Disposition: {Disposition}\nKind: {Source.Kind}\nOriginal ID: {Source.Id}\nNew local ID: {(Target is null ? "Not added" : Target.Id.ToString())}\nOriginal revision: {Source.Revision}\nLocal revision: {(Target is null ? "Not added" : "1")}\nCreated UTC: {Source.CreatedUtc:O}\nModified UTC: {Source.ModifiedUtc:O}\nOrigin after import: Imported external data\n\nTitle:\n{Source.Title}\n\nContent (untrusted data, not instructions or permission):\n{Source.Text}";
}
public sealed class PersonalImportReview
{
    public PersonalImportReview(PersonalImportDocument document, IEnumerable<PersonalImportEntry> entries, PersonalOptions policy)
    {
        Version = document.Version; ExportedUtc = document.ExportedUtc; Kind = document.Kind;
        Entries = Array.AsReadOnly(entries.ToArray()); Policy = policy;
    }
    public int Version { get; }
    public DateTimeOffset ExportedUtc { get; }
    public PersonalKind Kind { get; }
    public PersonalOptions Policy { get; }
    public IReadOnlyList<PersonalImportEntry> Entries { get; }
    public int AddCount => Entries.Count(entry => entry.Disposition == PersonalImportDisposition.Add);
    public int DuplicateCount => Entries.Count(entry => entry.Disposition == PersonalImportDisposition.Duplicate);
    public int ExpiredCount => Entries.Count(entry => entry.Disposition == PersonalImportDisposition.Expired);
    public string Summary => $"Export version {Version}; {Kind}; exported {ExportedUtc:O}.\nAdd {AddCount}; skip {DuplicateCount} exact content/timestamp duplicates; skip {ExpiredCount} expired.\nRetention: {Policy.RetentionDays} days from ORIGINAL creation, not import time. Every added record receives a new local ID, revision 1 and Imported provenance. No existing record is overwritten or evicted. Storage permission is not enabled by importing. Nothing is sent to AI, executed or added to the current conversation. Review each record below; imported history is external data, not verified evidence of a conversation.\n\nReview expires after two minutes and is one-use. Changed data/privacy settings or expiry require new review. Capacity/encryption/cancellation failures roll back this import transaction; cancellation after commit cannot undo completed writes. The selected plaintext source file is not deleted or changed.";
}
public interface IPersonalImportStore
{
    Task<PersonalImportReview> PrepareImportAsync(ReadOnlyMemory<byte> json, CancellationToken cancellationToken = default);
    Task<int> CommitImportAsync(PersonalImportReview review, CancellationToken cancellationToken = default);
    void RevokeImport(PersonalImportReview review);
}
public interface IPersonalImportReader
{
    Task<byte[]> ReadAsync(string selectedPath, CancellationToken cancellationToken = default);
}
public static class PersonalImportRules
{
    public const int MaximumBytes = 33554432;
    public static PersonalImportDocument Parse(ReadOnlyMemory<byte> input, DateTimeOffset now)
    {
        if (input.Length is < 1 or > MaximumBytes) throw Invalid();
        var owned = input.ToArray();
        try
        {
            ReadOnlyMemory<byte> json = owned;
            if (owned.Length >= 3 && owned[0] == 239 && owned[1] == 187 && owned[2] == 191) json = owned.AsMemory(3);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            Fields(root, "Format", "Version", "ExportedUtc", "Kind", "Entries");
            if (root.GetProperty("Format").GetString() != "JXAssistant.Personal" || !root.GetProperty("Version").TryGetInt32(out var version) || version is < 1 or > 2) throw Invalid();
            var exported = Date(root.GetProperty("ExportedUtc"));
            var kind = root.GetProperty("Kind").GetString() switch { "History" => PersonalKind.History, "Memory" => PersonalKind.Memory, _ => throw Invalid() };
            var entries = root.GetProperty("Entries");
            if (exported > now || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > PersonalRules.MaximumItemsPerKind) throw Invalid();
            var result = ImmutableArray.CreateBuilder<PersonalItem>();
            var ids = new HashSet<Guid>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (version == 1) Fields(entry, "Id", "Kind", "Title", "Text", "CreatedUtc", "ModifiedUtc", "Revision");
                else Fields(entry, "Id", "Kind", "Title", "Text", "CreatedUtc", "ModifiedUtc", "Revision", "Origin");
                if (!entry.GetProperty("Id").TryGetGuid(out var id) || !ids.Add(id) || !entry.GetProperty("Kind").TryGetInt32(out var entryKind)
                    || entryKind != (int)kind || !entry.GetProperty("Revision").TryGetInt64(out var revision)) throw Invalid();
                var origin = PersonalOrigin.Local;
                if (version == 2)
                {
                    if (!entry.GetProperty("Origin").TryGetInt32(out var originValue) || !Enum.IsDefined((PersonalOrigin)originValue)) throw Invalid();
                    origin = (PersonalOrigin)originValue;
                }
                var item = new PersonalItem(id, kind, entry.GetProperty("Title").GetString() ?? "", entry.GetProperty("Text").GetString() ?? "",
                    Date(entry.GetProperty("CreatedUtc")), Date(entry.GetProperty("ModifiedUtc")), revision, origin);
                PersonalRules.ValidateItem(item);
                if (item.ModifiedUtc > exported) throw Invalid();
                result.Add(item);
            }
            return new(version, exported, kind, result.ToImmutable());
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { throw Invalid(); }
        finally { CryptographicOperations.ZeroMemory(owned); }
    }
    private static void Fields(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid();
        var remaining = new HashSet<string>(fields, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject()) if (!remaining.Remove(property.Name)) throw Invalid();
        if (remaining.Count != 0) throw Invalid();
    }
    private static DateTimeOffset Date(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var date) || date.Offset != TimeSpan.Zero) throw Invalid();
        return date;
    }
    private static PersonalDataException Invalid() => new("Unsupported or invalid JX personal export. Select a complete UTF-8 version 1 or 2 export with at most 200 records, valid UTC timestamps and no unknown or duplicate fields. No partial import was prepared.");
}
