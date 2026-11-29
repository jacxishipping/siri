using System.Runtime.CompilerServices;
using System.Text.Json;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class TaskPlanConversationTests
{
    private sealed class Provider : IChatProvider
    {
        public readonly List<ChatRequest> Requests = [];
        public bool Ordinary;
        public bool Block;
        public string Finish = "tool_calls";
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Ordinary) yield return new TextDelta("Ordinary follow-up");
            else yield return new ToolProposalUpdate(TaskPlanTests.Proposal(("jx_write_clipboard", "{\"text\":\"owned-one\"}"), ("jx_write_clipboard", "{\"text\":\"owned-two\"}")));
            if (Block) { Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
            yield return new ChatCompleted(Ordinary ? "stop" : Finish);
        }
    }
    private static async Task Configure(ConversationViewModel model)
    {
        await model.InitializeAsync(); model.Model = "owned-plan-fixture"; model.Enabled = true; await model.SaveConfigurationAsync("");
    }
    [Fact] public async Task PlanModeIsExplicitSessionOnlyAndCannotBeTakenOrCarriedForwardTwice()
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permissions = TaskPlanTests.Permissions(); var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permissions);
        await Configure(model); Assert.False(model.DraftOrderedTaskPlan); model.OfferCommandSuggestions = true; model.DraftOrderedTaskPlan = true;
        model.Draft = "Write owned-one, then owned-two"; await model.SendAsync(); Assert.True(model.HasTaskPlanSuggestion); Assert.Empty(model.Suggestions);
        var request = Assert.Single(provider.Requests); Assert.True(request.ProposeTaskPlan); Assert.Equal(CommandCapability.Clipboard, request.ProposalCapabilities);
        var source = model.TakeTaskPlanSuggestion(); Assert.NotNull(source); Assert.Null(model.TakeTaskPlanSuggestion()); Assert.Equal("Write owned-one, then owned-two", source.UserRequest);
        Assert.Contains("Ordered plan proposal only", model.Messages[^1].State); Assert.DoesNotContain("DraftOrderedTaskPlan", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "ai-settings.json")));
        provider.Ordinary = true; model.Draft = "Next unrelated question"; await model.SendAsync(); Assert.True(source.Revoked.IsCancellationRequested);
        Assert.DoesNotContain(provider.Requests[1].Messages, message => message.Content.Contains("owned-one", StringComparison.Ordinal)); Assert.Equal(2, provider.Requests[1].Messages.Count);
    }
    [Theory] [InlineData("stop")] [InlineData("permission")] [InlineData("mode")] [InlineData("offer")]
    [InlineData("configuration")] [InlineData("clear")] [InlineData("dispose")]
    public async Task EverySourceRevocationReachesAnImportedPlan(string reason)
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permissions = TaskPlanTests.Permissions(); var provider = new Provider(); using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permissions);
        await Configure(model); model.OfferCommandSuggestions = true; model.DraftOrderedTaskPlan = true; model.Draft = "Write owned-one, then owned-two"; await model.SendAsync();
        var source = model.TakeTaskPlanSuggestion()!; Assert.False(source.Revoked.IsCancellationRequested);
        switch (reason)
        {
            case "stop": model.Cancel(); break;
            case "permission": permissions.SetAllowed(CommandCapability.Clipboard, false); break;
            case "mode": model.DraftOrderedTaskPlan = false; break;
            case "offer": model.OfferCommandSuggestions = false; break;
            case "configuration": model.Model = "different"; break;
            case "clear": model.ClearConversation(); break;
            case "dispose": model.Dispose(); break;
        }
        Assert.True(source.Revoked.IsCancellationRequested); Assert.False(model.HasTaskPlanSuggestion); Assert.Single(provider.Requests);
    }
    [Theory] [InlineData("length")] [InlineData("stop")] [InlineData("refusal")] [InlineData("paused")]
    public async Task InconsistentOrIncompletePlanTurnsCannotPublish(string finish)
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permissions = TaskPlanTests.Permissions(); var provider = new Provider { Finish = finish }; using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permissions);
        await Configure(model); model.OfferCommandSuggestions = true; model.DraftOrderedTaskPlan = true; model.Draft = "Plan two actions"; await model.SendAsync();
        Assert.False(model.HasTaskPlanSuggestion); Assert.Empty(model.Suggestions); Assert.NotEqual("Complete", model.Messages[^1].State);
    }
    [Fact] public async Task CancellationBeforePlanCompletionPublishesNothing()
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        var permissions = TaskPlanTests.Permissions(); var provider = new Provider { Block = true }; using var model = new ConversationViewModel(store, new TestCredentialVault(), provider, permissions);
        await Configure(model); model.OfferCommandSuggestions = true; model.DraftOrderedTaskPlan = true; model.Draft = "Plan two actions";
        var send = model.SendAsync(); await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); model.Cancel(); await send;
        Assert.False(model.HasTaskPlanSuggestion); Assert.Empty(model.Suggestions);
    }
    [Theory] [InlineData(AiProtocol.OpenAiCompatible)] [InlineData(AiProtocol.OpenAi)]
    [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task AllFourAdaptersAdvertiseOnePlanOnlyAndDecodeTheWholeOrderedProposal(AiProtocol protocol)
    {
        var configuration = AiTestSupport.Configuration with { Protocol = protocol, BaseUrl = "https://fixture.invalid/v1/", Streaming = false, MaxContextCharacters = 24000 };
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "owned-fixture-key";
        var proposal = TaskPlanTests.Proposal(("jx_read_clipboard", "{}"), ("jx_write_clipboard", "{\"text\":\"owned-value\"}"));
        using var handler = new ScriptedHttpHandler(async (request, token) =>
        {
            var raw = await request.Content!.ReadAsStringAsync(token); using var document = JsonDocument.Parse(raw);
            var tools = document.RootElement.GetProperty("tools"); if (protocol == AiProtocol.Gemini) tools = tools[0].GetProperty("functionDeclarations");
            Assert.Equal(1, tools.GetArrayLength()); var tool = protocol is AiProtocol.OpenAi or AiProtocol.OpenAiCompatible ? tools[0].GetProperty("function") : tools[0];
            Assert.Equal(TaskPlans.ToolName, tool.GetProperty("name").GetString()); Assert.DoesNotContain("owned-fixture-key", raw);
            var schema = tool.GetProperty(protocol switch { AiProtocol.Gemini => "parametersJsonSchema", AiProtocol.Anthropic => "input_schema", _ => "parameters" });
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            var allowed = schema.GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties").GetProperty("tool").GetProperty("enum");
            Assert.Equal(2, allowed.GetArrayLength());
            var arguments = JsonSerializer.Deserialize<JsonElement>(proposal.Arguments);
            object body = protocol switch
            {
                AiProtocol.Anthropic => new { type = "message", role = "assistant", content = new[] { new { type = "tool_use", id = "call", name = TaskPlans.ToolName, input = arguments } }, stop_reason = "tool_use" },
                AiProtocol.Gemini => new { candidates = new[] { new { index = 0, content = new { role = "model", parts = new[] { new { functionCall = new { name = TaskPlans.ToolName, args = arguments } } } }, finishReason = "STOP" } } },
                _ => new { choices = new[] { new { index = 0, message = new { role = "assistant", tool_calls = new[] { new { id = "call", type = "function", @function = new { name = TaskPlans.ToolName, arguments = proposal.Arguments } } } }, finish_reason = "tool_calls" } } }
            };
            return AiTestSupport.Response(JsonSerializer.Serialize(body), false);
        });
        using var client = new HttpClient(handler);
        var updates = await AiTestSupport.CollectAsync(new HttpChatProvider(client, vault), AiTestSupport.Request(configuration) with { ProposalCapabilities = CommandCapability.Clipboard, ProposeTaskPlan = true });
        var parsed = TaskPlans.Parse([Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal], CommandCapability.Clipboard);
        Assert.Equal(2, parsed.Steps.Length); Assert.Equal(new DirectCommandDraft(new ReadClipboardCommand()), parsed.Steps[0]); Assert.Equal(1, handler.RequestCount);
    }
}
