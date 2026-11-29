using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public sealed class JXCommandProposalFixture : IDisposable
{
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly Task worker;
    private volatile TcpClient current;
    private int count;
    public volatile string LastRequest;
    public string Failure;
    public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
    public int RequestCount { get { return Volatile.Read(ref count); } }
    public JXCommandProposalFixture() { listener.Start(); worker = Task.Run((Func<Task>)ServeAsync); }
    private static async Task<string> ReadAsync(NetworkStream stream)
    {
        var headers = new StringBuilder(); var single = new byte[1];
        while (!headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(single, 0, 1) == 0) throw new IOException();
            headers.Append((char)single[0]); if (headers.Length > 32768) throw new InvalidDataException();
        }
        int length = 0;
        foreach (var line in headers.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None))
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim());
        if (length < 1 || length > 262144) throw new InvalidDataException();
        var bytes = new byte[length]; int received = 0;
        while (received < length)
        {
            int read = await stream.ReadAsync(bytes, received, length - received);
            if (read == 0) throw new IOException(); received += read;
        }
        return Encoding.UTF8.GetString(bytes);
    }
    private static string Proposal(string identifier, string name, string arguments)
    {
        return "{\"index\":0,\"id\":\"" + identifier + "\",\"type\":\"function\",\"function\":{\"name\":\"" + name + "\",\"arguments\":\"" + arguments + "\"}}";
    }
    private async Task ServeAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using (var connection = await listener.AcceptTcpClientAsync())
                {
                    current = connection;
                    using (var stream = connection.GetStream())
                    {
                        var request = await ReadAsync(stream); LastRequest = request; Interlocked.Increment(ref count);
                        string body;
                        if (request.Contains("jx-ui-plain-followup"))
                            body = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Local fixture follow-up, not a real model.\"},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n";
                        else
                        {
                            var path = request.Contains("jx-ui-second-draft") ? "second-ai-draft" : request.Contains("jx-ui-invalid-batch") ? "invalid-batch-must-not-execute" : "created-after-ai-approval";
                            var calls = Proposal("fixture-call", "jx_create_folder", "{\\\"path\\\":\\\"" + path + "\\\"}");
                            if (request.Contains("jx-ui-invalid-batch")) calls += "," + Proposal("unavailable-call", "shell.run", "{}").Replace("\"index\":0", "\"index\":1");
                            body = "data: {\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[" + calls + "]},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n";
                        }
                        var bytes = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" + body + "data: [DONE]\n\n");
                        await stream.WriteAsync(bytes, 0, bytes.Length); await stream.FlushAsync();
                    }
                    current = null;
                }
            }
        }
        catch (Exception error) { if (!stop.IsCancellationRequested) Failure = error.GetType().Name; }
    }
    public void Dispose()
    {
        stop.Cancel(); listener.Stop(); if (current != null) current.Close();
        try { worker.Wait(5000); } catch (AggregateException) { }
        stop.Dispose();
    }
}
