using JXAssistant.App.ViewModels;
using JXAssistant.Core.Startup;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class SignInStartupViewModelTests
{
    private sealed class Registration : ISignInStartupRegistration
    {
        public SignInStartupSnapshot Snapshot { get; set; } = new(SignInStartupStatus.NotRegistered, @"C:\Owned JX\JXAssistant.App.exe", @"C:\Owned data\日本語", "\"C:\\Owned JX\\JXAssistant.App.exe\" --data-dir \"C:\\Owned data\\日本語\"", "Not registered.");
        public int Inspections { get; private set; }
        public List<bool> Writes { get; } = [];
        public Func<CancellationToken, Task<SignInStartupSnapshot>>? Inspecting { get; set; }
        public Func<bool, CancellationToken, Task<SignInStartupSnapshot>>? Applying { get; set; }
        public async Task<SignInStartupSnapshot> InspectAsync(CancellationToken cancellationToken = default)
        { Inspections++; cancellationToken.ThrowIfCancellationRequested(); return Inspecting is null ? Snapshot : await Inspecting(cancellationToken); }
        public async Task<SignInStartupSnapshot> ApplyAsync(bool register, SignInStartupSnapshot expected, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expected != Snapshot) throw new SignInStartupException("Registration changed; review again.");
            Writes.Add(register);
            if (Applying is not null) return await Applying(register, cancellationToken);
            return Snapshot = Snapshot with { Status = register ? SignInStartupStatus.Registered : SignInStartupStatus.NotRegistered, Message = register ? "Registered." : "Not registered." };
        }
    }
    private static async Task<(Registration Registration, ReminderClock Clock, SignInStartupViewModel Model)> ReadyAsync()
    {
        var registration = new Registration(); var clock = new ReminderClock(); var model = new SignInStartupViewModel(registration, clock);
        await model.RefreshAsync(); return (registration, clock, model);
    }
    [Fact]
    public void ConstructionNeverReadsOrRegistersStartup()
    {
        var registration = new Registration(); var model = new SignInStartupViewModel(registration, new ReminderClock());
        Assert.Equal(0, registration.Inspections); Assert.Empty(registration.Writes); Assert.False(model.CanRegister); Assert.False(model.CanRemove);
    }
    [Fact]
    public async Task RefreshIsReadOnlyAndNeverRepairsExistingRegistration()
    {
        var setup = await ReadyAsync(); Assert.True(setup.Model.CanRegister); Assert.Empty(setup.Registration.Writes);
        setup.Registration.Snapshot = setup.Registration.Snapshot with { Status = SignInStartupStatus.Registered };
        await setup.Model.RefreshAsync(); Assert.False(setup.Model.CanRegister); Assert.True(setup.Model.CanRemove); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task ExactReviewContainsAllAuthorityAndNoWrite()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        Assert.Equal(setup.Registration.Snapshot, preview.Snapshot); Assert.Contains(preview.Snapshot.CommandLine, preview.Disclosure);
        Assert.Contains(preview.Snapshot.DataDirectory, preview.Disclosure); Assert.Contains("HKEY_CURRENT_USER", preview.Disclosure);
        Assert.Contains("not a background service", preview.Disclosure); Assert.Contains("does not start microphone", preview.Disclosure);
        Assert.Contains("Cancellation after a Windows write is not rollback", preview.Disclosure); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task CancelNeverWritesAndRevokesThatReview()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        setup.Model.CancelPreview(preview); await setup.Model.ApplyAsync(preview); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task RegistrationIsOneUseAndRemovalNeedsAnotherReview()
    {
        var setup = await ReadyAsync(); var enable = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        await setup.Model.ApplyAsync(enable); await setup.Model.ApplyAsync(enable); Assert.Equal([true], setup.Registration.Writes);
        var remove = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(false)); Assert.False(remove.Register);
        Assert.Contains("Remove only the matching", remove.Disclosure); await setup.Model.ApplyAsync(remove);
        Assert.Equal([true, false], setup.Registration.Writes); Assert.True(setup.Model.CanRegister);
    }
    [Fact]
    public async Task CopiedPreviewCannotAuthorizeAWrite()
    {
        var setup = await ReadyAsync(); var original = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        var copy = new SignInStartupPreview(true, original.Snapshot, original.Version, original.Timestamp);
        await setup.Model.ApplyAsync(copy); await setup.Model.ApplyAsync(original); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task ReplacedOrRefreshedReviewIsRevoked()
    {
        var setup = await ReadyAsync(); var first = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        await setup.Model.PrepareAsync(true); await setup.Model.ApplyAsync(first); Assert.Empty(setup.Registration.Writes);
        var next = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true)); await setup.Model.RefreshAsync();
        await setup.Model.ApplyAsync(next); Assert.Empty(setup.Registration.Writes);
    }
    [Theory]
    [InlineData(119, true)]
    [InlineData(120, false)]
    [InlineData(121, false)]
    [InlineData(-1, false)]
    public async Task ReviewUsesBoundedMonotonicExpiry(int seconds, bool allowed)
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        setup.Clock.Advance(TimeSpan.FromSeconds(seconds)); await setup.Model.ApplyAsync(preview);
        Assert.Equal(allowed ? 1 : 0, setup.Registration.Writes.Count);
    }
    [Fact]
    public async Task WallClockChangeDoesNotExtendOrRevokeFreshMonotonicReview()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        setup.Clock.Utc = setup.Clock.Utc.AddYears(-10); await setup.Model.ApplyAsync(preview); Assert.Single(setup.Registration.Writes);
    }
    [Fact]
    public async Task NavigationRevokesReviewUntilFreshInspection()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        setup.Model.Suspend(); await setup.Model.ApplyAsync(preview); Assert.False(setup.Model.CanRegister); Assert.Null(await setup.Model.PrepareAsync(true));
        await setup.Model.RefreshAsync(); Assert.True(setup.Model.CanRegister); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task LateInspectionCannotRestoreRevokedReview()
    {
        var setup = await ReadyAsync(); var result = new TaskCompletionSource<SignInStartupSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Registration.Inspecting = _ => result.Task; var preparation = setup.Model.PrepareAsync(true); setup.Model.Suspend();
        result.SetResult(setup.Registration.Snapshot); Assert.Null(await preparation); Assert.False(setup.Model.CanRegister); Assert.Empty(setup.Registration.Writes);
    }
    [Fact]
    public async Task PreCancelledApprovalIsConsumedWithoutWriting()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); await setup.Model.ApplyAsync(preview, cancellation.Token);
        Assert.Contains("not rollback", setup.Model.Status); await setup.Model.ApplyAsync(preview);
        Assert.Empty(setup.Registration.Writes); Assert.Contains("missing, replaced", setup.Model.Status);
    }
    [Fact]
    public async Task ExternalChangeRequiresNewReviewAndDoesNotAutoRetry()
    {
        var setup = await ReadyAsync(); var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true));
        setup.Registration.Snapshot = setup.Registration.Snapshot with { Status = SignInStartupStatus.Conflict };
        await setup.Model.ApplyAsync(preview); await setup.Model.ApplyAsync(preview); Assert.Empty(setup.Registration.Writes); Assert.False(setup.Model.CanRegister);
    }
    [Fact]
    public async Task UnverifiedBackendReturnDoesNotClaimSuccess()
    {
        var setup = await ReadyAsync(); setup.Registration.Applying = (_, _) => Task.FromResult(setup.Registration.Snapshot);
        var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true)); await setup.Model.ApplyAsync(preview);
        Assert.Contains("not verified", setup.Model.Status); Assert.False(setup.Model.CanRegister); Assert.False(setup.Model.CanRemove); Assert.Single(setup.Registration.Writes);
    }
    [Theory]
    [InlineData("command")]
    [InlineData("application")]
    [InlineData("data")]
    public async Task DifferentReturnedTargetCannotBeReportedAsApproved(string field)
    {
        var setup = await ReadyAsync();
        setup.Registration.Applying = (_, _) => Task.FromResult(setup.Registration.Snapshot with
        {
            Status = SignInStartupStatus.Registered,
            CommandLine = field == "command" ? "different command" : setup.Registration.Snapshot.CommandLine,
            ExecutablePath = field == "application" ? "different application" : setup.Registration.Snapshot.ExecutablePath,
            DataDirectory = field == "data" ? "different data" : setup.Registration.Snapshot.DataDirectory
        });
        var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true)); await setup.Model.ApplyAsync(preview);
        Assert.Contains("not verified", setup.Model.Status); Assert.False(setup.Model.CanRemove); Assert.Single(setup.Registration.Writes);
    }
    [Fact]
    public async Task UnexpectedErrorsDoNotExposeTheirContentOrAutomaticallyRetry()
    {
        var setup = await ReadyAsync(); setup.Registration.Applying = (_, _) => throw new IOException("OWNED_SECRET_CANARY");
        var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true)); await setup.Model.ApplyAsync(preview); await setup.Model.ApplyAsync(preview);
        Assert.DoesNotContain("OWNED_SECRET_CANARY", setup.Model.Status); Assert.Single(setup.Registration.Writes);
    }
    [Fact]
    public async Task VerifiedWriteAfterStopIsNotRolledBackAndIdleWaitsForIt()
    {
        var setup = await ReadyAsync(); var release = new TaskCompletionSource<SignInStartupSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Registration.Applying = (_, _) => release.Task;
        var preview = Assert.IsType<SignInStartupPreview>(await setup.Model.PrepareAsync(true)); var applying = setup.Model.ApplyAsync(preview); var idle = setup.Model.WhenIdle;
        setup.Model.Suspend(); Assert.False(idle.IsCompleted);
        setup.Registration.Snapshot = setup.Registration.Snapshot with { Status = SignInStartupStatus.Registered, Message = "Observed registered." };
        release.SetResult(setup.Registration.Snapshot); await applying; await idle;
        Assert.Equal([true], setup.Registration.Writes); Assert.Contains("not rolled back", setup.Model.Status); Assert.Contains("Observed registered", setup.Model.State);
        Assert.False(setup.Model.CanRegister); Assert.False(setup.Model.CanRemove); await setup.Model.RefreshAsync(); Assert.True(setup.Model.CanRemove);
    }
    [Fact]
    public async Task ConcurrentPreparationDoesNotIssueMultipleReviews()
    {
        var setup = await ReadyAsync(); var release = new TaskCompletionSource<SignInStartupSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Registration.Inspecting = _ => release.Task; var first = setup.Model.PrepareAsync(true);
        Assert.Null(await setup.Model.PrepareAsync(true)); release.SetResult(setup.Registration.Snapshot); Assert.NotNull(await first); Assert.Empty(setup.Registration.Writes);
    }
    [Theory]
    [InlineData(SignInStartupStatus.Conflict)]
    [InlineData(SignInStartupStatus.Unavailable)]
    public async Task UnsupportedOrConflictingStateCannotBeApproved(SignInStartupStatus state)
    {
        var setup = await ReadyAsync(); setup.Registration.Snapshot = setup.Registration.Snapshot with { Status = state };
        await setup.Model.RefreshAsync(); Assert.Null(await setup.Model.PrepareAsync(true)); Assert.Null(await setup.Model.PrepareAsync(false)); Assert.Empty(setup.Registration.Writes);
    }
}
