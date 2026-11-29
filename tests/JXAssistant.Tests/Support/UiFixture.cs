using System.Collections.Immutable;
using JXAssistant.Core.Automation;

namespace JXAssistant.Tests.Support;

internal static class UiFixture
{
    public static readonly UiWindow Window = new(10, 20, 30, 40, "Owned fixture", UiRules.Hash("Owned fixture"), "fixture");
    public static readonly UiElement Edit = Element(1, 50004, "Input", setValue: true);
    public static readonly UiElement Button = Element(2, 50000, "Apply", invoke: true);
    public static readonly UiElement Result = Element(3, 50020, "Ready");
    public static UiElement Element(int id, int type, string name, bool setValue = false, bool invoke = false) =>
        new(Window.Key, [42, id], type, name, UiRules.Hash(name), id.ToString(), UiRules.Hash(id.ToString()), false, true, setValue, invoke);
    public static UiPlan Plan(params UiDraft[] steps) => new("Manually entered fixture task", [.. steps]);
    public static UiDraft Set(string text = "fixture value") => new(UiActionKind.SetValue, Edit, text);
    public static UiDraft Invoke(string expected = "Applied") => new(UiActionKind.Invoke, Button, "", Result, expected);
    public static UiPermissions Permissions(bool actions = true)
    {
        var permission = new UiPermissions(); permission.SetRead(true); permission.SelectWindow(Window);
        if (actions) permission.SetActions(true);
        return permission;
    }
    public static async Task WaitForAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }
}

internal sealed class UiBackend : IUiAutomationBackend
{
    public int Finds, Inspects, Prepares;
    public ImmutableArray<UiWindow> Found = [UiFixture.Window];
    public UiTree Tree = new(UiFixture.Window, [UiFixture.Edit, UiFixture.Button, UiFixture.Result], false);
    public List<UiPreparedStep> Executions { get; } = [];
    public Func<CancellationToken, Task<ImmutableArray<UiWindow>>>? FindHandler;
    public Func<CancellationToken, Task<UiTree>>? InspectHandler;
    public Func<UiPlan, CancellationToken, Task<ImmutableArray<UiPreparedStep>>>? PrepareHandler;
    public Func<UiPreparedStep, CancellationToken, Task<UiOutcome>>? ExecuteHandler;
    public Task<ImmutableArray<UiWindow>> FindWindowsAsync(string processName, UiPermissionSnapshot permission, CancellationToken token)
    { Finds++; return FindHandler?.Invoke(token) ?? Task.FromResult(Found); }
    public Task<UiTree> InspectAsync(UiPermissionSnapshot permission, CancellationToken token)
    { Inspects++; return InspectHandler?.Invoke(token) ?? Task.FromResult(Tree); }
    public Task<ImmutableArray<UiPreparedStep>> PrepareAsync(UiPlan plan, UiPermissionSnapshot permission, CancellationToken token)
    {
        Prepares++;
        return PrepareHandler?.Invoke(plan, token) ?? Task.FromResult(plan.Steps.Select(draft =>
            new UiPreparedStep(draft, draft.Kind == UiActionKind.SetValue ? UiRules.Hash("") : "", draft.Check?.NameHash ?? "")).ToImmutableArray());
    }
    public Task<UiOutcome> ExecuteAsync(UiPreparedStep step, UiPermissionSnapshot permission, CancellationToken token)
    { Executions.Add(step); return ExecuteHandler?.Invoke(step, token) ?? Task.FromResult(new UiOutcome(UiOutcomeKind.Verified, "Owned fixture outcome verified.")); }
}

internal sealed class UiClock : TimeProvider
{
    private readonly List<Lease> leases = [];
    private long timestamp = TimeSpan.TicksPerSecond;
    public DateTimeOffset Utc = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public override DateTimeOffset GetUtcNow() => Utc;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    { var lease = new Lease(this, callback, state); leases.Add(lease); lease.Change(dueTime, period); return lease; }
    public void Advance(TimeSpan elapsed, bool advanceUtc = true)
    {
        timestamp += elapsed.Ticks; if (advanceUtc) Utc += elapsed;
        foreach (var lease in leases.ToArray()) lease.Fire(timestamp);
    }
    private sealed class Lease(UiClock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool disposed;
        private long due = long.MaxValue, period;
        public bool Change(TimeSpan dueTime, TimeSpan interval)
        {
            if (disposed) return false;
            due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks;
            period = interval == Timeout.InfiniteTimeSpan ? 0 : interval.Ticks; return true;
        }
        public void Fire(long now)
        { if (disposed || due > now) return; due = period > 0 ? now + period : long.MaxValue; callback(state); }
        public void Dispose() { disposed = true; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
