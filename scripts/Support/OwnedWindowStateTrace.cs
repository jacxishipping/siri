using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public sealed class OwnedWindowStateTrace : IDisposable
{
    private readonly IntPtr window;
    private readonly uint process;
    private readonly object gate = new object();
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly StreamWriter writer;
    private readonly Timer timer;
    private string operation = "start";
    private string previous = "";
    private int records;
    private bool disposed;

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

    public OwnedWindowStateTrace(IntPtr window, uint process, string path)
    {
        uint actual;
        GetWindowThreadProcessId(window, out actual);
        if (window == IntPtr.Zero || actual != process) throw new InvalidOperationException("Owned window identity mismatch.");
        this.window = window;
        this.process = process;
        writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        writer.AutoFlush = true;
        writer.WriteLine("elapsed_ms,visible,minimized,foreground_relation,operation");
        timer = new Timer(Sample, null, 0, 20);
    }

    public void Mark(string value)
    {
        lock (gate)
        {
            if (disposed) return;
            operation = (value ?? "").Replace("\r", " ").Replace("\n", " ").Replace(",", ";");
            if (operation.Length > 160) operation = operation.Substring(0, 160);
        }
        Sample(null);
    }

    private void Sample(object state)
    {
        lock (gate)
        {
            if (disposed || records >= 512) return;
            uint actual;
            GetWindowThreadProcessId(window, out actual);
            var foreground = GetForegroundWindow();
            uint foregroundProcess;
            GetWindowThreadProcessId(foreground, out foregroundProcess);
            var relation = foreground == window ? "exact-owned" : foreground == IntPtr.Zero ? "none" : foregroundProcess == process ? "same-process-other" : "external";
            var current = (IsWindowVisible(window) ? "true" : "false") + "," + (IsIconic(window) ? "true" : "false") + "," + relation + "," + operation;
            if (actual != process) current = "identity-changed";
            if (current == previous) return;
            previous = current;
            try { writer.WriteLine(elapsed.ElapsedMilliseconds + "," + current); records++; }
            catch (IOException) { disposed = true; writer.Dispose(); }
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            writer.Dispose();
        }
    }
}
