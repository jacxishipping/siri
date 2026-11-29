using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using JXAssistant.Core.Commands;

namespace JXAssistant.Windows.Commands;

[SupportedOSPlatform("windows10.0.22000")]
internal static class WindowsApplicationCommands
{
    internal sealed record State(ApplicationChoice Application, WindowsScopedFiles.Identity? Image) : CommandState;

    public static Task<T> OnStaAsync<T>(Func<T> action, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { token.ThrowIfCancellationRequested(); completion.TrySetResult(action()); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true, Name = "JX approved Windows operation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    public static IReadOnlyList<ApplicationChoice> Inventory(CancellationToken token)
    {
        object? shell = null, folder = null, items = null;
        var result = new List<ApplicationChoice>();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
            if (folder is null) throw new CommandException(CommandFailure.Unavailable);
            items = ((dynamic)folder).Items();
            var count = Math.Min((int)((dynamic)items).Count, 4096);
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                object? item = null;
                try
                {
                    item = ((dynamic)items).Item(index);
                    var name = (string?)((dynamic)item!).Name ?? "";
                    var id = (string?)((dynamic)item).Path ?? "";
                    var target = Convert.ToString(((dynamic)item).ExtendedProperty("System.Link.TargetParsingPath")) ?? "";
                    var arguments = Convert.ToString(((dynamic)item).ExtendedProperty("System.Link.Arguments")) ?? "";
                    var family = Convert.ToString(((dynamic)item).ExtendedProperty("System.AppUserModel.PackageFamilyName")) ?? "";
                    if (name.Length is < 1 or > 200 || id.Length is < 1 or > 2048 || name.Any(char.IsControl) || id.Any(char.IsControl)) continue;
                    var packaged = family.Length > 0 && id.StartsWith(family + "!", StringComparison.Ordinal) && !id.Contains('\\') && !id.Contains('/');
                    if (packaged) result.Add(new(id, name, "Registered packaged application", true));
                    else if (arguments.Length == 0 && target.Length <= 2048 && Path.IsPathFullyQualified(target)
                        && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target) && !target.StartsWith("\\\\", StringComparison.Ordinal))
                        result.Add(new(id, name, Path.GetFullPath(target), false));
                }
                catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException) { }
                finally { Release(item); }
            }
            return result.DistinctBy(item => item.Id, StringComparer.Ordinal).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally { Release(items); Release(folder); Release(shell); }
    }

    public static State Prepare(string id, CancellationToken token)
    {
        var application = Inventory(token).SingleOrDefault(choice => choice.Id == id) ?? throw new CommandException(CommandFailure.StateChanged);
        if (application.Packaged) return new(application, null);
        var image = WindowsScopedFiles.HoldImage(application.Executable);
        using (image.Holder) return new(application, image.Identity);
    }

    public static CommandResult Execute(State state, CancellationToken token)
    {
        var current = Inventory(token).SingleOrDefault(choice => choice.Id == state.Application.Id);
        if (current != state.Application) throw new CommandException(CommandFailure.StateChanged);
        if (current.Packaged) return Activate(current, token);
        var held = WindowsScopedFiles.HoldImage(current.Executable);
        using (held.Holder)
        {
            if (held.Identity != state.Image) throw new CommandException(CommandFailure.StateChanged);
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.Start(new ProcessStartInfo(current.Executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(current.Executable)! });
                if (process is null || process.HasExited) return new(CommandStatus.Unverified, "The application launch was dispatched, but no running process could be verified. It may have handed off to an existing instance.");
                var path = new StringBuilder(4096);
                var length = path.Capacity;
                return QueryFullProcessImageNameW(process.Handle, 0, path, ref length) && path.ToString().Equals(current.Executable, StringComparison.OrdinalIgnoreCase)
                    ? new(CommandStatus.Verified, $"Verified the selected executable is running (process {process.Id}). This does not prove its window or task is ready.")
                    : new(CommandStatus.Unverified, "Launch was dispatched, but process identity could not be verified. Check the application before retrying.");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { return new(CommandStatus.Unverified, "Launch was attempted without shell arguments or elevation. Its final state could not be verified; inspect the application before retrying."); }
        }
    }

    private static CommandResult Activate(ApplicationChoice choice, CancellationToken token)
    {
        object? activation = null;
        try
        {
            activation = Activator.CreateInstance(Type.GetTypeFromCLSID(new("45BA127D-10A8-46EA-8AB7-56EA9078943C"), true)!);
            token.ThrowIfCancellationRequested();
            var status = ((IApplicationActivationManager)activation!).ActivateApplication(choice.Id, "", 0, out var id);
            if (status < 0) return new(CommandStatus.Unverified, "Windows did not confirm packaged activation. No fallback shell or elevation was attempted.");
            using var process = Process.GetProcessById((int)id);
            uint size = 0;
            _ = GetApplicationUserModelId(process.Handle, ref size, null);
            if (size is < 1 or > 2048) return new(CommandStatus.Unverified, "Windows activated the package, but its application identity could not be read back.");
            var identity = new StringBuilder((int)size);
            return GetApplicationUserModelId(process.Handle, ref size, identity) == 0 && identity.ToString() == choice.Id
                ? new(CommandStatus.Verified, $"Verified the approved packaged application identity is running (process {id}). Its task readiness is not established.")
                : new(CommandStatus.Unverified, "Activation returned, but the running application identity did not match readback. Inspect the application.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return new(CommandStatus.Unverified, "Packaged activation could not be verified. The application may already be running; check before retrying."); }
        finally { Release(activation); }
    }

    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string application, [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder? applicationId);
}
