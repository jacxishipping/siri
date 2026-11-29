using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using JXAssistant.Core.Commands;

namespace JXAssistant.Windows.Commands;

[SupportedOSPlatform("windows10.0.22000")]
internal static class WindowsClipboardCommands
{
    internal sealed record State(uint Sequence) : CommandState;
    private const uint UnicodeText = 13;
    private const int MaximumCharacters = 16384;
    private static readonly UnicodeEncoding Encoding = new(false, false, true);

    public static State Snapshot() => new(GetClipboardSequenceNumber());

    public static CommandResult Execute(CommandRequest request, State state, nint owner, CancellationToken token)
    {
        if (owner == 0 || GetWindowThreadProcessId(owner, out var processId) == 0 || processId != Environment.ProcessId)
            throw new CommandException(CommandFailure.Unavailable);
        var opened = false;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (OpenClipboard(owner)) { opened = true; break; }
            if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
        }
        if (!opened) throw new CommandException(CommandFailure.Busy);
        try
        {
            if (GetClipboardSequenceNumber() != state.Sequence) throw new CommandException(CommandFailure.StateChanged);
            token.ThrowIfCancellationRequested();
            if (request is ReadClipboardCommand)
                return new(CommandStatus.Verified, "Read plain-text clipboard content after approval. It is shown only in this session.", ReadText());
            if (request is not WriteClipboardCommand write) throw new CommandException(CommandFailure.Unsupported);
            var bytes = Encoding.GetBytes(write.Text + '\0');
            var handle = GlobalAlloc(0x0002, (nuint)bytes.Length);
            if (handle == 0) throw new CommandException(CommandFailure.Unavailable);
            var transferred = false;
            var emptied = false;
            try
            {
                var pointer = GlobalLock(handle);
                if (pointer == 0) throw new CommandException(CommandFailure.Unavailable);
                try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
                finally { GlobalUnlock(handle); }
                token.ThrowIfCancellationRequested();
                if (!EmptyClipboard()) throw new CommandException(CommandFailure.Unavailable);
                emptied = true;
                if (SetClipboardData(UnicodeText, handle) == 0)
                    return new(CommandStatus.Unverified, "Windows cleared the clipboard, but setting its text failed. The previous clipboard content cannot be restored by JX.");
                transferred = true;
                return ReadText() == write.Text
                    ? new(CommandStatus.Verified, "Windows clipboard text matched the approved text on readback. Other apps and Windows clipboard history may retain it.")
                    : new(CommandStatus.Unverified, "Clipboard text was written, but readback did not match. Check the clipboard before retrying.");
            }
            catch (Exception error) when (emptied && error is not OutOfMemoryException)
            {
                return new(CommandStatus.Unverified, "The clipboard may have changed, but verification failed. Check its content before retrying.");
            }
            finally
            {
                Array.Clear(bytes);
                if (!transferred) GlobalFree(handle);
            }
        }
        finally { CloseClipboard(); }
    }

    private static string ReadText()
    {
        if (!IsClipboardFormatAvailable(UnicodeText)) return "";
        var handle = GetClipboardData(UnicodeText);
        if (handle == 0) throw new CommandException(CommandFailure.Unavailable);
        var size = GlobalSize(handle);
        if (size < 2) throw new CommandException(CommandFailure.LimitExceeded);
        var count = (int)Math.Min((ulong)size, (MaximumCharacters + 1UL) * 2);
        count -= count % 2;
        var pointer = GlobalLock(handle);
        if (pointer == 0) throw new CommandException(CommandFailure.Unavailable);
        var bytes = new byte[count];
        try
        {
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            var end = -1;
            for (var index = 0; index + 1 < bytes.Length; index += 2)
                if (bytes[index] == 0 && bytes[index + 1] == 0) { end = index; break; }
            if (end < 0) throw new CommandException(CommandFailure.LimitExceeded);
            try { return Encoding.GetString(bytes, 0, end); }
            catch (DecoderFallbackException) { throw new CommandException(CommandFailure.InvalidText); }
        }
        finally { Array.Clear(bytes); GlobalUnlock(handle); }
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
