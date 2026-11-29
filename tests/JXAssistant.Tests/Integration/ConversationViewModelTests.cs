using System.Runtime.CompilerServices;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class ConversationViewModelTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    private sealed class TestProvider : IChatProvider
    {
        public List<ChatRequest> Requests { get; } = [];
        public bool Block { get; set; }
        public bool ProposeTool { get; set; }
        public string Finish { get; set; } = "stop";
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            yield return new TextDelta("Test partial answer");
            if (Block) { Waiting.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
            if (ProposeTool) yield return new ToolProposalUpdate(new("call-1", "app.launch", "{}"));
            yield return new ChatCompleted(ProposeTool ? "tool_calls" : Finish);
        }
    }
    private static async Task Configure(ConversationViewModel model)
    {
        await model.InitializeAsync(); model.Model = "test-model"; model.Enabled = true;
        await model.SaveConfigurationAsync(""); Assert.True(model.CanSend);
    }

    [Fact] public async Task InitializationAndSavingNeverCallProviderAndKeysStayOutOfSettings()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider(); var vault = new TestCredentialVault();
        using var model = new ConversationViewModel(store, vault, provider);
        await model.InitializeAsync(); Assert.False(model.CanSend);
        model.Model = "test-model"; model.Enabled = true;
        await model.SaveConfigurationAsync("test-secret-not-real");
        Assert.Empty(provider.Requests);
        Assert.True(model.CanSend);
        Assert.Equal("test-secret-not-real", vault.Values[model.ActiveConfiguration.CredentialScope]);
        Assert.DoesNotContain("test-secret", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "ai-settings.json")));
    }
    [Fact] public async Task ConsentIsNotTransferredToAnEditedEndpoint()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        using var model = new ConversationViewModel(store, new TestCredentialVault(), new TestProvider());
        await Configure(model); model.BaseUrl = "http://127.0.0.1:9901/v1/";
        Assert.False(model.Enabled);
        await model.SaveConfigurationAsync(""); Assert.False(model.CanSend);
    }
    [Fact] public async Task SuccessfulTurnsAreIncludedInSubsequentContext()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider();
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "First prompt"; await model.SendAsync();
        Assert.Equal("Complete", model.Messages[^1].State);
        model.Draft = "Second prompt"; await model.SendAsync();
        Assert.Equal(4, provider.Requests[1].Messages.Count);
        Assert.Equal("First prompt", provider.Requests[1].Messages[1].Content);
        Assert.True(model.WhenIdle.IsCompletedSuccessfully);
        Assert.False(model.IsSending);
    }
    [Fact] public async Task CanceledPartialAnswerIsNotAddedToContext()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { Block = true };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "Canceled prompt";
        var sending = model.SendAsync(); await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsSending); Assert.False(model.CanSend);
        model.Cancel(); await sending;
        Assert.Equal("Incomplete", model.Messages[^1].State);
        Assert.Equal("Canceled prompt", model.Draft);
        provider.Block = false; model.Draft = "New prompt"; await model.SendAsync();
        Assert.Equal(2, provider.Requests[1].Messages.Count);
    }
    [Fact] public async Task ToolProposalsAreBlockedAndNotPersistedAsSuccessfulTurns()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { ProposeTool = true };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "Open something"; await model.SendAsync();
        Assert.Contains("blocked", model.Messages[^1].State);
        Assert.Contains("nothing was executed", model.Status);
        provider.ProposeTool = false; model.Draft = "New question"; await model.SendAsync();
        Assert.Equal(2, provider.Requests[1].Messages.Count);
    }
    [Fact] public async Task LengthLimitedOutputIsNotLabeledComplete()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { Finish = "length" };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "Long answer"; await model.SendAsync();
        Assert.Contains("Incomplete", model.Messages[^1].State);
        provider.Finish = "stop"; model.Draft = "Next"; await model.SendAsync();
        Assert.Equal(2, provider.Requests[1].Messages.Count);
    }
    [Fact] public async Task ChangingModelClearsPriorProviderContext()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider();
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "private session"; await model.SendAsync();
        model.Model = "other-model"; await model.SaveConfigurationAsync("");
        Assert.Empty(model.Messages);
        model.Draft = "new session"; await model.SendAsync();
        Assert.Equal(2, provider.Requests[1].Messages.Count);
        model.ClearConversation(); Assert.Empty(model.Messages);
    }
    [Fact] public async Task LifetimeCancellationCompletesTheShutdownIdleContract()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { Block = true };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        using var lifetime = new CancellationTokenSource();
        await Configure(model); model.Draft = "shutdown while streaming";
        var sending = model.SendAsync(lifetime.Token);
        await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var idle = model.WhenIdle; Assert.False(idle.IsCompleted);
        lifetime.Cancel(); await idle.WaitAsync(TimeSpan.FromSeconds(3)); await sending;
        Assert.False(model.IsSending); Assert.Equal("Incomplete", model.Messages[^1].State);
        Assert.Single(provider.Requests);
    }
    [Fact] public async Task DisposalCancelsStreamingAndCannotSubmitAnotherRequest()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { Block = true };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "dispose while streaming";
        var sending = model.SendAsync();
        await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.Dispose(); await sending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(model.CanSend); await model.SendAsync(); Assert.Single(provider.Requests);
    }
    [Fact] public async Task UnsavedConsentRevocationBlocksDirectSendImmediately()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider();
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Enabled = false; model.Draft = "must not send";
        Assert.False(model.CanSend); await model.SendAsync();
        Assert.Empty(provider.Requests); Assert.Empty(model.Messages);
    }
    [Fact] public async Task UnsavedEndpointConsentCannotSendToEitherEndpoint()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider();
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.BaseUrl = "http://127.0.0.1:9908/v1/"; model.Enabled = true;
        model.Draft = "must wait for save"; Assert.False(model.CanSend);
        await model.SendAsync(); Assert.Empty(provider.Requests); Assert.Contains("unsaved changes", model.Status);
    }
    [Fact] public async Task SimultaneousSendCannotDuplicateARequest()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var provider = new TestProvider { Block = true };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider);
        await Configure(model); model.Draft = "one request";
        var first = model.SendAsync(); await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await model.SendAsync(); Assert.Single(provider.Requests);
        model.Cancel(); await first;
    }
}
