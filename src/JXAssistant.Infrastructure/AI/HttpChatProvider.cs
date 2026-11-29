using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

public sealed class HttpChatProvider(HttpClient client, ICredentialVault vault) : IChatProvider
{
    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        MaxResponseHeadersLength = 32, MaxConnectionsPerServer = 4
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        request.Configuration.Validate(true);
        ValidateMessages(request);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(request.Configuration.TimeoutSeconds));
        await using var iterator = StreamCoreAsync(request, deadline.Token).GetAsyncEnumerator(deadline.Token);
        var receivedContent = false;
        while (true)
        {
            ChatUpdate update;
            try
            {
                if (!await iterator.MoveNextAsync()) break;
                update = iterator.Current;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new AiException(AiFailure.Timeout); }
            catch (HttpRequestException) { throw new AiException(receivedContent ? AiFailure.TruncatedResponse : AiFailure.Connection); }
            catch (IOException) { throw new AiException(receivedContent ? AiFailure.TruncatedResponse : AiFailure.Connection); }
            catch (Exception exception) when (exception is JsonException or DecoderFallbackException or InvalidOperationException or FormatException or KeyNotFoundException)
            { throw new AiException(AiFailure.InvalidResponse); }
            if (update is TextDelta or ToolProposalUpdate) receivedContent = true;
            yield return update;
        }
    }

    private static void ValidateMessages(ChatRequest request)
    {
        if (request.Messages is null || request.Messages.Count is < 1 or > 128) throw new ArgumentException("The conversation contains too many messages.");
        if (request.ProposeTaskPlan && request.ProposalCapabilities == JXAssistant.Core.Commands.CommandCapability.None) throw new AiException(AiFailure.ToolBlocked);
        long total = request.ProposeTaskPlan ? TaskPlans.CharacterCost(request.ProposalCapabilities) : CommandSuggestions.CharacterCost(request.ProposalCapabilities);
        foreach (var message in request.Messages)
        {
            if (!Enum.IsDefined(message.Role) || message.Content is null) throw new ArgumentException("A conversation message is invalid.");
            total += message.Content.Length;
        }
        if (total > request.Configuration.MaxContextCharacters) throw new ArgumentException("The conversation exceeds the configured character budget.");
        if (request.Messages[^1].Role != ChatRole.User) throw new ArgumentException("A conversation request must end with a user message.");
    }

    private async IAsyncEnumerable<ChatUpdate> StreamCoreAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var configuration = request.Configuration;
        var credential = await vault.GetAsync(configuration.CredentialScope, cancellationToken);
        if (configuration.Protocol != AiProtocol.OpenAiCompatible && string.IsNullOrEmpty(credential)) throw new AiException(AiFailure.MissingCredential);
        var payload = ProviderRequests.Serialize(request);
        using var response = await SendAsync(configuration, payload, credential, cancellationToken);
        if ((int)response.StatusCode is >= 300 and < 400) throw new AiException(AiFailure.RedirectBlocked);
        if (!response.IsSuccessStatusCode) throw new AiException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiFailure.Authentication,
            HttpStatusCode.TooManyRequests => AiFailure.RateLimited,
            >= HttpStatusCode.InternalServerError => AiFailure.ProviderUnavailable,
            _ => AiFailure.InvalidRequest
        });
        if (response.Content.Headers.ContentLength > 2097152) throw new AiException(AiFailure.ResponseLimit);
        await using var stream = new BoundedResponseStream(await response.Content.ReadAsStreamAsync(cancellationToken));
        IChatResponseDecoder state = configuration.Protocol switch
        {
            AiProtocol.Anthropic => new AnthropicResponseDecoder(),
            AiProtocol.Gemini => new GeminiResponseDecoder(),
            _ => new CompletionState()
        };
        if (configuration.Streaming)
        {
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                throw new AiException(AiFailure.InvalidResponse);

            await foreach (var data in ServerSentEvents.ReadAsync(stream, cancellationToken, request.ProposalCapabilities.HasFlag(JXAssistant.Core.Commands.CommandCapability.Clipboard) ? 262144 : 65536))
            {
                if (data == "[DONE]") { state.MarkDone(); break; }
                if (string.IsNullOrWhiteSpace(data)) continue;
                using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 });
                foreach (var update in state.Apply(json.RootElement, true)) yield return update;
                if (state.Terminated) break;
            }
            if (!state.Terminated || state.FinishReason is null) throw new AiException(AiFailure.TruncatedResponse);
        }
        else
        {
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new AiException(AiFailure.InvalidResponse);
            using var json = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 32 }, cancellationToken);
            foreach (var update in state.Apply(json.RootElement, false)) yield return update;
            if (state.FinishReason is null) throw new AiException(AiFailure.InvalidResponse);
        }
        foreach (var proposal in state.GetProposals()) yield return new ToolProposalUpdate(proposal);
        if (state.CharacterCount == 0 && state.ToolCount == 0 && state.FinishReason is not ("content_filter" or "refusal" or "paused" or "context_limit")) throw new AiException(AiFailure.InvalidResponse);
        yield return new ChatCompleted(state.IsRefusal ? "refusal" : state.FinishReason!);
    }

    private async Task<HttpResponseMessage> SendAsync(AiConfiguration configuration, byte[] payload, string? credential, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, configuration.Endpoint);
            message.Content = new ByteArrayContent(payload);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            message.Headers.Accept.Add(new(configuration.Streaming ? "text/event-stream" : "application/json"));
            ProviderRequests.Authenticate(message, configuration, credential);
            var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var transient = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout || (int)response.StatusCode == 529;
            var delay = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(1 << attempt);
            if (!transient || attempt >= configuration.MaxRetries || delay > TimeSpan.FromSeconds(10)) return response;
            response.Dispose();
            await Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, cancellationToken);
        }
    }

    private sealed class CompletionState : IChatResponseDecoder
    {
        private readonly SortedDictionary<int, ToolFragments> tools = [];
        public string? FinishReason { get; private set; }
        public int CharacterCount { get; private set; }
        public int ToolCount => tools.Count;
        public bool IsRefusal { get; private set; }
        public bool Terminated { get; private set; }
        public void MarkDone() => Terminated = true;

        public IEnumerable<ChatUpdate> Apply(JsonElement root, bool streaming)
        {
            if (root.TryGetProperty("error", out _)) throw new AiException(AiFailure.InvalidResponse);
            var choices = root.GetProperty("choices");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > 8) throw new AiException(AiFailure.InvalidResponse);
            if (choices.GetArrayLength() == 0) yield break;
            var choice = choices[0];
            if (choice.TryGetProperty("index", out var index) && index.GetInt32() != 0) throw new AiException(AiFailure.InvalidResponse);
            var part = choice.GetProperty(streaming ? "delta" : "message");
            if (part.TryGetProperty("content", out var content) && content.ValueKind != JsonValueKind.Null)
            {
                var text = content.GetString()!;
                if (text.Length > 0) yield return AddText(text);
            }
            if (part.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(refusal.GetString()))
            { IsRefusal = true; yield return AddText(refusal.GetString()!); }
            if (part.TryGetProperty("function_call", out _)) throw new AiException(AiFailure.InvalidResponse);
            if (part.TryGetProperty("tool_calls", out var calls) && calls.ValueKind != JsonValueKind.Null)
            {
                if (FinishReason is not null || calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() > 8) throw new AiException(AiFailure.InvalidResponse);
                var sequentialIndex = 0;
                foreach (var call in calls.EnumerateArray())
                {
                    var toolIndex = call.TryGetProperty("index", out var position) ? position.GetInt32() : sequentialIndex;
                    if (toolIndex is < 0 or > 7) throw new AiException(AiFailure.ResponseLimit);
                    if (!tools.TryGetValue(toolIndex, out var fragments)) tools[toolIndex] = fragments = new();
                    fragments.Add(call);
                    sequentialIndex++;
                }
            }
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind != JsonValueKind.Null)
            {
                var reason = finish.GetString();
                if (reason is not ("stop" or "length" or "tool_calls" or "content_filter") || (FinishReason is not null && FinishReason != reason))
                    throw new AiException(AiFailure.InvalidResponse);
                FinishReason = reason;
            }
        }

        private TextDelta AddText(string text)
        {
            if (FinishReason is not null) throw new AiException(AiFailure.InvalidResponse);
            CharacterCount += text.Length;
            if (CharacterCount > 131072) throw new AiException(AiFailure.ResponseLimit);
            return new(text);
        }

        public IEnumerable<ToolCallProposal> GetProposals()
        {
            if ((tools.Count > 0) != (FinishReason == "tool_calls")) throw new AiException(AiFailure.InvalidResponse);
            var identifiers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fragments in tools.Values)
            {
                var proposal = new ToolCallProposal(fragments.Id.ToString(), fragments.Name.ToString(), fragments.Arguments.ToString());
                if (!identifiers.Add(proposal.Id) || !proposal.IsValidFor(new HashSet<string>(StringComparer.Ordinal) { proposal.Name }))
                    throw new AiException(AiFailure.InvalidResponse);
                yield return proposal;
            }
        }
    }

    private sealed class ToolFragments
    {
        public StringBuilder Id { get; } = new();
        public StringBuilder Name { get; } = new();
        public StringBuilder Arguments { get; } = new();
        public void Add(JsonElement call)
        {
            if (call.TryGetProperty("type", out var type) && type.GetString() != "function") throw new AiException(AiFailure.InvalidResponse);
            if (call.TryGetProperty("id", out var id)) Id.Append(id.GetString());
            if (call.TryGetProperty("function", out var function))
            {
                if (function.TryGetProperty("name", out var name)) Name.Append(name.GetString());
                if (function.TryGetProperty("arguments", out var arguments)) Arguments.Append(arguments.GetString());
            }
            if (Id.Length > 128 || Name.Length > 64 || Arguments.Length > CommandSuggestions.MaximumArgumentCharacters) throw new AiException(AiFailure.ResponseLimit);
        }
    }
}
