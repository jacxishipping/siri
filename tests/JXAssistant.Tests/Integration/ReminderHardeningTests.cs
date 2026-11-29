using JXAssistant.App.ViewModels;
using JXAssistant.Core.Reminders;
using JXAssistant.Infrastructure.Reminders;
using JXAssistant.Tests.Support;
using JXAssistant.Windows;

namespace JXAssistant.Tests.Integration;

public sealed class ReminderHardeningTests
{
    [Fact]
    public async Task ActualWindowsCurrentUserProtectionRoundTripsReminderUnicode()
    {
        using var workspace=new TemporaryWorkspace(); var clock=new ReminderClock();
        using var store=new SqliteReminderRepository(workspace.Paths,new WindowsSecretProtector(),clock);
        await store.InitializeAsync(); await store.SetOptionsAsync(new(true));
        var due=clock.Utc.AddHours(1); var draft=new ReminderDraft("\u65e5\u672c\U0001f600","Actual same-user DPAPI reminder fixture",new("UTC",DateOnly.FromDateTime(due.DateTime),TimeOnly.FromDateTime(due.DateTime),ReminderRepeat.Once));
        var saved=await store.SaveAsync(null,0,draft);
        using var restored=new SqliteReminderRepository(workspace.Paths,new WindowsSecretProtector(),clock); await restored.InitializeAsync();
        Assert.Equal(saved,Assert.Single(await restored.SearchAsync("\u65e5\u672c")));
    }
    [Fact]
    public async Task NativeCleanupUncertaintyDoesNotUndoCommittedOptOutOrClaimErasure()
    {
        using var fixture=new ReminderFixture(); await fixture.EnableAsync(true); await fixture.Service.SaveAsync(null,0,fixture.Draft());
        fixture.Notifications.CleanupSucceeds=false; await fixture.Service.SetOptionsAsync(new());
        Assert.False(fixture.Store.Options.Enabled); Assert.Empty(await fixture.Store.SearchAsync("")); Assert.Contains("cleanup was not verified",fixture.Service.Health);
    }
    [Fact]
    public async Task RevokingWindowsConsentBeforeDispatchLeavesOnlyInAppAttention()
    {
        using var fixture=new ReminderFixture(); await fixture.EnableAsync(true);
        fixture.Notifications.Showing=async (_,current,_)=>{await fixture.Service.SetOptionsAsync(new(true));Assert.False(current());return ReminderDelivery.Revoked;};
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        var item=Assert.Single(await fixture.Store.SearchAsync("")); Assert.True(item.Attention); Assert.Equal(ReminderDelivery.Revoked,item.Delivery); Assert.False(fixture.Store.Options.WindowsNotifications);
    }
    [Fact]
    public async Task OverlappingTicksCannotDuplicateAWindowsSubmission()
    {
        using var fixture=new ReminderFixture(); await fixture.EnableAsync(true);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Notifications.Showing=async (_,current,_)=>{entered.SetResult();await release.Task;return current()?ReminderDelivery.WindowsAccepted:ReminderDelivery.Revoked;};
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var first=fixture.Service.TickAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await fixture.Service.TickAsync(); release.SetResult(); await first;
        Assert.Equal(1,fixture.Notifications.ShowCalls); Assert.Single(await fixture.Store.SearchAsync(""));
    }
    [Fact]
    public async Task UnavailableNativeReviewInvalidatesTheOutstandingPreview()
    {
        using var fixture=new ReminderFixture(); using var model=new ReminderViewModel(fixture.Store,fixture.Service,fixture.Clock);
        await model.InitializeAsync(); await model.UpdateOptionsAsync(new(true)); model.Title="Owned modal fixture"; model.Text="Inert body";
        model.DueLocal=fixture.Clock.GetLocalNow().AddHours(1).ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);
        var preview=Assert.IsType<PreparedReminder>(model.PrepareSave()); model.ReportReviewUnavailable(); await model.SaveAsync(preview);
        Assert.Empty(await fixture.Store.SearchAsync("")); Assert.Contains("preview",model.Status);
    }
}
