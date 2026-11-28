using JXAssistant.Core;
using JXAssistant.Infrastructure;

namespace JXAssistant.Tests.Integration;

public sealed class SettingsTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();

    [Fact] public async Task MissingSettingsUseSafeDefaultsWithoutWriting()
    {
        using var store = new JsonSettingsStore(workspace.Paths);
        var loaded = await store.LoadAsync();
        Assert.Equal(new AppPreferences(), loaded.Preferences);
        Assert.Null(loaded.RecoveryNotice);
        Assert.False(File.Exists(workspace.Paths.Settings));
    }
    [Fact] public async Task PreferencesRoundTripAcrossIndependentStoreInstances()
    {
        var expected = new AppPreferences { Theme = AppTheme.Dark, CloseToTray = true, ShortcutEnabled = true, DiagnosticHistoryEnabled = true, RetentionDays = 30 };
        using (var writer = new JsonSettingsStore(workspace.Paths)) await writer.SaveAsync(expected);
        using var reader = new JsonSettingsStore(workspace.Paths);
        Assert.Equal(expected, (await reader.LoadAsync()).Preferences);
        Assert.Empty(Directory.GetFiles(workspace.Paths.Root, "*.tmp"));
    }
    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{\"Theme\":\"Unknown\"}")]
    [InlineData("{\"Theme\":2}")]
    [InlineData("{\"RetentionDays\":0}")]
    [InlineData("{\"Unrecognized\":true}")]
    public async Task InvalidSettingsArePreservedAndRecoveryIsVisible(string invalid)
    {
        await File.WriteAllTextAsync(workspace.Paths.Settings, invalid);
        using var store = new JsonSettingsStore(workspace.Paths);
        var loaded = await store.LoadAsync();
        Assert.Equal(new AppPreferences(), loaded.Preferences);
        Assert.NotNull(loaded.RecoveryNotice);
        var backup = Assert.Single(Directory.GetFiles(workspace.Paths.Root, "*.corrupt"));
        Assert.Equal(invalid, await File.ReadAllTextAsync(backup));
        Assert.False(File.Exists(workspace.Paths.Settings));
    }
    [Fact] public async Task OversizeSettingsAreNotParsed()
    {
        await File.WriteAllTextAsync(workspace.Paths.Settings, new string(' ', 65537));
        using var store = new JsonSettingsStore(workspace.Paths);
        Assert.NotNull((await store.LoadAsync()).RecoveryNotice);
    }
    [Fact] public async Task ConcurrentSavesRemainValidAndAtomic()
    {
        using var store = new JsonSettingsStore(workspace.Paths);
        await Task.WhenAll(Enumerable.Range(1, 20).Select(days => store.SaveAsync(new AppPreferences { RetentionDays = days })));
        var loaded = await store.LoadAsync();
        Assert.InRange(loaded.Preferences.RetentionDays, 1, 20);
        Assert.Null(loaded.RecoveryNotice);
        Assert.Empty(Directory.GetFiles(workspace.Paths.Root, "*.tmp"));
    }
    [Fact] public async Task InvalidSaveDoesNotOverwriteValidConfiguration()
    {
        using var store = new JsonSettingsStore(workspace.Paths);
        var expected = new AppPreferences { Theme = AppTheme.Light };
        await store.SaveAsync(expected);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new AppPreferences { TrayEnabled = false, CloseToTray = true }));
        Assert.Equal(expected, (await store.LoadAsync()).Preferences);
    }
    [Fact] public async Task CancellationDoesNotWriteSettings()
    {
        using var store = new JsonSettingsStore(workspace.Paths);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new(), cancel.Token));
        Assert.False(File.Exists(workspace.Paths.Settings));
    }
    [Fact] public async Task LockedFileIsNotMisclassifiedAsCorrupt()
    {
        await File.WriteAllTextAsync(workspace.Paths.Settings, "{}");
        using var locked = new FileStream(workspace.Paths.Settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var store = new JsonSettingsStore(workspace.Paths);
        await Assert.ThrowsAnyAsync<IOException>(() => store.LoadAsync());
        Assert.Empty(Directory.GetFiles(workspace.Paths.Root, "*.corrupt"));
    }
}