using JXAssistant.Core;
using JXAssistant.Core.Memory;

namespace JXAssistant.Infrastructure.Memory;

public sealed class PersonalFileExporter(DataPaths paths) : IPersonalExporter
{
    public async Task WriteAsync(string destination, ReadOnlyMemory<byte> json, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(destination) || !string.Equals(Path.GetExtension(destination), ".json", StringComparison.OrdinalIgnoreCase)
            || json.Length is < 1 or > 33554432) throw new PersonalDataException("Choose an absolute .json destination for the bounded plaintext export.");
        var resolved = Path.GetFullPath(destination);
        if (Inside(resolved, paths.Root) || Inside(resolved, AppContext.BaseDirectory))
            throw new PersonalDataException("Choose a destination outside JX's private data and application folders.");
        var parent = Path.GetDirectoryName(resolved)!;
        if (!Directory.Exists(parent)) throw new PersonalDataException("Choose an existing export folder.");
        CheckPath(resolved);
        var original = File.Exists(resolved) ? Fingerprint(resolved) : null;
        var temporary = Path.Combine(parent, "." + Path.GetFileName(resolved) + "." + Guid.NewGuid().ToString("N") + ".jx-export.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(json, cancellationToken); await stream.FlushAsync(cancellationToken); stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested(); CheckPath(resolved);
            var current = File.Exists(resolved) ? Fingerprint(resolved) : null;
            if (original != current) throw new PersonalDataException("The selected destination changed while exporting. It was not overwritten; choose it again.");
            File.Move(temporary, resolved, overwrite: original is not null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static bool Inside(string path, string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    private static string Fingerprint(string path)
    {
        var file = new FileInfo(path); return $"{file.Length}|{file.LastWriteTimeUtc.Ticks}|{file.CreationTimeUtc.Ticks}";
    }
    private static void CheckPath(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new PersonalDataException("Choose an export path without symbolic links or reparse points.");
            current = Path.GetDirectoryName(current);
        }
        if (Directory.Exists(path)) throw new PersonalDataException("Choose a JSON file, not a folder.");
    }
}
