using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

internal sealed class GeminiResponseDecoder : StructuredChatDecoder
{
    public override IEnumerable<ChatUpdate> Apply(JsonElement root, bool streaming)
    {
        if (Terminated || root.TryGetProperty("error", out _)) throw new AiException(AiFailure.InvalidResponse);
        if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out var block)
            && block.GetString() is { } blockReason && blockReason != "BLOCK_REASON_UNSPECIFIED")
        {
            FinishReason = "content_filter"; Terminated = true; yield break;
        }
        if (!root.TryGetProperty("candidates", out var candidates))
        {
            if (streaming && root.TryGetProperty("usageMetadata", out _)) yield break;
            throw new AiException(AiFailure.InvalidResponse);
        }
        if (candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() > 1) throw new AiException(AiFailure.InvalidResponse);
        if (candidates.GetArrayLength() == 0)
        {
            if (streaming && root.TryGetProperty("usageMetadata", out _)) yield break;
            throw new AiException(AiFailure.InvalidResponse);
        }
        var candidate = candidates[0];
        if (candidate.TryGetProperty("index", out var index) && index.GetInt32() != 0) throw new AiException(AiFailure.InvalidResponse);
        if (candidate.TryGetProperty("content", out var content))
        {
            if (content.TryGetProperty("role", out var role) && role.GetString() != "model") throw new AiException(AiFailure.InvalidResponse);
            var parts = content.GetProperty("parts");
            if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() > 64) throw new AiException(AiFailure.ResponseLimit);
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("thought", out var thought) && thought.GetBoolean()) continue;
                if (part.TryGetProperty("text", out var text))
                {
                    var value = text.GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    if (value.Length > 0) yield return AddText(value);
                }
                else if (part.TryGetProperty("functionCall", out var call))
                {
                    if (call.TryGetProperty("partialArgs", out _)) throw new AiException(AiFailure.InvalidResponse);
                    var identifier = call.TryGetProperty("id", out var id) ? id.GetString() : null;
                    var name = call.GetProperty("name").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    var arguments = call.TryGetProperty("args", out var args) ? args.GetRawText() : "{}";
                    AddProposal(new(string.IsNullOrEmpty(identifier) ? "gemini-call-" + (ToolCount + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : identifier, name, arguments));
                }
                else if (!part.TryGetProperty("thoughtSignature", out _)) throw new AiException(AiFailure.InvalidResponse);
            }
        }
        if (candidate.TryGetProperty("finishReason", out var finish))
        {
            FinishReason = finish.GetString() switch
            {
                "STOP" => ToolCount > 0 ? "tool_calls" : "stop",
                "MAX_TOKENS" => "length",
                "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "IMAGE_SAFETY" or "LANGUAGE"
                    or "NO_IMAGE" or "IMAGE_PROHIBITED_CONTENT" or "IMAGE_RECITATION" or "IMAGE_OTHER" => "content_filter",
                "FINISH_REASON_UNSPECIFIED" or null or "" => null,
                _ => throw new AiException(AiFailure.InvalidResponse)
            };
            Terminated = FinishReason is not null;
        }
        if (!streaming && !Terminated) throw new AiException(AiFailure.InvalidResponse);
    }
}
