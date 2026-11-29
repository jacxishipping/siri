using JXAssistant.App.ViewModels;
using JXAssistant.Core.Memory;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace JXAssistant.App.Views;

public sealed partial class ConversationView : UserControl
{
    private ConversationViewModel? model;
    private VoiceViewModel? voice;
    private CancellationToken lifetime;
    private bool personalReviewOpen;
    public event Action? PersonalContextSettingsRequested;
    public event Action<Guid>? CommandReviewRequested;
    public event Action? CommandPermissionsRequested;
    public event Action? TaskPlanReviewRequested;
    public ConversationView() => InitializeComponent();
    private void CommandPermissions_Click(object sender, RoutedEventArgs args) => CommandPermissionsRequested?.Invoke();
    private void ReviewCommand_Click(object sender, RoutedEventArgs args)
    { if (model is { IsIdle: true } && sender is Button { Tag: Guid id } && !lifetime.IsCancellationRequested) CommandReviewRequested?.Invoke(id); }
    private void ReviewPlan_Click(object sender, RoutedEventArgs args)
    { if (model is { IsIdle: true, HasTaskPlanSuggestion: true } && !lifetime.IsCancellationRequested) TaskPlanReviewRequested?.Invoke(); }
    public void StopConversation() { model?.Cancel(); SuspendVoice(); }
    public void Attach(ConversationViewModel viewModel, VoiceViewModel voiceModel, CancellationToken cancellationToken)
    {
        if (model is not null) throw new InvalidOperationException("Conversation view is already attached.");
        model = viewModel; voice = voiceModel; lifetime = cancellationToken; DataContext = model;
        VoicePanel.Attach(voiceModel, viewModel, lifetime);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ConversationViewModel.BaseUrl) or nameof(ConversationViewModel.ProtocolIndex) or nameof(ConversationViewModel.AnthropicWorkspaceId))
                ApiKey.Password = "";
        };
        model.Messages.CollectionChanged += (_, _) =>
        {
            if (model.Messages.Count > 0) DispatcherQueue.TryEnqueue(() =>
            { if (model.Messages.Count > 0) Transcript.ScrollIntoView(model.Messages[^1]); });
        };
    }
    private async void Save_Click(object sender, RoutedEventArgs args)
    {
        if (model is null || lifetime.IsCancellationRequested) return;
        var value = ApiKey.Password;
        ApiKey.Password = "";
        await model.SaveConfigurationAsync(value, lifetime);
    }
    private async void DeleteKey_Click(object sender, RoutedEventArgs args)
    {
        if (model is null || lifetime.IsCancellationRequested) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Remove the saved API key?",
            Content = "Only the credential for the saved endpoint/protocol will be removed. The provider account and its data are not changed.",
            PrimaryButtonText = "Remove key", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await model.DeleteCredentialAsync(lifetime);
    }
    private async void Send_Click(object sender, RoutedEventArgs args) => await SendAsync();
    private async void SendAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; await SendAsync(); }
    public void SuspendVoice() { VoicePanel.Suspend(); model?.DiscardPersonalContextReview(); }
    private async Task SendAsync(PersonalContextReview? reviewedContext = null)
    {
        if (model is null || voice is null || lifetime.IsCancellationRequested || !model.CanSend) return;
        if (reviewedContext is null) SuspendVoice(); else VoicePanel.Suspend();
        await voice.WhenIdle;
        if (lifetime.IsCancellationRequested) return;
        var previous = model.Messages.LastOrDefault();
        var readbackVersion = voice.InterruptionVersion;
        if (reviewedContext is null) await model.SendAsync(lifetime); else await model.SendWithPersonalContextAsync(reviewedContext, lifetime);
        var answer = model.Messages.LastOrDefault();
        if (reviewedContext is null && answer is { Sender: "JX", State: "Complete" } && !ReferenceEquals(answer, previous))
            await voice.SpeakCompletedReplyAsync(answer, readbackVersion, lifetime);
    }
    private void PersonalSettings_Click(object sender, RoutedEventArgs args) => PersonalContextSettingsRequested?.Invoke();
    private async void SearchPersonal_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.SearchPersonalContextAsync(lifetime); }
    private async void AddPersonal_Click(object sender, RoutedEventArgs args) { if (model is not null && sender is Button { Tag: PersonalMatch match }) await model.AddPersonalContextAsync(match, lifetime); }
    private void RemovePersonal_Click(object sender, RoutedEventArgs args) { if (sender is Button { Tag: Guid id }) model?.RemovePersonalContext(id); }
    private void ClearPersonal_Click(object sender, RoutedEventArgs args) => model?.ClearPersonalContext();
    private async void ReviewPersonal_Click(object sender, RoutedEventArgs args)
    {
        if (personalReviewOpen || model is null || lifetime.IsCancellationRequested) return;
        personalReviewOpen = true;
        try
        {
            SuspendVoice();
            var review = await model.PreparePersonalContextReviewAsync(lifetime);
            if (review is null || lifetime.IsCancellationRequested) return;
            var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, MinHeight = 180, MaxHeight = 420 };
            text.Text = review.Disclosure;
            if (CanonicalDisclosure(text.Text) != CanonicalDisclosure(review.Disclosure))
                throw new InvalidOperationException("The native disclosure did not preserve the complete approved text.");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(text, "ChatPersonalPreviewText");
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "Share these saved records once?", Content = text,
                PrimaryButtonText = "Approve and send once", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = false
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "ChatPersonalReviewDialog");
            text.Loaded += (_, _) =>
            {
                if (CanonicalDisclosure(text.Text) != CanonicalDisclosure(review.Disclosure))
                { model?.CancelPersonalContextPreview(true); dialog.Hide(); return; }
                dialog.IsPrimaryButtonEnabled = true;
            };
            using var registration = lifetime.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
            var result = await dialog.ShowAsync().AsTask(lifetime);
            if (result == ContentDialogResult.Primary && !lifetime.IsCancellationRequested) await SendAsync(review);
            else model.CancelPersonalContextPreview();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { model.CancelPersonalContextPreview(true); }
        finally { personalReviewOpen = false; }
    }
    private static string CanonicalDisclosure(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    private void Stop_Click(object sender, RoutedEventArgs args) { model?.Cancel(); SuspendVoice(); }
    private void Clear_Click(object sender, RoutedEventArgs args) { SuspendVoice(); model?.ClearConversation(); }
}
