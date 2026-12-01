using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.Commands;
using Microsoft.Win32.SafeHandles;

namespace JXAssistant.Windows.Commands;

[SupportedOSPlatform("windows10.0.22000")]
internal static class WindowsScopedFiles
{
    private const uint ReadAttributes = 0x80, GenericRead = 0x80000000, GenericWrite = 0x40000000, DeleteAccess = 0x10000;
    private const uint OpenReparse = 0x00200000, BackupSemantics = 0x02000000;
    private const long CopyLimit = 128L * 1024 * 1024;
    internal sealed record Identity(uint Volume, uint High, uint Low, long Length, long Written, uint Attributes, uint Links);
    internal sealed record Target(string FullPath, Identity? File, IReadOnlyList<Identity> Parents);
    internal sealed record State(string Root, Target Source, Target? Destination) : CommandState;

    private sealed class Guard : IDisposable
    {
        public List<SafeFileHandle> Handles { get; } = [];
        public List<Identity> Parents { get; } = [];
        public void Dispose() { for (var index = Handles.Count - 1; index >= 0; index--) Handles[index].Dispose(); }
    }

    public static string Resolve(string root, string relative, bool allowRoot = false)
    {
        if (!OperatingSystem.IsWindows() || root.Length < 4 || root[1] != ':' || root[2] != '\\' || root.StartsWith("\\\\", StringComparison.Ordinal))
            throw new CommandException(CommandFailure.OutsideScope);
        if (relative.Length == 0 && !allowRoot) throw new CommandException(CommandFailure.InvalidRequest);
        if (relative.Length > 0 && (Path.IsPathRooted(relative) || relative.Contains(':'))) throw new CommandException(CommandFailure.OutsideScope);
        foreach (var part in relative.Replace('/', '\\').Split('\\', StringSplitOptions.None))
        {
            if (part.Length == 0 && allowRoot && relative.Length == 0) continue;
            ValidatePart(part);
        }
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (var part in root[3..].Split('\\')) ValidatePart(part);
        if (GetDriveTypeW(Path.GetPathRoot(root)!) is not (2 or 3)) throw new CommandException(CommandFailure.OutsideScope);
        var full = relative.Length == 0 ? root : Path.GetFullPath(Path.Combine(root, relative));
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new CommandException(CommandFailure.OutsideScope);
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var protectedPath = Environment.GetFolderPath(special);
            if (protectedPath.Length > 0 && (full.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(protectedPath + "\\", StringComparison.OrdinalIgnoreCase))) throw new CommandException(CommandFailure.OutsideScope);
        }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0)
        {
            var windowsNormalized = Path.TrimEndingDirectorySeparator(windows);
            var temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            if (full.Equals(windowsNormalized, StringComparison.OrdinalIgnoreCase))
                throw new CommandException(CommandFailure.OutsideScope);
            if (!temp.Equals(windowsNormalized + "\\Temp", StringComparison.OrdinalIgnoreCase)
                && full.StartsWith(windowsNormalized + "\\", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var systemDir in new[] { "System32", "System", "WinSxS", "assembly", "Installer", "WinSAT", "Help" })
                {
                    var protectedPath = windowsNormalized + "\\" + systemDir;
                    if (full.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)
                        || full.StartsWith(protectedPath + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new CommandException(CommandFailure.OutsideScope);
                }
            }
        }
        return full;
    }

    private static void ValidatePart(string part)
    {
        var stem = part.Split('.')[0];
        if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
            || part.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character))
            || new[] { "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$" }.Contains(stem, StringComparer.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "123456789¹²³".Contains(stem[3])))
            throw new CommandException(CommandFailure.OutsideScope);
    }

    private static Guard HoldParents(string fullPath, bool includeLeaf)
    {
        var guard = new Guard();
        try
        {
            var last = includeLeaf ? fullPath : Path.GetDirectoryName(fullPath)!;
            var chain = new Stack<string>();
            for (string? current = last; current is not null; current = Path.GetDirectoryName(current)) chain.Push(current);
            while (chain.TryPop(out var path))
            {
                var handle = Open(path, ReadAttributes, 1, 3);
                guard.Handles.Add(handle);
                var identity = Inspect(handle, path);
                if ((identity.Attributes & 0x10) == 0) throw new CommandException(CommandFailure.OutsideScope);
                guard.Parents.Add(identity with { Length = 0, Written = 0 });
            }
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    internal static (IDisposable Holder, Identity Identity) HoldImage(string path)
    {
        var guard = HoldParents(path, false);
        try
        {
            var handle = Open(path, GenericRead | ReadAttributes, 1, 3);
            guard.Handles.Add(handle);
            var identity = Inspect(handle, path);
            if ((identity.Attributes & 0x10) != 0) throw new CommandException(CommandFailure.Unsupported);
            return (guard, identity);
        }
        catch { guard.Dispose(); throw; }
    }
    private static SafeFileHandle Open(string path, uint access, uint share, uint disposition)
    {
        var handle = CreateFileW("\\\\?\\" + path, access, share, 0, disposition, OpenReparse | BackupSemantics, 0);
        if (handle.IsInvalid) { handle.Dispose(); throw new CommandException(CommandFailure.Unavailable); }
        return handle;
    }

    private static Identity Inspect(SafeFileHandle handle, string expected)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new CommandException(CommandFailure.Unavailable);
        if ((info.Attributes & 0x400) != 0) throw new CommandException(CommandFailure.OutsideScope);
        if (!FinalPath(handle).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new CommandException(CommandFailure.OutsideScope);
        return new(info.Volume, info.IndexHigh, info.IndexLow, ((long)info.SizeHigh << 32) | info.SizeLow,
            ((long)info.WrittenHigh << 32) | info.WrittenLow, info.Attributes, info.Links);
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(4096);
        var count = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (count == 0 || count >= buffer.Capacity) throw new CommandException(CommandFailure.Unavailable);
        var path = buffer.ToString();
        if (!path.StartsWith("\\\\?\\", StringComparison.Ordinal) || path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
            throw new CommandException(CommandFailure.OutsideScope);
        return Path.TrimEndingDirectorySeparator(path[4..]);
    }

    private static Target Snapshot(string fullPath, bool directory, bool mustExist)
    {
        using var parents = HoldParents(fullPath, directory && mustExist);
        Identity? identity = null;
        if (mustExist)
        {
            using var handle = Open(fullPath, ReadAttributes, 1, 3);
            identity = Inspect(handle, fullPath);
            if (((identity.Attributes & 0x10) != 0) != directory) throw new CommandException(CommandFailure.InvalidRequest);
            if (!directory && identity.Links != 1) throw new CommandException(CommandFailure.OutsideScope);
        }
        else if (File.Exists(fullPath) || Directory.Exists(fullPath)) throw new CommandException(CommandFailure.StateChanged);
        return new(fullPath, identity, parents.Parents.ToArray());
    }

    public static State Prepare(CommandRequest request, string root)
    {
        return request switch
        {
            ListFolderCommand list => new(root, Snapshot(Resolve(root, list.Directory, true), true, true), null),
            CreateFolderCommand create => new(root, Snapshot(Resolve(root, create.Path), true, false), null),
            CopyFileCommand copy => PrepareTransfer(root, copy.Source, copy.Destination, true),
            MoveFileCommand move => PrepareTransfer(root, move.Source, move.Destination, false),
            _ => throw new CommandException(CommandFailure.Unsupported)
        };
    }

    private static State PrepareTransfer(string root, string source, string destination, bool copying)
    {
        var first = Snapshot(Resolve(root, source), false, true);
        var second = Snapshot(Resolve(root, destination), false, false);
        if (first.FullPath.Equals(second.FullPath, StringComparison.OrdinalIgnoreCase)) throw new CommandException(CommandFailure.InvalidRequest);
        if (copying && first.File!.Length > CopyLimit) throw new CommandException(CommandFailure.LimitExceeded);
        return new(root, first, second);
    }

    private static void CheckParents(Guard current, Target expected)
    {
        if (!current.Parents.SequenceEqual(expected.Parents)) throw new CommandException(CommandFailure.StateChanged);
    }

    public static CommandResult Execute(CommandRequest request, State state, CancellationToken token)
    {
        using var parents = HoldParents(state.Source.FullPath, request is ListFolderCommand);
        CheckParents(parents, state.Source);
        token.ThrowIfCancellationRequested();
        if (request is ListFolderCommand list) return List(list, state.Source, token);
        if (request is CreateFolderCommand) return Create(state.Source.FullPath, token);
        var destination = state.Destination ?? throw new CommandException(CommandFailure.InvalidRequest);
        using var destinationParents = HoldParents(destination.FullPath, false);
        CheckParents(destinationParents, destination);
        using var source = Open(state.Source.FullPath, GenericRead | ReadAttributes | (request is MoveFileCommand ? DeleteAccess : 0), 1, 3);
        if (Inspect(source, state.Source.FullPath) != state.Source.File) throw new CommandException(CommandFailure.StateChanged);
        token.ThrowIfCancellationRequested();
        return request switch
        {
            CopyFileCommand => Copy(source, state.Source, destination, token),
            MoveFileCommand => Move(source, state.Source, destination, token),
            _ => throw new CommandException(CommandFailure.Unsupported)
        };
    }

    private static CommandResult List(ListFolderCommand request, Target target, CancellationToken token)
    {
        var result = new List<CommandFileItem>();
        var scanned = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(target.FullPath))
        {
            token.ThrowIfCancellationRequested();
            if (++scanned > 10000) throw new CommandException(CommandFailure.LimitExceeded);
            var name = Path.GetFileName(path);
            if (!name.Contains(request.NameFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (result.Count >= 200) throw new CommandException(CommandFailure.LimitExceeded);
            try
            {
                using var handle = Open(path, ReadAttributes, 7, 3);
                var item = Inspect(handle, path);
                result.Add(new(name, (item.Attributes & 0x10) != 0, item.Length, DateTimeOffset.FromFileTime(item.Written)));
            }
            catch (CommandException) { }
        }
        return new(CommandStatus.Verified, $"Read {result.Count} accessible non-reparse entries from the approved folder. No recursion; entries may change after readback.", Files: result.OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static CommandResult Create(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CreateDirectoryW("\\\\?\\" + path, 0)) throw new CommandException(CommandFailure.StateChanged);
        try
        {
            using var handle = Open(path, ReadAttributes, 1, 3);
            return (Inspect(handle, path).Attributes & 0x10) != 0
                ? new(CommandStatus.Verified, "Created the approved folder and verified it exists as a non-reparse directory.")
                : new(CommandStatus.Unverified, "Folder creation returned success, but verification did not match.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return new(CommandStatus.Unverified, "Windows created the folder, but verification failed. Inspect it before retrying."); }
    }

    private static CommandResult Move(SafeFileHandle source, Target original, Target destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Rename(source, destination.FullPath)) throw new CommandException(CommandFailure.StateChanged);
        try
        {
            var actual = Inspect(source, destination.FullPath);
            return actual.Volume == original.File!.Volume && actual.High == original.File.High && actual.Low == original.File.Low && actual.Length == original.File.Length
                ? new(CommandStatus.Verified, "Moved the file without overwriting and verified the same file identity at its new path.")
                : new(CommandStatus.Unverified, "Windows moved the file, but its identity did not match readback. Inspect both paths.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return new(CommandStatus.Unverified, "Windows moved the file, but verification failed. Inspect both paths before retrying."); }
    }

    private static CommandResult Copy(SafeFileHandle source, Target original, Target destination, CancellationToken token)
    {
        if (original.File!.Length > CopyLimit) throw new CommandException(CommandFailure.LimitExceeded);
        var staging = Path.Combine(Path.GetDirectoryName(destination.FullPath)!, ".jx-copy-" + Guid.NewGuid().ToString("N") + ".tmp");
        using var target = Open(staging, GenericRead | GenericWrite | DeleteAccess | ReadAttributes, 1, 1);
        using var input = new FileStream(source, FileAccess.Read, 65536, false);
        using var output = new FileStream(target, FileAccess.ReadWrite, 65536, false);
        var published = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            long total = 0;
            try
            {
                for (var read = input.Read(buffer); read > 0; read = input.Read(buffer))
                {
                    token.ThrowIfCancellationRequested();
                    if ((total += read) > CopyLimit) throw new CommandException(CommandFailure.LimitExceeded);
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                output.Flush(true);
                if (total != original.File.Length || Inspect(source, original.FullPath) != original.File)
                    throw new CommandException(CommandFailure.StateChanged);
                output.Position = 0;
                using var copiedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (var read = output.Read(buffer); read > 0; read = output.Read(buffer))
                {
                    token.ThrowIfCancellationRequested();
                    copiedHash.AppendData(buffer, 0, read);
                }
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), copiedHash.GetHashAndReset()))
                    throw new CommandException(CommandFailure.Failed);
                token.ThrowIfCancellationRequested();
                if (!Rename(target, destination.FullPath)) throw new CommandException(CommandFailure.StateChanged);
                published = true;
                var copied = Inspect(target, destination.FullPath);
                return copied.Length == total
                    ? new(CommandStatus.Verified, "Copied the file without overwriting; verified byte count, SHA-256 readback and published path.")
                    : new(CommandStatus.Unverified, "The copy was published, but final metadata did not match. Inspect the destination.");
            }
            finally { Array.Clear(buffer); }
        }
        catch (Exception error) when (published && error is not OutOfMemoryException)
        { return new(CommandStatus.Unverified, "The destination was published, but final verification failed. Inspect it before retrying."); }
        finally
        {
            if (!published && !MarkForDeletion(target))
                throw new IOException("Owned staging cleanup failed.");
        }
    }

    private static bool Rename(SafeFileHandle handle, string destination)
    {
        var bytes = Encoding.Unicode.GetBytes(destination);
        var rootOffset = IntPtr.Size == 8 ? 8 : 4;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + 4;
        var capacity = nameOffset + bytes.Length + 8;
        var memory = Marshal.AllocHGlobal(capacity);
        try
        {
            Marshal.Copy(new byte[capacity], 0, memory, capacity);
            Marshal.WriteInt32(memory, lengthOffset, bytes.Length);
            Marshal.Copy(bytes, 0, memory + nameOffset, bytes.Length);
            return SetFileInformationByHandle(handle, 3, memory, (uint)capacity);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static bool MarkForDeletion(SafeFileHandle handle)
    {
        var memory = Marshal.AllocHGlobal(4);
        try { Marshal.WriteInt32(memory, 1); return SetFileInformationByHandle(handle, 4, memory, 4); }
        finally { Marshal.FreeHGlobal(memory); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, nint information, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveTypeW(string root);
}
