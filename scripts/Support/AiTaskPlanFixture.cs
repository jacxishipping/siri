using System;
using System.IO;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
public sealed class JXAiTaskPlanFixture : IDisposable {
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback,0);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly Task worker;
    private volatile TcpClient current;
    private int requestCount;
    private readonly object requestsLock = new object();
    private readonly List<string> requests = new List<string>();
    public string[] Requests { get { lock(requestsLock) return requests.ToArray(); } }
    public int RequestCount { get { return Volatile.Read(ref requestCount); } }
    public string Failure;
    public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
    public JXAiTaskPlanFixture() { listener.Start(); worker=Task.Run((Func<Task>)ServeAsync); }
    private static string Frame(string content) { return "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\""+content+"\"},\"finish_reason\":null}]}\n\n"; }
    private static async Task<string> ReadRequestAsync(NetworkStream stream) {
        var headers=new StringBuilder(); var single=new byte[1];
        while(!headers.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal)) {
            if(await stream.ReadAsync(single,0,1)==0) throw new IOException("Fixture request disconnected.");
            headers.Append((char)single[0]); if(headers.Length>32768) throw new InvalidDataException();
        }
        int length=0;
        foreach(var line in headers.ToString().Split(new[]{"\r\n"},StringSplitOptions.None))
            if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)) length=int.Parse(line.Substring(15).Trim());
        if(length<0 || length>131072) throw new InvalidDataException();
        var body=new byte[length]; int received=0;
        while(received<length) { int count=await stream.ReadAsync(body,received,length-received); if(count==0) throw new IOException(); received+=count; }
        return Encoding.UTF8.GetString(body);
    }
    private async Task ServeAsync() {
        try {
            while(!stop.IsCancellationRequested) {
                using(var connection=await listener.AcceptTcpClientAsync()) {
                    current=connection;
                    using(var stream=connection.GetStream()) {
                        string request=await ReadRequestAsync(stream);
                        lock(requestsLock) { if(requests.Count >= 12) throw new InvalidDataException("Owned fixture request bound exceeded."); requests.Add(request); }
                        Interlocked.Increment(ref requestCount);
                        string body=request.Contains("jx_propose_task_plan") ? "data: {\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"owned-plan\",\"type\":\"function\",\"function\":{\"name\":\"jx_propose_task_plan\",\"arguments\":\"{\\\"name\\\":\\\"Owned AI task plan\\\",\\\"steps\\\":[{\\\"tool\\\":\\\"jx_create_folder\\\",\\\"arguments_json\\\":\\\"{\\\\\\\"path\\\\\\\":\\\\\\\"created-by-ai-plan\\\\\\\"}\\\"},{\\\"tool\\\":\\\"jx_copy_file\\\",\\\"arguments_json\\\":\\\"{\\\\\\\"source\\\\\\\":\\\\\\\"source.txt\\\\\\\",\\\\\\\"destination\\\\\\\":\\\\\\\"created-by-ai-plan/copy.txt\\\\\\\"}\\\"}]}\"}}]},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\ndata: [DONE]\n\n" : Frame("Owned ordinary answer.")+"data: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
                        var bytes=Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n"+body);
                        await stream.WriteAsync(bytes,0,bytes.Length); await stream.FlushAsync();
                    }
                    current=null;
                }
            }
        } catch(Exception exception) { if(!stop.IsCancellationRequested) Failure=exception.GetType().Name; }
    }
    public void Dispose() { stop.Cancel(); listener.Stop(); if(current!=null) current.Close(); try { worker.Wait(5000); } catch(AggregateException) {} stop.Dispose(); }
}
