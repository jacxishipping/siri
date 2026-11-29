using System.Net;
using System.Net.Sockets;
using System.Text;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;
using static JXAssistant.Tests.AiTestSupport;

namespace JXAssistant.Tests.Integration;

public sealed class AiLoopbackTests
{
    private static async Task<string> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var received = new MemoryStream();
        var buffer = new byte[4096];
        var headerEnd = -1;
        var bodyLength = 0;
        while (true)
        {
            var count = await stream.ReadAsync(buffer, cancellationToken);
            if (count == 0) throw new IOException("The local test client disconnected.");
            received.Write(buffer, 0, count);
            if (received.Length > 131072) throw new InvalidDataException("The local test request exceeded its bound.");
            var text = Encoding.UTF8.GetString(received.GetBuffer(), 0, (int)received.Length);
            if (headerEnd < 0)
            {
                headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    var length = text[..headerEnd].Split("\r\n").Single(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    bodyLength = int.Parse(length.Split(':', 2)[1].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            if (headerEnd >= 0 && received.Length >= headerEnd + 4 + bodyLength) return text;
        }
    }

    [Fact] public async Task ActualHttpStreamsBeforeCompletionAndUsesExpectedRequest()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var configuration = Configuration with { BaseUrl = $"http://127.0.0.1:{port}/v1/" };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? receivedRequest = null;
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
            await using var stream = connection.GetStream();
            receivedRequest = await ReadRequestAsync(stream, cancellation.Token);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" + Frame(new { content = "First network token" })), cancellation.Token);
            await stream.FlushAsync(cancellation.Token);
            await release.Task.WaitAsync(cancellation.Token);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(Frame(new { }, "stop") + "data: [DONE]\n\n"), cancellation.Token);
        }, cancellation.Token);
        var vault = new TestCredentialVault();
        vault.Values[configuration.CredentialScope] = "test-loopback-key";
        using var client = HttpChatProvider.CreateHttpClient();
        var provider = new HttpChatProvider(client, vault);
        await using var updates = provider.StreamAsync(Request(configuration), cancellation.Token).GetAsyncEnumerator(cancellation.Token);
        try
        {
            Assert.True(await updates.MoveNextAsync());
            Assert.Equal("First network token", Assert.IsType<TextDelta>(updates.Current).Text);
            Assert.False(server.IsCompleted);
            release.TrySetResult();
            Assert.True(await updates.MoveNextAsync());
            Assert.IsType<ChatCompleted>(updates.Current);
            Assert.False(await updates.MoveNextAsync());
            await server;
            Assert.Contains("POST /v1/chat/completions HTTP/1.1", receivedRequest!);
            Assert.Contains("Authorization: Bearer test-loopback-key", receivedRequest!);
        }
        finally { release.TrySetResult(); cancellation.Cancel(); }
    }

    [Theory] [InlineData(AiProtocol.Anthropic)] [InlineData(AiProtocol.Gemini)]
    public async Task NativeProtocolsUseActualLoopbackHttpWithoutQueryCredentials(AiProtocol protocol)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var configuration = Configuration with { Protocol = protocol, BaseUrl = $"http://127.0.0.1:{port}/v1/" };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? received = null;
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
            await using var stream = connection.GetStream();
            received = await ReadRequestAsync(stream, cancellation.Token);
            var body = Encoding.UTF8.GetBytes(NativeProviderFixtures.Response(protocol, true));
            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers, cancellation.Token);
            await stream.WriteAsync(body, cancellation.Token);
        }, cancellation.Token);
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "test-loopback-native-key";
        using var client = HttpChatProvider.CreateHttpClient();
        var updates = await CollectAsync(new HttpChatProvider(client, vault), Request(configuration), cancellation.Token);
        await server;
        Assert.Equal("Native provider fixture", Assert.Single(updates.OfType<TextDelta>()).Text);
        var requestText = Assert.IsType<string>(received);
        var requestLine = requestText[..requestText.IndexOf("\r\n", StringComparison.Ordinal)];
        Assert.DoesNotContain("test-loopback-native-key", requestLine);
        if (protocol == AiProtocol.Anthropic)
        {
            Assert.Contains("POST /v1/messages HTTP/1.1", requestLine);
            Assert.Contains("x-api-key: test-loopback-native-key", received, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("anthropic-version: 2023-06-01", received, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Contains("POST /v1/models/test-model:streamGenerateContent?alt=sse HTTP/1.1", requestLine);
            Assert.Contains("x-goog-api-key: test-loopback-native-key", received, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] public async Task ProductionHttpClientDoesNotFollowRedirectsOrForwardCredentials()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); destination.Start();
        var sourcePort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var targetPort = ((IPEndPoint)destination.LocalEndpoint).Port;
        var configuration = Configuration with { BaseUrl = $"http://127.0.0.1:{sourcePort}/v1/" };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
            await using var stream = connection.GetStream();
            await ReadRequestAsync(stream, cancellation.Token);
            var response = $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{targetPort}/capture\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellation.Token);
        }, cancellation.Token);
        var vault = new TestCredentialVault(); vault.Values[configuration.CredentialScope] = "test-redirect-secret";
        using var client = HttpChatProvider.CreateHttpClient();
        var error = await Assert.ThrowsAsync<AiException>(() => CollectAsync(new HttpChatProvider(client, vault), Request(configuration), cancellation.Token));
        Assert.Equal(AiFailure.RedirectBlocked, error.Failure);
        await server;
        Assert.False(destination.Pending());
    }
}
