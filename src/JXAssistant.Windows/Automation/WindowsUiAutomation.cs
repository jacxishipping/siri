using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.Automation;

namespace JXAssistant.Windows.Automation;

public sealed class WindowsUiAutomation(UiPermissions permissions, string? hostPath = null) : IUiAutomationBackend, IDisposable
{
    private readonly string executable = Path.GetFullPath(hostPath ?? Path.Combine(AppContext.BaseDirectory, "AutomationHost", "JXAssistant.AutomationHost.exe"));
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object synchronization = new();
    private CancellationTokenSource? active;
    private bool disposed;
    private void Authorize(UiPermissionSnapshot permission, bool actions, bool selected)
    {
        ObjectDisposedException.ThrowIf(disposed, this); var current = permissions.Snapshot;
        if (!permission.Read || !current.Read || (actions && (!permission.Actions || !current.Actions)) || (selected && permission.Window is null)) throw new UiException(UiFailure.PermissionDenied);
        if (permission.Version != current.Version || permission.Window != current.Window) throw new UiException(UiFailure.StateChanged);
    }
    public async Task<ImmutableArray<UiWindow>> FindWindowsAsync(string processName, UiPermissionSnapshot permission, CancellationToken token)
    {
        Authorize(permission, false, false);
        var response = await SendAsync(new(Guid.NewGuid(), UiWorkerOperation.FindWindows, Environment.ProcessId, processName), token);
        Authorize(permission, false, false);
        if (response.Windows.IsDefault || response.Windows.Length > 32) throw new UiException(UiFailure.Limit);
        foreach (var window in response.Windows) UiRules.Validate(window);
        return response.Windows;
    }
    public async Task<UiTree> InspectAsync(UiPermissionSnapshot permission, CancellationToken token)
    {
        Authorize(permission, false, true);
        var response = await SendAsync(new(Guid.NewGuid(), UiWorkerOperation.Inspect, Environment.ProcessId, Window: permission.Window), token);
        Authorize(permission, false, true); var tree = response.Tree;
        if (tree is null || tree.Window != permission.Window || tree.Elements.IsDefault || tree.Elements.Length > UiRules.MaximumElements) throw new UiException(UiFailure.Limit);
        foreach (var element in tree.Elements) { UiRules.Validate(element, permission.Window!); if (element.IsPassword) throw new UiException(UiFailure.SensitiveElement); }
        return tree;
    }
    public async Task<ImmutableArray<UiPreparedStep>> PrepareAsync(UiPlan plan, UiPermissionSnapshot permission, CancellationToken token)
    {
        Authorize(permission, true, true); UiRules.Validate(plan, permission.Window!);
        var response = await SendAsync(new(Guid.NewGuid(), UiWorkerOperation.Prepare, Environment.ProcessId, Window: permission.Window, Plan: plan), token);
        Authorize(permission, true, true);
        if (response.Prepared.IsDefault || response.Prepared.Length != plan.Steps.Length) throw new UiException(UiFailure.InvalidRequest);
        return response.Prepared.Select((state, index) => new UiPreparedStep(plan.Steps[index], state.BeforeValueHash, state.BeforeCheckNameHash)).ToImmutableArray();
    }
    public async Task<UiOutcome> ExecuteAsync(UiPreparedStep step, UiPermissionSnapshot permission, CancellationToken token)
    {
        Authorize(permission, true, true); UiRules.Validate(new UiPlan("Approved step", [step.Draft]), permission.Window!);
        var response = await SendAsync(new(Guid.NewGuid(), UiWorkerOperation.Execute, Environment.ProcessId, Window: permission.Window, Step: step), token);
        if (response.Outcome is null || !Enum.IsDefined(response.Outcome.Kind) || !UiRules.ValidText(response.Outcome.Detail, 1024)) return new(UiOutcomeKind.Unverified, "The helper did not return a valid verifiable outcome. No retry occurred.");
        if (permissions.Snapshot.Version != permission.Version) return new(UiOutcomeKind.Unverified, "Permission changed while the action may have been dispatched. No retry or later step is permitted.");
        return response.Outcome;
    }
    private async Task<UiReply> SendAsync(UiCall call, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
        if (!await gate.WaitAsync(0, token)) throw new UiException(UiFailure.Busy);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(12));
        using var process = new Process(); var sent = false;
        try
        {
            lock (synchronization) { ObjectDisposedException.ThrowIf(disposed, this); active = deadline; }
            if (!File.Exists(executable)) throw new UiException(UiFailure.Unavailable);
            var request = JsonSerializer.Serialize(call, UiProtocol.Json); if (request.Length > UiProtocol.MaximumRequest) throw new UiException(UiFailure.Limit);
            process.StartInfo = new(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = new UTF8Encoding(false, true) };
            process.StartInfo.StandardInputEncoding = new UTF8Encoding(false, true);
            if (!process.Start()) throw new UiException(UiFailure.Unavailable);
            using var job = new UiWorkerJob(process);
            var output = ReadBoundedAsync(process.StandardOutput, UiProtocol.MaximumResponse, deadline.Token);
            var errors = ReadBoundedAsync(process.StandardError, 16384, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            await process.StandardInput.WriteAsync(request.AsMemory(), deadline.Token);
            deadline.Token.ThrowIfCancellationRequested(); sent = true; process.StandardInput.Close();
            var json = await output; await errors; await process.WaitForExitAsync(deadline.Token);
            if (process.ExitCode != 0) throw new UiException(UiFailure.Unavailable);
            var response = JsonSerializer.Deserialize<UiReply>(json, UiProtocol.Json);
            if (response is null || response.Nonce != call.Nonce) throw new UiException(UiFailure.InvalidRequest);
            if (!response.Success) throw new UiException(response.Failure is { } failure && Enum.IsDefined(failure) ? failure : UiFailure.Unavailable);
            return response;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (call.Operation == UiWorkerOperation.Execute && sent) return new(call.Nonce, true, Outcome: new(UiOutcomeKind.Unverified, "The action may have been dispatched before cancellation, timeout or helper failure. No retry or later step is permitted."));
            if (error is OperationCanceledException) throw;
            if (error is UiException) throw;
            throw new UiException(UiFailure.Unavailable);
        }
        finally
        {
            try { if (process.Id != 0 && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); } }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            lock (synchronization) active = null; gate.Release();
        }
    }
    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximum, CancellationToken token)
    {
        var text = new StringBuilder(); var buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        { if (text.Length + count > maximum) throw new UiException(UiFailure.Limit); text.Append(buffer, 0, count); }
        return text.ToString();
    }
    public void Dispose()
    {
        CancellationTokenSource? source; lock (synchronization) { disposed = true; source = active; }
        try { source?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
