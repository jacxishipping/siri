using System.Security.Cryptography;
using JXAssistant.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace JXAssistant.App.Views;

public sealed partial class ScreenView : UserControl
{
    private ScreenViewModel? model;
    private CancellationToken lifetime;
    private CancellationTokenSource? rendering;
    private nint owner;
    private bool active;
    private long renderVersion;
    private readonly DispatcherQueueTimer expiry;
    public ScreenView()
    {
        InitializeComponent(); expiry = DispatcherQueue.CreateTimer(); expiry.Interval = TimeSpan.FromSeconds(1);
        expiry.Tick += (_, _) => model?.ExpireSnapshot();
    }
    public void Attach(ScreenViewModel viewModel, nint window, CancellationToken token)
    {
        if (model is not null) throw new InvalidOperationException("Screen view is already attached.");
        model = viewModel; owner = window; lifetime = token; DataContext = model;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ScreenViewModel.Frame)) UpdatePreview(); };
    }
    public void ActivateWorkspace() { active = true; expiry.Start(); }
    public void Suspend() { if (!active) return; active = false; expiry.Stop(); Stop(); }
    public void Stop() { CancelRendering(); Snapshot.Source = null; model?.Stop(); }
    public void HandleFocusLoss() { if (active && model?.IsChoosingSource != true) Stop(); }
    private async void Refresh_Click(object sender, RoutedEventArgs args)
    { if (active && model is not null && !lifetime.IsCancellationRequested) await model.RefreshAsync(lifetime); }
    private async void Capture_Click(object sender, RoutedEventArgs args)
    { if (active && model is not null && !lifetime.IsCancellationRequested) await model.CaptureAsync(owner, lifetime); }
    private async void Read_Click(object sender, RoutedEventArgs args)
    { if (active && model is not null && !lifetime.IsCancellationRequested) await model.ReadAsync(lifetime); }
    private void Clear_Click(object sender, RoutedEventArgs args) => Stop();
    private void CancelRendering()
    {
        renderVersion++;
        try { rendering?.Cancel(); } catch (ObjectDisposedException) { }
    }
    private async void UpdatePreview()
    {
        CancelRendering(); Snapshot.Source = null;
        var source = model?.Frame;
        if (!active || source is null || lifetime.IsCancellationRequested) return;
        var version = renderVersion;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        cancellation.CancelAfter(TimeSpan.FromSeconds(15)); rendering = cancellation;
        byte[]? pixels = null;
        try
        {
            pixels = source.CopyPixels();
            using var writer = new DataWriter(); writer.WriteBytes(pixels);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8, source.Width, source.Height, BitmapAlphaMode.Premultiplied);
            var image = new SoftwareBitmapSource();
            await image.SetBitmapAsync(bitmap).AsTask(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (active && version == renderVersion && ReferenceEquals(model?.Frame, source)) Snapshot.Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (active && version == renderVersion && ReferenceEquals(model?.Frame, source)) model?.RejectPreview(source.Id); }
        finally
        {
            if (pixels is not null) CryptographicOperations.ZeroMemory(pixels);
            if (ReferenceEquals(rendering, cancellation)) rendering = null;
        }
    }
}
