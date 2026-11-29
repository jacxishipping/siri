using JXAssistant.App.ViewModels;
using JXAssistant.Core.Memory;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace JXAssistant.App.Views;

public sealed partial class PersonalView : UserControl
{
    private PersonalViewModel? model;
    private CancellationToken lifetime;
    private nint owner;
    private readonly DispatcherTimer retention = new() { Interval = TimeSpan.FromMinutes(1) };
    public event Action<string>? ChatReferenceRequested;
    public PersonalView() { InitializeComponent(); retention.Tick += async (_, _) => { if (model?.IsReady == true && !lifetime.IsCancellationRequested) await model.PruneAsync(lifetime); }; }
    public void Attach(PersonalViewModel viewModel, nint ownerWindow, CancellationToken token)
    { model = viewModel; DataContext = model; owner = ownerWindow; lifetime = token; retention.Start(); }
    public void Suspend() => model?.Suspend();
    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        if (lifetime.IsCancellationRequested) return false;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = message,
            PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !lifetime.IsCancellationRequested;
    }
    private async void Retry_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.InitializeAsync(lifetime); }
    private async void History_Click(object sender, RoutedEventArgs args) => await ChangeConsentAsync(PersonalKind.History);
    private async void Memory_Click(object sender, RoutedEventArgs args) => await ChangeConsentAsync(PersonalKind.Memory);
    private async Task ChangeConsentAsync(PersonalKind kind)
    {
        if (model is null || !model.IsIdle) return;
        var enabled = kind == PersonalKind.History ? model.HistoryEnabled : model.MemoryEnabled;
        var label = kind == PersonalKind.History ? "conversation history" : "personal notes";
        var message = enabled ? $"Turn off {label} and logically delete all saved records of this kind? Exports, provider data and backups remain outside this action. This is not secure disk erasure."
            : kind == PersonalKind.History ? "Save future completed text-only chat turns, including your prompts and answers, in a current-user-encrypted local database? Existing session messages, partial responses, refusals and tool proposals are not imported. Retention and capacity limits apply. Nothing is sent to a model by enabling history."
            : "Enable local storage for notes you explicitly save? Notes are protected for this Windows user, subject to retention and capacity limits, and never automatically included in AI prompts. Do not enter passwords or API keys.";
        if (await ConfirmAsync(enabled ? $"Turn off {label}?" : $"Enable {label}?", message, enabled ? "Turn off and delete" : "Enable locally"))
            await model.SetConsentAsync(kind, !enabled, lifetime);
    }
    private async void Retention_Click(object sender, RoutedEventArgs args)
    {
        if (model is not null && await ConfirmAsync("Apply retention?", "Apply the displayed retention period to history and notes? Older records will be logically deleted immediately; edits do not reset their age.", "Apply and remove expired")) await model.SaveRetentionAsync(lifetime);
    }
    private async void Search_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.SearchAsync(lifetime); }
    private async void Record_SelectionChanged(object sender, SelectionChangedEventArgs args)
    { if (model is not null && args.AddedItems.FirstOrDefault() is PersonalMatch match) await model.SelectAsync(match.Id, lifetime); }
    private void New_Click(object sender, RoutedEventArgs args) => model?.NewNote();
    private async void Save_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.SaveNoteAsync(lifetime); }
    private void Use_Click(object sender, RoutedEventArgs args) { var draft = model?.CreateChatReference(); if (draft is not null) ChatReferenceRequested?.Invoke(draft); }
    private async void Delete_Click(object sender, RoutedEventArgs args)
    { if (model is not null && model.CanDelete && await ConfirmAsync("Delete selected record?", model.SelectionLabel + "\n\nDelete this saved record locally? This cannot be undone in JX.", "Delete record")) await model.DeleteSelectedAsync(lifetime); }
    private async void Clear_Click(object sender, RoutedEventArgs args)
    { if (model is not null && await ConfirmAsync("Delete saved records?", "Delete every saved record of the selected type? This does not turn off future saving. Use the privacy controls above to disable saving and delete together.", "Delete all of this type")) await model.ClearKindAsync(lifetime); }
    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        if (model is null || !model.IsIdle || !await ConfirmAsync("Export unencrypted personal data?", "All saved records of the selected type will be written as readable JSON to a file you choose. Anyone with file access can read it. JX retention and deletion do not remove exported copies. Cancel the picker to write nothing.", "Choose export file")) return;
        await model.ExportAsync(async (bytes, token) =>
        {
            var picker = new FileSavePicker(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(owner)) { SuggestedFileName = "jx-personal-export" };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            var file = await picker.PickSaveFileAsync().AsTask(token);
            if (file is null) return false;
            token.ThrowIfCancellationRequested();
            await model.WriteExportFileAsync(file.Path, bytes, token);
            return true;
        }, lifetime);
    }
}
