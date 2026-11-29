namespace JXAssistant.Core.Commands;

public sealed class CommandPermissions
{
    private readonly object synchronization = new();
    private PermissionSnapshot snapshot = new(CommandCapability.None, null, 0);
    public event Action? Changed;
    public PermissionSnapshot Snapshot { get { lock (synchronization) return snapshot; } }
    public void SetAllowed(CommandCapability capability, bool allowed)
    {
        if (capability is not (CommandCapability.Applications or CommandCapability.Audio or CommandCapability.Clipboard or CommandCapability.ScopedFiles))
            throw new ArgumentOutOfRangeException(nameof(capability));
        lock (synchronization)
        {
            var next = allowed ? snapshot.Allowed | capability : snapshot.Allowed & ~capability;
            if (next == snapshot.Allowed) return;
            snapshot = snapshot with { Allowed = next, Version = snapshot.Version + 1 };
        }
        Changed?.Invoke();
    }
    public void SetFileRoot(string? root)
    {
        if (root is not null)
        {
            if (!System.IO.Path.IsPathFullyQualified(root) || root.Length > 2048 || root.Any(char.IsControl))
                throw new CommandException(CommandFailure.OutsideScope);
            root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
            if (root.Equals(System.IO.Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
                throw new CommandException(CommandFailure.OutsideScope);
        }
        lock (synchronization)
        {
            if (string.Equals(snapshot.FileRoot, root, StringComparison.OrdinalIgnoreCase)) return;
            snapshot = snapshot with { FileRoot = root, Version = snapshot.Version + 1 };
        }
        Changed?.Invoke();
    }
}
