using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace JXAssistant.Core.Reminders;

public enum ReminderRepeat { Once, Daily, Weekly }
public enum ReminderDelivery { None, Pending, InApp, WindowsAccepted, Unavailable, Uncertain, QuietHours, Revoked, Coalesced }
public enum ReminderAction { Dismiss, Snooze }
public sealed class ReminderException(string message) : Exception(message);
public sealed record ReminderOptions(bool Enabled = false, bool WindowsNotifications = false, bool IncludeDetails = false,
    bool QuietHours = false, int QuietStart = 22, int QuietEnd = 8, int RetentionDays = 30)
{
    public void Validate()
    {
        if ((!Enabled && WindowsNotifications) || (!WindowsNotifications && IncludeDetails) || QuietStart is < 0 or > 23 || QuietEnd is < 0 or > 23
            || (QuietHours && QuietStart == QuietEnd) || RetentionDays is < 1 or > 365)
            throw new ArgumentException("Enable reminders before Windows alerts, allow alerts before sharing details, use distinct quiet-hour boundaries (0-23), and choose retention from 1 to 365 days.");
    }
    public bool IsQuiet(DateTimeOffset utc, TimeZoneInfo zone)
    {
        if (!QuietHours) return false;
        var hour = TimeZoneInfo.ConvertTime(utc, zone).Hour;
        return QuietStart < QuietEnd ? hour >= QuietStart && hour < QuietEnd : hour >= QuietStart || hour < QuietEnd;
    }
}
public sealed record ReminderSchedule(string ZoneId, DateOnly FirstDate, TimeOnly LocalTime, ReminderRepeat Repeat, bool LaterAmbiguous = false)
{
    public DateTimeOffset FirstDueUtc() => Resolve(FirstDate, rejectInvalid: true)!.Value;
    private DateTimeOffset? Resolve(DateOnly date, bool rejectInvalid)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(ZoneId);
        var local = date.ToDateTime(LocalTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            if (rejectInvalid) throw new ArgumentException("That local time does not exist because the clock changes. Choose a valid local time.");
            return null;
        }
        if (zone.IsAmbiguousTime(local))
        {
            var choices = zone.GetAmbiguousTimeOffsets(local).Select(offset => new DateTimeOffset(local, offset).ToUniversalTime()).Order().ToArray();
            return LaterAmbiguous ? choices[^1] : choices[0];
        }
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
    public DateTimeOffset? NextAfter(DateTimeOffset utc)
    {
        if (Repeat == ReminderRepeat.Once) return null;
        var step = Repeat == ReminderRepeat.Daily ? 1 : 7;
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(ZoneId)).DateTime);
        var elapsed = localDate.DayNumber - FirstDate.DayNumber;
        var candidate = FirstDate.AddDays(Math.Max(0, elapsed / step) * step);
        for (var attempt = 0; attempt < 8; attempt++, candidate = candidate.AddDays(step))
        {
            var due = Resolve(candidate, rejectInvalid: false);
            if (due > utc) return due;
        }
        throw new ReminderException("The recurring schedule could not be advanced. Edit the reminder; no occurrence was automatically retried.");
    }
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ZoneId) || ZoneId.Length > 128 || ZoneId.Any(char.IsControl) || !Enum.IsDefined(Repeat))
            throw new ArgumentException("Choose a valid scheduling zone and recurrence.");
        _ = FirstDueUtc();
    }
}
public sealed record ReminderDraft(string Title, string Text, ReminderSchedule Schedule)
{
    public DateTimeOffset DueUtc => Schedule.FirstDueUtc();
    public void Validate(DateTimeOffset now)
    {
        ReminderRules.Text(Title, 120, title: true); ReminderRules.Text(Text, 2000); Schedule.Validate();
        if (DueUtc <= now || DueUtc > now.AddDays(730)) throw new ArgumentException("Choose a future due time within the next 730 days. If the preview became overdue, prepare it again.");
    }
}
public sealed record ReminderItem(Guid Id, string Title, string Text, ReminderSchedule Schedule, DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc, DateTimeOffset? NextDueUtc, DateTimeOffset? LastOccurrenceUtc, Guid? ClaimId,
    bool Attention, ReminderDelivery Delivery, long Revision)
{
    [JsonIgnore]
    public string State => Attention ? "Due" : NextDueUtc is null ? "Done" : "Scheduled";
    [JsonIgnore]
    public string Label => $"{State} | {(NextDueUtc is null ? "No next occurrence" : NextDueUtc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))} | {Title}";
    public void Validate()
    {
        ReminderRules.Text(Title, 120, title: true); ReminderRules.Text(Text, 2000); Schedule.Validate();
        if (Id == Guid.Empty || Revision < 1 || CreatedUtc.Offset != TimeSpan.Zero || UpdatedUtc.Offset != TimeSpan.Zero || UpdatedUtc < CreatedUtc
            || (NextDueUtc is not null && NextDueUtc.Value.Offset != TimeSpan.Zero) || (LastOccurrenceUtc is not null && LastOccurrenceUtc.Value.Offset != TimeSpan.Zero)
            || !Enum.IsDefined(Delivery) || (ClaimId is null) != (LastOccurrenceUtc is null) || ClaimId == Guid.Empty
            || (Attention && ClaimId is null) || (Delivery == ReminderDelivery.Pending && !Attention))
            throw new ReminderException("A reminder record is invalid. No content or action was loaded.");
    }
}
public sealed record ReminderLease(Guid StoreId, long Generation, ReminderItem Item, bool WindowsNotifications, bool IncludeDetails);
public sealed record NotificationState(bool Available, string Message, bool CleanupVerified = true);
public interface IReminderNotifications
{
    NotificationState State { get; }
    event Action? OpenRequested;
    Task<NotificationState> ConfigureAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<ReminderDelivery> ShowAsync(ReminderLease lease, Func<bool> isCurrent, CancellationToken cancellationToken = default);
    Task<bool> RemoveAsync(Guid? id, CancellationToken cancellationToken = default);
}
public interface IReminderRepository
{
    bool IsReady { get; }
    ReminderOptions Options { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SetOptionsAsync(ReminderOptions options, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReminderItem>> SearchAsync(string query, CancellationToken cancellationToken = default);
    Task<ReminderItem> SaveAsync(Guid? id, long expectedRevision, ReminderDraft draft, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReminderLease>> ClaimDueAsync(int maximum, CancellationToken cancellationToken = default);
    bool IsCurrent(ReminderLease lease);
    Task CompleteDeliveryAsync(ReminderLease lease, ReminderDelivery delivery, CancellationToken cancellationToken = default);
    Task ActAsync(Guid id, long expectedRevision, ReminderAction action, int snoozeMinutes = 10, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
    Task<int> CountAttentionAsync(CancellationToken cancellationToken = default);
}
public static class ReminderRules
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public static void Text(string text, int maximum, bool title = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Any(character => char.IsControl(character) && (title || character is not '\r' and not '\n' and not '\t')))
            throw new ArgumentException($"Enter {(title ? "a title" : "text")} of 1 to {maximum} characters without unsupported controls.");
        try { _ = StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { throw new ArgumentException("Text contains an incomplete Unicode character."); }
    }
}
