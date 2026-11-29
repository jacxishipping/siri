using JXAssistant.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace JXAssistant.App.Views;

public sealed partial class ConversationView : UserControl
{
    private ConversationViewModel? model;
    private VoiceViewModel? voice;
    private CancellationToken lifetime;
    public event Action<Guid>? CommandReviewRequested;
    public event Action? CommandPermissionsRequested;
    public ConversationView() => InitializeComponent();
    private void CommandPermissions_Click(object sender, RoutedEventArgs args) => CommandPermissionsRequested?.Invoke();
    private void ReviewCommand_Click(object sender, RoutedEventArgs args)
    { if (model is { IsIdle: true } && sender is Button { Tag: Guid id } && !lifetime.IsCancellationRequested) CommandReviewRequested?.Invoke(id); }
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
    public void SuspendVoice() => VoicePanel.Suspend();
    private async Task SendAsync()
    {
        if (model is null || voice is null || lifetime.IsCancellationRequested || !model.CanSend) return;
        SuspendVoice();
        await voice.WhenIdle;
        if (lifetime.IsCancellationRequested) return;
        var previous = model.Messages.LastOrDefault();
        var readbackVersion = voice.InterruptionVersion;
        await model.SendAsync(lifetime);
        var answer = model.Messages.LastOrDefault();
        if (answer is { Sender: "JX", State: "Complete" } && !ReferenceEquals(answer, previous))
            await voice.SpeakCompletedReplyAsync(answer, readbackVersion, lifetime);
    }
    private void Stop_Click(object sender, RoutedEventArgs args) { model?.Cancel(); SuspendVoice(); }
    private void Clear_Click(object sender, RoutedEventArgs args) { SuspendVoice(); model?.ClearConversation(); }
}
