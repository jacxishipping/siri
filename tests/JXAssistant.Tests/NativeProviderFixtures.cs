using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Tests;

internal static class NativeProviderFixtures
{
    public static string Frame(object value) => "data: " + JsonSerializer.Serialize(value) + "\n\n";
    public static string AnthropicStart => Frame(new { type = "message_start", message = new { type = "message", role = "assistant", content = Array.Empty<object>() } });
    public static string AnthropicFinish(string reason = "end_turn") => Frame(new { type = "message_delta", delta = new { stop_reason = reason } }) + Frame(new { type = "message_stop" });
    public static string AnthropicText(string text = "Native provider fixture") => AnthropicStart
        + Frame(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } })
        + Frame(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } })
        + Frame(new { type = "content_block_stop", index = 0 }) + AnthropicFinish();
    public static object GeminiCandidate(object[] parts, string? finish = "STOP") => new
    {
        candidates = new[] { new { index = 0, content = new { role = "model", parts }, finishReason = finish } }
    };
    public static string GeminiText(string text = "Native provider fixture") => Frame(GeminiCandidate([new { text }]));
    public static string Response(AiProtocol protocol, bool streaming, string text = "Native provider fixture")
        => protocol == AiProtocol.Anthropic
            ? streaming ? AnthropicText(text) : JsonSerializer.Serialize(new { id = "fixture-message", type = "message", role = "assistant", content = new[] { new { type = "text", text } }, stop_reason = "end_turn" })
            : streaming ? GeminiText(text) : JsonSerializer.Serialize(GeminiCandidate([new { text }]));
}
