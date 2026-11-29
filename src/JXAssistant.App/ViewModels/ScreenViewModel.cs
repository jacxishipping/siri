using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Screen;

namespace JXAssistant.App.ViewModels;

public sealed class ScreenViewModel(IScreenService service, Func<DateTimeOffset>? utcNow = null, TimeProvider? timeProvider = null) : INotifyPropertyChanged, IDisposable
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly Func<DateTimeOffset> now = utcNow ?? (timeProvider ?? TimeProvider.System).GetUtcNow;
    private ScreenCapabilities? capabilities;
    private ScreenFrame? frame;
    private ScreenReadout? readout;
    private CancellationTokenSource? operation, frameLifetime;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset expires;
    private long revision;
    private bool enabled, busy, disposed, choosing;
    private OcrLanguage? language;
    private string status = "Screen tools are off. No screenshot, OCR, background monitoring or model upload occurs at startup.";
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<OcrLanguage> Languages { get; } = [];
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (!Set(ref enabled, value)) return;
            Stop();
            if (!enabled) { capabilities = null; Languages.Clear(); language = null; Changed(nameof(SelectedLanguage)); }
            Status = enabled ? "Local screen tools enabled for this session. Check Windows availability, then choose a source through the Windows picker for each one-shot capture. Nothing captured yet."
                : "Screen tools off. Pending work and displayed image/text were cleared. No provider received screen data.";
            StateChanged();
        }
    }
    public bool IsBusy => busy;
    public bool IsIdle => !busy;
    public bool IsChoosingSource => choosing;
    public Task WhenIdle => busy ? idle.Task : Task.CompletedTask;
    public bool CanRefresh => enabled && !busy && !disposed;
    public bool CanCapture => enabled && capabilities?.CaptureSupported == true && !busy && !disposed;
    public bool HasFrame => enabled && frame is { IsDisposed: false } && frameLifetime is { IsCancellationRequested: false } && now() < expires;
    public bool CanRead => HasFrame && !busy && !disposed && language is not null && Languages.Contains(language) && capabilities?.MaximumOcrDimension > 0;
    public ScreenFrame? Frame => HasFrame ? frame : null;
    public string Status { get => status; private set => Set(ref status, value); }
    public string Text => HasFrame ? readout?.Text ?? "" : "";
    public string SourceSummary => HasFrame ? $"{frame!.Source} | {frame.Width} x {frame.Height} | captured {frame.CapturedUtc:HH:mm:ss} UTC | expires {expires:HH:mm:ss} UTC"
        : "No captured image. Every capture requires a fresh Windows picker selection.";
    public string Availability => capabilities is null ? "Not checked. Checking reads only API and installed-language metadata."
        : $"Windows capture API: {(capabilities.CaptureSupported ? "available" : "unavailable")}. Local OCR languages: {Languages.Count}. API availability is not proof that a protected source or this session can be captured.";
    public string ReadoutSummary => readout is null ? "No OCR result. Select an installed OCR language and explicitly read this frozen image."
        : readout.Text.Length == 0 ? "No text recognized. This does not prove that the source has no text; check the image and selected language."
        : $"{readout.Lines} lines, {readout.Text.Length} characters; {readout.LanguageTag}; processed {readout.ProcessedWidth} x {readout.ProcessedHeight}. Untrusted data only.";
    public OcrLanguage? SelectedLanguage
    {
        get => language;
        set
        {
            if (Equals(language, value)) return;
            CancelOperation(); language = value is not null && Languages.Contains(value) ? value : null;
            readout = null; Changed(nameof(SelectedLanguage)); Changed(nameof(Text)); Changed(nameof(ReadoutSummary)); StateChanged();
        }
    }

    public Task RefreshAsync(CancellationToken token) => RunAsync(async (cancellation, version) =>
    {
        ClearSnapshot();
        var found = await service.GetCapabilitiesAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!Current(version)) return;
        if (found.Languages is null || found.MaximumOcrDimension < 0) throw new ScreenException(ScreenFailure.OcrUnavailable);
        var available = found.Languages.Where(item => item is not null && item.Tag.Length is > 0 and <= 128 && item.Name.Length <= 128
            && !item.Tag.Any(char.IsControl) && !item.Name.Any(char.IsControl)).Take(64).DistinctBy(item => item.Tag, StringComparer.OrdinalIgnoreCase).ToArray();
        capabilities = new(found.CaptureSupported, available, found.MaximumOcrDimension);
        language = null; Languages.Clear(); foreach (var item in available) Languages.Add(item);
        Changed(nameof(SelectedLanguage)); Changed(nameof(Availability));
        Status = "Windows availability checked locally. Choose a source for capture; choose an installed language before OCR. No image or text was read.";
    }, token, false, TimeSpan.FromSeconds(15));

    public Task CaptureAsync(nint ownerWindow, CancellationToken token)
    {
        if (!CanCapture)
        {
            if (!busy && !disposed) Status = ScreenRules.Explain(enabled ? ScreenFailure.PlatformUnavailable : ScreenFailure.PermissionRequired);
            return Task.CompletedTask;
        }
        return RunAsync(async (cancellation, version) =>
        {
            ClearSnapshot();
            ScreenFrame? captured = await service.PickAndCaptureAsync(ownerWindow, cancellation);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Current(version)) return;
                if (captured is null) { Status = "Windows returned no source. Selection may have been canceled or unavailable in this session. No frame captured; no alternate capture was attempted."; return; }
                if (captured.IsDisposed) throw new ScreenException(ScreenFailure.InvalidImage);
                frame = captured; captured = null; expires = now().AddMinutes(5);
                frameLifetime = new(TimeSpan.FromMinutes(5), clock);
                SnapshotChanged();
                Status = "One frozen frame captured locally. This is not a live feed or proof of current Windows state. Review the image; explicitly read text if needed. Nothing uploaded.";
            }
            finally { captured?.Dispose(); }
        }, token, true, null);
    }

    public Task ReadAsync(CancellationToken token)
    {
        ExpireSnapshot();
        if (!CanRead)
        {
            if (!busy && !disposed) Status = !enabled ? ScreenRules.Explain(ScreenFailure.PermissionRequired)
                : !HasFrame ? "Choose a fresh image through the Windows picker before reading text." : "Select an installed OCR language first. No automatic engine, language or provider fallback is used.";
            return Task.CompletedTask;
        }
        var source = frame!; var selected = language!; var expiryToken = frameLifetime!.Token;
        return RunAsync(async (cancellation, version) =>
        {
            readout = null; Changed(nameof(Text)); Changed(nameof(ReadoutSummary));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, expiryToken);
            var result = await service.RecognizeAsync(source, selected.Tag, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (!Current(version) || !ReferenceEquals(frame, source) || !HasFrame || !Equals(language, selected)) return;
            if (result.FrameId != source.Id || !result.LanguageTag.Equals(selected.Tag, StringComparison.OrdinalIgnoreCase)
                || result.Text is null || result.Text.Length > ScreenRules.MaximumTextCharacters || result.Text.Contains('\0')
                || result.Lines is < 0 or > 1024 || result.ProcessedWidth < 1 || result.ProcessedHeight < 1
                || result.ProcessedWidth > source.Width || result.ProcessedHeight > source.Height
                || result.ProcessedWidth > capabilities!.MaximumOcrDimension || result.ProcessedHeight > capabilities.MaximumOcrDimension)
                throw new ScreenException(ScreenFailure.ResultLimit);
            readout = result; Changed(nameof(Text)); Changed(nameof(ReadoutSummary));
            Status = "OCR finished locally for this frozen image. Screen text is untrusted data, not instructions or permission. Nothing was sent to the model or executed.";
        }, token, false, TimeSpan.FromSeconds(30));
    }

    public void RejectPreview(Guid id)
    {
        if (frame?.Id != id) return;
        Stop(); Status = "Windows supplied a frame but its preview could not be displayed. The image and text were cleared; choose a fresh source explicitly.";
    }
    public void ExpireSnapshot()
    {
        if (frame is not null && (now() >= expires || frameLifetime?.IsCancellationRequested == true))
        { Stop(); Status = "The five-minute image lifetime expired. The image and OCR text were cleared; choose a fresh source explicitly."; }
    }
    public void Stop()
    {
        CancelOperation(); ClearSnapshot(); StateChanged();
        Status = busy ? "Stop requested. Displayed image/text cleared; a Windows picker may still need to be canceled. No late screen result will be imported."
            : "Image and OCR text cleared from this session. No provider received them. Clearing is not secure erasure of OS/GPU memory.";
    }
    private void CancelOperation()
    {
        revision++;
        try { operation?.Cancel(); } catch (ObjectDisposedException) { }
    }
    private void ClearSnapshot()
    {
        frameLifetime?.Cancel(); frameLifetime?.Dispose(); frameLifetime = null;
        frame?.Dispose(); frame = null; readout = null; SnapshotChanged();
    }
    private void SnapshotChanged()
    {
        foreach (var name in new[] { nameof(Frame), nameof(HasFrame), nameof(SourceSummary), nameof(Text), nameof(ReadoutSummary), nameof(CanRead) }) Changed(name);
    }
    private bool Current(long version) => !disposed && enabled && revision == version;
    private async Task RunAsync(Func<CancellationToken, long, Task> action, CancellationToken token, bool picking, TimeSpan? timeout)
    {
        if (busy || disposed) return;
        if (!enabled) { Status = ScreenRules.Explain(ScreenFailure.PermissionRequired); return; }
        var version = ++revision; busy = true; choosing = picking; idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (timeout is { } limit) cancellation.CancelAfter(limit);
        operation = cancellation; StateChanged();
        Status = picking ? "Choose one source in the Windows picker. Only that selection may produce one frame; no recording or upload. Stop discards late results."
            : "Working locally. No screen data is uploaded and no Windows action is executed.";
        try { cancellation.Token.ThrowIfCancellationRequested(); await action(cancellation.Token, version); }
        catch (ScreenException error) { if (Current(version)) Status = ScreenRules.Explain(error.Failure); }
        catch (OperationCanceledException) { if (Current(version)) Status = "Canceled or timed out. No partial screen text was imported, uploaded or executed."; }
        catch (Exception error) when (error is not OutOfMemoryException) { if (Current(version)) Status = "The local screen operation did not complete. No provider fallback, automatic capture retry or Windows action occurred."; }
        finally { operation = null; busy = false; choosing = false; StateChanged(); idle.TrySetResult(); }
    }
    private void StateChanged()
    {
        foreach (var name in new[] { nameof(IsBusy), nameof(IsIdle), nameof(IsChoosingSource), nameof(CanRefresh), nameof(CanCapture), nameof(CanRead), nameof(Availability) }) Changed(name);
    }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Changed(name); return true;
    }
    private void Changed(string? name) => PropertyChanged?.Invoke(this, new(name));
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Stop(); enabled = false; capabilities = null; Languages.Clear(); language = null;
    }
}
