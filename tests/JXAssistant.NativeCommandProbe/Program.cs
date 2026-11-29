using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.Commands;
using JXAssistant.Windows.Commands;

namespace JXAssistant.NativeCommandProbe;

[SupportedOSPlatform("windows10.0.22000")]
internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        if (arguments.Length == 0) { Thread.Sleep(TimeSpan.FromSeconds(60)); return 0; }
        if (arguments.Length == 2 && arguments[0] == "--screen-source") return ScreenProbe.Source(arguments[1]);
        if (arguments.Length == 2 && arguments[0] == "--desktop-source") return DesktopFixture.Source(arguments[1]);
        if (arguments.Length != 2 || arguments[0] is not ("--clipboard" or "--clipboard-boundaries" or "--application" or "--screen" or "--desktop")) return 2;
        object report;
        try { report = arguments[0] == "--desktop" ? DesktopProbe.RunAsync(arguments[1]).GetAwaiter().GetResult() : arguments[0] == "--screen" ? ScreenProbe.RunAsync(arguments[1]).GetAwaiter().GetResult() : arguments[0].StartsWith("--clipboard", StringComparison.Ordinal) ? Clipboard(arguments[0] == "--clipboard-boundaries") : Application(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            report = new { Success = false, ErrorType = error.GetType().Name, ErrorCode = error.HResult, ScreenFailure = (error as JXAssistant.Core.Screen.ScreenException)?.Failure.ToString(), UiFailure = (error as JXAssistant.Core.Automation.UiException)?.Failure.ToString(), Stage = error is ProbeFailure ? error.Message : "Native exception", RealClipboardAccessed = false };
            File.WriteAllText(arguments[1], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            return 1;
        }
        File.WriteAllText(arguments[1], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private sealed class ProbeFailure(string name) : Exception(name);
    private static void Require(bool condition, string name) { if (!condition) throw new ProbeFailure(name); }
    private static CommandResult Approve(CommandBroker broker, CommandRequest request)
    {
        var preview = broker.PrepareAsync(request).GetAwaiter().GetResult();
        return broker.ExecuteApprovedAsync(preview.Id).GetAwaiter().GetResult();
    }

    private static object Clipboard(bool boundariesOnly)
    {
        var stationName = "JXPrivateClipboardProbe_" + Guid.NewGuid().ToString("N");
        var station = CreateWindowStationW(stationName, 0, 0xF037F, 0);
        var creationError = Marshal.GetLastWin32Error();
        Require(station != 0 && creationError != 183, "New isolated station required; no fallback allowed.");
        Require(SetProcessWindowStation(station), "Cannot attach private station.");
        var name = new StringBuilder(256);
        Require(GetUserObjectInformationW(GetProcessWindowStation(), 2, name, name.Capacity * 2, out _) && name.ToString() == stationName, "Station identity mismatch.");
        var desktop = CreateDesktopW("JXPrivateDesktop", 0, 0, 0, 0x1FF, 0);
        Require(desktop != 0, "Cannot create private desktop.");
        object? report = null;
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { report = PrivateClipboard(desktop, stationName, boundariesOnly); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true, Name = "JX disposable clipboard isolation" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        Require(worker.Join(TimeSpan.FromSeconds(75)), "Private worker timed out; the disposable process must exit without reattaching the real station.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return report!;
    }

    private static object PrivateClipboard(nint desktop, string stationName, bool boundariesOnly)
    {
        Require(SetThreadDesktop(desktop), "Cannot attach private desktop on fresh worker.");
        var window = CreateWindowExW(0, "STATIC", "JX isolated clipboard owner", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
        Require(window != 0, "Cannot create private owner window.");
        var checks = 0;
        try
        {
            var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
            var backend = new WindowsCommandBackend(permission) { OwnerWindow = window };
            using var broker = new CommandBroker(permission, backend);
            if (!boundariesOnly)
            {
            var text = "Isolated JX fixture\r\nUnicode: 日本語 العربية 🙂";
            Require(Approve(broker, new WriteClipboardCommand(text)).Status == CommandStatus.Verified, "Private clipboard write failed."); checks++;
            var read = Approve(broker, new ReadClipboardCommand());
            Require(read.Status == CommandStatus.Verified && read.Text == text, "Private clipboard readback mismatch."); checks++;
            var stale = broker.PrepareAsync(new ReadClipboardCommand()).GetAwaiter().GetResult();
            Require(Approve(broker, new WriteClipboardCommand("changed isolated fixture")).Status == CommandStatus.Verified, "Private replacement failed.");
            Require(broker.ExecuteApprovedAsync(stale.Id).GetAwaiter().GetResult().Status == CommandStatus.Rejected, "Changed clipboard sequence accepted."); checks++;
            var maximum = new string('x', 16384);
            Require(Approve(broker, new WriteClipboardCommand(maximum)).Status == CommandStatus.Verified, "Maximum bounded clipboard write/readback failed.");
            Require(Approve(broker, new ReadClipboardCommand()).Text == maximum, "Maximum bounded clipboard read mismatch."); checks++;
            try { _ = broker.PrepareAsync(new WriteClipboardCommand(new string('x', 16385))).GetAwaiter().GetResult(); throw new ProbeFailure("Oversize write accepted."); }
            catch (CommandException error) when (error.Failure == CommandFailure.InvalidRequest) { checks++; }
            Require(Approve(broker, new WriteClipboardCommand("")).Status == CommandStatus.Verified, "Empty clipboard text failed.");
            Require(Approve(broker, new ReadClipboardCommand()).Text.Length == 0, "Empty clipboard text mismatch."); checks++;
            permission.SetAllowed(CommandCapability.Clipboard, false);
            try { _ = broker.PrepareAsync(new ReadClipboardCommand()).GetAwaiter().GetResult(); throw new ProbeFailure("Revoked clipboard permission accepted."); }
            catch (CommandException error) when (error.Failure == CommandFailure.PermissionDenied) { checks++; }
            }
            permission.SetAllowed(CommandCapability.Clipboard, true);
            RawPrivateClipboard(window, Encoding.Unicode.GetBytes("padded fixture\0"), 65536);
            Require(Approve(broker, new ReadClipboardCommand()).Text == "padded fixture", "Padded allocation short-text import failed."); checks++;
            RawPrivateClipboard(window, Encoding.Unicode.GetBytes(new string('m', 16384) + '\0'), 16);
            Require(Approve(broker, new ReadClipboardCommand()).Text.Length == 16384, "Padded maximum text import failed."); checks++;
            RawPrivateClipboard(window, Encoding.Unicode.GetBytes(new string('x', 17000) + '\0'), 0);
            var oversize = Approve(broker, new ReadClipboardCommand());
            Require(oversize.Status == CommandStatus.Rejected && oversize.Text.Length == 0, "Oversize clipboard content imported."); checks++;
            RawPrivateClipboard(window, Enumerable.Repeat((byte)65, 40000).ToArray(), 0);
            var unterminated = Approve(broker, new ReadClipboardCommand());
            Require(unterminated.Status == CommandStatus.Rejected && unterminated.Text.Length == 0, "Unterminated clipboard content imported."); checks++;
            RawPrivateClipboard(window, [0, 0xD8, 0, 0], 0);
            var invalid = Approve(broker, new ReadClipboardCommand());
            Require(invalid.Status == CommandStatus.Rejected && invalid.Text.Length == 0, "Invalid UTF-16 clipboard content imported."); checks++;
            RawPrivateClipboard(window, Encoding.Unicode.GetBytes("unchanged fixture\0"), 0);
            try { _ = broker.PrepareAsync(new WriteClipboardCommand("\uD800")).GetAwaiter().GetResult(); throw new ProbeFailure("Malformed replacement accepted."); }
            catch (CommandException error) when (error.Failure == CommandFailure.InvalidRequest) { }
            Require(Approve(broker, new ReadClipboardCommand()).Text == "unchanged fixture", "Malformed replacement changed clipboard data."); checks++;
        }
        finally { Require(DestroyWindow(window), "Private window cleanup failed."); }
        return new { Success = true, Checks = checks, IsolatedStation = true, IsolationLifetime = "Single-use child process; never reattaches the real station", StationName = stationName,
            RealClipboardAccessed = false, AudibleVolumeChanged = false, Windows11Acceptance = false, TimestampUtc = DateTimeOffset.UtcNow };
    }
    private static void RawPrivateClipboard(nint owner, byte[] bytes, int padding)
    {
        var name = new StringBuilder(256);
        Require(GetUserObjectInformationW(GetProcessWindowStation(), 2, name, name.Capacity * 2, out _)
            && name.ToString().StartsWith("JXPrivateClipboardProbe_", StringComparison.Ordinal), "Raw fixture refused outside private station.");
        Require(OpenClipboard(owner), "Cannot open private fixture clipboard.");
        var memory = GlobalAlloc(0x42, (nuint)(bytes.Length + padding));
        var transferred = false;
        try
        {
            Require(memory != 0, "Private allocation failed.");
            var pointer = GlobalLock(memory);
            Require(pointer != 0, "Private allocation lock failed.");
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(memory); }
            Require(EmptyClipboard() && SetClipboardData(13, memory) != 0, "Private raw fixture failed.");
            transferred = true;
        }
        finally { if (!transferred && memory != 0) GlobalFree(memory); Array.Clear(bytes); CloseClipboard(); }
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);

    private static object Application()
    {
        var executable = Environment.ProcessPath!;
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Applications, true); permission.SetAllowed(CommandCapability.Audio, true);
        var backend = new WindowsCommandBackend(permission);
        using var broker = new CommandBroker(permission, backend);
        var timer = Stopwatch.StartNew();
        ApplicationChoice? fixture = null;
        var applicationCount = 0;
        while (timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            var applications = backend.GetApplicationsAsync(CancellationToken.None).GetAwaiter().GetResult();
            applicationCount = applications.Count;
            fixture = applications.FirstOrDefault(application => !application.Packaged && application.Executable.Equals(executable, StringComparison.OrdinalIgnoreCase));
            if (fixture is not null) break;
            Thread.Sleep(500);
        }
        Require(fixture is not null, "Test-owned shortcut was not discovered.");
        var audioCount = backend.GetAudioAsync(CancellationToken.None).GetAwaiter().GetResult().Count;
        var before = DateTime.UtcNow;
        try
        {
            var result = Approve(broker, new LaunchApplicationCommand(fixture!.Id));
            Require(result.Status == CommandStatus.Verified, "Test-owned executable launch could not be verified.");
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try { Require(running.Any(process => process.Id != Environment.ProcessId && process.StartTime.ToUniversalTime() >= before.AddSeconds(-1)
                && process.MainModule?.FileName.Equals(executable, StringComparison.OrdinalIgnoreCase) == true), "Test-owned child not found."); }
            finally { foreach (var process in running) process.Dispose(); }
        }
        finally
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            {
                using (process)
                {
                    if (process.Id != Environment.ProcessId && process.StartTime.ToUniversalTime() >= before.AddSeconds(-1)
                        && process.MainModule?.FileName.Equals(executable, StringComparison.OrdinalIgnoreCase) == true)
                    { process.Kill(); Require(process.WaitForExit(5000), "Test-owned child cleanup timed out."); }
                }
            }
        }
        return new { Success = true, DiscoveredApplications = applicationCount, ReadOnlyAudioOutputs = audioCount, TestOwnedClassicLaunchVerified = true,
            ArbitraryUserApplicationsLaunched = false, PackagedActivationVerified = false, AudibleVolumeChanged = false, Windows11Acceptance = false, TimestampUtc = DateTimeOffset.UtcNow };
    }

    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowStationW(string name, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder value, int length, out int needed);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseWindowStation(nint station);
}
