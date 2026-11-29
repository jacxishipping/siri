using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using JXAssistant.Core.Voice;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace JXAssistant.Windows;

[SupportedOSPlatform("windows10.0.22000")]
public sealed partial class WindowsVoiceService : IVoiceService, IDisposable
{
    private const int MaximumAudioBytes = 16000 * 2 * 30;
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly object notificationSynchronization = new();
    private MMDeviceEnumerator? notificationEnumerator;
    private MMDeviceNotificationClient? notifications;
    private long notificationSequence;
    private bool disposed;
    public event Action<VoiceDeviceChange>? DeviceChanged;

    private bool EnsureNotifications()
    {
        lock (notificationSynchronization)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (notifications is not null) return true;
            try
            {
                notificationEnumerator = new MMDeviceEnumerator();
                notifications = notificationEnumerator.CreateNotificationClient(useSynchronizationContext: false);
                notifications.DeviceStateChanged += (_, args) => QueueDeviceChange(args.DeviceId, args.NewState == DeviceState.Active);
                notifications.DeviceAdded += (_, args) => QueueDeviceChange(args.DeviceId, true);
                notifications.DeviceRemoved += (_, args) => QueueDeviceChange(args.DeviceId, false);
                notifications.DefaultDeviceChanged += (_, args) => QueueDeviceChange(args.DeviceId, true);
                return true;
            }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
                notifications?.Dispose(); notifications = null;
                notificationEnumerator?.Dispose(); notificationEnumerator = null;
                return false;
            }
        }
    }
    private void QueueDeviceChange(string? id, bool available)
    {
        if (Volatile.Read(ref disposed)) return;
        var change = new VoiceDeviceChange(id is { Length: <= 2048 } ? id : "", available, Interlocked.Increment(ref notificationSequence));
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (Volatile.Read(ref disposed)) return;
            try { DeviceChanged?.Invoke(change); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        });
    }

    public Task<VoiceInventory> InspectAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var watching = EnsureNotifications();
        var microphones = new List<VoiceChoice>();
        var recognizers = new List<VoiceChoice>();
        var voices = new List<VoiceChoice>();
        var notices = new List<string>();
        if (!watching) notices.Add("Audio device notifications are unavailable. Refresh manually after changes.");
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device) microphones.Add(new(device.ID, device.FriendlyName));
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException)
        { notices.Add("Microphone inventory is unavailable. Check Windows privacy and audio settings."); }
        try
        {
            foreach (var recognizer in SpeechRecognitionEngine.InstalledRecognizers())
                recognizers.Add(new(recognizer.Id, $"{recognizer.Name} ({recognizer.Culture.Name})"));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or PlatformNotSupportedException)
        { notices.Add("Windows desktop speech recognition is unavailable."); }
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            foreach (var voice in synthesizer.GetInstalledVoices().Where(voice => voice.Enabled))
                if (voice.VoiceInfo is { Id: { Length: > 0 } id, Name: { Length: > 0 } name } info)
                    voices.Add(new(id, $"{name} ({info.Culture?.Name ?? "language unspecified"})"));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or PlatformNotSupportedException)
        { notices.Add("Windows desktop speech voices are unavailable."); }
        if (microphones.Count == 0) notices.Add("No active microphone found; no recording was attempted.");
        if (recognizers.Count == 0) notices.Add("No desktop dictation recognizer is installed. Windows Voice Access is not a SAPI recognizer.");
        if (voices.Count == 0) notices.Add("No enabled desktop speech voice is installed.");
        cancellationToken.ThrowIfCancellationRequested();
        return new VoiceInventory(microphones, recognizers, voices, string.Join(" ", notices), watching);
    }, cancellationToken);

    public Task<string> TranscribeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken)
    {
        input.Validate();
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(progress);
        return ExclusiveAsync(() => CaptureAndRecognizeAsync(input, release, progress, cancellationToken), cancellationToken);
    }

    private static async Task<string> CaptureAndRecognizeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (release.IsCompleted) throw new VoiceException(VoiceFailure.NoSpeech);
        var recognizerInfo = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(info => info.Id == input.RecognizerId)
            ?? throw new VoiceException(VoiceFailure.RecognitionUnavailable);
        using var recognizer = new SpeechRecognitionEngine(recognizerInfo);
        recognizer.LoadGrammar(new DictationGrammar());
        using var enumerator = new MMDeviceEnumerator();
        using var device = OpenSelectedMicrophone(enumerator, input.MicrophoneId);
        if (!IsCaptureAvailable(device))
            throw new VoiceException(VoiceFailure.DeviceUnavailable);
        var automatic = input.Mode == VoiceCaptureMode.AutomaticEndpoint;
        var endpoint = automatic ? new SpeechEndpointDetector(input.Endpoint) : null;
        var recorderBuilder = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync()
            .WithFormat(new WaveFormat(16000, 16, 1)).WithBufferLength(50);
        if (automatic) recorderBuilder = recorderBuilder.WithCommunicationsMode();
        var recorder = recorderBuilder.Build();
        using var recognitionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var audio = new SapiPcmStream(recognitionCancellation.Token, maximumBytes: MaximumAudioBytes);
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var producerFailure = new TaskCompletionSource<VoiceException>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorderDisposed = false;
        var captureEnded = 0;
        var calibrationReported = 0;
        var reachedDeadline = false;
        var endpointReached = new TaskCompletionSource<VoiceEndpointReason>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string>? recognizing = null;
        recorder.DataAvailable += (buffer, _, _, _) =>
        {
            try
            {
                if ((buffer.Length & 1) != 0) throw new VoiceException(VoiceFailure.InputLimit);
                var count = Math.Min(audio.RemainingBytes, buffer.Length);
                if (endpoint is not null && count > 0)
                {
                    var reason = endpoint.AcceptPcm16(buffer[..count]);
                    if (endpoint.IsCalibrated && Interlocked.Exchange(ref calibrationReported, 1) == 0) progress.Report(new(VoiceStage.Capturing));
                    if (reason != VoiceEndpointReason.None) endpointReached.TrySetResult(reason);
                }
                if ((count > 0 && !audio.TryAppend(buffer[..count])) || audio.RemainingBytes == 0) recorder.StopRecording();
            }
            catch (VoiceException error)
            {
                producerFailure.TrySetResult(error); audio.Abort(); recorder.StopRecording();
            }
        };
        recorder.RecordingStopped += (_, args) => stopped.TrySetResult(args.Exception);
        try
        {
            token.ThrowIfCancellationRequested();
            if (release.IsCompleted) throw new VoiceException(VoiceFailure.NoSpeech);
            var liveProgress = new CaptureProgress(update =>
            {
                if (update.ConfirmedSpeech) endpoint?.ConfirmSpeech();
                progress.Report(update with { Stage = Volatile.Read(ref captureEnded) != 0 ? VoiceStage.Recognizing
                    : endpoint is { IsCalibrated: false } ? VoiceStage.Calibrating : VoiceStage.Capturing });
            });
            recognizing = Task.Run(() => RecognizeAsync(recognizer, audio, liveProgress, recognitionCancellation.Token));
            try { recorder.StartRecording(); }
            catch (Exception error) when (automatic && error is not OutOfMemoryException and not OperationCanceledException and not VoiceException)
            {
                throw new VoiceException(error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005)
                    ? VoiceFailure.PermissionDenied : VoiceFailure.ProcessingUnavailable);
            }
            var processing = automatic ? VoiceProcessing.CommunicationsRequested : VoiceProcessing.Unspecified;
            if (automatic)
            {
                try { processing = recorder.AcousticEchoCancellationControl is null ? VoiceProcessing.AecReferenceUnavailable : VoiceProcessing.AecReferenceAvailable; }
                catch (Exception error) when (error is not OutOfMemoryException) { }
            }
            progress.Report(new(endpoint is { IsCalibrated: false } ? VoiceStage.Calibrating : VoiceStage.Capturing, Processing: processing));
            using var captureDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                var limit = Task.Delay(TimeSpan.FromMilliseconds(input.Endpoint?.MaximumMilliseconds ?? 30000), captureDeadline.Token);
                var finished = await Task.WhenAny(release, limit, stopped.Task, recognizing, endpointReached.Task);
                reachedDeadline = ReferenceEquals(finished, limit);
            }
            finally { captureDeadline.Cancel(); recorder.StopRecording(); }
            var captureError = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            token.ThrowIfCancellationRequested();
            if (producerFailure.Task.IsCompletedSuccessfully) throw producerFailure.Task.Result;
            if (captureError is not null || !IsCaptureAvailable(device))
                throw new VoiceException(VoiceFailure.DeviceUnavailable);
            await recorder.DisposeAsync();
            recorderDisposed = true;
            if (endpoint is not null)
            {
                if (endpoint.Reason == VoiceEndpointReason.InitialSilence) throw new VoiceException(VoiceFailure.NoSpeech);
                if (reachedDeadline || endpoint.Reason == VoiceEndpointReason.MaximumDuration) throw new VoiceException(VoiceFailure.InputLimit);
            }
            if (recognizing.IsCompleted)
            {
                await recognizing;
                throw new VoiceException(VoiceFailure.RecognitionUnavailable);
            }
            Volatile.Write(ref captureEnded, 1);
            progress.Report(new(VoiceStage.Recognizing, Endpoint: endpoint?.Reason ?? VoiceEndpointReason.None));
            audio.Complete();
            return await recognizing;
        }
        finally
        {
            try { if (!recorderDisposed) await recorder.DisposeAsync(); }
            finally
            {
                recognitionCancellation.Cancel(); audio.Abort();
                if (recognizing is not null)
                    try { await recognizing; }
                    catch (Exception error) when (error is not OutOfMemoryException) { }
            }
        }
    }

    private sealed class CaptureProgress(Action<VoiceUpdate> report) : IProgress<VoiceUpdate>
    {
        public void Report(VoiceUpdate update) => report(update);
    }

    private static bool IsCaptureAvailable(MMDevice device)
    {
        try { return device.DataFlow == DataFlow.Capture && device.State == DeviceState.Active; }
        catch (COMException error) when (error.HResult != unchecked((int)0x80070005)) { return false; }
    }

    private static MMDevice OpenSelectedMicrophone(MMDeviceEnumerator enumerator, string id)
    {
        try { return enumerator.GetDevice(id); }
        catch (COMException error) when (error.HResult != unchecked((int)0x80070005))
        { throw new VoiceException(VoiceFailure.DeviceUnavailable); }
    }

    internal static async Task<string> RecognizeAsync(SpeechRecognitionEngine recognizer, Stream audio,
        IProgress<VoiceUpdate> progress, CancellationToken token)
    {
        var text = new StringBuilder();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var synchronization = new object();
        var tooLong = false;
        recognizer.SpeechRecognized += (_, args) =>
        {
            if (args.Result.Confidence < 0.35f || token.IsCancellationRequested) return;
            lock (synchronization)
            {
                if (text.Length + args.Result.Text.Length + 1 > 16000)
                { tooLong = true; completed.TrySetException(new VoiceException(VoiceFailure.InputLimit)); return; }
                if (text.Length > 0) text.Append(' ');
                text.Append(args.Result.Text);
                progress.Report(new(VoiceStage.Recognizing, text.ToString(), ConfirmedSpeech: true));
            }
        };
        recognizer.SpeechHypothesized += (_, args) =>
        {
            if (!token.IsCancellationRequested && args.Result.Text.Length <= 512)
            {
                lock (synchronization)
                {
                    var preview = text.Length == 0 ? args.Result.Text : text + " " + args.Result.Text;
                    if (preview.Length <= 16000) progress.Report(new(VoiceStage.Recognizing, preview));
                }
            }
        };
        recognizer.RecognizeCompleted += (_, args) =>
        {
            if (args.Error is not null) completed.TrySetException(new VoiceException(VoiceFailure.RecognitionUnavailable));
            else if (args.Cancelled) completed.TrySetCanceled();
            else completed.TrySetResult();
        };
        recognizer.SetInputToAudioStream(audio, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        using var registration = deadline.Token.Register(() => completed.TrySetCanceled(deadline.Token));
        deadline.Token.ThrowIfCancellationRequested();
        recognizer.RecognizeAsync(RecognizeMode.Multiple);
        try { await completed.Task; }
        finally
        {
            try { recognizer.RecognizeAsyncCancel(); }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
        }
        token.ThrowIfCancellationRequested();
        lock (synchronization)
        {
            if (tooLong) throw new VoiceException(VoiceFailure.InputLimit);
            if (text.Length == 0) throw new VoiceException(VoiceFailure.NoSpeech);
            return text.ToString();
        }
    }

    public async Task SpeakAsync(VoiceOutput output, CancellationToken cancellationToken)
    {
        output.Validate();
        await ExclusiveAsync(async () =>
        {
            using var synthesizer = new SpeechSynthesizer();
            var voice = synthesizer.GetInstalledVoices().FirstOrDefault(candidate => candidate.Enabled && candidate.VoiceInfo.Id == output.VoiceId)
                ?? throw new VoiceException(VoiceFailure.SpeechUnavailable);
            synthesizer.SelectVoice(voice.VoiceInfo.Name ?? throw new VoiceException(VoiceFailure.SpeechUnavailable));
            if (synthesizer.Voice.Id != output.VoiceId) throw new VoiceException(VoiceFailure.SpeechUnavailable);
            synthesizer.Rate = output.Rate;
            synthesizer.SetOutputToDefaultAudioDevice();
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            synthesizer.SpeakCompleted += (_, args) =>
            {
                if (args.Error is not null) completed.TrySetException(new VoiceException(VoiceFailure.SpeechUnavailable));
                else if (args.Cancelled) completed.TrySetCanceled();
                else completed.TrySetResult();
            };
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(180));
            using var registration = deadline.Token.Register(() => completed.TrySetCanceled(deadline.Token));
            deadline.Token.ThrowIfCancellationRequested();
            synthesizer.SpeakAsync(new Prompt(output.Text, SynthesisTextFormat.Text));
            try { await completed.Task; }
            finally
            {
                try { synthesizer.SpeakAsyncCancelAll(); }
                catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }, cancellationToken);
    }

    private async Task<T> ExclusiveAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        if (!await operation.WaitAsync(0, token)) throw new VoiceException(VoiceFailure.Busy);
        try
        {
            return await Task.Run(action, token);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException and not VoiceException)
        {
            throw new VoiceException(error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005)
                ? VoiceFailure.PermissionDenied : VoiceFailure.Failed);
        }
        finally { operation.Release(); }
    }

    public void Dispose()
    {
        lock (notificationSynchronization)
        {
            if (disposed) return;
            disposed = true;
            notifications?.Dispose(); notifications = null;
            notificationEnumerator?.Dispose(); notificationEnumerator = null;
            DeviceChanged = null;
        }
        operation.Dispose();
    }
}
