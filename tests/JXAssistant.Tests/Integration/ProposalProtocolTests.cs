using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class ProposalProtocolTests
{
    [Theory]
    [InlineData(AiProtocol.OpenAiCompatible)] [InlineData(AiProtocol.OpenAi)]
    [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task AllProtocolsAdvertiseOnlyTheGrantedFiniteSchemasAndDecodeAProposal(AiProtocol protocol)
    {
        var configuration = AiTestSupport.Configuration with { Protocol = protocol, BaseUrl = "https://fixture.invalid/v1/", Streaming = false };
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "fixture-key";
        using var handler = new ScriptedHttpHandler(async (request, token) =>
        {
            var raw = await request.Content!.ReadAsStringAsync(token); using var document = JsonDocument.Parse(raw);
            var tools = document.RootElement.GetProperty("tools");
            if (protocol == AiProtocol.Gemini) tools = tools[0].GetProperty("functionDeclarations");
            Assert.Equal(4, tools.GetArrayLength());
            foreach (var item in tools.EnumerateArray())
            {
                var definition = protocol is AiProtocol.OpenAi or AiProtocol.OpenAiCompatible ? item.GetProperty("function") : item;
                Assert.StartsWith("jx_", definition.GetProperty("name").GetString());
                Assert.DoesNotContain("clipboard", definition.GetProperty("name").GetString()!);
                var schema = definition.GetProperty(protocol switch { AiProtocol.Gemini => "parametersJsonSchema", AiProtocol.Anthropic => "input_schema", _ => "parameters" });
                Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
                if (protocol == AiProtocol.OpenAi) Assert.True(definition.GetProperty("strict").GetBoolean());
                if (protocol == AiProtocol.OpenAiCompatible) Assert.False(definition.TryGetProperty("strict", out _));
            }
            Assert.DoesNotContain("fixture-key", raw);
            if (protocol == AiProtocol.OpenAi) Assert.False(document.RootElement.GetProperty("parallel_tool_calls").GetBoolean());
            var body = protocol switch
            {
                AiProtocol.Anthropic => "{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"tool_use\",\"id\":\"call\",\"name\":\"jx_create_folder\",\"input\":{\"path\":\"fixture\"}}],\"stop_reason\":\"tool_use\"}",
                AiProtocol.Gemini => "{\"candidates\":[{\"index\":0,\"content\":{\"role\":\"model\",\"parts\":[{\"functionCall\":{\"name\":\"jx_create_folder\",\"args\":{\"path\":\"fixture\"}}}]},\"finishReason\":\"STOP\"}]}",
                _ => "{\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"call\",\"type\":\"function\",\"function\":{\"name\":\"jx_create_folder\",\"arguments\":\"{\\\"path\\\":\\\"fixture\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}"
            };
            return AiTestSupport.Response(body, false);
        });
        using var client = new HttpClient(handler);
        var updates = await AiTestSupport.CollectAsync(new HttpChatProvider(client, vault), AiTestSupport.Request(configuration) with { ProposalCapabilities = CommandCapability.ScopedFiles });
        var proposal = Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal;
        var draft = Assert.IsType<DirectCommandDraft>(Assert.Single(CommandSuggestions.ParseBatch([proposal], CommandCapability.ScopedFiles)));
        Assert.Equal(new CreateFolderCommand("fixture"), draft.Request);
        Assert.Equal("tool_calls", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason); Assert.Equal(1, handler.RequestCount);
    }

    [Theory]
    [InlineData(AiProtocol.OpenAiCompatible)] [InlineData(AiProtocol.OpenAi)]
    [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task FullLengthEscapedUnicodeClipboardDraftsStreamWithinExplicitBounds(AiProtocol protocol)
    {
        var text = new string('\u4e00', 16384);
        var arguments = JsonSerializer.Serialize(new { text });
        var body = protocol switch
        {
            AiProtocol.Anthropic => NativeProviderFixtures.AnthropicStart
                + NativeProviderFixtures.Frame(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "call", name = "jx_write_clipboard", input = new { } } })
                + NativeProviderFixtures.Frame(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = arguments } })
                + NativeProviderFixtures.Frame(new { type = "content_block_stop", index = 0 }) + NativeProviderFixtures.AnthropicFinish("tool_use"),
            AiProtocol.Gemini => NativeProviderFixtures.Frame(NativeProviderFixtures.GeminiCandidate([new { functionCall = new { name = "jx_write_clipboard", args = new { text } } }])),
            _ => AiTestSupport.Frame(new { tool_calls = new[] { new { index = 0, id = "call", type = "function", function = new { name = "jx_write_clipboard", arguments } } } })
                + AiTestSupport.Frame(new { }, "tool_calls") + "data: [DONE]\n\n"
        };
        Assert.True(body.Length > 65536);
        var configuration = AiTestSupport.Configuration with { Protocol = protocol, BaseUrl = "https://fixture.invalid/v1/" };
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "fixture-key";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(AiTestSupport.Response(body)));
        using var client = new HttpClient(handler);
        var updates = await AiTestSupport.CollectAsync(new HttpChatProvider(client, vault), AiTestSupport.Request(configuration) with { ProposalCapabilities = CommandCapability.Clipboard });
        var proposal = Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal;
        var draft = Assert.IsType<DirectCommandDraft>(Assert.Single(CommandSuggestions.ParseBatch([proposal], CommandCapability.Clipboard)));
        Assert.Equal(text, Assert.IsType<WriteClipboardCommand>(draft.Request).Text);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task LargerClipboardFramesStillEnforceLineAndEventBounds(bool multiline)
    {
        var body = multiline ? "data: " + new string('x', 140000) + "\ndata: " + new string('x', 140000) + "\n\n"
            : "data: " + new string('x', 262145) + "\n\n";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(AiTestSupport.Response(body)));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => AiTestSupport.CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), AiTestSupport.Request() with { ProposalCapabilities = CommandCapability.Clipboard }));
        Assert.Equal(AiFailure.ResponseLimit, error.Failure); Assert.Equal(1, handler.RequestCount);
    }

    [Fact] public async Task OverBudgetSchemasOrInvalidCapabilitiesNeverReachTheNetwork()
    {
        using var handler = new ScriptedHttpHandler((_, _) => throw new InvalidOperationException("No network allowed"));
        using var client = new HttpClient(handler); var provider = new HttpChatProvider(client, new TestCredentialVault());
        await Assert.ThrowsAsync<ArgumentException>(() => AiTestSupport.CollectAsync(provider, AiTestSupport.Request(AiTestSupport.Configuration with { MaxContextCharacters = 2000 }) with { ProposalCapabilities = CommandSuggestions.AllCapabilities }));
        await Assert.ThrowsAsync<AiException>(() => AiTestSupport.CollectAsync(provider, AiTestSupport.Request() with { ProposalCapabilities = (CommandCapability)16 }));
        Assert.Equal(0, handler.RequestCount);
    }
}
