namespace JXAssistant.Core.Automation;

public sealed class UiPermissions
{
    private readonly object synchronization = new();
    private UiPermissionSnapshot snapshot = new(false, false, null, 0);
    public event Action? Changed;
    public UiPermissionSnapshot Snapshot { get { lock (synchronization) return snapshot; } }
    public void SetRead(bool allowed)
    {
        lock (synchronization)
        {
            if (snapshot.Read == allowed) return;
            snapshot = new(allowed, false, null, snapshot.Version + 1);
        }
        Changed?.Invoke();
    }
    public void SetActions(bool allowed)
    {
        lock (synchronization)
        {
            if (allowed && (!snapshot.Read || snapshot.Window is null)) throw new UiException(UiFailure.PermissionDenied);
            if (snapshot.Actions == allowed) return;
            snapshot = snapshot with { Actions = allowed, Version = snapshot.Version + 1 };
        }
        Changed?.Invoke();
    }
    public void SelectWindow(UiWindow? window)
    {
        if (window is not null) UiRules.Validate(window);
        lock (synchronization)
        {
            if (window is not null && !snapshot.Read) throw new UiException(UiFailure.PermissionDenied);
            if (snapshot.Window == window) return;
            snapshot = snapshot with { Window = window, Actions = false, Version = snapshot.Version + 1 };
        }
        Changed?.Invoke();
    }
}
