using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;
using static JXAssistant.Tests.AiTestSupport;
using static JXAssistant.Tests.NativeProviderFixtures;

namespace JXAssistant.Tests.Integration;

public sealed class NativeProviderTests
{
    private static AiConfiguration Settings(AiProtocol protocol, bool streaming = true) => Configuration with
    {
        Protocol = protocol, BaseUrl = "https://fixture.invalid/v1/", Streaming = streaming,
        AnthropicWorkspaceId = protocol == AiProtocol.Anthropic ? "wrkspc_fixture" : ""
    };
    private static TestCredentialVault Vault(AiConfiguration configuration)
    {
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "test-native-provider-key"; return vault;
    }
    private static async Task<List<ChatUpdate>> Parse(AiProtocol protocol, string body, bool streaming = true)
    {
        var configuration = Settings(protocol, streaming);
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(AiTestSupport.Response(body, streaming)));
        using var client = new HttpClient(handler);
        return await CollectAsync(new HttpChatProvider(client, Vault(configuration)), Request(configuration));
    }

    [Theory]
    [InlineData(AiProtocol.Anthropic, true)] [InlineData(AiProtocol.Anthropic, false)]
    [InlineData(AiProtocol.Gemini, true)] [InlineData(AiProtocol.Gemini, false)]
    public async Task NativeProtocolsSerializeAuthenticateAndComplete(AiProtocol protocol, bool streaming)
    {
        var configuration = Settings(protocol, streaming);
        using var handler = new ScriptedHttpHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(configuration.Endpoint, request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var json = JsonDocument.Parse(raw);
            Assert.DoesNotContain("test-native-provider-key", raw);
            Assert.DoesNotContain("test-native-provider-key", request.RequestUri!.AbsoluteUri);
            if (protocol == AiProtocol.Anthropic)
            {
                Assert.Equal("/v1/messages", request.RequestUri.AbsolutePath);
                Assert.Equal("test-native-provider-key", request.Headers.GetValues("x-api-key").Single());
                Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
                Assert.Equal("wrkspc_fixture", request.Headers.GetValues("anthropic-workspace-id").Single());
                Assert.Equal("system fixture", json.RootElement.GetProperty("system").GetString());
                Assert.Equal(3, json.RootElement.GetProperty("messages").GetArrayLength());
                Assert.Equal("assistant", json.RootElement.GetProperty("messages")[1].GetProperty("role").GetString());
                Assert.Equal(1024, json.RootElement.GetProperty("max_tokens").GetInt32());
                Assert.Equal(streaming, json.RootElement.GetProperty("stream").GetBoolean());
                Assert.False(json.RootElement.TryGetProperty("tools", out _));
            }
            else
            {
                Assert.Equal(streaming ? "/v1/models/test-model:streamGenerateContent" : "/v1/models/test-model:generateContent", request.RequestUri.AbsolutePath);
                Assert.Equal(streaming ? "?alt=sse" : "", request.RequestUri.Query);
                Assert.Equal("test-native-provider-key", request.Headers.GetValues("x-goog-api-key").Single());
                Assert.False(request.Headers.Contains("x-api-key"));
                Assert.Equal("system fixture", json.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
                Assert.Equal("model", json.RootElement.GetProperty("contents")[1].GetProperty("role").GetString());
                Assert.Equal(1024, json.RootElement.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("generationConfig").GetProperty("candidateCount").GetInt32());
                Assert.False(json.RootElement.TryGetProperty("tools", out _));
            }
            return AiTestSupport.Response(NativeProviderFixtures.Response(protocol, streaming), streaming);
        });
        using var client = new HttpClient(handler);
        var messages = new ChatMessage[] { new(ChatRole.System, "system fixture"), new(ChatRole.User, "earlier user"), new(ChatRole.Assistant, "earlier reply"), new(ChatRole.User, "current user") };
        var updates = await CollectAsync(new HttpChatProvider(client, Vault(configuration)), new(configuration, messages));
        Assert.Equal("Native provider fixture", string.Concat(updates.OfType<TextDelta>().Select(update => update.Text)));
        Assert.Equal("stop", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }

    [Theory] [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task NativeProvidersRequireScopedCredentialsBeforeAnyRequest(AiProtocol protocol)
    {
        var configuration = Settings(protocol);
        using var handler = new ScriptedHttpHandler((_, _) => throw new InvalidOperationException());
        using var client = new HttpClient(handler);
        var vault = Vault(configuration with { BaseUrl = "https://different.invalid/v1/" });
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, vault), Request(configuration)));
        Assert.Equal(AiFailure.MissingCredential, error.Failure); Assert.Equal(0, handler.RequestCount);
    }

    [Fact] public void WorkspaceScopesAndModelPathsAreExplicit()
    {
        var configuration = Settings(AiProtocol.Anthropic);
        Assert.NotEqual(configuration.CredentialScope, (configuration with { AnthropicWorkspaceId = "wrkspc_other" }).CredentialScope);
        Assert.Throws<ArgumentException>(() => (configuration with { AnthropicWorkspaceId = "injected\r\nheader" }).Validate());
        var gemini = Settings(AiProtocol.Gemini) with { Model = "models/test-model" };
        Assert.Equal("/v1/models/test-model:streamGenerateContent", gemini.Endpoint.AbsolutePath);
        Assert.DoesNotContain("API", gemini.Endpoint.Query);
    }

    [Fact] public async Task AnthropicThinkingAndSignaturesNeverBecomeAnswerText()
    {
        var body = AnthropicStart
            + Frame(new { type = "content_block_start", index = 0, content_block = new { type = "thinking", thinking = "" } })
            + Frame(new { type = "content_block_delta", index = 0, delta = new { type = "thinking_delta", thinking = "private-thought-sentinel" } })
            + Frame(new { type = "content_block_delta", index = 0, delta = new { type = "signature_delta", signature = "private-signature" } })
            + Frame(new { type = "content_block_stop", index = 0 })
            + Frame(new { type = "content_block_start", index = 1, content_block = new { type = "text", text = "Visible answer" } })
            + Frame(new { type = "content_block_stop", index = 1 }) + AnthropicFinish();
        var updates = await Parse(AiProtocol.Anthropic, body);
        Assert.Equal("Visible answer", string.Concat(updates.OfType<TextDelta>().Select(update => update.Text)));
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(updates.OfType<TextDelta>()));
    }

    [Fact] public async Task AnthropicToolFragmentsBecomeOnlyBlockedProposals()
    {
        var body = AnthropicStart
            + Frame(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "fixture-call", name = "app.launch", input = new { } } })
            + Frame(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = "{\"app\":" } })
            + Frame(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = "\"notepad\"}" } })
            + Frame(new { type = "content_block_stop", index = 0 }) + AnthropicFinish("tool_use");
        var updates = await Parse(AiProtocol.Anthropic, body);
        var proposal = Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal;
        Assert.Equal("{\"app\":\"notepad\"}", proposal.Arguments);
        Assert.False(proposal.IsValidFor(new HashSet<string>()));
        Assert.Equal("tool_calls", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }

    [Theory] [InlineData("pause_turn", "paused")] [InlineData("model_context_window_exceeded", "context_limit")]
    [InlineData("refusal", "refusal")] [InlineData("max_tokens", "length")]
    public async Task AnthropicNonSuccessReasonsAreNotOrdinaryCompletion(string reason, string expected)
    {
        var body = AnthropicText().Replace("end_turn", reason, StringComparison.Ordinal);
        var updates = await Parse(AiProtocol.Anthropic, body);
        Assert.Equal(expected, Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }

    [Fact] public async Task AnthropicRequiresMessageStopAndClosedBlocks()
    {
        var missingStop = AnthropicText().Replace(Frame(new { type = "message_stop" }), "", StringComparison.Ordinal);
        Assert.Equal(AiFailure.TruncatedResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Anthropic, missingStop))).Failure);
        var openBlock = AnthropicStart + Frame(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "partial" } }) + AnthropicFinish();
        Assert.Equal(AiFailure.InvalidResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Anthropic, openBlock))).Failure);
        var outOfOrder = Frame(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "unexpected" } });
        Assert.Equal(AiFailure.InvalidResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Anthropic, outOfOrder))).Failure);
    }

    [Fact] public async Task AnthropicStreamErrorsAreNotAutomaticallyRetried()
    {
        var configuration = Settings(AiProtocol.Anthropic) with { MaxRetries = 2 };
        var body = AnthropicStart + Frame(new { type = "error", error = new { type = "overloaded_error", message = "PRIVATE-BODY" } });
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(AiTestSupport.Response(body)));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, Vault(configuration)), Request(configuration)));
        Assert.Equal(AiFailure.ProviderUnavailable, error.Failure); Assert.Equal(1, handler.RequestCount);
        Assert.DoesNotContain("PRIVATE-BODY", error.Message);
    }

    [Fact] public async Task AnthropicExplicit529RejectionUsesBoundedConfiguredRetry()
    {
        var configuration = Settings(AiProtocol.Anthropic) with { MaxRetries = 1 };
        var calls = 0;
        using var handler = new ScriptedHttpHandler((_, _) =>
        {
            if (++calls > 1) return Task.FromResult(AiTestSupport.Response(AnthropicText()));
            var response = AiTestSupport.Response("not logged", status: (HttpStatusCode)529);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero); return Task.FromResult(response);
        });
        using var client = new HttpClient(handler);
        await CollectAsync(new HttpChatProvider(client, Vault(configuration)), Request(configuration)); Assert.Equal(2, calls);
    }

    [Fact] public async Task GeminiThinkingIsOmittedAndFunctionCallsAreOnlyProposals()
    {
        var thoughts = Frame(GeminiCandidate([new { text = "private-thought", thought = true }, new { text = "Visible" }]));
        var updates = await Parse(AiProtocol.Gemini, thoughts);
        Assert.Equal("Visible", Assert.Single(updates.OfType<TextDelta>()).Text);
        var function = Frame(GeminiCandidate([new { functionCall = new { name = "app.launch", args = new { app = "notepad" } } }]));
        updates = await Parse(AiProtocol.Gemini, function);
        Assert.False(Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal.IsValidFor(new HashSet<string>()));
        Assert.Equal("tool_calls", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }

    [Theory] [InlineData("SAFETY")] [InlineData("RECITATION")] [InlineData("PROHIBITED_CONTENT")] [InlineData("SPII")]
    public async Task GeminiSafetyReasonsNeverBecomeSuccessfulAnswers(string reason)
    {
        var updates = await Parse(AiProtocol.Gemini, Frame(GeminiCandidate([], reason)));
        Assert.Equal("content_filter", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }
    [Fact] public async Task GeminiPromptBlockIsHonestWithoutAnAnswer()
    {
        var updates = await Parse(AiProtocol.Gemini, Frame(new { promptFeedback = new { blockReason = "SAFETY" } }));
        Assert.Empty(updates.OfType<TextDelta>());
        Assert.Equal("content_filter", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }
    [Fact] public async Task GeminiRequiresATerminalReasonAndRejectsForeignDoneMarkers()
    {
        var body = Frame(GeminiCandidate([new { text = "partial" }], null));
        Assert.Equal(AiFailure.TruncatedResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Gemini, body))).Failure);
        Assert.Equal(AiFailure.InvalidResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Gemini, "data: [DONE]\n\n"))).Failure);
        Assert.Equal(AiFailure.InvalidResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(AiProtocol.Gemini, Frame(GeminiCandidate([], "NEW_UNKNOWN_REASON"))))).Failure);
    }
    [Theory] [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task NullTextIsRejectedAsAProtocolError(AiProtocol protocol)
    {
        var body = NativeProviderFixtures.Response(protocol, false).Replace("\"text\":\"Native provider fixture\"", "\"text\":null", StringComparison.Ordinal);
        Assert.Equal(AiFailure.InvalidResponse, (await Assert.ThrowsAsync<AiException>(() => Parse(protocol, body, false))).Failure);
    }
}
