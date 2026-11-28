using JXAssistant.App;
using JXAssistant.Core;

namespace JXAssistant.Tests.Unit;

public sealed class PreferencesTests
{
    [Fact] public void DefaultsHaveNoBackgroundShortcutOrDiagnosticHistory()
    {
        var preferences = new AppPreferences();
        preferences.Validate();
        Assert.False(preferences.CloseToTray);
        Assert.False(preferences.ShortcutEnabled);
        Assert.False(preferences.DiagnosticHistoryEnabled);
        Assert.Equal(AppTheme.System, preferences.Theme);
    }
    [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(91)] [InlineData(int.MaxValue)]
    public void RetentionOutsideBoundsFails(int days) => Assert.Throws<ArgumentOutOfRangeException>(() => new AppPreferences { RetentionDays = days }.Validate());
    [Theory] [InlineData(1)] [InlineData(14)] [InlineData(90)]
    public void RetentionWithinBoundsSucceeds(int days) => new AppPreferences { RetentionDays = days }.Validate();
    [Fact] public void UnknownThemeFails() => Assert.Throws<ArgumentOutOfRangeException>(() => new AppPreferences { Theme = (AppTheme)99 }.Validate());
    [Fact] public void CannotHideWithoutTray() => Assert.Throws<ArgumentException>(() => new AppPreferences { TrayEnabled = false, CloseToTray = true }.Validate());
    [Theory] [InlineData("relative")] [InlineData("")]
    public void DataDirectoryMustBeAbsolute(string value) => Assert.Throws<ArgumentException>(() => new DataPaths(value));
    [Fact] public void DataPathsStayWithinRoot()
    {
        using var workspace = new TemporaryWorkspace();
        Assert.Equal(Path.Combine(workspace.Paths.Root, "settings.json"), workspace.Paths.Settings);
        Assert.Equal(Path.Combine(workspace.Paths.Root, "jxassistant.db"), workspace.Paths.Database);
    }
    [Fact] public void SmokeRequiresIsolatedDirectory() => Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--smoke-test", Path.GetFullPath("report.json")]));
    [Fact] public void UnknownSwitchFails() => Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--execute", "anything"]));
    [Fact] public void MissingValueFails() => Assert.Throws<ArgumentException>(() => LaunchOptions.Parse(["--data-dir"]));
    [Theory] [InlineData("0")] [InlineData("16000")]
    public void UnboundedSmokeDelayFails(string delay) => Assert.Throws<ArgumentOutOfRangeException>(() => LaunchOptions.Parse(["--smoke-delay-ms", delay]));
    [Fact] public void NormalLaunchDoesNotEnableSmoke()
    {
        var options = LaunchOptions.Parse([]);
        Assert.Null(options.SmokeReport);
        Assert.Null(options.DataDirectory);
    }
}