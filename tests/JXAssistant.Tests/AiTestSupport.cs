using System.Net;
using System.Text;
using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Tests;

internal sealed class TestCredentialVault : ICredentialVault
{
    public Dictionary<string, string> Values { get; } = [];
    public Task<bool> HasAsync(string scope, CancellationToken cancellationToken = default) => Task.FromResult(Values.ContainsKey(scope));
    public Task<string?> GetAsync(string scope, CancellationToken cancellationToken = default)
        => Task.FromResult(Values.TryGetValue(scope, out var value) ? value : null);
    public Task SetAsync(string scope, string credential, CancellationToken cancellationToken = default)
    { Values[scope] = credential; return Task.CompletedTask; }
    public Task DeleteAsync(string scope, CancellationToken cancellationToken = default)
    { Values.Remove(scope); return Task.CompletedTask; }
}

internal sealed class ScriptedHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public int RequestCount { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    { RequestCount++; return respond(request, cancellationToken); }
}

internal static class AiTestSupport
{
    public static AiConfiguration Configuration => new() { Enabled = true, Model = "test-model" };
    public static ChatRequest Request(AiConfiguration? configuration = null) => new(configuration ?? Configuration, [new(ChatRole.User, "test prompt")]);
    public static string Frame(object delta, string? finish = null)
        => "data: " + JsonSerializer.Serialize(new { choices = new[] { new { index = 0, delta, finish_reason = finish } } }) + "\n\n";
    public static string Completed(string text = "Test response") => Frame(new { content = text }) + Frame(new { }, "stop") + "data: [DONE]\n\n";
    public static HttpResponseMessage Response(string body, bool streaming = true, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, streaming ? "text/event-stream" : "application/json") };
    public static async Task<List<ChatUpdate>> CollectAsync(IChatProvider provider, ChatRequest? request = null, CancellationToken cancellationToken = default)
    {
        var updates = new List<ChatUpdate>();
        await foreach (var update in provider.StreamAsync(request ?? Request(), cancellationToken)) updates.Add(update);
        return updates;
    }
}
