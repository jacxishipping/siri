using System.Text;
using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

internal sealed class AnthropicResponseDecoder : StructuredChatDecoder
{
    private readonly Dictionary<int, Block> blocks = [];
    private bool started;

    public override IEnumerable<ChatUpdate> Apply(JsonElement root, bool streaming)
    {
        if (Terminated) throw new AiException(AiFailure.InvalidResponse);
        var type = root.GetProperty("type").GetString();
        if (type == "error")
        {
            var error = root.GetProperty("error").GetProperty("type").GetString();
            throw new AiException(error switch
            {
                "overloaded_error" => AiFailure.ProviderUnavailable,
                "rate_limit_error" => AiFailure.RateLimited,
                _ => AiFailure.InvalidResponse
            });
        }
        if (!streaming)
        {
            if (type != "message" || root.GetProperty("role").GetString() != "assistant") throw new AiException(AiFailure.InvalidResponse);
            var content = root.GetProperty("content");
            if (content.ValueKind != JsonValueKind.Array || content.GetArrayLength() > 64) throw new AiException(AiFailure.ResponseLimit);
            foreach (var part in content.EnumerateArray())
            {
                switch (part.GetProperty("type").GetString())
                {
                    case "text":
                        var text = part.GetProperty("text").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                        if (text.Length > 0) yield return AddText(text);
                        break;
                    case "tool_use": AddProposal(ReadTool(part, null)); break;
                    case "thinking": case "redacted_thinking": break;
                    default: throw new AiException(AiFailure.InvalidResponse);
                }
            }
            FinishReason = MapReason(root.GetProperty("stop_reason").GetString());
            Terminated = FinishReason is not null;
            yield break;
        }
        if (type == "ping") yield break;
        if (type == "message_start")
        {
            if (started) throw new AiException(AiFailure.InvalidResponse);
            var message = root.GetProperty("message");
            if (message.GetProperty("role").GetString() != "assistant" || message.GetProperty("content").GetArrayLength() != 0)
                throw new AiException(AiFailure.InvalidResponse);
            started = true;
            yield break;
        }
        if (!started) throw new AiException(AiFailure.InvalidResponse);
        switch (type)
        {
            case "content_block_start":
            {
                if (FinishReason is not null) throw new AiException(AiFailure.InvalidResponse);
                var index = root.GetProperty("index").GetInt32();
                if (index is < 0 or > 63 || blocks.Count >= 64) throw new AiException(AiFailure.ResponseLimit);
                if (blocks.ContainsKey(index)) throw new AiException(AiFailure.InvalidResponse);
                var part = root.GetProperty("content_block");
                var block = new Block(part.GetProperty("type").GetString() ?? throw new AiException(AiFailure.InvalidResponse));
                if (block.Type is not ("text" or "tool_use" or "thinking" or "redacted_thinking")) throw new AiException(AiFailure.InvalidResponse);
                blocks.Add(index, block);
                if (block.Type == "text")
                {
                    var text = part.GetProperty("text").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    if (text.Length > 0) yield return AddText(text);
                }
                else if (block.Type == "tool_use")
                {
                    block.Id = part.GetProperty("id").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    block.Name = part.GetProperty("name").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    var input = part.GetProperty("input");
                    if (input.ValueKind != JsonValueKind.Object) throw new AiException(AiFailure.InvalidResponse);
                    if (input.EnumerateObject().Any()) block.Seed = input.GetRawText();
                    if (block.Id.Length > 128 || block.Name.Length > 64 || block.Seed.Length > CommandSuggestions.MaximumArgumentCharacters) throw new AiException(AiFailure.ResponseLimit);
                }
                break;
            }
            case "content_block_delta":
            {
                var block = GetOpenBlock(root.GetProperty("index").GetInt32());
                var delta = root.GetProperty("delta");
                var deltaType = delta.GetProperty("type").GetString();
                if (block.Type == "text" && deltaType == "text_delta")
                {
                    var text = delta.GetProperty("text").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    if (text.Length > 0) yield return AddText(text);
                }
                else if (block.Type == "tool_use" && deltaType == "input_json_delta")
                {
                    var fragment = delta.GetProperty("partial_json").GetString() ?? throw new AiException(AiFailure.InvalidResponse);
                    if (block.Seed.Length > 0) throw new AiException(AiFailure.InvalidResponse);
                    if (block.Arguments.Length + fragment.Length > CommandSuggestions.MaximumArgumentCharacters) throw new AiException(AiFailure.ResponseLimit);
                    block.Arguments.Append(fragment);
                }
                else if (block.Type is "thinking" or "redacted_thinking" && deltaType is "thinking_delta" or "signature_delta") { }
                else if (block.Type == "text" && deltaType == "citations_delta") { }
                else throw new AiException(AiFailure.InvalidResponse);
                break;
            }
            case "content_block_stop":
            {
                var block = GetOpenBlock(root.GetProperty("index").GetInt32());
                block.Closed = true;
                if (block.Type == "tool_use") AddProposal(new(block.Id, block.Name,
                    block.Arguments.Length > 0 ? block.Arguments.ToString() : block.Seed.Length > 0 ? block.Seed : "{}"));
                break;
            }
            case "message_delta":
            {
                var delta = root.GetProperty("delta");
                if (delta.TryGetProperty("stop_reason", out var reason) && reason.ValueKind != JsonValueKind.Null)
                {
                    if (FinishReason is not null || blocks.Values.Any(block => !block.Closed)) throw new AiException(AiFailure.InvalidResponse);
                    FinishReason = MapReason(reason.GetString());
                }
                break;
            }
            case "message_stop":
                if (FinishReason is null || blocks.Values.Any(block => !block.Closed)) throw new AiException(AiFailure.TruncatedResponse);
                Terminated = true;
                break;
            default: throw new AiException(AiFailure.InvalidResponse);
        }
    }

    private Block GetOpenBlock(int index)
    {
        if (FinishReason is not null || !blocks.TryGetValue(index, out var block) || block.Closed) throw new AiException(AiFailure.InvalidResponse);
        return block;
    }
    private static ToolCallProposal ReadTool(JsonElement part, string? arguments)
        => new(part.GetProperty("id").GetString() ?? throw new AiException(AiFailure.InvalidResponse), part.GetProperty("name").GetString() ?? throw new AiException(AiFailure.InvalidResponse), arguments ?? part.GetProperty("input").GetRawText());
    private static string? MapReason(string? reason) => reason switch
    {
        "end_turn" or "stop_sequence" => "stop", "max_tokens" => "length", "tool_use" => "tool_calls",
        "refusal" => "refusal", "pause_turn" => "paused", "model_context_window_exceeded" => "context_limit",
        null => null, _ => throw new AiException(AiFailure.InvalidResponse)
    };
    private sealed class Block(string type)
    {
        public string Type { get; } = type;
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Seed { get; set; } = "";
        public StringBuilder Arguments { get; } = new();
        public bool Closed { get; set; }
    }
}
