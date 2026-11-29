using System.Diagnostics;
using System.Threading.Channels;
using JXAssistant.Core.Voice;
using JXAssistant.Windows.Voice;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace JXAssistant.Windows;

public sealed partial class WindowsVoiceService : IWakeWordCaptureService
{
    private readonly ILocalWakeWordProvider wakeProvider;
    public WindowsVoiceService() : this(new SherpaWakeWordProvider()) { }
    internal WindowsVoiceService(ILocalWakeWordProvider wakeProvider) => this.wakeProvider = wakeProvider ?? throw new ArgumentNullException(nameof(wakeProvider));
    public Task<WakeWordModelReview> InspectWakeWordModelAsync(string directory, WakeWordOptions options, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        return wakeProvider.InspectAsync(directory,options,cancellationToken);
    }
    public Task<WakeWordDetection> WaitForWakeWordAsync(WakeWordInput input, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input); input.Validate(); ArgumentNullException.ThrowIfNull(progress);
        ObjectDisposedException.ThrowIf(disposed,this);
        return ExclusiveAsync(() => CaptureWakeWordAsync(input,progress,cancellationToken),cancellationToken);
    }
    private async Task<WakeWordDetection> CaptureWakeWordAsync(WakeWordInput input, IProgress<VoiceUpdate> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var keyword = await wakeProvider.CreateAsync(input.Model,token);
        token.ThrowIfCancellationRequested();
        using var enumerator = new MMDeviceEnumerator();
        using var device = OpenSelectedMicrophone(enumerator,input.MicrophoneId);
        if (!IsCaptureAvailable(device)) throw new VoiceException(VoiceFailure.DeviceUnavailable);
        var recorder = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync()
            .WithFormat(new WaveFormat(16000,16,1)).WithBufferLength(50).WithCommunicationsMode().Build();
        var packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128) { FullMode=BoundedChannelFullMode.Wait,SingleReader=true,SingleWriter=false });
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new TaskCompletionSource<VoiceException>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var consuming = CancellationTokenSource.CreateLinkedTokenSource(token);
        var queuedBytes=0; var totalBytes=0; var ended=0; var started=false; Task<bool>? detecting=null;
        recorder.DataAvailable += (buffer, _, _, _) =>
        {
            if (Volatile.Read(ref ended)!=0 || token.IsCancellationRequested || buffer.Length==0) return;
            try
            {
                if (buffer.Length>3200 || (buffer.Length&1)!=0 || Interlocked.Add(ref totalBytes,buffer.Length)>28_800_000)
                    throw new VoiceException(VoiceFailure.InputLimit);
                if (Interlocked.Add(ref queuedBytes,buffer.Length)>128000) { Interlocked.Add(ref queuedBytes,-buffer.Length); throw new VoiceException(VoiceFailure.AudioOverrun); }
                var packet=buffer.ToArray();
                if (!packets.Writer.TryWrite(packet)) { Interlocked.Add(ref queuedBytes,-packet.Length); Array.Clear(packet); throw new VoiceException(VoiceFailure.AudioOverrun); }
            }
            catch (VoiceException error) { failure.TrySetResult(error); Volatile.Write(ref ended,1); recorder.StopRecording(); }
        };
        recorder.RecordingStopped += (_,args) => stopped.TrySetResult(args.Exception);
        var timer=Stopwatch.StartNew();
        try
        {
            detecting=Task.Run(async () =>
            {
                await foreach(var packet in packets.Reader.ReadAllAsync(consuming.Token))
                {
                    Interlocked.Add(ref queuedBytes,-packet.Length);
                    try { if (keyword.AcceptPcm16(packet,consuming.Token)) return true; }
                    finally { Array.Clear(packet); }
                }
                return false;
            },consuming.Token);
            token.ThrowIfCancellationRequested();
            try { recorder.StartRecording(); started=true; }
            catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException and not VoiceException)
            { throw new VoiceException(error is UnauthorizedAccessException || error.HResult==unchecked((int)0x80070005) ? VoiceFailure.PermissionDenied : VoiceFailure.ProcessingUnavailable); }
            progress.Report(new(VoiceStage.WakeListening,Processing:VoiceProcessing.CommunicationsRequested));
            var deadline=Task.Delay(TimeSpan.FromMinutes(15),consuming.Token);
            var winner=await Task.WhenAny(detecting,stopped.Task,failure.Task,deadline);
            token.ThrowIfCancellationRequested();
            if (failure.Task.IsCompletedSuccessfully) throw failure.Task.Result;
            if (ReferenceEquals(winner,deadline)) throw new VoiceException(VoiceFailure.InputLimit);
            if (!ReferenceEquals(winner,detecting) || !await detecting || !IsCaptureAvailable(device))
                throw new VoiceException(VoiceFailure.DeviceUnavailable);
            return new(input.MicrophoneId,input.Model.Options.Phrase,timer.ElapsedMilliseconds);
        }
        finally
        {
            Volatile.Write(ref ended,1);
            try
            {
                if (started) { recorder.StopRecording(); await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
            }
            finally
            {
                try { await recorder.DisposeAsync(); }
                finally
                {
                    packets.Writer.TryComplete(); consuming.Cancel();
                    if (detecting is not null) try { await detecting; } catch (Exception error) when (error is not OutOfMemoryException) { }
                    while (packets.Reader.TryRead(out var remaining)) Array.Clear(remaining);
                }
            }
        }
    }
}
