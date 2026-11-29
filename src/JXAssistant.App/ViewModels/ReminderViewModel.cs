using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Reminders;

namespace JXAssistant.App.ViewModels;

public sealed record PreparedReminder(Guid? Id,long Revision,ReminderDraft Draft,long EditorVersion,long PreparedTimestamp)
{
    public string Description => $"{Draft.Title}\n\n{Draft.Text}\n\nFirst due: {Draft.Schedule.FirstDate:yyyy-MM-dd} {Draft.Schedule.LocalTime:HH:mm:ss}\nZone: {Draft.Schedule.ZoneId}\nUTC: {Draft.DueUtc:u}\nRepeat: {Draft.Schedule.Repeat}\nRepeated local clock time: {(Draft.Schedule.LaterAmbiguous ? "second occurrence" : "first occurrence")}\n\nSaving replaces this reminder's schedule and clears its due state. Text is inert: it never runs commands. Scheduling requires JX to remain open, including in the tray; missed occurrences are handled on next launch.";
}
public sealed class ReminderViewModel(IReminderRepository repository,ReminderService service,TimeProvider clock) : INotifyPropertyChanged,IDisposable
{
    private bool busy;
    private bool disposed;
    private long epoch;
    private long editorVersion;
    private ReminderItem? selected;
    private PreparedReminder? preview;
    private string title="",text="",dueLocal="",query="",zoneId=clock.LocalTimeZone.Id;
    private int repeatIndex;
    private bool laterAmbiguous;
    private string status="Local reminders are off by default. No monitoring, provider request or command execution is performed.";
    private string privacyWarning="";
    private double retentionDays=30,quietStart=22,quietEnd=8;
    private bool quietHours;
    private TaskCompletionSource idle=Completed();
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ReminderItem> Matches { get; }=[];
    public ReminderOptions Options => repository.Options;
    public bool IsReady => repository.IsReady;
    public bool NeedsInitialization => !IsReady;
    public bool IsIdle => !busy && !disposed;
    public bool CanEdit => IsIdle && IsReady && Options.Enabled;
    public bool CanSave => CanEdit && !string.IsNullOrWhiteSpace(Title) && !string.IsNullOrWhiteSpace(Text) && !string.IsNullOrWhiteSpace(DueLocal);
    public bool CanDelete => IsIdle && selected is not null;
    public bool CanAct => CanEdit && selected?.Attention==true;
    public ReminderItem? Selected => selected;
    public int DueCount => service.AttentionCount;
    public bool HasDue => DueCount>0;
    public string DueSummary => $"{DueCount} reminder(s) need attention. Open Reminders and refresh to review them.";
    public string DueBadge => DueCount>0 ? DueCount.ToString(CultureInfo.InvariantCulture) : "";
    public string Health => service.Health;
    public string NotificationStatus => service.NotificationState.Message;
    public string ConsentState => Options.Enabled ? "On: only reminders you explicitly save are scheduled locally." : "Off: no reminders are scheduled or retained locally.";
    public string ConsentAction => Options.Enabled ? "Turn off and delete reminders" : "Enable local reminders";
    public string WindowsAction => Options.WindowsNotifications ? "Turn off Windows alerts" : "Enable Windows alerts";
    public string DetailsAction => Options.IncludeDetails ? "Hide details in Windows alerts" : "Allow details in Windows alerts";
    public bool CanConfigureWindows => IsReady && Options.Enabled;
    public bool CanConfigureDetails => IsReady && Options.WindowsNotifications;
    public string Title { get=>title; set { if (Set(ref title,value)) Edited(); } }
    public string Text { get=>text; set { if (Set(ref text,value)) Edited(); } }
    public string DueLocal { get=>dueLocal; set { if (Set(ref dueLocal,value)) Edited(); } }
    public int RepeatIndex { get=>repeatIndex; set { if (Set(ref repeatIndex,value)) Edited(); } }
    public bool LaterAmbiguous { get=>laterAmbiguous; set { if (Set(ref laterAmbiguous,value)) Edited(); } }
    public string ZoneLabel => "Schedule time zone: " + zoneId;
    public string Query { get=>query; set=>Set(ref query,value); }
    public string Status { get=>status; private set=>Set(ref status,value); }
    public string PrivacyWarning { get=>privacyWarning; private set { if (Set(ref privacyWarning,value)) Raise(nameof(HasPrivacyWarning)); } }
    public bool HasPrivacyWarning => PrivacyWarning.Length>0;
    public string SelectionLabel => selected is null ? "New reminder" : $"{selected.State} | {selected.Title} | Last alert outcome: {selected.Delivery}";
    public double RetentionDays { get=>retentionDays; set=>Set(ref retentionDays,value); }
    public double QuietStart { get=>quietStart; set=>Set(ref quietStart,value); }
    public double QuietEnd { get=>quietEnd; set=>Set(ref quietEnd,value); }
    public bool QuietHours { get=>quietHours; set=>Set(ref quietHours,value); }
    public Task WhenIdle => idle.Task;
    public Task InitializeAsync(CancellationToken token=default) => RunAsync(async version=>
    {
        await service.InitializeAsync(token); if (version!=epoch) return;
        LoadSettings(); NewReminder(); RefreshStatus(); Status="Reminder storage ready. Nothing is automatically sent to AI or executed. Scheduling runs only while JX is open.";
    });
    public void ReportReviewUnavailable() { if(!disposed) { preview=null; Status="The native review dialog was unavailable. Nothing was approved or saved; reopen the workspace and review again."; } }
    public void RefreshStatus()
    {
        foreach(var name in new[]{nameof(Options),nameof(IsReady),nameof(NeedsInitialization),nameof(DueCount),nameof(HasDue),nameof(DueSummary),nameof(DueBadge),nameof(Health),nameof(NotificationStatus),nameof(ConsentState),nameof(ConsentAction),nameof(WindowsAction),nameof(DetailsAction),nameof(CanConfigureWindows),nameof(CanConfigureDetails),nameof(CanEdit),nameof(CanSave),nameof(CanDelete),nameof(CanAct)}) Raise(name);
    }
    public Task UpdateOptionsAsync(ReminderOptions options,CancellationToken token=default) => RunAsync(async version=>
    {
        var previous=Options;
        var revoking=previous.Enabled&&!options.Enabled || previous.WindowsNotifications&&!options.WindowsNotifications || previous.IncludeDetails&&!options.IncludeDetails;
        ClearDisplayed();
        try { await service.SetOptionsAsync(options,token); PrivacyWarning=""; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if(revoking) PrivacyWarning="The settings change did not complete. Requested disabling blocks this session, but on-disk settings/data or already submitted Windows copies may remain. Resolve storage/native notification access and retry before restart. No deletion or delivery is claimed.";
            throw;
        }
        if(version==epoch) { LoadSettings(); Status=service.Health; }
    });
    public ReminderOptions PrepareTimingOptions()
    {
        var options=Options with { QuietHours=QuietHours,QuietStart=Whole(QuietStart,0,23),QuietEnd=Whole(QuietEnd,0,23),RetentionDays=Whole(RetentionDays,1,365) };
        options.Validate(); return options;
    }
    private static int Whole(double value,int minimum,int maximum)
    { if(!double.IsFinite(value)||value!=Math.Truncate(value)||value<minimum||value>maximum) throw new ArgumentException("Choose whole quiet hours from 0 to 23 and retention from 1 to 365 days."); return (int)value; }
    private void LoadSettings() { RetentionDays=Options.RetentionDays; QuietStart=Options.QuietStart; QuietEnd=Options.QuietEnd; QuietHours=Options.QuietHours; }
    public Task SearchAsync(CancellationToken token=default) => RunAsync(async version=>
    {
        var results=await repository.SearchAsync(Query,token); if(version!=epoch) return;
        ClearDisplayed(); foreach(var item in results) Matches.Add(item);
        Status=$"{results.Count} local reminder(s). Refresh again after due-state changes; your editor is never automatically overwritten.";
    });
    public void Select(ReminderItem item)
    {
        if(!IsIdle || !Matches.Contains(item)) return;
        selected=item; zoneId=item.Schedule.ZoneId; Title=item.Title; Text=item.Text; RepeatIndex=(int)item.Schedule.Repeat; LaterAmbiguous=item.Schedule.LaterAmbiguous;
        var due=item.NextDueUtc ?? clock.GetUtcNow().AddHours(1);
        DueLocal=TimeZoneInfo.ConvertTime(due,TimeZoneInfo.FindSystemTimeZoneById(zoneId)).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
        Edited(); Raise(nameof(SelectionLabel)); Raise(nameof(ZoneLabel));
    }
    public void NewReminder()
    {
        if(disposed) return;
        selected=null; preview=null; Title=""; Text=""; RepeatIndex=0; LaterAmbiguous=false; zoneId=clock.LocalTimeZone.Id;
        DueLocal=clock.GetLocalNow().AddHours(1).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture); Edited(); Raise(nameof(SelectionLabel)); Raise(nameof(ZoneLabel));
    }
    public PreparedReminder? PrepareSave()
    {
        if(!CanSave) { Status="Enable local reminders and complete the title, text and future due time."; return null; }
        try
        {
            if(!DateTime.TryParseExact(DueLocal,new[]{"yyyy-MM-dd HH:mm","yyyy-MM-dd HH:mm:ss"},CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)) throw new ArgumentException("Use local date/time yyyy-MM-dd HH:mm, optionally :ss.");
            var draft=new ReminderDraft(Title,Text,new(zoneId,DateOnly.FromDateTime(local),TimeOnly.FromDateTime(local),(ReminderRepeat)RepeatIndex,LaterAmbiguous)); draft.Validate(clock.GetUtcNow());
            return preview=new(selected?.Id,selected?.Revision??0,draft,editorVersion,clock.GetTimestamp());
        }
        catch(Exception exception) when(exception is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { Status=exception.Message; preview=null; return null; }
    }
    public Task SaveAsync(PreparedReminder request,CancellationToken token=default) => RunAsync(async version=>
    {
        if(!ReferenceEquals(preview,request)||request.EditorVersion!=editorVersion||clock.GetElapsedTime(request.PreparedTimestamp,clock.GetTimestamp())>TimeSpan.FromMinutes(2)) throw new ReminderException("The preview changed, expired or was already used. Review the schedule again.");
        preview=null; await service.SaveAsync(request.Id,request.Revision,request.Draft,token);
        if(version==epoch) { ClearDisplayed(); Status="Reminder saved locally. Refresh to view it. No command was executed; no successful future Windows delivery is promised."; }
    });
    public Task ActAsync(ReminderItem item,ReminderAction action,CancellationToken token=default) => RunAsync(async version=>
    {
        CheckSelection(item); await service.ActAsync(item.Id,item.Revision,action,10,token);
        if(version==epoch) { ClearDisplayed(); Status=action==ReminderAction.Snooze ? "Snoozed for 10 minutes. Refresh to view the updated schedule." : "Due occurrence dismissed. A recurring reminder keeps its next scheduled occurrence."; }
    });
    public Task DeleteAsync(ReminderItem item,CancellationToken token=default) => RunAsync(async version=>
    {
        CheckSelection(item); await service.DeleteAsync(item.Id,item.Revision,token); if(version==epoch) { ClearDisplayed(); Status="Reminder logically deleted locally. Windows removal was attempted; backups and already displayed copies are not secure-erasure guarantees."; }
    });
    public Task ClearAsync(CancellationToken token=default) => RunAsync(async version=>
    { await service.ClearAsync(token); if(version==epoch) { ClearDisplayed(); Status="All local reminder records logically deleted. Future reminder creation remains enabled unless you turn it off."; } });
    private void CheckSelection(ReminderItem item) { if(selected?.Id!=item.Id||selected.Revision!=item.Revision) throw new ReminderException("Selection changed. Refresh and review the exact reminder again."); }
    public void Suspend() { epoch++; ClearDisplayed(); Query=""; Status="Displayed reminder details cleared. Scheduling follows your saved opt-ins while JX remains open."; }
    private void ClearDisplayed() { Matches.Clear(); NewReminder(); }
    private void Edited() { editorVersion++; preview=null; Raise(nameof(CanSave)); Raise(nameof(CanDelete)); Raise(nameof(CanAct)); }
    private async Task RunAsync(Func<long,Task> operation)
    {
        if(!IsIdle) return; busy=true; idle=new(TaskCreationOptions.RunContinuationsAsynchronously); Raise(nameof(IsIdle)); RefreshStatus(); var version=epoch;
        try { await operation(version); }
        catch(OperationCanceledException) { if(version==epoch) Status="Operation canceled. Already committed schedule changes are not rolled back; refresh before retrying."; }
        catch(Exception exception) when(exception is not OutOfMemoryException) { if(version==epoch) Status=exception is ReminderException or ArgumentException ? exception.Message : "Reminder operation failed. No successful change or notification delivery is claimed."; }
        finally { busy=false; RefreshStatus(); Raise(nameof(IsIdle)); idle.TrySetResult(); }
    }
    private bool Set<T>(ref T field,T value,[CallerMemberName]string? name=null) { if(EqualityComparer<T>.Default.Equals(field,value)) return false; field=value; Raise(name); return true; }
    private void Raise(string? name) => PropertyChanged?.Invoke(this,new(name));
    private static TaskCompletionSource Completed() { var source=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); source.SetResult(); return source; }
    public void Dispose() { if(disposed) return; Suspend(); disposed=true; }
}
