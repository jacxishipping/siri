using System.ComponentModel;
using JXAssistant.Core.Startup;

namespace JXAssistant.App.ViewModels;

public sealed class SignInStartupPreview
{
    internal SignInStartupPreview(bool register, SignInStartupSnapshot snapshot, long version, long timestamp)
    { Register = register; Snapshot = snapshot; Version = version; Timestamp = timestamp; }
    public bool Register { get; }
    public SignInStartupSnapshot Snapshot { get; }
    internal long Version { get; }
    internal long Timestamp { get; }
    public string Title => Register ? "Start JX when you sign in?" : "Remove JX sign-in startup?";
    public string Action => Register ? "Register sign-in startup" : "Remove sign-in entry";
    public string Disclosure => $"Current Windows user only. This readable Windows registry entry contains the application/data paths, not credentials. It is outside encrypted-memory retention.\nRegistry value: HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\\JXAssistant\n\nExact command:\n{Snapshot.CommandLine}\n\nApplication:\n{Snapshot.ExecutablePath}\n\nData folder:\n{Snapshot.DataDirectory}\n\n" +
        (Register ? "Registering opens the ordinary visible JX window at sign-in using this exact local application and data folder. It does not start microphone recording, wake-word listening, AI requests, Windows commands or routine execution. Separately enabled reminders may run while JX is open. Windows Startup apps policy may disable or delay launch. Moving/updating the application does not silently rewrite this entry. This is not a background service, wake-from-sleep task or closed-app reminder scheduler."
            : "Remove only the matching JXAssistant sign-in entry shown above. This does not close the running app, delete data, remove Windows notifications or change another application's startup registration.") +
        "\n\nApproval is one-use and expires after two minutes. Current registration is rechecked before applying. Cancellation after a Windows write is not rollback; uncertain changes require a fresh inspection, never an automatic retry.";
}

public sealed class SignInStartupViewModel(ISignInStartupRegistration registration, TimeProvider clock) : INotifyPropertyChanged
{
    private SignInStartupSnapshot? snapshot;
    private SignInStartupPreview? pending;
    private CancellationTokenSource? operation;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long version;
    private bool active;
    private bool busy;
    private string status = "Not inspected. Startup is changed only after a separate exact-command review, never by Save preferences.";
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsIdle => !busy;
    public bool CanRegister => active && !busy && snapshot?.CanRegister == true;
    public bool CanRemove => active && !busy && snapshot?.CanRemove == true;
    public string State => snapshot?.Message ?? "Sign-in registration has not been inspected in this view.";
    public string CommandLine => snapshot?.CommandLine ?? "";
    public string Status => status;
    public Task WhenIdle => busy ? idle.Task : Task.CompletedTask;

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (busy) return Task.CompletedTask;
        active = true;
        return RunAsync(async (revision, token) =>
        {
            var current = await registration.InspectAsync(token);
            if (revision != version || !active || token.IsCancellationRequested) return;
            snapshot = current;
            status = "Inspected this exact current-user entry without changing it. No automatic registration, repair, microphone or provider request was started.";
            Raise();
        }, cancellationToken);
    }

    public async Task<SignInStartupPreview?> PrepareAsync(bool register, CancellationToken cancellationToken = default)
    {
        if (!active || busy) return null;
        SignInStartupPreview? prepared = null;
        await RunAsync(async (revision, token) =>
        {
            var current = await registration.InspectAsync(token);
            if (revision != version || !active || token.IsCancellationRequested) return;
            snapshot = current;
            if (!(register ? current.CanRegister : current.CanRemove))
            { status = "This registration cannot make the requested change. Nothing was overwritten or retried; inspect its state before reviewing again."; Raise(); return; }
            prepared = new(register, current, version, clock.GetTimestamp());
            pending = prepared;
            status = "Review the exact command and data folder. Cancel is the default; no startup write has been requested.";
            Raise();
        }, cancellationToken);
        return prepared;
    }

    public Task ApplyAsync(SignInStartupPreview preview, CancellationToken cancellationToken = default)
    {
        if (busy) return Task.CompletedTask;
        var elapsed = preview is null ? TimeSpan.MaxValue : clock.GetElapsedTime(preview.Timestamp, clock.GetTimestamp());
        if (!active || preview is null || !ReferenceEquals(pending, preview) || preview.Version != version || elapsed < TimeSpan.Zero || elapsed >= TimeSpan.FromMinutes(2))
        {
            Invalidate();
            status = "Startup review is missing, replaced, expired or revoked. No new startup request was submitted; refresh and review again.";
            Raise(); return Task.CompletedTask;
        }
        pending = null;
        return RunAsync(async (revision, token) =>
        {
            var actual = await registration.ApplyAsync(preview.Register, preview.Snapshot, token);
            if (actual.Status != (preview.Register ? SignInStartupStatus.Registered : SignInStartupStatus.NotRegistered)
                || actual.CommandLine != preview.Snapshot.CommandLine || actual.ExecutablePath != preview.Snapshot.ExecutablePath || actual.DataDirectory != preview.Snapshot.DataDirectory)
                throw new SignInStartupException("The requested startup state was not verified. It may already have changed Windows; refresh before relying on it. No automatic retry or rollback is assumed.");
            snapshot = actual;
            status = preview.Register ? "Exact sign-in entry registered and read back. Windows policy may still disable or delay it; an actual sign-in launch has not been verified."
                : "Matching sign-in entry removed and absence read back. The running app and your data were not deleted.";
            if (revision != version || !active || token.IsCancellationRequested)
                status += " This result returned after a stop/navigation/cancellation; an observed change is not rolled back. Refresh before another review.";
            Raise();
        }, cancellationToken);
    }

    public void CancelPreview(SignInStartupPreview preview)
    {
        if (!ReferenceEquals(pending, preview)) return;
        Invalidate(); status = "Review cancelled. No startup change request was submitted."; Raise();
    }

    public void Suspend()
    {
        active = false; Invalidate(); operation?.Cancel();
        status = busy ? "Startup operation stopped. An already requested Windows change is not rolled back; refresh before relying on registration."
            : "Startup review suspended. Refresh this entry before making another change.";
        Raise();
    }

    private async Task RunAsync(Func<long, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (busy) return;
        Invalidate(); busy = true;
        idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operation = cancellation;
        var revision = version;
        Raise();
        try { await action(revision, cancellation.Token); }
        catch (OperationCanceledException)
        { snapshot = null; status = "Startup request cancelled or stopped. Cancellation is not rollback; refresh to inspect Windows before retrying."; Raise(); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            snapshot = null;
            status = exception is SignInStartupException ? exception.Message : "Startup state could not be verified. No automatic retry or rollback is assumed; refresh the current-user entry.";
            Raise();
        }
        finally
        {
            if (ReferenceEquals(operation, cancellation)) operation = null;
            busy = false; idle.TrySetResult(); Raise();
        }
    }
    private void Invalidate() { pending = null; version++; }
    private void Raise()
    {
        foreach (var name in new[] { nameof(IsIdle), nameof(CanRegister), nameof(CanRemove), nameof(State), nameof(CommandLine), nameof(Status) })
            PropertyChanged?.Invoke(this, new(name));
    }
}
