using JXAssistant.Core.Voice;

namespace JXAssistant.Windows;

internal sealed class SapiPcmStream : Stream
{
    private readonly object synchronization = new();
    private readonly byte[] buffer;
    private readonly int maximumBytes;
    private readonly CancellationTokenRegistration registration;
    private int head;
    private int count;
    private long written;
    private long consumed;
    private bool completed;
    private bool aborted;

    public SapiPcmStream(CancellationToken token, int capacity = 128000, int maximumBytes = 960000)
    {
        if (capacity < 2 || capacity > maximumBytes || maximumBytes > 960000 || (capacity & 1) != 0 || (maximumBytes & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        buffer = new byte[capacity];
        this.maximumBytes = maximumBytes;
        registration = token.Register(Abort);
    }

    public int RemainingBytes { get { lock (synchronization) return maximumBytes - (int)written; } }
    public int BufferedBytes { get { lock (synchronization) return count; } }
    public bool IsAborted { get { lock (synchronization) return aborted; } }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length { get { lock (synchronization) return completed ? written : -1; } }
    public override long Position
    {
        get { lock (synchronization) return consumed; }
        set => Seek(value, SeekOrigin.Begin);
    }

    public bool TryAppend(ReadOnlySpan<byte> data)
    {
        lock (synchronization)
        {
            if (completed || aborted) return false;
            if ((data.Length & 1) != 0 || data.Length > maximumBytes - written)
                throw new VoiceException(VoiceFailure.InputLimit);
            if (data.Length > buffer.Length - count) throw new VoiceException(VoiceFailure.AudioOverrun);
            var tail = (head + count) % buffer.Length;
            var first = Math.Min(data.Length, buffer.Length - tail);
            data[..first].CopyTo(buffer.AsSpan(tail, first));
            data[first..].CopyTo(buffer.AsSpan(0, data.Length - first));
            count += data.Length;
            written += data.Length;
            Monitor.PulseAll(synchronization);
            return true;
        }
    }

    public void Complete()
    {
        lock (synchronization) { completed = true; Monitor.PulseAll(synchronization); }
    }

    public void Abort()
    {
        lock (synchronization)
        {
            aborted = true; completed = true;
            buffer.AsSpan().Clear(); count = 0; head = 0;
            Monitor.PulseAll(synchronization);
        }
    }

    public override int Read(byte[] destination, int offset, int length)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (offset > destination.Length - length) throw new ArgumentException("The requested audio read is outside its destination.");
        if (length == 0) return 0;
        lock (synchronization)
        {
            var copied = 0;
            while (copied < length)
            {
                while (count == 0 && !completed && !aborted) Monitor.Wait(synchronization);
                if (aborted) { destination.AsSpan(offset, copied).Clear(); return 0; }
                if (count == 0) break;
                var bytes = Math.Min(length - copied, count);
                var first = Math.Min(bytes, buffer.Length - head);
                buffer.AsSpan(head, first).CopyTo(destination.AsSpan(offset + copied, first));
                buffer.AsSpan(head, first).Clear();
                buffer.AsSpan(0, bytes - first).CopyTo(destination.AsSpan(offset + copied + first, bytes - first));
                buffer.AsSpan(0, bytes - first).Clear();
                head = (head + bytes) % buffer.Length;
                count -= bytes; consumed += bytes; copied += bytes;
            }
            return copied;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (synchronization)
        {
            if ((origin == SeekOrigin.Current && offset == 0) || (origin == SeekOrigin.Begin && offset == consumed)) return consumed;
            throw new NotSupportedException("Live speech input cannot be rewound.");
        }
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) { Abort(); registration.Dispose(); }
        base.Dispose(disposing);
    }
}
