using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;
using static JXAssistant.Tests.AiTestSupport;

namespace JXAssistant.Tests.Integration;

public sealed class AiTransportTests
{
    [Fact] public async Task StreamingUsesConfiguredEndpointAndOnlyItsCredential()
    {
        var configuration = Configuration with { IncludeTemperature = false };
        var vault = new TestCredentialVault();
        vault.Values[configuration.CredentialScope] = "test-current-key";
        vault.Values[(configuration with { BaseUrl = "http://127.0.0.1:9876/v1/" }).CredentialScope] = "test-other-key";
        using var handler = new ScriptedHttpHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(configuration.Endpoint, request.RequestUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-current-key", request.Headers.Authorization?.Parameter);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("test-model", json.RootElement.GetProperty("model").GetString());
            Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal(1024, json.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("temperature", out _));
            Assert.False(json.RootElement.TryGetProperty("tools", out _));
            Assert.DoesNotContain("test-current-key", json.RootElement.GetRawText());
            return Response(Completed("real protocol fixture"));
        });
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, vault));
        Assert.Equal("real protocol fixture", Assert.Single(updates.OfType<TextDelta>()).Text);
        Assert.Equal("stop", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }

    [Fact] public async Task OpenAiDialectUsesItsOutputTokenParameterAndRequiresKey()
    {
        var configuration = Configuration with { Protocol = AiProtocol.OpenAi, IncludeTemperature = true, Temperature = 0.3 };
        var vault = new TestCredentialVault();
        using var handler = new ScriptedHttpHandler(async (request, cancellationToken) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(1024, json.RootElement.GetProperty("max_completion_tokens").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("max_tokens", out _));
            Assert.False(json.RootElement.GetProperty("store").GetBoolean());
            Assert.Equal(0.3, json.RootElement.GetProperty("temperature").GetDouble());
            return Response(Completed());
        });
        using var client = new HttpClient(handler);
        var provider = new HttpChatProvider(client, vault);
        Assert.Equal(AiFailure.MissingCredential, (await Assert.ThrowsAsync<AiException>(() => CollectAsync(provider, Request(configuration)))).Failure);
        Assert.Equal(0, handler.RequestCount);
        vault.Values[configuration.CredentialScope] = "test-key";
        await CollectAsync(provider, Request(configuration));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact] public async Task DisabledConsentNeverCallsTransport()
    {
        using var handler = new ScriptedHttpHandler((_, _) => throw new InvalidOperationException("No request allowed"));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { Enabled = false })));
        Assert.Equal(AiFailure.ConsentRequired, error.Failure);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact] public async Task SupportsNonstreamingResponses()
    {
        var json = JsonSerializer.Serialize(new { choices = new[] { new { index = 0, message = new { content = "Nonstreamed answer" }, finish_reason = "stop" } } });
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(json, false)));
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { Streaming = false }));
        Assert.Equal("Nonstreamed answer", Assert.Single(updates.OfType<TextDelta>()).Text);
        Assert.Single(updates.OfType<ChatCompleted>());
    }

    [Fact] public async Task SupportsMultilineCrlfEventsAndUtf8AcrossBuffers()
    {
        var answer = string.Concat(Enumerable.Repeat("こんにちは 🌍 ", 500));
        var first = "data: {\"choices\":\r\ndata: [{\"index\":0,\"delta\":{\"content\":" + JsonSerializer.Serialize(answer) + "},\"finish_reason\":null}]}\r\n\r\n";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(": heartbeat\r\n\r\n" + first + Frame(new { }, "stop") + "data: [DONE]\n\n")));
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()));
        Assert.Equal(answer, Assert.Single(updates.OfType<TextDelta>()).Text);
    }

    [Fact] public async Task AggregatesToolFragmentsWithoutExecutingThem()
    {
        var body = Frame(new { tool_calls = new[] { new { index = 0, id = "call-1", type = "function", function = new { name = "app.", arguments = "{\"app\":" } } } })
            + Frame(new { tool_calls = new[] { new { index = 0, function = new { name = "launch", arguments = "\"notepad\"}" } } } })
            + Frame(new { }, "tool_calls") + "data: [DONE]\n\n";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(body)));
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()));
        var proposal = Assert.Single(updates.OfType<ToolProposalUpdate>()).Proposal;
        Assert.Equal("app.launch", proposal.Name);
        Assert.Equal("{\"app\":\"notepad\"}", proposal.Arguments);
        Assert.False(proposal.IsValidFor(new HashSet<string>()));
    }

    [Theory]
    [InlineData("data: {}\n\n", AiFailure.InvalidResponse)]
    [InlineData("data: not-json\n\n", AiFailure.InvalidResponse)]
    [InlineData("data: [DONE]\n\n", AiFailure.TruncatedResponse)]
    [InlineData("data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n", AiFailure.TruncatedResponse)]
    public async Task RejectsMalformedOrUnterminatedStreams(string body, AiFailure expected)
    {
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(body)));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault())));
        Assert.Equal(expected, error.Failure);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact] public async Task OversizedSseLineIsStopped()
    {
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(Completed(new string('x', 70000)))));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault())));
        Assert.Equal(AiFailure.ResponseLimit, error.Failure);
    }
    [Fact] public async Task CumulativeAnswerLimitIsEnforced()
    {
        var body = string.Concat(Enumerable.Repeat(Frame(new { content = new string('x', 4096) }), 33)) + Frame(new { }, "stop") + "data: [DONE]\n\n";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(body)));
        using var client = new HttpClient(handler);
        Assert.Equal(AiFailure.ResponseLimit, (await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault())))).Failure);
    }

    [Theory] [InlineData(HttpStatusCode.Unauthorized, AiFailure.Authentication)] [InlineData(HttpStatusCode.TooManyRequests, AiFailure.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiFailure.ProviderUnavailable)] [InlineData(HttpStatusCode.BadRequest, AiFailure.InvalidRequest)]
    [InlineData(HttpStatusCode.Redirect, AiFailure.RedirectBlocked)]
    public async Task ErrorMessagesNeverEchoServerBodies(HttpStatusCode status, AiFailure expected)
    {
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response("PRIVATE-SERVER-BODY-AND-KEY", status: status)));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault())));
        Assert.Equal(expected, error.Failure);
        Assert.DoesNotContain("PRIVATE-SERVER", error.Message);
    }

    [Fact] public async Task RetriesOnlyExplicitTransientRejectionsWhenConfigured()
    {
        var requests = 0;
        using var handler = new ScriptedHttpHandler((_, _) =>
        {
            if (++requests > 1) return Task.FromResult(Response(Completed()));
            var rejected = Response("temporary failure", status: HttpStatusCode.TooManyRequests);
            rejected.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return Task.FromResult(rejected);
        });
        using var client = new HttpClient(handler);
        await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { MaxRetries = 1 }));
        Assert.Equal(2, requests);
    }
    [Fact] public async Task AmbiguousConnectionFailureIsNotRetried()
    {
        using var handler = new ScriptedHttpHandler((_, _) => throw new HttpRequestException("private connection details"));
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { MaxRetries = 2 })));
        Assert.Equal(AiFailure.Connection, error.Failure);
        Assert.Equal(1, handler.RequestCount);
        Assert.DoesNotContain("private connection", error.Message);
    }
    [Fact] public async Task PartialResponsesAreNotRetried()
    {
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(Frame(new { content = "partial" }))));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { MaxRetries = 2 })));
        Assert.Equal(1, handler.RequestCount);
    }
    [Fact] public async Task UserCancellationIsDistinctFromDeadline()
    {
        using var handler = new ScriptedHttpHandler(async (_, cancellationToken) => { await Task.Delay(Timeout.Infinite, cancellationToken); throw new InvalidOperationException(); });
        using var client = new HttpClient(handler);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), cancellationToken: cancel.Token));
        Assert.Equal(1, handler.RequestCount);
    }
    [Fact] public async Task Utf8BomBeforeTheFirstEventIsAccepted()
    {
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response("\uFEFF" + Completed("BOM answer"))));
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()));
        Assert.Equal("BOM answer", Assert.Single(updates.OfType<TextDelta>()).Text);
    }
    [Fact] public async Task ProviderRefusalIsDistinctFromAnOrdinaryAnswer()
    {
        var body = Frame(new { refusal = "I cannot help with that request." }) + Frame(new { }, "stop") + "data: [DONE]\n\n";
        using var handler = new ScriptedHttpHandler((_, _) => Task.FromResult(Response(body)));
        using var client = new HttpClient(handler);
        var updates = await CollectAsync(new HttpChatProvider(client, new TestCredentialVault()));
        Assert.Equal("refusal", Assert.Single(updates.OfType<ChatCompleted>()).FinishReason);
    }
    [Fact] public async Task LongRetryAfterIsNotIgnoredOrRetriedEarly()
    {
        using var handler = new ScriptedHttpHandler((_, _) =>
        {
            var rejected = Response("ignored error body", status: HttpStatusCode.TooManyRequests);
            rejected.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return Task.FromResult(rejected);
        });
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { MaxRetries = 2 })));
        Assert.Equal(AiFailure.RateLimited, error.Failure); Assert.Equal(1, handler.RequestCount);
    }
    [Fact] public async Task TotalDeadlineStopsAStalledProvider()
    {
        using var handler = new ScriptedHttpHandler(async (_, cancellationToken) => { await Task.Delay(Timeout.Infinite, cancellationToken); throw new InvalidOperationException(); });
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, new TestCredentialVault()), Request(Configuration with { TimeoutSeconds = 5 })));
        Assert.Equal(AiFailure.Timeout, error.Failure);
    }
}
