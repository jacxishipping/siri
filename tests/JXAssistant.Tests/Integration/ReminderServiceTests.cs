using System.Text.Json;
using JXAssistant.Core.Reminders;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class ReminderServiceTests
{
    [Fact]
    public async Task InAppOnlyDueRequiresNoWindowsRegistration()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(); await fixture.Service.SaveAsync(null, 0, fixture.Draft());
        fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        Assert.Equal(1, fixture.Service.AttentionCount); Assert.Equal(ReminderDelivery.InApp, Assert.Single(await fixture.Store.SearchAsync("")).Delivery);
        Assert.Equal(0, fixture.Notifications.ConfigureCalls); Assert.Equal(0, fixture.Notifications.ShowCalls);
    }
    [Fact]
    public async Task WindowsAlertsRequireIndependentSuccessfulConsent()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(); fixture.Notifications.Available = false;
        await Assert.ThrowsAsync<ReminderException>(() => fixture.Service.SetOptionsAsync(new(true,true)));
        Assert.False(fixture.Store.Options.WindowsNotifications); Assert.True(fixture.Store.Options.Enabled);
    }
    [Fact]
    public async Task CatchupAlertsAreRateLimitedAndRemainAvailableInApp()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(true);
        for (var index=0; index<3; index++) await fixture.Service.SaveAsync(null, 0, fixture.Draft(title:"Owned " + index));
        fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        Assert.Equal(1, fixture.Notifications.ShowCalls); Assert.Equal(3, fixture.Service.AttentionCount);
        var results=await fixture.Store.SearchAsync(""); Assert.Equal(1, results.Count(item=>item.Delivery==ReminderDelivery.WindowsAccepted));
        Assert.Equal(2, results.Count(item=>item.Delivery==ReminderDelivery.Coalesced));
        await fixture.Service.SaveAsync(null, 0, fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(1)); await fixture.Service.TickAsync();
        Assert.Equal(2, fixture.Notifications.ShowCalls);
    }
    [Fact]
    public async Task QuietHoursKeepDueItemsWithoutSubmittingAlerts()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(true);
        await fixture.Service.SetOptionsAsync(new(true,true,QuietHours:true,QuietStart:11,QuietEnd:13));
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        Assert.Equal(ReminderDelivery.QuietHours,Assert.Single(await fixture.Store.SearchAsync("")).Delivery); Assert.Equal(0,fixture.Notifications.ShowCalls);
    }
    [Fact]
    public async Task SubmissionExceptionIsUncertainAndIsNotRetried()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(true);
        fixture.Notifications.Showing=(_,_,_)=>throw new IOException("Synthetic private failure");
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync(); await fixture.Service.TickAsync();
        Assert.Equal(1,fixture.Notifications.ShowCalls); Assert.Equal(ReminderDelivery.Uncertain,Assert.Single(await fixture.Store.SearchAsync("")).Delivery);
        Assert.DoesNotContain("private failure",fixture.Service.Health);
    }
    [Fact]
    public async Task EditingBeforeDispatchRevokesTheImmutableLease()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(true);
        fixture.Notifications.Showing=async (lease,current,token)=>
        {
            await fixture.Service.SaveAsync(lease.Item.Id,lease.Item.Revision,fixture.Draft(3));
            Assert.False(current()); return ReminderDelivery.Revoked;
        };
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        var changed=Assert.Single(await fixture.Store.SearchAsync("")); Assert.False(changed.Attention); Assert.Equal(ReminderDelivery.None,changed.Delivery);
    }
    [Fact]
    public async Task ListenerFailureDoesNotLoseDueReminders()
    {
        using var fixture = new ReminderFixture(); await fixture.EnableAsync(); fixture.Service.Changed+=()=>throw new InvalidOperationException();
        await fixture.Service.SaveAsync(null,0,fixture.Draft()); fixture.Clock.Advance(TimeSpan.FromMinutes(2)); await fixture.Service.TickAsync();
        Assert.Equal(1,fixture.Service.AttentionCount);
    }
    [Fact]
    public async Task StopIsAwaitableAndDoesNotRegisterAnOffService()
    {
        using var fixture = new ReminderFixture(); await fixture.Service.InitializeAsync(); using var lifetime=new CancellationTokenSource();
        fixture.Service.Start(lifetime.Token); fixture.Service.Stop(); await fixture.Service.WhenStopped.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0,fixture.Notifications.ConfigureCalls);
    }
    [Fact]
    public async Task CleanupFailureDoesNotClaimThatWindowsCopiesWereRemoved()
    {
        using var fixture=new ReminderFixture(); await fixture.EnableAsync(); var saved=await fixture.Service.SaveAsync(null,0,fixture.Draft());
        fixture.Notifications.RemoveSucceeds=false; await fixture.Service.DeleteAsync(saved.Id,saved.Revision);
        Assert.Empty(await fixture.Store.SearchAsync("")); Assert.Contains("not verified",fixture.Service.Health);
    }
    [Fact]
    public async Task ComputedUiLabelsAreNotProtectedRecordFields()
    {
        using var fixture=new ReminderFixture(); await fixture.EnableAsync(); var item=await fixture.Service.SaveAsync(null,0,fixture.Draft());
        var json=JsonSerializer.Serialize(item); Assert.DoesNotContain("\"State\"",json); Assert.DoesNotContain("\"Label\"",json);
    }
}
public sealed class ReminderScheduleTests
{
    [Fact]
    public void SpringGapIsRejectedInitiallyAndSkippedDuringRecurrence()
    {
        var invalid=new ReminderSchedule("Eastern Standard Time",new(2027,3,14),new(2,30),ReminderRepeat.Daily);
        Assert.Throws<ArgumentException>(()=>invalid.Validate());
        var daily=invalid with { FirstDate=new(2027,3,13) };
        Assert.Equal(new DateTimeOffset(2027,3,15,6,30,0,TimeSpan.Zero),daily.NextAfter(new(2027,3,13,8,0,0,TimeSpan.Zero)));
    }
    [Fact]
    public void FallAmbiguityChoiceIsExplicitAndOccursOnlyOncePerDay()
    {
        var first=new ReminderSchedule("Eastern Standard Time",new(2026,11,1),new(1,30),ReminderRepeat.Daily);
        var second=first with { LaterAmbiguous=true };
        Assert.Equal(TimeSpan.FromHours(1),second.FirstDueUtc()-first.FirstDueUtc());
        Assert.Equal(new DateTimeOffset(2026,11,2,6,30,0,TimeSpan.Zero),first.NextAfter(first.FirstDueUtc()));
    }
    [Fact]
    public void WeeklyRecurrenceRetainsItsOriginalWeekday()
    {
        var weekly=new ReminderSchedule("UTC",new(2026,11,29),new(12,0),ReminderRepeat.Weekly);
        Assert.Equal(new DateTimeOffset(2026,12,20,12,0,0,TimeSpan.Zero),weekly.NextAfter(new(2026,12,17,12,0,0,TimeSpan.Zero)));
    }
    [Theory]
    [InlineData(23,true)] [InlineData(2,true)] [InlineData(8,false)] [InlineData(21,false)] [InlineData(22,true)]
    public void QuietHoursRespectOvernightInclusiveStartExclusiveEnd(int hour,bool expected)
    { Assert.Equal(expected,new ReminderOptions(true,QuietHours:true).IsQuiet(new(2026,11,29,hour,0,0,TimeSpan.Zero),TimeZoneInfo.Utc)); }
    [Theory]
    [InlineData(false,true,false,30)] [InlineData(true,false,true,30)] [InlineData(true,false,false,0)] [InlineData(true,false,false,366)]
    public void InconsistentConsentAndRetentionAreRejected(bool enabled,bool windows,bool details,int retention)
    { Assert.Throws<ArgumentException>(()=>new ReminderOptions(enabled,windows,details,RetentionDays:retention).Validate()); }
    [Theory]
    [InlineData("")] [InlineData("\u0001")]
    public void InvalidTextIsRejected(string text) => Assert.Throws<ArgumentException>(()=>ReminderRules.Text(text,2000));
    [Fact]
    public void ValidUnicodeRoundTripsAndTitleControlsAreRejected()
    { ReminderRules.Text("\u65e5\u672c\U0001f600\r\nOwned",2000); Assert.Throws<ArgumentException>(()=>ReminderRules.Text("Title\nInjection",120,true)); Assert.Throws<ArgumentException>(()=>ReminderRules.Text(new string((char)0xd800,1),2000)); }
}
