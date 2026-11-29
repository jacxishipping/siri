using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.Screen;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace JXAssistant.Windows.Screen;

public sealed class WindowsScreenService : IScreenService
{
    private int pickerOutstanding;
    public Task<ScreenCapabilities> GetCapabilitiesAsync(CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var supported = false;
        try { supported = GraphicsCaptureSession.IsSupported(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        var languages = new List<OcrLanguage>();
        var maximum = 0;
        try
        {
            maximum = checked((int)OcrEngine.MaxImageDimension);
            foreach (var language in OcrEngine.AvailableRecognizerLanguages.Take(64))
            {
                token.ThrowIfCancellationRequested();
                if (language.LanguageTag.Length is < 1 or > 128 || language.LanguageTag.Any(char.IsControl)
                    || language.DisplayName.Length > 128 || language.DisplayName.Any(char.IsControl)) continue;
                if (!languages.Any(item => item.Tag.Equals(language.LanguageTag, StringComparison.OrdinalIgnoreCase)))
                    languages.Add(new(language.LanguageTag, language.DisplayName));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { languages.Clear(); maximum = 0; }
        return new ScreenCapabilities(supported, languages, maximum);
    }, token);

    public async Task<ScreenFrame?> PickAndCaptureAsync(nint ownerWindow, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ownerWindow == 0 || !IsWindow(ownerWindow) || GetWindowThreadProcessId(ownerWindow, out var process) == 0 || process != Environment.ProcessId)
            throw new ScreenException(ScreenFailure.CaptureUnavailable);
        if (Interlocked.CompareExchange(ref pickerOutstanding, 1, 0) != 0) throw new ScreenException(ScreenFailure.Busy);
        Task<GraphicsCaptureItem>? pendingSelection = null;
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) throw new ScreenException(ScreenFailure.PlatformUnavailable);
            var picker = new GraphicsCapturePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, ownerWindow);
            var selection = picker.PickSingleItemAsync();
            pendingSelection = selection.AsTask();
            using var cancelPicker = token.Register(() =>
            {
                try { selection.Cancel(); } catch (Exception error) when (error is not OutOfMemoryException) { }
            });
            var item = await pendingSelection.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return item is null ? null : await CaptureItemAsync(item, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (ScreenException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { throw new ScreenException(ScreenFailure.CaptureUnavailable); }
        finally
        {
            if (pendingSelection is { IsCompleted: false })
                _ = pendingSelection.ContinueWith(finished => { _ = finished.Exception; Interlocked.Exchange(ref pickerOutstanding, 0); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else Interlocked.Exchange(ref pickerOutstanding, 0);
        }
    }

    internal static async Task<ScreenFrame> CaptureItemAsync(GraphicsCaptureItem item, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var pending = new TaskCompletionSource<Direct3D11CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var claimed = false;
        using var canceled = deadline.Token.Register(() => pending.TrySetCanceled(deadline.Token));
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var size = item.Size;
            if (size.Width < 1 || size.Height < 1 || size.Width > 8192 || size.Height > 8192 || (long)size.Width * size.Height > ScreenFrame.MaximumPixels)
                throw new ScreenException(ScreenFailure.TooLarge);
            using var device = CaptureDevice.Create();
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device.Device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            TypedEventHandler<Direct3D11CaptureFramePool, object> arrived = (sender, _) =>
            {
                try
                {
                    var frame = sender.TryGetNextFrame();
                    if (frame is not null && !pending.TrySetResult(frame)) frame.Dispose();
                }
                catch (Exception error) when (error is not OutOfMemoryException) { pending.TrySetException(new ScreenException(ScreenFailure.CaptureUnavailable)); }
            };
            TypedEventHandler<GraphicsCaptureItem, object> closed = (_, _) => pending.TrySetException(new ScreenException(ScreenFailure.SourceChanged));
            pool.FrameArrived += arrived; item.Closed += closed;
            try
            {
                session.StartCapture();
                using var frame = await pending.Task;
                claimed = true;
                deadline.Token.ThrowIfCancellationRequested();
                if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height
                    || item.Size.Width != size.Width || item.Size.Height != size.Height) throw new ScreenException(ScreenFailure.SourceChanged);
                using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Premultiplied).AsTask(deadline.Token);
                if (bitmap.PixelWidth != size.Width || bitmap.PixelHeight != size.Height || bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                    throw new ScreenException(ScreenFailure.InvalidImage);
                var length = checked(size.Width * size.Height * 4);
                var buffer = new global::Windows.Storage.Streams.Buffer((uint)length);
                bitmap.CopyToBuffer(buffer);
                if (buffer.Length != length) throw new ScreenException(ScreenFailure.InvalidImage);
                byte[]? pixels = new byte[length];
                try
                {
                    using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
                    deadline.Token.ThrowIfCancellationRequested();
                    var result = new ScreenFrame(item.DisplayName, size.Width, size.Height, pixels, DateTimeOffset.UtcNow);
                    pixels = null; return result;
                }
                finally { if (pixels is not null) CryptographicOperations.ZeroMemory(pixels); }
            }
            finally
            {
                pool.FrameArrived -= arrived; item.Closed -= closed;
                pending.TrySetCanceled();
                if (!claimed && pending.Task.IsCompletedSuccessfully) pending.Task.Result.Dispose();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ScreenException(ScreenFailure.CaptureUnavailable); }
        catch (OperationCanceledException) { throw; }
        catch (ScreenException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { throw new ScreenException(ScreenFailure.CaptureUnavailable); }
    }

    public Task<ScreenReadout> RecognizeAsync(ScreenFrame frame, string languageTag, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(languageTag) || languageTag.Length > 128 || languageTag.Any(char.IsControl)) throw new ScreenException(ScreenFailure.OcrUnavailable);
        try
        {
            var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(item => item.LanguageTag.Equals(languageTag, StringComparison.OrdinalIgnoreCase));
            if (language is null) throw new ScreenException(ScreenFailure.OcrUnavailable);
            var engine = OcrEngine.TryCreateFromLanguage(language);
            if (engine is null) throw new ScreenException(ScreenFailure.OcrUnavailable);
            using var pixels = OcrPixels.FromFrame(frame, checked((int)OcrEngine.MaxImageDimension), token);
            using var writer = new DataWriter(); writer.WriteBytes(pixels.Gray);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8, pixels.Width, pixels.Height, BitmapAlphaMode.Ignore);
            var result = await engine.RecognizeAsync(bitmap).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (result.Lines.Count > 1024) throw new ScreenException(ScreenFailure.ResultLimit);
            var text = new StringBuilder(); var words = 0;
            foreach (var line in result.Lines)
            {
                token.ThrowIfCancellationRequested(); words += line.Words.Count;
                var value = line.Text;
                if (value.Length > 4096 || text.Length + value.Length + Environment.NewLine.Length > ScreenRules.MaximumTextCharacters || words > 8192)
                    throw new ScreenException(ScreenFailure.ResultLimit);
                if (text.Length > 0) text.AppendLine(); text.Append(value);
            }
            return new ScreenReadout(frame.Id, language.LanguageTag, text.ToString(), result.Lines.Count, pixels.Width, pixels.Height);
        }
        catch (OperationCanceledException) { throw; }
        catch (ScreenException) { throw; }
        catch (ObjectDisposedException) { throw new ScreenException(ScreenFailure.InvalidImage); }
        catch (Exception error) when (error is not OutOfMemoryException) { throw new ScreenException(ScreenFailure.OcrUnavailable); }
    }, token);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
}
