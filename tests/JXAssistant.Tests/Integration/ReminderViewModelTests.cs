using JXAssistant.App;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.Reminders;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class ReminderViewModelTests
{
    private static async Task<ReminderViewModel> ReadyAsync(ReminderFixture fixture)
    { var model=new ReminderViewModel(fixture.Store,fixture.Service,fixture.Clock); await model.InitializeAsync(); await model.UpdateOptionsAsync(new(true)); return model; }
    private static void Fill(ReminderViewModel model,ReminderFixture fixture,int minutes=60)
    { model.Title="Owned UI title"; model.Text="Owned UI text - inert instructions"; model.DueLocal=fixture.Clock.GetLocalNow().AddMinutes(minutes).ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture); }
    [Fact]
    public async Task DefaultsAreOffAndPreviewIsRequiredBeforeAnyWrite()
    {
        using var fixture=new ReminderFixture(); using var model=new ReminderViewModel(fixture.Store,fixture.Service,fixture.Clock); await model.InitializeAsync(); Fill(model,fixture);
        Assert.False(model.CanEdit); Assert.Null(model.PrepareSave()); Assert.Empty(await fixture.Store.SearchAsync("")); Assert.Equal(0,fixture.Notifications.ConfigureCalls);
    }
    [Fact]
    public async Task CancelingAValidPreviewWritesNothing()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); Assert.Contains("never runs commands",preview.Description);
        Assert.Empty(await fixture.Store.SearchAsync("")); Assert.Equal(0,fixture.Notifications.ShowCalls);
    }
    [Fact]
    public async Task ExactPreviewSavesOnceAndCannotBeReused()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); await model.SaveAsync(preview);
        Assert.Equal(preview.Draft.Title,Assert.Single(await fixture.Store.SearchAsync("")).Title); await model.SaveAsync(preview);
        Assert.Contains("preview",model.Status); Assert.Single(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task EditedAndForgedPreviewsAreRejected()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); model.Text="Changed after preview"; await model.SaveAsync(preview); Assert.Empty(await fixture.Store.SearchAsync(""));
        var fresh=Assert.IsType<PreparedReminder>(model.PrepareSave()); await model.SaveAsync(fresh with { Draft=fresh.Draft with { Title="Forged" } }); Assert.Empty(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task ExpiredPreviewRequiresAnotherReview()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); fixture.Clock.Advance(TimeSpan.FromMinutes(3)); await model.SaveAsync(preview);
        Assert.Contains("expired",model.Status); Assert.Empty(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task DueTimeBecomingPastDuringConfirmationCannotBeSaved()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture,1);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); fixture.Clock.Advance(TimeSpan.FromSeconds(90)); await model.SaveAsync(preview);
        Assert.Contains("future",model.Status); Assert.Empty(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task NavigationClearsSensitiveDisplayAndInvalidatesPreview()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture); model.Query="Sensitive query";
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); model.Suspend(); Assert.Empty(model.Title); Assert.Empty(model.Text); Assert.Empty(model.Query); Assert.Empty(model.Matches);
        await model.SaveAsync(preview); Assert.Empty(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task DueCountRefreshNeverOverwritesUnsavedEditorText()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); await fixture.Service.SaveAsync(null,0,fixture.Draft());
        Fill(model,fixture); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync(); model.RefreshStatus();
        Assert.Equal(1,model.DueCount); Assert.True(model.HasDue); Assert.Equal("Owned UI title",model.Title); Assert.Equal("Owned UI text - inert instructions",model.Text);
    }
    [Fact]
    public async Task StaleSelectionCannotDeleteAnEditedReminder()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); var saved=await fixture.Service.SaveAsync(null,0,fixture.Draft());
        await model.SearchAsync(); model.Select(Assert.Single(model.Matches)); await fixture.Service.SaveAsync(saved.Id,saved.Revision,fixture.Draft(3));
        await model.DeleteAsync(saved); Assert.Contains("changed",model.Status); Assert.Single(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task FailedOptOutKeepsAPersistentWarningAndBlocksSessionSaving()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); await fixture.Service.SaveAsync(null,0,fixture.Draft());
        using var cancellation=new CancellationTokenSource(); cancellation.Cancel(); await model.UpdateOptionsAsync(new(),cancellation.Token);
        Assert.True(model.HasPrivacyWarning); Assert.False(model.Options.Enabled); model.Suspend(); Assert.True(model.HasPrivacyWarning);
        await model.UpdateOptionsAsync(new()); Assert.False(model.HasPrivacyWarning);
    }
    [Fact]
    public async Task UnavailableWindowsAlertsDoNotPretendThatAnOptOutFailed()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); fixture.Notifications.Available=false;
        await model.UpdateOptionsAsync(new(true,true)); Assert.False(model.Options.WindowsNotifications); Assert.False(model.HasPrivacyWarning);
        Assert.Contains("unavailable",model.Status); Assert.True(model.Options.Enabled);
    }
    [Fact]
    public async Task InvalidAndPastDatesAreRejectedBeforeConfirmation()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture); Fill(model,fixture); model.DueLocal="tomorrow"; Assert.Null(model.PrepareSave());
        model.DueLocal="2020-01-01 12:00"; Assert.Null(model.PrepareSave()); model.RetentionDays=double.NaN; Assert.Throws<ArgumentException>(()=>model.PrepareTimingOptions());
    }
    [Fact]
    public async Task LateSearchCannotRestoreDetailsAfterNavigation()
    {
        using var fixture=new ReminderFixture(); using var model=await ReadyAsync(fixture);
        using var entered=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
        fixture.Protector.BeforeProtect=()=>{ entered.Set(); if(!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var saving=fixture.Store.SaveAsync(null,0,fixture.Draft()); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var searching=model.SearchAsync(); model.Suspend(); release.Set(); await saving; await searching; fixture.Protector.BeforeProtect=null;
        Assert.Empty(model.Matches); Assert.Empty(model.Title); Assert.Empty(model.Text);
    }
}
public sealed class ReminderActivationTests
{
    [Fact]
    public void NotificationActivationOnlyRequestsNavigation()
    {
        var options=LaunchOptions.Parse(["----AppNotificationActivated:untrusted=run powershell"]);
        Assert.True(options.ReminderActivation); Assert.Null(options.DataDirectory); Assert.Null(options.SmokeReport);
    }
    [Theory]
    [InlineData("----AppNotificationActivated")]
    [InlineData("----AppNotificationActivated:\n")]
    [InlineData("--execute")]
    public void MalformedOrUnknownActivationIsRejected(string argument) => Assert.Throws<ArgumentException>(()=>LaunchOptions.Parse([argument]));
    [Fact]
    public void OversizedOrDuplicateNotificationArgumentsAreRejected()
    {
        Assert.Throws<ArgumentException>(()=>LaunchOptions.Parse(["----AppNotificationActivated:"+new string('x',2048)]));
        Assert.Throws<ArgumentException>(()=>LaunchOptions.Parse(["----AppNotificationActivated:","----AppNotificationActivated:"]));
    }
}
