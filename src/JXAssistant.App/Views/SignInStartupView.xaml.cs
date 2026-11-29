using JXAssistant.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace JXAssistant.App.Views;

public sealed partial class SignInStartupView : UserControl
{
    private SignInStartupViewModel? model;
    private CancellationToken lifetime;
    private ContentDialog? review;
    private CancellationTokenSource? reviewCancellation;
    public SignInStartupView() => InitializeComponent();
    public void Attach(SignInStartupViewModel value, CancellationToken token)
    { model = value; lifetime = token; DataContext = model; }
    public async void ActivateWorkspace()
    { if (model is not null && !lifetime.IsCancellationRequested) await model.RefreshAsync(lifetime); }
    public void Suspend()
    { model?.Suspend(); reviewCancellation?.Cancel(); review?.Hide(); }
    private async void Refresh_Click(object sender, RoutedEventArgs args)
    { if (model is not null) await model.RefreshAsync(lifetime); }
    private async void Register_Click(object sender, RoutedEventArgs args) => await ReviewAsync(true);
    private async void Remove_Click(object sender, RoutedEventArgs args) => await ReviewAsync(false);
    private static bool SameDisclosure(string actual, string expected)
        => string.Equals(actual.Replace("\r\n", "\n").Replace('\r', '\n'), expected.Replace("\r\n", "\n").Replace('\r', '\n'), StringComparison.Ordinal);
    private async Task ReviewAsync(bool register)
    {
        if (model is null || reviewCancellation is not null || lifetime.IsCancellationRequested) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        reviewCancellation = cancellation;
        SignInStartupPreview? preview = null;
        try
        {
            preview = await model.PrepareAsync(register, cancellation.Token);
            if (preview is null || cancellation.IsCancellationRequested) return;
            var disclosure = preview.Disclosure;
            var details = new TextBox { AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinWidth = 260, MaxHeight = 420, Text = disclosure };
            ScrollViewer.SetVerticalScrollBarVisibility(details, ScrollBarVisibility.Auto);
            if (!SameDisclosure(details.Text, disclosure)) return;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(details, "StartupReviewDetails");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(details, "Exact sign-in registration disclosure, read only");
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = preview.Title, Content = details, PrimaryButtonText = preview.Action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            review = dialog;
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary && !cancellation.IsCancellationRequested && SameDisclosure(details.Text, disclosure))
                await model.ApplyAsync(preview, cancellation.Token);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { if (preview is not null) model.CancelPreview(preview); }
        finally
        {
            if (preview is not null) model.CancelPreview(preview);
            review = null;
            if (ReferenceEquals(reviewCancellation, cancellation)) reviewCancellation = null;
        }
    }
}
