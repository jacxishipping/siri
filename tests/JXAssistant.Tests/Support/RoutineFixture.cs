using System.Collections.Immutable;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Routines;
using JXAssistant.Infrastructure.Routines;

namespace JXAssistant.Tests.Support;

internal sealed class RoutineClock : TimeProvider
{
    public DateTimeOffset Utc { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private long timestamp;
    public override DateTimeOffset GetUtcNow() => Utc;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public void Advance(TimeSpan duration, bool utc = true) { timestamp += duration.Ticks; if (utc) Utc += duration; }
}
internal sealed class RoutineBackend : ICommandBackend
{
    private sealed record State : CommandState;
    public List<CommandRequest> Prepared { get; } = [];
    public List<CommandRequest> Executed { get; } = [];
    public Func<CommandRequest, CancellationToken, Task>? Preparing { get; set; }
    public Func<CommandRequest, CancellationToken, Task<CommandResult>>? Executing { get; set; }
    public async Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
    {
        Prepared.Add(request); if (Preparing is not null) await Preparing(request, token);
        return new(request, "Exact synthetic action", request.ToString()!, new State());
    }
    public async Task<CommandResult> ExecuteAsync(PreparedCommand prepared, PermissionSnapshot permission, CancellationToken token)
    {
        Executed.Add(prepared.Request);
        return Executing is null ? new(CommandStatus.Verified, "Synthetic verified result.", "Transient secret output") : await Executing(prepared.Request, token);
    }
}
internal sealed class RoutineStoreSpy(IRoutineStore inner) : IRoutineStore
{
    public bool FailWrites { get; set; }
    public Func<RoutineRun, Task>? Recording { get; set; }
    public bool IsReady => inner.IsReady;
    public RoutineOptions Options => inner.Options;
    public Task InitializeAsync(CancellationToken token = default) => inner.InitializeAsync(token);
    public Task SetOptionsAsync(RoutineOptions options, CancellationToken token = default) => inner.SetOptionsAsync(options, token);
    public Task<IReadOnlyList<RoutineDefinition>> GetDefinitionsAsync(CancellationToken token = default) => inner.GetDefinitionsAsync(token);
    public Task<RoutineDefinition> SaveAsync(RoutineDefinition definition, CancellationToken token = default) => inner.SaveAsync(definition, token);
    public Task DeleteAsync(Guid id, long expectedRevision, CancellationToken token = default) => inner.DeleteAsync(id, expectedRevision, token);
    public RoutineHistoryTicket? BeginHistory() => inner.BeginHistory();
    public async Task<bool> RecordAsync(RoutineHistoryTicket ticket, RoutineRun run, CancellationToken token = default)
    {
        if (Recording is not null) await Recording(run);
        if (FailWrites) throw new RoutineException("Synthetic storage failure.");
        return await inner.RecordAsync(ticket, run, token);
    }
    public Task<IReadOnlyList<RoutineRun>> GetHistoryAsync(CancellationToken token = default) => inner.GetHistoryAsync(token);
    public Task ClearHistoryAsync(CancellationToken token = default) => inner.ClearHistoryAsync(token);
}
internal sealed class RoutineFixture : IDisposable
{
    public TemporaryWorkspace Workspace { get; } = new();
    public PersonalProtector Protector { get; } = new();
    public RoutineClock Clock { get; } = new();
    public CommandPermissions Permissions { get; } = new();
    public RoutineBackend Backend { get; } = new();
    public CommandBroker Broker { get; }
    public SqliteRoutineStore Store { get; }
    public RoutineStoreSpy Spy { get; }
    public RoutineRunner Runner { get; }
    public string DatabasePath => Path.Combine(Workspace.Paths.Root, "routines.db");
    public RoutineFixture()
    {
        Store = new(Workspace.Paths, Protector, Clock); Spy = new(Store); Broker = new(Permissions, Backend, Clock); Runner = new(Broker, Permissions, Spy, Clock);
    }
    public RoutineDefinition Draft(params CommandRequest[] commands) => new(Guid.NewGuid(), 0, "Synthetic Start work", commands.Select(RoutineAction.FromCommand).ToImmutableArray(), Clock.Utc, Clock.Utc);
    public async Task EnableAsync(bool definitions = true, bool history = true)
    {
        await Store.InitializeAsync(); await Store.SetOptionsAsync(new(definitions, history));
        foreach (var capability in new[] { CommandCapability.Applications, CommandCapability.Audio, CommandCapability.Clipboard, CommandCapability.ScopedFiles }) Permissions.SetAllowed(capability, true);
        Permissions.SetFileRoot(Path.Combine(Workspace.Paths.Root, "owned-scope"));
    }
    public void Dispose() { Runner.Dispose(); Broker.Dispose(); Store.Dispose(); Protector.Dispose(); Workspace.Dispose(); }
}
