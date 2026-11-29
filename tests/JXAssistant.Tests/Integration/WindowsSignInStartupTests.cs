using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using JXAssistant.Core.Startup;
using JXAssistant.Tests.Support;
using JXAssistant.Windows.Startup;

namespace JXAssistant.Tests.Integration;

[SupportedOSPlatform("windows")]
public sealed class WindowsSignInStartupTests
{
    private sealed class EntryStore : ISignInStartupEntryStore
    {
        public SignInStartupEntry Entry { get; set; } = new(false, false, null);
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public int Deletes { get; private set; }
        public Func<SignInStartupEntry>? Reading { get; set; }
        public Action? Written { get; set; }
        public Action? Deleted { get; set; }
        public SignInStartupEntry Read() { Reads++; return Reading?.Invoke() ?? Entry; }
        public void Write(string command) { Writes++; Entry = new(true, true, command); Written?.Invoke(); }
        public void Delete() { Deletes++; Entry = new(false, false, null); Deleted?.Invoke(); }
    }
    private sealed class Fixture : IDisposable
    {
        public TemporaryWorkspace Workspace { get; } = new();
        public EntryStore Store { get; } = new();
        public string Application { get; }
        public string Data { get; }
        public WindowsSignInStartupRegistration Backend { get; }
        public Fixture()
        {
            Application = Path.Combine(Workspace.Paths.Root, "JXAssistant.App.exe");
            Data = Path.Combine(Workspace.Paths.Root, "data"); Directory.CreateDirectory(Data);
            File.WriteAllText(Application, "Owned synthetic fixture, never executed.");
            Backend = new(Application, Data, Store);
        }
        public void Dispose() { Backend.Dispose(); Workspace.Dispose(); }
    }
    private static string[] Arguments(string command)
    {
        var allocation = CommandLineToArgv(command, out var count);
        Assert.NotEqual(IntPtr.Zero, allocation);
        try
        {
            var result = new string[count];
            for (var index = 0; index < count; index++) result[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(allocation, index * IntPtr.Size))!;
            return result;
        }
        finally { LocalFree(allocation); }
    }
    [Fact]
    public async Task DefaultInspectionNeverInstallsAnything()
    {
        using var fixture = new Fixture(); var state = await fixture.Backend.InspectAsync();
        Assert.Equal(SignInStartupStatus.NotRegistered, state.Status); Assert.True(state.CanRegister); Assert.Equal(1, fixture.Store.Reads);
        Assert.Equal(0, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes);
        Assert.Equal([fixture.Application, "--data-dir", fixture.Data], Arguments(state.CommandLine));
    }
    [Fact]
    public async Task ExactCommandRoundTripsUnicodeSpacesAndDriveRoot()
    {
        using var fixture = new Fixture(); var data = Path.Combine(fixture.Data, "Owned 日本語 space"); Directory.CreateDirectory(data);
        using var backend = new WindowsSignInStartupRegistration(fixture.Application, data, fixture.Store);
        Assert.Equal([fixture.Application, "--data-dir", data], Arguments((await backend.InspectAsync()).CommandLine));
        var drive = Path.GetPathRoot(data)!;
        using var rootBackend = new WindowsSignInStartupRegistration(fixture.Application, drive, fixture.Store);
        Assert.Equal([fixture.Application, "--data-dir", drive], Arguments((await rootBackend.InspectAsync()).CommandLine));
    }
    [Fact]
    public async Task RegistrationAndRemovalRequireMatchingCurrentStateAndReadback()
    {
        using var fixture = new Fixture(); var missing = await fixture.Backend.InspectAsync();
        var registered = await fixture.Backend.ApplyAsync(true, missing); Assert.Equal(SignInStartupStatus.Registered, registered.Status);
        Assert.Equal(registered.CommandLine, fixture.Store.Entry.Command); Assert.Equal(1, fixture.Store.Writes); Assert.Equal(3, fixture.Store.Reads);
        var removed = await fixture.Backend.ApplyAsync(false, registered); Assert.Equal(SignInStartupStatus.NotRegistered, removed.Status);
        Assert.Equal(1, fixture.Store.Deletes); Assert.False(fixture.Store.Entry.Exists);
    }
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "different application")]
    [InlineData(true, "\"C:\\elsewhere\\JXAssistant.App.exe\"")]
    [InlineData(true, "")]
    public async Task ConflictingEntryIsNeverOverwrittenOrDeleted(bool isString, string? command)
    {
        using var fixture = new Fixture(); fixture.Store.Entry = new(true, isString, command);
        var conflict = await fixture.Backend.InspectAsync(); Assert.Equal(SignInStartupStatus.Conflict, conflict.Status);
        await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, conflict));
        await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(false, conflict));
        Assert.Equal(0, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes); Assert.Equal(command, fixture.Store.Entry.Command);
    }
    [Fact]
    public async Task ExternallyChangedEntryInvalidatesApproval()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync();
        fixture.Store.Entry = new(true, true, expected.CommandLine);
        await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, expected)); Assert.Equal(0, fixture.Store.Writes);
    }
    [Fact]
    public async Task MissingTargetAfterReviewCannotBeRegistered()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync(); File.Delete(fixture.Application);
        await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, expected)); Assert.Equal(0, fixture.Store.Writes);
    }
    [Fact]
    public async Task CancellationBeforeWriteDoesNotTouchRegistryStore()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Backend.ApplyAsync(true, expected, cancellation.Token));
        Assert.Equal(1, fixture.Store.Reads); Assert.Equal(0, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Fact]
    public async Task CancellationAfterWriteDoesNotHideVerifiedChangeOrUndoIt()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync(); using var cancellation = new CancellationTokenSource();
        fixture.Store.Written = cancellation.Cancel;
        var actual = await fixture.Backend.ApplyAsync(true, expected, cancellation.Token);
        Assert.True(cancellation.IsCancellationRequested); Assert.Equal(SignInStartupStatus.Registered, actual.Status); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Fact]
    public async Task WriteFailureAfterMutationIsUncertainWithoutRollbackOrRetry()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync(); fixture.Store.Written = () => throw new IOException("OWNED_SECRET_CANARY");
        var error = await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, expected));
        Assert.Contains("may already", error.Message); Assert.DoesNotContain("OWNED_SECRET_CANARY", error.Message);
        Assert.Equal(1, fixture.Store.Writes); Assert.True(fixture.Store.Entry.Exists); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Fact]
    public async Task FailedReadbackDoesNotReportRegistrationSuccess()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync();
        fixture.Store.Written = () => fixture.Store.Reading = () => throw new IOException("OWNED_SECRET_CANARY");
        var error = await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, expected));
        Assert.Contains("may already", error.Message); Assert.Equal(1, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Fact]
    public async Task ExternalPostWriteMismatchIsNotAutomaticallyRepaired()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync();
        fixture.Store.Written = () => fixture.Store.Entry = new(true, true, "owned conflict");
        var error = await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(true, expected));
        Assert.Contains("not be verified", error.Message); Assert.Equal(1, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Fact]
    public async Task DeleteFailureAfterMutationRemainsUncertainAndIsNotRetried()
    {
        using var fixture = new Fixture(); var state = await fixture.Backend.InspectAsync(); fixture.Store.Entry = new(true, true, state.CommandLine);
        var registered = await fixture.Backend.InspectAsync(); fixture.Store.Deleted = () => throw new IOException("owned failure");
        await Assert.ThrowsAsync<SignInStartupException>(() => fixture.Backend.ApplyAsync(false, registered));
        Assert.Equal(1, fixture.Store.Deletes); Assert.False(fixture.Store.Entry.Exists); Assert.Equal(0, fixture.Store.Writes);
    }
    [Fact]
    public async Task ReadFailureDoesNotCreateKeyOrExposeErrorText()
    {
        using var fixture = new Fixture(); fixture.Store.Reading = () => throw new IOException("OWNED_SECRET_CANARY");
        var unavailable = await fixture.Backend.InspectAsync(); Assert.Equal(SignInStartupStatus.Unavailable, unavailable.Status);
        Assert.DoesNotContain("OWNED_SECRET_CANARY", unavailable.Message); Assert.Equal(0, fixture.Store.Writes); Assert.Equal(0, fixture.Store.Deletes);
    }
    [Theory]
    [InlineData("relative\\JXAssistant.App.exe")]
    [InlineData("\\\\server\\share\\JXAssistant.App.exe")]
    [InlineData("\\\\?\\C:\\JXAssistant.App.exe")]
    [InlineData("C:\\owned\\JXAssistant.App.exe:stream")]
    [InlineData("C:\\owned\\bad\"quote\\JXAssistant.App.exe")]
    [InlineData("C:\\owned\\bad\nline\\JXAssistant.App.exe")]
    [InlineData("C:\\owned.\\JXAssistant.App.exe")]
    public async Task UnsafeTargetsFailBeforeAnyRegistryAccess(string target)
    {
        using var fixture = new Fixture(); using var backend = new WindowsSignInStartupRegistration(target, fixture.Data, fixture.Store);
        Assert.Equal(SignInStartupStatus.Unavailable, (await backend.InspectAsync()).Status); Assert.Equal(0, fixture.Store.Reads); Assert.Equal(0, fixture.Store.Writes);
    }
    [Fact]
    public async Task CommandLengthBoundaryIsNotSilentlyTruncated()
    {
        using var fixture = new Fixture(); var initial = await fixture.Backend.InspectAsync();
        var addition = WindowsSignInStartupRegistration.MaximumCommandCharacters - initial.CommandLine.Length - 1;
        Assert.InRange(addition, 1, 200); var exact = Path.Combine(fixture.Data, new string('a', addition)); Directory.CreateDirectory(exact);
        using var allowed = new WindowsSignInStartupRegistration(fixture.Application, exact, fixture.Store);
        var state = await allowed.InspectAsync(); Assert.Equal(SignInStartupStatus.NotRegistered, state.Status); Assert.Equal(260, state.CommandLine.Length);
        var tooLong = exact + "b"; Directory.CreateDirectory(tooLong);
        using var denied = new WindowsSignInStartupRegistration(fixture.Application, tooLong, fixture.Store);
        Assert.Equal(SignInStartupStatus.Unavailable, (await denied.InspectAsync()).Status); Assert.Equal(0, fixture.Store.Writes);
    }
    [Fact]
    public async Task ConcurrentApprovedWritesCannotBothConsumeSameState()
    {
        using var fixture = new Fixture(); var expected = await fixture.Backend.InspectAsync();
        var first = Record.ExceptionAsync(() => fixture.Backend.ApplyAsync(true, expected)); var second = Record.ExceptionAsync(() => fixture.Backend.ApplyAsync(true, expected));
        var results = await Task.WhenAll(first, second); Assert.Single(results, error => error is null);
        Assert.Single(results, error => error is SignInStartupException); Assert.Equal(1, fixture.Store.Writes);
    }
    [Fact]
    public void StrictBoundedRegistryStringDecodeAcceptsOnlyExactTerminatedUtf16()
    {
        var command = "\"C:\\Owned 日本語\\JXAssistant.App.exe\""; var bytes = Encoding.Unicode.GetBytes(command + "\0");
        var decoded = CurrentUserSignInStartupEntryStore.DecodeEntry(1, bytes, (uint)bytes.Length);
        Assert.True(decoded.IsString); Assert.Equal(command, decoded.Command);
        Assert.False(CurrentUserSignInStartupEntryStore.DecodeEntry(2, bytes, (uint)bytes.Length).IsString);
        Assert.False(CurrentUserSignInStartupEntryStore.DecodeEntry(1, bytes, (uint)bytes.Length - 2).IsString);
    }
    public static IEnumerable<object[]> MalformedRegistryStrings()
    {
        yield return [Array.Empty<byte>()]; yield return [new byte[] { 0 }]; yield return [new byte[] { 65, 0 }];
        yield return [new byte[] { 0, 216, 0, 0 }]; yield return [Encoding.Unicode.GetBytes("bad\0tail\0")];
        yield return [Encoding.Unicode.GetBytes("bad\nline\0")]; yield return [Encoding.Unicode.GetBytes(new string('x', 261) + "\0")];
    }
    [Theory]
    [MemberData(nameof(MalformedRegistryStrings))]
    public void InvalidRegistryDataCannotBecomeACommand(byte[] bytes)
    { Assert.False(CurrentUserSignInStartupEntryStore.DecodeEntry(1, bytes, (uint)bytes.Length).IsString); }
    [DllImport("shell32.dll", EntryPoint = "CommandLineToArgvW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgv(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr allocation);
}
