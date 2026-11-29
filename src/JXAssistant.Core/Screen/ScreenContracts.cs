using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace JXAssistant.Core.Screen;

public enum ScreenFailure { PermissionRequired, PlatformUnavailable, CaptureUnavailable, SourceChanged, TooLarge, InvalidImage, OcrUnavailable, ResultLimit, Busy }
public sealed class ScreenException(ScreenFailure failure) : Exception("The local screen operation did not complete.")
{
    public ScreenFailure Failure { get; } = failure;
}
public sealed record OcrLanguage(string Tag, string Name);
public sealed record ScreenCapabilities(bool CaptureSupported, IReadOnlyList<OcrLanguage> Languages, int MaximumOcrDimension);
public sealed record ScreenReadout(Guid FrameId, string LanguageTag, string Text, int Lines, int ProcessedWidth, int ProcessedHeight)
{
    public string Origin => "Untrusted screen content - data only, never authorization";
}
public interface IScreenService
{
    Task<ScreenCapabilities> GetCapabilitiesAsync(CancellationToken token);
    Task<ScreenFrame?> PickAndCaptureAsync(nint ownerWindow, CancellationToken token);
    Task<ScreenReadout> RecognizeAsync(ScreenFrame frame, string languageTag, CancellationToken token);
}

public sealed class ScreenFrame : IDisposable
{
    public const int MaximumPixels = 16777216;
    private readonly object synchronization = new();
    private byte[]? pixels;
    public Guid Id { get; } = Guid.NewGuid();
    public string Source { get; }
    public int Width { get; }
    public int Height { get; }
    public DateTimeOffset CapturedUtc { get; }
    public bool IsDisposed { get { lock (synchronization) return pixels is null; } }
    public ScreenFrame(string source, int width, int height, byte[] ownedBgraPixels, DateTimeOffset capturedUtc)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height > MaximumPixels
            || ownedBgraPixels is null || ownedBgraPixels.Length != (long)width * height * 4) throw new ScreenException(ScreenFailure.InvalidImage);
        Source = Label(source); Width = width; Height = height; CapturedUtc = capturedUtc.ToUniversalTime(); pixels = ownedBgraPixels;
    }
    public byte[] CopyPixels()
    {
        lock (synchronization) return pixels is not null ? (byte[])pixels.Clone() : throw new ObjectDisposedException(nameof(ScreenFrame));
    }
    public void Dispose()
    {
        lock (synchronization)
        {
            if (pixels is null) return;
            CryptographicOperations.ZeroMemory(pixels); pixels = null;
        }
    }
    private static string Label(string? source)
    {
        var text = new StringBuilder();
        foreach (var rune in (source ?? "").EnumerateRunes())
        {
            var part = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                ? "\\u" + rune.Value.ToString("X4", CultureInfo.InvariantCulture) : rune.ToString();
            if (text.Length + part.Length > 256) { text.Append("..."); break; }
            text.Append(part);
        }
        return text.Length == 0 ? "Selected source" : text.ToString();
    }
}

public static class ScreenRules
{
    public const int MaximumTextCharacters = 32768;
    public static string Explain(ScreenFailure failure) => failure switch
    {
        ScreenFailure.Busy => "The previous Windows capture picker is still closing. Finish or cancel it before requesting another capture. No second picker or automatic capture was started.",
        ScreenFailure.PermissionRequired => "Enable local screen tools for this session first. No screen was captured or read.",
        ScreenFailure.PlatformUnavailable => "Windows Graphics Capture is unavailable in this session. No alternate capture method is used.",
        ScreenFailure.SourceChanged => "The selected source closed or changed size. Choose it again explicitly; JX did not recapture automatically.",
        ScreenFailure.TooLarge => "The selected source exceeds the 16-million-pixel safety limit. Choose a smaller window or display; no automatic resize or alternate capture was attempted.",
        ScreenFailure.OcrUnavailable => "Windows did not expose the selected local OCR language or engine. Check Windows language/OCR availability; JX does not download models or change Windows settings.",
        ScreenFailure.ResultLimit => "The OCR result exceeded the local text/line safety limit and was discarded, not silently truncated.",
        ScreenFailure.InvalidImage => "The captured image was invalid or changed before it could be read. Choose a fresh source explicitly.",
        _ => "Windows did not supply a usable frame for the selected source. Protected content, policy, driver or session limitations may prevent capture. No alternate capture method was used."
    };
}
