using JXAssistant.App.ViewModels;
using JXAssistant.Core.Reminders;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JXAssistant.App.Views;

public sealed partial class ReminderView : UserControl
{
    private ReminderViewModel? model;
    private CancellationToken lifetime;
    public ReminderView() => InitializeComponent();
    public void Attach(ReminderViewModel viewModel,CancellationToken token) { model=viewModel; DataContext=model; lifetime=token; }
    public void Suspend() => model?.Suspend();
    public async void ActivateWorkspace() { if(model?.IsReady==true && !lifetime.IsCancellationRequested) await model.SearchAsync(lifetime); }
    private bool dialogOpen;
    private async Task<bool> ConfirmAsync(string title,string message,string action)
    {
        if(lifetime.IsCancellationRequested || dialogOpen) return false;
        dialogOpen=true;
        try
        {
            var content=new ScrollViewer { MaxHeight=340,Content=new TextBlock { Text=message,TextWrapping=TextWrapping.Wrap } };
            var dialog=new ContentDialog { XamlRoot=XamlRoot,RequestedTheme=ActualTheme,Title=title,Content=content,PrimaryButtonText=action,CloseButtonText="Cancel",DefaultButton=ContentDialogButton.Close };
            return await dialog.ShowAsync()==ContentDialogResult.Primary && !lifetime.IsCancellationRequested;
        }
        catch(Exception exception) when(exception is not OutOfMemoryException)
        { if(!lifetime.IsCancellationRequested) model?.ReportReviewUnavailable(); return false; }
        finally { dialogOpen=false; }
    }
    private async void Retry_Click(object sender,RoutedEventArgs args) { if(model is not null) await model.InitializeAsync(lifetime); }
    private async void Consent_Click(object sender,RoutedEventArgs args)
    {
        if(model is null) return; var enabled=model.Options.Enabled;
        var next=enabled ? model.Options with { Enabled=false,WindowsNotifications=false,IncludeDetails=false } : model.Options with { Enabled=true };
        if(await ConfirmAsync(enabled ? "Turn off reminders?" : "Enable local reminders?",enabled ? "Stop scheduling, disable Windows alerts, and logically delete every local reminder? Already submitted Windows copies, backups and exports are not secure-erasure guarantees." : "Store explicitly created reminders encrypted for this Windows user and process their due times while JX is open, including in the tray? This does not enable Windows notifications, automatic startup, monitoring, AI access or command execution. Closed-app delivery is not supported.",enabled ? "Turn off and delete" : "Enable locally")) await model.UpdateOptionsAsync(next,lifetime);
    }
    private async void Windows_Click(object sender,RoutedEventArgs args)
    {
        if(model is null) return; var enabled=model.Options.WindowsNotifications;
        var next=model.Options with { WindowsNotifications=!enabled,IncludeDetails=false };
        if(await ConfirmAsync(enabled ? "Turn off Windows alerts?" : "Enable Windows alerts?",enabled ? "Stop submitting Windows notifications and attempt to remove JX reminder notifications. Local schedules remain enabled. Previously displayed or retained Windows copies cannot be guaranteed erased." : "Register JX with Windows to submit generic reminder notifications? Private title and text stay hidden unless separately approved. Windows may keep notification history and suppress banners. Clicking a notification only opens Reminders; it never executes an action. Elevated administrator processes are unsupported.",enabled ? "Turn off alerts" : "Allow generic alerts")) await model.UpdateOptionsAsync(next,lifetime);
    }
    private async void Details_Click(object sender,RoutedEventArgs args)
    {
        if(model is null) return; var enabled=model.Options.IncludeDetails; var next=model.Options with { IncludeDetails=!enabled };
        if(await ConfirmAsync(enabled ? "Hide Windows notification details?" : "Share reminder details with Windows?",enabled ? "New Windows alerts will use generic text. Removal of previously submitted readable copies is best effort; it cannot guarantee secure erasure." : "Allow reminder titles and short text excerpts in Windows notification history and potentially on the lock screen? Windows copies are outside JX encryption, retention and deletion. Other people viewing your screen may read them.",enabled ? "Hide future details" : "Allow readable details")) await model.UpdateOptionsAsync(next,lifetime);
    }
    private async void Timing_Click(object sender,RoutedEventArgs args)
    {
        if(model is null) return;
        try { var next=model.PrepareTimingOptions(); if(await ConfirmAsync("Apply timing and retention?",$"Quiet hours: {(next.QuietHours ? $"{next.QuietStart:00}:00 to {next.QuietEnd:00}:00, device local time" : "off")}\nRetention: {next.RetentionDays} days for records with no next occurrence.\n\nExpired records can be logically deleted immediately. Future and recurring schedules are kept. Quiet-hour alerts are not replayed.","Apply settings")) await model.UpdateOptionsAsync(next,lifetime); }
        catch(ArgumentException) { await ConfirmAsync("Check settings","Use whole quiet hours 0-23 with different start/end values and retention of 1-365 days.","Return to settings"); }
    }
    private async void Search_Click(object sender,RoutedEventArgs args) { if(model is not null) await model.SearchAsync(lifetime); }
    private void Record_SelectionChanged(object sender,SelectionChangedEventArgs args) { if(args.AddedItems.FirstOrDefault() is ReminderItem item) model?.Select(item); }
    private void New_Click(object sender,RoutedEventArgs args) => model?.NewReminder();
    private async void Save_Click(object sender,RoutedEventArgs args)
    { var preview=model?.PrepareSave(); if(preview is not null && await ConfirmAsync("Save this exact reminder?",preview.Description,"Save reminder")) await model!.SaveAsync(preview,lifetime); }
    private async void Snooze_Click(object sender,RoutedEventArgs args) => await ActAsync(ReminderAction.Snooze);
    private async void Dismiss_Click(object sender,RoutedEventArgs args) => await ActAsync(ReminderAction.Dismiss);
    private async Task ActAsync(ReminderAction action)
    { var item=model?.Selected; if(item is null) return; if(await ConfirmAsync(action==ReminderAction.Snooze ? "Snooze this occurrence?" : "Dismiss this occurrence?",item.Title+"\n\n"+(action==ReminderAction.Snooze ? "Schedule a new due time 10 minutes from now?" : "Clear the current due state? Any next recurring occurrence remains scheduled."),action==ReminderAction.Snooze ? "Snooze 10 minutes" : "Dismiss occurrence")) await model!.ActAsync(item,action,lifetime); }
    private async void Delete_Click(object sender,RoutedEventArgs args)
    { var item=model?.Selected; if(item is not null && await ConfirmAsync("Delete this reminder?",item.Title+"\n\nLogically delete this exact reminder and attempt to remove its Windows notification? This cannot be undone in JX.","Delete reminder")) await model!.DeleteAsync(item,lifetime); }
    private async void Clear_Click(object sender,RoutedEventArgs args)
    { if(model is not null && await ConfirmAsync("Delete all local reminders?","Logically delete all saved reminder records? This does not disable future reminder creation. Use Turn off and delete to revoke scheduling too. Already displayed Windows copies and backups are not secure-erasure guarantees.","Delete all reminders")) await model.ClearAsync(lifetime); }
}
