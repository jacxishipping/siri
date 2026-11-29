using JXAssistant.App.ViewModels;
using JXAssistant.Core.Routines;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JXAssistant.App.Views;

public sealed partial class RoutineView : UserControl
{
    private RoutineViewModel? model;
    private CancellationToken lifetime;
    private bool active;
    private long visit;
    private ContentDialog? confirmation;
    public event Action? ComposeRequested;
    public RoutineView() => InitializeComponent();
    public void Attach(RoutineViewModel viewModel, CancellationToken token)
    {
        model = viewModel; lifetime = token; DataContext = model;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(RoutineViewModel.CanApprove) && !model.CanApprove) confirmation?.Hide(); };
    }
    public void ActivateWorkspace() => active = true;
    public void Suspend() { active = false; visit++; confirmation?.Hide(); if (model is not null) { _ = model.StopAsync(); model.ClearOutput(); } }
    public void Stop() { confirmation?.Hide(); if (model is not null) _ = model.StopAsync(); }
    public void HandleFocusLoss() { if (active && model?.IsApplicationLaunchRunning != true) Stop(); }
    private async Task<bool> ConfirmAsync(string title, string text, string action)
    {
        if (!active || confirmation is not null || lifetime.IsCancellationRequested) return false;
        var currentVisit = visit;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title,
            Content = new ScrollViewer { MaxHeight = 340, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        confirmation = dialog;
        try { var result = await dialog.ShowAsync(); return result == ContentDialogResult.Primary && active && currentVisit == visit && !lifetime.IsCancellationRequested; }
        catch (Exception error) when (error is not OutOfMemoryException) { model?.ReportReviewUnavailable(); return false; }
        finally { if (ReferenceEquals(confirmation, dialog)) confirmation = null; }
    }
    private void Compose_Click(object sender, RoutedEventArgs args) { if (model?.CanEdit == true) ComposeRequested?.Invoke(); }
    private void New_Click(object sender, RoutedEventArgs args) => model?.NewDraft();
    private void Up_Click(object sender, RoutedEventArgs args) => model?.MoveAction(-1);
    private void Down_Click(object sender, RoutedEventArgs args) => model?.MoveAction(1);
    private void Remove_Click(object sender, RoutedEventArgs args) => model?.RemoveAction();
    private void ClearOutput_Click(object sender, RoutedEventArgs args) => model?.ClearOutput();
    private void Definition_SelectionChanged(object sender, SelectionChangedEventArgs args) { if (args.AddedItems.FirstOrDefault() is RoutineDefinition definition) model?.SelectDefinition(definition); }
    private async void Start_Click(object sender, RoutedEventArgs args) { if (model is not null && active) await model.StartAsync(lifetime); }
    private async void Preview_Click(object sender, RoutedEventArgs args) { if (model is not null && active) await model.PrepareAsync(lifetime); }
    private void Stop_Click(object sender, RoutedEventArgs args) => Stop();
    private async void Review_Click(object sender, RoutedEventArgs args)
    {
        var preview = model?.Approval;
        if (preview is null || model?.CanApprove != true) return;
        if (await ConfirmAsync($"Approve action {preview.Step + 1}?", preview.Command.Title + "\n\n" + preview.Command.Description + "\n\nApprove only this exact live action. Later actions have not been prepared or approved. Stop is not rollback.", "Approve this action"))
        { if (ReferenceEquals(model.Approval, preview)) await model.ApproveAsync(preview, lifetime); }
        else await model.StopAsync();
    }
    private async void Save_Click(object sender, RoutedEventArgs args) { if (model is not null && await ConfirmAsync("Save this routine definition?", "Save the exact current ordered draft, including application/device identifiers, relative paths and any clipboard replacement text, encrypted for this Windows user? This does not grant permission or run it.", "Save definition")) await model.SaveAsync(lifetime); }
    private async void Delete_Click(object sender, RoutedEventArgs args) { if (model is not null && await ConfirmAsync("Delete saved definition?", model.Name + "\n\nLogically delete the loaded saved routine? The session draft remains. This is not secure erasure.", "Delete definition")) await model.DeleteAsync(lifetime); }
    private async void Refresh_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.RefreshHistoryAsync(lifetime); }
    private async void ClearHistory_Click(object sender, RoutedEventArgs args) { if (model is not null && await ConfirmAsync("Delete execution history?", "Stop any current run and logically delete saved execution records? This cannot undo native actions or erase backups.", "Delete history")) await model.ClearHistoryAsync(lifetime); }
    private async void DefinitionsConsent_Click(object sender, RoutedEventArgs args)
    {
        if (model is null) return; var enabled = model.Options.SaveDefinitions;
        if (await ConfirmAsync(enabled ? "Turn off saved routines?" : "Enable saved routines?", enabled ? "Stop the current run, disable saving and logically delete all saved definitions? Session drafts remain until New draft or exit. Backups and memory are not securely erased." : "Allow explicitly saved named routines on this device? Definitions may contain private paths, app identifiers and clipboard replacement text. Windows-user protection is not protection against same-user malware or administrators. Session permissions are never saved with a routine.", enabled ? "Turn off and delete" : "Enable saving")) await model.UpdateOptionsAsync(model.Options with { SaveDefinitions = !enabled }, lifetime);
    }
    private async void HistoryConsent_Click(object sender, RoutedEventArgs args)
    {
        if (model is null) return; var enabled = model.Options.SaveHistory;
        if (await ConfirmAsync(enabled ? "Turn off execution history?" : "Enable execution history?", enabled ? "Stop the current run, disable recording and logically delete saved execution records? Earlier Windows changes remain." : "Save future routine names, action kinds, times and outcomes on this device, protected for this Windows user? Clipboard content, file listings, exact previews and raw errors are not saved. Interrupted attempts are marked uncertain, never replayed. This does not backfill an existing run.", enabled ? "Turn off and delete" : "Enable history")) await model.UpdateOptionsAsync(model.Options with { SaveHistory = !enabled }, lifetime);
    }
    private async void Retention_Click(object sender, RoutedEventArgs args)
    {
        if (model is null) return;
        if (!int.TryParse(model.RetentionText, out var days) || days is < 1 or > 365) { await ConfirmAsync("Check history retention", "Enter a whole number from 1 to 365 days.", "Return to settings"); return; }
        if (await ConfirmAsync("Apply history retention?", $"Stop the current run and keep finished execution records for {days} days? Older records can be logically deleted immediately. Saved routine definitions are not expired.", "Apply retention")) await model.UpdateOptionsAsync(model.Options with { RetentionDays = days }, lifetime);
    }
}
