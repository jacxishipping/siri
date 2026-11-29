using System.Text;

namespace JXAssistant.Core.Memory;

public enum PersonalKind { History, Memory }
public enum PersonalOrigin { Local, Imported }
public sealed record PersonalOptions(bool HistoryEnabled = false, bool MemoryEnabled = false, int RetentionDays = 30)
{
    public bool Allows(PersonalKind kind) => kind switch
    {
        PersonalKind.History => HistoryEnabled,
        PersonalKind.Memory => MemoryEnabled,
        _ => false
    };
    public void Validate()
    {
        if (RetentionDays is < 1 or > 365) throw new ArgumentException("Retention must be between 1 and 365 days.");
    }
}
public sealed record HistoryTicket(Guid Store, long Generation);
public sealed record PersonalItem(Guid Id, PersonalKind Kind, string Title, string Text,
    DateTimeOffset CreatedUtc, DateTimeOffset ModifiedUtc, long Revision, PersonalOrigin Origin = PersonalOrigin.Local);
public sealed record PersonalMatch(Guid Id, PersonalKind Kind, string Title, DateTimeOffset CreatedUtc, long Revision, PersonalOrigin Origin = PersonalOrigin.Local)
{
    public string Label => $"{(Origin == PersonalOrigin.Imported ? "Imported external data | " : "")}{CreatedUtc.ToLocalTime():g} | {Title}";
}
public sealed class PersonalDataException(string message) : Exception(message);

public interface IPersonalStore
{
    PersonalOptions Options { get; }
    bool IsReady { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    HistoryTicket? BeginHistory();
    Task<bool> RecordTurnAsync(HistoryTicket? ticket, string prompt, string answer, CancellationToken cancellationToken = default);
    Task SetOptionsAsync(PersonalOptions options, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PersonalMatch>> SearchAsync(PersonalKind kind, string query, CancellationToken cancellationToken = default);
    Task<PersonalItem?> ReadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PersonalItem> SaveMemoryAsync(Guid? id, long expectedRevision, string title, string text, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task ClearAsync(PersonalKind kind, CancellationToken cancellationToken = default);
    Task PruneAsync(CancellationToken cancellationToken = default);
    Task<byte[]> ExportAsync(PersonalKind kind, CancellationToken cancellationToken = default);
}

public interface IPersonalExporter
{
    Task WriteAsync(string destination, ReadOnlyMemory<byte> json, CancellationToken cancellationToken = default);
}

public static class PersonalRules
{
    public const int MaximumItemsPerKind = 200;
    public const int MaximumMemoryCharacters = 8000;
    public const int MaximumPromptCharacters = 16000;
    public const int MaximumAnswerCharacters = 131072;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public static void ValidateText(string text, int maximum, bool title = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Any(character => char.IsControl(character) && (title || character is not '\r' and not '\n' and not '\t')))
            throw new ArgumentException(title ? "Enter a title of 1 to 120 characters without control characters." : $"Enter text of 1 to {maximum} characters without unsupported control characters.");
        try { _ = StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { throw new ArgumentException("Text contains an incomplete Unicode character."); }
    }
    public static void ValidateItem(PersonalItem item)
    {
        if (item.Id == Guid.Empty || !Enum.IsDefined(item.Kind) || item.Revision < 1 || !Enum.IsDefined(item.Origin) || item.CreatedUtc.Offset != TimeSpan.Zero
            || item.ModifiedUtc.Offset != TimeSpan.Zero || item.ModifiedUtc < item.CreatedUtc)
            throw new PersonalDataException("A personal record is invalid. No content was loaded.");
        ValidateText(item.Title, 120, true);
        ValidateText(item.Text, MaximumPromptCharacters + MaximumAnswerCharacters + 32);
        if (item.Kind == PersonalKind.Memory) ValidateText(item.Text, MaximumMemoryCharacters);
    }
    public static string TurnTitle(string prompt)
    {
        var title = new string(prompt.Where(character => !char.IsControl(character)).Take(100).ToArray()).Trim();
        if (title.Length > 0 && char.IsHighSurrogate(title[^1])) title = title[..^1];
        return string.IsNullOrWhiteSpace(title) ? "Conversation turn" : title;
    }
}
