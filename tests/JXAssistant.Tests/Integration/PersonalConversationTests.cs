using System.Runtime.CompilerServices;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.AI;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class PersonalConversationTests : IDisposable
{
    private readonly PersonalFixture fixture = new();
    public void Dispose() => fixture.Dispose();
    private sealed class Provider : IChatProvider
    {
        public bool Block;
        public bool Tool;
        public string Finish = "stop";
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<ChatRequest> Requests { get; } = [];
        public async IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request); yield return new TextDelta("synthetic answer");
            if (Block) { Waiting.SetResult(); await Continue.Task.WaitAsync(cancellationToken); }
            if (Tool) yield return new ToolProposalUpdate(new("fixture-action", "app.launch", "{}"));
            yield return new ChatCompleted(Tool ? "tool_calls" : Finish);
        }
    }
    private static async Task Configure(ConversationViewModel chat)
    { await chat.InitializeAsync(); chat.Model = "fixture"; chat.Enabled = true; await chat.SaveConfigurationAsync(""); }
    [Fact] public async Task OnlyTurnsStartedAndCompletedWithHistoryConsentAreSaved()
    {
        await fixture.Store.InitializeAsync(); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider();
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat);
        chat.Draft = "without consent"; await chat.SendAsync(); await fixture.Store.SetOptionsAsync(new(true)); Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, ""));
        chat.Draft = "with consent"; await chat.SendAsync(); var saved = Assert.Single(await fixture.Store.SearchAsync(PersonalKind.History, ""));
        Assert.Equal("with consent", saved.Title); Assert.Contains("saved", chat.Status);
        chat.ClearConversation(); Assert.Empty(chat.Messages); Assert.Single(await fixture.Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task EnablingHistoryDuringAnInflightResponseDoesNotBackfillIt()
    {
        await fixture.Store.InitializeAsync(); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider { Block = true };
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "started off";
        var sending = chat.SendAsync(); await provider.Waiting.Task; await fixture.Store.SetOptionsAsync(new(true)); provider.Continue.SetResult(); await sending;
        Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, "")); Assert.Equal("Complete", chat.Messages[^1].State);
    }
    [Fact] public async Task RevocationBeforeResponseCompletesPreventsLatePersistence()
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true)); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider { Block = true };
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "started on";
        var sending = chat.SendAsync(); await provider.Waiting.Task; await fixture.Store.SetOptionsAsync(new()); await fixture.Store.SetOptionsAsync(new(true));
        provider.Continue.SetResult(); await sending; Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, ""));
    }
    [Theory] [InlineData("length")] [InlineData("content_filter")] [InlineData("refusal")] [InlineData("paused")]
    public async Task IncompleteDeclinedAndPausedResponsesAreNotSaved(string finish)
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true)); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider { Finish = finish };
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "prompt"; await chat.SendAsync();
        Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task PersistenceFailureDoesNotRelabelACompletedProviderAnswerAsIncomplete()
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true)); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider();
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); fixture.Protector.Fail = true;
        chat.Draft = "prompt"; await chat.SendAsync(); Assert.Equal("Complete", chat.Messages[^1].State); Assert.Empty(chat.Draft); Assert.Contains("saving did not complete", chat.Status);
        Assert.DoesNotContain("synthetic secret", chat.Status);
    }
    [Fact] public async Task CancelledPartialOutputIsNeverWrittenToHistory()
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true)); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider { Block = true };
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "cancel this synthetic turn";
        var sending = chat.SendAsync(); await provider.Waiting.Task; chat.Cancel(); await sending;
        Assert.Equal("Incomplete", chat.Messages[^1].State); Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task ToolProposalsAreNotSavedAsSuccessfulConversationHistory()
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true)); using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider { Tool = true };
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "propose a synthetic action"; await chat.SendAsync();
        Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.History, ""));
    }
    [Fact] public async Task StoredNotesAreNeverAutomaticallyInjectedIntoProviderRequests()
    {
        await fixture.Store.InitializeAsync(); await fixture.Store.SetOptionsAsync(new(true, true)); await fixture.Store.SaveMemoryAsync(null, 0, "private title", "private-memory-canary");
        using var config = new JsonAiConfigurationStore(fixture.Workspace.Paths); var provider = new Provider();
        using var chat = new ConversationViewModel(config, new TestCredentialVault(), provider, personal: fixture.Store); await Configure(chat); chat.Draft = "hello"; await chat.SendAsync();
        Assert.DoesNotContain(provider.Requests.Single().Messages, message => message.Content.Contains("private-memory-canary", StringComparison.Ordinal));
    }
}
