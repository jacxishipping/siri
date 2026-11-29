using JXAssistant.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JXAssistant.App.Views;

public sealed partial class UiAutomationView : UserControl
{
    private UiAutomationViewModel? model;
    private CancellationToken lifetime;
    private bool active;
    private long visit;
    private ContentDialog? confirmation;
    private readonly DispatcherQueueTimer expiry;
    public UiAutomationView()
    {
        InitializeComponent(); expiry = DispatcherQueue.CreateTimer(); expiry.Interval = TimeSpan.FromSeconds(1); expiry.Tick += (_, _) => model?.Expire();
    }
    public void Attach(UiAutomationViewModel viewModel, CancellationToken token)
    {
        if (model is not null) throw new InvalidOperationException("Desktop view is already attached."); model = viewModel; lifetime = token; DataContext = model;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(UiAutomationViewModel.Preview) && model.Preview is null) confirmation?.Hide(); };
    }
    public void ActivateWorkspace() { active = true; expiry.Start(); }
    public void Suspend() { if (!active) return; active = false; visit++; expiry.Stop(); Stop(); }
    public void Stop() { visit++; confirmation?.Hide(); model?.Stop(); }
    public void HandleFocusLoss() { if (!active) return; if (model?.PlanActive == true) model.Pause(); else Stop(); }
    public void Pause() => model?.Pause();
    public void Resume() => model?.Resume();
    private async void Find_Click(object sender, RoutedEventArgs args) { if (active && model is not null && !lifetime.IsCancellationRequested) await model.FindWindowsAsync(lifetime); }
    private async void Inspect_Click(object sender, RoutedEventArgs args) { if (active && model is not null && !lifetime.IsCancellationRequested) await model.InspectAsync(lifetime); }
    private void Add_Click(object sender, RoutedEventArgs args) { if (active) model?.AddStep(); }
    private void Remove_Click(object sender, RoutedEventArgs args) { if (active) model?.RemoveStep(); }
    private async void Prepare_Click(object sender, RoutedEventArgs args) { if (active && model is not null && !lifetime.IsCancellationRequested) await model.PrepareAsync(lifetime); }
    private async void Approve_Click(object sender, RoutedEventArgs args)
    {
        var preview = model?.Preview; if (!active || model is null || !model.CanApprove || preview is null || confirmation is not null || lifetime.IsCancellationRequested) return;
        var currentVisit = visit;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = $"Review {preview.StepCount} exact desktop steps",
            Content = new ScrollViewer { MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new TextBlock { Text = preview.Description + "\n\nApprove only if each target, replacement and effect is intended. App names/text are untrusted, not permission. Stop is not rollback.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            PrimaryButtonText = "Approve exact plan", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        confirmation = dialog;
        try
        {
            var decision = await dialog.ShowAsync(); confirmation = null;
            if (decision == ContentDialogResult.Primary && active && currentVisit == visit && model.Preview?.Id == preview.Id && !lifetime.IsCancellationRequested) await model.ExecuteApprovedAsync(preview.Id, lifetime);
            else if (model.Preview?.Id == preview.Id) model.DiscardPreview();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { model.Stop(); }
        finally { if (ReferenceEquals(confirmation, dialog)) confirmation = null; }
    }
}
