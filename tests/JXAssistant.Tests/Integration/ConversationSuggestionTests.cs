using System.Runtime.CompilerServices;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class ConversationSuggestionTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    private sealed class Provider : IChatProvider
    {
        public List<ChatRequest> Requests { get; } = [];
        public ToolCallProposal[] Proposals = [new("call", "jx_read_clipboard", "{}")];
        public string Finish = "tool_calls";
        public bool Block;
        public TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            foreach (var proposal in Proposals) yield return new ToolProposalUpdate(proposal);
            if (Block) { Waiting.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
            if (Proposals.Length == 0) yield return new TextDelta("Ordinary reply");
            yield return new ChatCompleted(Finish);
        }
    }
    private static async Task Configure(ConversationViewModel model)
    {
        await model.InitializeAsync(); model.Model = "fixture-model"; model.Enabled = true;
        await model.SaveConfigurationAsync(""); Assert.True(model.CanSend);
    }

    [Fact] public async Task ProposalsAreDefaultOffEvenWithNativePermission()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); Assert.False(model.OfferCommandSuggestions);
        model.Draft = "Read clipboard"; await model.SendAsync();
        Assert.Equal(CommandCapability.None, provider.Requests.Single().ProposalCapabilities);
        Assert.Empty(model.Suggestions); Assert.Contains("blocked", model.Messages[^1].State);
    }

    [Fact] public async Task OnlyGrantedCapabilitiesAreOfferedAndNoLocalPathsAreShared()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true); permission.SetAllowed(CommandCapability.ScopedFiles, true);
        var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true;
        model.Draft = "Read clipboard"; await model.SendAsync();
        Assert.Equal(CommandCapability.Clipboard, provider.Requests[0].ProposalCapabilities);
        var old = Assert.Single(model.Suggestions); Assert.Equal("Proposal only; nothing executed", model.Messages[^1].State);
        permission.SetFileRoot(workspace.Paths.Root);
        Assert.True(old.Revoked.IsCancellationRequested); Assert.Empty(model.Suggestions);
        model.Draft = "Read clipboard again"; await model.SendAsync();
        Assert.Equal(CommandCapability.Clipboard | CommandCapability.ScopedFiles, provider.Requests[1].ProposalCapabilities);
        Assert.DoesNotContain(provider.Requests[1].Messages, message => message.Content.Contains(workspace.Paths.Root, StringComparison.Ordinal));
        Assert.Equal(2, provider.Requests[1].Messages.Count);
        Assert.DoesNotContain("OfferCommandSuggestions", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "ai-settings.json")));
    }

    [Fact] public async Task DraftCanBeTakenOnceAndNewSendRevokesAnImportedLease()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true; model.Draft = "Read clipboard"; await model.SendAsync();
        var offered = Assert.Single(model.Suggestions); var taken = model.TakeCommandSuggestion(offered.Id);
        Assert.Same(offered, taken); Assert.Null(model.TakeCommandSuggestion(offered.Id)); Assert.True(model.CanStop);
        provider.Proposals = []; provider.Finish = "stop"; model.Draft = "Next message"; await model.SendAsync();
        Assert.True(offered.Revoked.IsCancellationRequested); Assert.Empty(model.Suggestions);
        Assert.Equal(2, provider.Requests[1].Messages.Count);
        Assert.DoesNotContain(provider.Requests[1].Messages, message => message.Content.Contains("Read clipboard", StringComparison.Ordinal));
    }

    [Theory] [InlineData("length")] [InlineData("refusal")] [InlineData("stop")] [InlineData("paused")]
    public async Task IncompleteOrInconsistentToolTurnsNeverPublish(string finish)
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider { Finish = finish }; using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true; model.Draft = "Read clipboard"; await model.SendAsync();
        Assert.Empty(model.Suggestions); Assert.NotEqual("Complete", model.Messages[^1].State);
    }

    [Fact] public async Task MixedValidAndUnpermittedToolsAreRejectedAsOneBatch()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider { Proposals = [new("one", "jx_read_clipboard", "{}"), new("two", "shell.run", "{}")] };
        using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true; model.Draft = "Read clipboard"; await model.SendAsync();
        Assert.Empty(model.Suggestions); Assert.Equal("Incomplete", model.Messages[^1].State);
    }

    [Theory] [InlineData("stop")] [InlineData("permission")] [InlineData("model")] [InlineData("consent")] [InlineData("optout")]
    public async Task RevocationDuringStreamingSuppressesPendingDrafts(string reason)
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider { Block = true }; using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true; model.Draft = "Read clipboard";
        var sending = model.SendAsync(); await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(model.Suggestions);
        switch (reason)
        {
            case "stop": model.Cancel(); break;
            case "permission": permission.SetAllowed(CommandCapability.Clipboard, false); break;
            case "model": model.Model = "changed"; break;
            case "consent": model.Enabled = false; break;
            default: model.OfferCommandSuggestions = false; break;
        }
        await sending.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Empty(model.Suggestions); Assert.Equal("Incomplete", model.Messages[^1].State);
    }

    [Theory] [InlineData("stop")] [InlineData("clear")] [InlineData("model")] [InlineData("optout")] [InlineData("dispose")] [InlineData("save")] [InlineData("key")]
    public async Task RevocationAfterTakingDraftInvalidatesItsLease(string reason)
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permission = new CommandPermissions(); permission.SetAllowed(CommandCapability.Clipboard, true);
        var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permission);
        await Configure(model); model.OfferCommandSuggestions = true; model.Draft = "Read clipboard"; await model.SendAsync();
        var suggestion = model.TakeCommandSuggestion(model.Suggestions.Single().Id)!;
        switch (reason)
        {
            case "stop": model.Cancel(); break;
            case "clear": model.ClearConversation(); break;
            case "save": await model.SaveConfigurationAsync(""); break;
            case "key": await model.DeleteCredentialAsync(); break;
            case "model": model.Model = "changed"; break;
            case "optout": model.OfferCommandSuggestions = false; break;
            default: model.Dispose(); break;
        }
        Assert.True(suggestion.Revoked.IsCancellationRequested);
    }
}
