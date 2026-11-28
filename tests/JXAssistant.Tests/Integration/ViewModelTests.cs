using JXAssistant.App.ViewModels;
using JXAssistant.Core;
using JXAssistant.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace JXAssistant.Tests.Integration;

public sealed class ViewModelTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    private AssistantViewModel Create(ISettingsStore settings, ISystemInventory? inventory = null) => new(settings,
        new SqliteDiagnosticsRepository(workspace.Paths), inventory ?? new TestInventory(), workspace.Paths,
        NullLogger<AssistantViewModel>.Instance);

    private sealed class TestInventory : ISystemInventory
    {
        public Task<SystemSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new SystemSnapshot("Test host", "x64", "test runtime", [], [], "No audio capture in tests"));
        }
    }
    private sealed class CancellableInventory : ISystemInventory
    {
        public async Task<SystemSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable after canceled delay");
        }
    }

    [Fact] public async Task InitializationDoesNotRecordHistoryWithoutConsent()
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        var model = Create(settings);
        await model.InitializeAsync(CancellationToken.None);
        Assert.True(model.StartupSucceeded);
        Assert.False(model.IsBusy);
        Assert.True(model.WhenIdle.IsCompletedSuccessfully);
        Assert.Equal(0, (await new SqliteDiagnosticsRepository(workspace.Paths).GetSummaryAsync()).EventCount);
    }
    [Fact] public async Task SavedPreferencesAreAppliedAndDiagnosedAfterConsent()
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        var model = Create(settings);
        await model.InitializeAsync(CancellationToken.None);
        AppPreferences? applied = null;
        model.PreferencesApplied += preferences => applied = preferences;
        model.ThemeIndex = (int)AppTheme.Dark;
        model.DiagnosticHistoryEnabled = true;
        await model.SaveAsync(CancellationToken.None);
        Assert.NotNull(applied);
        Assert.Equal(AppTheme.Dark, applied.Theme);
        Assert.Equal(applied, (await settings.LoadAsync()).Preferences);
        Assert.Equal(1, (await new SqliteDiagnosticsRepository(workspace.Paths).GetSummaryAsync()).EventCount);
    }
    [Fact] public void DisablingTrayAlsoDisablesCloseToTray()
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        var model = Create(settings);
        model.CloseToTray = true;
        model.TrayEnabled = false;
        Assert.False(model.CloseToTray);
    }
    [Theory] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(1.5)]
    public async Task InvalidUiRetentionDoesNotPersist(double value)
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        var model = Create(settings);
        await model.InitializeAsync(CancellationToken.None);
        model.RetentionDays = value;
        await model.SaveAsync(CancellationToken.None);
        Assert.True(model.HasNotice);
        Assert.False(File.Exists(workspace.Paths.Settings));
    }
    [Fact] public async Task ClearHistoryRefreshesObservedDatabaseCount()
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        await settings.SaveAsync(new AppPreferences { DiagnosticHistoryEnabled = true });
        var model = Create(settings);
        await model.InitializeAsync(CancellationToken.None);
        await model.ClearHistoryAsync(CancellationToken.None);
        Assert.Contains("0 diagnostic events", model.DatabaseStatus);
    }
    [Fact] public async Task CanceledInitializationNeverClaimsReadyAndDrainsBeforeShutdown()
    {
        using var settings = new JsonSettingsStore(workspace.Paths);
        var model = Create(settings, new CancellableInventory());
        using var cancel = new CancellationTokenSource();
        var initializing = model.InitializeAsync(cancel.Token);
        Assert.True(model.IsBusy);
        var idle = model.WhenIdle;
        Assert.False(idle.IsCompleted);
        cancel.Cancel();
        await initializing;
        await idle;
        Assert.False(model.StartupSucceeded);
        Assert.False(model.IsBusy);
        Assert.Contains("canceled", model.Notice);
    }
}