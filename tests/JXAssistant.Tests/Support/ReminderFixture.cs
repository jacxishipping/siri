using JXAssistant.Core.Reminders;
using JXAssistant.Infrastructure.Reminders;

namespace JXAssistant.Tests.Support;

internal sealed class ReminderClock : TimeProvider
{
    public DateTimeOffset Utc { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private long timestamp;
    public override DateTimeOffset GetUtcNow() => Utc;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public void Advance(TimeSpan duration) { Utc += duration; timestamp += duration.Ticks; }
}
internal sealed class ReminderNotifications : IReminderNotifications
{
    public NotificationState State { get; private set; } = new(false, "Test notifications are disabled.");
    public bool Available { get; set; } = true;
    public bool CleanupSucceeds { get; set; } = true;
    public int ConfigureCalls { get; private set; }
    public int ShowCalls { get; private set; }
    public int RemoveCalls { get; private set; }
    public bool RemoveSucceeds { get; set; } = true;
    public Func<ReminderLease,Func<bool>,CancellationToken,Task<ReminderDelivery>>? Showing { get; set; }
    public event Action? OpenRequested;
    public void Open() => OpenRequested?.Invoke();
    public Task<NotificationState> ConfigureAsync(bool enabled, CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); ConfigureCalls++; State = new(enabled && Available, enabled && !Available ? "Synthetic notifications unavailable." : "Synthetic notifications configured.",enabled || CleanupSucceeds); return Task.FromResult(State); }
    public async Task<ReminderDelivery> ShowAsync(ReminderLease lease, Func<bool> isCurrent, CancellationToken cancellationToken = default)
    { ShowCalls++; if (Showing is not null) return await Showing(lease, isCurrent, cancellationToken); return isCurrent() ? ReminderDelivery.WindowsAccepted : ReminderDelivery.Revoked; }
    public Task<bool> RemoveAsync(Guid? id, CancellationToken cancellationToken = default) { RemoveCalls++; return Task.FromResult(RemoveSucceeds); }
}
internal sealed class ReminderFixture : IDisposable
{
    public TemporaryWorkspace Workspace { get; } = new();
    public PersonalProtector Protector { get; } = new();
    public ReminderClock Clock { get; } = new();
    public ReminderNotifications Notifications { get; } = new();
    public SqliteReminderRepository Store { get; }
    public ReminderService Service { get; }
    public string DatabasePath => Path.Combine(Workspace.Paths.Root, "reminders.db");
    public ReminderFixture() { Store = new(Workspace.Paths, Protector, Clock); Service = new(Store, Notifications, Clock); }
    public ReminderDraft Draft(int minutes = 1, ReminderRepeat repeat = ReminderRepeat.Once, string title = "Synthetic reminder")
    { var due = Clock.Utc.AddMinutes(minutes); return new(title, "Owned test content only", new("UTC", DateOnly.FromDateTime(due.DateTime), TimeOnly.FromDateTime(due.DateTime), repeat)); }
    public async Task EnableAsync(bool windows = false) { await Service.InitializeAsync(); await Service.SetOptionsAsync(new(true, windows)); }
    public void Dispose() { Service.DisposeAsync().AsTask().GetAwaiter().GetResult(); Store.Dispose(); Protector.Dispose(); Workspace.Dispose(); }
}
