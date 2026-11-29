using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using JXAssistant.Core;
using JXAssistant.Core.Startup;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace JXAssistant.Windows.Startup;

[SupportedOSPlatform("windows")]
public sealed class WindowsSignInStartupRegistration : ISignInStartupRegistration, IDisposable
{
    public const string ValueName = "JXAssistant";
    public const string RegistryLocation = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run";
    internal const int MaximumCommandCharacters = 260;
    private readonly string executable;
    private readonly string directory;
    private readonly ISignInStartupEntryStore store;
    private readonly SemaphoreSlim gate = new(1, 1);

    public WindowsSignInStartupRegistration(DataPaths paths)
        : this(Environment.ProcessPath ?? "", paths.Root, new CurrentUserSignInStartupEntryStore()) { }

    internal WindowsSignInStartupRegistration(string executable, string directory, ISignInStartupEntryStore store)
    { this.executable = executable; this.directory = directory; this.store = store; }

    public async Task<SignInStartupSnapshot> InspectAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            try { return await Task.Run(InspectCore, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            { return Unavailable("Sign-in registration could not be inspected. No startup entry was changed."); }
        }
        finally { gate.Release(); }
    }

    public async Task<SignInStartupSnapshot> ApplyAsync(bool register, SignInStartupSnapshot expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var attempted = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = InspectCore();
                    if (current != expected || !(register ? current.CanRegister : current.CanRemove))
                        throw new SignInStartupException("Sign-in registration or the application target changed. Nothing was automatically replaced or retried; refresh and review again.");
                    cancellationToken.ThrowIfCancellationRequested();
                    attempted = true;
                    if (register) store.Write(current.CommandLine); else store.Delete();
                    var actual = InspectCore();
                    if (actual.Status != (register ? SignInStartupStatus.Registered : SignInStartupStatus.NotRegistered) || actual.CommandLine != current.CommandLine)
                        throw new SignInStartupException("The startup change could not be verified. It may already have changed Windows. Cancellation is not rollback; refresh before retrying.");
                    return actual;
                }
                catch (OperationCanceledException) when (!attempted) { throw; }
                catch (SignInStartupException) { throw; }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    throw new SignInStartupException(attempted
                        ? "The startup change could not be verified and may already have changed Windows. No rollback or automatic retry is assumed; refresh to inspect the entry."
                        : "Sign-in registration could not be inspected. No startup write was requested; refresh before reviewing again.");
                }
            });
        }
        finally { gate.Release(); }
    }

    private SignInStartupSnapshot InspectCore()
    {
        string application, data, command;
        try
        {
            application = LocalPath(executable);
            data = Path.TrimEndingDirectorySeparator(LocalPath(directory));
            RejectReparse(application); RejectReparse(data);
            if (!string.Equals(Path.GetFileName(application), "JXAssistant.App.exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(application) || !Directory.Exists(data))
                return Unavailable("Startup requires an existing local JXAssistant.App.exe and its existing data folder. No entry was installed.");
            command = QuoteArgument(application) + " --data-dir " + QuoteArgument(data);
            if (command.Length > MaximumCommandCharacters)
                return Unavailable("The exact startup command exceeds the 260-character limit used by JX. Choose a shorter stable local application/data location; nothing was truncated or installed.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { return Unavailable("The application/data path is unavailable or unsupported for startup. Network, device, alternate-stream, reparse and unsafe quoted/control-character paths are not registered."); }
        var entry = store.Read();
        if (!entry.Exists)
            return new(SignInStartupStatus.NotRegistered, application, data, command, "Not registered: JX has not installed this sign-in entry. No automatic repair or registration is performed.");
        if (!entry.IsString || !string.Equals(entry.Command, command, StringComparison.Ordinal))
            return new(SignInStartupStatus.Conflict, application, data, command, "A different or unreadable JXAssistant Run value exists. JX will not overwrite or remove it. Review this entry in Windows before choosing a different application/data location.");
        return new(SignInStartupStatus.Registered, application, data, command, "This exact current-user sign-in command is registered. Windows Startup apps policy may still disable or delay it; this is not proof a sign-in launch occurred.");
    }

    private SignInStartupSnapshot Unavailable(string message) => new(SignInStartupStatus.Unavailable, "", "", "", message);
    private static string LocalPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(character => char.IsControl(character) || character == '"')
            || value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '\\'
            || value.AsSpan(2).Contains(':')) throw new ArgumentException("Unsupported startup path.");
        var full = Path.GetFullPath(value);
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed
            || full.Split(Path.DirectorySeparatorChar).Skip(1).Any(segment => segment.EndsWith('.') || segment.EndsWith(' ')))
            throw new ArgumentException("Startup requires an unambiguous local fixed-volume path.");
        return full;
    }
    private static string QuoteArgument(string value)
    {
        var trailing = value.Length - value.TrimEnd('\\').Length;
        return "\"" + value + new string('\\', trailing) + "\"";
    }
    private static void RejectReparse(string value)
    {
        var chain = new Stack<string>();
        for (var current = value; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)) chain.Push(current);
        foreach (var current in chain)
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse startup path.");
    }
    public void Dispose() => gate.Dispose();
}

internal sealed record SignInStartupEntry(bool Exists, bool IsString, string? Command);
internal interface ISignInStartupEntryStore
{
    SignInStartupEntry Read();
    void Write(string command);
    void Delete();
}

[SupportedOSPlatform("windows")]
internal sealed class CurrentUserSignInStartupEntryStore : ISignInStartupEntryStore
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public SignInStartupEntry Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, false);
        if (key is null) return new(false, false, null);
        uint size = 0;
        var error = QueryValue(key.Handle, WindowsSignInStartupRegistration.ValueName, 0, out var kind, null, ref size);
        if (error == 2) return new(false, false, null);
        if (error != 0) throw new Win32Exception(error);
        if (kind != 1 || size < 2 || size > (WindowsSignInStartupRegistration.MaximumCommandCharacters + 1) * 2 || size % 2 != 0)
            return new(true, false, null);
        var bytes = new byte[size];
        var capacity = size;
        error = QueryValue(key.Handle, WindowsSignInStartupRegistration.ValueName, 0, out kind, bytes, ref capacity);
        if (error is 2 or 234 || kind != 1 || capacity != size) return new(true, false, null);
        if (error != 0) throw new Win32Exception(error);
        return DecodeEntry(kind, bytes, capacity);
    }
    internal static SignInStartupEntry DecodeEntry(uint kind, byte[] bytes, uint size)
    {
        if (kind != 1 || size != bytes.Length || size < 2 || size > (WindowsSignInStartupRegistration.MaximumCommandCharacters + 1) * 2 || size % 2 != 0
            || bytes[^1] != 0 || bytes[^2] != 0) return new(true, false, null);
        try
        {
            var command = new UnicodeEncoding(false, false, true).GetString(bytes, 0, bytes.Length - 2);
            return command.Any(char.IsControl) ? new(true, false, null) : new(true, true, command);
        }
        catch (DecoderFallbackException) { return new(true, false, null); }
    }
    public void Write(string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true) ?? throw new IOException("Startup registry key unavailable.");
        key.SetValue(WindowsSignInStartupRegistration.ValueName, command, RegistryValueKind.String);
        key.Flush();
    }
    public void Delete()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, true);
        if (key is null) return;
        key.DeleteValue(WindowsSignInStartupRegistration.ValueName, false);
        key.Flush();
    }
    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode)]
    private static extern int QueryValue(SafeRegistryHandle key, string name, int reserved, out uint type, [Out] byte[]? data, ref uint size);
}
