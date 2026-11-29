using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;

namespace JXAssistant.Tests.Support;

internal sealed class PersonalContextClock : TimeProvider
{
    private long utcTicks = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero).UtcTicks;
    private long timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);
    public override long GetTimestamp() => Interlocked.Read(ref timestamp);
    public void Advance(TimeSpan duration) { Interlocked.Add(ref utcTicks, duration.Ticks); Interlocked.Add(ref timestamp, duration.Ticks); }
    public void MoveWall(TimeSpan duration) => Interlocked.Add(ref utcTicks, duration.Ticks);
}
internal sealed class PersonalContextFixture : IDisposable
{
    public TemporaryWorkspace Workspace { get; } = new();
    public PersonalProtector Protector { get; } = new();
    public PersonalContextClock Clock { get; } = new();
    public SqlitePersonalStore Store { get; }
    public string DatabasePath => Path.Combine(Workspace.Paths.Root, "personal.db");
    public PersonalContextFixture() => Store = new(Workspace.Paths, Protector, Clock);
    public async Task<PersonalItem> Ready(string text = "fixture-memory-canary", string title = "Fixture preference")
    {
        await Store.InitializeAsync(); await Store.SetOptionsAsync(new(true, true));
        return await Store.SaveMemoryAsync(null, 0, title, text);
    }
    public void Dispose() { Store.Dispose(); Protector.Dispose(); Workspace.Dispose(); }
}
