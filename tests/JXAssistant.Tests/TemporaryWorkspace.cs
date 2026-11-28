using JXAssistant.Core;

namespace JXAssistant.Tests;

public sealed class TemporaryWorkspace : IDisposable
{
    private readonly string parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "JXAssistant.Tests"));
    public DataPaths Paths { get; }
    public TemporaryWorkspace()
    {
        Paths = new(Path.Combine(parent, Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Paths.Root);
    }
    public void Dispose()
    {
        var resolved = Path.GetFullPath(Paths.Root);
        if (!resolved.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup target escaped the test directory.");
        if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
    }
}