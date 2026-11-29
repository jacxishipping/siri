using System.Security.Cryptography;
using JXAssistant.Core;
using JXAssistant.Core.Memory;

namespace JXAssistant.Infrastructure.Memory;

public sealed class PersonalImportReader(DataPaths paths) : IPersonalImportReader
{
    public async Task<byte[]> ReadAsync(string selectedPath, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(selectedPath) || !string.Equals(Path.GetExtension(selectedPath), ".json", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        var path = Path.GetFullPath(selectedPath);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path[(Path.GetPathRoot(path)?.Length ?? 0)..].Contains(':') || Inside(path, paths.Root) || Inside(path, AppContext.BaseDirectory)) throw Invalid();
        var root = Path.GetPathRoot(path);
        if (root is null || new DriveInfo(root).DriveType is DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory) throw Invalid();
        CheckPath(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is < 1 or > PersonalImportRules.MaximumBytes) throw Invalid();
        var bytes = new byte[(int)stream.Length];
        try
        {
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            if (stream.Position != stream.Length || stream.ReadByte() != -1) throw Invalid();
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }
    private static void CheckPath(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw Invalid();
            current = Path.GetDirectoryName(current);
        }
    }
    private static bool Inside(string path, string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    private static PersonalDataException Invalid() => new("Select one existing local UTF-8 .json export, at most 32 MiB, outside JX private/application folders and without network, device, alternate-stream or reparse paths. Nothing was imported.");
}
