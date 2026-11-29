using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
public sealed class JXConversationFixture : IDisposable {
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback,0);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly Task worker;
    private volatile TcpClient current;
    private int requestCount;
    public int RequestCount { get { return Volatile.Read(ref requestCount); } }
    public string Failure;
    public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
    public JXConversationFixture() { listener.Start(); worker=Task.Run((Func<Task>)ServeAsync); }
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
                        string request=await ReadRequestAsync(stream); Interlocked.Increment(ref requestCount);
                        bool cancel=request.Contains("cancel-fixture");
                        string answer=cancel ? "Partial fixture output" : "Deterministic local fixture answer. No external provider was contacted.";
                        var bytes=Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n"+Frame(answer));
                        await stream.WriteAsync(bytes,0,bytes.Length); await stream.FlushAsync();
                        if(cancel) await Task.Delay(30000,stop.Token);
                        var end=Encoding.UTF8.GetBytes("data: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n");
                        await stream.WriteAsync(end,0,end.Length); await stream.FlushAsync();
                    }
                    current=null;
                }
            }
        } catch(Exception exception) { if(!stop.IsCancellationRequested) Failure=exception.GetType().Name; }
    }
    public void Dispose() { stop.Cancel(); listener.Stop(); if(current!=null) current.Close(); try { worker.Wait(5000); } catch(AggregateException) {} stop.Dispose(); }
}
public static class JXConversationWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rectangle);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr context,uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
