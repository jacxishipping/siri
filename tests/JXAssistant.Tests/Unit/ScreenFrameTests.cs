using JXAssistant.Core.Screen;
using Xunit;

namespace JXAssistant.Tests.Unit;

public sealed class ScreenFrameTests
{
    [Theory]
    [InlineData(0, 1, 4)]
    [InlineData(1, 0, 4)]
    [InlineData(-1, 1, 4)]
    [InlineData(8193, 1, 4)]
    [InlineData(4097, 4096, 4)]
    [InlineData(2, 2, 15)]
    [InlineData(1, 1, 5)]
    public void FrameRejectsInvalidDimensionsOrBuffer(int width, int height, int length)
    {
        var error = Assert.Throws<ScreenException>(() => new ScreenFrame("fixture", width, height, new byte[length], DateTimeOffset.UtcNow));
        Assert.Equal(ScreenFailure.InvalidImage, error.Failure);
    }
    [Fact] public void FramesHaveIndependentIdentitiesAndNormalizeCaptureTime()
    {
        var instant = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.FromHours(5));
        using var first = new ScreenFrame("fixture", 1, 1, [0, 0, 0, 255], instant);
        using var second = new ScreenFrame("fixture", 1, 1, [0, 0, 0, 255], instant);
        Assert.NotEqual(first.Id, second.Id); Assert.Equal(TimeSpan.Zero, first.CapturedUtc.Offset);
        Assert.Equal(instant.ToUniversalTime(), first.CapturedUtc);
    }
    [Fact] public void DisposeClearsOwnedPixelsAndCopyDoesNotExposeTheOwnedArray()
    {
        byte[] owned = [3, 2, 1, 255]; var frame = new ScreenFrame("fixture", 1, 1, owned, DateTimeOffset.UtcNow);
        var copy = frame.CopyPixels(); copy[0] = 99; Assert.Equal(3, owned[0]);
        frame.Dispose(); frame.Dispose(); Assert.True(frame.IsDisposed); Assert.All(owned, value => Assert.Equal(0, value));
        Assert.Throws<ObjectDisposedException>(() => frame.CopyPixels()); Assert.Equal(99, copy[0]);
    }
    [Fact] public void SourceLabelEscapesControlAndDirectionCharactersWithoutSplittingSurrogates()
    {
        using var escaped = new ScreenFrame("own\n\u202Efixture\0", 1, 1, [0, 0, 0, 255], DateTimeOffset.UtcNow);
        Assert.Equal("own\\u000A\\u202Efixture\\u0000", escaped.Source);
        using var bounded = new ScreenFrame(new string('a', 255) + "\U0001F600tail", 1, 1, [0, 0, 0, 255], DateTimeOffset.UtcNow);
        Assert.Equal(new string('a', 255) + "...", bounded.Source);
        using var empty = new ScreenFrame("", 1, 1, [0, 0, 0, 255], DateTimeOffset.UtcNow); Assert.Equal("Selected source", empty.Source);
    }
    [Theory]
    [InlineData(0, 0, 0, 255, 0)]
    [InlineData(255, 255, 255, 255, 255)]
    [InlineData(255, 0, 0, 255, 29)]
    [InlineData(0, 255, 0, 255, 149)]
    [InlineData(0, 0, 255, 255, 77)]
    [InlineData(0, 0, 0, 0, 255)]
    [InlineData(0, 0, 128, 128, 166)]
    public void OcrPixelsUseBgraLuminanceAndCompositePremultipliedTransparency(int blue, int green, int red, int alpha, int expected)
    {
        byte[] owned = [(byte)blue, (byte)green, (byte)red, (byte)alpha];
        using var frame = new ScreenFrame("fixture", 1, 1, owned, DateTimeOffset.UtcNow);
        using var pixels = OcrPixels.FromFrame(frame, 4096, CancellationToken.None);
        Assert.Equal(1, pixels.Width); Assert.Equal(1, pixels.Height); Assert.Equal(expected, pixels.Gray[0]);
        Assert.Equal((byte)blue, owned[0]);
    }
    [Fact] public void OcrPixelsBoxSampleEverySourcePixelAndClearTheirOwnedBuffer()
    {
        using var frame = new ScreenFrame("fixture", 2, 2, [0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255], DateTimeOffset.UtcNow);
        var pixels = OcrPixels.FromFrame(frame, 1, CancellationToken.None); Assert.Equal(127, pixels.Gray[0]);
        var gray = pixels.Gray; pixels.Dispose(); Assert.All(gray, value => Assert.Equal(0, value));
        Assert.False(frame.IsDisposed);
    }
    [Theory]
    [InlineData(7, 3, 4, 4, 1)]
    [InlineData(3, 7, 4, 1, 4)]
    [InlineData(1, 7, 2, 1, 2)]
    [InlineData(7, 1, 2, 2, 1)]
    [InlineData(2, 2, 100, 2, 2)]
    [InlineData(2, 2, 10000, 2, 2)]
    [InlineData(2, 2, int.MaxValue, 2, 2)]
    public void OcrPixelsPreserveAspectRatioWithoutUpscaling(int width, int height, int maximum, int expectedWidth, int expectedHeight)
    {
        using var frame = new ScreenFrame("fixture", width, height, Enumerable.Repeat((byte)255, width * height * 4).ToArray(), DateTimeOffset.UtcNow);
        using var pixels = OcrPixels.FromFrame(frame, maximum, CancellationToken.None);
        Assert.Equal(expectedWidth, pixels.Width); Assert.Equal(expectedHeight, pixels.Height);
        Assert.All(pixels.Gray, value => Assert.Equal(255, value));
    }
    [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(int.MinValue)]
    public void OcrPixelsRejectUnavailableEngineBounds(int maximum)
    {
        using var frame = new ScreenFrame("fixture", 1, 1, [0, 0, 0, 255], DateTimeOffset.UtcNow);
        Assert.Equal(ScreenFailure.OcrUnavailable, Assert.Throws<ScreenException>(() => OcrPixels.FromFrame(frame, maximum, CancellationToken.None)).Failure);
    }
    [Fact] public void OcrPixelsHonorCancellationAndRejectDisposedInput()
    {
        var frame = new ScreenFrame("fixture", 1, 1, [0, 0, 0, 255], DateTimeOffset.UtcNow);
        Assert.Throws<OperationCanceledException>(() => OcrPixels.FromFrame(frame, 100, new CancellationToken(true)));
        frame.Dispose(); Assert.Throws<ObjectDisposedException>(() => OcrPixels.FromFrame(frame, 100, CancellationToken.None));
    }
}
