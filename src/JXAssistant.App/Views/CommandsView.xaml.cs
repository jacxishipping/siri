using JXAssistant.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace JXAssistant.App.Views;

public sealed partial class CommandsView : UserControl
{
    private CommandsViewModel? model;
    private CancellationToken lifetime;
    private nint owner;
    private bool active;
    private bool selectingFolder;
    private long visit;
    private ContentDialog? confirmation;
    public event Action<JXAssistant.Core.Commands.CommandRequest>? RoutineActionRequested;
    public CommandsView() => InitializeComponent();
    public void Attach(CommandsViewModel viewModel, nint window, CancellationToken token)
    {
        if (model is not null) throw new InvalidOperationException("Commands view is already attached.");
        model = viewModel; owner = window; lifetime = token; DataContext = model;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CommandsViewModel.Preview) && model.Preview is null)
                confirmation?.Hide();
        };
    }
    public void ActivateWorkspace() => active = true;
    public void Suspend() { active = false; visit++; Stop(); }
    public void Stop() { confirmation?.Hide(); model?.Stop(); }
    public void HandleFocusLoss()
    {
        if (model?.IsApprovedApplicationLaunchRunning == true) return;
        if (model?.HasTaskPlan == true) { confirmation?.Hide(); model.PauseTaskPlanReview(); return; }
        Stop();
    }
    private void DiscardSuggestion_Click(object sender, RoutedEventArgs args) => model?.DiscardAiDraftAndPlan();
    private async void ReviewNextPlan_Click(object sender, RoutedEventArgs args)
    { if (model is not null && active && !lifetime.IsCancellationRequested) await model.ReviewNextPlanStepAsync(lifetime); }
    private void ResumePlan_Click(object sender, RoutedEventArgs args)
    { if (model is not null && active && !lifetime.IsCancellationRequested) model.ResumeTaskPlanReview(); }
    private void StopPlan_Click(object sender, RoutedEventArgs args) => model?.StopTaskPlan();
    private void DiscardPlan_Click(object sender, RoutedEventArgs args) => model?.DiscardTaskPlan();
    private async void Refresh_Click(object sender, RoutedEventArgs args)
    { if (model is not null && active && !lifetime.IsCancellationRequested) await model.RefreshInventoryAsync(lifetime); }
    private async void Prepare_Click(object sender, RoutedEventArgs args)
    { if (model is not null && active && !lifetime.IsCancellationRequested && model.CanPreview) await model.PrepareAsync(lifetime); }
    private void AddRoutine_Click(object sender, RoutedEventArgs args)
    {
        if (model is null || !active || lifetime.IsCancellationRequested || model.HasImportedSuggestion || model.HasTaskPlan) return;
        try { RoutineActionRequested?.Invoke(model.CaptureRoutineAction()); }
        catch (JXAssistant.Core.Commands.CommandException) { model.Cancel(); }
    }
    private void Clear_Click(object sender, RoutedEventArgs args) => model?.ClearOutput();
    private void ForgetFolder_Click(object sender, RoutedEventArgs args) => model?.SetFileRoot(null);
    private async void ChooseFolder_Click(object sender, RoutedEventArgs args)
    {
        if (model is null || !active || !model.AllowFiles || model.IsBusy || selectingFolder || lifetime.IsCancellationRequested) return;
        Stop();
        var currentVisit = visit;
        selectingFolder = true;
        try
        {
            var picker = new FolderPicker(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(owner))
            { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, CommitButtonText = "Use this folder", Title = "Choose the folder JX may manage" };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null && active && visit == currentVisit && !lifetime.IsCancellationRequested && model.AllowFiles)
                model.SetFileRoot(folder.Path);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { model.ReportFolderSelectionUnavailable(); }
        finally { selectingFolder = false; }
    }
    private async void Review_Click(object sender, RoutedEventArgs args)
    {
        if (model?.Preview is not { } preview || !model.CanApprove || confirmation is not null || !active || lifetime.IsCancellationRequested) return;
        var currentVisit = visit;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = preview.Title,
            Content = new ScrollViewer { MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new TextBlock { Text = (model.HasTaskPlan ? model.TaskPlanApprovalContext : model.HasImportedSuggestion ? "AI-origin draft. Compare this exact native action with your original request in the workspace. Model output is not authorization.\n\n" : "") + preview.Description + "\n\nOnly approve if every target and change is intended. Stop is not rollback.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            PrimaryButtonText = "Approve and run", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        confirmation = dialog;
        try
        {
            var decision = await dialog.ShowAsync();
            confirmation = null;
            if (decision == ContentDialogResult.Primary && active && visit == currentVisit && !lifetime.IsCancellationRequested && model.Preview?.Id == preview.Id)
                await model.ExecuteApprovedAsync(preview.Id, lifetime);
            else if (model.Preview?.Id == preview.Id) model.Cancel();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { model.Cancel(); }
        finally { if (ReferenceEquals(confirmation, dialog)) confirmation = null; }
    }
}
