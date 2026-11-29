using JXAssistant.Core.Commands;

namespace JXAssistant.Tests.Unit;

public sealed class CommandBrokerTests
{
    private sealed record State : CommandState;
    private sealed class Backend : ICommandBackend
    {
        public int Prepared, Executed;
        public Func<PreparedCommand, CancellationToken, Task<CommandResult>>? Run;
        public Func<CommandRequest, PreparedCommand>? Prepare;
        public Task<PreparedCommand> PrepareAsync(CommandRequest request, PermissionSnapshot permission, CancellationToken token)
        {
            Prepared++;
            return Task.FromResult(Prepare?.Invoke(request) ?? new(request, "Preview", "Exact test action", new State()));
        }
        public Task<CommandResult> ExecuteAsync(PreparedCommand prepared, PermissionSnapshot permission, CancellationToken token)
        {
            Executed++;
            return Run?.Invoke(prepared, token) ?? Task.FromResult(new CommandResult(CommandStatus.Verified, "Test backend only"));
        }
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    [Fact] public async Task PermissionsDefaultOffAndPreviewCannotDispatch()
    {
        var permission = new CommandPermissions(); var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        var error = await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new ReadClipboardCommand()));
        Assert.Equal(CommandFailure.PermissionDenied, error.Failure); Assert.Equal(0, backend.Prepared); Assert.Equal(0, backend.Executed);
        permission.SetAllowed(CommandCapability.Clipboard, true);
        _ = await broker.PrepareAsync(new ReadClipboardCommand());
        Assert.Equal(1, backend.Prepared); Assert.Equal(0, backend.Executed);
    }
    [Fact] public async Task ApprovalIsExactSingleUseAndNeverARequestString()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        var preview = await broker.PrepareAsync(new WriteClipboardCommand("test"));
        Assert.Equal(CommandStatus.Verified, (await broker.ExecuteApprovedAsync(preview.Id)).Status);
        Assert.Equal(CommandFailure.ExpiredApproval, (await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(preview.Id))).Failure);
        Assert.Equal(CommandFailure.ExpiredApproval, (await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(Guid.Empty))).Failure);
        Assert.Equal(1, backend.Executed);
    }
    [Theory] [InlineData(true)] [InlineData(false)] public async Task RevocationAndDiscardInvalidatePreview(bool revoke)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        var preview = await broker.PrepareAsync(new ReadClipboardCommand());
        if (revoke) permission.SetAllowed(CommandCapability.Clipboard, false); else broker.Discard(preview.Id);
        await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(preview.Id)); Assert.Equal(0, backend.Executed);
    }
    [Fact] public async Task ExpiredAndEvictedPreviewsCannotExecute()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); var clock = new Clock(); using var broker = new CommandBroker(permission, backend, clock);
        var first = await broker.PrepareAsync(new ReadClipboardCommand());
        for (var index = 0; index < 8; index++) _ = await broker.PrepareAsync(new ReadClipboardCommand());
        await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(first.Id));
        var latest = await broker.PrepareAsync(new ReadClipboardCommand()); clock.Now = clock.Now.AddMinutes(2);
        await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(latest.Id)); Assert.Equal(0, backend.Executed);
    }
    [Fact] public async Task ChangedBackendRequestIsNeverApproved()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend { Prepare = _ => new(new WriteClipboardCommand("substituted"), "bad", "bad", new State()) };
        using var broker = new CommandBroker(permission, backend);
        await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new ReadClipboardCommand())); Assert.Equal(0, backend.Executed);
    }
    [Fact] public async Task CancellationBeforeDispatchConsumesApprovalWithoutEffects()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        var preview = await broker.PrepareAsync(new ReadClipboardCommand()); using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Equal(CommandStatus.CanceledBeforeDispatch, (await broker.ExecuteApprovedAsync(preview.Id, canceled.Token)).Status);
        Assert.Equal(0, backend.Executed); await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(preview.Id));
    }
    [Fact] public async Task RevocationCancelsActiveOperationWithoutClaimingRollback()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend { Run = async (_, token) => { started.SetResult(); await Task.Delay(Timeout.Infinite, token); return new(CommandStatus.Verified, "unreachable"); } };
        using var broker = new CommandBroker(permission, backend);
        var preview = await broker.PrepareAsync(new ReadClipboardCommand()); var run = broker.ExecuteApprovedAsync(preview.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); permission.SetAllowed(CommandCapability.Clipboard, false);
        Assert.Equal(CommandStatus.InterruptedAfterDispatch, (await run).Status);
    }
    [Fact] public async Task ConcurrentExecutionIsRejectedAndBusyApprovalIsConsumed()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend { Run = async (_, _) => { started.TrySetResult(); await release.Task; return new(CommandStatus.Verified, "done"); } };
        using var broker = new CommandBroker(permission, backend);
        var first = await broker.PrepareAsync(new ReadClipboardCommand()); var second = await broker.PrepareAsync(new ReadClipboardCommand());
        var run = broker.ExecuteApprovedAsync(first.Id); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(CommandFailure.Busy, (await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(second.Id))).Failure);
            await Assert.ThrowsAsync<CommandException>(() => broker.ExecuteApprovedAsync(second.Id));
        }
        finally { release.SetResult(); await run; }
    }
    [Theory] [InlineData(false)] [InlineData(true)] public async Task PostDispatchExceptionsAndInvalidResultsAreUnverified(bool invalidResult)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend { Run = (_, _) => invalidResult
            ? Task.FromResult(new CommandResult(CommandStatus.Verified, "invalid", new string('x', 65537)))
            : throw new IOException("private error text") };
        using var broker = new CommandBroker(permission, backend); var preview = await broker.PrepareAsync(new ReadClipboardCommand());
        var result = await broker.ExecuteApprovedAsync(preview.Id); Assert.Equal(CommandStatus.Unverified, result.Status); Assert.DoesNotContain("private", result.Summary);
    }
    [Theory] [InlineData(0xD800)] [InlineData(0xDBFF)] [InlineData(0xDC00)] [InlineData(0xDFFF)]
    public async Task MalformedUnicodeIsRejectedBeforeBackendPreparation(int character)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        var error = await Assert.ThrowsAsync<CommandException>(() => broker.PrepareAsync(new WriteClipboardCommand(new string((char)character, 1))));
        Assert.Equal(CommandFailure.InvalidRequest, error.Failure); Assert.Equal(0, backend.Prepared); Assert.Equal(0, backend.Executed);
    }
    [Theory] [InlineData("")] [InlineData("line 1\r\nline 2")] [InlineData("日本語 العربية 🙂")]
    public async Task WellFormedUnicodeCanBePreviewedWithoutExecution(string text)
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var backend = new Backend(); using var broker = new CommandBroker(permission, backend);
        _ = await broker.PrepareAsync(new WriteClipboardCommand(text)); Assert.Equal(1, backend.Prepared); Assert.Equal(0, backend.Executed);
    }
    [Fact] public async Task AuditContainsOnlyEnumsAndTimeAndCannotBreakExecution()
    {
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        using var broker = new CommandBroker(permission, new Backend()); var audit = new List<CommandAudit>();
        broker.Audit += item => { audit.Add(item); throw new IOException("sink unavailable"); };
        var preview = await broker.PrepareAsync(new WriteClipboardCommand("not in audit"));
        Assert.Equal(CommandStatus.Verified, (await broker.ExecuteApprovedAsync(preview.Id)).Status);
        Assert.Equal([CommandAuditPhase.Prepared, CommandAuditPhase.ApprovalConsumed, CommandAuditPhase.Verified], audit.Select(item => item.Phase));
        Assert.All(audit, item => Assert.Equal(CommandKind.WriteClipboard, item.Kind));
    }
}
