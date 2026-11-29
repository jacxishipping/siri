namespace JXAssistant.Core.Reminders;

public sealed class ReminderService(IReminderRepository repository, IReminderNotifications notifications, TimeProvider clock) : IAsyncDisposable
{
    private readonly SemaphoreSlim tick = new(1, 1);
    private CancellationTokenSource? running;
    private Task loop = Task.CompletedTask;
    private long lastAlertTimestamp;
    private bool alertAttempted;
    public event Action? Changed;
    public string Health { get; private set; } = "Reminders are off by default. No private-file or activity monitoring is performed.";
    public int AttentionCount { get; private set; }
    public Task WhenStopped => loop;
    public NotificationState NotificationState => notifications.State;
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await repository.InitializeAsync(cancellationToken);
        if (repository.Options.WindowsNotifications)
        {
            try { var available = await notifications.ConfigureAsync(true, cancellationToken); if (!available.Available) Health = available.Message; }
            catch (Exception exception) when (exception is not OutOfMemoryException) { Health = "Windows alerts are unavailable. Due reminders remain local; no delivery is claimed."; }
        }
        AttentionCount = await repository.CountAttentionAsync(cancellationToken);
        if (repository.Options.Enabled && !repository.Options.WindowsNotifications) Health = "Saved local reminder consent restored. Scheduling runs only while JX is open; Windows alerts remain off.";
        Publish();
    }
    public void Start(CancellationToken cancellationToken)
    {
        if (running is not null) return;
        running = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        loop = RunAsync(running.Token);
    }
    public void Stop() => running?.Cancel();
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        try
        {
            await TickAsync(cancellationToken);
            while (await timer.WaitForNextTickAsync(cancellationToken)) await TickAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        if (!repository.IsReady || !repository.Options.Enabled || !await tick.WaitAsync(0, cancellationToken)) return;
        try
        {
            var leases = await repository.ClaimDueAsync(3, cancellationToken);
            foreach (var lease in leases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReminderDelivery delivery;
                if (!repository.IsCurrent(lease)) delivery = ReminderDelivery.Revoked;
                else if (repository.Options.IsQuiet(clock.GetUtcNow(), clock.LocalTimeZone)) delivery = ReminderDelivery.QuietHours;
                else if (!lease.WindowsNotifications) delivery = ReminderDelivery.InApp;
                else if (alertAttempted && clock.GetElapsedTime(lastAlertTimestamp, clock.GetTimestamp()) < TimeSpan.FromMinutes(1)) delivery = ReminderDelivery.Coalesced;
                else
                {
                    try { lastAlertTimestamp = clock.GetTimestamp(); alertAttempted = true; delivery = await notifications.ShowAsync(lease, () => repository.IsCurrent(lease), cancellationToken); }
                    catch (Exception exception) when (exception is not OutOfMemoryException) { delivery = ReminderDelivery.Uncertain; }
                }
                if (!repository.IsCurrent(lease) && delivery != ReminderDelivery.Uncertain) delivery = ReminderDelivery.Revoked;
                await repository.CompleteDeliveryAsync(lease, delivery, cancellationToken);
            }
            AttentionCount = await repository.CountAttentionAsync(cancellationToken);
            if (leases.Count > 0) Health = "Due reminders are available in JX. Windows acceptance is not proof a banner was displayed; uncertain alerts are not automatically replayed.";
            Publish();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { Health = "Reminder processing failed. Saved schedules were not replaced and no successful delivery is claimed. Review local storage and pending reminders."; Publish(); }
        finally { tick.Release(); }
    }
    public async Task SetOptionsAsync(ReminderOptions options, CancellationToken cancellationToken = default)
    {
        options.Validate();
        var previous = repository.Options;
        var revoking = previous.Enabled && !options.Enabled || previous.WindowsNotifications && !options.WindowsNotifications || previous.IncludeDetails && !options.IncludeDetails;
        if (options.WindowsNotifications && !previous.WindowsNotifications)
        {
            try
            {
                var available = await notifications.ConfigureAsync(true, cancellationToken);
                if (!available.Available) throw new ReminderException(available.Message);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                await ConfigureOffAsync();
                Health = exception is ReminderException ? exception.Message : "Windows notification registration did not complete. Windows-alert consent was not saved.";
                Publish();
                if (exception is OperationCanceledException or ReminderException) throw;
                throw new ReminderException(Health);
            }
        }
        try { await repository.SetOptionsAsync(options, cancellationToken); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if ((!previous.WindowsNotifications && options.WindowsNotifications) || !options.WindowsNotifications) await ConfigureOffAsync();
            Health = revoking ? "Privacy update failed. Requested disabling blocks this session, but on-disk settings/data or Windows copies may remain. Resolve storage and retry before restart."
                : "Reminder settings were not saved. Existing local schedules were not replaced; review the current settings before retrying.";
            Publish(); throw;
        }
        var clean = true;
        if (!options.WindowsNotifications && previous.WindowsNotifications) clean = await ConfigureOffAsync();
        else if (previous.IncludeDetails && !options.IncludeDetails)
        {
            try { clean = await notifications.RemoveAsync(null, CancellationToken.None); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { clean = false; }
        }
        AttentionCount = await repository.CountAttentionAsync(cancellationToken);
        Health = options.Enabled ? "Reminder settings saved. Scheduling runs only while JX is open, including the tray; overdue reminders are handled on next launch."
            : "Reminders disabled and local reminder rows logically deleted. Exports, backups and already shown Windows copies are not secure-erasure guarantees.";
        if (!clean) Health += " Native notification cleanup was not verified; previously submitted Windows copies may remain.";
        Publish();
    }
    private async Task<bool> ConfigureOffAsync()
    {
        try { return (await notifications.ConfigureAsync(false, CancellationToken.None)).CleanupVerified; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { return false; }
    }
    public async Task<ReminderItem> SaveAsync(Guid? id, long revision, ReminderDraft draft, CancellationToken cancellationToken = default)
    {
        var saved = await repository.SaveAsync(id, revision, draft, cancellationToken);
        Health = "Reminder saved locally. Future notification acceptance and display are not guaranteed.";
        if (id is not null) await CleanupAsync(id, cancellationToken);
        Publish(); return saved;
    }
    public async Task ActAsync(Guid id, long revision, ReminderAction action, int snoozeMinutes = 10, CancellationToken cancellationToken = default)
    {
        await repository.ActAsync(id, revision, action, snoozeMinutes, cancellationToken);
        Health = action == ReminderAction.Snooze ? "The due occurrence was snoozed; its next due time is saved locally." : "The due occurrence was dismissed; any next recurrence remains scheduled.";
        await CleanupAsync(id, cancellationToken);
        AttentionCount = await repository.CountAttentionAsync(cancellationToken); Publish();
    }
    public async Task DeleteAsync(Guid id, long revision, CancellationToken cancellationToken = default)
    {
        await repository.DeleteAsync(id, revision, cancellationToken); Health = "The selected reminder was logically deleted locally."; await CleanupAsync(id, cancellationToken);
        AttentionCount = await repository.CountAttentionAsync(cancellationToken); Publish();
    }
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await repository.ClearAsync(cancellationToken); Health = "All local reminder rows were logically deleted; future creation still follows saved consent."; await CleanupAsync(null, cancellationToken); AttentionCount = 0; Publish();
    }
    private async Task CleanupAsync(Guid? id, CancellationToken cancellationToken)
    {
        try { if (!await notifications.RemoveAsync(id, cancellationToken)) Health = "Local records changed, but removal of previously submitted Windows notifications was not verified."; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { Health = "Local records changed; previously submitted Windows notifications may remain."; }
    }
    private void Publish() { foreach (var listener in Changed?.GetInvocationList() ?? []) { try { ((Action)listener)(); } catch (Exception exception) when (exception is not OutOfMemoryException) { } } }
    public async ValueTask DisposeAsync()
    {
        Stop(); await loop;
        await tick.WaitAsync(); tick.Release(); running?.Dispose(); tick.Dispose();
    }
}
