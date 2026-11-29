using JXAssistant.Core.Voice;
using JXAssistant.Windows;

namespace JXAssistant.Tests.Unit;

public sealed class SapiPcmStreamTests
{
    [Fact] public async Task LiveReaderWaitsForSamplesInsteadOfReturningPrematureEndOfStream()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        var destination = new byte[8]; var reading = Task.Run(() => stream.Read(destination, 0, 8));
        await Task.Delay(30); Assert.False(reading.IsCompleted); Assert.Equal(-1, stream.Length);
        Assert.True(stream.TryAppend([1, 2, 3, 4]));
        await Task.Delay(30); Assert.False(reading.IsCompleted);
        Assert.True(stream.TryAppend([5, 6, 7, 8]));
        Assert.Equal(8, await reading.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, destination); Assert.Equal(0, stream.BufferedBytes);
    }
    [Fact] public void RingWrapPreservesEveryByteInOrder()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 24);
        var output = new byte[8]; stream.TryAppend([1, 2, 3, 4, 5, 6]);
        Assert.Equal(4, stream.Read(output, 0, 4)); stream.TryAppend([7, 8, 9, 10, 11, 12]);
        Assert.Equal(8, stream.Read(output, 0, 8)); Assert.Equal(new byte[] { 5, 6, 7, 8, 9, 10, 11, 12 }, output);
        Assert.Equal(12, stream.Position);
    }
    [Fact] public void CompletionDrainsQueuedAudioBeforeEndOfStream()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        stream.TryAppend([1, 2, 3, 4]); stream.Complete(); var output = new byte[8];
        Assert.Equal(4, stream.Read(output, 0, 8)); Assert.Equal(0, stream.Read(output, 0, 8));
        Assert.Equal(4, stream.Length); Assert.False(stream.TryAppend([5, 6]));
    }
    [Fact] public async Task AbortUnblocksReaderAndDiscardsQueuedSamples()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        var reading = Task.Run(() => stream.Read(new byte[8], 0, 8)); await Task.Delay(20); stream.Abort();
        Assert.Equal(0, await reading.WaitAsync(TimeSpan.FromSeconds(2))); Assert.True(stream.IsAborted);
        Assert.Equal(0, stream.BufferedBytes); Assert.False(stream.TryAppend([1, 2]));
    }
    [Fact] public async Task CancellationUnblocksNativeStyleBlockingRead()
    {
        using var canceled = new CancellationTokenSource(); using var stream = new SapiPcmStream(canceled.Token, 8, 16);
        var reading = Task.Run(() => stream.Read(new byte[8], 0, 8)); await Task.Delay(20); canceled.Cancel();
        Assert.Equal(0, await reading.WaitAsync(TimeSpan.FromSeconds(2))); Assert.True(stream.IsAborted);
    }
    [Fact] public void BackpressureFailsClosedWithoutBlockingProducerOrPartiallyAppending()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        stream.TryAppend([1, 2, 3, 4, 5, 6]);
        var error = Assert.Throws<VoiceException>(() => stream.TryAppend([7, 8, 9, 10]));
        Assert.Equal(VoiceFailure.AudioOverrun, error.Failure); Assert.Equal(6, stream.BufferedBytes);
        Assert.Equal(10, stream.RemainingBytes);
    }
    [Fact] public void LifetimeByteLimitCannotBeBypassedByConsumingTheQueue()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 4, 8); var output = new byte[4];
        stream.TryAppend([1, 2, 3, 4]); Assert.Equal(4, stream.Read(output, 0, 4));
        stream.TryAppend([5, 6, 7, 8]); Assert.Equal(4, stream.Read(output, 0, 4));
        Assert.Throws<VoiceException>(() => stream.TryAppend([9, 10])); Assert.Equal(0, stream.RemainingBytes);
    }
    [Fact] public void AbortClearsAndDiscardsUnreadAudio()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        stream.TryAppend([1, 2, 3, 4]); stream.Abort();
        Assert.Equal(0, stream.BufferedBytes); Assert.Equal(0, stream.Read(new byte[8], 0, 8));
    }
    [Fact] public void UnalignedPcmPacketsAreRejected()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        Assert.Throws<VoiceException>(() => stream.TryAppend([1, 2, 3])); Assert.Equal(0, stream.BufferedBytes);
    }
    [Theory] [InlineData(0, 16)] [InlineData(3, 16)] [InlineData(18, 16)] [InlineData(8, 17)] [InlineData(8, 960002)]
    public void InvalidBoundsAreRejected(int capacity, int maximum) => Assert.Throws<ArgumentOutOfRangeException>(() => new SapiPcmStream(CancellationToken.None, capacity, maximum));
    [Fact] public void PositionQueriesDoNotPretendAudioIsSeekable()
    {
        using var stream = new SapiPcmStream(CancellationToken.None, 8, 16);
        Assert.False(stream.CanSeek); Assert.Equal(0, stream.Seek(0, SeekOrigin.Current));
        Assert.Throws<NotSupportedException>(() => stream.Seek(1, SeekOrigin.Begin));
        Assert.Equal(0, stream.Read([], 0, 0));
    }
}
