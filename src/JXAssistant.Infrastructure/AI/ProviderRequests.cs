using System.Net.Http.Headers;
using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

internal static class ProviderRequests
{
    public const string AnthropicVersion = "2023-06-01";

    public static byte[] Serialize(ChatRequest request)
    {
        var configuration = request.Configuration;
        Dictionary<string, object?> body;
        if (configuration.Protocol == AiProtocol.Gemini)
        {
            var generation = new Dictionary<string, object?> { ["maxOutputTokens"] = configuration.MaxOutputTokens, ["candidateCount"] = 1 };
            if (configuration.IncludeTemperature) generation["temperature"] = configuration.Temperature;
            body = new()
            {
                ["contents"] = request.Messages.Where(message => message.Role != ChatRole.System)
                    .Select(message => new { role = message.Role == ChatRole.Assistant ? "model" : "user", parts = new[] { new { text = message.Content } } }).ToArray(),
                ["generationConfig"] = generation
            };
            var instructions = request.Messages.Where(message => message.Role == ChatRole.System).Select(message => new { text = message.Content }).ToArray();
            if (instructions.Length > 0) body["systemInstruction"] = new { parts = instructions };
        }
        else if (configuration.Protocol == AiProtocol.Anthropic)
        {
            body = new()
            {
                ["model"] = configuration.Model, ["stream"] = configuration.Streaming, ["max_tokens"] = configuration.MaxOutputTokens,
                ["messages"] = request.Messages.Where(message => message.Role != ChatRole.System)
                    .Select(message => new { role = message.Role.ToString().ToLowerInvariant(), content = message.Content }).ToArray()
            };
            var system = string.Join("\n\n", request.Messages.Where(message => message.Role == ChatRole.System).Select(message => message.Content));
            if (system.Length > 0) body["system"] = system;
            if (configuration.IncludeTemperature) body["temperature"] = configuration.Temperature;
        }
        else
        {
            body = new()
            {
                ["model"] = configuration.Model, ["stream"] = configuration.Streaming, ["n"] = 1,
                ["messages"] = request.Messages.Select(message => new { role = message.Role.ToString().ToLowerInvariant(), content = message.Content }).ToArray(),
                [configuration.Protocol == AiProtocol.OpenAi ? "max_completion_tokens" : "max_tokens"] = configuration.MaxOutputTokens
            };
            if (configuration.IncludeTemperature) body["temperature"] = configuration.Temperature;
            if (configuration.Protocol == AiProtocol.OpenAi) body["store"] = false;
        }
        return JsonSerializer.SerializeToUtf8Bytes(body);
    }

    public static void Authenticate(HttpRequestMessage message, AiConfiguration configuration, string? credential)
    {
        if (configuration.Protocol == AiProtocol.Anthropic)
        {
            message.Headers.Add("anthropic-version", AnthropicVersion);
            message.Headers.Add("x-api-key", credential!);
            if (configuration.AnthropicWorkspaceId.Length > 0) message.Headers.Add("anthropic-workspace-id", configuration.AnthropicWorkspaceId);
        }
        else if (configuration.Protocol == AiProtocol.Gemini) message.Headers.Add("x-goog-api-key", credential!);
        else if (!string.IsNullOrEmpty(credential)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
    }
}
