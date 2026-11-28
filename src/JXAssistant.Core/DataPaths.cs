namespace JXAssistant.Core;

public sealed class DataPaths
{
    public string Root { get; }
    public string Settings => Path.Combine(Root, "settings.json");
    public string Database => Path.Combine(Root, "jxassistant.db");
    public string Logs => Path.Combine(Root, "logs");

    public DataPaths(string? root = null)
    {
        root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JXAssistant");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Data directory must be absolute.", nameof(root));
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }
}