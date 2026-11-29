namespace JXAssistant.Core.Commands;

public sealed class CommandBroker : IDisposable
{
    private sealed record Pending(PreparedCommand Prepared, PermissionSnapshot Permission, CommandPreview Preview);
    private readonly CommandPermissions permissions;
    private readonly ICommandBackend backend;
    private readonly TimeProvider clock;
    private readonly object synchronization = new();
    private readonly Dictionary<Guid, Pending> pending = [];
    private readonly SemaphoreSlim execution = new(1, 1);
    private CancellationTokenSource? active;
    private bool disposed;
    public event Action<CommandAudit>? Audit;

    public CommandBroker(CommandPermissions permissions, ICommandBackend backend, TimeProvider? clock = null)
    {
        this.permissions = permissions;
        this.backend = backend;
        this.clock = clock ?? TimeProvider.System;
        permissions.Changed += Invalidate;
    }

    private static void Authorize(CommandRequest request, PermissionSnapshot permission)
    {
        CommandRules.Validate(request);
        var (_, capability) = CommandRules.Describe(request);
        if ((permission.Allowed & capability) != capability || (capability == CommandCapability.ScopedFiles && permission.FileRoot is null))
            throw new CommandException(CommandFailure.PermissionDenied);
    }

    public async Task<CommandPreview> PrepareAsync(CommandRequest request, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var permission = permissions.Snapshot;
        Authorize(request, permission);
        token.ThrowIfCancellationRequested();
        var prepared = await backend.PrepareAsync(request, permission, token);
        token.ThrowIfCancellationRequested();
        if (prepared.Request != request || prepared.State is null || string.IsNullOrWhiteSpace(prepared.Title)
            || prepared.Title.Length > 512 || prepared.Description is null || prepared.Description.Length > 32768)
            throw new CommandException(CommandFailure.InvalidRequest);
        var (kind, _) = CommandRules.Describe(request);
        var preview = new CommandPreview(Guid.NewGuid(), kind, prepared.Title, prepared.Description, clock.GetUtcNow().AddMinutes(2));
        lock (synchronization)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (permissions.Snapshot.Version != permission.Version) throw new CommandException(CommandFailure.StateChanged);
            foreach (var id in pending.Where(pair => pair.Value.Preview.ExpiresUtc <= clock.GetUtcNow()).Select(pair => pair.Key).ToArray()) pending.Remove(id);
            while (pending.Count >= 8) pending.Remove(pending.First().Key);
            pending.Add(preview.Id, new(prepared, permission, preview));
        }
        Record(kind, CommandAuditPhase.Prepared);
        return preview;
    }

    public void Discard(Guid id) { lock (synchronization) pending.Remove(id); }

    public async Task<CommandResult> ExecuteApprovedAsync(Guid previewId, CancellationToken token = default)
    {
        Pending item;
        lock (synchronization)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!pending.Remove(previewId, out var found) || found.Preview.ExpiresUtc <= clock.GetUtcNow())
                throw new CommandException(CommandFailure.ExpiredApproval);
            item = found;
        }
        var dispatched = false;
        var acquired = false;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            acquired = await execution.WaitAsync(0, cancellation.Token);
            if (!acquired) throw new CommandException(CommandFailure.Busy);
            lock (synchronization)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                active = cancellation;
            }
            var current = permissions.Snapshot;
            if (current.Version != item.Permission.Version) throw new CommandException(CommandFailure.StateChanged);
            Authorize(item.Prepared.Request, current);
            cancellation.Token.ThrowIfCancellationRequested();
            Record(item.Preview.Kind, CommandAuditPhase.ApprovalConsumed);
            dispatched = true;
            var result = await backend.ExecuteAsync(item.Prepared, item.Permission, cancellation.Token);
            if (!Enum.IsDefined(result.Status) || result.Text is null || result.Text.Length > 65536
                || result.Summary is null || result.Summary.Length > 12000 || result.Files?.Count > 200)
                throw new CommandException(CommandFailure.LimitExceeded);
            Record(item.Preview.Kind, result.Status == CommandStatus.Verified ? CommandAuditPhase.Verified : CommandAuditPhase.Unverified);
            return result;
        }
        catch (OperationCanceledException)
        {
            Record(item.Preview.Kind, CommandAuditPhase.Interrupted);
            return new(dispatched ? CommandStatus.InterruptedAfterDispatch : CommandStatus.CanceledBeforeDispatch,
                dispatched ? "Command interrupted after dispatch. Windows may already have changed; check the target before retrying."
                    : "Canceled before dispatch. No Windows command was started.");
        }
        catch (Exception error) when (dispatched && error is not OutOfMemoryException)
        {
            Record(item.Preview.Kind, CommandAuditPhase.Unverified);
            return new(CommandStatus.Unverified, "The command was dispatched, but its result could not be verified. Check the target before retrying; changes may already exist.");
        }
        finally
        {
            lock (synchronization) { if (ReferenceEquals(active, cancellation)) active = null; }
            if (acquired) execution.Release();
        }
    }

    public void Invalidate()
    {
        CancellationTokenSource? current;
        lock (synchronization) { pending.Clear(); current = active; }
        try { current?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void Record(CommandKind kind, CommandAuditPhase phase)
    {
        try { Audit?.Invoke(new(kind, phase, clock.GetUtcNow())); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    public void Dispose()
    {
        lock (synchronization)
        {
            if (disposed) return;
            disposed = true;
        }
        permissions.Changed -= Invalidate;
        Invalidate();
        Audit = null;
    }
}
