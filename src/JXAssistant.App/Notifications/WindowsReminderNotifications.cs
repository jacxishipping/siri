using System.Text;
using System.Security.Principal;
using JXAssistant.Core.Reminders;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace JXAssistant.App.Notifications;

public sealed class WindowsReminderNotifications : IReminderNotifications, IAsyncDisposable
{
    private const string Group = "JXReminders";
    private readonly SemaphoreSlim gate = new(1,1);
    private AppNotificationManager? manager;
    private bool registered;
    private volatile bool allowed;
    public NotificationState State { get; private set; } = new(false,"Windows alerts are off. No notification registration has been requested.");
    public event Action? OpenRequested;
    public async Task<NotificationState> ConfigureAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!enabled) allowed=false;
        await gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!enabled)
            {
                var clean=true;
                if (manager is not null && registered)
                {
                    try { await manager.RemoveByGroupAsync(Group); } catch (Exception exception) when (exception is not OutOfMemoryException) { clean=false; }
                    try { manager.UnregisterAll(); } catch (Exception exception) when (exception is not OutOfMemoryException) { clean=false; }
                    manager.NotificationInvoked-=Invoked; registered=false;
                }
                State=new(false,clean ? "Windows alerts are off. Existing provider-held, backup or lock-screen copies are not secure-erasure guarantees." : "Windows alerts are off in this session, but native notification cleanup was not verified.",clean);
                return State;
            }
            using var identity=WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return State=new(false,"Windows app notifications are unsupported for an elevated administrator process. Run JX normally as a standard user. In-app reminders remain available; no permission or elevation bypass is attempted.");
            manager ??= AppNotificationManager.Default;
            if (!registered)
            {
                manager.NotificationInvoked+=Invoked;
                try { manager.Register(); registered=true; }
                catch { manager.NotificationInvoked-=Invoked; throw; }
            }
            allowed=manager.Setting==AppNotificationSetting.Enabled;
            return State=new(allowed,allowed ? "Windows accepts app notifications. Focus settings and policy can suppress banners; acceptance is not proof of display." : "Windows notifications are disabled by system settings or policy. No banner delivery is claimed.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
        { allowed=false; return State=new(false,"Windows notification registration is unavailable on this installation. In-app reminders remain available; no fallback process or scheduler was installed."); }
        finally { gate.Release(); }
    }
    public async Task<ReminderDelivery> ShowAsync(ReminderLease lease, Func<bool> isCurrent, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!allowed || !registered || manager is null || manager.Setting!=AppNotificationSetting.Enabled) return ReminderDelivery.Unavailable;
            var title=lease.IncludeDetails ? lease.Item.Title : "JX reminder is due";
            var text=lease.IncludeDetails ? Excerpt(lease.Item.Text,240) : "Open JX to review your reminder. Private details are hidden from this notification.";
            var notification=new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification();
            notification.Group=Group; notification.Tag=lease.Item.Id.ToString("N");
            cancellationToken.ThrowIfCancellationRequested();
            if (!allowed || !isCurrent()) return ReminderDelivery.Revoked;
            try { manager.Show(notification); return notification.Id!=0 ? ReminderDelivery.WindowsAccepted : ReminderDelivery.Uncertain; }
            catch (Exception exception) when (exception is not OutOfMemoryException) { return ReminderDelivery.Uncertain; }
        }
        finally { gate.Release(); }
    }
    public async Task<bool> RemoveAsync(Guid? id, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (manager is null || !registered) return true;
            if (id is null) await manager.RemoveByGroupAsync(Group);
            else await manager.RemoveByTagAndGroupAsync(id.Value.ToString("N"),Group);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException) { return false; }
        finally { gate.Release(); }
    }
    private static string Excerpt(string text,int maximum)
    {
        var result=new System.Text.StringBuilder(); var count=0;
        foreach(var rune in text.EnumerateRunes()) { if(count++>=maximum) break; result.Append(rune.ToString()); }
        return result.ToString();
    }
    private void Invoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    { foreach (var listener in OpenRequested?.GetInvocationList() ?? []) { try { ((Action)listener)(); } catch (Exception exception) when (exception is not OutOfMemoryException) { } } }
    public async ValueTask DisposeAsync()
    {
        allowed=false; await gate.WaitAsync();
        try { if (registered && manager is not null) { manager.NotificationInvoked-=Invoked; manager.Unregister(); registered=false; } }
        finally { gate.Release(); gate.Dispose(); }
    }
}
