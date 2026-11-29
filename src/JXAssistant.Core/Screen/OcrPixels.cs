using System.Security.Cryptography;

namespace JXAssistant.Core.Screen;

public sealed class OcrPixels : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Gray { get; }
    private OcrPixels(int width, int height, byte[] gray) { Width = width; Height = height; Gray = gray; }
    public void Dispose() => CryptographicOperations.ZeroMemory(Gray);
    public static OcrPixels FromFrame(ScreenFrame frame, int maximumDimension, CancellationToken token)
    {
        if (maximumDimension < 1) throw new ScreenException(ScreenFailure.OcrUnavailable);
        token.ThrowIfCancellationRequested();
        var source = frame.CopyPixels();
        byte[]? gray = null;
        try
        {
            var scale = Math.Min(1d, (double)maximumDimension / Math.Max(frame.Width, frame.Height));
            var width = Math.Max(1, (int)Math.Floor(frame.Width * scale));
            var height = Math.Max(1, (int)Math.Floor(frame.Height * scale));
            gray = new byte[checked(width * height)];
            for (var row = 0; row < height; row++)
            {
                token.ThrowIfCancellationRequested();
                var top = (int)((long)row * frame.Height / height);
                var bottom = Math.Max(top + 1, (int)((long)(row + 1) * frame.Height / height));
                for (var column = 0; column < width; column++)
                {
                    var left = (int)((long)column * frame.Width / width);
                    var right = Math.Max(left + 1, (int)((long)(column + 1) * frame.Width / width));
                    long total = 0; var samples = 0;
                    for (var sourceRow = top; sourceRow < bottom; sourceRow++)
                    for (var sourceColumn = left; sourceColumn < right; sourceColumn++)
                    {
                        var offset = (sourceRow * frame.Width + sourceColumn) * 4;
                        var white = 255 - source[offset + 3];
                        var blue = Math.Min(255, source[offset] + white);
                        var green = Math.Min(255, source[offset + 1] + white);
                        var red = Math.Min(255, source[offset + 2] + white);
                        total += (29 * blue + 150 * green + 77 * red + 128) >> 8; samples++;
                    }
                    gray[row * width + column] = (byte)(total / samples);
                }
            }
            token.ThrowIfCancellationRequested();
            return new(width, height, gray);
        }
        catch { if (gray is not null) CryptographicOperations.ZeroMemory(gray); throw; }
        finally { CryptographicOperations.ZeroMemory(source); }
    }
}
